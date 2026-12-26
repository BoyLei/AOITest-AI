namespace WorldSpatial.V1.Membership.Delta;

/// <summary>更新单个实体正式格成员的结果类别。</summary>
public enum MembershipChangeStatus
{
    /// <summary>成员已实际改变，版本与桶增删计数已更新。</summary>
    Applied,
    /// <summary>目标与当前成员集合一致，无桶写入且版本不变。</summary>
    Unchanged,
    /// <summary>句柄属主、槽或世代无效，未做任何修改。</summary>
    InvalidHandle,
    /// <summary>句柄世代低于该槽已见世代，未做任何修改。</summary>
    StaleGeneration,
    /// <summary>目标格键含未定义层或重复项，未做任何修改。</summary>
    InvalidInput,
    /// <summary>同槽旧世代仍有正式成员时试图启用新世代，未做任何修改。</summary>
    Conflict
}
