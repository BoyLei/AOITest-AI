using System;
using WorldSpatial.V1.Contracts;
using WorldSpatial.V1.Geometry;
using WorldSpatial.V1.Ports;

namespace WorldSpatial.V1.Precision;

/// <summary>单观察者局部候选精裁剪的独立可见布尔结论；不属于粗 AOI Zone，不反向回写粗区带。</summary>
public enum PrecisionVerdict
{
    Outside,
    Visible
}

/// <summary>精裁剪结论的依据类别：完整格域证明全内、完整格域证明全外或回退真实几何精判。</summary>
public enum PrecisionDecision
{
    FullInsideProof,
    FullOutsideProof,
    ExactGeometry
}

/// <summary>一次局部精裁剪的不可变结果；携带依据、是否来自同版本缓存以及本次是否新物化 B。</summary>
public readonly record struct PrecisionResult
{
    internal PrecisionResult(PrecisionVerdict verdict, PrecisionDecision decision, bool fromCache, bool bodyBuilt)
    {
        Verdict = verdict;
        Decision = decision;
        FromCache = fromCache;
        BodyBuilt = bodyBuilt;
    }

    public PrecisionVerdict Verdict { get; }
    public PrecisionDecision Decision { get; }
    /// <summary>true 表示复用同观察者同实体同版本缓存，未重新执行证明或几何精判。</summary>
    public bool FromCache { get; }
    /// <summary>本次评估是否新物化动态 BodyGeometry B；完整证明快路、静态几何与缓存命中均为 false。</summary>
    public bool BodyBuilt { get; }
    public bool IsVisible => Verdict == PrecisionVerdict.Visible;
}

/// <summary>
/// 真实精确视域/相机形状的只读边界。Version 必须在视域形状、位置或朝向任何变化时递增；
/// 粗格分类仅用于完整域证明，精确判定由 Intersects 按真实几何执行。
/// </summary>
public interface IPrecisionView
{
    /// <summary>视域修订版本；原地转镜或形状变化必须改变版本，粗 V/U 不变也不例外。</summary>
    long Version { get; }

    /// <summary>
    /// 判断一个粗格体积相对真实视域的关系：仅当整格（XZ 格 × 全部 Y）都被证明在视域内才返回 Inside；
    /// 仅当整格被证明与视域完全不相交才返回 Outside；混合、贴边、高度敏感、非矩形未知或无法证明返回 Boundary。
    /// </summary>
    RegionCellRelation ClassifyCell(CellKey cell, double cellWidth);

    /// <summary>仅在格域证明不足时按真实几何执行精确可见判定；不可修改世界、粗区带或缓存。</summary>
    bool Intersects(BodyGeometry body);

    /// <summary>静态原形在格域证明不足时的精确可见判定；不构造动态 B，不回写粗区带。</summary>
    bool Intersects(StaticGeometry geometry);
}

/// <summary>
/// 实体当前正式登记的全部有效格覆盖快照；IsComplete 为 false 表示覆盖缺失或不完整，禁止用格证明快路。
/// 构造时复制并按层/X/Z 排序去重，Cells 不含重复且不受后续输入改动影响。
/// </summary>
public sealed class PrecisionCoverage
{
    private readonly CellKey[] cells;

    public PrecisionCoverage(IndexLayer layer, long registrationVersion, bool isComplete, ReadOnlySpan<CellKey> coverageCells)
    {
        if (layer is not (IndexLayer.Static or IndexLayer.Fine or IndexLayer.Coarse or IndexLayer.Large))
        {
            throw new ArgumentOutOfRangeException(nameof(layer));
        }
        if (registrationVersion < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(registrationVersion));
        }
        Layer = layer;
        RegistrationVersion = registrationVersion;
        IsComplete = isComplete;
        cells = Canonicalize(coverageCells);
    }

    public IndexLayer Layer { get; }
    public long RegistrationVersion { get; }
    public bool IsComplete { get; }
    public int CellCount => cells.Length;
    public ReadOnlySpan<CellKey> Cells => cells;

    internal bool Matches(PrecisionCoverage other)
    {
        if (Layer != other.Layer || RegistrationVersion != other.RegistrationVersion || IsComplete != other.IsComplete)
        {
            return false;
        }
        return cells.AsSpan().SequenceEqual(other.cells);
    }

    private static CellKey[] Canonicalize(ReadOnlySpan<CellKey> source)
    {
        if (source.IsEmpty)
        {
            return Array.Empty<CellKey>();
        }
        CellKey[] copy = source.ToArray();
        Array.Sort(copy, CompareCells);
        int unique = 0;
        for (int i = 0; i < copy.Length; i++)
        {
            if (unique == 0 || copy[i] != copy[unique - 1])
            {
                copy[unique++] = copy[i];
            }
        }
        if (unique != copy.Length)
        {
            Array.Resize(ref copy, unique);
        }
        return copy;
    }

    private static int CompareCells(CellKey left, CellKey right)
    {
        int byLayer = left.Layer.CompareTo(right.Layer);
        if (byLayer != 0)
        {
            return byLayer;
        }
        int byX = left.X.CompareTo(right.X);
        return byX != 0 ? byX : left.Z.CompareTo(right.Z);
    }
}
