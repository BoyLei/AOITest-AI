using System;
using WorldSpatial.V1.Contracts;
using WorldSpatial.V1.Geometry;
using WorldSpatial.V1.Ports;
using WorldSpatial.V1.StaticIndex;
using WorldSpatial.V1.StaticObservers;

namespace WorldSpatial.V1.Precision.DevSelfTest.Lifecycle
{
    /// <summary>用 A04 成员工作差和 V03 真实句柄验证 A16 缓存生命周期、临时读取及异常恢复。</summary>
    internal static class Program
    {
        /// <summary>跨两格的解析盒，两个场景共享局部编号，重载只改变实际高度。</summary>
        private sealed class Scene(long id, double y) : IStaticSceneData
        {
            private static readonly BakedCell[] cells = [new(0, 0), new(1, 0)];
            public long SceneId => id;
            public int Count => 1;
            public StaticEntity At(int index) => new(7, new(8, y, 4), new(ShapeKind.Box, default, new(2, 2, 2), 0, 0));
            public ReadOnlySpan<BakedCell> OccupiedCells(int index) => cells;
            public ReadOnlySpan<Position> OriginalVertices(int index) => default;
            public ReadOnlySpan<int> OriginalTriangles(int index) => default;
        }

        /// <summary>在真实盒视域的分类和静态相交入口插入回调，记录本次使用的原形。</summary>
        private sealed class Trace(long version, double y) : IPrecisionView
        {
            private readonly BoxPrecisionView box = new(version, new(7, y, 3, 9, y + 1, 5));
            public long Version => box.Version;
            public Action? OnClassify { get; init; }
            public Action? OnExact { get; init; }
            public StaticGeometry? Last { get; private set; }

            public RegionCellRelation ClassifyCell(CellKey cell, double cellWidth)
            {
                OnClassify?.Invoke();
                return box.ClassifyCell(cell, cellWidth);
            }

            public bool Intersects(BodyGeometry body) => throw new InvalidOperationException("dynamic body");

            public bool Intersects(StaticGeometry geometry)
            {
                Last = geometry;
                OnExact?.Invoke();
                return box.Intersects(geometry);
            }
        }

        private static void Check(bool condition, string label)
        {
            if (!condition)
            {
                throw new InvalidOperationException(label);
            }
        }

        private static void Main()
        {
            WorldSession owner = new(1, 1);
            StaticSpatialIndex index = new(owner, 2);
            StaticGeometrySource source = new(index, 8);
            StaticPrecisionEvaluator evaluator = new(owner);
            StaticObserverCellDirectory directory = new(owner, 8);
            ViewRect rect = new(0, 0, 15, 7);
            ViewSpec spec = new(rect, rect);
            ObserverHandle first = directory.RegisterObserver(spec);
            ObserverHandle second = directory.RegisterObserver(spec);
            Check(first != default && second != default && first != second, "register");
            Check(index.StageImport(new Scene(1, 0)) == WriteStatus.Queued
                && index.StageImport(new Scene(2, 0)) == WriteStatus.Queued
                && index.BeginStagedCommit() == StaticCommitStatus.Changed, "import");
            evaluator.BeginCacheCommit(index.PreparedMembershipChanges, []);
            evaluator.CompleteCacheCommit();
            index.CompleteStagedCommit();
            Check(index.TryResolve(1, 7, out StaticKey old), "old key");
            Check(index.TryResolve(2, 7, out StaticKey other), "other key");

            void Read(ObserverHandle observer, StaticKey key, Trace view, bool hit = false,
                bool temporary = false, bool visible = true)
            {
                Check(evaluator.TryEvaluateStatic(observer, key, view, source, temporary, out PrecisionResult result)
                    && result.FromCache == hit && result.IsVisible == visible && !result.BodyBuilt
                    && result.Decision == PrecisionDecision.ExactGeometry,
                    $"observer {observer.Slot}, scene {key.SceneId}, view {view.Version}, hit={hit}, temporary={temporary}");
            }

            Trace near = new(1, 0);
            Trace probe = new(1, 0);
            var empty = evaluator.Diagnostics;
            Read(first, old, probe, temporary: true);
            Check(evaluator.Diagnostics == empty && probe.Last != null, "temporary cold miss");
            Read(first, old, near);
            Check(near.Last != null && !ReferenceEquals(probe.Last, near.Last), "temporary geometry discarded");
            Read(second, old, near);
            Read(first, other, near);
            Read(second, other, near);
            var warm = evaluator.Diagnostics;
            Check(warm.CachedResultCount == 4 && warm.EvaluationCount == 4 && warm.CacheMissCount == 4
                && warm.ExactTestCount == 4 && warm.CacheHitCount == 0, "four independent pairs");
            Read(first, old, near, hit: true, temporary: true);
            Read(first, old, new(2, 20), temporary: true, visible: false);
            Check(evaluator.Diagnostics == warm, "temporary hit and changed view");

            int rejected = 0;
            void Reenter()
            {
                Check(!evaluator.TryEvaluateStatic(second, other, near, source, out var nested)
                    && nested == default && evaluator.Diagnostics == warm, "nested read");
                rejected++;
            }

            InvalidOperationException fault = new("view fault");
            Trace broken = new(2, 20)
            {
                OnClassify = Reenter,
                OnExact = () =>
                {
                    Reenter();
                    throw fault;
                }
            };
            try
            {
                Read(first, old, broken, visible: false);
                throw new InvalidOperationException("view fault swallowed");
            }
            catch (InvalidOperationException error) when (ReferenceEquals(error, fault))
            {
                Check(rejected >= 2 && evaluator.Diagnostics == warm, "callback guard and exception rollback");
            }

            Check(index.StageUnload(1) == WriteStatus.Queued, "pending unload");
            Read(first, old, near, hit: true);
            index.AbortStaged();
            Read(second, old, near, hit: true);
            var before = evaluator.Diagnostics;
            Check(before.CacheHitCount == 2 && before.CachedResultCount == 4, "abort keeps old entries");

            void BeginReload()
            {
                Check(index.StageUnload(1) == WriteStatus.Queued && index.StageImport(new Scene(1, 20)) == WriteStatus.Queued
                    && index.BeginStagedCommit() == StaticCommitStatus.Changed && index.PreparedMembershipChanges.Length == 4,
                    "two real removes and two adds");
                evaluator.BeginCacheCommit(index.PreparedMembershipChanges, [first]);
                Check(evaluator.PendingCacheUndoCount == 3 && evaluator.Diagnostics.CachedResultCount == 1
                    && evaluator.Diagnostics.CacheInvalidationCount == before.CacheInvalidationCount, "overlap counted once");
                Check(!evaluator.TryEvaluateStatic(second, other, near, source, out var blocked)
                    && blocked == default, "no callbacks in install");
            }

            BeginReload();
            evaluator.RollbackCacheCommit();
            index.RollbackStagedCommit();
            Check(evaluator.PendingCacheUndoCount == 0 && evaluator.Diagnostics == before, "rollback diagnostics");
            Read(first, old, near, hit: true);
            Read(second, old, near, hit: true);
            Read(first, other, near, hit: true);
            Read(second, other, near, hit: true);

            BeginReload();
            Check(directory.UnregisterObserver(first) == WriteStatus.Queued, "retire");
            evaluator.CompleteCacheCommit();
            index.CompleteStagedCommit();
            Check(evaluator.PendingCacheUndoCount == 0 && evaluator.Diagnostics.CachedResultCount == 1
                && evaluator.Diagnostics.CacheInvalidationCount == before.CacheInvalidationCount + 3, "commit removals");
            Read(second, other, near, hit: true);
            Check(!evaluator.TryEvaluateStatic(second, old, near, source, out var stale) && stale == default, "retired key");
            Check(index.TryResolve(1, 7, out StaticKey fresh) && fresh.SceneEpoch > old.SceneEpoch, "new epoch");
            Read(second, fresh, near, visible: false);
            ObserverHandle next = directory.RegisterObserver(spec);
            Check(next.Slot == first.Slot && next.Generation > first.Generation, "reused slot");
            Read(next, other, near);
            Read(next, other, near, hit: true);
            Read(next, other, new(2, 20), visible: false);
            Check(evaluator.Diagnostics.CacheInvalidationCount == 4, "normal view replacement");

            // 迟到的旧代退役不影响同槽新代。随后只注销新观察者，不触碰场景或其他观察者。
            evaluator.BeginCacheCommit([], [first]);
            Check(evaluator.PendingCacheUndoCount == 0, "retired generation cannot remove successor");
            evaluator.CompleteCacheCommit();
            Read(next, other, new(2, 20), hit: true, visible: false);
            Check(directory.UnregisterObserver(next) == WriteStatus.Queued, "retire successor");
            evaluator.BeginCacheCommit([], [next]);
            Check(evaluator.PendingCacheUndoCount == 1, "observer-only removal");
            evaluator.CompleteCacheCommit();
            Read(second, other, near, hit: true);
            Read(second, fresh, near, hit: true, visible: false);
            var final = evaluator.Diagnostics;
            Check(final.CachedResultCount == 2 && final.CacheInvalidationCount == 5
                && final.EvaluationCount == 18 && final.CacheMissCount == 7 && final.CacheHitCount == 11
                && final.ExactTestCount == 7, "only successful normal reads counted");
            Console.WriteLine($"Static lifecycle smoke PASS (4 pairs, 3 overlapping removals, rollback, reload, " +
                $"temporary reads, {rejected} rejected recursive calls). {final}");
        }
    }
}
