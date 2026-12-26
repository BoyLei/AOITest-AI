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
    /// 在既有 Unity Editor 内以独立线性真值核对六算法的生命周期及表现租约。
    /// </summary>
    [InitializeOnLoad]
    public static class AoiLifecycleRegression
    {
        private const string DirectoryPath = "Artifacts/EntityLifecycleRegression-20261221";
        private const string Request = DirectoryPath + "/RunRequested.txt";
        private const string Report = DirectoryPath + "/LifecycleRegression.txt";
        private const BindingFlags Flags = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
        private const int Seed = 176381;
        private const int RandomSteps = 80;
        private const float Inner = 6f;
        private const float Buffer = 2f;
        private static bool running;
        static AoiLifecycleRegression()
        {
            EditorApplication.update += Check;
        }

        [MenuItem("AOITest/Run lifecycle regression")]
        public static void RequestRun()
        {
            Directory.CreateDirectory(DirectoryPath);
            File.WriteAllText(Request, DateTime.UtcNow.ToString("O"));
        }

        private static void Check()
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
            Directory.CreateDirectory(DirectoryPath);
            File.WriteAllText(Report, "RUNNING " + DateTime.UtcNow.ToString("O"));
            File.Delete(Request);
            original.StartCoroutine(Run());
        }

        private static object New(string name, params object[] args)
        {
            var type = typeof(AoiDemo).Assembly.GetType("AOITest." + name, true);
            return Activator.CreateInstance(type, Flags, null, args, null);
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

        private static T Get<T>(object value, string name)
        {
            return (T)value.GetType().GetProperty(name, Flags).GetValue(value);
        }

        private static T Field<T>(object value, string name)
        {
            return (T)value.GetType().GetField(name, Flags).GetValue(value);
        }

        private static void Require(bool condition, string description)
        {
            if (!condition)
            {
                throw new InvalidOperationException(description);
            }
        }

        private static object At(object catalog, int slot)
        {
            return catalog.GetType().GetProperty("Item", Flags).GetValue(catalog, new object[] { slot });
        }

        private static long Id(object catalog, int slot) => Get<long>(At(catalog, slot), "EntityId");
        private static bool Alive(object catalog, int slot) => (bool)Call(catalog, "IsAlive", slot);
        private static void Move(object catalog, int slot, Vector2 position)
        {
            Call(catalog, "SetPosition", slot, new Vector3(position.x, 0f, position.y));
        }

        private static IEnumerator Run()
        {
            var lines = new List<string>
            {
                "Lifecycle regression; UTC " + DateTime.UtcNow.ToString("O"),
                "Unity " + Application.unityVersion + " / " + SystemInfo.graphicsDeviceType,
                "Seed=" + Seed + "; fixed dt=.1s; random steps=" + RandomSteps,
                "Independent oracle: candidate IDs, zones, live membership, lease deltas, actual GameObject binding; no GPU pixel claim."
            };
            var hashes = new List<ulong>();
            Exception failure = null;
            int completed = 0;
            for (int i = 0; i < 6; i++)
            {
                try
                {
                    ulong digest = RunAlgorithm(i, lines);
                    if (hashes.Count > 0)
                    {
                        Require(digest == hashes[0], "Random event sequence differs for algorithm " + i);
                    }

                    hashes.Add(digest);
                    completed++;
                }
                catch (Exception exception)
                {
                    failure = exception;
                }

                yield return null;
                if (failure != null)
                {
                    break;
                }
            }

            running = false;
            lines.Add("Completed algorithms=" + completed + "/6");
            lines.Add(failure == null && completed == 6 ? "PASS" : "FAIL " + failure);
            File.WriteAllText(Report, string.Join("\n", lines) + "\n");
        }

        private static ulong RunAlgorithm(int index, List<string> lines)
        {
            object config = New("AoiConfig", 40f, 2f, 1.2f, .2f, .5f, Inner, Buffer, 12f);
            object catalog = New("EntityCatalog", config);
            int count = Get<int>(catalog, "Count");
            float activation = Field<float>(config, "Activation");
            var bounds = (Bounds[])Call(catalog, "BuildIndexBounds");
            object aoi = New("SelectedAoi", catalog, bounds, index);
            Require(Get<int>(aoi, "Count") == 6, "Expected six adapters");
            aoi.GetType().GetProperty("ForceCircle", Flags).SetValue(aoi, true);
            string name = Get<string>(aoi, "Name");
            var root = new GameObject("AOI lifecycle test " + name);
            root.transform.position = new Vector3(10000, 0, 10000);
            object presentation = null;
            var center = new Vector2(20, 20);
            object leases = New("CapsuleLeases", config);
            var priorSlots = new int[count];
            var priorIds = new long[count];
            var zones = new int[count];
            Array.Fill(priorSlots, -1);
            Array.Fill(zones, -1);
            int checks = 0;
            try
            {
                var camera = root.AddComponent<Camera>();
                camera.enabled = false;
                var shader = Shader.Find("AOITest/CapsuleColor");
                Require(shader != null, "Missing capsule shader");
                presentation = New("AoiPresentation", root.transform, shader, catalog, camera);
                // Explicit positions at inner / buffer / just beyond buffer, all in active radius.
                Move(catalog, 0, center + new Vector2(Inner, 0));
                Move(catalog, 1, center + new Vector2(Inner + Buffer, 0));
                Move(catalog, 2, center + new Vector2(Inner + Buffer + .01f, 0));
                VerifyFrame(catalog, aoi, leases, presentation, zones, priorSlots, priorIds, center, activation, true);
                checks++;
                var maskSnapshot = (bool[])Call(catalog, "BuildActiveMask");
                maskSnapshot[0] = false;
                Require(Alive(catalog, 0), "Caller mutated catalog through mask snapshot");
                long oldId = Id(catalog, 0);
                Vector3 oldPosition = Get<Vector3>(At(catalog, 0), "Position");
                Require((bool)Call(catalog, "TryDespawn", 0, oldId), name + ": first despawn rejected");
                Require(!(bool)Call(catalog, "TryDespawn", 0, oldId), name + ": duplicate despawn succeeded");
                Move(catalog, 0, center);
                Require(Get<Vector3>(At(catalog, 0), "Position") == oldPosition, "Dead entity position unexpectedly changed");
                VerifyFrame(catalog, aoi, leases, presentation, zones, priorSlots, priorIds, center, activation, true);
                checks++;
                Require((int)Call(leases, "Slot", 0) < 0, name + ": dead retains lease");
                Require((bool)Call(catalog, "TryRespawn", 0), name + ": respawn rejected");
                long replacement = Id(catalog, 0);
                Require(replacement > oldId, name + ": identity reused");
                Require(Get<Vector3>(At(catalog, 0), "Position") == new Vector3(1, 0, 1), "Respawn did not restore grid origin");
                Require(!(bool)Call(catalog, "TryRespawn", 0), name + ": duplicate spawn succeeded");
                Require(!(bool)Call(catalog, "TryDespawn", 0, oldId), name + ": stale identity removed replacement");
                Move(catalog, 0, center + new Vector2(Inner - .01f, 0));
                VerifyFrame(catalog, aoi, leases, presentation, zones, priorSlots, priorIds, center, activation, false);
                checks++;
                long sameFrameOld = Id(catalog, 0);
                Require((bool)Call(catalog, "TryDespawn", 0, sameFrameOld), "Same-frame death rejected");
                Require((bool)Call(catalog, "TryRespawn", 0), "Same-frame rebirth rejected");
                Require(Id(catalog, 0) > sameFrameOld, "Same-frame identity reused");
                Move(catalog, 0, center);
                VerifyFrame(catalog, aoi, leases, presentation, zones, priorSlots, priorIds, center, activation, true);
                checks++;
                // Empty index and repeat complete rebirth covers tree root/empty bucket handling.
                for (int id = 0; id < count; id++)
                {
                    Require((bool)Call(catalog, "TryDespawn", id, Id(catalog, id)), "Mass despawn " + id);
                }

                VerifyFrame(catalog, aoi, leases, presentation, zones, priorSlots, priorIds, center, activation, true);
                checks++;
                for (int id = 0; id < count; id++)
                {
                    Require((bool)Call(catalog, "TryRespawn", id), "Mass respawn " + id);
                }

                VerifyFrame(catalog, aoi, leases, presentation, zones, priorSlots, priorIds, center, activation, true);
                checks++;
                object lifecycle = New("EntityLifecycle", catalog, Seed);
                ulong digest = 14695981039346656037UL;
                int observedDeaths = 0;
                int observedRespawns = 0;
                var deadSince = new int[count];
                Array.Fill(deadSince, -1);
                var lastAlive = (bool[])Call(catalog, "BuildActiveMask");
                var everIds = new HashSet<long>();
                for (int slot = 0; slot < count; slot++)
                {
                    Require(everIds.Add(Id(catalog, slot)), "Initial duplicate entity ID");
                }

                for (int step = 0; step < RandomSteps; step++)
                {
                    Call(lifecycle, "Advance", .1f, 12f, .2f, .5f);
                    bool[] mask = (bool[])Call(catalog, "BuildActiveMask");
                    for (int slot = 0; slot < count; slot++)
                    {
                        if (lastAlive[slot] && !mask[slot])
                        {
                            observedDeaths++;
                            deadSince[slot] = step;
                        }

                        if (!lastAlive[slot] && mask[slot])
                        {
                            observedRespawns++;
                            Require(everIds.Add(Id(catalog, slot)), "Random rebirth reused ID");
                            Require(step - deadSince[slot] >= 2 && step - deadSince[slot] <= 6, "Rebirth outside delay tolerance");
                            deadSince[slot] = -1;
                        }

                        digest = unchecked((digest ^ (ulong)(mask[slot] ? Id(catalog, slot) : 0)) * 1099511628211UL);
                    }

                    lastAlive = mask;
                    Vector2 target = step % 20 == 19 ? new Vector2(0, 0) : center + new Vector2((step % 5 - 2) * .05f, 0);
                    // Jitter actual boundary positions without changing the event generator seed.
                    if (mask[2])
                    {
                        Move(catalog, 2, center + new Vector2(Inner + Buffer + (step % 2 == 0 ? .01f : -.01f), 0));
                    }

                    VerifyFrame(catalog, aoi, leases, presentation, zones, priorSlots, priorIds, target, activation, step % 2 == 0);
                    checks++;
                }

                Require(observedDeaths > 0 && observedRespawns > 0, name + ": no observed random lifecycle transitions");
                long deathsBeforeDrain = Get<long>(lifecycle, "DeathCount");
                for (int step = 0; step < 7; step++)
                {
                    Call(lifecycle, "Advance", .1f, 0f, .2f, .5f);
                    bool[] mask = (bool[])Call(catalog, "BuildActiveMask");
                    for (int slot = 0; slot < count; slot++)
                    {
                        Require(!lastAlive[slot] || mask[slot], "Death occurred while disabled");
                        if (!lastAlive[slot] && mask[slot])
                        {
                            observedRespawns++;
                            Require(everIds.Add(Id(catalog, slot)), "Drain rebirth reused ID");
                        }

                        digest = unchecked((digest ^ (ulong)(mask[slot] ? Id(catalog, slot) : 0)) * 1099511628211UL);
                    }

                    lastAlive = mask;
                    VerifyFrame(catalog, aoi, leases, presentation, zones, priorSlots, priorIds, center, activation, true);
                    checks++;
                }

                Require(Get<long>(lifecycle, "DeathCount") == deathsBeforeDrain, "Death counter advanced while disabled");
                Require(Get<int>(catalog, "AliveCount") == count, "Pending rebirths did not drain");
                Require(Get<long>(lifecycle, "DeathCount") == observedDeaths, name + ": death count mismatch");
                Require(Get<long>(lifecycle, "RespawnCount") == observedRespawns, name + ": respawn count mismatch");
                lines.Add(name + ": PASS frames=" + checks + ", observed death=" + observedDeaths + ", respawn=" + observedRespawns + ", sequence digest=" + digest.ToString("X16"));
                return digest;
            }
            catch (Exception exception)
            {
                throw new InvalidOperationException(name + ", completed oracle frames=" + checks, exception);
            }
            finally
            {
                if (presentation != null)
                {
                    ((IDisposable)presentation).Dispose();
                }

                UnityEngine.Object.Destroy(root);
            }
        }

        private static void VerifyFrame(object catalog, object aoi, object leases, object presentation, int[] zones, int[] priorSlots, long[] priorIds, Vector2 target, float activation, bool showBlack)
        {
            int count = zones.Length;
            var liveMask = (bool[])Call(catalog, "BuildActiveMask");
            var bounds = (Bounds[])Call(catalog, "BuildIndexBounds");
            Call(aoi, "Update", bounds, liveMask);
            Call(aoi, "Query", target);
            var actualCandidates = Field<List<int>>(aoi, "ids");
            var actualSet = new HashSet<int>(actualCandidates);
            Require(actualSet.Count == actualCandidates.Count, "Duplicate candidate ID");
            var volume = new Bounds(new Vector3(target.x, .6f, target.y), new Vector3(2 * (Inner + Buffer), 1.21f, 2 * (Inner + Buffer)));
            Call(leases, "MoveDynamic", target, catalog);
            var activeList = Get<IReadOnlyList<int>>(leases, "Active");
            var active = new HashSet<int>(activeList);
            Require(active.Count == activeList.Count, "Duplicate active lease ID");
            var ownedSlots = new Dictionary<int, int>();
            int expectedRents = 0;
            int expectedReturns = 0;
            int aliveCount = 0;
            int expectedCandidates = 0;
            for (int id = 0; id < count; id++)
            {
                bool alive = liveMask[id];
                Require(alive == Alive(catalog, id), "Mask disagrees with catalog slot " + id);
                aliveCount += alive ? 1 : 0;
                bool expectedCandidate = alive && bounds[id].Intersects(volume);
                expectedCandidates += expectedCandidate ? 1 : 0;
                Require(actualSet.Contains(id) == expectedCandidate, "Candidate discrepancy at slot " + id + " alive=" + alive);
                var position = Get<Vector3>(At(catalog, id), "Position");
                float dx = position.x - target.x;
                float dz = position.z - target.y;
                float ds = dx * dx + dz * dz;
                bool expectedLease = alive && ds <= activation * activation;
                int slot = (int)Call(leases, "Slot", id);
                Require(expectedLease == active.Contains(id) && expectedLease == (slot >= 0), "Lease discrepancy slot " + id);
                if (expectedLease)
                {
                    Require(!ownedSlots.ContainsKey(slot), "Duplicate render slot " + slot);
                    ownedSlots.Add(slot, id);
                }

                long identity = alive ? Id(catalog, id) : 0;
                bool changedIdentity = expectedLease && priorSlots[id] >= 0 && identity != priorIds[id];
                if (priorSlots[id] >= 0 && (!expectedLease || changedIdentity))
                {
                    expectedReturns++;
                }

                if (expectedLease && (priorSlots[id] < 0 || changedIdentity))
                {
                    expectedRents++;
                }

                if (expectedLease && priorSlots[id] >= 0 && !changedIdentity)
                {
                    Require(slot == priorSlots[id], "Retained identity moved render slot " + id);
                }

                priorSlots[id] = slot;
                priorIds[id] = identity;
                int expectedZone = !expectedLease ? -1 : ds <= Inner * Inner ? 2 : ds <= (Inner + Buffer) * (Inner + Buffer) ? 1 : 0;
                int actualZone = (int)Call(aoi, "Zone", id, target);
                if (alive)
                {
                    Require(actualZone == Math.Max(0, expectedZone), "Zone discrepancy slot " + id);
                }

                if (zones[id] != expectedZone)
                {
                    zones[id] = expectedZone;
                    Call(presentation, "ZoneChanged", id, expectedZone);
                }
            }

            Require(aliveCount == Get<int>(catalog, "AliveCount"), "Alive count disagrees with mask");
            Require(actualSet.Count == expectedCandidates && active.Count == ownedSlots.Count, "Unexpected IDs in active or candidate list");
            Require(Field<List<int>>(leases, "AcquiredIds").Count == expectedRents, "Rent delta mismatch");
            Require(Field<List<int>>(leases, "ReleasedIds").Count == expectedReturns, "Return delta mismatch");
            Call(presentation, "ApplyLeases", leases);
            Call(presentation, "Publish", target, false, showBlack, leases, zones, true);
            Require(Get<int>(presentation, "BoundObjects") == ownedSlots.Count, "GameObject bind count mismatch");
            object gameObjects = Field<object>(presentation, "gameObjects");
            var views = Field<Array>(gameObjects, "views");
            for (int slot = 0; slot < views.Length; slot++)
            {
                object view = views.GetValue(slot);
                if (ownedSlots.TryGetValue(slot, out int id))
                {
                    Require(view != null && Field<int>(view, "Id") == id, "Wrong GameObject slot owner " + slot);
                    var go = Field<GameObject>(view, "Object");
                    var renderer = Field<MeshRenderer>(view, "Renderer");
                    Require(go.activeSelf, "Bound GameObject hidden at slot " + slot);
                    Require(renderer.enabled == (zones[id] > 0 || showBlack), "Renderer state differs from zone slot " + slot);
                    Require((go.transform.localPosition - Get<Vector3>(At(catalog, id), "Center")).sqrMagnitude < .0001f, "Stale GameObject position at slot " + slot);
                }
                else if (view != null)
                {
                    Require(Field<int>(view, "Id") == -1 && !Field<GameObject>(view, "Object").activeSelf, "Unleased view remains bound at slot " + slot);
                }
            }
        }
    }
}
