# KBEngine：多轴有序链表与内外 RangeTrigger
**旺财｜2026-12-21｜作者稿（最终验收状态见 FinalReview-Afei.md）。** 证据为 [固定上游提交 7d379b9f943d2731b09c45398855f98efe74d046](https://github.com/kbengine/kbengine/tree/7d379b9f943d2731b09c45398855f98efe74d046)，GitHub fetch_file base64 获取原始字节后按行核读。witness.cpp blob=bd3bf40151a3f08f8479144bcb28be773c3897e4 与历史记录一致。项目 AOITest HEAD879f3fd，仅 `Reference/TestKBEngine/README.md` 的原始证据说明。YOLO 自定义许可；不复制第三方源码和不作商用授权假设。这是服务端网络复制兴趣管理，未原生/Unity 运行。
## 1. 架构图：点穿过区间边界才产生兴趣事件
```mermaid
flowchart LR
    E["CellApp Entity / EntityCoordinateNode"] --> C["CoordinateSystem：按 X / 可选Y / Z 维护有序链"]
    W["Witness：Observer"] --> V1["内 ViewTrigger R"]
    W --> V2["外 ViewTrigger R+Hyst"]
    V1 --> T["RangeTriggerNode：正负端点"]
    V2 --> T
    T --> C
    C --> P["相邻节点交换 / onNodePassX,Y,Z"]
    P --> T
    T --> R["RangeTrigger：前后多轴范围判定"]
    R --> W
    W --> S["viewEntities list + id map / pending flags"]
    S --> N["Witness.update：向客户端复制/删除/更新"]
```
不是网格、八叉树、圆形范围。实体坐标节点和触发范围两个端点参与同一坐标轴的有序链。每个轴有前后指针，X、Z 常规，Y 可选（CoordinateSystem::hasY 默认 false）。触发边界节点源于 observer 的坐标节点，偏移为正负 range_xz / range_y，对象越过端点后通过所有启用轴的布尔条件决定范围进入或退出，故是轴对齐盒（平面下为 XZ 矩形）。`setViewRadius` 名称中虽有 Radius，但不保证圆。
## 2. 类图：真实类型、字段及方法
```mermaid
classDiagram
    class CoordinateSystem {
      +bool hasY
      +insert(CoordinateNode*)
      +remove(CoordinateNode*)
      +update(CoordinateNode*)
      +moveNodeX()
      +moveNodeY()
      +moveNodeZ()
    }
    class CoordinateNode {
      -CoordinateNode* pPrevX_
      -CoordinateNode* pNextX_
      -CoordinateNode* pPrevY_
      -CoordinateNode* pNextY_
      -CoordinateNode* pPrevZ_
      -CoordinateNode* pNextZ_
      +update()
    }
    class EntityCoordinateNode
    class RangeTriggerNode {
      -float range_xz_
      -float range_y_
      -float old_range_xz_
      -float old_range_y_
      -RangeTrigger* pRangeTrigger_
      +xx() float
      +yy() float
      +zz() float
      +onNodePassX()
      +onNodePassY()
      +onNodePassZ()
    }
    class RangeTrigger {
      +install()
      +reinstall()
      +uninstall()
      +update(xz,y)
      +onNodePassX()
      +onNodePassY()
      +onNodePassZ()
    }
    class ViewTrigger {
      -Witness* pWitness_
      +onEnter(CoordinateNode*)
      +onLeave(CoordinateNode*)
    }
    class Witness {
      -Entity* pEntity_
      -float viewRadius_
      -float viewHysteresisArea_
      -ViewTrigger* pViewTrigger_
      -ViewTrigger* pViewHysteresisAreaTrigger_
      -list~EntityRef*~ viewEntities_
      -map~ENTITY_ID,EntityRef*~ viewEntities_map_
      -uint16 clientViewSize_
      +setViewRadius(radius,hyst)
      +onEnterView(trigger,entity)
      +onLeaveView(trigger,entity)
      +update()
    }
    class EntityRef
    CoordinateNode <|-- RangeTriggerNode
    CoordinateNode <|-- EntityCoordinateNode
    CoordinateSystem --> CoordinateNode
    RangeTrigger "1" --> "2" RangeTriggerNode : positive/negative
    RangeTrigger <|-- ViewTrigger
    Witness --> ViewTrigger : inner and outer
    ViewTrigger --> Witness : callback
    Witness --> EntityRef : pooled refs
```
（访问标记用于解释职责；具体声明详见源文件，不将图当 ABI）。Witness 有 `std::list<EntityRef*>` 顺序更新与 `std::map<ENTITY_ID,EntityRef*>` 按 ID 去重，EntityRef 池取/回收。ViewTrigger 拒绝非实体节点、`pScriptModule()->hasClient()` 返回 false（没有客户端侧脚本定义，并非模块指针不存在）的实体；仅合格 entity 转发 Witness。
## 3. 核心设计流程
```mermaid
flowchart TD
    A["实体或范围端点坐标变化"] --> B["CoordinateSystem.update：轴顺序X/Y/Z"]
    B --> C["按轴逐相邻节点重新挂接和通知 crossing"]
    C --> D["RangeTrigger 比较旧/新多轴是否在盒内"]
    D -->|范围未变| Stop["不发事件"]
    D -->|进入| E{"是外延触发器？"}
    E -->|是| Stop
    E -->|否| F["Witness.onEnterView：查ID map"]
    F --> G["处理新纪录或离开pending后再进入"]
    D -->|退出| H{"有外延且不是外延触发器？"}
    H -->|是| Stop
    H -->|否| I["Witness.onLeaveView：标记 Leave Pending"]
    G --> U["Witness.update"]
    I --> U
    U -->|Enter Pending| V["发送初始化数据与EnterWorld / NORMAL"]
    U -->|Leave Pending| X["必要时送LeaveWorld，删除并归还EntityRef"]
    U -->|其他| Y["普通同步"]
```
CoordinateSystem.update 按 X、Y(如果启用)、Z 移动过相邻点；坐标相同仍考虑正负边界 flags 排序。RangeTrigger.install 创建两端点，初始化旧位置 +/-FLT_MAX 并更新，之后按实际范围移动；节点坐标为 origin + signed extent。RangeTrigger onNodePassX/Y/Z 使用以前和现在的轴范围组合，抑制跨多轴重复触发（例如 X 分支如 Z 进出变化则返回，由其他轴处理）；多轴同时移动/移除等号行为仍需原生回归确认。
Witness 内部 `setViewRadius` 在 coordinate_system 关闭时返回；内半径正且存在实体才安装或更新 trigger；外延>0.01 时另建/更新更大的 trigger，外延缩小到近零时若已有触发器，仍更新其范围而非直接毁掉。压缩相对位置同步开启且范围总和>512时，代码将 R 设507、H设5，显示网络协议约束。进入外盒本身不产生观察关系；退出内盒且仍存在外触发器也不产生退出，外触发器退出才处理。具体示例 observer=(0,0)，R=10 H=2；目标 (9,9) 可落在内盒，即便欧氏距离12.73>10，证明不能按圆解释。目标 x=9→11→9→11→13（z=0），已有可见关系保持到13才离开。
```text
# 解释性伪码（不复刻源码）
crossedAxisBoundary(node):
  if insideAllEnabledAxes(old) == insideAllEnabledAxes(now): return
  if entered and trigger is inner: witnessEnter(node)
  if left and (outer exists ? trigger is outer : trigger is inner): witnessLeave(node)
```
进入/离开与网络传输并非同一时刻：_onLeaveView 设置 LEAVE_CLIENT_PENDING、清 ENTER_CLIENT_PENDING、解除 witnessed 并置实体引用 null；update 遇 enter pending 找回实体，发送初始化后 NORMAL，leave pending 则仅原先 NORMAL 时发客户端离开，最后从 map/list 删除归还。若在 pending leave 后重新进入且原 NORMAL，实际 onEnterView 可能当场发送 LeaveWorld optimized 再重新进入 pending（L382–415）；不可把 KBEngine 说成像 Roost 那样任意多次跨界都只发净变化。内外防抖只减少落在缓冲区时的切换，不能承诺越过外边界后再快速回来无消息。
## 4. 工作量与适配建议
令节点数 N（含范围端点），单实体移动跨过 Cx,Cy,Cz 邻居，轴排序局部移动工作量约 O(Cx+Cy+Cz) 加触发回调；大瞬移、拥挤或观察范围更新可跨过 O(N) 节点，观察者移动还更新其触发边界，多个观察者密集时别把成本描述为常数。Map 查找通常 O(log V)，list 遍历 O(V)，pending 进入后寻找/更新 alias 等可能有额外扫描；V 为观察者可见数量。双触发器意味着每观察者至多四个范围端点（内2、外2，计共享轴上的同一节点），非零成本。无目标平台 CPU、GC、内存对比数据。
本地历史 V8 谓词复刻 3次 vs 单阈值7次（`Reference/TestKBEngine/README.md`），**只验证模型，不是 KBEngine 自身运行**。本次真实上游源码静态查阅，未用本机装 C++ 工具、未编原库、不参与六算法排名。客户端值得参考被动 crossing 与内外阈值、生命周期 pending fences；不要直接移植网络复制范围及 512 限制到独立相机 AOI。摄像机旋转、倾斜、Bounds 和预加载仍由客户端独立决策。建议在合成负坐标、同坐标边界、跨多轴与瞬移、销毁重入、观察域关闭、内外阈值改变场景测后再评估。
## 5. 源码定位（固定提交）
- [witness.cpp L277–353](https://github.com/kbengine/kbengine/blob/7d379b9f943d2731b09c45398855f98efe74d046/kbe/src/server/cellapp/witness.cpp#L277-L353) 范围安装、更新及协议限制；[L356–471](https://github.com/kbengine/kbengine/blob/7d379b9f943d2731b09c45398855f98efe74d046/kbe/src/server/cellapp/witness.cpp#L356-L471) 双阈值与pending；[L736–850](https://github.com/kbengine/kbengine/blob/7d379b9f943d2731b09c45398855f98efe74d046/kbe/src/server/cellapp/witness.cpp#L736-L850) 网络提交。
- [witness.h L61–65、L189–207](https://github.com/kbengine/kbengine/blob/7d379b9f943d2731b09c45398855f98efe74d046/kbe/src/server/cellapp/witness.h#L189-L207) 数据类型；[view_trigger.h L12–28](https://github.com/kbengine/kbengine/blob/7d379b9f943d2731b09c45398855f98efe74d046/kbe/src/server/cellapp/view_trigger.h#L12-L28)；[view_trigger.cpp L15–52](https://github.com/kbengine/kbengine/blob/7d379b9f943d2731b09c45398855f98efe74d046/kbe/src/server/cellapp/view_trigger.cpp#L15-L52)。
- [range_trigger.cpp L40–120](https://github.com/kbengine/kbengine/blob/7d379b9f943d2731b09c45398855f98efe74d046/kbe/src/server/cellapp/range_trigger.cpp#L40-L120) 端点安装；[L123–263](https://github.com/kbengine/kbengine/blob/7d379b9f943d2731b09c45398855f98efe74d046/kbe/src/server/cellapp/range_trigger.cpp#L123-L263) 多轴交叉判断。
- [range_trigger_node.cpp L16–41、L76–137](https://github.com/kbengine/kbengine/blob/7d379b9f943d2731b09c45398855f98efe74d046/kbe/src/server/cellapp/range_trigger_node.cpp#L76-L137)；[coordinate_node.h L143–148](https://github.com/kbengine/kbengine/blob/7d379b9f943d2731b09c45398855f98efe74d046/kbe/src/server/cellapp/coordinate_node.h#L143-L148)。
- [coordinate_system.cpp L264–537](https://github.com/kbengine/kbengine/blob/7d379b9f943d2731b09c45398855f98efe74d046/kbe/src/server/cellapp/coordinate_system.cpp#L264-L537) 轴链换位及穿越通知；[L540–624](https://github.com/kbengine/kbengine/blob/7d379b9f943d2731b09c45398855f98efe74d046/kbe/src/server/cellapp/coordinate_system.cpp#L540-L624) 三轴更新。
