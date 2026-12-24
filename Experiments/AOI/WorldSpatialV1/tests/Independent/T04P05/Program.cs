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
using WorldSpatial.V1.StaticIndex;

namespace WorldSpatial.T04.P05.Independent;

/// <summary>非作者验真实公共宿主特殊控制在不同相位的拒绝及原语义。</summary>
internal static class Program
{
    private static readonly string[] controls = { "Tick", "CommitPending", "AbortPending", "Dispose", "ChangedAdd", "ChangedRemove" };
    private static readonly ShapeConfig shape = new(ShapeKind.Sphere, default, default, 0.3, 0);
    private static int assertions;
    private static int failures;
    private static long identity = 8500;

    private static int Main(string[] args)
    {
        if (args.Length != 1)
        {
            return 2;
        }
        string selection = args[0];
        bool any = false;
        for (int i = 0; i < controls.Length; i++)
        {
            foreach (bool prepare in new[] { false, true })
            {
                string id = controls[i] + "." + (prepare ? "prepare" : "accept");
                if (selection == "all" || selection == "matrix" || selection == id)
                {
                    any = true;
                    int entry = i;
                    Run(id, () => Matrix(entry, prepare));
                }
                if (i >= 2 && (selection == "all" || selection == "uncaught" || selection == "uncaught." + id))
                {
                    any = true;
                    int entry = i;
                    Run("uncaught." + id, () => Uncaught(entry, prepare));
                }
            }
            if (i >= 2 && (selection == "all" || selection == "overlap" || selection == "overlap." + controls[i]))
            {
                any = true;
                int entry = i;
                Run("overlap." + controls[i], () => Overlap(entry));
            }
        }
        if (selection == "all" || selection == "normal")
        {
            any = true;
            Run("idle", Idle);
            Run("changed-control", ChangedControl);
            Run("changed-listeners", ChangedListeners);
            Run("changed-dispose", ChangedDispose);
        }
        Console.WriteLine(JsonSerializer.Serialize(new { summary = true, assertions, failures, any }));
        return !any ? 2 : failures == 0 ? 0 : 1;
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

    /// <summary>不可变静态真实包，给受理批提供可检查的静态键。</summary>
    private sealed class Package : IStaticSceneData
    {
        public Package(long id) => SceneId = id;
        public long SceneId { get; }
        public int Count => 1;
        public StaticEntity At(int index) => new(77, Program.At(12), new ShapeConfig(ShapeKind.Box, default, new Position(2, 2, 2), 0, 0));
        public ReadOnlySpan<BakedCell> OccupiedCells(int index) => new BakedCell[] { new(12, 0) };
        public ReadOnlySpan<Position> OriginalVertices(int index) => Array.Empty<Position>();
        public ReadOnlySpan<int> OriginalTriangles(int index) => Array.Empty<int>();
    }

    /// <summary>真正外部分类器，one-shot确保旧源真嵌套Tick不会再次递归。</summary>
    private sealed class Classifier : IViewFootprint
    {
        public bool Armed { get; set; }
        public Action Action { get; set; }
        public int Calls { get; private set; }
        public int Attempts { get; private set; }
        public long Version => 1;
        public RegionCellRelation ClassifyCell(ViewRect cell)
        {
            Calls++;
            if (Armed)
            {
                Armed = false;
                Attempts++;
                Action();
            }
            return RegionCellRelation.Inside;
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
                && World.ImportStatic(new Package(820)) == WriteStatus.Queued);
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
                && World.ImportStatic(new Package(821)) == WriteStatus.Queued && World.PendingStagedCount == 3
                && !World.TryFindById(999, out _) && !World.TryGetStatic(821, 77, out _));
        }

        public bool Final(long version)
        {
            return World.PublishedVersion == version + 1 && World.NowTick == 81
                && World.TryFindById(999, out EntityHandle h) && h == Reserved && World.TryGetPublishedEntity(h, out _)
                && World.TryGetStatic(821, 77, out _) && World.GetState(O1, Mover) == Zone.Visible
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

    private static string Snapshot(Fixture f)
    {
        PublicAoiWorld w = f.World;
        EntityHandle[] buffer = new EntityHandle[16];
        EntityHandle[] entities = { f.A, f.B, f.Mover };
        var buckets = Enumerable.Range(0, 7).Select(x =>
        {
            ReadCount read = w.ReadPublishedCell(new CellKey(IndexLayer.Coarse, x, 0), buffer);
            return new { x, read, members = buffer.Take(read.Written).OrderBy(h => h.Slot).ToArray() };
        }).ToArray();
        bool gotTicket = w.TryGetAppointment(f.A, out EntityAppointment ticket);
        HashSet<StaticKey> statics = new();
        w.QueryStaticCells(new BakedCell[] { new(12, 0) }, statics);
        return JsonSerializer.Serialize(new { w.PublishedVersion, w.NowTick, w.ProcessedDueCount, w.ObserverCount,
            w.StaticVersion, w.StaticEntityCount, w.StaticSceneCount, slots = w.Diagnostics.DenseRowCount,
            staticKeys = statics.OrderBy(k => k.SceneId).ToArray(), newStatic = w.TryGetStatic(821, 77, out _),
            newId = w.TryFindById(999, out _), gotTicket, ticket, physical = Native(w, f.Ticket),
            published = entities.Select(h => w.TryGetPublishedEntity(h, out HostEntitySnapshot s) ? s : null).ToArray(),
            r1 = Read(w, f.O1, entities), r2 = Read(w, f.O2, entities), buckets,
            oldNotices = f.Original.Count, newNotices = f.New.Count, anchor = f.Anchor.Count });
    }

    private static bool SameSnapshot(Fixture f, string expected)
    {
        try
        {
            return Snapshot(f) == expected;
        }
        catch (Exception)
        {
            return false;
        }
    }

    private static bool IsExact(Exception ex) => ex?.GetType() == typeof(InvalidOperationException);

    private static object Call(Fixture f, int entry)
    {
        PublicAoiWorld w = f.World;
        switch (entry)
        {
            case 0:
                return new[] { w.Tick(79), w.Tick(80), w.Tick(f.Ticket.DueTick) };
            case 1:
                return w.CommitPending();
            case 2:
                w.AbortPending();
                return null;
            case 3:
                w.Dispose();
                return null;
            case 4:
                w.Changed += f.NewListener;
                return null;
            case 5:
                w.Changed -= f.OriginalListener;
                return null;
            default:
                throw new ArgumentOutOfRangeException(nameof(entry));
        }
    }

    private static bool ExactResult(int entry, object result, Exception error, long version)
    {
        return entry switch
        {
            0 => error == null && result is TickStatus[] statuses && statuses.Length == 3 && statuses.All(s => s == TickStatus.Reentrant),
            1 => error == null && result is HostBatchCommitResult commit && commit.Status == HostBatchStatus.Unchanged
                && commit.MembershipChanges == 0 && commit.PublishedVersion == version,
            _ => IsExact(error)
        };
    }

    private static bool RealNotices(Fixture f, long version)
    {
        var expected = f.Anchor.Where(x => x.Version == version + 1).Select(x => (x.Observer, x.Version)).ToArray();
        return expected.Length >= 1 && expected.Any(x => x.Observer == f.O1) && f.New.Count == 0
            && f.Original.SequenceEqual(expected) && f.Anchor.All(x => x.Changes.Length > 0);
    }

    private static void Matrix(int entry, bool prepare)
    {
        string label = "N-P05." + controls[entry] + "." + (prepare ? "prepare" : "accept");
        using Fixture f = new(label);
        PublicAoiWorld w = f.World;
        long version = w.PublishedVersion;
        string before = Snapshot(f);
        f.Stage(label);
        Classifier classifier = new() { Armed = !prepare };
        bool untouched = false, oldReads = false;
        object result = null;
        Exception nested = null;
        classifier.Action = () =>
        {
            int pending = w.PendingStagedCount;
            bool old = SameSnapshot(f, before);
            try
            {
                result = Call(f, entry);
            }
            catch (Exception ex)
            {
                nested = ex;
            }
            untouched = w.PendingStagedCount == pending;
            oldReads = old && SameSnapshot(f, before);
        };
        bool register = (entry % 2 == 0) != prepare;
        ObserverHandle outer = f.O2;
        WriteStatus accepted = WriteStatus.InvalidInput;
        Exception outerEx = null;
        TickStatus tick = TickStatus.Unchanged;
        try
        {
            if (register)
            {
                outer = w.RegisterObserver(View(3, classifier));
                accepted = outer != default ? WriteStatus.Queued : WriteStatus.InvalidInput;
            }
            else
            {
                accepted = w.UpdateObserver(outer, View(3, classifier));
            }
            if (prepare)
            {
                classifier.Armed = true;
            }
            tick = w.Tick(81);
        }
        catch (Exception ex)
        {
            outerEx = ex;
        }
        Check(label + ".actual-classifier-once", classifier.Attempts == 1);
        Check(label + ".exact-control-result", ExactResult(entry, result, nested, version),
            nested?.GetType().Name ?? (result == null ? "returned" : JsonSerializer.Serialize(result, result.GetType())));
        Check(label + ".old-read-and-pending", untouched && oldReads);
        bool final = false;
        bool notices = false;
        try
        {
            final = outerEx == null && accepted == WriteStatus.Queued && tick == TickStatus.Published
                && f.Final(version) && classifier.Calls == 2 && w.PendingStagedCount == 0;
            notices = RealNotices(f, version);
            Check(label + ".no-late-batch", w.Tick(82) == TickStatus.Unchanged && w.PublishedVersion == version + 1);
        }
        catch (Exception)
        {
            Check(label + ".no-late-batch", false);
        }
        Check(label + ".legitimate-one-publish", final, outerEx?.GetType().Name ?? tick.ToString());
        Check(label + ".listener-set-and-real-notices", notices);
    }

    private static void Uncaught(int entry, bool prepare)
    {
        string label = "N-P05.uncaught." + controls[entry] + "." + (prepare ? "prepare" : "accept");
        using Fixture f = new(label);
        PublicAoiWorld w = f.World;
        long version = w.PublishedVersion;
        string before = Snapshot(f);
        f.Stage(label);
        EntityHandle originalReserved = f.Reserved;
        Exception exact = null;
        bool codeAfter = false;
        Classifier classifier = new() { Armed = !prepare, Action = () =>
        {
            try
            {
                Call(f, entry);
                codeAfter = true;
            }
            catch (Exception ex)
            {
                exact = ex;
                throw;
            }
        }};
        bool register = (entry % 2 == 0) != prepare;
        ObserverHandle outer = f.O2;
        WriteStatus accepted = WriteStatus.InvalidInput;
        if (register)
        {
            outer = w.RegisterObserver(View(3, classifier));
            accepted = outer == default ? WriteStatus.InvalidInput : WriteStatus.Queued;
        }
        else
        {
            accepted = w.UpdateObserver(outer, View(3, classifier));
        }
        if (prepare)
        {
            Need(label + ".pre-fault-accepted", accepted == WriteStatus.Queued);
            classifier.Armed = true;
            Check(label + ".reject-entire-batch", w.Tick(81) == TickStatus.Unchanged && w.PendingStagedCount == 0);
        }
        else
        {
            Check(label + ".reject-only-outer", accepted == WriteStatus.InvalidInput && w.PendingStagedCount == 3);
        }
        Check(label + ".actual-uncaught-guard", classifier.Attempts == 1 && IsExact(exact) && !codeAfter);
        Check(label + ".old-published-intact", SameSnapshot(f, before));
        if (prepare)
        {
            f.Stage(label + ".retry");
            Check(label + ".reserved-handle-never-revived", f.Reserved != originalReserved && !w.TryGetPublishedEntity(originalReserved, out _));
        }
        Check(label + ".legal-reaccepted", w.UpdateObserver(f.O2, View(3)) == WriteStatus.Queued);
        Check(label + ".same-target-tick-retry", w.Tick(81) == TickStatus.Published && f.Final(version)
            && RealNotices(f, version));
    }

    private static void Idle()
    {
        const string Label = "P-P05.idle";
        using Fixture f = new(Label);
        PublicAoiWorld w = f.World;
        long version = w.PublishedVersion;
        string before = Snapshot(f);
        f.Stage(Label);
        EntityHandle old = f.Reserved;
        HostBatchCommitResult commit = w.CommitPending();
        ProbeCommit(Label + ".commit", commit, version);
        Check(Label + ".time-guards", w.Tick(79) == TickStatus.Backwards && w.Tick(80) == TickStatus.Unchanged && w.PendingStagedCount == 3);
        w.AbortPending();
        Check(Label + ".aborts-only-unpublished", w.PendingStagedCount == 0 && SameSnapshot(f, before));
        w.Changed -= f.OriginalListener;
        w.Changed += f.NewListener;
        f.Stage(Label + ".retry");
        Check(Label + ".old-reservation-dead", old != f.Reserved && !w.TryGetPublishedEntity(old, out _));
        Check(Label + ".idle-real-publish", w.Tick(81) == TickStatus.Published && f.Final(version)
            && f.Anchor.Any(x => x.Observer == f.O1) && f.Original.Count == 0 && f.New.Count == f.Anchor.Count);
        Check(Label + ".fallback-not-public", typeof(PublicAoiWorld).GetMethod("FallbackToReference", BindingFlags.Instance | BindingFlags.Public) == null);
        w.Dispose();
        Check(Label + ".idle-disposed", Throws<ObjectDisposedException>(() => w.GetState(f.O1, f.A)));
        w.Dispose();
    }

    private static void ProbeCommit(string label, HostBatchCommitResult c, long version)
    {
        Check(label, c.Status == HostBatchStatus.Unchanged && c.MembershipChanges == 0 && c.PublishedVersion == version);
    }

    private static bool Throws<T>(Action action) where T : Exception
    {
        try
        {
            action();
        }
        catch (T)
        {
            return true;
        }
        return false;
    }

    private static void ChangedControl()
    {
        const string Label = "P-P05.changed-control";
        using Fixture f = new(Label);
        PublicAoiWorld w = f.World;
        long version = w.PublishedVersion;
        bool armed = true;
        int hit = 0;
        w.Changed += (o, v, changes) =>
        {
            if (o != f.O1 || !armed)
            {
                return;
            }
            armed = false;
            hit++;
            Check(Label + ".completed-version", v == version + 1 && w.GetState(f.O1, f.Mover) == Zone.Visible);
            Check(Label + ".nested-tick-guard", w.Tick(79) == TickStatus.Reentrant && w.Tick(81) == TickStatus.Reentrant
                && w.Tick(f.Ticket.DueTick) == TickStatus.Reentrant && w.NowTick == 81);
            ProbeCommit(Label + ".commit", w.CommitPending(), v);
            Check(Label + ".normal-next-write", w.SetPosition(f.Mover, At(3)) == WriteStatus.Queued);
            w.AbortPending();
            Check(Label + ".abort-next-only", w.PendingStagedCount == 0 && w.GetState(f.O1, f.Mover) == Zone.Visible
                && w.PublishedVersion == v);
            Check(Label + ".normal-next-write-after-abort", w.SetPosition(f.Mover, At(5)) == WriteStatus.Queued);
        };
        Need(Label + ".ordinary-move", w.SetPosition(f.Mover, At(0)) == WriteStatus.Queued);
        Check(Label + ".first-commit", w.Tick(81) == TickStatus.Published && hit == 1 && w.PendingStagedCount == 1);
        Check(Label + ".next-tick", w.Tick(82) == TickStatus.Published && w.GetState(f.O2, f.Mover) == Zone.Visible
            && w.PendingStagedCount == 0 && w.Diagnostics.ActiveCallbackLeaseCount == 0);
    }

    private static void ChangedListeners()
    {
        const string Label = "P-P05.changed-listeners";
        using Fixture f = new(Label);
        PublicAoiWorld w = f.World;
        int removeHit = 0, addHit = 0, first = 0;
        NetZoneBatch removed = (o, v, c) =>
        {
            if (o == f.O1)
            {
                removeHit++;
            }
        };
        NetZoneBatch added = (o, v, c) =>
        {
            if (o == f.O1)
            {
                addHit++;
            }
        };
        w.Changed += (o, v, c) =>
        {
            if (o == f.O1 && first++ == 0)
            {
                w.Changed -= removed;
                w.Changed += added;
            }
        };
        w.Changed += removed;
        Need(Label + ".first-move", w.SetPosition(f.Mover, At(0)) == WriteStatus.Queued);
        Check(Label + ".current-invocation-list-unchanged", w.Tick(81) == TickStatus.Published && removeHit == 1 && addHit == 0);
        Need(Label + ".second-move", w.SetPosition(f.Mover, At(5)) == WriteStatus.Queued);
        Check(Label + ".next-list", w.Tick(82) == TickStatus.Published && removeHit == 1 && addHit == 1);
    }

    private static void ChangedDispose()
    {
        const string Label = "P-P05.changed-dispose";
        using Fixture f = new(Label);
        PublicAoiWorld w = f.World;
        int requests = 0, reads = 0;
        w.Changed += (o, v, c) =>
        {
            requests++;
            w.Dispose();
        };
        w.Changed += (o, v, c) =>
        {
            EntityHandle[] buffer = new EntityHandle[16];
            if (c.Length > 0 && w.GetVisible(o, buffer).Version == v && w.TryGetPublishedEntity(f.Mover, out _))
            {
                reads++;
            }
        };
        Need(Label + ".move", w.SetPosition(f.Mover, At(0)) == WriteStatus.Queued);
        Check(Label + ".both-observers-and-subscribers-complete", w.Tick(81) == TickStatus.Published
            && requests == 2 && reads == 2 && w.Diagnostics.ActiveCallbackLeaseCount == 0);
        Check(Label + ".next-noncallback-read-disposes", Throws<ObjectDisposedException>(() => w.GetState(f.O1, f.A)));
        w.Dispose();
    }

    private static void Overlap(int entry)
    {
        string label = "N-P05.overlap." + controls[entry];
        using Fixture f = new(label);
        PublicAoiWorld w = f.World;
        bool armed = true, guarded = false, next = false, oldRead = false;
        int hits = 0;
        w.Changed += (o, v, c) =>
        {
            if (o != f.O1 || !armed)
            {
                return;
            }
            armed = false;
            Classifier classifier = new() { Armed = true, Action = () =>
            {
                hits++;
                try
                {
                    Call(f, entry);
                }
                catch (Exception ex)
                {
                    guarded = IsExact(ex);
                }
                oldRead = w.PublishedVersion == v && w.GetState(f.O1, f.Mover) == Zone.Visible;
            }};
            ObserverHandle extra = w.RegisterObserver(View(3, classifier));
            if (extra != default && classifier.Attempts == 1)
            {
                w.AbortPending();
                next = w.SetPosition(f.Mover, At(5)) == WriteStatus.Queued;
            }
        };
        Need(label + ".ordinary-move", w.SetPosition(f.Mover, At(0)) == WriteStatus.Queued);
        Check(label + ".actual-overlap-guard", w.Tick(81) == TickStatus.Published && hits == 1 && guarded && oldRead && next
            && w.PendingStagedCount == 1 && w.CallbackFailures.Count == 0);
        Check(label + ".normal-changed-after-release", w.Tick(82) == TickStatus.Published
            && w.GetState(f.O2, f.Mover) == Zone.Visible && w.ObserverCount == 2 && w.Diagnostics.ActiveCallbackLeaseCount == 0);
    }
}
