using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text.Json;
using WorldSpatial.V1.Contracts;
using WorldSpatial.V1.Deadline;
using WorldSpatial.V1.Deadline.EntityDue;
using WorldSpatial.V1.Integration.Deadline;
using WorldSpatial.V1.Integration.PublicFacade;
using WorldSpatial.V1.ObserverSubscriptions;
using WorldSpatial.V1.Ports;

namespace WorldSpatial.T04.P03.Independent;

/// <summary>对真实A24观察者准备分类、冻结格和旧态故障进行非作者局部验证。</summary>
internal static class Program
{
    private static readonly ShapeConfig shape = new(ShapeKind.Sphere, default, default, 0.3, 0);
    private static readonly ViewRect initialVisible = new(0, 0, 7.9, 7.9);
    private static readonly ViewRect initialPreload = new(0, 0, 15.9, 7.9);
    private static readonly ViewRect threeCells = new(-8, 0, 15.9, 7.9);
    private static readonly ViewRect fiveCells = new(-8, 0, 31.9, 7.9);
    private static int count;
    private static int failures;

    private static int Main(string[] args)
    {
        Dictionary<string, Action> cases = new()
        {
            { "success", Success }, { "register-fault", () => Fault(false) },
            { "update-fault", () => Fault(true) }, { "acceptance-fault", AcceptanceFault },
            { "access", Access }
        };
        if (args.Length != 1 || (args[0] != "all" && !cases.ContainsKey(args[0])))
        {
            return 2;
        }
        foreach (var item in cases.Where(item => args[0] == "all" || args[0] == item.Key))
        {
            try
            {
                item.Value();
            }
            catch (Exception ex)
            {
                Check(item.Key + ".unexpected", false, ex.ToString());
            }
        }
        Console.WriteLine(JsonSerializer.Serialize(new { summary = true, count, failures }));
        return count > 0 && failures == 0 ? 0 : 1;
    }

    private static void Check(string label, bool passed, string detail = "")
    {
        count++;
        if (!passed)
        {
            failures++;
        }
        Console.WriteLine(JsonSerializer.Serialize(new { label, passed, detail }));
    }

    private static void Need(string label, bool passed, string detail = "")
    {
        Check(label, passed, detail);
        if (!passed)
        {
            throw new InvalidOperationException("Fixture precondition: " + label);
        }
    }

    private static object Read(object owner, string field)
    {
        FieldInfo info = owner.GetType().GetField(field, BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public)
            ?? throw new MissingFieldException(owner.GetType().FullName, field);
        return info.GetValue(owner);
    }

    private static PublicAoiWorld World(long worldId)
    {
        return new PublicAoiWorld(new WorldSession(worldId, 3), DeadlineProviderKind.FishMMO,
            new DeadlineHostOptions { Layer = IndexLayer.Coarse, CellWidth = 8, SafetyMargin = 0.25,
                Capacity = 16, FishSpokes = 256, PredictionLimitTicks = 200, VisibleTicks = 200,
                PreloadTicks = 220, ExternalTicks = 240 });
    }

    private static CellKey Cell(int x) => new(IndexLayer.Coarse, x, 0);
    private static Position At(int x) => new(x * 8 + 4, 1, 4);

    private static string EntitySnapshot(PublicAoiWorld world, EntityHandle h)
    {
        if (!world.TryGetPublishedEntity(h, out HostEntitySnapshot value))
        {
            return "absent";
        }
        return JsonSerializer.Serialize(new { value.Entity, value.X, value.Y, value.Z, value.Shape,
            value.Orientation, value.PoseVersion, value.ShapeVersion, value.HasPlan, value.Plan,
            value.FatBounds, value.TightBounds, cells = value.RegisteredCells.OrderBy(c => c.X).ThenBy(c => c.Z),
            value.ReservationRevision, value.ReservationDueTick, value.HasCertificate, value.Certificate });
    }

    private static string Buckets(PublicAoiWorld world)
    {
        EntityHandle[] buffer = new EntityHandle[16];
        return JsonSerializer.Serialize(Enumerable.Range(-1, 6).Select(x =>
        {
            ReadCount result = world.ReadPublishedCell(Cell(x), buffer);
            return new { x, result, entities = buffer.Take(result.Written).OrderBy(h => h.Slot).ToArray() };
        }));
    }

    private static ObserverSubscriptionRegistry Registry(PublicAoiWorld world)
    {
        return (ObserverSubscriptionRegistry)Read(Read(world, "host"), "subscriptions");
    }

    private static string ObserverSnapshot(PublicAoiWorld world, ObserverHandle observer, EntityHandle[] entities)
    {
        EntityHandle[] buffer = new EntityHandle[16];
        ReadCount visible = world.GetVisible(observer, buffer);
        EntityHandle[] visibleSet = buffer.Take(visible.Written).OrderBy(h => h.Slot).ToArray();
        ReadCount preload = world.GetPreload(observer, buffer);
        bool found = Registry(world).TryGetSubscription(observer, out SubscriptionSnapshot subscription);
        return JsonSerializer.Serialize(new { visible, visibleSet, preload,
            preloadSet = buffer.Take(preload.Written).OrderBy(h => h.Slot).ToArray(),
            single = entities.Select(h => world.GetState(observer, h)).ToArray(), found,
            subscriptionVersion = found ? subscription.Version : -1,
            v = found ? subscription.Cells.VisibleCells.ToArray() : Array.Empty<CellKey>(),
            u = found ? subscription.Cells.PreloadOnlyCells.ToArray() : Array.Empty<CellKey>() });
    }

    private static string PhysicalReceipt(PublicAoiWorld world, EntityAppointment a)
    {
        object fish = Read(Read(Read(world, "host"), "dueBook"), "scheduler");
        object wheel = Read(fish, "wheel");
        int slot = (int)Read(a.Ticket, "Slot");
        object[] args = { slot, 0u };
        bool found = (bool)wheel.GetType().GetMethod("TryGetDue").Invoke(wheel, args);
        object entry = ((Array)Read(fish, "entries")).GetValue(slot);
        return JsonSerializer.Serialize(new { provider = fish.GetType().FullName, found, due = args[1],
            wheelTime = wheel.GetType().GetProperty("CurrentTick").GetValue(wheel), now = Read(fish, "now"),
            slot, entryOwner = Read(entry, "Owner"), loc = Read(entry, "Location").ToString(),
            generation = Read(entry, "SlotGeneration"), revision = Read(entry, "Revision"), epoch = Read(fish, "epoch") });
    }

    /// <summary>记录真实每格访问；受理后可以切换分类结果或在指定格抛错，不写世界。</summary>
    private sealed class Footprint : IViewFootprint
    {
        private readonly PublicAoiWorld world;
        public List<(int X, int Z, long Version, long Tick)> Calls { get; } = new();
        public HashSet<int> Included { get; set; } = new() { -1, 0, 1, 2, 3, 4 };
        public int? ThrowAt { get; set; }
        public int Throws { get; private set; }
        public long Version => 19;

        public Footprint(PublicAoiWorld world)
        {
            this.world = world;
        }

        public RegionCellRelation ClassifyCell(ViewRect cell)
        {
            int x = (int)Math.Floor(cell.MinX / 8);
            int z = (int)Math.Floor(cell.MinZ / 8);
            Calls.Add((x, z, world.PublishedVersion, world.NowTick));
            if (ThrowAt == x)
            {
                Throws++;
                throw new InvalidOperationException("P03-independent-classifier");
            }
            return Included.Contains(x) ? RegionCellRelation.Boundary : RegionCellRelation.Outside;
        }

        public bool Exactly(int first, int last, long version, long tick)
        {
            return Calls.Count == last - first + 1 && Calls.All(c => c.Z == 0 && c.Version == version && c.Tick == tick) &&
                Calls.Select(c => c.X).ToHashSet().SetEquals(Enumerable.Range(first, last - first + 1));
        }
    }

    private static ViewSpec Classified(Footprint v, Footprint u)
    {
        return new ViewSpec(threeCells, fiveCells, v, u);
    }

    private static void CheckObserver(PublicAoiWorld world, ObserverHandle observer, Dictionary<int, EntityHandle> entities,
        int[] v, int[] u, string label)
    {
        Need(label + ".real-A13-snapshot", Registry(world).TryGetSubscription(observer, out SubscriptionSnapshot s));
        Check(label + ".actual-V", s.Cells.VisibleCells.ToHashSet().SetEquals(v.Select(Cell)));
        Check(label + ".actual-U", s.Cells.PreloadOnlyCells.ToHashSet().SetEquals(u.Select(Cell)));
        Check(label + ".exclusive", !s.Cells.VisibleCells.Intersect(s.Cells.PreloadOnlyCells).Any());
        EntityHandle[] buffer = new EntityHandle[20];
        ReadCount visible = world.GetVisible(observer, buffer);
        Check(label + ".visible-bulk", visible.Status == ReadStatus.Complete && visible.Version == world.PublishedVersion &&
            visible.Written == v.Length && buffer.Take(visible.Written).ToHashSet().SetEquals(v.Select(i => entities[i])));
        ReadCount preload = world.GetPreload(observer, buffer);
        Check(label + ".preload-bulk", preload.Status == ReadStatus.Complete && preload.Version == world.PublishedVersion &&
            preload.Written == u.Length && buffer.Take(preload.Written).ToHashSet().SetEquals(u.Select(i => entities[i])));
        foreach (var pair in entities)
        {
            Zone expected = v.Contains(pair.Key) ? Zone.Visible : u.Contains(pair.Key) ? Zone.Preload : Zone.Hidden;
            Check(label + ".single-" + pair.Key, world.GetState(observer, pair.Value) == expected);
        }
    }

    private static void Success()
    {
        const string Label = "P-P03.success";
        using PublicAoiWorld world = World(6101);
        Dictionary<int, EntityHandle> entities = new();
        for (int x = -1; x <= 3; x++)
        {
            EntityHandle h = world.Create(400 + x, At(x), shape);
            Need(Label + ".create-" + x, h != default);
            entities.Add(x, h);
        }
        ObserverHandle existing = world.RegisterObserver(new ViewSpec(initialVisible, initialPreload));
        Need(Label + ".initial", existing != default && world.Tick(80) == TickStatus.Published);
        long version = world.PublishedVersion;
        Footprint registeredV = new(world), registeredU = new(world), updatedV = new(world), updatedU = new(world);
        Footprint overwritten = new(world), canceled = new(world);
        ObserverHandle added = world.RegisterObserver(Classified(registeredV, registeredU));
        Need(Label + ".register-accepted", added != default);
        Need(Label + ".overwritten-accepted", world.UpdateObserver(existing, Classified(overwritten, new Footprint(world))) == WriteStatus.Queued);
        Need(Label + ".update-accepted", world.UpdateObserver(existing, Classified(updatedV, updatedU)) == WriteStatus.Queued);
        ObserverHandle cancel = world.RegisterObserver(Classified(canceled, new Footprint(world)));
        Need(Label + ".cancel-accepted", cancel != default && world.RemoveObserver(cancel) == WriteStatus.Queued);
        Check(Label + ".register-accept-V", registeredV.Exactly(-1, 1, version, 80));
        Check(Label + ".register-accept-U", registeredU.Exactly(-1, 3, version, 80));
        Check(Label + ".update-accept-V", updatedV.Exactly(-1, 1, version, 80));
        Check(Label + ".update-accept-U", updatedU.Exactly(-1, 3, version, 80));
        Check(Label + ".old-subscription-precommit", world.GetState(existing, entities[0]) == Zone.Visible &&
            world.GetState(existing, entities[1]) == Zone.Preload && world.GetState(added, entities[0]) == Zone.NotFound);
        foreach (Footprint f in new[] { registeredV, registeredU, updatedV, updatedU, overwritten, canceled })
        {
            f.Calls.Clear();
        }
        registeredV.Included = new() { -1, 1 };
        registeredU.Included = new() { -1, 0, 1, 2 };
        updatedV.Included = new() { 0 };
        updatedU.Included = new() { -1, 0, 1, 2, 3 };
        overwritten.ThrowAt = 0;
        canceled.ThrowAt = 0;
        Need(Label + ".single-publish", world.Tick(81) == TickStatus.Published && world.PublishedVersion == version + 1);
        Check(Label + ".register-V-prepare-exact-once-old-state", registeredV.Exactly(-1, 1, version, 80),
            JsonSerializer.Serialize(registeredV.Calls.Select(x => new { x.X, x.Z, x.Version, x.Tick })));
        Check(Label + ".register-U-prepare-exact-once-old-state", registeredU.Exactly(-1, 3, version, 80));
        Check(Label + ".update-V-prepare-exact-once-old-state", updatedV.Exactly(-1, 1, version, 80));
        Check(Label + ".update-U-prepare-exact-once-old-state", updatedU.Exactly(-1, 3, version, 80));
        Check(Label + ".obsolete-never-classified", overwritten.Calls.Count == 0 && canceled.Calls.Count == 0);
        Check(Label + ".cancel-remains-invalid", world.GetState(cancel, entities[0]) == Zone.NotFound &&
            !Registry(world).TryGetSubscription(cancel, out _));
        CheckObserver(world, added, entities, new[] { -1, 1 }, new[] { 0, 2 }, Label + ".added");
        CheckObserver(world, existing, entities, new[] { 0 }, new[] { -1, 1, 2, 3 }, Label + ".existing");
        int classified = registeredV.Calls.Count + registeredU.Calls.Count + updatedV.Calls.Count + updatedU.Calls.Count;
        Check(Label + ".no-classification-on-empty-next", world.Tick(82) == TickStatus.Unchanged &&
            registeredV.Calls.Count + registeredU.Calls.Count + updatedV.Calls.Count + updatedU.Calls.Count == classified);
    }

    private static void Fault(bool update)
    {
        string label = "N-P03." + (update ? "update-fault" : "register-fault");
        using PublicAoiWorld world = World(update ? 6103 : 6102);
        EntityHandle a = world.Create(501, At(0), shape);
        EntityHandle b = world.Create(502, At(1), shape);
        ObserverHandle existing = world.RegisterObserver(new ViewSpec(initialVisible, initialPreload));
        Need(label + ".initial-accepted", a != default && b != default && existing != default &&
            world.SetMotion(a, new MotionPlan(new Position(0.5, 0, 0), 1200, 3, MotionTrust.GuaranteedLinear)) == WriteStatus.Queued);
        Need(label + ".initial-tick80", world.Tick(80) == TickStatus.Published && world.NowTick == 80 &&
            world.GetState(existing, a) == Zone.Visible && world.GetState(existing, b) == Zone.Preload);
        Need(label + ".real-original-ticket", world.TryGetAppointment(a, out EntityAppointment previous) &&
            previous.HasProviderTicket && previous.DueTick > 81);
        string physical = PhysicalReceipt(world, previous);
        Need(label + ".native-Wheel-live", physical.Contains("\"found\":true") && physical.Contains("\"loc\":\"Wheel\""), physical);
        string beforeA = EntitySnapshot(world, a);
        string beforeB = EntitySnapshot(world, b);
        string beforeBuckets = Buckets(world);
        string beforeObserver = ObserverSnapshot(world, existing, new[] { a, b });
        long version = world.PublishedVersion;
        long processed = world.ProcessedDueCount;
        int callbacks = 0;
        world.Changed += (observer, v, changes) => callbacks++;
        Footprint bad = new(world), goodU = new(world);
        ViewSpec view = Classified(bad, goodU);
        ObserverHandle target = existing;
        if (update)
        {
            Need(label + ".update-accepted", world.UpdateObserver(existing, view) == WriteStatus.Queued);
        }
        else
        {
            target = world.RegisterObserver(view);
            Need(label + ".register-accepted", target != default && target != existing);
        }
        Need(label + ".accepted-with-real-classification", bad.Exactly(-1, 1, version, 80));
        bad.Calls.Clear();
        goodU.Calls.Clear();
        bad.ThrowAt = 0;
        Need(label + ".motion-invalidation-queued", world.InvalidateMotion(a) == WriteStatus.Queued);
        Need(label + ".position-queued", world.SetPosition(a, At(3)) == WriteStatus.Queued);
        Check(label + ".precommit-old-state", EntitySnapshot(world, a) == beforeA && Buckets(world) == beforeBuckets &&
            ObserverSnapshot(world, existing, new[] { a, b }) == beforeObserver && world.NowTick == 80 &&
            world.PublishedVersion == version && world.TryGetAppointment(a, out EntityAppointment still) && still == previous);
        TickStatus result = TickStatus.Unchanged;
        bool threw = false;
        try
        {
            result = world.Tick(81);
        }
        catch (InvalidOperationException ex) when (ex.Message == "P03-independent-classifier")
        {
            threw = true;
        }
        Check(label + ".fault-reached-once", bad.Throws == 1 && bad.Calls.Last().X == 0, bad.Throws.ToString());
        Check(label + ".fault-before-publication", bad.Calls.All(call => call.Version == version && call.Tick == 80),
            JsonSerializer.Serialize(bad.Calls.Select(x => new { x.X, x.Z, x.Version, x.Tick })));
        Check(label + ".explicit-unchanged-no-throw", !threw && result == TickStatus.Unchanged,
            $"threw={threw};result={result}");
        bool versionGood = world.PublishedVersion == version;
        bool clockGood = world.NowTick == 80;
        bool poseGood = EntitySnapshot(world, a) == beforeA;
        bool logicalGood = world.TryGetAppointment(a, out EntityAppointment after) && after == previous;
        bool physicalGood = PhysicalReceipt(world, previous) == physical;
        bool observerGood = ObserverSnapshot(world, existing, new[] { a, b }) == beforeObserver;
        Check(label + ".failedVersionStable", versionGood, $"old={version};now={world.PublishedVersion}");
        Check(label + ".failedClockStable", clockGood, $"old=80;now={world.NowTick}");
        Check(label + ".failedPoseStable", poseGood, EntitySnapshot(world, a));
        Check(label + ".failedTicketStable", logicalGood);
        Check(label + ".failedReadStable", observerGood && (update || world.GetState(target, a) == Zone.NotFound));
        Check(label + ".native-ticket-clock-stable", physicalGood, PhysicalReceipt(world, previous));
        Check(label + ".other-pose-stable", EntitySnapshot(world, b) == beforeB);
        Check(label + ".actual-buckets-stable", Buckets(world) == beforeBuckets);
        Check(label + ".notification-silent", callbacks == 0 && world.ProcessedDueCount == processed);
        Check(label + ".batch-cleared", world.PendingStagedCount == 0 && world.ObserverCount == 1 &&
            (update || world.UpdateObserver(target, view) == WriteStatus.InvalidHandle));
        if (!versionGood || !clockGood || !poseGood || !logicalGood || !physicalGood || !observerGood)
        {
            Check(label + ".actual-old-retry-precondition", false, "Original committed state already lost, cannot fake a same-tick retry");
            return;
        }
        bad.ThrowAt = null;
        Need(label + ".retry-motion", world.InvalidateMotion(a) == WriteStatus.Queued && world.SetPosition(a, At(3)) == WriteStatus.Queued);
        ObserverHandle retry = existing;
        if (update)
        {
            Need(label + ".retry-update", world.UpdateObserver(existing, new ViewSpec(initialVisible, initialPreload)) == WriteStatus.Queued);
        }
        else
        {
            retry = world.RegisterObserver(new ViewSpec(initialVisible, initialPreload));
            Need(label + ".retry-register", retry != default && retry != target);
        }
        Need(label + ".retry-real-publish", world.Tick(81) == TickStatus.Published && world.NowTick == 81 &&
            world.PublishedVersion == version + 1);
        Check(label + ".retry-pose-and-retire-old", world.TryGetPublishedEntity(a, out HostEntitySnapshot moved) && moved.X == At(3).X &&
            !world.TryGetAppointment(a, out _) && world.GetState(existing, a) == Zone.Hidden && world.GetState(retry, a) == Zone.Hidden);
        Check(label + ".retry-original-b-still-readable", world.GetState(existing, b) == Zone.Preload &&
            world.GetState(retry, b) == Zone.Preload && callbacks >= 1);
        long published = world.PublishedVersion;
        int delivered = callbacks;
        Check(label + ".retry-same-time-no-repeat", world.Tick(81) == TickStatus.Unchanged &&
            world.PublishedVersion == published && callbacks == delivered);
    }

    private static void AcceptanceFault()
    {
        const string Label = "N-P03.acceptance";
        using PublicAoiWorld world = World(6104);
        EntityHandle entity = world.Create(123, At(0), shape);
        ObserverHandle observer = world.RegisterObserver(new ViewSpec(initialVisible, initialPreload));
        Need(Label + ".initial", entity != default && observer != default && world.Tick(80) == TickStatus.Published);
        Need(Label + ".old-valid-write", world.SetPosition(entity, At(1)) == WriteStatus.Queued);
        int before = world.PendingStagedCount;
        Footprint v = new(world) { ThrowAt = 0 }, u = new(world);
        ViewSpec view = Classified(v, u);
        ObserverHandle failed = default;
        bool registerThrew = false;
        try
        {
            failed = world.RegisterObserver(view);
        }
        catch (InvalidOperationException ex) when (ex.Message == "P03-independent-classifier")
        {
            registerThrew = true;
        }
        Check(Label + ".register-reject", !registerThrew && failed == default && v.Throws == 1);
        bool updateThrew = false;
        WriteStatus status = WriteStatus.InvalidInput;
        try
        {
            status = world.UpdateObserver(observer, view);
        }
        catch (InvalidOperationException ex) when (ex.Message == "P03-independent-classifier")
        {
            updateThrew = true;
        }
        Check(Label + ".update-reject", !updateThrew && status == WriteStatus.InvalidInput && v.Throws == 2);
        Check(Label + ".prior-write-persists", world.PendingStagedCount == before && world.NowTick == 80);
        Check(Label + ".prior-write-publishes", world.Tick(81) == TickStatus.Published &&
            world.TryGetPublishedEntity(entity, out HostEntitySnapshot moved) && moved.X == At(1).X);
        bool resolverThrew = false, resolved = false;
        SubscriptionCellSet cells = null;
        try
        {
            resolved = SubscriptionCellResolver.TryResolveView(view, 8, IndexLayer.Coarse, out cells);
        }
        catch (InvalidOperationException ex) when (ex.Message == "P03-independent-classifier")
        {
            resolverThrew = true;
        }
        Check(Label + ".actual-A13-resolver-reject", !resolverThrew && !resolved && cells == null && v.Throws == 3);
    }

    private static void Access()
    {
        const string Label = "P-P03.access";
        Type registry = typeof(ObserverSubscriptionRegistry);
        Type[] parameters = { typeof(ObserverHandle), typeof(SubscriptionCellSet) };
        MethodInfo update = registry.GetMethod("UpdateObserver", BindingFlags.Instance | BindingFlags.NonPublic, null, parameters, null);
        MethodInfo commit = registry.GetMethod("CommitReservedObserver", BindingFlags.Instance | BindingFlags.NonPublic, null, parameters, null);
        Check(Label + ".update-internal", update != null && update.IsAssembly);
        Check(Label + ".commit-internal", commit != null && commit.IsAssembly);
        Check(Label + ".only-trusted-friend", registry.Assembly.GetCustomAttributes<InternalsVisibleToAttribute>()
            .Select(a => a.AssemblyName).ToHashSet().SetEquals(new[] { "WorldSpatial.A24" }));
        Check(Label + ".public-view-old", registry.GetMethod("UpdateObserver", new[] { typeof(ObserverHandle), typeof(ViewSpec) }) != null &&
            registry.GetMethod("CommitReservedObserver", new[] { typeof(ObserverHandle), typeof(ViewSpec) }) != null);
    }
}
