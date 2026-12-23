namespace WorldSpatial.V1.Membership.Delta;

/// <summary>一次成员更新的索引版本、结果及实际新增移除数量。</summary>
public readonly record struct MembershipUpdate
{
    /// <summary>更新后的索引版本；拒绝或无变化时保持原版本。</summary>
    public long Version { get; }

    /// <summary>更新结果类别。</summary>
    public MembershipChangeStatus Status { get; }

    /// <summary>本次实际写入反向桶的新增成员数。</summary>
    public int AddedCount { get; }

    /// <summary>本次实际从反向桶移除的成员数。</summary>
    public int RemovedCount { get; }

    /// <summary>用一次成员更新结果字段构造结果。</summary>
    public MembershipUpdate(long version, MembershipChangeStatus status, int addedCount, int removedCount)
    {
        Version = version;
        Status = status;
        AddedCount = addedCount;
        RemovedCount = removedCount;
    }
}
