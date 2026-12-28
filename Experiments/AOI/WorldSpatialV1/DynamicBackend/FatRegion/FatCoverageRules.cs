using System;
using System.Collections.Generic;
using WorldSpatial.V1.Geometry;
using WorldSpatial.V1.Ports;

namespace WorldSpatial.V1.DynamicBackend.FatRegion;

/// <summary>
/// FatRegion 的纯格覆盖证明单元：把闭世界盒映射到指定动态层的完整格矩形，
/// 逐格核对显式登记集合。只有候选盒覆盖的每一格都在集合中才返回真，不能用外接矩形代替有洞 G。
/// </summary>
public static class FatCoverageRules
{
    /// <summary>按闭区间规则返回盒在该层覆盖的全部唯一格键，按 X、Z 升序排列；非法盒、层或格宽抛异常。</summary>
    public static CellKey[] CellsForBox(WorldBounds bounds, IndexLayer layer, double cellWidth)
    {
        int count = GetValidatedCellRange(bounds, layer, cellWidth, out int minX, out int maxX, out int minZ, out int maxZ);
        CellKey[] cells = new CellKey[count];
        int index = 0;
        for (long x = minX; x <= maxX; x++)
        {
            for (long z = minZ; z <= maxZ; z++)
            {
                cells[index] = new CellKey(layer, (int)x, (int)z);
                index++;
            }
        }
        return cells;
    }

    /// <summary>仅验证闭区间格范围和可表示的格数；不构造格键集合，不保证资源分配成功。</summary>
    public static void ValidateCellsForBox(WorldBounds bounds, IndexLayer layer, double cellWidth)
    {
        // 正的正规浮点格宽乘 2^14，结果有限时精确。界内每轴至多 32,769 个闭格，乘积小于 int.MaxValue。
        double limit = cellWidth * (1 << 14);
        if (cellWidth > 0 && double.IsNormal(cellWidth) && double.IsFinite(limit)
            && bounds.MinX >= -limit && bounds.MaxX <= limit
            && bounds.MinZ >= -limit && bounds.MaxZ <= limit)
        {
            ValidateArguments(bounds, layer, cellWidth);
            return;
        }
        GetValidatedCellRange(bounds, layer, cellWidth, out _, out _, out _, out _);
    }

    private static int GetValidatedCellRange(WorldBounds bounds, IndexLayer layer, double cellWidth,
        out int minX, out int maxX, out int minZ, out int maxZ)
    {
        GetCellRange(bounds, layer, cellWidth, out minX, out maxX, out minZ, out maxZ);
        long widthCount = (long)maxX - minX + 1;
        long depthCount = (long)maxZ - minZ + 1;
        // 先验证乘积上界，避免两个完整 int 索引范围的格数相乘溢出 long。
        if (widthCount <= 0 || depthCount <= 0 || widthCount > int.MaxValue / depthCount)
        {
            throw new ArgumentOutOfRangeException(nameof(bounds), "Cell span is too large.");
        }
        return (int)(widthCount * depthCount);
    }

    /// <summary>
    /// 证明显式登记集合是否逐格覆盖候选盒的全部闭区间格；空集合、缺洞或非法入参均保守返回 false。
    /// </summary>
    public static bool IsBoxCovered(ReadOnlySpan<CellKey> registeredCells, WorldBounds bounds, IndexLayer layer, double cellWidth)
    {
        if (!bounds.IsValid || !FatRegionSettings.IsDynamicLayer(layer) || !double.IsFinite(cellWidth) || cellWidth <= 0)
        {
            return false;
        }
        var covered = new HashSet<CellKey>();
        for (int i = 0; i < registeredCells.Length; i++)
        {
            CellKey cell = registeredCells[i];
            if (cell.Layer == layer)
            {
                covered.Add(cell);
            }
        }
        return AreCellsCovered(covered, bounds, layer, cellWidth);
    }

    /// <summary>内部校验：显式集合必须逐格覆盖盒的全部闭区间格，不查外接矩形。</summary>
    internal static bool AreCellsCovered(HashSet<CellKey> covered, WorldBounds bounds, IndexLayer layer, double cellWidth)
    {
        if (!bounds.IsValid || covered.Count == 0)
        {
            return false;
        }
        GetCellRange(bounds, layer, cellWidth, out int minX, out int maxX, out int minZ, out int maxZ);
        return IsCellRangeCovered(covered, layer, minX, maxX, minZ, maxZ);
    }

    /// <summary>内部校验：闭区间格索引矩形中的每一格都必须在集合中。</summary>
    internal static bool IsCellRangeCovered(HashSet<CellKey> covered, IndexLayer layer, int minX, int maxX, int minZ, int maxZ)
    {
        for (long x = minX; x <= maxX; x++)
        {
            for (long z = minZ; z <= maxZ; z++)
            {
                if (!covered.Contains(new CellKey(layer, (int)x, (int)z)))
                {
                    return false;
                }
            }
        }
        return true;
    }

    /// <summary>内部把有效盒映射到包含闭边界的四至格索引；供覆盖、截断和预约共用。</summary>
    internal static void GetCellRange(WorldBounds bounds, IndexLayer layer, double cellWidth, out int minX, out int maxX, out int minZ, out int maxZ)
    {
        ValidateArguments(bounds, layer, cellWidth);
        (minX, maxX) = WorldConventions.ClosedAxisCells(bounds.MinX, bounds.MaxX, cellWidth);
        (minZ, maxZ) = WorldConventions.ClosedAxisCells(bounds.MinZ, bounds.MaxZ, cellWidth);
    }

    private static void ValidateArguments(WorldBounds bounds, IndexLayer layer, double cellWidth)
    {
        if (!bounds.IsValid)
        {
            throw new ArgumentOutOfRangeException(nameof(bounds));
        }
        if (!FatRegionSettings.IsDynamicLayer(layer))
        {
            throw new ArgumentOutOfRangeException(nameof(layer));
        }
        if (!double.IsFinite(cellWidth) || cellWidth <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(cellWidth));
        }
    }
}
