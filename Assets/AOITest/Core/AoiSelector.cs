using System;
using UnityEngine;

namespace AOITest
{
    /// <summary>
    /// 绘制并管理算法选择下拉菜单。
    /// </summary>
    internal sealed class AoiSelector
    {
        public bool Expanded { get; private set; }

        public bool Draw(Rect panel, string current, int count, Func<int, string> name, Action<int> choose)
        {
            if (GUI.Button(new Rect(panel.x + 10, panel.y + 25, panel.width - 20, 27), "Adapter: " + current + "  ▾"))
            {
                Expanded = !Expanded;
            }

            if (!Expanded)
            {
                return false;
            }

            float top = panel.y + 55;
            for (int i = 0; i < count; i++)
            {
                if (GUI.Button(new Rect(panel.x + 10, top + i * 26, panel.width - 20, 24), name(i)))
                {
                    choose(i);
                    Expanded = false;
                    break;
                }
            }

            return true;
        }
    }
}
