using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using UnityEditor;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace AOITest
{
    /// <summary>
    /// 在单一实际 Unity Editor 验证相机粗格兴趣域、独立租约、三后端显示授权。
    /// </summary>
    [InitializeOnLoad]
    public static class AoiCameraBucketRegression
    {
        private const string Output = "Artifacts/CameraBucketRegression-20261222";
        private const string Request = Output + "/RunRequested.txt";
        private const string Report = Output + "/UnityCameraBucketRegression.txt";
        private const BindingFlags Flags = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
        private static bool running;
        static AoiCameraBucketRegression()
        {
            EditorApplication.update += Check;
        }

        [MenuItem("AOITest/Run camera bucket regression")]
        public static void RequestRun()
        {
            Directory.CreateDirectory(Output);
            File.WriteAllText(Request, DateTime.UtcNow.ToString("O"));
        }

        private static void Check()
        {
            if (running || EditorApplication.isCompiling || EditorApplication.isUpdating || !File.Exists(Request))
            {
                return;
            }

            if (DateTime.UtcNow - File.GetLastWriteTimeUtc(Request) > TimeSpan.FromMinutes(10))
            {
                File.Delete(Request);
                return;
            }

            if (SceneManager.GetActiveScene().path != AoiSceneSetup.Path)
            {
                return;
            }

            if (!EditorApplication.isPlaying)
            {
                if (!EditorApplication.isPlayingOrWillChangePlaymode)
                {
                    EditorApplication.EnterPlaymode();
                }

                return;
            }

            var original = UnityEngine.Object.FindObjectOfType<AoiDemo>();
            if (!original || original.CandidateName == null)
            {
                return;
            }

            running = true;
            File.WriteAllText(Report, "RUNNING " + DateTime.UtcNow.ToString("O"));
            File.Delete(Request);
            original.StartCoroutine(Run());
        }

        private static IEnumerator Run()
        {
            var lines = new List<string>
            {
                "UTC=" + DateTime.UtcNow.ToString("O") + " Unity " + Application.unityVersion + " / " + SystemInfo.graphicsDeviceType
            };
            try
            {
                lines.Add(AoiBucketMembershipRegression.Run());
                using (var fixture = new Fixture())
                {
                    fixture.RunChecks(lines);
                }

                RunLiveWiring(lines);
                lines.Add("PASS");
            }
            catch (Exception exception)
            {
                lines.Add("FAIL " + exception);
            }

            yield return null;
            File.WriteAllText(Report, string.Join("\n", lines) + "\n");
            running = false;
        }

        private static object New(string type, params object[] args)
        {
            return Activator.CreateInstance(typeof(AoiDemo).Assembly.GetType("AOITest." + type, true), Flags, null, args, null);
        }

        private static object Call(object value, string name, params object[] args)
        {
            var types = Array.ConvertAll(args, arg => arg.GetType());
            var method = value.GetType().GetMethod(name, Flags, null, types, null);
            if (method == null)
            {
                throw new MissingMethodException(value.GetType().FullName, name);
            }

            return method.Invoke(value, args);
        }

        private static T Get<T>(object value, string name) => (T)value.GetType().GetProperty(name, Flags).GetValue(value);
        private static T Field<T>(object value, string name) => (T)value.GetType().GetField(name, Flags).GetValue(value);
        private static object At(object catalog, int slot) => catalog.GetType().GetProperty("Item", Flags).GetValue(catalog, new object[] { slot });
        private static void Set(object value, string name, object item)
        {
            value.GetType().GetField(name, Flags).SetValue(value, item);
        }

        private static void CheckLive(bool condition, string context)
        {
            if (!condition)
            {
                throw new InvalidOperationException(context);
            }
        }

        private static void RunLiveWiring(List<string> lines)
        {
            var root = new GameObject("AOITest camera option wiring (temporary)");
            root.SetActive(false);
            var camera = root.AddComponent<Camera>();
            camera.enabled = false;
            var demo = root.AddComponent<AoiDemo>();
            demo.enabled = false;
            Set(demo, "mapSize", 60f);
            Set(demo, "monsterSpacing", 6f);
            Set(demo, "selectedAlgorithm", 6);
            Set(demo, "selectedRenderer", 0);
            Set(demo, "moveEntities", false);
            Set(demo, "randomLifecycle", false);
            Set(demo, "cameraCreatesPerFrame", 512);
            Set(demo, "outsideHoldSeconds", 0f);
            demo.Configure(camera, Shader.Find("AOITest/CapsuleColor"));
            root.SetActive(true);
            try
            {
                CheckLive(!Field<bool>(demo, "preciseFrustum"), "live precise option not default false");
                // Component remains disabled to avoid physical input/automatic frame updates.
                Call(demo, "Start");
                demo.PanTo(new Vector2(30, 30));
                Call(demo, "CameraPose");
                Call(demo, "EvaluateCameraBuckets");
                Call(demo, "PublishWorld");
                object interest = Field<object>(demo, "cameraInterest");
                object leases = Field<object>(demo, "leases");
                object catalog = Field<object>(demo, "entities");
                object aoi = Field<object>(demo, "aoi");
                var before = new Dictionary<int, int>();
                foreach (int id in Get<IReadOnlyList<int>>(leases, "Active"))
                {
                    before.Add(id, (int)Call(leases, "Slot", id));
                }

                CheckLive(Get<IReadOnlyList<int>>(interest, "Inside").Count > 0 && Get<int>(interest, "LastPlaneTests") == 0 && demo.InCamera == -1, "live default coarse mode calculated precise visibility");
                int inside = demo.Visible;
                int preview = demo.Buffered;
                int coarseRendered = demo.RenderedCount;
                Set(demo, "preciseFrustum", true);
                Call(demo, "EvaluateCameraBuckets");
                Call(demo, "PublishWorld");
                CheckLive(Get<bool>(interest, "ExactReady") && Get<int>(interest, "LastPlaneTests") == inside && demo.RenderedCount <= coarseRendered && demo.Visible == inside && demo.Buffered == preview, "live precise option changed region or did not calculate exact planes");
                CheckLive(Get<IReadOnlyList<int>>(leases, "Active").Count == before.Count, "live precise changed lease count");
                foreach (var item in before)
                {
                    CheckLive((int)Call(leases, "Slot", item.Key) == item.Value, "live precise changed leased slot");
                }

                Set(demo, "preciseFrustum", false);
                Call(demo, "EvaluateCameraBuckets");
                Call(demo, "PublishWorld");
                CheckLive(demo.RenderedCount == coarseRendered && demo.InCamera == -1, "live coarse option not restored");
                // Previously inside entity moves to Outside by camera teleport.
                // Its death must clear the historical map state even though it was already Outside.
                int oldInside = Get<IReadOnlyList<int>>(interest, "Inside")[0];
                camera.transform.position = new Vector3(5000, 20, 5000);
                Call(demo, "EvaluateCameraBuckets");
                CheckLive((int)Call(interest, "Zone", oldInside) == 0, "fixture did not enter Outside");
                object presentation = Field<object>(demo, "presentation");
                CheckLive((byte)Call(presentation, "State", oldInside) == 85, "Outside map color not represented");
                long idValue = Get<long>(At(catalog, oldInside), "EntityId");
                CheckLive((bool)Call(catalog, "TryDespawn", oldInside, idValue), "Outside death rejected");
                Call(aoi, "FlushEvents");
                Call(demo, "EvaluateCameraBuckets");
                Call(demo, "PublishWorld");
                CheckLive((byte)Call(presentation, "State", oldInside) == 0, "Outside death left stale map state");
                lines.Add("PASS actual AoiDemo default coarse/precise switch and Outside death map clearing");
            }
            finally
            {
                UnityEngine.Object.Destroy(root);
            }
        }

        /// <summary>
        /// 维护隔离相机场景、可控实体、租约和表示对象；实际候选不参与独立数学真值。
        /// </summary>
        private sealed class Fixture : IDisposable
        {
            private const int CatalogAlive = 12;
            private const int DisplayCapacity = 256;
            private const float Preview = 12;
            private readonly GameObject root;
            private readonly Camera camera;
            private readonly object config;
            private readonly object catalog;
            private readonly object aoi;
            private readonly object interest;
            private readonly object leases;
            private readonly object presentation;
            private readonly Dictionary<int, Bounds> bodies = new Dictionary<int, Bounds>();
            private readonly Dictionary<int, Bounds> fat = new Dictionary<int, Bounds>();
            private readonly Dictionary<int, float> widths = new Dictionary<int, float>();
            private readonly Plane[] planes = new Plane[6];
            private int checks;
            public Fixture()
            {
                root = new GameObject("AOI camera bucket regression (temporary)");
                camera = root.AddComponent<Camera>();
                camera.enabled = false;
                camera.orthographic = true;
                camera.orthographicSize = 6;
                camera.aspect = 1;
                camera.nearClipPlane = 1;
                camera.farClipPlane = 45;
                camera.transform.SetPositionAndRotation(new Vector3(0, 20, 0), Quaternion.Euler(90, 0, 0));
                config = New("AoiConfig", 60f, 6f, 1.2f, .2f, .5f, 10f, 2f, 30f);
                catalog = New("EntityCatalog", config);
                for (int i = CatalogAlive; i < Get<int>(catalog, "Count"); i++)
                {
                    Require((bool)Call(catalog, "TryDespawn", i, Get<long>(At(catalog, i), "EntityId")), "Could not remove irrelevant fixture entity");
                }

                Place(0, 0, 0, 0, .4f, 1.2f);
                Place(1, 7, 0, 0, .25f, 1.2f);
                Place(2, 0, 40, 0, .4f, 1.2f);
                Place(3, 18, 0, 0, 14, 28);
                Place(4, -20, 0, 0, .4f, 1.2f);
                Place(5, -40, 0, 0, .4f, 1.2f);
                Place(6, 2, 0, 2, .4f, 1.2f);
                Place(7, 1000, 0, 1000, .4f, 1.2f);
                Place(8, 0, 0, 15, .4f, 1.2f);
                Place(9, 5.9f, 0, 5.9f, .1f, 1.2f);
                Place(10, 12, 0, 5, .4f, 1.2f);
                Place(11, 30, 0, 30, .4f, 1.2f);
                aoi = New("SelectedAoi", catalog, (Bounds[])Call(catalog, "BuildIndexBounds"), 6, true, 8f);
                interest = New("CameraBucketInterest", catalog);
                leases = New("CapsuleLeases", config, DisplayCapacity);
                presentation = New("AoiPresentation", root.transform, Shader.Find("AOITest/CapsuleColor"), catalog, camera, DisplayCapacity);
            }

            private void Require(bool valid, string context)
            {
                checks++;
                if (!valid)
                {
                    throw new InvalidOperationException(context);
                }
            }

            private void Place(int slot, float x, float y, float z, float radius, float height)
            {
                long identity = Get<long>(At(catalog, slot), "EntityId");
                Require((bool)Call(catalog, "TrySetPosition", slot, identity, new Vector3(x, y, z)), "fixture move rejected");
                Require((bool)Call(catalog, "TrySetSize", slot, identity, radius, height), "fixture size rejected");
                Bounds body = Get<Bounds>(At(catalog, slot), "Bounds");
                bodies[slot] = body;
                Bounds envelope = new Bounds(body.center, body.size + new Vector3(2, 2, 2));
                fat[slot] = envelope;
                double nx = Math.Floor(envelope.max.x / 8.0) - Math.Floor(envelope.min.x / 8.0) + 1;
                double nz = Math.Floor(envelope.max.z / 8.0) - Math.Floor(envelope.min.z / 8.0) + 1;
                widths[slot] = nx * nz <= 16 ? 8 : 32;
            }

            private static bool OverlapCells(Bounds a, Bounds b, float cell)
            {
                return Math.Floor(a.min.x / (double)cell) <= Math.Floor(b.max.x / (double)cell) && Math.Floor(a.max.x / (double)cell) >= Math.Floor(b.min.x / (double)cell) && Math.Floor(a.min.z / (double)cell) <= Math.Floor(b.max.z / (double)cell) && Math.Floor(a.max.z / (double)cell) >= Math.Floor(b.min.z / (double)cell);
            }

            private Bounds ProjectedVolume()
            {
                // 由标准对称正交/透视相机参数解析八角，不调用生产视锥投影或Unity投影转换API。
                float minY = float.PositiveInfinity;
                float maxY = float.NegativeInfinity;
                foreach (Bounds body in bodies.Values)
                {
                    minY = Math.Min(minY, body.min.y);
                    maxY = Math.Max(maxY, body.max.y);
                }

                var corners = AnalyticalCorners();
                RequireAnalyticalProjection(corners);

                var points = new List<Vector3>();
                foreach (var corner in corners)
                {
                    if (corner.y >= minY && corner.y <= maxY)
                    {
                        points.Add(corner);
                    }
                }

                for (int i = 0; i < 8; i++)
                {
                    int next = i / 4 * 4 + (i + 1) % 4;
                    ClipEdge(corners[i], corners[next], minY, maxY, points);
                    if (i < 4)
                    {
                        ClipEdge(corners[i], corners[i + 4], minY, maxY, points);
                    }
                }

                Require(points.Count > 0, "Fixture frustum has no height-band overlap");
                var min = points[0];
                var max = points[0];
                foreach (Vector3 point in points)
                {
                    min = Vector3.Min(min, point);
                    max = Vector3.Max(max, point);
                }

                // 设计约定X/Z各.01保守余量。
                return new Bounds((min + max) * .5f, max - min + new Vector3(.02f, 0, .02f));
            }

            private Vector3[] AnalyticalCorners()
            {
                var corners = new Vector3[8];
                Transform pose = camera.transform;
                for (int face = 0; face < 2; face++)
                {
                    float depth = face == 0 ? camera.nearClipPlane : camera.farClipPlane;
                    float halfHeight = camera.orthographic ? camera.orthographicSize : depth * (float)Math.Tan(camera.fieldOfView * Math.PI / 360);
                    float halfWidth = camera.aspect * halfHeight;
                    for (int i = 0; i < 4; i++)
                    {
                        float x = i == 1 || i == 2 ? halfWidth : -halfWidth;
                        float y = i >= 2 ? halfHeight : -halfHeight;
                        corners[face * 4 + i] = pose.position + pose.rotation * new Vector3(x, y, depth);
                    }
                }

                return corners;
            }

            private void RequireAnalyticalProjection(Vector3[] corners)
            {
                // 对照独立Unity视口转换，确保测试数学模型和相机实际投影一致。
                for (int i = 0; i < corners.Length; i++)
                {
                    float depth = i < 4 ? camera.nearClipPlane : camera.farClipPlane;
                    int corner = i % 4;
                    Vector3 projected = camera.ViewportToWorldPoint(new Vector3(corner == 1 || corner == 2 ? 1 : 0, corner >= 2 ? 1 : 0, depth));
                    Require(Vector3.Distance(projected, corners[i]) < .003f, "Fixture symmetric projection differs from analytical corner " + i);
                }

                if (camera.orthographic)
                {
                    float width = 2 * camera.orthographicSize * camera.aspect;
                    Require(Math.Abs(Vector3.Distance(corners[0], corners[1]) - width) < .003f && Math.Abs(Vector3.Distance(corners[4], corners[5]) - width) < .003f, "Orthographic near/far widths diverge");
                }

                Vector3 center = (corners[0] + corners[6]) * .5f;
                planes[0] = InwardPlane(corners[0], corners[3], corners[4], center);
                planes[1] = InwardPlane(corners[1], corners[2], corners[5], center);
                planes[2] = InwardPlane(corners[0], corners[1], corners[4], center);
                planes[3] = InwardPlane(corners[3], corners[2], corners[7], center);
                planes[4] = InwardPlane(corners[0], corners[1], corners[2], center);
                planes[5] = InwardPlane(corners[4], corners[5], corners[6], center);
            }

            private static Plane InwardPlane(Vector3 a, Vector3 b, Vector3 c, Vector3 inside)
            {
                Vector3 normal = Vector3.Cross(b - a, c - a).normalized;
                if (Vector3.Dot(normal, inside - a) < 0)
                {
                    normal = -normal;
                }

                return new Plane(normal, a);
            }

            private static void ClipEdge(Vector3 a, Vector3 b, float minY, float maxY, List<Vector3> result)
            {
                if (a.y == b.y)
                {
                    return;
                }

                float[] limits =
                {
                    minY,
                    maxY
                };
                foreach (float limit in limits)
                {
                    float t = (limit - a.y) / (b.y - a.y);
                    if (t >= 0 && t <= 1)
                    {
                        result.Add(a + (b - a) * t);
                    }
                }
            }

            private bool ExactFrustum(Bounds body)
            {
                foreach (Plane plane in planes)
                {
                    Vector3 n = plane.normal;
                    Vector3 radius = body.extents;
                    float support = Math.Abs(n.x) * radius.x + Math.Abs(n.y) * radius.y + Math.Abs(n.z) * radius.z;
                    if (Vector3.Dot(n, body.center) + plane.distance + support < 0)
                    {
                        return false;
                    }
                }

                return true;
            }

            private void Evaluate(int capacity)
            {
                Call(interest, "Evaluate", camera, aoi, Preview, capacity);
                Require(!Get<bool>(interest, "ExactReady") && Get<int>(interest, "LastPlaneTests") == 0, "Default coarse evaluate ran precise planes");
                var before = new List<int>(Get<IReadOnlyList<int>>(interest, "Desired"));
                Call(interest, "RefreshExact", camera);
                Require(Get<bool>(interest, "ExactReady") && Get<int>(interest, "LastPlaneTests") == Get<IReadOnlyList<int>>(interest, "Inside").Count, "Precise refresh must test exactly Inside population");
                var after = Get<IReadOnlyList<int>>(interest, "Desired");
                Require(before.Count == after.Count, "Precise refresh changed desired count");
                for (int i = 0; i < before.Count; i++)
                {
                    Require(before[i] == after[i], "Precise refresh changed desired order");
                }
            }

            private int Zone(int id) => (int)Call(interest, "Zone", id);
            private bool Visible(int id, bool precise) => (bool)Call(interest, "IsVisible", id, precise);
            private int LeaseSlot(object book, int id) => (int)Call(book, "Slot", id);
            private void Oracle(int capacity, string context)
            {
                Bounds insideVolume = ProjectedVolume();
                Bounds previewVolume = new Bounds(insideVolume.center, insideVolume.size + new Vector3(Preview * 2, 0, Preview * 2));
                var inside = Get<IReadOnlyList<int>>(interest, "Inside");
                var preview = Get<IReadOnlyList<int>>(interest, "Preview");
                var desired = Get<IReadOnlyList<int>>(interest, "Desired");
                var insideSet = new HashSet<int>(inside);
                var previewSet = new HashSet<int>(preview);
                var desiredSet = new HashSet<int>(desired);
                Require(insideSet.Count == inside.Count && previewSet.Count == preview.Count && desiredSet.Count == desired.Count, context + ": duplicated partition");
                int insideCount = 0;
                int previewCount = 0;
                var expectedDesired = new List<int>();
                foreach (var pair in bodies)
                {
                    int id = pair.Key;
                    int expected = OverlapCells(fat[id], insideVolume, widths[id]) ? 2 : OverlapCells(fat[id], previewVolume, widths[id]) ? 1 : 0;
                    bool zoneCorrect = Zone(id) == expected && insideSet.Contains(id) == (expected == 2) && previewSet.Contains(id) == (expected == 1);
                    Require(zoneCorrect, zoneCorrect ? context : ZoneDiagnostic(id, expected, insideVolume, previewVolume, inside, preview, context));
                    bool precise = expected == 2 && ExactFrustum(pair.Value);
                    Require(Visible(id, false) == (expected == 2) && Visible(id, true) == precise, context + ": precise/coarse mismatch " + id);
                    if (expected == 2)
                    {
                        insideCount++;
                        expectedDesired.Add(id);
                    }
                    else if (expected == 1)
                    {
                        previewCount++;
                    }
                }

                expectedDesired.Sort((left, right) =>
                {
                    int cmp = DistanceSquared(bodies[left], camera.transform.position).CompareTo(DistanceSquared(bodies[right], camera.transform.position));
                    return cmp != 0 ? cmp : left.CompareTo(right);
                });
                int expectedCount = Math.Min(capacity, expectedDesired.Count);
                Require(insideCount == insideSet.Count && previewCount == previewSet.Count && desiredSet.Count == expectedCount && Get<int>(interest, "CapacityDenied") == insideCount - expectedCount, context + ": desired or zone counts");
                for (int i = 0; i < expectedCount; i++)
                {
                    Require(desiredSet.Contains(expectedDesired[i]), context + ": priority cap selected wrong candidate");
                }
            }

            private string ZoneDiagnostic(int id, int expected, Bounds insideVolume, Bounds previewVolume, IReadOnlyList<int> inside, IReadOnlyList<int> preview, string context)
            {
                float minY = Get<float>(aoi, "MinEventY");
                float maxY = Get<float>(aoi, "MaxEventY");
                var method = interest.GetType().GetMethod("TryViewVolume", Flags);
                object[] arguments =
                {
                    camera,
                    minY,
                    maxY,
                    default(Bounds)
                };
                bool hasVolume = (bool)method.Invoke(interest, arguments);
                Bounds productionInside = (Bounds)arguments[3];
                Bounds productionPreview = productionInside;
                productionPreview.Expand(new Vector3(Preview * 2, 0, Preview * 2));
                var directInside = new List<int>();
                var directPreview = new List<int>();
                var independentDirectInside = new List<int>();
                var independentDirectPreview = new List<int>();
                Call(aoi, "QueryBucketMembers", insideVolume, independentDirectInside);
                Call(aoi, "QueryBucketMembers", previewVolume, independentDirectPreview);
                if (hasVolume)
                {
                    Call(aoi, "QueryBucketMembers", productionInside, directInside);
                    Call(aoi, "QueryBucketMembers", productionPreview, directPreview);
                }

                var index = Field<IncrementalLooseGridCandidate>(aoi, "eventCandidate");
                object entry = Field<IDictionary>(index, "entries")[id];
                Bounds actualFat = Field<Bounds>(entry, "Fat");
                var unityCorners = new List<string>();
                var independentCorners = new List<string>();
                var localCorners = new Vector3[4];
                foreach (float depth in new[]
                {
                    camera.nearClipPlane,
                    camera.farClipPlane
                }

                )
                {
                    camera.CalculateFrustumCorners(new Rect(0, 0, 1, 1), depth, Camera.MonoOrStereoscopicEye.Mono, localCorners);
                    foreach (Vector3 local in localCorners)
                    {
                        unityCorners.Add(camera.transform.TransformPoint(local).ToString("F6"));
                    }

                    for (int i = 0; i < 4; i++)
                    {
                        independentCorners.Add(camera.ViewportToWorldPoint(new Vector3(i == 1 || i == 2 ? 1 : 0, i >= 2 ? 1 : 0, depth)).ToString("F6"));
                    }
                }

                return context + ": zone discrepancy " + id + " expected=" + expected + " actual=" + Zone(id) + "\nbody=" + bodies[id] + " modeledFat=" + fat[id] + " expectedCell=" + widths[id] + " actualLayer=" + index.GetLayer(id) + " actualFatMin=" + actualFat.min.ToString("F6") + " actualFatMax=" + actualFat.max.ToString("F6") + "\noracle inside=" + insideVolume.min.ToString("F6") + ".." + insideVolume.max.ToString("F6") + " preview=" + previewVolume.min.ToString("F6") + ".." + previewVolume.max.ToString("F6") + "\nproduction has=" + hasVolume + " heightBand=" + minY + ".." + maxY + " inside=" + productionInside.min.ToString("F6") + ".." + productionInside.max.ToString("F6") + " preview=" + productionPreview.min.ToString("F6") + ".." + productionPreview.max.ToString("F6") + "\ninterest inside=" + string.Join(",", inside) + " preview=" + string.Join(",", preview) + "\ndirect production coarse inside=" + string.Join(",", directInside) + " preview=" + string.Join(",", directPreview) + "\ndirect independent coarse inside=" + string.Join(",", independentDirectInside) + " preview=" + string.Join(",", independentDirectPreview) + "\ncamera aspect=" + camera.aspect + " size=" + camera.orthographicSize + " near=" + camera.nearClipPlane + " far=" + camera.farClipPlane + " position=" + camera.transform.position + " rotation=" + camera.transform.rotation + "\nproduction corners=" + string.Join(";", unityCorners) + "\noracle corners=" + string.Join(";", independentCorners) + "\nprojection=" + camera.projectionMatrix;
            }

            private static float DistanceSquared(Bounds body, Vector3 point)
            {
                float dx = Math.Max(body.min.x - point.x, Math.Max(0, point.x - body.max.x));
                float dy = Math.Max(body.min.y - point.y, Math.Max(0, point.y - body.max.y));
                float dz = Math.Max(body.min.z - point.z, Math.Max(0, point.z - body.max.z));
                return dx * dx + dy * dy + dz * dz;
            }

            private void MoveBook(object book, float time, int budget, bool present)
            {
                Call(book, "MoveInterest", interest, catalog, time, 2f, budget);
                Require(Field<List<int>>(book, "AcquiredIds").Count <= budget, "create budget exceeded");
                if (present)
                {
                    Call(presentation, "ApplyLeases", book);
                }
            }

            private Dictionary<int, int> LeaseSnapshot(object book)
            {
                var result = new Dictionary<int, int>();
                foreach (int id in Get<IReadOnlyList<int>>(book, "Active"))
                {
                    result.Add(id, LeaseSlot(book, id));
                }

                Require(new HashSet<int>(result.Values).Count == result.Count, "duplicate lease slot");
                return result;
            }

            private void RequireSameLeases(Dictionary<int, int> expected)
            {
                var actual = LeaseSnapshot(leases);
                Require(actual.Count == expected.Count, "precise toggle changed lease count");
                foreach (var pair in expected)
                {
                    Require(actual.TryGetValue(pair.Key, out int slot) && slot == pair.Value, "precise toggle changed lease identity");
                }
            }

            private void Publish(int mode, bool precise, bool moving)
            {
                Require((bool)Call(presentation, "Select", mode), "Renderer backend unsupported " + mode + ": " + Get<string>(presentation, "RendererError"));
                var renderZones = new int[Get<int>(catalog, "Count")];
                Array.Fill(renderZones, -1);
                foreach (int id in Get<IReadOnlyList<int>>(leases, "Active"))
                {
                    renderZones[id] = Visible(id, precise) ? 2 : -1;
                }

                Call(presentation, "PublishCameraBuckets", Vector2.zero, leases, renderZones, moving);
                if (mode == 0)
                {
                    object gos = Field<object>(presentation, "gameObjects");
                    var views = Field<Array>(gos, "views");
                    Require(Get<int>(presentation, "BoundObjects") == Get<IReadOnlyList<int>>(leases, "Active").Count, "GameObject binding count");
                    foreach (int id in Get<IReadOnlyList<int>>(leases, "Active"))
                    {
                        object view = views.GetValue(LeaseSlot(leases, id));
                        Require(view != null && Field<int>(view, "Id") == id, "wrong GameObject owner");
                        Require(Field<MeshRenderer>(view, "Renderer").enabled == (renderZones[id] == 2), "GameObject render authorization");
                    }
                }
                else
                {
                    var pixels = Field<Vector4[]>(presentation, "slotPixels");
                    var texture = Field<Texture2D>(presentation, "slotTexture");
                    var uploaded = texture.GetPixelData<Vector4>(0);
                    Require(Field<Material>(presentation, "tileMat").GetVector("_AoiData").w == 1, "mesh material uses old state interpretation");
                    if (mode == 1)
                    {
                        object gpu = Field<object>(presentation, "gpu");
                        Require(Field<Material>(gpu, "material").GetVector("_AoiData").w == 1, "GPU indirect material uses old state interpretation");
                        Require(Field<bool>(gpu, "active"), "GPU draw not active");
                    }
                    else
                    {
                        Require(Field<GameObject>(presentation, "meshRoot").activeSelf, "pooled mesh draw not active");
                    }

                    foreach (int id in Get<IReadOnlyList<int>>(leases, "Active"))
                    {
                        int slot = LeaseSlot(leases, id);
                        float expected = renderZones[id] == 2 ? 3 : 0;
                        Require(pixels[slot].w == expected && uploaded[slot].w == expected, "slot texture render authorization not uploaded");
                    }
                }
            }

            public void RunChecks(List<string> lines)
            {
                Evaluate(DisplayCapacity);
                Oracle(DisplayCapacity, "initial orthographic");
                Require(Zone(1) == 2 && !Visible(1, true), "fixture lacks coarse-only horizontal entity");
                Require(Zone(2) == 2 && !Visible(2, true), "fixture lacks coarse-only high-Y entity");
                Require(Zone(3) == 2 && Visible(3, true), "Boss body not visible despite center outside");
                Require(Get<IReadOnlyList<int>>(interest, "Preview").Count > 1, "fixture lacks preview");
                int added = (int)Call(interest, "Prewarm", 1, 2);
                Require(added == 1 && Get<int>(interest, "PrefetchedCount") == 1 && Get<IReadOnlyList<int>>(leases, "Active").Count == 0 && Get<int>(presentation, "CreatedObjects") == 0, "preview prefetch instantiated object or exceeded budget");
                Call(interest, "Prewarm", 3, 2);
                Require(Get<int>(interest, "PrefetchedCount") == 2, "preview cache limit ignored");
                lines.Add("PASS initial coarse/precise/Boss/high-Y/preview prefetch without instances");
                Evaluate(2);
                Oracle(2, "capacity cap");
                object small = New("CapsuleLeases", config, 2);
                MoveBook(small, 0, 1, false);
                Require(Get<IReadOnlyList<int>>(small, "Active").Count == 1 && Get<int>(small, "PendingInside") == 1, "frame create quota ignored");
                MoveBook(small, 1, 1, false);
                Require(Get<IReadOnlyList<int>>(small, "Active").Count == 2 && Get<int>(small, "PendingInside") == 0, "capacity/budget drain failed");
                lines.Add("PASS cap and per-frame create quota");
                // Full small pool, new remote Inside must evict a retained Outside before its timeout.
                camera.transform.position = new Vector3(1000, 20, 1000);
                Evaluate(2);
                Oracle(2, "pressure remote observer");
                Require(Zone(7) == 2, "remote pressure target missing");
                MoveBook(small, 1.1f, 1, false);
                Require(LeaseSlot(small, 7) >= 0 && Field<List<int>>(small, "ReleasedIds").Count == 1 && Get<IReadOnlyList<int>>(small, "Active").Count == 2, "capacity pressure failed to return retained lease before new rent");
                camera.transform.position = new Vector3(0, 20, 0);
                lines.Add("PASS capacity pressure recycles retained outside before hold expires");
                Evaluate(DisplayCapacity);
                MoveBook(leases, 0, DisplayCapacity, true);
                var before = LeaseSnapshot(leases);
                int expectedInside = Get<IReadOnlyList<int>>(interest, "Inside").Count;
                Require(before.Count == expectedInside, "Inside not exactly leased");
                foreach (int id in Get<IReadOnlyList<int>>(interest, "Preview"))
                {
                    Require(LeaseSlot(leases, id) < 0, "Preview constructed a new capsule lease");
                }

                int[] previousZones = new int[CatalogAlive];
                for (int i = 0; i < previousZones.Length; i++)
                {
                    previousZones[i] = Zone(i);
                }

                int prefetchBefore = Get<int>(interest, "PrefetchedCount");
                for (int mode = 0; mode < 3; mode++)
                {
                    for (int toggle = 0; toggle < 24; toggle++)
                    {
                        bool precise = toggle % 2 == 1;
                        Publish(mode, precise, false);
                        RequireSameLeases(before);
                        Require(Get<int>(interest, "PrefetchedCount") == prefetchBefore, "precise toggle changed prefetch");
                        for (int id = 0; id < previousZones.Length; id++)
                        {
                            Require(Zone(id) == previousZones[id], "precise toggle changed zone");
                        }
                    }

                    lines.Add("PASS renderer " + mode + ": 24 precise/coarse toggles, actual authorization and lease unchanged");
                }

                bool cornerBefore = Visible(9, true);
                camera.transform.rotation = Quaternion.Euler(90, 10, 0);
                Require((bool)Call(interest, "CameraChanged", camera), "static observer yaw not detected");
                Evaluate(DisplayCapacity);
                Oracle(DisplayCapacity, "same-grid rotated view");
                for (int id = 0; id < previousZones.Length; id++)
                {
                    Require(Zone(id) == previousZones[id], "small yaw unexpectedly changed quantized region");
                }

                Require(Visible(9, true) != cornerBefore, "fixture did not exercise exact visibility change");
                RequireSameLeases(before);
                Publish(0, true, false);
                lines.Add("PASS stationary same-grid yaw changes precise only");
                // View leaves all fixtures: no incoming pressure, old leases become hidden,
                // remain until hold expiry, then return exactly once.
                camera.transform.position = new Vector3(500, 20, 500);
                Evaluate(DisplayCapacity);
                Oracle(DisplayCapacity, "view teleported outside all fixtures");
                Call(interest, "Prewarm", 1, 2);
                Require(Get<int>(interest, "PrefetchedCount") == 0, "Preview cache did not remove old observation targets");
                MoveBook(leases, 10, DisplayCapacity, true);
                RequireSameLeases(before);
                Require(Get<int>(leases, "RetainedOutside") == before.Count, "Outside not retained for hold");
                Publish(0, false, false);
                MoveBook(leases, 11.99f, DisplayCapacity, true);
                RequireSameLeases(before);
                MoveBook(leases, 12.01f, DisplayCapacity, true);
                Require(Get<IReadOnlyList<int>>(leases, "Active").Count == 0 && Field<List<int>>(leases, "ReleasedIds").Count == before.Count, "timeout did not return all leases");
                Publish(0, false, false);
                lines.Add("PASS outside immediate hidden, retained, timeout released and preview cache pruned");
                camera.orthographic = false;
                camera.fieldOfView = 60;
                camera.farClipPlane = 80;
                camera.transform.SetPositionAndRotation(new Vector3(0, 20, -20), Quaternion.Euler(40, 0, 0));
                Evaluate(DisplayCapacity);
                Oracle(DisplayCapacity, "perspective 40-degree height-clipped frustum");
                MoveBook(leases, 13, DisplayCapacity, true);
                Publish(0, true, true);
                lines.Add("PASS perspective forty-degree finite height-band camera");
                lines.Add("PASS camera bucket integration checks=" + checks + "; no GPU pixel/readback claim");
            }

            public void Dispose()
            {
                Call(aoi, "DetachEvents");
                ((IDisposable)presentation).Dispose();
                UnityEngine.Object.Destroy(root);
            }
        }
    }
}
