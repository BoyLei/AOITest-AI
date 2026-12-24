using System;
using System.Collections.Generic;
using System.Reflection;
using WorldSpatial.V1.Deadline;
using WorldSpatial.V1.Integration.Deadline;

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

    private static readonly BenchmarkArmSpec[] arms = BuildArms();

    private static BenchmarkArmSpec[] BuildArms()
    {
        bool predictionSwitch = BenchmarkPredictionOption.IsAvailable;
        return new BenchmarkArmSpec[]
        {
            new BenchmarkArmSpec(
                BenchmarkArmId.R0,
                "R0",
                false,
                DeadlineProviderKind.Reference,
                DeadlineProviders.ReferenceProviderId,
                predictionSwitch ? ArmAvailability.Available : ArmAvailability.Blocked,
                predictionSwitch ? "" : R0GapCode,
                predictionSwitch
                    ? ""
                    : "Published DeadlineHostOptions/PublicAoiWorld has no prediction-off switch; running with prediction on or downgrading MotionTrust is not R0."),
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
    }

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
        if (BenchmarkPredictionOption.IsAvailable)
        {
            return "R0 uses published PredictionEnabled=false with real Reference; coverage/candidate differences versus R1 are disclosed separately and only policy-work net difference is claimed, not equivalent speedup.";
        }

        return "R0 is BLOCKED by " + R0GapCode + ": no coverage/candidate difference measured; R1-R0 and F1-R0 are unavailable and are not reported as zeros.";
    }
}

/// <summary>
/// 发布宿主 PredictionEnabled 开关的反射适配与证据门：属性存在时真实写入并回读；不存在时 R1/F1 保持旧默认 On，
/// R0 抛出缺口，禁止用 InstantaneousOnly 或改输入冒充关闭预测。
/// </summary>
public static class BenchmarkPredictionOption
{
    private const string PredictionPropertyName = "PredictionEnabled";
    private static readonly PropertyInfo? propertyInfo = ResolveProperty();

    public static bool IsAvailable => propertyInfo != null && propertyInfo.CanWrite && propertyInfo.PropertyType == typeof(bool);

    public static bool DefaultEnabled
    {
        get
        {
            if (!IsAvailable)
            {
                return true;
            }

            return Read(new DeadlineHostOptions());
        }
    }

    public static bool Read(DeadlineHostOptions options)
    {
        if (!IsAvailable)
        {
            return true;
        }

        object? value = propertyInfo!.GetValue(options);
        if (value is bool enabled)
        {
            return enabled;
        }

        throw new InvalidOperationException("PredictionEnabled readback failed");
    }

    public static void Apply(DeadlineHostOptions options, bool enabled)
    {
        if (!IsAvailable)
        {
            if (!enabled)
            {
                throw new InvalidOperationException(BenchmarkArmCatalog.R0GapCode);
            }

            return;
        }

        propertyInfo!.SetValue(options, enabled);
        if (Read(options) != enabled)
        {
            throw new InvalidOperationException("PredictionEnabled apply/readback mismatch");
        }
    }

    public static string ValidateOnDefault(bool observedDefault)
    {
        return observedDefault ? "" : "on-default-not-true";
    }

    private static PropertyInfo? ResolveProperty()
    {
        return typeof(DeadlineHostOptions).GetProperty(PredictionPropertyName, BindingFlags.Public | BindingFlags.Instance);
    }
}
