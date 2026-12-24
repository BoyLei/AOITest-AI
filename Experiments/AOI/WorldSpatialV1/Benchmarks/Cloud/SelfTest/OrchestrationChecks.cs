using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Text.Json;
using WorldSpatial.V1.Benchmarks.Cloud;

namespace A22SelfTest;

/// <summary>全量 P01 固定清单、编排执行、进度原子写入、可校验续跑、隔离重跑、篡改拒绝与幂等自测。</summary>
internal static partial class Program
{
    private static void RunOrchestrationChecks(SelfTestContext context)
    {
        BenchmarkOrchestrationPlan full = BenchmarkFullP01.Plan;
        TestLog.Check(full.IsFullP01 && full.ScenarioCount == 48 && full.RunsPerScenario == 12 && full.TotalRuns == 576 &&
            full.Rounds == 3 && full.WarmupRounds == 1 && full.Seed == BenchmarkFixtureCatalog.DefaultSeed, "orch.fullPlanCounts");
        TestLog.Check(full.Arms.Count == 3 && full.Arms[0] == BenchmarkArmId.R0 && full.Arms[1] == BenchmarkArmId.R1 &&
            full.Arms[2] == BenchmarkArmId.F1, "orch.fullPlanArms");
        TestLog.Check(full.ManifestHash.Length == 64 && full.PlanManifestFileSha256.Length == 64 &&
            A22EvidenceHygiene.FindForbiddenPath(full.PlanManifestFileText).Length == 0, "orch.fullPlanManifestHash");
        BenchmarkOrchestrationPlan fullAgain = new(
            BenchmarkFullP01.PlanName,
            BenchmarkFixtureCatalog.All,
            new[] { BenchmarkArmId.R0, BenchmarkArmId.R1, BenchmarkArmId.F1 },
            BenchmarkFullP01.Rounds,
            BenchmarkFullP01.WarmupRounds,
            BenchmarkFixtureCatalog.DefaultSeed,
            BenchmarkFullP01.EnvironmentClass,
            BenchmarkOrchestrationPlan.DefaultEnvironmentSampleIntervalMs);
        TestLog.Check(fullAgain.ManifestHash == full.ManifestHash && fullAgain.PlanManifestFileText == full.PlanManifestFileText,
            "orch.fullPlanManifestDeterministic");
        string[] fullRuns = full.ExpectedRunIdsForScenario(0);
        TestLog.Check(fullRuns.Length == 12 &&
            fullRuns[0] == "warmup-0-R0" && fullRuns[1] == "warmup-0-R1" && fullRuns[2] == "warmup-0-F1" &&
            fullRuns[3] == "round-0-R0" && fullRuns[4] == "round-0-R1" && fullRuns[5] == "round-0-F1" &&
            fullRuns[6] == "round-1-F1" && fullRuns[7] == "round-1-R1" && fullRuns[8] == "round-1-R0" &&
            fullRuns[9] == "round-2-R1" && fullRuns[10] == "round-2-F1" && fullRuns[11] == "round-2-R0",
            "orch.fullPlanRunOrderRotation");

        CheckPlanThrows(new BenchmarkFixtureSpec[0], new[] { BenchmarkArmId.R1 }, 1, 1, "orch.emptyPlanRejected");
        BenchmarkFixtureSpec dup = new("dup", 24, FixtureMovement.Hundred, FixtureObservers.One, ViewDensity.Sparse, DuePattern.Dispersed, 1, 2);
        CheckPlanThrows(new[] { dup, dup }, new[] { BenchmarkArmId.R1 }, 1, 1, "orch.duplicateScenarioRejected");
        CheckPlanThrows(new[] { dup }, new BenchmarkArmId[0], 1, 1, "orch.emptyArmsRejected");
        CheckPlanThrows(new[] { dup }, new[] { BenchmarkArmId.R1, BenchmarkArmId.R1 }, 1, 1, "orch.duplicateArmsRejected");
        CheckPlanThrows(new[] { dup }, new[] { BenchmarkArmId.R1 }, 0, 1, "orch.zeroRoundsRejected");
        CheckPlanThrows(new[] { dup }, new[] { BenchmarkArmId.R1 }, 1, -1, "orch.negativeWarmupRejected");
        CheckPlanThrows(new[] { dup }, new[] { BenchmarkArmId.R1 }, 1, 1, "orch.badIntervalRejected", 0);

        BenchmarkFixtureSpec specA = new("orch-mini-a", 24, FixtureMovement.Hundred, FixtureObservers.Two, ViewDensity.Dense, DuePattern.Dispersed, 20261224, 2);
        BenchmarkFixtureSpec specB = new("orch-mini-b", 24, FixtureMovement.Ten, FixtureObservers.One, ViewDensity.Sparse, DuePattern.Simultaneous, 20261224, 2);
        BenchmarkArmId[] miniArms = BenchmarkPredictionOption.IsAvailable
            ? new[] { BenchmarkArmId.R0, BenchmarkArmId.R1, BenchmarkArmId.F1 }
            : new[] { BenchmarkArmId.R1, BenchmarkArmId.F1 };
        BenchmarkOrchestrationPlan plan = new(
            "A22-Selftest-Orch",
            new[] { specA, specB },
            miniArms,
            1,
            1,
            BenchmarkFixtureCatalog.DefaultSeed,
            BenchmarkFullP01.EnvironmentClass,
            5);
        TestLog.Check(!plan.IsFullP01 && plan.ScenarioCount == 2 && plan.Arms.Count == miniArms.Length, "orch.miniPlanConfig");
        SourceTreeSnapshot source = context.Source ?? SourceTreeSnapshot.Compute(SourceTreeSnapshot.DiscoverRoot(Directory.GetCurrentDirectory()));
        string outDir = Path.Combine(context.Workspace, "orch-mini");

        OrchestrationOutcome pre = BenchmarkOrchestrator.Plan(plan, outDir, source);
        TestLog.Check(pre.Status == "Planned" && pre.Items.Count == 2 && pre.Items[0].Action == "run" &&
            pre.Items[1].Action == "run" && !Directory.Exists(outDir), "orch.planBeforeRunReadOnly");

        OrchestrationOutcome first = BenchmarkOrchestrator.Run(plan, outDir, source);
        TestLog.Check(first.Status == "Completed" && first.ExecutedScenarios == 2 && first.SkippedScenarios == 0 &&
            first.TotalCompletedRuns == plan.TotalRuns, "orch.firstRunCompleted");
        TestLog.Check(File.Exists(Path.Combine(outDir, "plan-manifest.json")) &&
            File.ReadAllText(Path.Combine(outDir, "plan-manifest.json")) == plan.PlanManifestFileText &&
            File.Exists(Path.Combine(outDir, "progress.json")) &&
            File.Exists(Path.Combine(outDir, "orchestration-audit.jsonl")), "orch.rootFilesWritten");
        CheckNoForbiddenPaths(outDir, "orch.evidenceHygiene");

        using (JsonDocument progressDoc = JsonDocument.Parse(File.ReadAllText(Path.Combine(outDir, "progress.json"))))
        {
            JsonElement progressRoot = progressDoc.RootElement;
            TestLog.Check(progressRoot.GetProperty("status").GetString() == "Completed" &&
                progressRoot.GetProperty("completedScenarioCount").GetInt32() == 2 &&
                progressRoot.GetProperty("totalRunCount").GetInt32() == plan.TotalRuns &&
                progressRoot.GetProperty("runManifest").GetArrayLength() == plan.TotalRuns &&
                progressRoot.GetProperty("environmentSampleFiles").GetArrayLength() == 2, "orch.progressStructure");
            TestLog.Check(progressRoot.GetProperty("totalTraceAlgorithmMs").GetDouble() > 0 &&
                progressRoot.GetProperty("totalVerificationSeconds").GetDouble() > 0 &&
                progressRoot.GetProperty("totalEnvironmentSamplingOverheadMs").GetDouble() >= 0, "orch.progressTimingTotals");
        }

        for (int s = 0; s < 2; s++)
        {
            string scenarioId = plan.GetScenario(s).ScenarioId;
            string scenarioDir = Path.Combine(outDir, scenarioId);
            string manifestPath = Path.Combine(scenarioDir, "scenario-manifest.json");
            string envPath = Path.Combine(scenarioDir, "environment-samples.jsonl");
            TestLog.Check(File.Exists(manifestPath) && File.Exists(envPath) &&
                File.Exists(Path.Combine(scenarioDir, "session.json")) &&
                File.Exists(Path.Combine(scenarioDir, "recomputed.json")), "orch.scenarioFiles." + s);
            using JsonDocument manifestDoc = JsonDocument.Parse(File.ReadAllText(manifestPath));
            JsonElement timings = manifestDoc.RootElement.GetProperty("timings");
            double traceMs = timings.GetProperty("traceAlgorithmMs").GetDouble();
            double firstMs = timings.GetProperty("buildFirstFrameMs").GetDouble();
            double warmupMs = timings.GetProperty("measurementWarmupMs").GetDouble();
            double formalMs = timings.GetProperty("measurementFormalMs").GetDouble();
            double verification = timings.GetProperty("verificationSeconds").GetDouble();
            double samplingMs = timings.GetProperty("environmentSamplingOverheadMs").GetDouble();
            TestLog.Check(traceMs > 0 && firstMs > 0 && warmupMs > 0 && formalMs > 0 &&
                verification > 0 && samplingMs >= 0 &&
                Math.Abs(traceMs - (firstMs + warmupMs + formalMs)) <= 1e-6,
                "orch.timingSeparation." + s);
            string envText = File.ReadAllText(envPath);
            TestLog.Check(envText.Contains("scenario-before") && envText.Contains("scenario-after") &&
                envText.Contains("run-before") && envText.Contains("run-after") && envText.Contains("during-run"),
                "orch.environmentPhases." + s);
        }

        string progressBefore = File.ReadAllText(Path.Combine(outDir, "progress.json"));
        string contentBefore = HashDirectoryContent(outDir, true);
        long auditBefore = File.ReadAllLines(Path.Combine(outDir, "orchestration-audit.jsonl")).Length;
        OrchestrationOutcome resume = BenchmarkOrchestrator.Run(plan, outDir, source);
        TestLog.Check(resume.Status == "Completed" && resume.ExecutedScenarios == 0 && resume.SkippedScenarios == 2 &&
            resume.TotalCompletedRuns == plan.TotalRuns, "orch.idempotentResumeSkipsAll");
        TestLog.Check(File.ReadAllText(Path.Combine(outDir, "progress.json")) == progressBefore &&
            HashDirectoryContent(outDir, true) == contentBefore, "orch.idempotentNoEvidenceRewrite");
        TestLog.Check(File.ReadAllLines(Path.Combine(outDir, "orchestration-audit.jsonl")).Length > auditBefore &&
            File.ReadAllText(Path.Combine(outDir, "orchestration-audit.jsonl")).Contains("skip-validated"),
            "orch.skipAudited");

        string allBeforePlan = HashDirectoryContent(outDir, false);
        OrchestrationOutcome planMode = BenchmarkOrchestrator.Plan(plan, outDir, source);
        TestLog.Check(planMode.Status == "Planned" && planMode.SkippedScenarios == 2 && planMode.Items[0].Action == "skip" &&
            planMode.Items[1].Action == "skip", "orch.planModeSkip");
        TestLog.Check(HashDirectoryContent(outDir, false) == allBeforePlan, "orch.planModeReadOnly");

        string adoptDir = Path.Combine(context.Workspace, "orch-adopt");
        CopyDirectory(outDir, adoptDir);
        File.Delete(Path.Combine(adoptDir, "progress.json"));
        string adoptContentBefore = HashDirectoryContent(Path.Combine(adoptDir, plan.GetScenario(0).ScenarioId), false) +
            HashDirectoryContent(Path.Combine(adoptDir, plan.GetScenario(1).ScenarioId), false);
        OrchestrationOutcome adopt = BenchmarkOrchestrator.Run(plan, adoptDir, source);
        TestLog.Check(adopt.Status == "Completed" && adopt.ExecutedScenarios == 0 && adopt.SkippedScenarios == 2 &&
            adopt.TotalCompletedRuns == plan.TotalRuns, "orch.adoptsExistingValidWithoutRerun");
        string adoptContentAfter = HashDirectoryContent(Path.Combine(adoptDir, plan.GetScenario(0).ScenarioId), false) +
            HashDirectoryContent(Path.Combine(adoptDir, plan.GetScenario(1).ScenarioId), false);
        TestLog.Check(adoptContentAfter == adoptContentBefore, "orch.adoptPreservesEvidence");

        string corruptDir = Path.Combine(context.Workspace, "orch-corrupt");
        CopyDirectory(outDir, corruptDir);
        File.AppendAllText(Path.Combine(corruptDir, plan.GetScenario(0).ScenarioId, "recomputed.json"), " ", new UTF8Encoding(false));
        OrchestrationOutcome corruptPlan = BenchmarkOrchestrator.Plan(plan, corruptDir, source);
        TestLog.Check(corruptPlan.Status == "Planned" && corruptPlan.Items[0].Action == "rerun" &&
            corruptPlan.Items[1].Action == "skip", "orch.corruptRecomputeRerunOnly");
        OrchestrationOutcome corruptRun = BenchmarkOrchestrator.Run(plan, corruptDir, source);
        TestLog.Check(corruptRun.Status == "Completed" && corruptRun.ExecutedScenarios == 1 && corruptRun.SkippedScenarios == 1 &&
            Directory.GetDirectories(Path.Combine(corruptDir, "quarantine")).Length == 1, "orch.corruptIsolatedAndRerun");
        TestLog.Check(File.ReadAllText(Path.Combine(corruptDir, "orchestration-audit.jsonl")).Contains("isolate") &&
            File.ReadAllText(Path.Combine(corruptDir, "orchestration-audit.jsonl")).Contains("scenario-completed"),
            "orch.isolationAudited");
        OrchestrationOutcome corruptAgain = BenchmarkOrchestrator.Run(plan, corruptDir, source);
        TestLog.Check(corruptAgain.Status == "Completed" && corruptAgain.ExecutedScenarios == 0 && corruptAgain.SkippedScenarios == 2,
            "orch.rerunIdempotent");

        string missingDir = Path.Combine(context.Workspace, "orch-missing");
        CopyDirectory(outDir, missingDir);
        string missingRunId = plan.ExpectedRunIdsForScenario(1)[0];
        File.Delete(Path.Combine(missingDir, plan.GetScenario(1).ScenarioId, missingRunId, "trace.jsonl"));
        OrchestrationOutcome missingPlan = BenchmarkOrchestrator.Plan(plan, missingDir, source);
        TestLog.Check(missingPlan.Items[1].Action == "rerun" && missingPlan.Items[0].Action == "skip" &&
            missingPlan.Items[1].Reason.Contains("hash", StringComparison.Ordinal), "orch.missingFileDetected");
        OrchestrationOutcome missingRun = BenchmarkOrchestrator.Run(plan, missingDir, source);
        TestLog.Check(missingRun.Status == "Completed" && missingRun.ExecutedScenarios == 1 && missingRun.SkippedScenarios == 1 &&
            Directory.GetDirectories(Path.Combine(missingDir, "quarantine")).Length == 1, "orch.missingFileIsolatedRerun");

        string badProgressDir = Path.Combine(context.Workspace, "orch-bad-progress");
        CopyDirectory(outDir, badProgressDir);
        string progressPath = Path.Combine(badProgressDir, "progress.json");
        string progressText = File.ReadAllText(progressPath);
        string zeroHash = new string('0', 64);
        File.WriteAllText(progressPath, progressText.Replace(plan.ManifestHash, zeroHash, StringComparison.Ordinal), new UTF8Encoding(false));
        string badProgressBefore = HashDirectoryContent(badProgressDir, false);
        OrchestrationOutcome badProgressPlan = BenchmarkOrchestrator.Plan(plan, badProgressDir, source);
        OrchestrationOutcome badProgressRun = BenchmarkOrchestrator.Run(plan, badProgressDir, source);
        TestLog.Check(badProgressPlan.Status == "Invalid" && badProgressPlan.ErrorCode.Length > 0 &&
            badProgressRun.Status == "Invalid" && badProgressRun.ExecutedScenarios == 0 &&
            HashDirectoryContent(badProgressDir, false) == badProgressBefore, "orch.tamperedProgressRejectedClosed");

        string badShaDir = Path.Combine(context.Workspace, "orch-bad-sha");
        CopyDirectory(outDir, badShaDir);
        string manifestA = Path.Combine(badShaDir, plan.GetScenario(0).ScenarioId, "scenario-manifest.json");
        string manifestASha = Sha256(File.ReadAllText(manifestA));
        string shaProgressPath = Path.Combine(badShaDir, "progress.json");
        string shaProgressText = File.ReadAllText(shaProgressPath);
        File.WriteAllText(shaProgressPath, shaProgressText.Replace(manifestASha, new string('1', 64), StringComparison.Ordinal),
            new UTF8Encoding(false));
        OrchestrationOutcome badShaRun = BenchmarkOrchestrator.Run(plan, badShaDir, source);
        TestLog.Check(badShaRun.Status == "Completed" && badShaRun.ExecutedScenarios == 1 && badShaRun.SkippedScenarios == 1,
            "orch.progressManifestShaTamperReruns");

        context.MiniOrchestrationPlan = plan;
        context.MiniOrchestrationDir = outDir;
    }

    private static void CheckPlanThrows(
        BenchmarkFixtureSpec[] specs,
        BenchmarkArmId[] arms,
        int rounds,
        int warmupRounds,
        string label,
        int intervalMs = 5000)
    {
        bool rejected = false;
        try
        {
            BenchmarkOrchestrationPlan invalid = new(
                "A22-Selftest-Invalid",
                specs,
                arms,
                rounds,
                warmupRounds,
                BenchmarkFixtureCatalog.DefaultSeed,
                BenchmarkFullP01.EnvironmentClass,
                intervalMs);
            TestLog.Check(invalid != null, "unreachable." + label);
        }
        catch (ArgumentException)
        {
            rejected = true;
        }

        TestLog.Check(rejected, label);
    }

    private static string HashDirectoryContent(string root, bool excludeAudit)
    {
        if (!Directory.Exists(root))
        {
            return "";
        }

        string[] files = Directory.GetFiles(root, "*", SearchOption.AllDirectories);
        Array.Sort(files, StringComparer.Ordinal);
        StringBuilder builder = new();
        for (int i = 0; i < files.Length; i++)
        {
            string relative = Path.GetRelativePath(root, files[i]).Replace('\\', '/');
            if (excludeAudit && relative == "orchestration-audit.jsonl")
            {
                continue;
            }

            builder.Append(relative).Append(':').Append(Sha256(File.ReadAllText(files[i]))).Append('\n');
        }

        return Sha256(builder.ToString());
    }

}
