using System;
using System.Collections.Generic;
using System.Numerics;
using WorldSpatial.V1.Contracts;
using WorldSpatial.V1.Prediction.Boundaries;

namespace Independent.A09
{
    /// <summary>精确有理数；把输入 double 按 IEEE-754 二进制值精确转换，避免用浮点推算真值。</summary>
    internal readonly struct Rational : IComparable<Rational>
    {
        public readonly BigInteger Numerator;
        public readonly BigInteger Denominator;

        public Rational(BigInteger numerator, BigInteger denominator)
        {
            if (denominator.Sign == 0)
            {
                throw new DivideByZeroException();
            }

            if (denominator.Sign < 0)
            {
                numerator = -numerator;
                denominator = -denominator;
            }

            BigInteger divisor = BigInteger.GreatestCommonDivisor(BigInteger.Abs(numerator), denominator);
            Numerator = divisor.IsOne ? numerator : numerator / divisor;
            Denominator = divisor.IsOne ? denominator : denominator / divisor;
        }

        public static Rational FromLong(long value)
        {
            return new Rational(new BigInteger(value), BigInteger.One);
        }

        public static Rational FromDouble(double value)
        {
            if (!double.IsFinite(value))
            {
                throw new ArgumentOutOfRangeException(nameof(value));
            }

            long bits = BitConverter.DoubleToInt64Bits(value);
            if (value == 0)
            {
                return new Rational(BigInteger.Zero, BigInteger.One);
            }

            bool negative = bits < 0;
            int biased = (int)((bits >> 52) & 0x7FF);
            long mantissa = bits & 0xFFFFFFFFFFFFFL;
            BigInteger significant;
            int shift;
            if (biased == 0)
            {
                significant = new BigInteger(mantissa);
                shift = 1074;
            }
            else
            {
                significant = new BigInteger((1L << 52) | mantissa);
                shift = 1075 - biased;
            }

            if (negative)
            {
                significant = -significant;
            }

            if (shift >= 0)
            {
                return new Rational(significant, BigInteger.One << shift);
            }

            return new Rational(significant << (-shift), BigInteger.One);
        }

        public static Rational operator +(Rational left, Rational right)
        {
            return new Rational(
                left.Numerator * right.Denominator + right.Numerator * left.Denominator,
                left.Denominator * right.Denominator);
        }

        public static Rational operator -(Rational left, Rational right)
        {
            return new Rational(
                left.Numerator * right.Denominator - right.Numerator * left.Denominator,
                left.Denominator * right.Denominator);
        }

        public static Rational operator *(Rational left, Rational right)
        {
            return new Rational(left.Numerator * right.Numerator, left.Denominator * right.Denominator);
        }

        public static Rational operator /(Rational left, Rational right)
        {
            return new Rational(left.Numerator * right.Denominator, left.Denominator * right.Numerator);
        }

        public int Sign => Numerator.Sign;

        public BigInteger Floor()
        {
            BigInteger quotient = BigInteger.DivRem(Numerator, Denominator, out BigInteger remainder);
            return remainder.Sign < 0 ? quotient - BigInteger.One : quotient;
        }

        public double ToDouble()
        {
            return (double)Numerator / (double)Denominator;
        }

        public int CompareTo(Rational other)
        {
            return (Numerator * other.Denominator).CompareTo(other.Numerator * Denominator);
        }

        public static Rational Min(Rational left, Rational right)
        {
            return left <= right ? left : right;
        }

        public static Rational Max(Rational left, Rational right)
        {
            return left >= right ? left : right;
        }

        public static bool operator <(Rational left, Rational right)
        {
            return left.CompareTo(right) < 0;
        }

        public static bool operator <=(Rational left, Rational right)
        {
            return left.CompareTo(right) <= 0;
        }

        public static bool operator >(Rational left, Rational right)
        {
            return left.CompareTo(right) > 0;
        }

        public static bool operator >=(Rational left, Rational right)
        {
            return left.CompareTo(right) >= 0;
        }

        public override string ToString()
        {
            return Numerator.ToString() + "/" + Denominator.ToString();
        }
    }

    /// <summary>精确有理数外部真值；独立枚举网格边界事件求最早失去覆盖的连续时刻与保守整 tick。</summary>
    internal static class ExactOracle
    {
        public static OracleOutcome Solve(BoundaryRequest request, SweepBounds shape)
        {
            Rational width = Rational.FromDouble(request.CellWidth);
            Rational minX = Rational.FromDouble(shape.MinX);
            Rational maxX = Rational.FromDouble(shape.MaxX);
            Rational minZ = Rational.FromDouble(shape.MinZ);
            Rational maxZ = Rational.FromDouble(shape.MaxZ);
            Rational vx = Rational.FromDouble(request.Plan.VelocityPerSecond.X);
            Rational vz = Rational.FromDouble(request.Plan.VelocityPerSecond.Z);
            Rational tps = Rational.FromLong(request.TicksPerSecond);
            IReadOnlySet<BakedCell> registered = request.RegisteredCells!;

            int x0 = CellOf(minX, width);
            int x1 = CellOf(maxX, width);
            int z0 = CellOf(minZ, width);
            int z1 = CellOf(maxZ, width);
            if (!Covered(registered, x0, x1, z0, z1))
            {
                return new OracleOutcome(false, null, 0, default, "initial cells uncovered");
            }

            long planRemaining = request.Plan.ValidUntilTick - request.NowTick;
            long capTicks = Math.Min(request.WorldLimitTicks, Math.Min(request.Regions.StrictestTicks, planRemaining));
            if (capTicks <= 0)
            {
                return new OracleOutcome(false, null, 0, default, "nonpositive cap");
            }

            Rational capSeconds = Rational.FromLong(capTicks) / tps;
            Rational? edge = EarliestEdge(minX, maxX, minZ, maxZ, vx, vz, width, registered, x0, x1, z0, z1, capSeconds);
            BigInteger edgeTicksFloor = edge.HasValue ? (edge.Value * tps).Floor() : new BigInteger(long.MaxValue);
            long horizon = capTicks;
            if (edgeTicksFloor < new BigInteger(horizon))
            {
                horizon = (long)edgeTicksFloor;
            }

            if (request.ExistingNextCheckTick.HasValue)
            {
                long existing = request.ExistingNextCheckTick.Value - request.NowTick;
                if (existing < horizon)
                {
                    horizon = existing;
                }
            }

            Rational seconds = Rational.FromLong(horizon) / tps;
            SweepBounds sweep = SweepOf(minX, maxX, minZ, maxZ, Rational.FromDouble(shape.MinY), Rational.FromDouble(shape.MaxY), vx, Rational.FromDouble(request.Plan.VelocityPerSecond.Y), vz, seconds);
            return new OracleOutcome(true, edge, horizon, sweep, string.Empty);
        }

        private static Rational? EarliestEdge(
            Rational minX,
            Rational maxX,
            Rational minZ,
            Rational maxZ,
            Rational vx,
            Rational vz,
            Rational width,
            IReadOnlySet<BakedCell> registered,
            int x0,
            int x1,
            int z0,
            int z1,
            Rational capSeconds)
        {
            if (vx.Sign == 0 && vz.Sign == 0)
            {
                return null;
            }

            HashSet<Rational> lines = new HashSet<Rational>();
            int minCell = int.MaxValue;
            int maxCell = int.MinValue;
            foreach (BakedCell cell in registered)
            {
                minCell = Math.Min(minCell, Math.Min(cell.X, cell.Z));
                maxCell = Math.Max(maxCell, Math.Max(cell.X, cell.Z));
                lines.Add(Rational.FromLong(cell.X) * width);
                lines.Add(Rational.FromLong((long)cell.X + 1L) * width);
                lines.Add(Rational.FromLong(cell.Z) * width);
                lines.Add(Rational.FromLong((long)cell.Z + 1L) * width);
            }

            minCell = Math.Min(minCell, Math.Min(Math.Min(x0, x1), Math.Min(z0, z1))) - 1;
            maxCell = Math.Max(maxCell, Math.Max(Math.Max(x0, x1), Math.Max(z0, z1))) + 2;
            for (long k = minCell; k <= maxCell; k++)
            {
                lines.Add(Rational.FromLong(k) * width);
            }

            List<Rational> candidates = new List<Rational>();
            AddCrossings(candidates, minX, vx, lines, capSeconds);
            AddCrossings(candidates, maxX, vx, lines, capSeconds);
            AddCrossings(candidates, minZ, vz, lines, capSeconds);
            AddCrossings(candidates, maxZ, vz, lines, capSeconds);
            candidates.Sort();

            Rational? previous = null;
            foreach (Rational time in candidates)
            {
                if (previous.HasValue && time.CompareTo(previous.Value) == 0)
                {
                    continue;
                }

                previous = time;
                Rational xMinAt = minX + vx * time;
                Rational xMaxAt = maxX + vx * time;
                Rational zMinAt = minZ + vz * time;
                Rational zMaxAt = maxZ + vz * time;
                // 事件时刻的右极限：负向端点刚穿格线时闭区间立即进入更小的邻格。
                int cx0 = CellOf(xMinAt, width) - (vx.Sign < 0 && AtGridLine(xMinAt, width) ? 1 : 0);
                int cx1 = CellOf(xMaxAt, width) - (vx.Sign < 0 && AtGridLine(xMaxAt, width) ? 1 : 0);
                int cz0 = CellOf(zMinAt, width) - (vz.Sign < 0 && AtGridLine(zMinAt, width) ? 1 : 0);
                int cz1 = CellOf(zMaxAt, width) - (vz.Sign < 0 && AtGridLine(zMaxAt, width) ? 1 : 0);
                if (!Covered(registered, cx0, cx1, cz0, cz1))
                {
                    return time;
                }
            }

            return null;
        }

        private static void AddCrossings(List<Rational> target, Rational start, Rational velocity, HashSet<Rational> lines, Rational capSeconds)
        {
            if (velocity.Sign == 0)
            {
                return;
            }

            foreach (Rational line in lines)
            {
                Rational time = (line - start) / velocity;
                if (time.Sign >= 0 && time <= capSeconds)
                {
                    target.Add(time);
                }
            }
        }

        private static bool AtGridLine(Rational coordinate, Rational width)
        {
            return (coordinate / width).Denominator.IsOne;
        }

        private static int CellOf(Rational coordinate, Rational width)
        {
            BigInteger cell = (coordinate / width).Floor();
            if (cell < int.MinValue || cell > int.MaxValue)
            {
                throw new OverflowException("cell out of int range");
            }

            return (int)cell;
        }

        private static bool Covered(IReadOnlySet<BakedCell> registered, int x0, int x1, int z0, int z1)
        {
            for (long x = x0; x <= x1; x++)
            {
                for (long z = z0; z <= z1; z++)
                {
                    if (!registered.Contains(new BakedCell((int)x, (int)z)))
                    {
                        return false;
                    }
                }
            }

            return true;
        }

        private static SweepBounds SweepOf(
            Rational minX,
            Rational maxX,
            Rational minZ,
            Rational maxZ,
            Rational minY,
            Rational maxY,
            Rational vx,
            Rational vy,
            Rational vz,
            Rational seconds)
        {
            Rational dx = vx * seconds;
            Rational dy = vy * seconds;
            Rational dz = vz * seconds;
            return new SweepBounds(
                Rational.Min(minX, minX + dx).ToDouble(),
                Rational.Min(minY, minY + dy).ToDouble(),
                Rational.Min(minZ, minZ + dz).ToDouble(),
                Rational.Max(maxX, maxX + dx).ToDouble(),
                Rational.Max(maxY, maxY + dy).ToDouble(),
                Rational.Max(maxZ, maxZ + dz).ToDouble());
        }
    }

    /// <summary>外部真值求解结果：是否可证明、精确触边时刻、保守整 tick 与精确扫掠盒。</summary>
    internal readonly struct OracleOutcome
    {
        public OracleOutcome(bool proven, Rational? edgeSeconds, long horizonTicks, SweepBounds sweep, string note)
        {
            Proven = proven;
            EdgeSeconds = edgeSeconds;
            HorizonTicks = horizonTicks;
            Sweep = sweep;
            Note = note;
        }

        public bool Proven { get; }

        public Rational? EdgeSeconds { get; }

        public long HorizonTicks { get; }

        public SweepBounds Sweep { get; }

        public string Note { get; }
    }
}
