using System;
using WorldSpatial.V1.Contracts;
using WorldSpatial.V1.Geometry;
using WorldSpatial.V1.Ports;
using WorldSpatial.V1.Precision;
using WorldSpatial.V1.StaticIndex;

namespace WorldSpatial.StaticV2.Independent.E01
{
    /// <summary>仅验证 typed 静态入口，视域精判实际委托给既有 A16 BoxPrecisionView 和 A05 原形。</summary>
    internal static class Program
    {
        private static int assertions;

        /// <summary>真实视域外层调用见证：不替代实际几何算法，不允许动态 B 或粗格证明路径。</summary>
        private sealed class TraceView : IPrecisionView
        {
            private readonly BoxPrecisionView actual;

            public TraceView(long version, WorldBounds bounds, bool heightUnbounded = false)
            {
                Version = version;
                actual = new BoxPrecisionView(Math.Max(0L, version), bounds, heightUnbounded);
            }

            public long Version { get; }
            public int StaticCalls { get; private set; }
            public int DynamicCalls { get; private set; }
            public int ClassifyCalls { get; private set; }
            public StaticGeometry? LastGeometry { get; private set; }

            public RegionCellRelation ClassifyCell(CellKey cell, double cellWidth)
            {
                ClassifyCalls++;
                throw new InvalidOperationException("N-E01.NO_LEGACY_ROUTE");
            }

            public bool Intersects(BodyGeometry body)
            {
                DynamicCalls++;
                throw new InvalidOperationException("N-E01.NO_LEGACY_ROUTE");
            }

            public bool Intersects(StaticGeometry geometry)
            {
                StaticCalls++;
                LastGeometry = geometry;
                return actual.Intersects(geometry);
            }
        }

        public static int Main()
        {
            try
            {
                var owner = new WorldSession(401, 32);
                var observer = new ObserverHandle(owner, 4, 7);
                var evaluator = new StaticPrecisionEvaluator(owner);
                Check(evaluator.Owner == owner, "P-E01.owner");
                StaticGeometry sphere = Sphere(41, new Position(0, 0, 0), 1);
                var key = new StaticKey(owner, 20, 41, 5);
                var tangent = new TraceView(0, new WorldBounds(1, 0, 0, 1, 0, 0));
                Evaluate(evaluator, observer, key, tangent, sphere, true, "P-E01.sphere-tangent");
                Evaluate(evaluator, observer, key, tangent, sphere, true, "P-E01.repeat-same-key-view");
                var corner = new TraceView(1, new WorldBounds(0.9, 0.9, 0.9, 0.95, 0.95, 0.95));
                Evaluate(evaluator, observer, key, corner, sphere, false, "P-E01.sphere-aabb-corner-outside");
                var high = new TraceView(2, new WorldBounds(-0.1, 5, -0.1, 0.1, 6, 0.1));
                Evaluate(evaluator, observer, key, high, sphere, false, "P-E01.real-y-excludes");
                var projected = new TraceView(3, new WorldBounds(-0.1, 5, -0.1, 0.1, 6, 0.1), true);
                Evaluate(evaluator, observer, key, projected, sphere, true, "P-E01.xz-unbounded");

                // 原始静态局部 ID 是 long，不是动态槽；不同场景与正epoch只表示形式身份，本卡不判活性。
                StaticGeometry largeId = Sphere(long.MaxValue, default, 1);
                Evaluate(evaluator, observer, new StaticKey(owner, -1, long.MaxValue, long.MaxValue),
                    tangent, largeId, true, "N-E01.NO_SLOT_NARROWING");
                StaticGeometry negativeId = Sphere(-177, default, 1);
                Evaluate(evaluator, observer, new StaticKey(owner, 0, -177, 1),
                    tangent, negativeId, true, "P-E01.negative-local-zero-scene");
                StaticGeometry zeroId = Sphere(0, default, 1);
                Evaluate(evaluator, observer, new StaticKey(owner, long.MinValue, 0, 1),
                    tangent, zeroId, true, "P-E01.zero-local-signed-scene");
                Evaluate(evaluator, observer, new StaticKey(owner, 21, 41, 5),
                    tangent, sphere, true, "P-E01.same-local-other-scene");
                Evaluate(evaluator, new ObserverHandle(owner, 5, 9), new StaticKey(owner, 20, 41, 6),
                    tangent, sphere, true, "P-E01.other-observer-positive-epoch");
                StaticGeometry moved = Sphere(41, new Position(30, 0, 30), 1);
                Evaluate(evaluator, observer, key, tangent, moved, false, "P-E01.same-id-actual-geometry-different");

                // 平面原始三角形 x+z<=10，外接盒未填补另一半；真实网格路径而非 broad geometry。
                var triangle = new StaticGeometry(new StaticEntity(77, default,
                    new ShapeConfig(ShapeKind.Box, default, new Position(20, 2, 20), 0, 0)),
                    new BakedCell[] { new(0, 0), new(1, 0), new(0, 1) },
                    new Position[] { new(0, 0, 0), new(10, 0, 0), new(0, 0, 10) },
                    new int[] { 0, 1, 2 });
                var triangleKey = new StaticKey(owner, 23, 77, 12);
                Check(triangle.HasOriginalMesh, "P-E01.real-original-mesh");
                Evaluate(evaluator, observer, triangleKey, new TraceView(4, new WorldBounds(2, -0.1, 2, 3, 0.1, 3)),
                    triangle, true, "P-E01.mesh-inside");
                Evaluate(evaluator, observer, triangleKey, new TraceView(5, new WorldBounds(8, -0.1, 8, 9, 0.1, 9)),
                    triangle, false, "P-E01.mesh-empty-aabb-half");
                Evaluate(evaluator, observer, triangleKey, new TraceView(6, new WorldBounds(5, 0, 5, 5, 0, 5)),
                    triangle, true, "P-E01.mesh-closed-edge");

                Reject<ArgumentOutOfRangeException>(() => new StaticPrecisionEvaluator(default), "owner", "P-E01.bad-owner-default");
                Reject<ArgumentOutOfRangeException>(() => new StaticPrecisionEvaluator(new WorldSession(-1, 32)),
                    "owner", "P-E01.bad-world-negative");
                Reject<ArgumentOutOfRangeException>(() => new StaticPrecisionEvaluator(new WorldSession(401, 0)),
                    "owner", "P-E01.bad-owner-session");
                int calls = tangent.StaticCalls;
                Reject<ArgumentOutOfRangeException>(() => evaluator.EvaluateStatic(
                    new ObserverHandle(new WorldSession(402, 32), 4, 7), key, tangent, sphere),
                    "observer", "P-E01.observer-world");
                Reject<ArgumentOutOfRangeException>(() => evaluator.EvaluateStatic(
                    new ObserverHandle(new WorldSession(401, 33), 4, 7), key, tangent, sphere),
                    "observer", "P-E01.observer-session");
                Reject<ArgumentOutOfRangeException>(() => evaluator.EvaluateStatic(
                    new ObserverHandle(owner, -1, 7), key, tangent, sphere), "observer", "P-E01.observer-slot");
                Reject<ArgumentOutOfRangeException>(() => evaluator.EvaluateStatic(
                    new ObserverHandle(owner, 4, 0), key, tangent, sphere), "observer", "P-E01.observer-zero-gen");
                Reject<ArgumentOutOfRangeException>(() => evaluator.EvaluateStatic(
                    new ObserverHandle(owner, 4, -1), key, tangent, sphere), "observer", "P-E01.observer-negative-gen");
                Reject<ArgumentOutOfRangeException>(() => evaluator.EvaluateStatic(default, key, tangent, sphere),
                    "observer", "P-E01.observer-default");
                Reject<ArgumentOutOfRangeException>(() => evaluator.EvaluateStatic(observer,
                    new StaticKey(new WorldSession(402, 32), 20, 41, 5), tangent, sphere),
                    "key", "P-E01.key-world");
                Reject<ArgumentOutOfRangeException>(() => evaluator.EvaluateStatic(observer,
                    new StaticKey(new WorldSession(401, 33), 20, 41, 5), tangent, sphere),
                    "key", "P-E01.key-session");
                Reject<ArgumentOutOfRangeException>(() => evaluator.EvaluateStatic(observer,
                    new StaticKey(owner, 20, 41, 0), tangent, sphere), "key", "P-E01.key-zero-epoch");
                Reject<ArgumentOutOfRangeException>(() => evaluator.EvaluateStatic(observer,
                    new StaticKey(owner, 20, 41, -1), tangent, sphere), "key", "P-E01.key-negative-epoch");
                Reject<ArgumentOutOfRangeException>(() => evaluator.EvaluateStatic(observer, default, tangent, sphere),
                    "key", "P-E01.key-default");
                Reject<ArgumentOutOfRangeException>(() => evaluator.EvaluateStatic(observer,
                    new StaticKey(owner, 20, 42, 5), tangent, sphere), "key", "P-E01.local-id-mismatch");
                Reject<ArgumentOutOfRangeException>(() => evaluator.EvaluateStatic(observer,
                    new StaticKey(owner, 20, long.MaxValue, 5), tangent, sphere), "key", "P-E01.long-id-mismatch");
                Reject<ArgumentNullException>(() => evaluator.EvaluateStatic(observer, key, null!, sphere),
                    "view", "P-E01.null-view");
                Reject<ArgumentNullException>(() => evaluator.EvaluateStatic(observer, key, tangent, null!),
                    "geometry", "P-E01.null-geometry");
                var badVersion = new TraceView(-1, new WorldBounds(-1, -1, -1, 1, 1, 1));
                Reject<ArgumentOutOfRangeException>(() => evaluator.EvaluateStatic(observer, key, badVersion, sphere),
                    "view", "P-E01.bad-version");
                Check(badVersion.StaticCalls == 0 && badVersion.DynamicCalls == 0 && badVersion.ClassifyCalls == 0,
                    "P-E01.bad-version-no-intersect");
                Check(tangent.StaticCalls == calls && tangent.DynamicCalls == 0 && tangent.ClassifyCalls == 0,
                    "P-E01.invalid-does-not-touch-view");
                Console.WriteLine("ST-E01 TYPED PASS assertions=" + assertions + "; worldInstances=0; providers=N/A");
                return 0;
            }
            catch (InvalidOperationException failure)
            {
                Console.Error.WriteLine("ST-E01 FAIL " + failure.Message);
                return failure.Message.StartsWith("N-E01.", StringComparison.Ordinal) ? 1 : 5;
            }
        }

        private static StaticGeometry Sphere(long localId, Position center, double radius)
        {
            return new StaticGeometry(new StaticEntity(localId, center,
                new ShapeConfig(ShapeKind.Sphere, default, default, radius, 0)), new BakedCell[] { new(0, 0) },
                Array.Empty<Position>(), Array.Empty<int>());
        }

        private static void Evaluate(StaticPrecisionEvaluator evaluator, ObserverHandle observer, StaticKey key,
            TraceView view, StaticGeometry geometry, bool expected, string label)
        {
            int before = view.StaticCalls;
            PrecisionResult result;
            try
            {
                result = evaluator.EvaluateStatic(observer, key, view, geometry);
            }
            catch (ArgumentOutOfRangeException) when (label == "N-E01.NO_SLOT_NARROWING")
            {
                throw new InvalidOperationException(label);
            }

            Check(result.IsVisible == expected && result.Verdict == (expected ? PrecisionVerdict.Visible : PrecisionVerdict.Outside), label);
            Check(result.Decision == PrecisionDecision.ExactGeometry, "N-E01.NO_LEGACY_ROUTE");
            Check(!result.FromCache && !result.BodyBuilt && view.StaticCalls == before + 1, "N-E01.NO_LEGACY_CACHE");
            Check(ReferenceEquals(geometry, view.LastGeometry) && view.DynamicCalls == 0 && view.ClassifyCalls == 0,
                "N-E01.NO_LEGACY_ROUTE");
        }

        private static void Reject<T>(Action action, string parameter, string label) where T : ArgumentException
        {
            try
            {
                action();
            }
            catch (T failure)
            {
                Check(failure.GetType() == typeof(T) && failure.ParamName == parameter, label);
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
