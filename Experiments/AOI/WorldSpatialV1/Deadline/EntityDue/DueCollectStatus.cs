namespace WorldSpatial.V1.Deadline.EntityDue;

/// <summary>取走到期批的结果；缓冲不足时保留全部到期项供下一次重取，不截断。</summary>
public enum DueCollectStatus
{
    /// <summary>当前所有已到期实体已完整写入目标缓冲。</summary>
    Complete,
    /// <summary>目标缓冲容量不足，未写入任何到期项且全部保留。</summary>
    InsufficientCapacity
}
