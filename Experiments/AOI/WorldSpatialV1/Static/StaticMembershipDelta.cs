using WorldSpatial.V1.Contracts;

namespace WorldSpatial.V1.StaticIndex;

/// <summary>静态场景成员一次真实占格增删的工作差量；由 A04 事务输出供同版下游单向消费，不代表已提交状态。</summary>
public readonly record struct StaticMembershipDelta
{
    /// <summary>创建一条真实静态成员占格差量。</summary>
    /// <param name="key">完整静态身份。</param>
    /// <param name="cell">实际占格。</param>
    /// <param name="added">真实新增为 true，真实移除为 false。</param>
    public StaticMembershipDelta(StaticKey key, BakedCell cell, bool added)
    {
        Key = key;
        Cell = cell;
        Added = added;
    }

    /// <summary>完整静态身份，含世界会话、场景、局部标识和场景世代。</summary>
    public StaticKey Key { get; }

    /// <summary>冻结的真实占格。</summary>
    public BakedCell Cell { get; }

    /// <summary>本次真实写入为新增还是移除。</summary>
    public bool Added { get; }
}
