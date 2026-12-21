using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using UnityEditor;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace AOITest
{
    /// <summary>在唯一已有 Unity Editor 通过实际生产 Update/LateUpdate 调用链验证004.2模式切换、迟到事件及相机。</summary>
    [InitializeOnLoad]
    internal static class AoiObserverRuntimeRegression
    {
        private const string Output = "Artifacts/ObserverRuntimeRegression-20261222";
        private const string Request = Output + "/RunRequested.txt";
        private const string Report = Output + "/UnityObserverRuntimeRegression.txt";
        private const BindingFlags Flags = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance;
        private static bool running;
        private static int assertions;
        static AoiObserverRuntimeRegression()
        {
            EditorApplication.update += Tick;
        }

        [MenuItem("AOITest/Run observer runtime regression")]
        private static void RequestRun()
        {
            Directory.CreateDirectory(Output);
            File.WriteAllText(Request, DateTime.UtcNow.ToString("O"));
        }

        private static void Tick()
        {
            if (running || EditorApplication.isCompiling || EditorApplication.isUpdating || !File.Exists(Request))
            {
                return;
            }

            if (DateTime.UtcNow - File.GetLastWriteTimeUtc(Request) > TimeSpan.FromMinutes(15))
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
                if (!EditorApplication.isPlayingOrWillChangePlaymode && !SceneManager.GetActiveScene().isDirty)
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
            File.Delete(Request);
            File.WriteAllText(Report, "RUNNING " + DateTime.UtcNow.ToString("O"));
            original.StartCoroutine(Run());
        }

        private static IEnumerator Run()
        {
            assertions = 0;
            var lines = new List<string>
            {
                "UTC=" + DateTime.UtcNow.ToString("O") + " Unity=" + Application.unityVersion + " " + SystemInfo.graphicsDeviceType
            };
            IEnumerator test = Verify(lines);
            Exception failed = null;
            try
            {
                while (true)
                {
                    bool hasNext = false;
                    try
                    {
                        hasNext = test.MoveNext();
                    }
                    catch (Exception ex)
                    {
                        failed = ex;
                    }

                    if (!hasNext || failed != null)
                    {
                        break;
                    }

                    yield return test.Current;
                }
            }
            finally
            {
                (test as IDisposable)?.Dispose();
            }

            yield return null;
            lines.Add("Assertions=" + assertions);
            lines.Add(failed == null ? "PASS" : "FAIL " + failed);
            File.WriteAllLines(Report, lines);
            running = false;
        }

        private static object Field(object obj, string name) => obj.GetType().GetField(name, Flags).GetValue(obj);
        private static T Field<T>(object obj, string name) => (T)Field(obj, name);
        private static T Get<T>(object obj, string name) => (T)obj.GetType().GetProperty(name, Flags).GetValue(obj);
        private static void Set(object obj, string name, object value) => obj.GetType().GetField(name, Flags).SetValue(obj, value);
        private static object Call(object obj, string method, params object[] args)
        {
            var types = Array.ConvertAll(args, arg => arg.GetType());
            var selected = obj.GetType().GetMethod(method, Flags, null, types, null);
            if (selected == null)
            {
                throw new MissingMethodException(obj.GetType().FullName, method);
            }

            return selected.Invoke(obj, args);
        }

        private static object At(object obj, int slot) => obj.GetType().GetProperty("Item", Flags).GetValue(obj, new object[] { slot });
        private static object NewInterest(object catalog)
        {
            Type type = typeof(AoiDemo).Assembly.GetType("AOITest.CameraBucketInterest", true);
            return Activator.CreateInstance(type, Flags, null, new[] { catalog }, null);
        }

        private static void Require(bool valid, string message)
        {
            assertions++;
            if (!valid)
            {
                throw new InvalidOperationException(message);
            }
        }

        private static IReadOnlyList<int> List(object obj, string name) => Get<IReadOnlyList<int>>(obj, name);
        private static Dictionary<int, int> LeaseSnapshot(object leases)
        {
            var result = new Dictionary<int, int>();
            foreach (int slot in List(leases, "Active"))
            {
                result.Add(slot, (int)Call(leases, "Slot", slot));
            }

            Require(result.Values.Distinct().Count() == result.Count, "duplicate real lease slots");
            return result;
        }

        private static void SameLeases(Dictionary<int, int> prior, object leases, string context)
        {
            var actual = LeaseSnapshot(leases);
            Require(prior.Count == actual.Count, context + " lease count");
            foreach (var pair in prior)
            {
                Require(actual.TryGetValue(pair.Key, out int slot) && slot == pair.Value, context + " lease identity");
            }
        }

        private static int[] Zones(object interest, int count)
        {
            var result = new int[count];
            for (int i = 0; i < count; i++)
            {
                result[i] = (int)Call(interest, "Zone", i);
            }

            return result;
        }

        private static void Compare(AoiDemo demo, Camera camera, object originalOracle, int[] previous, bool precise, bool requireChanged, string context)
        {
            object catalog = Field(demo, "entities");
            object aoi = Field(demo, "aoi");
            object leases = Field(demo, "leases");
            object interest = Field(demo, "cameraInterest");
            // Read effective configuration, not raw requested buffer if clamped.
            float margin = (float)Field(Field(demo, "config"), "Buffer");
            int capacity = Get<int>(leases, "Capacity");
            Call(originalOracle, "Evaluate", camera, aoi, margin, capacity);
            if (precise)
            {
                Call(originalOracle, "RefreshExact", camera);
            }

            foreach (string name in new[]
            {
                "Inside",
                "Preview",
                "Desired"
            }

            )
            {
                var actual = List(interest, name);
                var expected = List(originalOracle, name);
                Require(actual.Distinct().Count() == actual.Count && expected.ToHashSet().SetEquals(actual), context + " " + name);
            }

            if (List(interest, "Inside").Count > capacity)
            {
                Require(List(interest, "Desired").SequenceEqual(List(originalOracle, "Desired")), context + " cap sort order");
            }

            var changed = List(interest, "Changed").ToHashSet();
            Require(Get<bool>(interest, "ExactReady") == precise, context + " exact mode");
            if (!precise)
            {
                Require(Get<int>(interest, "LastPlaneTests") == 0, context + " coarse exact tested");
            }

            for (int slot = 0; slot < previous.Length; slot++)
            {
                int zone = (int)Call(interest, "Zone", slot);
                Require(zone == (int)Call(originalOracle, "Zone", slot), context + " zone " + slot);
                Require((bool)Call(interest, "IsDesired", slot) == (bool)Call(originalOracle, "IsDesired", slot), context + " desired " + slot);
                Require((bool)Call(interest, "IsVisible", slot, precise) == (bool)Call(originalOracle, "IsVisible", slot, precise), context + " visibility " + slot);
                if (requireChanged)
                {
                    Require(changed.Contains(slot) == (previous[slot] != zone), context + " final net Changed " + slot);
                }

                previous[slot] = zone;
            }

            Require(demo.Visible == List(interest, "Inside").Count && demo.Buffered == List(interest, "Preview").Count, context + " UI count");
            Require(ReferenceEquals(catalog, Field(demo, "entities")), context + " authority replaced");
        }

        private static void SetOrthographic(Camera camera, float yaw)
        {
            camera.orthographic = true;
            camera.orthographicSize = 3;
            camera.aspect = 1;
            camera.nearClipPlane = 1;
            camera.farClipPlane = 80;
            camera.transform.SetPositionAndRotation(new Vector3(28, 30, 28), Quaternion.Euler(90, yaw, 0));
        }

        private static long Version(AoiDemo demo)
        {
            object observer = Field(demo, "observerHistory");
            return Get<long>(Get<object>(observer, "History"), "Version");
        }

        private static IEnumerator Verify(List<string> lines)
        {
            var root = new GameObject("AOI observer runtime regression (temporary)");
            root.SetActive(false);
            var camera = root.AddComponent<Camera>();
            camera.enabled = false;
            var demo = root.AddComponent<AoiDemo>();
            demo.enabled = false;
            Set(demo, "mapSize", 60f);
            Set(demo, "monsterSpacing", 4f);
            Set(demo, "selectedAlgorithm", 6);
            Set(demo, "selectedRenderer", 0);
            Set(demo, "moveEntities", false);
            Set(demo, "randomLifecycle", false);
            Set(demo, "cameraCreatesPerFrame", 512);
            Set(demo, "outsideHoldSeconds", 0f);
            Set(demo, "moveSpeed", 0f);
            Set(demo, "yawSpeed", 0f);
            Set(demo, "useObserverHistory", false);
            Set(demo, "preciseFrustum", true);
            demo.Configure(camera, Shader.Find("AOITest/CapsuleColor"));
            root.SetActive(true);
            try
            {
                // 禁用自动Update，使用真实方法在实际不同Time.frameCount顺序调用，避免用户输入及多世界乱序。
                Call(demo, "Start");
                demo.PanTo(new Vector2(30, 30));
                yield return null;
                Call(demo, "Update");
                Call(demo, "LateUpdate");
                object catalog = Field(demo, "entities");
                object aoi = Field(demo, "aoi");
                object leases = Field(demo, "leases");
                object interest = Field(demo, "cameraInterest");
                var oracle = NewInterest(catalog);
                int count = Get<int>(catalog, "Count");
                int[] previous = Zones(interest, count);
                var baselineLeases = LeaseSnapshot(leases);
                Compare(demo, camera, oracle, previous, true, false, "baseline003");
                Set(demo, "useObserverHistory", true);
                yield return null;
                Call(demo, "Update");
                Require(demo.ObserverHistoryActive && Field<bool>(demo, "observerHistoryOpen"), "004.2 Update did not begin");
                Require(Field<int>(demo, "publishedFrame") != Time.frameCount, "004.2 Update published before LateUpdate");
                Call(demo, "LateUpdate");
                Require(Field<int>(demo, "publishedFrame") == Time.frameCount && Version(demo) > 0, "004.2 LateUpdate failed to publish");
                Compare(demo, camera, oracle, previous, true, true, "003 to 004");
                Require(List(interest, "Changed").Count == 0, "003 to 004 fake zone deltas");
                SameLeases(baselineLeases, leases, "003 to 004");
                long version = Version(demo);
                Call(demo, "LateUpdate");
                Require(Version(demo) == version, "double commit in one real frame");
                SameLeases(baselineLeases, leases, "duplicate LateUpdate");
                Set(demo, "useObserverHistory", false);
                yield return null;
                Call(demo, "Update");
                Call(demo, "LateUpdate");
                Require(!demo.ObserverHistoryActive && !Field<bool>(demo, "observerHistoryOpen"), "003 toggle did not cancel history");
                Require(ReferenceEquals(interest, Field(demo, "cameraInterest")) && ReferenceEquals(leases, Field(demo, "leases")), "toggle rebuilt persistent interest or leases");
                Compare(demo, camera, oracle, previous, true, true, "004 to 003");
                Require(List(interest, "Changed").Count == 0, "004 to 003 fake zone deltas");
                SameLeases(baselineLeases, leases, "004 to 003");
                lines.Add("PASS 003→004.2→003 no fake state/lease deltas; duplicate LateUpdate no second commit");
                Set(demo, "useObserverHistory", true);
                Set(demo, "cameraCreatesPerFrame", 4);
                Set(demo, "previewPrefetchPerFrame", 2);
                Set(demo, "previewCacheLimit", 4);
                yield return null;
                Call(demo, "Update");
                SetOrthographic(camera, 0);
                long id = Get<long>(At(catalog, 0), "EntityId");
                Require((bool)Call(catalog, "TrySetPosition", 0, id, new Vector3(30.9f, 0, 30.9f)), "late move");
                Call(aoi, "FlushEvents");
                Require((bool)Call(catalog, "TrySetSize", 0, id, .05f, .2f), "late resize");
                Call(aoi, "FlushEvents");
                long moveId = Get<long>(At(catalog, 1), "EntityId");
                Require((bool)Call(catalog, "TrySetPosition", 1, moveId, new Vector3(28, 0, 28)), "late final pending event");
                Require(Get<bool>(aoi, "HasPendingEvents"), "fixture failed to queue late event");
                Require(Field<int>(demo, "publishedFrame") != Time.frameCount, "late frame already published");
                Call(demo, "LateUpdate");
                Compare(demo, camera, oracle, previous, true, true, "late multi-flush");
                Require(!Get<bool>(aoi, "HasPendingEvents") && Field<int>(demo, "publishedFrame") == Time.frameCount, "late queued update not consumed");
                Require(Field<List<int>>(leases, "AcquiredIds").Count <= 4 && Get<int>(interest, "PrefetchedCount") <= 4 && Field<int>(demo, "remainingPreviewPrefetch") >= 0 && Field<int>(demo, "remainingPreviewPrefetch") <= 2, "budget exceeded");
                Require((bool)Call(interest, "IsVisible", 0, true) && (int)Call(interest, "Zone", 1) == 2, "late body not visible/inside");
                int beforeInside = List(interest, "Inside").Count;
                lines.Add("PASS 004.2 real late multi-Flush plus last pending event; create4, prefetch2/cache4 budget");
                // Same-quantized view yaw changes precise qualification even with no entity events.
                yield return null;
                Call(demo, "Update");
                SetOrthographic(camera, 8.6f);
                Call(demo, "LateUpdate");
                Compare(demo, camera, oracle, previous, true, true, "same-grid yaw");
                var history = Get<object>(Field(demo, "observerHistory"), "History");
                Require(Get<int>(history, "BucketScans") == 0 && List(interest, "Changed").Count == 0 && List(interest, "Inside").Count == beforeInside && Get<int>(interest, "LastPlaneTests") == beforeInside, "same-cell yaw did not update exact only");
                Require(!(bool)Call(interest, "IsVisible", 0, true), "same-cell yaw did not hide angle-edge body");
                lines.Add("PASS same-grid camera yaw updates exact visibility without bucket rescans");
                // Secondary observer consumes the same published real snapshot independently.
                object secondObserver = Call(aoi, "CreateObserverHistory");
                object realIndex = Field(aoi, "eventCandidate");
                object frame = Field(realIndex, "publishedObserverFrame");
                Bounds secondInner = new Bounds(new Vector3(4, 2, 4), new Vector3(8, 4, 8));
                Bounds secondOuter = new Bounds(secondInner.center, secondInner.size + new Vector3(4, 0, 4));
                Func<Bounds, bool> secondExact = body => body.Intersects(secondInner);
                Call(secondObserver, "Advance", frame, secondInner, secondOuter, true, true, true, secondExact);
                var mainZones = Zones(interest, count);
                var mainLeases = LeaseSnapshot(leases);
                object secondState = Get<object>(secondObserver, "History");
                Require(Get<IReadOnlyCollection<ObserverEntityKey>>(secondState, "InsideEntities").Count > 0, "secondary observer empty fixture");
                Require(Zones(interest, count).SequenceEqual(mainZones), "secondary changed main zone");
                SameLeases(mainLeases, leases, "secondary observer");
                // Death+respawn on one slot within same actual sealed frame. Old handle must not survive.
                yield return null;
                Call(demo, "Update");
                SetOrthographic(camera, 8.6f);
                Require((bool)Call(catalog, "TryDespawn", 0, id), "late death");
                Call(aoi, "FlushEvents");
                Require((bool)Call(catalog, "TryRespawn", 0), "late respawn");
                Require(Get<long>(At(catalog, 0), "EntityId") != id, "slot generation reused");
                Require(!(bool)Call(catalog, "TrySetPosition", 0, id, new Vector3(28, 0, 28)), "old generation moved new entity");
                Call(demo, "LateUpdate");
                Compare(demo, camera, oracle, previous, true, true, "late slot replacement");
                Require((int)Call(interest, "Zone", 0) == 0 && !(bool)Call(interest, "IsVisible", 0, true) && !demo.HasCapsuleViewLease(0), "old identity survives slot replacement");
                object nextFrame = Field(realIndex, "publishedObserverFrame");
                var mainAfter = Zones(interest, count);
                var leasesAfter = LeaseSnapshot(leases);
                Call(secondObserver, "Advance", nextFrame, secondInner, secondOuter, false, true, true, secondExact);
                Require(Get<IReadOnlyCollection<ObserverEntityKey>>(secondState, "InsideEntities").Count == 0, "secondary close did not clean own zones");
                Require(Zones(interest, count).SequenceEqual(mainAfter), "secondary close changed main");
                SameLeases(leasesAfter, leases, "secondary close");
                lines.Add("PASS late death/respawn old handle rejected, secondary observer snapshot/close leaves main leases intact");
                // Use actual component enable→disable transition before this frame's publish.
                yield return null;
                Call(demo, "Update");
                Require(Field<bool>(demo, "observerHistoryOpen"), "disable fixture not open");
                long lateId = Get<long>(At(catalog, 2), "EntityId");
                Require((bool)Call(catalog, "TrySetPosition", 2, lateId, new Vector3(28, 0, 28)), "pending before disable");
                demo.enabled = true;
                demo.enabled = false;
                Require(!demo.ObserverHistoryActive && !Field<bool>(demo, "observerHistoryOpen"), "OnDisable leaked open frame");
                yield return null;
                Call(demo, "Update");
                SetOrthographic(camera, 8.6f);
                Call(demo, "LateUpdate");
                Compare(demo, camera, oracle, previous, true, true, "resume after disable");
                Require(demo.ObserverHistoryActive && (int)Call(interest, "Zone", 2) == 2, "resume lost pending event");
                lines.Add("PASS actual OnDisable aborts open version, resume processes authority and rebuilds without losing pending event");
            }
            finally
            {
                UnityEngine.Object.Destroy(root);
            }
        }
    }
}
