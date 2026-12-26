using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using UnityEngine;
using Unity.Profiling;
using Stopwatch = System.Diagnostics.Stopwatch;

namespace AOITest
{
    /// <summary>
    /// 动态实验的实时统计与可重复六算法对照。
    /// 基准固定圆形 AOI，独立线性验证放在计时之后，表现使用同一 GameObject 后端。
    /// </summary>
    public sealed partial class AoiDemo
    {
        private static readonly string[] metricNames =
        {
            "Motion_ms",
            "Index_update_ms",
            "Query_ms",
            "Mark_ms",
            "Classify_ms",
            "Lease_ms",
            "Frustum_ms",
            "Presentation_ms",
            "CPU_total_ms",
            "Frame_wall_ms",
            "GC_main_bytes",
            "GC_frame_bytes",
            "Candidates",
            "Active",
            "Inside",
            "Preview",
            "Outside",
            "In_camera",
            "State_changes",
            "Rents",
            "Returns"
        };
        private AoiPerformanceStats[] liveStats;
        private int liveLastQuery;
        private bool showExtremes;
        private int selectedMetric = 2;
        private double[] liveValues;
        private string benchmarkStatus = "Idle";
        private ProfilerRecorder gcFrameRecorder;
        private double currentCpuTotalMs;
        private bool gcRecorderAttempted;
        private static bool? allocationCounterAvailable;
        private double nextStatsText;
        private string liveTop = "", liveBottom = "";
        private static long ReadAllocated()
        {
            try
            {
                if (!allocationCounterAvailable.HasValue)
                {
                    long before = GC.GetAllocatedBytesForCurrentThread();
                    var probe = new byte[4096];
                    long after = GC.GetAllocatedBytesForCurrentThread();
                    GC.KeepAlive(probe);
                    allocationCounterAvailable = after - before >= probe.Length;
                }

                return allocationCounterAvailable.Value ? GC.GetAllocatedBytesForCurrentThread() : -1;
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

        private static AoiPerformanceStats[] CreateStats(int capacity)
        {
            var stats = new AoiPerformanceStats[metricNames.Length];
            for (int i = 0; i < stats.Length; i++)
            {
                stats[i] = new AoiPerformanceStats(metricNames[i], capacity, 5);
            }

            return stats;
        }

        private void ResetLiveStats()
        {
            if (liveStats == null)
            {
                liveStats = CreateStats(600);
                liveValues = new double[metricNames.Length];
            }
            else
            {
                foreach (var stat in liveStats)
                {
                    stat.Reset();
                }
            }

            liveLastQuery = -1;
        }

        private void FillValues(double[] data, double cpuTotal, double frameWall, double mainBytes, double frameGc)
        {
            data[0] = motionMs;
            data[1] = aoi.IndexUpdateMs;
            data[2] = QueryMs;
            data[3] = aoi.MarkMs;
            data[4] = ClassifyMs;
            data[5] = leaseMs;
            data[6] = frustumMs;
            data[7] = SubmitMs;
            data[8] = cpuTotal;
            data[9] = frameWall;
            data[10] = mainBytes;
            data[11] = frameGc;
            data[12] = BroadCount;
            data[13] = ActiveCount;
            data[14] = Visible;
            data[15] = Buffered;
            data[16] = Outside;
            data[17] = InCamera;
            data[18] = frameChanges;
            data[19] = frameRents;
            data[20] = frameReturns;
        }

        private void RecordLiveStats()
        {
            if (CameraBucketMode || ParameterProbe || liveStats == null || evaluatedFrame != Time.frameCount || aoi.Queries == liveLastQuery)
            {
                return;
            }

            liveLastQuery = aoi.Queries;
            long allocated = ReadAllocated();
            if (!gcRecorderAttempted)
            {
                gcRecorderAttempted = true;
                gcFrameRecorder = ProfilerRecorder.StartNew(ProfilerCategory.Memory, "GC Allocated In Frame");
            }

            currentCpuTotalMs = motionMs + aoi.IndexUpdateMs + aoi.QueryMs + aoi.MarkMs + ClassifyMs + leaseMs + frustumMs + SubmitMs;
            FillValues(liveValues, currentCpuTotalMs, Time.unscaledDeltaTime * 1000d, liveAllocationAvailable && allocated >= liveAllocatedBefore ? allocated - liveAllocatedBefore : double.NaN, gcFrameRecorder.Valid ? gcFrameRecorder.LastValue : double.NaN);
            for (int i = 0; i < liveStats.Length; i++)
            {
                liveStats[i].Add(liveValues[i], Time.frameCount);
            }
        }

        public bool BenchmarkRunning => benchmarkRunning;

        public void ConfigureMovingDisplay()
        {
            uiScale = 2.5f;
            minimapSize = 450;
            moveEntities = true;
            motionPercent = 100;
        }

        private float PanelHeight => showExtremes ? 535f : 400f;

        private void RefreshExtremeText()
        {
            if (liveStats == null || Time.realtimeSinceStartupAsDouble < nextStatsText)
            {
                return;
            }

            var stat = liveStats[selectedMetric];
            liveTop = stat.TopSummary().Replace(", ", "\n");
            liveBottom = stat.BottomSummary().Replace(", ", "\n");
            nextStatsText = Time.realtimeSinceStartupAsDouble + .5d;
        }

        public void RunMovingBenchmark()
        {
            if (benchmarkRunning || ParameterProbe || aoi == null)
            {
                return;
            }

            StartCoroutine(MovingBenchmark());
        }

        private static string Number(double value)
        {
            return double.IsNaN(value) || double.IsInfinity(value) ? "NA" : value.ToString("G12", CultureInfo.InvariantCulture);
        }

        private IEnumerator MovingBenchmark()
        {
            const int Warmup = 30;
            const int Samples = 180;
            const float Step = 1f / 30f;
            const int Seed = 20261221;
            string directory = Path.Combine(Application.dataPath, "../Artifacts/MovingAoiBenchmark-20261221");
            Directory.CreateDirectory(directory);
            File.WriteAllText(Path.Combine(directory, "MovingBenchmarkExtended.txt"), "RUNNING " + DateTime.Now);
            benchmarkRunning = true;
            benchmarkStatus = "Preparing";
            int oldAlgorithm = selectedAlgorithm;
            int oldRenderer = selectedRenderer;
            int oldSeed = motionSeed;
            int oldPercent = motionPercent;
            bool oldMove = moveEntities;
            bool oldMeasure = measureEvery;
            bool oldBlack = showBlack;
            bool oldBackground = Application.runInBackground;
            Vector2 oldTarget = Target;
            Vector2 oldHome = home;
            float oldYaw = yaw;
            float oldHeight = cameraHeight;
            float oldPitch = cameraPitch;
            float oldLocalPitch = cameraLocalPitch;
            float oldFov = cameraFieldOfView;
            bool oldVision = vision && vision.enabled;
            var reports = new List<string>();
            var raw = new StringBuilder(400000);
            raw.AppendLine("movers_percent,algorithm,tick,scenario," + string.Join(",", metricNames));
            bool valid = true;
            int completedAlgorithms = 0;
            string failure = null;
            Application.runInBackground = true;
            moveEntities = true;
            motionSeed = Seed;
            measureEvery = true;
            showBlack = true;
            selectedRenderer = 0;
            cameraHeight = 20;
            cameraPitch = 40;
            cameraLocalPitch = 0;
            cameraFieldOfView = 60;
            yaw = 0;
            reports.Add("AOI moving benchmark | Unity " + Application.unityVersion + " | " + SystemInfo.processorType + " | GPU " + SystemInfo.graphicsDeviceName);
            reports.Add("200x200m, spacing 1.5, 17689 entities, capsule 1.2m, radius .2-.5m; seed " + Seed + "; speed .25–1.1m/s; warmup " + Warmup + "; samples " + Samples + "; dt=1/30; fixed common circle inner10/buffer2/create30; GameObject");
            reports.Add("Control: exact mover counts 100%, 10% and 0% (full case reversed order versus run 1), same initial positions, deterministic moving entities, same center path, common rectangle query and circle classification. Oracle is excluded from CPU timings, but frame wall includes oracle/Editor/rendering. GC_main_bytes measures current-thread counter when supported; GC_frame_bytes is Unity frame recorder, not isolated algorithm GC.");
            reports.Add("GC main counter calibration: " + (ReadAllocated() >= 0 ? "supported" : "unavailable; NA"));
            reports.Add("Mirror adapter updates Bounds on every tick and clears/refills native grid only on cross-cell moves; Grid/Horizon update changed cells; octrees Remove/Add moved IDs; Linear switches arrays. Horizon is adapter only.");
            int algorithms = AoiRegistry.Create().Count; // Existing six-algorithm baseline; new direct-event benchmark is separate.
            int[] cases =
            {
                100,
                10,
                0
            };
            var values = new double[metricNames.Length];
            double[][] rows = new double[Samples][];
            for (int i = 0; i < rows.Length; i++)
            {
                rows[i] = new double[metricNames.Length];
            }

            ProfilerRecorder frameRecorder = default;
            try
            {
                frameRecorder = ProfilerRecorder.StartNew(ProfilerCategory.Memory, "GC Allocated In Frame");
                foreach (int percent in cases)
                {
                    motionPercent = percent;
                    moveEntities = percent > 0;
                    for (int step = 0; step < algorithms; step++)
                    {
                        int algorithm = percent == 100 ? algorithms - 1 - step : step;
                        selectedAlgorithm = algorithm;
                        RebuildWorld(AoiConfig.Default);
                        aoi.ForceCircle = true;
                        PanTo(new Vector2(100, 100));
                        CameraPose();
                        double coldBuildMs = BuildMs;
                        int probes = motion?.BoundaryProbes ?? 0;
                        int moverCount = motion?.MoverCount ?? 0;
                        benchmarkStatus = percent + "% " + (step + 1) + "/" + algorithms + "  " + CandidateName;
                        string name = CandidateName.Replace(",", " ");
                        var stats = CreateStats(Samples);
                        int oraclePasses = 0;
                        int stateChanges = 0;
                        int rents = 0;
                        int returns = 0;
                        for (int tick = -Warmup; tick < Samples; tick++)
                        {
                            // 前段静止观察实体跨边界，中段观察者平移，末段小幅反复穿界。
                            Vector2 center = new Vector2(100, 100);
                            if (tick >= 60 && tick < 120)
                            {
                                center.x += (tick - 60) * .05f;
                            }
                            else if (tick >= 120)
                            {
                                center.x += 3f + Mathf.Sin((tick - 120) * .2f) * .55f;
                            }

                            long start = Stopwatch.GetTimestamp();
                            long before = ReadAllocated();
                            PanTo(center);
                            CameraPose();
                            AdvanceMotion(Step);
                            Evaluate();
                            PublishWorld();
                            double cpu = Elapsed(start);
                            long after = ReadAllocated();
                            // 独立 oracle 必须在同一快照上验证，查询重复和漏查均不算通过。
                            if (!aoi.ValidateQuery() || !ValidateMovingZones(center))
                            {
                                valid = false;
                                failure = name + " oracle mismatch at tick " + tick;
                                break;
                            }

                            if (tick >= 0)
                            {
                                oraclePasses++;
                                stateChanges += frameChanges;
                                rents += frameRents;
                                returns += frameReturns;
                            }

                            yield return null;
                            if (tick >= 0)
                            {
                                FillValues(values, cpu, Time.unscaledDeltaTime * 1000d, before >= 0 && after >= before ? after - before : double.NaN, frameRecorder.Valid ? frameRecorder.LastValue : double.NaN);
                                for (int metric = 0; metric < stats.Length; metric++)
                                {
                                    stats[metric].Add(values[metric], tick);
                                    rows[tick][metric] = values[metric];
                                }
                            }
                        }

                        reports.Add("");
                        reports.Add("movers=" + percent + "% (" + moverCount + ") | " + name + " | cold_index_ms=" + Number(coldBuildMs) + " | probes=" + probes + " | oracle=" + oraclePasses + "/" + Samples + " | state_changes=" + stateChanges + " | rents=" + rents + " | returns=" + returns);
                        foreach (var stat in stats)
                        {
                            reports.Add(stat.Summary());
                            reports.Add("  top5: " + stat.TopSummary() + " | bottom5: " + stat.BottomSummary());
                        }

                        for (int tick = 0; tick < oraclePasses; tick++)
                        {
                            raw.Append(percent).Append(',').Append(name).Append(',').Append(tick).Append(',').Append(tick < 60 ? "stationary" : tick < 120 ? "pan" : "edge");
                            foreach (double value in rows[tick])
                            {
                                raw.Append(',').Append(Number(value));
                            }

                            raw.AppendLine();
                        }

                        if (!valid)
                        {
                            break;
                        }

                        // 截图只在所有采样之后执行，不污染该算法的计时。
                        CaptureBenchmarkImage(Path.Combine(directory, "View-" + percent + "-" + algorithm + ".png"));
                        File.WriteAllLines(Path.Combine(directory, "Progress.txt"), new[] { benchmarkStatus, "Oracle PASS " + oraclePasses });
                        yield return null;
                        completedAlgorithms++;
                    }

                    if (!valid)
                    {
                        break;
                    }
                }
            }
            finally
            {
                valid = valid && completedAlgorithms == algorithms * cases.Length;
                try
                {
                    frameRecorder.Dispose();
                    selectedAlgorithm = oldAlgorithm;
                    selectedRenderer = oldRenderer;
                    motionSeed = oldSeed;
                    motionPercent = oldPercent;
                    measureEvery = oldMeasure;
                    moveEntities = oldMove;
                    showBlack = oldBlack;
                    yaw = oldYaw;
                    cameraHeight = oldHeight;
                    cameraPitch = oldPitch;
                    cameraLocalPitch = oldLocalPitch;
                    cameraFieldOfView = oldFov;
                    home = oldHome;
                    RebuildWorldCore(ReadConfig(), true);
                    PanTo(oldTarget);
                    if (oldVision)
                    {
                        ToggleVision();
                    }
                }
                catch (Exception error)
                {
                    valid = false;
                    failure = "restore: " + error.Message;
                    Debug.LogException(error);
                }
                finally
                {
                    Application.runInBackground = oldBackground;
                    benchmarkRunning = false;
                }

                reports.Add(valid ? "PASS all completed oracle checks" : "FAIL: " + (failure ?? "incomplete execution"));
                try
                {
                    // 先保存原始样本，最后写 PASS/FAIL 报告。报告写入失败绝不宣称完成。
                    File.WriteAllText(Path.Combine(directory, "MovingBenchmarkExtended.csv"), raw.ToString());
                    File.WriteAllLines(Path.Combine(directory, "MovingBenchmarkExtended.txt"), reports);
                    benchmarkStatus = valid ? "Benchmark complete" : "Benchmark failed";
                }
                catch (IOException error)
                {
                    benchmarkStatus = "Benchmark report write failed";
                    Debug.LogException(error);
                }
                catch (UnauthorizedAccessException error)
                {
                    benchmarkStatus = "Benchmark report permission denied";
                    Debug.LogException(error);
                }
            }
        }

        private bool ValidateMovingZones(Vector2 center)
        {
            int expectedInside = 0;
            int expectedPreview = 0;
            int expectedActive = 0;
            for (int id = 0; id < entities.Count; id++)
            {
                Vector3 position = entities[id].Position;
                float dx = position.x - center.x;
                float dz = position.z - center.y;
                float distance = dx * dx + dz * dz;
                bool active = distance <= config.Activation * config.Activation;
                if ((leases.Slot(id) >= 0) != active)
                {
                    return false;
                }

                if (!active)
                {
                    if (zones[id] != -1)
                    {
                        return false;
                    }

                    continue;
                }

                expectedActive++;
                float outer = config.Inner + config.Buffer;
                int expectedZone = distance <= config.Inner * config.Inner ? 2 : distance <= outer * outer ? 1 : 0;
                if (zones[id] != expectedZone)
                {
                    return false;
                }

                if (expectedZone == 2)
                {
                    expectedInside++;
                }
                else if (expectedZone == 1)
                {
                    expectedPreview++;
                }
            }

            return expectedInside == Visible && expectedPreview == Buffered && expectedActive == ActiveCount;
        }

        private void CaptureBenchmarkImage(string path)
        {
            var previous = observer.targetTexture;
            var active = RenderTexture.active;
            var target = RenderTexture.GetTemporary(1280, 720, 24);
            var texture = new Texture2D(1280, 720, TextureFormat.RGB24, false);
            try
            {
                observer.targetTexture = target;
                observer.Render();
                RenderTexture.active = target;
                texture.ReadPixels(new Rect(0, 0, 1280, 720), 0, 0);
                texture.Apply();
                File.WriteAllBytes(path, texture.EncodeToPNG());
            }
            finally
            {
                RenderTexture.active = active;
                observer.targetTexture = previous;
                RenderTexture.ReleaseTemporary(target);
                Destroy(texture);
            }
        }
    }
}
