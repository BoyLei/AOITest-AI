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
    // Uses the same serialized fields as Inspector, the actual MonoBehaviour Update/LateUpdate,
    // real Unity camera, GameObjects, and renderer selection. No scene assets are saved.
    /// <summary>
    /// 在真实 Unity 帧内验证序列化参数及表现切换。
    /// </summary>
    [InitializeOnLoad]
    public static class AoiParameterRegression
    {
        private const string Request = "Artifacts/ParameterAudit/RunRequested-CameraPitch.txt";
        private const string Report = "Artifacts/ParameterAudit/UnityCameraAndParameterRegression.txt";
        private const BindingFlags Flags = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
        private static bool running;
        private const string AutoPlayKey = "AOITest.ParameterRegression.AutoPlay";
        static AoiParameterRegression()
        {
            EditorApplication.update += Check;
        }

        [MenuItem("AOITest/Run live parameter regression")]
        public static void RequestRun()
        {
            Directory.CreateDirectory(Path.GetDirectoryName(Request));
            File.WriteAllText(Request, "run");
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
                    SessionState.SetBool(AutoPlayKey, true);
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
            // Isolated runtime test objects, in the existing scene and Editor. Original
            // demo, parameters, camera/home/vision remain untouched.
            bool background = Application.runInBackground;
            var root = new GameObject("AOITest Parameter Regression (temporary)");
            root.SetActive(false);
            var camera = root.AddComponent<Camera>();
            camera.enabled = false;
            var demo = root.AddComponent<AoiDemo>();
            demo.ParameterProbe = true;
            demo.Configure(camera, Shader.Find("AOITest/CapsuleColor"));
            Apply(demo, "mapSize", 60f, "monsterSpacing", 2f, "selectedAlgorithm", 0, "selectedRenderer", 0);
            root.SetActive(true);
            Application.runInBackground = true;
            original.StartCoroutine(Run(demo, root, background));
        }

        private static object Field(object obj, string name) => obj.GetType().GetField(name, Flags).GetValue(obj);
        private static object Prop(object obj, string name) => obj.GetType().GetProperty(name, Flags).GetValue(obj);
        private static object Call(object obj, string name, params object[] ps) => obj.GetType().GetMethod(name, Flags).Invoke(obj, ps);
        private static void Assert(bool ok, string msg)
        {
            if (!ok)
            {
                throw new Exception(msg);
            }
        }

        private static bool Near(float a, float b) => Mathf.Abs(a - b) < .015f;
        private static void Apply(AoiDemo demo, params object[] entries)
        {
            var so = new SerializedObject(demo);
            for (int i = 0; i < entries.Length; i += 2)
            {
                var p = so.FindProperty((string)entries[i]);
                if (entries[i + 1] is float f)
                {
                    p.floatValue = f;
                }
                else if (entries[i + 1] is bool b)
                {
                    p.boolValue = b;
                }
                else
                {
                    p.intValue = (int)entries[i + 1];
                }
            }

            so.ApplyModifiedPropertiesWithoutUndo();
        }

        private static IEnumerator Run(AoiDemo d, GameObject root, bool background)
        {
            var lines = new List<string>();
            try
            {
                yield return null;
                Application.runInBackground = true;
                yield return null;
                Assert(d.CandidateName != null, "probe initialization");
                Apply(d, "mapSize", 60f, "monsterSpacing", 2f, "capsuleHeight", 2f, "minimumRadius", .3f, "maximumRadius", .7f, "innerRadius", 10f, "bufferWidth", 2f, "creationRadius", 15f, "selectedAlgorithm", 0, "selectedRenderer", 0, "measureEvery", false, "showBlack", true);
                yield return null;
                yield return null;
                var c = Field(d, "config");
                var entities = Field(d, "entities");
                Assert((int)Field(c, "Count") == 900 && Near((float)Field(c, "Height"), 2) && Near((float)Field(c, "MinRadius"), .3f) && Near((float)Field(c, "MaxRadius"), .7f), "world data");
                Assert(Near((float)Field(c, "Inner"), 10) && Near((float)Field(c, "Buffer"), 2) && Near((float)Field(c, "Activation"), 21.684608f), "requested/effective distances");
                Assert((float)Field(d, "innerRadius") == 10 && (float)Field(d, "bufferWidth") == 2 && (float)Field(d, "creationRadius") == 15, "distance writeback");
                d.PanTo(new Vector2(30, 30));
                yield return null;
                yield return null;
                Assert(d.Visible > 0 && d.Buffered > 0 && d.ActiveCount > d.Visible + d.Buffered, "three bands");
                lines.Add("PASS eight world/distance properties; logical data, lease, three bands, requested inputs retained");
                Apply(d, "cameraHeight", 18f, "cameraPitch", 35f, "cameraFieldOfView", 52f, "yaw", 90f, "moveSpeed", 4f, "yawSpeed", 30f, "freeYaw", false);
                yield return null;
                yield return null;
                Assert(Near(d.Observer.transform.position.y, 18) && Near(d.Observer.fieldOfView, 52) && Near(d.Observer.transform.eulerAngles.x, 35) && Near(d.Observer.transform.eulerAngles.y, 90), "camera pose");
                Vector3 orbitPosition = d.Observer.transform.position;
                Quaternion orbitRotation = d.Observer.transform.rotation;
                Apply(d, "cameraLocalPitch", 15f);
                yield return null;
                yield return null;
                Assert((orbitPosition - d.Observer.transform.position).sqrMagnitude < 1e-6f && Quaternion.Angle(orbitRotation * Quaternion.Euler(15f, 0f, 0f), d.Observer.transform.rotation) < .05f, "local pitch must rotate without orbiting");
                Apply(d, "cameraLocalPitch", 0f);
                yield return null;
                yield return null;
                Assert((orbitPosition - d.Observer.transform.position).sqrMagnitude < 1e-6f && Quaternion.Angle(orbitRotation, d.Observer.transform.rotation) < .05f, "local pitch reset");
                lines.Add("PASS local camera pitch; unchanged position, correct orientation and reset");
                var pos = d.Target;
                Call(d, "ApplyInput", 0f, 1f, 1f, .5f);
                Assert(Near(d.Target.x, pos.x + 2) && Near(d.Target.y, pos.y) && Near((float)Field(d, "yaw"), 90), "move speed/free yaw disabled");
                Apply(d, "freeYaw", true);
                Call(d, "ApplyInput", 0f, 0f, 1f, .5f);
                Assert(Near((float)Field(d, "yaw"), 105), "yaw speed/free yaw enabled");
                Apply(d, "freeYaw", false);
                yield return null;
                Assert(Near((float)Field(d, "yaw"), 105), "yaw should remain when disabling keyboard rotation");
                Assert(ReferenceEquals(entities, Field(d, "entities")), "camera rebuilt entities");
                lines.Add("PASS camera height/pitch/FOV/yaw; speed, turn speed and FreeYaw; no world rebuild");
                Apply(d, "showBlack", false, "measureEvery", false, "uiScale", 1.5f, "minimapSize", 300f, "minimapRefreshSeconds", .05f);
                yield return null;
                yield return null;
                var p = Field(d, "presentation");
                Assert(!(bool)Prop(p, "ShowBlack"), "show black");
                Assert(Near((float)Call(d, "MapWidth", 1920f, 1080f), 300) && Near((float)Call(d, "PanelScale", 1920f, 1080f), 1.5f) && Near((float)Field(p, "previousMapInterval"), .05f), "ui settings");
                var aoi = Field(d, "aoi");
                int q = (int)Prop(aoi, "Queries");
                yield return null;
                yield return null;
                Assert((int)Prop(aoi, "Queries") == q, "idle query");
                Apply(d, "measureEvery", true);
                yield return null;
                yield return null;
                Assert((int)Prop(aoi, "Queries") > q, "measure every");
                Apply(d, "measureEvery", false);
                lines.Add("PASS measureEvery, showBlack, UI scale, minimap size and refresh interval");
                for (int i = 0; i < 6; i++)
                {
                    Apply(d, "selectedAlgorithm", i);
                    yield return null;
                    yield return null;
                    Assert((int)Prop(Field(d, "aoi"), "Index") == i, "algorithm " + i);
                    Assert(ReferenceEquals(entities, Field(d, "entities")), "algorithm modified data");
                }

                for (int i = 0; i < 3; i++)
                {
                    Apply(d, "selectedRenderer", i);
                    yield return null;
                    yield return null;
                    Assert((int)Prop(Field(d, "presentation"), "Mode") == i, "renderer " + i + ": " + Field(d, "rendererError"));
                    Assert(ReferenceEquals(entities, Field(d, "entities")), "renderer modified data");
                }

                lines.Add("PASS all 6 algorithm choices and 3 rendering modes via SerializedObject");
                lines.Add("PASS all 23 fields; runtime frames, no physical mouse/keyboard events");
            }
            finally
            {
                // Also report partial evidence if an assertion throws (Unity logs exception).
                UnityEngine.Object.Destroy(root);
                running = false;
                // AoiDemo.OnDestroy restores the value it saw before Start; restore
                // original editor background setting after delayed Destroy completes.
                EditorApplication.delayCall += () =>
                {
                    Application.runInBackground = background;
                    if (SessionState.GetBool(AutoPlayKey, false))
                    {
                        SessionState.EraseBool(AutoPlayKey);
                        EditorApplication.ExitPlaymode();
                    }
                };
                if (!lines.Exists(x => x.StartsWith("PASS all 23")))
                {
                    lines.Add("FAIL or interrupted; see Editor.log for the assertion.");
                }

                File.WriteAllLines(Report, lines);
                Debug.Log(string.Join("\n", lines));
            }
        }
    }
}
