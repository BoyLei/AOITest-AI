namespace WorldSpatial.V1.Deadline.EntityDue;

/// <summary>一次 Arm/Cancel/Park 的结果与操作后的当前预约快照；撤销或无效时快照为默认值。</summary>
public readonly record struct DueUpdateResult
{
    /// <summary>创建单实体预约操作结果。</summary>
    public DueUpdateResult(DueUpdateStatus status, EntityAppointment appointment)
    {
        Status = status;
        Appointment = appointment;
    }

    /// <summary>本次操作结果类别。</summary>
    public DueUpdateStatus Status { get; init; }

    /// <summary>操作后仍有效时的预约快照；无有效预约时为默认值。</summary>
    public EntityAppointment Appointment { get; init; }

    /// <summary>解构操作结果。</summary>
    public void Deconstruct(out DueUpdateStatus status, out EntityAppointment appointment)
    {
        status = Status;
        appointment = Appointment;
    }
}
