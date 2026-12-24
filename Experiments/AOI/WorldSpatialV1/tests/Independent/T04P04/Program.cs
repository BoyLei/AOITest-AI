using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Text.Json;
using WorldSpatial.V1.Contracts;
using WorldSpatial.V1.Deadline;
using WorldSpatial.V1.Deadline.EntityDue;
using WorldSpatial.V1.Integration.Deadline;
using WorldSpatial.V1.Integration.PublicFacade;
using WorldSpatial.V1.Membership.LayerRouter;
using WorldSpatial.V1.Ports;
using WorldSpatial.V1.StaticIndex;

namespace WorldSpatial.T04.P04.Independent;

/// <summary>独立真实普通写再入验收，隔离受理、准备和提交后正式通知。</summary>
internal static class Program
{
    private static readonly ShapeConfig shape = new(ShapeKind.Sphere, default, default, 0.3, 0);
    private static readonly ShapeConfig newShape = new(ShapeKind.Sphere, default, default, 0.8, 0);
    private static readonly Rotation turned = new(0, 0.7071067811865476, 0, 0.7071067811865476);
    private static readonly MotionPlan plan = new(new Position(0.5, 0, 0), 1200, 3, MotionTrust.GuaranteedLinear);
    private static readonly MotionPlan newPlan = new(new Position(-0.5, 0, 0), 1200, 4, MotionTrust.GuaranteedLinear);
    private static readonly BakedCell[] newCells = { new(10, 0), new(11, 0) };
    private static readonly string[] apis = {
        "Create", "RegisterObserver", "Remove", "SetPosition", "SetMotion", "InvalidateMotion", "SetOrientation",
        "SetShape", "UpdateObserver", "RemoveObserver", "ImportStatic", "UnloadStatic", "StageLayerCoverage",
        "StageSetPosition", "StageSetMotion", "StageRemove", "StageObserverUpdate", "UpdateLayerCoverage"
    };
    private static int count;
    private static int red;
    private static long identity = 7400;

    private static int Main(string[] args)
    {
        if (args.Length != 1)
        {
            return 2;
        }
        string selected = args[0];
        bool executed = false;
        for (int i = 0; i < apis.Length; i++)
        {
            foreach (string phase in new[] { "accept", "prepare" })
            {
                string label = "N-P04." + apis[i] + "." + phase;
                if (selected == "all" || selected == "matrix" || selected == apis[i] + "." + phase)
                {
                    executed = true;
                    int entry = i;
                    Run(label, () => Matrix(entry, phase == "prepare", label));
                }
            }
        }
        if (selected == "all" || selected == "exceptions")
        {
            executed = true;
            Run("P-P04.accept-exception", () => ExceptionCase(false));
            Run("P-P04.prepare-exception", () => ExceptionCase(true));
        }
        if (selected == "all" || selected == "changed")
        {
            executed = true;
            Run("P-P04.changed", ChangedCase);
        }
        Console.WriteLine(JsonSerializer.Serialize(new { summary = true, count, failures = red, executed }));
        return !executed ? 2 : red == 0 ? 0 : 1;
    }

    private static void Run(string label, Action action)
    {
        try
        {
            action();
        }
        catch (Exception ex)
        {
            Check(label + ".unexpected", false, ex.ToString());
        }
    }

    private static void Check(string label, bool passed, string detail = "")
    {
        count++;
        if (!passed)
        {
            red++;
        }
        Console.WriteLine(JsonSerializer.Serialize(new { label, passed, detail }));
    }

    private static void Need(string label, bool passed, string detail = "")
    {
        Check(label, passed, detail);
        if (!passed)
        {
            throw new InvalidOperationException("Precondition " + label);
        }
    }

    private static ViewSpec View(int x, IViewFootprint footprint = null)
    {
        ViewRect rect = new(8 * x, 0, 8 * x + 7.9, 7.9);
        return new ViewSpec(rect, rect, footprint);
    }

    private static Position At(int x) => new(8 * x + 4, 1, 4);

    /// <summary>真实静态包输入，记录外部 getter 是否被提前调用。</summary>
    private sealed class Package : IStaticSceneData
    {
        private readonly long id;
        private readonly BakedCell[] cells = { new(12, 0) };
        public int Reads { get; private set; }

        public Package(long scene) => id = scene;

        public long SceneId
        {
            get
            {
                Reads++;
                return id;
            }
        }

        public int Count
        {
            get
            {
                Reads++;
                return 1;
            }
        }

        public StaticEntity At(int index)
        {
            Reads++;
            return new StaticEntity(77, Program.At(12), new ShapeConfig(ShapeKind.Box, default, new Position(2, 2, 2), 0, 0));
        }

        public ReadOnlySpan<BakedCell> OccupiedCells(int index)
        {
            Reads++;
            return cells;
        }

        public ReadOnlySpan<Position> OriginalVertices(int index)
        {
            Reads++;
            return Array.Empty<Position>();
        }

        public ReadOnlySpan<int> OriginalTriangles(int index)
        {
            Reads++;
            return Array.Empty<int>();
        }
    }

    /// <summary>真实外部分类器，只在选定受理或准备调用执行一次嵌套操作。</summary>
    private sealed class Classifier : IViewFootprint
    {
        public bool Armed { get; set; }
        public Action Action { get; set; }
        public int Calls { get; private set; }
        public int Attempts { get; private set; }
        public ViewRect SeenCell { get; private set; }
        public long Version => 1;

        public RegionCellRelation ClassifyCell(ViewRect cell)
        {
            Calls++;
            SeenCell = cell;
            if (Armed)
            {
                Armed = false;
                Attempts++;
                Action();
            }
            return RegionCellRelation.Inside;
        }
    }

    /// <summary>每个具体入口独立构建真实公共世界与有效 Fish 票。</summary>
    private sealed class Fixture : IDisposable
    {
        public PublicAoiWorld World { get; }
        public EntityHandle Target { get; }
        public EntityHandle AtNewView { get; }
        public EntityHandle Mover { get; }
        public ObserverHandle TargetObserver { get; }
        public ObserverHandle OtherObserver { get; }
        public EntityAppointment Ticket { get; }
        public Package NewPackage { get; } = new(821);
        public List<(ObserverHandle Observer, long Version, ZoneChange[] Changes)> Notices { get; } = new();

        public Fixture(string label)
        {
            World = new PublicAoiWorld(new WorldSession(++identity, 2), DeadlineProviderKind.FishMMO,
                new DeadlineHostOptions { Capacity = 16, FishSpokes = 256, CellWidth = 8, Layer = IndexLayer.Coarse,
                    SafetyMargin = 0.25, PredictionLimitTicks = 200, VisibleTicks = 200, PreloadTicks = 220, ExternalTicks = 240 });
            Target = World.Create(101, At(0), shape);
            AtNewView = World.Create(102, At(3), shape);
            Mover = World.Create(103, At(5), shape);
            Need(label + ".fixture-three-real-handles", Target != default && AtNewView != default && Mover != default);
            TargetObserver = World.RegisterObserver(View(0));
            OtherObserver = World.RegisterObserver(View(5));
            Need(label + ".fixture-inputs", TargetObserver != default && OtherObserver != default
                && World.ImportStatic(new Package(820)) == WriteStatus.Queued
                && World.SetMotion(Target, plan) == WriteStatus.Queued);
            Need(label + ".fixture-published", World.Tick(80) == TickStatus.Published
                && World.GetState(TargetObserver, Target) == Zone.Visible
                && World.GetState(OtherObserver, Mover) == Zone.Visible
                && World.TryGetStatic(820, 77, out _) && World.ObserverCount == 2);
            Need(label + ".fixture-fish-ticket", World.ProviderKind == DeadlineProviderKind.FishMMO
                && World.ProviderId == "fishmmo-timerwheel-1155a0dee2f9"
                && World.TryGetAppointment(Target, out EntityAppointment receipt)
                && receipt.HasProviderTicket && receipt.DueTick > 84);
            World.TryGetAppointment(Target, out EntityAppointment old);
            Ticket = old;
            Need(label + ".fixture-native-receipt", NativeReceipt(World, Ticket).Contains("\"found\":true"));
            World.Changed += (observer, version, changes) => Notices.Add((observer, version, changes.ToArray()));
        }

        public void Dispose() => World.Dispose();
    }

    private static object ReadField(object owner, string name)
    {
        return owner.GetType().GetField(name, BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic).GetValue(owner);
    }

    /// <summary>仅在独立测试读真实 Fish 原始票，不向产品写或替换内部对象。</summary>
    private static string NativeReceipt(PublicAoiWorld world, EntityAppointment ticket)
    {
        object fish = ReadField(ReadField(ReadField(world, "host"), "dueBook"), "scheduler");
        object wheel = ReadField(fish, "wheel");
        int slot = (int)ReadField(ticket.Ticket, "Slot");
        object[] parameters = { slot, 0u };
        bool found = (bool)wheel.GetType().GetMethod("TryGetDue").Invoke(wheel, parameters);
        return JsonSerializer.Serialize(new { found, slot, due = parameters[1], epoch = ReadField(fish, "epoch") });
    }

    private static string EntityState(PublicAoiWorld world, EntityHandle entity)
    {
        if (!world.TryGetPublishedEntity(entity, out HostEntitySnapshot snapshot))
        {
            return "absent";
        }
        return JsonSerializer.Serialize(new { snapshot.X, snapshot.Y, snapshot.Z, snapshot.Shape, snapshot.Orientation,
            snapshot.PoseVersion, snapshot.ShapeVersion, snapshot.HasPlan, snapshot.Plan,
            snapshot.HasCertificate, snapshot.Certificate, snapshot.ReservationRevision, snapshot.ReservationDueTick,
            snapshot.FatBounds, snapshot.TightBounds,
            cells = snapshot.RegisteredCells.OrderBy(c => c.Layer).ThenBy(c => c.X).ThenBy(c => c.Z) });
    }

    private static string ObserverState(Fixture f, ObserverHandle observer, bool includeVersion)
    {
        PublicAoiWorld world = f.World;
        EntityHandle[] buffer = new EntityHandle[16];
        ReadCount v = world.GetVisible(observer, buffer);
        EntityHandle[] visible = buffer.Take(v.Written).OrderBy(h => h.Slot).ToArray();
        ReadCount u = world.GetPreload(observer, buffer);
        return JsonSerializer.Serialize(new { visible, preload = buffer.Take(u.Written).OrderBy(h => h.Slot).ToArray(),
            v.Status, v.Required, v.Written, preloadStatus = u.Status, preloadRequired = u.Required,
            preloadWritten = u.Written, version = includeVersion ? v.Version : 0, preloadVersion = includeVersion ? u.Version : 0,
            zones = new[] { f.Target, f.AtNewView, f.Mover }.Select(h => world.GetState(observer, h)) });
    }

    private static string StaticState(Fixture f)
    {
        PublicAoiWorld w = f.World;
        HashSet<StaticKey> keys = new();
        w.QueryStaticCells(new BakedCell[] { new(12, 0) }, keys);
        return JsonSerializer.Serialize(new { w.StaticVersion, w.StaticSceneCount, w.StaticEntityCount, w.StaticBucketCount,
            old = w.TryGetStatic(820, 77, out StaticKey k) && w.TryGetStatic(k, out _), key = k,
            fresh = w.TryGetStatic(821, 77, out _), keys = keys.OrderBy(x => x.ToString()).ToArray() });
    }

    private static bool BucketContains(PublicAoiWorld world, CellKey key, EntityHandle entity)
    {
        EntityHandle[] buffer = new EntityHandle[16];
        ReadCount result = world.ReadPublishedCell(key, buffer);
        return result.Status == ReadStatus.Complete && buffer.Take(result.Written).Contains(entity);
    }

    private static string TargetBuckets(Fixture f)
    {
        return JsonSerializer.Serialize(
            (from layer in new[] { IndexLayer.Fine, IndexLayer.Coarse, IndexLayer.Large }
            from x in Enumerable.Range(0, 13)
            let key = new CellKey(layer, x, 0)
            where BucketContains(f.World, key, f.Target)
            select key).ToArray());
    }

    private static string Snapshot(Fixture f)
    {
        PublicAoiWorld w = f.World;
        EntityHandle[] buffer = new EntityHandle[16];
        var cells = from layer in new[] { IndexLayer.Fine, IndexLayer.Coarse, IndexLayer.Large }
                    from x in Enumerable.Range(0, 13)
                    let key = new CellKey(layer, x, 0)
                    let result = w.ReadPublishedCell(key, buffer)
                    select new { key, result, handles = buffer.Take(result.Written).OrderBy(h => h.Slot).ToArray() };
        bool hasTicket = w.TryGetAppointment(f.Target, out EntityAppointment receipt);
        return JsonSerializer.Serialize(new { w.NowTick, w.PublishedVersion, w.LayerRouterVersion, w.ObserverCount,
            rows = w.Diagnostics.DenseRowCount, w.ProcessedDueCount, w.AppointmentFailures,
            target = EntityState(w, f.Target), other = EntityState(w, f.AtNewView), mover = EntityState(w, f.Mover),
            hasTicket, receipt, native = NativeReceipt(w, f.Ticket), cells = cells.ToArray(),
            staticState = StaticState(f), observer = ObserverState(f, f.TargetObserver, true),
            outer = ObserverState(f, f.OtherObserver, true), w.ProviderId, hasNewId = w.TryFindById(999, out _),
            route = w.TryGetDynamicRoute(f.Target, out DynamicRoute r) ? r : DynamicRoute.None,
            notices = f.Notices.Count });
    }

    private static object Invoke(Fixture f, string api)
    {
        PublicAoiWorld w = f.World;
        return api switch
        {
            "Create" => w.Create(999, At(7), shape),
            "RegisterObserver" => w.RegisterObserver(View(0)),
            "Remove" => w.Remove(f.Target),
            "SetPosition" => w.SetPosition(f.Target, At(9)),
            "SetMotion" => w.SetMotion(f.Target, newPlan),
            "InvalidateMotion" => w.InvalidateMotion(f.Target),
            "SetOrientation" => w.SetOrientation(f.Target, turned),
            "SetShape" => w.SetShape(f.Target, newShape),
            "UpdateObserver" => w.UpdateObserver(f.TargetObserver, View(3)),
            "RemoveObserver" => w.RemoveObserver(f.TargetObserver),
            "ImportStatic" => w.ImportStatic(f.NewPackage),
            "UnloadStatic" => w.UnloadStatic(820),
            "StageLayerCoverage" => w.StageLayerCoverage(f.Target, newCells),
            "StageSetPosition" => w.StageSetPosition(f.Target, At(9)),
            "StageSetMotion" => w.StageSetMotion(f.Target, newPlan),
            "StageRemove" => w.StageRemove(f.Target),
            "StageObserverUpdate" => w.StageObserverUpdate(f.TargetObserver, View(3)),
            "UpdateLayerCoverage" => w.UpdateLayerCoverage(f.Target, newCells),
            _ => throw new ArgumentOutOfRangeException(nameof(api))
        };
    }

    private static bool Rejected(object result, DynamicRoute oldRoute, long oldVersion)
    {
        return result switch
        {
            EntityHandle h => h == default,
            ObserverHandle h => h == default,
            WriteStatus status => status == WriteStatus.Conflict,
            LayerDecision d => d.Status == LayerRouteStatus.Conflict && d.Route == oldRoute && d.Version == oldVersion
                && d.FineCellCount == 0 && d.CoarseCellCount == 0 && d.AddedCells == 0 && d.RemovedCells == 0 && !d.RouteChanged,
            _ => false
        };
    }

    private static bool Accepted(object result)
    {
        return result switch
        {
            EntityHandle h => h != default,
            ObserverHandle h => h != default,
            WriteStatus status => status == WriteStatus.Queued,
            LayerDecision d => d.Status == LayerRouteStatus.Unchanged,
            _ => false
        };
    }

    private static bool ControlResult(Fixture f, string api, object result)
    {
        PublicAoiWorld w = f.World;
        bool found = w.TryGetPublishedEntity(f.Target, out HostEntitySnapshot s);
        switch (api)
        {
            case "Create":
                return w.TryFindById(999, out EntityHandle h) && h == (EntityHandle)result && w.TryGetPublishedEntity(h, out _);
            case "RegisterObserver":
                return w.GetState((ObserverHandle)result, f.Target) == Zone.Visible;
            case "Remove":
            case "StageRemove":
                return !found && !w.TryFindById(101, out _) && !w.TryGetAppointment(f.Target, out _);
            case "SetPosition":
            case "StageSetPosition":
                return found && s.X == At(9).X && s.Z == At(9).Z;
            case "SetMotion":
            case "StageSetMotion":
                return found && s.HasPlan && s.Plan == newPlan;
            case "InvalidateMotion":
                return found && !s.HasPlan && !w.TryGetAppointment(f.Target, out _);
            case "SetShape":
                return found && s.Shape == newShape;
            case "SetOrientation":
                return found && s.Orientation == turned;
            case "UpdateObserver":
            case "StageObserverUpdate":
                return w.GetState(f.TargetObserver, f.Target) == Zone.Hidden && w.GetState(f.TargetObserver, f.AtNewView) == Zone.Visible;
            case "RemoveObserver":
                return w.GetState(f.TargetObserver, f.Target) == Zone.NotFound;
            case "ImportStatic":
                return w.TryGetStatic(821, 77, out _) && f.NewPackage.Reads > 0;
            case "UnloadStatic":
                return !w.TryGetStatic(820, 77, out _);
            case "UpdateLayerCoverage":
            case "StageLayerCoverage":
                return w.TryBuildPrecisionCoverage(f.Target, true, out var cov)
                    && cov.Cells.ToArray().ToHashSet().SetEquals(newCells.Select(c => new CellKey(IndexLayer.Coarse, c.X, c.Z)))
                    && w.GetState(f.TargetObserver, f.Target) == Zone.Hidden
                    && BucketContains(w, new CellKey(IndexLayer.Coarse, 10, 0), f.Target)
                    && BucketContains(w, new CellKey(IndexLayer.Coarse, 11, 0), f.Target);
            default:
                return false;
        }
    }

    private static void Matrix(int entry, bool prepare, string label)
    {
        using Fixture f = new(label);
        PublicAoiWorld w = f.World;
        string api = apis[entry];
        long version = w.PublishedVersion;
        string before = Snapshot(f), beforeTarget = EntityState(w, f.Target), beforeStatic = StaticState(f);
        string oldObserver = ObserverState(f, f.TargetObserver, false), native = NativeReceipt(w, f.Ticket);
        string targetBuckets = TargetBuckets(f);
        Need(label + ".fixture-target-member", targetBuckets != "[]");
        Need(label + ".fixture-target-route", w.TryGetDynamicRoute(f.Target, out DynamicRoute priorRoute));
        Need(label + ".legitimate-write", w.SetPosition(f.Mover, At(3)) == WriteStatus.Queued);
        Classifier classifier = new();
        object result = null;
        bool oldReads = false, pendingUnchanged = false, oldRouteFound = false;
        DynamicRoute oldRoute = DynamicRoute.None;
        long routeVersion = 0;
        classifier.Action = () =>
        {
            string current = Snapshot(f);
            int queued = w.PendingStagedCount;
            oldRouteFound = w.TryGetDynamicRoute(f.Target, out oldRoute);
            routeVersion = w.LayerRouterVersion;
            result = Invoke(f, api);
            pendingUnchanged = w.PendingStagedCount == queued;
            oldReads = current == before && Snapshot(f) == before;
        };

        // Alternate actual outer registration and update to cover both acceptance and prepare APIs.
        bool register = (entry % 2 == 0) != prepare;
        classifier.Armed = !prepare;
        ObserverHandle outer = register ? w.RegisterObserver(View(3, classifier)) : f.OtherObserver;
        WriteStatus outerStatus = register ? (outer == default ? WriteStatus.InvalidInput : WriteStatus.Queued)
            : w.UpdateObserver(outer, View(3, classifier));
        Check(label + ".outer-accepted", outerStatus == WriteStatus.Queued && classifier.Calls == 1);
        if (prepare)
        {
            classifier.Armed = true;
        }
        TickStatus tick = w.Tick(81);
        Check(label + ".actual-single-external-attempt", classifier.Attempts == 1 && classifier.SeenCell.MinX == 24);
        Check(label + ".exact-rejection", Rejected(result, oldRoute, routeVersion) && oldRouteFound,
            result == null ? "no call" : JsonSerializer.Serialize(result, result.GetType()));
        Check(label + ".old-read-and-no-pending-write", oldReads && pendingUnchanged);
        Check(label + ".package-getters-not-entered", f.NewPackage.Reads == 0);
        Check(label + ".legitimate-one-publish", tick == TickStatus.Published && w.NowTick == 81
            && w.PublishedVersion == version + 1 && classifier.Calls == 2);
        Check(label + ".outer-real-final-state", w.GetState(outer, f.AtNewView) == Zone.Visible
            && w.GetState(outer, f.Mover) == Zone.Visible && w.TryGetPublishedEntity(f.Mover, out HostEntitySnapshot moved)
            && moved.X == At(3).X && w.ObserverCount == (register ? 3 : 2));
        Check(label + ".nested-target-still-old", EntityState(w, f.Target) == beforeTarget
            && StaticState(f) == beforeStatic && ObserverState(f, f.TargetObserver, false) == oldObserver
            && w.TryGetAppointment(f.Target, out EntityAppointment after) && after == f.Ticket
            && NativeReceipt(w, f.Ticket) == native && !w.TryFindById(999, out _)
            && TargetBuckets(f) == targetBuckets && w.TryGetDynamicRoute(f.Target, out DynamicRoute afterRoute) && afterRoute == priorRoute);
        Check(label + ".no-late-or-ghost-write", w.PendingStagedCount == 0 && w.Tick(82) == TickStatus.Unchanged
            && w.PublishedVersion == version + 1 && w.PendingStagedCount == 0 && classifier.Calls == 2);
        // Independent valid-input control: only after finishing both commits and proving no latent write.
        if (Rejected(result, oldRoute, routeVersion) && oldReads && pendingUnchanged && w.NowTick == 82)
        {
            object control = Invoke(f, api);
            Check(label + ".idle-input-was-legal", Accepted(control));
            Check(label + ".idle-real-publish", w.Tick(83) == TickStatus.Published && ControlResult(f, api, control));
        }
    }

    private static void ExceptionCase(bool prepare)
    {
        string label = prepare ? "P-P04.prepare-exception" : "P-P04.accept-exception";
        using Fixture f = new(label);
        PublicAoiWorld w = f.World;
        long version = w.PublishedVersion;
        string before = Snapshot(f);
        Need(label + ".legitimate-pending", w.SetPosition(f.Mover, At(3)) == WriteStatus.Queued);
        Classifier classifier = new() { Armed = !prepare, Action = () => throw new InvalidOperationException("real-classifier-failure") };
        if (prepare)
        {
            Need(label + ".accepted-before-fault", w.UpdateObserver(f.OtherObserver, View(3, classifier)) == WriteStatus.Queued);
            classifier.Armed = true;
            Check(label + ".real-reject", w.Tick(81) == TickStatus.Unchanged && classifier.Attempts == 1
                && w.PendingStagedCount == 0 && Snapshot(f) == before);
            Need(label + ".ordinary-write-after-prepare-failure", w.SetPosition(f.Mover, At(3)) == WriteStatus.Queued);
        }
        else
        {
            Check(label + ".real-reject", w.RegisterObserver(View(3, classifier)) == default
                && classifier.Attempts == 1 && w.PendingStagedCount == 1 && Snapshot(f) == before);
        }
        Check(label + ".ordinary-update-after-error", w.UpdateObserver(f.OtherObserver, View(3)) == WriteStatus.Queued);
        Check(label + ".same-time-retry-publish", w.Tick(81) == TickStatus.Published && w.PublishedVersion == version + 1
            && w.GetState(f.OtherObserver, f.AtNewView) == Zone.Visible && w.GetState(f.OtherObserver, f.Mover) == Zone.Visible);
    }

    private static void ChangedCase()
    {
        const string Label = "P-P04.changed";
        using Fixture f = new(Label);
        PublicAoiWorld w = f.World;
        long version = w.PublishedVersion;
        int callbacks = 0;
        bool sameRead = false;
        WriteStatus status = WriteStatus.InvalidInput;
        w.Changed += (observer, v, changes) =>
        {
            if (observer != f.OtherObserver || callbacks != 0)
            {
                return;
            }
            callbacks++;
            status = w.SetPosition(f.Target, At(9));
            EntityHandle[] buffer = new EntityHandle[16];
            ReadCount visible = w.GetVisible(f.OtherObserver, buffer);
            sameRead = w.PublishedVersion == v && v == version + 1 && visible.Version == v
                && buffer.Take(visible.Written).Contains(f.AtNewView)
                && w.GetState(f.TargetObserver, f.Target) == Zone.Visible
                && w.TryGetPublishedEntity(f.Target, out HostEntitySnapshot snapshot) && snapshot.X == At(0).X;
        };
        Need(Label + ".ordinary-input", w.UpdateObserver(f.OtherObserver, View(3, new Classifier())) == WriteStatus.Queued);
        Check(Label + ".ordinary-changed-write", w.Tick(81) == TickStatus.Published && callbacks == 1
            && status == WriteStatus.Queued && sameRead && w.PendingStagedCount == 1 && w.PublishedVersion == version + 1);
        Check(Label + ".next-tick-only", w.Tick(82) == TickStatus.Published && w.PublishedVersion == version + 2
            && w.TryGetPublishedEntity(f.Target, out HostEntitySnapshot now) && now.X == At(9).X && w.PendingStagedCount == 0);
    }
}
