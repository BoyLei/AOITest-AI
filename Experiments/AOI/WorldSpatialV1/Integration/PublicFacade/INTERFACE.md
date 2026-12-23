# A24 公共宿主外观接口契约（Integration/PublicFacade）

本文件记录 A24 对外接口与关键定案；实现位于同目录 `PublicAoiWorld.cs`、`PublicFacadeTypes.cs`、`PublicFacadeHostExtensions.cs` 与 `WorldSpatial.A24.csproj`。

## 1. 复用 A23 活世界与工程边界

- `WorldSpatial.A24.csproj` 以源链接（Link）方式编译 **未修改** 的 A23 源文件：`../Deadline/DeadlineHostTypes.cs`、`DeadlineAoiHost.cs`、`DeadlineLayerPrecision.cs`；因此公共外观与 A23 是同一个 `DeadlineAoiHost` 活世界、同一真实 A03/A08/A10/A11/A12/A13/A14/A15/A18 流水线与同一 Reference/FishMMO provider 接线，不另建简化门面、影子真值或绕过内部桶。
- A24 只在同程序集内用 `partial class DeadlineAoiHost` 扩展文件补齐外部能力（密集行、业务 ID 反查、朝向/体型/失效、观察者移除与批量读、统一层标签精判覆盖、回调待发布创建），不修改 A23 任何文件。
- 说明：A23 的 `DeadlineAoiHost` 为 sealed partial 且内部模块字段私有，ProjectReference 无法安全补全 E03/E05 所需入口；另建第二宿主会造成影子世界，故采用源链接 + 同程序集扩展，并在 `SelfTest` 与哈希中核对 A23 源未变。
- A24 引用真实 Contracts、A02（`HotRow` 诊断类型）、A04 Static、A03、A07、A08、A10、A11、A12、A13、A14、A15、A16、A18、A20；无第三方新依赖。
- 已知依赖断点（不阻塞本卡）：A02 `DynamicRowStore` 构造器自建私有 `EntityHandleStore`，不能与 A03/A23 共享权威句柄槽表；若直接并行使用会造成两套身份。A24 因此以 A03 暴露的 A01 同一 `EntityHandleStore` 绑定密集行（`Create(..., row)` 与 `StageRemap`），实现与 A02 等价的真实密集尾换，并通过 `PublicFacadeDiagnostics.TryGetDenseRow/TryGetDenseHandle` 提供独立路径见证，不用第二个身份源。建议后续为 A02 增加共享句柄槽表构造重载。

## 2. 公共入口（`WorldSpatial.V1.Integration.PublicFacade`）

- `PublicAoiWorld(WorldSession owner, DeadlineProviderKind provider, DeadlineHostOptions hostOptions = null, int staticMaxBucketCells = 32)` 实现 `IAoiWorld` 与 `IDisposable`。
- 七项外部能力：
  - E01：`ImportStatic/UnloadStatic/QueryStaticCells/TryGetStatic(long,long,out StaticKey)` 走 A04 真实场景包索引，场景局部 ID 以 `(SceneId, LocalId)` 区分；与动态 Create、观察者注册完全分离。
  - E02：`Create` 返回稳定 `EntityHandle` 并尾插密集热行；`Remove` 中项时尾行补位且稳定句柄不变；`TryFindById` 直接查询 A01 已提交槽表映射（不缓存 Create 返回值）；死亡后查无，复生新代新柄，旧柄写/删/查均拒绝。
  - E03：`SetPosition` 复用 A10 窗口内 `PoseOnly` 不续签；`SetMotion` 真实替换证书与 A12 票据并使旧票失效；`SetOrientation/SetShape/InvalidateMotion` 经 A10 真实撤证/失效并在发布前更新 A08 实际 G。
  - E04：`RegisterObserver/UpdateObserver/RemoveObserver` 独立观察者互不隐式创建，一方变化/销毁不影响另一方或世界登记。
  - E05：`GetState/GetVisible/GetPreload` 只读当前已提交版本；容量不足原子返回 `Required/Written=0` 且目标不变；空 `Complete 0/0`；无效观察者 `InvalidObserver 0/0` 同版本；不扫描世界。
  - E06：`Changed(observer, version, ReadOnlySpan<ZoneChange>)` 只在提交后按有净变化观察者交付一次；借用 span 仅在本次回调期间有效（需保留请复制）；回调异常按观察者/订阅者隔离并记录 `CallbackFailures`；回调内写排队到下一前进 Tick，嵌套 `Tick` 返回 `Reentrant`；回调内 `AbortPending` 只清排队写不回拨已提交版本。
  - E07：`Tick(nowTick)` 显式推进；倒退 `Backwards`、同刻 `Unchanged` 不重投、前进且版本变化 `Published`；真实 Reference 与 FishMMO 两 provider 由 `ProviderKind/ProviderId` 显式核对，`FallbackToReference` 可显式回退。
- 批量事务与 A07 回归入口：`StageSetPosition/StageSetMotion/StageRemove/StageLayerCoverage/StageObserverUpdate/CommitPending/AbortPending/UpdateLayerCoverage`（薄委派 A23 暂存批与分层覆盖，另附回调交付）。
- 只读核对：`TryGetPublishedEntity/ReadPublishedCell/TryGetAppointment/TryGetCertificate/TryGetObserverZone/TryGetDynamicRoute` 与各真实计数器。
- 辅助：`PublicFacadeDiagnostics`（密集行尾换见证、`SubscriptionCellReads`、`ActiveCallbackLeaseCount`、回调批次数等）。

## 3. P2-1 定案：精判覆盖层标签统一为宿主 `options.Layer`

- 采用 A23 复评给出的方案一：**A24 宿主的精判覆盖格一律以 `DeadlineHostOptions.Layer` 标记**，与发布格、观察者订阅格同层，不再使用 A07 路由层（Fine/Coarse/Large）标记。
- 入口：`TryBuildPrecisionCoverage(entity, coverageProved, out PrecisionCoverage)` 与 `TryEvaluatePrecision(observer, entity, view, coverageProved, out PrecisionResult)`。覆盖格取当前已发布版本的 G 实际保守格（或与当前姿态/形状签名一致的显式分层覆盖），`RegistrationVersion = PublishedVersion`；`coverageProved=false` 或显式覆盖签名过期时置 `IsComplete=false`，由 A16 回退 `ExactGeometry`。
- 同时约定：A16 视域分类仍应只依赖 `CellKey.X/Z` 与 `cellWidth`（`BoxPrecisionView` 即如此）；即使自定义视图按层标签查询，也不会因宿主标签与发布层不一致而把实体错误全外排除。
- 自测正控：默认实体路由 Fine（单格）但发布/观察者/精判覆盖均为 Coarse；按 Coarse 层敏感视图得到 `FullInsideProof`（不构建 B）；负控 `precision-layer-mismatch` 将层标签偏成 Fine 时视图返回 Outside 并令 P2-1 对齐断言判红。

## 4. 回调与借用寿命

- 每个已发布观察者批次在回调前已完整复制并封存在 A20 `ScratchBufferPool<ZoneChange>` 借据中；回调只在借据活动期间读取只读 span，回调结束立即释放，`ActiveCallbackLeaseCount` 应回到 0。
- 回调内可读当前完整已提交版本；写请求返回 `Queued` 并进入下一前进 Tick（若存在待发布创建，则后续外部写同样按序排队直至下个 Tick 提交）；嵌套 `Tick` 返回 `Reentrant` 不消费排队写。
- 回调抛异常仅记录失败，不改变已提交版本，不阻止其余观察者/订阅者与后续批次；本卡负控覆盖提前通知、重复通知、借用截断半批、重入污染、嵌套 Tick、回调内 Abort 丢写。

## 5. 自测与负控

- `dotnet run --project Experiments/AOI/WorldSpatialV1/Integration/PublicFacade/SelfTest/SelfTest.csproj -c Release` 应退出 0；两 provider 均跑 E01–E07、A07 Large 回归与 A16 精判对齐。
- 负控：`... -- <fault>` 由测试侧 `FaultWorld` 可撤注入，不改产品；命中指定断言时退出 1 并打印 `A24 NEGATIVE <fault> HIT <label>`。15 项负控见 `evidence/negative-summary.txt`。

## 6. 不做与未验边界

- 不改 Contracts、A23/其他卡源码、Unity 场景/资产/Vendor、全局设置；不启动 Unity；不推送。
- 未验：Unity Editor/PlayMode、A21 整帧、A22 云/性能/分配、独立测试方覆盖的额外交叉用例；本卡仅作者自测与静态/变更门禁，等非作者同版独测与唯一只读评审。
