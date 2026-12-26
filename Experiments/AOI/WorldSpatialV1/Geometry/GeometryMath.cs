using System;
using WorldSpatial.V1.Contracts;

namespace WorldSpatial.V1.Geometry;

/// <summary>几何模块内部共享的有限坐标检查与三维向量运算。</summary>
internal static class GeometryMath
{
    internal static bool IsFinite(Position value)
    {
        return double.IsFinite(value.X) && double.IsFinite(value.Y) && double.IsFinite(value.Z);
    }

    internal static Position Add(Position left, Position right)
    {
        return new Position(left.X + right.X, left.Y + right.Y, left.Z + right.Z);
    }

    internal static Position Subtract(Position left, Position right)
    {
        return new Position(left.X - right.X, left.Y - right.Y, left.Z - right.Z);
    }

    internal static Position Scale(Position value, double factor)
    {
        return new Position(value.X * factor, value.Y * factor, value.Z * factor);
    }

    internal static double Dot(Position left, Position right)
    {
        return left.X * right.X + left.Y * right.Y + left.Z * right.Z;
    }

    internal static Position Cross(Position left, Position right)
    {
        return new Position(
            left.Y * right.Z - left.Z * right.Y,
            left.Z * right.X - left.X * right.Z,
            left.X * right.Y - left.Y * right.X);
    }

    internal static double LengthSquared(Position value)
    {
        return Dot(value, value);
    }

    internal static double DistanceSquared(Position left, Position right)
    {
        double x = left.X - right.X;
        double y = left.Y - right.Y;
        double z = left.Z - right.Z;
        return x * x + y * y + z * z;
    }
}
