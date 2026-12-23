namespace WorldSpatial.V1.Membership.Delta;

/// <summary>一次正式格键集合差量计算的状态、实际写入与所需数量。</summary>
public readonly record struct CellDeltaResult
{
    /// <summary>计算状态。</summary>
    public CellDeltaStatus Status { get; }

    /// <summary>实际写入新增缓冲的数量。</summary>
    public int AddedWritten { get; }

    /// <summary>实际写入移除缓冲的数量。</summary>
    public int RemovedWritten { get; }

    /// <summary>完成计算所需的新增容量。</summary>
    public int AddedRequired { get; }

    /// <summary>完成计算所需的移除容量。</summary>
    public int RemovedRequired { get; }

    /// <summary>旧新集合交集大小，交集不写入任一输出缓冲。</summary>
    public int SharedCount { get; }

    /// <summary>用一次计算结果字段构造差量结果。</summary>
    public CellDeltaResult(
        CellDeltaStatus status,
        int addedWritten,
        int removedWritten,
        int addedRequired,
        int removedRequired,
        int sharedCount)
    {
        Status = status;
        AddedWritten = addedWritten;
        RemovedWritten = removedWritten;
        AddedRequired = addedRequired;
        RemovedRequired = removedRequired;
        SharedCount = sharedCount;
    }
}
