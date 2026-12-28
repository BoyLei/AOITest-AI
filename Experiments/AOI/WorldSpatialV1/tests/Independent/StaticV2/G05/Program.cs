using System;
using System.Collections.Generic;
using WorldSpatial.V1.Contracts;
using WorldSpatial.V1.Ports;
using WorldSpatial.V1.StaticObservers;

namespace WorldSpatial.StaticV2.Independent.G05
{
    /// <summary>静态格粗关注分类的独立外部几何真值。仅使用真实 IViewFootprint 入口，不生成世界。</summary>
    internal static class Program
    {
        private static int assertions;

        /// <summary>测试输入：多个实心闭矩形的并集，独立包围盒相交计算，不调用产品网格换算。</summary>
        private sealed class UnionFootprint : IViewFootprint
        {
            private readonly ViewRect[] pieces;
            public UnionFootprint(params ViewRect[] pieces)
            {
                this.pieces = pieces;
            }

            public long Version => 17;
            public List<ViewRect> Calls { get; } = new();

            public RegionCellRelation ClassifyCell(ViewRect cell)
            {
                Calls.Add(cell);
                bool contact = false;
                foreach (ViewRect piece in pieces)
                {
                    if (piece.MinX <= cell.MinX && cell.MaxX <= piece.MaxX &&
                        piece.MinZ <= cell.MinZ && cell.MaxZ <= piece.MaxZ)
                    {
                        return RegionCellRelation.Inside;
                    }
                    if (piece.MinX <= cell.MaxX && piece.MaxX >= cell.MinX &&
                        piece.MinZ <= cell.MaxZ && piece.MaxZ >= cell.MinZ)
                    {
                        contact = true;
                    }
                }

                return contact ? RegionCellRelation.Boundary : RegionCellRelation.Outside;
            }
        }

        /// <summary>测试输入：顺次提供所有合法关系及未定义关系。</summary>
        private sealed class MixedFootprint : IViewFootprint
        {
            public long Version => 23;
            public int Calls { get; private set; }

            public RegionCellRelation ClassifyCell(ViewRect cell)
            {
                Calls++;
                return cell.MinX switch
                {
                    -16 => RegionCellRelation.Outside,
                    -8 => RegionCellRelation.Boundary,
                    0 => (RegionCellRelation)99,
                    8 => RegionCellRelation.Inside,
                    _ => RegionCellRelation.Outside
                };
            }
        }

        /// <summary>测试输入：只有实际分类入口能触发的异常，先完成两次合法分类。</summary>
        private sealed class ThrowingFootprint : IViewFootprint
        {
            public long Version => 24;
            public int Calls { get; private set; }
            public InvalidOperationException Failure { get; } = new("independent footprint failure");

            public RegionCellRelation ClassifyCell(ViewRect cell)
            {
                Calls++;
                if (Calls == 3)
                {
                    throw Failure;
                }

                return RegionCellRelation.Inside;
            }
        }

        public static int Main()
        {
            try
            {
                var destination = new HashSet<CellKey> { new CellKey(IndexLayer.Large, 999, 999) };
                TestL(destination, 8, 0, "N-G05.OUTSIDE");
                TestL(destination, 16, -2, "N-G05.WIDTH");
                TestRing(destination, 8, -3);
                TestRing(destination, 16, 0);

                var mixed = new MixedFootprint();
                Check(StaticCellResolver.TryResolveRegion(new ViewRect(-16, 0, 16, 0), mixed, 8, destination),
                    "P-G05.mixed.accept");
                EqualCells(destination, new HashSet<CellKey>
                {
                    Static(-1, 0), Static(0, 0), Static(1, 0)
                }, "P-G05.mixed.boundary.unknown.inside");
                Check(mixed.Calls == 5, "P-G05.mixed.calls");

                Check(StaticCellResolver.TryResolveRegion(new ViewRect(-double.Epsilon, -8, 0, 0), null, 8, destination),
                    "P-G05.null-closed.accept");
                EqualCells(destination, new HashSet<CellKey>
                {
                    Static(-1, -1), Static(0, -1), Static(-1, 0), Static(0, 0)
                }, "P-G05.null-closed.cells");
                Check(StaticCellResolver.TryResolveRegion(new ViewRect(16, -16, 16, -16), null, 16, destination),
                    "P-G05.null-point.accept");
                EqualCells(destination, new HashSet<CellKey> { Static(1, -1) }, "P-G05.null-point.cells");

                var outside = new UnionFootprint(new ViewRect(100, 100, 120, 120));
                Check(StaticCellResolver.TryResolveRegion(new ViewRect(-8, -8, 8, 8), outside, 8, destination),
                    "P-G05.all-outside.accept");
                Check(destination.Count == 0 && outside.Calls.Count == 9, "P-G05.all-outside.empty");

                Check(StaticCellResolver.TryResolveRegion(new ViewRect(17179869176, -17179869184,
                    17179869176, -17179869184), null, 8, destination), "P-G05.int-bound.accept");
                EqualCells(destination, new HashSet<CellKey> { Static(int.MaxValue, int.MinValue) }, "P-G05.int-bound.cells");

                var throwing = new ThrowingFootprint();
                try
                {
                    StaticCellResolver.TryResolveRegion(new ViewRect(0, 0, 16, 8), throwing, 8, destination);
                    Check(false, "P-G05.exception.propagates");
                }
                catch (InvalidOperationException failure) when (ReferenceEquals(failure, throwing.Failure))
                {
                    Check(throwing.Calls == 3, "P-G05.exception.after-two-adds");
                    Check(destination.Count == 0, "P-G05.exception.empty");
                }

                var unused = new UnionFootprint(new ViewRect(-4, -4, 4, 4));
                double[] invalidWidths = { 0, -1, double.NaN, double.PositiveInfinity, double.NegativeInfinity };
                for (int index = 0; index < invalidWidths.Length; index++)
                {
                    Reject(new ViewRect(0, 0, 8, 8), unused, invalidWidths[index], destination, "P-G05.bad-width." + index);
                }
                Reject(new ViewRect(8, 0, 0, 8), unused, 8, destination, "P-G05.reversed-x");
                Reject(new ViewRect(0, 8, 8, 0), unused, 8, destination, "P-G05.reversed-z");
                Reject(new ViewRect(0, 0, double.NaN, 8), unused, 8, destination, "P-G05.nan-max");
                Reject(new ViewRect(double.NegativeInfinity, 0, 8, 8), unused, 8, destination, "P-G05.inf-min");
                Reject(new ViewRect(0, 0, 17179869184, 8), unused, 8, destination, "P-G05.index-overflow");
                Reject(new ViewRect(0, 0, double.MaxValue, 0), unused, double.MaxValue, destination, "P-G05.rect-overflow");
                Reject(new ViewRect(0, 0, 370720, 370720), unused, 8, destination, "P-G05.candidate-count-overflow");
                Check(unused.Calls.Count == 0, "P-G05.invalid-never-classifies");

                try
                {
                    StaticCellResolver.TryResolveRegion(new ViewRect(0, 0, 0, 0), null, 8, null!);
                    Check(false, "P-G05.null-destination.reject");
                }
                catch (ArgumentNullException failure)
                {
                    Check(failure.ParamName == "destination", "P-G05.null-destination.reject");
                }

                Check(StaticCellResolver.TryResolveRegion(new ViewRect(0, 0, 0, 0), null, 8, destination),
                    "P-G05.reuse-after-failure.accept");
                EqualCells(destination, new HashSet<CellKey> { Static(0, 0) }, "P-G05.reuse-after-failure.cells");
                Console.WriteLine("ST-G05 PURE PASS assertions=" + assertions + "; worldInstances=0; providers=N/A");
                return 0;
            }
            catch (InvalidOperationException failure)
            {
                Console.Error.WriteLine("ST-G05 FAIL " + failure.Message);
                return failure.Message.StartsWith("N-G05.", StringComparison.Ordinal) ? 1 : 5;
            }
        }

        private static CellKey Static(int x, int z)
        {
            return new CellKey(IndexLayer.Static, x, z);
        }

        private static void TestL(HashSet<CellKey> destination, double width, int origin, string label)
        {
            double lower = origin * width;
            double upper = (origin + 4) * width;
            double corner = (origin + 1) * width;
            var shape = new UnionFootprint(new ViewRect(lower, lower, corner, upper),
                new ViewRect(lower, lower, upper, corner));
            Check(StaticCellResolver.TryResolveRegion(new ViewRect(lower, lower, upper, upper), shape, width, destination),
                "P-G05.l.accept." + width);
            var expected = new HashSet<CellKey>();
            for (int z = origin; z <= origin + 4; z++)
            {
                for (int x = origin; x <= origin + 4; x++)
                {
                    if (x <= origin + 1 || z <= origin + 1)
                    {
                        expected.Add(Static(x, z));
                    }
                }
            }

            Check(expected.Count == 16, "P-G05.l.oracle-count." + width);
            EqualCells(destination, expected, label);
            Check(shape.Calls.Count == 25, "P-G05.l.all-candidates." + width);
            CheckRects(shape.Calls, width, origin, origin + 4, "P-G05.l.rects." + width);
        }

        private static void TestRing(HashSet<CellKey> destination, double width, int origin)
        {
            double lower = origin * width;
            double upper = (origin + 6) * width;
            double lowEdge = (origin + 1) * width;
            double highEdge = (origin + 5) * width;
            var shape = new UnionFootprint(new ViewRect(lower, lower, lowEdge, upper),
                new ViewRect(highEdge, lower, upper, upper), new ViewRect(lower, lower, upper, lowEdge),
                new ViewRect(lower, highEdge, upper, upper));
            Check(StaticCellResolver.TryResolveRegion(new ViewRect(lower, lower, upper, upper), shape, width, destination),
                "P-G05.ring.accept." + width);
            var expected = new HashSet<CellKey>();
            for (int z = origin; z <= origin + 6; z++)
            {
                for (int x = origin; x <= origin + 6; x++)
                {
                    if (x <= origin + 1 || x >= origin + 4 || z <= origin + 1 || z >= origin + 4)
                    {
                        expected.Add(Static(x, z));
                    }
                }
            }

            Check(expected.Count == 45, "P-G05.ring.oracle-count." + width);
            EqualCells(destination, expected, "P-G05.ring.cells." + width);
            Check(shape.Calls.Count == 49, "P-G05.ring.all-candidates." + width);
            CheckRects(shape.Calls, width, origin, origin + 6, "P-G05.ring.rects." + width);
        }

        private static void CheckRects(List<ViewRect> calls, double width, int min, int max, string label)
        {
            var expected = new HashSet<ViewRect>();
            for (int z = min; z <= max; z++)
            {
                for (int x = min; x <= max; x++)
                {
                    expected.Add(new ViewRect(x * width, z * width, (x + 1) * width, (z + 1) * width));
                }
            }

            var actual = new HashSet<ViewRect>(calls);
            Check(actual.Count == calls.Count && actual.SetEquals(expected), label);
        }

        private static void EqualCells(HashSet<CellKey> actual, HashSet<CellKey> expected, string label)
        {
            Check(actual.Count == expected.Count && actual.SetEquals(expected), label);
            foreach (CellKey cell in actual)
            {
                Check(cell.Layer == IndexLayer.Static && expected.Contains(cell), label + ".member");
            }
        }

        private static void Reject(ViewRect rect, IViewFootprint footprint, double width,
            HashSet<CellKey> destination, string label)
        {
            destination.Add(new CellKey(IndexLayer.Coarse, 999, 999));
            Check(!StaticCellResolver.TryResolveRegion(rect, footprint, width, destination), label + ".reject");
            Check(destination.Count == 0, label + ".empty");
        }

        private static void Check(bool value, string label)
        {
            if (!value)
            {
                throw new InvalidOperationException(label);
            }

            assertions++;
            Console.WriteLine("ASSERT " + label);
        }
    }
}
