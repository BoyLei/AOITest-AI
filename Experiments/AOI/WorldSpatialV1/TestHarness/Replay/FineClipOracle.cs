using System;
using WorldSpatial.V1.Contracts;

namespace WorldSpatial.V1.TestHarness.Replay;

/// <summary>精裁剪独立几何 oracle；只算形状与可见矩形的真实 XZ 相交，不读写粗区带。</summary>
public static class FineClipOracle
{
    /// <summary>盒按真实矩形、球与竖直胶囊按 XZ 圆投影；贴边按闭区间算相交。</summary>
    public static bool IntersectsVisible(Position position, ShapeConfig shape, ViewRect visible)
    {
        if (!ReplayValidation.IsFinite(position) || !ReplayValidation.IsFinite(shape.Radius) ||
            !ReplayValidation.IsFinite(shape.LocalCenter) || !ReplayValidation.IsFinite(shape.Size))
        {
            throw new ArgumentOutOfRangeException(nameof(position), "geometry inputs must be finite");
        }

        if (!ReplayValidation.IsFinite(visible.MinX) || !ReplayValidation.IsFinite(visible.MinZ) ||
            !ReplayValidation.IsFinite(visible.MaxX) || !ReplayValidation.IsFinite(visible.MaxZ) ||
            visible.MinX > visible.MaxX || visible.MinZ > visible.MaxZ)
        {
            throw new ArgumentOutOfRangeException(nameof(visible), "visible rect must be finite and ordered");
        }

        double centerX = position.X + shape.LocalCenter.X;
        double centerZ = position.Z + shape.LocalCenter.Z;
        switch (shape.Kind)
        {
            case ShapeKind.Box:
            {
                double halfX = shape.Size.X * 0.5;
                double halfZ = shape.Size.Z * 0.5;
                return centerX + halfX >= visible.MinX && centerX - halfX <= visible.MaxX &&
                    centerZ + halfZ >= visible.MinZ && centerZ - halfZ <= visible.MaxZ;
            }

            case ShapeKind.Sphere:
            case ShapeKind.Capsule:
            {
                double radius = shape.Radius;
                double nearestX = Math.Clamp(centerX, visible.MinX, visible.MaxX);
                double nearestZ = Math.Clamp(centerZ, visible.MinZ, visible.MaxZ);
                double dx = centerX - nearestX;
                double dz = centerZ - nearestZ;
                return dx * dx + dz * dz <= radius * radius;
            }

            default:
                throw new ArgumentOutOfRangeException(nameof(shape), "shape kind is not supported");
        }
    }
}
