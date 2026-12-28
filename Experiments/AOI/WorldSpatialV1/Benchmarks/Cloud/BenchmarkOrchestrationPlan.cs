using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;

namespace WorldSpatial.V1.Benchmarks.Cloud;

/// <summary>会话运行前后钩子事件：供编排器在真实世界测量块之外采样环境与运行清单，不改变帧计时。</summary>
public sealed class BenchmarkRunBoundary
{
    public BenchmarkRunBoundary(string runId, string arm, bool warmup, int round, string phase, RunReceipt? receipt)
    {
        RunId = runId;
        Arm = arm;
        Warmup = warmup;
        Round = round;
        Phase = phase;
        Receipt = receipt;
    }

    public string RunId { get; }

    public string Arm { get; }

    public bool Warmup { get; }

    public int Round { get; }

    public string Phase { get; }

    public RunReceipt? Receipt { get; }
}

/// <summary>固定编排清单中的一个场景：按固定索引绑定场景 ID、规格与 fixtureHash。</summary>
public sealed class OrchestrationScenario
{
    public OrchestrationScenario(int index, BenchmarkFixtureSpec spec, string fixtureHash)
    {
        Index = index;
        Spec = spec;
        FixtureHash = fixtureHash;
    }

    public int Index { get; }

    public BenchmarkFixtureSpec Spec { get; }

    public string FixtureHash { get; }

    public string ScenarioId => Spec.ScenarioId;
}

/// <summary>
/// 全量 P01 编排计划：固定场景顺序、清单哈希、两臂、预热/正式轮与每场景实际期望运行 ID 顺序；
/// 完整 48 场景计划是 48×F0/F1×(1 预热+3 轮)=384 次运行。
/// </summary>
public sealed class BenchmarkOrchestrationPlan
{
    public const string SchemaVersion = "A22-P01-Manifest-v2";
    public const int DefaultEnvironmentSampleIntervalMs = 5000;

    private readonly OrchestrationScenario[] scenarios;
    private readonly BenchmarkArmId[] arms;
    private readonly string[] expectedWarmupLabels;
    private readonly string manifestText;
    private readonly string manifestJson;

    public BenchmarkOrchestrationPlan(
        string planName,
        IReadOnlyList<BenchmarkFixtureSpec> specs,
        IReadOnlyList<BenchmarkArmId> requestedArms,
        int rounds,
        int warmupRounds,
        long seed,
        string environmentClass,
        int environmentSampleIntervalMs)
    {
        if (string.IsNullOrWhiteSpace(planName))
        {
            throw new ArgumentException("plan name is required", nameof(planName));
        }

        if (specs == null || specs.Count == 0)
        {
            throw new ArgumentException("plan requires at least one scenario", nameof(specs));
        }

        if (requestedArms == null || requestedArms.Count == 0)
        {
            throw new ArgumentException("plan requires at least one arm", nameof(requestedArms));
        }

        if (rounds <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(rounds));
        }

        if (warmupRounds < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(warmupRounds));
        }

        if (seed < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(seed));
        }

        if (environmentSampleIntervalMs <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(environmentSampleIntervalMs));
        }

        if (string.IsNullOrWhiteSpace(environmentClass))
        {
            throw new ArgumentException("environment class is required", nameof(environmentClass));
        }

        arms = new BenchmarkArmId[requestedArms.Count];
        HashSet<BenchmarkArmId> seenArms = new();
        for (int i = 0; i < requestedArms.Count; i++)
        {
            BenchmarkArmId arm = requestedArms[i];
            // 目录外枚举值必须立即拒绝，不能靠旧长度 3 的布尔数组越界来隐式拦截。
            BenchmarkArmCatalog.Get(arm);
            if (!seenArms.Add(arm))
            {
                throw new ArgumentException("duplicate arm " + arm, nameof(requestedArms));
            }

            arms[i] = arm;
        }

        scenarios = new OrchestrationScenario[specs.Count];
        HashSet<string> seenIds = new(StringComparer.Ordinal);
        for (int i = 0; i < specs.Count; i++)
        {
            BenchmarkFixtureSpec spec = specs[i] ?? throw new ArgumentException("null scenario spec", nameof(specs));
            if (!seenIds.Add(spec.ScenarioId))
            {
                throw new ArgumentException("duplicate scenario id " + spec.ScenarioId, nameof(specs));
            }

            string hash = BenchmarkFixtureCatalog.ComputeFixtureHash(spec);
            scenarios[i] = new OrchestrationScenario(i, spec, hash);
        }

        PlanName = planName;
        Rounds = rounds;
        WarmupRounds = warmupRounds;
        Seed = seed;
        EnvironmentClass = environmentClass;
        EnvironmentSampleIntervalMs = environmentSampleIntervalMs;
        RunsPerScenario = arms.Length * (warmupRounds + rounds);
        TotalRuns = scenarios.Length * RunsPerScenario;
        expectedWarmupLabels = new string[arms.Length];
        for (int i = 0; i < arms.Length; i++)
        {
            expectedWarmupLabels[i] = BenchmarkArmCatalog.Get(arms[i]).Label;
        }

        IsFullP01 = ComputeIsFullP01();
        manifestText = BuildManifestText();
        ManifestHash = A22Canon.Sha256(manifestText);
        manifestJson = BuildManifestJson();
        PlanManifestFileText = manifestJson + "\n";
        PlanManifestFileSha256 = A22Canon.Sha256(PlanManifestFileText);
    }

    public string PlanName { get; }

    public int Rounds { get; }

    public int WarmupRounds { get; }

    public long Seed { get; }

    public string EnvironmentClass { get; }

    public int EnvironmentSampleIntervalMs { get; }

    public int RunsPerScenario { get; }

    public int TotalRuns { get; }

    public bool IsFullP01 { get; }

    public string ManifestHash { get; }

    public string PlanManifestFileText { get; }

    public string PlanManifestFileSha256 { get; }

    public int ScenarioCount => scenarios.Length;

    public IReadOnlyList<OrchestrationScenario> Scenarios => scenarios;

    public IReadOnlyList<BenchmarkArmId> Arms => arms;

    public BenchmarkArmId[] ArmsArray()
    {
        BenchmarkArmId[] copy = new BenchmarkArmId[arms.Length];
        Array.Copy(arms, copy, arms.Length);
        return copy;
    }

    public OrchestrationScenario GetScenario(int index)
    {
        return scenarios[index];
    }

    public bool HasArm(BenchmarkArmId arm)
    {
        for (int i = 0; i < arms.Length; i++)
        {
            if (arms[i] == arm)
            {
                return true;
            }
        }

        return false;
    }

    public string[] ExpectedRunIdsForScenario(int scenarioIndex)
    {
        if (scenarioIndex < 0 || scenarioIndex >= scenarios.Length)
        {
            throw new ArgumentOutOfRangeException(nameof(scenarioIndex));
        }

        List<string> ids = new();
        for (int w = 0; w < WarmupRounds; w++)
        {
            for (int a = 0; a < expectedWarmupLabels.Length; a++)
            {
                ids.Add("warmup-" + w + "-" + expectedWarmupLabels[a]);
            }
        }

        for (int r = 0; r < Rounds; r++)
        {
            BenchmarkArmId[] order = SessionOrder.RoundOrder(arms, r);
            for (int a = 0; a < order.Length; a++)
            {
                ids.Add("round-" + r + "-" + BenchmarkArmCatalog.Get(order[a]).Label);
            }
        }

        return ids.ToArray();
    }

    public string ArmsLabelText()
    {
        StringBuilder builder = new();
        for (int i = 0; i < arms.Length; i++)
        {
            if (i > 0)
            {
                builder.Append(',');
            }

            builder.Append(BenchmarkArmCatalog.Get(arms[i]).Label);
        }

        return builder.ToString();
    }

    private bool ComputeIsFullP01()
    {
        if (PlanName != BenchmarkFullP01.PlanName || scenarios.Length != 48 ||
            arms.Length != 2 || arms[0] != BenchmarkArmId.F0 || arms[1] != BenchmarkArmId.F1 ||
            Rounds != 3 || WarmupRounds != 1 || Seed != BenchmarkFixtureCatalog.DefaultSeed ||
            EnvironmentSampleIntervalMs != DefaultEnvironmentSampleIntervalMs)
        {
            return false;
        }

        for (int i = 0; i < scenarios.Length; i++)
        {
            BenchmarkFixtureSpec catalogSpec = BenchmarkFixtureCatalog.All[i];
            if (scenarios[i].Spec.ScenarioId != catalogSpec.ScenarioId ||
                scenarios[i].FixtureHash != BenchmarkFixtureCatalog.ComputeFixtureHash(catalogSpec))
            {
                return false;
            }
        }

        return true;
    }

    private string BuildManifestText()
    {
        StringBuilder builder = new();
        builder.Append(SchemaVersion).Append('\n');
        builder.Append("planName=").Append(PlanName).Append('\n');
        builder.Append("seed=").Append(Seed.ToString(CultureInfo.InvariantCulture)).Append('\n');
        builder.Append("arms=").Append(ArmsLabelText()).Append('\n');
        builder.Append("rounds=").Append(Rounds.ToString(CultureInfo.InvariantCulture)).Append('\n');
        builder.Append("warmupRounds=").Append(WarmupRounds.ToString(CultureInfo.InvariantCulture)).Append('\n');
        builder.Append("scenarioCount=").Append(scenarios.Length.ToString(CultureInfo.InvariantCulture)).Append('\n');
        builder.Append("runsPerScenario=").Append(RunsPerScenario.ToString(CultureInfo.InvariantCulture)).Append('\n');
        builder.Append("totalRuns=").Append(TotalRuns.ToString(CultureInfo.InvariantCulture)).Append('\n');
        builder.Append("environmentClass=").Append(EnvironmentClass).Append('\n');
        builder.Append("environmentSampleIntervalMs=").Append(EnvironmentSampleIntervalMs.ToString(CultureInfo.InvariantCulture)).Append('\n');
        for (int i = 0; i < scenarios.Length; i++)
        {
            OrchestrationScenario s = scenarios[i];
            builder.Append("scenario=").Append(i.ToString(CultureInfo.InvariantCulture)).Append('|').Append(s.ScenarioId)
                .Append('|').Append(s.Spec.EntityCount.ToString(CultureInfo.InvariantCulture))
                .Append('|').Append(s.Spec.MovementPercent.ToString(CultureInfo.InvariantCulture))
                .Append('|').Append(s.Spec.ObserverCount.ToString(CultureInfo.InvariantCulture))
                .Append('|').Append(s.Spec.Density)
                .Append('|').Append(s.Spec.Due)
                .Append('|').Append(s.Spec.Seed.ToString(CultureInfo.InvariantCulture))
                .Append('|').Append(s.Spec.DeathBirthCount.ToString(CultureInfo.InvariantCulture))
                .Append('|').Append(s.FixtureHash).Append('\n');
        }

        return builder.ToString();
    }

    private string BuildManifestJson()
    {
        StringBuilder b = new();
        b.Append("{\"schema\":");
        A22Canon.AppendQuoted(b, SchemaVersion);
        b.Append(",\"planName\":");
        A22Canon.AppendQuoted(b, PlanName);
        b.Append(",\"seed\":").Append(Seed.ToString(CultureInfo.InvariantCulture));
        b.Append(",\"arms\":[");
        for (int i = 0; i < arms.Length; i++)
        {
            if (i > 0)
            {
                b.Append(',');
            }

            A22Canon.AppendQuoted(b, BenchmarkArmCatalog.Get(arms[i]).Label);
        }

        b.Append("],\"rounds\":").Append(Rounds.ToString(CultureInfo.InvariantCulture));
        b.Append(",\"warmupRounds\":").Append(WarmupRounds.ToString(CultureInfo.InvariantCulture));
        b.Append(",\"scenarioCount\":").Append(scenarios.Length.ToString(CultureInfo.InvariantCulture));
        b.Append(",\"runsPerScenario\":").Append(RunsPerScenario.ToString(CultureInfo.InvariantCulture));
        b.Append(",\"totalRuns\":").Append(TotalRuns.ToString(CultureInfo.InvariantCulture));
        b.Append(",\"environmentClass\":");
        A22Canon.AppendQuoted(b, EnvironmentClass);
        b.Append(",\"environmentSampleIntervalMs\":").Append(EnvironmentSampleIntervalMs.ToString(CultureInfo.InvariantCulture));
        b.Append(",\"manifestHash\":");
        A22Canon.AppendQuoted(b, ManifestHash);
        b.Append(",\"scenarios\":[");
        for (int i = 0; i < scenarios.Length; i++)
        {
            if (i > 0)
            {
                b.Append(',');
            }

            OrchestrationScenario s = scenarios[i];
            b.Append("{\"index\":").Append(i.ToString(CultureInfo.InvariantCulture));
            b.Append(",\"scenarioId\":");
            A22Canon.AppendQuoted(b, s.ScenarioId);
            b.Append(",\"entityCount\":").Append(s.Spec.EntityCount.ToString(CultureInfo.InvariantCulture));
            b.Append(",\"movementPercent\":").Append(s.Spec.MovementPercent.ToString(CultureInfo.InvariantCulture));
            b.Append(",\"observers\":").Append(s.Spec.ObserverCount.ToString(CultureInfo.InvariantCulture));
            b.Append(",\"density\":");
            A22Canon.AppendQuoted(b, s.Spec.Density.ToString());
            b.Append(",\"due\":");
            A22Canon.AppendQuoted(b, s.Spec.Due.ToString());
            b.Append(",\"seed\":").Append(s.Spec.Seed.ToString(CultureInfo.InvariantCulture));
            b.Append(",\"deathBirth\":").Append(s.Spec.DeathBirthCount.ToString(CultureInfo.InvariantCulture));
            b.Append(",\"fixtureHash\":");
            A22Canon.AppendQuoted(b, s.FixtureHash);
            b.Append('}');
        }

        b.Append("]}");
        return b.ToString();
    }
}

/// <summary>固定全量 P01 计划：48 场景固定顺序、17,689 实体、F0/F1、1 预热+3 正式轮、384 次运行与固定种子。</summary>
public static class BenchmarkFullP01
{
    public const string PlanName = "A22-P01-full-v2";
    public static string EnvironmentClass { get; } = OperatingSystem.IsLinux()
        ? (Environment.GetEnvironmentVariable("A22_ENVIRONMENT_CLASS") == "cloud-linux" ? "cloud-linux" : "linux")
        : OperatingSystem.IsWindows() && Environment.GetEnvironmentVariable("A22_ENVIRONMENT_CLASS") == "windows-native"
            ? "windows-native"
            : OperatingSystem.IsMacOS() ? "local-mac-not-cloud" : "other";
    public const int ScenarioCount = 48;
    public const int RunsPerScenario = 8;
    public const int TotalRuns = 384;
    public const int Rounds = 3;
    public const int WarmupRounds = 1;

    private static readonly BenchmarkOrchestrationPlan fullPlan = Create();

    public static BenchmarkOrchestrationPlan Plan => fullPlan;

    private static BenchmarkOrchestrationPlan Create()
    {
        return new BenchmarkOrchestrationPlan(
            PlanName,
            BenchmarkFixtureCatalog.All,
            new[] { BenchmarkArmId.F0, BenchmarkArmId.F1 },
            Rounds,
            WarmupRounds,
            BenchmarkFixtureCatalog.DefaultSeed,
            EnvironmentClass,
            BenchmarkOrchestrationPlan.DefaultEnvironmentSampleIntervalMs);
    }
}
