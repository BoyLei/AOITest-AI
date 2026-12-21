#if UNITY_EDITOR
using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Reflection;
using UnityEngine;
using Stopwatch = System.Diagnostics.Stopwatch;

namespace AOITest
{
    /// <summary>
    /// 在唯一既有真实 Unity PlayMode 对比003/004.2生产索引、观察、租约和表现发布，固定逻辑时钟。
    /// 不读游戏输入或移动原相机，不把离屏未渲染视图等同实际GPU耗时。
    /// </summary>
    public static class AoiObserverRuntimeBenchmark
    {
        private const int Capacity = 4096;
        private const int CreateBudget = 128;
        private const int PrewarmBudget = 32;
        private const int CacheLimit = 256;
        private const int Preroll = 48;
        private const int RepeatCount = 3;
        private const int TotalGroups = 8 * 2 * 2 * RepeatCount;
        private static readonly CultureInfo invariant = CultureInfo.InvariantCulture;
        /// <summary>单次运行的被测对象，确保每组独立目录、索引、观察历史、租约及真实Unity表现。</summary>
        private sealed class Fixture : IDisposable
        {
            internal readonly EntityCatalog Entities;
            internal readonly SelectedAoi Aoi;
            internal readonly Camera MainCamera, RemoteCamera;
            internal readonly CameraBucketInterest Main, Remote;
            internal readonly AoiGridObserver MainHistory, RemoteHistory;
            internal readonly CapsuleLeases Leases;
            internal readonly AoiPresentation Presentation;
            internal readonly int[] Zones;
            internal readonly Plane[] MainPlanes = new Plane[6], RemotePlanes = new Plane[6];
            internal readonly GameObject Root;
            internal bool RemoteActive;
            internal bool NewMode;
            internal bool Precise;
            internal int Accepted, Rejected;
            internal bool IndexChanged;
            private readonly List<int> referenceInner = new List<int>(), referenceOuter = new List<int>(), referenceRemoteInner = new List<int>(), referenceRemoteOuter = new List<int>();
            private readonly HashSet<int> referenceInnerSet = new HashSet<int>(), referenceOuterSet = new HashSet<int>(), referenceRemoteInnerSet = new HashSet<int>(), referenceRemoteOuterSet = new HashSet<int>();
            internal int LastPlaneTests, LastBucketScans, LastMemberVisits, LastRetainedDeltas, LastExactTests;
            internal bool LastDispatch, LastObserverEvaluation;
            internal int LastRents, LastReturns, LastAuthorized;
            internal Fixture(bool newMode, bool precise)
            {
                NewMode = newMode;
                Precise = precise;
                Root = new GameObject("AOI observer benchmark temporary");
                MainCamera = CreateCamera(Root.transform, "Main offscreen camera");
                RemoteCamera = CreateCamera(Root.transform, "Preview observer camera");
                Entities = new EntityCatalog(AoiConfig.Default);
                Aoi = new SelectedAoi(Entities, Entities.BuildIndexBounds(), 6, true, 8);
                Main = new CameraBucketInterest(Entities);
                Remote = new CameraBucketInterest(Entities);
                if (newMode)
                {
                    MainHistory = Aoi.CreateObserverHistory();
                    RemoteHistory = Aoi.CreateObserverHistory();
                }

                Leases = new CapsuleLeases(Entities.Config, Capacity);
                Presentation = new AoiPresentation(Root.transform, Shader.Find("AOITest/CapsuleColor"), Entities, MainCamera, Capacity);
                if (!Presentation.Select(0))
                {
                    throw new InvalidOperationException("GameObject renderer unavailable: " + Presentation.RendererError);
                }

                Zones = new int[Entities.Count];
                Array.Fill(Zones, -1);
            }

            private static Camera CreateCamera(Transform parent, string name)
            {
                var camera = new GameObject(name).AddComponent<Camera>();
                camera.transform.SetParent(parent, false);
                camera.enabled = false;
                camera.fieldOfView = 60;
                camera.aspect = 16f / 9f;
                camera.nearClipPlane = .1f;
                camera.farClipPlane = 180;
                camera.allowHDR = false;
                camera.allowMSAA = false;
                return camera;
            }

            internal void Pose(int x, int z, int yaw, bool preview)
            {
                SetPose(MainCamera, x / 1000f, z / 1000f, yaw / 1000f);
                if (preview)
                {
                    SetPose(RemoteCamera, 165, 165, 0);
                }
                else
                {
                    // 关闭观察者时真实相机无可见高度带；不凭零margin伪装成关闭整个观察者。
                    RemoteCamera.transform.position = new Vector3(165, 10000, 165);
                    RemoteCamera.transform.rotation = Quaternion.Euler(-90, 0, 0);
                }
            }

            private static void SetPose(Camera camera, float x, float z, float yaw)
            {
                camera.transform.rotation = Quaternion.Euler(40, yaw, 0);
                camera.transform.position = new Vector3(x, 0, z) - camera.transform.forward * (20 / Mathf.Sin(40 * Mathf.Deg2Rad));
            }

            internal AoiMembershipFrame Apply(IReadOnlyList<ObserverBenchmarkTrace.Mutation> mutations)
            {
                Accepted = Rejected = 0;
                if (NewMode)
                {
                    // 粗模式不跟踪全球BodyDirty；精确模式跟踪，保持无相机变化时的缓存收益。
                    Aoi.BeginObserverHistory(Precise);
                }

                foreach (var mutation in mutations)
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
                            throw new InvalidOperationException("Unknown trace mutation");
                    }

                    if (applied)
                    {
                        Accepted++;
                    }
                    else
                    {
                        Rejected++;
                    }
                }

                IndexChanged = Aoi.FlushEvents();
                return NewMode ? Aoi.SealObserverHistory() : null;
            }

            internal void Evaluate(AoiMembershipFrame frame, bool preview, bool changed, bool initial)
            {
                LastPlaneTests = LastBucketScans = LastMemberVisits = LastRetainedDeltas = LastExactTests = 0;
                bool observerDirty = initial || changed || Main.CameraChanged(MainCamera);
                LastObserverEvaluation = NewMode || observerDirty;
                LastDispatch = observerDirty || Leases.PendingInside > 0 || Leases.RetainedOutside > 0 || Main.PrefetchedCount > CacheLimit || (Main.WaitingPreviewCount > 0 && Main.PrefetchedCount < CacheLimit);
                if (NewMode)
                {
                    Main.EvaluateIncremental(MainCamera, Aoi, 2, Leases.Capacity, MainHistory, frame, Precise);
                    if (preview || RemoteActive)
                    {
                        Remote.EvaluateIncremental(RemoteCamera, Aoi, 2, Leases.Capacity, RemoteHistory, frame, Precise);
                    }

                    LastDispatch |= MainHistory.History.ZoneChanges.Count > 0 || MainHistory.History.VisibilityChanges.Count > 0;
                    LastBucketScans = MainHistory.History.BucketScans + (preview || RemoteActive ? RemoteHistory.History.BucketScans : 0);
                    LastMemberVisits = MainHistory.History.BucketMemberVisits + (preview || RemoteActive ? RemoteHistory.History.BucketMemberVisits : 0);
                    LastRetainedDeltas = MainHistory.History.RetainedDeltaVisits + (preview || RemoteActive ? RemoteHistory.History.RetainedDeltaVisits : 0);
                    LastExactTests = MainHistory.History.ExactTests + (preview || RemoteActive ? RemoteHistory.History.ExactTests : 0);
                }
                else
                {
                    if (observerDirty)
                    {
                        Main.Evaluate(MainCamera, Aoi, 2, Leases.Capacity);
                    }

                    if (LastDispatch && Precise && !Main.ExactReady)
                    {
                        Main.RefreshExact(MainCamera);
                        LastPlaneTests += Main.LastPlaneTests;
                    }

                    if ((preview || RemoteActive) && (changed || Remote.CameraChanged(RemoteCamera) || initial))
                    {
                        Remote.Evaluate(RemoteCamera, Aoi, 2, Leases.Capacity);
                        if (Precise)
                        {
                            Remote.RefreshExact(RemoteCamera);
                        }

                        LastPlaneTests += Remote.LastPlaneTests;
                    }
                }

                if (!preview && RemoteActive && (Remote.Inside.Count != 0 || Remote.Preview.Count != 0))
                {
                    throw new InvalidOperationException("Closed remote observation retained zones");
                }

                RemoteActive = preview;
            }

            internal void LeaseAndPublish(float now, int x, int z, bool changed)
            {
                LastRents = LastReturns = 0;
                if (LastDispatch)
                {
                    Main.Prewarm(PrewarmBudget, CacheLimit);
                    if (Leases.MoveInterest(Main, Entities, now, 2f, CreateBudget))
                    {
                        Presentation.ApplyLeases(Leases);
                    }

                    LastRents = Leases.AcquiredIds.Count;
                    LastReturns = Leases.ReleasedIds.Count;
                    LastAuthorized = 0;
                    foreach (int id in Leases.Active)
                    {
                        bool visible = Main.IsVisible(id, Precise);
                        Zones[id] = visible ? 2 : -1;
                        LastAuthorized += visible ? 1 : 0;
                    }

                    Presentation.PublishCameraBuckets(new Vector2(x / 1000f, z / 1000f), Leases, Zones, changed);
                }
            }

            internal ulong Validate(bool preview)
            {
                if (Leases.Active.Count > Capacity || LastRents > CreateBudget || Main.PrefetchedCount > CacheLimit)
                {
                    throw new InvalidOperationException("Resource budget exceeded");
                }

                GeometryUtility.CalculateFrustumPlanes(MainCamera, MainPlanes);
                if (preview)
                {
                    GeometryUtility.CalculateFrustumPlanes(RemoteCamera, RemotePlanes);
                }

                // 真值来自同一已发布索引的独立全量粗查询；阶段计时外执行，比较真实Body视锥。
                referenceInner.Clear();
                referenceOuter.Clear();
                referenceInnerSet.Clear();
                referenceOuterSet.Clear();
                referenceRemoteInner.Clear();
                referenceRemoteOuter.Clear();
                referenceRemoteInnerSet.Clear();
                referenceRemoteOuterSet.Clear();
                QueryReference(MainCamera, Main, referenceInner, referenceOuter, referenceInnerSet, referenceOuterSet);
                if (preview)
                {
                    QueryReference(RemoteCamera, Remote, referenceRemoteInner, referenceRemoteOuter, referenceRemoteInnerSet, referenceRemoteOuterSet);
                }

                ulong hash = 14695981039346656037UL;
                int authorized = 0;
                for (int id = 0; id < Entities.Count; id++)
                {
                    var entity = Entities[id];
                    bool alive = Entities.IsAlive(id);
                    int mainZone = alive && referenceInnerSet.Contains(id) ? 2 : alive && referenceOuterSet.Contains(id) ? 1 : 0;
                    int remoteZone = alive && referenceRemoteInnerSet.Contains(id) ? 2 : alive && referenceRemoteOuterSet.Contains(id) ? 1 : 0;
                    bool mainVisible = mainZone == 2 && (!Precise || GeometryUtility.TestPlanesAABB(MainPlanes, entity.Bounds));
                    bool remoteVisible = remoteZone == 2 && (!Precise || GeometryUtility.TestPlanesAABB(RemotePlanes, entity.Bounds));
                    if (Main.Zone(id) != mainZone || Main.IsVisible(id, Precise) != mainVisible || (preview && (Remote.Zone(id) != remoteZone || Remote.IsVisible(id, Precise) != remoteVisible)))
                    {
                        throw new InvalidOperationException("Observer oracle mismatch slot=" + id + " entity=" + entity.EntityId);
                    }

                    if (Leases.Slot(id) >= 0)
                    {
                        if (!alive || (Zones[id] == 2) != mainVisible)
                        {
                            throw new InvalidOperationException("Lease visibility/death invariant mismatch slot=" + id);
                        }

                        authorized += mainVisible ? 1 : 0;
                    }

                    Mix(ref hash, id);
                    Mix(ref hash, entity.EntityId);
                    Mix(ref hash, mainZone);
                    Mix(ref hash, mainVisible ? 1 : 0);
                    Mix(ref hash, remoteZone);
                    Mix(ref hash, remoteVisible ? 1 : 0);
                }

                if (authorized != LastAuthorized)
                {
                    throw new InvalidOperationException("Authorized count mismatch");
                }

                // Desired始终由实际距离和容量决定；不将不同合法租约槽号分配顺序判为缺陷。
                foreach (int id in Main.Desired)
                {
                    if (!Entities.IsAlive(id) || Main.Zone(id) != 2)
                    {
                        throw new InvalidOperationException("Illegal desired entity");
                    }
                }

                return hash;
            }

            private void QueryReference(Camera camera, CameraBucketInterest interest, List<int> inner, List<int> outer, HashSet<int> innerSet, HashSet<int> outerSet)
            {
                if (interest.TryViewVolume(camera, Aoi.MinEventY, Aoi.MaxEventY, out Bounds volume))
                {
                    Aoi.QueryBucketMembers(volume, inner);
                    volume.Expand(new Vector3(4, 0, 4));
                    Aoi.QueryBucketMembers(volume, outer);
                    innerSet.UnionWith(inner);
                    outerSet.UnionWith(outer);
                }
            }

            public void Dispose()
            {
                Aoi.DetachEvents();
                Presentation.Dispose();
                UnityEngine.Object.Destroy(Root);
            }
        }

        /// <summary>运行唯一实际编辑器中的临时场景对象，逐轮记录完整raw/状态；始终恢复原根对象。</summary>
        public static IEnumerator Run(string output)
        {
            if (!Application.isPlaying)
            {
                throw new InvalidOperationException("PlayMode required");
            }

            Directory.CreateDirectory(output);
            string status = Path.Combine(output, "Status.txt");
            File.WriteAllText(status, "RUNNING 0/" + TotalGroups);
            using var samples = new StreamWriter(Path.Combine(output, "Samples.csv"));
            samples.WriteLine("scenario,repeat,precise,implementation,tick,trace_hash,state_hash,accepted,rejected,observer_evaluated,resource_dispatch,inside,preview,desired,leases,authorized,remote_inside,remote_preview,pending,retained,prefetched,rents,returns,bucket_scans,bucket_member_visits,retained_delta_visits,exact_tests,pose_ms,events_index_journal_ms,observer_core_ms,lease_publish_ms,core_wall_ms,e2e_wall_ms,gc_thread_bytes,gc_collections_gen0,gc_collections_gen1,gc_collections_gen2,gc_pause_ms,oracle");
            var scene = UnityEngine.SceneManagement.SceneManager.GetActiveScene();
            var roots = scene.GetRootGameObjects();
            var active = new bool[roots.Length];
            bool priorBackground = Application.runInBackground;
            bool gcAvailable = CalibrateGc();
            Func<TimeSpan> readPause = null;
            MethodInfo pauseMethod = typeof(GC).GetMethod("GetTotalPauseDuration", BindingFlags.Public | BindingFlags.Static);
            if (pauseMethod != null && pauseMethod.ReturnType == typeof(TimeSpan))
            {
                try
                {
                    readPause = (Func<TimeSpan>)Delegate.CreateDelegate(typeof(Func<TimeSpan>), pauseMethod);
                    readPause();
                }
                catch (Exception)
                {
                    // 当前Mono没有此运行时契约；该字段保持NA，不用分配值替代。
                    readPause = null;
                }
            }

            File.WriteAllText(Path.Combine(output, "Metadata.txt"), "Unity=" + Application.unityVersion + " / " + SystemInfo.graphicsDeviceType + "\nGC allocated bytes calibrated=" + gcAvailable + "\nGC pause API=" + (readPause != null) + "\nActual Unity production index/observer/lease/GameObject publication; no GPU render timing; 003 live skip when no work, 004 per-frame sealed history; two independent observations, only main presentation lease.\n");
            int groups = 0;
            try
            {
                Application.runInBackground = true;
                for (int i = 0; i < roots.Length; i++)
                {
                    active[i] = roots[i].activeSelf;
                    if (active[i])
                    {
                        roots[i].SetActive(false);
                    }
                }

                var empty = Array.Empty<ObserverBenchmarkTrace.Mutation>();
                for (int repeat = 0; repeat < RepeatCount; repeat++)
                {
                    for (int scenario = 1; scenario <= 8; scenario++)
                    {
                        for (int precision = 0; precision < 2; precision++)
                        {
                            var expected = new ulong[ObserverBenchmarkTrace.Samples];
                            var expectedTrace = new ulong[ObserverBenchmarkTrace.Samples];
                            for (int order = 0; order < 2; order++)
                            {
                                bool candidate = (repeat + order) % 2 == 1;
                                using (var fixture = new Fixture(candidate, precision == 1))
                                {
                                    // 003和004静止均先排空创建/预取欠量，避免把冷启动算稳态。
                                    for (int warm = 0; warm < Preroll; warm++)
                                    {
                                        fixture.Pose(100000, 100000, 0, false);
                                        AoiMembershipFrame frame = fixture.Apply(empty);
                                        fixture.Evaluate(frame, false, false, warm == 0);
                                        fixture.LeaseAndPublish(warm / 30f, 100000, 100000, false);
                                        if (warm % 4 == 3)
                                        {
                                            yield return null;
                                        }
                                    }

                                    var trace = new ObserverBenchmarkTrace(scenario, (uint)(72943 + repeat * 101));
                                    for (int tick = 0; tick < ObserverBenchmarkTrace.Warmup + ObserverBenchmarkTrace.Samples; tick++)
                                    {
                                        var input = trace.Advance(tick);
                                        long gcStart = ReadGc(gcAvailable);
                                        int gc0 = ReadCollection(0), gc1 = ReadCollection(1), gc2 = ReadCollection(2);
                                        double pauseStart = readPause == null ? -1 : readPause().TotalMilliseconds;
                                        long start = Stopwatch.GetTimestamp();
                                        fixture.Pose(input.X, input.Z, input.Yaw, input.Preview);
                                        long afterPose = Stopwatch.GetTimestamp();
                                        AoiMembershipFrame frame = fixture.Apply(input.Mutations);
                                        long afterEvents = Stopwatch.GetTimestamp();
                                        bool changed = fixture.IndexChanged;
                                        fixture.Evaluate(frame, input.Preview, changed, false);
                                        long afterObserver = Stopwatch.GetTimestamp();
                                        fixture.LeaseAndPublish((Preroll + tick) / 30f, input.X, input.Z, changed);
                                        long finish = Stopwatch.GetTimestamp();
                                        double pause = readPause == null ? double.NaN : readPause().TotalMilliseconds - pauseStart;
                                        long gcEnd = ReadGc(gcAvailable);
                                        string collections0 = CollectionDifference(gc0, ReadCollection(0)), collections1 = CollectionDifference(gc1, ReadCollection(1)), collections2 = CollectionDifference(gc2, ReadCollection(2));
                                        ulong stateHash = fixture.Validate(input.Preview);
                                        if (tick >= ObserverBenchmarkTrace.Warmup)
                                        {
                                            int measured = tick - ObserverBenchmarkTrace.Warmup;
                                            if (order == 0)
                                            {
                                                expected[measured] = stateHash;
                                                expectedTrace[measured] = input.Hash;
                                            }
                                            else if (expected[measured] != stateHash || expectedTrace[measured] != input.Hash)
                                            {
                                                throw new InvalidOperationException("003/004.2 paired observer/trace mismatch scenario=" + scenario + " tick=" + tick);
                                            }

                                            if (candidate && scenario == 1 && (fixture.LastBucketScans != 0 || fixture.LastMemberVisits != 0 || fixture.LastExactTests != 0))
                                            {
                                                throw new InvalidOperationException("Settled static observer unexpectedly scanned buckets or exact planes");
                                            }

                                            samples.WriteLine(string.Join(",", scenario, repeat, precision, candidate ? "0042" : "003", tick, input.Hash.ToString("X16"), stateHash.ToString("X16"), fixture.Accepted, fixture.Rejected, fixture.LastObserverEvaluation ? 1 : 0, fixture.LastDispatch ? 1 : 0, fixture.Main.Inside.Count, fixture.Main.Preview.Count, fixture.Main.Desired.Count, fixture.Leases.Active.Count, fixture.LastAuthorized, input.Preview ? fixture.Remote.Inside.Count : 0, input.Preview ? fixture.Remote.Preview.Count : 0, fixture.Leases.PendingInside, fixture.Leases.RetainedOutside, fixture.Main.PrefetchedCount, fixture.LastRents, fixture.LastReturns, candidate ? fixture.LastBucketScans.ToString() : "NA", candidate ? fixture.LastMemberVisits.ToString() : "NA", candidate ? fixture.LastRetainedDeltas.ToString() : "NA", candidate ? fixture.LastExactTests : fixture.LastPlaneTests, Number(Ms(start, afterPose)), Number(Ms(afterPose, afterEvents)), Number(Ms(afterEvents, afterObserver)), Number(Ms(afterObserver, finish)), Number(Ms(start, afterObserver)), Number(Ms(start, finish)), gcStart >= 0 && gcEnd >= gcStart ? (gcEnd - gcStart).ToString(invariant) : "NA", collections0, collections1, collections2, Number(pause), "PASS"));
                                        }

                                        if (tick % 4 == 3)
                                        {
                                            yield return null;
                                        }
                                    }
                                }

                                groups++;
                                samples.Flush();
                                File.WriteAllText(status, "RUNNING " + groups + "/" + TotalGroups);
                                yield return null;
                            }
                        }
                    }
                }
            }
            finally
            {
                Application.runInBackground = priorBackground;
                for (int i = 0; i < roots.Length; i++)
                {
                    if (roots[i])
                    {
                        roots[i].SetActive(active[i]);
                    }
                }

                samples.Flush();
            }

            File.WriteAllText(status, (groups == TotalGroups ? "PASS " : "FAIL ") + groups + "/" + TotalGroups);
        }

        private static int ReadCollection(int generation)
        {
            return generation > GC.MaxGeneration ? -1 : GC.CollectionCount(generation);
        }

        private static string CollectionDifference(int before, int after) => before < 0 || after < before ? "NA" : (after - before).ToString(invariant);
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

        private static bool CalibrateGc()
        {
            long before = ReadGc(true);
            var data = new byte[4096];
            long after = ReadGc(true);
            GC.KeepAlive(data);
            return before >= 0 && after - before >= data.Length;
        }

        private static double Ms(long start, long end) => (end - start) * 1000.0 / Stopwatch.Frequency;
        private static string Number(double value) => double.IsNaN(value) ? "NA" : value.ToString("G12", invariant);
        private static void Mix(ref ulong hash, long value) => hash = unchecked((hash ^ (ulong)value) * 1099511628211UL);
    }
}
#endif
