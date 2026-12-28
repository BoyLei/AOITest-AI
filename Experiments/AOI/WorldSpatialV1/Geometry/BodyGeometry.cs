using System;
using WorldSpatial.V1.Contracts;
using WorldSpatial.V1.Ports;

namespace WorldSpatial.V1.Geometry;

/// <summary>标识同一实体在一次权威姿态与形状修订下的几何版本；修订变化即产生新的几何身份。</summary>
public readonly record struct GeometryVersionKey
{
    public GeometryVersionKey(EntityHandle owner, long poseVersion, long shapeVersion)
    {
        Owner = owner;
        PoseVersion = poseVersion;
        ShapeVersion = shapeVersion;
    }

    public EntityHandle Owner { get; }
    public long PoseVersion { get; }
    public long ShapeVersion { get; }
}

/// <summary>
/// 按需物化的当前实体真实几何 B：保存同一权威发布的形状、位置、朝向轴与紧致外接边界，供确需精判的消费者共享读取。
/// 不修改任何空间登记，也不以外接盒代替真实形状；修订后的新请求不会复用旧实例。
/// </summary>
public sealed class BodyGeometry
{
    internal BodyGeometry(ShapeConfig shape, Position position, Rotation orientation, GeometryVersionKey version)
    {
        Shape = shape;
        Position = position;
        Orientation = orientation;
        Version = version;
        WorldCenter = ShapeGeometry.WorldCenter(shape, position, orientation);
        ShapeGeometry.GetAxes(orientation, out Position axisX, out Position axisY, out Position axisZ);
        AxisX = axisX;
        AxisY = axisY;
        AxisZ = axisZ;
        Bounds = ShapeGeometry.ComputeBounds(shape, position, orientation);
    }

    public GeometryVersionKey Version { get; }
    public EntityHandle Owner => Version.Owner;
    public ShapeConfig Shape { get; }
    public Position Position { get; }
    public Rotation Orientation { get; }
    /// <summary>按局部中心偏移与朝向变换后的真实世界中心。</summary>
    public Position WorldCenter { get; }
    public Position AxisX { get; }
    public Position AxisY { get; }
    public Position AxisZ { get; }
    /// <summary>真实形状的紧致轴对齐外接盒，只能作粗筛标量，不代表实际占格。</summary>
    public WorldBounds Bounds { get; }

    /// <summary>按物化的真实形状与位姿判断世界点是否在形状内（闭边界包含）。</summary>
    public bool ContainsPoint(Position point)
    {
        return ShapeGeometry.ContainsPoint(Shape, Position, Orientation, point);
    }

    /// <summary>按物化的真实形状与位姿判断与有效世界闭盒是否相交或贴边。</summary>
    public bool IntersectsBounds(WorldBounds bounds)
    {
        return ShapeGeometry.IntersectsBounds(Shape, Position, Orientation, bounds);
    }

    internal bool Matches(RealPose pose, ShapeConfig shape)
    {
        return Position == pose.Position && Orientation == pose.Orientation && Shape == shape;
    }
}
