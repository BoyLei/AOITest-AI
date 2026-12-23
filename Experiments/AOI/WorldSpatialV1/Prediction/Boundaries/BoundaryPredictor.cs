using System;
using System.Collections.Generic;
using WorldSpatial.V1.Contracts;
using WorldSpatial.V1.Ports;

namespace WorldSpatial.V1.Prediction.Boundaries;

/// <summary>临时扫掠盒 P 与最早复查时刻的纯函数计算；只读取本次请求，不改写旧登记、不缓存预测，不能证明时返回保守的立即复查结果。</summary>
public static class BoundaryPredictor
{
    private const double OrientationUnitTolerance = 1e-3;
    private const double EventGroupRelative = 1e-10;

    /// <summary>
    /// 由可信连续直线轨迹、完整实体形状、旧登记覆盖和世界/区域期限计算临时扫掠盒 P 与最早复查时刻。
    /// 仅 GuaranteedLinear 且计划未过期时可证明；当前完整形状须完全落在旧登记覆盖内。
    /// 返回的 NextCheckTick 不晚于最早触边、最严格适用期限、计划余期和既有未到期预约的最早者；
    /// P 只在本次结果中成立，不写入正式登记；不能证明时 Sweep 为默认值且 NextCheckTick 等于 NowTick。
    /// </summary>
    public static BoundaryResult Predict(BoundaryRequest request)
    {
        if (!IsStructurallyValid(request))
        {
            return Fail(request, BoundaryFailure.InvalidInput);
        }

        if (request.Plan.Trust != MotionTrust.GuaranteedLinear)
        {
            return Fail(request, BoundaryFailure.UntrustedMotion);
        }

        if (request.Plan.ValidUntilTick <= request.NowTick)
        {
            return Fail(request, BoundaryFailure.PlanExpired);
        }

        long strictestRegion = request.Regions.StrictestTicks;
        if (request.WorldLimitTicks == 0 || strictestRegion == 0)
        {
            return Fail(request, BoundaryFailure.DeadlineElapsed);
        }

        if (request.ExistingNextCheckTick.HasValue && request.ExistingNextCheckTick.Value <= request.NowTick)
        {
            return Fail(request, BoundaryFailure.DeadlineElapsed);
        }

        if (request.RegisteredCells == null || request.RegisteredCells.Count == 0)
        {
            return Fail(request, BoundaryFailure.UncoveredPose);
        }

        if (!TryComputeShapeBounds(request, out SweepBounds shapeBounds, out BoundaryFailure geometryFailure))
        {
            return Fail(request, geometryFailure);
        }

        long planRemaining = request.Plan.ValidUntilTick - request.NowTick;
        long capTicks = Math.Min(request.WorldLimitTicks, Math.Min(strictestRegion, planRemaining));
        if (capTicks <= 0)
        {
            return Fail(request, BoundaryFailure.DeadlineElapsed);
        }

        if (!TryComputeEdgeSeconds(request, shapeBounds, capTicks, out double edgeSeconds, out BoundaryFailure edgeFailure))
        {
            return Fail(request, edgeFailure);
        }

        long horizonTicks = Math.Min(capTicks, FloorTicks(edgeSeconds * request.TicksPerSecond));
        if (request.ExistingNextCheckTick.HasValue)
        {
            horizonTicks = Math.Min(horizonTicks, request.ExistingNextCheckTick.Value - request.NowTick);
        }

        if (horizonTicks > long.MaxValue - request.NowTick)
        {
            return Fail(request, BoundaryFailure.OutOfRange);
        }

        long nextCheckTick = request.NowTick + horizonTicks;
        double seconds = (double)horizonTicks / request.TicksPerSecond;
        SweepBounds sweep = ExtendSweep(shapeBounds, request.Plan.VelocityPerSecond, seconds);
        if (!sweep.IsValid)
        {
            return Fail(request, BoundaryFailure.OutOfRange);
        }

        return new BoundaryResult(
            BoundaryOutcome.Proven,
            BoundaryFailure.None,
            sweep,
            request.NowTick,
            nextCheckTick,
            horizonTicks);
    }

    /// <summary>检查请求中与网格和形状无关的数值与配置是否处于可计算域；不改变调用方集合。</summary>
    private static bool IsStructurallyValid(BoundaryRequest request)
    {
        if (request.NowTick < 0 || request.TicksPerSecond <= 0)
        {
            return false;
        }

        if (!double.IsFinite(request.CellWidth) || request.CellWidth <= 0)
        {
            return false;
        }

        if (!IsFinite(request.Position) || !IsUnitRotation(request.Orientation))
        {
            return false;
        }

        if (!IsValidShape(request.Shape) || !IsFinite(request.Plan.VelocityPerSecond))
        {
            return false;
        }

        if (request.WorldLimitTicks < 0)
        {
            return false;
        }

        RegionLimits regions = request.Regions;
        if (regions.VisibleTicks < 0 || regions.PreloadTicks < 0 || regions.ExternalTicks < 0)
        {
            return false;
        }

        if (request.ExistingNextCheckTick.HasValue && request.ExistingNextCheckTick.Value < 0)
        {
            return false;
        }

        return true;
    }

    private static bool IsFinite(Position value)
    {
        return double.IsFinite(value.X) && double.IsFinite(value.Y) && double.IsFinite(value.Z);
    }

    private static bool IsUnitRotation(Rotation rotation)
    {
        if (!double.IsFinite(rotation.X) || !double.IsFinite(rotation.Y) ||
            !double.IsFinite(rotation.Z) || !double.IsFinite(rotation.W))
        {
            return false;
        }

        double normSquared =
            rotation.X * rotation.X + rotation.Y * rotation.Y +
            rotation.Z * rotation.Z + rotation.W * rotation.W;
        if (!double.IsFinite(normSquared) || normSquared <= 0)
        {
            return false;
        }

        return Math.Abs(Math.Sqrt(normSquared) - 1.0) <= OrientationUnitTolerance;
    }

    private static bool IsValidShape(ShapeConfig shape)
    {
        if (!IsFinite(shape.LocalCenter))
        {
            return false;
        }

        switch (shape.Kind)
        {
            case ShapeKind.Box:
            {
                return IsFinite(shape.Size) &&
                    shape.Size.X >= 0 && shape.Size.Y >= 0 && shape.Size.Z >= 0;
            }
            case ShapeKind.Sphere:
            {
                return double.IsFinite(shape.Radius) && shape.Radius > 0;
            }
            case ShapeKind.Capsule:
            {
                return double.IsFinite(shape.Radius) && shape.Radius > 0 &&
                    double.IsFinite(shape.Height) && shape.Height >= 2.0 * shape.Radius;
            }
            default:
            {
                return false;
            }
        }
    }

    /// <summary>计算实体完整形状在当前姿态下的世界轴对齐包围范围；旋转、局部中心与尺寸都参与。</summary>
    private static bool TryComputeShapeBounds(BoundaryRequest request, out SweepBounds bounds, out BoundaryFailure failure)
    {
        bounds = default;
        failure = BoundaryFailure.None;

        Rotation rotation = request.Orientation;
        double norm = Math.Sqrt(
            rotation.X * rotation.X + rotation.Y * rotation.Y +
            rotation.Z * rotation.Z + rotation.W * rotation.W);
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

        double m00 = 1.0 - 2.0 * (yy + zz);
        double m01 = 2.0 * (xy - wz);
        double m02 = 2.0 * (xz + wy);
        double m10 = 2.0 * (xy + wz);
        double m11 = 1.0 - 2.0 * (xx + zz);
        double m12 = 2.0 * (yz - wx);
        double m20 = 2.0 * (xz - wy);
        double m21 = 2.0 * (yz + wx);
        double m22 = 1.0 - 2.0 * (xx + yy);

        Position local = request.Shape.LocalCenter;
        double centerX = request.Position.X + m00 * local.X + m01 * local.Y + m02 * local.Z;
        double centerY = request.Position.Y + m10 * local.X + m11 * local.Y + m12 * local.Z;
        double centerZ = request.Position.Z + m20 * local.X + m21 * local.Y + m22 * local.Z;

        double ex;
        double ey;
        double ez;
        switch (request.Shape.Kind)
        {
            case ShapeKind.Box:
            {
                double hx = request.Shape.Size.X * 0.5;
                double hy = request.Shape.Size.Y * 0.5;
                double hz = request.Shape.Size.Z * 0.5;
                ex = Math.Abs(m00) * hx + Math.Abs(m01) * hy + Math.Abs(m02) * hz;
                ey = Math.Abs(m10) * hx + Math.Abs(m11) * hy + Math.Abs(m12) * hz;
                ez = Math.Abs(m20) * hx + Math.Abs(m21) * hy + Math.Abs(m22) * hz;
                break;
            }
            case ShapeKind.Sphere:
            {
                ex = request.Shape.Radius;
                ey = request.Shape.Radius;
                ez = request.Shape.Radius;
                break;
            }
            case ShapeKind.Capsule:
            {
                double halfSegment = request.Shape.Height * 0.5 - request.Shape.Radius;
                ex = Math.Abs(m01) * halfSegment + request.Shape.Radius;
                ey = Math.Abs(m11) * halfSegment + request.Shape.Radius;
                ez = Math.Abs(m21) * halfSegment + request.Shape.Radius;
                break;
            }
            default:
            {
                failure = BoundaryFailure.InvalidInput;
                return false;
            }
        }

        bounds = new SweepBounds(
            centerX - ex, centerY - ey, centerZ - ez,
            centerX + ex, centerY + ey, centerZ + ez);
        if (!bounds.IsValid)
        {
            failure = BoundaryFailure.OutOfRange;
            return false;
        }

        return true;
    }

    /// <summary>
    /// 先确认当前完整形状占用的连续格全部在旧登记覆盖内，再用逐格边界事件求最早离开覆盖的连续秒数。
    /// 格按 floor 闭区间规则占用；有洞或对角切入都按真实新进入的格检查，不能用外接矩形替代。
    /// </summary>
    private static bool TryComputeEdgeSeconds(
        BoundaryRequest request,
        SweepBounds shape,
        long capTicks,
        out double edgeSeconds,
        out BoundaryFailure failure)
    {
        edgeSeconds = double.PositiveInfinity;
        failure = BoundaryFailure.None;

        IReadOnlySet<BakedCell> registered = request.RegisteredCells!;
        double width = request.CellWidth;
        if (!TryCell(shape.MinX, width, out int x0) || !TryCell(shape.MaxX, width, out int x1) ||
            !TryCell(shape.MinZ, width, out int z0) || !TryCell(shape.MaxZ, width, out int z1))
        {
            failure = BoundaryFailure.OutOfRange;
            return false;
        }

        long spanX = (long)x1 - x0 + 1;
        long spanZ = (long)z1 - z0 + 1;
        if (spanX <= 0 || spanZ <= 0)
        {
            failure = BoundaryFailure.OutOfRange;
            return false;
        }

        if (spanX > registered.Count || spanZ > registered.Count || spanX > (long)registered.Count / spanZ)
        {
            failure = BoundaryFailure.UncoveredPose;
            return false;
        }

        for (long cellX = x0; cellX <= x1; cellX++)
        {
            for (long cellZ = z0; cellZ <= z1; cellZ++)
            {
                if (!registered.Contains(new BakedCell((int)cellX, (int)cellZ)))
                {
                    failure = BoundaryFailure.UncoveredPose;
                    return false;
                }
            }
        }

        double vx = request.Plan.VelocityPerSecond.X;
        double vz = request.Plan.VelocityPerSecond.Z;
        if (vx == 0 && vz == 0)
        {
            return true;
        }

        double capSeconds = (double)capTicks / request.TicksPerSecond;
        int curX0 = x0;
        int curX1 = x1;
        int curZ0 = z0;
        int curZ1 = z1;
        long stepBudget = 4L * registered.Count + 16;
        for (long step = 0; step < stepBudget; step++)
        {
            double txMin = double.PositiveInfinity;
            double txMax = double.PositiveInfinity;
            double tzMin = double.PositiveInfinity;
            double tzMax = double.PositiveInfinity;
            if (vx > 0)
            {
                txMin = (((double)curX0 + 1.0) * width - shape.MinX) / vx;
                txMax = (((double)curX1 + 1.0) * width - shape.MaxX) / vx;
            }
            else if (vx < 0)
            {
                txMin = ((double)curX0 * width - shape.MinX) / vx;
                txMax = ((double)curX1 * width - shape.MaxX) / vx;
            }

            if (vz > 0)
            {
                tzMin = (((double)curZ0 + 1.0) * width - shape.MinZ) / vz;
                tzMax = (((double)curZ1 + 1.0) * width - shape.MaxZ) / vz;
            }
            else if (vz < 0)
            {
                tzMin = ((double)curZ0 * width - shape.MinZ) / vz;
                tzMax = ((double)curZ1 * width - shape.MaxZ) / vz;
            }

            double nextTime = Math.Min(Math.Min(txMin, txMax), Math.Min(tzMin, tzMax));
            if (double.IsNaN(nextTime))
            {
                failure = BoundaryFailure.OutOfRange;
                return false;
            }

            if (nextTime > capSeconds)
            {
                return true;
            }

            if (nextTime < 0)
            {
                if (nextTime < -1e-9)
                {
                    failure = BoundaryFailure.OutOfRange;
                    return false;
                }

                nextTime = 0;
            }

            double tolerance = EventGroupRelative * Math.Max(1e-12, Math.Abs(nextTime));
            bool moveXMin = txMin <= nextTime + tolerance;
            bool moveXMax = txMax <= nextTime + tolerance;
            bool moveZMin = tzMin <= nextTime + tolerance;
            bool moveZMax = tzMax <= nextTime + tolerance;

            long nx0 = curX0;
            long nx1 = curX1;
            long nz0 = curZ0;
            long nz1 = curZ1;
            if (moveXMin)
            {
                nx0 += vx > 0 ? 1 : -1;
            }

            if (moveXMax)
            {
                nx1 += vx > 0 ? 1 : -1;
            }

            if (moveZMin)
            {
                nz0 += vz > 0 ? 1 : -1;
            }

            if (moveZMax)
            {
                nz1 += vz > 0 ? 1 : -1;
            }

            if (nx0 < int.MinValue || nx0 > int.MaxValue || nx1 < int.MinValue || nx1 > int.MaxValue ||
                nz0 < int.MinValue || nz0 > int.MaxValue || nz1 < int.MinValue || nz1 > int.MaxValue ||
                nx0 > nx1 || nz0 > nz1)
            {
                failure = BoundaryFailure.OutOfRange;
                return false;
            }

            for (long cellX = nx0; cellX <= nx1; cellX++)
            {
                for (long cellZ = nz0; cellZ <= nz1; cellZ++)
                {
                    bool wasOccupied =
                        cellX >= curX0 && cellX <= curX1 && cellZ >= curZ0 && cellZ <= curZ1;
                    if (wasOccupied)
                    {
                        continue;
                    }

                    if (!registered.Contains(new BakedCell((int)cellX, (int)cellZ)))
                    {
                        edgeSeconds = nextTime;
                        return true;
                    }
                }
            }

            curX0 = (int)nx0;
            curX1 = (int)nx1;
            curZ0 = (int)nz0;
            curZ1 = (int)nz1;
        }

        failure = BoundaryFailure.OutOfRange;
        return false;
    }

    private static bool TryCell(double value, double width, out int cell)
    {
        try
        {
            cell = WorldConventions.PointCell(value, width);
            return true;
        }
        catch (ArgumentOutOfRangeException)
        {
            cell = 0;
            return false;
        }
    }

    /// <summary>把连续边界 tick 数严格向较早的可执行整数 tick 取整，不向上吸收接近整数的边界。</summary>
    private static long FloorTicks(double value)
    {
        if (!double.IsFinite(value) || value >= 4.0e18)
        {
            return long.MaxValue;
        }

        if (value <= 0)
        {
            return 0;
        }

        return (long)Math.Floor(value);
    }

    private static SweepBounds ExtendSweep(SweepBounds shape, Position velocity, double seconds)
    {
        double dx = velocity.X * seconds;
        double dy = velocity.Y * seconds;
        double dz = velocity.Z * seconds;
        return new SweepBounds(
            Math.Min(shape.MinX, shape.MinX + dx),
            Math.Min(shape.MinY, shape.MinY + dy),
            Math.Min(shape.MinZ, shape.MinZ + dz),
            Math.Max(shape.MaxX, shape.MaxX + dx),
            Math.Max(shape.MaxY, shape.MaxY + dy),
            Math.Max(shape.MaxZ, shape.MaxZ + dz));
    }

    private static BoundaryResult Fail(BoundaryRequest request, BoundaryFailure failure)
    {
        return new BoundaryResult(
            BoundaryOutcome.Unprovable,
            failure,
            default,
            request.NowTick,
            request.NowTick,
            0);
    }
}
