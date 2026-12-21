using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using AOITest;
using UnityEngine;

/// <summary>003原始索引/全量粗查询与004.2真实索引适配器的托管对照；使用合成几何，不运行Unity。</summary>
internal static class ActualIndexBenchmark
{
    private static readonly CultureInfo invariant = CultureInfo.InvariantCulture;
    /// <summary>独立权威逻辑实体，保持代次及实际体型。</summary>
    private sealed class Body
    {
        internal bool Alive = true;
        internal long Generation;
        internal int X, Z, Radius = 300, Height = 1200;
        internal Bounds Bounds => new Bounds(new Vector3(X / 1000f, Height / 2000f, Z / 1000f), new Vector3(Radius / 500f, Height / 1000f, Radius / 500f));
    }

    /// <summary>分别装配冻结003和004索引，实际事件/flush计入同口径时间。</summary>
    private sealed class World
    {
        internal readonly Body[] Bodies = new Body[ObserverBenchmarkTrace.EntityCount];
        internal readonly LegacyIncrementalLooseGridCandidate Legacy;
        internal readonly IncrementalLooseGridCandidate Current;
        internal int Accepted, Rejected;
        internal long BeginAlloc, QueueAlloc, FlushAlloc, SealAlloc;
        private readonly bool candidate;
        private readonly bool captureDeltas;
        private readonly bool captureBodyDirty;
        internal World(bool candidate, bool captureDeltas, bool captureBodyDirty)
        {
            this.candidate = candidate;
            this.captureDeltas = captureDeltas;
            this.captureBodyDirty = captureBodyDirty;
            if (candidate)
            {
                Current = new IncrementalLooseGridCandidate();
            }
            else
            {
                Legacy = new LegacyIncrementalLooseGridCandidate();
            }

            for (int slot = 0; slot < Bodies.Length; slot++)
            {
                var body = new Body
                {
                    Generation = slot + 1,
                    X = (slot % ObserverBenchmarkTrace.Side) * 1500 + 750,
                    Z = (slot / ObserverBenchmarkTrace.Side) * 1500 + 750
                };
                Bodies[slot] = body;
                Queue(slot, body.Generation, true, body.Bounds);
            }

            if (candidate)
            {
                Current.FlushDirty();
            }
            else
            {
                Legacy.FlushDirty();
            }
        }

        private bool Queue(int slot, long generation, bool alive, Bounds body)
        {
            return candidate ? alive ? Current.QueueUpsert(slot, generation, body) : Current.QueueRemove(slot, generation) : alive ? Legacy.QueueUpsert(slot, generation, body) : Legacy.QueueRemove(slot, generation);
        }

        internal AoiMembershipFrame Apply(ObserverBenchmarkTrace.Frame input)
        {
            long allocationStart = GC.GetAllocatedBytesForCurrentThread();
            if (candidate)
            {
                Current.BeginObserverFrame(captureDeltas, captureBodyDirty);
            }

            long allocationAfterBegin = GC.GetAllocatedBytesForCurrentThread();
            BeginAlloc = allocationAfterBegin - allocationStart;
            Accepted = Rejected = 0;
            foreach (var m in input.Mutations)
            {
                Body body = Bodies[m.Slot];
                bool valid = m.Kind == 3 ? !body.Alive && m.Generation > body.Generation : body.Alive && m.Generation == body.Generation;
                if (!valid)
                {
                    if (Queue(m.Slot, m.Generation, m.Kind != 2, body.Bounds))
                    {
                        throw new InvalidOperationException("stale generation accepted");
                    }

                    Rejected++;
                    continue;
                }

                if (m.Kind == 3)
                {
                    body.Generation = m.Generation;
                    body.Alive = true;
                    body.X = m.X;
                    body.Z = m.Z;
                }
                else if (m.Kind == 2)
                {
                    body.Alive = false;
                }
                else if (m.Kind == 1)
                {
                    body.X = m.X;
                    body.Z = m.Z;
                }
                else if (m.Kind == 4)
                {
                    body.Radius = m.Radius;
                    body.Height = m.Height;
                }

                if (!Queue(m.Slot, body.Generation, body.Alive, body.Bounds))
                {
                    throw new InvalidOperationException("valid mutation rejected");
                }

                Accepted++;
            }

            long allocationAfterQueue = GC.GetAllocatedBytesForCurrentThread();
            QueueAlloc = allocationAfterQueue - allocationAfterBegin;
            if (candidate)
            {
                Current.FlushDirty();
            }
            else
            {
                Legacy.FlushDirty();
            }

            long allocationAfterFlush = GC.GetAllocatedBytesForCurrentThread();
            FlushAlloc = allocationAfterFlush - allocationAfterQueue;
            AoiMembershipFrame result = candidate ? Current.SealObserverFrame() : null;
            SealAlloc = GC.GetAllocatedBytesForCurrentThread() - allocationAfterFlush;
            return result;
        }

        internal int BucketAdds => candidate ? Current.LastBucketAdds : Legacy.LastBucketAdds;
        internal int BucketRemoves => candidate ? Current.LastBucketRemoves : Legacy.LastBucketRemoves;
        internal int Reindexed => candidate ? Current.LastReindexedCount : Legacy.LastReindexedCount;
        internal int Dirty => candidate ? Current.LastDirtyCount : Legacy.LastDirtyCount;
    }

    /// <summary>每个观察者拥有独立的新旧状态；旧路径实际调用003索引QueryBucketMembers两次。</summary>
    private sealed class Observer
    {
        private readonly World world;
        private readonly bool candidate;
        private readonly Func<Bounds, bool> exactPredicate;
        internal readonly AoiGridObserver Current;
        private readonly List<int> rawInside = new List<int>(), rawOuter = new List<int>();
        private readonly HashSet<int> inside = new HashSet<int>(), outer = new HashSet<int>(), visible = new HashSet<int>();
        private int x, z, yaw;
        private bool enabled;
        internal int ExactTests { get; private set; }
        internal int UniqueCandidates => rawInside.Count + rawOuter.Count;
        internal int BucketScans => candidate ? Current.History.BucketScans : -1;
        internal int MemberVisits => candidate ? Current.History.BucketMemberVisits : -1;
        internal int RetainedDeltas => candidate ? Current.History.RetainedDeltaVisits : 0;
        internal int Touched => candidate ? Current.History.TouchedEntities : -1;
        internal int LargeScans => candidate ? Current.LargeScans : -1;
        internal int LargeDirtyTests => candidate ? Current.LargeDirtyTests : -1;
        internal bool UsedFallback => candidate && Current.UsedFallback;

        internal Observer(World world, bool candidate)
        {
            this.world = world;
            this.candidate = candidate;
            Current = candidate ? new AoiGridObserver(world.Current) : null;
            exactPredicate = Exact;
        }

        private Bounds Volume(int radius) => new Bounds(new Vector3(x / 1000f, 0, z / 1000f), new Vector3(radius / 500f, 20000, radius / 500f));
        internal bool Exact(Bounds body)
        {
            if (!enabled)
            {
                return false;
            }

            double angle = yaw * Math.PI / 180000, dx = body.center.x - x / 1000.0, dz = body.center.z - z / 1000.0;
            return Math.Abs(dx * Math.Cos(angle) - dz * Math.Sin(angle)) <= 18 + body.extents.x && Math.Abs(dx * Math.Sin(angle) + dz * Math.Cos(angle)) <= 10 + body.extents.z;
        }

        internal void Advance(AoiMembershipFrame frame, int x, int z, int yaw, bool enabled, bool cameraChanged, bool precise)
        {
            this.x = x;
            this.z = z;
            this.yaw = yaw;
            this.enabled = enabled;
            ExactTests = 0;
            if (candidate)
            {
                Current.Advance(frame, Volume(24000), Volume(32000), enabled, precise, cameraChanged, exactPredicate);
                ExactTests = Current.History.ExactTests;
                return;
            }

            rawInside.Clear();
            rawOuter.Clear();
            inside.Clear();
            outer.Clear();
            visible.Clear();
            if (!enabled)
            {
                return;
            }

            world.Legacy.QueryBucketMembers(Volume(24000), rawInside);
            world.Legacy.QueryBucketMembers(Volume(32000), rawOuter);
            inside.UnionWith(rawInside);
            outer.UnionWith(rawOuter);
            foreach (int slot in inside)
            {
                if (precise)
                {
                    ExactTests++;
                }

                if (!precise || Exact(world.Bodies[slot].Bounds))
                {
                    visible.Add(slot);
                }
            }
        }

        internal int Zone(int slot, long identity) => candidate ? Current.History.GetZone(new ObserverEntityKey(slot, identity)) : inside.Contains(slot) ? 2 : outer.Contains(slot) ? 1 : 0;
        internal bool Visible(int slot, long identity) => candidate ? Current.History.IsVisible(new ObserverEntityKey(slot, identity)) : visible.Contains(slot);
        internal void VerifyReference()
        {
            if (!candidate)
            {
                return;
            }

            rawInside.Clear();
            rawOuter.Clear();
            inside.Clear();
            outer.Clear();
            visible.Clear();
            if (enabled)
            {
                // 实际004索引同快照的原查询作为独立历史状态真值，额外跨配对比较实际003原始索引输出。
                world.Current.QueryBucketMembers(Volume(24000), rawInside);
                world.Current.QueryBucketMembers(Volume(32000), rawOuter);
                inside.UnionWith(rawInside);
                outer.UnionWith(rawOuter);
            }
        }

        internal int ReferenceZone(int slot) => inside.Contains(slot) ? 2 : outer.Contains(slot) ? 1 : 0;
    }

    private static double Ms(long start, long end) => (end - start) * 1000.0 / Stopwatch.Frequency;
    private static string N(double value) => value.ToString("F6", invariant);
    private static void Hash(ref ulong value, long data)
    {
        unchecked
        {
            value ^= (ulong)data;
            value *= 1099511628211UL;
        }
    }

    private static int SumOrNa(int a, int b) => a < 0 || b < 0 ? -1 : a + b;
    private static void Run(StreamWriter writer, int scenario, int repeat, bool precise, bool candidate, int samples, bool captureDeltas, bool captureBodyDirty)
    {
        var world = new World(candidate, captureDeltas, captureBodyDirty);
        var trace = new ObserverBenchmarkTrace(scenario, (uint)(72943 + repeat * 101));
        var main = new Observer(world, candidate);
        var remote = new Observer(world, candidate);
        var observers = new[]
        {
            main,
            remote
        };
        int warm = ObserverBenchmarkTrace.Warmup;
        for (int tick = 0; tick < warm + samples; tick++)
        {
            var input = trace.Advance(tick);
            long allocated = GC.GetAllocatedBytesForCurrentThread(), start = Stopwatch.GetTimestamp();
            AoiMembershipFrame frame = world.Apply(input);
            long afterIndex = Stopwatch.GetTimestamp();
            long allocationAfterIndex = GC.GetAllocatedBytesForCurrentThread();
            main.Advance(frame, input.X, input.Z, input.Yaw, true, input.CameraChanged, precise);
            long allocationAfterMain = GC.GetAllocatedBytesForCurrentThread();
            remote.Advance(frame, 165000, 165000, 0, input.Preview, input.PreviewChanged, precise);
            long finish = Stopwatch.GetTimestamp();
            long allocationAfterRemote = GC.GetAllocatedBytesForCurrentThread();
            long gc = allocationAfterRemote - allocated;
            long mainAlloc = allocationAfterMain - allocationAfterIndex;
            long remoteAlloc = allocationAfterRemote - allocationAfterMain;
            if (world.BeginAlloc + world.QueueAlloc + world.FlushAlloc + world.SealAlloc + mainAlloc + remoteAlloc != gc)
            {
                throw new InvalidOperationException("allocation stage sum mismatch");
            }
            main.VerifyReference();
            remote.VerifyReference();
            ulong hash = 14695981039346656037UL;
            int alive = 0, authorized = 0, insideCount = 0, previewCount = 0;
            for (int slot = 0; slot < world.Bodies.Length; slot++)
            {
                Body body = world.Bodies[slot];
                if (body.Alive)
                {
                    alive++;
                }

                foreach (Observer observer in observers)
                {
                    int zone = observer.Zone(slot, body.Generation);
                    bool visible = observer.Visible(slot, body.Generation);
                    if (zone != observer.ReferenceZone(slot) || visible != (body.Alive && zone == 2 && (!precise || observer.Exact(body.Bounds))) || !body.Alive && zone != 0)
                    {
                        throw new InvalidOperationException($"oracle mismatch at {scenario}/{tick}/{slot}");
                    }

                    if (zone == 2)
                    {
                        insideCount++;
                    }

                    if (zone == 1)
                    {
                        previewCount++;
                    }

                    if (visible)
                    {
                        authorized++;
                    }

                    Hash(ref hash, slot);
                    Hash(ref hash, body.Generation);
                    Hash(ref hash, zone);
                    Hash(ref hash, visible ? 1 : 0);
                }
            }

            foreach (var m in input.Mutations)
            {
                Body body = world.Bodies[m.Slot];
                if (candidate && (!body.Alive || body.Generation != m.Generation))
                {
                    foreach (Observer observer in observers)
                    {
                        if (observer.Zone(m.Slot, m.Generation) != 0 || observer.Visible(m.Slot, m.Generation))
                        {
                            throw new InvalidOperationException("retired identity visible");
                        }
                    }
                }
            }

            int scans = SumOrNa(main.BucketScans, remote.BucketScans), visits = SumOrNa(main.MemberVisits, remote.MemberVisits), exact = main.ExactTests + remote.ExactTests;
            if (candidate && captureDeltas && scenario == 1 && tick >= warm && (scans != 0 || visits != 0 || exact != 0))
            {
                throw new InvalidOperationException("static work not zero");
            }

            if (tick >= warm)
            {
                writer.WriteLine(string.Join(",", scenario, repeat, precise ? 1 : 0, candidate ? (captureBodyDirty ? "0042" : "0042-body-off") : "003", tick, input.Hash.ToString("X16"), hash.ToString("X16"), alive, input.Mutations.Count, world.Accepted, world.Rejected, world.Dirty, world.Reindexed, world.BucketAdds, world.BucketRemoves, scans < 0 ? "NA" : scans.ToString(), visits < 0 ? "NA" : visits.ToString(), main.UniqueCandidates + remote.UniqueCandidates, main.RetainedDeltas + remote.RetainedDeltas, SumOrNa(main.Touched, remote.Touched) < 0 ? "NA" : SumOrNa(main.Touched, remote.Touched).ToString(), exact, SumOrNa(main.LargeScans, remote.LargeScans) < 0 ? "NA" : SumOrNa(main.LargeScans, remote.LargeScans).ToString(), SumOrNa(main.LargeDirtyTests, remote.LargeDirtyTests) < 0 ? "NA" : SumOrNa(main.LargeDirtyTests, remote.LargeDirtyTests).ToString(), main.UsedFallback || remote.UsedFallback ? 1 : 0, insideCount, previewCount, authorized, N(Ms(start, afterIndex)), N(Ms(afterIndex, finish)), N(Ms(start, finish)), gc, world.BeginAlloc, world.QueueAlloc, world.FlushAlloc, world.SealAlloc, mainAlloc, remoteAlloc, "PASS"));
            }
        }

        writer.Flush();
    }

    private static int Main(string[] args)
    {
        int samples = int.Parse(args[0]), repeats = int.Parse(args[1]);
        string output = args[2];
        bool captureDeltas = true;
        bool captureBodyDirty = args.Length < 4 || args[3] != "body-off";
        File.WriteAllText(output + ".status", "RUNNING");
        try
        {
            using (var writer = new StreamWriter(output))
            {
                writer.WriteLine("scenario,repeat,precise,implementation,tick,trace_hash,state_hash,alive,events,accepted,rejected,dirty,reindexed,bucket_adds,bucket_removes,bucket_scans,bucket_member_visits,unique_candidates,retained_delta_visits,touched_entities,exact_tests,large_scans,large_dirty_tests,fallback,inside,preview,authorized,events_index_journal_ms,observer_core_ms,slice_wall_ms,gc_thread_bytes,begin_alloc,queue_alloc,flush_alloc,seal_alloc,main_alloc,remote_alloc,oracle");
                for (int r = 0; r < repeats; r++)
                {
                    foreach (int scenario in new[] { 3 })
                    {
                        for (int p = 0; p < 2; p++)
                        {
                            for (int order = 0; order < 2; order++)
                            {
                                Run(writer, scenario, r, p == 1, (r + order) % 2 == 1, samples, captureDeltas, captureBodyDirty);
                            }
                        }
                    }
                }
            }

            File.WriteAllText(output + ".status", $"PASS {1 * 2 * 2 * repeats} groups; real 003/004.2 index + managed geometry substitute; NOT Unity.");
            return 0;
        }
        catch (Exception e)
        {
            File.WriteAllText(output + ".status", "FAIL " + e);
            return 1;
        }
    }
}
