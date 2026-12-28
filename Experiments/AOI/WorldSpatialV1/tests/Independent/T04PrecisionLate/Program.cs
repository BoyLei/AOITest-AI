using System;
using System.Collections;
using System.Collections.Generic;
using System.Reflection;
using WorldSpatial.V1.Contracts;
using WorldSpatial.V1.Geometry;
using WorldSpatial.V1.Deadline;
using WorldSpatial.V1.Integration.Deadline;
using WorldSpatial.V1.Integration.PublicFacade;
using WorldSpatial.V1.MovementInput;
using WorldSpatial.V1.Precision;

namespace WorldSpatial.T04.PrecisionLate;

/// <summary>实际A24迟段快照写故障独立补证：真实G06/A16精判缓存与A05几何计数、旧状态和后续精判估计。</summary>
internal static class Program
{
    private const BindingFlags AnyInstance = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
    private static readonly ShapeConfig Box = new ShapeConfig(ShapeKind.Box, default, new Position(1, 1, 1), 0, 0);
    private static readonly Position VictimPosition = new Position(3, 0, 4);
    private static readonly Position PeerPosition = new Position(5, 0, 4);
    private static readonly Position PeerMoved = new Position(20, 0, 4);
    private static readonly Position ControlPosition = new Position(6, 0, 4);
    private const string FaultMarker = "x01-g06-real-late-precision-rollback";
    private static readonly HashSet<string> labels = new();
    private static int checks;
    private static int failures;

    /// <summary>真实对象中已公开或已明确存在的A16及A05计数/容量记录，用来判断旧账是否恢复。</summary>
    private readonly record struct PrecisionMark(
        long Evaluations, long Hits, long Misses, long Invalidations, long Inside, long Outside, long Exact,
        int Results, long BodyBuilds, long BodyReuses, long BodyInvalidations, long RegistrationScalars, int Bodies);

    private static int Main()
    {
        try
        {
            LatePrecisionRollback();
        }
        catch (Exception error)
        {
            Check("G06.unexpected." + error.GetType().Name, false);
            Console.Error.WriteLine(error);
        }
        Console.WriteLine($"T04_PRECISION_LATE checks={checks} unique={labels.Count} failures={failures}");
        return failures == 0 && checks == labels.Count ? 0 : 1;
    }

    private static void Check(string id, bool ok)
    {
        checks++;
        bool unique = labels.Add(id);
        if (!ok || !unique)
        {
            failures++;
        }
        Console.WriteLine($"{(ok && unique ? "PASS" : "FAIL")} {id}");
    }

    private static void Require(string id, bool ok)
    {
        Check(id, ok);
        if (!ok)
        {
            throw new InvalidOperationException("真实夹具无效：" + id);
        }
    }

    private static T Field<T>(object value, string name)
    {
        FieldInfo field = value.GetType().GetField(name, AnyInstance) ??
            throw new MissingFieldException(value.GetType().FullName, name);
        return (T)(field.GetValue(value) ?? throw new InvalidOperationException("真实字段为空：" + name));
    }

    private static PrecisionMark Mark(LocalPrecisionEvaluator p)
    {
        OnDemandGeometry g = p.Geometry;
        return new PrecisionMark(p.EvaluationCount, p.CacheHitCount, p.CacheMissCount,
            p.CacheInvalidationCount, p.InsideProofCount, p.OutsideProofCount, p.ExactTestCount,
            p.CachedResultCount, g.BodyBuildCount, g.BodyReuseCount, g.BodyInvalidationCount,
            g.RegistrationScalarCount, g.CachedBodyCount);
    }

    private static object? Entry(IDictionary cache, ObserverHandle observer, EntityHandle entity)
    {
        var key = (observer, entity);
        return cache.Contains(key) ? cache[key] : null;
    }

    private static bool PositionIs(PublicAoiWorld world, EntityHandle entity, Position position)
    {
        return world.TryGetPublishedEntity(entity, out HostEntitySnapshot state) &&
            state.X == position.X && state.Y == position.Y && state.Z == position.Z;
    }

    private static void Evaluate(PublicAoiWorld world, ObserverHandle observer, EntityHandle entity,
        IPrecisionView view, PrecisionVerdict verdict, bool fromCache, string label)
    {
        bool ok = world.TryEvaluatePrecision(observer, entity, view, false, out PrecisionResult result);
        Require(label + ".actual-result", ok);
        Check(label + ".verdict", result.Verdict == verdict);
        Check(label + ".exact-cache", result.Decision == PrecisionDecision.ExactGeometry &&
            result.FromCache == fromCache && (!fromCache || !result.BodyBuilt));
    }

    private static void LatePrecisionRollback()
    {
        using PublicAoiWorld world = new PublicAoiWorld(new WorldSession(9371, 8), DeadlineProviderKind.FishMMO,
            new DeadlineHostOptions
            {
                Capacity = 16,
                CellWidth = 8,
                SafetyMargin = 0.25,
                TicksPerSecond = 1000,
                PredictionLimitTicks = 200,
                FishSpokes = 256
            });
        var rect = new ViewRect(0, 0, 7.999, 7.999);
        ObserverHandle keep = world.RegisterObserver(new ViewSpec(rect, rect));
        ObserverHandle retire = world.RegisterObserver(new ViewSpec(rect, rect));
        EntityHandle victim = world.Create(1101, VictimPosition, Box);
        EntityHandle peer = world.Create(1102, PeerPosition, Box);
        EntityHandle control = world.Create(1103, ControlPosition, Box);
        Require("G06.real-fixture", keep != default && retire != default && keep != retire &&
            victim != default && peer != default && control != default &&
            world.ProviderId == DeadlineProviders.FishMMOProviderId && world.Tick(0) == TickStatus.Published);
        var visible = new BoxPrecisionView(11, new WorldBounds(0, -3, 0, 8, 3, 8));
        var outside = new BoxPrecisionView(12, new WorldBounds(32, -3, 0, 40, 3, 8));

        DeadlineAoiHost host = Field<DeadlineAoiHost>(world, "host");
        LocalPrecisionEvaluator p = Field<LocalPrecisionEvaluator>(host, "precision");
        MovementInputStore movement = Field<MovementInputStore>(host, "movement");
        // 仅只读观察真正容器引用，以证明真实删除而非仅比较总数；不直接写入缓存或调用不存在的故障点。
        IDictionary cache = Field<IDictionary>(p, "cache");
        IDictionary bodies = Field<IDictionary>(p.Geometry, "bodies");
        Evaluate(world, keep, victim, visible, PrecisionVerdict.Visible, false, "G06.seed.keepVictim");
        Evaluate(world, retire, victim, outside, PrecisionVerdict.Outside, false, "G06.seed.retireVictim");
        Evaluate(world, keep, peer, visible, PrecisionVerdict.Visible, false, "G06.seed.keepPeer");
        Evaluate(world, retire, peer, outside, PrecisionVerdict.Outside, false, "G06.seed.retirePeer");
        Evaluate(world, keep, control, visible, PrecisionVerdict.Visible, false, "G06.seed.control");

        Evaluate(world, keep, victim, visible, PrecisionVerdict.Visible, true, "G06.warm.keepVictim");
        Evaluate(world, retire, victim, outside, PrecisionVerdict.Outside, true, "G06.warm.retireVictim");
        Evaluate(world, keep, peer, visible, PrecisionVerdict.Visible, true, "G06.warm.keepPeer");
        Evaluate(world, retire, peer, outside, PrecisionVerdict.Outside, true, "G06.warm.retirePeer");
        Evaluate(world, keep, control, visible, PrecisionVerdict.Visible, true, "G06.warm.control");

        object? oldKeepVictim = Entry(cache, keep, victim);
        object? oldRetireVictim = Entry(cache, retire, victim);
        object? oldKeepPeer = Entry(cache, keep, peer);
        object? oldRetirePeer = Entry(cache, retire, peer);
        object? oldControl = Entry(cache, keep, control);
        object? oldVictimBody = bodies[victim];
        object? oldPeerBody = bodies[peer];
        object? oldControlBody = bodies[control];
        PrecisionMark before = Mark(p);
        Require("G06.real-five-estimates-three-bodies", before.Results == 5 && before.Bodies == 3 &&
            before.Evaluations == 10 && before.Misses == 5 && before.Hits == 5 && before.Exact == 5 &&
            oldKeepVictim != null && oldRetireVictim != null && oldKeepPeer != null && oldRetirePeer != null &&
            oldControl != null && oldVictimBody != null && oldPeerBody != null && oldControlBody != null);

        PropertyInfo hook = movement.GetType().GetProperty("AfterSnapshotInstallWrite", AnyInstance)
            ?? throw new MissingMemberException(movement.GetType().FullName, "AfterSnapshotInstallWrite");
        Require("G06.actual-conditional-hook", hook.SetMethod?.IsAssembly == true && hook.PropertyType == typeof(Action<EntityHandle>));
        long oldVersion = world.PublishedVersion;
        long oldTime = world.NowTick;
        int notices = 0;
        world.Changed += (observer, version, changes) => notices++;
        int reached = 0;
        bool actualInvalidation = false;
        bool actualControl = false;
        hook.SetValue(movement, (Action<EntityHandle>)(_ =>
        {
            reached++;
            PrecisionMark candidate = Mark(p);
            actualInvalidation = candidate.Results == 2 && candidate.Invalidations == before.Invalidations + 3 &&
                Entry(cache, keep, victim) == null && Entry(cache, retire, victim) == null &&
                Entry(cache, retire, peer) == null;
            actualControl = ReferenceEquals(Entry(cache, keep, peer), oldKeepPeer) &&
                ReferenceEquals(Entry(cache, keep, control), oldControl) && candidate.Evaluations == before.Evaluations;
            throw new InvalidOperationException(FaultMarker);
        }));
        Require("G06.actual-queued-removals-move", world.Remove(victim) == WriteStatus.Queued &&
            world.RemoveObserver(retire) == WriteStatus.Queued && world.SetPosition(peer, PeerMoved) == WriteStatus.Queued);
        bool fault = false;
        try
        {
            world.Tick(10);
        }
        catch (InvalidOperationException error)
        {
            fault = error.Message == FaultMarker;
        }
        finally
        {
            hook.SetValue(movement, null);
        }
        Require("N-G06.real-late-fault-executed", fault && reached == 1);
        Check("N-G06.actual-three-invalidation-before-failure", actualInvalidation);
        Check("N-G06.actual-control-and-unaffected-pair", actualControl);
        Check("G06.original-cache-entry-identities", ReferenceEquals(Entry(cache, keep, victim), oldKeepVictim) &&
            ReferenceEquals(Entry(cache, retire, victim), oldRetireVictim) && ReferenceEquals(Entry(cache, keep, peer), oldKeepPeer) &&
            ReferenceEquals(Entry(cache, retire, peer), oldRetirePeer) && ReferenceEquals(Entry(cache, keep, control), oldControl));
        Check("G06.geometry-bodies-retained", ReferenceEquals(bodies[victim], oldVictimBody) &&
            ReferenceEquals(bodies[peer], oldPeerBody) && ReferenceEquals(bodies[control], oldControlBody));
        Check("G06.original-all-precision-counters", Mark(p) == before &&
            world.PrecisionEvaluationCount == before.Evaluations && world.PrecisionBodyBuildCount == before.BodyBuilds);
        Check("G06.original-world-version-clock", world.PublishedVersion == oldVersion && world.NowTick == oldTime &&
            world.PendingStagedCount == 0 && notices == 0);
        Check("G06.original-identity-view-position", world.TryFindById(1101, out EntityHandle oldHandle) && oldHandle == victim &&
            PositionIs(world, victim, VictimPosition) && PositionIs(world, peer, PeerPosition) &&
            world.GetState(retire, peer) == Zone.Visible && world.GetState(keep, victim) == Zone.Visible);

        Evaluate(world, keep, victim, visible, PrecisionVerdict.Visible, true, "G06.restore.keepVictim");
        Evaluate(world, retire, victim, outside, PrecisionVerdict.Outside, true, "G06.restore.retireVictim");
        Evaluate(world, keep, peer, visible, PrecisionVerdict.Visible, true, "G06.restore.keepPeer");
        Evaluate(world, retire, peer, outside, PrecisionVerdict.Outside, true, "G06.restore.retirePeer");
        Evaluate(world, keep, control, visible, PrecisionVerdict.Visible, true, "G06.restore.control");
        PrecisionMark warmed = Mark(p);
        Check("G06.restored-hits-without-body-rebuild", warmed == before with
        {
            Evaluations = before.Evaluations + 5,
            Hits = before.Hits + 5
        });

        Require("G06.retry-queued", world.Remove(victim) == WriteStatus.Queued &&
            world.RemoveObserver(retire) == WriteStatus.Queued && world.SetPosition(peer, PeerMoved) == WriteStatus.Queued);
        Require("G06.retry-same-target-published", world.Tick(10) == TickStatus.Published &&
            world.NowTick == 10 && world.PublishedVersion == oldVersion + 1);
        Check("G06.retry-identity-view-position", !world.TryFindById(1101, out _) &&
            PositionIs(world, peer, PeerMoved) && world.GetState(retire, peer) == Zone.NotFound &&
            world.GetState(keep, peer) == Zone.Hidden);
        Check("G06.retry-actual-permanent-invalidations", p.CachedResultCount == 2 &&
            p.CacheInvalidationCount == warmed.Invalidations + 3 && Entry(cache, keep, victim) == null &&
            Entry(cache, retire, victim) == null && Entry(cache, retire, peer) == null &&
            ReferenceEquals(Entry(cache, keep, control), oldControl));
        Check("G06.retired-old-identities-no-estimate", !world.TryEvaluatePrecision(keep, victim, visible, false, out _) &&
            !world.TryEvaluatePrecision(retire, peer, outside, false, out _));
        long bodyBuilds = p.BodyBuildCount;
        object? previousPeerEntry = Entry(cache, keep, peer);
        bool newEstimate = world.TryEvaluatePrecision(keep, peer, visible, false, out PrecisionResult fresh);
        Check("G06.new-real-outside-estimate-not-stale", newEstimate && fresh.Verdict == PrecisionVerdict.Outside &&
            fresh.Decision == PrecisionDecision.ExactGeometry && !fresh.FromCache && fresh.BodyBuilt &&
            p.BodyBuildCount == bodyBuilds + 1 && !ReferenceEquals(Entry(cache, keep, peer), previousPeerEntry));
        Evaluate(world, keep, peer, visible, PrecisionVerdict.Outside, true, "G06.new-real-estimate-rehit");
        Check("G06.retry-notification-success-only", notices > 0 && world.PrecisionBodyDirtyWriteCount == 0);
    }
}
