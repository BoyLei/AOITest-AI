namespace WorldSpatial.V1.Deadline;

/// <summary>活动 Deadline 第三方后端标识；用于装配及诊断，旧编号0已退休且不重新映射。</summary>
public enum DeadlineProviderKind
{
    /// <summary>FishMMO TimerWheel 适配后端：保留既有编号1并通过 M1 合同提供带票到期序列。</summary>
    FishMMO = 1
}
