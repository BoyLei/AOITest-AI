namespace WorldSpatial.V1.Deadline;

/// <summary>可选 Deadline 调度后端标识；仅用于装配、诊断记录与同一合同对照，不改变票据语义。</summary>
public enum DeadlineProviderKind
{
    /// <summary>M1 独立参考后端：按到期时刻与成功受理次序交付。</summary>
    Reference,

    /// <summary>FishMMO TimerWheel 适配后端：通过同一 M1 合同提供带票到期序列。</summary>
    FishMMO
}
