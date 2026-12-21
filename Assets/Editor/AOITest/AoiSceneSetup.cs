using UnityEngine;
using UnityEditor;
using UnityEditor.SceneManagement;
using System;
using System.Linq;

namespace AOITest
{
    /// <summary>
    /// 生成并保存测试场景及配置测试入口。
    /// </summary>
    public static class AoiSceneSetup
    {
        public const string Path = "Assets/Scenes/AOITest.unity";
        [MenuItem("AOITest/Create or refresh scene")]
        public static void Create()
        {
            var scene = EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);
            var go = new GameObject("AOI Observer Camera");
            var camera = go.AddComponent<Camera>();
            go.tag = "MainCamera";
            camera.orthographic = false;
            camera.fieldOfView = 60;
            camera.nearClipPlane = .1f;
            camera.farClipPlane = 180;
            camera.allowHDR = false;
            camera.allowMSAA = false;
            camera.clearFlags = CameraClearFlags.SolidColor;
            camera.backgroundColor = new Color(.30f, .33f, .37f);
            camera.transform.rotation = Quaternion.Euler(AoiDemo.DefaultPitch, 0, 0);
            camera.transform.position = new Vector3(100, .6f, 100) - camera.transform.forward * ((AoiDemo.DefaultHeight - .6f) / Mathf.Sin(AoiDemo.DefaultPitch * Mathf.Deg2Rad));
            var demo = new GameObject("AOI Demo - press Play").AddComponent<AoiDemo>();
            demo.Configure(camera, Shader.Find("AOITest/CapsuleColor"));
            if (!EditorSceneManager.SaveScene(scene, Path))
            {
                throw new InvalidOperationException("Cannot save scene");
            }

            EditorBuildSettings.scenes = new[]
            {
                new EditorBuildSettingsScene(Path, true)
            };
            Debug.Log("AOITest created at " + Path);
        }

        public static void Visual()
        {
            Create();
            var oracle = AppDomain.CurrentDomain.GetAssemblies().Select(x => x.GetType("AOITest.OctreeCorrectnessProbe")).FirstOrDefault(t => t != null);
            oracle?.GetMethod("Run", System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.Public)?.Invoke(null, null);
            EditorApplication.ExecuteMenuItem("Window/General/Game");
            EditorApplication.EnterPlaymode();
        }
    }
}
