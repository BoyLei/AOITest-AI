namespace WorldSpatial.V1.Deadline.EntityDue;

/// <summary>一次取走到期批的结果、所需容量、实际写入、剩余与当前时刻。</summary>
public readonly record struct DueCollectResult
{
    /// <summary>创建到期批收集结果。</summary>
    public DueCollectResult(
        DueCollectStatus status,
        int required,
        int written,
        int remaining,
        long nowTick,
        long rejectedDue)
    {
        Status = status;
        Required = required;
        Written = written;
        Remaining = remaining;
        NowTick = nowTick;
        RejectedDue = rejectedDue;
    }

    /// <summary>本次收集状态。</summary>
    public DueCollectStatus Status { get; init; }

    /// <summary>当前已到期且尚未取走的实体总数。</summary>
    public int Required { get; init; }

    /// <summary>实际写入目标缓冲的数量；容量不足时为 0。</summary>
    public int Written { get; init; }

    /// <summary>仍保留待取的到期项数量。</summary>
    public int Remaining { get; init; }

    /// <summary>收集时的调度器当前绝对 tick。</summary>
    public long NowTick { get; init; }

    /// <summary>累计被拒绝的无效/旧票到期投递数量。</summary>
    public long RejectedDue { get; init; }

    /// <summary>按结果字段顺序解构。</summary>
    public void Deconstruct(
        out DueCollectStatus status,
        out int required,
        out int written,
        out int remaining,
        out long nowTick,
        out long rejectedDue)
    {
        status = Status;
        required = Required;
        written = Written;
        remaining = Remaining;
        nowTick = NowTick;
        rejectedDue = RejectedDue;
    }
}
