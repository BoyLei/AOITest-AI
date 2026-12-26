using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using UnityEngine;

namespace AOITest
{
    /// <summary>AOI 演示的命令行回归入口；与演示同程序集，仅用于显式测试。</summary>
    public sealed partial class AoiDemo
    {
        private static void LogStats(List<string> log, string label, List<double> samples)
        {
            if (samples.Count == 0)
            {
                log.Add(label + ": no samples");
                return;
            }

            samples.Sort();
            int Idx(double q) => Mathf.Clamp((int)Math.Ceiling(q * samples.Count) - 1, 0, samples.Count - 1);
            log.Add($"{label} ms samples={samples.Count} p50={samples[Idx(.50)]:F3} p95={samples[Idx(.95)]:F3} p99={samples[Idx(.99)]:F3} max={samples[samples.Count - 1]:F3}");
        }

        private Vector3Int CountRenderedColors(bool black)
        {
            RenderTexture targetRT = RenderTexture.GetTemporary(320, 180, 24, RenderTextureFormat.ARGB32);
            RenderTexture wasActive = RenderTexture.active, wasTarget = observer.targetTexture;
            var readback = new Texture2D(320, 180, TextureFormat.RGB24, false);
            bool prior = presentation.ShowBlack;
            try
            {
                presentation.Publish(Target, UsesGrid, black, leases, zones);
                observer.targetTexture = targetRT;
                observer.Render();
                RenderTexture.active = targetRT;
                readback.ReadPixels(new Rect(0, 0, 320, 180), 0, 0, false);
                var m = Vector3Int.zero;
                foreach (Color32 c in readback.GetPixels32())
                {
                    if (c.r > 235 && c.g > 235 && c.b > 235)
                    {
                        m.x++;
                    }
                    else if (c.r > 40 && c.r < 235 && c.r >= c.g + 40 && c.r >= c.b + 30)
                    {
                        m.y++;
                    }
                    else if (c.r < 8 && c.g < 8 && c.b < 8)
                    {
                        m.z++;
                    }
                }

                return m;
            }
            finally
            {
                observer.targetTexture = wasTarget;
                RenderTexture.active = wasActive;
                presentation.Publish(Target, UsesGrid, prior, leases, zones);
                RenderTexture.ReleaseTemporary(targetRT);
                Destroy(readback);
            }
        }

        private IEnumerator Smoke()
        {
            yield return null;
            string dir = Path.GetFullPath(Path.Combine(Application.dataPath, "../Artifacts"));
            Directory.CreateDirectory(dir);
            var log = new List<string>();
            var baseline = new int[Count];
            string error = null;
            try
            {
                if (aoi.Count != 6 || entities.Count != config.Count || RendererMode != 0)
                {
                    throw new InvalidOperationException("Expected 6 candidates, configured data and default GameObject");
                }

                log.Add(CapsuleLeaseProbe.Run(config));
                var entityDataAtStart = new EntityData[Count];
                for (int i = 0; i < Count; i++)
                {
                    entityDataAtStart[i] = entities[i];
                }

                long actorId = player.EntityId;
                var c = new Vector2(100, 100);
                if (ZoneAt(c + new Vector2(config.Inner - .01f, 0), c, false) != 2 || ZoneAt(c + new Vector2(config.Inner + config.Buffer + .01f, 0), c, false) != 0)
                {
                    throw new InvalidOperationException("Configured radial boundaries");
                }

                foreach (var pose in new[]
                {
                    new Vector4(100, 100, 0, 25),
                    new Vector4(8, 191, 67, 12),
                    new Vector4(165, 42, 315, 56),
                    new Vector4(110.01f, 109.99f, 15, 36)
                }

                )
                {
                    PanTo(new Vector2(pose.x, pose.y));
                    SetYaw(pose.z);
                    SetCameraHeight(pose.w);
                    CameraPose();
                    if (observer.orthographic || Vector3.Cross(observer.transform.forward, (new Vector3(Target.x, config.Height * .5f, Target.y) - observer.transform.position).normalized).sqrMagnitude > 1e-8f || Mathf.Abs(observer.transform.position.y - pose.w) > .01f || Mathf.Abs(Mathf.Asin(-observer.transform.forward.y) * Mathf.Rad2Deg - cameraPitch) > .01f)
                    {
                        throw new InvalidOperationException("Perspective follow, pitch or height");
                    }

                    for (int i = 0; i < aoi.Count; i++)
                    {
                        int old = aoi.Index, rebuildBefore = rebuilds, countBefore = ActiveCount;
                        Switch(i);
                        Evaluate();
                        if (i != old && (rebuilds != rebuildBefore + 1 || lastResetReturns != countBefore || lastResetRents != ActiveCount))
                        {
                            throw new InvalidOperationException("Adapter switch failed to completely recreate exact active leases");
                        }

                        if (i == old && rebuilds != rebuildBefore)
                        {
                            throw new InvalidOperationException("Same adapter rebuilt");
                        }

                        for (int id = 0; id < Count; id++)
                        {
                            var e = entities[id];
                            var expected = entityDataAtStart[id];
                            if (e.EntityId != id + 1L || e.EntityId != expected.EntityId || !e.Position.Equals(expected.Position) || e.Radius != expected.Radius || e.Position.x != (id % config.Side + .5f) * config.Spacing || e.Position.z != (id / config.Side + .5f) * config.Spacing || !e.Bounds.Equals(frustumBounds[id]))
                            {
                                throw new InvalidOperationException("Logical entity data changed across move/rebuild or did not derive bounds");
                            }

                            var p = e.Position;
                            float dx = p.x - Target.x, dz = p.z - Target.y;
                            if (dx * dx + dz * dz > config.Activation * config.Activation)
                            {
                                baseline[id] = -1;
                            }
                            else if (UsesGrid)
                            {
                                double cell = config.Inner * 2.0 / 3.0;
                                double cx = (Math.Floor(Target.x / cell) + .5) * cell;
                                double cz = (Math.Floor(Target.y / cell) + .5) * cell;
                                double axis = Math.Max(Math.Abs(p.x - cx), Math.Abs(p.z - cz));
                                baseline[id] = axis <= config.Inner ? 2 : axis <= config.Inner + config.Buffer ? 1 : 0;
                            }
                            else
                            {
                                float distance = Mathf.Sqrt(dx * dx + dz * dz);
                                baseline[id] = distance <= config.Inner ? 2 : distance <= config.Inner + config.Buffer ? 1 : 0;
                            }

                            if (zones[id] != baseline[id] || presentation.State(id) != (byte)((baseline[id] + 1) * 85))
                            {
                                throw new InvalidOperationException(CandidateName + " wrong ID or shader-mask entry " + id + " want " + baseline[id] + " got " + zones[id]);
                            }
                        }

                        if (ActiveCount >= Count || Visible <= 0 || Buffered <= 0 || Outside <= 0)
                        {
                            throw new InvalidOperationException("Tricolor/activation counts invalid");
                        }

                        if (pose.x == 100f && i < 2)
                        {
                            showBlack = true;
                            Evaluate();
                            PublishWorld();
                            if (presentation.LiveObjects != ActiveCount || presentation.BoundObjects != ActiveCount || RenderedCount > ActiveCount || Outside <= 0)
                            {
                                throw new InvalidOperationException("Visible renderer counts invalid");
                            }

                            var stateBefore = StatePublishes;
                            showBlack = false;
                            Evaluate();
                            PublishWorld();
                            if (StatePublishes != stateBefore || presentation.ShowBlack || Outside <= 0)
                            {
                                throw new InvalidOperationException("Black-hide changed authoritative policy state or failed to update shader");
                            }
                        }

                        log.Add($"{CandidateName} target=({pose.x},{pose.y}) yaw={pose.z} height={pose.w}m white={Visible} red={Buffered} black={Outside} active={ActiveCount} candidates={BroadCount} verified per ID");
                    }
                }

                PanTo(new Vector2(100, 100));
                SetHome();
                PanTo(new Vector2(180, 20));
                ReturnHome();
                if (player.EntityId != actorId || player.Position.x != home.x || player.Position.z != home.y)
                {
                    throw new InvalidOperationException("Observer identity / coordinate mismatch");
                }

                log.Add("EntityData verified configured persistent stable IDs/positions across adapter and position changes; observer position follows pan");
                if (Target != home)
                {
                    throw new InvalidOperationException("Return failed");
                }

                SetYaw(0);
                SetCameraHeight(42);
            }
            catch (Exception ex)
            {
                error = ex.ToString();
                log.Add(error);
                Debug.LogException(ex);
            }

            bool guarded = Array.IndexOf(Environment.GetCommandLineArgs(), "-aoi-guarded") >= 0;
            if (error == null && guarded)
            {
                Switch(0);
                PanTo(new Vector2(100, 100));
                SetYaw(0);
                SetCameraHeight(25);
                showBlack = false;
                yield return new WaitForSecondsRealtime(.4f);
                int up = StatePublishes, frameStart = Time.frameCount, tiles = StaticTilesBuilt;
                File.WriteAllText(Path.Combine(dir, "GuardedPhase.txt"), "Idle");
                yield return new WaitForSecondsRealtime(6f);
                if (StatePublishes != up || Time.frameCount - frameStart < 20)
                {
                    error = "Idle uploads or lack of advancing frames";
                }

                log.Add($"Idle 6s frames={Time.frameCount - frameStart} StatePublishes={StatePublishes - up} pooledMeshes={tiles} enabledTiles={GuardedVisibleTileCount}");
                File.WriteAllText(Path.Combine(dir, "GuardedPhase.txt"), "Motion");
                double started = Time.realtimeSinceStartupAsDouble;
                int startUploads = StatePublishes, startChanges = totalStateChanges, startQueries = TotalQueries;
                var frameMs = new List<double>(2500);
                var queryMs = new List<double>(2500);
                var classifyMs = new List<double>(2500);
                var publishMs = new List<double>(2500);
                var lagMs = new List<double>(2500);
                var eoff = new WaitForEndOfFrame();
                int maxFramesLag = 0, lastQueries = TotalQueries;
                while (Time.realtimeSinceStartupAsDouble - started < 8.0)
                {
                    float t = (float)(Time.realtimeSinceStartupAsDouble - started);
                    PanTo(new Vector2(100 + t * 4, 100 + Mathf.Sin(t) * 6));
                    SetYaw(t * 5);
                    yield return null;
                    yield return eoff;
                    frameMs.Add(Time.unscaledDeltaTime * 1000d);
                    if (lastQueries != TotalQueries)
                    {
                        queryMs.Add(QueryMs);
                        classifyMs.Add(ClassifyMs);
                        lastQueries = TotalQueries;
                    }

                    publishMs.Add(SubmitMs);
                    lagMs.Add(publishLagMs);
                    maxFramesLag = Math.Max(maxFramesLag, publishedFrame - evaluatedFrame);
                    if (presentation.LiveObjects != ActiveCount || presentation.BoundObjects != ActiveCount)
                    {
                        error = "GameObject pool did not trim unmatched exits";
                    }

                    if (publishedFrame != evaluatedFrame)
                    {
                        error = "World presentation missed classification frame";
                    }
                }

                if (StatePublishes <= startUploads || tiles != StaticTilesBuilt)
                {
                    error = "Motion did not update state or rebuilt mesh";
                }

                log.Add($"Motion 8s samples={frameMs.Count} adapterQueries={TotalQueries - startQueries} changedStates={totalStateChanges - startChanges} StatePublishes={StatePublishes - startUploads} pooledMeshRebuilds={StaticTilesBuilt - tiles} publishFrameLagMax={maxFramesLag}");
                LogStats(log, "Frame wall", frameMs);
                LogStats(log, "Query", queryMs);
                LogStats(log, "Classification", classifyMs);
                LogStats(log, "State publish", publishMs);
                LogStats(log, "Evaluate-to-publish", lagMs);
                File.WriteAllText(Path.Combine(dir, "GuardedPhase.txt"), "YawOnly");
                var yawQueries = TotalQueries;
                var yawUploads = StatePublishes;
                SetYaw(82);
                yield return null;
                yield return eoff;
                if (TotalQueries != yawQueries || StatePublishes != yawUploads)
                {
                    error = "Pure camera rotation caused spatial query or upload";
                }

                log.Add($"Yaw only queries={TotalQueries - yawQueries} StatePublishes={StatePublishes - yawUploads}");
                File.WriteAllText(Path.Combine(dir, "GuardedPhase.txt"), "DebugBlack");
                showBlack = true;
                dirty = true;
                yield return new WaitForSecondsRealtime(.4f);
                if (!presentation.ShowBlack || Outside <= 0)
                {
                    error = "Debug black shader is not enabled";
                }

                yield return new WaitForSecondsRealtime(4f);
                showBlack = false;
                dirty = true;
                yield return new WaitForSecondsRealtime(.4f);
                if (presentation.ShowBlack)
                {
                    error = "Hidden outside shader is not enabled";
                }

                File.WriteAllText(Path.Combine(dir, "GuardedPhase.txt"), "RecoveredIdle");
                int resumedUploads = StatePublishes, resumedFrame = Time.frameCount;
                yield return new WaitForSecondsRealtime(3f);
                if (StatePublishes != resumedUploads || Time.frameCount - resumedFrame < 10)
                {
                    error = "Recovered idle uploaded or did not advance";
                }

                log.Add($"RecoveredIdle 3s frames={Time.frameCount - resumedFrame} StatePublishes={StatePublishes - resumedUploads}");
                log.Add($"Presentation startup {tileBuildMs:F3}ms cold one-time; rate untouched: targetFrameRate={Application.targetFrameRate}, vSync={QualitySettings.vSyncCount}");
                File.WriteAllText(Path.Combine(dir, "GuardedPhase.txt"), "WorldPixels");
                Switch(0);
                PanTo(new Vector2(100, 100));
                SetYaw(0);
                SetCameraHeight(42);
                yield return null;
                yield return eoff;
                for (int mode = 0; mode < AoiPresentation.Modes.Length; mode++)
                {
                    int old = RendererMode, countBefore = ActiveCount, rebuildBefore = rebuilds;
                    if (!SwitchRenderer(mode))
                    {
                        if (RendererMode != old || rebuilds != rebuildBefore || ActiveCount != countBefore)
                        {
                            error = "Unsupported renderer changed current state";
                        }

                        log.Add("UNSUPPORTED " + AoiPresentation.Modes[mode] + ": " + rendererError);
                        continue;
                    }

                    dirty = true;
                    yield return null;
                    yield return eoff;
                    if (mode != old && (rebuilds != rebuildBefore + 1 || lastResetReturns != countBefore || lastResetRents != ActiveCount))
                    {
                        error = "Renderer switch failed to completely recreate exact active leases";
                    }

                    if (mode == old && rebuilds != rebuildBefore)
                    {
                        error = "Same renderer rebuilt";
                    }

                    log.Add($"Renderer mode {old}→{mode}, rebuild delta={rebuilds - rebuildBefore}, returns={lastResetReturns}, rents={lastResetRents}");
                    if (mode == 0 && presentation.BoundObjects != ActiveCount)
                    {
                        error = "Default GameObject lease view count mismatch";
                    }

                    var show = CountRenderedColors(true);
                    var hide = CountRenderedColors(false);
                    log.Add($"{AoiPresentation.Modes[mode]}: offscreen 320×180 world pixels (white, red, black) debug={show} hidden={hide}");
                    if (show.x < 20 || show.y < 20 || show.z < 20 || hide.x < 20 || hide.y < 20 || hide.z > show.z / 4)
                    {
                        error = "Actual renderer pixels absent or black-hide ineffective in " + AoiPresentation.Modes[mode];
                    }
                }
            }

            if (error == null)
            {
                log.Add("PASS actual Unity four-module AOI / authoritative state scene; renderer=" + SystemInfo.graphicsDeviceType + " resolution=" + Screen.width + "x" + Screen.height);
            }
            else
            {
                log.Add("FAIL " + error);
            }

            File.WriteAllLines(Path.Combine(dir, "UnityMemorySmoke.txt"), log);
            Debug.Log("AOITest guarded memory smoke " + (error == null ? "PASS" : "FAIL"));
#if UNITY_EDITOR
            if (guarded)
            {
                UnityEditor.EditorApplication.Exit(error == null ? 0 : 6);
            }
#endif
        }
    }
}
