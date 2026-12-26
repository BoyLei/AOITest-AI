#if AOI_INTEREST_R2
using System;
using System.Collections.Generic;
using WorldSpatial.V1.Contracts;
using WorldSpatial.V1.Integration.Deadline;
using WorldSpatial.V1.Ports;

namespace WorldSpatial.V1.Integration.PublicFacade;

/// <summary>可撤销的独立关注区模式。所有观察者必须显式纳入宿主。域外不提供完整空间桶。</summary>
public sealed partial class PublicAoiWorld
{
    private HashSet<EntityHandle> pendingMeasured;
    private bool acceptedBeforeClear;
    private bool coldBlocked;
    private bool legacyRestored;
    private int failedStagedCount;

    private void ResetColdPolicy()
    {
        coldBlocked = false;
        legacyRestored = false;
    }

    /// <summary>仅可在首次写入前启用。宽度按米向可见及预加载格外扩，保留实际登记重叠。</summary>
    public bool EnableMeasuredInterest(bool completeObservers, double width = 1)
    {
        ThrowIfDisposed();
        if (!completeObservers || externalReadDepth != 0 || dispatchDepth != 0 || hasTicked || acceptedBeforeClear
            || pending.Count != 0 || pendingMeasured != null || !host.EnableInterest(width))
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
            pending[pending.Count - 1].Command.Measured = true;
            pendingMeasured.Add(entity);
        }
        return entity;
    }

    /// <summary>读取已发布的权威位置、姿态版、中心格及冷热状态。偏心热体的原点可能不可映射。</summary>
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
