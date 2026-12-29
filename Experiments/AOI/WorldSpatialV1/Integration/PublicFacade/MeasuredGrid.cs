#if AOI_INTEREST_R2
using System;
using System.Runtime.CompilerServices;
using WorldSpatial.V1.Contracts;
using WorldSpatial.V1.Ports;

namespace WorldSpatial.V1.Integration.Deadline;

/// <summary>单位实测盒的一个整型格码。两轴各 12 位中心格，另各两位记录可能滞留的一个邻格。</summary>
internal static class MeasuredGrid
{
    private const int Origin = 2048;
    private const int Mask = 4095;

    // 仅检查有限实点范围。点流在 EnableInterest 已单独证明此范围可登记，不使用下方的八米格码。
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static bool Supports(in Position p)
    {
        return Math.Abs(p.X) < 16384 && Math.Abs(p.Y) < 16384 && Math.Abs(p.Z) < 16384;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static int Cell(double v)
    {
        double q = v * .125;
        return q == 0 && v < 0 ? -1 : (int)Math.Floor(q);
    }

    internal static int X(int code) => (code & Mask) - Origin;
    internal static int Z(int code) => ((code >> 12) & Mask) - Origin;
    internal static int Left(int code) => X(code) - ((code >> 24) & 1);
    internal static int Right(int code) => X(code) + ((code >> 25) & 1);
    internal static int Bottom(int code) => Z(code) - ((code >> 26) & 1);
    internal static int Top(int code) => Z(code) + ((code >> 27) & 1);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static int Side(double p, double low)
    {
        if (p >= low + 1 && p <= low + 7)
        {
            return 0;
        }
        return (p - .5) - .25 < low ? 1 : (p + .5) + .25 >= low + 8 ? 2 : 0;
    }

    /// <summary>在旧登记仍完整包含新实测盒时保留两个轴，任一轴出界则两轴一起换码。</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static int Next(int previous, in Position p)
    {
        int x = Cell(p.X);
        int z = Cell(p.Z);
        int center = (x + Origin) | ((z + Origin) << 12);
        if (previous >= 0)
        {
            // 旧码只有中心格时，新点远离两轴边界，留格或跨格的正确结果都是新的单格。
            if ((previous >> 24) == 0 && p.X >= x * 8 + 1 && p.X <= x * 8 + 7
                && p.Z >= z * 8 + 1 && p.Z <= z * 8 + 7)
            {
                return center;
            }
            int left = Left(previous);
            int right = Right(previous);
            int bottom = Bottom(previous);
            int top = Top(previous);
            if (p.X - .5 >= left * 8 && p.X + .5 < (right + 1) * 8
                && p.Z - .5 >= bottom * 8 && p.Z + .5 < (top + 1) * 8)
            {
                return center | ((x - left) << 24) | ((right - x) << 25)
                    | ((z - bottom) << 26) | ((top - z) << 27);
            }
        }
        return center | (Side(p.X, x * 8) << 24) | (Side(p.Z, z * 8) << 26);
    }

    /// <summary>仅进入热区时展开原本的有序登记，允许邻格在中心域外。</summary>
    internal static CellKey[] Expand(int code, IndexLayer layer)
    {
        int right = Right(code);
        int top = Top(code);
        var result = new CellKey[(right - Left(code) + 1) * (top - Bottom(code) + 1)];
        int j = 0;
        for (int x = Left(code); x <= right; x++)
        {
            for (int z = Bottom(code); z <= top; z++)
            {
                result[j++] = new CellKey(layer, x, z);
            }
        }
        return result;
    }
}
#endif
