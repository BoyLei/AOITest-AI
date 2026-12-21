using System;
using System.Collections.Generic;
using UnityEngine;
using Stopwatch = System.Diagnostics.Stopwatch;

namespace AOITest
{
    /// <summary>
    /// 表示实体在客户端 AOI 中的三种分类状态。
    /// </summary>
    public enum DemoAoiState
    {
        Outside = 0,
        Preview = 1,
        Inside = 2
    }

    /// <summary>
    /// 协调实体数据、AOI 查询、表现租约、相机与演示生命周期。
    /// </summary>
    public sealed partial class AoiDemo : MonoBehaviour
    {
        public const int Bins = 16;
        public const float DefaultPitch = 40f, DefaultHeight = 20f;
        [SerializeField]
        private Shader capsuleShader;
        [SerializeField]
        private Camera observer;
        [Header("World and capsule data (live)")]
        [SerializeField, Range(20, 400)]
        private float mapSize = 200;
        [SerializeField, Range(.5f, 10)]
        private float monsterSpacing = 1.5f;
        [SerializeField, Range(.2f, 5)]
        private float capsuleHeight = 1.2f;
        [SerializeField, Min(.05f)]
        private float minimumRadius = .2f, maximumRadius = .5f;
        [Header("AOI distances (live)")]
        [SerializeField, Min(.1f)]
        private float innerRadius = 10f;
        [SerializeField, Min(0)]
        private float bufferWidth = 2f;
        [SerializeField, Min(1)]
        private float creationRadius = 30f;
        [Header("Camera and input (live)")]
        [SerializeField, Range(8, 65)]
        private float cameraHeight = DefaultHeight;
        [SerializeField, Range(15, 85)]
        private float cameraPitch = DefaultPitch;
        [SerializeField, Range(-30, 30), Tooltip("相机自身俯仰偏移，旋转时位置不变；正值向下。")]
        private float cameraLocalPitch;
        [SerializeField, Range(30, 100)]
        private float cameraFieldOfView = 60;
        [SerializeField, Range(0, 360)]
        private float yaw;
        [SerializeField, Range(0, 1000)]
        private float moveSpeed = 32, yawSpeed = 70;
        [SerializeField]
        private bool freeYaw, measureEvery, showBlack = true;
        [Header("Dynamic benchmark")]
        [SerializeField]
        private bool moveEntities = true;
        [SerializeField]
        private int motionSeed = 20261221;
        [SerializeField, Range(0, 100)]
        private int motionPercent = 100;

        [Header("UI (live)")]
        [SerializeField, Range(.5f, 3)]
        private float uiScale = 2.5f;
        [SerializeField, Range(100, 450)]
        private float minimapSize = 450;
        [SerializeField, Range(.05f, 1)]
        private float minimapRefreshSeconds = .2f;
        [SerializeField, Range(0, 5)]
        private int selectedAlgorithm;
        [SerializeField, Range(0, 2)]
        private int selectedRenderer;
        // Test probe uses real frame dispatch but excludes unrelated physical input and GUI.
        [NonSerialized]
        public bool ParameterProbe;
        private AoiConfig config;
        private AoiConfig ReadConfig() => new AoiConfig(mapSize, monsterSpacing, capsuleHeight, minimumRadius, maximumRadius, innerRadius, bufferWidth, creationRadius);
        // Editor help text reports the exact effective values without mutating serialized inputs.
        public string ConfigurationAdjustment()
        {
            var v = ReadConfig();
            var changes = new List<string>();
            if (v.Size != mapSize || v.Spacing != monsterSpacing || v.Height != capsuleHeight || v.MinRadius != minimumRadius || v.MaxRadius != maximumRadius)
            {
                changes.Add($"World / capsule effective: {v.Size:G5}m, spacing {v.Spacing:G5}m, height {v.Height:G5}m, radius {v.MinRadius:G5}–{v.MaxRadius:G5}m.");
            }

            if (v.Inner != innerRadius || v.Buffer != bufferWidth || v.Activation != creationRadius)
            {
                changes.Add($"AOI effective: inner {v.Inner:G5}m, buffer {v.Buffer:G5}m, creation {v.Activation:G5}m. Creation covers the worst-case grid corner; memory cap = min(MapTexture size, 30 × spacing). Your inputs are preserved.");
            }

            if (EffectiveCameraHeight != cameraHeight || EffectivePitch != cameraPitch || EffectiveLocalPitch != cameraLocalPitch || EffectiveFov != cameraFieldOfView || EffectiveYaw != yaw || EffectiveMoveSpeed != moveSpeed || EffectiveYawSpeed != yawSpeed)
            {
                changes.Add($"Camera / input effective: height {EffectiveCameraHeight:G5}, pitch {EffectivePitch:G5}, local pitch {EffectiveLocalPitch:G5}, FOV {EffectiveFov:G5}, yaw {EffectiveYaw:G5}, move {EffectiveMoveSpeed:G5}, yaw speed {EffectiveYawSpeed:G5}.");
            }

            if (EffectiveUiScale != uiScale || EffectiveMinimapSize != minimapSize || EffectiveMinimapInterval != minimapRefreshSeconds)
            {
                changes.Add($"UI effective: scale {EffectiveUiScale:G5}, minimap {EffectiveMinimapSize:G5}, interval {EffectiveMinimapInterval:G5}.");
            }

            if (!string.IsNullOrEmpty(rendererError))
            {
                changes.Add(rendererError);
            }

            return string.Join("\n", changes);
        }

        private float EffectiveCameraHeight => AoiConfig.FiniteClamp(cameraHeight, 8, 65, DefaultHeight);
        private float EffectivePitch => AoiConfig.FiniteClamp(cameraPitch, 15, 85, DefaultPitch);
        private float EffectiveLocalPitch => AoiConfig.FiniteClamp(cameraLocalPitch, -30, 30, 0);
        private float EffectiveFov => AoiConfig.FiniteClamp(cameraFieldOfView, 30, 100, 60);
        private float EffectiveYaw => AoiConfig.FiniteClamp(yaw, 0, 360, 0);
        private float EffectiveMoveSpeed => AoiConfig.FiniteClamp(moveSpeed, 0, 1000, 32);
        private float EffectiveYawSpeed => AoiConfig.FiniteClamp(yawSpeed, 0, 1000, 70);
        private float EffectiveUiScale => AoiConfig.FiniteClamp(uiScale, .5f, 3, 2.5f);
        private float EffectiveMinimapSize => AoiConfig.FiniteClamp(minimapSize, 100, 450, 450);
        private float EffectiveMinimapInterval => AoiConfig.FiniteClamp(minimapRefreshSeconds, .05f, 1, .2f);
        private int Count => config.Count;
        private float Side => config.Size;

        private float lastCameraHeight, lastPitch, lastLocalPitch, lastFov, lastYaw;
        private bool lastShowBlack;
        public Camera Observer => observer;
        public Vector2 Target => new Vector2(player.Position.x, player.Position.z);
        public string CandidateName => aoi?.Name;
        public bool UsesGrid => aoi != null && aoi.UsesGrid;
        public int Visible { get; private set; }
        public int Buffered { get; private set; }
        public int ActiveCount => leases.Active.Count;
        public int Outside => ActiveCount - Visible - Buffered;
        public int InCamera { get; private set; }
        public int RenderedCount { get; private set; }
        public int ShaderUpdates { get; private set; }
        public int StaticTilesBuilt => presentation?.MeshCount ?? 0;
        public int GuardedVisibleTileCount => StaticTilesBuilt;
        private int RendererMode => presentation.Mode;
        public int BroadCount => aoi.BroadCount;

        // No lease is separate from classification. The -1 upload sentinel is private.
        public DemoAoiState GetAoiState(int index) => zones[index] < 0 ? DemoAoiState.Outside : (DemoAoiState)zones[index];
        public bool HasCapsuleViewLease(int index) => leases.Slot(index) >= 0;
        public double QueryMs => aoi.QueryMs;
        public double ClassifyMs { get; private set; }
        public double SubmitMs { get; private set; }
        private double BuildMs => aoi.BuildMs;

        private EntityCatalog entities;
        private readonly ObserverData player = new ObserverData(-1, new Vector3(100, 0, 100));
        private Bounds[] frustumBounds;
        private Bounds[] nextMotionBounds;
        private EntityMotion motion;
        private bool legacySmoke, benchmarkRunning;
        private bool MotionEnabled => moveEntities && motionPercent > 0 && !ParameterProbe && !legacySmoke;
        private double motionMs, leaseMs, frustumMs;
        private long liveAllocatedBefore;
        private bool liveAllocationAvailable;
        private int frameChanges, frameRents, frameReturns;
        private int lastMotionSeed, lastMotionPercent;
        private int[] zones;
        private readonly Plane[] inside = new Plane[6];
        private CapsuleLeases leases;
        private readonly AoiSelector selector = new AoiSelector();
        private SelectedAoi aoi;
        private AoiPresentation presentation;
        private Shader flatShader;
        private string rendererError;
        private int rebuilds, lastResetReturns, lastResetRents;
        private bool rebuilding;
        private int retiredStatePublishes;
        private Vector2 lastAoiTarget = new Vector2(float.NaN, float.NaN);
        private bool backendChanged = true;
        private int StatePublishes => retiredStatePublishes + presentation.StateUploads;
        private int TotalQueries => aoi.Queries;

        private int totalStateChanges;
        private bool priorBackground, ownsFrameSettings;
        private double stateTimestamp, publishLagMs, tileBuildMs;
        private int evaluatedFrame = -1, publishedFrame = -1;
        private Texture2D MapTexture => presentation.Map;

        private Texture2D cyan, blue, pink;
        private Vector2 home = new Vector2(100, 100), dragOffset;
        private bool mapDragging, dirty = true;
        private AoiVisionValidation.VisionCullingDiagnostic vision;
        public void Configure(Camera camera, Shader shader)
        {
            observer = camera;
            capsuleShader = shader;
        }

        internal static double Elapsed(long start) => (Stopwatch.GetTimestamp() - start) * 1000d / Stopwatch.Frequency;
        public static Mesh MakeCapsule(float r, float height = 1.2f)
        {
            const int N = 8, S = 3;
            int rings = 2 * (S + 1);
            var v = new Vector3[rings * N];
            var indices = new int[(rings - 1) * N * 6];
            for (int row = 0; row < rings; row++)
            {
                bool bottom = row <= S;
                int local = bottom ? row : row - (S + 1);
                float t = (bottom ? -Mathf.PI / 2 : 0) + local * (Mathf.PI / 2 / S);
                float y = (bottom ? -(height * .5f - r) : (height * .5f - r)) + r * Mathf.Sin(t);
                float xz = r * Mathf.Cos(t);
                for (int j = 0; j < N; j++)
                {
                    float a = 2 * Mathf.PI * j / N;
                    v[row * N + j] = new Vector3(xz * Mathf.Cos(a), y, xz * Mathf.Sin(a));
                }
            }

            int k = 0;
            for (int row = 0; row < rings - 1; row++)
            {
                for (int j = 0; j < N; j++)
                {
                    int a = row * N + j, b = row * N + (j + 1) % N, c = a + N, d = b + N;
                    indices[k++] = a;
                    indices[k++] = c;
                    indices[k++] = b;
                    indices[k++] = b;
                    indices[k++] = c;
                    indices[k++] = d;
                }
            }

            var mesh = new Mesh
            {
                name = "Spherical caps r=" + r.ToString("F2")
            };
            mesh.vertices = v;
            mesh.triangles = indices;
            mesh.RecalculateNormals();
            mesh.RecalculateBounds();
            return mesh;
        }

        private Texture2D Tile(Color color)
        {
            var t = new Texture2D(1, 1);
            t.SetPixel(0, 0, color);
            t.Apply();
            return t;
        }

        private void Start()
        {
            Shader shader = capsuleShader ? capsuleShader : Shader.Find("AOITest/CapsuleColor");
            if (!shader)
            {
                throw new InvalidOperationException("AOITest flat visualization shader missing");
            }

            flatShader = shader;
            legacySmoke = Array.IndexOf(Environment.GetCommandLineArgs(), "-aoi-smoke") >= 0;
            priorBackground = Application.runInBackground;
            ownsFrameSettings = true;
            Application.runInBackground = ParameterProbe || Array.IndexOf(Environment.GetCommandLineArgs(), "-aoi-guarded") >= 0;
            observer.allowHDR = false;
            observer.allowMSAA = false;
            observer.renderingPath = RenderingPath.Forward;
            RebuildWorld(ReadConfig());
            CameraPose();
            Evaluate();
            PublishWorld();
            cyan = Tile(new Color(.0f, .85f, .82f));
            blue = Tile(new Color(.24f, .49f, .98f));
            pink = Tile(new Color(.96f, .27f, .64f));
            if (Array.IndexOf(Environment.GetCommandLineArgs(), "-aoi-smoke") >= 0)
            {
                StartCoroutine(Smoke());
            }
        }

        private void RebuildWorld(AoiConfig next)
        {
            if (presentation != null)
            {
                retiredStatePublishes += presentation.StateUploads;
                presentation.Dispose();
            }

            if (vision)
            {
                vision.enabled = false;
                Destroy(vision);
                vision = null;
            }

            visionSpheres = null;
            config = next;
            // Inspector fields are requested inputs, never overwritten by runtime normalization.
            entities = new EntityCatalog(next);
            frustumBounds = entities.BuildIndexBounds();
            motion = MotionEnabled ? new EntityMotion(entities, new Vector2(next.Size * .5f, next.Size * .5f), motionSeed, motionPercent) : null;
            lastMotionSeed = motionSeed;
            lastMotionPercent = motionPercent;
            nextMotionBounds = motion != null ? new Bounds[next.Count] : null;
            motionMs = 0;
            ResetLiveStats();
            leases = new CapsuleLeases(next);
            zones = new int[next.Count];
            Array.Fill(zones, -1);
            aoi = new SelectedAoi(entities, frustumBounds, selectedAlgorithm);
            selectedAlgorithm = aoi.Index;
            long started = Stopwatch.GetTimestamp();
            presentation = new AoiPresentation(transform, flatShader, entities, observer);
            if (!presentation.Select(Mathf.Clamp(selectedRenderer, 0, 2)))
            {
                rendererError = presentation.RendererError;
                selectedRenderer = 0;
            }
            else
            {
                rendererError = null;
            }

            tileBuildMs = Elapsed(started);
            home = new Vector2(Mathf.Clamp(home.x, 0, Side), Mathf.Clamp(home.y, 0, Side));
            PanTo(Target);
            lastAoiTarget = new Vector2(float.NaN, float.NaN);
            backendChanged = dirty = true;
        }

        public void Switch(int index)
        {
            if (aoi == null || index < 0 || index >= aoi.Count || index == aoi.Index)
            {
                return;
            }

            if (ReplaceRepresentation(index, RendererMode))
            {
                selectedAlgorithm = index;
            }
            else
            {
                selectedAlgorithm = aoi.Index;
            }
        }

        private bool SwitchRenderer(int mode)
        {
            if (mode == RendererMode)
            {
                return true;
            }

            bool ok = ReplaceRepresentation(aoi.Index, mode);
            selectedRenderer = RendererMode;
            return ok;
        }

        private bool ReplaceRepresentation(int nextIndex, int nextMode)
        {
            // Prepare while old remains valid; preparation never enables a backend.
            var next = new AoiPresentation(transform, flatShader, entities, observer);
            next.HideUntilPublished();
            if (!next.Select(nextMode))
            {
                rendererError = next.RendererError;
                next.Dispose();
                return false;
            }

            try
            {
                if (nextIndex != aoi.Index && !aoi.Select(nextIndex))
                {
                    next.Dispose();
                    return false;
                }
            }
            catch
            {
                next.Dispose();
                throw;
            }

            retiredStatePublishes += presentation.StateUploads;
            presentation.Dispose(); // disables old roots and detaches any old GPU command now
            presentation = next;
            lastResetReturns = leases.Reset();
            lastResetRents = 0;
            Array.Fill(zones, -1);
            lastAoiTarget = new Vector2(float.NaN, float.NaN);
            backendChanged = dirty = rebuilding = true;
            rebuilds++;
            ResetLiveStats();
            rendererError = null;
            return true;
        }

        public void PanTo(Vector2 p)
        {
            player.Move(new Vector3(Mathf.Clamp(p.x, 0, Side), 0, Mathf.Clamp(p.y, 0, Side)));
            dirty = true;
        }

        public void SetYaw(float angle)
        {
            yaw = Mathf.Repeat(angle, 360f);
            dirty = true;
        }

        public void SetCameraHeight(float value)
        {
            cameraHeight = Mathf.Clamp(value, 8f, 65f);
            dirty = true;
        }

        public void ReturnHome()
        {
            PanTo(home);
        }

        public void SetHome()
        {
            home = Target;
            dirty = true;
        }

        private void CameraPose()
        {
            observer.orthographic = false;
            observer.fieldOfView = EffectiveFov;
            var focus = new Vector3(Target.x, config.Height * 0.5f, Target.y);
            Quaternion orbit = Quaternion.Euler(EffectivePitch, EffectiveYaw, 0f);
            float distance = (EffectiveCameraHeight - focus.y) / Mathf.Sin(EffectivePitch * Mathf.Deg2Rad);
            Vector3 position = focus - orbit * Vector3.forward * distance;
            // 先计算围绕主节点的轨道位置，再在相机原地叠加局部俯仰。
            Quaternion rotation = orbit * Quaternion.Euler(EffectiveLocalPitch, 0f, 0f);
            observer.transform.SetPositionAndRotation(position, rotation);
        }

        private int ZoneAt(Vector2 p, Vector2 center, bool square) => SelectedAoi.ZoneAt(p, center, square, config);
        private void SetZone(int id, int zone)
        {
            if (zones[id] == zone)
            {
                return;
            }

            zones[id] = zone;
            presentation.ZoneChanged(id, zone);
            totalStateChanges++;
        }

        private void AdvanceMotion(float deltaTime)
        {
            if (motion == null)
            {
                motionMs = 0;
                return;
            }

            long start = Stopwatch.GetTimestamp();
            motion.Advance(deltaTime, nextMotionBounds);
            motionMs = Elapsed(start);
            aoi.Update(nextMotionBounds);
            var old = frustumBounds;
            frustumBounds = nextMotionBounds;
            nextMotionBounds = old;
        }

        private void Evaluate()
        {
            int changesBefore = totalStateChanges;
            long frustumStart = Stopwatch.GetTimestamp();
            GeometryUtility.CalculateFrustumPlanes(observer, inside);
            frustumMs = Elapsed(frustumStart);
            long leaseStart = Stopwatch.GetTimestamp();
            bool move = !lastAoiTarget.Equals(Target);
            bool moving = motion != null;
            frameRents = frameReturns = 0;
            if (move || moving)
            {
                lastAoiTarget = Target;
                if (moving ? leases.MoveDynamic(Target, entities) : leases.Move(Target))
                {
                    frameRents = leases.AcquiredIds.Count;
                    frameReturns = leases.ReleasedIds.Count;
                    if (rebuilding)
                    {
                        lastResetRents = leases.AcquiredIds.Count;
                    }

                    presentation.ApplyLeases(leases);
                    foreach (int id in leases.ReleasedIds)
                    {
                        SetZone(id, -1);
                    }
                }
            }

            leaseMs = Elapsed(leaseStart);
            rebuilding = false;
            if (move || backendChanged || measureEvery || moving)
            {
                backendChanged = false;
                aoi.Query(Target);
                long start = Stopwatch.GetTimestamp();
                Visible = 0;
                Buffered = 0;
                foreach (int id in leases.Active)
                {
                    int zone = aoi.Zone(id, Target);
                    SetZone(id, zone);
                    if (zone == 2)
                    {
                        Visible++;
                    }
                    else if (zone == 1)
                    {
                        Buffered++;
                    }
                }

                ClassifyMs = Elapsed(start);
            }

            frustumStart = Stopwatch.GetTimestamp();
            InCamera = 0;
            foreach (int id in leases.Active)
            {
                if ((zones[id] > 0 || showBlack) && GeometryUtility.TestPlanesAABB(inside, frustumBounds[id]))
                {
                    InCamera++;
                }
            }

            frustumMs += Elapsed(frustumStart);
            frameChanges = totalStateChanges - changesBefore;
            evaluatedFrame = Time.frameCount;
            stateTimestamp = Time.realtimeSinceStartupAsDouble;
            dirty = false;
        }

        private void PublishWorld()
        {
            long start = Stopwatch.GetTimestamp();
            presentation.Publish(Target, UsesGrid, showBlack, leases, zones, motion != null);
            publishedFrame = Time.frameCount;
            ShaderUpdates++;
            RenderedCount = InCamera;
            publishLagMs = Math.Max(0, (Time.realtimeSinceStartupAsDouble - stateTimestamp) * 1000d);
            SubmitMs = Elapsed(start);
        }

        private void OnDestroy()
        {
            if (ownsFrameSettings)
            {
                Application.runInBackground = priorBackground;
            }

            gcFrameRecorder.Dispose();
            presentation?.Dispose();
            foreach (var item in new[]
            {
                cyan,
                blue,
                pink
            }

            )
            {
                if (item)
                {
                    Destroy(item);
                }
            }
        }

        private void Update()
        {
            if (aoi == null)
            {
                return;
            }

            if (benchmarkRunning)
            {
                return;
            }

            var nextConfig = ReadConfig();
            if (!config.Equals(nextConfig) || (motion != null) != MotionEnabled || lastMotionSeed != motionSeed || lastMotionPercent != motionPercent)
            {
                RebuildWorld(nextConfig);
            }

            if (Mathf.Clamp(selectedAlgorithm, 0, aoi.Count - 1) != aoi.Index)
            {
                Switch(Mathf.Clamp(selectedAlgorithm, 0, aoi.Count - 1));
            }

            if (Mathf.Clamp(selectedRenderer, 0, 2) != RendererMode)
            {
                SwitchRenderer(Mathf.Clamp(selectedRenderer, 0, 2));
            }

            if (lastCameraHeight != EffectiveCameraHeight || lastPitch != EffectivePitch || lastLocalPitch != EffectiveLocalPitch || lastFov != EffectiveFov || lastYaw != EffectiveYaw || lastShowBlack != showBlack)
            {
                dirty = true;
            }

            lastCameraHeight = EffectiveCameraHeight;
            lastPitch = EffectivePitch;
            lastLocalPitch = EffectiveLocalPitch;
            lastFov = EffectiveFov;
            lastYaw = EffectiveYaw;
            lastShowBlack = showBlack;
            if (!ParameterProbe && !benchmarkRunning && !selector.Expanded)
            {
                float x = (Input.GetKey(KeyCode.D) || Input.GetKey(KeyCode.RightArrow) ? 1 : 0) - (Input.GetKey(KeyCode.A) || Input.GetKey(KeyCode.LeftArrow) ? 1 : 0);
                float z = (Input.GetKey(KeyCode.W) || Input.GetKey(KeyCode.UpArrow) ? 1 : 0) - (Input.GetKey(KeyCode.S) || Input.GetKey(KeyCode.DownArrow) ? 1 : 0);
                float k = (Input.GetKey(KeyCode.E) ? 1 : 0) - (Input.GetKey(KeyCode.Q) ? 1 : 0);
                ApplyInput(x, z, k, Time.unscaledDeltaTime);
                if (Input.GetKeyDown(KeyCode.Home))
                {
                    ReturnHome();
                }

                if (Input.GetKeyDown(KeyCode.F))
                {
                    SetHome();
                }
            }

            bool viewportChanged = Mathf.Abs(lastAspect - observer.aspect) > .00001f;
            if (dirty || viewportChanged)
            {
                CameraPose();
            }

            liveAllocatedBefore = ReadAllocated();
            liveAllocationAvailable = liveAllocatedBefore >= 0;
            if (motion != null)
            {
                AdvanceMotion(Mathf.Min(Time.unscaledDeltaTime, .05f));
            }

            if (dirty || measureEvery || viewportChanged || motion != null)
            {
                Evaluate();
            }

            lastAspect = observer.aspect;
        }

        private void ApplyInput(float x, float z, float turn, float dt)
        {
            if (x != 0 || z != 0)
            {
                var d = Quaternion.Euler(0, EffectiveYaw, 0) * new Vector3(x, 0, z).normalized;
                PanTo(Target + new Vector2(d.x, d.z) * dt * EffectiveMoveSpeed);
            }

            if (freeYaw && turn != 0)
            {
                SetYaw(EffectiveYaw + turn * dt * EffectiveYawSpeed);
            }
        }

        private float MapWidth(float width, float height) => Mathf.Min(EffectiveMinimapSize, Mathf.Min(height * .35f, width * .33f));
        private float PanelScale(float width, float height) => Mathf.Max(.1f, Mathf.Min(EffectiveUiScale, (width - MapWidth(width, height) - 38) / 455f, (height - 24) / PanelHeight));
        private float lastAspect;
        private void LateUpdate()
        {
            if (aoi == null)
            {
                return;
            }

            if (evaluatedFrame == Time.frameCount && publishedFrame != evaluatedFrame)
            {
                PublishWorld();
            }

            presentation.RefreshMap(Time.realtimeSinceStartupAsDouble, EffectiveMinimapInterval);
            if (!benchmarkRunning)
            {
                RecordLiveStats();
            }
        }
    }
}
