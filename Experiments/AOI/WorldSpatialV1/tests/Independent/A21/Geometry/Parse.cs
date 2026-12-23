using System;
using System.Collections.Generic;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using WorldSpatial.V1.Integration.World;

namespace A21GeometryIndependent;

/// <summary>黑盒读出解析与独立 FramesHash 复算；不调用产品格式化或真值函数。</summary>
internal static class ReadoutParser
{
    public static GridCell[] Cells(string[] cells)
    {
        List<GridCell> list = new List<GridCell>();
        for (int i = 0; i < cells.Length; i++)
        {
            list.Add(FigureRules.ParseCellKeyText(cells[i]));
        }
        list.Sort();
        return list.ToArray();
    }

    public static string CellsKey(IEnumerable<GridCell> cells)
    {
        List<string> text = new List<string>();
        foreach (GridCell cell in cells)
        {
            text.Add(cell.X + "," + cell.Z);
        }
        text.Sort(StringComparer.Ordinal);
        return string.Join(";", text);
    }

    public static Dictionary<string, string> Zones(string[] zones)
    {
        Dictionary<string, string> result = new Dictionary<string, string>(StringComparer.Ordinal);
        for (int i = 0; i < zones.Length; i++)
        {
            string[] parts = zones[i].Split('=');
            if (parts.Length != 2)
            {
                throw new InvalidOperationException("bad zone text " + zones[i]);
            }
            result.Add(parts[0], parts[1]);
        }
        return result;
    }

    public static List<string> Sorted(IEnumerable<string> values)
    {
        List<string> list = new List<string>(values);
        list.Sort(StringComparer.Ordinal);
        return list;
    }

    public static string RecomputeFramesHash(IReadOnlyList<WorldFrameReadout> frames)
    {
        StringBuilder builder = new StringBuilder();
        for (int i = 0; i < frames.Count; i++)
        {
            builder.Append(i.ToString(CultureInfo.InvariantCulture)).Append(':')
                .Append(frames[i].Tick.ToString(CultureInfo.InvariantCulture)).Append(':')
                .Append(frames[i].Digest).Append('\n');
        }
        byte[] hash = SHA256.HashData(Encoding.UTF8.GetBytes(builder.ToString()));
        return Convert.ToHexString(hash).ToLowerInvariant();
    }

    public static string FramesHash(IReadOnlyList<ExpectedFrame> frames, IReadOnlyList<string> actualDigests)
    {
        StringBuilder builder = new StringBuilder();
        for (int i = 0; i < frames.Count; i++)
        {
            builder.Append(i.ToString(CultureInfo.InvariantCulture)).Append(':')
                .Append(frames[i].Tick.ToString(CultureInfo.InvariantCulture)).Append(':')
                .Append(actualDigests[i]).Append('\n');
        }
        byte[] hash = SHA256.HashData(Encoding.UTF8.GetBytes(builder.ToString()));
        return Convert.ToHexString(hash).ToLowerInvariant();
    }
}
