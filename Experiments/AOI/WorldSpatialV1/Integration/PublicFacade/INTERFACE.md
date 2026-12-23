# A24 公共宿主外观接口契约（Integration/PublicFacade）

本文件记录 A24 对外接口与关键定案；实现位于同目录 `PublicAoiWorld.cs`、`PublicFacadeTypes.cs`、`PublicFacadeHostExtensions.cs` 与 `WorldSpatial.A24.csproj`。

## 1. 复用 A23 活世界与工程边界

- `WorldSpatial.A24.csproj` 以源链接（Link）方式编译 **未修改** 的 A23 源文件：`../Deadline/DeadlineHostTypes.cs`、`DeadlineAoiHost.cs`、`DeadlineLayerPrecision.cs`；因此公共外观与 A23 是同一个 `DeadlineAoiHost` 活世界、同一真实 A03/A08/A10/A11/A12/A13/A14/A15/A18 流水线与同一 Reference/FishMMO provider 接线，不另建简化门面、影子真值或绕过内部桶。
- A24 只在同程序集内用 `partial class DeadlineAoiHost` 扩展文件补齐外部能力（密集行、业务 ID 反查、朝向/体型/失效、观察者移除与批量读、统一层标签精判覆盖、回调待发布创建），不修改 A23 任何文件。
- 说明：A23 的 `DeadlineAoiHost` 为 sealed partial 且内部模块字段私有，ProjectReference 无法安全补全 E03/E05 所需入口；另建第二宿主会造成影子世界，故采用源链接 + 同程序集扩展，并在 `SelfTest` 与哈希中核对 A23 源未变。
- A24 引用真实 Contracts、A02（`HotRow` 诊断类型）、A04 Static、A03、A07、A08、A10、A11、A12、A13、A14、A15、A16、A18、A20；无第三方新依赖。
- 已知依赖断点（不阻塞本卡）：A02 `DynamicRowStore` 构造器自建私有 `EntityHandleStore`，不能与 A03/A23 共享权威句柄槽表；若直接并行使用会造成两套身份。A24 因此以 A03 暴露的 A01 同一 `EntityHandleStore` 绑定密集行（`Create(..., row)` 与 `StageRemap`），实现与 A02 等价的真实密集尾换，并通过 `PublicFacadeDiagnostics.TryGetDenseRow/TryGetDenseHandle` 提供独立路径见证，不用第二个身份源。建议后续为 A02 增加共享句柄槽表构造重载。
- 尾行改绑失败计数：`PublicFacadeDiagnostics.DenseRemapFailureCount` 记录 `StageRemap` 失败次数（公开可达路径应为 0；失败时计数并保持密集索引连续，该尾实体热行诊断为 false，需按失败诊断处理）。

## 2. 公共入口（`WorldSpatial.V1.Integration.PublicFacade`）

- `PublicAoiWorld(WorldSession owner, DeadlineProviderKind provider, DeadlineHostOptions hostOptions = null, int staticMaxBucketCells = 32)` 实现 `IAoiWorld` 与 `IDisposable`。
- 七项外部能力：
  - E01：`ImportStatic/UnloadStatic/QueryStaticCells/TryGetStatic(long,long,out StaticKey)` 走 A04 真实场景包索引，场景局部 ID 以 `(SceneId, LocalId)` 区分；与动态 Create、观察者注册完全分离。
  - E02：`Create` 返回稳定 `EntityHandle` 并尾插密集热行；`Remove` 中项时尾行补位且稳定句柄不变；`TryFindById` 直接查询 A01 已提交槽表映射（不缓存 Create 返回值）；死亡后查无，复生新代新柄，旧柄写/删/查均拒绝。
  - E03：`SetPosition` 复用 A10 窗口内 `PoseOnly` 不续签；`SetMotion` 真实替换证书与 A12 票据并使旧票失效；`SetOrientation/SetShape/InvalidateMotion` 经 A10 真实撤证/失效并在发布前更新 A08 实际 G。
  - E04：`RegisterObserver/UpdateObserver/RemoveObserver` 独立观察者互不隐式创建，一方变化/销毁不影响另一方或世界登记。
  - E05：`GetState/GetVisible/GetPreload` 只读当前已提交版本；容量不足原子返回 `Required/Written=0` 且目标不变；空 `Complete 0/0`；无效观察者 `InvalidObserver 0/0` 同版本；不扫描世界。
  - E06：`Changed(observer, version, ReadOnlySpan<ZoneChange>)` 只在提交后按有净变化观察者交付一次；借用 span 仅在本次回调期间有效（需保留请复制）；回调异常按观察者/订阅者隔离并记录 `CallbackFailures`；回调内写排队到下一前进 Tick，嵌套 `Tick` 返回 `Reentrant`；回调内 `AbortPending` 只清回调内已受理的排队写与暂存创建，不回拨已提交版本也不触碰回调前暂存批。
  - E07：`Tick(nowTick)` 显式推进；倒退 `Backwards`、同刻 `Unchanged` 不重投、前进且版本变化 `Published`；真实 Reference 与 FishMMO 两 provider 由 `ProviderKind/ProviderId` 显式核对，`FallbackToReference` 可显式回退。
- 批量事务与 A07 回归入口：`StageSetPosition/StageSetMotion/StageRemove/StageLayerCoverage/StageObserverUpdate/CommitPending/AbortPending/UpdateLayerCoverage`（薄委派 A23 暂存批与分层覆盖，另附回调交付）。
- 只读核对：`TryGetPublishedEntity/ReadPublishedCell/TryGetAppointment/TryGetCertificate/TryGetObserverZone/TryGetDynamicRoute` 与各真实计数器。
- 辅助：`PublicFacadeDiagnostics`（密集行尾换与改绑失败计数、`SubscriptionCellReads`、`ActiveCallbackLeaseCount`、回调批次数等）。
- 发布失败残余风险（P2-2）：`PublicCreate` 仅在非法输入/重复活体业务 ID 时无记录地返回默认句柄；若 A03/A08 已提交后成员发布失败，返回默认句柄但 A03/A08/活动集合不回滚（与 A23 `Add` 相同残余风险，公开入口当前无法稳定触发，调用方不得据此假定撤销）。`PublicFinalizePendingCreates` 的成员发布失败同样不回滚已提交 A03/A08/密集行并仍返回完成数。

## 3. P2-1 定案：精判覆盖层标签统一为宿主 `options.Layer`

- 采用 A23 复评给出的方案一：**A24 宿主的精判覆盖格一律以 `DeadlineHostOptions.Layer` 标记**，与发布格、观察者订阅格同层，不再使用 A07 路由层（Fine/Coarse/Large）标记。
- 入口：`TryBuildPrecisionCoverage(entity, coverageProved, out PrecisionCoverage)` 与 `TryEvaluatePrecision(observer, entity, view, coverageProved, out PrecisionResult)`。覆盖格取当前已发布版本的 G 实际保守格（或与当前姿态/形状签名一致的显式分层覆盖），`RegistrationVersion = PublishedVersion`；`coverageProved=false` 或显式覆盖签名过期时置 `IsComplete=false`，由 A16 回退 `ExactGeometry`。
- 同时约定：A16 视域分类仍应只依赖 `CellKey.X/Z` 与 `cellWidth`（`BoxPrecisionView` 即如此）；即使自定义视图按层标签查询，也不会因宿主标签与发布层不一致而把实体错误全外排除。
- 自测正控：默认实体路由 Fine（单格）但发布/观察者/精判覆盖均为 Coarse；按 Coarse 层敏感视图得到 `FullInsideProof`（不构建 B）；负控 `precision-layer-mismatch` 将层标签偏成 Fine 时视图返回 Outside 并令 P2-1 对齐断言判红。

## 4. 回调与借用寿命（含 fix1 回调保护定案）

- 每个已发布观察者批次在回调前已完整复制并封存在 A20 `ScratchBufferPool<ZoneChange>` 借据中；回调只在借据活动期间读取只读 span，回调结束立即释放，`ActiveCallbackLeaseCount` 应回到 0。
- 回调内可读当前完整已提交版本。回调内或存在待应用排队写/待发布创建（下称回调/排队期，即 `dispatchDepth>0 || queued.Count>0 || pendingCreates.Count>0`）时的公开入口行为如下：
  - `SetPosition/SetMotion/SetOrientation/SetShape/InvalidateMotion/Remove/Create/UpdateObserver/RemoveObserver/ImportStatic/UnloadStatic`：返回 `Queued`（或暂存新句柄）进入下一前进 Tick，不修改当前已提交版本、不触发嵌套通知。
  - `UpdateLayerCoverage`（P1-1）：不立即生效、不排队、不触发嵌套回调；返回 `LayerDecision`，`Status = LayerRouteStatus.Conflict`，`Version` 为当前 A07 版本，`Route` 为当前路由或 `None`，其余计数为 0，内部路由/观察者/发布版本不变。调用方须在回调外且下一前进 Tick 已排空或 `AbortPending` 后重试；回调外正常调用仍真实应用并发布。
  - `StageSetPosition/StageSetMotion/StageRemove/StageLayerCoverage/StageObserverUpdate`：返回 `WriteStatus.Conflict` 且不改状态；`CommitPending` 返回 `HostBatchStatus.InvalidInput`、`PublishedVersion` 为当前版本且不提交。
  - `RegisterObserver`（P2-3）：静默拒绝并返回默认 `ObserverHandle`，无任何副作用（合同允许的失败登记语义）；须在回调外排队期结束后重新登记。
  - `FallbackToReference`（P2-4）：拒绝并返回 `DueFallbackResult(Status=FallbackStatus.Failed, ProviderId=当前 provider, 计数 0, NowTick=当前 tick)`；调度器、provider、有效预约、发布版本均不变；之后离开回调/排空后可显式回退。
  - `Dispose`（P2-4）：回调内调用延后释放，不立即停止世界；当前回调批次的后续订阅者与后续观察者批次仍读取完整已提交世界；释放发生在当前公开调用结束后的下一次非回调公开入口（触发 `ObjectDisposedException`）或显式再次 `Dispose`；延后释放时丢弃未提交排队写与暂存创建。
  - `AbortPending`：回调内仅清空回调内已受理的排队写与暂存创建（不触碰回调前已暂存的批）；回调外清空全部排队写、暂存批与 A23 未提交候选；均不回拨已提交版本/时间/观察者。
- 回调抛异常仅记录失败，不改变已提交版本，不阻止其余观察者/订阅者与后续批次；本卡负控覆盖提前通知、重复通知、借用截断半批、重入污染、嵌套 Tick、回调内 Abort 丢写、回调内层覆盖立即生效（fix1 新增）。

## 5. 排队写、暂存创建与同 Tick 版本（P2-1 / P1-2）

- 下一前进 Tick（`Tick(nowTick)` 且 `nowTick > NowTick`）执行顺序固定为：
  1. 先将回调内暂存的全部待发布创建一次性完成（A08 登记、A03 提交、密集行追加、A07 同步）并作为一个完整版本发布（全部新增成员净差量合并一次归约/通知）；任一创建登记准备失败时回滚已登记项并中止全部暂存创建（句柄永久失效，不产生活体记录）。
  2. 再按受理顺序逐条应用其它排队写（`SetPosition/SetMotion/SetOrientation/SetShape/InvalidateMotion/Remove/UpdateObserver/RemoveObserver`、静态导入/卸载）；每条写作为自身完整已提交事务发布并派发同版回调，使用的刻度为前进前当前 Tick；静态导入/卸载不推进动态发布版本。
  3. 最后调用 A23 真实 `host.Tick` 推进时钟并处理到期（其自身至多发布一个版本）。
- 暂存创建（P1-2）：回调内 `Create` 返回的句柄在 A01 已固定新世代并留在 A03 暂存区，可在同回调/排队期作为后续排队写目标（`Queued`）；在下一前进 Tick 发布前不出现在 `TryFindById`、`GetState/GetVisible/GetPreload`、已发布桶/密集行诊断中；回调内 `AbortPending` 丢弃后该句柄永久失效（写返回 `InvalidHandle`，查询 `NotFound`/查无）；同一 Tick 多个暂存创建合并为一个版本；重复业务 ID 的第二次暂存返回默认句柄且不影响首个有效暂存创建。
- 同 Tick 版本数（P2-1）：`Tick(nowTick)` 的发布版本数 = 暂存创建合并版本（0 或 1）+ 每条产生实际变化的排队写各自版本 + 时钟驱动到期发布（0 或 1）；同 Tick 多条排队写会产生多个完整版本（自测锁定：Create+SetPosition 两版本；两条 SetPosition 两版本），每个版本均完整提交、回调读取与版本严格一致、无半批/无重复。A00 合同第 10 行“Publishing at a fresh tick transitions at most once”在本宿主解释为时钟驱动的到期/空帧推进至多发布一次；回调排队写属于下一 Tick 的独立事务而非同一时钟推进的重复发布。若 A21 严格需要将排队写与到期合并为单一版本，列为后续集成边界（A23 未提供跨类型通用暂存原子提交入口）。
- 自测证据：`fix1-author.stdout`（含 `ASSERT <序号> <标签>` 逐条断言日志）与 `fix1-negative-*`；原 `author.stdout`/原 15 份负控保留不改。

## 6. 自测与负控

- `dotnet run --project Experiments/AOI/WorldSpatialV1/Integration/PublicFacade/SelfTest/SelfTest.csproj -c Release` 应退出 0；两 provider 均跑 E01–E07、A07 Large 回归、A16 精判对齐、fix1 回调层覆盖保护、回退/释放回调保护、暂存创建与同 Tick 多版本核对。
- 负控：`... -- <fault>` 由测试侧 `FaultWorld` 可撤注入，不改产品；命中指定断言时退出 1 并打印 `A24 NEGATIVE <fault> HIT <label>`。原 15 项负控见 `evidence/negative-summary.txt`；fix1 全 16 项（含 `callback-layer-immediate → notify.layerCallbackConflict`）见 `evidence/fix1-negative-summary.txt`。

## 7. 不做与未验边界

- 不改 Contracts、A23/其他卡源码、tests/Independent/A24、Unity 场景/资产/Vendor、全局设置；不启动 Unity；不推送。
- 未验：Unity Editor/PlayMode、A21 整帧、A22 云/性能/分配、独立测试方覆盖的额外交叉用例；独立测试席 fix1 将补 P1-2 回调内 Create 全面测试与重跑 `old-generation-alias` 负控；本卡仅作者自测与静态/变更门禁，等非作者同版复验与原评审差异复核。
- 发布失败路径无法从公开入口稳定触发（P2-2 残余风险已如实注释）；回调内 `UpdateLayerCoverage` 采用拒绝语义而非排队，调用方需自行重试。
