using System;
using WorldSpatial.V1.Contracts;

namespace WorldSpatial.V1.Geometry;

/// <summary>
/// 不可变静态几何视图：保留包提供的原形（世界空间三角网；无三角网时仅当 BroadGeometry 本身即真实解析原语）
/// 与真实烘焙占格。精确查询直接使用原始几何，绝不用外接矩形填充凹洞或改写占格清单。
/// </summary>
public sealed class StaticGeometry
{
    private const double Tolerance = 1e-12;

    private readonly BakedCell[] cells;
    private readonly Position[] vertices;
    private readonly int[] triangles;
    private readonly bool hasMesh;
    private readonly bool isPlanar;
    private readonly Position planarNormal;
    private readonly int planarDropAxis;
    private readonly double geometryScale;

    /// <summary>
    /// 复制并冻结静态实体、占格清单与原形网格；占格按格坐标排序去重但保留空洞，不推导或补全占格。
    /// 非法实体、非法形状或非法网格抛出 ArgumentOutOfRangeException，不留下部分对象。
    /// </summary>
    public StaticGeometry(
        StaticEntity entity,
        ReadOnlySpan<BakedCell> occupiedCells,
        ReadOnlySpan<Position> meshVertices,
        ReadOnlySpan<int> meshTriangles)
    {
        if (!GeometryMath.IsFinite(entity.WorldPosition) || !ShapeGeometry.IsValidShape(entity.BroadGeometry))
        {
            throw new ArgumentOutOfRangeException(nameof(entity));
        }
        if (IsInvalidMesh(meshVertices, meshTriangles))
        {
            throw new ArgumentOutOfRangeException(nameof(meshTriangles));
        }
        Entity = entity;
        cells = FreezeCells(occupiedCells);
        vertices = meshVertices.ToArray();
        triangles = meshTriangles.ToArray();
        hasMesh = vertices.Length > 0;
        isPlanar = hasMesh && TryGetPlane(vertices, triangles, out planarNormal, out planarDropAxis);
        if (!hasMesh)
        {
            planarNormal = default;
            planarDropAxis = 0;
        }
        if (hasMesh)
        {
            Bounds = MeshBounds(vertices);
        }
        else
        {
            Bounds = ShapeGeometry.ComputeBounds(entity.BroadGeometry, entity.WorldPosition, Rotation.Identity);
        }
        if (!Bounds.IsValid)
        {
            throw new ArgumentOutOfRangeException(nameof(entity));
        }
        geometryScale = ComputeLocalScale(Bounds);
    }

    public StaticEntity Entity { get; }
    /// <summary>原形实际几何的轴对齐包围盒；解析原语按原形计算，网格按原始顶点计算。</summary>
    public WorldBounds Bounds { get; }
    /// <summary>是否使用包提供的世界空间三角网作为原形。</summary>
    public bool HasOriginalMesh => hasMesh;
    /// <summary>真实烘焙占格集合（排序去重后的副本），空洞不会由外接盒补齐。</summary>
    public ReadOnlySpan<BakedCell> OccupiedCells => cells;
    public ReadOnlySpan<Position> OriginalVertices => vertices;
    public ReadOnlySpan<int> OriginalTriangles => triangles;

    /// <summary>判断某格是否在包提供的真实占格清单中；不按外接矩形推导。</summary>
    public bool Occupies(BakedCell cell)
    {
        int low = 0;
        int high = cells.Length - 1;
        while (low <= high)
        {
            int middle = low + ((high - low) >> 1);
            BakedCell current = cells[middle];
            int comparison = current.X.CompareTo(cell.X);
            if (comparison == 0)
            {
                comparison = current.Z.CompareTo(cell.Z);
            }
            if (comparison == 0)
            {
                return true;
            }
            if (comparison < 0)
            {
                low = middle + 1;
            }
            else
            {
                high = middle - 1;
            }
        }
        return false;
    }

    /// <summary>
    /// 按原形判断世界点是否在静态几何内（闭边界包含）：网格按真实三角面（封闭实体以实体角判定，
    /// 共面平面图形以落在其三角面并集内判定）；无网格解析原语按真实原语判定。
    /// </summary>
    public bool ContainsPoint(Position point)
    {
        ShapeGeometry.ValidatePosition(point, nameof(point));
        if (!hasMesh)
        {
            return ShapeGeometry.ContainsPoint(Entity.BroadGeometry, Entity.WorldPosition, Rotation.Identity, point);
        }
        if (isPlanar)
        {
            return PlanarContainsPoint(point);
        }
        return SolidMeshContainsPoint(point);
    }

    /// <summary>按原形判断与有效世界闭盒是否相交或贴边；不把凹形网格外接盒当成真实形状。</summary>
    public bool IntersectsBounds(WorldBounds bounds)
    {
        bounds.EnsureValid();
        if (!Bounds.Intersects(bounds))
        {
            return false;
        }
        if (!hasMesh)
        {
            return ShapeGeometry.IntersectsBounds(Entity.BroadGeometry, Entity.WorldPosition, Rotation.Identity, bounds);
        }
        for (int i = 0; i < triangles.Length; i += 3)
        {
            if (TriangleIntersectsBounds(
                    vertices[triangles[i]],
                    vertices[triangles[i + 1]],
                    vertices[triangles[i + 2]],
                    bounds))
            {
                return true;
            }
        }
        // A planar mesh is the union of its triangles, not a solid volume.
        // If every triangle is separated from the box, there is no interior corner fallback.
        if (isPlanar)
        {
            return false;
        }
        return bounds.MinX <= bounds.MaxX
            && (MeshContainsCorner(bounds.MinX, bounds.MinY, bounds.MinZ)
                || MeshContainsCorner(bounds.MinX, bounds.MinY, bounds.MaxZ)
                || MeshContainsCorner(bounds.MinX, bounds.MaxY, bounds.MinZ)
                || MeshContainsCorner(bounds.MinX, bounds.MaxY, bounds.MaxZ)
                || MeshContainsCorner(bounds.MaxX, bounds.MinY, bounds.MinZ)
                || MeshContainsCorner(bounds.MaxX, bounds.MinY, bounds.MaxZ)
                || MeshContainsCorner(bounds.MaxX, bounds.MaxY, bounds.MinZ)
                || MeshContainsCorner(bounds.MaxX, bounds.MaxY, bounds.MaxZ));
    }

    private bool MeshContainsCorner(double x, double y, double z)
    {
        Position point = new Position(x, y, z);
        return SolidMeshContainsPoint(point);
    }

    private bool PlanarContainsPoint(Position point)
    {
        double tolerance = Tolerance * geometryScale;
        Position delta = GeometryMath.Subtract(point, vertices[0]);
        if (Math.Abs(GeometryMath.Dot(delta, planarNormal)) > tolerance)
        {
            return false;
        }
        (double px, double py) = Project(point);
        for (int i = 0; i < triangles.Length; i += 3)
        {
            (double ax, double ay) = Project(vertices[triangles[i]]);
            (double bx, double by) = Project(vertices[triangles[i + 1]]);
            (double cx, double cy) = Project(vertices[triangles[i + 2]]);
            if (PointInTriangle2D(ax, ay, bx, by, cx, cy, px, py))
            {
                return true;
            }
        }
        return false;
    }

    private (double U, double V) Project(Position point)
    {
        if (planarDropAxis == 0)
        {
            return (point.Z, point.Y);
        }
        if (planarDropAxis == 1)
        {
            return (point.X, point.Z);
        }
        return (point.X, point.Y);
    }

    private bool SolidMeshContainsPoint(Position point)
    {
        double total = 0;
        double boundaryToleranceSquared = Tolerance * Tolerance * Math.Max(1.0, geometryScale * geometryScale);
        for (int i = 0; i < triangles.Length; i += 3)
        {
            Position a = vertices[triangles[i]];
            Position b = vertices[triangles[i + 1]];
            Position c = vertices[triangles[i + 2]];
            if (PointTriangleDistanceSquared(point, a, b, c) <= boundaryToleranceSquared)
            {
                return true;
            }
            Position ra = GeometryMath.Subtract(a, point);
            Position rb = GeometryMath.Subtract(b, point);
            Position rc = GeometryMath.Subtract(c, point);
            double la = Math.Sqrt(GeometryMath.Dot(ra, ra));
            double lb = Math.Sqrt(GeometryMath.Dot(rb, rb));
            double lc = Math.Sqrt(GeometryMath.Dot(rc, rc));
            if (la == 0 || lb == 0 || lc == 0)
            {
                return true;
            }
            double numerator = GeometryMath.Dot(ra, GeometryMath.Cross(rb, rc));
            double denominator = la * lb * lc
                + GeometryMath.Dot(ra, rb) * lc
                + GeometryMath.Dot(rb, rc) * la
                + GeometryMath.Dot(rc, ra) * lb;
            total += 2.0 * Math.Atan2(numerator, denominator);
        }
        return Math.Abs(total) > 2.0 * Math.PI;
    }

    private static BakedCell[] FreezeCells(ReadOnlySpan<BakedCell> occupiedCells)
    {
        BakedCell[] copy = occupiedCells.ToArray();
        Array.Sort(copy, CompareCells);
        int unique = 0;
        for (int i = 0; i < copy.Length; i++)
        {
            if (unique == 0 || copy[i] != copy[unique - 1])
            {
                copy[unique++] = copy[i];
            }
        }
        if (unique != copy.Length)
        {
            Array.Resize(ref copy, unique);
        }
        return copy;
    }

    private static int CompareCells(BakedCell left, BakedCell right)
    {
        int comparison = left.X.CompareTo(right.X);
        return comparison != 0 ? comparison : left.Z.CompareTo(right.Z);
    }

    private static bool IsInvalidMesh(ReadOnlySpan<Position> meshVertices, ReadOnlySpan<int> meshTriangles)
    {
        if (meshVertices.IsEmpty || meshTriangles.IsEmpty)
        {
            return !(meshVertices.IsEmpty && meshTriangles.IsEmpty);
        }
        if (meshVertices.Length < 3 || meshTriangles.Length < 3 || meshTriangles.Length % 3 != 0)
        {
            return true;
        }
        for (int i = 0; i < meshVertices.Length; i++)
        {
            if (!GeometryMath.IsFinite(meshVertices[i]))
            {
                return true;
            }
        }
        for (int i = 0; i < meshTriangles.Length; i++)
        {
            if ((uint)meshTriangles[i] >= (uint)meshVertices.Length)
            {
                return true;
            }
        }
        return false;
    }

    private static bool TryGetPlane(Position[] meshVertices, int[] meshTriangles, out Position normal, out int dropAxis)
    {
        normal = default;
        dropAxis = 0;
        Position planeNormal = default;
        bool found = false;
        for (int i = 0; i < meshTriangles.Length && !found; i += 3)
        {
            Position a = meshVertices[meshTriangles[i]];
            Position b = meshVertices[meshTriangles[i + 1]];
            Position c = meshVertices[meshTriangles[i + 2]];
            Position candidate = GeometryMath.Cross(GeometryMath.Subtract(b, a), GeometryMath.Subtract(c, a));
            double lengthSquared = GeometryMath.LengthSquared(candidate);
            if (lengthSquared > Tolerance * Tolerance)
            {
                double inverse = 1.0 / Math.Sqrt(lengthSquared);
                planeNormal = GeometryMath.Scale(candidate, inverse);
                found = true;
            }
        }
        if (!found)
        {
            return false;
        }
        WorldBounds bounds = MeshBounds(meshVertices);
        double tolerance = Tolerance * ComputeLocalScale(bounds);
        for (int i = 0; i < meshVertices.Length; i++)
        {
            Position delta = GeometryMath.Subtract(meshVertices[i], meshVertices[0]);
            if (Math.Abs(GeometryMath.Dot(delta, planeNormal)) > tolerance)
            {
                return false;
            }
        }
        normal = planeNormal;
        double absX = Math.Abs(planeNormal.X);
        double absY = Math.Abs(planeNormal.Y);
        double absZ = Math.Abs(planeNormal.Z);
        dropAxis = absX >= absY && absX >= absZ ? 0 : (absY >= absZ ? 1 : 2);
        return true;
    }

    private static WorldBounds MeshBounds(Position[] meshVertices)
    {
        double minX = double.PositiveInfinity;
        double minY = double.PositiveInfinity;
        double minZ = double.PositiveInfinity;
        double maxX = double.NegativeInfinity;
        double maxY = double.NegativeInfinity;
        double maxZ = double.NegativeInfinity;
        for (int i = 0; i < meshVertices.Length; i++)
        {
            Position vertex = meshVertices[i];
            minX = Math.Min(minX, vertex.X);
            minY = Math.Min(minY, vertex.Y);
            minZ = Math.Min(minZ, vertex.Z);
            maxX = Math.Max(maxX, vertex.X);
            maxY = Math.Max(maxY, vertex.Y);
            maxZ = Math.Max(maxZ, vertex.Z);
        }
        return new WorldBounds(minX, minY, minZ, maxX, maxY, maxZ);
    }

    // Use the mesh's local dimensions. Translating a mesh must not increase its boundary tolerance.
    private static double ComputeLocalScale(WorldBounds bounds)
    {
        double scale = Math.Max(1.0, bounds.MaxX - bounds.MinX);
        scale = Math.Max(scale, bounds.MaxY - bounds.MinY);
        scale = Math.Max(scale, bounds.MaxZ - bounds.MinZ);
        return scale;
    }

    private static bool PointInTriangle2D(
        double ax,
        double ay,
        double bx,
        double by,
        double cx,
        double cy,
        double px,
        double py)
    {
        double area = Cross2D(ax, ay, bx, by, cx, cy);
        if (Math.Abs(area) <= Tolerance * Math.Max(1.0, Math.Max(Math.Abs(bx - ax) + Math.Abs(by - ay), Math.Abs(cx - ax) + Math.Abs(cy - ay))))
        {
            return false;
        }
        int first = LocalOrientation(ax, ay, bx, by, px, py);
        int second = LocalOrientation(bx, by, cx, cy, px, py);
        int third = LocalOrientation(cx, cy, ax, ay, px, py);
        bool hasNegative = first < 0 || second < 0 || third < 0;
        bool hasPositive = first > 0 || second > 0 || third > 0;
        return !(hasNegative && hasPositive);
    }

    // The two products use only vectors relative to the same edge vertex.
    // Their local rounding tolerance is independent of the origin and of other, distant triangles.
    private static int LocalOrientation(double ax, double ay, double bx, double by, double px, double py)
    {
        double first = (bx - ax) * (py - ay);
        double second = (by - ay) * (px - ax);
        double cross = first - second;
        double tolerance = Tolerance * Math.Abs(first) + Tolerance * Math.Abs(second);
        if (cross < -tolerance)
        {
            return -1;
        }
        return cross > tolerance ? 1 : 0;
    }

    private static double Cross2D(double ax, double ay, double bx, double by, double cx, double cy)
    {
        return (bx - ax) * (cy - ay) - (by - ay) * (cx - ax);
    }

    private static bool TriangleIntersectsBounds(Position a, Position b, Position c, WorldBounds bounds)
    {
        Position center = new Position(
            (bounds.MinX + bounds.MaxX) * 0.5,
            (bounds.MinY + bounds.MaxY) * 0.5,
            (bounds.MinZ + bounds.MaxZ) * 0.5);
        double extentX = (bounds.MaxX - bounds.MinX) * 0.5;
        double extentY = (bounds.MaxY - bounds.MinY) * 0.5;
        double extentZ = (bounds.MaxZ - bounds.MinZ) * 0.5;
        Position v0 = GeometryMath.Subtract(a, center);
        Position v1 = GeometryMath.Subtract(b, center);
        Position v2 = GeometryMath.Subtract(c, center);
        Position worldX = new Position(1, 0, 0);
        Position worldY = new Position(0, 1, 0);
        Position worldZ = new Position(0, 0, 1);
        if (SeparatedOnTriangleAxis(worldX, v0, v1, v2, extentX, extentY, extentZ)
            || SeparatedOnTriangleAxis(worldY, v0, v1, v2, extentX, extentY, extentZ)
            || SeparatedOnTriangleAxis(worldZ, v0, v1, v2, extentX, extentY, extentZ))
        {
            return false;
        }
        Position edge0 = GeometryMath.Subtract(b, a);
        Position edge1 = GeometryMath.Subtract(c, b);
        Position edge2 = GeometryMath.Subtract(a, c);
        Position normal = GeometryMath.Cross(edge0, GeometryMath.Subtract(c, a));
        if (SeparatedOnTriangleAxis(normal, v0, v1, v2, extentX, extentY, extentZ)
            || SeparatedOnTriangleAxis(GeometryMath.Cross(edge0, worldX), v0, v1, v2, extentX, extentY, extentZ)
            || SeparatedOnTriangleAxis(GeometryMath.Cross(edge0, worldY), v0, v1, v2, extentX, extentY, extentZ)
            || SeparatedOnTriangleAxis(GeometryMath.Cross(edge0, worldZ), v0, v1, v2, extentX, extentY, extentZ)
            || SeparatedOnTriangleAxis(GeometryMath.Cross(edge1, worldX), v0, v1, v2, extentX, extentY, extentZ)
            || SeparatedOnTriangleAxis(GeometryMath.Cross(edge1, worldY), v0, v1, v2, extentX, extentY, extentZ)
            || SeparatedOnTriangleAxis(GeometryMath.Cross(edge1, worldZ), v0, v1, v2, extentX, extentY, extentZ)
            || SeparatedOnTriangleAxis(GeometryMath.Cross(edge2, worldX), v0, v1, v2, extentX, extentY, extentZ)
            || SeparatedOnTriangleAxis(GeometryMath.Cross(edge2, worldY), v0, v1, v2, extentX, extentY, extentZ)
            || SeparatedOnTriangleAxis(GeometryMath.Cross(edge2, worldZ), v0, v1, v2, extentX, extentY, extentZ))
        {
            return false;
        }
        return true;
    }

    private static bool SeparatedOnTriangleAxis(
        Position axis,
        Position v0,
        Position v1,
        Position v2,
        double extentX,
        double extentY,
        double extentZ)
    {
        double first = GeometryMath.Dot(v0, axis);
        double second = GeometryMath.Dot(v1, axis);
        double third = GeometryMath.Dot(v2, axis);
        double minimum = Math.Min(first, Math.Min(second, third));
        double maximum = Math.Max(first, Math.Max(second, third));
        double radius = extentX * Math.Abs(axis.X)
            + extentY * Math.Abs(axis.Y)
            + extentZ * Math.Abs(axis.Z);
        double tolerance = Tolerance * Math.Max(1.0, Math.Abs(maximum) + Math.Abs(minimum) + radius);
        return maximum < -radius - tolerance || minimum > radius + tolerance;
    }

    private static double PointTriangleDistanceSquared(Position point, Position a, Position b, Position c)
    {
        Position ab = GeometryMath.Subtract(b, a);
        Position ac = GeometryMath.Subtract(c, a);
        Position ap = GeometryMath.Subtract(point, a);
        double d1 = GeometryMath.Dot(ab, ap);
        double d2 = GeometryMath.Dot(ac, ap);
        if (d1 <= 0 && d2 <= 0)
        {
            return GeometryMath.DistanceSquared(point, a);
        }
        Position bp = GeometryMath.Subtract(point, b);
        double d3 = GeometryMath.Dot(ab, bp);
        double d4 = GeometryMath.Dot(ac, bp);
        if (d3 >= 0 && d4 <= d3)
        {
            return GeometryMath.DistanceSquared(point, b);
        }
        double vc = d1 * d4 - d3 * d2;
        if (vc <= 0 && d1 >= 0 && d3 <= 0)
        {
            double v = d1 / (d1 - d3);
            return GeometryMath.DistanceSquared(point, GeometryMath.Add(a, GeometryMath.Scale(ab, v)));
        }
        Position cp = GeometryMath.Subtract(point, c);
        double d5 = GeometryMath.Dot(ab, cp);
        double d6 = GeometryMath.Dot(ac, cp);
        if (d6 >= 0 && d5 <= d6)
        {
            return GeometryMath.DistanceSquared(point, c);
        }
        double vb = d5 * d2 - d1 * d6;
        if (vb <= 0 && d2 >= 0 && d6 <= 0)
        {
            double w = d2 / (d2 - d6);
            return GeometryMath.DistanceSquared(point, GeometryMath.Add(a, GeometryMath.Scale(ac, w)));
        }
        double va = d3 * d6 - d5 * d4;
        if (va <= 0 && (d4 - d3) >= 0 && (d5 - d6) >= 0)
        {
            double w = (d4 - d3) / ((d4 - d3) + (d5 - d6));
            return GeometryMath.DistanceSquared(point, GeometryMath.Add(b, GeometryMath.Scale(GeometryMath.Subtract(c, b), w)));
        }
        double denominator = va + vb + vc;
        if (Math.Abs(denominator) <= double.Epsilon)
        {
            return Math.Min(
                GeometryMath.DistanceSquared(point, a),
                Math.Min(GeometryMath.DistanceSquared(point, b), GeometryMath.DistanceSquared(point, c)));
        }
        double inverse = 1.0 / denominator;
        double barycentricV = vb * inverse;
        double barycentricW = vc * inverse;
        Position closest = GeometryMath.Add(a, GeometryMath.Add(GeometryMath.Scale(ab, barycentricV), GeometryMath.Scale(ac, barycentricW)));
        return GeometryMath.DistanceSquared(point, closest);
    }
}
