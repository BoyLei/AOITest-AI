using System;
using System.Collections;
using System.IO;
using UnityEditor;
using UnityEngine;

namespace AOITest
{
    /// <summary>
    /// 在当前编辑器内显式启动生命周期基准，不切换场景或打开另一个 Unity。
    /// </summary>
    [InitializeOnLoad]
    public static class AoiLifecycleBenchmarkEditor
    {
        private const string DirectoryPath = "Artifacts/LifecycleAoiBenchmark-20261221";
        private const string RequestPath = DirectoryPath + "/RunRequested.txt";
        private static IEnumerator runner;
        static AoiLifecycleBenchmarkEditor()
        {
            EditorApplication.update += Tick;
            AssemblyReloadEvents.beforeAssemblyReload += Stop;
        }

        [MenuItem("AOITest/Run lifecycle benchmark")]
        public static void RequestRun()
        {
            if (runner != null)
            {
                return;
            }

            Directory.CreateDirectory(DirectoryPath);
            File.WriteAllText(RequestPath, "run");
        }

        private static void Tick()
        {
            if (EditorApplication.isCompiling || EditorApplication.isUpdating)
            {
                return;
            }

            if (runner == null)
            {
                if (!File.Exists(RequestPath))
                {
                    return;
                }

                // 避免热导入完成后启动之前遗留的过期请求。
                if (DateTime.UtcNow - File.GetLastWriteTimeUtc(RequestPath) > TimeSpan.FromMinutes(15))
                {
                    File.Delete(RequestPath);
                    return;
                }

                if (EditorApplication.isPlayingOrWillChangePlaymode)
                {
                    return;
                }

                File.Delete(RequestPath);
                runner = AoiLifecycleBenchmark.Run(DirectoryPath);
            }

            try
            {
                if (!runner.MoveNext())
                {
                    Stop();
                }
            }
            catch (Exception error)
            {
                Stop();
                File.AppendAllText(Path.Combine(DirectoryPath, "Status.txt"), "\nERROR " + error);
                Debug.LogException(error);
            }
        }

        private static void Stop()
        {
            if (runner is IDisposable disposable)
            {
                disposable.Dispose();
            }

            runner = null;
        }
    }
}
