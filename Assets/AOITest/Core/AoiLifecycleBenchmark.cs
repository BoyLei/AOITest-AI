#if UNITY_EDITOR
using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using UnityEngine;
using Stopwatch = System.Diagnostics.Stopwatch;

namespace AOITest
{
    /// <summary>
    /// 在同一 Unity 编辑器中验证随机死亡、延迟重生及动态索引性能。
    /// 不创建场景、表现对象或修改演示设置，租约使用真实逻辑类。
    /// </summary>
    public static class AoiLifecycleBenchmark
    {
        private const int Warmup = 30;
        private const int Samples = 120;
        private const int Seed = 20261221;
        private const float Step = 1f / 30f;
        private const float DeathRate = .20f;
        private const float MinDelay = .5f;
        private const float MaxDelay = 2f;
        private static readonly string[] metricNames =
        {
            "lifecycle_ms",
            "motion_ms",
            "remove_ms",
            "register_ms",
            "update_ms",
            "index_total_ms",
            "query_ms",
            "mark_ms",
            "classify_ms",
            "lease_ms",
            "core_ms",
            "gc_thread_bytes",
            "alive",
            "removed",
            "respawned",
            "events",
            "candidates",
            "inside",
            "preview",
            "outside",
            "active_leases",
            "rents",
            "returns"
        };
        /// <summary>
        /// 复用两个位置/活性快照，永远不修改已发布给索引的缓冲区。
        /// </summary>
        private sealed class Snapshot
        {
            public readonly Bounds[] Bodies;
            public readonly bool[] Active;
            public Snapshot(int count)
            {
                Bodies = new Bounds[count];
                Active = new bool[count];
            }
        }

        /// <summary>
        /// 运行批处理真实接口及三阶段诊断，输出同一份可重放事件日志。
        /// 枚举器由 Editor 每次更新推进一个采样，不启动新 Editor。
        /// </summary>
        public static IEnumerator Run(string directory)
        {
            Directory.CreateDirectory(directory);
            string runId = DateTime.UtcNow.ToString("yyyyMMddTHHmmssfffZ", CultureInfo.InvariantCulture);
            string status = Path.Combine(directory, "Status.txt");
            File.WriteAllText(status, "RUNNING " + runId);
            using var raw = new StreamWriter(Path.Combine(directory, "Samples.csv"), false, new UTF8Encoding(false));
            using var eventLog = new StreamWriter(Path.Combine(directory, "Events.csv"), false, new UTF8Encoding(false));
            using var summary = new StreamWriter(Path.Combine(directory, "Summary.txt"), false, new UTF8Encoding(false));
            raw.WriteLine("run_id,mode,movers_percent,algorithm,tick,event_hash,oracle," + string.Join(",", metricNames));
            eventLog.WriteLine("run_id,tick,slot,event,old_entity_id,new_entity_id");
            summary.WriteLine("Unity " + Application.unityVersion + "; " + SystemInfo.processorType + "; Editor only, no presentation; seed=" + Seed + "; 17689 slots; dt=" + Number(Step) + "; death hazard=" + Number(DeathRate) + "/s, delay=" + Number(MinDelay) + ".." + Number(MaxDelay) + " s; warmup=" + Warmup + "; samples=" + Samples + "; batch=one index update; staged=remove,register,motion separately (not production cost); " + "core=index+query+mark+classify; lease/lifecycle/motion and oracle separately. GC thread only when calibrated; no frame GC or render timing.");
            bool gcAvailable = CalibrateGc();
            summary.WriteLine("GC_thread counter calibrated: " + gcAvailable);
            int completed = 0;
            var expectedHashes = new ulong[Warmup + Samples];
            try
            {
                foreach (bool staged in new[]
                {
                    false,
                    true
                }

                )
                {
                    foreach (int percent in new[]
                    {
                        0,
                        10,
                        100
                    }

                    )
                    {
                        for (int algorithm = 0; algorithm < 6; algorithm++)
                        {
                            bool captureEvents = completed == 0;
                            string mode = staged ? "staged" : "batch";
                            var config = AoiConfig.Default;
                            var entities = new EntityCatalog(config);
                            var lifecycle = new EntityLifecycle(entities, Seed);
                            var motion = new EntityMotion(entities, new Vector2(100, 100), Seed, percent);
                            var leases = new CapsuleLeases(config);
                            IActiveAoiCandidate candidate = CreateCandidate(algorithm);
                            var current = new Snapshot(entities.Count);
                            var next = new Snapshot(entities.Count);
                            FillSnapshot(entities, current);
                            candidate.Build(current.Bodies, current.Active);
                            var results = new List<int>(entities.Count);
                            var marks = new bool[entities.Count];
                            var leaseSlots = new bool[leases.Capacity];
                            var zones = new int[entities.Count];
                            var priorAlive = new bool[entities.Count];
                            var priorIds = new long[entities.Count];
                            var values = new double[metricNames.Length];
                            var stats = new AoiPerformanceStats[metricNames.Length];
                            for (int i = 0; i < stats.Length; i++)
                            {
                                stats[i] = new AoiPerformanceStats(metricNames[i], Samples);
                            }

                            string name = candidate.Name.Replace(",", " ");
                            for (int tick = -Warmup; tick < Samples; tick++)
                            {
                                for (int id = 0; id < entities.Count; id++)
                                {
                                    priorAlive[id] = entities.IsAlive(id);
                                    priorIds[id] = entities[id].EntityId;
                                }

                                long start = Stopwatch.GetTimestamp();
                                long deathBefore = lifecycle.DeathCount;
                                long respawnBefore = lifecycle.RespawnCount;
                                lifecycle.Advance(Step, DeathRate, MinDelay, MaxDelay);
                                double lifecycleMs = AoiDemo.Elapsed(start);
                                int deaths = checked((int)(lifecycle.DeathCount - deathBefore));
                                int respawns = checked((int)(lifecycle.RespawnCount - respawnBefore));
                                ulong hash = HashEvents(entities, priorAlive, priorIds, tick, runId, captureEvents ? eventLog : null, out int deathEvents, out int respawnEvents);
                                if (deathEvents != deaths || respawnEvents != respawns || (captureEvents ? false : expectedHashes[tick + Warmup] != hash))
                                {
                                    throw new InvalidOperationException("Lifecycle event divergence at tick " + tick);
                                }

                                if (captureEvents)
                                {
                                    expectedHashes[tick + Warmup] = hash;
                                }

                                double removeMs = double.NaN;
                                double registerMs = double.NaN;
                                double updateMs = 0;
                                long indexGc = ReadGc(gcAvailable);
                                if (staged)
                                {
                                    removeMs = 0;
                                    registerMs = 0;
                                    if (deaths != 0)
                                    {
                                        Array.Copy(current.Bodies, next.Bodies, entities.Count);
                                        for (int id = 0; id < entities.Count; id++)
                                        {
                                            next.Active[id] = current.Active[id] && entities.IsAlive(id);
                                        }

                                        start = Stopwatch.GetTimestamp();
                                        Publish(candidate, ref current, ref next);
                                        removeMs = AoiDemo.Elapsed(start);
                                    }

                                    if (respawns != 0)
                                    {
                                        FillSnapshot(entities, next);
                                        start = Stopwatch.GetTimestamp();
                                        Publish(candidate, ref current, ref next);
                                        registerMs = AoiDemo.Elapsed(start);
                                    }
                                }

                                start = Stopwatch.GetTimestamp();
                                motion.Advance(Step, next.Bodies);
                                entities.CopyActiveMask(next.Active);
                                double motionMs = AoiDemo.Elapsed(start);
                                if (!staged || percent != 0)
                                {
                                    start = Stopwatch.GetTimestamp();
                                    Publish(candidate, ref current, ref next);
                                    updateMs = AoiDemo.Elapsed(start);
                                }

                                double indexTotal = updateMs + (staged ? removeMs + registerMs : 0);
                                Vector2 center = CenterAt(tick);
                                float radius = config.Inner + config.Buffer;
                                var volume = new Bounds(new Vector3(center.x, config.Height * .5f, center.y), new Vector3(2 * radius, config.Height + .01f, 2 * radius));
                                start = Stopwatch.GetTimestamp();
                                candidate.Query(volume, results);
                                double queryMs = AoiDemo.Elapsed(start);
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

                                double markMs = AoiDemo.Elapsed(start);
                                start = Stopwatch.GetTimestamp();
                                leases.MoveDynamic(center, entities);
                                double leaseMs = AoiDemo.Elapsed(start);
                                start = Stopwatch.GetTimestamp();
                                Array.Fill(zones, -1);
                                int inside = 0;
                                int preview = 0;
                                foreach (int id in leases.Active)
                                {
                                    Vector3 position = entities[id].Position;
                                    int zone = marks[id] ? SelectedAoi.ZoneAt(new Vector2(position.x, position.z), center, false, config) : 0;
                                    zones[id] = zone;
                                    if (zone == 2)
                                    {
                                        inside++;
                                    }
                                    else if (zone == 1)
                                    {
                                        preview++;
                                    }
                                }

                                double classifyMs = AoiDemo.Elapsed(start);
                                long gcAfter = ReadGc(gcAvailable);
                                if (!unique || !Validate(entities, current, volume, center, marks, zones, leases, leaseSlots))
                                {
                                    throw new InvalidOperationException(name + " " + mode + " oracle failed at " + tick);
                                }

                                if (tick >= 0)
                                {
                                    values[0] = lifecycleMs;
                                    values[1] = motionMs;
                                    values[2] = removeMs;
                                    values[3] = registerMs;
                                    values[4] = updateMs;
                                    values[5] = indexTotal;
                                    values[6] = queryMs;
                                    values[7] = markMs;
                                    values[8] = classifyMs;
                                    values[9] = leaseMs;
                                    values[10] = indexTotal + queryMs + markMs + classifyMs;
                                    values[11] = indexGc >= 0 && gcAfter >= indexGc ? gcAfter - indexGc : double.NaN;
                                    values[12] = entities.AliveCount;
                                    values[13] = deaths;
                                    values[14] = respawns;
                                    values[15] = deaths + respawns;
                                    values[16] = results.Count;
                                    values[17] = inside;
                                    values[18] = preview;
                                    values[19] = leases.Active.Count - inside - preview;
                                    values[20] = leases.Active.Count;
                                    values[21] = leases.AcquiredIds.Count;
                                    values[22] = leases.ReleasedIds.Count;
                                    raw.Write(runId + "," + mode + "," + percent + "," + name + "," + tick + "," + hash.ToString("X16", CultureInfo.InvariantCulture) + ",PASS");
                                    for (int metric = 0; metric < values.Length; metric++)
                                    {
                                        stats[metric].Add(values[metric], tick);
                                        raw.Write("," + Number(values[metric]));
                                    }

                                    raw.WriteLine();
                                }

                                yield return null;
                            }

                            summary.WriteLine(mode + " " + percent + "% " + name + " oracle=" + Samples + "/" + Samples + "; deaths_total=" + lifecycle.DeathCount + "; respawns_total=" + lifecycle.RespawnCount);
                            foreach (var stat in stats)
                            {
                                summary.WriteLine(stat.Summary() + " | top5=" + stat.TopSummary() + " | bottom5=" + stat.BottomSummary());
                            }

                            raw.Flush();
                            eventLog.Flush();
                            summary.Flush();
                            completed++;
                            File.WriteAllText(status, "RUNNING " + runId + " groups=" + completed + "/36");
                        }
                    }
                }
            }
            finally
            {
                summary.Flush();
                raw.Flush();
                eventLog.Flush();
                File.WriteAllText(status, (completed == 36 ? "PASS " : "FAIL incomplete ") + runId + " groups=" + completed + "/36");
            }
        }

        private static IActiveAoiCandidate CreateCandidate(int algorithm)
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
                default:
                    throw new ArgumentOutOfRangeException(nameof(algorithm));
            }
        }

        private static void FillSnapshot(EntityCatalog entities, Snapshot destination)
        {
            for (int id = 0; id < entities.Count; id++)
            {
                destination.Bodies[id] = entities[id].Bounds;
            }

            entities.CopyActiveMask(destination.Active);
        }

        private static void Publish(IActiveAoiCandidate candidate, ref Snapshot current, ref Snapshot next)
        {
            candidate.Update(next.Bodies, next.Active);
            var old = current;
            current = next;
            next = old;
        }

        private static ulong HashEvents(EntityCatalog entities, bool[] priorAlive, long[] priorIds, int tick, string runId, StreamWriter output, out int deaths, out int respawns)
        {
            ulong hash = 14695981039346656037ul;
            deaths = 0;
            respawns = 0;
            for (int id = 0; id < entities.Count; id++)
            {
                bool alive = entities.IsAlive(id);
                long newId = entities[id].EntityId;
                if (alive == priorAlive[id])
                {
                    if (newId != priorIds[id])
                    {
                        throw new InvalidOperationException("Identity changed without a lifecycle event");
                    }

                    continue;
                }

                if (alive)
                {
                    if (newId == priorIds[id])
                    {
                        throw new InvalidOperationException("Rebirth reused a dead entity identity");
                    }

                    respawns++;
                }
                else
                {
                    deaths++;
                }

                unchecked
                {
                    hash = (hash ^ (uint)id) * 1099511628211ul;
                    hash = (hash ^ (ulong)priorIds[id]) * 1099511628211ul;
                    hash = (hash ^ (ulong)newId) * 1099511628211ul;
                    hash = (hash ^ (alive ? 1ul : 0ul)) * 1099511628211ul;
                }

                output?.WriteLine(runId + "," + tick + "," + id + "," + (alive ? "respawn" : "death") + "," + priorIds[id] + "," + newId);
            }

            return hash;
        }

        private static Vector2 CenterAt(int tick)
        {
            if (tick < 40)
            {
                return new Vector2(100, 100);
            }

            if (tick < 80)
            {
                return new Vector2(100 + (tick - 40) * .075f, 100);
            }

            return new Vector2(103 + Mathf.Sin((tick - 80) * .25f) * .55f, 100);
        }

        private static bool Validate(EntityCatalog entities, Snapshot snapshot, Bounds volume, Vector2 center, bool[] marks, int[] zones, CapsuleLeases leases, bool[] leaseSlots)
        {
            Array.Clear(leaseSlots, 0, leaseSlots.Length);
            int expectedLeases = 0;
            int aliveCount = 0;
            var config = entities.Config;
            float innerSquared = config.Inner * config.Inner;
            float bufferSquared = (config.Inner + config.Buffer) * (config.Inner + config.Buffer);
            float activationSquared = config.Activation * config.Activation;
            for (int id = 0; id < entities.Count; id++)
            {
                bool alive = entities.IsAlive(id);
                aliveCount += alive ? 1 : 0;
                if (snapshot.Active[id] != alive || (alive && snapshot.Bodies[id] != entities[id].Bounds) || marks[id] != (alive && entities[id].Bounds.Intersects(volume)))
                {
                    return false;
                }

                var position = entities[id].Position;
                float dx = position.x - center.x;
                float dz = position.z - center.y;
                float distance = dx * dx + dz * dz;
                bool expectedLease = alive && distance <= activationSquared;
                int expectedZone = expectedLease ? (distance <= innerSquared ? 2 : distance <= bufferSquared ? 1 : 0) : -1;
                int slot = leases.Slot(id);
                if ((slot >= 0) != expectedLease || zones[id] != expectedZone)
                {
                    return false;
                }

                if (expectedLease)
                {
                    if ((uint)slot >= (uint)leaseSlots.Length || leaseSlots[slot])
                    {
                        return false;
                    }

                    leaseSlots[slot] = true;
                    expectedLeases++;
                }
            }

            return expectedLeases == leases.Active.Count && aliveCount == entities.AliveCount;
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

        private static string Number(double value)
        {
            return double.IsNaN(value) || double.IsInfinity(value) ? "NA" : value.ToString("G12", CultureInfo.InvariantCulture);
        }
    }
}
#endif
