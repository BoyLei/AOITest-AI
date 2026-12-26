using System;
using System.Collections.Generic;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using WorldSpatial.V1.Contracts;
using WorldSpatial.V1.Geometry;
using WorldSpatial.V1.Ports;

namespace WorldSpatial.V1.Integration.World;

/// <summary>整帧驱动的确定性文本与哈希工具：全部数值使用不受区域设置影响的最短可回读格式。</summary>
internal static class WorldCanon
{
    public static string D(double value)
    {
        return value.ToString("R", CultureInfo.InvariantCulture);
    }

    public static string Bool(bool value)
    {
        return value ? "1" : "0";
    }

    public static string Pos(Position value)
    {
        return D(value.X) + "," + D(value.Y) + "," + D(value.Z);
    }

    public static string Rot(Rotation value)
    {
        return D(value.X) + "," + D(value.Y) + "," + D(value.Z) + "," + D(value.W);
    }

    public static string Shape(ShapeConfig shape)
    {
        return shape.Kind + "|" + Pos(shape.LocalCenter) + "|" + Pos(shape.Size) + "|" + D(shape.Radius) + "|" + D(shape.Height);
    }

    public static string Plan(MotionPlan plan)
    {
        return Pos(plan.VelocityPerSecond) + "|" + plan.ValidUntilTick.ToString(CultureInfo.InvariantCulture) + "|" +
            plan.Revision.ToString(CultureInfo.InvariantCulture) + "|" + plan.Trust;
    }

    public static string View(ViewSpec view)
    {
        return Rect(view.Visible) + "|" + Rect(view.Preload) + "|" +
            (view.VisibleFootprint != null).ToString() + "|" + (view.PreloadFootprint != null).ToString();
    }

    public static string Rect(ViewRect rect)
    {
        return D(rect.MinX) + "," + D(rect.MinZ) + "," + D(rect.MaxX) + "," + D(rect.MaxZ);
    }

    public static string Bounds(WorldBounds bounds)
    {
        return D(bounds.MinX) + "," + D(bounds.MinY) + "," + D(bounds.MinZ) + "," +
            D(bounds.MaxX) + "," + D(bounds.MaxY) + "," + D(bounds.MaxZ);
    }

    public static string Cell(BakedCell cell)
    {
        return cell.X.ToString(CultureInfo.InvariantCulture) + "," + cell.Z.ToString(CultureInfo.InvariantCulture);
    }

    public static string CellKey(CellKey cell)
    {
        return cell.Layer + ":" + cell.X.ToString(CultureInfo.InvariantCulture) + ":" + cell.Z.ToString(CultureInfo.InvariantCulture);
    }

    public static string Sha256(string text)
    {
        byte[] data = Encoding.UTF8.GetBytes(text);
        return Convert.ToHexString(SHA256.HashData(data)).ToLowerInvariant();
    }

    public static void AppendQuoted(StringBuilder builder, string value)
    {
        builder.Append('"');
        for (int i = 0; i < value.Length; i++)
        {
            char c = value[i];
            if (c == '"' || c == '\\')
            {
                builder.Append('\\').Append(c);
            }
            else if (c < 0x20)
            {
                builder.Append("\\u").Append(((int)c).ToString("x4", CultureInfo.InvariantCulture));
            }
            else
            {
                builder.Append(c);
            }
        }

        builder.Append('"');
    }

    public static string SortedJoined(IEnumerable<string> values)
    {
        List<string> list = new(values);
        list.Sort(StringComparer.Ordinal);
        return string.Join(";", list);
    }
}
