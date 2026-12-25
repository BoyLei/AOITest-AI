using System;
using System.Collections.Generic;
using System.Diagnostics;
using WorldSpatial.V1.Contracts;
using WorldSpatial.V1.Deadline;
using WorldSpatial.V1.Integration.Deadline;
using WorldSpatial.V1.Integration.PublicFacade;
using WorldSpatial.V1.Ports;

/// <summary>通过公开入口核验增格、退格和等量换键后的发布状态与净通知。</summary>
internal static class Cross71
{
    private const int N = 17625, Total = N + 64;
    private static void Check(bool ok, string what, int i = -1)
    {
        if (!ok)
        {
            throw new InvalidOperationException($"{what} at {i}");
        }
    }

    // One 4x5-cell tile per triple, zero-based. Controls occupy separate rows.
    private static Position Point(int i, bool after)
    {
        if (i >= N)
        {
            return new Position(4 + (i - N) * 8, 0, 2404);
        }

        int t = i / 3, x = 32 * (t % 125), z = 40 * (t / 125);
        return (i % 3) switch
        {
            0 => new Position(x + (after ? 8 : 4), 0, z + 4),
            1 => new Position(x + (after ? 20 : 8), 0, z + 12),
            _ => new Position(x + 4, 0, z + (after ? 28 : 20))
        };
    }

    private static CellKey[] Keys(int i, bool after)
    {
        Position p = Point(i, after);
        int z = (int)p.Z / 8, left = (int)(p.X - 1) / 8, right = (int)(p.X + 1) / 8;
        var a = new CellKey(IndexLayer.Coarse, left, z);
        return left == right ? new[] { a } : new[] { a, new CellKey(IndexLayer.Coarse, right, z) };
    }

    private readonly record struct Rect(int X0, int Z0, int X1, int Z1)
    {
        public ViewRect View => new(X0 * 8, Z0 * 8, (X1 + 1) * 8 - .001, (Z1 + 1) * 8 - .001);
        public bool Has(CellKey k) => k.X >= X0 && k.X <= X1 && k.Z >= Z0 && k.Z <= Z1;
    }
    private static readonly (Rect V, Rect P)[] views = {
        (new(1,0,1,234),new(0,0,1,234)),
        (new(0,0,0,234),new(0,0,1,234)),
        (new(0,4,499,4),new(0,3,499,4))
    };
    private static Zone Expected(int o, CellKey[] keys)
    {
        Zone result = Zone.Hidden;
        foreach (var k in keys)
        {
            if (views[o].V.Has(k))
            {
                return Zone.Visible;
            }

            if (views[o].P.Has(k))
            {
                result = Zone.Preload;
            }
        }
        return result;
    }

    /// <summary>新建独立世界。只测坐标受理和 Tick，校验与统计留在计时区间外。</summary>
    private static void Run(int round)
    {
        using var w = new PublicAoiWorld(new WorldSession(710000 + round, 17), DeadlineProviderKind.FishMMO,
            new DeadlineHostOptions { Capacity = 18000, CellWidth = 8, PredictionEnabled = true });
        var obs = new ObserverHandle[views.Length];
        for (int o = 0; o < obs.Length; o++)
        {
            obs[o] = w.RegisterObserver(new ViewSpec(views[o].V.View, views[o].P.View));
            Check(obs[o] != default, "observer", o);
        }
        var h = new EntityHandle[Total];
        var shape = new ShapeConfig(ShapeKind.Box, default, new Position(1, 1, 1), 0, 0);
        for (int i = 0; i < Total; i++)
        {
            Check((h[i] = w.Create(50000 + i, Point(i, false), shape)) != default, "create", i);
        }

        var plan = new MotionPlan(new Position(.5, 0, 0), 200, 1, MotionTrust.GuaranteedLinear);
        for (int i = 0; i < N; i++)
        {
            Check(w.SetMotion(h[i], plan) == WriteStatus.Queued, "plan", i);
        }

        Check(w.Tick(0) == TickStatus.Published, "initial");
        var buffer = new EntityHandle[Total];
        var before = new HostEntitySnapshot[Total];
        var desired = new HashSet<(ObserverHandle, ZoneChange)>();
        var allCells = new HashSet<CellKey>();
        for (int i = 0; i < Total; i++)
        {
            var a = Keys(i, false);
            var b = Keys(i, true);
            allCells.UnionWith(a);
            allCells.UnionWith(b);
            for (int o = 0; o < obs.Length; o++)
            {
                var old = Expected(o, a);
                var next = Expected(o, b);
                if (old != next)
                {
                    desired.Add((obs[o], new ZoneChange(h[i], old, next)));
                }
            }
        }
        void Verify(bool after)
        {
            var members = new Dictionary<CellKey, EntityHandle>();
            var zones = new Zone[obs.Length, Total];
            for (int i = 0; i < Total; i++)
            {
                var keys = Keys(i, after);
                Check(w.TryGetPublishedEntity(h[i], out var state), "entity", i);
                var p = Point(i, after);
                Check(state.Entity == h[i] && state.X == p.X && state.Y == p.Y && state.Z == p.Z, "position", i);
                Check(state.RegisteredCells.Length == keys.Length && new HashSet<CellKey>(keys).SetEquals(state.RegisteredCells), "keys", i);
                foreach (var key in keys)
                {
                    members.Add(key, h[i]);
                }

                if (!after)
                {
                    before[i] = state;
                    if (i < N)
                    {
                        Check(state.HasCertificate && w.TryGetAppointment(h[i], out var ap) && ap.DueTick == 200, "proof", i);
                    }
                }
                else if (i < N)
                {
                    Check(!before[i].FatBounds.Contains(state.TightBounds), "still inside", i);
                    Check(state.PoseVersion == before[i].PoseVersion + 1, "pose increment", i);
                    Check(!state.HasCertificate && !w.TryGetAppointment(h[i], out _), "stale proof", i);
                }
                else
                {
                    Check(state.PoseVersion == before[i].PoseVersion, "control version", i);
                }

                for (int o = 0; o < obs.Length; o++)
                {
                    zones[o, i] = Expected(o, keys);
                    Check(w.GetState(obs[o], h[i]) == zones[o, i], "zone", i);
                }
            }
            foreach (var key in allCells)
            {
                var r = w.ReadPublishedCell(key, buffer);
                bool found = members.TryGetValue(key, out var expected);
                Check(r.Status == ReadStatus.Complete && r.Required == r.Written && r.Version == w.PublishedVersion && r.Written == (found ? 1 : 0) && (!found || buffer[0] == expected), "published cell", key.X);
            }
            for (int o = 0; o < obs.Length; o++)
            {
                foreach (var zone in new[] { Zone.Visible, Zone.Preload })
                {
                    var expected = new HashSet<EntityHandle>();
                    for (int i = 0; i < Total; i++)
                    {
                        if (zones[o, i] == zone)
                        {
                            expected.Add(h[i]);
                        }
                    }

                    var r = zone == Zone.Visible ? w.GetVisible(obs[o], buffer) : w.GetPreload(obs[o], buffer);
                    Check(r.Status == ReadStatus.Complete && r.Required == r.Written && r.Version == w.PublishedVersion && r.Written == expected.Count, "list count", o);
                    for (int j = 0; j < r.Written; j++)
                    {
                        Check(expected.Remove(buffer[j]), "list member", j);
                    }
                }
            }
        }
        Verify(false);
        var events = new (ObserverHandle Observer, long Version, ZoneChange Change)[obs.Length * Total];
        Check(desired.Count == 266, "expected net count");
        var batchInfo = new (ObserverHandle Id, int Length)[3];
        int used = 0, batches = 0;
        w.Changed += (ObserverHandle observer, long version, ReadOnlySpan<ZoneChange> changes) =>
        {
            batchInfo[batches++] = (observer, changes.Length);
            foreach (var change in changes)
            {
                events[used++] = (observer, version, change);
            }
        };
        long version0 = w.PublishedVersion;
        long pause = GC.GetTotalPauseDuration().Ticks;
        int gen0 = GC.CollectionCount(0), gen1 = GC.CollectionCount(1), gen2 = GC.CollectionCount(2);
        long alloc = GC.GetAllocatedBytesForCurrentThread();
        long start = Stopwatch.GetTimestamp();
        for (int i = 0; i < N; i++)
        {
            Check(w.SetPosition(h[i], Point(i, true)) == WriteStatus.Queued, "move", i);
        }

        long input = Stopwatch.GetTimestamp();
        var status = w.Tick(160);
        long end = Stopwatch.GetTimestamp();
        alloc = GC.GetAllocatedBytesForCurrentThread() - alloc;
        pause = GC.GetTotalPauseDuration().Ticks - pause;
        gen0 = GC.CollectionCount(0) - gen0;
        gen1 = GC.CollectionCount(1) - gen1;
        gen2 = GC.CollectionCount(2) - gen2;
        Check(status == TickStatus.Published && w.PublishedVersion == version0 + 1, "publish");
        Verify(true);
        Check(w.CallbackFailures.Count == 0 && w.PublishFailures == 0 && w.ObserverSyncFailures == 0, "callback error");
        Check(batches == 3 && used == desired.Count, "notice count", used);
        var expectedBatches = new HashSet<(ObserverHandle, int)> { (obs[0], 94), (obs[1], 47), (obs[2], 125) };
        Check(expectedBatches.SetEquals(batchInfo), "observer batches");
        for (int i = 0; i < used; i++)
        {
            var e = events[i];
            Check(e.Version == w.PublishedVersion && desired.Remove((e.Observer, e.Change)), "net notice", i);
        }
        Check(desired.Count == 0, "missing notice");
        Console.WriteLine($"{round},{input - start},{end - input},{end - start},{Stopwatch.Frequency},{alloc},{pause},{gen0},{gen1},{gen2},{batches},{used}");
    }
    private static void Main(string[] args)
    {
        if (args.Length != 1 || !int.TryParse(args[0], out int rounds) || rounds <= 0)
        {
            throw new ArgumentException("Cross71 <positive rounds>");
        }
        Console.WriteLine("round,input,tick,total,hz,alloc,pause100ns,g0,g1,g2,batches,changes");
        for (int i = 0; i < rounds; i++)
        {
            Run(i);
        }
    }
}
