namespace WorldSpatial.V1.Observers.Reducer;

/// <summary>单条关系输入或批初状态装载的校验结果。</summary>
public enum ZoneHitApplyStatus : byte
{
    /// <summary>输入有效并更新了待发布状态；批初装载成功建立基线。</summary>
    Applied = 0,
    /// <summary>关系与当前状态一致，重复或缺失的幂等输入不改变计数。</summary>
    Unchanged = 1,
    /// <summary>观察者或实体句柄无效或不属于本世界/会话。</summary>
    InvalidHandle = 2,
    /// <summary>格层级或命中类别越界、批初输入自相矛盾，输入被拒绝。</summary>
    InvalidInput = 3
}
