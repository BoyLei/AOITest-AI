using System;
using System.Collections.Generic;
using WorldSpatial.V1.Contracts;
using WorldSpatial.V1.DynamicBackend.FatRegion;
using WorldSpatial.V1.Membership.LayerRouter;
using WorldSpatial.V1.MovementInput;
using WorldSpatial.V1.ObserverSubscriptions;
using WorldSpatial.V1.Ports;
using WorldSpatial.V1.Precision;
using WorldSpatial.V1.Prediction.Safety;
using WorldSpatial.V1.Publication;

namespace WorldSpatial.V1.Integration.Deadline;

/// <summary>
/// A24 公共外观对 A23 正式宿主的同程序集扩展：复用同一真实活世界与私有模块接线，
/// 补齐密集行绑定、业务 ID 反查、朝向/体型/失效入口、观察者移除与批量读取、统一层标签精判覆盖，
/// 以及回调排队所需的待发布创建。不修改 A23 源文件，也不另建第二套世界。
/// </summary>
public sealed partial class DeadlineAoiHost
{
    internal int DenseRowCount => denseRows.Count;

    internal long DenseTailSwapCount => denseRows.TailSwaps;

    internal long DenseRemapFailureCount => denseRows.RemapFailures;

    internal long SubscriptionCellReads => subscriptions.CellMemberReads;

    internal bool PublicIsValidObserver(ObserverHandle observer)
    {
        return subscriptions.IsAlive(observer);
    }

    internal bool PublicTryResolveView(ViewSpec view, out SubscriptionCellSet cells)
    {
        return SubscriptionCellResolver.TryResolveView(view, options.CellWidth, options.Layer, out cells);
    }

    internal bool PublicTryResolveRectangleView(ViewSpec view,
        ObserverRectangleGridRange previousRange, SubscriptionCellSet previousCells,
        out ObserverRectangleGridRange range, out SubscriptionCellSet cells)
    {
        return SubscriptionCellResolver.TryResolveRectangleView(
            view, options.CellWidth, options.Layer, previousRange, previousCells, out range, out cells);
    }

    internal bool PublicIsLiveEntity(EntityHandle entity)
    {
        return movement.TryGetPublished(entity, out _);
    }

    /// <summary>真实朝向变更：经 A10 撤旧证/失效旧计划并重算 A08，失效旧分层覆盖证明，发布实际差量，无向前窗口。</summary>
    internal WriteStatus PublicSetOrientation(EntityHandle entity, Rotation orientation, bool allowRetention)
        => PublicSetFrameOrientation(entity, orientation, null, 1, allowRetention);

    private WriteStatus PublicSetFrameOrientation(EntityHandle entity, Rotation orientation, Position? position, int acceptedPoseWrites,bool allowRetention)
    {
        ThrowIfDisposed();
        if (!TryGetMaintenanceEntity(entity, out EntitySnapshot current))
        {
            return WriteStatus.InvalidHandle;
        }
#if !C2_ATOMIC_TEST
        if (allowRetention && acceptedPoseWrites==1 && (!position.HasValue || position.Value==current.Position) &&
            atomicHostActive && current.HasMotionPlan && !layerStates.ContainsKey(entity))
        {
            WriteStatus retained = safety.TryOrient(entity,in current,orientation);
            if (retained != WriteStatus.InvalidInput) return retained;
        }
#endif
        CellKey[] before = GetObserverCells(entity);
        SafetyOperationResult result = safety.ApplyFrameOrientation(entity, orientation, dueBook.NowTick, position, acceptedPoseWrites);
        switch (result.Status)
        {
            case SafetyOperationStatus.AppliedNoWindow:
            {
                InvalidateExplicitCoverage(entity);
                return CancelCurrentAppointment(entity) && SyncRouterFromA08(entity)
                    && PublishMembershipChanges(DiffCells(entity, before, GetObserverCells(entity)))
                    ? WriteStatus.Queued : WriteStatus.Conflict;
            }
            case SafetyOperationStatus.InvalidInput:
                return WriteStatus.InvalidInput;
            case SafetyOperationStatus.InvalidHandle:
            case SafetyOperationStatus.NotRegistered:
                return WriteStatus.InvalidHandle;
            default:
                return WriteStatus.Conflict;
        }
    }

    internal bool PublicHasExplicitCoverage(EntityHandle entity) => layerStates.Count!=0 && layerStates.ContainsKey(entity);

    private WriteStatus PublicSetEffectiveTransform(EntityHandle entity, Position position, Rotation orientation, ShapeConfig shape)
    {
        CellKey[] before = GetObserverCells(entity);
        SafetyOperationResult result = safety.ApplyEffectiveTransform(entity, position, orientation, shape, dueBook.NowTick);
        switch (result.Status)
        {
            case SafetyOperationStatus.AppliedNoWindow:
                InvalidateExplicitCoverage(entity);
                return CancelCurrentAppointment(entity) && SyncRouterFromA08(entity)
                    && PublishMembershipChanges(DiffCells(entity, before, GetObserverCells(entity)))
                    ? WriteStatus.Queued : WriteStatus.Conflict;
            case SafetyOperationStatus.InvalidInput: return WriteStatus.InvalidInput;
            case SafetyOperationStatus.InvalidHandle:
            case SafetyOperationStatus.NotRegistered: return WriteStatus.InvalidHandle;
            default: return WriteStatus.Conflict;
        }
    }

    /// <summary>真实体型变更：经 A10 撤旧证/失效旧计划并以新体型重算 A08，失效旧分层覆盖证明，发布实际差量，无向前窗口。</summary>
    internal WriteStatus PublicSetShape(EntityHandle entity, ShapeConfig shape)
    {
        ThrowIfDisposed();
        if (!TryGetMaintenanceEntity(entity, out _))
        {
            return WriteStatus.InvalidHandle;
        }
        CellKey[] before = GetObserverCells(entity);
        SafetyOperationResult result = safety.ApplyShapeChange(entity, shape, dueBook.NowTick);
        switch (result.Status)
        {
            case SafetyOperationStatus.AppliedNoWindow:
            {
                InvalidateExplicitCoverage(entity);
                return CancelCurrentAppointment(entity) && SyncRouterFromA08(entity)
                    && PublishMembershipChanges(DiffCells(entity, before, GetObserverCells(entity)))
                    ? WriteStatus.Queued : WriteStatus.Conflict;
            }
            case SafetyOperationStatus.InvalidInput:
                return WriteStatus.InvalidInput;
            case SafetyOperationStatus.InvalidHandle:
            case SafetyOperationStatus.NotRegistered:
                return WriteStatus.InvalidHandle;
            default:
                return WriteStatus.Conflict;
        }
    }

    /// <summary>真实运动计划替换：与 A23 SetMotion 同序，但计划变化同时失效旧显式分层覆盖，避免沿用旧 G 证明。</summary>
    internal WriteStatus PublicSetMotion(EntityHandle entity, MotionPlan plan)
    {
#if AOI_INTEREST_R2 && W1_SCOPE
        if (Authority != null) Authority.Scope.HotMotionCalls++;
#endif
        ThrowIfDisposed();
        if (!TryGetMaintenanceEntity(entity, out EntitySnapshot currentMotion))
        {
            return WriteStatus.InvalidHandle;
        }
        // 在读取登记格和撤销旧票之前，用本批工作态复核已受理的修订。
        if (IsOlderMotionRevision(currentMotion.HasMotionPlan ? currentMotion.MotionPlan.Revision : null, plan))
        {
            return WriteStatus.InvalidInput;
        }
#if !C2_ATOMIC_TEST
        if (atomicHostActive && currentMotion.HasMotionPlan && !layerStates.ContainsKey(entity))
        {
            WriteStatus turn = safety.TryTurn(entity,in currentMotion,plan);
            if (turn != WriteStatus.InvalidInput) return turn;
        }
#endif
        ReadOnlySpan<CellKey> before = ReadObserverCells(entity);
        SafetyOperationResult result = safety.ApplyMotionChange(entity, plan, dueBook.NowTick);
        switch (result.Status)
        {
            case SafetyOperationStatus.Reissued:
            {
                InvalidateExplicitCoverage(entity);
                return RearmFromCertificate(entity, result.Certificate)
                    && PublishMotionCellChanges(entity, before)
                    ? WriteStatus.Queued : WriteStatus.Conflict;
            }
            case SafetyOperationStatus.AppliedNoWindow:
            {
                InvalidateExplicitCoverage(entity);
                return CancelCurrentAppointment(entity) && SyncRouterFromA08(entity)
                    && PublishMotionCellChanges(entity, before)
                    ? WriteStatus.Queued : WriteStatus.Conflict;
            }
            case SafetyOperationStatus.InvalidInput:
                return WriteStatus.InvalidInput;
            case SafetyOperationStatus.InvalidHandle:
            case SafetyOperationStatus.NotRegistered:
                return WriteStatus.InvalidHandle;
            default:
                return WriteStatus.Conflict;
        }
    }

    /// <summary>换计划并同步路由后，只有同一起点且等长的只读格跨度才直接视为空差量。</summary>
    private bool PublishMotionCellChanges(EntityHandle entity, ReadOnlySpan<CellKey> before)
    {
        ReadOnlySpan<CellKey> after = ReadObserverCells(entity);
        return before == after || PublishMembershipChanges(DiffCells(entity, before, after));
    }

    /// <summary>真实运动失效：经 A10 撤旧证、作废旧预约并以当前实际值保守重核，清旧计划并发布实际差量，无向前窗口。</summary>
    internal WriteStatus PublicInvalidateMotion(EntityHandle entity)
    {
        ThrowIfDisposed();
        if (!TryGetMaintenanceEntity(entity, out _))
        {
            return WriteStatus.InvalidHandle;
        }
        CellKey[] before = GetObserverCells(entity);
        SafetyOperationResult result = safety.NotifyInvalidation(entity, dueBook.NowTick);
        switch (result.Status)
        {
            case SafetyOperationStatus.AppliedNoWindow:
            {
                InvalidateExplicitCoverage(entity);
                return CancelCurrentAppointment(entity) && SyncRouterFromA08(entity)
                    && PublishMembershipChanges(DiffCells(entity, before, GetObserverCells(entity)))
                    ? WriteStatus.Queued : WriteStatus.Conflict;
            }
            case SafetyOperationStatus.InvalidInput:
                return WriteStatus.InvalidInput;
            case SafetyOperationStatus.InvalidHandle:
            case SafetyOperationStatus.NotRegistered:
                return WriteStatus.InvalidHandle;
            default:
                return WriteStatus.Conflict;
        }
    }

    /// <summary>按世界业务 ID 查询 A01 已提交槽表中的当前活体 Handle；未注册或已注销返回 false 与默认句柄。</summary>
    internal bool PublicTryFindById(long entityId, out EntityHandle handle)
    {
        ThrowIfDisposed();
        return movement.TryFindById(entityId, out handle);
    }

    /// <summary>移除独立观察者：A13 清除 V/U 与成员记录、A14 清除本地流状态、A15 清除区带、A18 注销游标；不动其他观察者或世界版本。</summary>
    internal WriteStatus PublicRemoveObserver(ObserverHandle observer)
    {
        ThrowIfDisposed();
        if (!subscriptions.TryGetSubscription(observer, out _))
        {
            return WriteStatus.InvalidHandle;
        }
        return RemoveCommittedObserver(observer) ? WriteStatus.Queued : WriteStatus.Conflict;
    }

    /// <summary>公开单查：读取 A13 当前已提交版本的观察者粗区带；无效观察者/旧代/失效实体返回 NotFound。</summary>
    internal Zone PublicGetState(ObserverHandle observer, EntityHandle entity)
    {
        ThrowIfDisposed();
        return subscriptions.GetState(observer, entity);
    }

    /// <summary>公开批量读取 Visible：只读本观察者局部记录，容量不足原子返回 Required 且不改目标，版本取当前世界发布版本。</summary>
    internal ReadCount PublicGetVisible(ObserverHandle observer, Span<EntityHandle> destination)
    {
        ThrowIfDisposed();
        ReadCount count = subscriptions.ReadZone(observer, destination, Zone.Visible, stableLiveness: true);
        return new ReadCount(count.Status, count.Required, count.Written, publication.PublishedVersion);
    }

    /// <summary>公开批量读取仅 Preload（排除 Visible），容量不足原子返回 Required 且不改目标，版本取当前世界发布版本。</summary>
    internal ReadCount PublicGetPreload(ObserverHandle observer, Span<EntityHandle> destination)
    {
        ThrowIfDisposed();
        ReadCount count = subscriptions.ReadZone(observer, destination, Zone.Preload, stableLiveness: true);
        return new ReadCount(count.Status, count.Required, count.Written, publication.PublishedVersion);
    }

    /// <summary>
    /// A24 统一精判覆盖构造：所有覆盖格一律按宿主 options.Layer 标记，避免 A23 P2-1 路由层与发布层错配；
    /// 显式分层覆盖仅在其姿态/形状签名与当前一致时沿用，否则回退当前 G 并置 IsComplete=false；coverageProved=false 时明确回退。
    /// </summary>
    internal bool PublicTryBuildPrecisionCoverage(EntityHandle entity, bool coverageProved, out PrecisionCoverage coverage)
    {
        ThrowIfDisposed();
        return TryReadPrecisionCoverage(entity, coverageProved, out _, out coverage);
    }

    /// <summary>一次读取发布姿态并检查真实登记。两种格源均使用宿主层，精判覆盖构造器保存独立副本。</summary>
    private bool TryReadPrecisionCoverage(EntityHandle entity, bool coverageProved,
        out EntitySnapshot current, out PrecisionCoverage coverage)
    {
        coverage = null;
        if (!movement.TryGetPublished(entity, out current) || IsCold(entity) || !backend.TryGetReservation(entity, out _))
        {
            return false;
        }
        bool hasExplicit = layerStates.TryGetValue(entity, out LayerCoverageState state);
        bool matches = hasExplicit && state.Matches(current);
        ReadOnlySpan<CellKey> cells = matches ? state.ObserverCells : backend.ReadRegisteredCells(entity);
        bool complete = coverageProved && (!hasExplicit || matches);
        coverage = new PrecisionCoverage(options.Layer, publication.PublishedVersion, complete, cells);
        return true;
    }

    /// <summary>
    /// A24 外部精判入口：校验活体、观察者与当前版本后，以统一 options.Layer 完整/回退覆盖调用 A16 动态精判；
    /// 结果不反写粗区带、不改世界登记，非法身份/视图或版本不匹配返回 false 且不建立缓存。
    /// </summary>
    internal bool PublicTryEvaluatePrecision(
        ObserverHandle observer,
        EntityHandle entity,
        IPrecisionView view,
        bool coverageProved,
        bool temporary,
        out PrecisionResult result)
    {
        ThrowIfDisposed();
        result = default;
        if (view == null || view.Version < 0 || !subscriptions.IsAlive(observer))
        {
            return false;
        }
        if (!TryReadPrecisionCoverage(entity, coverageProved, out EntitySnapshot state, out PrecisionCoverage coverage))
        {
            return false;
        }
        RealPose pose = new RealPose(entity, state.Position, state.Orientation, state.PoseVersion, state.ShapeVersion);
        try
        {
            result = precision.EvaluateDynamic(observer, entity, view, coverage, pose, state.Shape, temporary);
            return true;
        }
        catch (ArgumentOutOfRangeException)
        {
            return false;
        }
    }

    /// <summary>暂存回调内的待发布创建：立即在 A01 槽表固定一次新世代并留在 A03 暂存区，不进入已提交映射/桶/查询。</summary>
    internal EntityHandle PublicStagePendingCreate(long entityId, Position initialPosition, ShapeConfig shape, int provisionalRow)
    {
        ThrowIfDisposed();
        if (provisionalRow < 0)
        {
            return default;
        }
        return movement.Create(entityId, initialPosition, shape, provisionalRow);
    }

    /// <summary>
    /// 在下一个前进 Tick 一次性完成全部待发布创建：A08 登记、A03 提交、密集行追加、A07 同步与一次成员发布。
    /// 任一登记准备失败时回滚已登记项并中止全部暂存创建（句柄保持永久失效）；成员发布失败时不回滚已提交的
    /// A03/A08/密集行状态，仍返回完成数（A23 发布失败残余风险，当前公开入口无法稳定触发）。
    /// </summary>
    internal int PublicFinalizePendingCreates(EntityHandle[] handles)
    {
        ThrowIfDisposed();
        if (handles == null || handles.Length == 0)
        {
            return 0;
        }
        int registered = 0;
        for (int i = 0; i < handles.Length; i++)
        {
            EntityHandle handle = handles[i];
            if (!movement.TryGetLatest(handle, out EntitySnapshot staged) || movement.TryGetPublished(handle, out _))
            {
                RollbackPendingCreates(handles, registered);
                return 0;
            }
            RealPose pose = ToRealPose(handle, staged);
            FatRegionResult result = backend.Register(handle, pose, staged.Shape, null, dueBook.NowTick);
            if (result.Outcome != FatRegionOutcome.Registered)
            {
                RollbackPendingCreates(handles, registered);
                return 0;
            }
            registered++;
        }
        denseRows.Reserve(handles.Length);
        movement.Commit();
        List<CellDelta> changes = new();
        for (int i = 0; i < handles.Length; i++)
        {
            EntityHandle handle = handles[i];
            AddLiveEntity(handle);
            denseRows.Append(handle);
            if (!SyncRouterFromA08(handle, allowReuse: false))
            {
                return 0;
            }
            changes.AddRange(DiffCells(handle, Array.Empty<CellKey>(), GetCells(handle)));
        }
        if (changes.Count > 0)
        {
            PublishMembershipChanges(changes);
        }
        return handles.Length;
    }

    internal bool PublicTryGetDenseRow(EntityHandle handle, out int denseIndex)
    {
        ThrowIfDisposed();
        denseIndex = -1;
        if (!movement.TryGetPublished(handle, out _))
        {
            return false;
        }
        if (!movement.Handles.TryResolveCommitted(handle, out int row) || row < 0 || row >= denseRows.Count || denseRows[row] != handle)
        {
            return false;
        }
        denseIndex = row;
        return true;
    }

    internal bool PublicTryGetDenseHandle(int denseIndex, out EntityHandle handle)
    {
        ThrowIfDisposed();
        if ((uint)denseIndex >= (uint)denseRows.Count)
        {
            handle = default;
            return false;
        }
        handle = denseRows[denseIndex];
        return handle != default;
    }

    /// <summary>回调内中止排队时只丢弃 A24 暂存的待发布创建；不触碰回调前已存在的暂存批或已提交版本。</summary>
    internal void PublicAbortStagedCreates()
    {
        ThrowIfDisposed();
        movement.AbortPending();
    }

    private void RollbackPendingCreates(EntityHandle[] handles, int registered)
    {
        for (int i = 0; i < registered; i++)
        {
            backend.Remove(handles[i]);
        }
        movement.AbortPending();
    }
}
