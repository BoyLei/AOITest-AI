using System;
using System.Text.Json;
using WorldSpatial.V1.Contracts;
using WorldSpatial.V1.Deadline;
using WorldSpatial.V1.Geometry;
using WorldSpatial.V1.Integration.Deadline;
using WorldSpatial.V1.Integration.PublicFacade;
using WorldSpatial.V1.Integration.World;
using WorldSpatial.V1.Precision;
using WorldSpatial.V1.StaticIndex;

namespace WorldSpatial.Independent.StaticCombinedCampaign;
/// <summary>使用真实 A21 静态typed精判入口独立核对原形、缓存、粗态与观察者/场景生命周期。</summary>
internal static partial class Program
{
    private static int precisionProbes;
    private static StaticObserverPrecisionReadout PrecisionRead(PublicAoiWorld host, RawBatches raw, ObserverHandle observer, StaticKey key, long revision, WorldBounds bounds, Zone coarse, bool evaluated, bool visible, bool hit, PrecisionDecision decision, string label, bool unbounded = false)
    {
        IAoiWorld world = host;
        IAoiStaticQueries statics = host;
        long version = world.PublishedVersion;
        long bodyBefore = host.BodyBuildCount;
        long precisionBodyBefore = host.PrecisionBodyBuildCount;
        int dynamicEvents = raw.Dynamic.Count;
        int staticEvents = raw.Static.Count;
        Need(statics.GetStaticState(observer, key) == coarse, label + ".coarse.before");
        StaticObserverPrecisionReadout result = StaticObserverCampaign.Probe(host, observer, key, revision, bounds, unbounded);
        Need(result.Evaluated == evaluated, label + ".candidate");
        if (evaluated)
        {
            Need(result.Result.IsVisible == visible && result.Result.Decision == decision, label + ".geometry");
            Need(result.Result.FromCache == hit && !result.Result.BodyBuilt, label + ".cache.body");
        }
        else
        {
            Need(result.Result == default, label + ".rejected.default");
        }

        Need(result.CoarseState == coarse && statics.GetStaticState(observer, key) == coarse && result.PublishedVersion == version && world.PublishedVersion == version, label + ".coarse.version.unchanged");
        Need(result.DynamicBodyBuildCount == bodyBefore && result.DynamicPrecisionBodyBuildCount == precisionBodyBefore && raw.Dynamic.Count == dynamicEvents && raw.Static.Count == staticEvents, label + ".no.dynamic.body.or.event");
        precisionProbes++;
        Console.WriteLine(JsonSerializer.Serialize(new { label, observer, key, revision, bounds, unbounded, expected = new { coarse, evaluated, visible, hit, decision }, actual = result, passed = true }));
        return result;
    }

    private static void SameCounters(StaticObserverPrecisionReadout a, StaticObserverPrecisionReadout b, string label)
    {
        Need(a.CachedResultCount == b.CachedResultCount && a.CacheHits == b.CacheHits && a.CacheMisses == b.CacheMisses && a.CacheInvalidations == b.CacheInvalidations, label);
    }

    private static void CheckHit(StaticObserverPrecisionReadout before, StaticObserverPrecisionReadout after, string label)
    {
        Need(after.CachedResultCount == before.CachedResultCount && after.CacheHits == before.CacheHits + 1 && after.CacheMisses == before.CacheMisses && after.CacheInvalidations == before.CacheInvalidations, label);
    }

    private static StaticKey CurrentKey(IAoiStaticQueries statics, long scene, long local)
    {
        Need(statics.TryFindStatic(scene, local, out StaticKey key) && key.SceneEpoch > 0, "precision.current.key");
        return key;
    }

    private static int RunPrecisionMode(bool negativeHole)
    {
        try
        {
            RunPrecision(negativeHole);
            Need(!negativeHole, "precision.negative.must.fail");
            Console.WriteLine(JsonSerializer.Serialize(new { summary = true, assertions, precisionProbes, failures = 0 }));
            return 0;
        }
        catch (Exception error)
        {
            Console.WriteLine(JsonSerializer.Serialize(new { summary = true, assertions, precisionProbes, failures = 1, error = error.Message }));
            return 1;
        }
    }

    private static void RunPrecision(bool negativeHole)
    {
        using PublicAoiWorld host = new(owner, DeadlineProviderKind.FishMMO, new DeadlineHostOptions { CellWidth = CellWidth, SafetyMargin = SafetyMargin, Capacity = 4, PredictionLimitTicks = 200 });
        IAoiWorld world = host;
        IAoiStaticQueries statics = host;
        RawBatches raw = new(world, statics);
        Need(host.ProviderId == "fishmmo-timerwheel-1155a0dee2f9", "precision.actual.fish");
        Need(world.ImportStatic(LPackage(0)) == WriteStatus.Queued && world.ImportStatic(SphereLargePackage()) == WriteStatus.Queued, "precision.world.real.packages");
        EntityHandle sameIdDynamic = world.Create(SharedLocalId, new Position(3, 0, 3), Box(0.5, 0.5, 0.5));
        Need(sameIdDynamic != default, "precision.actual.dynamic.same.id");
        ViewRect broad = new(0.125, 0.125, 87.875, 87.875);
        ViewSpec wide = new(broad, broad);
        ObserverHandle first = world.RegisterObserver(wide);
        ObserverHandle second = world.RegisterObserver(new OracleView(new ViewCell(1, 1, 0)).Input);
        Need(first != default && second != default && first != second, "precision.actual.observers");
        Need(world.Tick(0) == TickStatus.Published && host.StaticLargeCount == 1, "precision.real.initial");
        StaticKey l = CurrentKey(statics, SceneA, SharedLocalId);
        StaticKey sphere = CurrentKey(statics, SceneB, SharedLocalId);
        StaticKey large = CurrentKey(statics, SceneB, LargeLocalId);
        // Independent L mesh oracle: [1,15]×[1,7] ∪ [1,7]×[7,15], all at y=0.
        WorldBounds westArm = new(2, -1, 9, 3, 1, 10);
        WorldBounds hole = new(9, -1, 9, 10, 1, 10);
        WorldBounds highWestArm = new(2, 5, 9, 3, 6, 10);
        StaticObserverPrecisionReadout warm = PrecisionRead(host, raw, first, l, 1, westArm, Zone.Visible, true, true, false, PrecisionDecision.ExactGeometry, "L.arm");
        Need(warm.CacheMisses == 1 && warm.CacheHits == 0 && warm.CachedResultCount == 1, "L.first.real.miss");
        StaticObserverPrecisionReadout hit = PrecisionRead(host, raw, first, l, 1, westArm, Zone.Visible, true, true, true, PrecisionDecision.ExactGeometry, "L.arm.same.version");
        CheckHit(warm, hit, "L.hit.actual.counter");
        StaticObserverPrecisionReadout hidden = PrecisionRead(host, raw, second, l, 1, westArm, Zone.Hidden, false, false, false, default, "L.hidden.rejected");
        SameCounters(hit, hidden, "L.hidden.cache.untouched");
        Need(world.SetPosition(sameIdDynamic, new Position(7, 0, 3)) == WriteStatus.Queued && world.Tick(200) == TickStatus.Published, "precision.unrelated.dynamic.tick");
        StaticObserverPrecisionReadout afterMovement = PrecisionRead(host, raw, first, l, 1, westArm, Zone.Visible, true, true, true, PrecisionDecision.ExactGeometry, "L.world.version.unrelated");
        CheckHit(hit, afterMovement, "L.world.version.not.cache.key");
        StaticObserverPrecisionReadout holeRead = PrecisionRead(host, raw, first, l, 2, hole, Zone.Visible, true, negativeHole, false, PrecisionDecision.ExactGeometry, "L.concave.hole");
        Need(holeRead.CacheMisses == afterMovement.CacheMisses + 1 && holeRead.CacheInvalidations == afterMovement.CacheInvalidations + 1, "L.new.view.real.cache.invalidate");
        StaticObserverPrecisionReadout holeHit = PrecisionRead(host, raw, first, l, 2, hole, Zone.Visible, true, false, true, PrecisionDecision.ExactGeometry, "L.concave.hole.same.version");
        CheckHit(holeRead, holeHit, "L.hole.hit");
        PrecisionRead(host, raw, first, l, 3, highWestArm, Zone.Visible, true, false, false, PrecisionDecision.ExactGeometry, "L.finite.Y.separated");
        PrecisionRead(host, raw, first, l, 4, highWestArm, Zone.Visible, true, true, false, PrecisionDecision.ExactGeometry, "L.unbounded.Y.projected", unbounded: true);
        Need(world.UpdateObserver(second, new OracleView(new ViewCell(1, 1, 1)).Input) == WriteStatus.Queued && world.Tick(400) == TickStatus.Published, "L.second.real.preload");
        StaticObserverPrecisionReadout other = PrecisionRead(host, raw, second, l, 1, westArm, Zone.Preload, true, true, false, PrecisionDecision.ExactGeometry, "L.other.observer.independent");
        StaticObserverPrecisionReadout otherHit = PrecisionRead(host, raw, second, l, 1, westArm, Zone.Preload, true, true, true, PrecisionDecision.ExactGeometry, "L.other.observer.same");
        CheckHit(other, otherHit, "L.other.actual.hits");
        // Analytic sphere oracle: center (28,0,12), radius 5. The diagonal box is in its broad AABB
        // but its nearest XZ point has squared distance 4.5²+4.5² > 5².
        WorldBounds sphereCenter = new(27, -1, 11, 28, 1, 12);
        WorldBounds sphereCorner = new(32.5, -1, 16.5, 33, 1, 17);
        PrecisionRead(host, raw, first, sphere, 1, sphereCenter, Zone.Visible, true, true, false, PrecisionDecision.ExactGeometry, "sphere.real.center");
        PrecisionRead(host, raw, first, sphere, 2, sphereCorner, Zone.Visible, true, false, false, PrecisionDecision.ExactGeometry, "sphere.real.corner.outside");
        // Actual Large box [41,87] XZ and [-4,4] Y; its 36 occupied grid cells give a complete proof.
        PrecisionRead(host, raw, first, large, 1, new WorldBounds(42, 0, 42, 43, 1, 43), Zone.Visible, true, true, false, PrecisionDecision.ExactGeometry, "large.real.volume");
        PrecisionRead(host, raw, first, large, 2, new WorldBounds(42, 10, 42, 43, 11, 43), Zone.Visible, true, false, false, PrecisionDecision.ExactGeometry, "large.real.Y.outside");
        PrecisionRead(host, raw, first, large, 3, new WorldBounds(40, 99, 40, 88, 100, 88), Zone.Visible, true, true, false, PrecisionDecision.FullInsideProof, "large.complete.cell.proof.inside", unbounded: true);
        WorldBounds farBox = new(-16, -1, -16, -8, 1, -8);
        StaticObserverPrecisionReadout last = PrecisionRead(host, raw, first, large, 4, farBox, Zone.Visible, true, false, false, PrecisionDecision.FullOutsideProof, "large.complete.cell.proof.outside", unbounded: true);
        Need(last.CachedResultCount == 4, "precision.real.four.pairs");
        // Actual reload shifts the L one cell east. Old keyed cache entries removed, unrelated Large still hits.
        Need(world.UnloadStatic(SceneA) == WriteStatus.Queued && world.ImportStatic(LPackage(1)) == WriteStatus.Queued && world.Tick(600) == TickStatus.Published, "precision.real.scene.reload");
        StaticKey freshL = CurrentKey(statics, SceneA, SharedLocalId);
        Need(freshL.SceneEpoch > l.SceneEpoch && freshL != l, "precision.fresh.epoch");
        StaticObserverPrecisionReadout old = PrecisionRead(host, raw, first, l, 4, westArm, Zone.NotFound, false, false, false, default, "precision.old.static.key");
        Need(old.CachedResultCount == last.CachedResultCount - 2 && old.CacheInvalidations == last.CacheInvalidations + 2 && old.CacheHits == last.CacheHits && old.CacheMisses == last.CacheMisses, "precision.reload.two.pairs.invalidated");
        StaticObserverPrecisionReadout unaffected = PrecisionRead(host, raw, first, large, 4, farBox, Zone.Visible, true, false, true, PrecisionDecision.FullOutsideProof, "precision.reload.unrelated.large.hit", unbounded: true);
        CheckHit(old, unaffected, "precision.reload.unrelated.cache");
        StaticObserverPrecisionReadout fresh = PrecisionRead(host, raw, first, freshL, 4, highWestArm, Zone.Visible, true, false, false, PrecisionDecision.ExactGeometry, "precision.fresh.epoch.same.view.version", unbounded: true);
        Need(fresh.CacheMisses == unaffected.CacheMisses + 1 && fresh.CachedResultCount == unaffected.CachedResultCount + 1, "precision.fresh.epoch.new.pair");
        WorldBounds eastArm = new(10, -1, 9, 11, 1, 10);
        StaticObserverPrecisionReadout secondary = PrecisionRead(host, raw, second, freshL, 1, eastArm, Zone.Visible, true, true, false, PrecisionDecision.ExactGeometry, "precision.new.L.arm.second");
        Need(world.RemoveObserver(second) == WriteStatus.Queued && world.Tick(800) == TickStatus.Published, "precision.real.observer.retire");
        StaticObserverPrecisionReadout retired = PrecisionRead(host, raw, second, freshL, 1, eastArm, Zone.NotFound, false, false, false, default, "precision.old.observer");
        Need(retired.CachedResultCount == secondary.CachedResultCount - 1 && retired.CacheInvalidations == secondary.CacheInvalidations + 1 && retired.CacheHits == secondary.CacheHits && retired.CacheMisses == secondary.CacheMisses, "precision.observer.local.cache.remove");
        ObserverHandle reborn = world.RegisterObserver(wide);
        Need(reborn != default && reborn.Slot == second.Slot && reborn.Generation > second.Generation && world.Tick(1000) == TickStatus.Published, "precision.real.observer.new.generation");
        StaticObserverPrecisionReadout newObserver = PrecisionRead(host, raw, reborn, freshL, 1, eastArm, Zone.Visible, true, true, false, PrecisionDecision.ExactGeometry, "precision.new.observer.no.old.cache");
        Need(newObserver.CachedResultCount == retired.CachedResultCount + 1 && newObserver.CacheMisses == retired.CacheMisses + 1, "precision.new.observer.real.miss");
        StaticKey foreign = new(new WorldSession(owner.WorldId, owner.SessionId + 1), freshL.SceneId, freshL.LocalId, freshL.SceneEpoch);
        StaticObserverPrecisionReadout wrongWorld = PrecisionRead(host, raw, first, foreign, 1, eastArm, Zone.NotFound, false, false, false, default, "precision.foreign.static.key");
        SameCounters(newObserver, wrongWorld, "precision.foreign.cache.untouched");
        Need(host.ObserverSyncFailures == 0 && host.PublishFailures == 0 && host.CallbackFailures.Count == 0, "precision.real.no.callback.or.publish.failure");
    }
}
