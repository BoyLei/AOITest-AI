using System;
using WorldSpatial.V1.Contracts;

namespace WorldSpatial.V1.Geometry;

/// <summary>
/// 以双精度世界米表示的三维轴对齐闭区间盒；用于几何标量范围与保守外接边界，不代表真实占格集合。
/// 显式构造参数为 camelCase，读取属性保持 PascalCase，保留解构、值语义与 with 修订。
/// </summary>
public readonly record struct WorldBounds
{
    /// <summary>以最小/最大世界坐标构造闭区间盒；有效性由 <see cref="IsValid"/> 单独判定。</summary>
    public WorldBounds(
        double minX,
        double minY,
        double minZ,
        double maxX,
        double maxY,
        double maxZ)
    {
        MinX = minX;
        MinY = minY;
        MinZ = minZ;
        MaxX = maxX;
        MaxY = maxY;
        MaxZ = maxZ;
    }

    public double MinX { get; init; }
    public double MinY { get; init; }
    public double MinZ { get; init; }
    public double MaxX { get; init; }
    public double MaxY { get; init; }
    public double MaxZ { get; init; }

    /// <summary>按 MinX、MinY、MinZ、MaxX、MaxY、MaxZ 顺序解构六个分量。</summary>
    public void Deconstruct(
        out double minX,
        out double minY,
        out double minZ,
        out double maxX,
        out double maxY,
        out double maxZ)
    {
        minX = MinX;
        minY = MinY;
        minZ = MinZ;
        maxX = MaxX;
        maxY = MaxY;
        maxZ = MaxZ;
    }

    /// <summary>六个分量均有限且每个最小值不大于最大值。</summary>
    public bool IsValid
    {
        get
        {
            return double.IsFinite(MinX) && double.IsFinite(MinY) && double.IsFinite(MinZ)
                && double.IsFinite(MaxX) && double.IsFinite(MaxY) && double.IsFinite(MaxZ)
                && MinX <= MaxX && MinY <= MaxY && MinZ <= MaxZ;
        }
    }

    public double SizeX => MaxX - MinX;
    public double SizeY => MaxY - MinY;
    public double SizeZ => MaxZ - MinZ;

    /// <summary>判断有限世界坐标点是否位于闭盒内（含边界）。</summary>
    public bool Contains(Position point)
    {
        EnsureValid();
        if (!GeometryMath.IsFinite(point))
        {
            throw new ArgumentOutOfRangeException(nameof(point));
        }
        return point.X >= MinX && point.X <= MaxX
            && point.Y >= MinY && point.Y <= MaxY
            && point.Z >= MinZ && point.Z <= MaxZ;
    }

    /// <summary>判断另一个有效闭盒是否完整包含在本盒内（含边界）。</summary>
    public bool Contains(WorldBounds other)
    {
        EnsureValid();
        other.EnsureValid();
        return other.MinX >= MinX && other.MaxX <= MaxX
            && other.MinY >= MinY && other.MaxY <= MaxY
            && other.MinZ >= MinZ && other.MaxZ <= MaxZ;
    }

    /// <summary>判断两个有效闭盒是否相交或贴边。</summary>
    public bool Intersects(WorldBounds other)
    {
        EnsureValid();
        other.EnsureValid();
        return MinX <= other.MaxX && MaxX >= other.MinX
            && MinY <= other.MaxY && MaxY >= other.MinY
            && MinZ <= other.MaxZ && MaxZ >= other.MinZ;
    }

    /// <summary>按给定非负有限余量向六面外扩。</summary>
    public WorldBounds Expand(double margin)
    {
        EnsureValid();
        if (!double.IsFinite(margin) || margin < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(margin));
        }
        return ExpandValidated(margin);
    }

    /// <summary>调用方已校验原盒及非负有限余量。按原运算顺序扩边，仍验证结果是否溢出。</summary>
    internal WorldBounds ExpandValidated(double margin)
    {
        WorldBounds result = new WorldBounds(
            MinX - margin,
            MinY - margin,
            MinZ - margin,
            MaxX + margin,
            MaxY + margin,
            MaxZ + margin);
        result.EnsureValid();
        return result;
    }

    internal void EnsureValid()
    {
        if (!IsValid)
        {
            throw new ArgumentOutOfRangeException(nameof(MinX), "WorldBounds must be finite and ordered.");
        }
    }
}
