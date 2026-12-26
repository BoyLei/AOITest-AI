using System;
using System.Collections.Generic;
using UnityEngine;
using Stopwatch = System.Diagnostics.Stopwatch;
using static AOITest.AoiDemo;

namespace AOITest
{
    /// <summary>
    /// 协调胶囊表现模式、状态可视化及地图更新。
    /// </summary>
    internal sealed class AoiPresentation : IDisposable
    {
        private const int Width = 128, SlotsPerMesh = 256;
        private readonly Transform transform;
        private readonly EntityCatalog entities;
        private readonly Vector4[] slotPixels;
        private readonly int capacity;
        private bool slotVisibilityMode;
        private readonly byte[] stateBytes;
        private readonly Color32[] mapPixels;
        private readonly Mesh[] batches;
        private AoiConfig Config => entities.Config;

        private readonly GameObject root;
        private Texture2D stateTexture, slotTexture;
        private readonly Camera camera;
        private readonly CapsuleGameObjects gameObjects;
        private CapsuleGpuInstanced gpu;
        private GameObject meshRoot;
        private bool modeDirty = true, showBlackNow;
        public int Mode { get; private set; }

        public static readonly string[] Modes =
        {
            "Unity GameObject",
            "GPU DrawInstanced (indirect)",
            "Persistent mesh (pooled DrawMesh equivalent)"
        };
        public int BoundObjects => gameObjects.BoundCount;
        public int CreatedObjects => gameObjects.CreatedCount;
        public int LiveObjects => gameObjects.LiveCount;
        public string RendererError { get; private set; }

        public readonly Texture2D Map;
        private Material ground, grid, innerOutline, outerOutline, activeOutline, playerMat, tileMat;
        private Mesh floor, minorGrid, majorGrid, squareInner, squareOuter, circleInner, circleOuter, circleActive;
        private Transform mainNode, contextInner, contextOuter, contextActive;
        private MeshFilter innerFilter, outerFilter;
        private bool zonesDirty = true, slotsDirty, mapDirty = true;
        private double nextMap;
        private float previousMapInterval = -1;
        private static readonly Color32[] colors =
        {
            new Color32(0, 0, 0, 255),
            new Color32(112, 15, 23, 255),
            new Color32(255, 255, 255, 255)
        };
        public int StateUploads { get; private set; }
        public int SlotUploads { get; private set; }
        public int MeshCount { get; private set; }

        public byte State(int id) => stateBytes[id];
        public bool ShowBlack => showBlackNow;

        public AoiPresentation(Transform parent, Shader flatShader, EntityCatalog entities, Camera camera) : this(parent, flatShader, entities, camera, entities == null ? 0 : entities.Config.Capacity)
        {
        }

        public AoiPresentation(Transform parent, Shader flatShader, EntityCatalog entities, Camera camera, int capacity)
        {
            this.capacity = capacity;
            this.entities = entities;
            this.camera = camera;
            slotPixels = new Vector4[capacity];
            stateBytes = new byte[Config.Count];
            mapPixels = new Color32[Config.Count];
            batches = new Mesh[capacity / SlotsPerMesh];
            root = new GameObject("AOI presentation");
            transform = root.transform;
            transform.SetParent(parent, false);
            Array.Fill(mapPixels, new Color32(50, 57, 65, 255));
            Map = new Texture2D(Config.Side, Config.Side, TextureFormat.RGBA32, false)
            {
                filterMode = FilterMode.Point,
                wrapMode = TextureWrapMode.Clamp
            };
            SetupGround(flatShader);
            gameObjects = new CapsuleGameObjects(transform, flatShader, entities, capacity);
        }

        private void EnsureTextures()
        {
            if (stateTexture)
            {
                return;
            }

            if (!SystemInfo.SupportsTextureFormat(TextureFormat.R8) || !SystemInfo.SupportsTextureFormat(TextureFormat.RGBAFloat))
            {
                throw new NotSupportedException("AOI state or slot texture format unavailable");
            }

            Shader shader = Shader.Find("AOITest/PooledCapsules");
            if (!shader || !shader.isSupported)
            {
                throw new NotSupportedException("AOI pooled capsule shader unavailable");
            }

            stateTexture = new Texture2D(Config.Side, Config.Side, TextureFormat.R8, false, true)
            {
                filterMode = FilterMode.Point,
                wrapMode = TextureWrapMode.Clamp
            };
            slotTexture = new Texture2D(Width, capacity / Width, TextureFormat.RGBAFloat, false, true)
            {
                filterMode = FilterMode.Point,
                wrapMode = TextureWrapMode.Clamp
            };
            tileMat = Flat(shader, Color.white);
            tileMat.SetColor("_InsideTint", colors[2]);
            tileMat.SetColor("_BufferTint", colors[1]);
            tileMat.SetColor("_OutsideTint", colors[0]);
            tileMat.SetVector("_AoiData", new Vector4(1f / Config.TextureExtent, 0, Config.Height, 0));
            tileMat.SetTexture("_AoiState", stateTexture);
            tileMat.SetTexture("_Slots", slotTexture);
            slotTexture.SetPixelData(slotPixels, 0);
            slotTexture.Apply(false, false);
            slotsDirty = zonesDirty = true;
        }

        public bool Select(int mode)
        {
            if (mode == Mode)
            {
                return true;
            }

            if (mode < 0 || mode >= Modes.Length)
            {
                return false;
            }

            try
            {
                if (mode != 0)
                {
                    EnsureTextures();
                }

                if (mode == 1 && gpu == null)
                {
                    gpu = new CapsuleGpuInstanced(camera, tileMat);
                }

                if (mode == 2 && meshRoot == null)
                {
                    BuildMeshes();
                }
            }
            catch (NotSupportedException e)
            {
                RendererError = e.Message;
                return false;
            }

            Mode = mode;
            modeDirty = true;
            RendererError = null;
            return true;
        }

        public void ApplyLeases(CapsuleLeases leases)
        {
            foreach (int slot in leases.ReleasedSlots)
            {
                slotPixels[slot] = Vector4.zero;
            }

            foreach (int id in leases.AcquiredIds)
            {
                var b = entities[id];
                slotPixels[leases.Slot(id)] = new Vector4(b.Position.x, b.Position.z, b.Radius, 1);
            }

            if (Mode == 0 && !modeDirty)
            {
                gameObjects.ApplyLeases(leases);
            }

            slotsDirty |= leases.ReleasedSlots.Count + leases.AcquiredIds.Count > 0;
        }

        public void ZoneChanged(int id, int zone)
        {
            stateBytes[id] = (byte)((zone + 1) * 85);
            mapPixels[id] = zone < 0 ? new Color32(50, 57, 65, 255) : colors[zone];
            worldChanged = zonesDirty = mapDirty = true;
        }

        public void SetBlack(bool enabled)
        {
            showBlackNow = enabled;
            if (tileMat)
            {
                tileMat.SetVector("_AoiData", new Vector4(1f / Config.TextureExtent, enabled ? 1 : 0, Config.Height, slotVisibilityMode ? 1 : 0));
            }

            gpu?.SetVisualMode(enabled, slotVisibilityMode);
        }

        public void HideUntilPublished() => root.SetActive(false);
        public void Publish(Vector2 target, bool square, bool showBlack, CapsuleLeases leases, int[] zones, bool moving = false)
        {
            PublishCore(target, square, showBlack, leases, zones, moving, false);
        }

        /// <summary>相机粗格模式使用逐租约slot显示授权，不从出生格纹理反查颜色。</summary>
        public void PublishCameraBuckets(Vector2 target, CapsuleLeases leases, int[] renderZones, bool moving)
        {
            PublishCore(target, false, false, leases, renderZones, moving, true);
        }

        private void PublishCore(Vector2 target, bool square, bool showBlack, CapsuleLeases leases, int[] zones, bool moving, bool slotVisibility)
        {
            slotVisibilityMode = slotVisibility;
            if (!root.activeSelf)
            {
                root.SetActive(true);
            }

            SetContext(target, square);
            bool legacyOutlines = !slotVisibilityMode;
            if (contextInner.gameObject.activeSelf != legacyOutlines)
            {
                contextInner.gameObject.SetActive(legacyOutlines);
                contextOuter.gameObject.SetActive(legacyOutlines);
                contextActive.gameObject.SetActive(legacyOutlines);
            }

            SetBlack(showBlack);
            if (modeDirty)
            {
                gameObjects.SetActive(Mode == 0);
                gpu?.SetActive(Mode == 1);
                if (meshRoot)
                {
                    meshRoot.SetActive(Mode == 2);
                }

                if (Mode == 0)
                {
                    gameObjects.SyncAll(leases);
                }

                modeDirty = false;
            }

            if (moving)
            {
                if (Mode == 0)
                {
                    gameObjects.UpdatePositions(leases);
                }
                else
                {
                    foreach (int id in leases.Active)
                    {
                        var body = entities[id];
                        slotPixels[leases.Slot(id)] = new Vector4(body.Position.x, body.Position.z, body.Radius, 1);
                    }

                    slotsDirty = true;
                }
            }

            if (Mode == 0)
            {
                gameObjects.Publish(leases, zones, showBlack);
            }
            else if (slotVisibilityMode)
            {
                foreach (int id in leases.Active)
                {
                    int slot = leases.Slot(id);
                    Vector4 value = slotPixels[slot];
                    float state = zones[id] < 0 ? 0 : zones[id] + 1;
                    if (value.w != state)
                    {
                        value.w = state;
                        slotPixels[slot] = value;
                        slotsDirty = true;
                    }
                }
            }

            // Keep counters meaningful even in GameObject mode; no GPU upload there.
            if (slotsDirty)
            {
                if (Mode != 0)
                {
                    slotTexture.SetPixelData(slotPixels, 0);
                    slotTexture.Apply(false, false);
                    SlotUploads++;
                    slotsDirty = false;
                }
            }

            if (zonesDirty)
            {
                if (Mode != 0)
                {
                    stateTexture.LoadRawTextureData(stateBytes);
                    stateTexture.Apply(false, false);
                    zonesDirty = false;
                }
            }

            if (worldChanged)
            {
                worldChanged = false;
                StateUploads++;
            }
        }

        private bool worldChanged = true;
        public void RefreshMap(double now, float interval)
        {
            if (interval != previousMapInterval)
            {
                nextMap = now;
                previousMapInterval = interval;
            }

            if (mapDirty && now >= nextMap)
            {
                Map.SetPixels32(mapPixels);
                Map.Apply(false, false);
                mapDirty = false;
                nextMap = now + interval;
            }
        }

        private void SetContext(Vector2 target, bool square)
        {
            var off = new Vector3(target.x, 0, target.y);
            var gridAnchor = SelectedAoi.GridCenter(target, Config);
            var cell = new Vector3(gridAnchor.x, 0, gridAnchor.y);
            mainNode.position = off;
            innerFilter.sharedMesh = square ? squareInner : circleInner;
            outerFilter.sharedMesh = square ? squareOuter : circleOuter;
            contextInner.position = contextOuter.position = square ? cell : off;
            contextActive.position = off;
        }

        private void BuildMeshes()
        {
            meshRoot = new GameObject("Persistent capsule mesh batches");
            meshRoot.transform.SetParent(transform, false);
            meshRoot.SetActive(false);
            var template = AoiDemo.MakeCapsule(.5f);
            var pattern = template.vertices;
            var triangles = template.triangles;
            UnityEngine.Object.Destroy(template);
            var vertices = new List<Vector3>(SlotsPerMesh * pattern.Length);
            var uv = new List<Vector2>(SlotsPerMesh * pattern.Length);
            var indices = new List<int>(SlotsPerMesh * triangles.Length);
            for (int batch = 0; batch < batches.Length; batch++)
            {
                vertices.Clear();
                uv.Clear();
                indices.Clear();
                for (int i = 0; i < SlotsPerMesh; i++)
                {
                    int slot = batch * SlotsPerMesh + i, start = vertices.Count;
                    var sample = new Vector2((slot % Width + .5f) / Width, (slot / Width + .5f) / (capacity / Width));
                    foreach (var p in pattern)
                    {
                        vertices.Add(p);
                        uv.Add(sample);
                    }

                    foreach (int index in triangles)
                    {
                        indices.Add(start + index);
                    }
                }

                Mesh mesh = batches[batch] = new Mesh
                {
                    name = "Reusable capsule slots " + batch
                };
                mesh.SetVertices(vertices);
                mesh.SetUVs(0, uv);
                mesh.SetTriangles(indices, 0, false);
                mesh.bounds = new Bounds(new Vector3(Config.Size * .5f, Config.Height * .5f, Config.Size * .5f), new Vector3(Config.Size + 2, Config.Height + 2, Config.Size + 2));
                mesh.UploadMeshData(true);
                CreateVisual(mesh.name, mesh, tileMat).transform.SetParent(meshRoot.transform, false);
                MeshCount++;
            }
        }

        public void Dispose()
        {
            if (root)
            {
                root.SetActive(false); // Immediate: Destroy is deferred until after Update.
            }

            gpu?.Dispose();
            gameObjects?.Dispose();
            foreach (var m in batches)
            {
                if (m)
                {
                    UnityEngine.Object.Destroy(m);
                }
            }

            foreach (var item in new UnityEngine.Object[]
            {
                floor,
                minorGrid,
                majorGrid,
                squareInner,
                squareOuter,
                circleInner,
                circleOuter,
                circleActive,
                playerMarker,
                ground,
                grid,
                innerOutline,
                outerOutline,
                activeOutline,
                playerMat,
                tileMat,
                stateTexture,
                slotTexture,
                Map,
                root
            }

            )
            {
                if (item)
                {
                    UnityEngine.Object.Destroy(item);
                }
            }
        }

        private Material Flat(Shader shader, Color c) => new Material(shader)
        {
            color = c
        };
        private static Mesh NewGroundMesh(List<Vector3> v, List<int> tri, string label)
        {
            var mesh = new Mesh
            {
                name = label
            };
            mesh.SetVertices(v);
            mesh.SetTriangles(tri, 0);
            mesh.RecalculateBounds();
            return mesh;
        }

        private static void Strip(List<Vector3> v, List<int> tri, Vector2 a, Vector2 b, float width, float height)
        {
            var d = (b - a).normalized;
            var n = new Vector2(-d.y, d.x) * width * .5f;
            int i = v.Count;
            foreach (var p in new[]
            {
                a + n,
                b + n,
                b - n,
                a - n
            }

            )
            {
                v.Add(new Vector3(p.x, height, p.y));
            }

            tri.Add(i);
            tri.Add(i + 1);
            tri.Add(i + 2);
            tri.Add(i + 2);
            tri.Add(i + 3);
            tri.Add(i);
        }

        private Mesh GroundGrid(bool major)
        {
            var v = new List<Vector3>();
            var t = new List<int>();
            for (int i = 0; i <= Config.Size; i++)
            {
                if ((i % 10 == 0) != major)
                {
                    continue;
                }

                float w = major ? .038f : .015f;
                Strip(v, t, new Vector2(i, 0), new Vector2(i, Config.Size), w, major ? .007f : .003f);
                Strip(v, t, new Vector2(0, i), new Vector2(Config.Size, i), w, major ? .007f : .003f);
            }

            return NewGroundMesh(v, t, major ? "10m guide lines" : "1m grid lines");
        }

        private Mesh Outline(float r, bool square, bool cells)
        {
            var v = new List<Vector3>();
            var t = new List<int>();
            float y = .027f, w = r > 30 ? .11f : .15f;
            if (square)
            {
                var a = new Vector2(-r, -r);
                var b = new Vector2(-r, r);
                var c = new Vector2(r, r);
                var d = new Vector2(r, -r);
                Strip(v, t, a, b, w, y);
                Strip(v, t, b, c, w, y);
                Strip(v, t, c, d, w, y);
                Strip(v, t, d, a, w, y);
                if (cells)
                {
                    for (int i = -1; i <= 1; i += 2)
                    {
                        float u = i * Config.Cell * .5f;
                        Strip(v, t, new Vector2(-r, u), new Vector2(r, u), .040f, y);
                        Strip(v, t, new Vector2(u, -r), new Vector2(u, r), .040f, y);
                    }
                }
            }
            else
            {
                for (int i = 0; i < 128; i++)
                {
                    float a = i * Mathf.PI / 64, b = (i + 1) * Mathf.PI / 64;
                    Strip(v, t, new Vector2(Mathf.Cos(a), Mathf.Sin(a)) * r, new Vector2(Mathf.Cos(b), Mathf.Sin(b)) * r, w, y);
                }
            }

            return NewGroundMesh(v, t, (square ? "Square " : "Ring ") + r);
        }

        private void SetupGround(Shader shader)
        {
            ground = Flat(shader, new Color(.26f, .29f, .33f));
            grid = Flat(shader, new Color(.47f, .52f, .58f));
            innerOutline = Flat(shader, new Color(.05f, 1f, .69f));
            outerOutline = Flat(shader, new Color(1f, .64f, .12f));
            activeOutline = Flat(shader, new Color(.45f, .75f, 1f));
            playerMat = Flat(shader, new Color(1f, .1f, .07f));
            var v = new List<Vector3>
            {
                Vector3.zero,
                new Vector3(0, 0, Config.Size),
                new Vector3(Config.Size, 0, Config.Size),
                new Vector3(Config.Size, 0, 0)
            };
            floor = NewGroundMesh(v, new List<int> { 0, 1, 2, 0, 2, 3 }, "200m ground");
            minorGrid = GroundGrid(false);
            majorGrid = GroundGrid(true);
            squareInner = Outline(Config.Inner, true, true);
            squareOuter = Outline(Config.Inner + Config.Buffer, true, false);
            circleInner = Outline(Config.Inner, false, false);
            circleOuter = Outline(Config.Inner + Config.Buffer, false, false);
            circleActive = Outline(Config.Activation, false, false);
            mainNode = new GameObject("Main Node (red)").transform;
            mainNode.SetParent(transform, false);
            var model = new GameObject("Player marker").transform;
            model.SetParent(mainNode, false);
            model.localPosition = Vector3.up * .96f;
            model.localScale = new Vector3(1.05f, 1.6f, 1.05f);
            playerMarker = AoiDemo.MakeCapsule(.55f);
            model.gameObject.AddComponent<MeshFilter>().sharedMesh = playerMarker;
            SetupRenderer(model.gameObject.AddComponent<MeshRenderer>(), playerMat);
            CreateVisual("Ground 200m", floor, ground);
            CreateVisual("Grid 1m", minorGrid, grid);
            CreateVisual("Grid 10m", majorGrid, grid);
            innerFilter = CreateVisual("AOI Inner", circleInner, innerOutline);
            contextInner = innerFilter.transform;
            outerFilter = CreateVisual("AOI Buffer", circleOuter, outerOutline);
            contextOuter = outerFilter.transform;
            contextActive = CreateVisual("Creation radius", circleActive, activeOutline).transform;
        }

        private Mesh playerMarker;
        private static void SetupRenderer(MeshRenderer r, Material m)
        {
            r.sharedMaterial = m;
            r.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
            r.receiveShadows = false;
            r.lightProbeUsage = UnityEngine.Rendering.LightProbeUsage.Off;
            r.reflectionProbeUsage = UnityEngine.Rendering.ReflectionProbeUsage.Off;
        }

        private MeshFilter CreateVisual(string label, Mesh mesh, Material mat)
        {
            var go = new GameObject(label);
            go.transform.SetParent(transform, false);
            var filter = go.AddComponent<MeshFilter>();
            filter.sharedMesh = mesh;
            SetupRenderer(go.AddComponent<MeshRenderer>(), mat);
            return filter;
        }
    }
}
