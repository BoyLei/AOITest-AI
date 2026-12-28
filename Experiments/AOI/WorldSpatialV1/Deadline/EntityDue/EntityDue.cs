using WorldSpatial.V1.Contracts;

namespace WorldSpatial.V1.Deadline.EntityDue;

/// <summary>到当前时刻应执行空间检查的单个实体，携带稳定句柄与对应运动/预约版本供到期批核对。</summary>
public readonly record struct EntityDue
{
    /// <summary>创建单条到期实体项。</summary>
    public EntityDue(
        EntityHandle entity,
        long motionRevision,
        long appointmentRevision,
        long dueTick)
    {
        Entity = entity;
        MotionRevision = motionRevision;
        AppointmentRevision = appointmentRevision;
        DueTick = dueTick;
    }

    /// <summary>所属世界会话的稳定实体句柄。</summary>
    public EntityHandle Entity { get; init; }

    /// <summary>本预约依据的运动版本。</summary>
    public long MotionRevision { get; init; }

    /// <summary>本预约逻辑版本，用于拒绝同槽旧代或旧票。</summary>
    public long AppointmentRevision { get; init; }

    /// <summary>原定绝对到期时刻；积压跨 tick 时保留原值不改写。</summary>
    public long DueTick { get; init; }

    /// <summary>按到期项字段顺序解构。</summary>
    public void Deconstruct(
        out EntityHandle entity,
        out long motionRevision,
        out long appointmentRevision,
        out long dueTick)
    {
        entity = Entity;
        motionRevision = MotionRevision;
        appointmentRevision = AppointmentRevision;
        dueTick = DueTick;
    }
}
