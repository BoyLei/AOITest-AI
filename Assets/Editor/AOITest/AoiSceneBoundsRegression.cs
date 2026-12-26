using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using UnityEditor;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace AOITest
{
    /// <summary>
    /// 在唯一现有 Unity Editor 验证真实逻辑目录的 Scene 包围盒开关与退出清理。
    /// </summary>
    [InitializeOnLoad]
    internal static class AoiSceneBoundsRegression
    {
        private const string Output = "Artifacts/SceneBoundsRegression-20261222";
        private const string Request = Output + "/RunRequested.txt";
        private const string Report = Output + "/UnitySceneBoundsRegression.txt";
        private const string State = "AOITest.SceneBoundsRegression.State";
        private const BindingFlags Flags = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
        private static bool running;
        private static double drawDeadline;
        static AoiSceneBoundsRegression()
        {
            EditorApplication.update += Tick;
        }

        [MenuItem("AOITest/Run scene bounds regression")]
        private static void RequestRun()
        {
            Directory.CreateDirectory(Output);
            File.WriteAllText(Request, DateTime.UtcNow.ToString("O"));
        }

        private static void Tick()
        {
            if (running || EditorApplication.isCompiling || EditorApplication.isUpdating)
            {
                return;
            }

            string state = SessionState.GetString(State, "");
            if (state == "draw")
            {
                WaitForDraw();
                return;
            }

            if (state == "restore")
            {
                if (!EditorApplication.isPlayingOrWillChangePlaymode)
                {
                    PostExit();
                }

                return;
            }

            if (!File.Exists(Request) || SceneManager.GetActiveScene().path != AoiSceneSetup.Path)
            {
                return;
            }

            if (DateTime.UtcNow - File.GetLastWriteTimeUtc(Request) > TimeSpan.FromMinutes(15))
            {
                File.Delete(Request);
                return;
            }

            if (!EditorApplication.isPlaying)
            {
                if (!EditorApplication.isPlayingOrWillChangePlaymode && !SceneManager.GetActiveScene().isDirty)
                {
                    SessionState.SetInt(State + ".Selection", Selection.activeInstanceID);
                    EditorWindow focused = EditorWindow.focusedWindow;
                    SessionState.SetInt(State + ".Window", focused == null ? 0 : focused.GetInstanceID());
                    SessionState.SetString(State, "requested");
                    File.WriteAllText(Report, "RUNNING " + DateTime.UtcNow.ToString("O"));
                    EditorApplication.EnterPlaymode();
                }

                return;
            }

            if (state != "requested")
            {
                return;
            }

            var demo = UnityEngine.Object.FindObjectOfType<AoiDemo>();
            if (demo == null || demo.CandidateName == null)
            {
                return;
            }

            running = true;
            File.Delete(Request);
            var lines = new List<string>
            {
                "UTC=" + DateTime.UtcNow.ToString("O") + " Unity=" + Application.unityVersion + " " + SystemInfo.graphicsDeviceType
            };
            try
            {
                Verify(demo, lines);
                lines.Add("PASS play-mode data and registration assertions; pixel output not established");
            }
            catch (Exception exception)
            {
                lines.Add("FAIL " + exception);
            }
            finally
            {
                File.WriteAllLines(Report, lines);
                running = false;
                if (lines.Exists(line => line.StartsWith("FAIL ", StringComparison.Ordinal)))
                {
                    Restore();
                }
                else
                {
                    SessionState.SetString(State, "draw");
                    drawDeadline = EditorApplication.timeSinceStartup + 15;
                    EditorApplication.ExecuteMenuItem("Window/General/Scene");
                    SceneView sceneView = SceneView.lastActiveSceneView;
                    if (sceneView != null)
                    {
                        sceneView.Focus();
                        sceneView.Repaint();
                    }

                    SceneView.RepaintAll();
                }
            }
        }

        private static void WaitForDraw()
        {
            var buffer = (List<Bounds>)typeof(AoiEntityBoundsGizmo).GetField("bounds", BindingFlags.Static | BindingFlags.NonPublic).GetValue(null);
            if (buffer.Count > 0)
            {
                // 保留短窗口，方便按确切AOITest窗口截取实际Scene画面。
                if (SessionState.GetString(State + ".DrawObserved", "") == "")
                {
                    File.AppendAllText(Report, "PASS real Scene repaint callback populated " + buffer.Count + " Bounds with another node selected; no pixel claim.\n");
                    SessionState.SetString(State + ".DrawObserved", "yes");
                    drawDeadline = EditorApplication.timeSinceStartup + 12;
                }

                if (EditorApplication.timeSinceStartup >= drawDeadline || File.Exists(Output + "/CaptureCompleted.txt"))
                {
                    if (File.Exists(Output + "/CaptureCompleted.txt"))
                    {
                        File.Delete(Output + "/CaptureCompleted.txt");
                    }

                    Restore();
                }
            }
            else if (EditorApplication.timeSinceStartup >= drawDeadline)
            {
                File.AppendAllText(Report, "UNVERIFIED Scene repaint callback had no populated buffer within 15s; no pixel claim.\n");
                Restore();
            }
            else
            {
                SceneView.RepaintAll();
            }
        }

        private static void Restore()
        {
            SessionState.SetString(State, "restore");
            EditorApplication.ExitPlaymode();
        }

        private static void PostExit()
        {
            try
            {
                Require(CallbackCount() == 0, "Scene callback remained subscribed after play mode");
                File.AppendAllText(Report, "\nPASS EditMode restored; Scene callback removed.\n");
            }
            catch (Exception exception)
            {
                File.AppendAllText(Report, "\nFAIL exit cleanup " + exception + "\n");
            }
            finally
            {
                Selection.activeInstanceID = SessionState.GetInt(State + ".Selection", 0);
                var previousWindow = EditorUtility.InstanceIDToObject(SessionState.GetInt(State + ".Window", 0)) as EditorWindow;
                if (previousWindow != null)
                {
                    previousWindow.Focus();
                }

                SessionState.EraseInt(State + ".Window");
                SessionState.EraseString(State + ".DrawObserved");
                SessionState.EraseInt(State + ".Selection");
                SessionState.EraseString(State);
                string current = File.ReadAllText(Report);
                File.AppendAllText(Report, current.Contains("FAIL ") ? "FAIL\n" : current.Contains("UNVERIFIED ") ? "PARTIAL\n" : "PASS\n");
            }
        }

        private static void Require(bool condition, string context)
        {
            if (!condition)
            {
                throw new InvalidOperationException(context);
            }
        }

        private static object Field(object value, string name) => value.GetType().GetField(name, Flags).GetValue(value);
        private static object Get(object value, string name) => value.GetType().GetProperty(name, Flags).GetValue(value);
        private static object Call(object value, string name, params object[] args) => value.GetType().GetMethod(name, Flags).Invoke(value, args);
        private static object At(object catalog, int slot) => catalog.GetType().GetProperty("Item", Flags).GetValue(catalog, new object[] { slot });
        private static int CallbackCount()
        {
            FieldInfo field = typeof(SceneView).GetField("duringSceneGui", BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic);
            Require(field != null, "SceneView.duringSceneGui backing delegate inaccessible; subscription not verified");
            var callbacks = field.GetValue(null) as Delegate;
            int count = 0;
            if (callbacks != null)
            {
                foreach (Delegate callback in callbacks.GetInvocationList())
                {
                    if (callback.Method.DeclaringType == typeof(AoiEntityBoundsGizmo))
                    {
                        count++;
                    }
                }
            }

            return count;
        }

        private static List<Bounds> Oracle(AoiDemo demo, object catalog, bool nearby, float radius)
        {
            var expected = new List<Bounds>();
            int count = (int)Get(catalog, "Count");
            Vector2 target = demo.Target;
            for (int index = 0; index < count; index++)
            {
                if (!(bool)Call(catalog, "IsAlive", index))
                {
                    continue;
                }

                var bounds = (Bounds)Get(At(catalog, index), "Bounds");
                float nearestX = Mathf.Clamp(target.x, bounds.min.x, bounds.max.x);
                float nearestZ = Mathf.Clamp(target.y, bounds.min.z, bounds.max.z);
                if (!nearby || new Vector2(nearestX - target.x, nearestZ - target.y).sqrMagnitude <= radius * radius)
                {
                    expected.Add(bounds);
                }
            }

            return expected;
        }

        private static int Compare(AoiDemo demo, object catalog, bool near, float radius)
        {
            var actual = new List<Bounds>();
            Require(demo.CopySceneBounds(actual, near, radius), "CopySceneBounds returned false");
            var expected = Oracle(demo, catalog, near, radius);
            var remaining = new Dictionary<Bounds, int>();
            foreach (Bounds bounds in expected)
            {
                remaining.TryGetValue(bounds, out int count);
                remaining[bounds] = count + 1;
            }

            Require(expected.Count == actual.Count, "bounds count mismatch " + expected.Count + " vs " + actual.Count);
            foreach (Bounds bounds in actual)
            {
                Require(remaining.TryGetValue(bounds, out int count) && count > 0, "non-authoritative bounds " + bounds);
                remaining[bounds] = count - 1;
            }

            return actual.Count;
        }

        private static void Verify(AoiDemo demo, List<string> lines)
        {
            Require(CallbackCount() == 0, "default off already subscribed");
            Require(!AoiEntityBoundsGizmo.EnabledFor(demo), "default enabled");
            var catalog = Field(demo, "entities");
            var priorBounds = new List<Bounds>();
            AoiEntityBoundsGizmo.Configure(demo, true, true, 30f);
            Require(CallbackCount() == 1, "enable did not subscribe exactly once");
            Require(AoiEntityBoundsGizmo.EnabledFor(demo), "enable query false");
            Require(AoiEntityBoundsGizmo.NearbyOnly && Mathf.Approximately(AoiEntityBoundsGizmo.Radius, 30f), "near30 state incorrect");
            int near30 = Compare(demo, catalog, true, 30f);
            AoiEntityBoundsGizmo.Configure(demo, true, true, 15f);
            int near15 = Compare(demo, catalog, true, 15f);
            Require(near15 < near30 && CallbackCount() == 1, "radius or repeated configure incorrect");
            AoiEntityBoundsGizmo.Configure(demo, true, false, 15f);
            int all = Compare(demo, catalog, false, 15f);
            Require(all == (int)Get(catalog, "AliveCount") && all > near30, "All excludes alive entities");
            lines.Add("PASS default off/unsubscribed, near30=" + near30 + " near15=" + near15 + " All=" + all);
            // 选择相机而非Demo，检查绘制订阅、来源与开关保持独立。
            Selection.activeGameObject = demo.Observer.gameObject;
            Require(Selection.activeGameObject != demo.gameObject && CallbackCount() == 1 && AoiEntityBoundsGizmo.EnabledFor(demo), "other selection detached lines");
            SceneView.RepaintAll();
            lines.Add("PASS selected another object: actual Scene callback still registered; not pixel inspection");
            int slot = 0;
            while (!(bool)Call(catalog, "IsAlive", slot))
            {
                slot++;
            }

            long identity = (long)Get(At(catalog, slot), "EntityId");
            Vector2 target = demo.Target;
            var bossPosition = new Vector3(target.x + 32f, 0, target.y);
            Require((bool)Call(catalog, "TrySetPosition", slot, identity, bossPosition), "move failed");
            Require((bool)Call(catalog, "TrySetSize", slot, identity, 4f, 8f), "Boss size failed");
            var bossBounds = (Bounds)Get(At(catalog, slot), "Bounds");
            AoiEntityBoundsGizmo.Configure(demo, true, true, 30f);
            int after = Compare(demo, catalog, true, 30f);
            Require(demo.CopySceneBounds(priorBounds, true, 30f) && priorBounds.Contains(bossBounds), "Boss overlaps circle but missing");
            Require((bool)Call(catalog, "TryDespawn", slot, identity), "despawn failed");
            Require(Compare(demo, catalog, true, 30f) == after - 1, "dead bounds not removed");
            Require((bool)Call(catalog, "TryRespawn", slot), "respawn failed");
            Require((long)Get(At(catalog, slot), "EntityId") != identity, "stale identity after respawn");
            Compare(demo, catalog, true, 30f);
            Require(Compare(demo, catalog, false, 30f) == all, "respawn not recovered");
            lines.Add("PASS Boss overlap, live authoritative size, death and respawn");
            for (int mode = 0; mode < 3; mode++)
            {
                int previousMode = (int)Get(demo, "RendererMode");
                Require((bool)Call(demo, "SwitchRenderer", mode), "renderer unsupported " + mode);
                Require((int)Get(demo, "RendererMode") == mode, "actual renderer not switched");
                Require(previousMode == mode || (bool)Field(demo, "rebuilding"), "switch must enter rebuild");
                Require(ReferenceEquals(catalog, Field(demo, "entities")), "renderer changed authoritative directory");
                if ((bool)Field(demo, "rebuilding"))
                {
                    Require(!demo.CopySceneBounds(priorBounds, false, 30f) && priorBounds.Count == 0, "rebuild guard exposed transitional data");
                    // 完成正常生产评估和发布，避免同步测试跨越重建保护阶段。
                    Call(demo, "LateUpdate");
                    Call(demo, "Evaluate");
                    Call(demo, "PublishWorld");
                }

                Require(!(bool)Field(demo, "rebuilding"), "renderer rebuild did not complete");
                Require(Compare(demo, catalog, false, 30f) == all, "renderer altered bounds");
                lines.Add("PASS renderer " + mode + " same authoritative directory");
            }

            AoiEntityBoundsGizmo.Configure(demo, false, true, 30f);
            Require(CallbackCount() == 0 && !AoiEntityBoundsGizmo.EnabledFor(demo), "off still subscribed");
            AoiEntityBoundsGizmo.Configure(demo, true, true, 30f);
            Require(CallbackCount() == 1, "reenable subscription failed");
            lines.Add("PASS explicit disable/unsubscribe; enable before exit to test automatic detach");
        }
    }
}
