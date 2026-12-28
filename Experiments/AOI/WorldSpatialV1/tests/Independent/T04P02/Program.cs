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
using WorldSpatial.V1.Ports;
using WorldSpatial.V1.Membership.LayerRouter;
using WorldSpatial.V1.StaticIndex;

namespace WorldSpatial.T04.P02.Independent;

/// <summary>非作者验真实静态场景包六成员在受理期间的全部普通与特殊入口。</summary>
internal static class Program
{
    private static readonly string[] getters = { "SceneId", "Count", "At", "OccupiedCells", "OriginalVertices", "OriginalTriangles" };
    private static readonly string[] ordinary = {
        "Create", "RegisterObserver", "Remove", "SetPosition", "SetMotion", "InvalidateMotion", "SetOrientation",
        "SetShape", "UpdateObserver", "RemoveObserver", "ImportStatic", "UnloadStatic", "StageLayerCoverage",
        "StageSetPosition", "StageSetMotion", "StageRemove", "StageObserverUpdate", "UpdateLayerCoverage"
    };
    private static readonly string[] special = { "Tick", "CommitPending", "AbortPending", "Dispose", "ChangedAdd", "ChangedRemove" };
    private static readonly string[] direct = { "Import", "StageImport", "StageUnload", "Remove", "Unload" };
    private static readonly ShapeConfig staticShape = new(ShapeKind.Box, default, new Position(2, 2, 2), 0, 0);
    private static readonly ShapeConfig shape = new(ShapeKind.Sphere, default, default, 0.3, 0);
    private static int assertions;
    private static int failures;
    private static long identity = 8500;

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
        assertions++;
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
            throw new InvalidOperationException("Fixture " + label);
        }
    }

    private static Position At(int x) => new(x * 8 + 4, 1, 4);
    private static ViewSpec View(int x, IViewFootprint footprint = null, bool preload = false)
    {
        ViewRect visible = new(8 * x, 0, 8 * x + 7.9, 7.9);
        ViewRect outer = preload ? new ViewRect(8 * x, 0, 8 * x + 15.9, 7.9) : visible;
        return new ViewSpec(visible, outer, footprint);
    }


    /// <summary>真实包的六个入口直接进入同一 one-shot 记录器；实际非空三角形及带洞的占格数据。</summary>
    private sealed class Package : IStaticSceneData
    {
        private readonly long id;
        private readonly int start;
        private readonly BakedCell[] cells;
        private readonly Position[] vertices = { new(0, 0, 0), new(2, 0, 0), new(0, 0, 2) };
        private readonly int[] triangles = { 0, 1, 2 };
        public string Chosen { get; set; } = "";
        public Action Action { get; set; }
        public string Invalid { get; set; } = "";
        public List<string> Log { get; } = new();
        public int Calls { get; private set; }
        public bool Complete => Log.SequenceEqual(new[] { "SceneId", "Count", "At:0", "OccupiedCells:0", "OriginalVertices:0", "OriginalTriangles:0" });

        public Package(long id, int start)
        {
            this.id = id;
            this.start = start;
            cells = new BakedCell[] { new(start + 2, 0), new(start, 0), new(start, 0) };
        }

        private void Hit(string name, int index = -1)
        {
            Log.Add(index == -1 ? name : name + ":" + index);
            if (name == Chosen && Calls == 0)
            {
                Calls++;
                Action();
            }
        }

        public long SceneId
        {
            get
            {
                Hit("SceneId");
                return id;
            }
        }

        public int Count
        {
            get
            {
                Hit("Count");
                return Invalid == "count" ? -1 : Invalid == "duplicate" ? 2 : 1;
            }
        }

        public StaticEntity At(int index)
        {
            Hit("At", index);
            return new StaticEntity(77, Program.At(start), staticShape);
        }

        public ReadOnlySpan<BakedCell> OccupiedCells(int index)
        {
            Hit("OccupiedCells", index);
            return Invalid == "cells" ? Array.Empty<BakedCell>() : cells;
        }

        public ReadOnlySpan<Position> OriginalVertices(int index)
        {
            Hit("OriginalVertices", index);
            return vertices;
        }

        public ReadOnlySpan<int> OriginalTriangles(int index)
        {
            Hit("OriginalTriangles", index);
            return Invalid == "mesh" ? new[] { 0, 1, 5 } : triangles;
        }

        public void MutateInputs()
        {
            cells[0] = new BakedCell(99, 0);
            vertices[0] = new Position(99, 0, 0);
            triangles[0] = 99;
        }
    }

    /// <summary>每一入口使用独立真实实体、两个观察者、静态及有效Fish原生票。</summary>
    private sealed class Fixture : IDisposable
    {
        public PublicAoiWorld World { get; }
        public EntityHandle A { get; }
        public EntityHandle B { get; }
        public EntityHandle Mover { get; }
        public ObserverHandle O1 { get; }
        public ObserverHandle O2 { get; }
        public EntityAppointment Ticket { get; }
        public EntityHandle Reserved { get; private set; }
        public List<(ObserverHandle Observer, long Version, ZoneChange[] Changes)> Anchor { get; } = new();
        public List<(ObserverHandle Observer, long Version)> Original { get; } = new();
        public List<(ObserverHandle Observer, long Version)> New { get; } = new();
        public NetZoneBatch OriginalListener { get; }
        public NetZoneBatch NewListener { get; }

        public Fixture(string label)
        {
            World = new PublicAoiWorld(new WorldSession(++identity, 2), DeadlineProviderKind.FishMMO,
                new DeadlineHostOptions { Capacity = 16, FishSpokes = 256, CellWidth = 8, Layer = IndexLayer.Coarse,
                    SafetyMargin = 0.25, PredictionLimitTicks = 200, VisibleTicks = 200, PreloadTicks = 220, ExternalTicks = 240 });
            A = World.Create(101, At(0), shape);
            B = World.Create(102, At(1), shape);
            Mover = World.Create(103, At(5), shape);
            Need(label + ".three-real-handles", A != default && B != default && Mover != default);
            O1 = World.RegisterObserver(View(0, preload: true));
            O2 = World.RegisterObserver(View(5));
            Need(label + ".base-inputs", O1 != default && O2 != default && World.SetMotion(A,
                new MotionPlan(new Position(0.5, 0, 0), 1000, 1, MotionTrust.GuaranteedLinear)) == WriteStatus.Queued
                && World.ImportStatic(new Package(820, 12)) == WriteStatus.Queued);
            Need(label + ".base-published", World.Tick(80) == TickStatus.Published && World.GetState(O1, A) == Zone.Visible
                && World.GetState(O1, B) == Zone.Preload && World.GetState(O2, Mover) == Zone.Visible
                && World.TryGetStatic(820, 77, out _));
            Need(label + ".actual-ticket", World.ProviderId == "fishmmo-timerwheel-1155a0dee2f9"
                && World.TryGetAppointment(A, out EntityAppointment ticket) && ticket.HasProviderTicket && ticket.DueTick > 84);
            World.TryGetAppointment(A, out EntityAppointment old);
            Ticket = old;
            Need(label + ".actual-wheel", Native(World, Ticket).Contains("\"found\":true"));
            OriginalListener = (o, v, c) => Original.Add((o, v));
            NewListener = (o, v, c) => New.Add((o, v));
            World.Changed += (o, v, c) => Anchor.Add((o, v, c.ToArray()));
            World.Changed += OriginalListener;
        }

        public void Stage(string label)
        {
            Reserved = World.Create(999, At(0), shape);
            Need(label + ".real-pending-batch", Reserved != default && World.SetPosition(Mover, At(0)) == WriteStatus.Queued
                && World.ImportStatic(new Package(821, 14)) == WriteStatus.Queued && World.UpdateObserver(O2, View(1, preload: true)) == WriteStatus.Queued && World.PendingStagedCount == 4
                && !World.TryFindById(999, out _) && !World.TryGetStatic(821, 77, out _));
        }

        public bool Final(long version)
        {
            return World.PublishedVersion == version + 1 && World.NowTick == 81
                && World.TryFindById(999, out EntityHandle h) && h == Reserved && World.TryGetPublishedEntity(h, out _)
                && World.TryGetStatic(821, 77, out _) && World.GetState(O1, Mover) == Zone.Visible && World.GetState(O2, B) == Zone.Visible
                && World.TryGetPublishedEntity(Mover, out HostEntitySnapshot moved) && moved.X == At(0).X
                && World.TryGetAppointment(A, out EntityAppointment still) && still == Ticket;
        }

        public void Dispose() => World.Dispose();
    }

    private static object Field(object owner, string field)
    {
        return owner.GetType().GetField(field, BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic).GetValue(owner);
    }

    private static string Native(PublicAoiWorld w, EntityAppointment ticket)
    {
        object fish = Field(Field(Field(w, "host"), "dueBook"), "scheduler"), wheel = Field(fish, "wheel");
        int slot = (int)Field(ticket.Ticket, "Slot");
        object[] values = { slot, 0u };
        bool found = (bool)wheel.GetType().GetMethod("TryGetDue").Invoke(wheel, values);
        object entry = ((Array)Field(fish, "entries")).GetValue(slot);
        return JsonSerializer.Serialize(new { found, slot, due = values[1], generation = Field(entry, "SlotGeneration"),
            revision = Field(entry, "Revision"), epoch = Field(fish, "epoch"), location = Field(entry, "Location").ToString() });
    }

    private static string Read(PublicAoiWorld w, ObserverHandle o, EntityHandle[] entities)
    {
        EntityHandle[] buffer = new EntityHandle[16];
        ReadCount v = w.GetVisible(o, buffer);
        EntityHandle[] visible = buffer.Take(v.Written).OrderBy(x => x.Slot).ToArray();
        ReadCount u = w.GetPreload(o, buffer);
        return JsonSerializer.Serialize(new { v, u, visible, preload = buffer.Take(u.Written).OrderBy(x => x.Slot).ToArray(),
            single = entities.Select(h => w.GetState(o, h)).ToArray() });
    }

    private static int Main(string[] args)
    {
        if (args.Length != 1)
        {
            return 2;
        }
        string selection = args[0];
        bool any = false;
        void Select(string group, string id, Action action)
        {
            if (selection == "all" || selection == group || selection == id)
            {
                any = true;
                Run(id, action);
            }
        }
        foreach (string getter in getters)
        {
            Select("old-read", "old-read." + getter, () => Matrix(getter, "", "P-P02.old-read." + getter));
            foreach (string api in ordinary.Concat(special))
            {
                string id = getter + "." + api;
                Select("matrix", id, () => Matrix(getter, api, "N-P02." + id));
                if (special.Skip(2).Contains(api))
                {
                    Select("uncaught", "uncaught." + id, () => Uncaught(getter, api));
                }
            }
            Select("data-throw", "data-throw." + getter, () => Uncaught(getter, ""));
            foreach (string api in direct)
            {
                string id = "direct." + getter + "." + api;
                Select("direct", id, () => DirectCase(getter, api));
            }
        }
        foreach (string api in ordinary)
        {
            Select("idle-control", "idle-control." + api, () => IdleControl(api));
        }
        Select("normal", "idle", Normal);
        Select("normal", "changed", Changed);
        Console.WriteLine(JsonSerializer.Serialize(new { summary = true, assertions, failures, any }));
        return !any ? 2 : failures == 0 ? 0 : 1;
    }

    private static string StaticState(PublicAoiWorld w)
    {
        HashSet<StaticKey> keys = new();
        var cells = Enumerable.Range(12, 11).Select(x =>
        {
            w.QueryStaticCells(new[] { new BakedCell(x, 0) }, keys);
            return new { x, members = keys.OrderBy(k => k.SceneId).ThenBy(k => k.LocalId).ToArray() };
        }).ToArray();
        var entries = new long[] { 820, 821, 822, 823 }.Select(scene =>
        {
            bool exists = w.TryGetStatic(scene, 77, out StaticKey key) && w.TryGetStatic(key, out _);
            return new { scene, exists, key };
        }).ToArray();
        return JsonSerializer.Serialize(new { w.StaticVersion, w.StaticSceneCount, w.StaticEntityCount,
            w.StaticBucketCount, w.StaticLargeCount, entries, cells });
    }

    private static bool ExactStatic(PublicAoiWorld w, long id, int start)
    {
        if (!w.TryGetStatic(id, 77, out StaticKey key) || !w.TryGetStatic(key, out StaticObjectView view))
        {
            return false;
        }
        HashSet<StaticKey> keys = new();
        w.QueryStaticCells(new[] { new BakedCell(start, 0) }, keys);
        bool near = keys.Contains(key);
        w.QueryStaticCells(new[] { new BakedCell(start + 1, 0) }, keys);
        bool hole = !keys.Contains(key);
        w.QueryStaticCells(new[] { new BakedCell(start + 2, 0) }, keys);
        return key == view.Key && near && hole && keys.Contains(key) && view.Entity.WorldPosition == At(start)
            && view.Cells.SequenceEqual(new[] { new BakedCell(start, 0), new BakedCell(start + 2, 0) })
            && view.OriginalVertices.SequenceEqual(new[] { new Position(0, 0, 0), new Position(2, 0, 0), new Position(0, 0, 2) })
            && view.OriginalTriangles.SequenceEqual(new[] { 0, 1, 2 });
    }

    private static string Snapshot(Fixture f)
    {
        PublicAoiWorld w = f.World;
        EntityHandle[] buffer = new EntityHandle[16];
        EntityHandle[] entities = { f.A, f.B, f.Mover };
        var buckets = (from layer in new[] { IndexLayer.Fine, IndexLayer.Coarse, IndexLayer.Large }
            from x in Enumerable.Range(0, 14)
            let key = new CellKey(layer, x, 0)
            let r = w.ReadPublishedCell(key, buffer)
            select new { key, r, members = buffer.Take(r.Written).OrderBy(h => h.Slot).ToArray() }).ToArray();
        bool gotTicket = w.TryGetAppointment(f.A, out EntityAppointment ticket);
        bool gotRoute = w.TryGetDynamicRoute(f.A, out DynamicRoute route);
        bool gotCert = w.TryGetCertificate(f.A, out var cert);
        return JsonSerializer.Serialize(new { w.PublishedVersion, w.NowTick, w.ProcessedDueCount, w.ObserverCount,
            w.LayerRouterVersion, w.ProviderId, w.AppointmentFailures, slots = w.Diagnostics.DenseRowCount,
            staticState = StaticState(w), newId = w.TryFindById(999, out _), strayId = w.TryFindById(888, out _),
            gotTicket, ticket, physical = Native(w, f.Ticket), gotRoute, route, gotCert, cert,
            published = entities.Select(h => w.TryGetPublishedEntity(h, out HostEntitySnapshot s) ? s : null).ToArray(),
            r1 = Read(w, f.O1, entities), r2 = Read(w, f.O2, entities), buckets,
            oldNotices = f.Original.Count, newNotices = f.New.Count, anchor = f.Anchor.Count });
    }

    // Baseline real nested Dispose may make all subsequent public reads throw; retain that as an actual negative.
    private static bool SameSnapshot(Fixture f, string expected)
    {
        try
        {
            return Snapshot(f) == expected;
        }
        catch (ObjectDisposedException)
        {
            return false;
        }
    }

    private static object Invoke(Fixture f, string api, Package nested)
    {
        PublicAoiWorld w = f.World;
        BakedCell[] cells = { new(10, 0), new(11, 0) };
        MotionPlan motion = new(new Position(-0.5, 0, 0), 1000, 2, MotionTrust.GuaranteedLinear);
        switch (api)
        {
            case "":
                return null;
            case "Create":
                return w.Create(888, At(7), shape);
            case "RegisterObserver":
                return w.RegisterObserver(View(3));
            case "Remove":
                return w.Remove(f.A);
            case "SetPosition":
                return w.SetPosition(f.A, At(9));
            case "SetMotion":
                return w.SetMotion(f.A, motion);
            case "InvalidateMotion":
                return w.InvalidateMotion(f.A);
            case "SetOrientation":
                return w.SetOrientation(f.A, new Rotation(0, 0.7071067811865476, 0, 0.7071067811865476));
            case "SetShape":
                return w.SetShape(f.A, new ShapeConfig(ShapeKind.Sphere, default, default, 0.8, 0));
            case "UpdateObserver":
                return w.UpdateObserver(f.O1, View(3));
            case "RemoveObserver":
                return w.RemoveObserver(f.O1);
            case "ImportStatic":
                return w.ImportStatic(nested);
            case "UnloadStatic":
                return w.UnloadStatic(820);
            case "StageLayerCoverage":
                return w.StageLayerCoverage(f.A, cells);
            case "StageSetPosition":
                return w.StageSetPosition(f.A, At(9));
            case "StageSetMotion":
                return w.StageSetMotion(f.A, motion);
            case "StageRemove":
                return w.StageRemove(f.A);
            case "StageObserverUpdate":
                return w.StageObserverUpdate(f.O1, View(3));
            case "UpdateLayerCoverage":
                return w.UpdateLayerCoverage(f.A, cells);
            case "Tick":
                return new[] { w.Tick(79), w.Tick(80), w.Tick(f.Ticket.DueTick) };
            case "CommitPending":
                return w.CommitPending();
            case "AbortPending":
                w.AbortPending();
                return null;
            case "Dispose":
                w.Dispose();
                return null;
            case "ChangedAdd":
                w.Changed += f.NewListener;
                return null;
            case "ChangedRemove":
                w.Changed -= f.OriginalListener;
                return null;
            default:
                throw new ArgumentOutOfRangeException(nameof(api));
        }
    }

    private static bool Exact(string api, object value, Exception error, long version, DynamicRoute route, long routeVersion)
    {
        if (special.Skip(2).Contains(api))
        {
            return error?.GetType() == typeof(InvalidOperationException);
        }
        if (error != null)
        {
            return false;
        }
        return api switch
        {
            "" => value == null,
            "Tick" => value is TickStatus[] ticks && ticks.Length == 3 && ticks.All(t => t == TickStatus.Reentrant),
            "CommitPending" => value is HostBatchCommitResult r && r.Status == HostBatchStatus.Unchanged
                && r.MembershipChanges == 0 && r.PublishedVersion == version,
            _ => value switch
            {
                EntityHandle h => h == default,
                ObserverHandle h => h == default,
                WriteStatus status => status == WriteStatus.Conflict,
                LayerDecision d => d.Status == LayerRouteStatus.Conflict && d.Route == route && d.Version == routeVersion
                    && d.FineCellCount == 0 && d.CoarseCellCount == 0 && d.AddedCells == 0 && d.RemovedCells == 0 && !d.RouteChanged,
                _ => false
            }
        };
    }

    private static bool Notices(Fixture f, long version)
    {
        var actual = f.Anchor.Select(x => (x.Observer, x.Version)).ToArray();
        return actual.Length == 2 && actual.All(x => x.Version == version + 1)
            && actual.Select(x => x.Observer).ToHashSet().SetEquals(new[] { f.O1, f.O2 })
            && f.Original.SequenceEqual(actual) && f.New.Count == 0 && f.Anchor.All(x => x.Changes.Length > 0);
    }

    private static bool Finish(Fixture f, long version, long staticVersion, Package p, string native)
    {
        PublicAoiWorld w = f.World;
        return w.Tick(81) == TickStatus.Published && f.Final(version)
            && w.StaticVersion == staticVersion + 1 && w.StaticSceneCount == 3 && w.StaticEntityCount == 3
            && ExactStatic(w, 820, 12) && ExactStatic(w, 821, 14) && ExactStatic(w, 822, 20)
            && !w.TryGetStatic(823, 77, out _) && !w.TryFindById(888, out _)
            && w.ObserverCount == 2 && w.PendingStagedCount == 0 && Native(w, f.Ticket) == native
            && Notices(f, version) && p.Complete && p.Calls == 1;
    }

    private static void Matrix(string getter, string api, string label)
    {
        using Fixture f = new(label);
        PublicAoiWorld w = f.World;
        long version = w.PublishedVersion, staticVersion = w.StaticVersion, routeVersion = w.LayerRouterVersion;
        string native = Native(w, f.Ticket), before = Snapshot(f);
        Need(label + ".old-static-real-key-hole", ExactStatic(w, 820, 12));
        Need(label + ".old-route", w.TryGetDynamicRoute(f.A, out DynamicRoute route));
        f.Stage(label);
        Package nested = new(823, 20), p = new(822, 20);
        bool oldReads = false, untouched = false;
        object result = null;
        Exception error = null;
        p.Chosen = getter;
        p.Action = () =>
        {
            int q = w.PendingStagedCount;
            bool old = SameSnapshot(f, before);
            try
            {
                result = Invoke(f, api, nested);
            }
            catch (Exception ex)
            {
                error = ex;
            }
            oldReads = old && SameSnapshot(f, before);
            untouched = w.PendingStagedCount == q;
        };
        WriteStatus acceptance = WriteStatus.InvalidInput;
        Exception outerError = null;
        try
        {
            acceptance = w.ImportStatic(p);
        }
        catch (Exception ex)
        {
            outerError = ex;
        }
        Check(label + ".getter-actual-one-shot", p.Calls == 1, string.Join(",", p.Log));
        bool exact = Exact(api, result, error, version, route, routeVersion);
        Check(label + ".precise-entry-result", exact, error?.GetType().Name ?? (result == null ? "returned" : JsonSerializer.Serialize(result, result.GetType())));
        Check(label + ".old-public-state-and-pending", oldReads && untouched);
        Check(label + ".nested-source-never-touched", nested.Log.Count == 0);
        Check(label + ".outer-accepted-frozen-only", outerError == null && acceptance == WriteStatus.Queued && p.Complete
            && w.PendingStagedCount == 5 && SameSnapshot(f, before), outerError?.GetType().Name ?? acceptance.ToString());
        if (exact && oldReads && untouched && outerError == null && acceptance == WriteStatus.Queued)
        {
            p.MutateInputs();
            Check(label + ".only-legal-batch-publishes", Finish(f, version, staticVersion, p, native));
            Check(label + ".no-ghost-followup", w.Tick(82) == TickStatus.Unchanged && w.PublishedVersion == version + 1
                && w.PendingStagedCount == 0 && p.Complete && Notices(f, version));
        }
        else
        {
            Check(label + ".only-legal-batch-publishes", false, "guard or old-publication precondition was false");
            Check(label + ".no-ghost-followup", false, "guard or old-publication precondition was false");
        }
    }

    private static void Uncaught(string getter, string api)
    {
        string label = "N-P02." + (api.Length == 0 ? "data-throw." + getter : "uncaught." + getter + "." + api);
        using Fixture f = new(label);
        PublicAoiWorld w = f.World;
        string native = Native(w, f.Ticket), before = Snapshot(f);
        long version = w.PublishedVersion, staticVersion = w.StaticVersion;
        f.Stage(label);
        bool after = false;
        Exception marker = new FormatException("actual-package-" + getter), seen = null, escaped = null;
        Package p = new(822, 20) { Chosen = getter };
        p.Action = () =>
        {
            try
            {
                if (api.Length == 0)
                {
                    throw marker;
                }
                Invoke(f, api, new Package(823, 20));
                after = true;
            }
            catch (Exception ex)
            {
                seen = ex;
                throw;
            }
        };
        try
        {
            w.ImportStatic(p);
        }
        catch (Exception ex)
        {
            escaped = ex;
        }
        bool exact = seen != null && ReferenceEquals(seen, escaped) && !after
            && (api.Length == 0 ? ReferenceEquals(seen, marker) : seen.GetType() == typeof(InvalidOperationException));
        Check(label + ".true-first-throw", p.Calls == 1 && exact, escaped?.GetType().Name ?? "not thrown");
        bool preserved = w.PendingStagedCount == 4 && SameSnapshot(f, before);
        Check(label + ".prior-batch-and-physical-state-kept", preserved);
        int reads = p.Log.Count;
        if (exact && preserved)
        {
            Package retry = new(822, 20)
            {
                Chosen = getter,
                Action = () =>
                {
                }
            };
            Check(label + ".same-scene-fresh-accepted", w.ImportStatic(retry) == WriteStatus.Queued
                && w.PendingStagedCount == 5 && SameSnapshot(f, before));
            Check(label + ".same-time-legal-tick", Finish(f, version, staticVersion, retry, native));
            Check(label + ".failed-source-never-reused", p.Log.Count == reads && w.Tick(82) == TickStatus.Unchanged
                && w.PublishedVersion == version + 1 && Notices(f, version));
        }
        else
        {
            Check(label + ".same-scene-fresh-accepted", false, "failed prior-state precondition");
            Check(label + ".same-time-legal-tick", false, "failed prior-state precondition");
            Check(label + ".failed-source-never-reused", false, "failed prior-state precondition");
        }
    }

    private static string DirectState(StaticSpatialIndex index)
    {
        HashSet<StaticKey> keys = new();
        index.Query(Enumerable.Range(12, 11).Select(x => new BakedCell(x, 0)).ToArray(), keys);
        return JsonSerializer.Serialize(new { index.Version, index.SceneCount, index.EntityCount,
            index.BucketCount, index.BucketReferenceCount, index.BucketAdds, index.BucketRemoves,
            index.LargeCount, index.LargeAdds, index.LargeRemoves,
            keys = keys.OrderBy(k => k.SceneId).ToArray() });
    }

    private static void DirectCase(string getter, string api)
    {
        string label = "N-P02.direct." + getter + "." + api;
        StaticSpatialIndex index = new(new WorldSession(++identity, 2), 10);
        Need(label + ".base", index.Import(new Package(820, 12)) == WriteStatus.Queued
            && index.StageImport(new Package(821, 14)) == WriteStatus.Queued
            && index.TryResolve(820, 77, out _));
        index.TryResolve(820, 77, out StaticKey old);
        string before = DirectState(index);
        Package nested = new(823, 20), p = new(822, 20);
        bool unchanged = false;
        WriteStatus status = WriteStatus.InvalidInput;
        p.Chosen = getter;
        p.Action = () =>
        {
            bool seen = DirectState(index) == before && index.TryGet(old, out _) && !index.TryResolve(821, 77, out _);
            status = api switch
            {
                "Import" => index.Import(nested),
                "StageImport" => index.StageImport(nested),
                "StageUnload" => index.StageUnload(820),
                "Remove" => index.Remove(old),
                "Unload" => index.Unload(820),
                _ => throw new ArgumentOutOfRangeException(nameof(api))
            };
            unchanged = seen && DirectState(index) == before;
        };
        WriteStatus outer = index.StageImport(p);
        Check(label + ".actual-getter", p.Calls == 1 && p.Complete);
        Check(label + ".precise-conflict", status == WriteStatus.Conflict, status.ToString());
        Check(label + ".unchanged-and-no-nested-source", unchanged && nested.Log.Count == 0);
        Check(label + ".stage-unpublished", outer == WriteStatus.Queued && DirectState(index) == before);
        Check(label + ".previous-and-new-stage-commit", index.CommitStaged()
            && index.TryGet(old, out _) && index.TryResolve(821, 77, out _) && index.TryResolve(822, 77, out _)
            && !index.TryResolve(823, 77, out _) && index.SceneCount == 3 && index.EntityCount == 3 && index.Version == 2);
    }

    private static bool Member(PublicAoiWorld w, EntityHandle handle, int x)
    {
        EntityHandle[] buffer = new EntityHandle[16];
        ReadCount result = w.ReadPublishedCell(new CellKey(IndexLayer.Coarse, x, 0), buffer);
        return result.Status == ReadStatus.Complete && buffer.Take(result.Written).Contains(handle);
    }

    private static void IdleControl(string api)
    {
        string label = "P-P02.idle-control." + api;
        using Fixture f = new(label);
        PublicAoiWorld w = f.World;
        string before = Snapshot(f);
        long version = w.PublishedVersion;
        Package nested = new(823, 20);
        object result = Invoke(f, api, nested);
        bool accepted = result switch
        {
            EntityHandle h => h != default,
            ObserverHandle h => h != default,
            WriteStatus status => status == WriteStatus.Queued,
            LayerDecision d => d.Status == LayerRouteStatus.Unchanged,
            _ => false
        };
        Check(label + ".same-valid-argument-queued", accepted && w.PendingStagedCount == 1 && SameSnapshot(f, before));
        Check(label + ".actual-commit", w.Tick(81) == TickStatus.Published && w.PublishedVersion == version + 1);
        bool found = w.TryGetPublishedEntity(f.A, out HostEntitySnapshot a);
        bool effect = api switch
        {
            "Create" => w.TryFindById(888, out EntityHandle h) && h == (EntityHandle)result && w.TryGetPublishedEntity(h, out _),
            "RegisterObserver" => w.ObserverCount == 3 && w.GetState((ObserverHandle)result, f.A) == Zone.Hidden,
            "Remove" or "StageRemove" => !found && !w.TryFindById(101, out _) && !w.TryGetAppointment(f.A, out _),
            "SetPosition" or "StageSetPosition" => found && a.X == At(9).X && Member(w, f.A, 9),
            "SetMotion" or "StageSetMotion" => found && a.HasPlan && a.Plan.Revision == 2 && a.Plan.VelocityPerSecond.X == -0.5,
            "InvalidateMotion" => found && !a.HasPlan && !w.TryGetAppointment(f.A, out _),
            "SetOrientation" => found && a.Orientation == new Rotation(0, 0.7071067811865476, 0, 0.7071067811865476),
            "SetShape" => found && a.Shape == new ShapeConfig(ShapeKind.Sphere, default, default, 0.8, 0),
            "UpdateObserver" or "StageObserverUpdate" => w.GetState(f.O1, f.A) == Zone.Hidden && w.GetState(f.O1, f.B) == Zone.Hidden,
            "RemoveObserver" => w.ObserverCount == 1 && w.GetState(f.O1, f.A) == Zone.NotFound,
            "ImportStatic" => ExactStatic(w, 823, 20) && nested.Complete,
            "UnloadStatic" => !w.TryGetStatic(820, 77, out _),
            "StageLayerCoverage" or "UpdateLayerCoverage" => Member(w, f.A, 10) && Member(w, f.A, 11)
                && !Member(w, f.A, 0) && w.GetState(f.O1, f.A) == Zone.Hidden,
            _ => false
        };
        Check(label + ".actual-specific-effect", effect);
    }

    private static void Normal()
    {
        const string Label = "P-P02.idle";
        using Fixture f = new(Label);
        PublicAoiWorld w = f.World;
        string before = Snapshot(f);
        f.Stage(Label);
        foreach (string invalid in new[] { "count", "cells", "duplicate", "mesh" })
        {
            Package source = new(822, 20) { Invalid = invalid };
            Check(Label + ".invalid-" + invalid, w.ImportStatic(source) == WriteStatus.InvalidInput
                && source.Log.Count >= 2 && w.PendingStagedCount == 4 && SameSnapshot(f, before), string.Join(",", source.Log));
        }
        Check(Label + ".duplicate-existing", w.ImportStatic(new Package(820, 12)) == WriteStatus.Conflict
            && w.PendingStagedCount == 4 && SameSnapshot(f, before));
        Check(Label + ".duplicate-staged", w.ImportStatic(new Package(821, 14)) == WriteStatus.Conflict
            && w.PendingStagedCount == 4 && SameSnapshot(f, before));
        Check(Label + ".legal-unload", w.UnloadStatic(820) == WriteStatus.Queued && ExactStatic(w, 820, 12));
        Check(Label + ".legal-import", w.ImportStatic(new Package(822, 20)) == WriteStatus.Queued && SameSnapshot(f, before));
        Check(Label + ".actual-diff-committed", w.Tick(81) == TickStatus.Published && !w.TryGetStatic(820, 77, out _)
            && ExactStatic(w, 821, 14) && ExactStatic(w, 822, 20) && w.StaticSceneCount == 2);
    }

    private static void Changed()
    {
        const string Label = "P-P02.changed";
        using Fixture f = new(Label);
        PublicAoiWorld w = f.World;
        long version = w.PublishedVersion;
        int callbacks = 0;
        Package p = new(822, 20) { Chosen = "OriginalTriangles" };
        bool getterOld = false, exact = false, nextOrdinary = false;
        WriteStatus accepted = WriteStatus.InvalidInput;
        w.Changed += (o, v, changes) =>
        {
            if (callbacks++ != 0)
            {
                return;
            }
            string old = Snapshot(f);
            int pending = w.PendingStagedCount;
            p.Action = () =>
            {
                exact = w.SetPosition(f.A, At(9)) == WriteStatus.Conflict;
                getterOld = SameSnapshot(f, old) && w.PendingStagedCount == pending;
            };
            accepted = w.ImportStatic(p);
            nextOrdinary = accepted == WriteStatus.Queued && w.SetPosition(f.B, At(9)) == WriteStatus.Queued
                && !w.TryGetStatic(822, 77, out _);
        };
        Need(Label + ".initial-write", w.SetPosition(f.Mover, At(0)) == WriteStatus.Queued);
        Check(Label + ".changed-can-stage-not-getter", w.Tick(81) == TickStatus.Published && callbacks > 0
            && exact && getterOld && nextOrdinary && p.Calls == 1 && p.Complete && w.PublishedVersion == version + 1
            && !w.TryGetStatic(822, 77, out _) && w.PendingStagedCount == 2);
        Check(Label + ".following-tick-only", w.Tick(82) == TickStatus.Published && w.PublishedVersion == version + 2
            && ExactStatic(w, 822, 20) && w.TryGetPublishedEntity(f.B, out HostEntitySnapshot b) && b.X == At(9).X
            && w.TryGetPublishedEntity(f.A, out HostEntitySnapshot a) && a.X == At(0).X
            && p.Complete && w.PendingStagedCount == 0);
    }
}
