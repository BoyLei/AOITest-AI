namespace WorldSpatial.V1.Membership.Delta;

/// <summary>单格反向读取的状态、所需容量、实际写出和索引版本。</summary>
public readonly record struct CellReadResult
{
    /// <summary>读取结果类别。</summary>
    public CellReadStatus Status { get; }

    /// <summary>完整读出该格所需容量。</summary>
    public int Required { get; }

    /// <summary>本次实际写出数量。</summary>
    public int Written { get; }

    /// <summary>读取时的成员索引版本。</summary>
    public long Version { get; }

    /// <summary>用一次单格读取结果字段构造结果。</summary>
    public CellReadResult(CellReadStatus status, int required, int written, long version)
    {
        Status = status;
        Required = required;
        Written = written;
        Version = version;
    }
}
