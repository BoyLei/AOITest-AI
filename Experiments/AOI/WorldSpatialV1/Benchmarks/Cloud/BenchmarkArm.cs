using System;
using System.Collections.Generic;
using WorldSpatial.V1.Deadline;

namespace WorldSpatial.V1.Benchmarks.Cloud;

/// <summary>P01 三个必测臂的稳定编号：R0 关预测+Reference、R1 开预测+Reference、F1 开预测+FishMMO。</summary>
public enum BenchmarkArmId
{
    R0,
    R1,
    F1
}

/// <summary>臂在已发布公共接口上的可执行状态；Blocked 表示缺少真实开关，禁止用替代运行冒充。</summary>
public enum ArmAvailability
{
    Available,
    Blocked
}

/// <summary>单个基准臂的固定配置、实际 provider 期望与不可执行原因；供运行器、复算与报告绑定。</summary>
public sealed class BenchmarkArmSpec
{
    public BenchmarkArmSpec(
        BenchmarkArmId id,
        string label,
        bool predictionEnabled,
        DeadlineProviderKind requestedProvider,
        string expectedProviderId,
        ArmAvailability availability,
        string blockedCode,
        string blockedReason)
    {
        Id = id;
        Label = label;
        PredictionEnabled = predictionEnabled;
        RequestedProvider = requestedProvider;
        ExpectedProviderId = expectedProviderId;
        Availability = availability;
        BlockedCode = blockedCode;
        BlockedReason = blockedReason;
    }

    public BenchmarkArmId Id { get; }

    public string Label { get; }

    public bool PredictionEnabled { get; }

    public DeadlineProviderKind RequestedProvider { get; }

    public string ExpectedProviderId { get; }

    public ArmAvailability Availability { get; }

    public string BlockedCode { get; }

    public string BlockedReason { get; }

    public bool IsBlocked => Availability == ArmAvailability.Blocked;
}

/// <summary>A22 基准三臂目录：固定 R0/R1/F1 语义并显式记录已发布宿主缺少关预测开关的缺口。</summary>
public static class BenchmarkArmCatalog
{
    public const string R0GapCode = "P01-GAP-R0-PREDICTION-SWITCH";

    private static readonly BenchmarkArmSpec[] arms =
    {
        new BenchmarkArmSpec(
            BenchmarkArmId.R0,
            "R0",
            false,
            DeadlineProviderKind.Reference,
            DeadlineProviders.ReferenceProviderId,
            ArmAvailability.Blocked,
            R0GapCode,
            "Published DeadlineHostOptions/PublicAoiWorld always constructs A10 SafetyWindowBook and has no prediction-off switch; running with prediction on or downgrading MotionTrust would not be R0."),
        new BenchmarkArmSpec(
            BenchmarkArmId.R1,
            "R1",
            true,
            DeadlineProviderKind.Reference,
            DeadlineProviders.ReferenceProviderId,
            ArmAvailability.Available,
            "",
            ""),
        new BenchmarkArmSpec(
            BenchmarkArmId.F1,
            "F1",
            true,
            DeadlineProviderKind.FishMMO,
            DeadlineProviders.FishMMOProviderId,
            ArmAvailability.Available,
            "",
            "")
    };

    public static IReadOnlyList<BenchmarkArmSpec> All => arms;

    public static BenchmarkArmSpec Get(BenchmarkArmId id)
    {
        for (int i = 0; i < arms.Length; i++)
        {
            if (arms[i].Id == id)
            {
                return arms[i];
            }
        }

        throw new ArgumentOutOfRangeException(nameof(id));
    }

    public static bool TryParse(string text, out BenchmarkArmId id)
    {
        id = default;
        if (text == "R0")
        {
            id = BenchmarkArmId.R0;
            return true;
        }

        if (text == "R1")
        {
            id = BenchmarkArmId.R1;
            return true;
        }

        if (text == "F1")
        {
            id = BenchmarkArmId.F1;
            return true;
        }

        return false;
    }

    public static BenchmarkArmId[] ParseList(string commaSeparated)
    {
        if (string.IsNullOrWhiteSpace(commaSeparated))
        {
            throw new ArgumentException("arms must be a non-empty comma-separated list", nameof(commaSeparated));
        }

        string[] parts = commaSeparated.Split(',');
        BenchmarkArmId[] result = new BenchmarkArmId[parts.Length];
        bool[] seen = new bool[3];
        for (int i = 0; i < parts.Length; i++)
        {
            string token = parts[i].Trim();
            if (!TryParse(token, out BenchmarkArmId id))
            {
                throw new ArgumentException("unknown arm " + token, nameof(commaSeparated));
            }

            if (seen[(int)id])
            {
                throw new ArgumentException("duplicate arm " + token, nameof(commaSeparated));
            }

            seen[(int)id] = true;
            result[i] = id;
        }

        return result;
    }

    public static string R0CoverageDisclosure()
    {
        return "R0 is BLOCKED by " + R0GapCode + ": no coverage/candidate difference measured; R1-R0 and F1-R0 are unavailable and are not reported as zeros.";
    }
}
