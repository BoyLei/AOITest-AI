using System;
using WorldSpatial.V1.Contracts;
using WorldSpatial.V1.Geometry;
using WorldSpatial.V1.Prediction.Boundaries;

namespace WorldSpatial.V1.Tests.SingleState.Fixture
{
    /// <summary>仅适用于三条冻结轨迹的独立模型。当前真实 B 与上次实际重核时保留的 A08 紧盒分别计算。</summary>
    internal sealed class ExpectedEntity
    {
        internal ExpectedEntity(int slot, long generation, long businessId, Position position, ShapeConfig shape, long tick)
        {
            Slot = slot;
            Generation = generation;
            BusinessId = businessId;
            Position = position;
            Shape = shape;
            Maintain(tick, 1);
        }

        internal int Slot { get; }
        internal long Generation { get; }
        internal long BusinessId { get; }
        internal ShapeConfig Shape { get; }
        internal bool Alive { get; private set; } = true;
        internal Position Position { get; private set; }
        internal long PoseVersion { get; private set; } = 1;
        internal MotionPlan Plan { get; private set; }
        internal long TicketRevision { get; private set; }
        internal long Issued { get; private set; }
        internal long IssuedPose { get; private set; }
        internal long Reservation { get; private set; }
        internal long Due { get; private set; }
        internal Position Anchor { get; private set; }
        internal bool Active => TicketRevision != 0;
        internal WorldBounds Body => Bounds(Position);
        internal WorldBounds Tight => Bounds(Anchor);

        internal WorldBounds Fat
        {
            get
            {
                WorldBounds box = Tight;
                return new WorldBounds(box.MinX - .25, box.MinY - .25, box.MinZ - .25,
                    box.MaxX + .25, box.MaxY + .25, box.MaxZ + .25);
            }
        }

        internal SweepBounds Sweep
        {
            get
            {
                WorldBounds box = Tight;
                double duration = (Due - Issued) / 1000d;
                double dx = Plan.VelocityPerSecond.X * duration;
                double dz = Plan.VelocityPerSecond.Z * duration;
                return new SweepBounds(box.MinX + Math.Min(dx, 0), box.MinY, box.MinZ + Math.Min(dz, 0),
                    box.MaxX + Math.Max(dx, 0), box.MaxY, box.MaxZ + Math.Max(dz, 0));
            }
        }

        private WorldBounds Bounds(Position p)
        {
            bool sphere = Shape.Kind == ShapeKind.Sphere;
            double x = sphere ? Shape.Radius : Shape.Size.X / 2;
            double y = sphere ? Shape.Radius : Shape.Size.Y / 2;
            double z = sphere ? Shape.Radius : Shape.Size.Z / 2;
            return new WorldBounds(p.X - x, p.Y - y, p.Z - z, p.X + x, p.Y + y, p.Z + z);
        }

        private void Maintain(long due, int revisions)
        {
            Anchor = Position;
            Due = due;
            Reservation += revisions;
        }

        internal void SetPlan(long tick, MotionPlan plan, long sequence)
        {
            Plan = plan;
            Issued = tick;
            IssuedPose = PoseVersion;
            TicketRevision = sequence;
            // A08 先撤旧计划，再核实际盒，最后安装未来时限。
            Maintain(plan.ValidUntilTick, 3);
        }

        /// <summary>这些直线都在原格内。失效后的首次坐标输入撤证清计划，静默出轮则保留原计划。</summary>
        internal bool Move(long tick, Position position)
        {
            PoseVersion++;
            Position = position;
            if (Active && tick < Due)
            {
                return true;
            }
            TicketRevision = 0;
            Plan = default;
            Maintain(tick, 2);
            return false;
        }

        internal void Consume(long tick)
        {
            TicketRevision = 0;
            Maintain(tick, 1);
        }

        internal void Remove()
        {
            Alive = false;
            TicketRevision = 0;
        }
    }
}
