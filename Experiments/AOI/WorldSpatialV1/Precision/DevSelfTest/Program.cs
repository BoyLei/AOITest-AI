using System;
using System.Collections.Generic;
using WorldSpatial.V1.Contracts;
using WorldSpatial.V1.Geometry;
using WorldSpatial.V1.Ports;
using WorldSpatial.V1.Precision;
using WorldSpatial.V1.StaticIndex;

namespace WorldSpatial.V1.Precision.DevSelfTest
{
    /// <summary>从真实 A04 导入到 A16 结果的静态精判冒烟，不涉及宿主事务。</summary>
    internal static class Program
    {
        /// <summary>一个场景一个对象，不同场景故意复用同一长整型局部编号。</summary>
        private sealed class Scene(long sceneId, Position origin, ShapeConfig shape, BakedCell[] cells,
            Position[]? vertices = null, int[]? triangles = null) : IStaticSceneData
        {
            public long SceneId => sceneId;
            public int Count => 1;
            public StaticEntity At(int index) => new(long.MaxValue, origin, shape);
            public ReadOnlySpan<BakedCell> OccupiedCells(int index) => cells;
            public ReadOnlySpan<Position> OriginalVertices(int index) => vertices;
            public ReadOnlySpan<int> OriginalTriangles(int index) => triangles;
        }

        /// <summary>仅记录真实盒视域的调用路径和格宽，拒绝动态原形。</summary>
        private sealed class Trace(BoxPrecisionView box, double width) : IPrecisionView
        {
            public long Version => box.Version;
            public int Cells { get; private set; }
            public int Exact { get; private set; }
            public StaticGeometry? Last { get; private set; }

            public RegionCellRelation ClassifyCell(CellKey cell, double cellWidth)
            {
                Check(cell.Layer == IndexLayer.Static && cellWidth == width, "static grid");
                Cells++;
                return box.ClassifyCell(cell, cellWidth);
            }

            public bool Intersects(BodyGeometry body) => throw new InvalidOperationException("dynamic body");

            public bool Intersects(StaticGeometry geometry)
            {
                Exact++;
                Last = geometry;
                return box.Intersects(geometry);
            }
        }

        private static void Check(bool valid, string label)
        {
            if (!valid)
            {
                throw new InvalidOperationException(label);
            }
        }

        private static StaticKey Import(StaticSpatialIndex index, Scene scene)
        {
            Check(index.Import(scene) == WriteStatus.Queued, "import");
            Check(index.TryResolve(scene.SceneId, long.MaxValue, out StaticKey key), "resolve");
            return key;
        }

        private static void Main()
        {
            WorldSession owner = new(1, 1);
            StaticSpatialIndex index = new(owner, 2);
            StaticGeometrySource source = new(index, 8);
            StaticPrecisionEvaluator evaluator = new(owner);
            ObserverHandle observer = new(owner, 7, 1);
            int reads = 0;

            void Read(StaticKey key, Trace view, bool visible, PrecisionDecision decision, bool hit = false)
            {
                int cells = view.Cells;
                int exact = view.Exact;
                Check(evaluator.TryEvaluateStatic(observer, key, view, source,
                    out PrecisionResult result) && result.IsVisible == visible && result.Decision == decision
                    && result.FromCache == hit && !result.BodyBuilt
                    && view.Exact - exact == (!hit && decision == PrecisionDecision.ExactGeometry ? 1 : 0)
                    && (hit ? cells == view.Cells : decision == PrecisionDecision.ExactGeometry || cells < view.Cells),
                    $"scene {key.SceneId}, view {view.Version}, expected {decision}, visible={visible}, hit={hit}");
                Console.WriteLine($"scene={key.SceneId} observerGen={observer.Generation} revision={view.Version} " +
                    $"verdict={result.Verdict} decision={result.Decision} cached={result.FromCache} " +
                    $"cells={view.Cells - cells} exact={view.Exact - exact} body={result.BodyBuilt}");
                reads++;
            }

            const PrecisionDecision Exact = PrecisionDecision.ExactGeometry;
            Scene mesh = new(1, new(8, 2, 8), new(ShapeKind.Box, default, new(14, 0, 14), 0, 0),
                [new(0, 0), new(1, 0), new(0, 1)],
                [new(1, 2, 1), new(15, 2, 1), new(15, 2, 5), new(5, 2, 5), new(5, 2, 15), new(1, 2, 15)],
                [0, 1, 2, 0, 2, 3, 0, 3, 4, 0, 4, 5]);
            StaticKey arm = Import(index, mesh);
            HashSet<StaticKey> candidates = new();
            index.Query([new(1, 0)], candidates);
            Check(candidates.Contains(arm) && index.LargeCount == 1, "real Large candidate");
            Trace hole = new(new(1, new(9, 1, 9, 11, 3, 11)), 8);
            Read(arm, hole, false, Exact);
            Check(source.TryGet(arm, out var input) && !input.IsComplete && input.Key == arm
                && ReferenceEquals(input.Geometry, hole.Last) && input.Geometry.OriginalVertices.SequenceEqual(mesh.OriginalVertices(0))
                && input.Geometry.OriginalTriangles.SequenceEqual(mesh.OriginalTriangles(0))
                && input.Geometry.OccupiedCells.Length == 3 && hole.Cells == 0 && hole.Exact == 1, "frozen L");
            index.Query([new(1, 1)], candidates);
            Check(candidates.Count == 0, "hole remains unregistered");

            StaticKey sphere = Import(index, new(2, new(3, 3, 3), new(ShapeKind.Sphere, default, default, 1, 0), [new(0, 0)]));
            Read(arm, hole, false, Exact, hit: true);
            observer = observer with { Generation = 2 };
            Read(arm, hole, false, Exact);
            Trace low = new(new(2, new(9, 1, 2, 11, 3, 4)), 8);
            Read(arm, low, true, Exact);
            Check(ReferenceEquals(hole.Last, low.Last), "stable mesh after unrelated import");
            WorldBounds high = new(9, 4, 2, 11, 5, 4);
            Read(arm, new(new(3, high), 8), false, Exact);
            Read(arm, new(new(4, high, true), 8), true, Exact);
            Read(sphere, new(new(5, new(3.9, 3.9, 3.9, 4, 4, 4)), 8), false, Exact);
            Read(sphere, new(new(6, new(4, 3, 3, 4, 3, 3)), 8), true, Exact);

            StaticKey point = Import(index, new(3, new(-double.Epsilon, 0, -8), default, [new(-1, -1)]));
            Read(point, new(new(7, new(-8, 0, -8, 0, 0, 0), true), 8), true, PrecisionDecision.FullInsideProof);
            Read(point, new(new(8, new(2, 0, 2, 3, 0, 3)), 8), false, PrecisionDecision.FullOutsideProof);
            Read(point, new(new(9, new(-1, 0, -8, 0, 0, -8)), 8), true, Exact);

            // 最大端点恰在 +8，等量的其他格不能替代缺失的 (1,0)。
            StaticKey line = Import(index, new(4, new(7, 0, 1), new(ShapeKind.Box, default, new(2, 0, 0), 0, 0),
                [new(0, 0), new(1, 1)]));
            Check(source.TryGet(line, out var missing) && !missing.IsComplete, "closed range");
            Read(line, new(new(10, new(8, 0, 1, 8, 0, 1)), 8), true, Exact);

            // 平面完整跨两格。全内可证明，只覆盖第一格时第二格贴边，须回到原形。
            StaticKey plane = Import(index, new(7, new(8, 0, 3), new(ShapeKind.Box, default, new(4, 0, 4), 0, 0),
                [new(1, 0), new(0, 0), new(1, 0)]));
            Trace both = new(new(11, new(0, 0, 0, 16, 0, 8), true), 8);
            Read(plane, both, true, PrecisionDecision.FullInsideProof);
            Check(both.Cells == 2, "both occupied cells classified once");
            Read(plane, both, true, PrecisionDecision.FullInsideProof, hit: true);
            Read(plane, new(new(12, new(0, 0, 0, 8, 0, 8), true), 8), true, Exact);

            BakedCell[] many = new BakedCell[4097];
            for (int i = 0; i < many.Length; i++)
            {
                many[i] = new(i, 0);
            }
            StaticKey longLine = Import(index, new(6, new(16384, 0, 1),
                new(ShapeKind.Box, default, new(32768, 0, 0), 0, 0), many));
            Trace all = new(new(13, new(0, 0, 0, 32776, 0, 8), true), 8);
            Read(longLine, all, true, Exact);
            Check(all.Cells == 0 && all.Exact == 1, "proof budget");
            source = new(index, 8, proofVersion: 2);
            Read(longLine, all, true, Exact);
            Read(longLine, all, true, Exact, hit: true);

            StaticKey overflow = Import(index, new(5, new(double.MaxValue, 0, 0),
                new(ShapeKind.Sphere, default, default, double.MaxValue, 0), [new(0, 0)]));
            Check(!evaluator.TryEvaluateStatic(observer, overflow, hole, source, out var invalid)
                && invalid == default && index.TryGet(overflow, out _), "unavailable original");
            Check(index.Unload(6) == WriteStatus.Queued && !evaluator.TryEvaluateStatic(observer, longLine, all, source,
                out var stale) && stale == default, "stale epoch");

            WorldSession other = new(2, 1);
            StaticSpatialIndex wide = new(other, 2);
            StaticKey mid = Import(wide, new(1, new(8, 0, 8), default, [new(0, 0)]));
            Trace full = new(new(1, new(0, 0, 0, 16, 0, 16), true), 16);
            Check(new StaticPrecisionEvaluator(other).TryEvaluateStatic(new(other, 7, 1), mid, full, new(wide, 16),
                out var proof) && proof.Decision == PrecisionDecision.FullInsideProof && proof.IsVisible
                && !proof.BodyBuilt && full.Cells == 1 && full.Exact == 0, "16m grid");
            Console.WriteLine($"Static precision smoke PASS ({reads + 1} evaluations, overflow and stale key rejected)");
        }
    }
}
