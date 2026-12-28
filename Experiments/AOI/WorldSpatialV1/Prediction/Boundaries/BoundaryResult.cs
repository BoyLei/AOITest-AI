namespace WorldSpatial.V1.Prediction.Boundaries;

/// <summary>临时扫掠 P 与最早复查时刻结果；Unprovable 时 Sweep 为默认值且下次检查立即为 NowTick。</summary>
public readonly record struct BoundaryResult
{
    /// <summary>创建本次临时扫掠与复查时刻结果。</summary>
    public BoundaryResult(
        BoundaryOutcome outcome,
        BoundaryFailure failure,
        SweepBounds sweep,
        long nowTick,
        long nextCheckTick,
        long effectiveHorizonTicks)
    {
        Outcome = outcome;
        Failure = failure;
        Sweep = sweep;
        NowTick = nowTick;
        NextCheckTick = nextCheckTick;
        EffectiveHorizonTicks = effectiveHorizonTicks;
    }

    /// <summary>本次是否得到可证明的结论。</summary>
    public BoundaryOutcome Outcome { get; init; }

    /// <summary>不可证明时的保守原因；可证明时固定为 None。</summary>
    public BoundaryFailure Failure { get; init; }

    /// <summary>本次临时扫掠盒 P，只在当前决策内成立。</summary>
    public SweepBounds Sweep { get; init; }

    /// <summary>计算时使用的主机绝对 tick。</summary>
    public long NowTick { get; init; }

    /// <summary>不晚于最早触边与全部适用期限的复查时刻。</summary>
    public long NextCheckTick { get; init; }

    /// <summary>本次实际可用的向前整 tick 时长。</summary>
    public long EffectiveHorizonTicks { get; init; }

    /// <summary>本次是否得到可信临时 P 与不晚于最早触边的复查时刻。</summary>
    public bool IsProven => Outcome == BoundaryOutcome.Proven;

    /// <summary>是否存在严格晚于 NowTick 的可跳过空间检查时段；为零时须立即保守复查。</summary>
    public bool HasForwardSafety => IsProven && NextCheckTick > NowTick;
}
