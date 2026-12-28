using System;
using System.Collections.Generic;
using WorldSpatial.V1.Contracts;
using WorldSpatial.V1.Ports;

namespace WorldSpatial.V1.ObserverSubscriptions;

/// <summary>观察者订阅格从旧带到新带的变化类别。</summary>
public enum SubscriptionCellChange
{
    EnterVisible,
    LeaveVisible,
    EnterPreload,
    LeavePreload,
    VisibleToPreload,
    PreloadToVisible
}

/// <summary>单个格在旧新互斥 V/U 之间的带迁移。</summary>
public readonly struct SubscriptionCellDelta
{
    public SubscriptionCellDelta(CellKey cell, SubscriptionCellChange change)
    {
        Cell = cell;
        Change = change;
    }

    public CellKey Cell { get; }
    public SubscriptionCellChange Change { get; }
}

/// <summary>一次观察者视域更新的订阅格差集；格按层、X、Z 排序，空差集不含条目。</summary>
public sealed class SubscriptionDiff
{
    private static readonly SubscriptionDiff empty = new(Array.Empty<SubscriptionCellDelta>());
    private readonly SubscriptionCellDelta[] changes;

    internal SubscriptionDiff(SubscriptionCellDelta[] changes)
    {
        this.changes = changes;
    }

    public static SubscriptionDiff Empty => empty;
    public IReadOnlyList<SubscriptionCellDelta> Changes => changes;
    public int Count => changes.Length;
    public bool IsEmpty => changes.Length == 0;

    public bool Contains(CellKey cell, SubscriptionCellChange change)
    {
        foreach (SubscriptionCellDelta delta in changes)
        {
            if (delta.Cell == cell && delta.Change == change)
            {
                return true;
            }
        }
        return false;
    }
}

/// <summary>某观察者或解析结果的互斥格集合；V 与 U 不含同一格，V 优先。</summary>
public sealed class SubscriptionCellSet
{
    private readonly HashSet<CellKey> visible;
    private readonly HashSet<CellKey> preloadOnly;
    private readonly CellKey[] visibleOrdered;
    private readonly CellKey[] preloadOrdered;

    internal SubscriptionCellSet(HashSet<CellKey> visible, HashSet<CellKey> preloadOnly)
    {
        this.visible = visible;
        this.preloadOnly = preloadOnly;
        visibleOrdered = ToSortedArray(visible);
        preloadOrdered = ToSortedArray(preloadOnly);
    }

    public int VisibleCount => visible.Count;
    public int PreloadOnlyCount => preloadOnly.Count;
    public IReadOnlyList<CellKey> VisibleCells => visibleOrdered;
    public IReadOnlyList<CellKey> PreloadOnlyCells => preloadOrdered;

    public bool ContainsVisible(CellKey cell)
    {
        return visible.Contains(cell);
    }

    public bool ContainsPreloadOnly(CellKey cell)
    {
        return preloadOnly.Contains(cell);
    }

    internal HashSet<CellKey> VisibleSet => visible;
    internal HashSet<CellKey> PreloadOnlySet => preloadOnly;

    internal static CellKey[] ToSortedArray(HashSet<CellKey> cells)
    {
        CellKey[] result = new CellKey[cells.Count];
        cells.CopyTo(result);
        Array.Sort(result, CompareCells);
        return result;
    }

    internal static int CompareCells(CellKey left, CellKey right)
    {
        int byLayer = left.Layer.CompareTo(right.Layer);
        if (byLayer != 0)
        {
            return byLayer;
        }
        int byX = left.X.CompareTo(right.X);
        return byX != 0 ? byX : left.Z.CompareTo(right.Z);
    }
}

/// <summary>普通矩形的实际闭格边界，按世界格宽及层区分；不保存连续视域坐标。</summary>
internal readonly record struct RectangleCellRange(int MinX, int MinZ, int MaxX, int MaxZ);

/// <summary>仅普通矩形可以用实际可见/预载闭格边界复用格集；外部分类器不得使用本签名。</summary>
internal readonly record struct ObserverRectangleGridRange(
    RectangleCellRange Visible, RectangleCellRange Preload, double CellWidth, IndexLayer Layer);

/// <summary>观察者当前已接受的互斥 V/U 快照及订阅版本。</summary>
public sealed class SubscriptionSnapshot
{
    internal SubscriptionSnapshot(long version, SubscriptionCellSet cells)
    {
        Version = version;
        Cells = cells;
    }

    public long Version { get; }
    public SubscriptionCellSet Cells { get; }
}

/// <summary>视域更新结果；失败时 Diff 为空且不改变观察者状态。</summary>
public readonly struct SubscriptionUpdateResult
{
    internal SubscriptionUpdateResult(WriteStatus status, SubscriptionDiff diff)
    {
        Status = status;
        Diff = diff;
    }

    public WriteStatus Status { get; }
    public SubscriptionDiff Diff { get; }
    public bool Succeeded => Status == WriteStatus.Queued;
}

/// <summary>按格读取当前正式成员的只读快照入口；只读指定格，不扫描世界。</summary>
public interface ICellMemberSource
{
    /// <summary>写入 destination 该格当前有效成员；调用前 destination 已清空，只读不修改世界。</summary>
    void ReadCell(CellKey cell, List<EntityHandle> destination);
}

/// <summary>单个格成员关系增删，只驱动订阅该格的观察者。</summary>
public readonly struct CellMembershipChange
{
    public CellMembershipChange(CellKey cell, EntityHandle entity, bool added)
    {
        Cell = cell;
        Entity = entity;
        Added = added;
    }

    public CellKey Cell { get; }
    public EntityHandle Entity { get; }
    public bool Added { get; }
}

/// <summary>单观察者一次提交后的净区带变化回调；数组仅在本次调用有效。</summary>
public delegate void ObserverZoneBatchHandler(ObserverHandle observer, long subscriptionVersion, ReadOnlySpan<ZoneChange> changes);
