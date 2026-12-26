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
    /// 使用现有AOITest Editor中的临时真实演示对象，独立验证第七算法的事件传递、帧时序和租约。
    /// </summary>
    [InitializeOnLoad]
    public static class AoiLooseGridIntegrationRegression
    {
        private const string OutputDirectory = "Artifacts/IncrementalLooseGridRegression-20261222";
        private const string Request = OutputDirectory + "/RunIntegrationRequested.txt";
        private const string Report = OutputDirectory + "/UnityIntegrationRegression.txt";
        private const BindingFlags Flags = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
        private static bool running;
        static AoiLooseGridIntegrationRegression()
        {
            EditorApplication.update += Check;
        }

        [MenuItem("AOITest/Run incremental loose-grid integration regression")]
        public static void RequestRun()
        {
            Directory.CreateDirectory(OutputDirectory);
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
            Directory.CreateDirectory(OutputDirectory);
            File.WriteAllText(Report, "RUNNING " + DateTime.UtcNow.ToString("O"));
            File.Delete(Request);
            original.StartCoroutine(Run());
        }

        private static T Field<T>(object value, string name)
        {
            return (T)value.GetType().GetField(name, Flags).GetValue(value);
        }

        private static void Set(object value, string name, object item)
        {
            value.GetType().GetField(name, Flags).SetValue(value, item);
        }

        private static T Get<T>(object value, string name)
        {
            return (T)value.GetType().GetProperty(name, Flags).GetValue(value);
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

        private static object Entity(object catalog, int slot)
        {
            return catalog.GetType().GetProperty("Item", Flags).GetValue(catalog, new object[] { slot });
        }

        private static int Subscribers(object catalog)
        {
            var callback = Field<Delegate>(catalog, "Changed");
            return callback == null ? 0 : callback.GetInvocationList().Length;
        }

        private static IEnumerator Run()
        {
            var lines = new List<string>
            {
                "UTC=" + DateTime.UtcNow.ToString("O"),
                "Unity " + Application.unityVersion + " / " + SystemInfo.graphicsDeviceType,
                "Temporary real AoiDemo, static observer, motion/lifecycle disabled, manually sequenced ordinary Update/LateUpdate."
            };
            var root = new GameObject("Incremental loose-grid integration validation");
            root.SetActive(false);
            root.transform.position = new Vector3(10000, 0, 10000);
            var camera = root.AddComponent<Camera>();
            camera.enabled = false;
            var demo = root.AddComponent<AoiDemo>();
            demo.ParameterProbe = true;
            demo.Configure(camera, Shader.Find("AOITest/CapsuleColor"));
            Set(demo, "mapSize", 60f);
            Set(demo, "monsterSpacing", 3f);
            Set(demo, "selectedAlgorithm", 6);
            Set(demo, "selectedRenderer", 0);
            Set(demo, "moveEntities", false);
            Set(demo, "randomLifecycle", false);
            Set(demo, "measureEvery", false);
            root.SetActive(true);
            yield return null;
            yield return null;
            Exception failure = null;
            Fixture fixture = null;
            int completed = 0;
            try
            {
                demo.enabled = false;
                fixture = new Fixture(demo);
            }
            catch (Exception exception)
            {
                failure = exception;
            }

            if (failure == null)
            {
                Action[] steps =
                {
                    fixture.VerifyInitial,
                    fixture.VerifyExternalMove,
                    fixture.VerifyLateResize,
                    fixture.VerifyLateMoveAndDeath,
                    fixture.VerifyRebirthAndInvalid,
                    fixture.VerifySwitchToLegacy,
                    fixture.VerifyLegacyExternalMove,
                    fixture.VerifyLegacy1,
                    fixture.VerifyLegacy2,
                    fixture.VerifyLegacy3,
                    fixture.VerifyLegacy4,
                    fixture.VerifyLegacy5,
                    fixture.VerifySwitchBack,
                    fixture.VerifyWorldRebuild
                };
                foreach (Action step in steps)
                {
                    try
                    {
                        step();
                        completed++;
                        lines.Add("PASS " + step.Method.Name);
                    }
                    catch (Exception exception)
                    {
                        failure = new InvalidOperationException(step.Method.Name, exception);
                    }

                    yield return null;
                    if (failure != null)
                    {
                        break;
                    }
                }
            }

            object finalCatalog = fixture == null ? null : fixture.Catalog;
            UnityEngine.Object.Destroy(root);
            yield return null;
            yield return null;
            if (failure == null)
            {
                try
                {
                    if (finalCatalog == null || Subscribers(finalCatalog) != 0)
                    {
                        throw new InvalidOperationException("OnDestroy did not detach catalog event");
                    }

                    completed++;
                    lines.Add("PASS OnDestroy event unsubscribe");
                }
                catch (Exception exception)
                {
                    failure = exception;
                }
            }

            lines.Add("Completed=" + completed + "/15");
            lines.Add("NOTE: candidate uses real Bounds; current AOI classification and creation radius are center-position semantics; no Boss render-size/pixel claim.");
            lines.Add(failure == null && completed == 15 ? "PASS" : "FAIL " + failure);
            File.WriteAllText(Report, string.Join("\n", lines) + "\n");
            running = false;
        }

        /// <summary>
        /// 持有一个临时真实演示及独立逐实体比较逻辑；不调用产品的候选自验作为真值。
        /// </summary>
        private sealed class Fixture
        {
            private readonly AoiDemo demo;
            private const int Slot = 0;
            private long identity;
            private object oldCatalog;
            public object Catalog => Field<object>(demo, "entities");
            private object Aoi => Field<object>(demo, "aoi");
            private IncrementalLooseGridCandidate Candidate => Field<IncrementalLooseGridCandidate>(Aoi, "eventCandidate");
            private Vector3 Center => new Vector3(demo.Target.x, 0, demo.Target.y);

            public Fixture(AoiDemo demo)
            {
                this.demo = demo;
            }

            private static void Require(bool condition, string description)
            {
                if (!condition)
                {
                    throw new InvalidOperationException(description);
                }
            }

            private long CurrentIdentity => Get<long>(Entity(Catalog, Slot), "EntityId");

            private void Move(Vector3 position)
            {
                Require((bool)Call(Catalog, "TrySetPosition", Slot, identity, position), "External move rejected");
            }

            private void Size(float radius, float height)
            {
                Require((bool)Call(Catalog, "TrySetSize", Slot, identity, radius, height), "External size rejected");
            }

            private void Update() => Call(demo, "Update");
            private void LateUpdate() => Call(demo, "LateUpdate");
            private void Frame()
            {
                Update();
                LateUpdate();
            }

            public void VerifyInitial()
            {
                Require(AoiRegistry.Create().Count == 6, "Legacy smoke registry count changed");
                var oldOptions = AoiRegistry.Create();
                var options = AoiRegistry.Create(8);
                Require(options.Count == 7 && options[6] is IncrementalLooseGridCandidate, "Seventh candidate not appended");
                for (int i = 0; i < 6; i++)
                {
                    Require(oldOptions[i].Name == options[i].Name, "Existing algorithm index changed");
                }

                Require(Get<bool>(Aoi, "UsesIncrementalEvents") && Subscribers(Catalog) == 1, "Event mode subscription invalid");
                Require(Field<object>(demo, "motion") == null && Field<object>(demo, "lifecycle") == null, "Motion/lifecycle must be disabled for this test");
                demo.PanTo(new Vector2(30, 30));
                Frame();
                identity = CurrentIdentity;
                Require(!demo.HasCapsuleViewLease(Slot), "Expected remote initial slot");
                AssertOracle("initial");
                int before = Get<int>(Aoi, "Queries");
                Frame();
                Require(Candidate.LastDirtyCount == 0 && Candidate.LastSnapshotScanned == 0 && Candidate.LastReindexedCount == 0 && Get<int>(Aoi, "Queries") == before, "Idle frame performed candidate scan/query");
            }

            public void VerifyExternalMove()
            {
                int queriesBefore = Get<int>(Aoi, "Queries");
                int publishesBefore = demo.ShaderUpdates;
                Move(Center + Vector3.right);
                Require(Candidate.PendingCount == 1, "External event not queued");
                Frame();
                Require(Candidate.PendingCount == 0 && Candidate.LastDirtyCount == 1 && Candidate.LastSnapshotScanned == 0, "External event was not flushed incrementally");
                Require(Get<int>(Aoi, "Queries") > queriesBefore && demo.ShaderUpdates > publishesBefore, "External mutation did not query/publish at stationary observer");
                Require(demo.HasCapsuleViewLease(Slot) && CurrentIdentity == identity, "Moved entity not leased");
                AssertOracle("external move");
            }

            public void VerifyLateResize()
            {
                // Move the body center just outside the 12m candidate radius but inside
                // the independent creation radius. Late resize crosses the rectangle.
                Move(Center + new Vector3(13, 0, 0));
                Size(.3f, 1.2f);
                Frame();
                Require(!Field<List<int>>(Aoi, "ids").Contains(Slot), "Small outside body unexpectedly candidate");
                Require(demo.HasCapsuleViewLease(Slot), "Center should still hold a creation-radius lease");
                int queriesBefore = Get<int>(Aoi, "Queries");
                int publishesBefore = demo.ShaderUpdates;
                Update();
                Size(3, 6);
                Require(Candidate.PendingCount == 1, "Late size not queued");
                LateUpdate();
                Require(Candidate.PendingCount == 0 && Candidate.LastDirtyCount == 1 && Get<int>(Aoi, "Queries") > queriesBefore && demo.ShaderUpdates > publishesBefore, "Late size did not query and publish in same frame");
                Require(Field<List<int>>(Aoi, "ids").Contains(Slot), "Boss body missed while center outside");
                Require(CurrentIdentity == identity, "Resize changed identity");
                AssertOracle("late resize");
            }

            public void VerifyLateMoveAndDeath()
            {
                Update();
                Move(new Vector3(0, 0, 0));
                LateUpdate();
                Require(!demo.HasCapsuleViewLease(Slot) && !Field<List<int>>(Aoi, "ids").Contains(Slot), "Late teleport retained stale candidate/lease");
                AssertOracle("late teleport");
                Update();
                Move(Center);
                Require((bool)Call(Catalog, "TryDespawn", Slot, identity), "Late despawn rejected");
                LateUpdate();
                Require(!demo.HasCapsuleViewLease(Slot) && !Field<List<int>>(Aoi, "ids").Contains(Slot), "Late death left candidate/lease");
                AssertOracle("late death");
            }

            public void VerifyRebirthAndInvalid()
            {
                long old = identity;
                Require((bool)Call(Catalog, "TryRespawn", Slot), "Rebirth rejected");
                identity = CurrentIdentity;
                Require(identity > old, "Rebirth reused old identity");
                Require(!(bool)Call(Catalog, "TrySetSize", Slot, old, 1f, 2f), "Old size request accepted");
                Require(!(bool)Call(Catalog, "TrySetPosition", Slot, old, Center), "Old move request accepted");
                Move(Center);
                Frame();
                AssertOracle("rebirth");
                Bounds prior = Get<Bounds>(Entity(Catalog, Slot), "Bounds");
                int pending = Candidate.PendingCount;
                long revision = Get<long>(Catalog, "Revision");
                Require(!(bool)Call(Catalog, "TrySetPosition", Slot, identity, new Vector3(float.NaN, 0, 0)), "NaN accepted");
                Require(!(bool)Call(Catalog, "TrySetSize", Slot, identity, float.MaxValue, float.MaxValue), "Finite overflowing size accepted");
                Require(Get<Bounds>(Entity(Catalog, Slot), "Bounds").Equals(prior) && Candidate.PendingCount == pending && CurrentIdentity == identity && Get<long>(Catalog, "Revision") == revision, "Invalid bounds mutated catalog/index");
                VerifyFiniteOverflow();
                AssertOracle("invalid unchanged");
            }

            private void VerifyFiniteOverflow()
            {
                var config = Field<object>(demo, "config");
                var type = Catalog.GetType();
                var isolated = Activator.CreateInstance(type, Flags, null, new[] { config }, null);
                long id = Get<long>(Entity(isolated, Slot), "EntityId");
                int changes = 0;
                Action<int, long, Bounds, bool> listener = (slot, generation, bounds, alive) => changes++;
                var changed = type.GetEvent("Changed", Flags);
                changed.AddEventHandler(isolated, listener);
                Require((bool)Call(isolated, "TrySetSize", Slot, id, 1e38f, 2e38f), "Large finite setup rejected");
                Bounds before = Get<Bounds>(Entity(isolated, Slot), "Bounds");
                long revision = Get<long>(isolated, "Revision");
                Require(!(bool)Call(isolated, "TrySetPosition", Slot, id, new Vector3(float.MaxValue, 0, 0)), "Finite coordinates whose true AABB overflows accepted");
                Require(changes == 1 && Get<long>(isolated, "Revision") == revision && Get<Bounds>(Entity(isolated, Slot), "Bounds").Equals(before), "Overflow dispatched event or mutated body");
                changed.RemoveEventHandler(isolated, listener);
            }

            public void VerifySwitchToLegacy()
            {
                object catalog = Catalog;
                demo.Switch(0);
                Frame();
                Require(!Get<bool>(Aoi, "UsesIncrementalEvents") && Subscribers(catalog) == 0, "Leaving event mode retained subscription");
                AssertOracle("legacy switch");
            }

            public void VerifyLegacyExternalMove()
            {
                int queriesBefore = Get<int>(Aoi, "Queries");
                Move(new Vector3(0, 0, 0));
                Frame();
                Require(Get<int>(Aoi, "Queries") > queriesBefore && !demo.HasCapsuleViewLease(Slot), "Legacy external movement did not refresh query and lease");
                AssertOracle("legacy external move");
                // Leave the authority changed while detached for the subsequent switch.
                Move(Center + new Vector3(3, 0, 0));
            }

            private void LegacySwitch(int index)
            {
                demo.Switch(index);
                Frame();
                Require(Get<int>(Aoi, "Index") == index && Subscribers(Catalog) == 0, "Legacy index changed/subscribed unexpectedly");
                AssertOracle("legacy index " + index);
                Require(demo.HasCapsuleViewLease(Slot), "Legacy algorithm lost current entity lease");
            }

            public void VerifyLegacy1() => LegacySwitch(1);
            public void VerifyLegacy2() => LegacySwitch(2);
            public void VerifyLegacy3() => LegacySwitch(3);
            public void VerifyLegacy4() => LegacySwitch(4);
            public void VerifyLegacy5()
            {
                LegacySwitch(5);
                // No intervening legacy frame: switching back must rebuild from current authoritative bounds.
                Move(Center + new Vector3(4, 0, 1));
            }

            public void VerifySwitchBack()
            {
                demo.Switch(6);
                Frame();
                Require(Get<bool>(Aoi, "UsesIncrementalEvents") && Subscribers(Catalog) == 1, "Returning to event mode did not subscribe exactly once");
                AssertOracle("event switch back");
            }

            public void VerifyWorldRebuild()
            {
                oldCatalog = Catalog;
                Set(demo, "mapSize", 63f);
                Frame();
                Require(!ReferenceEquals(oldCatalog, Catalog) && Subscribers(oldCatalog) == 0 && Subscribers(Catalog) == 1, "World rebuild leaked previous event subscription");
                identity = CurrentIdentity;
                AssertOracle("world rebuild");
            }

            private static bool Overlap(Bounds a, Bounds b)
            {
                Vector3 amin = a.min;
                Vector3 amax = a.max;
                Vector3 bmin = b.min;
                Vector3 bmax = b.max;
                return amin.x <= bmax.x && amax.x >= bmin.x && amin.y <= bmax.y && amax.y >= bmin.y && amin.z <= bmax.z && amax.z >= bmin.z;
            }

            private void AssertOracle(string context)
            {
                object catalog = Catalog;
                int count = Get<int>(catalog, "Count");
                object config = Field<object>(demo, "config");
                float inner = Field<float>(config, "Inner");
                float buffer = Field<float>(config, "Buffer");
                float height = Field<float>(config, "Height");
                float activation = Field<float>(config, "Activation");
                Vector2 anchor = demo.Target;
                if (demo.UsesGrid)
                {
                    double cell = inner * 2.0 / 3.0;
                    anchor = new Vector2((float)((Math.Floor(anchor.x / cell) + .5) * cell), (float)((Math.Floor(anchor.y / cell) + .5) * cell));
                }

                var volume = new Bounds(new Vector3(anchor.x, height * .5f, anchor.y), new Vector3(2 * (inner + buffer), height + .01f, 2 * (inner + buffer)));
                var actual = Field<List<int>>(Aoi, "ids");
                var candidates = new HashSet<int>(actual);
                Require(candidates.Count == actual.Count, context + ": duplicate candidates");
                Bounds[] cached = Field<Bounds[]>(demo, "frustumBounds");
                int totalCandidates = 0;
                int totalLeases = 0;
                int inside = 0;
                int preview = 0;
                for (int slot = 0; slot < count; slot++)
                {
                    bool alive = (bool)Call(catalog, "IsAlive", slot);
                    object body = Entity(catalog, slot);
                    Bounds bounds = Get<Bounds>(body, "Bounds");
                    Vector3 position = Get<Vector3>(body, "Position");
                    bool expectedCandidate = alive && Overlap(bounds, volume);
                    totalCandidates += expectedCandidate ? 1 : 0;
                    Require(candidates.Contains(slot) == expectedCandidate, context + ": candidate mismatch " + slot);
                    Require(cached[slot].Equals(bounds), context + ": stale frustum bounds at slot " + slot);
                    float dx = position.x - demo.Target.x;
                    float dz = position.z - demo.Target.y;
                    float ds = dx * dx + dz * dz;
                    bool lease = alive && ds <= activation * activation;
                    totalLeases += lease ? 1 : 0;
                    Require(demo.HasCapsuleViewLease(slot) == lease, context + ": lease mismatch " + slot);
                    float squareDistance = Math.Max(Math.Abs(position.x - anchor.x), Math.Abs(position.z - anchor.y));
                    bool innerZone = demo.UsesGrid ? squareDistance <= inner : ds <= inner * inner;
                    bool outerZone = demo.UsesGrid ? squareDistance <= inner + buffer : ds <= (inner + buffer) * (inner + buffer);
                    int expectedZone = !lease || !expectedCandidate ? 0 : innerZone ? 2 : outerZone ? 1 : 0;
                    Require((int)demo.GetAoiState(slot) == expectedZone, context + ": center zone mismatch " + slot);
                    inside += expectedZone == 2 ? 1 : 0;
                    preview += expectedZone == 1 ? 1 : 0;
                }

                Require(totalCandidates == actual.Count && totalLeases == demo.ActiveCount && inside == demo.Visible && preview == demo.Buffered, context + ": count mismatch");
                object presentation = Field<object>(demo, "presentation");
                Require(Get<int>(presentation, "BoundObjects") == totalLeases, context + ": GameObject bound count");
                object leases = Field<object>(demo, "leases");
                object gameObjects = Field<object>(presentation, "gameObjects");
                Array views = Field<Array>(gameObjects, "views");
                var seen = new HashSet<int>();
                for (int slot = 0; slot < count; slot++)
                {
                    int viewSlot = (int)Call(leases, "Slot", slot);
                    if (viewSlot < 0)
                    {
                        continue;
                    }

                    Require(seen.Add(viewSlot), context + ": duplicate presentation slot");
                    object view = views.GetValue(viewSlot);
                    Require(view != null && Field<int>(view, "Id") == slot, context + ": stale view binding");
                    var go = Field<GameObject>(view, "Object");
                    var bodyCenter = Get<Vector3>(Entity(catalog, slot), "Center");
                    Require(go.activeSelf && (go.transform.localPosition - bodyCenter).sqrMagnitude < .0001f, context + ": stale GameObject position");
                    var renderer = Field<MeshRenderer>(view, "Renderer");
                    bool showBlack = Field<bool>(demo, "showBlack");
                    Require(renderer.enabled == ((int)demo.GetAoiState(slot) > 0 || showBlack), context + ": renderer state does not match authoritative zone");
                }
            }
        }
    }
}
