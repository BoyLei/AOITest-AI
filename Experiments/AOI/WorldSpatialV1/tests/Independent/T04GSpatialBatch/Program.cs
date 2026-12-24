using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Security.Cryptography;
using WorldSpatial.V1.Contracts;
using WorldSpatial.V1.DynamicBackend.FatRegion;
using WorldSpatial.V1.Geometry;
using WorldSpatial.V1.Membership.Delta;
using WorldSpatial.V1.Membership.LayerRouter;
using WorldSpatial.V1.Ports;
using WorldSpatial.V1.Precision;
using WorldSpatial.V1.Prediction.Safety;

namespace WorldSpatial.T04.GSpatialBatch.Independent
{
    /// <summary>G01/G02、G03、G06产品桥在真实A08/A07/A05/A16上的一次局部验证，不包含共享宿主接线。</summary>
    internal static class Program
    {
        private static readonly CellKey c0 = new(IndexLayer.Coarse, 0, 0);
        private static readonly CellKey c1 = new(IndexLayer.Coarse, 1, 0);
        private static readonly CellKey c2 = new(IndexLayer.Coarse, 2, 0);
        private static readonly CellKey c3 = new(IndexLayer.Coarse, 3, 0);
        private static readonly CellKey fine0 = new(IndexLayer.Fine, 0, 0);
        private static readonly CellKey large = new(IndexLayer.Large, 0, 0);
        private static readonly ShapeConfig small = new(ShapeKind.Box, default, new Position(1, 1, 1), 0, 0);
        private static readonly ShapeConfig wide = new(ShapeKind.Box, default, new Position(10, 1, 1), 0, 0);
        private static readonly HashSet<string> labels = new(StringComparer.Ordinal);
        private static int passed;
        private static int failed;
        private static int errors;
        private static string group = "";

        private static int Main(string[] args)
        {
            if (args.Length != 0)
            {
                Console.Error.WriteLine("REJECT G_BATCH.ARGUMENT");
                return 2;
            }

            foreach (Assembly asm in new[] { typeof(FatRegionBackend).Assembly, typeof(CellMembershipIndex).Assembly,
                typeof(DynamicLayerRouter).Assembly, typeof(LocalPrecisionEvaluator).Assembly, typeof(OnDemandGeometry).Assembly, typeof(SafetyWindowBook).Assembly })
            {
                Console.WriteLine("DLL " + asm.GetName().Name + " " + Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(asm.Location))).ToLowerInvariant()
                    + " " + asm.Location);
            }

            Run("A08_A06_BRIDGE", SpatialBridge);
            Run("A07_ROUTE", RouteBridge);
            Run("A16_OUTER", PrecisionOuter);
            Run("A16_FAILURE", PrecisionFault);
            Console.WriteLine("SUMMARY assertions=" + (passed + failed) + " passed=" + passed + " failures=" + failed + " errors=" + errors);
            return errors != 0 ? 3 : failed != 0 ? 1 : 0;
        }

        private static void Run(string name, Action test)
        {
            group = name;
            Console.WriteLine("CASE " + name);
            try
            {
                test();
            }
            catch (AssertionFailure)
            {
                // 单场景失败之后继续其它独立场景，保留实际红。
            }
            catch (Exception error)
            {
                errors++;
                Console.Error.WriteLine("UNEXPECTED " + name + " " + error);
            }
        }

        private static void SpatialBridge()
        {
            WorldSession owner = new(20100, 1);
            var index = new CellMembershipIndex(owner);
            var geometry = new OnDemandGeometry();
            var backend = new FatRegionBackend(owner, index, geometry, new FatRegionSettings(IndexLayer.Coarse, 8, 0.25, 1000, 200));
            EntityHandle e = new(owner, 0, 1);
            EntityHandle n = new(owner, 1, 1);
            Check("REGISTER", backend.Register(e, Pose(e, 8, 1), wide, null, 0).Outcome == FatRegionOutcome.Registered
                && backend.Register(n, Pose(n, 4, 1), small, null, 0).Outcome == FatRegionOutcome.Registered);
            FatRegionSnapshot original = Region(backend, e);
            FatRegionSnapshot neighbor = Region(backend, n);
            Check("REAL_WIDE_OLD_G", Cells(original, c0, c1) && Members(index, c0, e, n) && Members(index, c1, e)
                && Members(index, c2) && Members(index, c3) && original.FatBounds.MinX == 2.75 && original.FatBounds.MaxX == 13.25);
            var i0 = IndexCounts(index);
            var g0 = GeometryCounts(geometry);
            var a0 = RegionCounts(backend);
            Begin(geometry, "BeginGeometryTransaction");
            Begin(backend, "BeginSpatialTransaction");
            int calls = 0;
            CellKey first = default;
            BucketHook(index, (cell, handle) =>
            {
                if (handle != e)
                {
                    throw new InvalidOperationException("Unexpected neighbor write");
                }

                if (++calls == 1)
                {
                    first = cell;
                    return false;
                }

                Check("FIRST_REAL_REMOVAL_SECOND_REJECT", calls == 2 && cell != first && (first == c0 || first == c1)
                    && (first == c0 ? Members(index, c0, n) : Members(index, c1))
                    && (cell == c0 ? Members(index, c0, e, n) : Members(index, c1, e)));
                return true;
            });
            FatRegionResult rejected;
            try
            {
                rejected = backend.ApplyActual(e, Pose(e, 24, 2), wide, 20);
            }
            finally
            {
                BucketHook(index, null);
            }

            Check("REAL_A08_REJECTION", rejected.Outcome == FatRegionOutcome.MembershipRejected && calls == 2
                && SameRegion(original, Region(backend, e)) && backend.RecheckCount == a0.Recheck + 1
                && geometry.RegistrationScalarCount == g0.Scalars + 1);
            Begin(backend, "RollbackSpatialTransaction");
            Begin(geometry, "RollbackGeometryTransaction");
            Check("BOTH_G_AND_COUNTERS_EXACT", SameRegion(original, Region(backend, e)) && SameRegion(neighbor, Region(backend, n))
                && IndexCounts(index) == i0 && RegionCounts(backend) == a0 && GeometryCounts(geometry) == g0
                && backend.IsReservationCurrent(original.Reservation));
            Check("REAL_OLD_BUCKETS_RESTORED", Members(index, c0, e, n) && Members(index, c1, e)
                && Members(index, c2) && Members(index, c3));
            Begin(geometry, "BeginGeometryTransaction");
            Begin(backend, "BeginSpatialTransaction");
            FatRegionResult result = backend.ApplyActual(e, Pose(e, 24, 2), wide, 20);
            Check("REAL_MOVE_AFTER_ABORT", result.Outcome == FatRegionOutcome.Rebuilt && result.AddedCells == 2 && result.RemovedCells == 2
                && Cells(Region(backend, e), c2, c3));
            Begin(backend, "CompleteSpatialTransaction");
            Begin(geometry, "CompleteGeometryTransaction");
            Check("COMMIT_NEW_G", Members(index, c0, n) && Members(index, c1) && Members(index, c2, e) && Members(index, c3, e)
                && Region(backend, e).Pose.PoseVersion == 2 && SameRegion(neighbor, Region(backend, n)));
        }

        private static void RouteBridge()
        {
            WorldSession owner = new(20101, 1);
            var router = new DynamicLayerRouter(owner, new LayerPolicy(1, 1, 2));
            var index = (CellMembershipIndex)Field(router, "membership");
            EntityHandle e = new(owner, 0, 1);
            EntityHandle n = new(owner, 1, 1);
            Check("REGISTER", router.ApplyCoverage(e, new[] { new BakedCell(0, 0) }).Route == DynamicRoute.Fine
                && router.ApplyCoverage(n, new[] { new BakedCell(0, 0) }).Route == DynamicRoute.Fine
                && Members(index, fine0, e, n));
            var i0 = IndexCounts(index);
            long originalMigrations = router.RouteMigrations;
            Begin(router, "BeginRouteTransaction");
            LayerDecision coarse = router.ApplyCoverage(e, new[] { new BakedCell(0, 0), new BakedCell(1, 0) });
            LayerDecision big = router.ApplyCoverage(e, new[] { new BakedCell(0, 0), new BakedCell(2, 0) });
            Check("FINE_COARSE_LARGE_REAL", coarse.Route == DynamicRoute.Coarse && coarse.RouteChanged && big.Route == DynamicRoute.Large
                && Members(index, large, e) && Members(index, fine0, n) && router.RouteMigrations == originalMigrations + 2);
            object route0 = RouteEntry(router, e);
            LayerDecision far = router.ApplyCoverage(e, new[] { new BakedCell(10, 0), new BakedCell(14, 0) });
            Check("UNCHANGED_BUCKET_NEW_LARGE_BOUNDS", far.Status == LayerRouteStatus.Unchanged && far.Route == DynamicRoute.Large
                && ReadRouteBound(route0, "MinX") == 0 && ReadRouteBound(RouteEntry(router, e), "MinX") == 10
                && router.RouteMigrations == originalMigrations + 2);
            Begin(router, "RollbackRouteTransaction");
            Check("ROUTE_AND_MEMBERSHIP_RESTORED", router.TryGetRoute(e, out DynamicRoute r) && r == DynamicRoute.Fine
                && IndexCounts(index) == i0 && router.RouteMigrations == originalMigrations && ReadRouteBound(RouteEntry(router, e), "MinX") == 0);
            Check("NEIGHBOR_AND_NO_LARGE", Members(index, fine0, e, n) && Members(index, c0) && Members(index, large));
            var i1 = IndexCounts(index);
            Begin(router, "BeginRouteTransaction");
            int calls = 0;
            BucketHook(index, (cell, handle) =>
            {
                Check("HOOK_ACTUAL_ID_" + (calls + 1), handle == e);
                if (++calls == 1)
                {
                    return false;
                }

                Check("FIRST_FINE_REMOVAL_BEFORE_REJECT", cell == c0 && Members(index, fine0, n) && Members(index, c0));
                return true;
            });
            LayerDecision failedRoute;
            try
            {
                failedRoute = router.ApplyCoverage(e, new[] { new BakedCell(0, 0), new BakedCell(1, 0) });
            }
            finally
            {
                BucketHook(index, null);
            }

            Check("REAL_LAYER_CONFLICT", failedRoute.Status == LayerRouteStatus.Conflict && failedRoute.Route == DynamicRoute.Fine && calls == 2);
            Begin(router, "RollbackRouteTransaction");
            Check("FAILED_ROUTE_AND_REAL_MEMBERS_RESTORE", IndexCounts(index) == i1 && router.RouteMigrations == originalMigrations
                && router.TryGetRoute(e, out DynamicRoute old) && old == DynamicRoute.Fine
                && Members(index, fine0, e, n) && Members(index, c0));
            Begin(router, "BeginRouteTransaction");
            Check("SUCCESSFUL_NEXT_ROUTE", router.ApplyCoverage(e, new[] { new BakedCell(0, 0), new BakedCell(1, 0) }).Route == DynamicRoute.Coarse);
            Begin(router, "CompleteRouteTransaction");
            Check("COMPLETE_REAL_ROUTE", Members(index, c0, e) && Members(index, fine0, n) && router.RouteMigrations == originalMigrations + 1);
        }

        private static void PrecisionOuter()
        {
            WorldSession owner = new(20102, 1);
            var evaluator = new LocalPrecisionEvaluator(owner, 8);
            ObserverHandle o = new(owner, 0, 1);
            ObserverHandle other = new(owner, 1, 1);
            EntityHandle e = new(owner, 0, 1);
            EntityHandle n = new(owner, 1, 1);
            BoxPrecisionView view = View(1);
            var coverage = new PrecisionCoverage(IndexLayer.Coarse, 1, false, new[] { c0 });
            Check("ORIGINAL_REAL_EXACT", evaluator.EvaluateDynamic(o, e, view, coverage, Pose(e, 4, 1), small).Decision == PrecisionDecision.ExactGeometry
                && evaluator.EvaluateDynamic(other, n, view, coverage, Pose(n, 5, 1), small).Decision == PrecisionDecision.ExactGeometry);
            IDictionary cache = (IDictionary)Field(evaluator, "cache");
            IDictionary bodies = (IDictionary)Field(evaluator.Geometry, "bodies");
            object old = cache[(o, e)]!;
            object oldNeighbor = cache[(other, n)]!;
            object oldBody = bodies[e]!;
            object neighborBody = bodies[n]!;
            var a0 = PrecisionCounts(evaluator);
            var g0 = GeometryCounts(evaluator.Geometry);
            Begin(evaluator, "BeginPrecisionTransaction");
            PrecisionResult moved = evaluator.EvaluateDynamic(o, e, view, coverage, Pose(e, 4.25, 2), small);
            object working = cache[(o, e)]!;
            object workingBody = bodies[e]!;
            Check("WORKING_REAL_CACHE_AND_B", moved.IsVisible && moved.BodyBuilt && !moved.FromCache
                && !ReferenceEquals(old, working) && !ReferenceEquals(oldBody, workingBody));
            var aw = PrecisionCounts(evaluator);
            var gw = GeometryCounts(evaluator.Geometry);
            PrecisionResult temporary = Temporary(evaluator, o, e, view, coverage, Pose(e, 20, 3));
            Check("P06_TEMP_STILL_NO_EFFECT_INSIDE_OUTER", !temporary.IsVisible && PrecisionCounts(evaluator) == aw
                && GeometryCounts(evaluator.Geometry) == gw && ReferenceEquals(working, cache[(o, e)])
                && ReferenceEquals(workingBody, bodies[e]));
            Check("ACTUAL_INVALIDATION_OF_MATCHING_KEY", evaluator.InvalidateEntity(e) == 1 && evaluator.Geometry.Invalidate(e)
                && !cache.Contains((o, e)) && !bodies.Contains(e) && ReferenceEquals(oldNeighbor, cache[(other, n)])
                && ReferenceEquals(neighborBody, bodies[n]));
            EntityHandle replacement = new(owner, e.Slot, 2);
            ObserverHandle newObserver = new(owner, o.Slot, 2);
            Check("NEW_GENERATION_AND_BODY", evaluator.EvaluateDynamic(newObserver, replacement, view, coverage, Pose(replacement, 4, 1), small).IsVisible
                && cache.Contains((newObserver, replacement)) && bodies.Contains(replacement)
                && ((IDictionary)Field(evaluator, "latestObserverGeneration"))[o.Slot]!.Equals(2L)
                && ((IDictionary)Field(evaluator, "latestEntityGeneration"))[e.Slot]!.Equals(2L));
            Begin(evaluator, "RollbackPrecisionTransaction");
            Check("EXACT_FIRST_CACHE_BODIES_AND_COUNTS", PrecisionCounts(evaluator) == a0 && GeometryCounts(evaluator.Geometry) == g0
                && ReferenceEquals(old, cache[(o, e)]) && ReferenceEquals(oldBody, bodies[e]) && ReferenceEquals(oldNeighbor, cache[(other, n)])
                && ReferenceEquals(neighborBody, bodies[n]) && !cache.Contains((newObserver, replacement)) && !bodies.Contains(replacement));
            Check("OLD_WATERMARKS", ((IDictionary)Field(evaluator, "latestObserverGeneration"))[o.Slot]!.Equals(1L)
                && ((IDictionary)Field(evaluator, "latestEntityGeneration"))[e.Slot]!.Equals(1L));
            Check("ORIGINAL_CACHE_STILL_HITS", evaluator.EvaluateDynamic(o, e, view, coverage, Pose(e, 4, 1), small).FromCache);
            Begin(evaluator, "BeginPrecisionTransaction");
            Check("COMMIT_REMOVE_LOCAL_ONLY", evaluator.InvalidateEntity(e) == 1 && evaluator.Geometry.Invalidate(e));
            Begin(evaluator, "CompletePrecisionTransaction");
            Check("COMPLETE_UNTOUCHED_KEYS", !cache.Contains((o, e)) && !bodies.Contains(e)
                && ReferenceEquals(oldNeighbor, cache[(other, n)]) && ReferenceEquals(neighborBody, bodies[n]));
        }

        private static void PrecisionFault()
        {
            WorldSession owner = new(20103, 1);
            var evaluator = new LocalPrecisionEvaluator(owner, 8);
            ObserverHandle o = new(owner, 0, 1);
            EntityHandle e = new(owner, 0, 1);
            var coverage = new PrecisionCoverage(IndexLayer.Coarse, 1, false, new[] { c0 });
            BoxPrecisionView view = View(1);
            Check("SETUP_BEFORE_FAULT", evaluator.EvaluateDynamic(o, e, view, coverage, Pose(e, 4, 1), small).IsVisible);
            IDictionary cache = (IDictionary)Field(evaluator, "cache");
            IDictionary bodies = (IDictionary)Field(evaluator.Geometry, "bodies");
            object old = cache[(o, e)]!;
            object oldBody = bodies[e]!;
            var a0 = PrecisionCounts(evaluator);
            var g0 = GeometryCounts(evaluator.Geometry);
            Begin(evaluator, "BeginPrecisionTransaction");
            Check("MOVE_BEFORE_FAULT", evaluator.EvaluateDynamic(o, e, view, coverage, Pose(e, 4.25, 2), small).BodyBuilt);
            object newEntry = cache[(o, e)]!;
            object newBody = bodies[e]!;
            var aw = PrecisionCounts(evaluator);
            var gw = GeometryCounts(evaluator.Geometry);
            int hits = 0;
            var fault = new ThrowView(View(2), () =>
            {
                hits++;
                Check("REAL_BODY_WRITE_BEFORE_VIEW_THROW", !cache.Contains((o, e)) && !ReferenceEquals(newBody, bodies[e])
                    && ((BodyGeometry)bodies[e]!).Version.PoseVersion == 3 && evaluator.ExactTestCount == aw.Exact + 1);
                throw new Injected();
            });
            bool thrown = false;
            try
            {
                evaluator.EvaluateDynamic(o, e, fault, coverage, Pose(e, 5, 3), small);
            }
            catch (Injected)
            {
                thrown = true;
            }

            Check("INNER_FAILURE_RESTORES_WORKING_READ", thrown && hits == 1 && ReferenceEquals(newEntry, cache[(o, e)])
                && ReferenceEquals(newBody, bodies[e]) && PrecisionCounts(evaluator) == aw && GeometryCounts(evaluator.Geometry) == gw);
            Begin(evaluator, "RollbackPrecisionTransaction");
            Check("OUTER_FAILURE_RESTORES_OLD", ReferenceEquals(old, cache[(o, e)]) && ReferenceEquals(oldBody, bodies[e])
                && PrecisionCounts(evaluator) == a0 && GeometryCounts(evaluator.Geometry) == g0);
        }

        private static BoxPrecisionView View(long version) => new(version, new WorldBounds(0, -2, 0, 8, 2, 8));

        private static RealPose Pose(EntityHandle entity, double x, long version) => new(entity, new Position(x, 0, 4), Rotation.Identity, version, 1);

        private static FatRegionSnapshot Region(FatRegionBackend backend, EntityHandle entity) =>
            backend.TryGetSnapshot(entity, out FatRegionSnapshot snapshot) ? snapshot : throw new InvalidOperationException("Missing real region");

        private static bool Cells(FatRegionSnapshot state, params CellKey[] keys) => state.RegisteredCells.Count == keys.Length
            && state.RegisteredCells.ToHashSet().SetEquals(keys);

        private static bool SameRegion(FatRegionSnapshot a, FatRegionSnapshot b) => a.Entity == b.Entity && a.FatBounds == b.FatBounds
            && a.TightBounds == b.TightBounds && a.Pose == b.Pose && a.Shape == b.Shape && a.Plan == b.Plan
            && a.Reservation == b.Reservation && a.RegisteredCells.SequenceEqual(b.RegisteredCells);

        private static bool Members(CellMembershipIndex index, CellKey key, params EntityHandle[] expected)
        {
            EntityHandle[] buffer = new EntityHandle[8];
            CellReadResult read = index.ReadCell(key, buffer);
            return read.Status == CellReadStatus.Complete && read.Written == expected.Length && read.Required == expected.Length
                && buffer.Take(read.Written).ToHashSet().SetEquals(expected);
        }

        private static (long Version, long Adds, long Removes, long Visits) IndexCounts(CellMembershipIndex index) =>
            (index.Version, index.BucketAdds, index.BucketRemoves, index.BucketVisits);

        private static (long Builds, long Reuse, long Invalidations, long Scalars) GeometryCounts(OnDemandGeometry geometry) =>
            (geometry.BodyBuildCount, geometry.BodyReuseCount, geometry.BodyInvalidationCount, geometry.RegistrationScalarCount);

        private static (long Register, long Recheck, long Rebuild, long Expand, long Truncate, long Invalidate, long Remove) RegionCounts(FatRegionBackend backend) =>
            (backend.RegistrationCount, backend.RecheckCount, backend.RebuildCount, backend.ExpansionCount, backend.TruncationCount, backend.InvalidationCount, backend.RemovedCount);

        private static (long Evaluation, long Hit, long Miss, long Invalidate, long Inside, long Outside, long Exact) PrecisionCounts(LocalPrecisionEvaluator precision) =>
            (precision.EvaluationCount, precision.CacheHitCount, precision.CacheMissCount, precision.CacheInvalidationCount,
                precision.InsideProofCount, precision.OutsideProofCount, precision.ExactTestCount);

        private static object RouteEntry(DynamicLayerRouter router, EntityHandle entity) => ((IDictionary)Field(router, "routes"))[entity]
            ?? throw new InvalidOperationException("Missing route");

        private static int ReadRouteBound(object entry, string name) => (int)entry.GetType().GetProperty(name)!.GetValue(entry)!;

        private static PrecisionResult Temporary(LocalPrecisionEvaluator evaluator, ObserverHandle o, EntityHandle e, IPrecisionView view, PrecisionCoverage cov, RealPose pose)
        {
            MethodInfo method = evaluator.GetType().GetMethods(BindingFlags.Instance | BindingFlags.NonPublic).Single(m => m.Name == "EvaluateDynamic" && m.GetParameters().Length == 7);
            return (PrecisionResult)method.Invoke(evaluator, new object[] { o, e, view, cov, pose, small, true })!;
        }

        private static void BucketHook(CellMembershipIndex index, Func<CellKey, EntityHandle, bool>? hook)
        {
            PropertyInfo property = index.GetType().GetProperty("BeforeBucketWrite", BindingFlags.Instance | BindingFlags.NonPublic)
                ?? throw new MissingMemberException("BeforeBucketWrite");
            property.SetValue(index, hook);
        }

        private static object Field(object owner, string name) => owner.GetType().GetField(name, BindingFlags.Instance | BindingFlags.NonPublic)?.GetValue(owner)
            ?? throw new MissingFieldException(name);

        private static void Begin(object target, string name)
        {
            MethodInfo method = target.GetType().GetMethod(name, BindingFlags.Instance | BindingFlags.NonPublic)
                ?? throw new MissingMethodException(name);
            method.Invoke(target, null);
        }

        private static void Check(string leaf, bool condition)
        {
            string label = "G_BATCH." + group + "." + leaf;
            if (!labels.Add(label))
            {
                throw new InvalidOperationException("Duplicate label " + label);
            }

            if (!condition)
            {
                failed++;
                Console.WriteLine("FAIL " + label);
                throw new AssertionFailure();
            }

            passed++;
            Console.WriteLine("PASS " + label);
        }

        /// <summary>真实几何调用后抛出的局部测试故障。</summary>
        private sealed class Injected : Exception
        {
        }

        /// <summary>场景断言失败，其他新场景仍真实执行。</summary>
        private sealed class AssertionFailure : Exception
        {
        }

        /// <summary>实际盒视域包装，只在真正精判入口检查已写入的B之后注入故障。</summary>
        private sealed class ThrowView : IPrecisionView
        {
            private readonly BoxPrecisionView actual;
            private readonly Action fail;

            internal ThrowView(BoxPrecisionView actual, Action fail)
            {
                this.actual = actual;
                this.fail = fail;
            }

            public long Version => actual.Version;

            public RegionCellRelation ClassifyCell(CellKey cell, double cellWidth) => actual.ClassifyCell(cell, cellWidth);

            public bool Intersects(BodyGeometry body)
            {
                bool result = actual.Intersects(body);
                fail();
                return result;
            }

            public bool Intersects(StaticGeometry geometry) => actual.Intersects(geometry);
        }
    }
}
