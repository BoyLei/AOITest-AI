#if AOI_INTEREST_R2
using System;
using System.Collections.Generic;
using WorldSpatial.V1.Contracts;
using WorldSpatial.V1.Integration.Deadline;
using WorldSpatial.V1.Ports;

namespace WorldSpatial.V1.Integration.PublicFacade;

/// <summary>可撤销的独立关注区模式。所有观察者必须显式纳入宿主。域外不提供完整空间桶。</summary>
public sealed partial class PublicAoiWorld : IAoiPlayerPositionInput
{
    private HashSet<EntityHandle> pendingMeasured;
    private bool acceptedBeforeClear;
    private bool coldBlocked;
    private bool legacyRestored;
    private int failedStagedCount;

    /// <summary>私有原型入口。本批封闭前只排队，锁住移动前的单个视野，归位按上层新视域。</summary>
    public WriteStatus QueueReturnRegion(bool begin)
    {
        ThrowIfDisposed();
        if (externalReadDepth != 0 || !host.PointFirst || authority != null || ObserverCount != 1 ||
            host.RegionRequest != 0 || begin == host.HasRegion)
        {
            return WriteStatus.Conflict;
        }
        host.RegionRequest = begin ? 1 : 2;
        return WriteStatus.Queued;
    }

    private void ResetColdPolicy()
    {
        coldBlocked = false;
        legacyRestored = false;
    }

    /// <summary>仅可在首次写入前启用。宽度按米向可见及预加载格外扩，保留实际登记重叠。</summary>
    public bool EnableMeasuredInterest(bool completeObservers, double width = 1)
    {
        return EnableInterestMode(completeObservers, width, false, false);
    }

    /// <summary>
    /// 显式坐标流。格宽与登记余量沿用宿主配置，width 仅为相机保护带（1 至 2 米）。
    /// 宿主需能表示末格外沿，固定形状的最大偏移、半尺寸与登记余量之和不得超过 16384 格。
    /// 未设置玩家时只使用观察者。冷实体没新点即保留最后实点。
    /// </summary>
    public bool EnablePointInterest(bool completeObservers, double width = 1, bool coldGridRegistration = false)
    {
        return width >= 1 && width <= 2 && EnableInterestMode(completeObservers, width, true, coldGridRegistration);
    }

    /// <summary>
    /// 点流模式下暂存玩家中心。下次有效 Tick 按末格的九宫格保温，null 解除。
    /// 只决定动态维护，不新增观察者，也不改变可见、预载和公开读格范围。
    /// </summary>
    public WriteStatus SetPlayerPosition(Position? position)
    {
        ThrowIfDisposed();
        if (externalReadDepth != 0 || !host.PointFirst)
        {
            return WriteStatus.Conflict;
        }
        (int X, int Z)? cell = null;
        if (position is Position p)
        {
            if (!IsFinite(p))
            {
                return WriteStatus.InvalidInput;
            }
            try
            {
                double size = host.PointCellWidth;
                cell = (WorldConventions.PointCell(p.X, size), WorldConventions.PointCell(p.Z, size));
            }
            catch (ArgumentOutOfRangeException)
            {
                return WriteStatus.InvalidInput;
            }
        }
        CheckPendingWriteCapacity(keepCold: true);
        frameInput.PlayerCell = cell;
        frameInput.PlayerWrites++;
        return WriteStatus.Queued;
    }

    /// <summary>控制冷点公开读取时是否返回中心格。点流内部始终按格查找静止候选。</summary>
    public bool ColdGridRegistration => host.ColdGridRegistration;

    /// <summary>创建固定体型、恒等朝向、仅由坐标驱动的实体。身份、受理和发布仍使用原批。</summary>
    public EntityHandle CreatePoint(long entityId, Position point, ShapeConfig shape)
    {
        ThrowIfDisposed();
        if (!host.PointFirst || externalReadDepth != 0 || !IsValidShape(shape) ||
            Math.Abs(shape.LocalCenter.X) > 512 || Math.Abs(shape.LocalCenter.Y) > 512 ||
            Math.Abs(shape.LocalCenter.Z) > 512 || shape.Size.X > 1024 || shape.Size.Y > 1024 ||
            shape.Size.Z > 1024 || shape.Radius > 512 || shape.Height > 1024)
        {
            return default;
        }
        EntityHandle entity = Create(entityId, point, shape);
        if (entity != default)
        {
            pendingMeasured.Add(entity);
            int i=FindFinal(entity);
            if(i>=0)
            {
                MarkMeasuredFinal(entity);
                if(!host.PointFirst) MakeCompatibility(entity);
            }
            else pending[pending.Count - 1].Command.Measured=true;
        }
        return entity;
    }

    /// <summary>显式提交只在所处操作次序真实入带时适用的计划。冷实体不持有历史计划。</summary>
    public WriteStatus OfferPointMotion(EntityHandle handle, MotionPlan plan)
    {
        ThrowIfDisposed();
        if (externalReadDepth != 0 || !host.PointFirst)
        {
            return WriteStatus.Conflict;
        }
        if (!host.PublicIsWritableEntity(handle) || !IsPositionStream(handle))
        {
            return WriteStatus.InvalidHandle;
        }
        return QueueAuthorizedMotion(handle, plan);
    }

    private bool EnableInterestMode(bool completeObservers, double width, bool pointFirst, bool coldGridRegistration)
    {
        ThrowIfDisposed();
        if (!completeObservers || externalReadDepth != 0 || dispatchDepth != 0 || hasTicked || acceptedBeforeClear
            || PendingStagedCount != 0 || pendingMeasured != null || !host.EnableInterest(width, pointFirst, coldGridRegistration))
        {
            return false;
        }
        pendingMeasured = new HashSet<EntityHandle>();
        return true;
    }

    /// <summary>声明仅由实际位置包驱动的固定一米单位盒。没有新样本时保持原位，无自主计划。</summary>
    public EntityHandle CreateMeasured(long entityId, Position point)
    {
        ThrowIfDisposed();
        if (pendingMeasured == null || externalReadDepth != 0)
        {
            return default;
        }
        var shape = new ShapeConfig(ShapeKind.Box, default, new Position(1, 1, 1), 0, 0);
        EntityHandle entity = Create(entityId, point, shape);
        if (entity != default)
        {
            pendingMeasured.Add(entity);
            int i=FindFinal(entity);
            if(i>=0)
            {
                MarkMeasuredFinal(entity);
                if(!host.PointFirst) MakeCompatibility(entity);
            }
            else pending[pending.Count - 1].Command.Measured=true;
        }
        return entity;
    }

    /// <summary>读取已发布的权威位置、姿态版、中心格及冷热状态。偏心体的原点可能不可映射。</summary>
    public bool TryReadAuthority(EntityHandle entity, out Position point, out long version, out CellKey? center, out bool cold)
    {
        ThrowIfDisposed();
        return host.ReadAuthority(entity, out point, out version, out center, out cold);
    }

    /// <summary>先预留所有容量，再逆序合并普通槽与紧凑点。普通位置和完整校验行的下标不变。</summary>
    private void RestoreColdBatch()
    {
        ReadOnlySpan<DeadlineAoiHost.ColdPosition> batch = host.PendingColdPositions;
        ReadOnlySpan<DeadlineAoiHost.ColdRun> runs = host.PendingColdRuns;
        int regular = pending.Count;
        int offset = positionOperations.Count;
        int total = checked(regular + batch.Length);
        int end = checked(offset + batch.Length);
        _ = checked(total + mergedPositionWriteCount);
        _ = checked(validationCount + batch.Length);
        if (!host.ValidColdRuns(regular))
        {
            throw new InvalidOperationException("Invalid cold position sequence.");
        }
        pending.EnsureCapacity(total);
        positionOperations.EnsureCapacity(end);
        foreach (ref readonly var sample in batch)
        {
            int previous = GetValidationSlot(sample.Slot).Batch;
            if (previous == validationBatch || previous == -validationBatch)
            {
                throw new InvalidOperationException("Cold position already has a regular slot.");
            }
        }

        // 此后不再分配。冷位置附加到普通位置数组，命令 token 独立决定实际执行次序。
        foreach (ref readonly var sample in batch)
        {
            ref ValidationSlot slot = ref GetValidationSlot(sample.Slot);
            slot.Index = positionOperations.Count;
            slot.Batch = validationBatch;
            validationCount++;
            positionOperations.Add(new PublicPositionWrite(host.ColdHandle(sample.Slot), sample.Point, 1));
            pending.Add(default(PublicBatchSlot));
        }
        int dst = total;
        int segment = runs.Length - 1;
        int cold = batch.Length;
        for (int b = regular; b >= 0; b--)
        {
            if (b == 0 || (segment >= 0 && runs[segment].BeforeRegularCount == b))
            {
                int start = b == 0 ? 0 : runs[segment--].Start;
                while (cold > start)
                {
                    pending[--dst] = new PublicBatchSlot(offset + --cold);
                }
            }
            if (b != 0)
            {
                pending[--dst] = pending[b - 1];
            }
        }
#if W1_SCOPE
        authority?.Scope.Expanded.Add(batch.Length);
#endif
        host.ClearColdBatch();
    }

    private bool IsPositionStream(EntityHandle entity)
    {
        return pendingMeasured != null && (host.IsMeasured(entity) || pendingMeasured.Contains(entity));
    }
}
#endif
