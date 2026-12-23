using System;
using WorldSpatial.V1.Contracts;
using WorldSpatial.V1.Geometry;
using WorldSpatial.V1.Ports;

namespace WorldSpatial.V1.Independent.A05
{
    /// <summary>独立几何真值：自写刚体旋转、15 轴 SAT、线段到闭盒凸距离与 L 形解析分解，绝不调用产品几何函数。</summary>
    internal static class Oracle
    {
        private const double Epsilon = 1e-9;

        public readonly record struct OracleBounds(
            double minX, double minY, double minZ, double maxX, double maxY, double maxZ)
        {
            public OracleBounds Expand(double margin)
            {
                return new OracleBounds(minX - margin, minY - margin, minZ - margin,
                    maxX + margin, maxY + margin, maxZ + margin);
            }

            public bool Intersects(OracleBounds other)
            {
                return minX <= other.maxX + Epsilon && maxX >= other.minX - Epsilon
                    && minY <= other.maxY + Epsilon && maxY >= other.minY - Epsilon
                    && minZ <= other.maxZ + Epsilon && maxZ >= other.minZ - Epsilon;
            }
        }

        public static Position Add(Position left, Position right)
        {
            return new Position(left.X + right.X, left.Y + right.Y, left.Z + right.Z);
        }

        public static Position Subtract(Position left, Position right)
        {
            return new Position(left.X - right.X, left.Y - right.Y, left.Z - right.Z);
        }

        public static Position Scale(Position value, double factor)
        {
            return new Position(value.X * factor, value.Y * factor, value.Z * factor);
        }

        public static double Dot(Position left, Position right)
        {
            return (left.X * right.X) + (left.Y * right.Y) + (left.Z * right.Z);
        }

        public static Position Cross(Position left, Position right)
        {
            return new Position(
                (left.Y * right.Z) - (left.Z * right.Y),
                (left.Z * right.X) - (left.X * right.Z),
                (left.X * right.Y) - (left.Y * right.X));
        }

        public static double Length(Position value)
        {
            return Math.Sqrt(Dot(value, value));
        }

        /// <summary>独立四元数旋转：Rodrigues 叉积形式 v + 2w(q×v) + 2(q×(q×v))。</summary>
        public static Position Rotate(Rotation orientation, Position vector)
        {
            Rotation q = Normalize(orientation);
            Position qv = new Position(q.X, q.Y, q.Z);
            Position first = Scale(Cross(qv, vector), 2.0 * q.W);
            Position second = Scale(Cross(qv, Cross(qv, vector)), 2.0);
            return Add(Add(vector, first), second);
        }

        public static Rotation Normalize(Rotation orientation)
        {
            double norm = Math.Sqrt((orientation.X * orientation.X) + (orientation.Y * orientation.Y)
                + (orientation.Z * orientation.Z) + (orientation.W * orientation.W));
            return new Rotation(orientation.X / norm, orientation.Y / norm,
                orientation.Z / norm, orientation.W / norm);
        }

        public static (Position X, Position Y, Position Z) Axes(Rotation orientation)
        {
            return (Rotate(orientation, new Position(1, 0, 0)),
                Rotate(orientation, new Position(0, 1, 0)),
                Rotate(orientation, new Position(0, 0, 1)));
        }

        public static Position WorldCenter(ShapeConfig shape, Position origin, Rotation orientation)
        {
            return Add(origin, Rotate(orientation, shape.LocalCenter));
        }

        public static OracleBounds ComputeBounds(ShapeConfig shape, Position origin, Rotation orientation)
        {
            Position center = WorldCenter(shape, origin, orientation);
            if (shape.Kind == ShapeKind.Sphere)
            {
                return Around(center, shape.Radius, shape.Radius, shape.Radius);
            }

            if (shape.Kind == ShapeKind.Capsule)
            {
                (Position start, Position end) = CapsuleSegment(shape, origin, orientation);
                return new OracleBounds(
                    Math.Min(start.X, end.X) - shape.Radius,
                    Math.Min(start.Y, end.Y) - shape.Radius,
                    Math.Min(start.Z, end.Z) - shape.Radius,
                    Math.Max(start.X, end.X) + shape.Radius,
                    Math.Max(start.Y, end.Y) + shape.Radius,
                    Math.Max(start.Z, end.Z) + shape.Radius);
            }

            (Position axisX, Position axisY, Position axisZ) = Axes(orientation);
            double halfX = shape.Size.X * 0.5;
            double halfY = shape.Size.Y * 0.5;
            double halfZ = shape.Size.Z * 0.5;
            double extentX = (Math.Abs(axisX.X) * halfX) + (Math.Abs(axisY.X) * halfY) + (Math.Abs(axisZ.X) * halfZ);
            double extentY = (Math.Abs(axisX.Y) * halfX) + (Math.Abs(axisY.Y) * halfY) + (Math.Abs(axisZ.Y) * halfZ);
            double extentZ = (Math.Abs(axisX.Z) * halfX) + (Math.Abs(axisY.Z) * halfY) + (Math.Abs(axisZ.Z) * halfZ);
            return Around(center, extentX, extentY, extentZ);
        }

        public static bool ContainsPoint(ShapeConfig shape, Position origin, Rotation orientation, Position point)
        {
            Position center = WorldCenter(shape, origin, orientation);
            if (shape.Kind == ShapeKind.Sphere)
            {
                return DistanceSquared(point, center) <= (shape.Radius * shape.Radius) + 1e-8;
            }

            if (shape.Kind == ShapeKind.Capsule)
            {
                (Position start, Position end) = CapsuleSegment(shape, origin, orientation);
                Position segment = Subtract(end, start);
                double lengthSquared = Dot(segment, segment);
                double parameter = lengthSquared <= 0 ? 0 : Dot(Subtract(point, start), segment) / lengthSquared;
                if (parameter < 0)
                {
                    parameter = 0;
                }
                else if (parameter > 1)
                {
                    parameter = 1;
                }

                Position closest = Add(start, Scale(segment, parameter));
                return DistanceSquared(point, closest) <= (shape.Radius * shape.Radius) + 1e-8;
            }

            (Position axisX, Position axisY, Position axisZ) = Axes(orientation);
            Position delta = Subtract(point, center);
            return (Math.Abs(Dot(delta, axisX)) <= (shape.Size.X * 0.5) + 1e-8)
                && (Math.Abs(Dot(delta, axisY)) <= (shape.Size.Y * 0.5) + 1e-8)
                && (Math.Abs(Dot(delta, axisZ)) <= (shape.Size.Z * 0.5) + 1e-8);
        }

        public static bool IntersectsBounds(ShapeConfig shape, Position origin, Rotation orientation, OracleBounds bounds)
        {
            if (shape.Kind == ShapeKind.Sphere)
            {
                Position center = WorldCenter(shape, origin, orientation);
                return PointBoundsDistanceSquared(center, bounds) <= (shape.Radius * shape.Radius) + 1e-8;
            }

            if (shape.Kind == ShapeKind.Capsule)
            {
                (Position start, Position end) = CapsuleSegment(shape, origin, orientation);
                return SegmentBoundsDistanceSquared(start, end, bounds) <= (shape.Radius * shape.Radius) + 1e-8;
            }

            Position boxCenter = new Position((bounds.minX + bounds.maxX) * 0.5,
                (bounds.minY + bounds.maxY) * 0.5, (bounds.minZ + bounds.maxZ) * 0.5);
            Position extent = new Position((bounds.maxX - bounds.minX) * 0.5,
                (bounds.maxY - bounds.minY) * 0.5, (bounds.maxZ - bounds.minZ) * 0.5);
            Position obbCenter = WorldCenter(shape, origin, orientation);
            (Position axisX, Position axisY, Position axisZ) = Axes(orientation);
            Position[] obbAxes = { axisX, axisY, axisZ };
            double[] half = { shape.Size.X * 0.5, shape.Size.Y * 0.5, shape.Size.Z * 0.5 };
            Position[] worldAxes = { new Position(1, 0, 0), new Position(0, 1, 0), new Position(0, 0, 1) };
            Position delta = Subtract(obbCenter, boxCenter);

            for (int i = 0; i < 3; i++)
            {
                if (Separated(worldAxes[i], delta, obbAxes, half, extent))
                {
                    return false;
                }
            }

            for (int i = 0; i < 3; i++)
            {
                if (Separated(obbAxes[i], delta, obbAxes, half, extent))
                {
                    return false;
                }
            }

            for (int i = 0; i < 3; i++)
            {
                for (int j = 0; j < 3; j++)
                {
                    Position crossAxis = Cross(worldAxes[i], obbAxes[j]);
                    if (Length(crossAxis) <= 1e-9)
                    {
                        continue;
                    }

                    if (Separated(Scale(crossAxis, 1.0 / Length(crossAxis)), delta, obbAxes, half, extent))
                    {
                        return false;
                    }
                }
            }

            return true;
        }

        /// <summary>独立 L 形平面解析真值：两矩形并集在 XZ 平面、y=0，保留 (1,1) 空洞。</summary>
        public static bool PlanarLContainsPoint(Position point)
        {
            if (Math.Abs(point.Y) > 1e-8)
            {
                return false;
            }

            return InRectangle(point.X, point.Z, 0, 24, 0, 8) || InRectangle(point.X, point.Z, 0, 8, 0, 24);
        }

        /// <summary>独立 L 形实体解析真值：两轴对齐长方体并集，空洞区域严格为假。</summary>
        public static bool SolidLContainsPoint(Position point)
        {
            return InBox(point, 0, 24, 0, 4, 0, 8) || InBox(point, 0, 8, 0, 4, 0, 24);
        }

        /// <summary>独立 L 形闭盒相交真值：轴对齐闭盒与 L 形平面或实体相交等价于区间与两矩形均相交。</summary>
        public static bool LIntersectsBounds(OracleBounds bounds, bool planar)
        {
            if (planar && (bounds.minY > 1e-8 || bounds.maxY < -1e-8))
            {
                return false;
            }

            if (!planar && (bounds.minY > 4 + 1e-8 || bounds.maxY < -1e-8))
            {
                return false;
            }

            return RectanglesOverlap(bounds.minX, bounds.maxX, bounds.minZ, bounds.maxZ, 0, 24, 0, 8)
                || RectanglesOverlap(bounds.minX, bounds.maxX, bounds.minZ, bounds.maxZ, 0, 8, 0, 24);
        }

        public static OracleBounds FromWorldBounds(WorldBounds bounds)
        {
            return new OracleBounds(bounds.MinX, bounds.MinY, bounds.MinZ, bounds.MaxX, bounds.MaxY, bounds.MaxZ);
        }

        public static bool Approx(Position left, Position right)
        {
            return Math.Abs(left.X - right.X) <= 1e-9 && Math.Abs(left.Y - right.Y) <= 1e-9
                && Math.Abs(left.Z - right.Z) <= 1e-9;
        }

        public static bool Approx(OracleBounds expected, WorldBounds actual)
        {
            return Approx(expected, FromWorldBounds(actual));
        }

        public static bool Approx(OracleBounds expected, OracleBounds actual)
        {
            return Math.Abs(expected.minX - actual.minX) <= 1e-8
                && Math.Abs(expected.minY - actual.minY) <= 1e-8
                && Math.Abs(expected.minZ - actual.minZ) <= 1e-8
                && Math.Abs(expected.maxX - actual.maxX) <= 1e-8
                && Math.Abs(expected.maxY - actual.maxY) <= 1e-8
                && Math.Abs(expected.maxZ - actual.maxZ) <= 1e-8;
        }

        private static (Position Start, Position End) CapsuleSegment(
            ShapeConfig shape, Position origin, Rotation orientation)
        {
            Position center = WorldCenter(shape, origin, orientation);
            Position axisY = Rotate(orientation, new Position(0, 1, 0));
            double halfSegment = Math.Max(0, (shape.Height * 0.5) - shape.Radius);
            return (Add(center, Scale(axisY, -halfSegment)), Add(center, Scale(axisY, halfSegment)));
        }

        private static OracleBounds Around(Position center, double extentX, double extentY, double extentZ)
        {
            return new OracleBounds(center.X - extentX, center.Y - extentY, center.Z - extentZ,
                center.X + extentX, center.Y + extentY, center.Z + extentZ);
        }

        private static bool Separated(Position axis, Position delta, Position[] obbAxes,
            double[] half, Position extent)
        {
            double distance = Math.Abs(Dot(delta, axis));
            double radius = 0;
            for (int i = 0; i < 3; i++)
            {
                radius += half[i] * Math.Abs(Dot(obbAxes[i], axis));
            }

            radius += (extent.X * Math.Abs(axis.X)) + (extent.Y * Math.Abs(axis.Y)) + (extent.Z * Math.Abs(axis.Z));
            return distance > radius + 1e-8;
        }

        private static double DistanceSquared(Position left, Position right)
        {
            Position delta = Subtract(left, right);
            return Dot(delta, delta);
        }

        /// <summary>点到闭盒的平方距离。</summary>
        private static double PointBoundsDistanceSquared(Position point, OracleBounds bounds)
        {
            double dx = Math.Max(0, Math.Max(bounds.minX - point.X, point.X - bounds.maxX));
            double dy = Math.Max(0, Math.Max(bounds.minY - point.Y, point.Y - bounds.maxY));
            double dz = Math.Max(0, Math.Max(bounds.minZ - point.Z, point.Z - bounds.maxZ));
            return (dx * dx) + (dy * dy) + (dz * dz);
        }

        /// <summary>独立凸三分搜索求线段到闭盒的最小平方距离（平方距离沿线段为凸函数）。</summary>
        private static double SegmentBoundsDistanceSquared(Position start, Position end, OracleBounds bounds)
        {
            Func<double, double> distanceAt = t =>
            {
                Position point = Add(start, Scale(Subtract(end, start), t));
                return PointBoundsDistanceSquared(point, bounds);
            };
            double low = 0;
            double high = 1;
            for (int iteration = 0; iteration < 180; iteration++)
            {
                double oneThird = low + ((high - low) / 3.0);
                double twoThirds = high - ((high - low) / 3.0);
                if (distanceAt(oneThird) <= distanceAt(twoThirds))
                {
                    high = twoThirds;
                }
                else
                {
                    low = oneThird;
                }
            }

            return Math.Min(distanceAt(low), distanceAt(high));
        }

        private static bool InRectangle(double x, double z, double minX, double maxX, double minZ, double maxZ)
        {
            return x >= minX - 1e-8 && x <= maxX + 1e-8 && z >= minZ - 1e-8 && z <= maxZ + 1e-8;
        }

        private static bool InBox(Position point,
            double minX, double maxX, double minY, double maxY, double minZ, double maxZ)
        {
            return point.X >= minX - 1e-8 && point.X <= maxX + 1e-8
                && point.Y >= minY - 1e-8 && point.Y <= maxY + 1e-8
                && point.Z >= minZ - 1e-8 && point.Z <= maxZ + 1e-8;
        }

        private static bool RectanglesOverlap(double minX, double maxX, double minZ, double maxZ,
            double rectMinX, double rectMaxX, double rectMinZ, double rectMaxZ)
        {
            return minX <= rectMaxX + 1e-8 && maxX >= rectMinX - 1e-8
                && minZ <= rectMaxZ + 1e-8 && maxZ >= rectMinZ - 1e-8;
        }
    }
}
