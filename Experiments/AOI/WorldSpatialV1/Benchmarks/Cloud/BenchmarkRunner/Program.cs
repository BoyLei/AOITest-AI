using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using WorldSpatial.V1.Benchmarks.Cloud;

/// <summary>A22 本地基准命令行：列出固定场景/两臂目录状态，生成固定夹具清单，或执行本地/完整输入会话（不联网、不上传）。</summary>
internal static class BenchmarkRunnerProgram
{
    private static int Main(string[] args)
    {
        try
        {
            return Run(args);
        }
        catch (Exception exception)
        {
            Console.Error.WriteLine("A22-RUNNER-ERROR " + exception.GetType().Name + ": " + exception.Message);
            return 1;
        }
    }

    private static int Run(string[] args)
    {
        if (args.Length == 0)
        {
            PrintUsage();
            return 2;
        }

        if (args.Length == 1 && args[0] == "--list")
        {
            PrintList();
            return 0;
        }

        if (args.Length == 1 && args[0] == "--arms")
        {
            PrintArms();
            return 0;
        }

        string scenarioId = "";
        BenchmarkArmId[] armIds = { BenchmarkArmId.F0, BenchmarkArmId.F1 };
        string outputDirectory = "";
        string sourceRoot = "";
        int rounds = 2;
        int warmupRounds = 1;
        long seed = BenchmarkFixtureCatalog.DefaultSeed;
        HashSet<string> options = new(StringComparer.Ordinal);
        bool localSmoke = false;
        int entityCount = 0;
        int deathBirthCount = -1;
        bool manifest = false;
        bool orchestrate = false;
        bool orchestratePlan = false;
        bool orchestrateRun = false;
        for (int i = 0; i < args.Length; i++)
        {
            string option = args[i];
            if (!options.Add(option))
            {
                return Usage(option + " may be specified only once");
            }

            if ((option is "--scenario" or "--arms" or "--out" or "--source-root") &&
                (i + 1 >= args.Length || string.IsNullOrWhiteSpace(args[i + 1]) ||
                    args[i + 1].StartsWith("--", StringComparison.Ordinal)))
            {
                return Usage("missing value for " + option);
            }

            switch (option)
            {
                case "--manifest":
                    manifest = true;
                    break;
                case "--orchestrate":
                    orchestrate = true;
                    break;
                case "--plan":
                    orchestratePlan = true;
                    break;
                case "--run":
                    orchestrateRun = true;
                    break;
                case "--session":
                    break;
                case "--scenario":
                    scenarioId = args[++i];
                    break;
                case "--arms":
                    try
                    {
                        armIds = BenchmarkArmCatalog.ParseList(args[++i]);
                    }
                    catch (ArgumentException exception)
                    {
                        return Usage("bad --arms: " + exception.Message);
                    }

                    break;
                case "--out":
                    outputDirectory = args[++i];
                    break;
                case "--rounds":
                    if (i + 1 >= args.Length || !int.TryParse(args[i + 1], NumberStyles.Integer, CultureInfo.InvariantCulture, out rounds) || rounds <= 0)
                    {
                        return Usage("bad --rounds");
                    }

                    i++;
                    break;
                case "--warmup":
                    if (i + 1 >= args.Length || !int.TryParse(args[i + 1], NumberStyles.Integer, CultureInfo.InvariantCulture, out warmupRounds) || warmupRounds < 0)
                    {
                        return Usage("bad --warmup");
                    }

                    i++;
                    break;
                case "--seed":
                    if (i + 1 >= args.Length || !long.TryParse(args[i + 1], NumberStyles.Integer, CultureInfo.InvariantCulture, out seed) || seed < 0)
                    {
                        return Usage("bad --seed");
                    }

                    i++;
                    break;
                case "--source-root":
                    sourceRoot = args[++i];
                    break;
                case "--local-smoke":
                    localSmoke = true;
                    break;
                case "--entities":
                    if (i + 1 >= args.Length || !int.TryParse(args[i + 1], NumberStyles.Integer, CultureInfo.InvariantCulture, out entityCount) || entityCount <= 0)
                    {
                        return Usage("bad --entities");
                    }

                    i++;
                    break;
                case "--death-birth":
                    if (i + 1 >= args.Length || !int.TryParse(args[i + 1], NumberStyles.Integer, CultureInfo.InvariantCulture, out deathBirthCount) || deathBirthCount < 0)
                    {
                        return Usage("bad --death-birth");
                    }

                    i++;
                    break;
                default:
                    return Usage("unknown argument " + args[i]);
            }
        }

        bool session = options.Contains("--session");
        if ((session ? 1 : 0) + (manifest ? 1 : 0) + (orchestrate ? 1 : 0) != 1)
        {
            return Usage("choose exactly one of --manifest, --session or --orchestrate");
        }

        if (!orchestrate && (orchestratePlan || orchestrateRun))
        {
            return Usage("--plan and --run require --orchestrate");
        }

        if (!session && (options.Contains("--arms") || options.Contains("--rounds") ||
            options.Contains("--warmup") || options.Contains("--seed")))
        {
            return Usage("--arms, --rounds, --warmup and --seed require --session");
        }

        if (manifest && (options.Contains("--out") || options.Contains("--source-root")))
        {
            return Usage("--manifest does not accept --out or --source-root");
        }

        if (orchestrate)
        {
            if (scenarioId.Length > 0 || localSmoke || entityCount > 0 || deathBirthCount >= 0)
            {
                return Usage("--orchestrate cannot be combined with scenario/local-smoke/entities options");
            }

            if (orchestratePlan == orchestrateRun || outputDirectory.Length == 0)
            {
                return Usage("--orchestrate requires exactly one of --plan or --run and --out");
            }

            if (sourceRoot.Length == 0)
            {
                sourceRoot = SourceTreeSnapshot.DiscoverRoot(Directory.GetCurrentDirectory());
            }

            SourceTreeSnapshot orchestrationSource = SourceTreeSnapshot.Compute(sourceRoot);
            BenchmarkOrchestrationPlan fullPlan = BenchmarkFullP01.Plan;
            OrchestrationOutcome outcome = orchestratePlan
                ? BenchmarkOrchestrator.Plan(fullPlan, outputDirectory, orchestrationSource)
                : BenchmarkOrchestrator.Run(fullPlan, outputDirectory, orchestrationSource);
            StringBuilder orchestrationBuilder = new();
            orchestrationBuilder.Append("A22-ORCH mode=").Append(orchestratePlan ? "plan" : "run")
                .Append(" status=").Append(outcome.Status)
                .Append(" errorCode=").Append(outcome.ErrorCode)
                .Append(" message=").Append(outcome.Message)
                .Append(" planName=").Append(fullPlan.PlanName)
                .Append(" manifestHash=").Append(fullPlan.ManifestHash)
                .Append(" scenarios=").Append(fullPlan.ScenarioCount)
                .Append(" runsPerScenario=").Append(fullPlan.RunsPerScenario)
                .Append(" totalRuns=").Append(fullPlan.TotalRuns)
                .Append(" executed=").Append(outcome.ExecutedScenarios)
                .Append(" skipped=").Append(outcome.SkippedScenarios)
                .Append(" failed=").Append(outcome.FailedScenarios)
                .Append(" blocked=").Append(outcome.BlockedScenarios).Append('\n');
            for (int i = 0; i < outcome.Items.Count; i++)
            {
                OrchestrationPlanItem item = outcome.Items[i];
                orchestrationBuilder.Append("A22-ORCH-ITEM index=").Append(item.Index)
                    .Append(" scenario=").Append(item.ScenarioId)
                    .Append(" action=").Append(item.Action)
                    .Append(" reason=").Append(item.Reason)
                    .Append(" quarantine=").Append(item.QuarantineDir).Append('\n');
            }

            Console.Out.Write(orchestrationBuilder.ToString());
            if (outcome.Status == "Invalid")
            {
                return 4;
            }

            if (outcome.Status == "Blocked")
            {
                return 3;
            }

            if (outcome.Status == "Failed")
            {
                return 1;
            }

            return 0;
        }

        if (scenarioId.Length == 0)
        {
            return Usage("--scenario is required");
        }

        BenchmarkFixtureSpec spec;
        try
        {
            spec = BenchmarkFixtureCatalog.Get(scenarioId);
        }
        catch (ArgumentException exception)
        {
            return Usage(exception.Message);
        }

        if (seed != spec.Seed)
        {
            spec = new BenchmarkFixtureSpec(spec.ScenarioId, spec.EntityCount, spec.Movement, spec.Observers,
                spec.Density, spec.Due, seed, spec.DeathBirthCount);
        }

        if (localSmoke)
        {
            if (entityCount <= 0 || entityCount >= BenchmarkFixtureCatalog.P01EntityCount)
            {
                return Usage("local smoke requires --entities in 1..17688");
            }

            int deaths = deathBirthCount;
            if (deaths < 0)
            {
                deaths = Math.Max(1, Math.Min(64, entityCount / 16));
            }

            if (deaths > entityCount)
            {
                return Usage("--death-birth exceeds entities");
            }

            spec = BenchmarkFixtureCatalog.ForLocalSmoke(spec, entityCount, deaths);
        }
        else if (entityCount > 0 || deathBirthCount >= 0)
        {
            return Usage("--entities/--death-birth require --local-smoke");
        }

        if (manifest)
        {
            BenchmarkFixture fixture = BenchmarkFixture.Build(spec);
            StringBuilder builder = new();
            builder.Append("A22-MANIFEST scenario=").Append(fixture.Spec.ScenarioId)
                .Append(" fixtureHash=").Append(fixture.FixtureHash)
                .Append(" scriptSha256=").Append(fixture.ScriptSha256)
                .Append(" entityCount=").Append(fixture.EntityCount)
                .Append(" deathBirth=").Append(fixture.Spec.DeathBirthCount)
                .Append(" observers=").Append(fixture.Spec.ObserverCount)
                .Append(" frames=").Append(fixture.Frames.Length).Append('\n');
            for (int f = 0; f < fixture.Frames.Length; f++)
            {
                BenchmarkFramePlan frame = fixture.Frames[f];
                builder.Append("frame=").Append(frame.FrameIndex).Append(" tick=").Append(frame.Tick)
                    .Append(" segment=").Append(frame.Segment).Append(" expectedDue=").Append(frame.ExpectedDue)
                    .Append(" ops=").Append(frame.Operations.Length).Append('\n');
            }

            Console.Out.Write(builder.ToString());
            return 0;
        }

        if (outputDirectory.Length == 0)
        {
            return Usage("--out is required for session");
        }

        if ((rounds + (long)warmupRounds) * armIds.Length > int.MaxValue)
        {
            return Usage("too many runs");
        }

        if (sourceRoot.Length == 0)
        {
            sourceRoot = SourceTreeSnapshot.DiscoverRoot(Directory.GetCurrentDirectory());
        }

        BenchmarkFixture sessionFixture = BenchmarkFixture.Build(spec);
        SourceTreeSnapshot source = SourceTreeSnapshot.Compute(sourceRoot);
        SessionDocument document = BenchmarkSessionRunner.Run(
            sessionFixture,
            armIds,
            rounds,
            warmupRounds,
            seed,
            outputDirectory,
            source,
            localSmoke,
            !localSmoke);
        StringBuilder summary = new();
        summary.Append("A22-SESSION status=").Append(document.Status)
            .Append(" scenario=").Append(document.ScenarioId)
            .Append(" fixtureHash=").Append(document.FixtureHash)
            .Append(" scriptSha256=").Append(document.ScriptSha256)
            .Append(" sourceTreeSha256=").Append(document.SourceTreeSha256)
            .Append(" localSmoke=").Append(document.LocalSmoke ? "true" : "false")
            .Append(" p01Eligible=").Append(document.P01Eligible ? "true" : "false")
            .Append(" f0f1Comparable=").Append(document.F0F1Comparable ? "true" : "false")
            .Append(" runs=").Append(document.Runs.Count)
            .Append(" session=session.json").Append('\n');
        if (document.BlockedCode.Length > 0)
        {
            summary.Append("A22-BLOCKED code=").Append(document.BlockedCode)
                .Append(" reason=").Append(document.BlockedReason).Append('\n');
        }

        summary.Append("A22-COMPARABILITY ").Append(document.ComparabilitySummary).Append('\n');
        Console.Out.Write(summary.ToString());
        if (document.Status == "Blocked")
        {
            return 3;
        }

        return document.Status == "FailedLocal" ? 1 : 0;
    }

    private static void PrintList()
    {
        Console.Out.WriteLine("A22-LOCAL schema=A22-Fixture-v1 scenarios=" + BenchmarkFixtureCatalog.All.Count +
            " p01EntityCount=" + BenchmarkFixtureCatalog.P01EntityCount + " seed=" + BenchmarkFixtureCatalog.DefaultSeed);
        for (int i = 0; i < BenchmarkFixtureCatalog.All.Count; i++)
        {
            BenchmarkFixtureSpec spec = BenchmarkFixtureCatalog.All[i];
            Console.Out.WriteLine("scenario=" + spec.ScenarioId + " movement=" + spec.MovementPercent +
                " observers=" + spec.ObserverCount + " density=" + spec.Density + " due=" + spec.Due +
                " entityCount=" + spec.EntityCount + " deathBirth=" + spec.DeathBirthCount +
                " fixtureHash=" + BenchmarkFixtureCatalog.ComputeFixtureHash(spec));
        }

        PrintArms();
    }

    private static void PrintArms()
    {
        for (int i = 0; i < BenchmarkArmCatalog.All.Count; i++)
        {
            BenchmarkArmSpec arm = BenchmarkArmCatalog.All[i];
            Console.Out.WriteLine("arm=" + arm.Label + " predictionEnabled=" + (arm.PredictionEnabled ? "true" : "false") +
                " requestedProvider=" + arm.RequestedProvider + " expectedProviderId=" + arm.ExpectedProviderId +
                " availability=" + arm.Availability + " blockedCode=" + arm.BlockedCode);
        }
    }

    private static int Usage(string message)
    {
        Console.Error.WriteLine("A22-RUNNER-USAGE " + message);
        PrintUsage();
        return 2;
    }

    private static void PrintUsage()
    {
        Console.Error.WriteLine("Usage: BenchmarkRunner --list | --arms | --manifest --scenario <id> [--local-smoke --entities N [--death-birth M]]");
        Console.Error.WriteLine("       BenchmarkRunner --session --scenario <id> --out <dir> [--arms F0,F1] [--rounds N] [--warmup N] [--seed N] [--source-root <path>] [--local-smoke --entities N]");
        Console.Error.WriteLine("       BenchmarkRunner --orchestrate (--plan | --run) --out <dir> [--source-root <path>]");
        Console.Error.WriteLine("       --plan is read-only. Explicit --arms applies only to --session.");
        Console.Error.WriteLine("No network, cloud host, upload, deployment or old-data substitution is implemented by this runner.");
    }
}
