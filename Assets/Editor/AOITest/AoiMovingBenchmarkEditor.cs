using System;
using System.IO;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace AOITest
{
    /// <summary>
    /// 显式触发本工程的动态基准，不打开其他项目或保存未确认的场景改动。
    /// </summary>
    [InitializeOnLoad]
    public static class AoiMovingBenchmarkEditor
    {
        private const string Request = "Artifacts/MovingAoiBenchmark-20261221/RunRequested.txt";
        private const string Status = "Artifacts/MovingAoiBenchmark-20261221/EditorStatus.txt";
        private const string EnterKey = "AOITest.MovingBenchmark.Enter";
        private static double waitingSince;

        static AoiMovingBenchmarkEditor()
        {
            EditorApplication.update += Check;
        }

        [MenuItem("AOITest/Run moving benchmark")]
        public static void RequestRun()
        {
            Directory.CreateDirectory(Path.GetDirectoryName(Request));
            File.WriteAllText(Request, "run");
        }

        private static void Check()
        {
            if (EditorApplication.isCompiling || EditorApplication.isUpdating || !File.Exists(Request))
            {
                return;
            }

            if (DateTime.UtcNow - File.GetLastWriteTimeUtc(Request) > TimeSpan.FromMinutes(15))
            {
                File.Delete(Request);
                File.WriteAllText(Status, "Expired request; no action.");
                return;
            }

            var scene = SceneManager.GetActiveScene();
            if (scene.path != AoiSceneSetup.Path)
            {
                return;
            }

            var demo = UnityEngine.Object.FindObjectOfType<AoiDemo>();
            if (!demo)
            {
                return;
            }

            if (!EditorApplication.isPlaying)
            {
                if (EditorApplication.isPlayingOrWillChangePlaymode)
                {
                    return;
                }

                bool wasDirty = scene.isDirty;
                var serialized = new SerializedObject(demo);
                serialized.FindProperty("uiScale").floatValue = 2.5f;
                serialized.FindProperty("minimapSize").floatValue = 450;
                serialized.FindProperty("moveEntities").boolValue = true;
                serialized.ApplyModifiedProperties();
                if (!wasDirty && scene.isDirty)
                {
                    EditorSceneManager.SaveScene(scene);
                }

                SessionState.SetBool(EnterKey, true);
                File.WriteAllText(Status, "Entering PlayMode in AOITest.");
                EditorApplication.EnterPlaymode();
                return;
            }

            if (demo.CandidateName == null)
            {
                if (waitingSince == 0)
                {
                    waitingSince = EditorApplication.timeSinceStartup;
                }

                if (EditorApplication.timeSinceStartup - waitingSince > 3 && !SessionState.GetBool(EnterKey, false))
                {
                    // Reloaded running MonoBehaviour has no initialized runtime state.
                    SessionState.SetBool(EnterKey, true);
                    EditorApplication.ExitPlaymode();
                }

                return;
            }

            SessionState.SetBool(EnterKey, false);
            waitingSince = 0;
            File.Delete(Request);
            demo.ConfigureMovingDisplay();
            File.WriteAllText(Status, "Started real Unity moving benchmark at " + DateTime.Now);
            demo.RunMovingBenchmark();
        }
    }
}
