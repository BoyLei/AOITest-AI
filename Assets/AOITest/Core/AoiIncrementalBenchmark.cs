#if UNITY_EDITOR
using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using UnityEngine;
using Stopwatch = System.Diagnostics.Stopwatch;

namespace AOITest
{
    /// <summary>
    /// 对照六种快照索引与直接订阅权威实体事件的增量松散网格。
    /// 所有算法使用同一事件和观察者轨迹，且逐槽校验候选、分类与租约。
    /// </summary>
    public static class AoiIncrementalBenchmark
    {
        private const int Seed = 20261221;
        private const int Warmup = 15;
        private const int Samples = 60;
        private const int TotalGroups = 141;
        private const float Step = 1f / 30f;
        private static readonly string[] metrics =
        {
            "source_ms",
            "snapshot_ms",
            "queue_ms",
            "flush_ms",
            "index_ms",
            "query_ms",
            "mark_ms",
            "classify_ms",
            "lease_ms",
            "core_ms",
            "end_to_end_ms",
            "gc_thread_bytes",
            "alive",
            "deaths",
            "respawns",
            "events",
            "unique_dirty",
            "candidates",
            "inside",
            "preview",
            "outside",
            "leases",
            "rents",
            "returns",
            "reindexed",
            "bucket_adds",
            "bucket_removes",
            "fine",
            "coarse",
            "large",
            "bucket_count",
            "snapshot_scanned"
        };
        /// <summary>当前一轮中收到的权威实体事件；同一槽可能先重生再移动。</summary>
        private readonly struct Change
        {
            public readonly int Slot;
            public readonly long Generation;
            public readonly Bounds Body;
            public readonly bool Alive;
            public Change(int slot, long generation, Bounds body, bool alive)
            {
                Slot = slot;
                Generation = generation;
                Body = body;
                Alive = alive;
            }
        }

        /// <summary>双快照中的单份数据，已发布数组在下一次提交前保持稳定。</summary>
        private sealed class Snapshot
        {
            public readonly Bounds[] Bodies;
            public readonly bool[] Alive;
            public Snapshot(int count)
            {
                Bodies = new Bounds[count];
                Alive = new bool[count];
            }
        }

        /// <summary>单一可重现的条件组，明确区分主比较、格宽灵敏度及专项轨迹。</summary>
        private readonly struct Case
        {
            public readonly string Scenario;
            public readonly int Repeat, Movers, Algorithm, Cell;
            public readonly bool Death;
            public Case(string scenario, int repeat, int movers, int algorithm, int cell, bool death)
            {
                Scenario = scenario;
                Repeat = repeat;
                Movers = movers;
                Algorithm = algorithm;
                Cell = cell;
                Death = death;
            }

            public string TraceKey => (Scenario == "special" ? "special" : "main") + "/" + Movers + "/" + Death;
        }

        private static List<Case> MakeCases()
        {
            var cases = new List<Case>(TotalGroups);
            for (int repeat = 0; repeat < 3; repeat++)
            {
                foreach (bool death in new[]
                {
                    false,
                    true
                }

                )
                {
                    foreach (int movers in new[]
                    {
                        0,
                        10,
                        100
                    }

                    )
                    {
                        for (int index = 0; index < 7; index++)
                        {
                            int algorithm = (index + repeat * 2) % 7;
                            cases.Add(new Case("main", repeat, movers, algorithm, 8, death));
                        }
                    }
                }
            }

            foreach (int cell in new[]
            {
                4,
                16
            }

            )
            {
                foreach (int movers in new[]
                {
                    0,
                    10,
                    100
                }

                )
                {
                    cases.Add(new Case("sensitivity", 0, movers, 6, cell, true));
                }
            }

            for (int algorithm = 0; algorithm < 7; algorithm++)
            {
                cases.Add(new Case("special", 0, 10, algorithm, 8, false));
            }

            foreach (int cell in new[]
            {
                4,
                16
            }

            )
            {
                cases.Add(new Case("special", 0, 10, 6, cell, false));
            }

            return cases;
        }

        /// <summary>编辑器驱动测试枚举器；每个组输出后更新状态，失败保留部分证据。</summary>
        public static IEnumerator Run(string directory)
        {
            Directory.CreateDirectory(directory);
            string runId = DateTime.UtcNow.ToString("yyyyMMddTHHmmssfffZ", CultureInfo.InvariantCulture);
            string status = Path.Combine(directory, "Status.txt");
            File.WriteAllText(status, "RUNNING " + runId + " groups=0/" + TotalGroups);
            using var raw = new StreamWriter(Path.Combine(directory, "Samples.csv"));
            using var summary = new StreamWriter(Path.Combine(directory, "Summary.txt"));
            raw.WriteLine("run_id,scenario,repeat,movers_percent,death_on,algorithm,fine_cell,tick,trace_hash,oracle," + string.Join(",", metrics));
            summary.WriteLine("Unity=" + Application.unityVersion + "; CPU=" + SystemInfo.processorType + "; GPU=" + SystemInfo.graphicsDeviceName + "; Editor logical/no rendering; seed=" + Seed + "; warmup=" + Warmup + "; samples=" + Samples + "; dt=" + Number(Step));
            summary.WriteLine("main = 7 algorithms x death 0/.20 per alive second x movers 0/10/100 x 3 same-seed repeats; sensitivity=4/16m + main8m; special=boundary/teleport/Boss; repeats rotate algorithm order. Source includes actual lifecycle/motion and event collection; old snapshot fill+Update, new Queue+Flush. Core=index+query+mark+classify; E2E includes source+core+lease. Oracle/report outside timing. GC thread calibrated only.");
            bool gcAvailable = CalibrateGc();
            summary.WriteLine("GC thread calibrated=" + gcAvailable);
            var traceByCase = new Dictionary<string, ulong[]>();
            int completed = 0;
            long window = Stopwatch.GetTimestamp();
            int ticksSinceYield = 0;
            try
            {
                foreach (Case test in MakeCases())
                {
                    var config = AoiConfig.Default;
                    var entities = new EntityCatalog(config);
                    var lifecycle = new EntityLifecycle(entities, Seed);
                    var motion = new EntityMotion(entities, new Vector2(100, 100), Seed, test.Movers);
                    var leases = new CapsuleLeases(config);
                    IActiveAoiCandidate candidate = Create(test.Algorithm, test.Cell);
                    var loose = candidate as IncrementalLooseGridCandidate;
                    var current = new Snapshot(entities.Count);
                    var next = new Snapshot(entities.Count);
                    if (loose != null)
                    {
                        for (int id = 0; id < entities.Count; id++)
                        {
                            if (!loose.QueueUpsert(id, entities[id].EntityId, entities[id].Bounds))
                            {
                                throw new InvalidOperationException("Initial index rejected entity");
                            }
                        }

                        loose.FlushDirty();
                    }
                    else
                    {
                        Fill(entities, current);
                        candidate.Build(current.Bodies, current.Alive);
                    }

                    var changes = new List<Change>(entities.Count * 2);
                    entities.Changed += (slot, generation, body, alive) => changes.Add(new Change(slot, generation, body, alive));
                    var marks = new bool[entities.Count];
                    var zones = new int[entities.Count];
                    var dirtyMarks = new bool[entities.Count];
                    var leaseSlots = new bool[leases.Capacity];
                    var results = new List<int>(entities.Count);
                    var stats = new AoiPerformanceStats[metrics.Length];
                    var values = new double[metrics.Length];
                    for (int i = 0; i < stats.Length; i++)
                    {
                        stats[i] = new AoiPerformanceStats(metrics[i], Samples);
                    }

                    bool initialTrace = !traceByCase.TryGetValue(test.TraceKey, out ulong[] trace);
                    if (initialTrace)
                    {
                        trace = new ulong[Warmup + Samples];
                        traceByCase.Add(test.TraceKey, trace);
                    }

                    string name = candidate.Name.Replace(",", " ");
                    int reindexTotal = 0;
                    int maxLarge = 0;
                    for (int tick = -Warmup; tick < Samples; tick++)
                    {
                        long gcBefore = ReadGc(gcAvailable);
                        long start = Stopwatch.GetTimestamp();
                        changes.Clear();
                        long deathBefore = lifecycle.DeathCount;
                        long respawnBefore = lifecycle.RespawnCount;
                        lifecycle.Advance(Step, test.Death ? .20f : 0, .5f, 2f);
                        motion.AdvanceIncremental(Step);
                        if (test.Scenario == "special")
                        {
                            ApplySpecial(entities, tick);
                        }

                        double source = AoiDemo.Elapsed(start);
                        double snapshot = double.NaN;
                        double queue = double.NaN;
                        double flush = double.NaN;
                        double index;
                        if (loose != null)
                        {
                            start = Stopwatch.GetTimestamp();
                            foreach (Change change in changes)
                            {
                                bool accepted = change.Alive ? loose.QueueUpsert(change.Slot, change.Generation, change.Body) : loose.QueueRemove(change.Slot, change.Generation);
                                if (!accepted)
                                {
                                    throw new InvalidOperationException("Rejected authority event at " + tick);
                                }
                            }

                            queue = AoiDemo.Elapsed(start);
                            start = Stopwatch.GetTimestamp();
                            loose.FlushDirty();
                            flush = AoiDemo.Elapsed(start);
                            index = queue + flush;
                        }
                        else
                        {
                            snapshot = 0;
                            index = 0;
                            if (changes.Count > 0)
                            {
                                start = Stopwatch.GetTimestamp();
                                Fill(entities, next);
                                snapshot = AoiDemo.Elapsed(start);
                                start = Stopwatch.GetTimestamp();
                                candidate.Update(next.Bodies, next.Alive);
                                index = snapshot + AoiDemo.Elapsed(start);
                                var previous = current;
                                current = next;
                                next = previous;
                            }
                        }

                        Vector2 center = CenterAt(tick, test.Scenario == "special");
                        float radius = config.Inner + config.Buffer;
                        var volume = new Bounds(new Vector3(center.x, config.Height * .5f, center.y), new Vector3(radius * 2, config.Height + .01f, radius * 2));
                        start = Stopwatch.GetTimestamp();
                        candidate.Query(volume, results);
                        double query = AoiDemo.Elapsed(start);
                        start = Stopwatch.GetTimestamp();
                        Array.Clear(marks, 0, marks.Length);
                        bool unique = true;
                        foreach (int id in results)
                        {
                            if ((uint)id >= (uint)marks.Length || marks[id])
                            {
                                unique = false;
                                continue;
                            }

                            marks[id] = true;
                        }

                        double mark = AoiDemo.Elapsed(start);
                        start = Stopwatch.GetTimestamp();
                        leases.MoveDynamic(center, entities);
                        double lease = AoiDemo.Elapsed(start);
                        start = Stopwatch.GetTimestamp();
                        Array.Fill(zones, -1);
                        int inside = 0;
                        int preview = 0;
                        foreach (int id in leases.Active)
                        {
                            Vector3 position = entities[id].Position;
                            int zone = marks[id] ? SelectedAoi.ZoneAt(new Vector2(position.x, position.z), center, false, config) : 0;
                            zones[id] = zone;
                            inside += zone == 2 ? 1 : 0;
                            preview += zone == 1 ? 1 : 0;
                        }

                        double classify = AoiDemo.Elapsed(start);
                        long gcAfter = ReadGc(gcAvailable);
                        // 独立验证、事件哈希、统计和 CSV 输出均不进入 CPU 计时。
                        ulong hash = Trace(changes, center, dirtyMarks, out int uniqueDirty);
                        if (initialTrace)
                        {
                            trace[tick + Warmup] = hash;
                        }
                        else if (trace[tick + Warmup] != hash)
                        {
                            throw new InvalidOperationException("Trace mismatch " + test.TraceKey + " tick=" + tick);
                        }

                        if (!unique || !Validate(entities, volume, center, marks, zones, leases, leaseSlots) || (loose != null && (loose.ActiveCount != entities.AliveCount || loose.LastDirtyCount != uniqueDirty || loose.LastSnapshotScanned != 0 || loose.PendingCount != 0 || loose.RejectedEvents != 0)))
                        {
                            throw new InvalidOperationException("Oracle failed " + name + " tick=" + tick);
                        }

                        if (loose != null)
                        {
                            reindexTotal += loose.LastReindexedCount;
                            maxLarge = Math.Max(maxLarge, loose.LargeCount);
                        }

                        if (tick >= 0)
                        {
                            values[0] = source;
                            values[1] = snapshot;
                            values[2] = queue;
                            values[3] = flush;
                            values[4] = index;
                            values[5] = query;
                            values[6] = mark;
                            values[7] = classify;
                            values[8] = lease;
                            values[9] = index + query + mark + classify;
                            values[10] = source + values[9] + lease;
                            values[11] = gcBefore >= 0 && gcAfter >= gcBefore ? gcAfter - gcBefore : double.NaN;
                            values[12] = entities.AliveCount;
                            values[13] = lifecycle.DeathCount - deathBefore;
                            values[14] = lifecycle.RespawnCount - respawnBefore;
                            values[15] = changes.Count;
                            values[16] = uniqueDirty;
                            values[17] = results.Count;
                            values[18] = inside;
                            values[19] = preview;
                            values[20] = leases.Active.Count - inside - preview;
                            values[21] = leases.Active.Count;
                            values[22] = leases.AcquiredIds.Count;
                            values[23] = leases.ReleasedIds.Count;
                            values[24] = loose != null ? loose.LastReindexedCount : double.NaN;
                            values[25] = loose != null ? loose.LastBucketAdds : double.NaN;
                            values[26] = loose != null ? loose.LastBucketRemoves : double.NaN;
                            values[27] = loose != null ? loose.FineCount : double.NaN;
                            values[28] = loose != null ? loose.CoarseCount : double.NaN;
                            values[29] = loose != null ? loose.LargeCount : double.NaN;
                            values[30] = loose != null ? loose.BucketCount : double.NaN;
                            values[31] = loose != null ? loose.LastSnapshotScanned : changes.Count > 0 ? entities.Count : 0;
                            raw.Write(runId + "," + test.Scenario + "," + test.Repeat + "," + test.Movers + "," + (test.Death ? 1 : 0) + "," + name + "," + (loose != null ? test.Cell.ToString(CultureInfo.InvariantCulture) : "NA") + "," + tick + "," + hash.ToString("X16", CultureInfo.InvariantCulture) + ",PASS");
                            for (int i = 0; i < stats.Length; i++)
                            {
                                stats[i].Add(values[i], tick);
                                raw.Write("," + Number(values[i]));
                            }

                            raw.WriteLine();
                        }

                        ticksSinceYield++;
                        // 限制占用单次 Editor update 的时间，逻辑时间固定，不依赖真实帧率。
                        if (ticksSinceYield >= 8 || AoiDemo.Elapsed(window) >= 50)
                        {
                            yield return null;
                            ticksSinceYield = 0;
                            window = Stopwatch.GetTimestamp();
                        }
                    }

                    if (test.Scenario == "special" && loose != null && maxLarge == 0)
                    {
                        throw new InvalidOperationException("Special scenario did not reach large layer");
                    }

                    summary.WriteLine(test.Scenario + " repeat=" + test.Repeat + " movers=" + test.Movers + " death=" + test.Death + " algorithm=" + name + " fine=" + test.Cell + " oracle=" + Samples + "/" + Samples + " deaths=" + lifecycle.DeathCount + " respawns=" + lifecycle.RespawnCount + " reindex=" + reindexTotal + " maxLarge=" + maxLarge);
                    foreach (var stat in stats)
                    {
                        summary.WriteLine(stat.Summary() + " | top5=" + stat.TopSummary() + " | bottom5=" + stat.BottomSummary());
                    }

                    raw.Flush();
                    summary.Flush();
                    completed++;
                    File.WriteAllText(status, "RUNNING " + runId + " groups=" + completed + "/" + TotalGroups);
                }
            }
            finally
            {
                raw.Flush();
                summary.Flush();
                File.WriteAllText(status, (completed == TotalGroups ? "PASS " : "FAIL incomplete ") + runId + " groups=" + completed + "/" + TotalGroups);
            }
        }

        private static IActiveAoiCandidate Create(int algorithm, int cell)
        {
            switch (algorithm)
            {
                case 0:
                    return new LinearCandidate();
                case 1:
                    return new GridCandidate();
                case 2:
                    return new HorizonGridCandidate();
                case 3:
                    return new MirrorGridCandidate();
                case 4:
                    return new NetOctreeCandidate();
                case 5:
                    return new UnityOctreeCandidate();
                case 6:
                    return new IncrementalLooseGridCandidate(cell);
                default:
                    throw new ArgumentOutOfRangeException(nameof(algorithm));
            }
        }

        private static void Fill(EntityCatalog entities, Snapshot destination)
        {
            for (int id = 0; id < entities.Count; id++)
            {
                destination.Bodies[id] = entities[id].Bounds;
            }

            entities.CopyActiveMask(destination.Alive);
        }

        private static void ApplySpecial(EntityCatalog entities, int tick)
        {
            // 近边界反复移动、远端大跳与同一代次尺寸在细/粗/大层之间改变。
            int slot = entities.Config.Side * (entities.Config.Side / 2) + entities.Config.Side / 2;
            long identity = entities[slot].EntityId;
            float size = tick < 20 ? .3f : tick < 40 ? 20 : 360;
            if (tick == 59)
            {
                size = .3f;
            }

            float x = tick < 20 ? 112 + Mathf.Sin(tick * .8f) * .4f : tick < 40 ? 180 : 12;
            entities.TrySetSize(slot, identity, size, Mathf.Max(1.2f, size * 2));
            entities.TrySetPosition(slot, identity, new Vector3(x, 0, 100));
        }

        private static Vector2 CenterAt(int tick, bool special)
        {
            if (special)
            {
                return tick < 20 ? new Vector2(100, 100) : tick < 40 ? new Vector2(180, 100) : new Vector2(12, 100);
            }

            return tick < 20 ? new Vector2(100, 100) : tick < 40 ? new Vector2(100 + (tick - 20) * .1f, 100) : new Vector2(102 + Mathf.Sin((tick - 40) * .25f) * .55f, 100);
        }

        private static ulong Trace(List<Change> changes, Vector2 center, bool[] marks, out int unique)
        {
            Array.Clear(marks, 0, marks.Length);
            unique = 0;
            ulong hash = 14695981039346656037ul;
            Mix(ref hash, (uint)BitConverter.SingleToInt32Bits(center.x));
            Mix(ref hash, (uint)BitConverter.SingleToInt32Bits(center.y));
            foreach (Change change in changes)
            {
                if (!marks[change.Slot])
                {
                    marks[change.Slot] = true;
                    unique++;
                }

                Mix(ref hash, (uint)change.Slot);
                Mix(ref hash, (ulong)change.Generation);
                Mix(ref hash, change.Alive ? 1ul : 0ul);
                Mix(ref hash, (uint)BitConverter.SingleToInt32Bits(change.Body.center.x));
                Mix(ref hash, (uint)BitConverter.SingleToInt32Bits(change.Body.center.y));
                Mix(ref hash, (uint)BitConverter.SingleToInt32Bits(change.Body.center.z));
                Mix(ref hash, (uint)BitConverter.SingleToInt32Bits(change.Body.size.x));
                Mix(ref hash, (uint)BitConverter.SingleToInt32Bits(change.Body.size.y));
                Mix(ref hash, (uint)BitConverter.SingleToInt32Bits(change.Body.size.z));
            }

            return hash;
        }

        private static void Mix(ref ulong hash, ulong value) => hash = unchecked((hash ^ value) * 1099511628211ul);
        private static bool Validate(EntityCatalog entities, Bounds volume, Vector2 center, bool[] marks, int[] zones, CapsuleLeases leases, bool[] leaseSlots)
        {
            Array.Clear(leaseSlots, 0, leaseSlots.Length);
            int count = 0;
            var config = entities.Config;
            float inner = config.Inner * config.Inner;
            float buffer = (config.Inner + config.Buffer) * (config.Inner + config.Buffer);
            float activation = config.Activation * config.Activation;
            for (int id = 0; id < entities.Count; id++)
            {
                var entity = entities[id];
                bool alive = entities.IsAlive(id);
                if (marks[id] != (alive && entity.Bounds.Intersects(volume)))
                {
                    return false;
                }

                float dx = entity.Position.x - center.x;
                float dz = entity.Position.z - center.y;
                float distance = dx * dx + dz * dz;
                bool active = alive && distance <= activation;
                int expected = active ? (distance <= inner ? 2 : distance <= buffer ? 1 : 0) : -1;
                int slot = leases.Slot(id);
                if ((slot >= 0) != active || zones[id] != expected)
                {
                    return false;
                }

                if (active)
                {
                    if ((uint)slot >= (uint)leaseSlots.Length || leaseSlots[slot])
                    {
                        return false;
                    }

                    leaseSlots[slot] = true;
                    count++;
                }
            }

            return count == leases.Active.Count;
        }

        private static bool CalibrateGc()
        {
            long before = ReadGc(true);
            var data = new byte[4096];
            long after = ReadGc(true);
            GC.KeepAlive(data);
            return before >= 0 && after - before >= data.Length;
        }

        private static long ReadGc(bool enabled)
        {
            if (!enabled)
            {
                return -1;
            }

            try
            {
                return GC.GetAllocatedBytesForCurrentThread();
            }
            catch (NotSupportedException)
            {
                return -1;
            }
            catch (NotImplementedException)
            {
                return -1;
            }
        }

        private static string Number(double value) => double.IsNaN(value) || double.IsInfinity(value) ? "NA" : value.ToString("G12", CultureInfo.InvariantCulture);
    }
}
#endif
