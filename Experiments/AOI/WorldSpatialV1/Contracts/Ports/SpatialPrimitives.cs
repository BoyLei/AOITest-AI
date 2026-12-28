using System;
using WorldSpatial.V1.Contracts;

namespace WorldSpatial.V1.Ports;

// Module-facing keys, never arguments of IAoiWorld's dynamic/observer operations.
/// <summary>内部空间路径标识，不作为外部接口。</summary>
public enum IndexLayer
{
    Static,
    Fine,
    Coarse,
    Large
}
/// <summary>内部层级和 XZ 格子的组合键。</summary>
public readonly record struct CellKey(IndexLayer Layer, int X, int Z);
/// <summary>一次读取的真实位姿与其版本。</summary>
public readonly record struct RealPose(EntityHandle Owner, Position Position, Rotation Orientation, long PoseVersion, long ShapeVersion);
/// <summary>单个格的成员增删，不表示对外可见事件。</summary>
public readonly record struct CellDelta(EntityHandle Entity, CellKey Cell, bool Added);
/// <summary>实体到期交付的身份和预约修订。</summary>
public readonly record struct DeliveryStamp(EntityHandle Owner, long Revision, long DueTick);
/// <summary>只读权威位姿入口。</summary>
public interface ICommittedPoseReader
{
    bool TryRead(EntityHandle entity, out RealPose pose);
}
/// <summary>接收同批实际成员差量。</summary>
public interface ICellDeltaSink
{
    void Apply(ReadOnlySpan<CellDelta> changes);
}

/// <summary>已冻结的坐标离散与安全时间量化约定。</summary>
public static class WorldConventions
{
    // Point cells tile XZ half-open [i*w,(i+1)*w). For a closed body, use both extrema inclusively.
    public static int PointCell(double value, double width)
    {
        if (!double.IsFinite(value) || !double.IsFinite(width) || width <= 0)
        {
            throw new ArgumentOutOfRangeException();
        }
        double quotient = value / width;
        // A strictly negative subnormal coordinate can divide to -0.0; its mathematical floor is -1.
        double cell = quotient == 0 && value < 0 ? -1 : Math.Floor(quotient);
        if (cell < int.MinValue || cell > int.MaxValue)
        {
            throw new ArgumentOutOfRangeException();
        }
        return (int)cell;
    }
    public static (int Start, int EndInclusive) ClosedAxisCells(double min, double max, double width)
    {
        if (min > max)
        {
            throw new ArgumentOutOfRangeException();
        }
        return (PointCell(min, width), PointCell(max, width));
    }
    // Inputs are nonnegative absolute subticks of the same clock. Round toward earlier service, never after failure.
    public static long LastSafeTick(long deadlineSubticks, int subticksPerTick)
    {
        if (deadlineSubticks < 0 || subticksPerTick <= 0)
        {
            throw new ArgumentOutOfRangeException();
        }
        return deadlineSubticks / subticksPerTick;
    }
}
