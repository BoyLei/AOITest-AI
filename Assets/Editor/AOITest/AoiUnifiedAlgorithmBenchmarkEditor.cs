using System;
using System.Collections;
using System.Globalization;
using System.IO;
using UnityEditor;
using UnityEngine.SceneManagement;

namespace AOITest
{
    /// <summary>在同一现有Editor的编辑态执行统一八路线基准，支持本次测试专用中止请求。</summary>
    [InitializeOnLoad]
    internal static class AoiUnifiedAlgorithmBenchmarkEditor
    {
        private const string Output = "Artifacts/UnifiedAlgorithmBenchmark-20261222";
        private const string Request = Output + "/RunRequested.txt";
        private const string Abort = Output + "/AbortRequested.txt";
        private const string Status = Output + "/SuiteStatus.txt";
        private static IEnumerator iterator;
        private static string directory;
        static AoiUnifiedAlgorithmBenchmarkEditor()
        {
            EditorApplication.update += Tick;
            AssemblyReloadEvents.beforeAssemblyReload += BeforeReload;
        }

        [MenuItem("AOITest/Run unified eight algorithm benchmark")]
        private static void RequestRun()
        {
            Directory.CreateDirectory(Output);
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
                if (iterator != null)
                {
                    if (File.Exists(Abort))
                    {
                        bool fresh = DateTime.UtcNow - File.GetLastWriteTimeUtc(Abort) < TimeSpan.FromMinutes(15);
                        File.Delete(Abort);
                        if (fresh)
                        {
                            Fail("requested safe abort");
                            return;
                        }
                    }

                    if (EditorApplication.isPlayingOrWillChangePlaymode)
                    {
                        Fail("unexpected PlayMode transition");
                        return;
                    }

                    if (!iterator.MoveNext())
                    {
                        Dispose();
                        File.WriteAllText(Status, File.ReadAllText(Path.Combine(directory, "Status.txt")) + " " + directory);
                    }

                    return;
                }

                if (!File.Exists(Request) || EditorApplication.isPlayingOrWillChangePlaymode)
                {
                    return;
                }

                if (DateTime.UtcNow - File.GetLastWriteTimeUtc(Request) > TimeSpan.FromMinutes(15))
                {
                    File.Delete(Request);
                    return;
                }

                if (SceneManager.GetActiveScene().path != AoiSceneSetup.Path || SceneManager.GetActiveScene().isDirty)
                {
                    File.WriteAllText(Status, "BLOCKED: clean AOITest scene required");
                    return;
                }

                // 另一个持久套件不可与本基准并行。
                string observerStatus = "Artifacts/ObserverRuntimeBenchmark-20261222/SuiteStatus.txt";
                if (File.Exists(observerStatus) && File.ReadAllText(observerStatus).StartsWith("RUNNING ", StringComparison.Ordinal))
                {
                    File.WriteAllText(Status, "BLOCKED: observer runtime suite still active");
                    return;
                }

                File.Delete(Request);
                directory = Path.Combine(Output, DateTime.UtcNow.ToString("yyyyMMddTHHmmssfffZ", CultureInfo.InvariantCulture));
                Directory.CreateDirectory(directory);
                File.WriteAllText(Status, "RUNNING " + directory);
                iterator = AoiUnifiedAlgorithmBenchmark.Run(directory);
            }
            catch (Exception error)
            {
                Fail(error.ToString());
            }
        }

        private static void Dispose()
        {
            if (iterator is IDisposable disposable)
            {
                disposable.Dispose();
            }

            iterator = null;
        }

        private static void Fail(string reason)
        {
            Dispose();
            File.WriteAllText(Status, "FAIL " + reason);
            if (!string.IsNullOrEmpty(directory))
            {
                File.WriteAllText(Path.Combine(directory, "Status.txt"), "FAIL " + reason);
            }
        }

        private static void BeforeReload()
        {
            if (iterator != null)
            {
                Fail("assembly reload interrupted unified benchmark");
            }
        }
    }
}
