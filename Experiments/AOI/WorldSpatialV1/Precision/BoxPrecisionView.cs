using System;
using WorldSpatial.V1.Contracts;
using WorldSpatial.V1.Geometry;
using WorldSpatial.V1.Ports;

namespace WorldSpatial.V1.Precision;

/// <summary>
/// 以三维轴对齐闭盒（六面）表达真实视域的精确视域实现。
/// 高度有界时只对 XZ 完全分离的格证明全外，其余回到真实三维几何精判；高度无界时按 XZ 矩形挤出判定。
/// </summary>
public sealed class BoxPrecisionView : IPrecisionView
{
    public BoxPrecisionView(long version, WorldBounds bounds, bool heightUnbounded = false)
    {
        if (version < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(version));
        }
        if (!bounds.IsValid)
        {
            throw new ArgumentOutOfRangeException(nameof(bounds));
        }
        Version = version;
        Bounds = bounds;
        HeightUnbounded = heightUnbounded;
    }

    public long Version { get; }
    public WorldBounds Bounds { get; }
    /// <summary>true 表示视域只按 XZ 闭矩形判定、忽略 Y；false 表示真实三维六面盒，Y 会参与精确精判。</summary>
    public bool HeightUnbounded { get; }

    public RegionCellRelation ClassifyCell(CellKey cell, double cellWidth)
    {
        if (!double.IsFinite(cellWidth) || cellWidth <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(cellWidth));
        }
        double minX = cell.X * cellWidth;
        double maxX = (cell.X + 1.0) * cellWidth;
        double minZ = cell.Z * cellWidth;
        double maxZ = (cell.Z + 1.0) * cellWidth;
        if (maxX < Bounds.MinX || minX > Bounds.MaxX || maxZ < Bounds.MinZ || minZ > Bounds.MaxZ)
        {
            return RegionCellRelation.Outside;
        }
        if (HeightUnbounded
            && Bounds.MinX <= minX && maxX <= Bounds.MaxX
            && Bounds.MinZ <= minZ && maxZ <= Bounds.MaxZ)
        {
            return RegionCellRelation.Inside;
        }
        return RegionCellRelation.Boundary;
    }

    public bool Intersects(BodyGeometry body)
    {
        if (body is null) throw new ArgumentNullException(nameof(body));
        if (!HeightUnbounded)
        {
#if C2_ATOMIC_TEST
            global::WorldSpatial.V1.Contracts.X07StructureDiagnostics.Count("Precision.Box.Dynamic.Bounded", 1);
#endif
            return body.IntersectsBounds(Bounds);
        }
        WorldBounds projected = new WorldBounds(
            Bounds.MinX,
            body.Bounds.MinY,
            Bounds.MinZ,
            Bounds.MaxX,
            body.Bounds.MaxY,
            Bounds.MaxZ);
#if C2_ATOMIC_TEST
        global::WorldSpatial.V1.Contracts.X07StructureDiagnostics.Count("Precision.Box.Dynamic.Projected", 1);
#endif
        return body.IntersectsBounds(projected);
    }

    public bool Intersects(StaticGeometry geometry)
    {
        if (geometry is null) throw new ArgumentNullException(nameof(geometry));
        if (!HeightUnbounded)
        {
#if C2_ATOMIC_TEST
            global::WorldSpatial.V1.Contracts.X07StructureDiagnostics.Count("Precision.Box.Static.Bounded", 1);
#endif
            return geometry.IntersectsBounds(Bounds);
        }
        WorldBounds projected = new WorldBounds(
            Bounds.MinX,
            geometry.Bounds.MinY,
            Bounds.MinZ,
            Bounds.MaxX,
            geometry.Bounds.MaxY,
            Bounds.MaxZ);
#if C2_ATOMIC_TEST
        global::WorldSpatial.V1.Contracts.X07StructureDiagnostics.Count("Precision.Box.Static.Projected", 1);
#endif
        return geometry.IntersectsBounds(projected);
    }
}
