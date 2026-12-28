using System;
using System.Collections.Generic;
using WorldSpatial.V1.Contracts;
using WorldSpatial.V1.Ports;

namespace WorldSpatial.V1.StaticObservers
{
    /// <summary>
    /// 解析零原点的世界 XZ 静态网格及单视域的粗关注格。
    /// 只做格坐标与外部只读 footprint 分类，不读取实体、观察者或成员，不执行三维精判。
    /// </summary>
    public static class StaticCellResolver
    {
        /// <summary>
        /// 按世界坐标及正有限格宽定位实际静态格。单点在恰好贴格线时归新格。
        /// 坐标或格索引无法表示时返回 false，输出默认值且不得使用。
        /// </summary>
        public static bool TryGetPointCell(double worldX, double worldZ, double cellWidth, out CellKey cell)
        {
            cell = default;
            if (!double.IsFinite(worldX) || !double.IsFinite(worldZ) ||
                !double.IsFinite(cellWidth) || cellWidth <= 0)
            {
                return false;
            }

            try
            {
                int x = WorldConventions.PointCell(worldX, cellWidth);
                int z = WorldConventions.PointCell(worldZ, cellWidth);
                cell = new CellKey(IndexLayer.Static, x, z);
                return true;
            }
            catch (ArgumentOutOfRangeException)
            {
                return false;
            }
        }

        /// <summary>
        /// 解析真实世界闭矩形覆盖的包含首尾格索引。最大端点恰贴格线时包括该新格。
        /// 仅输出范围，不枚举格成员；输入无效时两个输出均为默认值。
        /// </summary>
        public static bool TryGetClosedRange(ViewRect rect, double cellWidth, out CellKey minCell, out CellKey maxCell)
        {
            minCell = default;
            maxCell = default;
            if (rect.MinX > rect.MaxX || rect.MinZ > rect.MaxZ ||
                !TryGetPointCell(rect.MinX, rect.MinZ, cellWidth, out CellKey first) ||
                !TryGetPointCell(rect.MaxX, rect.MaxZ, cellWidth, out CellKey last))
            {
                return false;
            }

            minCell = first;
            maxCell = last;
            return true;
        }

        /// <summary>
        /// 返回一个静态格在世界 XZ 的闭合几何盒。其他层、非正有限宽或不可表示的盒拒绝。
        /// 最大格边界先提升为 double 再加一，避免最大整数格索引回绕。
        /// </summary>
        public static bool TryGetCellRect(CellKey cell, double cellWidth, out ViewRect rect)
        {
            rect = default;
            if (cell.Layer != IndexLayer.Static || !double.IsFinite(cellWidth) || cellWidth <= 0)
            {
                return false;
            }

            double minX = (double)cell.X * cellWidth;
            double minZ = (double)cell.Z * cellWidth;
            double maxX = ((double)cell.X + 1.0) * cellWidth;
            double maxZ = ((double)cell.Z + 1.0) * cellWidth;
            if (!double.IsFinite(minX) || !double.IsFinite(minZ) ||
                !double.IsFinite(maxX) || !double.IsFinite(maxZ))
            {
                return false;
            }

            rect = new ViewRect(minX, minZ, maxX, maxZ);
            return true;
        }

        /// <summary>
        /// 解析一个闭合粗视域内的静态关注格。非矩形 footprint 只排除明确 Outside 的格；
        /// Inside、Boundary 或无法证明全外的结果均保留，null 表示闭矩形。
        /// 只解析世界 XZ，不判定实体真实形状和 Y，不做可见/预载差集。
        /// destination 是调用方独占的可复用工作集合，不可传入已提交集合；
        /// 每次清空旧工作内容，输入或候选域不可表示时返回 false，分类器异常传播。
        /// 失败或异常时保留空工作集合，不输出部分结果。
        /// </summary>
        public static bool TryResolveRegion(ViewRect rect, IViewFootprint? footprint, double cellWidth,
            HashSet<CellKey> destination)
        {
            if (destination is null) throw new ArgumentNullException(nameof(destination));
            destination.Clear();
            if (!TryGetClosedRange(rect, cellWidth, out CellKey minCell, out CellKey maxCell) ||
                !TryGetCellRect(minCell, cellWidth, out _) || !TryGetCellRect(maxCell, cellWidth, out _))
            {
                return false;
            }

            long xCount = (long)maxCell.X - minCell.X + 1;
            long zCount = (long)maxCell.Z - minCell.Z + 1;
            if (xCount > int.MaxValue / zCount)
            {
                return false;
            }

            try
            {
                // 使用 long 迭代闭格域，int.MaxValue 的最后一格不会发生回绕。
                for (long z = minCell.Z; z <= maxCell.Z; z++)
                {
#if C2_ATOMIC_TEST
                    global::WorldSpatial.V1.Contracts.X07StructureDiagnostics.Count("New.Visit.Cell.StaticCellResolver.115", 1);
#endif
                    for (long x = minCell.X; x <= maxCell.X; x++)
                    {
#if C2_ATOMIC_TEST
                        global::WorldSpatial.V1.Contracts.X07StructureDiagnostics.Count("New.Visit.Cell.StaticCellResolver.117", 1);
#endif
                        CellKey cell = new CellKey(IndexLayer.Static, (int)x, (int)z);
                        if (footprint is not null)
                        {
                            if (!TryGetCellRect(cell, cellWidth, out ViewRect cellRect))
                            {
                                destination.Clear();
                                return false;
                            }
                            if (footprint.ClassifyCell(cellRect) == RegionCellRelation.Outside)
                            {
                                continue;
                            }
                        }

                        destination.Add(cell);
                    }
                }
            }
            catch
            {
                destination.Clear();
                throw;
            }

            return true;
        }

        /// <summary>
        /// 解析同一静态观察者的可见格 V 及预载独占格 U：分别按真实视域分类后，以 V 优先去除重叠格。
        /// 两个目标集合必须是调用方独占、互不相同的工作集合，使用完整 CellKey 值等价；
        /// 不得传入已提交状态。任一视域无效或分类异常时清空两工作集合，不交付部分结果。
        /// </summary>
        public static bool TryResolveView(ViewSpec view, double cellWidth, HashSet<CellKey> visibleCells,
            HashSet<CellKey> preloadOnlyCells)
        {
            if (visibleCells is null) throw new ArgumentNullException(nameof(visibleCells));
            if (preloadOnlyCells is null) throw new ArgumentNullException(nameof(preloadOnlyCells));
            if (ReferenceEquals(visibleCells, preloadOnlyCells))
            {
                throw new ArgumentException("可见与预载工作集合必须独立。", nameof(preloadOnlyCells));
            }

            try
            {
                if (!TryResolveRegion(view.Visible, view.VisibleFootprint, cellWidth, visibleCells) ||
                    !TryResolveRegion(view.Preload, view.PreloadFootprint, cellWidth, preloadOnlyCells))
                {
                    visibleCells.Clear();
                    preloadOnlyCells.Clear();
                    return false;
                }

                foreach (CellKey cell in visibleCells)
                {
#if C2_ATOMIC_TEST
                    global::WorldSpatial.V1.Contracts.X07StructureDiagnostics.Count("New.Visit.Cell.StaticCellResolver.171", 1);
#endif
                    preloadOnlyCells.Remove(cell);
                }
                return true;
            }
            catch
            {
                visibleCells.Clear();
                preloadOnlyCells.Clear();
                throw;
            }
        }
    }
}
