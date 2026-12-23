using System;
using System.Collections.Generic;
using WorldSpatial.V1.Contracts;
using WorldSpatial.V1.Deadline;
using WorldSpatial.V1.Deadline.EntityDue;
using WorldSpatial.V1.Integration.Deadline;
using WorldSpatial.V1.Membership.LayerRouter;
using WorldSpatial.V1.Ports;
using WorldSpatial.V1.Prediction.Safety;
using WorldSpatial.V1.Precision;
using WorldSpatial.V1.Publication;
using WorldSpatial.V1.ScratchBuffers;
using WorldSpatial.V1.StaticIndex;

namespace WorldSpatial.V1.Integration.PublicFacade;

/// <summary>
/// A24 七个外部接入能力的真实公共宿主外观：内部持有 A23 DeadlineAoiHost 活世界与真实 Reference/FishMMO 调度接线，
/// 以及 A04 静态场景索引；提供 IAoiWorld 合同入口、公开业务 ID 反查、单查/批读、提交后逐观察者净批通知与回调隔离，
/// 统一精判覆盖层标签并支持 A16 精判入口。不修改内部空间桶，不另建影子世界，不提供假门面。
/// </summary>
public sealed class PublicAoiWorld : IAoiWorld, IDisposable
{
    private enum QueuedKind
    {
        SetPosition,
        SetMotion,
        SetOrientation,
        SetShape,
        InvalidateMotion,
        Remove,
        UpdateObserver,
        RemoveObserver,
        ImportStatic,
        UnloadStatic
    }

    /// <summary>回调期间或存在待发布写时排队到下一个前进 Tick 的单条外部写意图。</summary>
    private sealed class QueuedWrite
    {
        public QueuedKind Kind { get; init; }
        public EntityHandle Entity { get; init; }
        public Position Position { get; init; }
        public MotionPlan Plan { get; init; }
        public Rotation Orientation { get; init; }
        public ShapeConfig Shape { get; init; }
        public ObserverHandle Observer { get; init; }
        public ViewSpec View { get; init; }
        public IStaticSceneData Package { get; init; }
        public long SceneId { get; init; }
    }

    private readonly DeadlineAoiHost host;
    private readonly StaticSpatialIndex staticIndex;
    private readonly ScratchBufferPool<ZoneChange> callbackPool;
    private readonly List<QueuedWrite> queued = new();
    private readonly List<EntityHandle> pendingCreates = new();
    private readonly List<CallbackFailure> callbackFailures = new();
    private readonly long ticksPerSecond;
    private int dispatchedBatchCount;
    private int dispatchDepth;
    private long callbackBatchCount;
    private long callbackChangeCount;
    private bool disposed;
    private bool disposeRequested;

    /// <summary>
    /// 创建真实公共宿主：校验并装配 A23 真实调度后端（Reference 或 FishMMO）、A03/A08/A10/A12/A13/A14/A15/A18 流水线
    /// 与 A04 静态索引；非法世界、provider、配置或静态阈值立即抛出参数异常，不建立半成品。
    /// </summary>
    public PublicAoiWorld(
        WorldSession owner,
        DeadlineProviderKind provider,
        DeadlineHostOptions hostOptions = null,
        int staticMaxBucketCells = 32)
    {
        DeadlineHostOptions effective = hostOptions ?? new DeadlineHostOptions();
        host = new DeadlineAoiHost(owner, provider, effective);
        try
        {
            staticIndex = new StaticSpatialIndex(owner, staticMaxBucketCells);
        }
        catch
        {
            host.Dispose();
            throw;
        }
        ticksPerSecond = effective.TicksPerSecond;
        callbackPool = new ScratchBufferPool<ZoneChange>(4, 8);
        diagnostics = new PublicFacadeDiagnostics(this);
    }

    private readonly PublicFacadeDiagnostics diagnostics;

    /// <summary>只读诊断见证：密集行尾换、查询读取量与回调借用。</summary>
    public PublicFacadeDiagnostics Diagnostics => diagnostics;

    public WorldSession Owner => host.Owner;

    public long PublishedVersion => host.PublishedVersion;

    public long TicksPerSecond => ticksPerSecond;

    /// <summary>当前真实调度后端种类；显式 FallbackToReference 后固定为 Reference。</summary>
    public DeadlineProviderKind ProviderKind => host.ProviderKind;

    /// <summary>当前真实 provider 标识，用于负控核对未静默回退。</summary>
    public string ProviderId => host.ProviderId;

    public long NowTick => host.NowTick;

    public int ObserverCount => host.ObserverCount;

    public long ProcessedDueCount => host.ProcessedDueCount;

    public long ObserverSyncFailures => host.ObserverSyncFailures;

    public long PublishFailures => host.PublishFailures;

    public long BoundaryPredictionCount => host.BoundaryPredictionCount;

    public long PoseOnlySampleCount => host.PoseOnlySampleCount;

    public long IssuedCertificateCount => host.IssuedCertificateCount;

    public long RecheckCount => host.RecheckCount;

    public long RebuildCount => host.RebuildCount;

    public long ExpansionCount => host.ExpansionCount;

    public long TruncationCount => host.TruncationCount;

    public long RejectedDue => host.RejectedDue;

    public long RegistrationScalarCount => host.RegistrationScalarCount;

    public long BodyBuildCount => host.BodyBuildCount;

    public long PrecisionEvaluationCount => host.PrecisionEvaluationCount;

    public long PrecisionBodyBuildCount => host.PrecisionBodyBuildCount;

    public long PrecisionBodyDirtyWriteCount => host.PrecisionBodyDirtyWriteCount;

    public long LayerRouterVersion => host.LayerRouterVersion;

    public long LayerCoverageApplyCount => host.LayerCoverageApplyCount;

    public long LargeObserverDiffCount => host.LargeObserverDiffCount;

    /// <summary>当前暂存批中待提交操作数（Stage* 累计，AbortPending 或 CommitPending 清空）。</summary>
    public int PendingStagedCount => host.PendingOperationCount;

    internal int DenseRowCount => host.DenseRowCount;

    internal long DenseTailSwapCount => host.DenseTailSwapCount;

    internal long DenseRemapFailureCount => host.DenseRemapFailureCount;

    internal long SubscriptionCellReads => host.SubscriptionCellReads;

    internal int QueuedWriteCount => queued.Count + pendingCreates.Count;

    internal int ActiveCallbackLeaseCount => callbackPool.ActiveLeaseCount;

    internal long CallbackBatchCount => callbackBatchCount;

    internal long CallbackChangeCount => callbackChangeCount;

    /// <summary>外部回调异常隔离后的失败记录（按发生顺序保留，不阻止后续观察者与后续批次）。</summary>
    public IReadOnlyList<CallbackFailure> CallbackFailures => callbackFailures;

    /// <summary>提交后按观察者交付的净区带批次；借用 span 仅在本次回调期间有效，需保留请自行复制。</summary>
    public event NetZoneBatch Changed;

    public long StaticVersion => staticIndex.Version;

    public int StaticSceneCount => staticIndex.SceneCount;

    public int StaticEntityCount => staticIndex.EntityCount;

    public int StaticBucketCount => staticIndex.BucketCount;

    public int StaticLargeCount => staticIndex.LargeCount;

    /// <summary>导入真实 A04 场景包；静态入口不创建动态实体或观察者。回调排队期间延至下一个前进 Tick。</summary>
    public WriteStatus ImportStatic(IStaticSceneData package)
    {
        ThrowIfDisposed();
        if (package == null)
        {
            return WriteStatus.InvalidInput;
        }
        if (ShouldQueue)
        {
            queued.Add(new QueuedWrite { Kind = QueuedKind.ImportStatic, Package = package });
            return WriteStatus.Queued;
        }
        return staticIndex.Import(package);
    }

    /// <summary>卸载指定场景包；只撤销该包静态记录，不影响其他场景包、动态登记或观察者。回调排队期间延至下一前进 Tick。</summary>
    public WriteStatus UnloadStatic(long sceneId)
    {
        ThrowIfDisposed();
        if (ShouldQueue)
        {
            queued.Add(new QueuedWrite { Kind = QueuedKind.UnloadStatic, SceneId = sceneId });
            return WriteStatus.Queued;
        }
        return staticIndex.Unload(sceneId);
    }

    /// <summary>按真实烘焙格查询静态对象；只走 A04 静态路径，不触碰动态桶。调用方集合先清空后按完整 StaticKey 去重。</summary>
    public void QueryStaticCells(ReadOnlySpan<BakedCell> cells, HashSet<StaticKey> destination)
    {
        ThrowIfDisposed();
        staticIndex.Query(cells, destination);
    }

    /// <summary>按场景包与原场景局部 ID 查静态稳定键；卸载该包后查不到，也不被同局部 ID 的其他包混淆。</summary>
    public bool TryGetStatic(long sceneId, long localId, out StaticKey key)
    {
        ThrowIfDisposed();
        return staticIndex.TryResolve(sceneId, localId, out key);
    }

    /// <summary>按当前静态稳定键读取不可变静态视图；旧世代键拒绝。</summary>
    public bool TryGetStatic(StaticKey key, out StaticObjectView item)
    {
        ThrowIfDisposed();
        return staticIndex.TryGet(key, out item);
    }

    /// <summary>
    /// 公开创建：返回稳定 EntityHandle 并尾插密集热行；重复活体业务 ID、非法位置/体型返回默认句柄且不覆盖旧实体。
    /// 回调或存在排队写时创建在下一个前进 Tick 提交，期间不可见。
    /// </summary>
    public EntityHandle Create(long entityId, Position initialPosition, ShapeConfig shape)
    {
        ThrowIfDisposed();
        if (ShouldQueue)
        {
            int provisionalRow = host.DenseRowCount + pendingCreates.Count;
            EntityHandle staged = host.PublicStagePendingCreate(entityId, initialPosition, shape, provisionalRow);
            if (staged != default)
            {
                pendingCreates.Add(staged);
            }
            return staged;
        }
        EntityHandle created = host.PublicCreate(entityId, initialPosition, shape);
        DispatchNewBatches();
        return created;
    }

    /// <summary>公开注销：真实撤销预约/证书、清除 A08 成员、尾行补位并发布净差量；旧代句柄拒绝。</summary>
    public WriteStatus Remove(EntityHandle handle)
    {
        ThrowIfDisposed();
        if (ShouldQueue)
        {
            if (!IsWritableEntity(handle))
            {
                return WriteStatus.InvalidHandle;
            }
            queued.Add(new QueuedWrite { Kind = QueuedKind.Remove, Entity = handle });
            return WriteStatus.Queued;
        }
        WriteStatus status = host.PublicRemove(handle);
        DispatchNewBatches();
        return status;
    }

    /// <summary>只提交权威表现坐标：有效证书窗口内只写 A03 姿态不续签、不换格；窗口外保守重核后发布实际差量。</summary>
    public WriteStatus SetPosition(EntityHandle handle, Position position)
    {
        ThrowIfDisposed();
        if (ShouldQueue)
        {
            if (!IsWritableEntity(handle))
            {
                return WriteStatus.InvalidHandle;
            }
            if (!IsFinite(position))
            {
                return WriteStatus.InvalidInput;
            }
            queued.Add(new QueuedWrite { Kind = QueuedKind.SetPosition, Entity = handle, Position = position });
            return WriteStatus.Queued;
        }
        WriteStatus status = host.SetPosition(handle, position);
        DispatchNewBatches();
        return status;
    }

    /// <summary>只提交有效刚体朝向：推进姿态版本、撤销旧证书、失效旧计划与旧覆盖证明并按新朝向重算实际 G。</summary>
    public WriteStatus SetOrientation(EntityHandle handle, Rotation orientation)
    {
        ThrowIfDisposed();
        if (ShouldQueue)
        {
            if (!IsWritableEntity(handle))
            {
                return WriteStatus.InvalidHandle;
            }
            if (!IsValidRotation(orientation))
            {
                return WriteStatus.InvalidInput;
            }
            queued.Add(new QueuedWrite { Kind = QueuedKind.SetOrientation, Entity = handle, Orientation = orientation });
            return WriteStatus.Queued;
        }
        WriteStatus status = host.PublicSetOrientation(handle, orientation);
        DispatchNewBatches();
        return status;
    }

    /// <summary>提交有效体型变化：推进形状版本、失效旧计划与旧覆盖证明、按新体型重建实际 G 并发布差量。</summary>
    public WriteStatus SetShape(EntityHandle handle, ShapeConfig shape)
    {
        ThrowIfDisposed();
        if (ShouldQueue)
        {
            if (!IsWritableEntity(handle))
            {
                return WriteStatus.InvalidHandle;
            }
            if (!IsValidShape(shape))
            {
                return WriteStatus.InvalidInput;
            }
            queued.Add(new QueuedWrite { Kind = QueuedKind.SetShape, Entity = handle, Shape = shape });
            return WriteStatus.Queued;
        }
        WriteStatus status = host.PublicSetShape(handle, shape);
        DispatchNewBatches();
        return status;
    }

    /// <summary>替换运动计划：撤销旧证书与旧票，按新计划重签并登记 A12；旧票不再有效，同计划无操作仍按真实路径处理。</summary>
    public WriteStatus SetMotion(EntityHandle handle, MotionPlan plan)
    {
        ThrowIfDisposed();
        if (ShouldQueue)
        {
            if (!IsWritableEntity(handle))
            {
                return WriteStatus.InvalidHandle;
            }
            if (!IsValidMotionPlan(plan))
            {
                return WriteStatus.InvalidInput;
            }
            queued.Add(new QueuedWrite { Kind = QueuedKind.SetMotion, Entity = handle, Plan = plan });
            return WriteStatus.Queued;
        }
        WriteStatus status = host.PublicSetMotion(handle, plan);
        DispatchNewBatches();
        return status;
    }

    /// <summary>原子失效运动证据：撤销旧证书与预约，保守重核当前实际值并清除可信计划，无向前安全窗口。</summary>
    public WriteStatus InvalidateMotion(EntityHandle handle)
    {
        ThrowIfDisposed();
        if (ShouldQueue)
        {
            if (!IsWritableEntity(handle))
            {
                return WriteStatus.InvalidHandle;
            }
            queued.Add(new QueuedWrite { Kind = QueuedKind.InvalidateMotion, Entity = handle });
            return WriteStatus.Queued;
        }
        WriteStatus status = host.PublicInvalidateMotion(handle);
        DispatchNewBatches();
        return status;
    }

    /// <summary>按本世界业务 ID 查询实际已提交的 A01 槽表映射；不返回预存的 Create 结果，死亡后查无，复生返回新代。</summary>
    public bool TryFindById(long entityId, out EntityHandle handle)
    {
        ThrowIfDisposed();
        return host.PublicTryFindById(entityId, out handle);
    }

    /// <summary>
    /// 显式登记独立观察者；只建立本观察者 V/U，不创建任何实体。
    /// 回调期间或存在待应用排队写时静默拒绝并返回默认句柄且无副作用（合同允许的失败登记语义）；
    /// 调用方须在回调外且下一前进 Tick 已排空或 AbortPending 后重试。
    /// </summary>
    public ObserverHandle RegisterObserver(ViewSpec view)
    {
        ThrowIfDisposed();
        if (ShouldQueue)
        {
            return default(ObserverHandle);
        }
        ObserverHandle observer = host.RegisterObserver(view);
        DispatchNewBatches();
        return observer;
    }

    /// <summary>更新独立观察者视域；只改本观察者 V/U 并归约本人净区带，不改变其他观察者或实体登记。</summary>
    public WriteStatus UpdateObserver(ObserverHandle observer, ViewSpec view)
    {
        ThrowIfDisposed();
        if (ShouldQueue)
        {
            if (!host.PublicIsValidObserver(observer))
            {
                return WriteStatus.InvalidHandle;
            }
            if (!host.PublicIsValidView(view))
            {
                return WriteStatus.InvalidInput;
            }
            queued.Add(new QueuedWrite { Kind = QueuedKind.UpdateObserver, Observer = observer, View = view });
            return WriteStatus.Queued;
        }
        WriteStatus status = host.UpdateObserver(observer, view);
        DispatchNewBatches();
        return status;
    }

    /// <summary>销毁独立观察者；不影响其他观察者、世界登记或已发布版本，旧柄永久失效。</summary>
    public WriteStatus RemoveObserver(ObserverHandle observer)
    {
        ThrowIfDisposed();
        if (ShouldQueue)
        {
            if (!host.PublicIsValidObserver(observer))
            {
                return WriteStatus.InvalidHandle;
            }
            queued.Add(new QueuedWrite { Kind = QueuedKind.RemoveObserver, Observer = observer });
            return WriteStatus.Queued;
        }
        WriteStatus status = host.PublicRemoveObserver(observer);
        DispatchNewBatches();
        return status;
    }

    /// <summary>单查已提交区带：活体无关注 Hidden，实体失效/旧代/异世界或无效观察者 NotFound。</summary>
    public Zone GetState(ObserverHandle observer, EntityHandle entity)
    {
        ThrowIfDisposed();
        return host.PublicGetState(observer, entity);
    }

    /// <summary>批量读取可见实体：只读本观察者局部记录不扫描世界；容量不足返回 Required 且 Written=0、目标不变；版本为当前发布版本。</summary>
    public ReadCount GetVisible(ObserverHandle observer, Span<EntityHandle> destination)
    {
        ThrowIfDisposed();
        return host.PublicGetVisible(observer, destination);
    }

    /// <summary>批量读取仅预载实体（不含可见）：只读局部记录；容量不足原子返回 Required 且 Written=0、目标不变。</summary>
    public ReadCount GetPreload(ObserverHandle observer, Span<EntityHandle> destination)
    {
        ThrowIfDisposed();
        return host.PublicGetPreload(observer, destination);
    }

    /// <summary>
    /// 显式推进宿主时钟：倒退返回 Backwards 无副作用；同刻返回 Unchanged 不重投；回调内嵌套返回 Reentrant 不消费排队写；
    /// 前进时先在下一事务应用排队写，再推进真实 A11/A12 到期与发布，只有版本前进时才返回 Published。
    /// </summary>
    public TickStatus Tick(long nowTick)
    {
        ThrowIfDisposed();
        if (dispatchDepth > 0)
        {
            return TickStatus.Reentrant;
        }
        long oldTick = host.NowTick;
        if (nowTick < oldTick)
        {
            return TickStatus.Backwards;
        }
        if (nowTick == oldTick)
        {
            return TickStatus.Unchanged;
        }
        long versionBefore = host.PublishedVersion;
        ApplyQueued();
        HostTickResult result = host.Tick(nowTick);
        if (result.Status == HostTickStatus.Backwards)
        {
            return TickStatus.Backwards;
        }
        DispatchNewBatches();
        return host.PublishedVersion > versionBefore ? TickStatus.Published : TickStatus.Unchanged;
    }

    /// <summary>
    /// 丢弃未发布操作：回调外清空全部排队写、暂存批与 A23 未提交候选，保留已提交版本/时间/观察者；
    /// 回调内只影响回调内已受理的排队写与暂存创建（不触碰回调前暂存批），不回拨已提交版本。
    /// </summary>
    public void AbortPending()
    {
        ThrowIfDisposed();
        queued.Clear();
        pendingCreates.Clear();
        if (dispatchDepth > 0)
        {
            host.PublicAbortStagedCreates();
            return;
        }
        host.AbortPending();
    }

    /// <summary>
    /// 在事务边界以真实参考调度器重建当前有效预约，返回回退结果；不改变 AOI 已发布版本。
    /// 回调期间或存在待应用排队写/待发布创建时拒绝：返回 Status=Failed 且 ProviderId/预约/当前版本不变，调用方须稍后重试。
    /// </summary>
    public DueFallbackResult FallbackToReference()
    {
        ThrowIfDisposed();
        if (ShouldQueue)
        {
            return new DueFallbackResult(FallbackStatus.Failed, host.ProviderId, 0, 0, 0, host.NowTick);
        }
        DueFallbackResult result = host.FallbackToReference();
        DispatchNewBatches();
        return result;
    }

    /// <summary>读取已提交实体的姿态/形状/实际 G/计划与证书快照，用于外部核对真实空间；旧代或未登记返回 false。</summary>
    public bool TryGetPublishedEntity(EntityHandle handle, out HostEntitySnapshot snapshot)
    {
        ThrowIfDisposed();
        return host.TryGetPublishedEntity(handle, out snapshot);
    }

    /// <summary>读取已提交版本某成员格的真实动态桶内容（只读快照），用于外部核对桶成员；不提供修改入口。</summary>
    public ReadCount ReadPublishedCell(CellKey cell, Span<EntityHandle> destination)
    {
        ThrowIfDisposed();
        return host.ReadPublishedCell(cell, destination);
    }

    /// <summary>查询当前有效真实调度票据与期限。</summary>
    public bool TryGetAppointment(EntityHandle handle, out EntityAppointment appointment)
    {
        ThrowIfDisposed();
        return host.TryGetAppointment(handle, out appointment);
    }

    /// <summary>查询当前有效安全证书。</summary>
    public bool TryGetCertificate(EntityHandle handle, out SafetyCertificate certificate)
    {
        ThrowIfDisposed();
        return host.TryGetCertificate(handle, out certificate);
    }

    /// <summary>查询 A15 归约后的观察者粗区带（用于与 GetState 交叉核对）；无效观察者或失效实体返回 false。</summary>
    public bool TryGetObserverZone(ObserverHandle observer, EntityHandle entity, out Zone zone)
    {
        ThrowIfDisposed();
        return host.TryGetObserverZone(observer, entity, out zone);
    }

    /// <summary>读取实体当前 A07 唯一动态路由（Fine/Coarse/Large）。</summary>
    public bool TryGetDynamicRoute(EntityHandle entity, out DynamicRoute route)
    {
        ThrowIfDisposed();
        return host.TryGetDynamicRoute(entity, out route);
    }

    /// <summary>暂存实体完整实际细格覆盖更新到 A07；提交前不改变路由、观察者或发布版本。</summary>
    public WriteStatus StageLayerCoverage(EntityHandle entity, ReadOnlySpan<BakedCell> coverage)
    {
        ThrowIfDisposed();
        if (ShouldQueue)
        {
            return WriteStatus.Conflict;
        }
        return host.StageLayerCoverage(entity, coverage);
    }

    /// <summary>暂存精确姿态写入，待 CommitPending 与其他暂存操作合并为一次发布。</summary>
    public WriteStatus StageSetPosition(EntityHandle entity, Position position)
    {
        ThrowIfDisposed();
        if (ShouldQueue)
        {
            return WriteStatus.Conflict;
        }
        return host.StageSetPosition(entity, position);
    }

    /// <summary>暂存运动计划替换，待 CommitPending 统一提交。</summary>
    public WriteStatus StageSetMotion(EntityHandle entity, MotionPlan plan)
    {
        ThrowIfDisposed();
        if (ShouldQueue)
        {
            return WriteStatus.Conflict;
        }
        return host.StageSetMotion(entity, plan);
    }

    /// <summary>暂存实体注销，待 CommitPending 统一提交；整批预检失败时整批不应用。</summary>
    public WriteStatus StageRemove(EntityHandle entity)
    {
        ThrowIfDisposed();
        if (ShouldQueue)
        {
            return WriteStatus.Conflict;
        }
        return host.StageRemove(entity);
    }

    /// <summary>暂存同批观察者视域更新，与同批成员/覆盖变化合并一次归约。</summary>
    public WriteStatus StageObserverUpdate(ObserverHandle observer, ViewSpec view)
    {
        ThrowIfDisposed();
        if (ShouldQueue)
        {
            return WriteStatus.Conflict;
        }
        return host.StageObserverUpdate(observer, view);
    }

    /// <summary>提交全部暂存操作为单个完整版本并交付净批次；回调内或存在排队写/待发布创建时拒绝，避免跨事务提前提交。</summary>
    public HostBatchCommitResult CommitPending()
    {
        ThrowIfDisposed();
        if (ShouldQueue)
        {
            return new HostBatchCommitResult(HostBatchStatus.InvalidInput, 0, host.PublishedVersion);
        }
        HostBatchCommitResult result = host.CommitPending();
        DispatchNewBatches();
        return result;
    }

    /// <summary>
    /// 显式应用实体完整实际细格覆盖到 A07，经装配层发布粗格差量；Large 覆盖移动仍触发双观察者净变化。
    /// 回调期间或存在待应用排队写/待发布创建时不立即生效：返回 Status=Conflict 的 LayerDecision（Version 为当前
    /// A07 版本、Route 为当前路由或 None、其余计数为 0），不修改路由/观察者/发布版本、不触发嵌套通知；调用方须在
    /// 回调外且下一前进 Tick 已排空或 AbortPending 后重试。
    /// </summary>
    public LayerDecision UpdateLayerCoverage(EntityHandle entity, ReadOnlySpan<BakedCell> coverage)
    {
        ThrowIfDisposed();
        if (ShouldQueue)
        {
            DynamicRoute currentRoute;
            DynamicRoute route = host.TryGetDynamicRoute(entity, out currentRoute) ? currentRoute : DynamicRoute.None;
            return new LayerDecision(host.LayerRouterVersion, LayerRouteStatus.Conflict, route, false, 0, 0, 0, 0);
        }
        LayerDecision decision = host.UpdateLayerCoverage(entity, coverage);
        DispatchNewBatches();
        return decision;
    }

    /// <summary>
    /// A24 外部精判覆盖构造：统一按宿主 options.Layer 标记本次覆盖格，与发布格/观察者层一致；
    /// coverageProved=false 或显式覆盖签名过期时明确 IsComplete=false 供回退。
    /// </summary>
    public bool TryBuildPrecisionCoverage(EntityHandle entity, bool coverageProved, out PrecisionCoverage coverage)
    {
        ThrowIfDisposed();
        return host.PublicTryBuildPrecisionCoverage(entity, coverageProved, out coverage);
    }

    /// <summary>
    /// A24 外部精判入口：基于当前已提交版本、完整/回退覆盖与真实几何调用 A16；
    /// 完整证明快路不构建 B，证明不足/IsComplete=false 回退真实精判，结论只读且不反写粗区带或空间登记。
    /// </summary>
    public bool TryEvaluatePrecision(
        ObserverHandle observer,
        EntityHandle entity,
        IPrecisionView view,
        bool coverageProved,
        out PrecisionResult result)
    {
        ThrowIfDisposed();
        return host.PublicTryEvaluatePrecision(observer, entity, view, coverageProved, out result);
    }

    internal bool TryGetDenseRowIndex(EntityHandle handle, out int denseIndex)
    {
        return host.PublicTryGetDenseRow(handle, out denseIndex);
    }

    internal bool TryGetDenseHandleAt(int denseIndex, out EntityHandle handle)
    {
        return host.PublicTryGetDenseHandle(denseIndex, out handle);
    }

    private bool ShouldQueue => dispatchDepth > 0 || queued.Count > 0 || pendingCreates.Count > 0;

    private bool IsWritableEntity(EntityHandle handle)
    {
        if (host.PublicIsLiveEntity(handle))
        {
            return true;
        }
        for (int i = 0; i < pendingCreates.Count; i++)
        {
            if (pendingCreates[i] == handle)
            {
                return true;
            }
        }
        return false;
    }

    private void ApplyQueued()
    {
        if (queued.Count == 0 && pendingCreates.Count == 0)
        {
            return;
        }
        QueuedWrite[] operations = queued.ToArray();
        queued.Clear();
        if (pendingCreates.Count > 0)
        {
            EntityHandle[] creates = pendingCreates.ToArray();
            pendingCreates.Clear();
            if (host.PublicFinalizePendingCreates(creates) > 0)
            {
                DispatchNewBatches();
            }
        }
        for (int i = 0; i < operations.Length; i++)
        {
            if (pendingCreates.Count > 0)
            {
                for (int j = operations.Length - 1; j >= i; j--)
                {
                    queued.Insert(0, operations[j]);
                }
                break;
            }
            ApplyQueuedOperation(operations[i]);
        }
    }

    private void ApplyQueuedOperation(QueuedWrite operation)
    {
        switch (operation.Kind)
        {
            case QueuedKind.SetPosition:
                ExecuteSetPosition(operation.Entity, operation.Position);
                break;
            case QueuedKind.SetMotion:
                ExecuteSetMotion(operation.Entity, operation.Plan);
                break;
            case QueuedKind.SetOrientation:
                ExecuteSetOrientation(operation.Entity, operation.Orientation);
                break;
            case QueuedKind.SetShape:
                ExecuteSetShape(operation.Entity, operation.Shape);
                break;
            case QueuedKind.InvalidateMotion:
                ExecuteInvalidateMotion(operation.Entity);
                break;
            case QueuedKind.Remove:
                ExecuteRemove(operation.Entity);
                break;
            case QueuedKind.UpdateObserver:
                ExecuteUpdateObserver(operation.Observer, operation.View);
                break;
            case QueuedKind.RemoveObserver:
                ExecuteRemoveObserver(operation.Observer);
                break;
            case QueuedKind.ImportStatic:
                staticIndex.Import(operation.Package);
                break;
            case QueuedKind.UnloadStatic:
                staticIndex.Unload(operation.SceneId);
                break;
        }
    }

    private void ExecuteSetPosition(EntityHandle entity, Position position)
    {
        host.SetPosition(entity, position);
        DispatchNewBatches();
    }

    private void ExecuteSetMotion(EntityHandle entity, MotionPlan plan)
    {
        host.PublicSetMotion(entity, plan);
        DispatchNewBatches();
    }

    private void ExecuteSetOrientation(EntityHandle entity, Rotation orientation)
    {
        host.PublicSetOrientation(entity, orientation);
        DispatchNewBatches();
    }

    private void ExecuteSetShape(EntityHandle entity, ShapeConfig shape)
    {
        host.PublicSetShape(entity, shape);
        DispatchNewBatches();
    }

    private void ExecuteInvalidateMotion(EntityHandle entity)
    {
        host.PublicInvalidateMotion(entity);
        DispatchNewBatches();
    }

    private void ExecuteRemove(EntityHandle entity)
    {
        host.PublicRemove(entity);
        DispatchNewBatches();
    }

    private void ExecuteUpdateObserver(ObserverHandle observer, ViewSpec view)
    {
        host.UpdateObserver(observer, view);
        DispatchNewBatches();
    }

    private void ExecuteRemoveObserver(ObserverHandle observer)
    {
        host.PublicRemoveObserver(observer);
        DispatchNewBatches();
    }

    private void DispatchNewBatches()
    {
        IReadOnlyList<PublishedObserverBatch> batches = host.PublishedBatches;
        while (dispatchedBatchCount < batches.Count)
        {
            PublishedObserverBatch batch = batches[dispatchedBatchCount];
            dispatchedBatchCount++;
            DispatchBatch(batch);
        }
    }

    private void DispatchBatch(PublishedObserverBatch batch)
    {
        NetZoneBatch handler = Changed;
        if (handler == null || batch.Changes.Length == 0)
        {
            return;
        }
        ScratchBufferLease<ZoneChange> lease = callbackPool.Rent();
        try
        {
            lease.Append(batch.Changes);
            lease.Seal();
            ReadOnlySpan<ZoneChange> span = lease.Items;
            callbackBatchCount++;
            callbackChangeCount += batch.Changes.Length;
            Delegate[] invocationList = handler.GetInvocationList();
            dispatchDepth++;
            try
            {
                for (int i = 0; i < invocationList.Length; i++)
                {
                    NetZoneBatch callback = (NetZoneBatch)invocationList[i];
                    try
                    {
                        callback(batch.Observer, batch.Version, span);
                    }
                    catch (Exception exception)
                    {
                        callbackFailures.Add(new CallbackFailure(
                            batch.Observer,
                            batch.Version,
                            exception.GetType().Name + ": " + exception.Message));
                    }
                }
            }
            finally
            {
                dispatchDepth--;
            }
        }
        finally
        {
            lease.Release();
        }
    }

    private static bool IsFinite(Position position)
    {
        return double.IsFinite(position.X) && double.IsFinite(position.Y) && double.IsFinite(position.Z);
    }

    private static bool IsValidShape(ShapeConfig shape)
    {
        if (!IsFinite(shape.LocalCenter) || !IsFinite(shape.Size) ||
            !double.IsFinite(shape.Radius) || !double.IsFinite(shape.Height))
        {
            return false;
        }
        switch (shape.Kind)
        {
            case ShapeKind.Box:
                return shape.Size.X > 0 && shape.Size.Y > 0 && shape.Size.Z > 0;
            case ShapeKind.Sphere:
                return shape.Radius > 0;
            case ShapeKind.Capsule:
                return shape.Radius > 0 && shape.Height > 0;
            default:
                return false;
        }
    }

    private static bool IsValidRotation(Rotation rotation)
    {
        if (!double.IsFinite(rotation.X) || !double.IsFinite(rotation.Y) ||
            !double.IsFinite(rotation.Z) || !double.IsFinite(rotation.W))
        {
            return false;
        }
        double normSq = rotation.X * rotation.X + rotation.Y * rotation.Y +
            rotation.Z * rotation.Z + rotation.W * rotation.W;
        return double.IsFinite(normSq) && Math.Abs(normSq - 1.0) <= 1e-6;
    }

    private static bool IsValidMotionPlan(MotionPlan plan)
    {
        if (!IsFinite(plan.VelocityPerSecond) || plan.ValidUntilTick < 0 || plan.Revision < 0)
        {
            return false;
        }
        return plan.Trust == MotionTrust.InstantaneousOnly || plan.Trust == MotionTrust.GuaranteedLinear;
    }

    private void ThrowIfDisposed()
    {
        if (!disposed && disposeRequested && dispatchDepth == 0)
        {
            DisposeCore();
        }
        if (disposed)
        {
            throw new ObjectDisposedException(nameof(PublicAoiWorld));
        }
    }

    /// <summary>
    /// 释放真实调度器并停止接收外部调用；重复释放安全。回调内调用不立即释放（延后到当前回调批次结束后的
    /// 下一次非回调公开入口执行），保证本批后续订阅者仍看到完整已提交世界；未提交排队写在延后释放时丢弃。
    /// </summary>
    public void Dispose()
    {
        if (disposed)
        {
            return;
        }
        if (dispatchDepth > 0)
        {
            disposeRequested = true;
            return;
        }
        DisposeCore();
    }

    private void DisposeCore()
    {
        if (disposed)
        {
            return;
        }
        disposed = true;
        disposeRequested = false;
        queued.Clear();
        pendingCreates.Clear();
        host.Dispose();
    }
}
