# Roost / roost-kit spatial：增量网格、滞回与跨房间合并
**作者：旺财｜2026-12-21｜作者稿（最终验收状态见 FinalReview-Afei.md）。** 对照本地 AOITest HEAD `879f3fd12bb7c7b9074576b77b3afa54bb4316eb`。这不是 Unity 排名候选：原库为 Go 二维整数空间，只有版本化公开 API、未取得实现。
## 1. 证据边界
[Go Packages v1.12.6 文档](https://pkg.go.dev/github.com/tjbdwanghaibo/roost-kit@v1.12.6/spatial) 显示版本 v1.12.6（2026-09-06），MIT。API 页 l.227–229 介绍作用域、l.355–426 介绍 BlockIndex、l.468–530 介绍 InterestCluster、l.531–636 介绍 InterestConfig/Event/Manager、l.642–677 介绍 Point/Rect/RoomID。文档提供源码文件名 `spatial/block_index.go`、`geometry.go`、`interest.go`、`interest_cluster.go`。本次 GitHub API 针对 v1.12.6 上述 index/interest/cluster 三文件均 404；与本地 `Assets/AOITest/TestRoost/README.md` 的既往下载失败一致。不能证明仓库不存在，只能证明未取到源；下面三图是**公开 API/契约图，不是私有类实现图**，行号为 API 文档行而非源代码。未下载原始源码、未跑 Go、未跑 Unity，无性能数值。
## 2. 架构图：先找到 ID，再判断观察关系
```mermaid
flowchart LR
    Caller["调用方：对象数据与坐标"] --> Manager["InterestManager：单房间兴趣层"]
    Config["InterestConfig：Enter / Leave / Bands / Cap"] --> Manager
    Manager --> Index["BlockIndex：ID分区索引"]
    Index --> Candidates["相交格候选 ID（超集）"]
    Candidates --> Manager
    Manager --> Events["Flush：可见变化事件"]
    Events --> Caller
    Cluster["InterestCluster：同进程跨房间"] --> Manager
    Cluster --> Net["跨房间净变化 Flush"]
```
BlockIndex 只维护 ID 与分区/版本，业务对象留在调用方；不能把 QueryRadius 当圆形精判。查询返回与圆的外接矩形相交的格中的 ID；实际距离需精判，`WithinDistance` 文档声称规避 int64 坐标极值溢出。Room 内兴趣层管理观察者/被观察者关系，外部调用方处理渲染、对象创建、资源及网络，库不具备三维摄像机方向或视锥。
## 3. 类型图：仅公开成员，私有存储未知
```mermaid
classDiagram
    class Point {
      +int64 X
      +int64 Y
    }
    class Rect {
      +Point Min
      +Point Max
      +Contains(Point) bool
      +Empty() bool
    }
    class BlockIndex {
      +Add(id,point) bool
      +Remove(id,point) bool
      +Move(id,from,to) bool
      +QueryRadius(center,radius) ids
      +QueryRect(rect) ids
      +BlockVersions(blocks) versions
    }
    class InterestConfig {
      +Rect Bounds
      +int64 BlockSize
      +int64 EnterRadius
      +int64 LeaveRadius
      +int64[] Bands
      +int MaxVisible
    }
    class InterestManager {
      +AddObserver(id,at) error
      +AddSubject(id,at) error
      +MoveObserver(id,to) error
      +MoveSubject(id,to) error
      +RemoveObserver(id) error
      +RemoveSubject(id) error
      +Visible(observer) ids
      +Flush() events
    }
    class InterestEvent {
      +int64 Observer
      +int64 Subject
      +InterestEventKind Kind
      +int Band
    }
    class InterestCluster {
      +AddRoom(id,bounds) error
      +MoveObserver(id,to) error
      +MoveSubject(id,to) error
      +Visible(observer) ids
      +Flush() events
    }
    Rect --> Point
    InterestConfig --> Rect
    BlockIndex ..> Rect
    BlockIndex ..> Point
    InterestManager ..> InterestConfig
    InterestManager ..> BlockIndex : documented dependency
    InterestManager ..> InterestEvent
    InterestCluster ..> InterestManager : per-room contract
    InterestCluster ..> InterestEvent
```
Rect 是 Min 包含/Max 排除的半开矩形。BlockIndex 文档限定 MaxBlockCount=2^20（防过量锁分配），它是并发安全，而 InterestManager 由一个 scene handler 串行调用，不可并发使用。InterestCluster 文档说对并行房间加一把全局 mutex；不假定锁分片数量/具体字段、容器或可见集合内存布局。ID=0 的 Subject 拒绝登记，ID 可同时是 Observer 与 Subject，但不自观测。
## 4. 设计流程与算法示例
```mermaid
flowchart TD
    M["MoveSubject / MoveObserver"] --> Q{"操作对象"}
    Q -->|Subject| S["重建该 ID 的索引位置 / 旧新邻域并集"]
    Q -->|Observer| O["更新覆盖格订阅 / 重判可见集"]
    S --> C["按关系重新计算距离"]
    O --> C
    C --> K{"此前可见？"}
    K -->|否| E{"满足 EnterRadius 与 cap？"}
    K -->|是| L{"超出 LeaveRadius？"}
    E -->|是| En["Enter"]
    E -->|否| U["无事件"]
    L -->|是| Le["Leave"]
    L -->|否| B{"距离 band 变化？"}
    B -->|是| BC["BandChanged"]
    B -->|否| U
    En --> F["积累事件 / Flush"]
    Le --> F
    BC --> F
```
这是契约推导流程不是源码逐指令复刻。观察者覆盖 LeaveRadius 对应格，以便旧关系仍能被重新判；Subject 移动只重查旧新邻域，防瞬移漏退。Observer 移动重评其全部可见集，并需在新邻域发现进入对象。示例取格宽 4，Enter=10 / Leave=12，观察者 x=0，Subject 依次 x=9,11,10,12,13,11,9：从不可见起始，9 进，直到 13 才出，11 仍外，9 再进，总 3 次；等号处应以实际实现核验（示例采用 <= 策略）。对比单阈值10，按 <= 得 5 次（9入、11出、10入、12出、9入）。该示例只是算法演绎，不是库实测。Leave 事件的 Band=-1；RemoveObserver / RemoveSubject 都会对受影响的现有关系发送 Leave。距离 band 使用第一个覆盖距离的边缘，越末档则 band=len(Bands)；没有 band 时为 0。可见数上限正值开启，新对象更近时文档说明可淘汰最远；空位不一定马上填补曾被拒对象（下一次对象运动才重新竞争）；不能把 cap 当作全时刻精确最近 K。
```text
# 解释版，非上游源码；忽略容量控制和 LOD
old = wasVisible(observer, subject)
radius = old ? leave : enter
now = withinDistance(posO, posS, radius)
if not old and now: emit Enter
else if old and not now: emit Leave
else if now and band changed: emit BandChanged
```
InterestManager.Flush 输出积累的事件，按 Observer/Subject 排序，同一 pair 按发生先后；与 InterestCluster.Flush 只发与“上次已发状态”相比的净变化不同。跨房间共享平面，但不等于跨进程：Observer 的 leave 包围盒跨界则镜像登记相邻房间；Subject 先进目标房再离开旧房；room→band 表汇总成 pair 的净状态，避免跨房间瞬间消失再出现。新增房间需给既有观察者补镜像，防静止观察者漏查。
## 5. 复杂度及可用性
令覆盖格数 B、候选 ID 数 K、受影响 Observer 数 Q、原可见 M、事件数 E：几何粗筛工作量模型约 B+K，重算约 Q 或 K+M 个关系；排队/排序可能与 E 有关，但真实索引容器、排序/分配策略不公开，不能宣称准确 Big-O、常数或 GC。密集格、巨半径、观察者高度重叠、快速迁移均会放大工作量。跨房间总锁还可能串行化独立场景。上述没有计时证据。
## 6. Project3D 借鉴与不足
- 可以借鉴被动更新、旧新邻域差集、独立 Enter/Leave 阈值、跨房间先建后拆与净变化。
- 不应用二维圆代替实际相机：Unity 的 XZ 粗选 + 三维保守对象 Bounds 精判另做；预览区资源预取、主/预览观察域租约、FX owner 生命周期自行维护。
- 先不引入 Go 原库：缺少原始源码和真实目标平台运行验证，现行 Unity AOITest 六算法报告不包含 Roost，不得据其文档声称更快。
- 后续若源码可取：核实同格移动版本变更、负坐标/极值、重复 ID、等号、cap 空位恢复、瞬移、重新登记、事件顺序、跨房间 band 冲突和锁争用；先用合成数据测试再与已验 Linear/网格同口径实测。
