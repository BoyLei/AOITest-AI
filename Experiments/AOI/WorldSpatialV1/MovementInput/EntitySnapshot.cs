using WorldSpatial.V1.Contracts;

namespace WorldSpatial.V1.MovementInput
{
    /// <summary>一个活体动态实体的权威实际值快照；不包含登记格、预测或表现资源。</summary>
    public readonly record struct EntitySnapshot
    {
        /// <summary>以显式 camelCase 参数初始化全部实际值与版本，属性保持 PascalCase 并支持 with 更新。</summary>
        public EntitySnapshot(
            Position position,
            Rotation orientation,
            ShapeConfig shape,
            bool hasMotionPlan,
            MotionPlan motionPlan,
            long poseVersion,
            long shapeVersion)
        {
            Position = position;
            Orientation = orientation;
            Shape = shape;
            HasMotionPlan = hasMotionPlan;
            MotionPlan = motionPlan;
            PoseVersion = poseVersion;
            ShapeVersion = shapeVersion;
        }

        public Position Position { get; init; }

        public Rotation Orientation { get; init; }

        public ShapeConfig Shape { get; init; }

        public bool HasMotionPlan { get; init; }

        public MotionPlan MotionPlan { get; init; }

        public long PoseVersion { get; init; }

        public long ShapeVersion { get; init; }

        /// <summary>按构造顺序解构全部实际值与版本，保持既有位置解构和值语义。</summary>
        public void Deconstruct(
            out Position position,
            out Rotation orientation,
            out ShapeConfig shape,
            out bool hasMotionPlan,
            out MotionPlan motionPlan,
            out long poseVersion,
            out long shapeVersion)
        {
            position = Position;
            orientation = Orientation;
            shape = Shape;
            hasMotionPlan = HasMotionPlan;
            motionPlan = MotionPlan;
            poseVersion = PoseVersion;
            shapeVersion = ShapeVersion;
        }
    }
}
