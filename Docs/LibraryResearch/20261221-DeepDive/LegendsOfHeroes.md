# Legends-Of-Heroes：分格订阅 & 双阈值集合
**旺财｜2026-12-21｜作者稿（最终验收状态见 FinalReview-Afei.md）。** 参考项目 AOITest HEAD 879f3fd；这不是已注册 Unity 性能候选。重取公开原始源码，固定上游 [0bd8ac12c6e15b13c0b8f74d176fd80b308eb535](https://github.com/FlameskyDexive/Legends-Of-Heroes/tree/0bd8ac12c6e15b13c0b8f74d176fd80b308eb535)；其中 AOIHelper.cs blob 与历史记载一致 14744f3dd076bbaf5e4802120e4d940683237d41。MIT 项目，现存 AOITest 只有引用说明，没复制原库、未实跑 ET 服务端或 Unity。既往版本记录 ET.AOI 4.0.0；本轮固定源验证，不用 README 的引擎版本推断二进制兼容。
## 1. 架构图：服务端世界一格一个发布中心
```mermaid
flowchart LR
    U["Unit (世界逻辑)"] --> P["ChangePosition_NotifyAOI"]
    U --> E["AOIEntity 组件"]
    P --> M["AOIManagerComponentSystem.Move"]
    E --> M
    M --> H["AOIHelper：CellId / EnterLeave集合"]
    M --> C["Cell：AOIUnits + Enter/Leave订阅者"]
    C --> S["AOIEntitySystem.EnterSight/LeaveSight"]
    S --> V["SeeUnits / BeSeeUnits / 玩家专用集合"]
    S --> Ev["ET EventSystem: UnitEnterSightRange / UnitLeaveSightRange"]
    Ev --> B["后续业务处理；此文未审完整网络派发"]
```
这是服务器兴趣范围而不是摄像机显示。坐标事件只在跨 cell 时驱动重新分区，无每帧按所有怪物扫描。Unit 初始化时注册、销毁时从 AOIManager 注销（已销毁 Scene 快速返回）。观察者登记自身的 Enter/Leave 格，同时也是其所在格的被观察对象，双向关注关系非必然对称。
## 2. 类图：真实字段和成员
```mermaid
classDiagram
    class AOIManagerComponent {
      +const int CellSize = 50000
    }
    class AOIEntity {
      +PhaseType Phase
      +Unit Unit
      +NumericComponent NumericComponent
      +Cell Cell
      +HashSet~long~ SubEnterCells
      +HashSet~long~ SubLeaveCells
      +HashSet~long~ enterHashSet
      +HashSet~long~ leaveHashSet
      +Dictionary SeeUnits
      +Dictionary BeSeeUnits
      +Dictionary SeePlayers
      +Dictionary BeSeePlayers
    }
    class Cell {
      +Dictionary AOIUnits
      +Dictionary SubsEnterEntities
      +Dictionary SubsLeaveEntities
    }
    class AOIManagerComponentSystem {
      +Add(self,entity,x,y)
      +Remove(self,entity)
      +Move(entity,newCell,preCell)
      +Move(self,entity,cellX,cellY)
    }
    class AOIHelper {
      +CreateCellId(x,y)
      +CalcEnterAndLeaveCell(entity,x,y,enter,leave)
    }
    class AOIEntitySystem {
      +SubEnter(self,cell)
      +UnSubEnter(self,cell)
      +SubLeave(self,cell)
      +UnSubLeave(self,cell)
      +EnterSight(self,enter)
      +LeaveSight(self,leave)
    }
    class ChangePosition_NotifyAOI
    AOIManagerComponent "1" *-- "0..*" Cell : ET children
    AOIEntity --> Cell : EntityRef
    Cell --> AOIEntity : EntityRef dictionaries
    AOIManagerComponentSystem ..> AOIHelper
    AOIManagerComponentSystem ..> AOIEntitySystem
    ChangePosition_NotifyAOI ..> AOIManagerComponentSystem
```
`CellSize=50000` 为整数毫米换算，对 x/z 世界坐标乘1000后 C# 整型除法，得到50世界单位一格。负数向零截断，不是数学 floor：例如 -1 与 +1 同格，边界格宽不对称；若新系统用 floor，需主动测试负位置兼容，不能假定等价。CellId 高32位 x、低32位 y/z，有符号整数拆回时仍按原位宽解释。AOI 距离 NumericType.AOI 非正先置1，再 r=ceil(distance/CellSize)。Enter=遍历 (2r+1)^2 方格；Player 的 Leave=半宽 r+1，NPC 的 Leave=半宽 r。没有圆形距离精判。Phase 通过位与交集才准入；AOISeeCheckHelper.IsCanSee 当前实现恒 true（该固定版本），不是几何视锥测试。EnterSight 去重 SeeUnits，再对称更新 BeSeeUnits，另外维护玩家专用广播集合（只放玩家一方）；LeaveSight 移除对应关系，且已销毁观察者不再触发离开事件。
## 3. 核心设计图：移动双方的通知与上下文集合差分
```mermaid
flowchart TD
    A["ChangePosition: oldCell/newCell"] --> B{"格 ID相同？"}
    B -->|是| Stop["返回"]
    B -->|否| C["从旧格 AOIUnits 删除，加入新格"]
    C --> D["遍历新格 SubsEnterEntities"]
    D --> E["若观察者旧Enter不含旧格，EnterSight"]
    E --> F["遍历旧格 SubsLeaveEntities"]
    F --> G["新格不在观察者Leave内才 LeaveSight"]
    G --> H["重算自己的 Enter/Leave 目标格"]
    H --> I["新Leave减旧Leave：SubLeave"]
    I --> J["旧Leave减新Leave：UnSubLeave 并清关系"]
    J --> K["交换 Leave 两HashSet"]
    K --> L["新Enter减旧Enter：SubEnter 并遍历格内单位"]
    L --> N["旧Enter减新Enter：UnSubEnter 仅退订"]
    N --> O["交换 Enter 两HashSet"]
```
具体移动例子（固定观察者 Cell=(0,0)，r=1，玩家 leaveR=2）：敌人从 x=1→2→1→3。进到1时可见；到2仍在 Leave，继续保留；回1时 EnterSight 检查已有关系不重复；到3离开。NPC r=1时会在 1→2 退出、2→1 重进。这里的对象位置是**格坐标**，不是米。在本版本 Move 只跨格触发，如果同格内 Phase/AOI 参数变化且未走其他更新链，该路径本身不会重评；该边界值得额外测试，不直接断言全框架有 bug。
简化伪代码（非原文）：
```text
onCrossCell(entity,old,new):
  move resident from old to new
  for o in new.enterSubscribers:
    if old not in o.enterCells: enterSight(o,entity)
  for o in old.leaveSubscribers:
    if new not in o.leaveCells: leaveSight(o,entity)
  build newEnter,newLeave
  subscribe(newLeave-oldLeave); unsubscribe(oldLeave-newLeave)
  subscribe(newEnter-oldEnter); unsubscribe(oldEnter-newEnter)
  swap reusable sets
```
注意 `UnSubEnter` 只退订，不立刻离开；`UnSubLeave` 遍历格内单位调用 LeaveSight。这就是滞回成立的核心。旧格和新格通知顺序不是先全删后全加关系。另 Add 的最后通知自身格 Enter 订阅者不显式排除自己，而 `SubEnter` 循环排除自己、LeaveSight 排除自己、Remove 对字典计数 >1 才告警：因此**不能**承诺 SeeUnits 绝不包含自身；需沿具体初始化与消费测试确认。
## 4. 工作量、证据与 Project3D 借鉴
网格计算 O((2leaveR+1)^2)，跨格通知按新格 Enter / 旧格 Leave 订阅者数，订阅新增/取消还遍历差异格内所有单位；HashSet/Dictionary 常见平均常数查找，非最坏保证。同格事件早退有利于小范围移动，热点格密集、观察范围过大则订阅和内存膨胀。单 AOIEntity 至少三类工作集合：四个格集合（旧/目标各两）+ 四个关系字典 + 每格的三张字典，关系密集时空间近似 O(订阅关系 + 可见关系 + 格数)，并非只 O(实体数)。GetCell 缺格时以 AddChildWithId 创建；该路径没展示空格即时释放，不能宣称空格自动回收。
历史 `Reference/TestLegendsOfHeroes/README.md` 中 V8 单维 cell 复刻显示 Player 翻转3次、NPC 7次；它是谓词模型，不是该 ET 库执行或 Unity 性能数据。此轮源码静态分析，无新增原生实测、无排名。建议借鉴重用集合、旧新订阅差分、外壳与被动位置事件；不借鉴服务端网络等级来直接关闭客户端 Renderer/FX，亦不能把按50单位格的方形范围当作倾斜摄像机正确可见集合。客户端需要独立的每观察域状态、对象三维 bounds、预取预算和真实生命周期。
## 5. 证据索引（上游固定提交，行号）
完整内容来自 GitHub fetch_file，未复制源码，以下链接点至上游：
- [AOIHelper.cs L7–43](https://github.com/FlameskyDexive/Legends-Of-Heroes/blob/0bd8ac12c6e15b13c0b8f74d176fd80b308eb535/Packages/cn.etetet.aoi/Scripts/Hotfix/Server/AOIHelper.cs#L7-L43)
- [AOIManagerComponent.cs L3–7](https://github.com/FlameskyDexive/Legends-Of-Heroes/blob/0bd8ac12c6e15b13c0b8f74d176fd80b308eb535/Packages/cn.etetet.aoi/Scripts/Model/Server/AOIManagerComponent.cs#L3-L7)
- [AOIEntity.cs L6–63](https://github.com/FlameskyDexive/Legends-Of-Heroes/blob/0bd8ac12c6e15b13c0b8f74d176fd80b308eb535/Packages/cn.etetet.aoi/Scripts/Model/Server/AOIEntity.cs#L6-L63)
- [Cell.cs L5–16](https://github.com/FlameskyDexive/Legends-Of-Heroes/blob/0bd8ac12c6e15b13c0b8f74d176fd80b308eb535/Packages/cn.etetet.aoi/Scripts/Model/Server/Cell.cs#L5-L16)
- [AOIManagerComponentSystem.cs L7–180](https://github.com/FlameskyDexive/Legends-Of-Heroes/blob/0bd8ac12c6e15b13c0b8f74d176fd80b308eb535/Packages/cn.etetet.aoi/Scripts/Hotfix/Server/AOIManagerComponentSystem.cs#L7-L180)
- [AOIEntitySystem.cs L10–28, L49–180](https://github.com/FlameskyDexive/Legends-Of-Heroes/blob/0bd8ac12c6e15b13c0b8f74d176fd80b308eb535/Packages/cn.etetet.aoi/Scripts/Hotfix/Server/AOIEntitySystem.cs#L49-L180)
- [AOISeeCheckHelper.cs L5–8](https://github.com/FlameskyDexive/Legends-Of-Heroes/blob/0bd8ac12c6e15b13c0b8f74d176fd80b308eb535/Packages/cn.etetet.aoi/Scripts/Hotfix/Server/AOISeeCheckHelper.cs#L5-L8)
- [ChangePosition_NotifyAOI.cs L8–28](https://github.com/FlameskyDexive/Legends-Of-Heroes/blob/0bd8ac12c6e15b13c0b8f74d176fd80b308eb535/Packages/cn.etetet.map/Scripts/Hotfix/Server/Map/ChangePosition_NotifyAOI.cs#L8-L28)
- [CellSystem.cs L16–39](https://github.com/FlameskyDexive/Legends-Of-Heroes/blob/0bd8ac12c6e15b13c0b8f74d176fd80b308eb535/Packages/cn.etetet.aoi/Scripts/Hotfix/Server/CellSystem.cs#L16-L39)
