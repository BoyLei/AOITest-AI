using WorldSpatial.V1.Contracts;

namespace WorldSpatial.V1.MovementInput
{
    /// <summary>一个活体动态实体的权威实际值快照；不包含登记格、预测或表现资源。</summary>
    public readonly record struct EntitySnapshot(
        Position Position,
        Rotation Orientation,
        ShapeConfig Shape,
        bool HasMotionPlan,
        MotionPlan MotionPlan,
        long PoseVersion,
        long ShapeVersion);
}
