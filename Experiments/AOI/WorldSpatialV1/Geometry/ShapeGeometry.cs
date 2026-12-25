using System;
using WorldSpatial.V1.Contracts;
using WorldSpatial.V1.Ports;

namespace WorldSpatial.V1.Geometry;

/// <summary>
/// 形状原语与刚体位姿的纯几何参考计算：校验输入、求世界中心/保守外接标量、精确包含与盒相交。
/// 不访问缓存、不构造 BodyGeometry、不修改任何空间登记。
/// </summary>
public static class ShapeGeometry
{
    private const double Tolerance = 1e-12;

    /// <summary>按契约校验局部形状配置：全部字段有限，所选原语的尺寸约束成立（零尺寸可用于点/面/线）。</summary>
    public static bool IsValidShape(ShapeConfig shape)
    {
        if (!GeometryMath.IsFinite(shape.LocalCenter) || !GeometryMath.IsFinite(shape.Size)
            || !double.IsFinite(shape.Radius) || !double.IsFinite(shape.Height))
        {
            return false;
        }
        switch (shape.Kind)
        {
            case ShapeKind.Box:
                return shape.Size.X >= 0 && shape.Size.Y >= 0 && shape.Size.Z >= 0;
            case ShapeKind.Sphere:
                return shape.Radius >= 0;
            case ShapeKind.Capsule:
                return shape.Radius >= 0 && shape.Height >= 2 * shape.Radius;
            default:
                return false;
        }
    }

    /// <summary>朝向须为有限且长度非零的四元数；计算时内部归一化，零长度与非法值拒绝。</summary>
    public static bool IsValidOrientation(Rotation orientation)
    {
        if (!double.IsFinite(orientation.X) || !double.IsFinite(orientation.Y)
            || !double.IsFinite(orientation.Z) || !double.IsFinite(orientation.W))
        {
            return false;
        }
        double normSquared = orientation.X * orientation.X + orientation.Y * orientation.Y
            + orientation.Z * orientation.Z + orientation.W * orientation.W;
        return double.IsFinite(normSquared) && normSquared > 0;
    }

    /// <summary>校验稳定动态身份：正世界/会话、非负槽与非零世代。</summary>
    public static bool IsValidEntityIdentity(EntityHandle entity)
    {
        return entity.Owner.WorldId > 0 && entity.Owner.SessionId > 0
            && entity.Slot >= 0 && entity.Generation > 0;
    }

    /// <summary>校验权威真实位姿：合法身份、有限位置、有效朝向、非负姿态与形状版本。</summary>
    public static bool IsValidPose(RealPose pose)
    {
        return IsValidEntityIdentity(pose.Owner)
            && GeometryMath.IsFinite(pose.Position)
            && IsValidOrientation(pose.Orientation)
            && pose.PoseVersion >= 0 && pose.ShapeVersion >= 0;
    }

    /// <summary>按真实位置、朝向与局部中心偏移求形状原语的世界中心。</summary>
    public static Position WorldCenter(ShapeConfig shape, Position origin, Rotation orientation)
    {
        ValidateShape(shape);
        ValidatePosition(origin, nameof(origin));
        ValidateOrientation(orientation);
        Rotation normalized = Normalize(orientation);
        return GeometryMath.Add(origin, RotateNormalized(normalized, shape.LocalCenter));
    }

    /// <summary>求真实形状的紧致轴对齐外接边界；旋转会同时改变局部中心与各轴方向。</summary>
    public static WorldBounds ComputeBounds(ShapeConfig shape, Position origin, Rotation orientation)
    {
        ValidateShape(shape);
        ValidatePosition(origin, nameof(origin));
        Rotation normalized;
        Position center;
        // 仅接受位级正零的单位朝向和局部中心，保留原加法对负零的处理。
        if (orientation.W == 1 && (BitConverter.DoubleToInt64Bits(orientation.X)
            | BitConverter.DoubleToInt64Bits(orientation.Y) | BitConverter.DoubleToInt64Bits(orientation.Z)
            | BitConverter.DoubleToInt64Bits(shape.LocalCenter.X) | BitConverter.DoubleToInt64Bits(shape.LocalCenter.Y)
            | BitConverter.DoubleToInt64Bits(shape.LocalCenter.Z)) == 0)
        {
            normalized = orientation;
            center = GeometryMath.Add(origin, default);
        }
        else
        {
            normalized = Normalize(orientation);
            center = GeometryMath.Add(origin, RotateNormalized(normalized, shape.LocalCenter));
        }
        switch (shape.Kind)
        {
            case ShapeKind.Box:
                return ComputeBoxBounds(shape, center, normalized);
            case ShapeKind.Sphere:
                return Around(center, shape.Radius, shape.Radius, shape.Radius);
            case ShapeKind.Capsule:
                return ComputeCapsuleBounds(shape, center, normalized);
            default:
                throw new ArgumentOutOfRangeException(nameof(shape));
        }
    }

    /// <summary>判断有限世界点是否落在真实形状内（闭边界包含）；不依赖外接盒近似。</summary>
    public static bool ContainsPoint(ShapeConfig shape, Position origin, Rotation orientation, Position point)
    {
        ValidateShape(shape);
        ValidatePosition(origin, nameof(origin));
        ValidateOrientation(orientation);
        ValidatePosition(point, nameof(point));
        Rotation normalized = Normalize(orientation);
        Position center = GeometryMath.Add(origin, RotateNormalized(normalized, shape.LocalCenter));
        switch (shape.Kind)
        {
            case ShapeKind.Box:
                return BoxContainsPoint(shape, center, normalized, point);
            case ShapeKind.Sphere:
            {
                double radius = shape.Radius;
                return GeometryMath.DistanceSquared(point, center) <= SquaredLimit(radius);
            }
            case ShapeKind.Capsule:
            {
                Position axisY = RotateNormalized(normalized, new Position(0, 1, 0));
                double halfSegment = Math.Max(0, shape.Height * 0.5 - shape.Radius);
                Position start = GeometryMath.Add(center, GeometryMath.Scale(axisY, -halfSegment));
                Position end = GeometryMath.Add(center, GeometryMath.Scale(axisY, halfSegment));
                return SquaredDistancePointToSegment(point, start, end) <= SquaredLimit(shape.Radius);
            }
            default:
                throw new ArgumentOutOfRangeException(nameof(shape));
        }
    }

    /// <summary>判断真实形状与有效世界闭盒是否相交或贴边；球、胶囊与旋转盒均按真实几何判定。</summary>
    public static bool IntersectsBounds(ShapeConfig shape, Position origin, Rotation orientation, WorldBounds bounds)
    {
        ValidateShape(shape);
        ValidatePosition(origin, nameof(origin));
        ValidateOrientation(orientation);
        bounds.EnsureValid();
        Rotation normalized = Normalize(orientation);
        Position center = GeometryMath.Add(origin, RotateNormalized(normalized, shape.LocalCenter));
        switch (shape.Kind)
        {
            case ShapeKind.Box:
            {
                GetAxesNormalized(normalized, out Position axisX, out Position axisY, out Position axisZ);
                return OrientedBoxIntersectsBounds(
                    center,
                    axisX,
                    axisY,
                    axisZ,
                    shape.Size.X * 0.5,
                    shape.Size.Y * 0.5,
                    shape.Size.Z * 0.5,
                    bounds);
            }
            case ShapeKind.Sphere:
                return SquaredDistancePointToBounds(center, bounds) <= SquaredLimit(shape.Radius);
            case ShapeKind.Capsule:
            {
                Position axisY = RotateNormalized(normalized, new Position(0, 1, 0));
                double halfSegment = Math.Max(0, shape.Height * 0.5 - shape.Radius);
                Position start = GeometryMath.Add(center, GeometryMath.Scale(axisY, -halfSegment));
                Position end = GeometryMath.Add(center, GeometryMath.Scale(axisY, halfSegment));
                return SquaredDistanceSegmentToBounds(start, end, bounds) <= SquaredLimit(shape.Radius);
            }
            default:
                throw new ArgumentOutOfRangeException(nameof(shape));
        }
    }

    internal static void GetAxes(Rotation orientation, out Position axisX, out Position axisY, out Position axisZ)
    {
        ValidateOrientation(orientation);
        GetAxesNormalized(Normalize(orientation), out axisX, out axisY, out axisZ);
    }

    internal static void ValidateShape(ShapeConfig shape)
    {
        if (!IsValidShape(shape))
        {
            throw new ArgumentOutOfRangeException(nameof(shape));
        }
    }

    internal static void ValidateOrientation(Rotation orientation)
    {
        if (!IsValidOrientation(orientation))
        {
            throw new ArgumentOutOfRangeException(nameof(orientation));
        }
    }

    internal static void ValidatePosition(Position point, string parameterName)
    {
        if (!GeometryMath.IsFinite(point))
        {
            throw new ArgumentOutOfRangeException(parameterName);
        }
    }

    private static Rotation Normalize(Rotation orientation)
    {
        double x = orientation.X;
        double y = orientation.Y;
        double z = orientation.Z;
        double w = orientation.W;
        double normSquared = x * x + y * y + z * z + w * w;
        if (!double.IsFinite(normSquared) || normSquared <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(orientation));
        }
        double inverse = 1.0 / Math.Sqrt(normSquared);
        return new Rotation(x * inverse, y * inverse, z * inverse, w * inverse);
    }

    private static Position RotateNormalized(Rotation orientation, Position vector)
    {
        double x = orientation.X;
        double y = orientation.Y;
        double z = orientation.Z;
        double w = orientation.W;
        double xx = x * x;
        double yy = y * y;
        double zz = z * z;
        double xy = x * y;
        double xz = x * z;
        double yz = y * z;
        double wx = w * x;
        double wy = w * y;
        double wz = w * z;
        double vx = vector.X;
        double vy = vector.Y;
        double vz = vector.Z;
        return new Position(
            (1 - 2 * (yy + zz)) * vx + 2 * (xy - wz) * vy + 2 * (xz + wy) * vz,
            2 * (xy + wz) * vx + (1 - 2 * (xx + zz)) * vy + 2 * (yz - wx) * vz,
            2 * (xz - wy) * vx + 2 * (yz + wx) * vy + (1 - 2 * (xx + yy)) * vz);
    }

    private static void GetAxesNormalized(
        Rotation orientation,
        out Position axisX,
        out Position axisY,
        out Position axisZ)
    {
        axisX = RotateNormalized(orientation, new Position(1, 0, 0));
        axisY = RotateNormalized(orientation, new Position(0, 1, 0));
        axisZ = RotateNormalized(orientation, new Position(0, 0, 1));
    }

    private static WorldBounds ComputeBoxBounds(ShapeConfig shape, Position center, Rotation normalized)
    {
        double halfX = shape.Size.X * 0.5;
        double halfY = shape.Size.Y * 0.5;
        double halfZ = shape.Size.Z * 0.5;
        // 严格单位朝向的投影恰为半尺寸。零尺寸及下溢到零的半尺寸仍按原式处理。
        if (normalized.X == 0 && normalized.Y == 0 && normalized.Z == 0 && normalized.W == 1
            && halfX > 0 && halfY > 0 && halfZ > 0)
        {
            return Around(center, halfX, halfY, halfZ);
        }
        GetAxesNormalized(normalized, out Position axisX, out Position axisY, out Position axisZ);
        double extentX = Math.Abs(axisX.X) * halfX + Math.Abs(axisY.X) * halfY + Math.Abs(axisZ.X) * halfZ;
        double extentY = Math.Abs(axisX.Y) * halfX + Math.Abs(axisY.Y) * halfY + Math.Abs(axisZ.Y) * halfZ;
        double extentZ = Math.Abs(axisX.Z) * halfX + Math.Abs(axisY.Z) * halfY + Math.Abs(axisZ.Z) * halfZ;
        return Around(center, extentX, extentY, extentZ);
    }

    private static WorldBounds ComputeCapsuleBounds(ShapeConfig shape, Position center, Rotation normalized)
    {
        Position axisY = RotateNormalized(normalized, new Position(0, 1, 0));
        double halfSegment = Math.Max(0, shape.Height * 0.5 - shape.Radius);
        Position start = GeometryMath.Add(center, GeometryMath.Scale(axisY, -halfSegment));
        Position end = GeometryMath.Add(center, GeometryMath.Scale(axisY, halfSegment));
        double radius = shape.Radius;
        return new WorldBounds(
            Math.Min(start.X, end.X) - radius,
            Math.Min(start.Y, end.Y) - radius,
            Math.Min(start.Z, end.Z) - radius,
            Math.Max(start.X, end.X) + radius,
            Math.Max(start.Y, end.Y) + radius,
            Math.Max(start.Z, end.Z) + radius);
    }

    private static WorldBounds Around(Position center, double extentX, double extentY, double extentZ)
    {
        return new WorldBounds(
            center.X - extentX,
            center.Y - extentY,
            center.Z - extentZ,
            center.X + extentX,
            center.Y + extentY,
            center.Z + extentZ);
    }

    private static bool BoxContainsPoint(ShapeConfig shape, Position center, Rotation normalized, Position point)
    {
        GetAxesNormalized(normalized, out Position axisX, out Position axisY, out Position axisZ);
        Position delta = GeometryMath.Subtract(point, center);
        double localX = GeometryMath.Dot(delta, axisX);
        double localY = GeometryMath.Dot(delta, axisY);
        double localZ = GeometryMath.Dot(delta, axisZ);
        return Math.Abs(localX) <= shape.Size.X * 0.5 + Tolerance
            && Math.Abs(localY) <= shape.Size.Y * 0.5 + Tolerance
            && Math.Abs(localZ) <= shape.Size.Z * 0.5 + Tolerance;
    }

    private static bool OrientedBoxIntersectsBounds(
        Position center,
        Position axisX,
        Position axisY,
        Position axisZ,
        double halfX,
        double halfY,
        double halfZ,
        WorldBounds bounds)
    {
        Position boxCenter = new Position(
            (bounds.MinX + bounds.MaxX) * 0.5,
            (bounds.MinY + bounds.MaxY) * 0.5,
            (bounds.MinZ + bounds.MaxZ) * 0.5);
        double extentX = (bounds.MaxX - bounds.MinX) * 0.5;
        double extentY = (bounds.MaxY - bounds.MinY) * 0.5;
        double extentZ = (bounds.MaxZ - bounds.MinZ) * 0.5;
        Position delta = GeometryMath.Subtract(center, boxCenter);
        Position worldX = new Position(1, 0, 0);
        Position worldY = new Position(0, 1, 0);
        Position worldZ = new Position(0, 0, 1);
        if (SeparatedOnAxis(worldX, delta, axisX, axisY, axisZ, halfX, halfY, halfZ, extentX, extentY, extentZ)
            || SeparatedOnAxis(worldY, delta, axisX, axisY, axisZ, halfX, halfY, halfZ, extentX, extentY, extentZ)
            || SeparatedOnAxis(worldZ, delta, axisX, axisY, axisZ, halfX, halfY, halfZ, extentX, extentY, extentZ)
            || SeparatedOnAxis(axisX, delta, axisX, axisY, axisZ, halfX, halfY, halfZ, extentX, extentY, extentZ)
            || SeparatedOnAxis(axisY, delta, axisX, axisY, axisZ, halfX, halfY, halfZ, extentX, extentY, extentZ)
            || SeparatedOnAxis(axisZ, delta, axisX, axisY, axisZ, halfX, halfY, halfZ, extentX, extentY, extentZ))
        {
            return false;
        }
        if (SeparatedOnCrossAxes(worldX, axisX, axisY, axisZ, halfX, halfY, halfZ, delta, extentX, extentY, extentZ)
            || SeparatedOnCrossAxes(worldY, axisX, axisY, axisZ, halfX, halfY, halfZ, delta, extentX, extentY, extentZ)
            || SeparatedOnCrossAxes(worldZ, axisX, axisY, axisZ, halfX, halfY, halfZ, delta, extentX, extentY, extentZ))
        {
            return false;
        }
        return true;
    }

    private static bool SeparatedOnAxis(
        Position axis,
        Position delta,
        Position obbAxisX,
        Position obbAxisY,
        Position obbAxisZ,
        double halfX,
        double halfY,
        double halfZ,
        double extentX,
        double extentY,
        double extentZ)
    {
        double distance = Math.Abs(GeometryMath.Dot(delta, axis));
        double obbRadius = halfX * Math.Abs(GeometryMath.Dot(obbAxisX, axis))
            + halfY * Math.Abs(GeometryMath.Dot(obbAxisY, axis))
            + halfZ * Math.Abs(GeometryMath.Dot(obbAxisZ, axis));
        double boxRadius = extentX * Math.Abs(axis.X)
            + extentY * Math.Abs(axis.Y)
            + extentZ * Math.Abs(axis.Z);
        double radius = obbRadius + boxRadius;
        return distance > radius + Tolerance * Math.Max(1.0, distance + radius);
    }

    private static bool SeparatedOnCrossAxes(
        Position worldAxis,
        Position axisX,
        Position axisY,
        Position axisZ,
        double halfX,
        double halfY,
        double halfZ,
        Position delta,
        double extentX,
        double extentY,
        double extentZ)
    {
        return SeparatedOnCrossAxis(worldAxis, axisX, halfX, axisY, halfY, axisZ, halfZ, delta, extentX, extentY, extentZ)
            || SeparatedOnCrossAxis(worldAxis, axisY, halfY, axisZ, halfZ, axisX, halfX, delta, extentX, extentY, extentZ)
            || SeparatedOnCrossAxis(worldAxis, axisZ, halfZ, axisX, halfX, axisY, halfY, delta, extentX, extentY, extentZ);
    }

    private static bool SeparatedOnCrossAxis(
        Position worldAxis,
        Position firstObbAxis,
        double firstHalf,
        Position secondObbAxis,
        double secondHalf,
        Position thirdObbAxis,
        double thirdHalf,
        Position delta,
        double extentX,
        double extentY,
        double extentZ)
    {
        Position axis = GeometryMath.Cross(firstObbAxis, worldAxis);
        double axisLengthSquared = GeometryMath.LengthSquared(axis);
        if (axisLengthSquared <= Tolerance * Tolerance)
        {
            return false;
        }
        double distance = Math.Abs(GeometryMath.Dot(delta, axis));
        double obbRadius = firstHalf * Math.Abs(GeometryMath.Dot(firstObbAxis, axis))
            + secondHalf * Math.Abs(GeometryMath.Dot(secondObbAxis, axis))
            + thirdHalf * Math.Abs(GeometryMath.Dot(thirdObbAxis, axis));
        double boxRadius = extentX * Math.Abs(axis.X)
            + extentY * Math.Abs(axis.Y)
            + extentZ * Math.Abs(axis.Z);
        double radius = obbRadius + boxRadius;
        return distance > radius + Tolerance * Math.Max(1.0, distance + radius);
    }

    private static double SquaredLimit(double radius)
    {
        double squared = radius * radius;
        return squared + Tolerance * Math.Max(1.0, squared);
    }

    private static double SquaredDistancePointToBounds(Position point, WorldBounds bounds)
    {
        double dx = 0;
        double dy = 0;
        double dz = 0;
        if (point.X < bounds.MinX)
        {
            dx = bounds.MinX - point.X;
        }
        else if (point.X > bounds.MaxX)
        {
            dx = point.X - bounds.MaxX;
        }
        if (point.Y < bounds.MinY)
        {
            dy = bounds.MinY - point.Y;
        }
        else if (point.Y > bounds.MaxY)
        {
            dy = point.Y - bounds.MaxY;
        }
        if (point.Z < bounds.MinZ)
        {
            dz = bounds.MinZ - point.Z;
        }
        else if (point.Z > bounds.MaxZ)
        {
            dz = point.Z - bounds.MaxZ;
        }
        return dx * dx + dy * dy + dz * dz;
    }

    private static double SquaredDistancePointToSegment(Position point, Position start, Position end)
    {
        Position segment = GeometryMath.Subtract(end, start);
        double lengthSquared = GeometryMath.LengthSquared(segment);
        if (lengthSquared <= 0)
        {
            return GeometryMath.DistanceSquared(point, start);
        }
        double t = GeometryMath.Dot(GeometryMath.Subtract(point, start), segment) / lengthSquared;
        if (t < 0)
        {
            t = 0;
        }
        else if (t > 1)
        {
            t = 1;
        }
        Position closest = GeometryMath.Add(start, GeometryMath.Scale(segment, t));
        return GeometryMath.DistanceSquared(point, closest);
    }

    private static double SquaredDistanceSegmentToBounds(Position start, Position end, WorldBounds bounds)
    {
        Position segment = GeometryMath.Subtract(end, start);
        if (GeometryMath.LengthSquared(segment) <= 0)
        {
            return SquaredDistancePointToBounds(start, bounds);
        }
        Span<double> breaks = stackalloc double[8];
        int count = 0;
        breaks[count++] = 0;
        breaks[count++] = 1;
        AddBreakpoints(breaks, ref count, start.X, segment.X, bounds.MinX, bounds.MaxX);
        AddBreakpoints(breaks, ref count, start.Y, segment.Y, bounds.MinY, bounds.MaxY);
        AddBreakpoints(breaks, ref count, start.Z, segment.Z, bounds.MinZ, bounds.MaxZ);
        SortBreakpoints(breaks, count);
        double best = double.PositiveInfinity;
        for (int i = 0; i + 1 < count; i++)
        {
            double t0 = breaks[i];
            double t1 = breaks[i + 1];
            Position point0 = new Position(
                start.X + segment.X * t0,
                start.Y + segment.Y * t0,
                start.Z + segment.Z * t0);
            Position point1 = new Position(
                start.X + segment.X * t1,
                start.Y + segment.Y * t1,
                start.Z + segment.Z * t1);
            double candidate0 = SquaredDistancePointToBounds(point0, bounds);
            if (candidate0 < best)
            {
                best = candidate0;
            }
            double candidate1 = SquaredDistancePointToBounds(point1, bounds);
            if (candidate1 < best)
            {
                best = candidate1;
            }
            double middle = (t0 + t1) * 0.5;
            double quadratic = 0;
            double linear = 0;
            AccumulateOutsideAxis(start.X, segment.X, bounds.MinX, bounds.MaxX, middle, ref quadratic, ref linear);
            AccumulateOutsideAxis(start.Y, segment.Y, bounds.MinY, bounds.MaxY, middle, ref quadratic, ref linear);
            AccumulateOutsideAxis(start.Z, segment.Z, bounds.MinZ, bounds.MaxZ, middle, ref quadratic, ref linear);
            if (quadratic > 0)
            {
                double tStar = -linear / quadratic;
                if (tStar < t0)
                {
                    tStar = t0;
                }
                else if (tStar > t1)
                {
                    tStar = t1;
                }
                Position pointStar = new Position(
                    start.X + segment.X * tStar,
                    start.Y + segment.Y * tStar,
                    start.Z + segment.Z * tStar);
                double candidateStar = SquaredDistancePointToBounds(pointStar, bounds);
                if (candidateStar < best)
                {
                    best = candidateStar;
                }
            }
        }
        return best;
    }

    private static void AddBreakpoints(
        Span<double> breaks,
        ref int count,
        double origin,
        double direction,
        double minimum,
        double maximum)
    {
        if (direction == 0)
        {
            return;
        }
        double first = (minimum - origin) / direction;
        if (first > 0 && first < 1)
        {
            breaks[count++] = first;
        }
        double second = (maximum - origin) / direction;
        if (second > 0 && second < 1)
        {
            breaks[count++] = second;
        }
    }

    private static void SortBreakpoints(Span<double> breaks, int count)
    {
        for (int i = 1; i < count; i++)
        {
            double value = breaks[i];
            int j = i - 1;
            while (j >= 0 && breaks[j] > value)
            {
                breaks[j + 1] = breaks[j];
                j--;
            }
            breaks[j + 1] = value;
        }
    }

    private static void AccumulateOutsideAxis(
        double origin,
        double direction,
        double minimum,
        double maximum,
        double middle,
        ref double quadratic,
        ref double linear)
    {
        double position = origin + direction * middle;
        double bound;
        if (position < minimum)
        {
            bound = minimum;
        }
        else if (position > maximum)
        {
            bound = maximum;
        }
        else
        {
            return;
        }
        double offset = origin - bound;
        quadratic += direction * direction;
        linear += direction * offset;
    }
}
