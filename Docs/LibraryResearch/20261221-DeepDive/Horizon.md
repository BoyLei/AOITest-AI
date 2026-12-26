# 阿福｜O2.Horizon：地块流送与 WorldGrid AOI 深入调研

2026-12-21 · 作者稿（最终验收状态见 FinalReview-Afei.md）  
基线 AOITest `879f3fd12bb7c7b9074576b77b3afa54bb4316eb`；[上游 O2.Horizon 9b94b4eb532b](https://github.com/OxygenButBeta/O2.Horizon/tree/9b94b4eb532ba4c49a6da0f6071d96f43f283e0e)，MIT（本机保留许可证）。本次源码阅读、历史实测数据复核，不另跑 Unity。

## 1. 架构图：原库管理地块，不管理角色视野

```mermaid
flowchart LR
  S["IStreamSource<br/>位置、速度、半径倍数"] --> Solver["StreamSetSolver.Solve"]
  P["ICellRequestProvider<br/>外部要求地块"] --> Solver
  C["pinned 常驻集合"] --> Solver
  Conf["StreamerConfig"] --> Solver
  G["WorldGrid<br/>圆与预测走廊"] --> Solver
  Solver --> D["desired 请求集合"]
  Solver --> K["keep 保留集合"]
  Solver --> Crit["critical 优先集合"]
  D --> Caller["流送调用者<br/>比较历史、排序并限额"]
  K --> Caller
  Crit --> Caller
  H["既有 loaded 集合"] --> Caller
  Caller --> B["IStreamCellBackend<br/>BeginLoad / BeginUnload"]
```

图中 Solver 及接口为真实代码；“流送调用者”是角色名称，非声称已复核的具体类或执行器。原库输入是观察源的位置／速度，输出**加载、保持、紧急地块坐标集合**；没有 EntityHandle、实体动画特效生命周期、相机视锥、每观察者独立三态。多个 source 是并集，不可直接当多摄像机显影状态。当前 AOITest 只使用 WorldGrid 几何与 CellCoord；完整地块调度并未接入。

## 2. 类图（实类与外层适配）

```mermaid
classDiagram
  class CellCoord {
    +int X
    +int Z
    +Equals(CellCoord)
    +GetHashCode()
    +CompareTo(CellCoord)
  }
  class WorldGrid {
    +float OriginX
    +float OriginZ
    +float CellSize
    +CoordAt(Vector3) CellCoord
    +CellMin(CellCoord) Vector3
    +CellCenter(CellCoord) Vector3
    +CellBounds(CellCoord,float) Bounds
    +DistanceXZ(Vector3,CellCoord) float
    +CellsInCircle(Vector3,float,HashSet)
    +CellsAlongSegment(Vector3,Vector3,float,HashSet)
  }
  class StreamSetSolver {
    +Solve(grid,config,sources,providers,pinned,desired,keep,critical)$
  }
  class StreamerConfig {
    +LoadRadius
    +UnloadRadius
    +CriticalRadius
    +TickInterval
    +LoadBudgetPerPump
    +UnloadBudgetPerPump
    +PredictionPathRadiusFactor
    +LoadingPriority
    +Sanitize(cellSize)
  }
  class IStreamSource {
    <<interface>>
    +IsActive
    +Position
    +Velocity
    +RadiusMultiplier
    +PredictionSeconds
    +IsCritical
  }
  class ICellRequestProvider {
    <<interface>>
    +IsActive
    +CollectRequestedCells(grid,results)
  }
  class IStreamCellBackend {
    <<interface>>
    +KnownCells
    +BeginLoad(cell,completed)
    +BeginUnload(cell,completed)
    +GetLoadedRoots(cell)
  }
  class IAoiMovingCandidate {
    <<interface>>
    +Update(Bounds[])
  }
  class HorizonGridCandidate {
    -WorldGrid world
    -Dictionary buckets
    -HashSet candidates
    -List unindexed
    -Bounds[] bodies
    -int[] seen
    -int stamp
    +Build(Bounds[])
    +Update(Bounds[])
    +Query(Bounds,List)
    -TryGetRange()
    -ChangeCells()
  }
  WorldGrid --> CellCoord
  StreamSetSolver --> WorldGrid
  StreamSetSolver --> StreamerConfig
  StreamSetSolver --> IStreamSource
  StreamSetSolver --> ICellRequestProvider
  HorizonGridCandidate ..|> IAoiMovingCandidate
  HorizonGridCandidate --> WorldGrid
  HorizonGridCandidate --> CellCoord
```

Solver 不持有 Backend、历史或任何异步任务；Backend 接口独立。两种使用路径共享的只有 WorldGrid。

## 3. 底层算法逐步说明

### 3.1 格子定位、哈希和圆形相交

`WorldGrid.CoordAt` （Vendor/WorldGrid.cs:24–26）计算：

```text
gx = floor((worldX - originX) / cellSize)
gz = floor((worldZ - originZ) / cellSize)
```

因此 8m 格下 x=-0.1 落格 -1 而不是 0。CellCoord 的相等判定是 X、Z 都相等；组合哈希 `unchecked(X*73856093 ^ Z*19349663)`，哈希碰撞仍由相等比较区分（CellCoord.cs:17–30）。Grid 不持有对象或空间桶，只提供数学方法。

`DistanceXZ`（WorldGrid.cs:38–44）计算点到**格矩形**最近距离：若点落在格内 dx=dz=0，否则按各轴夹到矩形后以欧氏距离求长；不是格中心距离。这是避免漏掉圆边缘的关键。CellsInCircle（46–60）先用圆的外接方形求格范围，再各扩 1 格遍历，最近距离 <= radius 才登记 HashSet。一格若仅与圆相切也算命中。radius<=0 直接返回而不清空调用者集合；多次调用可并集。

示例：cellSize=8、origin=(0,0)、圆心(7,4)、半径2。格(0,0)含圆心，格(1,0)左边 x=8、最近距离1，也被选；格(0,1)最近 z=8、距离4，不选。圆心移到(8.1,4)时，两格仍相交，与“跨过格线就隐藏玩家”完全不同。

`CellsAlongSegment`（62–72）每隔不大于 CellSize/2 的步长在预测线段上调用 CellsInCircle，中间圆并集。它是**采样近似**走廊而不是数学上连续精确胶囊；对严格不漏的 AOI 预测必须验证或采用精确线段-格距离。

### 3.2 原库 Solver 的 desired/keep 滞回

`StreamerConfig` 中缺省 LoadRadius=300、UnloadRadius=450、CriticalRadius=110、TickInterval=.25s、Load/UnloadBudgetPerPump=1、PredictionPathRadiusFactor=.75；Sanitize 保证 UnloadRadius >= LoadRadius+半格，CriticalRadius<=LoadRadius（L9–24）。属性 Min 是 Inspector 约束，不可代替运行期校验。

```mermaid
flowchart TD
  A["Solve：清空三集合"] --> B{"每个 source 是否 active"}
  B -->|有效| C["加 LoadRadius * max(.1,mult) 到 desired"]
  C --> D["加 UnloadRadius * mult 到 keep"]
  D --> E{"IsCritical?"}
  E -->|是| F["加 CriticalRadius 到 critical<br/>未乘 mult"]
  E -->|否| G{"XZ速度 > 1 且 PredictionSeconds > 0"}
  F --> G
  G -->|是| H["预测 pos + vel * seconds<br/>采样走廊入 desired、较宽走廊入 keep"]
  G -->|否| I["下一 source"]
  H --> I
  B -->|跳过| I
  I --> J["所有 source 处理后<br/>active provider、pinned 加入 desired"]
  J --> K["keep = keep ∪ desired"]
  K --> L["返回 3 个集合；不执行 I/O"]
```

调用方才承担真正滞回（示意）：

```text
start-load = desired - 已加载及在途
retain = 已加载 ∩ keep
start-unload = 已加载 - keep
```

例如简化 cellSize=8、load=10、unload=14。已加载的地块最近距离在 9.9→10.1→9.9m 时会持续保留；未加载的地块只有再次入 desired 才开始加载，出了 keep 才释放。不要为经过每条格线重复创建；不要把“keep 中但从未加载”的地块误当作必须加载。这是**加载滞回**，并非实际摄像机内/预览/外三级显示；资源的卸载预算与异步回调由外部执行层负责。

### 3.3 AOITest 适配路径（与上游区别）

```mermaid
flowchart TD
  A["Build: 克隆所有 Bounds、按覆盖格加入 ID"] --> B["固定实体序列的 Update"]
  B --> C{"旧/新格范围相等且均可索引?"}
  C -->|是| D["不搬桶，换 Bounds 快照"]
  C -->|否| E["移旧独占格、加新独占格<br/>迁移 unindexed"]
  D --> Q["Query 矩形 Bounds"]
  E --> Q
  Q --> F{"边界不合法或外接圆半径 >256?"}
  F -->|是| L["全量 Bounds.Intersects"]
  F -->|否| H["WorldGrid.CellsInCircle"]
  H --> I["读取 XZ 桶、seen+stamp 去重"]
  I --> J["3D Bounds.Intersects 精筛"]
  J --> K["补扫 unindexed 的真实 Bounds"]
  K --> R["返回候选 ID，外部再分类及租约"]
  L --> R
```

- **实体表**：`Bounds[] bodies`；ID 就是固定数组下标。8m 网格，world origin zero；buckets=Dictionary<CellCoord,List<int>>，单实体 AABB 从 min 到 max 的闭区间格全部登记；大于1024格或坐标/extent超约束的实体走 unindexed（HorizonGridCandidate.cs:14–24、29–65）。
- **更新**：遍历 N 个实体，比较两份 Bounds 的占格范围。格区间未变直接 continue，改变时逐格执行排除 old/new 交集，仅移加差集；最后直接 `bodies=updated`，所以外部快照必须在更新间稳定，不能继续原地修改同数组（:67–136；IAoiMovingCandidate.cs:5–10）。没有按“真实发生移动的 ID”传入脏队列；10%与100%移动均遍历全部 N。
- **去重**：一个对象可能入许多格；对象首次遇到置 `seen[id]=stamp`，避免重复精筛。stamp 达 int.MaxValue 时清数组再开始（:162–190）。Query 参数为 3D AABB 但采用 XZ 外接圆粗筛；半径 sqrt(ex²+ez²)+2m（CellSize/4）；最终 Bounds.Intersects 精筛所有三维轴，不能以候选格内即“视野可见”。超大对象补扫、查询太大回退线扫（:138–205）。
- **边界**：闭区间 max 刚好在格边界可额外入邻格，是保守行为。举例 AABB x=[7.8,8.2]、z=[1,2] 入 (0,0)/(1,0)；移到 x=[8.2,8.6] 时只从(0,0)删，不从(1,0)重复删建。
- **性能细节**：List.Remove(id) 线性查找、移尾段；空桶不移除，长期漫游地图会残留空 List，尚未验证内存增长。每次 Update 做两次占格换算，即使同格也有开销。当前 adapter 并非生产级可独立增删实体的桥接器。
- **风险**：IndexLimit=1e6 对 center/extents做界限判断，非法或大范围走补扫；库并不定义 NaN、无穷或不稳定输入的业务语义。生产接入先校验逻辑 Bounds；对超大地图须实测。独立观察者共享索引但不共享三态/租约；camera 旋转改变视锥，不应该从位置圆本身推断可见。

## 4. 复杂度与对比

令 N=实体数，B=累计登记格引用总数，G=圆外接矩形扩展覆盖格数，K=实际命中格桶累计引用次数（可能重复），U=unindexed 数量，D=新旧占格范围扫描总数。复杂度为算法推导，哈希操作假设平均 O(1)，不代表硬实时：

| 操作 | 时间 | 解释 |
|---|---|---|
| 原库 CoordAt/DistanceXZ | O(1) | 坐标/夹取 |
| 原库 CellsInCircle | O(G) | G 约随 (r/cellSize)^2 增长 |
| CellsAlongSegment | O((1+长度/半格)*G) | 多次圆扫描、HashSet 合并 |
| 原库 Solve | O(各 source/预测扫描 + provider 自身代价 + pinned + desired并集) | 不包含后端 |
| AOITest Build | O(N+B) | 分配快照/seen、桶与引用 |
| AOITest Update | O(N+D+删除在桶内线性成本) | 每次遍历 N，跳交集仍要迭代；unindexed Remove 也线性 |
| AOITest Query | O(G+K+U) | seen 去重；大查询回退 O(N)，stamp 极少清零 O(N) |
| AOITest 空间 | O(N+B+格桶数+G) | 包含空桶；容量留存可能增加 |

## 5. 真实验证与量化结论

两个完全不同的测试：

1. **原始 Solver** 历史隔离 Unity 2022.3.62f3c1：21/21 断言通过。地块边界反复切换 5→3（外部 loaded 历史参与），平移通过，多 source 并集通过。没有 Addressables、场景实际加载、旋转裁剪、GPU（`TestHorizon/UpstreamSolverUnityEvidence.txt`；隔离项目 `Assets/Editor/HorizonCameraProbe.cs`）。这不是完整上游流送性能验证。
2. **AOITest WorldGrid adapter** Mac M1 Pro / Metal、Unity 2022.3.62f3c1 Editor，17,689逻辑实体，圆形内10m/缓冲2m/创建30m，GameObject；每组180采样、30预热，100%移动三轮、10%/0%各一轮。统一 oracle 核对候选 ID、分区、租约，六算法共5,400帧全通过。Horizon 自身900帧（180+180+540）。不是完整项目 Player 或手机性能。

| 移动率 | Index Update 均值 ms | Query均值 ms | Mark+Classify 均值 ms | Core均值 ms | P95/P99 ms |
|---|---:|---:|---:|---:|---:|
|0%|0|0.140|0.036|0.175|0.193 / 0.210|
|10%|4.144|0.152|0.034|4.329|4.433 / 4.572|
|100%|4.204|0.145|0.034|4.384|4.568 / 4.709|

Core 各帧相加后统计（舍入不保证各小项之和相等）。100%移动时 Linear 0.623ms，fixed-grid 1.745ms；Horizon 本适配器维护成本高，不能因短 Query 就宣称整体最快。GC frame KiB 18.5/19.2/19.2，含 Editor/测试架构，非算法独占。不可据此否定完整 Horizon 地块流送系统，二者测试对象不一样。

**建议**：Project3D 实体首版先用既有 Linear 数据路径，静态地图可另用网格。借鉴 Horizon 的 desired/keep/critical、预测路径和加载/卸载预算思想，设计每个实际观察域独立状态；异步资源归还、冷记录、遮挡和相机 bounds 精判由表现层独立管理。若要引入增量索引，再测脏 ID、跨格差分、稠密桶迭代与设备 Player/IL2CPP；不照搬每帧全量重算。

## 6. 源码和证据索引

- [上游固定版本](https://github.com/OxygenButBeta/O2.Horizon/tree/9b94b4eb532ba4c49a6da0f6071d96f43f283e0e)。当前项目冻结镜像 `Assets/AOITest/TestHorizon/Vendor/CellCoord.cs:6–32`、`WorldGrid.cs:6–72`，许可 Vendor/LICENSE.md。
- 历史隔离项目（本机）`/Users/dl/Code/AOI-Camera-Library-Validation-20261219/Assets/ThirdParty/O2.Horizon/Runtime/`：`StreamSetSolver.cs:8–58`、`StreamInterfaces.cs:7–37`、`StreamerConfig.cs:9–24`；本次重读这些真实冻结文件，未将未复核完整后台描述为测试通过。
- 本地 AOITest `Assets/AOITest/TestHorizon/HorizonGridCandidate.cs:14–206`、`Core/IAoiMovingCandidate.cs:5–10`、`Core/SelectedAoi.cs:69–121`；
- `Docs/LibraryResearch/20261219/AOI-Horizon-Solver-Results.txt`、`Assets/AOITest/TestHorizon/UpstreamSolverUnityEvidence.txt`；`Artifacts/MovingAoiBenchmark-20261221/PerformanceReport.md:5–44,53–75`、CombinedSamples.csv、MetricSummary.csv。
- 尚未验证：全库运营、Addressables和场景实际加载、实际 MMO 摄像机 yaw/远端观察域独立性能、Player IL2CPP、目标设备内存/热路径。初稿不算已验收。
