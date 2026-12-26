using System.Collections.Generic;
using UnityEditor;
using UnityEngine;

namespace AOITest
{
    /// <summary>
    /// 按需绘制一个演示世界的真实实体包围盒；场景选择变化不影响已开启的诊断。
    /// 不生成 GameObject，不写场景资产，不参与 Game 视图与空间查询。
    /// </summary>
    internal static class AoiEntityBoundsGizmo
    {
        private static readonly List<Bounds> bounds = new List<Bounds>();
        private static AoiDemo target;
        private static bool nearbyOnly = true;
        private static float radius = 30;
        public static bool EnabledFor(AoiDemo demo) => target == demo;
        public static bool NearbyOnly => nearbyOnly;
        public static float Radius => radius;

        public static void Configure(AoiDemo demo, bool enabled, bool onlyNearby, float requestedRadius)
        {
            // 关闭时解除订阅；重复打开也只注册一次，默认不进入逐次绘制回调。
            SceneView.duringSceneGui -= Draw;
            EditorApplication.playModeStateChanged -= OnPlayModeChanged;
            target = enabled && EditorApplication.isPlaying ? demo : null;
            nearbyOnly = target == null || onlyNearby;
            radius = float.IsNaN(requestedRadius) || float.IsInfinity(requestedRadius) ? 30 : Mathf.Clamp(requestedRadius, 1, 500);
            if (target != null)
            {
                SceneView.duringSceneGui += Draw;
                EditorApplication.playModeStateChanged += OnPlayModeChanged;
            }

            if (target == null)
            {
                bounds.Clear();
            }

            SceneView.RepaintAll();
        }

        private static void OnPlayModeChanged(PlayModeStateChange state)
        {
            if (state == PlayModeStateChange.ExitingPlayMode || state == PlayModeStateChange.EnteredEditMode)
            {
                Configure(null, false, true, radius);
            }
        }

        private static void Draw(SceneView sceneView)
        {
            if (target == null)
            {
                Configure(null, false, true, radius);
                return;
            }

            // Scene GUI 自身提供明确的 Repaint 时机，不依赖 Gizmo 内部渲染阶段的 Event.current。
            if (!target.isActiveAndEnabled || sceneView == null || Event.current == null || Event.current.type != EventType.Repaint)
            {
                return;
            }

            if (!target.CopySceneBounds(bounds, nearbyOnly, radius))
            {
                return;
            }

            Color previousColor = Handles.color;
            Matrix4x4 previousMatrix = Handles.matrix;
            try
            {
                Handles.matrix = Matrix4x4.identity;
                Handles.color = new Color(0.15f, 0.9f, 1f, 0.9f);
                foreach (Bounds body in bounds)
                {
                    Handles.DrawWireCube(body.center, body.size);
                }
            }
            finally
            {
                Handles.color = previousColor;
                Handles.matrix = previousMatrix;
            }
        }
    }
}
