using System.Collections.Generic;

namespace WorldSpatial.V1.Independent.A21Motion;

/// <summary>测试侧可撤故障注入开关：只改测试观察值或期望真值，不改产品。</summary>
internal static class Faults
{
    /// <summary>当前负控注入名；正常档为空字符串。</summary>
    public static string Active { get; set; } = "";

    /// <summary>故障注入：从观察到的登记格中移除指定跨界新格，模拟漏报。</summary>
    public static string[] FilterCells(string[] actual, string faultName)
    {
        if (Active != "fault-drop-boundary-cell" || faultName != "fault-drop-boundary-cell")
        {
            return actual;
        }

        List<string> filtered = new List<string>();
        for (int index = 0; index < actual.Length; index++)
        {
            if (actual[index] != "Coarse:1:0")
            {
                filtered.Add(actual[index]);
            }
        }

        return filtered.ToArray();
    }
}
