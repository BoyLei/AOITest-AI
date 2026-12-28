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

        if (!request.RegisteredCells.HasValue || request.RegisteredCells.GetValueOrDefault().Count == 0)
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

        if (!TryComputeEdgeTicks(request, shapeBounds, capTicks, out long edgeTickLimit, out BoundaryFailure edgeFailure))
        {
            return Fail(request, edgeFailure);
        }

        long horizonTicks = Math.Min(capTicks, edgeTickLimit);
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
    /// 先确认当前完整形状占用的连续格全部在旧登记覆盖内，再用逐格边界事件求最早安全整数 tick。
    /// 格按 floor 闭区间规则占用；同刻闭态和事后态分别验证，近异时不能提前吞掉事件。
    /// </summary>
    private static bool TryComputeEdgeTicks(
        BoundaryRequest request,
        SweepBounds shape,
        long capTicks,
        out long edgeTickLimit,
        out BoundaryFailure failure)
    {
        edgeTickLimit = long.MaxValue;
        failure = BoundaryFailure.None;

        RegisteredCellView registered = request.RegisteredCells.GetValueOrDefault();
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
        CellRect current = new CellRect(x0, x1, z0, z1);
        int stepX = vx > 0 ? 1 : -1;
        int stepZ = vz > 0 ? 1 : -1;
        int positiveMask = (vx > 0 ? 3 : 0) | (vz > 0 ? 12 : 0);
        Span<Crossing> events = stackalloc Crossing[4];
        Span<ExactCrossing> exact = stackalloc ExactCrossing[4];
        long stepBudget = 4L * registered.Count + 16;
        for (long step = 0; step < stepBudget; step++)
        {
            events[0] = Crossing.ForCell(current.X0, shape.MinX, vx, width);
            events[1] = Crossing.ForCell(current.X1, shape.MaxX, vx, width);
            events[2] = Crossing.ForCell(current.Z0, shape.MinZ, vz, width);
            events[3] = Crossing.ForCell(current.Z1, shape.MaxZ, vz, width);
            double nextTime = Math.Min(Math.Min(events[0].Time, events[1].Time), Math.Min(events[2].Time, events[3].Time));
            if (double.IsNaN(nextTime))
            {
                failure = BoundaryFailure.OutOfRange;
                return false;
            }

            int eligibleMask = 15;
            if (nextTime > capSeconds)
            {
                // double 时刻仅触发期限证明；它本身不能证明整数 cap 安全。
                if (!TryProveCap(events, width, request.TicksPerSecond, capTicks, out eligibleMask))
                {
                    failure = BoundaryFailure.OutOfRange;
                    return false;
                }
                if (eligibleMask == 0)
                {
                    return true;
                }

                // 只处理确证早于 cap 的端点。其他端点在 cap 前不发生，不能混入本轮等时/近组。
                nextTime = double.PositiveInfinity;
                for (int i = 0; i < events.Length; i++)
                {
                    if ((eligibleMask & (1 << i)) != 0)
                    {
                        nextTime = Math.Min(nextTime, events[i].Time);
                    }
                }
            }

            if (nextTime < 0)
            {
                // 舍入导致的负事件不能证明新的正向安全期。
                failure = BoundaryFailure.OutOfRange;
                return false;
            }

            double tolerance = EventGroupRelative * Math.Max(1e-12, Math.Abs(nextTime));
            double groupEnd = nextTime + tolerance;
            int earliestMask = 0;
            int nearbyMask = 0;
            int earliestIndex = -1;
            for (int i = 0; i < events.Length; i++)
            {
                if ((eligibleMask & (1 << i)) == 0)
                {
                    continue;
                }
                if (events[i].Time == nextTime)
                {
                    earliestMask |= 1 << i;
                    if (earliestIndex < 0)
                    {
                        earliestIndex = i;
                    }
                }
                if (events[i].Time <= groupEnd)
                {
                    nearbyMask |= 1 << i;
                }
            }

            bool nearDistinct = nearbyMask != earliestMask;
            bool multipleEarliest = (earliestMask & (earliestMask - 1)) != 0;
            if (nearDistinct || multipleEarliest)
            {
                for (int i = 0; i < events.Length; i++)
                {
                    if ((nearbyMask & (1 << i)) != 0 && !TryExactCrossing(events[i], width, out exact[i]))
                    {
                        failure = BoundaryFailure.OutOfRange;
                        return false;
                    }
                }

                // 计算商相等不等于真实比值相等。无法联合推进时，仅返回已证明的最早整数期限。
                for (int i = 0; i < events.Length; i++)
                {
                    int bit = 1 << i;
                    if ((nearbyMask & bit) == 0)
                    {
                        continue;
                    }
                    int order = CompareCrossings(exact[i], exact[earliestIndex]);
                    if (((earliestMask & bit) != 0 && order != 0) || order < 0)
                    {
                        return TryBoundaryLimit(events, nearbyMask, width, request.TicksPerSecond, capTicks, out edgeTickLimit, out failure);
                    }
                }
            }

            CellRect instant = current.Advance(earliestMask & positiveMask, stepX, stepZ);
            CellRect after = current.Advance(earliestMask, stepX, stepZ);
            if (!instant.IsRepresentable || !after.IsRepresentable)
            {
                failure = BoundaryFailure.OutOfRange;
                return false;
            }

            if (nearDistinct)
            {
                // 容差只作保守覆盖证明：每端点至多一次的所有可能中间态必须已登记。
                // 不超前消费较晚的端点；包络验证通过也只推进真实最早事件 E。
                CellRect nearAfter = current.Advance(nearbyMask, stepX, stepZ);
                if (!nearAfter.IsRepresentable)
                {
                    failure = BoundaryFailure.OutOfRange;
                    return false;
                }
                for (int i = 0; i < events.Length; i++)
                {
                    if ((nearbyMask & (1 << i)) == 0)
                    {
                        continue;
                    }
                    Crossing next = events[i].Next(width);
                    if (!TryExactCrossing(next, width, out ExactCrossing exactNext))
                    {
                        failure = BoundaryFailure.OutOfRange;
                        return false;
                    }
                    if (!(next.Time > groupEnd))
                    {
                        return TryBoundaryLimit(events, nearbyMask, width, request.TicksPerSecond, capTicks, out edgeTickLimit, out failure);
                    }
                    for (int j = 0; j < events.Length; j++)
                    {
                        if ((nearbyMask & (1 << j)) != 0 && CompareCrossings(exactNext, exact[j]) <= 0)
                        {
                            return TryBoundaryLimit(events, nearbyMask, width, request.TicksPerSecond, capTicks, out edgeTickLimit, out failure);
                        }
                    }
                }

                CellRect envelope = CellRect.Enclose(current, nearAfter);
                if (!HasNewCoverage(registered, current, envelope))
                {
                    return TryBoundaryLimit(events, nearbyMask, width, request.TicksPerSecond, capTicks, out edgeTickLimit, out failure);
                }
            }
            else
            {
                // floor 对正向端点在闭边当刻已切入新高格；负向当刻仍在旧高格。
                // 完整的事后态必须另查，真正同向同刻不引入并不存在的正交格。
                if (!HasNewCoverage(registered, current, instant) ||
                    ((earliestMask & ~positiveMask) != 0 && !HasNewCoverage(registered, current, after)))
                {
                    return TryBoundaryLimit(events, earliestMask, width, request.TicksPerSecond, capTicks, out edgeTickLimit, out failure);
                }
                if (multipleEarliest)
                {
                    for (int i = 0; i < events.Length; i++)
                    {
                        if ((earliestMask & (1 << i)) != 0 && !(events[i].Next(width).Time > nextTime))
                        {
                            failure = BoundaryFailure.OutOfRange;
                            return false;
                        }
                    }
                }
            }

            current = after;
        }

        failure = BoundaryFailure.OutOfRange;
        return false;
    }

    /// <summary>一次单端点格线事件；保留原线号与同刻边点，用于需确证的等时和整数下界。</summary>
    private readonly struct Crossing
    {
        public readonly long GridLine;
        public readonly double Edge;
        public readonly double Velocity;
        public readonly double Time;

        private Crossing(long gridLine, double edge, double velocity, double width)
        {
            GridLine = gridLine;
            Edge = edge;
            Velocity = velocity;
            Time = velocity == 0 ? double.PositiveInfinity : ((double)gridLine * width - edge) / velocity;
        }

        public static Crossing ForCell(long cell, double edge, double velocity, double width)
        {
            return new Crossing(velocity > 0 ? cell + 1 : cell, edge, velocity, width);
        }

        public Crossing Next(double width)
        {
            return new Crossing(GridLine + (Velocity > 0 ? 1 : -1), Edge, Velocity, width);
        }
    }

    /// <summary>四个真实连续格的端点；仅在本次边界事件内使用，不替代正式G集合。</summary>
    private readonly struct CellRect
    {
        public readonly long X0;
        public readonly long X1;
        public readonly long Z0;
        public readonly long Z1;

        public CellRect(long x0, long x1, long z0, long z1)
        {
            X0 = x0;
            X1 = x1;
            Z0 = z0;
            Z1 = z1;
        }

        public bool IsRepresentable => X0 >= int.MinValue && X0 <= int.MaxValue && X1 >= int.MinValue && X1 <= int.MaxValue &&
            Z0 >= int.MinValue && Z0 <= int.MaxValue && Z1 >= int.MinValue && Z1 <= int.MaxValue && X0 <= X1 && Z0 <= Z1;

        public CellRect Advance(int mask, int stepX, int stepZ)
        {
            return new CellRect(X0 + (((mask & 1) != 0) ? stepX : 0), X1 + (((mask & 2) != 0) ? stepX : 0),
                Z0 + (((mask & 4) != 0) ? stepZ : 0), Z1 + (((mask & 8) != 0) ? stepZ : 0));
        }

        public static CellRect Enclose(CellRect first, CellRect second)
        {
            return new CellRect(Math.Min(first.X0, second.X0), Math.Max(first.X1, second.X1),
                Math.Min(first.Z0, second.Z0), Math.Max(first.Z1, second.Z1));
        }
    }

    private static bool HasNewCoverage(RegisteredCellView registered, CellRect before, CellRect current)
    {
        if (before.X0 == current.X0 && before.X1 == current.X1 && before.Z0 == current.Z0 && before.Z1 == current.Z1)
        {
            return true;
        }
        // 保持 X、Z 升序。重叠列只查旧矩形以外的两个闭区间，端点用 long 避免极值溢出。
        long lowerEnd = Math.Min(current.Z1, before.Z0 - 1);
        long upperStart = Math.Max(current.Z0, before.Z1 + 1);
        for (long x = current.X0; x <= current.X1; x++)
        {
            if (x < before.X0 || x > before.X1)
            {
                if (!HasColumnCoverage(registered, x, current.Z0, current.Z1))
                {
                    return false;
                }
            }
            else if (current.Z0 >= before.Z0 && current.Z1 <= before.Z1)
            {
                // 整个相交区都没有新增格，下一轮从第一列新增格继续。
                x = Math.Min(current.X1, before.X1);
            }
            else if (!HasColumnCoverage(registered, x, current.Z0, lowerEnd) ||
                !HasColumnCoverage(registered, x, upperStart, current.Z1))
            {
                return false;
            }
        }
        return true;

        static bool HasColumnCoverage(RegisteredCellView cells, long column, long start, long end)
        {
            for (long z = start; z <= end; z++)
            {
                if (!cells.Contains(new BakedCell((int)column, (int)z)))
                {
                    return false;
                }
            }
            return true;
        }
    }

    /// <summary>非负有限二进制数的精确整数有效位与指数；此处只服务边界判等和整数下界。</summary>
    private readonly struct Dyadic
    {
        public readonly ulong Mantissa;
        public readonly int Exponent;

        private Dyadic(ulong mantissa, int exponent)
        {
            if (mantissa != 0 && (mantissa & 1UL) == 0)
            {
#if NET5_0_OR_GREATER && !UNITY_5_3_OR_NEWER
                int shift = System.Numerics.BitOperations.TrailingZeroCount(mantissa);
#else
                // 非零数减一后，原值为零且变为一的位恰为全部尾零，掩码位长即移位数。
                int shift = BitLength((mantissa - 1UL) & ~mantissa);
#endif
                mantissa >>= shift;
                exponent += shift;
            }
            Mantissa = mantissa;
            Exponent = mantissa == 0 ? 0 : exponent;
        }

        public static Dyadic FromDouble(double value)
        {
            ulong bits = unchecked((ulong)BitConverter.DoubleToInt64Bits(value));
            int biased = (int)((bits >> 52) & 0x7ffUL);
            ulong mantissa = bits & 0x000fffffffffffffUL;
            if (biased != 0)
            {
                mantissa |= 1UL << 52;
            }
            return new Dyadic(mantissa, biased == 0 ? -1074 : biased - 1075);
        }

        public static Dyadic FromInteger(ulong value)
        {
            return new Dyadic(value, 0);
        }
    }

    /// <summary>已确证格线和差精确可表示的一次连续边界距离与速率。</summary>
    private readonly struct ExactCrossing
    {
        public readonly Dyadic Distance;
        public readonly Dyadic Speed;

        public ExactCrossing(Dyadic distance, Dyadic speed)
        {
            Distance = distance;
            Speed = speed;
        }
    }

    private static bool TryExactCrossing(Crossing crossing, double width, out ExactCrossing exact)
    {
        exact = default;
        if (!double.IsFinite(crossing.Velocity) || crossing.Velocity == 0)
        {
            return false;
        }
        Dyadic grid = Dyadic.FromInteger((ulong)Math.Abs(crossing.GridLine));
        Dyadic cellWidth = Dyadic.FromDouble(width);
        const ulong MaxMantissa = (1UL << 53) - 1UL;
        if (grid.Mantissa != 0 && cellWidth.Mantissa > MaxMantissa / grid.Mantissa)
        {
            return false;
        }
        double line = (double)crossing.GridLine * width;
        double distance = line - crossing.Edge;
        if (!double.IsFinite(line) || !double.IsFinite(distance) || (crossing.Velocity > 0 ? distance < 0 : distance > 0))
        {
            return false;
        }
        // TwoDiff 保留减法的误差；不精确时不能把相对事件容差误当绝对安全下界。
        double bVirtual = line - distance;
        double aVirtual = distance + bVirtual;
        double residual = (line - aVirtual) + (bVirtual - crossing.Edge);
        if (!double.IsFinite(residual) || residual != 0)
        {
            return false;
        }
        exact = new ExactCrossing(Dyadic.FromDouble(Math.Abs(distance)), Dyadic.FromDouble(Math.Abs(crossing.Velocity)));
        return true;
    }

    /// <summary>仅证明当前四端点在整数 cap 前是否尚有事件；不能证明的端点不得被当作越界之后。</summary>
    private static bool TryProveCap(ReadOnlySpan<Crossing> events, double width, long ticksPerSecond,
        long capTicks, out int beforeCapMask)
    {
        beforeCapMask = 0;
        Dyadic rate = Dyadic.FromInteger((ulong)ticksPerSecond);
        for (int i = 0; i < events.Length; i++)
        {
            Crossing crossing = events[i];
            if (crossing.Velocity == 0)
            {
                continue;
            }
            if (TryExactCrossing(crossing, width, out ExactCrossing exact))
            {
                if (!IsSafeTick(exact, rate, capTicks))
                {
                    beforeCapMask |= 1 << i;
                }
                continue;
            }

            // 非精确乘减仅可用于严格距离下界；两邻值分别覆盖乘法、减法的舍入。
            double line = (double)crossing.GridLine * width;
            if (!double.IsFinite(line) || !double.IsFinite(crossing.Velocity))
            {
                return false;
            }
            bool positive = crossing.Velocity > 0;
            double boundedLine = Adjacent(line, higher: !positive);
            if (!double.IsFinite(boundedLine))
            {
                return false;
            }
            double distance = positive ? boundedLine - crossing.Edge : crossing.Edge - boundedLine;
            if (!double.IsFinite(distance) || distance <= 0)
            {
                return false;
            }
            double lower = Adjacent(distance, higher: false);
            if (lower <= 0)
            {
                return false;
            }
            ExactCrossing lowerBound = new ExactCrossing(
                Dyadic.FromDouble(lower), Dyadic.FromDouble(Math.Abs(crossing.Velocity)));
            if (!IsSafeTick(lowerBound, rate, capTicks))
            {
                return false;
            }
        }
        return true;

        // 调用前已验证有限。零和符号的相邻值独立处理，避免命中负零或错误方向。
        static double Adjacent(double value, bool higher)
        {
            if (value == 0)
            {
                return higher ? double.Epsilon : -double.Epsilon;
            }
            long bits = BitConverter.DoubleToInt64Bits(value);
            return BitConverter.Int64BitsToDouble(higher == (value > 0) ? bits + 1 : bits - 1);
        }
    }

    private static int CompareCrossings(ExactCrossing first, ExactCrossing second)
    {
        return CompareProducts(first.Distance, second.Speed, second.Distance, first.Speed);
    }

    private static bool TryBoundaryLimit(ReadOnlySpan<Crossing> events, int mask, double width, long ticksPerSecond,
        long capTicks, out long edgeTickLimit, out BoundaryFailure failure)
    {
        edgeTickLimit = capTicks;
        failure = BoundaryFailure.None;
        for (int i = 0; i < events.Length; i++)
        {
            if ((mask & (1 << i)) == 0)
            {
                continue;
            }
            if (!TryExactCrossing(events[i], width, out ExactCrossing exact))
            {
                failure = BoundaryFailure.OutOfRange;
                return false;
            }
            long limit = ExactFloorTicks(exact, events[i].Time, ticksPerSecond, capTicks);
            edgeTickLimit = Math.Min(edgeTickLimit, limit);
        }
        return true;
    }

    /// <summary>只对已选危险边界验证整数 q×speed ≤ distance×TPS，猜值不承担证明。</summary>
    private static long ExactFloorTicks(ExactCrossing crossing, double approximateSeconds, long ticksPerSecond, long capTicks)
    {
        Dyadic rate = Dyadic.FromInteger((ulong)ticksPerSecond);
        long guess = Math.Min(capTicks, FloorTicks(approximateSeconds * ticksPerSecond));
        bool safe = IsSafeTick(crossing, rate, guess);
        if (safe && (guess == capTicks || !IsSafeTick(crossing, rate, guess + 1)))
        {
            return guess;
        }
        long low = safe ? guess : 0;
        long high = safe ? capTicks : guess - 1;
        while (low < high)
        {
            long distance = high - low;
            long mid = low + distance / 2 + distance % 2;
            if (IsSafeTick(crossing, rate, mid))
            {
                low = mid;
            }
            else
            {
                high = mid - 1;
            }
        }
        return low;
    }

    private static bool IsSafeTick(ExactCrossing crossing, Dyadic rate, long tick)
    {
        return CompareProducts(Dyadic.FromInteger((ulong)tick), crossing.Speed, crossing.Distance, rate) <= 0;
    }

    /// <summary>双肢整数乘积与指数比较；整数 tick×53位有效数不需要堆分配或128位平台类型。</summary>
    private static int CompareProducts(Dyadic a, Dyadic b, Dyadic c, Dyadic d)
    {
        MultiplyWide(a.Mantissa, b.Mantissa, out ulong firstHigh, out ulong firstLow);
        MultiplyWide(c.Mantissa, d.Mantissa, out ulong secondHigh, out ulong secondLow);
        int firstLength = firstHigh == 0 ? BitLength(firstLow) : 64 + BitLength(firstHigh);
        int secondLength = secondHigh == 0 ? BitLength(secondLow) : 64 + BitLength(secondHigh);
        if (firstLength == 0 || secondLength == 0)
        {
            return firstLength.CompareTo(secondLength);
        }
        int firstOrder = firstLength + a.Exponent + b.Exponent;
        int secondOrder = secondLength + c.Exponent + d.Exponent;
        if (firstOrder != secondOrder)
        {
            return firstOrder.CompareTo(secondOrder);
        }
        NormalizeWide(ref firstHigh, ref firstLow, 128 - firstLength);
        NormalizeWide(ref secondHigh, ref secondLow, 128 - secondLength);
        return firstHigh != secondHigh ? firstHigh.CompareTo(secondHigh) : firstLow.CompareTo(secondLow);
    }

    private static void MultiplyWide(ulong a, ulong b, out ulong high, out ulong low)
    {
        const ulong Mask = 0xffffffffUL;
        ulong p00 = (a & Mask) * (b & Mask);
        ulong p01 = (a & Mask) * (b >> 32);
        ulong p10 = (a >> 32) * (b & Mask);
        ulong p11 = (a >> 32) * (b >> 32);
        ulong mid = (p00 >> 32) + (p01 & Mask) + (p10 & Mask);
        low = (mid << 32) | (p00 & Mask);
        high = p11 + (p01 >> 32) + (p10 >> 32) + (mid >> 32);
    }

    private static int BitLength(ulong value)
    {
#if NET5_0_OR_GREATER && !UNITY_5_3_OR_NEWER
        return 64 - System.Numerics.BitOperations.LeadingZeroCount(value);
#else
        if (value == 0)
        {
            return 0;
        }
        // Unity 及无目标框架宏的构建以六次二分定位最高有效位。
        int length = 1;
        for (int shift = 32; shift > 0; shift >>= 1)
        {
            ulong upper = value >> shift;
            if (upper != 0)
            {
                value = upper;
                length += shift;
            }
        }
        return length;
#endif
    }

    private static void NormalizeWide(ref ulong high, ref ulong low, int shift)
    {
        if (shift == 0)
        {
            return;
        }
        if (shift >= 64)
        {
            high = low << (shift - 64);
            low = 0;
            return;
        }
        high = (high << shift) | (low >> (64 - shift));
        low <<= shift;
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

    /// <summary>保留连续 double 到整数的猜值；真正危险事件由 ExactFloorTicks 的整数乘积比较确证。</summary>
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
