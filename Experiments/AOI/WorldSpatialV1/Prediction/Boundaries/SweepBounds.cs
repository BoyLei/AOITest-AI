using System;

namespace WorldSpatial.V1.Prediction.Boundaries;

/// <summary>实体完整形状沿可信直线轨迹的保守世界空间扫掠盒；只在本次计算内成立，不是正式登记格集合。</summary>
public readonly record struct SweepBounds
{
    /// <summary>创建扫掠盒的世界坐标最小/最大角点。</summary>
    public SweepBounds(double minX, double minY, double minZ, double maxX, double maxY, double maxZ)
    {
        MinX = minX;
        MinY = minY;
        MinZ = minZ;
        MaxX = maxX;
        MaxY = maxY;
        MaxZ = maxZ;
    }

    /// <summary>X 轴最小坐标。</summary>
    public double MinX { get; init; }

    /// <summary>Y 轴最小坐标。</summary>
    public double MinY { get; init; }

    /// <summary>Z 轴最小坐标。</summary>
    public double MinZ { get; init; }

    /// <summary>X 轴最大坐标。</summary>
    public double MaxX { get; init; }

    /// <summary>Y 轴最大坐标。</summary>
    public double MaxY { get; init; }

    /// <summary>Z 轴最大坐标。</summary>
    public double MaxZ { get; init; }

    /// <summary>盒内每个轴的最小值都未超过最大值，且全部坐标有限。</summary>
    public bool IsValid =>
        double.IsFinite(MinX) && double.IsFinite(MinY) && double.IsFinite(MinZ) &&
        double.IsFinite(MaxX) && double.IsFinite(MaxY) && double.IsFinite(MaxZ) &&
        MinX <= MaxX && MinY <= MaxY && MinZ <= MaxZ;
}
