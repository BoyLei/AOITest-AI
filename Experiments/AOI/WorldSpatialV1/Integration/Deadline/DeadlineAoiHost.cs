using System;
using System.Collections.Generic;
using WorldSpatial.V1.Contracts;
using WorldSpatial.V1.Deadline;
using WorldSpatial.V1.Deadline.EntityDue;
using WorldSpatial.V1.DynamicBackend.FatRegion;
using WorldSpatial.V1.Geometry;
using WorldSpatial.V1.Membership.Delta;
using WorldSpatial.V1.Membership.LayerRouter;
using WorldSpatial.V1.MovementInput;
using WorldSpatial.V1.ObserverChanges;
using WorldSpatial.V1.Observers.Reducer;
using WorldSpatial.V1.ObserverSubscriptions;
using WorldSpatial.V1.Ports;
using WorldSpatial.V1.Prediction.Boundaries;
using WorldSpatial.V1.Prediction.Safety;
using WorldSpatial.V1.Publication;
using WorldSpatial.V1.Storage.Rows;

namespace WorldSpatial.V1.Integration.Deadline;

/// <summary>
/// A23 正式宿主子集：真实 A03 姿态/计划入口、A08 实际动态登记、A10 证书、A11/A12 真实时间轮调度、
/// A13/A14/A15 观察者订阅与净区带归约、A18 完整版本发布；显式 Tick 驱动逐实体到期、保守重核与双观察者通知。
/// </summary>
public sealed partial class DeadlineAoiHost : IDisposable
{
    /// <summary>同时实现 A13 成员只读源与 A14 发布快照源，均读取 A18 已提交版本。</summary>
    private sealed class PublicationMemberSource : ICellMemberSource, ICellSnapshotSource
    {
        private readonly SpatialPublication publication;
        private readonly DeadlineAoiHost host;
        private EntityHandle[] buffer;

        public PublicationMemberSource(SpatialPublication publication, DeadlineAoiHost host)
        {
            this.host = host;
            this.publication = publication;
        }

        public long Version => publication.PublishedVersion;

        public void ReadCell(CellKey cell, List<EntityHandle> destination)
        {
            destination.Clear();
            // 单写者同步读取，仅复制本次写入的值，A13/A14 不持有此临时数组。
            buffer ??= new EntityHandle[16];
            ReadCount count = host.ReadActiveCell(cell, buffer);
            if (count.Status == ReadStatus.InsufficientCapacity)
            {
                buffer = new EntityHandle[count.Required];
                count = host.ReadActiveCell(cell, buffer);
            }
            for (int i = 0; i < count.Written; i++)
            {
#if C2_ATOMIC_TEST
                global::WorldSpatial.V1.Contracts.X07StructureDiagnostics.Count("Legacy.Visit.Local.DeadlineAoiHost.50", 1);
#endif
                destination.Add(buffer[i]);
            }
        }
    }

    /// <summary>
    /// 按 PredictionEnabled 统一 A23 与 A24 扩展对 A10 安全协调的入口：
    /// On 原样委托真实安全窗口；Off 不签发证书、不调用预测，只保留无证书普通样本保守重核与运动变更真实写入。
    /// </summary>
    private sealed class SafetyGate
    {
        private readonly EntityDueBook dueBook;
        private readonly MovementInputStore movement;
        private readonly FatRegionBackend backend;
        private readonly SafetyWindowBook inner;
        internal bool DirectHost {set=>inner.DirectHost=value;}
        private readonly bool predictionEnabled;

        public SafetyGate(EntityDueBook dueBook, MovementInputStore movement, FatRegionBackend backend, SafetyWindowBook inner, bool predictionEnabled)
        {
            this.dueBook = dueBook;
            this.movement = movement;
            this.backend = backend;
            this.inner = inner;
            this.predictionEnabled = predictionEnabled;
        }

        internal WriteStatus TryTurn(EntityHandle e, in EntitySnapshot state, MotionPlan next)
        {
            if (!predictionEnabled || !state.HasMotionPlan || !movement.Handles.TryResolveWritable(e, out _))
                return WriteStatus.InvalidInput;
            if (next.ValidUntilTick != state.MotionPlan.ValidUntilTick
                || !dueBook.TryPrepareFutureRetag(e,state.MotionPlan.Revision,next.ValidUntilTick,next.Revision,out var ticket)
                || !inner.TryTurnWithinWindow(e,in state,next,dueBook.NowTick)) return WriteStatus.InvalidInput;
            if (movement.SetMotion(e,next) != WriteStatus.Queued) return WriteStatus.Conflict;
            movement.Commit();
            dueBook.RetagPreparedFuture(ticket,next.Revision);
            return WriteStatus.Queued;
        }

        internal WriteStatus TryOrient(EntityHandle entity, in EntitySnapshot state, Rotation orientation, Position? finalPosition=null)
        {
            if (!predictionEnabled || !state.HasMotionPlan || !movement.Handles.TryResolveWritable(entity, out _)
                || !dueBook.TryPrepareFutureRetag(entity,state.MotionPlan.Revision,state.MotionPlan.ValidUntilTick,
                    state.MotionPlan.Revision,out _)
                || !inner.TryOrientWithinWindow(entity,in state,orientation,dueBook.NowTick,finalPosition))
                return WriteStatus.InvalidInput;
            // A simultaneous final position/orientation is written once, retaining the proven
            // original plan and physical ticket; the existing pure rotation path is unchanged.
            WriteStatus written=finalPosition.HasValue && finalPosition.Value!=state.Position
                ? movement.ApplyEffectiveTransform(entity,finalPosition.Value,orientation,state.Shape,clearMotion:false)
                : movement.SetOrientation(entity,orientation);
            if (written != WriteStatus.Queued) return WriteStatus.Conflict;
            movement.Commit();
            return WriteStatus.Queued;
        }

#if AOI_INTEREST_R2
        /// <summary>仅原子批稳定点调用。首次覆盖成功后才记录代次，未覆盖仍交普通维护。</summary>
        internal bool TryMoveCoveredPoint(EntityHandle entity, Position position, int count, int closedIndex, in EntitySnapshot.StateRow state,
            out WriteStatus result)
        {
            result = WriteStatus.Conflict;
            if (!dueBook.CanTryCoveredPoint(entity, out bool first) ||
                !inner.TryMoveCoveredPoint(entity, position, dueBook.NowTick, count, closedIndex, in state, out result))
            {
                return false;
            }

            if (first && result == WriteStatus.Queued)
            {
                dueBook.RecordFirstCoveredPoint(entity);
            }
            return true;
        }
#endif

        public int CertificateCount => inner.CertificateCount;

        public long IssuedCertificateCount => inner.IssuedCertificateCount;

        public long BoundaryPredictionCount => inner.BoundaryPredictionCount;

        public long PoseOnlySampleCount => inner.PoseOnlySampleCount;

        public long RecheckSampleCount => inner.RecheckSampleCount;

        public bool RevokeCertificate(EntityHandle entity)
        {
            return inner.RevokeCertificate(entity);
        }

        public SafetySampleResult ApplyOrdinarySample(EntityHandle entity, Position position, long nowTick, int acceptedWriteCount)
        {
            return inner.ApplyOrdinarySample(entity, position, nowTick, acceptedWriteCount);
        }

        internal SafetySampleResult ApplyOrdinarySampleFromSnapshot(EntityHandle entity, Position position, long nowTick,
#if NET7_0_OR_GREATER && !UNITY_5_3_OR_NEWER
            int acceptedWriteCount, scoped in EntitySnapshot snapshot, bool captureRegisteredCells,
            out ReadOnlySpan<CellKey> registeredBefore)
#else
            int acceptedWriteCount, in EntitySnapshot snapshot, bool captureRegisteredCells,
            out ReadOnlyMemory<CellKey> registeredBefore)
#endif
        {
            return inner.ApplyOrdinarySampleFromSnapshot(entity, position, nowTick, acceptedWriteCount, in snapshot,
                captureRegisteredCells, out registeredBefore);
        }

        public SafetyOperationResult ApplyMotionChange(EntityHandle entity, MotionPlan plan, long nowTick)
        {
            if (predictionEnabled)
            {
                return inner.ApplyMotionChange(entity, plan, nowTick);
            }
            return ApplyMotionChangeWithoutPrediction(entity, plan, nowTick);
        }

        public SafetyOperationResult ApplyOrientationChange(EntityHandle entity, Rotation orientation, long nowTick)
        {
            return inner.ApplyOrientationChange(entity, orientation, nowTick);
        }

        internal SafetyOperationResult ApplyFrameOrientation(EntityHandle entity, Rotation orientation, long nowTick, Position? position, int acceptedPoseWrites)
        {
            return inner.ApplyFrameOrientation(entity, orientation, nowTick, position, acceptedPoseWrites);
        }

        internal SafetyOperationResult ApplyEffectiveTransform(EntityHandle entity, Position position, Rotation orientation, ShapeConfig shape, long nowTick)
            => inner.ApplyEffectiveTransform(entity, position, orientation, shape, nowTick);

        public SafetyOperationResult ApplyShapeChange(EntityHandle entity, ShapeConfig shape, long nowTick)
        {
            return inner.ApplyShapeChange(entity, shape, nowTick);
        }

        public SafetyOperationResult NotifyInvalidation(EntityHandle entity, long nowTick)
        {
            return inner.NotifyInvalidation(entity, nowTick);
        }

        public SafetyIssueResult IssueCertificate(EntityHandle entity, long nowTick)
        {
            if (!predictionEnabled)
            {
                return new SafetyIssueResult(SafetyIssueStatus.Unproven, default);
            }
            return inner.IssueCertificate(entity, nowTick);
        }

        public bool TryGetCertificate(EntityHandle entity, out SafetyCertificate certificate)
        {
            return inner.TryGetCertificate(entity, out certificate);
        }

#if AOI_INTEREST_R2
        /// <summary>交回自主时读取本次写入后的证书，公开查询仍只读发布版。</summary>
        internal bool TryGetWorkingCertificate(EntityHandle entity, out SafetyCertificate certificate)
        {
            return inner.TryGetWorkingCertificate(entity, out certificate);
        }
#endif

        internal long TickBeforeTransaction { get; private set; }

        internal void BeginCertificateTransaction()
        {
            // 提交中 A10 公开读仍返回旧证，判证时刻也要停在本批推进时间轮之前。
            TickBeforeTransaction = dueBook.NowTick;
            inner.BeginCertificateTransaction();
        }

        internal void CompleteCertificateTransaction() => inner.CompleteCertificateTransaction();

        internal void RollbackCertificateTransaction() => inner.RollbackCertificateTransaction();

        private SafetyOperationResult ApplyMotionChangeWithoutPrediction(EntityHandle entity, MotionPlan plan, long nowTick)
        {
            if (entity.Owner != dueBook.Owner || entity.Slot < 0 || entity.Generation <= 0)
            {
                return new SafetyOperationResult(SafetyOperationStatus.InvalidHandle, default);
            }
            if (nowTick < 0 || !IsValidMotion(plan))
            {
                return new SafetyOperationResult(SafetyOperationStatus.InvalidInput, default);
            }
            if (movement.TryGetPending(entity, out _))
            {
                return new SafetyOperationResult(SafetyOperationStatus.Conflict, default);
            }
            if (!movement.TryGetLatest(entity, out EntitySnapshot snapshot) ||
                !backend.TryGetReservation(entity, out _))
            {
                return new SafetyOperationResult(SafetyOperationStatus.NotRegistered, default);
            }
            FatRegionResult invalidated = backend.InvalidateMotion(entity, nowTick);
            if (IsBackendFailure(invalidated.Outcome))
            {
                return new SafetyOperationResult(SafetyOperationStatus.Rejected, default);
            }
            RealPose current = new RealPose(
                entity,
                snapshot.Position,
                snapshot.Orientation,
                snapshot.PoseVersion,
                snapshot.ShapeVersion);
            FatRegionResult currentChecked = backend.ApplyActual(entity, current, snapshot.Shape, nowTick);
            if (IsBackendFailure(currentChecked.Outcome))
            {
                return new SafetyOperationResult(SafetyOperationStatus.Rejected, default);
            }
            FatRegionResult applied = backend.ApplyMotion(entity, plan, nowTick);
            if (IsBackendFailure(applied.Outcome))
            {
                return new SafetyOperationResult(SafetyOperationStatus.Rejected, default);
            }
            WriteStatus write = movement.SetMotion(entity, plan);
            if (write != WriteStatus.Queued)
            {
                return new SafetyOperationResult(SafetyOperationStatus.Rejected, default);
            }
            movement.Commit();
            return new SafetyOperationResult(SafetyOperationStatus.AppliedNoWindow, default);
        }

        private static bool IsValidMotion(MotionPlan plan)
        {
            return IsFinite(plan.VelocityPerSecond) &&
                plan.ValidUntilTick >= 0 &&
                (plan.Trust == MotionTrust.InstantaneousOnly || plan.Trust == MotionTrust.GuaranteedLinear);
        }

        private static bool IsFinite(Position value)
        {
            return double.IsFinite(value.X) && double.IsFinite(value.Y) && double.IsFinite(value.Z);
        }

        private static bool IsBackendFailure(FatRegionOutcome outcome)
        {
            return outcome == FatRegionOutcome.InvalidHandle ||
                outcome == FatRegionOutcome.InvalidInput ||
                outcome == FatRegionOutcome.NotRegistered ||
                outcome == FatRegionOutcome.AlreadyRegistered ||
                outcome == FatRegionOutcome.MembershipRejected;
        }
    }

    private readonly WorldSession owner;
    private readonly DeadlineHostOptions options;
    private readonly RegionLimits regions;
    private readonly CellMembershipIndex membership;
    private readonly OnDemandGeometry geometry;
    private readonly FatRegionSettings settings;
    private readonly FatRegionBackend backend;
    private readonly MovementInputStore movement;
    private readonly DenseHandleRows denseRows;
    private readonly SafetyGate safety;
    private readonly EntityDueBook dueBook;
    private readonly SpatialPublication publication;
    private readonly PublicationMemberSource memberSource;
    private readonly ObserverSubscriptionRegistry subscriptions;
    private readonly ObserverChangeDispatcher dispatcher;
    private readonly ObserverZoneReducer reducer;
    private readonly List<PublishedObserverBatch> publishedBatches = new();
    private EntityDue[] dueScratch;
    private bool transactionStaging;
    private long processedDueCount;
    private long observerSyncFailures;
    private bool disposed;

    /// <summary>创建真实装配的 A23 宿主；配置校验失败、字段非法或依赖构造失败立即抛出参数异常。</summary>
    public DeadlineAoiHost(WorldSession owner, DeadlineProviderKind provider, DeadlineHostOptions options = null)
        : this(owner, provider, options, false) { }

    internal DeadlineAoiHost(WorldSession owner, DeadlineProviderKind provider, DeadlineHostOptions options, bool publicWheel)
    {
        if (owner.WorldId <= 0 || owner.SessionId <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(owner));
        }
        if (provider != DeadlineProviderKind.FishMMO)
        {
            throw new ArgumentOutOfRangeException(nameof(provider));
        }
        this.owner = owner;
        this.options = options ?? new DeadlineHostOptions();
        if (this.options.Capacity <= 0 || this.options.Capacity > int.MaxValue / 4 ||
            this.options.CellWidth <= 0 || this.options.SafetyMargin < 0 ||
            this.options.TicksPerSecond <= 0 || this.options.PredictionLimitTicks <= 0 || this.options.FishSpokes <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(options));
        }
        // 历史版本保留长度只取初始提示，必须在任何大容器分配前验证四倍算术。
        int journalCapacity = Math.Max(64, checked(this.options.Capacity * 4));
        regions = new RegionLimits(this.options.VisibleTicks, this.options.PreloadTicks, this.options.ExternalTicks);
        // Bound each public prediction before issuing its certificate. Long plans
        // remain valid and can be rechecked at the end of each proven window.
        long predictionWindow = publicWheel && this.options.PredictionEnabled
            ? Math.Min(this.options.PredictionLimitTicks, int.MaxValue)
            : this.options.PredictionLimitTicks;
        membership = new CellMembershipIndex(owner);
        geometry = new OnDemandGeometry();
        settings = new FatRegionSettings(this.options.Layer, this.options.CellWidth, this.options.SafetyMargin,
            this.options.TicksPerSecond, predictionWindow);
        backend = new FatRegionBackend(owner, membership, geometry, settings);
        movement = new MovementInputStore(owner, this.options.Capacity);
        denseRows = new DenseHandleRows(movement.Handles, this.options.Capacity);
        var safetyWindows = new SafetyWindowBook(owner, movement, backend, regions);
        dueBook = new EntityDueBook(owner, provider, this.options.Capacity, this.options.StartTick, this.options.FishSpokes, publicWheel);
        safety = new SafetyGate(dueBook, movement, backend, safetyWindows, this.options.PredictionEnabled);
        publication = SpatialPublication.Create(owner, journalCapacity);
        memberSource = new PublicationMemberSource(publication, this);
        subscriptions = new ObserverSubscriptionRegistry(owner, this.options.CellWidth, memberSource, IsLiveEntity, this.options.Layer);
        dispatcher = new ObserverChangeDispatcher(owner, memberSource, 0);
        reducer = new ObserverZoneReducer(owner);
        dispatcher.PreparedMemberFlow += OnMemberFlow;
        dueScratch = new EntityDue[Math.Max(4, this.options.Capacity)];
        InitializeSupplementFields();
    }

    /// <summary>本宿主世界会话。</summary>
    public WorldSession Owner => owner;

    /// <summary>本世界会话的真实调度后端种类，构造后固定。</summary>
    public DeadlineProviderKind ProviderKind => dueBook.ProviderKind;

    /// <summary>当前真实 provider 标识。</summary>
    public string ProviderId => dueBook.ProviderId;

    /// <summary>当前权威绝对 tick，与真实调度器共享同一时钟。</summary>
    public long NowTick => dueBook.NowTick;

    /// <summary>已提交世界/观察者发布版本。</summary>
    public long PublishedVersion => publication.PublishedVersion;

    /// <summary>当前独立观察者数量。</summary>
    public int ObserverCount => subscriptions.ObserverCount;

    /// <summary>已累计处理的真实到期批数量。</summary>
    public long ProcessedDueCount => processedDueCount;

    /// <summary>所有已发布观察者净批次历史（按发布顺序，副本数组）。</summary>
    public IReadOnlyList<PublishedObserverBatch> PublishedBatches => publishedBatches;

    /// <summary>累计观察者分发同步失败次数。</summary>
    public long ObserverSyncFailures => observerSyncFailures;

    /// <summary>A08 直接几何标量计算次数。</summary>
    public long RegistrationScalarCount => geometry.RegistrationScalarCount;

    /// <summary>A08 构建精确 BodyGeometry 次数，正常路径应为 0。</summary>
    public long BodyBuildCount => backend.BodyBuildCount;

    /// <summary>A08 实际到期/复核次数。</summary>
    public long RecheckCount => backend.RecheckCount;

    /// <summary>A08 按实际输入重建 G 次数。</summary>
    public long RebuildCount => backend.RebuildCount;

    /// <summary>A08 预测扩展次数。</summary>
    public long ExpansionCount => backend.ExpansionCount;

    /// <summary>A08 预测截断次数。</summary>
    public long TruncationCount => backend.TruncationCount;

    /// <summary>A10/A09 预测次数。</summary>
    public long BoundaryPredictionCount => safety.BoundaryPredictionCount;

    /// <summary>A10 窗口内姿态专用样本次数。</summary>
    public long PoseOnlySampleCount => safety.PoseOnlySampleCount;

    /// <summary>A10 保守重核样本次数。</summary>
    public long RecheckSampleCount => safety.RecheckSampleCount;

    /// <summary>A10 累计签发（含重签）证书次数。</summary>
    public long IssuedCertificateCount => safety.IssuedCertificateCount;

    /// <summary>当前持有的有效或待重核安全证书数量（Off 模式恒为 0）。</summary>
    public int CertificateCount => safety.CertificateCount;

    /// <summary>A12 累计拒绝的无效/旧票投递数。</summary>
    public long RejectedDue => dueBook.RejectedDue;

    /// <summary>预约未被后端接收并已退回逐次重核的次数。</summary>
    public long AppointmentFailures { get; private set; }

    /// <summary>A18 已发布版本内当前成员格读取（供外部核对已提交快照）。</summary>
    public ReadCount ReadPublishedCell(CellKey cell, Span<EntityHandle> destination)
    {
        return ReadActiveCell(cell, destination);
    }

    /// <summary>清空本机保存的已发布净批次历史，不影响世界状态或其他观察者。</summary>
    public void ClearPublishedBatches()
    {
        publishedBatches.Clear();
    }

    /// <summary>局部密集行事务桥；统一原子Tick在最终接线卡负责开启与完成，不在本卡提前启用。</summary>
    internal void BeginDenseRowTransaction()
    {
        denseRows.BeginRowTransaction();
    }

    /// <summary>统一提交完成后的局部行确认。</summary>
    internal void CompleteDenseRowTransaction()
    {
        denseRows.CompleteRowTransaction();
    }

    /// <summary>统一失败路径的局部行撤销；身份工作层由统一事务另行丢弃。</summary>
    internal void RollbackDenseRowTransaction()
    {
        denseRows.RollbackRowTransaction();
    }

    /// <summary>公开 Add：创建实体、初始权威姿态/冷形状、真实动态初建登记并发布首个完整版本。</summary>
    public EntityHandle Add(long entityId, Position initialPosition, ShapeConfig shape)
    {
        ThrowIfDisposed();
        CheckDeadlineResources();
        EntityHandle handle = movement.Create(entityId, initialPosition, shape, denseRows.Count);
        if (handle == default)
        {
            return default;
        }
        if (!movement.TryGetLatest(handle, out EntitySnapshot staged))
        {
            movement.AbortPending();
            return default;
        }
        try
        {
            ReserveForRegistrations(1);
        }
        catch
        {
            movement.AbortPending();
            throw;
        }
        RealPose pose = ToRealPose(handle, staged);
        FatRegionResult registered = backend.Register(handle, pose, shape, null, dueBook.NowTick);
        if (registered.Outcome != FatRegionOutcome.Registered)
        {
            movement.AbortPending();
            return default;
        }
        movement.Commit();
        denseRows.Append(handle);
        AddLiveEntity(handle);
        if (!SyncRouterFromA08(handle, allowReuse: false))
        {
            return default;
        }
        if (!PublishMembershipChanges(DiffCells(handle, Array.Empty<CellKey>(), GetCells(handle))))
        {
            return default;
        }
        return handle;
    }

    /// <summary>公开 Remove：移除实体正式动态成员、撤销证书/预约、清理 A03 并发布移除成员差量。</summary>
    public WriteStatus Remove(EntityHandle entity)
    {
        ThrowIfDisposed();
        if (!TryGetMaintenanceEntity(entity, out _))
        {
            return WriteStatus.InvalidHandle;
        }
        CellKey[] before = GetObserverCells(entity);
        if (!movement.Handles.TryResolveRecordedRow(entity, out int row) ||
            (uint)row >= (uint)denseRows.Count || denseRows[row] != entity)
        {
            return WriteStatus.Conflict;
        }
#if AOI_INTEREST_R2
        if (interest?.Unhide(entity) == true || !IsCold(entity))
#endif
        {
            FatRegionResult removed = backend.Remove(entity);
            if (removed.Outcome != FatRegionOutcome.Removed)
            {
                return removed.Outcome == FatRegionOutcome.InvalidHandle ? WriteStatus.InvalidHandle : WriteStatus.Conflict;
            }
        }
        if (!CancelCurrentAppointment(entity))
        {
            return WriteStatus.Conflict;
        }
        safety.RevokeCertificate(entity);
        bool hadRoute = layerRouter.TryGetRoute(entity, out _);
        LayerRouteStatus removedRoute = layerRouter.Remove(entity).Status;
        if (removedRoute != (hadRoute ? LayerRouteStatus.Applied : LayerRouteStatus.Unchanged)
            || layerRouter.TryGetRoute(entity, out _))
        {
            return WriteStatus.Conflict;
        }
        RemoveLayerState(entity);
        if (movement.Remove(entity) != WriteStatus.Queued)
        {
            return WriteStatus.InvalidHandle;
        }
        if (!denseRows.TryRemove(entity, row))
        {
            movement.AbortPending();
            return WriteStatus.Conflict;
        }
        movement.Commit();
        precision.InvalidateEntity(entity);
        // 观察者注销可能已移除所有精判结果，实体退役时仍须释放其独立缓存的 Body。
        precision.Geometry.Invalidate(entity);
        RemoveLiveEntity(entity);
        return PublishMembershipChanges(DiffCells(entity, before, GetObserverCells(entity))) ? WriteStatus.Queued : WriteStatus.Conflict;
    }

    /// <summary>公开 SetPosition：仅通过 A10 写入权威姿态；窗口内不换格/不续签，窗口外保守重核后发布实际差量。</summary>
    public WriteStatus SetPosition(EntityHandle entity, Position position)
    {
        return SetPositionCore(entity, position, 1);
    }

    /// <summary>按同一已受理坐标段的末值维护一次，真实 A03 版本推进保留受理次数。</summary>
    private WriteStatus SetPositionCore(EntityHandle entity, Position position, int acceptedWriteCount,
        bool stablePoint = false)
    {
        ThrowIfDisposed();
        EntitySnapshot snapshot;
        LayerCoverageState previous;
        bool explicitCoverage;
#if AOI_INTEREST_R2
        if (stablePoint && transactionStaging && atomicHostActive && PointFirst)
        {
            ReadOnlySpan<EntitySnapshot.StateRow> current = movement.ReadClosedRow(entity, out int closedIndex);
            if (current.IsEmpty)
            {
                return WriteStatus.InvalidHandle;
            }
            explicitCoverage = layerStates.TryGetValue(entity, out previous);
            if (!explicitCoverage && layerRouter.TryGetRoute(entity, out _) &&
                safety.TryMoveCoveredPoint(entity, position, acceptedWriteCount, closedIndex, in current[0], out WriteStatus resultStatus))
            {
                return resultStatus;
            }
            // 覆盖未写入时才回退。普通维护仍取得独立快照。
            snapshot = current[0].Snapshot();
        }
        else
#endif
        {
            if (!TryGetMaintenanceEntity(entity, out snapshot))
            {
                return WriteStatus.InvalidHandle;
            }
            explicitCoverage = layerStates.TryGetValue(entity, out previous);
        }
        return ApplyPositionFromSnapshot(entity,position,acceptedWriteCount,in snapshot,explicitCoverage,previous);
    }

    private WriteStatus ApplyPositionFromSnapshot(EntityHandle entity,Position position,int acceptedWriteCount,in EntitySnapshot snapshot)
    {
        bool explicitCoverage=layerStates.TryGetValue(entity,out LayerCoverageState previous);
        return ApplyPositionFromSnapshot(entity,position,acceptedWriteCount,in snapshot,explicitCoverage,previous);
    }

    private WriteStatus ApplyPositionFromSnapshot(EntityHandle entity,Position position,int acceptedWriteCount,in EntitySnapshot snapshot,bool explicitCoverage,LayerCoverageState previous)
    {
        ReadOnlySpan<CellKey> before = explicitCoverage ? previous.ObserverCells : default;
        SafetySampleResult result;
        if (atomicHostActive)
        {
            result = safety.ApplyOrdinarySampleFromSnapshot(entity, position, dueBook.NowTick, acceptedWriteCount,
#if NET7_0_OR_GREATER && !UNITY_5_3_OR_NEWER
                in snapshot, !explicitCoverage, out ReadOnlySpan<CellKey> registeredBefore);
            if (!explicitCoverage)
            {
                before = registeredBefore;
            }
#else
                in snapshot, !explicitCoverage, out ReadOnlyMemory<CellKey> registeredBefore);
            if (!explicitCoverage)
            {
                // 旧编译器通过只读内存传递原数组，跨度仅在本次同步调用中使用。
                before = registeredBefore.Span;
            }
#endif
        }
        else
        {
            if (!explicitCoverage)
            {
                before = backend.ReadRegisteredCells(entity);
            }
            result = safety.ApplyOrdinarySample(entity, position, dueBook.NowTick, acceptedWriteCount);
        }
        switch (result.Status)
        {
            case SafetySampleStatus.PoseOnly:
                if (!explicitCoverage)
                {
                    return WriteStatus.Queued;
                }
                InvalidateExplicitCoverage(entity);
                return SyncRouterFromA08(entity) && PublishMembershipChanges(DiffCells(entity, before, ReadObserverCells(entity)))
                    ? WriteStatus.Queued : WriteStatus.Conflict;
            case SafetySampleStatus.RecheckedAndReissued:
                InvalidateExplicitCoverage(entity);
                if (!RearmFromCertificate(entity, result.Certificate))
                {
                    return WriteStatus.Conflict;
                }
                ReadOnlySpan<CellKey> reissuedCells = ReadObserverCells(entity);
                // A08 登记数组整组替换，重挂完成后仅在同次借读的非空跨度完全同址时省略空差集。
                if (atomicHostActive && transactionStaging && !explicitCoverage && !before.IsEmpty && before == reissuedCells)
                {
                    return WriteStatus.Queued;
                }
                return PublishMembershipChanges(DiffCells(entity, before, reissuedCells))
                    ? WriteStatus.Queued : WriteStatus.Conflict;
            case SafetySampleStatus.RecheckedPoseWritten:
                InvalidateExplicitCoverage(entity);
                // 预测到期后也可能已清空票据。仅原子批同代、无预约且无待决票时省去空撤销。
                bool slotIdle = transactionStaging && atomicHostActive && dueBook.IsCurrentSlotIdle(entity);
                if (!slotIdle && !CancelCurrentAppointment(entity))
                {
                    return WriteStatus.Conflict;
                }
                // A08 重建时替换有序格数组，重核前的跨度仍可用于逐格比较。
                if (transactionStaging && atomicHostActive && !explicitCoverage && !before.IsEmpty && before.SequenceEqual(backend.ReadRegisteredCells(entity))
                    && layerRouter.TryGetRoute(entity, out _))
                {
                    return WriteStatus.Queued;
                }
                return SyncRouterFromA08(entity)
                    && PublishPositionDelta(entity, before, ReadObserverCells(entity))
                    ? WriteStatus.Queued : WriteStatus.Conflict;
            case SafetySampleStatus.InvalidInput:
                return WriteStatus.InvalidInput;
            case SafetySampleStatus.InvalidHandle:
                return WriteStatus.InvalidHandle;
            default:
                return WriteStatus.Conflict;
        }
    }

    /// <summary>公开 SetMotion：通过 A10 替换运动计划、撤销旧证书和旧票，按新计划重签证书并登记 A12 期限。</summary>
    public WriteStatus SetMotion(EntityHandle entity, MotionPlan plan)
    {
        ThrowIfDisposed();
        if (!TryGetMaintenanceEntity(entity, out EntitySnapshot current))
        {
            return WriteStatus.InvalidHandle;
        }
        if (!IsValidMotionPlan(plan) ||
            IsOlderMotionRevision(current.HasMotionPlan ? current.MotionPlan.Revision : null, plan))
        {
            return WriteStatus.InvalidInput;
        }
        if (atomicHostActive)
        {
            return ApplyMotionCore(entity, plan);
        }

        // 低层直接调用也使用与A24相同的真实局部撤销账；后验票/路由/发布拒绝不留下半套计划。
        bool committed = false;
        try
        {
            BeginHostCommitScope();
            WriteStatus result = ApplyMotionCore(entity, plan);
            if (result != WriteStatus.Queued)
            {
                return result;
            }
            InstallHostIdentity();
            committed = true;
            CompleteHostCommitScope();
            return result;
        }
        finally
        {
            if (!committed)
            {
                RollbackHostCommitScope();
            }
        }
    }

    private WriteStatus ApplyMotionCore(EntityHandle entity, MotionPlan plan)
    {
        CellKey[] before = GetObserverCells(entity);
        SafetyOperationResult result = safety.ApplyMotionChange(entity, plan, dueBook.NowTick);
        switch (result.Status)
        {
            case SafetyOperationStatus.Reissued:
                return RearmFromCertificate(entity, result.Certificate)
                    && PublishMembershipChanges(DiffCells(entity, before, GetObserverCells(entity)))
                    ? WriteStatus.Queued : WriteStatus.Conflict;
            case SafetyOperationStatus.AppliedNoWindow:
                return CancelCurrentAppointment(entity) && SyncRouterFromA08(entity)
                    && PublishMembershipChanges(DiffCells(entity, before, GetObserverCells(entity)))
                    ? WriteStatus.Queued : WriteStatus.Conflict;
            case SafetyOperationStatus.InvalidInput:
                return WriteStatus.InvalidInput;
            case SafetyOperationStatus.InvalidHandle:
            case SafetyOperationStatus.NotRegistered:
                return WriteStatus.InvalidHandle;
            default:
                return WriteStatus.Conflict;
        }
    }

    /// <summary>登记独立观察者：A13 建立互斥 V/U、A14 建立同版本局部成员基线、A15 建立不通知的批初区带。</summary>
    public ObserverHandle RegisterObserver(ViewSpec view)
    {
        ThrowIfDisposed();
        ObserverHandle observer = subscriptions.RegisterObserver(view);
        if (observer == default(ObserverHandle))
        {
            return default(ObserverHandle);
        }
        if (!subscriptions.TryGetSubscription(observer, out SubscriptionSnapshot subscription))
        {
            return default(ObserverHandle);
        }
        if (publication.RegisterObserver(observer) != WriteStatus.Queued)
        {
            observerSyncFailures++;
            return default;
        }
        MemberDispatchStatus status = dispatcher.RegisterObserver(observer, publication.PublishedVersion, subscription.Cells);
        if (status != MemberDispatchStatus.Applied)
        {
            observerSyncFailures++;
            return default;
        }
        return observer;
    }

    /// <summary>更新独立观察者视域：同一发布版本内经 A13/A14 局部更新并只归约净区带变化。</summary>
    public WriteStatus UpdateObserver(ObserverHandle observer, ViewSpec view)
    {
        ThrowIfDisposed();
        SubscriptionUpdateResult result = subscriptions.UpdateObserver(observer, view);
        if (result.Status != WriteStatus.Queued)
        {
            return result.Status;
        }
        if (!subscriptions.TryGetSubscription(observer, out SubscriptionSnapshot subscription))
        {
            return WriteStatus.Conflict;
        }
        MemberDispatchStatus status = dispatcher.UpdateSubscription(observer, publication.PublishedVersion, subscription.Cells, result.Diff);
        if (status != MemberDispatchStatus.Applied && status != MemberDispatchStatus.Unchanged)
        {
            observerSyncFailures++;
            return WriteStatus.Conflict;
        }
        ReduceCurrentBatch(publication.PublishedVersion);
        return WriteStatus.Queued;
    }

    /// <summary>显式 Tick：仅由宿主调用；先取走到期项，再推进真实 A12 调度器，逐实体保守重核/重签，批末统一发布与通知。</summary>
    public HostTickResult Tick(long nowTick)
    {
        ThrowIfDisposed();
        CheckDeadlineResources();
        long oldTick = dueBook.NowTick;
        if (nowTick < oldTick)
        {
            return new HostTickResult(HostTickStatus.Backwards, 0, 0, publication.PublishedVersion);
        }
        int totalProcessed = 0;
        int totalChanges = 0;
        bool advanced = nowTick > oldTick;
        bool previousStaging = transactionStaging;
        transactionStaging = true;
        try
        {
            totalProcessed += ProcessCurrentDue(oldTick, ref totalChanges);
            if (advanced)
            {
                dueBook.AdvanceTo(nowTick);
                totalProcessed += ProcessCurrentDue(nowTick, ref totalChanges);
            }
            transactionStaging = previousStaging;
            if (publication.HasPending)
            {
                PublishStatus publish = publication.Commit();
                if (publish == PublishStatus.Published)
                {
                    CellDelta[] net = publication.LastPublishedChanges;
                    List<CellDelta> netChanges = new List<CellDelta>(net.Length);
                    for (int i = 0; i < net.Length; i++)
                    {
#if C2_ATOMIC_TEST
                        global::WorldSpatial.V1.Contracts.X07StructureDiagnostics.Count("Legacy.Visit.Local.DeadlineAoiHost.616", 1);
#endif
                        netChanges.Add(net[i]);
                    }
                    if (!SyncObservers(publication.PublishedVersion, netChanges, null))
                    {
                        PublishFailures++;
                    }
                }
                else if (publish != PublishStatus.Unchanged)
                {
                    PublishFailures++;
                }
            }
        }
        finally
        {
            transactionStaging = previousStaging;
        }
        HostTickStatus status = advanced ? HostTickStatus.Advanced : HostTickStatus.Unchanged;
        return new HostTickResult(status, totalProcessed, totalChanges, publication.PublishedVersion);
    }

    /// <summary>丢弃尚未提交到发布容器的候选成员/发布写入；已提交版本、已发布观察者结果不回拨。</summary>
    public void AbortPending()
    {
        ThrowIfDisposed();
        ClearHostPendingOperations();
        publication.AbortPending();
        movement.AbortPending();
    }

    /// <summary>查询公开已发布实体状态：姿态、形状、A/B/G、计划与安全证书均来自同一已提交宿主状态。</summary>
    public bool TryGetPublishedEntity(EntityHandle entity, out HostEntitySnapshot snapshot)
    {
        ThrowIfDisposed();
        snapshot = null;
        if (IsCold(entity) || !movement.TryGetPublished(entity, out EntitySnapshot state) ||
            !backend.TryGetSnapshot(entity, out FatRegionSnapshot region))
        {
            return false;
        }
        CellKey[] cells = new CellKey[region.RegisteredCells.Count];
        for (int i = 0; i < cells.Length; i++)
        {
#if C2_ATOMIC_TEST
            global::WorldSpatial.V1.Contracts.X07StructureDiagnostics.Count("Legacy.Visit.Cell.DeadlineAoiHost.659", 1);
#endif
            cells[i] = region.RegisteredCells[i];
        }
        bool hasCertificate = safety.TryGetCertificate(entity, out SafetyCertificate certificate);
        snapshot = new HostEntitySnapshot(
            entity,
            state.Position.X,
            state.Position.Y,
            state.Position.Z,
            state.Orientation,
            state.Shape,
            state.PoseVersion,
            state.ShapeVersion,
            state.HasMotionPlan,
            state.MotionPlan,
            region.FatBounds,
            region.TightBounds,
            cells,
            region.Reservation.Revision,
            region.Reservation.DueTick,
            hasCertificate,
            certificate);
        return true;
    }

    /// <summary>查询当前有效实体预约（真实 provider 票据与期限）；无预约或无效句柄返回 false。</summary>
    public bool TryGetAppointment(EntityHandle entity, out EntityAppointment appointment)
    {
        ThrowIfDisposed();
        return dueBook.TryGetAppointment(entity, out appointment);
    }

    /// <summary>按已提交时钟查询安全证书，含签发刻、不含到期刻。失败返回 false 和默认值，保留快照存证。</summary>
    public bool TryGetCertificate(EntityHandle entity, out SafetyCertificate certificate)
    {
        ThrowIfDisposed();
        certificate = default;
        if (!safety.TryGetCertificate(entity, out SafetyCertificate stored) || stored.Entity != entity)
        {
            return false;
        }
        long tick = atomicHostActive && (atomicDomains & AtomicDomain.Safety) != AtomicDomain.None
            ? safety.TickBeforeTransaction
            : dueBook.NowTick;
        if (tick < stored.IssuedTick || tick >= stored.ExpiresTick)
        {
            return false;
        }
        certificate = stored;
        return true;
    }

    /// <summary>查询独立观察者对实体当前已归约粗区带；无效观察者或非活体/旧代实体返回 false。</summary>
    public bool TryGetObserverZone(ObserverHandle observer, EntityHandle entity, out Zone zone)
    {
        ThrowIfDisposed();
        zone = Zone.NotFound;
        if (observer.Owner != owner || observer.Slot < 0 || observer.Generation <= 0 ||
            !subscriptions.TryGetSubscription(observer, out _))
        {
            return false;
        }
#if AOI_INTEREST_R2
        if (!movement.TryGetPublished(entity, out _) || (!IsCold(entity) && !backend.TryGetSnapshot(entity, out _)))
#else
        if (!movement.TryGetPublished(entity, out _) || !backend.TryGetSnapshot(entity, out _))
#endif
        {
            return false;
        }
        if (reducer.TryGetState(observer, entity, out ObserverZoneState state))
        {
            zone = state.Band;
        }
        else
        {
            zone = Zone.Hidden;
        }
        return true;
    }

    /// <summary>释放真实调度器并移除观察者事件订阅；重复释放安全。</summary>
    public void Dispose()
    {
        if (disposed)
        {
            return;
        }
        disposed = true;
        dispatcher.PreparedMemberFlow -= OnMemberFlow;
        ClearHostPendingOperations();
        publishedBatches.Clear();
        dueBook.Dispose();
    }

    /// <summary>检查真实调度器能否继续服务；零请求不会预留空间，退休后不允许 Tick 以正常状态早退。</summary>
    internal void CheckDeadlineResources()
    {
        dueBook.ReserveForHost(0);
    }

    /// <summary>仅在合法注册的冷路径预留本批最坏活跃记录数；A12 负责真实物理槽的额外一格。</summary>
    private void ReserveForRegistrations(int acceptedCount)
    {
        if (acceptedCount == 0)
        {
            return;
        }
        int recordUpperBound = Math.Max(checked(denseRows.Count + acceptedCount), dueBook.AppointmentCount);
        denseRows.Reserve(acceptedCount);
        EnsureDueScratchCapacity(recordUpperBound);
        dueBook.ReserveForHost(recordUpperBound);
    }

    /// <summary>仅按真实领取需求或冷注册上界增长临时输出；无需复制上次领取内容。</summary>
    private void EnsureDueScratchCapacity(int required)
    {
        if (required <= dueScratch.Length)
        {
            return;
        }
        if (required > PortableCapacity.MaxArrayLength)
        {
            throw new ArgumentOutOfRangeException(nameof(required));
        }
        int capacity = (int)Math.Min(PortableCapacity.MaxArrayLength, Math.Max(required, (long)dueScratch.Length * 2));
        dueScratch = new EntityDue[capacity];
    }

    private int ProcessCurrentDue(long tick, ref int totalChanges)
    {
        Dictionary<EntityHandle, CellKey[]> beforeByEntity = new();
        List<EntityHandle> touched = new();
        int processed = 0;
        for (int guard = 0; guard < 1024; guard++)
        {
#if C2_ATOMIC_TEST
            global::WorldSpatial.V1.Contracts.X07StructureDiagnostics.Count("Legacy.Visit.Local.DeadlineAoiHost.776", 1);
#endif
            DueCollectResult collected = dueBook.DrainDueForDecision(dueScratch);
            if (collected.Status == DueCollectStatus.InsufficientCapacity)
            {
                EnsureDueScratchCapacity(collected.Required);
                continue;
            }
            if (collected.Written == 0)
            {
                break;
            }
            for (int i = 0; i < collected.Written; i++)
            {
#if C2_ATOMIC_TEST
                global::WorldSpatial.V1.Contracts.X07StructureDiagnostics.Count("Legacy.Visit.Local.DeadlineAoiHost.788", 1);
#endif
                EntityDue due = dueScratch[i];
                if (!dueBook.TryConsumePendingDue(due) || !movement.Handles.TryResolveWritable(due.Entity, out _))
                {
                    continue;
                }
                if (!movement.TryGetLatest(due.Entity, out EntitySnapshot state))
                {
                    throw new InvalidOperationException("Current due entity has no authoritative state.");
                }
                if (!state.HasMotionPlan || state.MotionPlan.Revision != due.MotionRevision)
                {
                    continue;
                }
                if (!beforeByEntity.ContainsKey(due.Entity))
                {
                    beforeByEntity.Add(due.Entity, GetObserverCells(due.Entity));
                    touched.Add(due.Entity);
                }
                RealPose actual = ToRealPose(due.Entity, state);
                FatRegionResult rechecked = backend.ApplyActual(due.Entity, actual, state.Shape, tick);
                if (!IsActualAccepted(rechecked.Outcome))
                {
                    throw new InvalidOperationException("Current due actual coverage was rejected.");
                }
                InvalidateExplicitCoverage(due.Entity);
                SafetyIssueResult issued = safety.IssueCertificate(due.Entity, tick);
                if (!FinishDueAppointment(due.Entity, issued))
                {
                    throw new InvalidOperationException("Current due appointment or route was rejected.");
                }
                processed++;
                processedDueCount++;
            }
        }
        List<CellDelta> batchChanges = new();
        for (int i = 0; i < touched.Count; i++)
        {
#if C2_ATOMIC_TEST
            global::WorldSpatial.V1.Contracts.X07StructureDiagnostics.Count("Legacy.Visit.Local.DeadlineAoiHost.825", 1);
#endif
            EntityHandle entity = touched[i];
            CellKey[] before = beforeByEntity[entity];
            CellKey[] after = GetObserverCells(entity);
            batchChanges.AddRange(DiffCells(entity, before, after));
        }
        if (batchChanges.Count > 0 && PublishMembershipChanges(batchChanges))
        {
            totalChanges += batchChanges.Count;
        }
        return processed;
    }

    private static bool IsActualAccepted(FatRegionOutcome outcome)
    {
        return outcome is FatRegionOutcome.Retained or FatRegionOutcome.Rechecked or FatRegionOutcome.Rebuilt;
    }

    /// <summary>当前合法实体无窗口时只允许确切撤销其旧预约，缺票与物理票冲突不混为一谈。</summary>
    private bool CancelCurrentAppointment(EntityHandle entity)
    {
        bool hadAppointment = dueBook.TryGetAppointment(entity, out EntityAppointment current);
        if (hadAppointment && (current.AppointmentRevision <= 0
            || (current.HasProviderTicket && !dueBook.HasCurrentProviderTicket(current))
            || (!current.HasProviderTicket && current.DueTick > dueBook.NowTick)))
        {
            return false;
        }
        DueUpdateResult canceled = dueBook.Cancel(entity, out DueFailureReason reason);
        return reason == DueFailureReason.None
            && canceled.Status == (hadAppointment ? DueUpdateStatus.Canceled : DueUpdateStatus.NotFound)
            && !dueBook.TryGetAppointment(entity, out _);
    }

    private bool FinishDueAppointment(EntityHandle entity, SafetyIssueResult issued)
    {
        if (issued.Status == SafetyIssueStatus.Issued)
        {
            return RearmFromCertificate(entity, issued.Certificate);
        }
        // 合法不可证明可以无证运行；当前实体的实际几何/状态冲突不能装作未签发。
        return issued.Status == SafetyIssueStatus.Unproven
            && (dueBook.IsCurrentSlotIdle(entity) || CancelCurrentAppointment(entity))
            && SyncRouterFromA08(entity);
    }

    private bool IsUsableAppointment(EntityAppointment appointment, SafetyCertificate certificate)
    {
        return appointment.Entity == certificate.Entity && appointment.MotionRevision == certificate.MotionRevision
            && appointment.AppointmentRevision > 0 && appointment.DueTick > dueBook.NowTick
            && appointment.DueTick <= certificate.ExpiresTick && dueBook.HasCurrentProviderTicket(appointment);
    }

    /// <summary>签发或保留真实未来票；只有实际容量/序号拒绝允许在真实覆盖成功后进入无证维护。</summary>
    private bool RearmFromCertificate(EntityHandle entity, SafetyCertificate certificate)
    {
        long tick = dueBook.NowTick;
        if (certificate.Entity != entity || entity.Owner != owner || entity.Slot < 0 || entity.Generation <= 0
            || certificate.ExpiresTick <= tick || certificate.IssuedTick != tick
            || !movement.TryGetLatest(entity, out EntitySnapshot state) || !state.HasMotionPlan
            || state.MotionPlan != certificate.Plan)
        {
            return false;
        }
        if (atomicHostActive && !movement.Handles.TryResolveWritable(entity, out _))
        {
            // 已受理的后续注销使本批末态不再需要未来票；保留实际覆盖，旧票仅按当前完整柄撤销。
            return movement.Handles.TryResolveRecordedRow(entity, out _) && CancelCurrentAppointment(entity)
                && safety.RevokeCertificate(entity) && SyncRouterFromA08(entity);
        }
        bool hadAppointment = dueBook.TryGetAppointment(entity, out EntityAppointment original);
        if (hadAppointment && (original.AppointmentRevision <= 0 || original.MotionRevision > certificate.MotionRevision
            || (original.HasProviderTicket && !dueBook.HasCurrentProviderTicket(original))
            || (!original.HasProviderTicket && original.DueTick > tick)))
        {
            return false;
        }
        if (certificate.Plan.VelocityPerSecond.X == 0 && certificate.Plan.VelocityPerSecond.Z == 0)
        {
            DueUpdateResult parked = dueBook.Park(entity, out DueFailureReason parkReason);
            return parked.Status == DueUpdateStatus.Parked && parkReason == DueFailureReason.None
                && !dueBook.TryGetAppointment(entity, out _) && SyncRouterFromA08(entity);
        }
        if (hadAppointment && IsUsableAppointment(original, certificate))
        {
            return SyncRouterFromA08(entity);
        }
        // 到期票（立即逻辑票或真实轮已至READY的物理票）不能复用成未来保证。
        // 同一刻有效新输入先撤旧到期票再签未来票；仍在未来的实际旧票保留原Arm改签合同。
        if (hadAppointment && original.DueTick <= tick)
        {
            if (!CancelCurrentAppointment(entity))
            {
                return false;
            }
            hadAppointment = false;
        }
        DueUpdateResult armed = dueBook.Arm(entity, certificate.MotionRevision, certificate.ExpiresTick, out DueFailureReason reason);
        if (armed.Status is DueUpdateStatus.Scheduled or DueUpdateStatus.Rescheduled or DueUpdateStatus.Unchanged)
        {
            return reason == DueFailureReason.None && IsUsableAppointment(armed.Appointment, certificate)
                && SyncRouterFromA08(entity);
        }
        if (armed.Status != DueUpdateStatus.Conflict
            || reason is not (DueFailureReason.Capacity or DueFailureReason.SequenceOrGenerationExhausted))
        {
            return false;
        }
        bool stillHasAppointment = dueBook.TryGetAppointment(entity, out EntityAppointment stillCurrent);
        if (stillHasAppointment != hadAppointment || (hadAppointment && stillCurrent != original)
            || !CancelCurrentAppointment(entity) || !safety.RevokeCertificate(entity))
        {
            return false;
        }
        // 无可靠到期票时不保留预测证明：作废后端运动预约，按本批权威位置做真正实际重核。
        FatRegionResult invalidated = backend.InvalidateMotion(entity, tick);
        if (invalidated.Outcome != FatRegionOutcome.MotionInvalidated)
        {
            return false;
        }
        FatRegionResult actual = backend.ApplyActual(entity, ToRealPose(entity, state), state.Shape, tick);
        if (actual.Outcome is not (FatRegionOutcome.Rechecked or FatRegionOutcome.Rebuilt))
        {
            return false;
        }
        InvalidateExplicitCoverage(entity);
        if (!SyncRouterFromA08(entity))
        {
            return false;
        }
        AppointmentFailures++;
        return true;
    }

    private bool PublishMembershipChanges(List<CellDelta> changes)
    {
        if (transactionStaging)
        {
            if (changes.Count == 0)
            {
                return true;
            }
            for (int i = 0; i < changes.Count; i++)
            {
#if C2_ATOMIC_TEST
                global::WorldSpatial.V1.Contracts.X07StructureDiagnostics.Count("Legacy.Visit.Local.DeadlineAoiHost.966", 1);
#endif
                if (publication.Stage(changes[i]) != WriteStatus.Queued)
                {
                    return false;
                }
            }
            return true;
        }
        if (batchApplying)
        {
            return true;
        }
        if (changes.Count == 0)
        {
            return true;
        }
        for (int i = 0; i < changes.Count; i++)
        {
#if C2_ATOMIC_TEST
            global::WorldSpatial.V1.Contracts.X07StructureDiagnostics.Count("Legacy.Visit.Local.DeadlineAoiHost.983", 1);
#endif
            if (publication.Stage(changes[i]) != WriteStatus.Queued)
            {
                return false;
            }
        }
        PublishStatus status = publication.Commit();
        if (status != PublishStatus.Published)
        {
            PublishFailures++;
            return false;
        }
        return SyncObservers(publication.PublishedVersion, changes, null);
    }

    private bool SyncObservers(long version, List<CellDelta> changes, List<ObserverSubscriptionUpdate> observerUpdates)
    {
        CellMembershipChange[] subscriptionChanges = new CellMembershipChange[changes.Count];
        for (int i = 0; i < changes.Count; i++)
        {
#if C2_ATOMIC_TEST
            global::WorldSpatial.V1.Contracts.X07StructureDiagnostics.Count("Legacy.Visit.Local.DeadlineAoiHost.1002", 1);
#endif
            CellDelta change = changes[i];
            subscriptionChanges[i] = new CellMembershipChange(change.Cell, change.Entity, change.Added);
        }
        if (subscriptions.ApplyMemberChanges(subscriptionChanges) != WriteStatus.Queued)
        {
            return false;
        }
        CellMemberDelta[] deltas = BuildMemberDeltas(changes);
        ReadOnlySpan<ObserverSubscriptionUpdate> updateSpan = observerUpdates == null ? ReadOnlySpan<ObserverSubscriptionUpdate>.Empty : observerUpdates.ToArray();
        MemberDispatchStatus status = dispatcher.ApplyVersion(version, deltas, updateSpan);
        if (status != MemberDispatchStatus.Applied && status != MemberDispatchStatus.Unchanged)
        {
            observerSyncFailures++;
            PublishFailures++;
            return false;
        }
        ReduceCurrentBatch(version);
        return true;
    }

    private static CellMemberDelta[] BuildMemberDeltas(List<CellDelta> changes)
    {
        Dictionary<CellKey, PortableSpanList<EntityHandle>> added = new();
        Dictionary<CellKey, PortableSpanList<EntityHandle>> removed = new();
        List<CellKey> order = new();
        for (int i = 0; i < changes.Count; i++)
        {
#if C2_ATOMIC_TEST
            global::WorldSpatial.V1.Contracts.X07StructureDiagnostics.Count("Legacy.Visit.Local.DeadlineAoiHost.1029", 1);
#endif
            CellDelta change = changes[i];
            if (!added.ContainsKey(change.Cell) && !removed.ContainsKey(change.Cell))
            {
                order.Add(change.Cell);
            }
            Dictionary<CellKey, PortableSpanList<EntityHandle>> target = change.Added ? added : removed;
            if (!target.TryGetValue(change.Cell, out PortableSpanList<EntityHandle> list))
            {
                list = new PortableSpanList<EntityHandle>();
                target.Add(change.Cell, list);
            }
            list.Add(change.Entity);
        }
        CellMemberDelta[] deltas = new CellMemberDelta[order.Count];
        for (int i = 0; i < order.Count; i++)
        {
#if C2_ATOMIC_TEST
            global::WorldSpatial.V1.Contracts.X07StructureDiagnostics.Count("Legacy.Visit.Local.DeadlineAoiHost.1045", 1);
#endif
            CellKey cell = order[i];
            // 分组已完成，列表在构造期间不再改动。由 CellMemberDelta 同步复制一次。
            ReadOnlySpan<EntityHandle> addSpan = added.TryGetValue(cell, out PortableSpanList<EntityHandle> a)
                ? a.AsSpan() : ReadOnlySpan<EntityHandle>.Empty;
            ReadOnlySpan<EntityHandle> removeSpan = removed.TryGetValue(cell, out PortableSpanList<EntityHandle> r)
                ? r.AsSpan() : ReadOnlySpan<EntityHandle>.Empty;
            deltas[i] = new CellMemberDelta(cell, addSpan, removeSpan);
#if C2_ATOMIC_TEST
            global::WorldSpatial.V1.Contracts.X07StructureDiagnostics.Count("Legacy.Copy.MemberAdds", addSpan.Length);
            global::WorldSpatial.V1.Contracts.X07StructureDiagnostics.Count("Legacy.Copy.MemberRemoves", removeSpan.Length);
#endif
        }
        return deltas;
    }

    private void OnMemberFlow(ObserverHandle observer, long version, MemberFlowKind kind, ReadOnlySpan<ObserverMemberChange> changes)
    {
        if (kind == MemberFlowKind.Snapshot)
        {
            Dictionary<EntityHandle, PortableSpanList<CellHit>> byEntity = new();
            for (int i = 0; i < changes.Length; i++)
            {
#if C2_ATOMIC_TEST
                global::WorldSpatial.V1.Contracts.X07StructureDiagnostics.Count("Legacy.Visit.Local.DeadlineAoiHost.1060", 1);
#endif
                ObserverMemberChange change = changes[i];
                if (!change.Added)
                {
                    continue;
                }
                if (!byEntity.TryGetValue(change.Entity, out PortableSpanList<CellHit> hits))
                {
                    hits = new PortableSpanList<CellHit>();
                    byEntity.Add(change.Entity, hits);
                }
                ZoneHitKind hitKind = change.Band == MemberBand.Visible ? ZoneHitKind.Visible : ZoneHitKind.Preload;
                hits.Add(new CellHit(change.Cell, hitKind));
            }
            foreach (KeyValuePair<EntityHandle, PortableSpanList<CellHit>> pair in byEntity)
            {
#if C2_ATOMIC_TEST
                global::WorldSpatial.V1.Contracts.X07StructureDiagnostics.Count("Legacy.Visit.Entity.DeadlineAoiHost.1075", 1);
#endif
                // 分组已完成，Establish 同步读取命中并建立自己的基线，不保留列表引用。
                ReadOnlySpan<CellHit> hits = pair.Value.AsSpan();
                if (reducer.Establish(observer, pair.Key, hits) != ZoneHitApplyStatus.Applied)
                {
                    throw new InvalidOperationException("Observer snapshot could not establish its actual relation.");
                }
            }
            return;
        }
        // A14提供真实净关系；先移出旧band再加入新band，避免同格切换时旧移除被误当幂等成功。
        for (int phase = 0; phase < 2; phase++)
        {
#if C2_ATOMIC_TEST
            global::WorldSpatial.V1.Contracts.X07StructureDiagnostics.Count("New.Visit.Local.DeadlineAoiHost.1085", 1);
#endif
            bool added = phase != 0;
            for (int i = 0; i < changes.Length; i++)
            {
#if C2_ATOMIC_TEST
                global::WorldSpatial.V1.Contracts.X07StructureDiagnostics.Count("New.Visit.Local.DeadlineAoiHost.1088", 1);
#endif
                ObserverMemberChange change = changes[i];
                if (change.Added != added)
                {
                    continue;
                }
                ZoneHitKind hitKind = change.Band == MemberBand.Visible ? ZoneHitKind.Visible : ZoneHitKind.Preload;
                if (reducer.Apply(new ZoneHitDelta(observer, change.Entity, change.Cell, hitKind, added)) != ZoneHitApplyStatus.Applied)
                {
                    throw new InvalidOperationException("Observer net member relation does not match the reducer state.");
                }
            }
        }
    }

    private void ReduceCurrentBatch(long version)
    {
        // A15 已按完整观察者身份、实体身份排序，每个连续段独占一个通知数组。
        ReadOnlySpan<ObserverZoneChange> changes = reducer.PublishChanges();
        int start = 0;
        while (start < changes.Length)
        {
            ObserverHandle observer = changes[start].Observer;
            int end = start + 1;
            while (end < changes.Length && CompareObservers(observer, changes[end].Observer) == 0)
            {
                end++;
            }
            ZoneChange[] batch = new ZoneChange[end - start];
            for (int i = start; i < end; i++)
            {
#if C2_ATOMIC_TEST
                global::WorldSpatial.V1.Contracts.X07StructureDiagnostics.Count("Legacy.Visit.Local.DeadlineAoiHost.1113", 1);
#endif
                batch[i - start] = changes[i].Change;
            }
#if C2_ATOMIC_TEST
            global::WorldSpatial.V1.Contracts.X07StructureDiagnostics.Count("Legacy.Visit.Local.DeadlineAoiHost.1125", 1);
#endif
            AddPreparedBatch(new PublishedObserverBatch(observer, version, batch));
            start = end;
        }
    }

    private static int CompareObservers(ObserverHandle left, ObserverHandle right)
    {
        int compare = left.Owner.WorldId.CompareTo(right.Owner.WorldId);
        if (compare != 0)
        {
            return compare;
        }
        compare = left.Owner.SessionId.CompareTo(right.Owner.SessionId);
        if (compare != 0)
        {
            return compare;
        }
        compare = left.Slot.CompareTo(right.Slot);
        return compare != 0 ? compare : left.Generation.CompareTo(right.Generation);
    }

    private bool IsLiveEntity(EntityHandle entity)
    {
        return movement.ContainsEntity(entity, latest: atomicHostActive);
    }

    private CellKey[] GetCells(EntityHandle entity)
    {
        if (!backend.TryGetSnapshot(entity, out FatRegionSnapshot snapshot))
        {
            return Array.Empty<CellKey>();
        }
        CellKey[] cells = new CellKey[snapshot.RegisteredCells.Count];
        for (int i = 0; i < cells.Length; i++)
        {
#if C2_ATOMIC_TEST
            global::WorldSpatial.V1.Contracts.X07StructureDiagnostics.Count("Legacy.Visit.Cell.DeadlineAoiHost.1160", 1);
#endif
            cells[i] = snapshot.RegisteredCells[i];
#if C2_ATOMIC_TEST
            global::WorldSpatial.V1.Contracts.X07StructureDiagnostics.Count("Legacy.Copy.RegisteredCell", 1);
#endif
        }
        return cells;
    }

    /// <summary>出盒重核后，事务内直接按有序格差暂存，遇首个失败停止。事务外保留原发布流程。</summary>
    private bool PublishPositionDelta(EntityHandle entity, ReadOnlySpan<CellKey> before, ReadOnlySpan<CellKey> after)
    {
        if (!transactionStaging)
        {
            return PublishMembershipChanges(DiffCells(entity, before, after));
        }
        // 两侧均按层、X、Z 排序且唯一；归并时只报告真正离开或进入的格。
        int i = 0;
        int j = 0;
        while (i < before.Length || j < after.Length)
        {
#if C2_ATOMIC_TEST
            global::WorldSpatial.V1.Contracts.X07StructureDiagnostics.Count("Legacy.Visit.Local.DeadlineAoiHost.1173", 1);
#endif
            int order = i == before.Length ? 1 : j == after.Length ? -1 : CompareCells(before[i], after[j]);
            if (order < 0)
            {
                if (publication.Stage(new CellDelta(entity, before[i++], false)) != WriteStatus.Queued)
                {
                    return false;
                }
            }
            else if (order > 0)
            {
                if (publication.Stage(new CellDelta(entity, after[j++], true)) != WriteStatus.Queued)
                {
                    return false;
                }
            }
            else
            {
                i++;
                j++;
            }
        }
        return true;
    }

    private static List<CellDelta> DiffCells(EntityHandle entity, ReadOnlySpan<CellKey> before, ReadOnlySpan<CellKey> after)
    {
        List<CellDelta> changes = new();
        AppendCellChanges(entity, before, after, changes);
        return changes;
    }

    /// <summary>将一个实体的有序格差量追加到调用方列表，保留已有实体的顺序。</summary>
    private static void AppendCellChanges(EntityHandle entity, ReadOnlySpan<CellKey> before, ReadOnlySpan<CellKey> after, List<CellDelta> changes)
    {
        // 两侧均按层、X、Z 排序且唯一；归并时只报告真正离开或进入的格。
        int i = 0;
        int j = 0;
        while (i < before.Length || j < after.Length)
        {
#if C2_ATOMIC_TEST
            global::WorldSpatial.V1.Contracts.X07StructureDiagnostics.Count("Legacy.Visit.Local.DeadlineAoiHost.1173", 1);
#endif
            int order = i == before.Length ? 1 : j == after.Length ? -1 : CompareCells(before[i], after[j]);
            if (order < 0)
            {
                changes.Add(new CellDelta(entity, before[i++], false));
            }
            else if (order > 0)
            {
                changes.Add(new CellDelta(entity, after[j++], true));
            }
            else
            {
                i++;
                j++;
            }
        }
    }

    private static RealPose ToRealPose(EntityHandle entity, EntitySnapshot state)
    {
        return new RealPose(entity, state.Position, state.Orientation, state.PoseVersion, state.ShapeVersion);
    }

    private void ThrowIfDisposed()
    {
        if (disposed)
        {
            throw new ObjectDisposedException(nameof(DeadlineAoiHost));
        }
    }
}
