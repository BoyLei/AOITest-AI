using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;

namespace WorldSpatial.StaticV2.Independent;

/// <summary>固定门禁测试输入；只测试验证器行为，不构造 AOI 世界或模拟提供者回执。</summary>
internal static class C00Checks
{
    internal static EvidenceOutcome Run(FrozenBinding binding, string mode, Action<string, string> record)
    {
        using JsonDocument fixture = JsonDocument.Parse(File.ReadAllBytes(binding.FixturePath));
        JsonElement guards = fixture.RootElement.GetProperty("guards");
        int assertions = 0;
        void Check(bool result, string label, string detail)
        {
            Gate.Require(result, label, detail);
            assertions++;
            record(label, detail);
        }

        void ExpectReject(string test, Action action)
        {
            string expected = guards.GetProperty(test).GetString()!;
            string actual = "no rejection";
            try
            {
                action();
            }
            catch (GateRejected rejected)
            {
                actual = rejected.Label;
            }
            Check(actual == expected, "N-C00.CASE." + test, "expected=" + expected + " actual=" + actual);
        }

        if (mode == "positive")
        {
            Check(binding.Document.Product.Length > 0, "P-C00.PRODUCT", "all actual production leaves verified");
            Check(binding.Document.Suite.Length > 0, "P-C00.SUITE", "all actual independent source leaves verified");
            Check(fixture.RootElement.GetProperty("planSha256").GetString() == FrozenBinding.PlanSha,
                "P-C00.FIXTURE_PLAN", "fixture targets approved plan");
            Check(binding.Cards.Count == fixture.RootElement.GetProperty("cardCount").GetInt32(),
                "P-C00.IDS", "catalog exact, not arbitrary IDs");
            Check(fixture.RootElement.GetProperty("implemented").EnumerateArray().Single().GetString() == "ST-C00",
                "P-C00.ENTRY", "only executable gate card");
            Gate.CheckCard(binding.Cards, "ST-C00");
            Check(true, "P-C00.DISPATCH", "approved C00 real gate entry accepted");
        }
        else
        {
            ExpectReject("unknown-id", () => Gate.CheckCard(binding.Cards, "ST-UNKNOWN"));
            ExpectReject("not-implemented", () => Gate.CheckCard(binding.Cards, "ST-G02"));
            ExpectReject("wrong-binding", () => FrozenBinding.VerifyHash(Encoding.UTF8.GetBytes("wrong"),
                binding.BindingSha, "N-C00.BINDING_SHA", "deliberate wrong bytes"));
            ExpectReject("wrong-source", () => FrozenBinding.VerifyHash(Encoding.UTF8.GetBytes("wrong"),
                binding.Document.Product[0].Sha256, "N-C00.LEAF_SHA", "deliberate wrong leaf"));
            ExpectReject("wrong-plan", () => FrozenBinding.VerifyHash(Encoding.UTF8.GetBytes("wrong"),
                FrozenBinding.PlanSha, "N-C00.PLAN_SHA", "deliberate wrong plan"));
            foreach (string probe in new[] { "missing-marker", "zero-assertions", "wrong-failure", "wrong-provider" })
            {
                ExpectReject(probe, () => RejectProbe(probe));
            }
            Check(assertions == 9, "N-C00.ALL_GUARDS", "all nine explicit invalid gate inputs rejected exactly");
        }

        return new EvidenceOutcome(assertions, false, null, Array.Empty<string>());
    }

    /// <summary>调用真实收据验证器验证非法输入；没有实际 product fault，必须拒绝而非报变异命中。</summary>
    internal static void RejectProbe(string probe)
    {
        string[] noProvider = Array.Empty<string>();
        switch (probe)
        {
            case "missing-marker":
                Gate.ValidateOutcome(new EvidenceOutcome(1, false, "N-C00.TEST", noProvider), true,
                    "N-C00.TEST", noProvider);
                break;
            case "zero-assertions":
                Gate.ValidateOutcome(new EvidenceOutcome(0, false, null, noProvider), false, null, noProvider);
                break;
            case "wrong-failure":
                Gate.ValidateOutcome(new EvidenceOutcome(1, true, "different", noProvider), true,
                    "N-C00.TEST", noProvider);
                break;
            case "wrong-provider":
                Gate.ValidateOutcome(new EvidenceOutcome(1, false, null, new[] { "unverified" }), false,
                    null, noProvider);
                break;
            default:
                throw new GateRejected("N-C00.ARGUMENT", "unknown gate probe");
        }
        throw new GateRejected("N-C00.UNEXPECTED_ACCEPTANCE", "invalid outcome escaped rejection");
    }
}
