using UnityEngine;

namespace AOITest
{
    /// <summary>AOI 演示的操作面板、小地图和诊断开关。</summary>
    public sealed partial class AoiDemo
    {
        private void OnGUI()
        {
            if (aoi == null || ParameterProbe)
            {
                return;
            }

            // Map stays in screen pixels; scale the complete operation panel (including dropdown and hit areas).
            Overview();
            Matrix4x4 old = GUI.matrix;
            float scale = PanelScale(Screen.width, Screen.height);
            GUI.matrix = Matrix4x4.TRS(new Vector3(Screen.width - 455 * scale - 12, 12 - 12 * scale, 0), Quaternion.identity, new Vector3(scale, scale, 1));
            var p = new Rect(0, 12, 455, PanelHeight);
            bool priorEnabled = GUI.enabled;
            GUI.enabled = priorEnabled && !benchmarkRunning;
            try
            {
                GUI.Box(p, $"AOI Test  |  {Side:F0} × {Side:F0} m / {Count:N0} entities");
                if (!selector.Draw(p, CandidateName, aoi.Count, aoi.At, Switch))
                {
                    GUI.Label(new Rect(p.x + 10, 66, p.width - 20, 22), $"Inside {Visible:N0}  |  Preview {Buffered:N0}  |  Outside {Outside:N0}");
                    GUI.Label(new Rect(p.x + 10, 87, p.width - 20, 22), CameraBucketMode ? (observerHistory != null ? $"004.2 combined {cameraBucketMs:F3} ms | Cand {BroadCount:N0}" : $"003 Bucket+zone {cameraBucketMs:F3} ms | Plane {(preciseFrustum ? cameraPlaneMs.ToString("F3") : "N/A")} | Cand {BroadCount:N0}") : $"Query {QueryMs:F3} ms | Classify {ClassifyMs:F3} ms | Cand {BroadCount:N0}");
                    GUI.Label(new Rect(p.x + 10, 108, p.width - 20, 22), $"Build {BuildMs:F2} ms | Update {aoi.IndexUpdateMs:F3} ms | Present {SubmitMs:F3} ms");
                    GUI.Label(new Rect(p.x + 10, 129, p.width - 20, 22), CameraBucketMode ? $"Leases {ActiveCount:N0}/{leases.Capacity:N0} | Alive {AliveCount:N0} | Plane cache {(preciseFrustum && cameraInterest != null ? cameraInterest.LastPlaneTests.ToString("N0") : "N/A")}" : $"Active {config.Activation:F1}m {ActiveCount:N0} | Alive {AliveCount:N0}/{entities.Count:N0} | Camera {InCamera:N0}");
                    GUI.Label(new Rect(p.x + 10, 226, p.width - 20, 21), CameraBucketMode && cameraInterest != null ? $"Display {RenderedCount:N0} | Wait {leases.PendingInside:N0}+{cameraInterest.CapacityDenied:N0}(cap) | Prefetch(sim) {cameraInterest.PrefetchedCount:N0}" : UsesGrid ? $"Green {2 * config.Inner:F1}m square / amber +{config.Buffer:F1}m / blue {config.Activation:F1}m" : $"Green {config.Inner:F1}m / amber {config.Inner + config.Buffer:F1}m / blue {config.Activation:F1}m");
                    if (CameraBucketMode)
                    {
                        bool nextPrecise = GUI.Toggle(new Rect(p.x + 10, 248, 280, 20), preciseFrustum, "Precise frustum (actual Bounds)");
                        if (nextPrecise != preciseFrustum)
                        {
                            preciseFrustum = nextPrecise;
                            dirty = true;
                        }
                    }
                    else
                    {
                        bool nextBlack = GUI.Toggle(new Rect(p.x + 10, 248, 220, 20), showBlack, "Show black outside AOI");
                        if (nextBlack != showBlack)
                        {
                            showBlack = nextBlack;
                            dirty = true;
                            presentation.SetBlack(showBlack);
                        }
                    }

                    GUI.Label(new Rect(p.x + 10, 269, 165, 20), $"Camera {EffectiveCameraHeight:F0}m / {EffectivePitch:F0}°");
                    bool wasChanged = GUI.changed;
                    GUI.changed = false;
                    float h = GUI.HorizontalSlider(new Rect(p.x + 183, 274, 250, 15), EffectiveCameraHeight, 8, 65);
                    bool heightChanged = GUI.changed;
                    GUI.changed |= wasChanged;
                    if (heightChanged && Mathf.Abs(h - EffectiveCameraHeight) > .01f)
                    {
                        SetCameraHeight(h);
                    }

                    bool f = GUI.Toggle(new Rect(p.x + 10, 152, 200, 22), freeYaw, "Free yaw (Q/E)");
                    if (f != freeYaw)
                    {
                        freeYaw = f;
                    }

                    measureEvery = GUI.Toggle(new Rect(p.x + 205, 152, 180, 22), measureEvery, "Measure every frame");
                    if (GUI.Button(new Rect(p.x + 10, 180, 105, 24), "Set home (F)"))
                    {
                        SetHome();
                    }

                    if (GUI.Button(new Rect(p.x + 119, 180, 139, 24), "Return to home"))
                    {
                        ReturnHome();
                    }

                    if (GUI.Button(new Rect(p.x + 262, 180, 122, 24), LifecyclePending ? "Vision: unavailable" : vision && vision.enabled ? "Vision: On" : "Vision: Off"))
                    {
                        ToggleVision();
                    }

                    if (LifecyclePending || lifecycle != null && !(vision && vision.enabled))
                    {
                        GUI.Label(new Rect(p.x + 10, 205, p.width - 20, 20), $"Dead {DeadCount:N0} | Deaths {DeathCount:N0} | Respawns {RespawnCount:N0}");
                    }
                    else if (vision && vision.enabled)
                    {
                        GUI.Label(new Rect(p.x + 10, 205, p.width - 20, 20), vision.Summary);
                    }

                    int mode = GUI.Toolbar(new Rect(p.x + 10, 290, p.width - 20, 25), RendererMode, new[] { "GameObject", "GPU indirect", "Pooled Mesh" });
                    if (mode != RendererMode)
                    {
                        SwitchRenderer(mode);
                    }

                    string status = rendererError ?? $"{AoiPresentation.Modes[RendererMode]} | GO live {presentation.LiveObjects:N0} / bound {presentation.BoundObjects:N0} / {leases.Capacity:N0} slots";
                    GUI.Label(new Rect(p.x + 10, 315, p.width - 20, 19), status);
                    moveEntities = GUI.Toggle(new Rect(p.x + 10, 340, 155, 22), moveEntities, "Moving entities");
                    if (GUI.Button(new Rect(p.x + 170, 340, 190, 22), "Run moving benchmark"))
                    {
                        RunMovingBenchmark();
                    }

                    GUI.Label(new Rect(p.x + 10, 365, 285, 22), benchmarkStatus + " | probes " + (motion?.BoundaryProbes ?? 0));
                    showExtremes = GUI.Toggle(new Rect(p.x + 310, 365, 130, 22), showExtremes, "Extremes");
                    if (!CameraBucketMode && showExtremes && liveStats != null)
                    {
                        if (GUI.Button(new Rect(p.x + 10, 390, 25, 22), "<"))
                        {
                            selectedMetric = (selectedMetric + metricNames.Length - 1) % metricNames.Length;
                            nextStatsText = 0;
                        }

                        if (GUI.Button(new Rect(p.x + 420, 390, 25, 22), ">"))
                        {
                            selectedMetric = (selectedMetric + 1) % metricNames.Length;
                            nextStatsText = 0;
                        }

                        var stat = liveStats[selectedMetric];
                        GUI.Label(new Rect(p.x + 40, 390, 380, 22), stat.Name + $" | n={stat.Count} min={stat.Min:F3} max={stat.Max:F3}");
                        RefreshExtremeText();
                        GUI.Label(new Rect(p.x + 10, 416, 210, 22), "Highest 5 (value @ frame)");
                        GUI.Label(new Rect(p.x + 230, 416, 210, 22), "Lowest 5 (value @ frame)");
                        GUI.Label(new Rect(p.x + 10, 438, 210, 100), liveTop);
                        GUI.Label(new Rect(p.x + 230, 438, 210, 100), liveBottom);
                    }
                }
            }
            finally
            {
                GUI.enabled = priorEnabled;
                GUI.matrix = old;
            }
        }

        private BoundingSphere[] visionSpheres;
        private void ToggleVision()
        {
            if (LifecyclePending)
            {
                return;
            }

            if (vision && vision.enabled)
            {
                vision.enabled = false;
                return;
            }

            if (visionSpheres == null || lifecycle != null)
            {
                visionSpheres = new BoundingSphere[Count];
                for (int i = 0; i < Count; i++)
                {
                    visionSpheres[i] = new BoundingSphere(entities[i].Center, frustumBounds[i].extents.magnitude);
                }
            }

            if (!vision)
            {
                vision = gameObject.AddComponent<AoiVisionValidation.VisionCullingDiagnostic>();
            }

            vision.enabled = true;
            vision.Configure(observer, null, visionSpheres);
        }

        private Vector2 OnMap(Rect r, Vector2 v) => new Vector2(r.x + v.x * r.width / Side, r.y + (1 - v.y / Side) * r.height);
        private void Overview()
        {
            float n = MapWidth(Screen.width, Screen.height);
            Rect r = new Rect(17, 37, n, n);
            GUI.Box(new Rect(r.x - 5, r.y - 25, n + 10, n + 42), CameraBucketMode ? "Region history (drag view)" : "Overview: drag the view");
            float extent = config.TextureExtent / config.Size;
            GUI.DrawTexture(new Rect(r.x, r.y + r.height * (1 - extent), r.width * extent, r.height * extent), MapTexture);
            Vector2 c = OnMap(r, Target), a = OnMap(r, home);
            GUI.DrawTexture(new Rect(c.x - 4, c.y - 4, 9, 9), cyan);
            GUI.DrawTexture(new Rect(a.x - 4, a.y - 4, 9, 9), pink);
            if (!CameraBucketMode)
            {
                var fringe = OnMap(r, Target + new Vector2(0, config.Inner + config.Buffer));
                GUI.DrawTexture(new Rect(fringe.x - 2, fringe.y - 2, 5, 5), blue);
            }

            var ev = Event.current;
            if (ev.button != 0)
            {
                return;
            }

            if (ev.type == EventType.MouseDown && r.Contains(ev.mousePosition))
            {
                mapDragging = true;
                dragOffset = Vector2.Distance(c, ev.mousePosition) < 12 ? c - ev.mousePosition : Vector2.zero;
            }

            if (mapDragging && (ev.type == EventType.MouseDown || ev.type == EventType.MouseDrag || ev.type == EventType.MouseUp))
            {
                var p = ev.mousePosition + dragOffset;
                PanTo(new Vector2((p.x - r.x) * Side / r.width, (1 - (p.y - r.y) / r.height) * Side));
                if (ev.type == EventType.MouseUp)
                {
                    mapDragging = false;
                }

                ev.Use();
            }
        }
    }
}
