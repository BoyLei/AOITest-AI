using System.Collections.Generic;
using WorldSpatial.V1.Contracts;
using WorldSpatial.V1.Geometry;
using WorldSpatial.V1.Ports;

namespace WorldSpatial.V1.DynamicBackend.FatRegion;

/// <summary>某实体在 FatRegion 中的只读快照：A、真实紧致 B、正式 G、位置形状与当前预约；不暴露内部可变集合。</summary>
public sealed class FatRegionSnapshot
{
    internal FatRegionSnapshot(
        EntityHandle entity,
        WorldBounds fatBounds,
        WorldBounds tightBounds,
        IReadOnlyList<CellKey> registeredCells,
        RealPose pose,
        ShapeConfig shape,
        MotionPlan? plan,
        FatReservation reservation)
    {
        Entity = entity;
        FatBounds = fatBounds;
        TightBounds = tightBounds;
        RegisteredCells = registeredCells;
        Pose = pose;
        Shape = shape;
        Plan = plan;
        Reservation = reservation;
    }

    /// <summary>快照所属实体。</summary>
    public EntityHandle Entity { get; }

    /// <summary>当前正式抗抖外盒 A。</summary>
    public WorldBounds FatBounds { get; }

    /// <summary>当前真实形状的紧致外接标量 B，仅供核对覆盖与预约。</summary>
    public WorldBounds TightBounds { get; }

    /// <summary>当前正式登记的完整格集合 G，按层、X、Z 稳定排序；是快照副本。</summary>
    public IReadOnlyList<CellKey> RegisteredCells { get; }

    /// <summary>最近一次施加到本记录的真实位姿。</summary>
    public RealPose Pose { get; }

    /// <summary>最近一次施加的冷形状配置。</summary>
    public ShapeConfig Shape { get; }

    /// <summary>当前有效运动计划；无计划为 null。</summary>
    public MotionPlan? Plan { get; }

    /// <summary>当前有效预约票据。</summary>
    public FatReservation Reservation { get; }
}
