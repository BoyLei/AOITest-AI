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
            string adjustment = ((AoiDemo)target).ConfigurationAdjustment();
            if (!string.IsNullOrEmpty(adjustment))
            {
                EditorGUILayout.HelpBox(adjustment, MessageType.Info);
            }
        }
    }
}
