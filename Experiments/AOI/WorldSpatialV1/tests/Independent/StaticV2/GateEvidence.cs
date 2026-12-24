using System;
using System.Collections.Generic;
using System.Linq;

namespace WorldSpatial.StaticV2.Independent;

/// <summary>可定位拒绝；不是产品负控命中，不得把退出2计成产品正控或变异红。</summary>
internal sealed class GateRejected(string label, string detail) : Exception(label + " | " + detail)
{
    internal string Label { get; } = label;
}

/// <summary>运行器断言与请求门禁，明确区分未执行与测试失败。</summary>
internal static class Gate
{
    internal static void Require(bool condition, string label, string detail)
    {
        if (!condition)
        {
            throw new GateRejected(label, detail);
        }
    }

    internal static void CheckCard(HashSet<string> cards, string card)
    {
        Require(cards.Contains(card), "N-C00.UNKNOWN_CARD", card);
        Require(card == "ST-C00", "N-C00.UNIMPLEMENTED_CARD", card + " has no frozen real entry");
    }

    /// <summary>只判断真实测试收据的前置门槛；缺故障标记或错首失败时拒绝，不假称变异已红。</summary>
    internal static void ValidateOutcome(EvidenceOutcome outcome, bool needsInjectedFault, string? expectedFailure,
        IReadOnlyList<string> expectedProviderIds)
    {
        Require(outcome.Assertions > 0, "N-C00.ZERO_ASSERTIONS", "empty evidence cannot pass");
        Require(outcome.ActualProviderIds.SequenceEqual(expectedProviderIds, StringComparer.Ordinal),
            "N-C00.PROVIDER_ID", "actual provider IDs do not match the frozen case");
        if (needsInjectedFault)
        {
            Require(outcome.FaultReached, "N-C00.FAULT_NOT_INJECTED", "mutation did not reach intended injection point");
            Require(expectedFailure != null && outcome.FirstFailure == expectedFailure,
                "N-C00.WRONG_NEGATIVE", "first failure must be the frozen N-ID");
        }
        else
        {
            Require(!outcome.FaultReached && outcome.FirstFailure == null,
                "N-C00.WRONG_NEGATIVE", "ordinary assertions must not have an induced fault or failure");
        }
    }
}

/// <summary>由本次实际执行累计的工件；C00 门禁测试可故意提供无效输入，不能作为未来产品测试记录。</summary>
internal sealed record EvidenceOutcome
{
    public EvidenceOutcome(int assertions, bool faultReached, string? firstFailure,
        IReadOnlyList<string> actualProviderIds)
    {
        Assertions = assertions;
        FaultReached = faultReached;
        FirstFailure = firstFailure;
        ActualProviderIds = actualProviderIds;
    }

    public int Assertions { get; init; }
    public bool FaultReached { get; init; }
    public string? FirstFailure { get; init; }
    public IReadOnlyList<string> ActualProviderIds { get; init; }
}
