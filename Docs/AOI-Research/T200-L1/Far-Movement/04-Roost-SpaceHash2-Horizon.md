# 远处动态实体：Roost、SpaceHash2 与 Horizon 分别省哪一步

**结论：远处不是一种更新策略。** 空间索引须让下一位观察者能够发现已移入的实体；精确可见性则只需对可能受影响的观察者计算。三种实现减少的工作不同，本次未测性能、未接入或改动项目。

### 1｜Roost：移动者报一次位置；只叫醒订阅相关格的观察者

单房间 `spatial/interest.go:155–168,317–341`：`MoveSubject(id,to)` 根据源/目标块更新索引和权威点坐标，再取订阅旧格或新格的观察者，按 ID 去重，仅对这些观察者作进入/离开/分带判断。无人订阅两格时，无观察者精判，但这次移动维护仍执行。`spatial/block_index.go:121–154` 同格移动也要查成员、上锁并增加块版本；跨格才把 ID 从旧桶移入新桶。`MoveObserver`/`evaluateObserver`（interest.go:211–229,347–389）会重查旧可见集合，再从新订阅格取去重候选并按距离纳入，防止漏退场或漏新进入。`Flush` 只排好并取走已产生的事件，不是全量重算。

```text
移动事件 → 更新索引和当前点
        → 受影响观察者 = 订阅旧格者 ∪ 订阅新格者
        → 对每个受影响者按其历史和进入/退出半径精判
```

本版本追踪单点；无自动逐帧全员扫描、无静/动两张表或按距离的实体休眠计时器。若宿主每帧对全员调用 MoveSubject，输入仍是 O(N)。多格有体积实体不能原样套用点模型。[项目 API](https://pkg.go.dev/github.com/tjbdwanghaibo/roost-kit@v1.12.6/spatial)｜[实际读取的 Go 模块源码 ZIP](https://proxy.golang.org/github.com/tjbdwanghaibo/roost-kit/@v/v1.12.6.zip)｜[Go 版本校验记录](https://sum.golang.org/lookup/github.com/tjbdwanghaibo/roost-kit@v1.12.6)。版本对应 Git `1fdd9d0a989204039936d59098dc077cfa64c901`；云端独立按 Go 模块算法计算 h1 `7qgypVbeLuewnPl16nJr5N8pzIGU61VrhncDG65hQY0=`，与校验库公开条目一致。没有运行原库。

### 2｜SpaceHash2：局部查桶，不等于增量更新实体

`SpaceHash2.Add` 把 ID 与当前二维点一起写入有界二维格数组；`Clear` 清空整个格数组并回收活跃列表。原类有 Add/Clear 与取桶接口，没有按实体 Move/Remove。未改内部列表的调用方若要保持最新、去重的动态快照，常规做法是清空并重新登记存活点；是否每帧重建由宿主决定。仅在跨格时追加并不正确：同格内走动也改变精确距离，跨格追加还会残留旧记录。`Get` 只枚举查询半径的外接格矩形，随后按点距离筛选，必要时排序。没有远处实体自动降频。这里的 SpaceHash2 是 Leopotam.SpaceHash 的二维类型，不是两个独立库。 [索引写入与清空 L45–65](https://github.com/BoyLei/AOITest-AI/blob/879f3fd12bb7c7b9074576b77b3afa54bb4316eb/Reference/TestSpaceHash2/Upstream/src/hash2.cs#L45-L65)｜[查询 L191–225](https://github.com/BoyLei/AOITest-AI/blob/879f3fd12bb7c7b9074576b77b3afa54bb4316eb/Reference/TestSpaceHash2/Upstream/src/hash2.cs#L191-L225)。

### 3｜Horizon：我们现有适配器省桶写，不省全体遍历

`HorizonGridCandidate.Update` 每次遍历整份 Bounds，逐个计算新旧 XZ 占格范围；范围相同则跳过桶改动，不同仅增删差集。方法最后仍采用更新后的位置数组。查询才是从观察区域相关格拿 ID、去重、按真实 Bounds 精判。单体范围超约束时列入额外精查；查询过大或无法索引时退全扫。因而「格子没变」省的是桶写，不是求旧新格的 CPU，也不是所有方式都按距离更新。上游 WorldGrid 只做几何（CoordAt、CellsInCircle），该全员更新属于 AOITest 适配器；不要把上游地图流送的定时更新误读成实体按距离降频。 [适配器 Update L100–135](https://github.com/BoyLei/AOITest-AI/blob/879f3fd12bb7c7b9074576b77b3afa54bb4316eb/Assets/AOITest/TestHorizon/HorizonGridCandidate.cs#L100-L135)｜[Query L138–199](https://github.com/BoyLei/AOITest-AI/blob/879f3fd12bb7c7b9074576b77b3afa54bb4316eb/Assets/AOITest/TestHorizon/HorizonGridCandidate.cs#L138-L199)｜[上游几何冻结镜像](https://github.com/BoyLei/AOITest-AI/blob/879f3fd12bb7c7b9074576b77b3afa54bb4316eb/Assets/AOITest/TestHorizon/Vendor/WorldGrid.cs#L24-L60)。

### 对 AOITest 的含义（建议，未实现）

如有真实移动事件，先分开统计：①产生/发布坐标的实体数；②做格范围计算、实际写桶的实体数；③旧/新登记格关联的观察者数、真正精判的实体—观察者对。保留远端实体可发现的登记，不因“我看不见它”冻结全世界；多格实体用所有登记格的并集去重，视野刚移到远区要读到最新位置。若采用延迟维护，必须先有保守覆盖或同步失效机制。
