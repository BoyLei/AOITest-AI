using System;
using WorldSpatial.V1.Contracts;
using WorldSpatial.V1.DynamicBackend.FatRegion;
using WorldSpatial.V1.Geometry;
using WorldSpatial.V1.Membership.Delta;
using WorldSpatial.V1.MovementInput;
using WorldSpatial.V1.Ports;
using WorldSpatial.V1.Prediction.Boundaries;

namespace Independent.A10;

/// <summary>独立测试夹具：真实组合 A03/A05/A06/A08 与 A10 的公开构造依赖，不替换任何产品实现。</summary>
internal sealed class Context
{
    public Context(
        WorldSession owner,
        double cellWidth,
        double margin,
        long ticksPerSecond,
        long predictionLimit,
        IndexLayer layer,
        RegionLimits? regions = null)
    {
        Owner = owner;
        Regions = regions ?? RegionLimits.None;
        Membership = new CellMembershipIndex(owner);
        Geometry = new OnDemandGeometry();
        Settings = new FatRegionSettings(layer, cellWidth, margin, ticksPerSecond, predictionLimit);
        Backend = new FatRegionBackend(owner, Membership, Geometry, Settings);
        Movement = new MovementInputStore(owner, 32);
    }

    public WorldSession Owner { get; }

    public RegionLimits Regions { get; }

    public CellMembershipIndex Membership { get; }

    public OnDemandGeometry Geometry { get; }

    public FatRegionSettings Settings { get; }

    public FatRegionBackend Backend { get; }

    public MovementInputStore Movement { get; }

    public EntityHandle CreateRegistered(
        long entityId,
        Position position,
        ShapeConfig shape,
        MotionPlan? plan,
        Rotation? orientation = null)
    {
        EntityHandle handle = Movement.Create(entityId, position, shape);
        if (plan.HasValue)
        {
            Movement.SetMotion(handle, plan.Value);
        }
        Movement.Commit();
        RealPose pose = new RealPose(handle, position, orientation ?? Rotation.Identity, 1, 1);
        FatRegionResult registered = Backend.Register(handle, pose, shape, plan, 0);
        if (registered.Outcome != FatRegionOutcome.Registered)
        {
            throw new InvalidOperationException("register failed: " + registered.Outcome);
        }
        return handle;
    }
}
