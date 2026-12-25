# A24 公共宿主外观接口契约（Integration/PublicFacade）

本文件记录 A24 对外接口与关键定案；实现位于同目录 `PublicAoiWorld.cs`、`PublicFacadeTypes.cs`、`PublicFacadeHostExtensions.cs`、`PublicFacadeBatch.cs` 与 `WorldSpatial.A24.csproj`。

### FishMMO 单次预约时域

公开世界启用预测时，每次证明的有效时域最多为 2,147,483,647 tick（默认每秒 1,000 tick，约 24.86 天）。配置与运动计划可以更长。单次有效期限还受各区期限、计划余期、触边和现有预约约束。短预约按实际期限触发，长计划可能在计划结束前按证明期限复查并重新预约。宿主推进到预约刻或越过该刻才处理有效票，不把绝对时刻直接截断为短期限。关闭预测不受此上限约束。独立 DeadlineAoiHost 的原调度方式不变。

## 1. 复用 A23 活世界与工程边界

- `WorldSpatial.A24.csproj` 以源链接（Link）方式编译同一份 `../Deadline/DeadlineHostTypes.cs`、`DeadlineAoiHost.cs`、`DeadlineLayerPrecision.cs`，并加入 A24 专属 `PublicFacadeBatch.cs`；因此公共外观与 A23 是同一个 `DeadlineAoiHost` 活世界、同一真实 A03/A08/A10/A11/A12/A13/A14/A15/A18 流水线与同一真实 FishMMO provider 接线，不另建简化门面、影子真值或绕过内部桶。
- A24 只在同程序集内用 `partial class DeadlineAoiHost` 扩展文件补齐外部能力（批事务、预留句柄/观察者、密集行、业务 ID 反查、朝向/体型/失效、观察者移除与批量读、统一层标签精判覆盖）；A23 工程保留低层模块即时入口（`Add/Remove/SetPosition/SetMotion/Tick` 等）供 A23 自测与独立测试使用，其中 `Tick` 的时钟驱动发布已收敛为至多一次。
- A24 引用真实 Contracts、A02、A04 Static、A03、A07、A08、A10、A11、A12、A13、A14、A15、A16、A18、A20；无第三方新依赖。
- 共享底层模块补充（不改变模块即时 API 语义）：A01 `EntityHandleStore` 支持批内多次创建/移除/行重映射的工作层与代次退休；A03 `MovementInputStore` 支持事务模式下的数据提交/预留创建；A04 `StaticSpatialIndex` 增加暂存导入/卸载与一次提交；A13 增加预留观察者句柄；A18 `SpatialPublication` 增加空版本发布与最近净差。

## 2. 公共入口与 A00 延迟发布（本次定案）

`PublicAoiWorld(WorldSession owner, DeadlineProviderKind provider, DeadlineHostOptions hostOptions = null, int staticMaxBucketCells = 32)` 实现 `IAoiWorld` 与 `IDisposable`。D01：当前实际 provider 仅支持 `FishMMO = 1`，旧编号0及未知值明确拒绝；不再链接自研参考调度源码。历史 M1 研究源码和旧测试证据保留，现行驱动及研究口径迁移由 D03 单独完成。**所有外部写先进入待提交批，读只看到最近完整已发布版本，只有有效 `Tick` 才把本批输入、静态暂存与到期处理合并提交为一个完整版本（版本增量 0 或 1）。**

### 2.1 写入 API 受理与可见性清单

| API | 受理条件与返回值 | 同批后续命令可用性 | 提交前读值 | 提交后读值与撤销结果 |
|---|---|---|---|---|
| `Create(entityId, initialPosition, shape)` | 有限位置、合法正体型、世界 XZ 格可表示、活体业务 ID 不重复（同批已移除旧体后可复生新代）；成功预留并返回稳定 `EntityHandle`，非法返回 default。 | 是；同批 `SetPosition/SetMotion/SetOrientation/SetShape/InvalidateMotion/Remove/UpdateLayerCoverage` 可指向预留柄。 | `TryFindById/GetState/GetVisible/GetPreload/TryGetPublishedEntity/ReadPublishedCell/Diagnostics.TryGetDenseRow` 全部仍看旧版，查不到新实体。 | `Tick` 后按末值可见并占格与通知。`AbortPending` 后预留柄永久失效（写/删/查拒绝），同业务 ID 复生得到新世代柄。 |
| `Remove(handle)` | 句柄为本世界逻辑活体（含同批预留创建），否则 `InvalidHandle`；成功返回 `Queued`。 | 是（后续对同一旧柄写拒绝 `InvalidHandle`）；同批随后可用同业务 ID 创建新代。 | 旧版本实体、业务 ID 映射、桶成员与区带均仍可读。 | `Tick` 后业务 ID 查无、旧柄永久失效、桶/区带净变化与回调一次交付；`AbortPending` 保留原实体。 |
| `SetPosition(handle, position)` | 逻辑活体句柄、有限位置且与批内当前形状/朝向可映射到有限格；成功 `Queued`；非法句柄 `InvalidHandle`，非法位置/越界格 `InvalidInput` 且不污染已受理项。 | 是；同句柄多次在提交时按顺序写入并合并姿态版本。 | 读到旧版本姿态与区带。 | `Tick` 后权威姿态为末值；无格变化也推进已发布版本（纯位姿更新），有格变化交付净批。 |
| `SetMotion(handle, plan)` | 逻辑活体句柄、有效有限计划（速度有限、`ValidUntilTick>=0`、`Revision>=0`、合法 Trust）；成功 `Queued`，失败对应状态。 | 是；同批计划替换/撤证/注销按受理顺序执行。 | 旧计划、证书、票据不变。 | `Tick` 后真实替换票证/证书并重算实际覆盖；失败重签不留下无人唤醒证书。 |
| `SetOrientation(handle, orientation)` | 逻辑活体句柄、有限单位四元数；成功 `Queued`。 | 是。 | 旧姿态/覆盖证明不变。 | `Tick` 后推进姿态版本、失效旧证与显式覆盖并重算真实 G。 |
| `SetShape(handle, shape)` | 逻辑活体句柄、合法体型；成功 `Queued`。 | 是。 | 旧体型/覆盖不变。 | `Tick` 后推进体型版本、失效旧证/计划/覆盖并重算真实 G。 |
| `InvalidateMotion(handle)` | 逻辑活体句柄；成功 `Queued`。 | 是。 | 旧证书/计划仍按旧版读取。 | `Tick` 后撤证、取消旧票并按实际值保守重核。 |
| `RegisterObserver(view)` | 合法 `ViewSpec`；预留稳定 `ObserverHandle` 并返回，非法返回默认柄。 | 是；同批 `UpdateObserver/RemoveObserver` 可指向预留观察者。 | `ObserverCount` 不变，查询该柄无记录（单查 `NotFound`，批读 `InvalidObserver`）。 | `Tick` 后建立首订 V/U 与局部成员，无初始净通知；若同批被移除则柄永久失效且不产生观察者。 |
| `UpdateObserver(observer, view)` | 已提交活体或同批未移除的预留观察者、合法视域；成功 `Queued`，否则 `InvalidHandle/InvalidInput`。 | 是（同句柄多次更新合并末态）。 | 旧 V/U 与批读结果不变，`PublishedVersion` 不变。 | `Tick` 后按统一新版本重算本观察者净区带并释放一次净批。 |
| `RemoveObserver(observer)` | 活体或同批预留且未移除的观察者；成功 `Queued`；重复删/旧柄 `InvalidHandle`。 | 是（删除后同批更新/再删拒绝）。 | 旧观察者仍可读至提交前。 | `Tick` 后清除其本地状态与订阅，不回拨世界版本、不影响其他观察者。 |
| `ImportStatic(package)` | 非空：()、场景包读取/校验通过、场景 ID 不重复（同批卸载后可重载）；当场冻结包内原形与烘焙格，成功 `Queued`，非法 `InvalidInput/Conflict`。 | 是同批 `UnloadStatic` 可卸载已提交或同批导入场景（同场景导入后卸载净取消）。 | `StaticSceneCount/EntityCount/Version`、`TryGetStatic/QueryStaticCells` 均看旧版。 | `Tick` 后整批静态操作一次提交并推进静态版本，动态世界版本也推进一次；`AbortPending` 丢弃暂存且不泄漏。 |
| `UnloadStatic(sceneId)` | 场景已提交且未在同批卸载，或同批存在待提交导入；成功 `Queued`，否则 `InvalidInput`。 | 是。 | 旧静态查询与身份仍可读。 | `Tick` 后仅移除该包记录/查询，其他场景与动态不受影响。 |
| `StageSetPosition/StageSetMotion/StageRemove/StageObserverUpdate` | 与对应普通写相同校验，统一进入同一待提交批并返回 `Queued`（不再保留单独暂存列表）。 | 是；与普通写严格按受理顺序排列。 | 同普通写。 | 统一由下一次有效 `Tick` 提交；不新增独立版本。 |
| `StageLayerCoverage(entity, coverage)` / `UpdateLayerCoverage(entity, coverage)` | 逻辑活体句柄、非空且无重复格；`Stage*返回 Queued`；`UpdateLayerCoverage` 返回 `LayerDecision(Version=当前路由版本, Status=Unchanged, Route=当前路由或 None, 其余 0)`，非法返回 `InvalidHandle/InvalidInput` 决策。 | 是；按受理顺序参与批内最终格与路由计算。 | 路由/观察者/发布版本不变。 | `Tick` 后实际应用 A07 覆盖并发布净差；同批往返回到原覆盖/路由时无净版本与通知（净状态未变）。`AbortPending` 不泄漏。 |
| `CommitPending()` | 保持签名，仅作兼容无副作用检查，不发布、不提交；总是返回 `HostBatchStatus.Unchanged, MembershipChanges=0, PublishedVersion=当前已发布版本`。 | 无（不消费待提交批）。 | 不变。 | 无撤销效果；真正提交归 `Tick`。 |
| `AbortPending()` | 丢弃全部未发布输入、身份预留、观察者预留、静态暂存与 A23 未提交候选；不改变已发布版本/时间/观察者。 | 后续对已撤销预留柄的写被拒绝。 | 旧版本保持不变。 | 保留此前已提交世界；回调内调用只清回调中受理的下一批待提交写，不影响当前已发布版本、借用 span 或其他订阅者。 |
| 原 `FallbackToReference()`（已移除，D02） | 不存在运行时切换入口或备用调度返回类型；调度后端随世界会话构造固定。 | — | — | 不影响普通预约、取消、重约、Tick 或通知合同。旧脚本与活动调用迁移由 D03 完成。 |

### 2.2 读取、诊断与回调

- `GetState/GetVisible/GetPreload/TryFindById/TryGetPublishedEntity/ReadPublishedCell/TryGetAppointment/TryGetCertificate/TryGetObserverZone/TryGetDynamicRoute/TryBuildPrecisionCoverage/TryEvaluatePrecision` 只读取最近完整已提交版本；容量不足原子返回 `Required/Written=0` 且不改目标；空批 `Complete 0/0`；无效观察者 `InvalidObserver 0/0` 同版本。
- 诊断：`PendingStagedCount` 与 `QueuedWriteCount` 为当前待提交批长度；`DenseRowCount/DenseTailSwapCount/DenseRemapFailureCount/SubscriptionCellReads/ActiveCallbackLeaseCount/CallbackBatchCount/CallbackChangeCount` 语义保持。
- `Changed(observer, version, ReadOnlySpan<ZoneChange>)` 只在 `Tick` 完成单一新版本后按有净变化观察者交付一次；借用 span 仅在本次回调期间有效（需保留请复制）。回调内 `GetState`/批读均读到该提交版本；回调内所有写受理到下一批，嵌套 `Tick` 返回 `Reentrant` 且不消费；回调异常按订阅者隔离记录 `CallbackFailures` 并继续后续订阅者/观察者。
- 回调内 `AbortPending` 仅清空回调中受理的下一批写与预留；不改变已提交版本、当前借用 span 与当前批次其他订阅者。回调内 `Dispose` 延后至当前回调批次结束后的下一次非回调公开入口释放；释放前的后续观察者仍可读取本批完整已提交世界。

### 2.3 Tick 时钟、合并提交与失败原子性

- `Tick(nowTick)`：首次调用允许 `nowTick == StartTick`（默认 0）；此后同刻返回 `Unchanged` 且不消费新输入，倒退返回 `Backwards` 无副作用，回调内嵌套返回 `Reentrant`。版本成功前进时，本批待提交写（创建/删除/普通写/Stage*/覆盖/观察者/静态）与到期处理合并为**至多一个**完整发布版本；纯位姿/静态/观察者变化也推进版本，空帧仅推进时间且版本不变返回 `Unchanged`；版本前进返回 `Published`。A00 不新增 `TickStatus.Failed`，内部失败不报 `Published`。
- 普通写入受理时逐条校验（句柄、有限值、单位四元数、合法体型、批内临时姿态/体型映射的格范围、视域/场景/预留冲突）；单条非法命令被拒且不影响此前已受理命令。提交前对整个批做几何预检（创建/位移/朝向/体型映射到有限动态格），预检失败不推进时钟/版本、不通知并撤销本批未提交状态。
- 同批创建、写入、删除、复生、观察者操作按受理顺序影响最终状态；发布前所有读视图保持旧版。批末计算最终身份、桶格差与观察者净差后一次性提交。

## 3. 精判覆盖层标签统一定案

- 采用 A23 复评给出的方案一：**A24 宿主的精判覆盖格一律以 `DeadlineHostOptions.Layer` 标记**，与发布格、观察者订阅格同层，不再使用 A07 路由层（Fine/Coarse/Large）标记。
- 入口：`TryBuildPrecisionCoverage(entity, coverageProved, out PrecisionCoverage)` 与 `TryEvaluatePrecision(observer, entity, view, coverageProved, out PrecisionResult)`。覆盖格取当前已发布版本的 G 实际保守格（或与当前姿态/形状签名一致的显式分层覆盖），`RegistrationVersion = PublishedVersion`；`coverageProved=false` 或显式覆盖签名过期时置 `IsComplete=false`，由 A16 回退 `ExactGeometry`。
- 同时约定：A16 视域分类仍应只依赖 `CellKey.X/Z` 与 `cellWidth`（`BoxPrecisionView` 即如此）；即使自定义视图按层标签查询，也不会因宿主标签与发布层不一致而把实体错误全外排除。自测正负控沿用既有 20 项负控（P2-1 层标签错配等）。

## 4. 事件、异常与寿命（含本次统一台账修订）

- 每观察者每提交版本至多一条净批；A20 `ScratchBufferPool<ZoneChange>` 借据覆盖全部订阅者调用，结束立即释放，`ActiveCallbackLeaseCount` 回到 0；不破坏正在借用的通知内容。
- 回调/批内产生的新写归下一前进 Tick，与当前批隔离；`AbortPending`、`Dispose`、`Tick` 嵌套校验均不修改当前已提交版本或半成品。
- 回调异常隔离、重复通知负控、借用篡改负控继续保留。

## 5. 已迁移调用方与脚本接口（A21/A22）

- A21 `WorldFrameDriver.Run()`：每帧按脚本顺序受理本帧操作，随后调用一次 `world.Tick(frame.Tick)`，最后采集已发布实体/观察者/格/静态/精判/回调；回调监听在首个写入前就位；批内预留柄用于脚本解析，撤销或失败后不写入已发布映射，死亡/复生按完整世代身份归档。
- A21 脚本中 `CommitPending` 返回 `Unchanged` 且不发布，`UpdateLayerCoverage` 受理返回 `Unchanged/Route=当前路由`，实际路由与成员在帧末 `Tick` 后采集；`AbortPending` 撤销同帧全部未提交输入。
- A22 `BenchmarkWorldRunner.Run` 每帧先按脚本受理输入，再一次 `Tick(plan.Tick)`，再采集公开读取与真值摘要；计时区覆盖受理、`Tick` 与公开读取，真值/复算/序列化留在计时外。性能测试继续暂停，不运行基准。
- 旧断言迁移原则：`Create+SetPosition` 多版本、连续写多版本、回调只见末态/下一次 Tick 生效、同刻重复 Tick 不消费、观察者纯视域更新推进版本、静态导入/卸载推进世界版本、`CommitPending` 不提交、`UpdateLayerCoverage` 不即时生效，均按本契约改写；为建立前置基线需要的 Tick 单列在准备阶段，不在被测操作之间插入额外 Tick。

## 6. 自测与负控

- `dotnet run --project Experiments/AOI/WorldSpatialV1/Integration/PublicFacade/SelfTest/SelfTest.csproj -c Release` 应退出 0；两 provider 均跑 E01–E07、A07 Large 回归、A16 精判对齐、回调隔离/寿命与既有负控。负控：`... -- <fault>` 由测试侧 `FaultWorld` 可撤注入，命中指定断言时退出 1 并打印 `A24 NEGATIVE <fault> HIT <label>`。
- 当前 A24 既有 `SelfTest` 与 `tests/Independent/A24` 仍含旧即时发布断言，尚未完成 T12 迁移（当前首错分别 `static.importCounts` / `ref.observer.silentBaseline`），不得引用其旧通过记录；新增延迟发布契约冒烟与 A23/A21 自测通过记录见协调证据目录。独立验证仍按 T12 另开干净窗口执行；既有 A02/A14/A23 结果仅在完全同版同依赖时可引用。

## 7. 不做与未验边界

- 不改 Contracts 公共类型/枚举，不新增 `TickStatus.Failed`，不新增外部协议返回码；不改 Unity 场景/资产/Vendor/全局设置；不启动 Unity；不提交、不推送；性能测试保持暂停。
- 未验：Unity Editor/PlayMode、A22 云/性能/分配、A21/A24 独立测试席最终复跑与新增交叉用例；独立测试迁移与最终复审由主协调人按 T12 收口。
