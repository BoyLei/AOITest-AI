using System;
using System.Collections;
using System.Globalization;
using System.IO;
using UnityEditor;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace AOITest
{
    /// <summary>
    /// 同一个 Editor 中串行安排核心回归、PlayMode 集成回归和 EditMode 性能基准。
    /// SessionState 保存调度阶段，正常进入退出 PlayMode 时不会重新发起已完成的测试。
    /// </summary>
    [InitializeOnLoad]
    public static class AoiIncrementalBenchmarkEditor
    {
        private const string DirectoryPath = "Artifacts/IncrementalLooseGridBenchmark-20261222";
        private const string Request = DirectoryPath + "/RunSuiteRequested.txt";
        private const string SuiteStatus = DirectoryPath + "/SuiteStatus.txt";
        private const string Regression = "Artifacts/IncrementalLooseGridRegression-20261222";
        private const string CoreRequest = Regression + "/RunRequested.txt";
        private const string CoreResult = Regression + "/UnityRegression.txt";
        private const string IntegrationRequest = Regression + "/RunIntegrationRequested.txt";
        private const string IntegrationResult = Regression + "/UnityIntegrationRegression.txt";
        private const string StageKey = "AOITest.IncrementalSuite.Stage";
        private const string StartKey = "AOITest.IncrementalSuite.Start";
        private static IEnumerator benchmark;
        static AoiIncrementalBenchmarkEditor()
        {
            EditorApplication.update += Tick;
            AssemblyReloadEvents.beforeAssemblyReload += OnReload;
        }

        [MenuItem("AOITest/Run incremental grid suite")]
        public static void RequestRun()
        {
            if (SessionState.GetString(StageKey, "") != "")
            {
                return;
            }

            Directory.CreateDirectory(DirectoryPath);
            File.WriteAllText(Request, DateTime.UtcNow.ToString("O", CultureInfo.InvariantCulture));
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
                        BeginIfRequested();
                        break;
                    case "core":
                        AdvanceCore();
                        break;
                    case "integration":
                        AdvanceIntegration();
                        break;
                    case "restore":
                        StartBenchmarkWhenReady();
                        break;
                    case "benchmark":
                        AdvanceBenchmark();
                        break;
                    default:
                        Fail("Unknown stage " + stage);
                        break;
                }
            }
            catch (Exception error)
            {
                Fail(error.ToString());
                Debug.LogException(error);
            }
        }

        private static void BeginIfRequested()
        {
            if (!File.Exists(Request) || EditorApplication.isPlayingOrWillChangePlaymode)
            {
                return;
            }

            if (DateTime.UtcNow - File.GetLastWriteTimeUtc(Request) > TimeSpan.FromMinutes(15))
            {
                File.Delete(Request);
                return;
            }

            // 不擅自切换场景或保存用户尚未确认的修改。
            var scene = SceneManager.GetActiveScene();
            if (scene.path != AoiSceneSetup.Path || scene.isDirty)
            {
                File.WriteAllText(SuiteStatus, "BLOCKED: open clean AOITest scene before running suite");
                return;
            }

            File.Delete(Request);
            Directory.CreateDirectory(Regression);
            if (File.Exists(CoreRequest) || File.Exists(IntegrationRequest))
            {
                Fail("Independent regression already requested; do not run simultaneously");
                return;
            }

            SetStage("core");
            File.WriteAllText(CoreRequest, DateTime.UtcNow.ToString("O", CultureInfo.InvariantCulture));
        }

        private static void AdvanceCore()
        {
            if (!Fresh(CoreResult, out string result))
            {
                return;
            }

            if (result.Contains("\nFAIL"))
            {
                Fail("Core regression failed");
                return;
            }

            if (!result.Contains("PASS assertions="))
            {
                return;
            }

            SetStage("integration");
            File.WriteAllText(IntegrationRequest, DateTime.UtcNow.ToString("O", CultureInfo.InvariantCulture));
        }

        private static void AdvanceIntegration()
        {
            if (!Fresh(IntegrationResult, out string result))
            {
                return;
            }

            string terminal = LastLine(result);
            if (terminal.StartsWith("FAIL", StringComparison.Ordinal))
            {
                if (EditorApplication.isPlaying)
                {
                    EditorApplication.ExitPlaymode();
                }

                Fail("Integration regression failed");
                return;
            }

            if (terminal != "PASS")
            {
                return;
            }

            SetStage("restore");
            if (EditorApplication.isPlaying)
            {
                EditorApplication.ExitPlaymode();
            }
        }

        private static void StartBenchmarkWhenReady()
        {
            if (EditorApplication.isPlayingOrWillChangePlaymode || EditorApplication.isCompiling || EditorApplication.isUpdating)
            {
                return;
            }

            SetStage("benchmark");
            benchmark = AoiIncrementalBenchmark.Run(DirectoryPath);
        }

        private static void AdvanceBenchmark()
        {
            if (benchmark == null)
            {
                Fail("Performance iterator lost (assembly reload or PlayMode change)");
                return;
            }

            if (EditorApplication.isPlayingOrWillChangePlaymode)
            {
                Fail("PlayMode changed during performance run");
                return;
            }

            if (benchmark.MoveNext())
            {
                return;
            }

            DisposeBenchmark();
            string result = File.ReadAllText(Path.Combine(DirectoryPath, "Status.txt"));
            if (!result.StartsWith("PASS ", StringComparison.Ordinal))
            {
                Fail("Performance run incomplete: " + result);
                return;
            }

            File.WriteAllText(SuiteStatus, "PASS core + integration + benchmark; " + result);
            SessionState.EraseString(StageKey);
            SessionState.EraseString(StartKey);
        }

        private static void SetStage(string stage)
        {
            SessionState.SetString(StageKey, stage);
            SessionState.SetString(StartKey, DateTime.UtcNow.ToString("O", CultureInfo.InvariantCulture));
            File.WriteAllText(SuiteStatus, "RUNNING " + stage + " " + DateTime.UtcNow.ToString("O", CultureInfo.InvariantCulture));
        }

        private static bool Fresh(string path, out string result)
        {
            result = "";
            DateTime since = DateTime.Parse(SessionState.GetString(StartKey, ""), CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind);
            if (DateTime.UtcNow - since > TimeSpan.FromMinutes(10))
            {
                throw new TimeoutException("Regression did not complete: " + path);
            }

            if (!File.Exists(path) || File.GetLastWriteTimeUtc(path) < since)
            {
                return false;
            }

            result = File.ReadAllText(path);
            return true;
        }

        private static string LastLine(string result)
        {
            string[] lines = result.TrimEnd().Split('\n');
            return lines[lines.Length - 1].Trim();
        }

        private static void DisposeBenchmark()
        {
            if (benchmark is IDisposable disposable)
            {
                disposable.Dispose();
            }

            benchmark = null;
        }

        private static void Fail(string reason)
        {
            DisposeBenchmark();
            Directory.CreateDirectory(DirectoryPath);
            File.WriteAllText(SuiteStatus, "FAIL " + reason);
            SessionState.EraseString(StageKey);
            SessionState.EraseString(StartKey);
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
