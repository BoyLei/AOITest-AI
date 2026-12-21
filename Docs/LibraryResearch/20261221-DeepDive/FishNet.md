# FishNet 距离观察条件：源码拆解与设计报告

作者：狗子｜2026-12-21｜作者稿（最终验收状态见 FinalReview-Afei.md）。源码基线 AOITest `879f3fd`。原库固定 `0b89e8b3ccde4ed4ac9dbde77ba47a78e664584a`（Apache-2.0）；本地原切片 blob `264d1f398508e9666d77ee14096164180774515e`。

## 1 架构图：先分清服务器观察关系与客户表现层

```mermaid
flowchart LR
  A[网络连接和拥有的对象坐标] --> B[服务器观察条件调度 外围]
  C[被判定 NetworkObject 的位置] --> D[DistanceCondition]
  B -->|连接及前次关系| D
  D -->|bool 条件结果| B
  B --> E[网络观察者集合 外围]
  E --> F[客户端收到获准的逻辑实体]
  F --> G[Project3D 客户端独立 AOI 与相机判定]
  G --> H[EntityView / FxView 资源与显隐]
```

D 是本地验证的实际原类。B/E 是条件调用方的职责边界；当前仓库只收录条件本身，并没有完整 FishNet 观察者注册、传输或 Spawn/Despawn 实现，不能将图理解为完整服务器已验证。G/H 是本项目借鉴的接口边界，并非 FishNet 组成。

## 2 类图：实际字段、数据结构与入口

```mermaid
classDiagram
 class DistanceCondition {
   -float _maximumDistance
   -float _hideDistancePercent
   -float _sqrMaximumDistance
   -float _sqrHideMaximumDistance
   +SetMaximumDistance(value)
   +GetMaximumDistance() float
   +ConditionMet(connection, currentlyAdded, out notProcessed) bool
   +GetConditionType() ObserverConditionType
 }
 class ObserverCondition {
   +NetworkObject NetworkObject
   +ConditionMet(connection, currentlyAdded, out notProcessed) bool
 }
 class NetworkConnection {
   +Objects
 }
 class NetworkObject {
   +transform
 }
 ObserverCondition <|-- DistanceCondition
 ObserverCondition --> NetworkObject : 被观察对象
 DistanceCondition --> NetworkConnection : 扫描其 owned objects
 NetworkConnection --> NetworkObject : 0..n
```

证据：`Assets/AOITest/TestFishNet/Editor/Vendor/DistanceCondition.cs` 14–68、71–104 行。`FishNetShell.cs` 9–12、20–23、39–44 行为**夹具**，提供 Transform 和 HashSet<NetworkObject>；原条件仅要求可遍历的 `connection.Objects`，本报告不把测试替身 HashSet 断言为上游实际集合实现。`FishNetAoiProbe.cs` 31–85 是本工程独立 Editor 菜单入口。

## 3 核心设计图：滞回并非三态预览

```mermaid
flowchart TD
 A[ConditionMet] --> B{currentlyAdded?}
 B -->|否| C[选择进入半径 R 的平方]
 B -->|是| D[选择退出半径 R乘1加p 的平方]
 C --> E[读取被观察对象世界坐标]
 D --> E
 E --> F{还有 owned object?}
 F -->|是| G[计算三维距离平方]
 G --> H{小于等于阈值?}
 H -->|是| I[返回 true]
 H -->|否| F
 F -->|否| J[返回 false]
```

核心就是上次是否可见决定本次使用何种圆球半径，任何 owned object 匹配则提前返回。`notProcessed=false` 无条件设置，表示这次确有处理；类型为 `Timed`，官方文档解释周期性判定，并非每帧必然遍历。`Awake()` 初始化两个平方阈值，`SetMaximumDistance` 更新两者。`_hideDistancePercent` 默认 0.1，Inspector Range 0–1 是编辑界面约束；从当前 setter 看不限制负数/NaN，输入防护不能假定已经实现。无 `sqrt`；使用 XYZ 非 XZ，因此不同高度会改变结果。

用原创伪代码表达（非直接复制原实现）：

```text
enterSquared ← R²
leaveSquared ← (R × (1 + p))²
limit ← lastVisible ? leaveSquared : enterSquared
for each observerOwned in connection:
    if squaredDistanceXYZ(observerOwned.position, target.position) ≤ limit:
        return Visible
return Invisible
```

### 逐步示例（R=100、p=0.1）

| 距离 m | 先前成员 | 判定 | 结果 |
| ---: | --- | --- | --- |
| 105 | 否 | 105>100 | 不进入 |
| 100 | 否 | 100≤100 | 进入 |
| 105 | 是 | 105≤110 | 保持 |
| 110 | 是 | 110≤110 | 保持 |
| 110.01 | 是 | >110 | 退出 |
| 105 | 否 | >100 | 仍不进入 |
| 99 | 否 | ≤100 | 再进入 |

这是**双阈值二状态**，不是 Inside/Preview/Outside 三状态：100–110 米段只是历史依赖的保留区，不主动预加载。对于玩家拥有两个对象（主角在 x=0、宠物在 x=1000），目标在 x=1000 时同一连接通过，因为存在任一 owned object；不能直接表示两台相机独立可见集合。没有 owned object 则自然返回 false；自有目标、身份验证和强制隐身等其它条件不在这个切片内。

### 登记、更新、查询与集合差分

切片本身不登记目标到空间索引；连接对象集合和目标引用均由外围提供。对象移动只改变 Transform，判定时取最新坐标，没有跨桶维护。对一对目标和连接、拥有对象数 K，最坏 O(K)，最佳 O(1)；额外算法空间 O(1)，单次不构造临时候选集合。若外围穷举 N 目标、M 连接，最坏 O(N×ΣK_i)（平均 K 时 O(NMK)），但没有完整调用方证据故不宣称实际框架每轮必全扫。

原方法只返回 bool，不记录成员、不发进入退出事件。外围应以旧成员和新 bool 做关系变化，差分可表达为 false→true 入、true→false 退、同值不动；这是调用契约的逻辑推导，不是本次源码切片的真实发送函数。定时调度频率、多个条件合并细节、网络包大小不在已验证内容。

## 4 实际验证 / 适配边界

`Docs/LibraryResearch/20261219/AOI-Network-Library-Results.txt` 实际记录 Unity 2022.3.62f3c1 共 14/14 个断言，FishNet/Mirage/Mirror 联合试验：FishNet 在进入后贴边往返 0 次切换；105 米历史成员有关，100/110 米边界 inclusive；观察位置平移改变判定、原地旋转不影响判定；独立连接可以保持独立观察关系。这是模拟连接的真实 Unity Transform 数学测试，未启动实际 Transport/Server 和 Camera 渲染。现仓 `FishNetAoiProbe.cs` 50–85 的独立 Editor 入口在历史报告中未单独执行，本轮只阅读源码和历史日志，未重跑。

它未参与 12 月 21 日 17,689 实体、6 算法动态 CPU 对比；没有可与 Linear/Grid 比较的 ms、GC 數据，不编造排名。AOITest 未把此条件注册到空间候选下拉，因为输入语义是目标 × 网络连接，而不是矩形范围 → 候选实体 ID。

## 5 给 Project3D 的建议与验收项

只借用双阈值思想：在已有被动注册与共享空间候选层后针对每个 observer 独立保留历史状态；Inside、Preview 分别设置进入/退出壳，避免把 Preview 当迟滞保留区。不重新引入网络框架。逻辑数据由服务器准入，客户端以实际相机非抖动视锥、保守实体/FX bounds 和独立资源 lease 决定表现；相机旋转、远端预览、拖动归位是 FishNet 单距离条件没有覆盖的职责。

例：Inside 进入10m/退出10.5m，Preview 进入12m/退出12.5m，优先验证保守视锥覆盖不漏，不直接把圆半径当成倾斜视角。测试边界往返、独立 observer 历史、快速跨界与 retained-set 差集、生命周期退役即时注销，以及资源预取只取租约不创建。上述数值是设计示例，尚未用户批准或实测。

## 6 原始证据索引
- 固定版本元信息：`Assets/AOITest/TestFishNet/README.md`。
- 原始 C#：`Assets/AOITest/TestFishNet/Editor/Vendor/DistanceCondition.cs` 21–57（配置/阈值）、71–104（初始化、查询与类型）。
- 夹具 `Assets/AOITest/TestFishNet/Editor/FishNetShell.cs` 9–44；Probe 31–85。
- [FishNet 官方 DistanceCondition 文档](https://fish-networking.gitbook.io/docs/fishnet-building-blocks/scriptableobjects/observerconditions/distancecondition)（周期性条件、任意 owned object、额外隐藏距离）。
- `Docs/LibraryResearch/20261219/AOI-Network-Library-Results.txt`（联合试验原始文本）；当前原文件 SHA/Blob 见报告首行。
