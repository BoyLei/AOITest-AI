using AOITest.Research.Deadlines;
using WorldSpatial.V1.Contracts;

namespace WorldSpatial.V1.Deadline.EntityDue;

/// <summary>单实体当前有效预约的快照：稳定句柄、运动版本、逻辑预约版本、到期时刻与供核对的后端票据。</summary>
public readonly record struct EntityAppointment
{
    /// <summary>创建单实体预约快照。</summary>
    public EntityAppointment(
        EntityHandle entity,
        long motionRevision,
        long appointmentRevision,
        long dueTick,
        DeadlineTicket ticket)
    {
        Entity = entity;
        MotionRevision = motionRevision;
        AppointmentRevision = appointmentRevision;
        DueTick = dueTick;
        Ticket = ticket;
    }

    /// <summary>所属世界会话的稳定实体句柄。</summary>
    public EntityHandle Entity { get; init; }

    /// <summary>产生此预约的运动/安全依据版本。</summary>
    public long MotionRevision { get; init; }

    /// <summary>本实体预约逻辑版本，每次签发或重签递增。</summary>
    public long AppointmentRevision { get; init; }

    /// <summary>绝对到期时刻，不晚于安全边界。</summary>
    public long DueTick { get; init; }

    /// <summary>后端签发的票据；立即到期或未入调度器时为默认未签发值。</summary>
    public DeadlineTicket Ticket { get; init; }

    /// <summary>该预约当前是否由调度器持有可取消票据。</summary>
    public bool HasProviderTicket => Ticket.IsIssued;

    /// <summary>按快照字段顺序解构。</summary>
    public void Deconstruct(
        out EntityHandle entity,
        out long motionRevision,
        out long appointmentRevision,
        out long dueTick,
        out DeadlineTicket ticket)
    {
        entity = Entity;
        motionRevision = MotionRevision;
        appointmentRevision = AppointmentRevision;
        dueTick = DueTick;
        ticket = Ticket;
    }
}
