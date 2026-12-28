namespace WorldSpatial.V1.Membership.LayerRouter;

/// <summary>动静联合查询的完成状态；容量不足时不得把部分结果当作完整候选。</summary>
public enum LayerQueryStatus
{
    /// <summary>动态与静态候选均已完整写入调用方缓冲。</summary>
    Complete,
    /// <summary>至少一个目标缓冲不足，两个缓冲均未写入。</summary>
    InsufficientCapacity,
    /// <summary>输入或所给静态索引不属于本路由器世界，未做查询写入。</summary>
    InvalidInput
}
