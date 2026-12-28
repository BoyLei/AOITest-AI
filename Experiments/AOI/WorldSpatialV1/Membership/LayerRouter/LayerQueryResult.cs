namespace WorldSpatial.V1.Membership.LayerRouter;

/// <summary>一次动静联合查询的状态、版本、所需容量与实际写入数量。</summary>
public readonly record struct LayerQueryResult
{
    /// <summary>用一次联合查询的结果字段构造结果。</summary>
    public LayerQueryResult(
        LayerQueryStatus status,
        long membershipVersion,
        long staticVersion,
        int dynamicRequired,
        int dynamicWritten,
        int staticRequired,
        int staticWritten)
    {
        Status = status;
        MembershipVersion = membershipVersion;
        StaticVersion = staticVersion;
        DynamicRequired = dynamicRequired;
        DynamicWritten = dynamicWritten;
        StaticRequired = staticRequired;
        StaticWritten = staticWritten;
    }

    /// <summary>查询完成状态。</summary>
    public LayerQueryStatus Status { get; init; }

    /// <summary>读取时的动态成员索引版本。</summary>
    public long MembershipVersion { get; init; }

    /// <summary>读取时的静态索引版本。</summary>
    public long StaticVersion { get; init; }

    /// <summary>完整动态候选结果所需容量。</summary>
    public int DynamicRequired { get; init; }

    /// <summary>实际写入动态目标缓冲的数量；容量不足时为 0。</summary>
    public int DynamicWritten { get; init; }

    /// <summary>完整静态候选结果所需容量。</summary>
    public int StaticRequired { get; init; }

    /// <summary>实际写入静态目标缓冲的数量；容量不足时为 0。</summary>
    public int StaticWritten { get; init; }

    /// <summary>按属性顺序解构联合查询结果。</summary>
    public void Deconstruct(
        out LayerQueryStatus status,
        out long membershipVersion,
        out long staticVersion,
        out int dynamicRequired,
        out int dynamicWritten,
        out int staticRequired,
        out int staticWritten)
    {
        status = Status;
        membershipVersion = MembershipVersion;
        staticVersion = StaticVersion;
        dynamicRequired = DynamicRequired;
        dynamicWritten = DynamicWritten;
        staticRequired = StaticRequired;
        staticWritten = StaticWritten;
    }
}
