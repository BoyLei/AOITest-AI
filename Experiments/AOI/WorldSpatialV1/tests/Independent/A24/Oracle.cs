using System;
using System.Collections.Generic;
using WorldSpatial.V1.Contracts;
using WorldSpatial.V1.Membership.LayerRouter;
using WorldSpatial.V1.Ports;

namespace Independent.A24;

/// <summary>独立真值推导：由实体位置/简单盒尺寸、格宽、覆盖映射与观察者视域矩形自行推期望，不调用产品几何或映射函数。</summary>
internal static class TruthOracle
{
    public static int FloorCell(double value, double cellWidth)
    {
        return (int)Math.Floor(value / cellWidth);
    }

    public static int FloorDiv(int value, int divisor)
    {
        int quotient = value / divisor;
        int remainder = value % divisor;
        return remainder != 0 && ((remainder < 0) != (divisor < 0)) ? quotient - 1 : quotient;
    }

    /// <summary>轴对齐盒在当前层 A08 应覆盖的闭区间全部格；含恰在格线端点的新格。</summary>
    public static CellKey[] BoxCells(Position position, double sizeX, double sizeZ, double cellWidth, IndexLayer layer)
    {
        int minX = FloorCell(position.X - sizeX * 0.5, cellWidth);
        int maxX = FloorCell(position.X + sizeX * 0.5, cellWidth);
        int minZ = FloorCell(position.Z - sizeZ * 0.5, cellWidth);
        int maxZ = FloorCell(position.Z + sizeZ * 0.5, cellWidth);
        List<CellKey> cells = new();
        for (int x = minX; x <= maxX; x++)
        {
            for (int z = minZ; z <= maxZ; z++)
            {
                cells.Add(new CellKey(layer, x, z));
            }
        }
        cells.Sort(CompareCells);
        return cells.ToArray();
    }

    public static CellKey[] CoarseCells(IEnumerable<BakedCell> coverage, int ratio)
    {
        HashSet<CellKey> unique = new();
        foreach (BakedCell cell in coverage)
        {
            unique.Add(new CellKey(IndexLayer.Coarse, FloorDiv(cell.X, ratio), FloorDiv(cell.Z, ratio)));
        }
        CellKey[] result = new CellKey[unique.Count];
        unique.CopyTo(result);
        Array.Sort(result, CompareCells);
        return result;
    }

    public static CellKey[] PrecisionCells(DynamicRoute route, IEnumerable<BakedCell> coverage, int ratio)
    {
        if (route == DynamicRoute.Fine)
        {
            HashSet<CellKey> fine = new();
            foreach (BakedCell cell in coverage)
            {
                fine.Add(new CellKey(IndexLayer.Fine, cell.X, cell.Z));
            }
            CellKey[] fineCells = new CellKey[fine.Count];
            fine.CopyTo(fineCells);
            Array.Sort(fineCells, CompareCells);
            return fineCells;
        }
        CellKey[] coarse = CoarseCells(coverage, ratio);
        IndexLayer layer = route == DynamicRoute.Large ? IndexLayer.Large : IndexLayer.Coarse;
        for (int i = 0; i < coarse.Length; i++)
        {
            coarse[i] = new CellKey(layer, coarse[i].X, coarse[i].Z);
        }
        return coarse;
    }

    public static CellKey[] RectCells(IndexLayer layer, double minX, double minZ, double maxX, double maxZ, double cellWidth)
    {
        int startX = FloorCell(minX, cellWidth);
        int endX = FloorCell(maxX, cellWidth);
        int startZ = FloorCell(minZ, cellWidth);
        int endZ = FloorCell(maxZ, cellWidth);
        List<CellKey> cells = new();
        for (int x = startX; x <= endX; x++)
        {
            for (int z = startZ; z <= endZ; z++)
            {
                cells.Add(new CellKey(layer, x, z));
            }
        }
        cells.Sort(CompareCells);
        return cells.ToArray();
    }

    public static CellKey[] ExplicitObserverCells(IndexLayer layer, params BakedCell[] coverage)
    {
        HashSet<CellKey> unique = new();
        foreach (BakedCell cell in coverage)
        {
            unique.Add(new CellKey(layer, cell.X, cell.Z));
        }
        CellKey[] result = new CellKey[unique.Count];
        unique.CopyTo(result);
        Array.Sort(result, CompareCells);
        return result;
    }

    public static CellKey[] ExplicitPrecisionCells(DynamicRoute route, params BakedCell[] coverage)
    {
        IndexLayer layer = route == DynamicRoute.Fine ? IndexLayer.Fine : route == DynamicRoute.Large ? IndexLayer.Large : IndexLayer.Coarse;
        return ExplicitObserverCells(layer, coverage);
    }

    public static bool SameCells(CellKey[] left, CellKey[] right)
    {
        if (left.Length != right.Length)
        {
            return false;
        }
        CellKey[] a = (CellKey[])left.Clone();
        CellKey[] b = (CellKey[])right.Clone();
        Array.Sort(a, CompareCells);
        Array.Sort(b, CompareCells);
        for (int i = 0; i < a.Length; i++)
        {
            if (a[i] != b[i])
            {
                return false;
            }
        }
        return true;
    }

    public static bool SameSet(HashSet<CellKey> left, CellKey[] right)
    {
        return left.Count == right.Length && left.SetEquals(right);
    }

    /// <summary>由正 X 向边界与计划余期/预测上限/区域严格期限独立推导首次到期绝对 tick。</summary>
    public static long ExpectedDueX(
        Position position,
        double halfX,
        double velocityX,
        double cellWidth,
        long ticksPerSecond,
        long nowTick,
        long validUntilTick,
        long predictionLimitTicks,
        long regionStrictestTicks)
    {
        double front = position.X + halfX;
        double boundary = (Math.Floor(front / cellWidth) + 1.0) * cellWidth;
        double distance = boundary - front;
        long edgeTicks = (long)Math.Floor(distance / velocityX * ticksPerSecond);
        long horizon = Math.Min(edgeTicks, predictionLimitTicks);
        horizon = Math.Min(horizon, validUntilTick - nowTick);
        horizon = Math.Min(horizon, regionStrictestTicks);
        if (horizon < 0)
        {
            horizon = 0;
        }
        return nowTick + horizon;
    }

    private static int CompareCells(CellKey left, CellKey right)
    {
        int layer = left.Layer.CompareTo(right.Layer);
        if (layer != 0)
        {
            return layer;
        }
        int x = left.X.CompareTo(right.X);
        return x != 0 ? x : left.Z.CompareTo(right.Z);
    }
}
