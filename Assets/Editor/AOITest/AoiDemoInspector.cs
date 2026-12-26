using UnityEditor;
using UnityEngine;

namespace AOITest
{
    /// <summary>
    /// 绘制演示参数并显示请求值与实际生效值差异。
    /// </summary>
    [CustomEditor(typeof(AoiDemo))]
    public sealed class AoiDemoInspector : Editor
    {
        public override void OnInspectorGUI()
        {
            DrawDefaultInspector();
            var demo = (AoiDemo)target;
            DrawSceneBoundsControls(demo);
            string adjustment = demo.ConfigurationAdjustment();
            if (!string.IsNullOrEmpty(adjustment))
            {
                EditorGUILayout.HelpBox(adjustment, MessageType.Info);
            }
        }

        private static void DrawSceneBoundsControls(AoiDemo demo)
        {
            EditorGUILayout.Space();
            EditorGUILayout.LabelField("Scene 调试：真实实体 Bounds", EditorStyles.boldLabel);
            bool enabled = AoiEntityBoundsGizmo.EnabledFor(demo);
            bool nearbyOnly = AoiEntityBoundsGizmo.NearbyOnly;
            float radius = AoiEntityBoundsGizmo.Radius;
            EditorGUI.BeginChangeCheck();
            bool show;
            bool onlyNearby = nearbyOnly;
            float requestedRadius = radius;
            using (new EditorGUI.DisabledScope(!Application.isPlaying))
            {
                show = EditorGUILayout.Toggle("显示实体包围盒", enabled);
                using (new EditorGUI.DisabledScope(!show))
                {
                    onlyNearby = EditorGUILayout.Toggle("仅主节点附近", nearbyOnly);
                    using (new EditorGUI.DisabledScope(!onlyNearby))
                    {
                        requestedRadius = EditorGUILayout.FloatField("绘制范围 半径（m）", radius);
                    }
                }
            }

            if (EditorGUI.EndChangeCheck())
            {
                AoiEntityBoundsGizmo.Configure(demo, show, onlyNearby, requestedRadius);
            }

            EditorGUILayout.HelpBox("默认关闭；运行时开启默认绘制主节点30m内与真实Bounds相交的活实体。关闭‘仅主节点附近’将绘制全部活实体（即使没有表现租约），可能明显降低Scene刷新速度。独立Scene诊断，不改变AOI状态，不保存场景。", MessageType.Info);
        }
    }
}
