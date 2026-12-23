using System;
using System.Collections.Generic;
using System.Globalization;
using WorldSpatial.V1.Contracts;

namespace A21GeometryIndependent;

/// <summary>独立网格坐标（粗格层 8m）；仅承载本套件的期望计算，不引用产品路由或覆盖类型。</summary>
internal readonly struct GridCell : IEquatable<GridCell>, IComparable<GridCell>
{
    public GridCell(int x, int z)
    {
        X = x;
        Z = z;
    }

    public int X { get; }

    public int Z { get; }

    public bool Equals(GridCell other)
    {
        return X == other.X && Z == other.Z;
    }

    public override bool Equals(object obj)
    {
        return obj is GridCell other && Equals(other);
    }

    public override int GetHashCode()
    {
        return (X * 397) ^ Z;
    }

    public int CompareTo(GridCell other)
    {
        int x = X.CompareTo(other.X);
        return x != 0 ? x : Z.CompareTo(other.Z);
    }

    public override string ToString()
    {
        return X.ToString(CultureInfo.InvariantCulture) + "," + Z.ToString(CultureInfo.InvariantCulture);
    }
}

/// <summary>独立计算的轴对齐世界包围盒。</summary>
internal readonly struct ExpectedBox
{
    public ExpectedBox(double minX, double minY, double minZ, double maxX, double maxY, double maxZ)
    {
        MinX = minX;
        MinY = minY;
        MinZ = minZ;
        MaxX = maxX;
        MaxY = maxY;
        MaxZ = maxZ;
    }

    public double MinX { get; }

    public double MinY { get; }

    public double MinZ { get; }

    public double MaxX { get; }

    public double MaxY { get; }

    public double MaxZ { get; }

    public bool Intersects(ProbeDef probe)
    {
        if (probe.Unbounded)
        {
            return MaxX >= probe.MinX && MinX <= probe.MaxX && MaxZ >= probe.MinZ && MinZ <= probe.MaxZ;
        }
        return MaxX >= probe.MinX && MinX <= probe.MaxX && MaxY >= probe.MinY && MinY <= probe.MaxY && MaxZ >= probe.MinZ && MinZ <= probe.MaxZ;
    }

    public ExpectedBox Expand(double margin)
    {
        return new ExpectedBox(MinX - margin, MinY - margin, MinZ - margin, MaxX + margin, MaxY + margin, MaxZ + margin);
    }
}

/// <summary>固定静态夹具的单行：业务局部 ID、真实烘焙格与原始网格计数。</summary>
internal sealed class FixtureRow
{
    public FixtureRow(long localId, GridCell[] cells, int verts, int tris)
    {
        LocalId = localId;
        Cells = cells;
        Verts = verts;
        Tris = tris;
    }

    public long LocalId { get; }

    public GridCell[] Cells { get; }

    public int Verts { get; }

    public int Tris { get; }
}

/// <summary>固定静态场景包（场景 ID、标识与行集合）。</summary>
internal sealed class FixturePackage
{
    public FixturePackage(string id, long sceneId, params FixtureRow[] rows)
    {
        Id = id;
        SceneId = sceneId;
        Rows = rows;
    }

    public string Id { get; }

    public long SceneId { get; }

    public FixtureRow[] Rows { get; }
}

/// <summary>独立几何与夹具真值规则：闭区间格映射、安全余量、A07 路由公式、静态查询与精判分类。</summary>
internal static class FigureRules
{
    public const double CellWidth = 8.0;
    public const double SafetyMargin = 0.25;
    public const int FineLimit = 1;
    public const int CoarseLimit = 1;
    public const int CoarseRatio = 2;
    public static readonly FixturePackage Core = new FixturePackage(
        "scene-core",
        1,
        new FixtureRow(1, RectCells(0, 2, 0, 2), 8, 36),
        new FixtureRow(2, new[] { new GridCell(1, 1), new GridCell(0, 1), new GridCell(2, 1), new GridCell(1, 0), new GridCell(1, 2) }, 0, 0),
        new FixtureRow(3, new[] { new GridCell(3, 0), new GridCell(4, 0), new GridCell(3, 1) }, 16, 72),
        new FixtureRow(4, new[] { new GridCell(-2, -1), new GridCell(-1, -1) }, 8, 36));
    public static readonly FixturePackage Dup = new FixturePackage(
        "scene-dup",
        2,
        new FixtureRow(1, new[] { new GridCell(5, 1) }, 8, 36),
        new FixtureRow(10, new[] { new GridCell(7, 5) }, 8, 36));
    public static readonly FixturePackage Extra = new FixturePackage(
        "scene-extra",
        3,
        new FixtureRow(1, new[] { new GridCell(1, 5) }, 8, 36));

    public static FixturePackage ResolvePackage(string id)
    {
        if (id == "scene-core")
        {
            return Core;
        }
        if (id == "scene-dup")
        {
            return Dup;
        }
        if (id == "scene-extra")
        {
            return Extra;
        }
        throw new InvalidOperationException("unknown fixture " + id);
    }

    public static GridCell[] Cells(params GridCell[] cells)
    {
        return cells;
    }

    public static GridCell[] RectCells(int minX, int maxX, int minZ, int maxZ)
    {
        List<GridCell> list = new List<GridCell>();
        for (int x = minX; x <= maxX; x++)
        {
            for (int z = minZ; z <= maxZ; z++)
            {
                list.Add(new GridCell(x, z));
            }
        }
        return list.ToArray();
    }

    public static ExpectedBox TightBounds(ShapeConfig shape, Position position, Rotation orientation)
    {
        if (shape.Kind == ShapeKind.Sphere)
        {
            Position center = Add(position, Rotate(orientation, shape.LocalCenter));
            return new ExpectedBox(center.X - shape.Radius, center.Y - shape.Radius, center.Z - shape.Radius,
                center.X + shape.Radius, center.Y + shape.Radius, center.Z + shape.Radius);
        }
        if (shape.Kind == ShapeKind.Capsule)
        {
            double halfSegment = shape.Height * 0.5 - shape.Radius;
            Position offset = Rotate(orientation, new Position(0, halfSegment, 0));
            Position center = Add(position, Rotate(orientation, shape.LocalCenter));
            Position first = Add(center, offset);
            Position second = new Position(center.X - offset.X, center.Y - offset.Y, center.Z - offset.Z);
            double minX = Math.Min(first.X, second.X) - shape.Radius;
            double minY = Math.Min(first.Y, second.Y) - shape.Radius;
            double minZ = Math.Min(first.Z, second.Z) - shape.Radius;
            double maxX = Math.Max(first.X, second.X) + shape.Radius;
            double maxY = Math.Max(first.Y, second.Y) + shape.Radius;
            double maxZ = Math.Max(first.Z, second.Z) + shape.Radius;
            return new ExpectedBox(minX, minY, minZ, maxX, maxY, maxZ);
        }
        double minBoxX = double.PositiveInfinity;
        double minBoxY = double.PositiveInfinity;
        double minBoxZ = double.PositiveInfinity;
        double maxBoxX = double.NegativeInfinity;
        double maxBoxY = double.NegativeInfinity;
        double maxBoxZ = double.NegativeInfinity;
        double halfX = shape.Size.X * 0.5;
        double halfY = shape.Size.Y * 0.5;
        double halfZ = shape.Size.Z * 0.5;
        for (int sx = -1; sx <= 1; sx += 2)
        {
            for (int sy = -1; sy <= 1; sy += 2)
            {
                for (int sz = -1; sz <= 1; sz += 2)
                {
                    Position local = new Position(shape.LocalCenter.X + sx * halfX, shape.LocalCenter.Y + sy * halfY, shape.LocalCenter.Z + sz * halfZ);
                    Position world = Add(position, Rotate(orientation, local));
                    minBoxX = Math.Min(minBoxX, world.X);
                    minBoxY = Math.Min(minBoxY, world.Y);
                    minBoxZ = Math.Min(minBoxZ, world.Z);
                    maxBoxX = Math.Max(maxBoxX, world.X);
                    maxBoxY = Math.Max(maxBoxY, world.Y);
                    maxBoxZ = Math.Max(maxBoxZ, world.Z);
                }
            }
        }
        return new ExpectedBox(minBoxX, minBoxY, minBoxZ, maxBoxX, maxBoxY, maxBoxZ);
    }

    public static ExpectedBox FatBounds(ShapeConfig shape, Position position, Rotation orientation, double margin)
    {
        return TightBounds(shape, position, orientation).Expand(margin);
    }

    /// <summary>按契约闭区间映射：fat 盒 [min,max] 的格为 floor(min/w)..floor(max/w) 双端包含。</summary>
    public static GridCell[] CellsForBounds(ExpectedBox bounds, double width)
    {
        int minX = (int)Math.Floor(bounds.MinX / width);
        int maxX = (int)Math.Floor(bounds.MaxX / width);
        int minZ = (int)Math.Floor(bounds.MinZ / width);
        int maxZ = (int)Math.Floor(bounds.MaxZ / width);
        List<GridCell> list = new List<GridCell>();
        for (int x = minX; x <= maxX; x++)
        {
            for (int z = minZ; z <= maxZ; z++)
            {
                list.Add(new GridCell(x, z));
            }
        }
        list.Sort();
        return list.ToArray();
    }

    public static GridCell[] FatCells(ShapeConfig shape, Position position, Rotation orientation, double margin, double width)
    {
        return CellsForBounds(FatBounds(shape, position, orientation, margin), width);
    }

    public static int FloorDiv(int value, int divisor)
    {
        int quotient = value / divisor;
        int remainder = value % divisor;
        if (remainder != 0 && ((remainder < 0) != (divisor < 0)))
        {
            quotient--;
        }
        return quotient;
    }

    public static string RouteForCoverage(IEnumerable<GridCell> coverage, int fineLimit, int coarseLimit, int ratio)
    {
        HashSet<GridCell> fine = new HashSet<GridCell>();
        HashSet<GridCell> coarse = new HashSet<GridCell>();
        foreach (GridCell cell in coverage)
        {
            fine.Add(cell);
            coarse.Add(new GridCell(FloorDiv(cell.X, ratio), FloorDiv(cell.Z, ratio)));
        }
        if (fine.Count <= fineLimit)
        {
            return "Fine";
        }
        if (coarse.Count <= coarseLimit)
        {
            return "Coarse";
        }
        return "Large";
    }

    public static SortedSet<string> RouteKeys(IEnumerable<GridCell> coverage, string route, int ratio)
    {
        SortedSet<string> keys = new SortedSet<string>(StringComparer.Ordinal);
        foreach (GridCell cell in coverage)
        {
            if (route == "Fine")
            {
                keys.Add("F:" + cell.X + ":" + cell.Z);
            }
            else if (route == "Coarse")
            {
                keys.Add("C:" + FloorDiv(cell.X, ratio) + ":" + FloorDiv(cell.Z, ratio));
            }
            else
            {
                keys.Add("L:0:0");
            }
        }
        return keys;
    }

    public static GridCell[] DistinctSorted(IEnumerable<GridCell> cells)
    {
        SortedSet<GridCell> set = new SortedSet<GridCell>();
        foreach (GridCell cell in cells)
        {
            set.Add(cell);
        }
        GridCell[] result = new GridCell[set.Count];
        set.CopyTo(result);
        return result;
    }

    public static string CellKeyText(GridCell cell)
    {
        return "Coarse:" + cell.X.ToString(CultureInfo.InvariantCulture) + ":" + cell.Z.ToString(CultureInfo.InvariantCulture);
    }

    public static GridCell ParseCellKeyText(string text)
    {
        string[] parts = text.Split(':');
        if (parts.Length != 3 || parts[0] != "Coarse")
        {
            throw new InvalidOperationException("unexpected cell key " + text);
        }
        return new GridCell(int.Parse(parts[1], CultureInfo.InvariantCulture), int.Parse(parts[2], CultureInfo.InvariantCulture));
    }

    public static string ZoneFor(GridCell[] publishedCells, GridCell? visible, GridCell? preloadOnly)
    {
        bool preload = false;
        for (int i = 0; i < publishedCells.Length; i++)
        {
            if (visible.HasValue && publishedCells[i].Equals(visible.Value))
            {
                return "Visible";
            }
            if (preloadOnly.HasValue && publishedCells[i].Equals(preloadOnly.Value))
            {
                preload = true;
            }
        }
        return preload ? "Preload" : "Hidden";
    }

    private static Position Add(Position left, Position right)
    {
        return new Position(left.X + right.X, left.Y + right.Y, left.Z + right.Z);
    }

    private static Position Rotate(Rotation rotation, Position vector)
    {
        double norm = Math.Sqrt(rotation.X * rotation.X + rotation.Y * rotation.Y + rotation.Z * rotation.Z + rotation.W * rotation.W);
        if (norm <= 0)
        {
            throw new InvalidOperationException("invalid rotation");
        }
        double x = rotation.X / norm;
        double y = rotation.Y / norm;
        double z = rotation.Z / norm;
        double w = rotation.W / norm;
        double xx = x * x;
        double yy = y * y;
        double zz = z * z;
        double xy = x * y;
        double xz = x * z;
        double yz = y * z;
        double wx = w * x;
        double wy = w * y;
        double wz = w * z;
        return new Position(
            (1 - 2 * (yy + zz)) * vector.X + 2 * (xy - wz) * vector.Y + 2 * (xz + wy) * vector.Z,
            2 * (xy + wz) * vector.X + (1 - 2 * (xx + zz)) * vector.Y + 2 * (yz - wx) * vector.Z,
            2 * (xz - wy) * vector.X + 2 * (yz + wx) * vector.Y + (1 - 2 * (xx + yy)) * vector.Z);
    }
}
