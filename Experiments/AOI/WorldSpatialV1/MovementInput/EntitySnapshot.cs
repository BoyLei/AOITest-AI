using WorldSpatial.V1.Contracts;

namespace WorldSpatial.V1.MovementInput
{
    /// <summary>一个活体动态实体的权威实际值快照；不包含登记格、预测或表现资源。</summary>
    public readonly record struct EntitySnapshot
    {
        /// <summary>保留原字段顺序。字典按值存储可写行，公开快照持有同布局的独立只读副本。</summary>
        internal record struct StateRow
        {
            internal Position Position;
            internal Rotation Orientation;
            internal ShapeConfig Shape;
            internal bool HasMotionPlan;
            internal MotionPlan MotionPlan;
            internal long PoseVersion;
            internal long ShapeVersion;

            internal readonly EntitySnapshot Snapshot()
            {
                return new EntitySnapshot(in this);
            }
        }

        internal readonly StateRow Row;

        private EntitySnapshot(in StateRow row)
        {
            Row = row;
        }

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
            Row.Position = position;
            Row.Orientation = orientation;
            Row.Shape = shape;
            Row.HasMotionPlan = hasMotionPlan;
            Row.MotionPlan = motionPlan;
            Row.PoseVersion = poseVersion;
            Row.ShapeVersion = shapeVersion;
        }

        public Position Position
        {
            get => Row.Position;
            init => Row.Position = value;
        }

        public Rotation Orientation
        {
            get => Row.Orientation;
            init => Row.Orientation = value;
        }

        public ShapeConfig Shape
        {
            get => Row.Shape;
            init => Row.Shape = value;
        }

        public bool HasMotionPlan
        {
            get => Row.HasMotionPlan;
            init => Row.HasMotionPlan = value;
        }

        public MotionPlan MotionPlan
        {
            get => Row.MotionPlan;
            init => Row.MotionPlan = value;
        }

        public long PoseVersion
        {
            get => Row.PoseVersion;
            init => Row.PoseVersion = value;
        }

        public long ShapeVersion
        {
            get => Row.ShapeVersion;
            init => Row.ShapeVersion = value;
        }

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
