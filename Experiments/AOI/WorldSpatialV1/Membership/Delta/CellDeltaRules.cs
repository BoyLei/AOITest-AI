using System;
using System.Collections.Generic;
using WorldSpatial.V1.Ports;

namespace WorldSpatial.V1.Membership.Delta;

/// <summary>按集合语义计算旧与目标正式格键的差量；只输出新增和移除，交集不写出。</summary>
public static class CellDeltaRules
{
    /// <summary>比较旧与目标正式格键集合；输入非法或任一缓冲不足时两个输出缓冲都不修改。</summary>
    public static CellDeltaResult Diff(
        ReadOnlySpan<CellKey> registered,
        ReadOnlySpan<CellKey> target,
        Span<CellKey> addedDestination,
        Span<CellKey> removedDestination)
    {
        var registeredSet = new HashSet<CellKey>();
        var targetSet = new HashSet<CellKey>();
        if (!TryCollectSet(registered, registeredSet) || !TryCollectSet(target, targetSet))
        {
            return new CellDeltaResult(CellDeltaStatus.InvalidInput, 0, 0, 0, 0, 0);
        }
        var added = new List<CellKey>();
        var removed = new List<CellKey>();
        int shared = Compute(registeredSet, targetSet, added, removed);
        if (added.Count > addedDestination.Length || removed.Count > removedDestination.Length)
        {
            return new CellDeltaResult(
                CellDeltaStatus.InsufficientCapacity, 0, 0, added.Count, removed.Count, shared);
        }
        for (int i = 0; i < added.Count; i++)
        {
            addedDestination[i] = added[i];
        }
        for (int i = 0; i < removed.Count; i++)
        {
            removedDestination[i] = removed[i];
        }
        return new CellDeltaResult(
            CellDeltaStatus.Computed, added.Count, removed.Count, added.Count, removed.Count, shared);
    }

    /// <summary>将格键收集为唯一集合；未定义层或重复键返回 false 并清空目标集合。</summary>
    internal static bool TryCollectSet(ReadOnlySpan<CellKey> cells, HashSet<CellKey> destination)
    {
        destination.Clear();
        for (int i = 0; i < cells.Length; i++)
        {
            if (!IsValidCell(cells[i]) || !destination.Add(cells[i]))
            {
                destination.Clear();
                return false;
            }
        }
        return true;
    }

    /// <summary>格键的层成员必须是已定义的内部层级。</summary>
    internal static bool IsValidCell(CellKey cell)
    {
        return (uint)cell.Layer <= (uint)IndexLayer.Large;
    }

    /// <summary>从唯一集合计算新增、移除与交集数量，供纯差量与成员索引共用。</summary>
    internal static int Compute(
        HashSet<CellKey> registered,
        HashSet<CellKey> target,
        List<CellKey> added,
        List<CellKey> removed)
    {
        added.Clear();
        removed.Clear();
        foreach (CellKey cell in registered)
        {
            if (!target.Contains(cell))
            {
                removed.Add(cell);
            }
        }
        // 两个集合使用相同比较器，等长且没有移除项时也不会有新增项。
        if (removed.Count == 0 && registered.Count == target.Count)
        {
            return target.Count;
        }
        foreach (CellKey cell in target)
        {
            if (!registered.Contains(cell))
            {
                added.Add(cell);
            }
        }
        return target.Count - added.Count;
    }
}
