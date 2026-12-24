using System;
using WorldSpatial.V1.Contracts;
using WorldSpatial.V1.Ports;

namespace WorldSpatial.V1.StaticObservers
{
    /// <summary>
    /// 解析零原点的世界 XZ 静态网格，仅负责点、闭格域和单格世界包围盒之间的坐标换算。
    /// 不读取实体、观察者或成员，不执行视域分类。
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
    }
}
