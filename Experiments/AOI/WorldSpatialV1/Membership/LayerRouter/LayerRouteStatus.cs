namespace WorldSpatial.V1.Membership.LayerRouter;

/// <summary>动态层覆盖应用或移除的结果类别。</summary>
public enum LayerRouteStatus
{
    /// <summary>路径或成员已实际改变，版本递增。</summary>
    Applied,
    /// <summary>目标成员集合与当前一致，无桶写入且版本不变。</summary>
    Unchanged,
    /// <summary>句柄属主、槽或世代无效，未做任何修改。</summary>
    InvalidHandle,
    /// <summary>句柄世代低于该槽已见世代，未做任何修改。</summary>
    StaleGeneration,
    /// <summary>输入覆盖格为空或重复，未做任何修改。</summary>
    InvalidInput,
    /// <summary>同槽旧世代仍有正式成员时试图启用新世代，未做任何修改。</summary>
    Conflict
}
