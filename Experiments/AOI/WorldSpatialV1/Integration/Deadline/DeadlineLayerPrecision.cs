using System;
using System.Collections.Generic;
using WorldSpatial.V1.Contracts;
using WorldSpatial.V1.DynamicBackend.FatRegion;
using WorldSpatial.V1.Geometry;
using WorldSpatial.V1.Membership.LayerRouter;
using WorldSpatial.V1.MovementInput;
using WorldSpatial.V1.ObserverChanges;
using WorldSpatial.V1.ObserverSubscriptions;
using WorldSpatial.V1.Ports;
using WorldSpatial.V1.Precision;
using WorldSpatial.V1.Publication;

namespace WorldSpatial.V1.Integration.Deadline;

/// <summary>A23 宿主补充责任：A07 真实动态分层与 Large 覆盖跟踪、A16 调用方覆盖证明、显式暂存批/Abort/原子提交。</summary>
public sealed partial class DeadlineAoiHost
{
    /// <summary>单个实体的完整实际覆盖、映射到的观察粗格与当前唯一 A07 路由。</summary>
    private sealed class LayerCoverageState
    {
        public LayerCoverageState(BakedCell[] coverage, CellKey[] observerCells, DynamicRoute route, EntitySnapshot signature)
        {
            Coverage = coverage;
            ObserverCells = observerCells;
            Route = route;
            Signature = signature;
        }

        public BakedCell[] Coverage { get; }
        public CellKey[] ObserverCells { get; }
        public DynamicRoute Route { get; }
        public EntitySnapshot Signature { get; }

        public bool Matches(EntitySnapshot current)
        {
            return Signature.Position == current.Position &&
                Signature.Orientation == current.Orientation &&
                Signature.Shape == current.Shape &&
                Signature.PoseVersion == current.PoseVersion &&
                Signature.ShapeVersion == current.ShapeVersion;
        }
    }

    private enum PendingKind
    {
        SetPosition,
        SetMotion,
        Remove,
        LayerCoverage,
        ObserverUpdate
    }

    /// <summary>宿主暂存批中的单条受控意图（未写入 A03/A08/A07/A13，直到 CommitPending）。</summary>
    private sealed class PendingOperation
    {
        public PendingKind Kind { get; init; }
        public EntityHandle Entity { get; init; }
        public Position Position { get; init; }
        public MotionPlan Plan { get; init; }
        public BakedCell[] Coverage { get; init; }
        public ObserverHandle Observer { get; init; }
        public ViewSpec View { get; init; }
    }

    private DynamicLayerRouter layerRouter;
    private LayerPolicy layerPolicy;
    private LocalPrecisionEvaluator precision;
    private readonly Dictionary<EntityHandle, LayerCoverageState> layerStates = new();
    private readonly HashSet<EntityHandle> liveEntities = new();
    private readonly List<PendingOperation> pendingOps = new();
    // 仅本批已受理的运动修订，不是生命周期水位；避免逐条回扫全部暂存命令。
    private readonly Dictionary<EntityHandle, long> pendingMotionRevisions = new();
    private long layerCoverageApplies;
    private long largeObserverDiffs;
    private bool batchApplying;

    /// <summary>构造尾部初始化 A07 真实路由、A16 调用方评估器与补充状态。</summary>
    private void InitializeSupplementFields()
    {
        layerPolicy = new LayerPolicy(options.FineCellLimit, options.CoarseCellLimit, options.CoarseRatio);
        layerRouter = new DynamicLayerRouter(owner, layerPolicy);
        precision = new LocalPrecisionEvaluator(owner, options.CellWidth);
    }

    /// <summary>当前待提交批操作数（AbortPending 或 CommitPending 清空）。</summary>
    public int PendingOperationCount => pendingOps.Count;

    /// <summary>发布或观察者同步失败累计次数；公开入口不得伪装成功。</summary>
    public long PublishFailures { get; private set; }

    /// <summary>A07 ApplyCoverage 成功应用（含 Unchanged）的累计次数。</summary>
    public long LayerCoverageApplyCount => layerCoverageApplies;

    /// <summary>显式分层覆盖移动导致观察者粗格差量的累计次数。</summary>
    public long LargeObserverDiffCount => largeObserverDiffs;

    /// <summary>A16 精判评估累计次数。</summary>
    public long PrecisionEvaluationCount => precision.EvaluationCount;

    /// <summary>A16 精判路径累计物化 B 次数（完整证明快路为 0）。</summary>
    public long PrecisionBodyBuildCount => precision.BodyBuildCount;

    /// <summary>A16 无粗区带写入口守卫恒为 0。</summary>
    public long PrecisionBodyDirtyWriteCount => precision.BodyDirtyWriteCount;

    /// <summary>A07 真实路由成员版本；用于核对 Large 覆盖移动而成员版本不变的行为。</summary>
    public long LayerRouterVersion => layerRouter.Version;

    /// <summary>读取当前实体在 A07 真实动态层路由中的唯一有效路径；未登记返回 false。</summary>
    public bool TryGetDynamicRoute(EntityHandle entity, out DynamicRoute route)
    {
        ThrowIfDisposed();
        route = DynamicRoute.None;
        return !IsCold(entity) && layerRouter.TryGetRoute(entity, out route);
    }

    /// <summary>显式应用实体完整实际细格覆盖到 A07，并把全量粗格差量发布到观察者（Large 不以代表格代替完整覆盖）。</summary>
    public LayerDecision UpdateLayerCoverage(EntityHandle entity, ReadOnlySpan<BakedCell> coverage)
    {
        ThrowIfDisposed();
        if (!TryGetMaintenanceEntity(entity, out _))
        {
            return new LayerDecision(layerRouter.Version, LayerRouteStatus.InvalidHandle, DynamicRoute.None, false, 0, 0, 0, 0);
        }
        CellKey[] before = GetObserverCells(entity);
        LayerDecision decision = ApplyLayerCoverageInternal(entity, coverage);
        if (decision.Status != LayerRouteStatus.Applied && decision.Status != LayerRouteStatus.Unchanged)
        {
            return decision;
        }
        CellKey[] after = GetObserverCells(entity);
        List<CellDelta> changes = DiffCells(entity, before, after);
        if (changes.Count > 0 && decision.Route == DynamicRoute.Large)
        {
            largeObserverDiffs++;
        }
        if (!PublishMembershipChanges(changes))
        {
            return new LayerDecision(layerRouter.Version, LayerRouteStatus.Conflict, decision.Route, false, 0, 0, 0, 0);
        }
        return decision;
    }

    /// <summary>暂存精确姿态写入，不立即触碰 A03/A10/A18；由 CommitPending 统一校验提交。</summary>
    public WriteStatus StageSetPosition(EntityHandle entity, Position position)
    {
        ThrowIfDisposed();
        if (!liveEntities.Contains(entity) || !movement.TryGetPublished(entity, out _))
        {
            return WriteStatus.InvalidHandle;
        }
        if (!IsFinite(position))
        {
            return WriteStatus.InvalidInput;
        }
        pendingOps.Add(new PendingOperation { Kind = PendingKind.SetPosition, Entity = entity, Position = position });
        return WriteStatus.Queued;
    }

    /// <summary>暂存运动计划替换，不立即改 A10/A12/A08/A18。</summary>
    public WriteStatus StageSetMotion(EntityHandle entity, MotionPlan plan)
    {
        ThrowIfDisposed();
        if (!liveEntities.Contains(entity) || !movement.TryGetPublished(entity, out EntitySnapshot current))
        {
            return WriteStatus.InvalidHandle;
        }
        if (!IsValidMotionPlan(plan) ||
            IsOlderMotionRevision(current.HasMotionPlan ? current.MotionPlan.Revision : null, plan) ||
            (pendingMotionRevisions.TryGetValue(entity, out long accepted) && IsOlderMotionRevision(accepted, plan)))
        {
            return WriteStatus.InvalidInput;
        }
        pendingOps.Add(new PendingOperation { Kind = PendingKind.SetMotion, Entity = entity, Plan = plan });
        pendingMotionRevisions[entity] = plan.Revision;
        return WriteStatus.Queued;
    }

    private void ClearHostPendingOperations()
    {
        pendingOps.Clear();
        pendingMotionRevisions.Clear();
    }

    /// <summary>暂存实体注销，不立即清理成员/面票。</summary>
    public WriteStatus StageRemove(EntityHandle entity)
    {
        ThrowIfDisposed();
        if (!liveEntities.Contains(entity) || !movement.TryGetPublished(entity, out _))
        {
            return WriteStatus.InvalidHandle;
        }
        pendingOps.Add(new PendingOperation { Kind = PendingKind.Remove, Entity = entity });
        return WriteStatus.Queued;
    }

    /// <summary>暂存实体完整实际细格覆盖更新到 A07；提交前不改变路由、观察者或发布版本。</summary>
    public WriteStatus StageLayerCoverage(EntityHandle entity, ReadOnlySpan<BakedCell> coverage)
    {
        ThrowIfDisposed();
        if (!liveEntities.Contains(entity) || !movement.TryGetPublished(entity, out _))
        {
            return WriteStatus.InvalidHandle;
        }
        if (coverage.IsEmpty || !HasUniqueCells(coverage))
        {
            return WriteStatus.InvalidInput;
        }
        pendingOps.Add(new PendingOperation { Kind = PendingKind.LayerCoverage, Entity = entity, Coverage = coverage.ToArray() });
        return WriteStatus.Queued;
    }

    /// <summary>暂存同批观察者视域变化；与同批成员/覆盖变化合并一次归约。</summary>
    public WriteStatus StageObserverUpdate(ObserverHandle observer, ViewSpec view)
    {
        ThrowIfDisposed();
        if (!subscriptions.TryGetSubscription(observer, out _))
        {
            return WriteStatus.InvalidHandle;
        }
        if (!SubscriptionCellResolver.TryResolveView(view, options.CellWidth, options.Layer, out _))
        {
            return WriteStatus.InvalidInput;
        }
        pendingOps.Add(new PendingOperation { Kind = PendingKind.ObserverUpdate, Observer = observer, View = view });
        return WriteStatus.Queued;
    }

    /// <summary>
    /// 整批预检并提交暂存操作：任何无效输入在应用前整批拒绝且零副作用；成功时覆盖/位置/观察视域变化合并为一次 A18 版本与一次 A15 净通知。
    /// </summary>
    public HostBatchCommitResult CommitPending()
    {
        ThrowIfDisposed();
        if (pendingOps.Count == 0)
        {
            return new HostBatchCommitResult(HostBatchStatus.Unchanged, 0, publication.PublishedVersion);
        }
        HostBatchStatus validation = ValidatePendingBatch();
        if (validation != HostBatchStatus.Committed)
        {
            return new HostBatchCommitResult(validation, 0, publication.PublishedVersion);
        }
        long oldVersion = publication.PublishedVersion;
        bool committed = false;
        try
        {
            BeginHostCommitScope();
            HostBatchCommitResult result = ApplyPendingBatch();
            if (result.Status != HostBatchStatus.Committed)
            {
                return new HostBatchCommitResult(result.Status, 0, oldVersion);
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
                try
                {
                    RollbackHostCommitScope();
                }
                finally
                {
                    ClearHostPendingOperations();
                }
            }
        }
    }

    private HostBatchCommitResult ApplyPendingBatch()
    {
        Dictionary<EntityHandle, CellKey[]> before = new();
        List<EntityHandle> affected = new();
        for (int i = 0; i < pendingOps.Count; i++)
        {
#if C2_ATOMIC_TEST
            global::WorldSpatial.V1.Contracts.X07StructureDiagnostics.Count("Legacy.Visit.Local.DeadlineLayerPrecision.235", 1);
#endif
            PendingOperation op = pendingOps[i];
            if (op.Kind == PendingKind.ObserverUpdate)
            {
                continue;
            }
            if (!before.ContainsKey(op.Entity))
            {
                before.Add(op.Entity, GetObserverCells(op.Entity));
                affected.Add(op.Entity);
            }
        }
        List<ObserverSubscriptionUpdate> updates = new();
        HostBatchStatus applied = HostBatchStatus.Committed;
        batchApplying = true;
        try
        {
            for (int i = 0; i < pendingOps.Count; i++)
            {
#if C2_ATOMIC_TEST
                global::WorldSpatial.V1.Contracts.X07StructureDiagnostics.Count("Legacy.Visit.Local.DeadlineLayerPrecision.253", 1);
#endif
                PendingOperation op = pendingOps[i];
                switch (op.Kind)
                {
                    case PendingKind.SetPosition:
                    {
                        WriteStatus status = SetPosition(op.Entity, op.Position);
                        if (status != WriteStatus.Queued)
                        {
                            applied = status == WriteStatus.InvalidHandle ? HostBatchStatus.InvalidHandle : HostBatchStatus.InvalidInput;
                        }
                        break;
                    }
                    case PendingKind.SetMotion:
                    {
                        WriteStatus status = SetMotion(op.Entity, op.Plan);
                        if (status != WriteStatus.Queued)
                        {
                            applied = status == WriteStatus.InvalidHandle ? HostBatchStatus.InvalidHandle : HostBatchStatus.InvalidInput;
                        }
                        break;
                    }
                    case PendingKind.Remove:
                    {
                        WriteStatus status = Remove(op.Entity);
                        if (status != WriteStatus.Queued)
                        {
                            applied = status == WriteStatus.InvalidHandle ? HostBatchStatus.InvalidHandle : HostBatchStatus.InvalidInput;
                        }
                        break;
                    }
                    case PendingKind.LayerCoverage:
                    {
                        LayerDecision decision = ApplyLayerCoverageInternal(op.Entity, op.Coverage);
                        if (decision.Status != LayerRouteStatus.Applied && decision.Status != LayerRouteStatus.Unchanged)
                        {
                            applied = HostBatchStatus.InvalidInput;
                        }
                        break;
                    }
                    case PendingKind.ObserverUpdate:
                    {
                        SubscriptionUpdateResult update = subscriptions.UpdateObserver(op.Observer, op.View);
                        if (update.Status == WriteStatus.Queued && subscriptions.TryGetSubscription(op.Observer, out SubscriptionSnapshot snapshot))
                        {
                            updates.Add(new ObserverSubscriptionUpdate(op.Observer, snapshot.Cells, update.Diff));
                        }
                        else
                        {
                            applied = HostBatchStatus.InvalidInput;
                        }
                        break;
                    }
                }
                if (applied != HostBatchStatus.Committed)
                {
                    break;
                }
            }
        }
        finally
        {
            batchApplying = false;
        }
        if (applied != HostBatchStatus.Committed)
        {
            ClearHostPendingOperations();
            return new HostBatchCommitResult(applied, 0, publication.PublishedVersion);
        }
        List<CellDelta> changes = new();
        for (int i = 0; i < affected.Count; i++)
        {
#if C2_ATOMIC_TEST
            global::WorldSpatial.V1.Contracts.X07StructureDiagnostics.Count("Legacy.Visit.Local.DeadlineLayerPrecision.324", 1);
#endif
            EntityHandle entity = affected[i];
            changes.AddRange(DiffCells(entity, before[entity], GetObserverCells(entity)));
        }
        ClearHostPendingOperations();
        bool published = PublishBatchAtomic(changes, updates, out int changeCount);
        if (!published)
        {
            PublishFailures++;
            return new HostBatchCommitResult(HostBatchStatus.PublishFailed, 0, publication.PublishedVersion);
        }
        if (changeCount > 0)
        {
            largeObserverDiffs++;
        }
        return new HostBatchCommitResult(HostBatchStatus.Committed, changeCount, publication.PublishedVersion);
    }

    /// <summary>
    /// 在当前已提交版本构建 A16 调用方覆盖：闭区间完整保守格，Large 使用完整实际覆盖格而非代表格；
    /// coverageProved=false 时明确 IsComplete=false，让评估器走真实 ExactGeometry 回退。
    /// </summary>
    public bool TryGetPrecisionCoverage(EntityHandle entity, bool coverageProved, out PrecisionCoverage coverage)
    {
        ThrowIfDisposed();
        coverage = null;
        if (!movement.TryGetPublished(entity, out EntitySnapshot current) || !backend.TryGetSnapshot(entity, out _))
        {
            return false;
        }
        IndexLayer layer = options.Layer;
        CellKey[] cells;
        bool complete = coverageProved;
        if (layerStates.TryGetValue(entity, out LayerCoverageState state))
        {
            if (state.Matches(current))
            {
                layer = LayerForRoute(state.Route);
                cells = PrecisionCellsForCoverage(state.Route, state.Coverage);
            }
            else
            {
                CellKey[] g = GetCells(entity);
                layer = options.Layer;
                if (layerRouter.TryGetRoute(entity, out DynamicRoute route) && route != DynamicRoute.None)
                {
                    layer = LayerForRoute(route);
                }
                cells = new CellKey[g.Length];
                for (int i = 0; i < g.Length; i++)
                {
#if C2_ATOMIC_TEST
                    global::WorldSpatial.V1.Contracts.X07StructureDiagnostics.Count("Legacy.Visit.Local.DeadlineLayerPrecision.374", 1);
#endif
                    cells[i] = new CellKey(layer, g[i].X, g[i].Z);
                }
                complete = false;
            }
        }
        else
        {
            CellKey[] g = GetCells(entity);
            if (layerRouter.TryGetRoute(entity, out DynamicRoute route) && route != DynamicRoute.None)
            {
                layer = LayerForRoute(route);
            }
            cells = new CellKey[g.Length];
            for (int i = 0; i < g.Length; i++)
            {
#if C2_ATOMIC_TEST
                global::WorldSpatial.V1.Contracts.X07StructureDiagnostics.Count("Legacy.Visit.Local.DeadlineLayerPrecision.389", 1);
#endif
                cells[i] = new CellKey(layer, g[i].X, g[i].Z);
            }
        }
        coverage = new PrecisionCoverage(layer, publication.PublishedVersion, complete, cells);
        return true;
    }

    /// <summary>在已提交版本上调用 A16 动态精判；无效观察者/旧代/未登记实体返回 false，不修改粗区带或空间登记。</summary>
    public bool TryEvaluatePrecision(ObserverHandle observer, EntityHandle entity, IPrecisionView view, bool coverageProved, out PrecisionResult result)
    {
        ThrowIfDisposed();
        result = default;
        if (!subscriptions.TryGetSubscription(observer, out _) || view == null || view.Version < 0)
        {
            return false;
        }
        if (!movement.TryGetPublished(entity, out EntitySnapshot state) || !backend.TryGetSnapshot(entity, out _))
        {
            return false;
        }
        if (!TryGetPrecisionCoverage(entity, coverageProved, out PrecisionCoverage coverage))
        {
            return false;
        }
        return EvaluatePrecisionCore(observer, entity, view, coverage, out result);
    }

    /// <summary>用调用方提供的覆盖证明调用 A16 动态精判；仍校验已提交活体/观察者/版本，结果不反写粗区带。</summary>
    public bool TryEvaluatePrecision(ObserverHandle observer, EntityHandle entity, IPrecisionView view, PrecisionCoverage coverage, out PrecisionResult result)
    {
        ThrowIfDisposed();
        result = default;
        if (coverage == null || !subscriptions.TryGetSubscription(observer, out _) || view == null || view.Version < 0)
        {
            return false;
        }
        if (!movement.TryGetPublished(entity, out EntitySnapshot state) || !backend.TryGetSnapshot(entity, out _))
        {
            return false;
        }
        if (!TryGetPrecisionCoverage(entity, true, out PrecisionCoverage expected) || !SameCoverage(expected, coverage))
        {
            return false;
        }
        return EvaluatePrecisionCore(observer, entity, view, coverage, out result);
    }

    private bool EvaluatePrecisionCore(ObserverHandle observer, EntityHandle entity, IPrecisionView view, PrecisionCoverage coverage, out PrecisionResult result)
    {
        result = default;
        if (!movement.TryGetPublished(entity, out EntitySnapshot state) || !backend.TryGetSnapshot(entity, out _))
        {
            return false;
        }
        RealPose pose = new RealPose(entity, state.Position, state.Orientation, state.PoseVersion, state.ShapeVersion);
        try
        {
            result = precision.EvaluateDynamic(observer, entity, view, coverage, pose, state.Shape);
            return true;
        }
        catch (ArgumentOutOfRangeException)
        {
            return false;
        }
    }

    private static bool SameCoverage(PrecisionCoverage left, PrecisionCoverage right)
    {
        if (left.Layer != right.Layer || left.RegistrationVersion != right.RegistrationVersion ||
            left.IsComplete != right.IsComplete || left.CellCount != right.CellCount)
        {
            return false;
        }
        for (int i = 0; i < left.CellCount; i++)
        {
#if C2_ATOMIC_TEST
            global::WorldSpatial.V1.Contracts.X07StructureDiagnostics.Count("Legacy.Visit.Cell.DeadlineLayerPrecision.464", 1);
#endif
            if (left.Cells[i] != right.Cells[i])
            {
                return false;
            }
        }
        return true;
    }

    /// <summary>真实 A08 覆盖进入 A07；仅已接受的成员状态或合法显式覆盖可继续提交。</summary>
    private bool SyncRouterFromA08(EntityHandle entity, bool allowReuse = true)
    {
        if (layerStates.ContainsKey(entity))
        {
            return true;
        }
        return SyncRouterCells(entity, backend.ReadRegisteredCells(entity), allowReuse);
    }

    private bool SyncRouterCells(EntityHandle entity, ReadOnlySpan<CellKey> cells, bool allowReuse)
    {
        if (cells.IsEmpty)
        {
            return false;
        }
        // 初建直接提交。后续同步须核实当前细格路线、范围和完整成员。
        // A08 源层由配置指定。与下方 BakedCell 转换一致，路由按 XZ 匹配 Fine 成员。
        if (allowReuse && (cells.Length == 1
            ? layerRouter.HasCurrentSingleFine(entity, cells[0].X, cells[0].Z)
            : layerRouter.HasCurrentMultiFine(entity, cells, settings.Layer)))
        {
            return true;
        }
        Span<BakedCell> coverage = cells.Length == 1 ? stackalloc BakedCell[1] : new BakedCell[cells.Length];
        for (int i = 0; i < coverage.Length; i++)
        {
#if C2_ATOMIC_TEST
            global::WorldSpatial.V1.Contracts.X07StructureDiagnostics.Count("Legacy.Visit.Local.DeadlineLayerPrecision.486", 1);
#endif
            coverage[i] = new BakedCell(cells[i].X, cells[i].Z);
        }
        LayerDecision decision = layerRouter.ApplyCoverage(entity, coverage);
        return decision.Status is LayerRouteStatus.Applied or LayerRouteStatus.Unchanged;
    }

    private LayerDecision ApplyLayerCoverageInternal(EntityHandle entity, ReadOnlySpan<BakedCell> coverage)
    {
        if (!TryGetMaintenanceEntity(entity, out EntitySnapshot current))
        {
            return new LayerDecision(layerRouter.Version, LayerRouteStatus.InvalidHandle, DynamicRoute.None, false, 0, 0, 0, 0);
        }
        BakedCell[] copy = coverage.ToArray();
#if C2_ATOMIC_TEST
        global::WorldSpatial.V1.Contracts.X07StructureDiagnostics.Count("Legacy.Copy.Coverage", copy.Length);
#endif
        LayerDecision decision = layerRouter.ApplyCoverage(entity, copy);
        if (decision.Status == LayerRouteStatus.Applied || decision.Status == LayerRouteStatus.Unchanged)
        {
            CellKey[] observerCells = ObserverCellsForCoverage(copy);
            SetLayerState(entity, new LayerCoverageState(copy, observerCells, decision.Route, current));
            layerCoverageApplies++;
        }
        return decision;
    }

    /// <summary>同步借读有序观察格。显式覆盖和 A08 登记格均整组替换，换计划前取得的跨度仍表示原版本。</summary>
    private ReadOnlySpan<CellKey> ReadObserverCells(EntityHandle entity)
    {
        return layerStates.TryGetValue(entity, out LayerCoverageState state)
            ? state.ObserverCells
            : backend.ReadRegisteredCells(entity);
    }

    private CellKey[] GetObserverCells(EntityHandle entity)
    {
        if (layerStates.TryGetValue(entity, out LayerCoverageState state))
        {
            CellKey[] copy = new CellKey[state.ObserverCells.Length];
            Array.Copy(state.ObserverCells, copy, copy.Length);
#if C2_ATOMIC_TEST
            global::WorldSpatial.V1.Contracts.X07StructureDiagnostics.Count("Legacy.Copy.LayerCells", copy.Length);
#endif
            return copy;
        }
        return GetCells(entity);
    }

    private CellKey[] ObserverCellsForCoverage(BakedCell[] coverage)
    {
        // A07 已拒绝重复的 XZ，统一映射到发布层保持唯一性。Large 也保留真实占格。
        CellKey[] result = new CellKey[coverage.Length];
        for (int i = 0; i < coverage.Length; i++)
        {
#if C2_ATOMIC_TEST
            global::WorldSpatial.V1.Contracts.X07StructureDiagnostics.Count("Legacy.Visit.Local.DeadlineLayerPrecision.525", 1);
#endif
            BakedCell cell = coverage[i];
            result[i] = new CellKey(options.Layer, cell.X, cell.Z);
        }
        Array.Sort(result, CompareCells);
        return result;
    }

    private CellKey[] PrecisionCellsForCoverage(DynamicRoute route, BakedCell[] coverage)
    {
        IndexLayer layer = LayerForRoute(route);
        HashSet<CellKey> unique = new();
        for (int i = 0; i < coverage.Length; i++)
        {
#if C2_ATOMIC_TEST
            global::WorldSpatial.V1.Contracts.X07StructureDiagnostics.Count("Legacy.Visit.Local.DeadlineLayerPrecision.540", 1);
#endif
            unique.Add(new CellKey(layer, coverage[i].X, coverage[i].Z));
        }
        CellKey[] result = new CellKey[unique.Count];
        unique.CopyTo(result);
#if C2_ATOMIC_TEST
        global::WorldSpatial.V1.Contracts.X07StructureDiagnostics.Count("Legacy.Copy.LayerCellSet", result.Length);
#endif
        Array.Sort(result, CompareCells);
        return result;
    }

    private void InvalidateExplicitCoverage(EntityHandle entity)
    {
        RemoveLayerState(entity);
    }

    private static IndexLayer LayerForRoute(DynamicRoute route)
    {
        switch (route)
        {
            case DynamicRoute.Fine:
                return IndexLayer.Fine;
            case DynamicRoute.Large:
                return IndexLayer.Large;
            default:
                return IndexLayer.Coarse;
        }
    }

    private bool PublishBatchAtomic(List<CellDelta> changes, List<ObserverSubscriptionUpdate> updates, out int changeCount)
    {
        changeCount = 0;
        if (changes.Count == 0 && updates.Count == 0)
        {
            return true;
        }
        if (changes.Count > 0)
        {
            for (int i = 0; i < changes.Count; i++)
            {
#if C2_ATOMIC_TEST
                global::WorldSpatial.V1.Contracts.X07StructureDiagnostics.Count("Legacy.Visit.Local.DeadlineLayerPrecision.577", 1);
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
            if (!SyncObservers(publication.PublishedVersion, changes, updates))
            {
                PublishFailures++;
                return false;
            }
            changeCount = changes.Count;
            return true;
        }
        for (int i = 0; i < updates.Count; i++)
        {
#if C2_ATOMIC_TEST
            global::WorldSpatial.V1.Contracts.X07StructureDiagnostics.Count("Legacy.Visit.Local.DeadlineLayerPrecision.598", 1);
#endif
            ObserverSubscriptionUpdate update = updates[i];
            MemberDispatchStatus status = dispatcher.UpdateSubscription(update.Observer, publication.PublishedVersion, update.Cells, update.Diff);
            if (status != MemberDispatchStatus.Applied && status != MemberDispatchStatus.Unchanged)
            {
                observerSyncFailures++;
                PublishFailures++;
                return false;
            }
        }
        ReduceCurrentBatch(publication.PublishedVersion);
        return true;
    }

    private HostBatchStatus ValidatePendingBatch()
    {
        HashSet<EntityHandle> removed = new();
        HashSet<ObserverHandle> updatedObservers = new();
        Dictionary<EntityHandle, ShapeConfig> shapes = new();
        Dictionary<EntityHandle, Rotation> rotations = new();
        Dictionary<EntityHandle, Position> positions = new();
        Dictionary<EntityHandle, long> motionRevisions = null;
        for (int i = 0; i < pendingOps.Count; i++)
        {
#if C2_ATOMIC_TEST
            global::WorldSpatial.V1.Contracts.X07StructureDiagnostics.Count("Legacy.Visit.Local.DeadlineLayerPrecision.620", 1);
#endif
            PendingOperation op = pendingOps[i];
            if (op.Kind == PendingKind.ObserverUpdate)
            {
                if (!subscriptions.TryGetSubscription(op.Observer, out _) || !updatedObservers.Add(op.Observer) ||
                    !SubscriptionCellResolver.TryResolveView(op.View, options.CellWidth, options.Layer, out _))
                {
                    return HostBatchStatus.InvalidInput;
                }
                continue;
            }
            if (!liveEntities.Contains(op.Entity) || removed.Contains(op.Entity) ||
                !movement.TryGetPublished(op.Entity, out EntitySnapshot published))
            {
                return HostBatchStatus.InvalidHandle;
            }
            switch (op.Kind)
            {
                case PendingKind.SetPosition:
                {
                    if (!IsFinite(op.Position))
                    {
                        return HostBatchStatus.InvalidInput;
                    }
                    if (!ResolvePendingGeometry(op.Entity, movement.TryGetPublished(op.Entity, out EntitySnapshot current), current,
                            ref shapes, ref rotations, ref positions, out ShapeConfig currentShape, out Rotation currentRotation))
                    {
                        break;
                    }
                    if (!CanPlacePending(op.Position, currentShape, currentRotation))
                    {
                        return HostBatchStatus.InvalidInput;
                    }
                    positions[op.Entity] = op.Position;
                    break;
                }
                case PendingKind.SetMotion:
                    // 如直接调用在暂存后已成功换了计划，仍按当前正式值与本批顺序预检，不能写到一半才拒绝。
                    motionRevisions ??= new Dictionary<EntityHandle, long>();
                    if (!IsValidMotionPlan(op.Plan) ||
                        IsOlderMotionRevision(published.HasMotionPlan ? published.MotionPlan.Revision : null, op.Plan) ||
                        (motionRevisions.TryGetValue(op.Entity, out long accepted) && IsOlderMotionRevision(accepted, op.Plan)))
                    {
                        return HostBatchStatus.InvalidInput;
                    }
                    motionRevisions[op.Entity] = op.Plan.Revision;
                    break;
                case PendingKind.Remove:
                    removed.Add(op.Entity);
                    break;
                case PendingKind.LayerCoverage:
                    if (op.Coverage == null || op.Coverage.Length == 0 || !HasUniqueCells(op.Coverage))
                    {
                        return HostBatchStatus.InvalidInput;
                    }
                    break;
            }
        }
        return HostBatchStatus.Committed;
    }

    private bool ResolvePendingGeometry(EntityHandle entity, bool hasPublished, EntitySnapshot snapshot,
        ref Dictionary<EntityHandle, ShapeConfig> shapes, ref Dictionary<EntityHandle, Rotation> rotations,
        ref Dictionary<EntityHandle, Position> positions, out ShapeConfig shape, out Rotation rotation)
    {
        if (shapes.TryGetValue(entity, out shape) && rotations.TryGetValue(entity, out rotation) &&
            positions.ContainsKey(entity))
        {
            return true;
        }
        if (!hasPublished)
        {
            shape = default(ShapeConfig);
            rotation = Rotation.Identity;
            return false;
        }
        shape = shapes.TryGetValue(entity, out ShapeConfig existingShape) ? existingShape : snapshot.Shape;
        rotation = rotations.TryGetValue(entity, out Rotation existingRotation) ? existingRotation : snapshot.Orientation;
        if (!positions.ContainsKey(entity))
        {
            positions[entity] = snapshot.Position;
        }
        shapes[entity] = shape;
        rotations[entity] = rotation;
        return true;
    }

    private bool CanPlacePending(Position position, ShapeConfig shape, Rotation orientation)
    {
        if (!IsFinite(position))
        {
            return false;
        }
        try
        {
            WorldBounds bounds = ShapeGeometry.ComputeBounds(shape, position, orientation);
            WorldBounds extent = bounds.Expand(options.SafetyMargin);
            FatCoverageRules.ValidateCellsForBox(extent, options.Layer, options.CellWidth);
            return true;
        }
        catch (ArgumentException)
        {
            return false;
        }
        catch (OverflowException)
        {
            return false;
        }
    }

    private static bool HasUniqueCells(ReadOnlySpan<BakedCell> coverage)
    {
        HashSet<BakedCell> unique = new();
        for (int i = 0; i < coverage.Length; i++)
        {
#if C2_ATOMIC_TEST
            global::WorldSpatial.V1.Contracts.X07StructureDiagnostics.Count("Legacy.Visit.Local.DeadlineLayerPrecision.728", 1);
#endif
            if (!unique.Add(coverage[i]))
            {
                return false;
            }
        }
        return true;
    }

    private static bool IsFinite(Position position)
    {
        return double.IsFinite(position.X) && double.IsFinite(position.Y) && double.IsFinite(position.Z);
    }

    /// <summary>仅拒低于当前有效或本批已受理修订的命令；相等、无当前计划仍遵循既有运动合同。</summary>
    internal static bool IsOlderMotionRevision(long? currentRevision, MotionPlan plan)
    {
        return currentRevision.HasValue && plan.Revision < currentRevision.Value;
    }

    private static bool IsValidMotionPlan(MotionPlan plan)
    {
        if (!IsFinite(plan.VelocityPerSecond) || plan.ValidUntilTick < 0 || plan.Revision < 0)
        {
            return false;
        }
        return plan.Trust == MotionTrust.InstantaneousOnly || plan.Trust == MotionTrust.GuaranteedLinear;
    }

    private static int CompareCells(CellKey left, CellKey right)
    {
        int layer = ((int)left.Layer).CompareTo((int)right.Layer);
        if (layer != 0)
        {
            return layer;
        }
        int x = left.X.CompareTo(right.X);
        return x != 0 ? x : left.Z.CompareTo(right.Z);
    }
}
