using System;
using System.Collections.Generic;
using WorldSpatial.V1.Contracts;
using WorldSpatial.V1.Geometry;
using WorldSpatial.V1.Ports;
using WorldSpatial.V1.Precision;

namespace Independent.A16;

/// <summary>独立六面/球体格域真值；只按闭区间与球距离公式计算，不调用产品分类或形状判定。</summary>
internal static class ReferenceOracle
{
    internal static double OutsideDistance(double value, double minimum, double maximum)
    {
        if (value < minimum)
        {
            return minimum - value;
        }
        if (value > maximum)
        {
            return value - maximum;
        }
        return 0;
    }

    internal static bool SphereIntersectsBounds(Position center, double radius, WorldBounds bounds, bool heightUnbounded)
    {
        double dx = OutsideDistance(center.X, bounds.MinX, bounds.MaxX);
        double dz = OutsideDistance(center.Z, bounds.MinZ, bounds.MaxZ);
        double dy = heightUnbounded ? 0 : OutsideDistance(center.Y, bounds.MinY, bounds.MaxY);
        return dx * dx + dy * dy + dz * dz <= radius * radius + 1e-12;
    }

    internal static bool AxisBoxIntersectsBounds(Position center, Position size, WorldBounds bounds, bool heightUnbounded)
    {
        double halfX = size.X * 0.5;
        double halfY = size.Y * 0.5;
        double halfZ = size.Z * 0.5;
        bool overlapX = center.X - halfX <= bounds.MaxX && center.X + halfX >= bounds.MinX;
        bool overlapZ = center.Z - halfZ <= bounds.MaxZ && center.Z + halfZ >= bounds.MinZ;
        bool overlapY = heightUnbounded || (center.Y - halfY <= bounds.MaxY && center.Y + halfY >= bounds.MinY);
        return overlapX && overlapY && overlapZ;
    }

    internal static RegionCellRelation ClassifyCellAgainstBox(
        CellKey cell,
        double width,
        WorldBounds bounds,
        bool heightUnbounded)
    {
        double minX = cell.X * width;
        double maxX = (cell.X + 1.0) * width;
        double minZ = cell.Z * width;
        double maxZ = (cell.Z + 1.0) * width;
        if (maxX < bounds.MinX || minX > bounds.MaxX || maxZ < bounds.MinZ || minZ > bounds.MaxZ)
        {
            return RegionCellRelation.Outside;
        }
        if (heightUnbounded
            && bounds.MinX <= minX && maxX <= bounds.MaxX
            && bounds.MinZ <= minZ && maxZ <= bounds.MaxZ)
        {
            return RegionCellRelation.Inside;
        }
        return RegionCellRelation.Boundary;
    }

    internal static PrecisionDecision ExpectedDecision(
        PrecisionCoverage coverage,
        IReadOnlyDictionary<CellKey, RegionCellRelation> relations)
    {
        if (!coverage.IsComplete || coverage.CellCount == 0)
        {
            return PrecisionDecision.ExactGeometry;
        }
        bool allInside = true;
        bool allOutside = true;
        ReadOnlySpan<CellKey> cells = coverage.Cells;
        for (int i = 0; i < cells.Length; i++)
        {
            CellKey cell = cells[i];
            if (cell.Layer != coverage.Layer)
            {
                return PrecisionDecision.ExactGeometry;
            }
            RegionCellRelation relation = relations.TryGetValue(cell, out RegionCellRelation known)
                ? known
                : RegionCellRelation.Boundary;
            if (relation == RegionCellRelation.Inside)
            {
                allOutside = false;
            }
            else if (relation == RegionCellRelation.Outside)
            {
                allInside = false;
            }
            else
            {
                return PrecisionDecision.ExactGeometry;
            }
        }
        if (allInside)
        {
            return PrecisionDecision.FullInsideProof;
        }
        if (allOutside)
        {
            return PrecisionDecision.FullOutsideProof;
        }
        return PrecisionDecision.ExactGeometry;
    }

    internal static bool CellInsideRectangle(CellKey cell, double width, WorldBounds rectangle)
    {
        double minX = cell.X * width;
        double maxX = (cell.X + 1.0) * width;
        double minZ = cell.Z * width;
        double maxZ = (cell.Z + 1.0) * width;
        return rectangle.MinX <= minX && maxX <= rectangle.MaxX
            && rectangle.MinZ <= minZ && maxZ <= rectangle.MaxZ;
    }

    internal static bool CellSeparatedFromRectangle(CellKey cell, double width, WorldBounds rectangle)
    {
        double minX = cell.X * width;
        double maxX = (cell.X + 1.0) * width;
        double minZ = cell.Z * width;
        double maxZ = (cell.Z + 1.0) * width;
        return maxX < rectangle.MinX || minX > rectangle.MaxX
            || maxZ < rectangle.MinZ || minZ > rectangle.MaxZ;
    }

    internal static bool SphereIntersectsRectanglesXz(Position center, double radius, WorldBounds[] rectangles)
    {
        for (int i = 0; i < rectangles.Length; i++)
        {
            if (SphereIntersectsBounds(center, radius, rectangles[i], true))
            {
                return true;
            }
        }
        return false;
    }

    internal static Position RotateByQuaternion(Rotation orientation, Position vector)
    {
        double x = orientation.X;
        double y = orientation.Y;
        double z = orientation.Z;
        double w = orientation.W;
        double norm = Math.Sqrt(x * x + y * y + z * z + w * w);
        x /= norm;
        y /= norm;
        z /= norm;
        w /= norm;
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

    internal static Position ShapeCenter(ShapeConfig shape, Position origin, Rotation orientation)
    {
        Position rotated = RotateByQuaternion(orientation, shape.LocalCenter);
        return new Position(origin.X + rotated.X, origin.Y + rotated.Y, origin.Z + rotated.Z);
    }

    internal static bool CanBuildBody(RealPose pose, ShapeConfig shape)
    {
        if (pose.Owner.Owner.WorldId <= 0 || pose.Owner.Owner.SessionId <= 0
            || pose.Owner.Slot < 0 || pose.Owner.Generation <= 0
            || pose.PoseVersion < 0 || pose.ShapeVersion < 0)
        {
            return false;
        }
        if (!double.IsFinite(pose.Position.X) || !double.IsFinite(pose.Position.Y) || !double.IsFinite(pose.Position.Z))
        {
            return false;
        }
        if (!double.IsFinite(shape.LocalCenter.X) || !double.IsFinite(shape.LocalCenter.Y) || !double.IsFinite(shape.LocalCenter.Z)
            || !double.IsFinite(shape.Size.X) || !double.IsFinite(shape.Size.Y) || !double.IsFinite(shape.Size.Z)
            || !double.IsFinite(shape.Radius) || !double.IsFinite(shape.Height))
        {
            return false;
        }
        if (shape.Kind == ShapeKind.Box)
        {
            return shape.Size.X >= 0 && shape.Size.Y >= 0 && shape.Size.Z >= 0;
        }
        if (shape.Kind == ShapeKind.Sphere)
        {
            return shape.Radius >= 0;
        }
        if (shape.Kind == ShapeKind.Capsule)
        {
            return shape.Radius >= 0 && shape.Height >= 2 * shape.Radius;
        }
        return false;
    }
}
