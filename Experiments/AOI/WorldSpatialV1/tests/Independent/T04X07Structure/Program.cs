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
using WorldSpatial.V1.MovementInput;
using WorldSpatial.V1.Ports;

namespace WorldSpatial.T04.X07.Structure;

internal static class Program
{
    private static int worldId = 9700;
    private static readonly HashSet<string> labels = new();
    private static int failed;
    private static readonly ShapeConfig box = new(ShapeKind.Box, default, new Position(1, 1, 1), 0, 0);
    private static readonly MotionPlan plan = new(new Position(1, 0, 0), 10000, 1, MotionTrust.GuaranteedLinear);

    private const BindingFlags Flags = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;

    private sealed record Row(int N, int O, string Kind, long BeforeVersion, long Version, long Tick, int Writes,
        long PoseOnly, Dictionary<string, long> Counts)
    {
        public long Total(string key) => Counts.Where(pair => pair.Key.StartsWith(key, StringComparison.Ordinal)).Sum(pair => pair.Value);
    }

    private static void Check(string label, bool ok, string? detail = null)
    {
        bool unique = labels.Add(label);
        if (!ok || !unique)
        {
            failed++;
        }
        Console.WriteLine($"{(ok && unique ? "PASS" : "FAIL")} {label}{(detail is null ? "" : " " + detail)}");
    }

    private static void Need(string label, bool ok)
    {
        Check(label, ok);
        if (!ok)
        {
            throw new InvalidOperationException(label);
        }
    }

    private static ViewSpec View(double x)
    {
        var rect = new ViewRect(x, 0, x + 7.99, 7.99);
        return new ViewSpec(rect, rect);
    }

    private static T Field<T>(object obj, string name) => (T)(obj.GetType().GetField(name, Flags)?.GetValue(obj)
        ?? throw new MissingFieldException(name));

    private sealed class Fixture : IDisposable
    {
        public Fixture(int n, int o, string prefix = "X07")
        {
            N = n;
            O = o;
            World = new PublicAoiWorld(new WorldSession(++worldId, 1), DeadlineProviderKind.FishMMO,
                new DeadlineHostOptions { Capacity = 1024, CellWidth = 8, SafetyMargin = 0.25,
                    Layer = IndexLayer.Coarse, TicksPerSecond = 1000, PredictionLimitTicks = 200, FishSpokes = 1024 });
            Entities = new EntityHandle[n];
            Positions = new Position[n];
            for (int i = 0; i < n; i++)
            {
                Positions[i] = new Position(4 + i * 64, 0, 4);
                Entities[i] = World.Create(i + 1, Positions[i], box);
                if (Entities[i] == default || World.SetMotion(Entities[i], plan) != WriteStatus.Queued)
                {
                    throw new InvalidOperationException("seed entity");
                }
            }
            Observers = new ObserverHandle[o];
            for (int i = 0; i < o; i++)
            {
                Observers[i] = World.RegisterObserver(View(i == 0 ? 0 : 100000 + i * 16));
                if (Observers[i] == default)
                {
                    throw new InvalidOperationException("seed observer");
                }
            }
            Need($"{prefix}.{n}.{o}.seed", World.ProviderId == DeadlineProviders.FishMMOProviderId &&
                World.Tick(0) == TickStatus.Published && World.ObserverCount == o &&
                World.Diagnostics.DenseRowCount == n && World.GetState(Observers[0], Entities[0]) == Zone.Visible);
            bool allFar = true;
            foreach (EntityHandle e in Entities)
            {
                allFar &= World.TryGetAppointment(e, out EntityAppointment a) && a.DueTick > 6;
            }
            Need($"{prefix}.{n}.{o}.all-real-distant-appointments", allFar);
        }

        public readonly int N;
        public readonly int O;
        public readonly PublicAoiWorld World;
        public readonly EntityHandle[] Entities;
        public readonly ObserverHandle[] Observers;
        public readonly Position[] Positions;
        public void Dispose() => World.Dispose();
    }

    private static void Queue(Fixture f, int index, Position position)
    {
        if (f.World.SetPosition(f.Entities[index], position) != WriteStatus.Queued)
        {
            throw new InvalidOperationException("fixture write rejected");
        }
        f.Positions[index] = position;
    }

    private static Row Measure(Fixture f, string kind, int writes, long target)
    {
        long before = f.World.PublishedVersion;
        long oldPose = f.World.PoseOnlySampleCount;
        X07StructureDiagnostics.Begin();
        TickStatus status = f.World.Tick(target);
        Dictionary<string, long> counts = X07StructureDiagnostics.End();
        long version = f.World.PublishedVersion;
        long poses = f.World.PoseOnlySampleCount - oldPose;
        var row = new Row(f.N, f.O, kind, before, version, f.World.NowTick, writes, poses, counts);
        Console.WriteLine(JsonSerializer.Serialize(row));
        string id = $"X07.{f.N}.{f.O}.{kind}";
        Need(id + ".truth", f.World.NowTick == target
            && (writes == 0 ? status == TickStatus.Unchanged && version == before : status == TickStatus.Published && version == before + 1)
            && f.Entities.Select((e, i) => f.World.TryGetPublishedEntity(e, out HostEntitySnapshot value) &&
                value.X == f.Positions[i].X && value.Y == f.Positions[i].Y && value.Z == f.Positions[i].Z).All(x => x));
        if (kind == "pose")
        {
            Need(id + ".pose-only", poses == 1 && f.World.GetState(f.Observers[0], f.Entities[0]) == Zone.Visible);
        }
        if (kind == "cross")
        {
            Need(id + ".actual-cross", f.World.GetState(f.Observers[0], f.Entities[0]) == Zone.Hidden);
        }
        return row;
    }

    private static List<Row> Matrix()
    {
        var rows = new List<Row>();
        foreach (int n in new[] { 32, 320 })
        {
            foreach (int o in new[] { 1, 10 })
            {
                using var f = new Fixture(n, o);
                rows.Add(Measure(f, "empty", 0, 1));
                Queue(f, 0, new Position(4.002, 0, 4));
                rows.Add(Measure(f, "pose", 1, 2));
                Queue(f, 0, new Position(20, 0, 4));
                rows.Add(Measure(f, "cross", 1, 3));
                for (int i = 0; i < 8; i++)
                {
                    Queue(f, i, new Position(f.Positions[i].X + 16, 0, 4));
                }
                rows.Add(Measure(f, "fixed8", 8, 4));
                for (int i = 0; i < n; i++)
                {
                    Queue(f, i, new Position(f.Positions[i].X + 16, 0, 4));
                }
                rows.Add(Measure(f, "dense", n, 5));
            }
        }
        return rows;
    }

    private static bool Guard(Row row)
    {
        string id = $"X07.{row.N}.{row.O}.{row.Kind}";
        bool scan = row.Total("New.GlobalScan.") == 0;
        bool copy = row.Total("New.GlobalCopy.") == 0;
        Check(scan ? "P-" + id + ".scan" : "N-X07-scan", scan, row.Total("New.GlobalScan.").ToString());
        Check(copy ? "P-" + id + ".copy" : "N-X07-copy", copy, row.Total("New.GlobalCopy.").ToString());
        if (row.Kind == "pose")
        {
            Check(id + ".no-spatial-write-log", row.Total("Spatial.Journal.") == 0 && row.Total("Bucket.Write.") == 0,
                $"journal={row.Total("Spatial.Journal.")};writes={row.Total("Bucket.Write.")}");
        }
        return scan && copy;
    }

    private static bool StructuralKey(string key) =>
        key.StartsWith("New.Visit.", StringComparison.Ordinal) ||
        key.StartsWith("New.Copy.", StringComparison.Ordinal) ||
        key.StartsWith("New.Journal.", StringComparison.Ordinal) ||
        key.StartsWith("Spatial.Journal.", StringComparison.Ordinal) ||
        key.StartsWith("Legacy.Journal.PoseBackup", StringComparison.Ordinal);

    private static void SameActualWriteSet(Row a, Row b, bool allowOldObserverVersionWrites, string label)
    {
        var changed = new List<object>();
        var mismatches = new List<object>();
        foreach (string key in a.Counts.Keys.Union(b.Counts.Keys).Where(StructuralKey).OrderBy(x => x, StringComparer.Ordinal))
        {
            a.Counts.TryGetValue(key, out long old);
            b.Counts.TryGetValue(key, out long current);
            // The pre-existing A14 ApplyVersion advances actual metadata for every live observer even with no member changes.
            // Its new first-write ledger is not free: report it separately and require exact actual-write correspondence.
            if (allowOldObserverVersionWrites && key == "New.Journal.ObserverMetadata.A14")
            {
                changed.Add(new { key, old, current, excluded = "real metadata write-set differs, separately asserted" });
                continue;
            }
            if (old != current)
            {
                var mismatch = new { key, old, current };
                changed.Add(mismatch);
                mismatches.Add(mismatch);
            }
        }
        Check(label, mismatches.Count == 0, JsonSerializer.Serialize(changed));
        if (allowOldObserverVersionWrites)
        {
            Check(label + ".actual-observer-version-firstwrite", a.Total("New.Journal.ObserverMetadata.A14") == a.Total("Affected.ObserverMetadata.A14")
                && b.Total("New.Journal.ObserverMetadata.A14") == b.Total("Affected.ObserverMetadata.A14"),
                $"{a.Total("New.Journal.ObserverMetadata.A14")}/{a.Total("Affected.ObserverMetadata.A14")} -> {b.Total("New.Journal.ObserverMetadata.A14")}/{b.Total("Affected.ObserverMetadata.A14")}");
        }
    }

    private static void Failure(int n)
    {
        using var f = new Fixture(n, 1, "X07.failure.seed");
        long clock = f.World.NowTick;
        long version = f.World.PublishedVersion;
        Need($"X07.failure.{n}.old-ticket", f.World.TryGetAppointment(f.Entities[0], out EntityAppointment old));
        EntityHandle staged = f.World.Create(n + 1000, new Position(44, 0, 4), box);
        Need($"X07.failure.{n}.new-real-draft", staged != default);
        var host = Field<DeadlineAoiHost>(f.World, "host");
        var handles = Field<MovementInputStore>(host, "movement").Handles;
        PropertyInfo hook = handles.GetType().GetProperty("AfterCommitWrite", Flags) ?? throw new MissingMemberException("AfterCommitWrite");
        var fault = new InvalidOperationException("X07 actual after identity mapping");
        int hit = 0;
        hook.SetValue(handles, (Action<string>)(point =>
        {
            if (point == "mapping-add")
            {
                hit++;
                throw fault;
            }
        }));
        Dictionary<string, long> counts;
        bool caught = false;
        X07StructureDiagnostics.Begin();
        try
        {
            f.World.Tick(1);
        }
        catch (InvalidOperationException actual)
        {
            caught = ReferenceEquals(actual, fault);
        }
        finally
        {
            counts = X07StructureDiagnostics.End();
            hook.SetValue(handles, null);
        }
        var row = new Row(n, 1, "failure", version, f.World.PublishedVersion, f.World.NowTick, 1, 0, counts);
        Console.WriteLine(JsonSerializer.Serialize(row));
        Need($"X07.failure.{n}.actual-old-state", caught && hit == 1 && f.World.NowTick == clock
            && f.World.PublishedVersion == version && !f.World.TryGetPublishedEntity(staged, out _)
            && f.World.TryGetAppointment(f.Entities[0], out EntityAppointment restored) && restored == old);
        Check($"X07.failure.{n}.separate-Fish-rebuild-count", row.Total("Failure.Scan.FishCapacity") > 0
            && row.Total("Failure.FishReplay") > 0,
            $"slots={row.Total("Failure.Scan.FishCapacity")};replay={row.Total("Failure.FishReplay")}");
    }

    private static int Main(string[] args)
    {
        try
        {
            if (args.Length == 1 && args[0] is "empty" or "pose")
            {
                using var f = new Fixture(320, 1);
                if (args[0] == "pose")
                {
                    Queue(f, 0, new Position(4.001, 0, 4));
                }
                Row row = Measure(f, args[0], args[0] == "empty" ? 0 : 1, 1);
                Guard(row);
            }
            else if (args.Length == 1 && args[0] == "baseline")
            {
                Matrix();
            }
            else if (args.Length == 0)
            {
                var rows = Matrix();
                foreach (Row row in rows)
                {
                    Guard(row);
                }
                foreach (string kind in new[] { "empty", "pose", "cross", "fixed8" })
                {
                    foreach (int o in new[] { 1, 10 })
                    {
                        SameActualWriteSet(rows.Single(x => x.N == 32 && x.O == o && x.Kind == kind),
                            rows.Single(x => x.N == 320 && x.O == o && x.Kind == kind), false, $"P-X07.fixed-actual-write-set.{o}.{kind}");
                    }
                    foreach (int n in new[] { 32, 320 })
                    {
                        SameActualWriteSet(rows.Single(x => x.N == n && x.O == 1 && x.Kind == kind),
                            rows.Single(x => x.N == n && x.O == 10 && x.Kind == kind), true, $"P-X07.unrelated-observers.{n}.{kind}");
                    }
                }
                foreach (int o in new[] { 1, 10 })
                {
                    Row a = rows.Single(x => x.N == 32 && x.O == o && x.Kind == "dense");
                    Row b = rows.Single(x => x.N == 320 && x.O == o && x.Kind == "dense");
                    Check("P-X07.real-density." + o, b.Total("New.Copy.EntitySnapshot") == a.Total("New.Copy.EntitySnapshot") * 10
                        && b.Total("Spatial.Journal.") > a.Total("Spatial.Journal."));
                }
                Failure(32);
                Failure(320);
            }
            else
            {
                throw new ArgumentException("unknown case");
            }
        }
        catch (Exception error)
        {
            Check("X07.unexpected." + error.GetType().Name, false);
            Console.Error.WriteLine(error);
        }
        Console.WriteLine($"X07_STRUCTURE count={labels.Count} failures={failed}");
        return failed == 0 ? 0 : 1;
    }
}
