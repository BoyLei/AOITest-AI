using System;
using System.IO;
using UnityEditor;
using UnityEngine;

namespace AOITest
{
    /// <summary>
    /// 在唯一已打开Editor内显式执行纯索引正确性回归，不创建场景或切换PlayMode。
    /// </summary>
    [InitializeOnLoad]
    public static class AoiLooseGridRegressionEditor
    {
        private const string OutputDirectory = "Artifacts/IncrementalLooseGridRegression-20261222";
        private const string Request = OutputDirectory + "/RunRequested.txt";
        private const string Report = OutputDirectory + "/UnityRegression.txt";
        private static bool running;
        static AoiLooseGridRegressionEditor()
        {
            EditorApplication.update += Check;
        }

        [MenuItem("AOITest/Run incremental loose-grid regression")]
        public static void RequestRun()
        {
            Directory.CreateDirectory(OutputDirectory);
            File.WriteAllText(Request, DateTime.UtcNow.ToString("O"));
        }

        private static void Check()
        {
            if (running || EditorApplication.isCompiling || EditorApplication.isUpdating || EditorApplication.isPlayingOrWillChangePlaymode || !File.Exists(Request))
            {
                return;
            }

            if (DateTime.UtcNow - File.GetLastWriteTimeUtc(Request) > TimeSpan.FromMinutes(10))
            {
                File.Delete(Request);
                return;
            }

            running = true;
            string header = "UTC " + DateTime.UtcNow.ToString("O") + "\nUnity " + Application.unityVersion + " / " + SystemInfo.graphicsDeviceType + "\n";
            File.WriteAllText(Report, header + "RUNNING\n");
            File.Delete(Request);
            try
            {
                string report = AoiLooseGridRegression.Run();
                File.WriteAllText(Report, header + report + "\n");
            }
            catch (Exception exception)
            {
                File.WriteAllText(Report, header + "FAIL\n" + exception + "\n");
                Debug.LogException(exception);
            }
            finally
            {
                running = false;
            }
        }
    }
}
