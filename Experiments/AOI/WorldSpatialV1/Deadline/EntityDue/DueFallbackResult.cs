namespace WorldSpatial.V1.Deadline.EntityDue;

/// <summary>回退重建参考后端的计数与结果，用于核对未延后任何安全边界。</summary>
public readonly record struct DueFallbackResult
{
    /// <summary>创建回退重建结果。</summary>
    public DueFallbackResult(
        FallbackStatus status,
        string providerId,
        int appointmentCount,
        int ticketCount,
        int immediateCount,
        long nowTick)
    {
        Status = status;
        ProviderId = providerId;
        AppointmentCount = appointmentCount;
        TicketCount = ticketCount;
        ImmediateCount = immediateCount;
        NowTick = nowTick;
    }

    /// <summary>回退结果类别。</summary>
    public FallbackStatus Status { get; init; }

    /// <summary>回退后生效的调度后端标识。</summary>
    public string ProviderId { get; init; }

    /// <summary>重建时处理的当前有效预约总数。</summary>
    public int AppointmentCount { get; init; }

    /// <summary>已在新参考后端重新签发票据的预约数。</summary>
    public int TicketCount { get; init; }

    /// <summary>到期时刻已不晚于当前时刻、直接进入待取到期批的预约数。</summary>
    public int ImmediateCount { get; init; }

    /// <summary>重建时的当前绝对 tick。</summary>
    public long NowTick { get; init; }

    /// <summary>按结果字段顺序解构。</summary>
    public void Deconstruct(
        out FallbackStatus status,
        out string providerId,
        out int appointmentCount,
        out int ticketCount,
        out int immediateCount,
        out long nowTick)
    {
        status = Status;
        providerId = ProviderId;
        appointmentCount = AppointmentCount;
        ticketCount = TicketCount;
        immediateCount = ImmediateCount;
        nowTick = NowTick;
    }
}
