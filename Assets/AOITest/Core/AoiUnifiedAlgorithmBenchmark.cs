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
    /// 用同一真实Unity相机、逻辑实体轨迹与精确输出契约比较六个既有适配器、003和004.2。
    /// 统一三态为真实Body与视锥/外扩包络相交，而非各库私有粗格语义；不包含租约和表现。
    /// </summary>
    public static class AoiUnifiedAlgorithmBenchmark
    {
        private const int Repeats = 3;
        private const int Routes = 8;
        private const int Scenarios = 7;
        private const int Groups = Repeats * Routes * Scenarios;
        private static readonly CultureInfo invariant = CultureInfo.InvariantCulture;
        /// <summary>每个条件独立的目录及可复用双缓冲快照；仅真实变化时提交旧库索引。</summary>
        private sealed class Fixture : IDisposable
        {
            internal readonly EntityCatalog Entities = new EntityCatalog(AoiConfig.Default);
            internal readonly Camera Camera;
            internal readonly GameObject Root;
            internal readonly SelectedAoi EventAoi;
            internal readonly CameraBucketInterest Interest;
            internal readonly AoiGridObserver History;
            private readonly IActiveAoiCandidate snapshotCandidate;
            private Bounds[] bodies, nextBodies;
            private bool[] alive, nextAlive;
            private readonly int route;
            private readonly int[] states, expected;
            private readonly List<int> raw = new List<int>();
            private readonly HashSet<int> unique = new HashSet<int>();
            private readonly List<int> previous = new List<int>();
            private readonly Plane[] planes = new Plane[6];
            private readonly CameraBucketInterest geometry;
            private Bounds inner, outer;
            private bool hasVolume;
            private bool first = true;
            private int priorX, priorZ, priorYaw;
            private float minY = 0, maxY = 1.2f;
            internal string Name { get; }

            internal int Accepted, Rejected, CandidateCount, ZoneChanges, Inside, Preview;
            internal bool ObserverEvaluated;
            internal bool Changed;
            internal Fixture(int route)
            {
                this.route = route;
                Root = new GameObject("AOI unified benchmark temporary")
                {
                    hideFlags = HideFlags.HideAndDontSave
                };
                Camera = Root.AddComponent<Camera>();
                Camera.enabled = false;
                Camera.fieldOfView = 60;
                Camera.aspect = 16f / 9f;
                Camera.nearClipPlane = .1f;
                Camera.farClipPlane = 180;
                geometry = new CameraBucketInterest(Entities);
                states = new int[Entities.Count];
                expected = new int[Entities.Count];
                if (route < 6)
                {
                    snapshotCandidate = CreateSnapshot(route);
                    Name = snapshotCandidate.Name.Replace(",", " ");
                    bodies = Entities.BuildIndexBounds();
                    nextBodies = new Bounds[Entities.Count];
                    alive = Entities.BuildActiveMask();
                    nextAlive = new bool[Entities.Count];
                    snapshotCandidate.Build(bodies, alive);
                }
                else
                {
                    Name = route == 6 ? "003-camera-buckets" : "004.2-history";
                    EventAoi = new SelectedAoi(Entities, Entities.BuildIndexBounds(), 6, true, 8);
                    Interest = new CameraBucketInterest(Entities);
                    if (route == 7)
                    {
                        History = EventAoi.CreateObserverHistory();
                    }
                }
            }

            // 既有Vendor候选的注册通过RuntimeInitializeOnLoadMethod在PlayMode运行；EditMode显式采用旧基准相同构造函数。
            private static IActiveAoiCandidate CreateSnapshot(int algorithm)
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

            internal AoiMembershipFrame Apply(IReadOnlyList<ObserverBenchmarkTrace.Mutation> events)
            {
                long revision = Entities.Revision;
                Accepted = Rejected = 0;
                if (route == 7)
                {
                    EventAoi.BeginObserverHistory(true);
                }

                foreach (var mutation in events)
                {
                    bool applied;
                    switch (mutation.Kind)
                    {
                        case 1:
                            applied = Entities.TrySetPosition(mutation.Slot, mutation.Generation, new Vector3(mutation.X / 1000f, 0, mutation.Z / 1000f));
                            break;
                        case 2:
                            applied = Entities.TryDespawn(mutation.Slot, mutation.Generation);
                            break;
                        case 3:
                            applied = Entities.TryRespawn(mutation.Slot);
                            if (applied && Entities[mutation.Slot].EntityId != mutation.Generation)
                            {
                                throw new InvalidOperationException("Trace generation mismatch");
                            }

                            break;
                        case 4:
                            applied = Entities.TrySetSize(mutation.Slot, mutation.Generation, mutation.Radius / 1000f, mutation.Height / 1000f);
                            break;
                        default:
                            throw new InvalidOperationException("Unknown mutation");
                    }

                    if (applied)
                    {
                        Accepted++;
                        if (Entities.IsAlive(mutation.Slot))
                        {
                            Bounds bounds = Entities[mutation.Slot].Bounds;
                            minY = Mathf.Min(minY, bounds.min.y);
                            maxY = Mathf.Max(maxY, bounds.max.y);
                        }
                    }
                    else
                    {
                        Rejected++;
                    }
                }

                Changed = Entities.Revision != revision;
                if (route >= 6)
                {
                    EventAoi.FlushEvents();
                    return route == 7 ? EventAoi.SealObserverHistory() : null;
                }

                if (Changed)
                {
                    // 旧库使用双buffer，当前已发布数组保持稳定；完整复制成本纳入时间。
                    for (int id = 0; id < Entities.Count; id++)
                    {
                        nextBodies[id] = Entities[id].Bounds;
                    }

                    Entities.CopyActiveMask(nextAlive);
                    snapshotCandidate.Update(nextBodies, nextAlive);
                    Bounds[] oldBodies = bodies;
                    bodies = nextBodies;
                    nextBodies = oldBodies;
                    bool[] oldAlive = alive;
                    alive = nextAlive;
                    nextAlive = oldAlive;
                }

                return null;
            }

            internal void Evaluate(ObserverBenchmarkTrace.Frame input, AoiMembershipFrame frame)
            {
                bool cameraChanged = first || priorX != input.X || priorZ != input.Z || priorYaw != input.Yaw;
                if (cameraChanged)
                {
                    Camera.transform.rotation = Quaternion.Euler(40, input.Yaw / 1000f, 0);
                    Camera.transform.position = new Vector3(input.X / 1000f, 0, input.Z / 1000f) - Camera.transform.forward * (20f / Mathf.Sin(40 * Mathf.Deg2Rad));
                }

                priorX = input.X;
                priorZ = input.Z;
                priorYaw = input.Yaw;
                bool recompute = cameraChanged || Changed;
                ObserverEvaluated = route == 7 || recompute;
                ZoneChanges = 0;
                if (route == 7)
                {
                    // 实际004.2保持版本连续；即使静止期不需要重新做规范化，其观察器仍推进。
                    Interest.EvaluateIncremental(Camera, EventAoi, 2, Entities.Count, History, frame, true);
                }
                else if (route == 6 && recompute)
                {
                    Interest.Evaluate(Camera, EventAoi, 2, Entities.Count);
                    Interest.RefreshExact(Camera);
                }

                if (recompute)
                {
                    GeometryUtility.CalculateFrustumPlanes(Camera, planes);
                    hasVolume = geometry.TryViewVolume(Camera, minY, maxY, out inner);
                    outer = inner;
                    if (hasVolume)
                    {
                        outer.Expand(new Vector3(4, 0, 4));
                    }

                    unique.Clear();
                    raw.Clear();
                    if (hasVolume)
                    {
                        if (route < 6)
                        {
                            snapshotCandidate.Query(outer, raw);
                            unique.UnionWith(raw);
                        }
                        else
                        {
                            unique.UnionWith(Interest.Inside);
                            unique.UnionWith(Interest.Preview);
                        }
                    }

                    CandidateCount = unique.Count;
                    foreach (int id in previous)
                    {
                        if (!unique.Contains(id) && states[id] != 0)
                        {
                            states[id] = 0;
                            ZoneChanges++;
                        }
                    }

                    previous.Clear();
                    Inside = Preview = 0;
                    foreach (int id in unique)
                    {
                        if ((uint)id >= (uint)Entities.Count || !Entities.IsAlive(id))
                        {
                            throw new InvalidOperationException("Invalid candidate id " + id);
                        }

                        Bounds body = Entities[id].Bounds;
                        bool hit = inner.Intersects(body) && (route >= 6 ? Interest.IsVisible(id, true) : GeometryUtility.TestPlanesAABB(planes, body));
                        int next = hit ? 2 : outer.Intersects(body) ? 1 : 0;
                        if (states[id] != next)
                        {
                            states[id] = next;
                            ZoneChanges++;
                        }

                        if (next != 0)
                        {
                            previous.Add(id);
                        }

                        Inside += next == 2 ? 1 : 0;
                        Preview += next == 1 ? 1 : 0;
                    }
                }

                first = false;
            }

            internal ulong Verify()
            {
                // 独立全量Body真值只在计时外执行，三态精确定义在全部八条路线一致。
                ulong hash = 14695981039346656037UL;
                int inside = 0, preview = 0;
                for (int id = 0; id < Entities.Count; id++)
                {
                    int zone = 0;
                    if (hasVolume && Entities.IsAlive(id))
                    {
                        Bounds body = Entities[id].Bounds;
                        if (inner.Intersects(body) && GeometryUtility.TestPlanesAABB(planes, body))
                        {
                            zone = 2;
                        }
                        else if (outer.Intersects(body))
                        {
                            zone = 1;
                        }
                    }

                    expected[id] = zone;
                    if (states[id] != expected[id])
                    {
                        throw new InvalidOperationException("Canonical AOI zone mismatch route=" + Name + " id=" + id + " expected=" + zone + " actual=" + states[id]);
                    }

                    inside += zone == 2 ? 1 : 0;
                    preview += zone == 1 ? 1 : 0;
                    Mix(ref hash, id);
                    Mix(ref hash, Entities[id].EntityId);
                    Mix(ref hash, zone);
                }

                if (Inside != inside || Preview != preview)
                {
                    throw new InvalidOperationException("Canonical zone count mismatch");
                }

                return hash;
            }

            public void Dispose()
            {
                EventAoi?.DetachEvents();
                UnityEngine.Object.DestroyImmediate(Root);
            }
        }

        /// <summary>
        /// 按实际Unity几何API在EditMode串行测量，不使Game视图/原场景进入PlayMode。
        /// 每组统一Warmup与120样本，轮换顺序，所有结果必须逐槽通过真值。
        /// </summary>
        public static IEnumerator Run(string directory)
        {
            if (Application.isPlaying)
            {
                throw new InvalidOperationException("Unified index comparison expects EditMode");
            }

            // 上次构造失败可能留下仅本测试拥有的HideAndDontSave相机；清理其精确标识，不碰用户节点。
            foreach (GameObject item in Resources.FindObjectsOfTypeAll<GameObject>())
            {
                if (item && item.name == "AOI unified benchmark temporary" && item.hideFlags == HideFlags.HideAndDontSave && item.scene.path == UnityEngine.SceneManagement.SceneManager.GetActiveScene().path)
                {
                    UnityEngine.Object.DestroyImmediate(item);
                }
            }

            Directory.CreateDirectory(directory);
            string status = Path.Combine(directory, "Status.txt");
            File.WriteAllText(status, "RUNNING 0/" + Groups);
            bool gcSupported = CalibrateGc();
            File.WriteAllText(Path.Combine(directory, "Metadata.txt"), "Unity " + Application.unityVersion + " / " + SystemInfo.graphicsDeviceType + "\nEditMode real Camera/GeometryUtility/Bounds; 6 active-mask adapters + 003 + 004.2. Common exact canonical zones, real snapshot/queue/flush/observer/classification, no leases or renderer. GC calibrated=" + gcSupported);
            using var writer = new StreamWriter(Path.Combine(directory, "Samples.csv"));
            writer.WriteLine("scenario,repeat,route,algorithm,tick,trace_hash,state_hash,accepted,rejected,alive,candidates,inside,preview,outside,zone_changes,observer_evaluated,event_index_ms,observer_canonicalize_ms,e2e_ms,gc_thread_bytes,oracle");
            int groups = 0;
            for (int repeat = 0; repeat < Repeats; repeat++)
            {
                for (int scenario = 1; scenario <= Scenarios; scenario++)
                {
                    var stateHashes = new ulong[ObserverBenchmarkTrace.Samples];
                    var traceHashes = new ulong[ObserverBenchmarkTrace.Samples];
                    for (int order = 0; order < Routes; order++)
                    {
                        int route = (order + repeat * 3) % Routes;
                        using (var fixture = new Fixture(route))
                        {
                            var trace = new ObserverBenchmarkTrace(scenario, (uint)(72943 + repeat * 101));
                            for (int tick = 0; tick < ObserverBenchmarkTrace.Warmup + ObserverBenchmarkTrace.Samples; tick++)
                            {
                                var input = trace.Advance(tick);
                                long before = ReadGc(gcSupported);
                                long start = Stopwatch.GetTimestamp();
                                AoiMembershipFrame frame = fixture.Apply(input.Mutations);
                                long index = Stopwatch.GetTimestamp();
                                fixture.Evaluate(input, frame);
                                long finish = Stopwatch.GetTimestamp();
                                long after = ReadGc(gcSupported);
                                ulong stateHash = fixture.Verify();
                                if (tick >= ObserverBenchmarkTrace.Warmup)
                                {
                                    int i = tick - ObserverBenchmarkTrace.Warmup;
                                    if (order == 0)
                                    {
                                        stateHashes[i] = stateHash;
                                        traceHashes[i] = input.Hash;
                                    }
                                    else if (stateHashes[i] != stateHash || traceHashes[i] != input.Hash)
                                    {
                                        throw new InvalidOperationException("Unified state/trace mismatch route=" + route + " tick=" + tick);
                                    }

                                    writer.WriteLine(string.Join(",", scenario, repeat, route, fixture.Name, tick, input.Hash.ToString("X16"), stateHash.ToString("X16"), fixture.Accepted, fixture.Rejected, fixture.Entities.AliveCount, fixture.CandidateCount, fixture.Inside, fixture.Preview, fixture.Entities.AliveCount - fixture.Inside - fixture.Preview, fixture.ZoneChanges, fixture.ObserverEvaluated ? 1 : 0, Number(Ms(start, index)), Number(Ms(index, finish)), Number(Ms(start, finish)), before >= 0 && after >= before ? (after - before).ToString(invariant) : "NA", "PASS"));
                                }

                                if (tick % 4 == 3)
                                {
                                    yield return null;
                                }
                            }
                        }

                        groups++;
                        writer.Flush();
                        File.WriteAllText(status, "RUNNING " + groups + "/" + Groups);
                        yield return null;
                    }
                }
            }

            writer.Flush();
            File.WriteAllText(status, (groups == Groups ? "PASS " : "FAIL ") + groups + "/" + Groups);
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
            catch (NotImplementedException)
            {
                return -1;
            }
            catch (NotSupportedException)
            {
                return -1;
            }
        }

        private static bool CalibrateGc()
        {
            long before = ReadGc(true);
            var data = new byte[4096];
            long after = ReadGc(true);
            GC.KeepAlive(data);
            return before >= 0 && after - before >= data.Length;
        }

        private static double Ms(long a, long b) => (b - a) * 1000.0 / Stopwatch.Frequency;
        private static string Number(double value) => value.ToString("G12", invariant);
        private static void Mix(ref ulong hash, long value) => hash = unchecked((hash ^ (ulong)value) * 1099511628211UL);
    }
}
#endif
