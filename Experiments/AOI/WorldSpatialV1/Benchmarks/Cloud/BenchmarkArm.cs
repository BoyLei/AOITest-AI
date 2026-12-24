using System;
using System.Collections.Generic;
using System.Reflection;
using WorldSpatial.V1.Deadline;
using WorldSpatial.V1.Integration.Deadline;

namespace WorldSpatial.V1.Benchmarks.Cloud;

/// <summary>P01 两个必测臂的稳定编号：F1 开预测+FishMMO、F0 关预测+FishMMO。</summary>
public enum BenchmarkArmId
{
    F1 = 2,
    F0 = 3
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

/// <summary>A22 两臂目录：固定 F0/F1 语义并显式记录已发布宿主缺少关预测开关时 F0 的缺口。</summary>
public static class BenchmarkArmCatalog
{
    public const string F0GapCode = "P01-GAP-F0-PREDICTION-SWITCH";

    private static readonly BenchmarkArmSpec[] arms = BuildArms();

    private static BenchmarkArmSpec[] BuildArms()
    {
        bool predictionSwitch = BenchmarkPredictionOption.IsAvailable;
        return new BenchmarkArmSpec[]
        {
            new BenchmarkArmSpec(
                BenchmarkArmId.F0,
                "F0",
                false,
                DeadlineProviderKind.FishMMO,
                DeadlineProviders.FishMMOProviderId,
                predictionSwitch ? ArmAvailability.Available : ArmAvailability.Blocked,
                predictionSwitch ? "" : F0GapCode,
                predictionSwitch
                    ? ""
                    : "Published DeadlineHostOptions/PublicAoiWorld has no prediction-off switch; running with prediction on or downgrading MotionTrust is not F0."),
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
        if (string.Equals(text, "F0", StringComparison.Ordinal))
        {
            id = BenchmarkArmId.F0;
            return true;
        }

        if (string.Equals(text, "F1", StringComparison.Ordinal))
        {
            id = BenchmarkArmId.F1;
            return true;
        }

        id = default;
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
        HashSet<BenchmarkArmId> seen = new HashSet<BenchmarkArmId>();
        for (int i = 0; i < parts.Length; i++)
        {
            string token = parts[i].Trim();
            if (!TryParse(token, out BenchmarkArmId id))
            {
                throw new ArgumentException("unknown arm " + token, nameof(commaSeparated));
            }

            if (!seen.Add(id))
            {
                throw new ArgumentException("duplicate arm " + token, nameof(commaSeparated));
            }

            result[i] = id;
        }

        return result;
    }

    public static string F0CoverageDisclosure()
    {
        if (BenchmarkPredictionOption.IsAvailable)
        {
            return "F1-F0 uses the same FishMMO backend with prediction enabled versus disabled and discloses only the net effect of the prediction policy; it does not establish provider causality or measured performance.";
        }

        return "F0 is BLOCKED by " + F0GapCode + ": no F1-F0 difference measured; F1-F0 is unavailable and is not reported as zero.";
    }
}

/// <summary>
/// 发布宿主 PredictionEnabled 开关的反射适配与证据门：属性存在时真实写入并回读；不存在时 F1 保持旧默认 On，
/// F0 抛出缺口，禁止用 InstantaneousOnly 或改输入冒充关闭预测。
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
                throw new InvalidOperationException(BenchmarkArmCatalog.F0GapCode);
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
