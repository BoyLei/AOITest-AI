using System;
using System.Collections.Generic;
using WorldSpatial.V1.Contracts;
using WorldSpatial.V1.Ports;
using WorldSpatial.V1.StaticObservers;

namespace WorldSpatial.StaticV2.Independent.V01
{
    /// <summary>独立 V 与 Uraw 几何真值及互斥验证，不创建世界、观察者或订阅。</summary>
    internal static class Program
    {
        private static int assertions;

        /// <summary>外部真实视域输入：闭矩形并集，与产品格换算或差集无关。</summary>
        private sealed class Footprint : IViewFootprint
        {
            private readonly ViewRect[] pieces;
            private readonly int throwAt;

            public Footprint(int throwAt, params ViewRect[] pieces)
            {
                this.throwAt = throwAt;
                this.pieces = pieces;
            }

            public long Version => 11;
            public List<ViewRect> Calls { get; } = new();
            public InvalidOperationException Failure { get; } = new("footprint failure");

            public RegionCellRelation ClassifyCell(ViewRect cell)
            {
                Calls.Add(cell);
                if (Calls.Count == throwAt)
                {
                    throw Failure;
                }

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

        public static int Main()
        {
            try
            {
                var visible = new HashSet<CellKey>(128) { new CellKey(IndexLayer.Fine, 123, 456) };
                var preload = new HashSet<CellKey>(128) { new CellKey(IndexLayer.Large, 654, 321) };
                int vCapacity = visible.EnsureCapacity(0);
                int uCapacity = preload.EnsureCapacity(0);
                TestRingWithL(visible, preload, 8, -3);
                TestRingWithL(visible, preload, 16, 0);

                // 闭端点格：V=[0..1]×[0..1]，Uraw=[1..2]×[0..2]。
                Check(StaticCellResolver.TryResolveView(new ViewSpec(new ViewRect(0, 0, 8, 8),
                    new ViewRect(8, 0, 16, 16)), 8, visible, preload), "P-V01.partial-rect.accept");
                Equal(visible, Cells((0, 0), (0, 1), (1, 0), (1, 1)), "P-V01.partial-rect.visible");
                Equal(preload, Cells((1, 2), (2, 0), (2, 1), (2, 2)), "P-V01.partial-rect.preload-only");
                Check(!visible.Overlaps(preload), "P-V01.partial-rect.disjoint");

                var same = new ViewRect(-16, -16, 0, 0);
                Check(StaticCellResolver.TryResolveView(new ViewSpec(same, same), 16, visible, preload),
                    "P-V01.complete-overlap.accept");
                Equal(visible, Cells((-1, -1), (-1, 0), (0, -1), (0, 0)), "P-V01.complete-overlap.visible");
                Check(preload.Count == 0, "P-V01.complete-overlap.empty-preload");

                var rectV = new ViewRect(0, 0, 0, 0);
                var rectU = new ViewRect(16, 16, 16, 16);
                var emptyV = new Footprint(0);
                Check(StaticCellResolver.TryResolveView(new ViewSpec(rectV, rectU, emptyV), 16, visible, preload),
                    "P-V01.empty-visible.accept");
                Check(visible.Count == 0 && emptyV.Calls.Count == 1, "P-V01.empty-visible.cells");
                Equal(preload, Cells((1, 1)), "P-V01.empty-visible.preload");
                var emptyU = new Footprint(0);
                Check(StaticCellResolver.TryResolveView(new ViewSpec(rectV, rectU, null, emptyU), 16, visible, preload),
                    "P-V01.empty-preload.accept");
                Equal(visible, Cells((0, 0)), "P-V01.empty-preload.visible");
                Check(preload.Count == 0 && emptyU.Calls.Count == 1, "P-V01.empty-preload.cells");
                Check(StaticCellResolver.TryResolveView(new ViewSpec(rectV, rectU, emptyV, emptyU), 16, visible, preload),
                    "P-V01.both-empty.accept");
                Check(visible.Count == 0 && preload.Count == 0, "P-V01.both-empty.cells");
                Check(StaticCellResolver.TryResolveView(new ViewSpec(rectV, rectU), 16, visible, preload),
                    "P-V01.disjoint.accept");
                Equal(visible, Cells((0, 0)), "P-V01.disjoint.visible");
                Equal(preload, Cells((1, 1)), "P-V01.disjoint.preload");

                var broad = new ViewRect(0, 0, 8, 8);
                var full = new ViewRect(-16, 0, 16, 16);
                var invalid = new ViewRect(8, 0, 0, 0);
                var shouldNotCall = new Footprint(0, full);
                Reject(new ViewSpec(invalid, broad, null, shouldNotCall), 8, visible, preload, "P-V01.invalid-first");
                Check(shouldNotCall.Calls.Count == 0, "P-V01.invalid-first-no-second");
                var goodFirst = new Footprint(0, full);
                Reject(new ViewSpec(broad, invalid, goodFirst), 8, visible, preload, "P-V01.invalid-second");
                Check(goodFirst.Calls.Count == 4, "P-V01.invalid-second-first-classified");
                Reject(new ViewSpec(broad, broad), double.NaN, visible, preload, "P-V01.invalid-width");
                Reject(new ViewSpec(broad, new ViewRect(0, 0, 17179869184, 0)), 8, visible, preload,
                    "P-V01.invalid-second-overflow");

                var failFirst = new Footprint(3, full);
                var untouchedSecond = new Footprint(0, full);
                Throwing(new ViewSpec(broad, broad, failFirst, untouchedSecond), failFirst, visible, preload, "P-V01.throw-first");
                Check(untouchedSecond.Calls.Count == 0, "P-V01.throw-first-no-second");
                var completedFirst = new Footprint(0, full);
                var failSecond = new Footprint(3, full);
                Throwing(new ViewSpec(broad, broad, completedFirst, failSecond), failSecond, visible, preload, "P-V01.throw-second");
                Check(completedFirst.Calls.Count == 4, "P-V01.throw-second-first-classified");

                // 违反调用者 API 契约的 null/alias 在分类前拒绝，不清提供的已有集合。
                visible.Add(Static(99, 87));
                preload.Add(Static(-99, -87));
                var guard = new Footprint(0, full);
                var guarded = new ViewSpec(broad, broad, guard, guard);
                RejectArgument<ArgumentException>(() => StaticCellResolver.TryResolveView(guarded, 8, visible, visible),
                    "preloadOnlyCells", "P-V01.alias-reject");
                Equal(visible, Cells((99, 87)), "P-V01.alias-keeps-existing");
                RejectArgument<ArgumentNullException>(() => StaticCellResolver.TryResolveView(guarded, 8, null!, preload),
                    "visibleCells", "P-V01.null-visible");
                Equal(preload, Cells((-99, -87)), "P-V01.null-visible-keeps-preload");
                RejectArgument<ArgumentNullException>(() => StaticCellResolver.TryResolveView(guarded, 8, visible, null!),
                    "preloadOnlyCells", "P-V01.null-preload");
                Equal(visible, Cells((99, 87)), "P-V01.null-preload-keeps-visible");
                Check(guard.Calls.Count == 0, "P-V01.invalid-target-no-classification");

                Check(StaticCellResolver.TryResolveView(new ViewSpec(rectV, rectU), 16, visible, preload),
                    "P-V01.reuse-after-failure");
                Equal(visible, Cells((0, 0)), "P-V01.reuse-visible");
                Equal(preload, Cells((1, 1)), "P-V01.reuse-preload");
                Check(visible.EnsureCapacity(0) == vCapacity && preload.EnsureCapacity(0) == uCapacity,
                    "P-V01.reuse-keeps-capacity");
                Console.WriteLine("ST-V01 PURE PASS assertions=" + assertions + "; worldInstances=0; providers=N/A");
                return 0;
            }
            catch (InvalidOperationException failure)
            {
                Console.Error.WriteLine("ST-V01 FAIL " + failure.Message);
                return failure.Message.StartsWith("N-V01.", StringComparison.Ordinal) ? 1 : 5;
            }
        }

        private static void TestRingWithL(HashSet<CellKey> visible, HashSet<CellKey> preload, double width, int origin)
        {
            double lower = origin * width;
            double upper = (origin + 6) * width;
            double lo = (origin + 1) * width;
            double hi = (origin + 5) * width;
            var bounds = new ViewRect(lower, lower, upper, upper);
            var lShape = new Footprint(0, new ViewRect(lower, lower, lo, upper), new ViewRect(lower, lower, upper, lo));
            var ring = new Footprint(0, new ViewRect(lower, lower, lo, upper), new ViewRect(hi, lower, upper, upper),
                new ViewRect(lower, lower, upper, lo), new ViewRect(lower, hi, upper, upper));

            Check(StaticCellResolver.TryResolveView(new ViewSpec(bounds, bounds, lShape, ring), width, visible, preload),
                "P-V01.real-dual-classification.accept." + width);
            var expectedV = new HashSet<CellKey>();
            var expectedU = new HashSet<CellKey>();
            var expectedRects = new HashSet<ViewRect>();
            for (int z = origin; z <= origin + 6; z++)
            {
                for (int x = origin; x <= origin + 6; x++)
                {
                    bool inV = x <= origin + 1 || z <= origin + 1;
                    bool inRawU = inV || x >= origin + 4 || z >= origin + 4;
                    if (inV)
                    {
                        expectedV.Add(Static(x, z));
                    }
                    else if (inRawU)
                    {
                        expectedU.Add(Static(x, z));
                    }
                    expectedRects.Add(new ViewRect(x * width, z * width, (x + 1) * width, (z + 1) * width));
                }
            }

            Check(expectedV.Count == 24 && expectedU.Count == 21, "P-V01.oracle-counts." + width);
            Equal(visible, expectedV, "N-V01.VISIBLE_PRIORITY");
            Check(!visible.Overlaps(preload), "N-V01.OVERLAP");
            Equal(preload, expectedU, "P-V01.preload-only-exact." + width);
            Check(!visible.Contains(Static(origin + 2, origin + 2)) &&
                !preload.Contains(Static(origin + 2, origin + 2)), "P-V01.hole-excluded." + width);
            Check(lShape.Calls.Count == 49 && ring.Calls.Count == 49, "P-V01.both-calls." + width);
            Check(new HashSet<ViewRect>(lShape.Calls).SetEquals(expectedRects) &&
                new HashSet<ViewRect>(ring.Calls).SetEquals(expectedRects), "P-V01.actual-rects." + width);
        }

        private static CellKey Static(int x, int z)
        {
            return new CellKey(IndexLayer.Static, x, z);
        }

        private static HashSet<CellKey> Cells(params (int X, int Z)[] points)
        {
            var result = new HashSet<CellKey>();
            foreach ((int x, int z) in points)
            {
                result.Add(Static(x, z));
            }

            return result;
        }

        private static void Equal(HashSet<CellKey> actual, HashSet<CellKey> expected, string label)
        {
            Check(actual.Count == expected.Count && actual.SetEquals(expected), label);
            foreach (CellKey cell in actual)
            {
                Check(cell.Layer == IndexLayer.Static && expected.Contains(cell), label + ".member");
            }
        }

        private static void Seed(HashSet<CellKey> visible, HashSet<CellKey> preload)
        {
            visible.Add(new CellKey(IndexLayer.Coarse, -10, -20));
            preload.Add(new CellKey(IndexLayer.Large, 30, 40));
        }

        private static void Reject(ViewSpec view, double width, HashSet<CellKey> visible, HashSet<CellKey> preload, string label)
        {
            Seed(visible, preload);
            Check(!StaticCellResolver.TryResolveView(view, width, visible, preload), label + ".reject");
            Check(visible.Count == 0 && preload.Count == 0, label + ".both-empty");
        }

        private static void Throwing(ViewSpec view, Footprint failure, HashSet<CellKey> visible, HashSet<CellKey> preload, string label)
        {
            Seed(visible, preload);
            try
            {
                StaticCellResolver.TryResolveView(view, 8, visible, preload);
                Check(false, label + ".throw");
            }
            catch (InvalidOperationException actual) when (ReferenceEquals(actual, failure.Failure))
            {
                Check(failure.Calls.Count == 3, label + ".exact-exception-after-partial");
                Check(visible.Count == 0 && preload.Count == 0, label + ".both-empty");
            }
        }

        private static void RejectArgument<T>(Action action, string paramName, string label) where T : ArgumentException
        {
            try
            {
                action();
            }
            catch (T failure)
            {
                Check(failure.GetType() == typeof(T) && failure.ParamName == paramName, label);
                return;
            }

            Check(false, label);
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
