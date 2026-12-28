using System;
using System.Collections.Generic;
using System.Globalization;
using WorldSpatial.V1.Contracts;

namespace WorldSpatial.V1.Independent.A21Motion;

/// <summary>独立断言失败异常，携带可核对的指定断言编号。</summary>
internal sealed class MotionAssertionException : Exception
{
    /// <summary>以断言编号和说明创建失败异常。</summary>
    public MotionAssertionException(string assertionId, string message)
        : base(assertionId + ": " + message)
    {
        AssertionId = assertionId;
    }

    /// <summary>失败命中的断言编号。</summary>
    public string AssertionId { get; }
}

/// <summary>独立断言计数与抛出；失败时抛出带指定编号的异常，不吞错。</summary>
internal static class Suite
{
    /// <summary>执行的断言总数。</summary>
    public static int Assertions { get; private set; }

    /// <summary>执行的正向用例数。</summary>
    public static int Cases { get; private set; }

    /// <summary>执行失败的用例数。</summary>
    public static int Failures { get; private set; }

    /// <summary>累计校验的真实帧数。</summary>
    public static int Frames { get; private set; }

    /// <summary>首个失败摘要；全部通过时为空。</summary>
    public static string FirstError { get; private set; } = "";

    /// <summary>计数一帧真实黑盒输出。</summary>
    public static void AddFrame()
    {
        Frames++;
    }

    /// <summary>带编号的真值断言。</summary>
    public static void True(bool condition, string assertionId, string message)
    {
        Assertions++;
        if (!condition)
        {
            throw new MotionAssertionException(assertionId, message);
        }
    }

    /// <summary>带编号的相等断言。</summary>
    public static void Equal<T>(T expected, T actual, string assertionId, string label)
    {
        Assertions++;
        if (!EqualityComparer<T>.Default.Equals(expected, actual))
        {
            throw new MotionAssertionException(assertionId, label + " expected=" + expected + " actual=" + actual);
        }
    }

    /// <summary>带编号的浮点近似断言。</summary>
    public static void Near(double expected, double actual, string assertionId, string label)
    {
        Assertions++;
        if (!(Math.Abs(expected - actual) <= 1e-9))
        {
            throw new MotionAssertionException(
                assertionId,
                label + " expected=" + expected.ToString("R", CultureInfo.InvariantCulture) +
                " actual=" + actual.ToString("R", CultureInfo.InvariantCulture));
        }
    }

    /// <summary>带编号的异常断言。</summary>
    public static void Throws<TException>(Action action, string assertionId, string label)
        where TException : Exception
    {
        Assertions++;
        try
        {
            action();
        }
        catch (TException)
        {
            return;
        }
        catch (Exception exception)
        {
            throw new MotionAssertionException(
                assertionId,
                label + " expected " + typeof(TException).Name + " got " + exception.GetType().Name);
        }

        throw new MotionAssertionException(assertionId, label + " expected " + typeof(TException).Name + " but none thrown");
    }

    /// <summary>运行一个正向用例；异常记录为首错并继续暴露退出非零。</summary>
    public static void RunCase(string name, Action body)
    {
        Cases++;
        try
        {
            body();
            Console.WriteLine("PASS " + name);
        }
        catch (Exception exception)
        {
            Failures++;
            string detail = exception is MotionAssertionException assertion
                ? assertion.AssertionId + " " + exception.Message
                : exception.GetType().Name + ": " + exception.Message;
            if (FirstError.Length == 0)
            {
                FirstError = name + " :: " + detail;
            }

            Console.WriteLine("FAIL " + name + " " + detail);
        }
    }
}

/// <summary>独立粗格坐标（回放夹具与真值使用，不作为产品桶键）。</summary>
internal readonly record struct GridCell
{
    /// <summary>用整数格坐标创建粗格。</summary>
    public GridCell(int cellX, int cellZ)
    {
        X = cellX;
        Z = cellZ;
    }

    /// <summary>X 格坐标。</summary>
    public int X { get; init; }

    /// <summary>Z 格坐标。</summary>
    public int Z { get; init; }
}

/// <summary>独立闭环几何真值：由合同闭区间格映射从真实坐标与形状推导占用、区带与最早触边。</summary>
internal static class TruthGeometry
{
    /// <summary>固定 campaign 的安全余量（米），用于 A=B 加余量后的登记盒 G。</summary>
    public const double SafetyMargin = 0.25;

    /// <summary>固定 campaign 的格宽（米）。</summary>
    public const double CellWidth = 8.0;

    /// <summary>向下整数除法，负坐标按严格 floor 语义。</summary>
    public static int FloorDiv(int value, int divisor)
    {
        int quotient = value / divisor;
        int remainder = value % divisor;
        return remainder < 0 ? quotient - 1 : quotient;
    }

    /// <summary>按闭区间 [min,max] 返回覆盖的整数格。</summary>
    public static HashSet<GridCell> ClosedRange(double minX, double maxX, double minZ, double maxZ, double cellWidth)
    {
        int startX = (int)Math.Floor(minX / cellWidth);
        int endX = (int)Math.Floor(maxX / cellWidth);
        int startZ = (int)Math.Floor(minZ / cellWidth);
        int endZ = (int)Math.Floor(maxZ / cellWidth);
        HashSet<GridCell> cells = new HashSet<GridCell>();
        for (int x = startX; x <= endX; x++)
        {
            for (int z = startZ; z <= endZ; z++)
            {
                cells.Add(new GridCell(x, z));
            }
        }

        return cells;
    }

    /// <summary>盒的最大点：按 Y 轴四元数旋转局部中心与半长后的世界 XZ 范围。</summary>
    public static void BoxBounds(
        Position position,
        ShapeConfig shape,
        Rotation orientation,
        double margin,
        out double minX,
        out double maxX,
        out double minZ,
        out double maxZ)
    {
        double halfX;
        double halfZ;
        if (shape.Kind == ShapeKind.Box)
        {
            halfX = shape.Size.X * 0.5;
            halfZ = shape.Size.Z * 0.5;
        }
        else
        {
            halfX = shape.Radius;
            halfZ = shape.Radius;
        }

        double sinY = 2.0 * orientation.W * orientation.Y;
        double cosY = orientation.W * orientation.W - orientation.Y * orientation.Y;
        double absSin = Math.Abs(sinY);
        double absCos = Math.Abs(cosY);
        double centerX = position.X + cosY * shape.LocalCenter.X + sinY * shape.LocalCenter.Z;
        double centerZ = position.Z - sinY * shape.LocalCenter.X + cosY * shape.LocalCenter.Z;
        double extentX = absCos * halfX + absSin * halfZ + margin;
        double extentZ = absSin * halfX + absCos * halfZ + margin;
        minX = centerX - extentX;
        maxX = centerX + extentX;
        minZ = centerZ - extentZ;
        maxZ = centerZ + extentZ;
    }

    /// <summary>实际形状 B 的闭合格集合，不加安全余量。</summary>
    public static HashSet<GridCell> TightCells(Position position, ShapeConfig shape, Rotation orientation, double cellWidth)
    {
        BoxBounds(position, shape, orientation, 0.0, out double minX, out double maxX, out double minZ, out double maxZ);
        return ClosedRange(minX, maxX, minZ, maxZ, cellWidth);
    }

    /// <summary>正式登记几何 A（B 加安全余量）覆盖的完整格集合 G。</summary>
    public static HashSet<GridCell> FatCells(Position position, ShapeConfig shape, Rotation orientation, double cellWidth)
    {
        BoxBounds(position, shape, orientation, SafetyMargin, out double minX, out double maxX, out double minZ, out double maxZ);
        return ClosedRange(minX, maxX, minZ, maxZ, cellWidth);
    }

    /// <summary>把闭区间视图矩形映射为覆盖的粗格索引集合。</summary>
    public static HashSet<GridCell> CellsOfRect(ViewRect rect, double cellWidth)
    {
        return ClosedRange(rect.MinX, rect.MaxX, rect.MinZ, rect.MaxZ, cellWidth);
    }

    /// <summary>按覆盖集合与可见/预载格集合计算粗区带。</summary>
    public static Zone ClassifyZone(IEnumerable<GridCell> coverage, HashSet<GridCell> visible, HashSet<GridCell> preload)
    {
        bool inPreload = false;
        foreach (GridCell cell in coverage)
        {
            if (visible.Contains(cell))
            {
                return Zone.Visible;
            }

            if (preload.Contains(cell))
            {
                inPreload = true;
            }
        }

        return inPreload ? Zone.Preload : Zone.Hidden;
    }

    /// <summary>按覆盖格数与 A07 阈值独立推导 Fine/Coarse/Large 路由。</summary>
    public static string RouteOf(HashSet<GridCell> coverage, int fineLimit, int coarseLimit, int coarseRatio)
    {
        if (coverage.Count <= fineLimit)
        {
            return "Fine";
        }

        HashSet<GridCell> coarse = new HashSet<GridCell>();
        foreach (GridCell cell in coverage)
        {
            coarse.Add(new GridCell(FloorDiv(cell.X, coarseRatio), FloorDiv(cell.Z, coarseRatio)));
        }

        return coarse.Count <= coarseLimit ? "Coarse" : "Large";
    }

    /// <summary>覆盖集合的格字符串清单（Coarse:x:z），按序数排序。</summary>
    public static string[] CellStrings(IEnumerable<GridCell> cells)
    {
        List<string> list = new List<string>();
        foreach (GridCell cell in cells)
        {
            list.Add("Coarse:" + cell.X.ToString(CultureInfo.InvariantCulture) + ":" + cell.Z.ToString(CultureInfo.InvariantCulture));
        }

        list.Sort(StringComparer.Ordinal);
        return list.ToArray();
    }

    /// <summary>集合严格相等（忽略重复）。</summary>
    public static bool SetEquals<T>(IEnumerable<T> left, IEnumerable<T> right)
    {
        HashSet<T> first = new HashSet<T>(left);
        HashSet<T> second = new HashSet<T>(right);
        return first.SetEquals(second);
    }

    /// <summary>把覆盖集合规整为包围矩形边界；仅对矩形连通覆盖使用，调用方先断言矩形。</summary>
    public static void CoverageBounds(
        HashSet<GridCell> cells,
        double cellWidth,
        out double minX,
        out double maxX,
        out double minZ,
        out double maxZ)
    {
        int cellMinX = int.MaxValue;
        int cellMaxX = int.MinValue;
        int cellMinZ = int.MaxValue;
        int cellMaxZ = int.MinValue;
        foreach (GridCell cell in cells)
        {
            cellMinX = Math.Min(cellMinX, cell.X);
            cellMaxX = Math.Max(cellMaxX, cell.X);
            cellMinZ = Math.Min(cellMinZ, cell.Z);
            cellMaxZ = Math.Max(cellMaxZ, cell.Z);
        }

        minX = cellMinX * cellWidth;
        maxX = (cellMaxX + 1) * cellWidth;
        minZ = cellMinZ * cellWidth;
        maxZ = (cellMaxZ + 1) * cellWidth;
        int expected = (cellMaxX - cellMinX + 1) * (cellMaxZ - cellMinZ + 1);
        if (cells.Count != expected)
        {
            throw new MotionAssertionException(
                "MOTION.TRUTH.COVERAGE.RECT",
                "coverage set is not a full rectangle; hole proofs are not publicly constructible");
        }
    }

    /// <summary>判断覆盖集合是否完整包含实际形状 B 的闭合格（A08 覆盖复核真值）。</summary>
    public static bool CoversTight(HashSet<GridCell> coverage, Position position, ShapeConfig shape, Rotation orientation)
    {
        foreach (GridCell cell in TightCells(position, shape, orientation, CellWidth))
        {
            if (!coverage.Contains(cell))
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>由真实前缘到已登记覆盖边界独立计算最早触边 tick；无运动轴返回 long.MaxValue。</summary>
    public static long EdgeTicks(
        Position position,
        ShapeConfig shape,
        Rotation orientation,
        HashSet<GridCell> coverage,
        Position velocity,
        long ticksPerSecond)
    {
        if (velocity.X == 0 && velocity.Z == 0)
        {
            return long.MaxValue;
        }

        CoverageBounds(coverage, CellWidth, out double minX, out double maxX, out double minZ, out double maxZ);
        BoxBounds(position, shape, orientation, 0.0, out double tightMinX, out double tightMaxX, out double tightMinZ, out double tightMaxZ);
        double bestSeconds = double.PositiveInfinity;
        if (velocity.X > 0)
        {
            bestSeconds = Math.Min(bestSeconds, Math.Max(0.0, maxX - tightMaxX) / velocity.X);
        }
        else if (velocity.X < 0)
        {
            bestSeconds = Math.Min(bestSeconds, Math.Max(0.0, tightMinX - minX) / -velocity.X);
        }

        if (velocity.Z > 0)
        {
            bestSeconds = Math.Min(bestSeconds, Math.Max(0.0, maxZ - tightMaxZ) / velocity.Z);
        }
        else if (velocity.Z < 0)
        {
            bestSeconds = Math.Min(bestSeconds, Math.Max(0.0, tightMinZ - minZ) / -velocity.Z);
        }

        if (double.IsPositiveInfinity(bestSeconds))
        {
            return long.MaxValue;
        }

        double raw = Math.Floor(bestSeconds * ticksPerSecond + 1e-7);
        if (raw <= 0)
        {
            return 0;
        }

        return raw >= long.MaxValue ? long.MaxValue : (long)raw;
    }
}
