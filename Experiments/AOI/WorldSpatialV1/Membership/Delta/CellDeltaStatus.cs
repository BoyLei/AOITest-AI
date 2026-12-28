namespace WorldSpatial.V1.Membership.Delta;

/// <summary>纯格集合差量计算的结果类别。</summary>
public enum CellDeltaStatus
{
    /// <summary>差量已完整写入调用方缓冲。</summary>
    Computed,
    /// <summary>任一目标缓冲容量不足；两个缓冲均未写入。</summary>
    InsufficientCapacity,
    /// <summary>输入含未定义层或重复格键；两个缓冲均未写入。</summary>
    InvalidInput
}
