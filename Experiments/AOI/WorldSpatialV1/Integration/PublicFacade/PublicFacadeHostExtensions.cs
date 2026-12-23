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
    private EntityHandle[] denseRows = new EntityHandle[16];
    private int denseCount;
    private long denseTailSwaps;
    private long denseRemapFailures;

    internal int DenseRowCount => denseCount;

    internal long DenseTailSwapCount => denseTailSwaps;

    internal long DenseRemapFailureCount => denseRemapFailures;

    internal long SubscriptionCellReads => subscriptions.CellMemberReads;

    internal bool PublicIsValidObserver(ObserverHandle observer)
    {
        return subscriptions.TryGetSubscription(observer, out _);
    }

    internal bool PublicIsValidView(ViewSpec view)
    {
        return SubscriptionCellResolver.TryResolveView(view, options.CellWidth, options.Layer, out _);
    }

    internal bool PublicIsLiveEntity(EntityHandle entity)
    {
        return movement.TryGetPublished(entity, out _);
    }

    /// <summary>
    /// A24 公共创建：复用 A23 Add 的同一分配/初建登记/发布路径，并把实体尾插到密集热行绑定；
    /// 非法输入或重复活体业务 ID 返回默认句柄且不产生记录。发布失败返回默认句柄，但 A03/A08 已提交状态不回滚，
    /// 实体仍留在活动集合（与 A23 Add 相同的残余风险；公开入口当前无法稳定触发发布失败，调用方不得据此假定撤销）。
    /// </summary>
    internal EntityHandle PublicCreate(long entityId, Position initialPosition, ShapeConfig shape)
    {
        ThrowIfDisposed();
        EnsureDenseCapacity(denseCount + 1);
        EntityHandle handle = movement.Create(entityId, initialPosition, shape, denseCount);
        if (handle == default)
        {
            return default;
        }
        if (!movement.TryGetLatest(handle, out EntitySnapshot staged))
        {
            movement.AbortPending();
            return default;
        }
        RealPose pose = ToRealPose(handle, staged);
        FatRegionResult registered = backend.Register(handle, pose, shape, null, dueBook.NowTick);
        if (registered.Outcome != FatRegionOutcome.Registered)
        {
            movement.AbortPending();
            return default;
        }
        movement.Commit();
        liveEntities.Add(handle);
        denseRows[denseCount] = handle;
        denseCount++;
        SyncRouterFromA08(handle);
        if (!PublishMembershipChanges(DiffCells(handle, Array.Empty<CellKey>(), GetCells(handle))))
        {
            return default;
        }
        return handle;
    }

    /// <summary>
    /// A24 公共移除：复用 A23 Remove 的撤销预约/证书、A08 清除与发布顺序，并在提交槽表时把尾行补入被删行，
    /// 只更新行绑定不改外部 Handle。
    /// </summary>
    internal WriteStatus PublicRemove(EntityHandle entity)
    {
        ThrowIfDisposed();
        if (!movement.TryGetPublished(entity, out _))
        {
            return WriteStatus.InvalidHandle;
        }
        int removedRow = -1;
        bool hasDenseRow = movement.Handles.TryResolveCommitted(entity, out removedRow) &&
            removedRow >= 0 && removedRow < denseCount && denseRows[removedRow] == entity;
        CellKey[] before = GetObserverCells(entity);
        FatRegionResult removed = backend.Remove(entity);
        if (removed.Outcome != FatRegionOutcome.Removed)
        {
            return removed.Outcome == FatRegionOutcome.InvalidHandle ? WriteStatus.InvalidHandle : WriteStatus.Conflict;
        }
        dueBook.Cancel(entity);
        safety.RevokeCertificate(entity);
        layerRouter.Remove(entity);
        layerStates.Remove(entity);
        if (movement.Remove(entity) != WriteStatus.Queued)
        {
            return WriteStatus.InvalidHandle;
        }
        if (hasDenseRow)
        {
            SwapDenseTailInto(removedRow);
        }
        movement.Commit();
        liveEntities.Remove(entity);
        return PublishMembershipChanges(DiffCells(entity, before, GetObserverCells(entity))) ? WriteStatus.Queued : WriteStatus.Conflict;
    }

    /// <summary>真实朝向变更：经 A10 撤旧证/失效旧计划并重算 A08，失效旧分层覆盖证明，发布实际差量，无向前窗口。</summary>
    internal WriteStatus PublicSetOrientation(EntityHandle entity, Rotation orientation)
    {
        ThrowIfDisposed();
        if (!movement.TryGetPublished(entity, out _))
        {
            return WriteStatus.InvalidHandle;
        }
        CellKey[] before = GetObserverCells(entity);
        SafetyOperationResult result = safety.ApplyOrientationChange(entity, orientation, dueBook.NowTick);
        switch (result.Status)
        {
            case SafetyOperationStatus.AppliedNoWindow:
            {
                InvalidateExplicitCoverage(entity);
                SyncRouterFromA08(entity);
                bool published = PublishMembershipChanges(DiffCells(entity, before, GetObserverCells(entity)));
                dueBook.Cancel(entity);
                return published ? WriteStatus.Queued : WriteStatus.Conflict;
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

    /// <summary>真实体型变更：经 A10 撤旧证/失效旧计划并以新体型重算 A08，失效旧分层覆盖证明，发布实际差量，无向前窗口。</summary>
    internal WriteStatus PublicSetShape(EntityHandle entity, ShapeConfig shape)
    {
        ThrowIfDisposed();
        if (!movement.TryGetPublished(entity, out _))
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
                SyncRouterFromA08(entity);
                bool published = PublishMembershipChanges(DiffCells(entity, before, GetObserverCells(entity)));
                dueBook.Cancel(entity);
                return published ? WriteStatus.Queued : WriteStatus.Conflict;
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
        ThrowIfDisposed();
        if (!movement.TryGetPublished(entity, out _))
        {
            return WriteStatus.InvalidHandle;
        }
        CellKey[] before = GetObserverCells(entity);
        SafetyOperationResult result = safety.ApplyMotionChange(entity, plan, dueBook.NowTick);
        switch (result.Status)
        {
            case SafetyOperationStatus.Reissued:
            {
                InvalidateExplicitCoverage(entity);
                SyncRouterFromA08(entity);
                bool published = PublishMembershipChanges(DiffCells(entity, before, GetObserverCells(entity)));
                RearmFromCertificate(entity, result.Certificate);
                return published ? WriteStatus.Queued : WriteStatus.Conflict;
            }
            case SafetyOperationStatus.AppliedNoWindow:
            {
                InvalidateExplicitCoverage(entity);
                SyncRouterFromA08(entity);
                bool published = PublishMembershipChanges(DiffCells(entity, before, GetObserverCells(entity)));
                dueBook.Cancel(entity);
                return published ? WriteStatus.Queued : WriteStatus.Conflict;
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

    /// <summary>真实运动失效：经 A10 撤旧证、作废旧预约并以当前实际值保守重核，清旧计划并发布实际差量，无向前窗口。</summary>
    internal WriteStatus PublicInvalidateMotion(EntityHandle entity)
    {
        ThrowIfDisposed();
        if (!movement.TryGetPublished(entity, out _))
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
                SyncRouterFromA08(entity);
                bool published = PublishMembershipChanges(DiffCells(entity, before, GetObserverCells(entity)));
                dueBook.Cancel(entity);
                return published ? WriteStatus.Queued : WriteStatus.Conflict;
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
        publication.UnregisterObserver(observer);
        dispatcher.RemoveObserver(observer);
        reducer.ClearObserver(observer);
        subscriptions.RemoveObserver(observer);
        return WriteStatus.Queued;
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
        ReadCount count = subscriptions.GetVisible(observer, destination);
        return new ReadCount(count.Status, count.Required, count.Written, publication.PublishedVersion);
    }

    /// <summary>公开批量读取仅 Preload（排除 Visible），容量不足原子返回 Required 且不改目标，版本取当前世界发布版本。</summary>
    internal ReadCount PublicGetPreload(ObserverHandle observer, Span<EntityHandle> destination)
    {
        ThrowIfDisposed();
        ReadCount count = subscriptions.GetPreload(observer, destination);
        return new ReadCount(count.Status, count.Required, count.Written, publication.PublishedVersion);
    }

    /// <summary>
    /// A24 统一精判覆盖构造：所有覆盖格一律按宿主 options.Layer 标记，避免 A23 P2-1 路由层与发布层错配；
    /// 显式分层覆盖仅在其姿态/形状签名与当前一致时沿用，否则回退当前 G 并置 IsComplete=false；coverageProved=false 时明确回退。
    /// </summary>
    internal bool PublicTryBuildPrecisionCoverage(EntityHandle entity, bool coverageProved, out PrecisionCoverage coverage)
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
                cells = new CellKey[state.Coverage.Length];
                for (int i = 0; i < cells.Length; i++)
                {
                    cells[i] = new CellKey(layer, state.Coverage[i].X, state.Coverage[i].Z);
                }
            }
            else
            {
                CellKey[] g = GetCells(entity);
                cells = new CellKey[g.Length];
                for (int i = 0; i < g.Length; i++)
                {
                    cells[i] = new CellKey(layer, g[i].X, g[i].Z);
                }
                complete = false;
            }
        }
        else
        {
            CellKey[] g = GetCells(entity);
            cells = new CellKey[g.Length];
            for (int i = 0; i < g.Length; i++)
            {
                cells[i] = new CellKey(layer, g[i].X, g[i].Z);
            }
        }
        coverage = new PrecisionCoverage(layer, publication.PublishedVersion, complete, cells);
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
        out PrecisionResult result)
    {
        ThrowIfDisposed();
        result = default;
        if (view == null || view.Version < 0 || !subscriptions.TryGetSubscription(observer, out _))
        {
            return false;
        }
        if (!movement.TryGetPublished(entity, out EntitySnapshot state) || !backend.TryGetSnapshot(entity, out _))
        {
            return false;
        }
        if (!PublicTryBuildPrecisionCoverage(entity, coverageProved, out PrecisionCoverage coverage))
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
        EnsureDenseCapacity(denseCount + handles.Length);
        movement.Commit();
        List<CellDelta> changes = new();
        for (int i = 0; i < handles.Length; i++)
        {
            EntityHandle handle = handles[i];
            liveEntities.Add(handle);
            denseRows[denseCount] = handle;
            denseCount++;
            SyncRouterFromA08(handle);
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
        if (!movement.Handles.TryResolveCommitted(handle, out int row) || row < 0 || row >= denseCount || denseRows[row] != handle)
        {
            return false;
        }
        denseIndex = row;
        return true;
    }

    internal bool PublicTryGetDenseHandle(int denseIndex, out EntityHandle handle)
    {
        ThrowIfDisposed();
        if ((uint)denseIndex >= (uint)denseCount)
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

    /// <summary>
    /// 把密集尾行补入被删行；尾部 Handle 必为已提交且未脏的活体（调用前已校验），StageRemap 失败在公开路径不可达，
    /// 若发生则计数 DenseRemapFailureCount 并保持索引连续性（该尾实体热行诊断随之为 false，需由调用方按失败诊断）。
    /// </summary>
    private void SwapDenseTailInto(int removedRow)
    {
        int last = denseCount - 1;
        EntityHandle tail = denseRows[last];
        if (removedRow != last)
        {
            if (!movement.Handles.StageRemap(tail, removedRow))
            {
                denseRemapFailures++;
                denseRows[last] = default;
                denseCount = last;
                return;
            }
            denseRows[removedRow] = tail;
            denseRows[last] = default;
            denseCount = last;
            denseTailSwaps++;
            return;
        }
        denseRows[last] = default;
        denseCount = last;
    }

    private void EnsureDenseCapacity(int needed)
    {
        if (needed <= denseRows.Length)
        {
            return;
        }
        int capacity = denseRows.Length == 0 ? 16 : denseRows.Length;
        while (capacity < needed)
        {
            capacity *= 2;
        }
        Array.Resize(ref denseRows, capacity);
    }
}
