using System;
using System.Collections.Generic;
using System.IO;
using System.Text;

namespace WorldSpatial.V1.Benchmarks.Cloud;

/// <summary>基准会话运行器：固定输入与源哈希，先预热再按固定种子轮换正反序串行交错运行，记录实际清单与 F0/F1 同源配对核对。</summary>
public static class BenchmarkSessionRunner
{
    public const string SessionSchema = "A22-Session-v2";

    /// <summary>执行会话并写 session.json 与每个非空运行的 receipt/trace/run.log；阻塞臂不启动世界。</summary>
    public static SessionDocument Run(
        BenchmarkFixture fixture,
        BenchmarkArmId[] arms,
        int rounds,
        int warmupRounds,
        long seed,
        string outputDirectory,
        SourceTreeSnapshot source,
        bool localSmoke,
        bool p01Eligible,
        Action<BenchmarkRunBoundary>? runBoundary = null)
    {
        if (rounds <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(rounds));
        }

        if (warmupRounds < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(warmupRounds));
        }

        BenchmarkArmId[] warmupOrder = SessionOrder.WarmupOrder(arms);
        if (seed < 0 || seed != fixture.Spec.Seed || source.FileCount <= 0)
        {
            throw new ArgumentException("session requires the fixture seed and a non-empty source snapshot");
        }

        for (int i = 0; i < arms.Length; i++)
        {
            if (BenchmarkArmCatalog.Get(arms[i]).IsBlocked)
            {
                return WriteBlockedSession(fixture, arms, rounds, warmupRounds, seed, outputDirectory, source, localSmoke);
            }
        }

        Directory.CreateDirectory(outputDirectory);
        bool hasAll = HasBothArms(arms);
        SessionDocument document = new()
        {
            ScenarioId = fixture.Spec.ScenarioId,
            FixtureHash = fixture.FixtureHash,
            ScriptSha256 = fixture.ScriptSha256,
            SourceTreeSha256 = source.Sha256,
            SourceFileCount = source.FileCount,
            EntityCount = fixture.EntityCount,
            LocalSmoke = localSmoke,
            P01Eligible = p01Eligible && hasAll && !localSmoke && seed == BenchmarkFixtureCatalog.DefaultSeed &&
                fixture.EntityCount == BenchmarkFixtureCatalog.P01EntityCount,
            Seed = seed,
            Rounds = rounds,
            WarmupRounds = warmupRounds,
            Status = "RunningLocal",
            F0CoverageDisclosure = hasAll ? BenchmarkArmCatalog.F0CoverageDisclosure() :
                "F1-F0 unavailable: missing " + (arms[0] == BenchmarkArmId.F0 ? "F1" : "F0") + " arm."
        };
        for (int i = 0; i < arms.Length; i++)
        {
            BenchmarkArmSpec spec = BenchmarkArmCatalog.Get(arms[i]);
            document.ArmsRequested.Add(spec.Label);
            document.ArmsExecuted.Add(spec.Label);
            document.WarmupOrder.Add((int)arms[i]);
        }

        long worldId = 720000;
        bool failed = false;
        Dictionary<string, RunReceipt> receipts = new();
        string[] armLabels = new string[arms.Length];
        for (int i = 0; i < arms.Length; i++)
        {
            armLabels[i] = BenchmarkArmCatalog.Get(arms[i]).Label;
        }

        for (int w = 0; w < warmupRounds; w++)
        {
            for (int i = 0; i < warmupOrder.Length; i++)
            {
                BenchmarkArmSpec spec = BenchmarkArmCatalog.Get(warmupOrder[i]);
                string runId = "warmup-" + w + "-" + spec.Label;
                runBoundary?.Invoke(new BenchmarkRunBoundary(runId, spec.Label, true, w, "before", null));
                RunReceipt receipt = BenchmarkWorldRunner.Run(
                    fixture,
                    spec,
                    true,
                    w,
                    seed,
                    runId,
                    Path.Combine(outputDirectory, runId),
                    source,
                    localSmoke,
                    document.P01Eligible,
                    ++worldId);
                runBoundary?.Invoke(new BenchmarkRunBoundary(runId, spec.Label, true, w, "after", receipt));
                if (receipt.ExitCode != 0)
                {
                    failed = true;
                }

                receipts[runId] = receipt;
                document.Runs.Add(new RunManifestEntry
                {
                    RunId = runId,
                    Dir = runId,
                    Arm = spec.Label,
                    Warmup = true,
                    Round = w
                });
            }
        }

        List<PairComparison> pairs = new();
        for (int r = 0; r < rounds; r++)
        {
            BenchmarkArmId[] order = SessionOrder.RoundOrder(arms, r);
            for (int i = 0; i < order.Length; i++)
            {
                BenchmarkArmSpec spec = BenchmarkArmCatalog.Get(order[i]);
                string runId = "round-" + r + "-" + spec.Label;
                runBoundary?.Invoke(new BenchmarkRunBoundary(runId, spec.Label, false, r, "before", null));
                RunReceipt receipt = BenchmarkWorldRunner.Run(
                    fixture,
                    spec,
                    false,
                    r,
                    seed,
                    runId,
                    Path.Combine(outputDirectory, runId),
                    source,
                    localSmoke,
                    document.P01Eligible,
                    ++worldId);
                runBoundary?.Invoke(new BenchmarkRunBoundary(runId, spec.Label, false, r, "after", receipt));
                if (receipt.ExitCode != 0)
                {
                    failed = true;
                }

                receipts[runId] = receipt;
                document.Runs.Add(new RunManifestEntry
                {
                    RunId = runId,
                    Dir = runId,
                    Arm = spec.Label,
                    Warmup = false,
                    Round = r
                });
            }

            if (hasAll)
            {
                string runF0 = "round-" + r + "-F0";
                string runF1 = "round-" + r + "-F1";
                RunReceipt receiptF0 = receipts[runF0];
                RunReceipt receiptF1 = receipts[runF1];
                string validationF0 = TraceComparison.ValidateProviderAndStatus(receiptF0, BenchmarkArmCatalog.Get(BenchmarkArmId.F0));
                string validationF1 = TraceComparison.ValidateProviderAndStatus(receiptF1, BenchmarkArmCatalog.Get(BenchmarkArmId.F1));
                PairComparison pair;
                if (validationF0.Length > 0 || validationF1.Length > 0)
                {
                    pair = new PairComparison
                    {
                        Round = r,
                        RunA = runF0,
                        RunB = runF1,
                        Comparable = false,
                        Mismatch = validationF0.Length > 0 ? "F0:" + validationF0 : "F1:" + validationF1
                    };
                }
                else
                {
                    List<TraceFrameEssence> framesF0 = TraceComparison.ReadTrace(Path.Combine(outputDirectory, runF0, "trace.jsonl"));
                    List<TraceFrameEssence> framesF1 = TraceComparison.ReadTrace(Path.Combine(outputDirectory, runF1, "trace.jsonl"));
                    pair = TraceComparison.CompareFrames(runF0, receiptF0, framesF0, runF1, receiptF1, framesF1, r);
                }

                pairs.Add(pair);
                document.Pairs.Add(pair);
            }
        }

        bool comparable = false;
        if (hasAll && pairs.Count == rounds)
        {
            comparable = true;
            for (int i = 0; i < pairs.Count; i++)
            {
                if (!pairs[i].Comparable)
                {
                    comparable = false;
                    document.ComparabilitySummary = "F0/F1 not comparable: round " + pairs[i].Round + " " + pairs[i].Mismatch;
                    break;
                }
            }

            if (comparable)
            {
                document.ComparabilitySummary = "F0/F1 same-source pair across " + pairs.Count +
                    " round(s): same fixture, script, source and real FishMMO provider, prediction off versus on, aligned frame order; due counts, coverage and semantic digests are disclosed separately and are not asserted equal";
            }
        }
        else
        {
            document.ComparabilitySummary = "F0/F1 pair unavailable: requested arms=" + string.Join(",", armLabels);
        }

        document.F0F1Comparable = comparable;
        document.Status = failed || (hasAll && !comparable)
            ? "FailedLocal"
            : "CompletedLocal";
        File.WriteAllText(Path.Combine(outputDirectory, "session.json"), document.ToJson() + "\n", new UTF8Encoding(false));
        return document;
    }

    private static SessionDocument WriteBlockedSession(
        BenchmarkFixture fixture,
        BenchmarkArmId[] arms,
        int rounds,
        int warmupRounds,
        long seed,
        string outputDirectory,
        SourceTreeSnapshot source,
        bool localSmoke)
    {
        Directory.CreateDirectory(outputDirectory);
        SessionDocument document = new()
        {
            ScenarioId = fixture.Spec.ScenarioId,
            FixtureHash = fixture.FixtureHash,
            ScriptSha256 = fixture.ScriptSha256,
            SourceTreeSha256 = source.Sha256,
            SourceFileCount = source.FileCount,
            EntityCount = fixture.EntityCount,
            LocalSmoke = localSmoke,
            P01Eligible = false,
            Seed = seed,
            Rounds = rounds,
            WarmupRounds = warmupRounds,
            Status = "Blocked",
            F0F1Comparable = false,
            ComparabilitySummary = "not-run: blocked requested arm",
            F0CoverageDisclosure = BenchmarkArmCatalog.F0CoverageDisclosure()
        };
        for (int i = 0; i < arms.Length; i++)
        {
            BenchmarkArmSpec spec = BenchmarkArmCatalog.Get(arms[i]);
            document.ArmsRequested.Add(spec.Label);
            if (spec.IsBlocked && document.BlockedCode.Length == 0)
            {
                document.BlockedCode = spec.BlockedCode;
                document.BlockedReason = "arm " + spec.Label + " blocked: " + spec.BlockedReason;
            }
        }

        File.WriteAllText(Path.Combine(outputDirectory, "session.json"), document.ToJson() + "\n", new UTF8Encoding(false));
        return document;
    }

    private static bool HasArm(BenchmarkArmId[] arms, BenchmarkArmId id)
    {
        for (int i = 0; i < arms.Length; i++)
        {
            if (arms[i] == id)
            {
                return true;
            }
        }

        return false;
    }

    private static bool HasBothArms(BenchmarkArmId[] arms)
    {
        return arms.Length == 2 && HasArm(arms, BenchmarkArmId.F0) && HasArm(arms, BenchmarkArmId.F1);
    }
}
