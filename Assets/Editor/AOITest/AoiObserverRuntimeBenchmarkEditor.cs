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
    /// 使用唯一当前 AOITest Editor 串行启动既有相机回归、新观察历史回归及真实性能。
    /// 自动退出PlayMode；不关闭编辑器，不选择其他工程或改变前台窗口。
    /// </summary>
    [InitializeOnLoad]
    internal static class AoiObserverRuntimeBenchmarkEditor
    {
        private const string Output = "Artifacts/ObserverRuntimeBenchmark-20261222";
        private const string Request = Output + "/RunSuiteRequested.txt";
        private const string Suite = Output + "/SuiteStatus.txt";
        private const string AbortRequest = Output + "/AbortRequested.txt";
        private const string StageKey = "AOITest.ObserverRuntimeSuite.Stage";
        private const string StartKey = "AOITest.ObserverRuntimeSuite.Start";
        private const string RunKey = "AOITest.ObserverRuntimeSuite.Run";
        private const string SawPlayKey = "AOITest.ObserverRuntimeSuite.SawPlay";
        private const string OldDirectory = "Artifacts/CameraBucketRegression-20261222";
        private const string NewDirectory = "Artifacts/ObserverRuntimeRegression-20261222";
        private static IEnumerator iterator;
        static AoiObserverRuntimeBenchmarkEditor()
        {
            EditorApplication.update += Tick;
            AssemblyReloadEvents.beforeAssemblyReload += BeforeReload;
        }

        [MenuItem("AOITest/Run observer runtime suite")]
        private static void RequestRun()
        {
            if (SessionState.GetString(StageKey, "") != "")
            {
                return;
            }

            Directory.CreateDirectory(Output);
            File.WriteAllText(Request, DateTime.UtcNow.ToString("O", CultureInfo.InvariantCulture));
        }

        /// <summary>仅停止此项目当前套件，保存已有输出并正常退出PlayMode。</summary>
        [MenuItem("AOITest/Abort observer runtime suite")]
        private static void RequestAbort()
        {
            if (SessionState.GetString(StageKey, "") != "")
            {
                File.WriteAllText(AbortRequest, DateTime.UtcNow.ToString("O", CultureInfo.InvariantCulture));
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
                if (File.Exists(AbortRequest))
                {
                    bool fresh = DateTime.UtcNow - File.GetLastWriteTimeUtc(AbortRequest) < TimeSpan.FromMinutes(15);
                    File.Delete(AbortRequest);
                    if (fresh && stage != "" && SceneManager.GetActiveScene().path == AoiSceneSetup.Path)
                    {
                        Fail("requested safe suite abort");
                        return;
                    }
                }

                if (stage == "old" || stage == "new" || stage == "perf")
                {
                    if (EditorApplication.isPlaying)
                    {
                        SessionState.SetBool(SawPlayKey, true);
                    }
                    else if (!EditorApplication.isPlayingOrWillChangePlaymode && SessionState.GetBool(SawPlayKey, false))
                    {
                        Fail("PlayMode exited before regression/performance completed");
                        return;
                    }
                }

                switch (stage)
                {
                    case "":
                        Begin();
                        break;
                    case "old":
                        WaitRegression(OldDirectory, "UnityCameraBucketRegression.txt", "new");
                        break;
                    case "new":
                        WaitRegression(NewDirectory, "UnityObserverRuntimeRegression.txt", "perf");
                        break;
                    case "perf":
                        Advance();
                        break;
                    case "restore":
                        if (!EditorApplication.isPlayingOrWillChangePlaymode)
                        {
                            string run = SessionState.GetString(RunKey, "");
                            string result = File.ReadAllText(Path.Combine(run, "Status.txt"));
                            File.WriteAllText(Suite, (result.StartsWith("PASS ", StringComparison.Ordinal) ? "PASS " : "FAIL ") + "restored EditMode; " + run + " " + result);
                            Clear();
                        }

                        break;
                    case "fail_restore":
                        if (!EditorApplication.isPlayingOrWillChangePlaymode)
                        {
                            File.AppendAllText(Suite, "\nrestored EditMode\nFAIL");
                            Clear();
                        }

                        break;
                }
            }
            catch (Exception exception)
            {
                Fail(exception.ToString());
            }
        }

        private static void Begin()
        {
            if (!File.Exists(Request) || EditorApplication.isPlayingOrWillChangePlaymode)
            {
                return;
            }

            if (DateTime.UtcNow - File.GetLastWriteTimeUtc(Request) > TimeSpan.FromMinutes(15))
            {
                File.Delete(Request);
                File.WriteAllText(Suite, "FAIL expired request");
                return;
            }

            var scene = SceneManager.GetActiveScene();
            if (scene.path != AoiSceneSetup.Path || scene.isDirty)
            {
                File.WriteAllText(Suite, "BLOCKED: current scene must be clean AOITest");
                return;
            }

            if (File.Exists(Path.Combine(OldDirectory, "RunRequested.txt")) || File.Exists(Path.Combine(NewDirectory, "RunRequested.txt")))
            {
                File.WriteAllText(Suite, "BLOCKED: another regression request pending");
                return;
            }

            string id = DateTime.UtcNow.ToString("yyyyMMddTHHmmssfffZ", CultureInfo.InvariantCulture);
            string run = Path.Combine(Output, id);
            Directory.CreateDirectory(run);
            SessionState.SetString(RunKey, run);
            SessionState.SetBool(SawPlayKey, false);
            File.Delete(Request);
            StartRegression(OldDirectory, "old", "UnityCameraBucketRegression.txt");
        }

        private static void StartRegression(string directory, string stage, string filename)
        {
            Directory.CreateDirectory(directory);
            string run = SessionState.GetString(RunKey, "");
            string target = Path.Combine(directory, filename);
            if (File.Exists(target))
            {
                File.Copy(target, Path.Combine(run, "Previous-" + filename), true);
            }

            SetStage(stage);
            File.WriteAllText(Path.Combine(directory, "RunRequested.txt"), DateTime.UtcNow.ToString("O", CultureInfo.InvariantCulture));
        }

        private static void WaitRegression(string directory, string filename, string next)
        {
            DateTime since = DateTime.Parse(SessionState.GetString(StartKey, ""), CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind);
            if (DateTime.UtcNow - since > TimeSpan.FromMinutes(15))
            {
                throw new TimeoutException("regression timeout " + filename);
            }

            string path = Path.Combine(directory, filename);
            if (!File.Exists(path) || File.GetLastWriteTimeUtc(path) < since)
            {
                return;
            }

            string[] lines = File.ReadAllText(path).TrimEnd().Split('\n');
            string failure = Array.Find(lines, line => line.TrimStart().StartsWith("FAIL ", StringComparison.Ordinal));
            string last = lines[lines.Length - 1].Trim();
            if (failure != null || last == "FAIL")
            {
                throw new InvalidOperationException("regression failed " + filename + ": " + (failure ?? last));
            }

            if (last != "PASS" || !EditorApplication.isPlaying)
            {
                return;
            }

            string run = SessionState.GetString(RunKey, "");
            File.Copy(path, Path.Combine(run, filename), true);
            // Restore the old frozen evidence after collecting the fresh terminal report.
            string previous = Path.Combine(run, "Previous-" + filename);
            if (File.Exists(previous))
            {
                File.Copy(previous, path, true);
            }

            if (next == "new")
            {
                StartRegression(NewDirectory, "new", "UnityObserverRuntimeRegression.txt");
            }
            else
            {
                SetStage("perf");
                iterator = AoiObserverRuntimeBenchmark.Run(run);
            }
        }

        private static void Advance()
        {
            if (iterator == null || !EditorApplication.isPlaying)
            {
                throw new InvalidOperationException("performance interrupted");
            }

            if (iterator.MoveNext())
            {
                return;
            }

            DisposeIterator();
            SetStage("restore");
            EditorApplication.ExitPlaymode();
        }

        private static void SetStage(string stage)
        {
            SessionState.SetString(StageKey, stage);
            SessionState.SetString(StartKey, DateTime.UtcNow.ToString("O", CultureInfo.InvariantCulture));
            File.WriteAllText(Suite, "RUNNING " + stage + " " + SessionState.GetString(RunKey, ""));
        }

        private static void DisposeIterator()
        {
            if (iterator is IDisposable disposable)
            {
                disposable.Dispose();
            }

            iterator = null;
        }

        private static void Fail(string reason)
        {
            DisposeIterator();
            string run = SessionState.GetString(RunKey, "");
            if (!string.IsNullOrEmpty(run))
            {
                File.WriteAllText(Path.Combine(run, "Status.txt"), "FAIL " + reason);
                string stage = SessionState.GetString(StageKey, "");
                if (stage == "old")
                {
                    PreserveRegressionFailure(run, OldDirectory, "UnityCameraBucketRegression.txt");
                }
                else if (stage == "new")
                {
                    PreserveRegressionFailure(run, NewDirectory, "UnityObserverRuntimeRegression.txt");
                }
            }

            File.WriteAllText(Suite, "FAIL " + reason);
            if (EditorApplication.isPlayingOrWillChangePlaymode)
            {
                SessionState.SetString(StageKey, "fail_restore");
                if (EditorApplication.isPlaying)
                {
                    EditorApplication.ExitPlaymode();
                }
            }
            else
            {
                Clear();
            }
        }

        private static void PreserveRegressionFailure(string run, string directory, string filename)
        {
            string previous = Path.Combine(run, "Previous-" + filename);
            string current = Path.Combine(directory, filename);
            if (File.Exists(current))
            {
                File.Copy(current, Path.Combine(run, "Failure-" + filename), true);
                if (File.Exists(previous))
                {
                    File.Copy(previous, current, true);
                }
            }
        }

        private static void Clear()
        {
            SessionState.EraseString(StageKey);
            SessionState.EraseString(StartKey);
            SessionState.EraseString(RunKey);
            SessionState.EraseBool(SawPlayKey);
        }

        private static void BeforeReload()
        {
            if (iterator != null)
            {
                Fail("Assembly reload interrupted benchmark");
            }
        }
    }
}
