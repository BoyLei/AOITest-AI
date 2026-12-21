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
    /// 在真实 PlayMode 以固定相机轨迹对照粗格及精确视锥显示。
    /// 共用索引、候选和租约策略，使用三个实际表现后端和独立离屏相机。
    /// </summary>
    public static class AoiFrustumBenchmark
    {
        private const int Width = 640;
        private const int Height = 360;
        private const int Warmup = 20;
        private const int Samples = 120;
        private const int Capacity = 4096;
        private static readonly string[] metrics =
        {
            "camera_pose_ms",
            "bucket_ms",
            "lease_ms",
            "planes_ms",
            "authorize_ms",
            "publish_ms",
            "cpu_stage_ms",
            "camera_render_wall_ms",
            "gc_thread_bytes",
            "inside",
            "preview",
            "desired",
            "leases",
            "authorized",
            "exact_pass_oracle",
            "plane_tests",
            "prefetched",
            "pending",
            "retained",
            "denied",
            "rents",
            "returns"
        };
        /// <summary>
        /// 接管当前 PlayMode 的临时根对象，完成后恢复原根节点状态。
        /// 不保存场景、不修改原相机参数、不覆盖已有测试文件。
        /// </summary>
        public static IEnumerator Run(string directory)
        {
            if (!Application.isPlaying)
            {
                throw new InvalidOperationException("Frustum comparison requires PlayMode");
            }

            Directory.CreateDirectory(directory);
            string runId = DateTime.UtcNow.ToString("yyyyMMddTHHmmssfffZ", CultureInfo.InvariantCulture);
            string statusPath = Path.Combine(directory, "Status.txt");
            File.WriteAllText(statusPath, "RUNNING " + runId + " groups=0/6");
            using var samples = new StreamWriter(Path.Combine(directory, "Samples.csv"));
            using var summary = new StreamWriter(Path.Combine(directory, "Summary.txt"));
            using var pixels = new StreamWriter(Path.Combine(directory, "Pixels.csv"));
            samples.WriteLine("run_id,renderer,precise,tick,lease_hash,oracle," + string.Join(",", metrics));
            pixels.WriteLine("run_id,renderer,precise,tick,width,height,bright_white_pixels,image_file");
            summary.WriteLine("Unity " + Application.unityVersion + "; CPU=" + SystemInfo.processorType + "; GPU=" + SystemInfo.graphicsDeviceName + "; actual Built-in PlayMode offscreen Camera.Render 640x360, static entity positions, fixed camera path, 200x200 map, spacing 1.5, 17689 entities, fine8/coarse32, 4096 leases, 128 creates/frame, hold2s, preview2m/prefetch32/cache256.");
            summary.WriteLine("20 warmup +120 samples each coarse/precise x GO/GPU/Pooled. CPU stages exclude oracle, PNG and GC calibration; Camera.Render wall call is NOT GPU frame time. Bright pixels are image evidence, not entity count. Exact oracle runs outside measured stages for both modes; coarse plane_tests must remain zero.");
            bool gcSupported = CalibrateGc();
            summary.WriteLine("GC thread calibrated=" + gcSupported);
            var scene = UnityEngine.SceneManagement.SceneManager.GetActiveScene();
            var oldRoots = scene.GetRootGameObjects();
            var originalActive = new bool[oldRoots.Length];
            int groups = 0;
            int skipped = 0;
            var referenceHashes = new ulong[Warmup + Samples];
            bool referenceReady = false;
            long window = Stopwatch.GetTimestamp();
            int ticksSinceYield = 0;
            try
            {
                for (int i = 0; i < oldRoots.Length; i++)
                {
                    originalActive[i] = oldRoots[i].activeSelf;
                    if (originalActive[i])
                    {
                        oldRoots[i].SetActive(false);
                    }
                }

                for (int renderer = 0; renderer < 3; renderer++)
                {
                    foreach (bool precise in new[]
                    {
                        false,
                        true
                    }

                    )
                    {
                        var root = new GameObject("AOI Frustum benchmark temporary");
                        var camera = new GameObject("Frustum capture Camera").AddComponent<Camera>();
                        camera.transform.SetParent(root.transform, false);
                        camera.enabled = false;
                        camera.clearFlags = CameraClearFlags.SolidColor;
                        camera.backgroundColor = new Color(.3f, .33f, .37f, 1);
                        camera.nearClipPlane = .1f;
                        camera.farClipPlane = 180;
                        camera.fieldOfView = 60;
                        camera.aspect = Width / (float)Height;
                        camera.allowHDR = false;
                        camera.allowMSAA = false;
                        var target = new RenderTexture(Width, Height, 24, RenderTextureFormat.ARGB32);
                        target.Create();
                        camera.targetTexture = target;
                        var image = new Texture2D(Width, Height, TextureFormat.RGB24, false);
                        var entities = new EntityCatalog(AoiConfig.Default);
                        var aoi = new SelectedAoi(entities, entities.BuildIndexBounds(), 6, true, 8);
                        var interest = new CameraBucketInterest(entities);
                        var leases = new CapsuleLeases(entities.Config, Capacity);
                        var presentation = new AoiPresentation(root.transform, Shader.Find("AOITest/CapsuleColor"), entities, camera, Capacity);
                        var zones = new int[entities.Count];
                        Array.Fill(zones, -1);
                        var planes = new Plane[6];
                        string name = AoiPresentation.Modes[renderer].Replace(",", " ");
                        try
                        {
                            if (!presentation.Select(renderer))
                            {
                                summary.WriteLine("SKIP " + name + " precise=" + precise + ": " + presentation.RendererError);
                                skipped++;
                                continue;
                            }

                            var stats = new AoiPerformanceStats[metrics.Length];
                            var row = new double[metrics.Length];
                            for (int metric = 0; metric < stats.Length; metric++)
                            {
                                stats[metric] = new AoiPerformanceStats(metrics[metric], Samples);
                            }

                            for (int tick = -Warmup; tick < Samples; tick++)
                            {
                                long before = ReadGc(gcSupported);
                                long start = Stopwatch.GetTimestamp();
                                Vector2 center = Pose(camera, tick);
                                double poseMs = AoiDemo.Elapsed(start);
                                start = Stopwatch.GetTimestamp();
                                interest.Evaluate(camera, aoi, entities.Config.Buffer, leases.Capacity);
                                double bucketMs = AoiDemo.Elapsed(start);
                                start = Stopwatch.GetTimestamp();
                                interest.Prewarm(32, 256);
                                if (leases.MoveInterest(interest, entities, (tick + Warmup) / 30f, 2, 128))
                                {
                                    presentation.ApplyLeases(leases);
                                }

                                double leaseMs = AoiDemo.Elapsed(start);
                                start = Stopwatch.GetTimestamp();
                                if (precise)
                                {
                                    interest.RefreshExact(camera);
                                }

                                double planeMs = precise ? AoiDemo.Elapsed(start) : 0;
                                start = Stopwatch.GetTimestamp();
                                int authorized = 0;
                                foreach (int id in leases.Active)
                                {
                                    bool visible = interest.IsVisible(id, precise);
                                    zones[id] = visible ? 2 : -1;
                                    authorized += visible ? 1 : 0;
                                }

                                double authorizeMs = AoiDemo.Elapsed(start);
                                start = Stopwatch.GetTimestamp();
                                presentation.PublishCameraBuckets(center, leases, zones, false);
                                double publishMs = AoiDemo.Elapsed(start);
                                long after = ReadGc(gcSupported);
                                int exact = Validate(camera, entities, interest, leases, zones, precise, planes);
                                if (exact < 0 || (precise ? interest.LastPlaneTests != interest.Inside.Count : interest.LastPlaneTests != 0))
                                {
                                    throw new InvalidOperationException(name + " precise=" + precise + " oracle failed at tick=" + tick);
                                }

                                ulong hash = SharedHash(interest, leases);
                                if (!referenceReady)
                                {
                                    referenceHashes[tick + Warmup] = hash;
                                }
                                else if (hash != referenceHashes[tick + Warmup])
                                {
                                    throw new InvalidOperationException("Shared coarse candidates/lease changed at tick=" + tick);
                                }

                                start = Stopwatch.GetTimestamp();
                                camera.Render();
                                double renderMs = AoiDemo.Elapsed(start);
                                if (tick >= 0)
                                {
                                    row[0] = poseMs;
                                    row[1] = bucketMs;
                                    row[2] = leaseMs;
                                    row[3] = planeMs;
                                    row[4] = authorizeMs;
                                    row[5] = publishMs;
                                    row[6] = poseMs + bucketMs + leaseMs + planeMs + authorizeMs + publishMs;
                                    row[7] = renderMs;
                                    row[8] = before >= 0 && after >= before ? after - before : double.NaN;
                                    row[9] = interest.Inside.Count;
                                    row[10] = interest.Preview.Count;
                                    row[11] = interest.Desired.Count;
                                    row[12] = leases.Active.Count;
                                    row[13] = authorized;
                                    row[14] = exact;
                                    row[15] = interest.LastPlaneTests;
                                    row[16] = interest.PrefetchedCount;
                                    row[17] = leases.PendingInside;
                                    row[18] = leases.RetainedOutside;
                                    row[19] = interest.CapacityDenied;
                                    row[20] = leases.AcquiredIds.Count;
                                    row[21] = leases.ReleasedIds.Count;
                                    samples.Write(runId + "," + name + "," + (precise ? 1 : 0) + "," + tick + "," + hash.ToString("X16", CultureInfo.InvariantCulture) + ",PASS");
                                    for (int i = 0; i < row.Length; i++)
                                    {
                                        samples.Write("," + Number(row[i]));
                                        stats[i].Add(row[i], tick);
                                    }

                                    samples.WriteLine();
                                    if (tick == 0 || tick == 59 || tick == Samples - 1)
                                    {
                                        string file = "Renderer-" + renderer + "-Precise-" + (precise ? 1 : 0) + "-Tick-" + tick + ".png";
                                        int bright = Capture(target, image, Path.Combine(directory, file));
                                        pixels.WriteLine(runId + "," + name + "," + (precise ? 1 : 0) + "," + tick + "," + Width + "," + Height + "," + bright + "," + file);
                                    }
                                }

                                ticksSinceYield++;
                                if (ticksSinceYield >= 4 || AoiDemo.Elapsed(window) >= 50)
                                {
                                    yield return null;
                                    ticksSinceYield = 0;
                                    window = Stopwatch.GetTimestamp();
                                }
                            }

                            referenceReady = true;
                            summary.WriteLine(name + " precise=" + precise + " oracle=" + Samples + "/" + Samples);
                            foreach (var stat in stats)
                            {
                                summary.WriteLine(stat.Summary() + " | top5=" + stat.TopSummary() + " | bottom5=" + stat.BottomSummary());
                            }

                            groups++;
                            samples.Flush();
                            pixels.Flush();
                            summary.Flush();
                            File.WriteAllText(statusPath, "RUNNING " + runId + " groups=" + groups + "/6");
                        }
                        finally
                        {
                            aoi.DetachEvents();
                            presentation.Dispose();
                            camera.targetTexture = null;
                            target.Release();
                            UnityEngine.Object.Destroy(target);
                            UnityEngine.Object.Destroy(image);
                            UnityEngine.Object.Destroy(root);
                        }

                        // 确保前一组全部临时视觉节点销毁后再建立下一组。
                        yield return null;
                    }
                }
            }
            finally
            {
                for (int i = 0; i < oldRoots.Length; i++)
                {
                    if (oldRoots[i])
                    {
                        oldRoots[i].SetActive(originalActive[i]);
                    }
                }

                samples.Flush();
                pixels.Flush();
                summary.Flush();
                File.WriteAllText(statusPath, (groups == 6 ? "PASS " : "FAIL incomplete ") + runId + " groups=" + groups + "/6 skipped=" + skipped);
            }
        }

        private static Vector2 Pose(Camera camera, int tick)
        {
            float t = tick < 0 ? 0 : tick;
            var center = new Vector2(100 + t * .035f, 100 + Mathf.Sin(t * .045f) * 2.5f);
            float yaw = Mathf.Sin(t * .05f) * 28;
            camera.transform.rotation = Quaternion.Euler(40, yaw, 0);
            camera.transform.position = new Vector3(center.x, 0, center.y) - camera.transform.forward * (20 / Mathf.Sin(40 * Mathf.Deg2Rad));
            return center;
        }

        private static int Validate(Camera camera, EntityCatalog entities, CameraBucketInterest interest, CapsuleLeases leases, int[] zones, bool precise, Plane[] planes)
        {
            GeometryUtility.CalculateFrustumPlanes(camera, planes);
            int count = 0;
            foreach (int id in leases.Active)
            {
                bool hit = GeometryUtility.TestPlanesAABB(planes, entities[id].Bounds);
                bool inside = interest.Zone(id) == 2;
                count += inside && hit ? 1 : 0;
                if ((zones[id] == 2) != (inside && (!precise || hit)))
                {
                    return -1;
                }
            }

            return count;
        }

        private static ulong SharedHash(CameraBucketInterest interest, CapsuleLeases leases)
        {
            ulong hash = 14695981039346656037ul;
            foreach (int id in interest.Inside)
            {
                Mix(ref hash, id);
            }

            Mix(ref hash, -1);
            foreach (int id in interest.Preview)
            {
                Mix(ref hash, id);
            }

            Mix(ref hash, -2);
            foreach (int id in interest.Desired)
            {
                Mix(ref hash, id);
            }

            Mix(ref hash, -3);
            foreach (int id in leases.Active)
            {
                Mix(ref hash, id);
                Mix(ref hash, leases.Slot(id));
            }

            return hash;
        }

        private static void Mix(ref ulong hash, int value) => hash = unchecked((hash ^ (uint)value) * 1099511628211ul);
        private static int Capture(RenderTexture target, Texture2D image, string file)
        {
            var old = RenderTexture.active;
            try
            {
                RenderTexture.active = target;
                image.ReadPixels(new Rect(0, 0, Width, Height), 0, 0);
                image.Apply();
                int bright = 0;
                foreach (Color32 pixel in image.GetPixels32())
                {
                    if (pixel.r > 220 && pixel.g > 220 && pixel.b > 220)
                    {
                        bright++;
                    }
                }

                File.WriteAllBytes(file, image.EncodeToPNG());
                return bright;
            }
            finally
            {
                RenderTexture.active = old;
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

        private static string Number(double value) => double.IsNaN(value) ? "NA" : value.ToString("G12", CultureInfo.InvariantCulture);
    }
}
#endif
