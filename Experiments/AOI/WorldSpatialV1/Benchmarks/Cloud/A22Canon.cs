using System;
using System.Globalization;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using WorldSpatial.V1.Contracts;

namespace WorldSpatial.V1.Benchmarks.Cloud;

/// <summary>
/// A22 基准工具链的确定性规范文本、JSON 转义、SHA-256 与 FNV 累加工具；
/// 不参与世界算法计时，不读写外部网络或绝对路径。
/// </summary>
internal static class A22Canon
{
    private const ulong FnvOffset = 14695981039346656037UL;
    private const ulong FnvPrime = 1099511628211UL;

    public static string D(double value)
    {
        return value.ToString("R", CultureInfo.InvariantCulture);
    }

    public static string I(long value)
    {
        return value.ToString(CultureInfo.InvariantCulture);
    }

    public static string B(bool value)
    {
        return value ? "1" : "0";
    }

    public static string Pos(Position value)
    {
        return D(value.X) + "," + D(value.Y) + "," + D(value.Z);
    }

    public static string Shape(ShapeConfig shape)
    {
        return shape.Kind + "|" + Pos(shape.LocalCenter) + "|" + Pos(shape.Size) + "|" +
            D(shape.Radius) + "|" + D(shape.Height);
    }

    public static string Plan(MotionPlan plan)
    {
        return Pos(plan.VelocityPerSecond) + "|" + I(plan.ValidUntilTick) + "|" +
            I(plan.Revision) + "|" + plan.Trust;
    }

    public static string Rect(ViewRect rect)
    {
        return D(rect.MinX) + "," + D(rect.MinZ) + "," + D(rect.MaxX) + "," + D(rect.MaxZ);
    }

    public static string View(ViewSpec view)
    {
        return Rect(view.Visible) + "|" + Rect(view.Preload) + "|" +
            (view.VisibleFootprint != null) + "|" + (view.PreloadFootprint != null);
    }

    public static ulong FnvStart()
    {
        return FnvOffset;
    }

    public static ulong FnvAdd(ulong hash, long value)
    {
        return FnvAdd(hash, (ulong)value);
    }

    public static ulong FnvAdd(ulong hash, ulong value)
    {
        for (int i = 0; i < 8; i++)
        {
            hash ^= (byte)(value >> (i * 8));
            hash *= FnvPrime;
        }

        return hash;
    }

    public static ulong FnvAdd(ulong hash, int value)
    {
        return FnvAdd(hash, (long)value);
    }

    public static ulong FnvAdd(ulong hash, bool value)
    {
        return FnvAdd(hash, value ? 1L : 0L);
    }

    public static ulong FnvAdd(ulong hash, double value)
    {
        return FnvAdd(hash, (ulong)BitConverter.DoubleToInt64Bits(value));
    }

    public static string Hex(ulong value)
    {
        return value.ToString("x16", CultureInfo.InvariantCulture);
    }

    public static string Sha256(string text)
    {
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text))).ToLowerInvariant();
    }

    public static string Sha256File(string path)
    {
        using FileStream stream = System.IO.File.OpenRead(path);
        return Convert.ToHexString(SHA256.HashData(stream)).ToLowerInvariant();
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

    public static string Quote(string value)
    {
        StringBuilder builder = new();
        AppendQuoted(builder, value);
        return builder.ToString();
    }
}
