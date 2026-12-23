namespace WorldSpatial.V1.Deadline.EntityDue;

/// <summary>回退重建参考调度器的结果；失败时原调度器和有效预约保持不变。</summary>
public enum FallbackStatus
{
    /// <summary>已用全新参考后端按原到期集合重建有效票据，旧调度器已停止。</summary>
    Rebuilt,
    /// <summary>重建失败，原调度器、有效预约与待取到期项均未改变。</summary>
    Failed
}
