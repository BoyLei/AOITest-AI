using System;
using System.Collections.Generic;
using WorldSpatial.V1.Contracts;
using WorldSpatial.V1.Ports;

namespace WorldSpatial.V1.ObserverSubscriptions;

/// <summary>将粗视域矩形/非矩形分类或已知格集合归一为互斥 V/U，V 优先且不扫描世界。</summary>
public static class SubscriptionCellResolver
{
    /// <summary>从闭合视域矩形及可选分类器解析 V/U；输入非法返回 false 且不输出集合。</summary>
    public static bool TryResolveView(ViewSpec view, double cellWidth, IndexLayer layer, out SubscriptionCellSet? cells)
    {
        cells = null;
        if (!double.IsFinite(cellWidth) || cellWidth <= 0)
        {
            return false;
        }
        if (!IsValidRect(view.Visible) || !IsValidRect(view.Preload))
        {
            return false;
        }
        HashSet<CellKey>? visible = CollectRegion(view.Visible, view.VisibleFootprint, cellWidth, layer);
        if (visible is null)
        {
            return false;
        }
        HashSet<CellKey>? preload = CollectRegion(view.Preload, view.PreloadFootprint, cellWidth, layer);
        if (preload is null)
        {
            return false;
        }
        preload.ExceptWith(visible);
        cells = new SubscriptionCellSet(visible, preload);
        return true;
    }

    /// <summary>把已知可见格与预载格集合去重并互斥化；同一格同时出现在两者时归 V，层级按 CellKey 区分。</summary>
    public static SubscriptionCellSet ResolveKnownSets(ReadOnlySpan<CellKey> visibleCells, ReadOnlySpan<CellKey> preloadCells)
    {
        HashSet<CellKey> visible = new();
        foreach (CellKey cell in visibleCells)
        {
            visible.Add(cell);
        }
        HashSet<CellKey> preload = new();
        foreach (CellKey cell in preloadCells)
        {
            if (!visible.Contains(cell))
            {
                preload.Add(cell);
            }
        }
        return new SubscriptionCellSet(visible, preload);
    }

    private static bool IsValidRect(ViewRect rect)
    {
        return double.IsFinite(rect.MinX) && double.IsFinite(rect.MinZ) && double.IsFinite(rect.MaxX) && double.IsFinite(rect.MaxZ) &&
            rect.MinX <= rect.MaxX && rect.MinZ <= rect.MaxZ;
    }

    private static HashSet<CellKey>? CollectRegion(ViewRect rect, IViewFootprint? footprint, double cellWidth, IndexLayer layer)
    {
        if (!TryClosedRange(rect.MinX, rect.MaxX, cellWidth, out int startX, out int endX))
        {
            return null;
        }
        if (!TryClosedRange(rect.MinZ, rect.MaxZ, cellWidth, out int startZ, out int endZ))
        {
            return null;
        }
        // 纯矩形每格必入集。限制一次性预留，分类器或大范围仍按需增长。
        const int MaxInitialCells = 8192;
        long columns = (long)endX - startX + 1;
        long rows = (long)endZ - startZ + 1;
        HashSet<CellKey> result = footprint is null && rows <= MaxInitialCells / columns
            ? new HashSet<CellKey>((int)(columns * rows))
            : new HashSet<CellKey>();
        int z = startZ;
        while (true)
        {
            int x = startX;
            while (true)
            {
                bool included = true;
                if (footprint is not null)
                {
                    // 外部分类器失败属于本次视域解析拒绝；此时只构造临时格集合，未改正式订阅。
                    ViewRect cell = CellRect(x, z, cellWidth);
                    try
                    {
                        included = footprint.ClassifyCell(cell) != RegionCellRelation.Outside;
                    }
                    catch (Exception)
                    {
                        return null;
                    }
                }
                if (included)
                {
                    result.Add(new CellKey(layer, x, z));
                }
                if (x == endX)
                {
                    break;
                }
                x++;
            }
            if (z == endZ)
            {
                break;
            }
            z++;
        }
        return result;
    }

    private static ViewRect CellRect(int x, int z, double cellWidth)
    {
        double minX = (double)x * cellWidth;
        double minZ = (double)z * cellWidth;
        return new ViewRect(minX, minZ, ((double)x + 1.0) * cellWidth, ((double)z + 1.0) * cellWidth);
    }

    private static bool TryClosedRange(double min, double max, double width, out int start, out int end)
    {
        if (!TryPointCell(min, width, out start) || !TryPointCell(max, width, out end))
        {
            start = 0;
            end = 0;
            return false;
        }
        return start <= end;
    }

    private static bool TryPointCell(double value, double width, out int cell)
    {
        double quotient = value / width;
        double floor = quotient == 0 && value < 0 ? -1 : Math.Floor(quotient);
        if (floor < int.MinValue || floor > int.MaxValue)
        {
            cell = 0;
            return false;
        }
        cell = WorldConventions.PointCell(value, width);
        return true;
    }
}
