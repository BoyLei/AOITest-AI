using UnityEditor;
using UnityEngine;
using UnityEngine.Rendering;

namespace AOITest
{
    /// <summary>
    /// 在 Scene 视图中持续绘制 AOI 游戏相机的真实近远裁剪面和视锥边线。
    /// 不修改相机、场景或运行时渲染。
    /// </summary>
    internal static class AoiCameraFrustum
    {
        private static readonly Vector3[] nearCorners = new Vector3[4];
        private static readonly Vector3[] farCorners = new Vector3[4];
        private static readonly Vector3[] segment = new Vector3[2];
        [DrawGizmo(GizmoType.Selected | GizmoType.NonSelected)]
        private static void Draw(AoiDemo demo, GizmoType gizmoType)
        {
            Camera camera = demo.Observer;
            if (camera == null)
            {
                return;
            }

            var viewport = new Rect(0f, 0f, 1f, 1f);
            camera.CalculateFrustumCorners(viewport, camera.nearClipPlane, Camera.MonoOrStereoscopicEye.Mono, nearCorners);
            camera.CalculateFrustumCorners(viewport, camera.farClipPlane, Camera.MonoOrStereoscopicEye.Mono, farCorners);
            Color originalColor = Handles.color;
            CompareFunction originalDepth = Handles.zTest;
            Matrix4x4 originalMatrix = Handles.matrix;
            try
            {
                Handles.matrix = Matrix4x4.identity;
                Handles.zTest = CompareFunction.Always;
                Handles.color = new Color(0.1f, 0.95f, 1f, 0.95f);
                for (int index = 0; index < 4; index++)
                {
                    int next = (index + 1) % 4;
                    DrawEdge(camera, nearCorners[index], nearCorners[next]);
                    DrawEdge(camera, farCorners[index], farCorners[next]);
                    DrawEdge(camera, nearCorners[index], farCorners[index]);
                }
            }
            finally
            {
                Handles.color = originalColor;
                Handles.zTest = originalDepth;
                Handles.matrix = originalMatrix;
            }
        }

        private static void DrawEdge(Camera camera, Vector3 start, Vector3 end)
        {
            segment[0] = camera.transform.position + camera.transform.rotation * start;
            segment[1] = camera.transform.position + camera.transform.rotation * end;
            Handles.DrawAAPolyLine(3f, segment);
        }
    }
}
