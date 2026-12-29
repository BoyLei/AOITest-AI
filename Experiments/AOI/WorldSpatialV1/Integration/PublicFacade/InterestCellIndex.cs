#if AOI_INTEREST_R2
using System;
using System.Collections.Generic;
using WorldSpatial.V1.Contracts;

namespace WorldSpatial.V1.Integration.Deadline;

/// <summary>在封闭批内维护点流中心格，视域变化只从受影响的格取候选。</summary>
public sealed partial class DeadlineAoiHost
{
    /// <summary>格链借用本世界槽表，身份沿用 Entry 的代次，注销先摘链后释放槽。</summary>
    private sealed partial class InterestPartition
    {
        /// <summary>每个非空格只存一个链头。特殊体按保守半径分档，档宽同时限制查询外扩量。</summary>
        private sealed class PointGrid
        {
            internal readonly double Size;
            internal readonly Dictionary<(int X, int Z), int> Heads = new();

            internal PointGrid(double size)
            {
                Size = size;
            }

            // 求按 PointCell 的除法落入指定格的首个可表示坐标。小数格宽的乘积可能舍入到格线两侧。
            internal double Start(long cell)
            {
                double edge = cell * Size;
                // 零线需保留负次正规数所在的前一格。原八米格乘法精确，直接返回。
                if (cell == 0 || Size == 8)
                {
                    return edge;
                }
                if (edge / Size < cell)
                {
                    return PortableMath.BitIncrement(edge);
                }
                double previous = PortableMath.BitDecrement(edge);
                return previous / Size >= cell ? previous : edge;
            }

            // 保护带可越过合法格号端点。负次正规数除以格宽后可能变成负零。
            internal int Axis(double coordinate)
            {
                double q = coordinate / Size;
                return q == 0 && coordinate < 0 ? -1 : (int)Math.Clamp(Math.Floor(q), int.MinValue, int.MaxValue);
            }
        }

        private readonly PointGrid unitGrid;
        private Dictionary<double, PointGrid> shapeGrids;
        private readonly List<EntityHandle> deferredPoints;
        private readonly List<ViewRect> pieces;
        private readonly HashSet<int> visitedHeads;
        private long sweepId;
        private (int X, int Z)? playerCell;

        internal bool SetPlayerCell((int X, int Z)? cell)
        {
            if (playerCell == cell)
            {
                return false;
            }
            playerCell = cell;
            return true;
        }

        // 一个大体不能迫使所有单位点扩大检索半径。每个特殊体只进一个档，仍用原形状规则精判。
        private PointGrid ShapeGrid(double radius)
        {
            double size = unitGrid.Size;
            while (size <= radius && size < double.MaxValue)
            {
                size = Math.Min(size * 2, double.MaxValue);
            }
            shapeGrids ??= new Dictionary<double, PointGrid>();
            if (!shapeGrids.TryGetValue(size, out PointGrid grid))
            {
                grid = new PointGrid(size);
                shapeGrids.Add(size, grid);
            }
            return grid;
        }

        private void IndexCenter(int slot, in Position point, PointGrid grid)
        {
            ref Entry entry = ref entries[slot];
            var cell = (grid.Axis(point.X), grid.Axis(point.Z));
            if (entry.Grid == grid && entry.Cell == cell)
            {
                return;
            }
            if (entry.Grid != null)
            {
                UnlinkCenter(ref entry);
            }
            entry.Grid = grid;
            entry.Cell = cell;
            entry.Previous = -1;
            entry.Next = -1;
            if (grid.Heads.TryGetValue(cell, out int first))
            {
                entry.Next = first;
                entries[first].Previous = slot;
            }
            grid.Heads[cell] = slot;
        }

        private void UnlinkCenter(ref Entry entry)
        {
            if (entry.Previous >= 0)
            {
                entries[entry.Previous].Next = entry.Next;
            }
            else if (entry.Next >= 0)
            {
                entry.Grid.Heads[entry.Cell] = entry.Next;
            }
            else
            {
                entry.Grid.Heads.Remove(entry.Cell);
            }
            if (entry.Next >= 0)
            {
                entries[entry.Next].Previous = entry.Previous;
            }
        }

        // 有序兼容操作必须等到本段末点或计划屏障。跨格后不保证还在视域差集内。
        private void DeferPoint(int slot)
        {
            ref Entry entry = ref entries[slot];
            if (!entry.PointChanged)
            {
                deferredPoints.Add(Handle(slot));
                entry.PointChanged = true;
            }
            entry.ClassifiedAt = 0;
        }

        private bool ReconcileIndex()
        {
            foreach (EntityHandle entity in deferredPoints)
            {
                if (Contains(entity) && !ResolvePointBarrier(entity.Slot))
                {
                    return false;
                }
            }
            deferredPoints.Clear();
            visitedHeads.Clear();
            if (!VisitChanges(unitGrid))
            {
                return false;
            }
            if (shapeGrids != null)
            {
                foreach (PointGrid grid in shapeGrids.Values)
                {
                    if (!VisitChanges(grid))
                    {
                        return false;
                    }
                }
            }
            return true;
        }

        private bool VisitChanges(PointGrid grid)
        {
            if (grid.Heads.Count == 0)
            {
                return true;
            }
            // PreparePointBands 已交换两组缓冲。链头按槽去重，不为空格保留访问记录。
            return VisitDifference(grid, proposedBands, activeBands) && VisitDifference(grid, activeBands, proposedBands);
        }

        private bool VisitDifference(PointGrid grid, HashSet<PointBand> source, HashSet<PointBand> other)
        {
            bool unit = grid == unitGrid;
            foreach (PointBand band in source)
            {
                if (other.Contains(band))
                {
                    continue;
                }
                pieces.Clear();
                pieces.Add(unit ? band.Unit : band.Bounds);
                foreach (PointBand cover in other)
                {
                    Subtract(unit ? cover.Unit : cover.Bounds);
                    if (pieces.Count == 0)
                    {
                        break;
                    }
                }
                foreach (ViewRect strip in pieces)
                {
                    if (!VisitStrip(grid, strip, unit ? 0 : grid.Size))
                    {
                        return false;
                    }
                }
            }
            return true;
        }

        /// <summary>在连续坐标上做闭矩形差，再映射到格。边界在同格内微移也保留窄条，重合内部不查桶。</summary>
        private void Subtract(ViewRect cut)
        {
            for (int i = pieces.Count - 1; i >= 0; i--)
            {
                ViewRect r = pieces[i];
                double l = Math.Max(r.MinX, cut.MinX);
                double b = Math.Max(r.MinZ, cut.MinZ);
                double right = Math.Min(r.MaxX, cut.MaxX);
                double top = Math.Min(r.MaxZ, cut.MaxZ);
                if (l > right || b > top)
                {
                    continue;
                }
                pieces.RemoveAt(i);
                if (r.MinX < l)
                {
                    pieces.Add(new ViewRect(r.MinX, r.MinZ, PortableMath.BitDecrement(l), r.MaxZ));
                }
                if (right < r.MaxX)
                {
                    pieces.Add(new ViewRect(PortableMath.BitIncrement(right), r.MinZ, r.MaxX, r.MaxZ));
                }
                if (r.MinZ < b)
                {
                    pieces.Add(new ViewRect(l, r.MinZ, right, PortableMath.BitDecrement(b)));
                }
                if (top < r.MaxZ)
                {
                    pieces.Add(new ViewRect(l, PortableMath.BitIncrement(top), right, r.MaxZ));
                }
            }
        }

        private bool VisitStrip(PointGrid grid, ViewRect strip, double padding)
        {
            int x0 = grid.Axis(strip.MinX - padding);
            int x1 = grid.Axis(strip.MaxX + padding);
            int z0 = grid.Axis(strip.MinZ - padding);
            int z1 = grid.Axis(strip.MaxZ + padding);
            for (long z = z0; z <= z1; z++)
            {
                for (long x = x0; x <= x1; x++)
                {
                    var cell = ((int)x, (int)z);
                    if (!grid.Heads.TryGetValue(cell, out int slot) || !visitedHeads.Add(slot))
                    {
                        continue;
                    }
                    // 转热和转冷都不改变中心格，遍历期间链保持稳定。
                    while (slot >= 0)
                    {
                        if (!ResolvePointBarrier(slot))
                        {
                            return false;
                        }
                        slot = entries[slot].Next;
                    }
                }
            }
            return true;
        }
    }
}
#endif
