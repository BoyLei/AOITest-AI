using System;
using System.Collections;
using System.Globalization;
using System.IO;
using UnityEditor;
using UnityEditor.Compilation;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace AOITest
{
    /// <summary>
    /// 现有 Editor 串行执行真实相机回归、同一 PlayMode 精粗性能对照并自动退出恢复。
    /// SessionState 跨正常 domain reload 保留调度阶段，不为切换测试关闭 Unity。
    /// </summary>
    [InitializeOnLoad]
    public static class AoiFrustumBenchmarkEditor
    {
        private const string Output = "Artifacts/CameraBucketFrustumBenchmark-20261222";
        private const string Request = Output + "/RunSuiteRequested.txt";
        private const string Suite = Output + "/SuiteStatus.txt";
        private const string RefreshRequest = Output + "/RefreshRequested.txt";
        private const string RefreshStatus = Output + "/RefreshStatus.txt";
        private const string RefreshKey = "AOITest.FrustumSuite.RefreshId";
        private const string RefreshErrorsKey = "AOITest.FrustumSuite.RefreshErrors";
        private const string RegressionDirectory = "Artifacts/CameraBucketRegression-20261222";
        private const string RegressionRequest = RegressionDirectory + "/RunRequested.txt";
        private const string RegressionReport = RegressionDirectory + "/UnityCameraBucketRegression.txt";
        private const string StageKey = "AOITest.FrustumSuite.Stage";
        private const string StartKey = "AOITest.FrustumSuite.Start";
        private static IEnumerator benchmark;
        private static int stableRefreshTicks;
        static AoiFrustumBenchmarkEditor()
        {
            EditorApplication.update += Tick;
            AssemblyReloadEvents.beforeAssemblyReload += OnReload;
            CompilationPipeline.assemblyCompilationFinished += OnAssemblyCompiled;
        }

        [MenuItem("AOITest/Run camera frustum suite")]
        public static void RequestRun()
        {
            if (SessionState.GetString(StageKey, "") == "")
            {
                Directory.CreateDirectory(Output);
                File.WriteAllText(Request, DateTime.UtcNow.ToString("O", CultureInfo.InvariantCulture));
            }
        }

        private static void Tick()
        {
            if (EditorApplication.isCompiling || EditorApplication.isUpdating)
            {
                return;
            }

            try
            {
                string stage = SessionState.GetString(StageKey, "");
                switch (stage)
                {
                    case "":
                        if (!RefreshIfRequested())
                        {
                            Begin();
                        }

                        break;
                    case "regression":
                        WaitRegression();
                        break;
                    case "benchmark":
                        Advance();
                        break;
                    case "restore":
                        if (!EditorApplication.isPlayingOrWillChangePlaymode)
                        {
                            string result = File.ReadAllText(Path.Combine(Output, "Status.txt"));
                            File.WriteAllText(Suite, (result.StartsWith("PASS ", StringComparison.Ordinal) ? "PASS " : "FAIL ") + "regression and performance completed; restored EditMode; " + result);
                            Clear();
                        }

                        break;
                }
            }
            catch (Exception error)
            {
                Fail(error.ToString());
                Debug.LogException(error);
            }
        }

        /// <summary>独立请求现有 Editor 在编辑态同步导入源文件；不修改全局偏好。</summary>
        [MenuItem("AOITest/Refresh current editor")]
        public static void RequestRefresh()
        {
            if (SessionState.GetString(StageKey, "") == "" && SessionState.GetString(RefreshKey, "") == "")
            {
                Directory.CreateDirectory(Output);
                File.WriteAllText(RefreshRequest, DateTime.UtcNow.ToString("O", CultureInfo.InvariantCulture));
            }
        }

        private static bool RefreshIfRequested()
        {
            string id = SessionState.GetString(RefreshKey, "");
            if (id != "")
            {
                if (EditorApplication.isPlayingOrWillChangePlaymode)
                {
                    return true;
                }

                // Tick 已守卫 isCompiling / isUpdating，额外等待数次稳定循环。
                if (++stableRefreshTicks < 3)
                {
                    return true;
                }

                int errors = SessionState.GetInt(RefreshErrorsKey, 0);
                File.WriteAllText(RefreshStatus, (errors == 0 ? "PASS editor idle after refresh " : "FAIL compile errors ") + id + " errors=" + errors + " / regression still required");
                SessionState.EraseString(RefreshKey);
                SessionState.EraseInt(RefreshErrorsKey);
                stableRefreshTicks = 0;
                return true;
            }

            if (!File.Exists(RefreshRequest) || EditorApplication.isPlayingOrWillChangePlaymode)
            {
                return false;
            }

            if (SceneManager.GetActiveScene().path != AoiSceneSetup.Path)
            {
                File.WriteAllText(RefreshStatus, "BLOCKED: not AOITest scene");
                return true;
            }

            id = File.ReadAllText(RefreshRequest).Trim();
            if (id.Length == 0 || DateTime.UtcNow - File.GetLastWriteTimeUtc(RefreshRequest) > TimeSpan.FromMinutes(15))
            {
                File.Delete(RefreshRequest);
                File.WriteAllText(RefreshStatus, "FAIL expired or empty refresh request");
                return true;
            }

            // 保存请求与状态后再刷新；正常 assembly reload 不重复执行同一请求。
            File.Delete(RefreshRequest);
            SessionState.SetString(RefreshKey, id);
            SessionState.SetInt(RefreshErrorsKey, 0);
            stableRefreshTicks = 0;
            File.WriteAllText(RefreshStatus, "RUNNING " + id);
            try
            {
                AssetDatabase.Refresh(ImportAssetOptions.ForceSynchronousImport);
            }
            catch (Exception error)
            {
                File.WriteAllText(RefreshStatus, "FAIL refresh " + id + " " + error.Message);
                SessionState.EraseString(RefreshKey);
                SessionState.EraseInt(RefreshErrorsKey);
            }

            return true;
        }

        private static void OnAssemblyCompiled(string assemblyPath, CompilerMessage[] messages)
        {
            if (SessionState.GetString(RefreshKey, "") == "")
            {
                return;
            }

            int errors = SessionState.GetInt(RefreshErrorsKey, 0);
            foreach (CompilerMessage message in messages)
            {
                if (message.type == CompilerMessageType.Error)
                {
                    errors++;
                }
            }

            SessionState.SetInt(RefreshErrorsKey, errors);
        }

        private static void Begin()
        {
            if (!File.Exists(Request) || EditorApplication.isPlayingOrWillChangePlaymode)
            {
                return;
            }

            if (File.Exists(RefreshStatus) && File.GetLastWriteTimeUtc(RefreshStatus) >= File.GetLastWriteTimeUtc(Request) &&
                File.ReadAllText(RefreshStatus).StartsWith("FAIL", StringComparison.Ordinal))
            {
                File.WriteAllText(Suite, "BLOCKED: preceding refresh failed; fix compile errors before new request");
                return;
            }

            if (DateTime.UtcNow - File.GetLastWriteTimeUtc(Request) > TimeSpan.FromMinutes(15))
            {
                File.Delete(Request);
                return;
            }

            var scene = SceneManager.GetActiveScene();
            if (scene.path != AoiSceneSetup.Path || scene.isDirty)
            {
                File.WriteAllText(Suite, "BLOCKED: current scene must be clean AOITest");
                return;
            }

            if (File.Exists(RegressionRequest))
            {
                File.WriteAllText(Suite, "BLOCKED: another regression request exists");
                return;
            }

            File.Delete(Request);
            Directory.CreateDirectory(RegressionDirectory);
            SetStage("regression");
            File.WriteAllText(RegressionRequest, DateTime.UtcNow.ToString("O", CultureInfo.InvariantCulture));
        }

        private static void WaitRegression()
        {
            DateTime since = DateTime.Parse(SessionState.GetString(StartKey, ""), CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind);
            if (DateTime.UtcNow - since > TimeSpan.FromMinutes(10))
            {
                throw new TimeoutException("Camera bucket regression did not finish");
            }

            if (!File.Exists(RegressionReport) || File.GetLastWriteTimeUtc(RegressionReport) < since)
            {
                return;
            }

            string[] lines = File.ReadAllText(RegressionReport).TrimEnd().Split('\n');
            string last = lines[lines.Length - 1].Trim();
            string failure = Array.Find(lines, line => line.TrimStart().StartsWith("FAIL ", StringComparison.Ordinal));
            if (failure != null || last == "FAIL")
            {
                Fail("Regression failed: " + (failure ?? last));
                return;
            }

            if (last != "PASS" || !EditorApplication.isPlaying)
            {
                return;
            }

            SetStage("benchmark");
            benchmark = AoiFrustumBenchmark.Run(Output);
        }

        private static void Advance()
        {
            if (benchmark == null || !EditorApplication.isPlaying)
            {
                Fail("Performance iterator interrupted before completion");
                return;
            }

            if (benchmark.MoveNext())
            {
                return;
            }

            DisposeBenchmark();
            SetStage("restore");
            EditorApplication.ExitPlaymode();
        }

        private static void SetStage(string stage)
        {
            SessionState.SetString(StageKey, stage);
            SessionState.SetString(StartKey, DateTime.UtcNow.ToString("O", CultureInfo.InvariantCulture));
            File.WriteAllText(Suite, "RUNNING " + stage + " " + DateTime.UtcNow.ToString("O", CultureInfo.InvariantCulture));
        }

        private static void DisposeBenchmark()
        {
            if (benchmark is IDisposable disposable)
            {
                disposable.Dispose();
            }

            benchmark = null;
        }

        private static void Clear()
        {
            SessionState.EraseString(StageKey);
            SessionState.EraseString(StartKey);
        }

        private static void Fail(string reason)
        {
            DisposeBenchmark();
            File.WriteAllText(Suite, "FAIL " + reason);
            Clear();
            if (EditorApplication.isPlaying)
            {
                EditorApplication.ExitPlaymode();
            }
        }

        private static void OnReload()
        {
            if (benchmark != null)
            {
                Fail("Assembly reload interrupted performance test");
            }
        }
    }
}
