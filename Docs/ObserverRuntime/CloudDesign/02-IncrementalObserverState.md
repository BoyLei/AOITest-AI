# 02 双层观察状态增量：架构、类图、设计/时序
版本：2026-12-22 云端独立方案；基线 e406561。先实现可独立验证的观察状态核心；与已实机验证的七算法、历史 benchmark、精确Query以及资源生产生命周期隔离。暂不改Mac。 
## 1. 职责
第一层是每观察者视域内格集合（Inside、Outer=Inside+Preview）；格坐标以固定世界原点确定，细/粗两层独立编号。第二层是世界索引的格成员 Add/Remove 净差分；真实EntityCatalog位置/尺寸/出生/死亡事件继续全球有效，不因离开视野停止。Fat内移动只修改真实Body并发BodyDirty，不改格成员。观察者长期持有两个命中格计数及历史集合。
```mermaid
flowchart TD
 E[EntityCatalog 权威变更] --> G[IncrementalLooseGridCandidate]
 G --> J[AoiMembershipJournal 净化格成员增删 + BodyDirty]
 J --> F[AoiMembershipFrame 封存]
 C[相机视域投影] --> R[细粗 Inside/Outer格集合]
 F --> O1[AoiObserverHistory 主相机]
 F --> O2[AoiObserverHistory 预览相机]
 R --> O1
 R --> O2
 O1 --> D[最终 ZoneChanges 与 VisibilityChanges]
 O2 --> D2[预览观察者独立结果]
 D --> P[上层租约/预取/显影：本轮不改]
```
## 2. 类型与生命周期
```mermaid
classDiagram
 class ObserverCellKey {
 +int Layer
 +int X
 +int Z
 }
 class ObserverEntityKey {
 +int Slot
 +long Generation
 }
 class AoiMembershipJournal {
 +Add(cell,entity)
 +Remove(cell,entity)
 +MarkBodyDirty(entity)
 +Seal(version) AoiMembershipFrame
 }
 class AoiMembershipFrame {
 +long PreviousVersion
 +long Version
 }
 class AoiObserverHistory {
 -insideCells
 -outerCells
 -insideCounts
 -outerCounts
 -visible
 +Advance(frame,view,bucket,large,precise,predicate)
 +GetZone(entity) int
 +InsideCount(entity) int
 +OuterCount(entity) int
 +IsVisible(entity) bool
 +ZoneChanges
 +VisibilityChanges
 }
 AoiMembershipJournal --> AoiMembershipFrame : 封存一次
 AoiMembershipFrame --> ObserverEntityKey
 AoiMembershipFrame --> ObserverCellKey
 AoiObserverHistory --> AoiMembershipFrame : 多观察者只读
 AoiObserverHistory --> ObserverEntityKey : 生命周期键
 AoiObserverHistory --> ObserverCellKey : 历史格
```
Handle=(slot,generation)，generation来自全局单调EntityId。同槽新生命不是旧实体，旧代退出和新代进入可同帧分别输出。BodyDirty用同一handle。世界销毁时销毁observer实例及journal；多观察者各有状态，不能共享集合/计数；此核心不拥有资源，清理观察者资源由上层按其独立租约执行。
## 3. 一致快照与事务规则
世界逻辑更新先完成，索引处理全部事件后 Seal frame，静态帧也发布空delta。该frame代表 P→V，当前桶只读是V；不允许观察过程中索引继续修改。多个观察者顺序消费同一不可变日志及同一当前桶快照；同一观察者frame只消费一次，P与自己最近版本不连续则明确重建（当前版本全量），旧frame拒绝。索引要在一个逻辑帧聚合多次事件；真实集成时不能早Update先公开中间状态、晚Update再公开同一帧。未消费的观察者不能拖住世界：下一次按当前全量重建；不永远持有历史日志。
每个band独立做 oldSet vs newSet：
- 进入：当前桶成员 +1，不再应用该桶delta。
- 离开：上一版本桶成员 -1；不保留旧桶完整副本时，当前桶成员 -1，加上本frame净Add作为+1、净Remove作为-1（数学式：-old=-new+delta）。
- 保留：只消费本frame该格净delta，不读整桶。
两band的各实体净差分汇总后验证计数非负、Inside<=Outer，最后一次更新；Inside>0则Inside(2)，否则Outer>0则Preview(1)，否则Outside(0)。A从已可见格A移动到已可见格B，如果100%净命中仍为Inside，不发布hide/show。跨层切换靠完整旧格Remove+新格Add，不特殊多算。
```mermaid
sequenceDiagram
 participant W as 世界/索引
 participant J as Journal
 participant O as ObserverHistory
 participant P as 上层发布
 W->>J: Add/Remove/BodyDirty（同帧多次）
 W->>J: Seal(V)
 J-->>O: frame(P,V)
 O->>O: 比较两个band格集合
 O->>W: 仅查询新进/离开格的当前成员
 O->>O: 合并保留格净增删、Large虚拟命中
 O->>O: 校验计数、按代次聚合
 O->>O: 精判只测必要候选
 O-->>P: 每handle最多一次Zone迁移/Visibility迁移
```
## 4. 大对象与巨范围
真实细格/粗格登记按原Fixed world坐标；Large不把巨范围展开成数十亿格。每个观察者对Large的Inside/Outer各缓存一份虚拟命中集合，命中按原 coarse量化范围交集（不是Body精筛）；每band一条虚拟命中，不重复计格。视域coarse量化区间变化时重判当前Large；视域没变只处理变化的Large/跨层/死亡/代次，非Large的BodyDirty不应迫使扫描Large。缓存向核心传两个集合；核心差分始终按旧/新虚拟集合，不冒称此时实际Large适配已落地。任何无法合理枚举格区间或缺失日志都安全回退全量查询/重建并单独计数，不将fallback成绩说成增量。
## 5. 精确视锥
粗模式不调用精确Plane判定，Inside即逻辑可见资格（资源预算仍由上层决定）。精确模式打开/相机世界→相机矩阵或投影变更：重新精判当前去重Inside；相机不变：只测本帧真实BodyDirty且当前Inside，以及新进入Inside和换代的新身份，去重同一个实体。离开Inside直接取消精确资格，不测Plane；格内位置/尺寸变化可改变精确结果，即使格集合完全未变。粗/精切换只影响资格，不改变AOI区带与资源生命周期。真实Bounds与视锥相交不代表无遮挡。
## 6. 验收和计时口径
独立核心观察器 metrics 两band累计 entering/leaving/retained、BucketScans、BucketMemberVisits、RetainedDeltaVisits、TouchedEntities、ExactTests、Rebuilt。静止/空delta且精确相机不变→0 bucket扫描/0成员访问/0精判；观察者换格仅进退格整桶访问；保留格只消耗对应delta。多观察者分别与独立全量oracle对照；含新格出生、离格死亡、Boss多格跨层、同slot换代、负坐标、瞬移、重复净化、摄像机yaw变化同格、bodydirty但不跨格、遗漏frame、两观察者不同节奏。云端实际C#运行（独立纯托管核心，不是Unity实机）。实际索引journal、相机适配、资源层回归和端到端公平性能待下一阶段，不用本核心成绩冒称整个Unity路径。
