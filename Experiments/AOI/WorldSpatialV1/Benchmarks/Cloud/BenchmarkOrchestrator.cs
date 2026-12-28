using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text;
using System.Text.Json;
using WorldSpatial.V1.Benchmarks.Cloud.Recompute;

namespace WorldSpatial.V1.Benchmarks.Cloud;

/// <summary>编排预检/执行结果中的单场景动作：skip、run、rerun、blocked 或 failed，附原因与隔离目录。</summary>
public sealed class OrchestrationPlanItem
{
    public int Index { get; set; }
    public string ScenarioId { get; set; } = "";
    public string Action { get; set; } = "";
    public string Reason { get; set; } = "";
    public string QuarantineDir { get; set; } = "";
}

/// <summary>编排预检或执行返回：状态、错误码、逐场景项、执行/跳过/失败/阻塞计数与信息。</summary>
public sealed class OrchestrationOutcome
{
    public string Status { get; set; } = "";
    public string ErrorCode { get; set; } = "";
    public string Message { get; set; } = "";
    public List<OrchestrationPlanItem> Items { get; set; } = new();
    public int ExecutedScenarios { get; set; }
    public int SkippedScenarios { get; set; }
    public int FailedScenarios { get; set; }
    public int BlockedScenarios { get; set; }
    public int TotalCompletedRuns { get; set; }
}

/// <summary>
/// A22 全量 P01 编排器：固定清单/进度与场景 manifest 原子写入、版本/哈希/复算强校验可校验续跑、
/// 损坏证据隔离重跑、环境负荷采样与建场/测量/验证开销分离；不伪造跳过或完成。
/// </summary>
public static class BenchmarkOrchestrator
{
    public const string SchemaVersion = "A22-P01-Orchestrator-v2";
    public const string ScenarioManifestSchema = "A22-Scenario-Manifest-v2";
    public const string ProgressSchema = "A22-P01-Progress-v2";
    public const string PlanManifestFile = "plan-manifest.json";
    public const string ProgressFile = "progress.json";
    public const string AuditFile = "orchestration-audit.jsonl";
    public const string QuarantineDirectory = "quarantine";
    public const string ScenarioManifestFile = "scenario-manifest.json";
    public const string EnvironmentSamplesFile = "environment-samples.jsonl";

    public static OrchestrationOutcome Plan(BenchmarkOrchestrationPlan plan, string outputDirectory, SourceTreeSnapshot source)
    {
        if (plan == null || string.IsNullOrEmpty(outputDirectory) || source == null)
        {
            throw new ArgumentException("plan, output directory and source snapshot are required");
        }

        string? infrastructureError = ValidateInfrastructure(plan, outputDirectory, source, false, out _, out _);
        if (infrastructureError != null)
        {
            return InvalidOutcome(infrastructureError);
        }

        ProgressState? progress = LoadProgressIfPresent(plan, outputDirectory, source, out string progressError);
        if (progressError.Length > 0)
        {
            return InvalidOutcome(progressError);
        }

        return BuildPlanOutcome(plan, outputDirectory, source, progress);
    }

    public static OrchestrationOutcome Run(BenchmarkOrchestrationPlan plan, string outputDirectory, SourceTreeSnapshot source)
    {
        if (plan == null || string.IsNullOrEmpty(outputDirectory) || source == null)
        {
            throw new ArgumentException("plan, output directory and source snapshot are required");
        }

        string? infrastructureError = ValidateInfrastructure(plan, outputDirectory, source, false, out _, out _);
        if (infrastructureError != null)
        {
            return InvalidOutcome(infrastructureError);
        }

        ProgressState? existingProgress = LoadProgressIfPresent(plan, outputDirectory, source, out string progressError);
        if (progressError.Length > 0)
        {
            return InvalidOutcome(progressError);
        }

        OrchestrationOutcome preOutcome = BuildPlanOutcome(plan, outputDirectory, source, existingProgress);
        string blockedCode = FirstBlockedArmCode(plan);
        bool needsExecution = false;
        for (int i = 0; i < preOutcome.Items.Count; i++)
        {
            if (preOutcome.Items[i].Action != "skip")
            {
                needsExecution = true;
                break;
            }
        }

        if (blockedCode.Length > 0 && needsExecution)
        {
            preOutcome.Status = "Blocked";
            preOutcome.ErrorCode = blockedCode;
            preOutcome.Message = "requested arm is blocked before any world run";
            for (int i = 0; i < preOutcome.Items.Count; i++)
            {
                if (preOutcome.Items[i].Action != "skip")
                {
                    preOutcome.Items[i].Action = "blocked";
                    preOutcome.Items[i].Reason = "arm-blocked:" + blockedCode;
                }
            }

            return preOutcome;
        }

        Directory.CreateDirectory(outputDirectory);
        string planManifestPath = Path.Combine(outputDirectory, PlanManifestFile);
        if (!File.Exists(planManifestPath))
        {
            WriteAtomic(planManifestPath, plan.PlanManifestFileText);
        }

        string auditPath = Path.Combine(outputDirectory, AuditFile);
        double totalStart = Stopwatch.GetTimestamp() / (double)Stopwatch.Frequency;
        ProgressState progress = existingProgress ?? CreateFreshProgress(plan, source, totalStart);
        WriteProgressAtomic(outputDirectory, progress);
        AppendAudit(auditPath, "run-start", "", plan.ManifestHash, "plan=" + plan.PlanName + " scenarios=" + plan.ScenarioCount +
            " runs=" + plan.TotalRuns + " sourceSha=" + source.Sha256);

        OrchestrationOutcome outcome = new() { Status = "Running", Message = "executing scenarios" };
        int completedRuns = 0;
        bool anyExecuted = false;
        for (int i = 0; i < plan.ScenarioCount; i++)
        {
            OrchestrationScenario entry = plan.GetScenario(i);
            ProgressScenario pEntry = progress.Scenarios[i];
            string scenarioDir = Path.Combine(outputDirectory, entry.ScenarioId);
            ScenarioValidation validation = ValidateScenario(plan, entry, outputDirectory, source, pEntry);
            if (validation.IsValid)
            {
                outcome.SkippedScenarios++;
                outcome.Items.Add(new OrchestrationPlanItem
                {
                    Index = i,
                    ScenarioId = entry.ScenarioId,
                    Action = "skip",
                    Reason = "validated"
                });
                if (ApplyValidatedToProgress(plan, pEntry, validation))
                {
                    progress.Changed = true;
                }

                AppendAudit(auditPath, "skip-validated", entry.ScenarioId, "validated:" + validation.Reason,
                    "manifestSha=" + validation.ManifestSha256);
                completedRuns += pEntry.RunManifest.Count;
                if (progress.Changed)
                {
                    WriteProgressAtomic(outputDirectory, progress);
                    progress.Changed = false;
                }

                continue;
            }

            progress.CurrentScenario = entry.ScenarioId;
            progress.NextScenario = i + 1 < plan.ScenarioCount ? plan.GetScenario(i + 1).ScenarioId : "";
            progress.Status = "Running";
            string quarantineDir = "";
            if (validation.HasDirectory && Directory.Exists(scenarioDir))
            {
                quarantineDir = QuarantineScenario(outputDirectory, entry.ScenarioId);
                AppendAudit(auditPath, "isolate", entry.ScenarioId, "invalid:" + validation.Reason, "quarantine=" + quarantineDir);
                pEntry.LastQuarantineDir = quarantineDir;
            }

            pEntry.Status = "Pending";
            pEntry.Completed = false;
            pEntry.Validated = false;
            pEntry.ManifestSha256 = "";
            pEntry.SessionSha256 = "";
            pEntry.RecomputedJsonSha256 = "";
            pEntry.RecomputedSha256FileHash = "";
            pEntry.EnvironmentSamplesSha256 = "";
            pEntry.ValidationDetail = "isolated:" + validation.Reason;
            pEntry.StartedAtUtc = "";
            pEntry.EndedAtUtc = "";
            pEntry.ElapsedSeconds = 0;
            pEntry.RunManifest = new List<RunManifestRecord>();
            progress.Changed = true;
            WriteProgressAtomic(outputDirectory, progress);

            outcome.Items.Add(new OrchestrationPlanItem
            {
                Index = i,
                ScenarioId = entry.ScenarioId,
                Action = validation.HasDirectory ? "rerun" : "run",
                Reason = validation.Reason,
                QuarantineDir = quarantineDir
            });
            AppendAudit(auditPath, "scenario-start", entry.ScenarioId, validation.Reason, "quarantine=" + quarantineDir);

            ScenarioExecutionResult execution;
            try
            {
                execution = ExecuteScenario(plan, entry, outputDirectory, scenarioDir, source, auditPath);
            }
            catch (Exception exception)
            {
                string failedQuarantine = "";
                if (Directory.Exists(scenarioDir))
                {
                    failedQuarantine = QuarantineScenario(outputDirectory, entry.ScenarioId);
                }

                pEntry.Status = "Failed";
                pEntry.Completed = false;
                pEntry.ValidationDetail = "failed:" + SafeExceptionReason(exception);
                pEntry.LastQuarantineDir = failedQuarantine;
                progress.Status = "Failed";
                progress.CurrentScenario = entry.ScenarioId;
                progress.NextScenario = "";
                progress.Changed = true;
                WriteProgressAtomic(outputDirectory, progress);
                AppendAudit(auditPath, "scenario-failed", entry.ScenarioId, SafeExceptionReason(exception),
                    "quarantine=" + failedQuarantine);
                outcome.Status = "Failed";
                outcome.ErrorCode = "scenario-failed";
                outcome.Message = exception.GetType().Name + ":" + SafeExceptionReason(exception);
                outcome.FailedScenarios++;
                outcome.Items[outcome.Items.Count - 1].Action = "failed";
                return outcome;
            }

            ScenarioValidation post = ValidateScenario(plan, entry, outputDirectory, source, pEntry);
            if (!post.IsValid)
            {
                string failedQuarantine = Directory.Exists(scenarioDir) ? QuarantineScenario(outputDirectory, entry.ScenarioId) : "";
                pEntry.Status = "Failed";
                pEntry.Completed = false;
                pEntry.ValidationDetail = "post-invalid:" + post.Reason;
                pEntry.LastQuarantineDir = failedQuarantine;
                progress.Status = "Failed";
                progress.Changed = true;
                WriteProgressAtomic(outputDirectory, progress);
                AppendAudit(auditPath, "scenario-failed", entry.ScenarioId, "post-invalid:" + post.Reason,
                    "quarantine=" + failedQuarantine);
                outcome.Status = "Failed";
                outcome.ErrorCode = "post-validation-failed";
                outcome.Message = post.Reason;
                outcome.FailedScenarios++;
                outcome.Items[outcome.Items.Count - 1].Action = "failed";
                return outcome;
            }

            ApplyValidatedToProgress(plan, pEntry, post);
            pEntry.Status = "Completed";
            pEntry.Completed = true;
            pEntry.EnvironmentSamplesFile = entry.ScenarioId + "/" + EnvironmentSamplesFile;
            pEntry.ValidationDetail = "validated";
            pEntry.StartedAtUtc = execution.StartedAtUtc;
            pEntry.EndedAtUtc = execution.EndedAtUtc;
            pEntry.ElapsedSeconds = execution.TotalScenarioWallSeconds;
            pEntry.RunManifest = post.RunManifest;
            progress.Changed = true;
            outcome.ExecutedScenarios++;
            anyExecuted = true;
            completedRuns += pEntry.RunManifest.Count;
            AppendAudit(auditPath, "scenario-completed", entry.ScenarioId, "executed",
                "manifestSha=" + post.ManifestSha256 + " runs=" + pEntry.RunManifest.Count);
            WriteProgressAtomic(outputDirectory, progress);
            progress.Changed = false;
        }

        if (progress.Status != "Completed" || anyExecuted)
        {
            progress.Status = "Completed";
            progress.CurrentScenario = "";
            progress.NextScenario = "";
            progress.EndedAtUtc = DateTime.UtcNow.ToString("o", CultureInfo.InvariantCulture);
            progress.ElapsedSeconds = Math.Max(0, Stopwatch.GetTimestamp() / (double)Stopwatch.Frequency - totalStart);
            progress.LastValidationSummary = "completed scenarios=" + plan.ScenarioCount + " runs=" + completedRuns;
            PopulateAggregates(progress);
            WriteAtomic(Path.Combine(outputDirectory, ProgressFile), ProgressToJson(progress) + "\n");
        }

        AppendAudit(auditPath, "run-completed", "", "scenarios=" + plan.ScenarioCount + " runs=" + completedRuns,
            "elapsedSeconds=" + A22Canon.D(progress.ElapsedSeconds));
        outcome.Status = "Completed";
        outcome.TotalCompletedRuns = completedRuns;
        outcome.Message = "completed scenarios=" + plan.ScenarioCount + " runs=" + completedRuns +
            " executed=" + outcome.ExecutedScenarios + " skipped=" + outcome.SkippedScenarios;
        return outcome;
    }

    private static OrchestrationOutcome BuildPlanOutcome(
        BenchmarkOrchestrationPlan plan,
        string outputDirectory,
        SourceTreeSnapshot source,
        ProgressState? progress)
    {
        OrchestrationOutcome outcome = new() { Status = "Planned" };
        string blockedCode = FirstBlockedArmCode(plan);
        for (int i = 0; i < plan.ScenarioCount; i++)
        {
            OrchestrationScenario entry = plan.GetScenario(i);
            ProgressScenario? pEntry = progress?.Scenarios[i];
            ScenarioValidation validation = ValidateScenario(plan, entry, outputDirectory, source, pEntry);
            if (validation.IsValid)
            {
                outcome.SkippedScenarios++;
                outcome.Items.Add(new OrchestrationPlanItem
                {
                    Index = i,
                    ScenarioId = entry.ScenarioId,
                    Action = "skip",
                    Reason = "validated"
                });
            }
            else if (blockedCode.Length > 0)
            {
                outcome.BlockedScenarios++;
                outcome.Items.Add(new OrchestrationPlanItem
                {
                    Index = i,
                    ScenarioId = entry.ScenarioId,
                    Action = "blocked",
                    Reason = "arm-blocked:" + blockedCode + ";evidence=" + validation.Reason
                });
            }
            else
            {
                outcome.Items.Add(new OrchestrationPlanItem
                {
                    Index = i,
                    ScenarioId = entry.ScenarioId,
                    Action = validation.HasDirectory ? "rerun" : "run",
                    Reason = validation.Reason
                });
            }
        }

        outcome.Message = "planned scenarios=" + plan.ScenarioCount + " skip=" + outcome.SkippedScenarios +
            " run=" + (plan.ScenarioCount - outcome.SkippedScenarios - outcome.BlockedScenarios) +
            " blocked=" + outcome.BlockedScenarios;
        return outcome;
    }

    private static ScenarioValidation ValidateScenario(
        BenchmarkOrchestrationPlan plan,
        OrchestrationScenario entry,
        string outputDirectory,
        SourceTreeSnapshot source,
        ProgressScenario? progressEntry)
    {
        ScenarioValidation result = new();
        string scenarioDir = Path.Combine(outputDirectory, entry.ScenarioId);
        if (!Directory.Exists(scenarioDir))
        {
            result.Reason = "scenario-missing";
            return result;
        }

        result.HasDirectory = true;
        string manifestPath = Path.Combine(scenarioDir, ScenarioManifestFile);
        if (!File.Exists(manifestPath))
        {
            result.Reason = "manifest-missing";
            return result;
        }

        try
        {
            string manifestText = File.ReadAllText(manifestPath);
            string manifestSha = A22Canon.Sha256(manifestText);
            if (progressEntry != null && progressEntry.ManifestSha256.Length > 0 && progressEntry.ManifestSha256 != manifestSha)
            {
                result.Reason = "progress-manifest-sha-mismatch";
                return result;
            }

            using JsonDocument manifestDoc = JsonDocument.Parse(manifestText);
            JsonElement manifest = manifestDoc.RootElement;
            RequireString(manifest, "schema", ScenarioManifestSchema, "manifest.schema");
            RequireString(manifest, "orchestratorVersion", SchemaVersion, "manifest.orchestratorVersion");
            RequireString(manifest, "planName", plan.PlanName, "manifest.planName");
            RequireString(manifest, "planManifestHash", plan.ManifestHash, "manifest.planHash");
            RequireString(manifest, "scenarioId", entry.ScenarioId, "manifest.scenarioId");
            if (GetInt(manifest, "index") != entry.Index)
            {
                return InvalidValidation(ref result, "manifest.index");
            }

            RequireString(manifest, "fixtureHash", entry.FixtureHash, "manifest.fixtureHash");
            RequireString(manifest, "sourceTreeSha256", source.Sha256, "manifest.sourceTreeSha");
            if (GetInt(manifest, "sourceFileCount") != source.FileCount)
            {
                return InvalidValidation(ref result, "manifest.sourceFileCount");
            }

            if (GetInt(manifest, "entityCount") != entry.Spec.EntityCount ||
                GetBool(manifest, "localSmoke") != !plan.IsFullP01 ||
                GetInt(manifest, "rounds") != plan.Rounds ||
                GetInt(manifest, "warmupRounds") != plan.WarmupRounds ||
                GetLong(manifest, "seed") != plan.Seed ||
                GetString(manifest, "environmentClass") != plan.EnvironmentClass ||
                GetString(manifest, "status") != "Completed")
            {
                return InvalidValidation(ref result, "manifest.config-mismatch");
            }

            string fixtureScriptSha;
            try
            {
                BenchmarkFixture fixture = BenchmarkFixture.Build(entry.Spec);
                fixtureScriptSha = fixture.ScriptSha256;
            }
            catch
            {
                return InvalidValidation(ref result, "manifest.fixture-build-failed");
            }

            RequireString(manifest, "scriptSha256", fixtureScriptSha, "manifest.scriptSha");
            string[] expectedRunIds = plan.ExpectedRunIdsForScenario(entry.Index);
            string[] manifestExpectedRunIds = GetStringArray(manifest, "expectedRunIds");
            if (!SequenceEqual(manifestExpectedRunIds, expectedRunIds))
            {
                return InvalidValidation(ref result, "manifest.expected-runs");
            }

            string[] expectedArms = PlanArmLabels(plan);
            string[] manifestArms = GetStringArray(manifest, "arms");
            if (!SequenceEqual(manifestArms, expectedArms))
            {
                return InvalidValidation(ref result, "manifest.arms");
            }

            List<RunManifestRecord> manifestRuns = ReadManifestRuns(manifest);
            List<RunManifestRecord> expectedRuns = BuildExpectedRunSequence(plan, entry.Index);
            if (manifestRuns.Count != expectedRunIds.Length || expectedRuns.Count != expectedRunIds.Length)
            {
                return InvalidValidation(ref result, "manifest.runs-count");
            }

            for (int i = 0; i < manifestRuns.Count; i++)
            {
                if (!manifestRuns[i].Equals(expectedRuns[i]))
                {
                    return InvalidValidation(ref result, "manifest.run-entry");
                }
            }

            string envFile = GetString(manifest, "environmentSamplesFile");
            if (envFile != EnvironmentSamplesFile)
            {
                return InvalidValidation(ref result, "manifest.environment-file");
            }

            string envPath = Path.Combine(scenarioDir, envFile);
            if (!File.Exists(envPath))
            {
                return InvalidValidation(ref result, "environment-samples-missing");
            }

            string envSha = A22Canon.Sha256File(envPath);
            RequireString(manifest, "environmentSamplesSha256", envSha, "manifest.environment-sha");

            List<string> requiredFiles = BuildRequiredFileList(expectedRunIds, envFile);
            Dictionary<string, string> fileHashes = ReadFileHashes(manifest);
            if (fileHashes.Count != requiredFiles.Count)
            {
                return InvalidValidation(ref result, "manifest.filehash-count");
            }

            for (int i = 0; i < requiredFiles.Count; i++)
            {
                string relative = requiredFiles[i];
                if (!fileHashes.TryGetValue(relative, out string? declaredHash) || declaredHash.Length != 64)
                {
                    return InvalidValidation(ref result, "manifest.filehash-missing:" + relative);
                }

                string fullPath = Path.Combine(scenarioDir, relative.Replace('/', Path.DirectorySeparatorChar));
                if (!File.Exists(fullPath) || A22Canon.Sha256File(fullPath) != declaredHash)
                {
                    return InvalidValidation(ref result, "file-hash-mismatch:" + relative);
                }
            }

            string sessionPath = Path.Combine(scenarioDir, "session.json");
            string sessionText = File.ReadAllText(sessionPath);
            string sessionSha = A22Canon.Sha256(sessionText);
            ValidateSession(plan, entry, source, fixtureScriptSha, expectedRunIds, sessionText);
            List<RunManifestRecord> actualRuns = ValidateReceipts(plan, entry, scenarioDir, expectedRunIds, fixtureScriptSha, source, expectedRuns);
            if (actualRuns.Count != manifestRuns.Count)
            {
                return InvalidValidation(ref result, "receipt-runs-count");
            }

            for (int i = 0; i < actualRuns.Count; i++)
            {
                if (!actualRuns[i].Equals(manifestRuns[i]))
                {
                    return InvalidValidation(ref result, "manifest.actual-runs");
                }
            }

            RecomputeReport fresh;
            try
            {
                fresh = RecomputeEngine.Recompute(scenarioDir);
            }
            catch (Exception exception)
            {
                return InvalidValidation(ref result, "recompute-rejected:" + SafeExceptionReason(exception));
            }

            if (fresh.Validation != "pass" || fresh.Hygiene != "pass" ||
                fresh.ScenarioId != entry.ScenarioId || fresh.FixtureHash != entry.FixtureHash ||
                fresh.ScriptSha256 != fixtureScriptSha || fresh.SourceTreeSha256 != source.Sha256 ||
                fresh.SessionSha256 != sessionSha ||
                (ExpectsF0F1Pair(plan) && !fresh.Comparability.F0F1Comparable) ||
                fresh.Comparability.MatchesSession != true)
            {
                return InvalidValidation(ref result, "recompute-binding-mismatch");
            }

            if (fresh.F0F1.Available != ExpectsF0F1Pair(plan))
            {
                return InvalidValidation(ref result, "recompute-f0f1-availability");
            }

            string expectedJson = fresh.ToJson() + "\n";
            string expectedText = fresh.ToText();
            string storedJson = File.ReadAllText(Path.Combine(scenarioDir, "recomputed.json"));
            string storedText = File.ReadAllText(Path.Combine(scenarioDir, "recomputed.txt"));
            string expectedSidecar = A22Canon.Sha256(expectedJson) + "  recomputed.json\n" + A22Canon.Sha256(expectedText) + "  recomputed.txt\n";
            string storedSidecar = File.ReadAllText(Path.Combine(scenarioDir, "recomputed.sha256"));
            if (storedJson != expectedJson)
            {
                return InvalidValidation(ref result, "recomputed-json-mismatch");
            }

            if (storedText != expectedText)
            {
                return InvalidValidation(ref result, "recomputed-txt-mismatch");
            }

            if (storedSidecar != expectedSidecar)
            {
                return InvalidValidation(ref result, "recomputed-sidecar-mismatch");
            }

            ScenarioTimings timings = ReadScenarioTimings(manifest);
            if (progressEntry != null)
            {
                if (progressEntry.Completed && (progressEntry.RecomputedJsonSha256 != A22Canon.Sha256(storedJson) ||
                    progressEntry.RecomputedSha256FileHash != A22Canon.Sha256(storedSidecar) ||
                    progressEntry.EnvironmentSamplesSha256 != envSha ||
                    progressEntry.TraceAlgorithmMs != timings.TraceAlgorithmMs ||
                    progressEntry.FirstFrameMs != timings.BuildFirstFrameMs ||
                    progressEntry.VerificationSeconds != timings.VerificationSeconds ||
                    progressEntry.EnvironmentSamplingOverheadMs != timings.EnvironmentSamplingOverheadMs ||
                    progressEntry.ElapsedSeconds != timings.TotalScenarioWallSeconds))
                {
                    return InvalidValidation(ref result, "progress-evidence-mismatch");
                }

                if (progressEntry.SessionSha256.Length > 0 && progressEntry.SessionSha256 != sessionSha)
                {
                    return InvalidValidation(ref result, "progress-session-sha-mismatch");
                }

                if (progressEntry.RunManifest.Count > 0 && !RunListsEqual(progressEntry.RunManifest, actualRuns))
                {
                    return InvalidValidation(ref result, "progress-runmanifest-mismatch");
                }
            }

            result.IsValid = true;
            result.HasDirectory = true;
            result.Reason = "validated";
            result.ManifestSha256 = manifestSha;
            result.SessionSha256 = sessionSha;
            result.RecomputedJsonSha256 = A22Canon.Sha256(storedJson);
            result.RecomputedSidecarSha256 = A22Canon.Sha256(storedSidecar);
            result.EnvironmentSamplesSha256 = envSha;
            result.Timings = timings;
            result.RunManifest = actualRuns;
            return result;
        }
        catch (InvalidDataException exception)
        {
            return InvalidValidation(ref result, "invalid-json:" + SafeReason(exception.Message));
        }
        catch (Exception exception)
        {
            return InvalidValidation(ref result, "invalid-evidence:" + SafeReason(exception.GetType().Name));
        }
    }

    private static ScenarioValidation InvalidValidation(ref ScenarioValidation result, string reason)
    {
        result.IsValid = false;
        result.Reason = reason;
        return result;
    }

    private static void ValidateSession(
        BenchmarkOrchestrationPlan plan,
        OrchestrationScenario entry,
        SourceTreeSnapshot source,
        string scriptSha,
        string[] expectedRunIds,
        string sessionText)
    {
        using JsonDocument doc = JsonDocument.Parse(sessionText);
        JsonElement session = doc.RootElement;
        RequireString(session, "schema", "A22-Session-v2", "session.schema");
        RequireString(session, "taskId", "A22", "session.taskId");
        RequireString(session, "scenarioId", entry.ScenarioId, "session.scenarioId");
        RequireString(session, "fixtureHash", entry.FixtureHash, "session.fixtureHash");
        RequireString(session, "scriptSha256", scriptSha, "session.scriptSha");
        RequireString(session, "sourceTreeSha256", source.Sha256, "session.sourceTreeSha");
        RequireString(session, "status", "CompletedLocal", "session.status");
        if (GetInt(session, "sourceFileCount") != source.FileCount ||
            GetInt(session, "entityCount") != entry.Spec.EntityCount ||
            GetBool(session, "localSmoke") != !plan.IsFullP01 ||
            GetBool(session, "p01Eligible") != plan.IsFullP01 ||
            GetLong(session, "seed") != plan.Seed ||
            GetInt(session, "rounds") != plan.Rounds ||
            GetInt(session, "warmupRounds") != plan.WarmupRounds ||
            GetBool(session, "f0f1Comparable") != ExpectsF0F1Pair(plan))
        {
            throw new InvalidDataException("session-config-mismatch");
        }

        string[] expectedArms = PlanArmLabels(plan);
        if (!SequenceEqual(GetStringArray(session, "armsRequested"), expectedArms) ||
            !SequenceEqual(GetStringArray(session, "armsExecuted"), expectedArms))
        {
            throw new InvalidDataException("session-arms-mismatch");
        }

        if (!session.TryGetProperty("runs", out JsonElement runs) || runs.ValueKind != JsonValueKind.Array)
        {
            throw new InvalidDataException("session-runs-missing");
        }

        int index = 0;
        foreach (JsonElement run in runs.EnumerateArray())
        {
            if (index >= expectedRunIds.Length)
            {
                throw new InvalidDataException("session-runs-extra");
            }

            string runId = GetString(run, "runId");
            if (runId != expectedRunIds[index] || GetString(run, "dir") != runId)
            {
                throw new InvalidDataException("session-run-order");
            }

            index++;
        }

        if (index != expectedRunIds.Length)
        {
            throw new InvalidDataException("session-runs-count");
        }
    }

    private static List<RunManifestRecord> BuildExpectedRunSequence(BenchmarkOrchestrationPlan plan, int scenarioIndex)
    {
        List<RunManifestRecord> list = new();
        for (int w = 0; w < plan.WarmupRounds; w++)
        {
            for (int a = 0; a < plan.Arms.Count; a++)
            {
                BenchmarkArmSpec spec = BenchmarkArmCatalog.Get(plan.Arms[a]);
                list.Add(new RunManifestRecord
                {
                    RunId = "warmup-" + w + "-" + spec.Label,
                    Arm = spec.Label,
                    Warmup = true,
                    Round = w,
                    ProviderKind = spec.RequestedProvider.ToString(),
                    ProviderId = spec.ExpectedProviderId
                });
            }
        }

        for (int r = 0; r < plan.Rounds; r++)
        {
            BenchmarkArmId[] order = SessionOrder.RoundOrder(plan.ArmsArray(), r);
            for (int a = 0; a < order.Length; a++)
            {
                BenchmarkArmSpec spec = BenchmarkArmCatalog.Get(order[a]);
                list.Add(new RunManifestRecord
                {
                    RunId = "round-" + r + "-" + spec.Label,
                    Arm = spec.Label,
                    Warmup = false,
                    Round = r,
                    ProviderKind = spec.RequestedProvider.ToString(),
                    ProviderId = spec.ExpectedProviderId
                });
            }
        }

        return list;
    }

    private static List<RunManifestRecord> ValidateReceipts(
        BenchmarkOrchestrationPlan plan,
        OrchestrationScenario entry,
        string scenarioDir,
        string[] expectedRunIds,
        string scriptSha,
        SourceTreeSnapshot source,
        List<RunManifestRecord> expectedRuns)
    {
        List<RunManifestRecord> runs = new();
        for (int i = 0; i < expectedRunIds.Length; i++)
        {
            string runId = expectedRunIds[i];
            string receiptText = File.ReadAllText(Path.Combine(scenarioDir, runId, "receipt.json"));
            using JsonDocument doc = JsonDocument.Parse(receiptText);
            JsonElement receipt = doc.RootElement;
            RequireString(receipt, "schema", "A22-Receipt-v2", "receipt.schema");
            RequireString(receipt, "taskId", "A22", "receipt.taskId");
            RequireString(receipt, "runId", runId, "receipt.runId");
            RequireString(receipt, "scenarioId", entry.ScenarioId, "receipt.scenarioId");
            RequireString(receipt, "fixtureHash", entry.FixtureHash, "receipt.fixtureHash");
            RequireString(receipt, "scriptSha256", scriptSha, "receipt.scriptSha");
            RequireString(receipt, "sourceTreeSha256", source.Sha256, "receipt.sourceTreeSha");
            if (GetInt(receipt, "exitCode") != 0 || GetString(receipt, "firstDifference").Length != 0)
            {
                throw new InvalidDataException("receipt-run-failed:" + runId);
            }

            RunManifestRecord expectedRun = expectedRuns[i];
            string arm = GetString(receipt, "arm");
            bool warmup = GetBool(receipt, "warmup");
            int round = GetInt(receipt, "round");
            if (arm != expectedRun.Arm || warmup != expectedRun.Warmup || round != expectedRun.Round)
            {
                throw new InvalidDataException("receipt-run-meta:" + runId);
            }

            BenchmarkArmSpec armSpec = RequireArmSpec(arm, runId);
            bool expectedPrediction = armSpec.PredictionEnabled;
            if (GetBool(receipt, "predictionEnabled") != expectedPrediction ||
                GetBool(receipt, "appliedPredictionEnabled") != expectedPrediction ||
                !GetBool(receipt, "predictionOptionAvailable") ||
                !GetBool(receipt, "providerExpected") || GetBool(receipt, "providerSwitched") ||
                GetString(receipt, "requestedProvider") != armSpec.RequestedProvider.ToString() ||
                GetString(receipt, "actualProviderKind") != armSpec.RequestedProvider.ToString() ||
                GetString(receipt, "actualProviderId") != armSpec.ExpectedProviderId ||
                GetString(receipt, "traceFile") != "trace.jsonl" || GetString(receipt, "runLogFile") != "run.log")
            {
                throw new InvalidDataException("receipt-arm-mismatch:" + runId);
            }

            string traceText = File.ReadAllText(Path.Combine(scenarioDir, runId, "trace.jsonl"));
            if (GetString(receipt, "traceSha256") != A22Canon.Sha256(traceText))
            {
                throw new InvalidDataException("receipt-trace-sha:" + runId);
            }

            if (GetInt(receipt, "frames") != BenchmarkFixtureCatalog.P01FrameCount && plan.IsFullP01)
            {
                throw new InvalidDataException("receipt-frame-count:" + runId);
            }

            RunManifestRecord record = new()
            {
                RunId = runId,
                Arm = arm,
                Warmup = warmup,
                Round = round,
                ProviderKind = GetString(receipt, "actualProviderKind"),
                ProviderId = GetString(receipt, "actualProviderId")
            };
            runs.Add(record);
        }

        if (runs.Count != plan.RunsPerScenario)
        {
            throw new InvalidDataException("receipt-total-runs");
        }

        return runs;
    }

    private static ScenarioExecutionResult ExecuteScenario(
        BenchmarkOrchestrationPlan plan,
        OrchestrationScenario entry,
        string outputDirectory,
        string scenarioDir,
        SourceTreeSnapshot source,
        string auditPath)
    {
        string startedAt = DateTime.UtcNow.ToString("o", CultureInfo.InvariantCulture);
        long totalStart = Stopwatch.GetTimestamp();
        long fixtureStart = Stopwatch.GetTimestamp();
        BenchmarkFixture fixture = BenchmarkFixture.Build(entry.Spec);
        double fixtureSeconds = Seconds(Stopwatch.GetTimestamp() - fixtureStart);
        Directory.CreateDirectory(scenarioDir);
        string envPath = Path.Combine(scenarioDir, EnvironmentSamplesFile);
        BenchmarkEnvironmentSampler sampler = new(entry.ScenarioId, envPath, plan.EnvironmentSampleIntervalMs);
        string[] expectedRunIds = plan.ExpectedRunIdsForScenario(entry.Index);
        double sessionWallSeconds = 0;
        double verificationSeconds = 0;
        try
        {
            long sessionStart = Stopwatch.GetTimestamp();
            sampler.Start();
            try
            {
                SessionDocument document = BenchmarkSessionRunner.Run(
                    fixture,
                    plan.ArmsArray(),
                    plan.Rounds,
                    plan.WarmupRounds,
                    plan.Seed,
                    scenarioDir,
                    source,
                    !plan.IsFullP01,
                    plan.IsFullP01,
                    boundary =>
                    {
                        if (boundary.Phase == "before")
                        {
                            sampler.BeforeRun(boundary.RunId, boundary.Arm, boundary.Warmup, boundary.Round);
                        }
                        else
                        {
                            sampler.AfterRun(boundary.RunId, boundary.Arm, boundary.Warmup, boundary.Round);
                        }
                    });
                if (document.Status != "CompletedLocal" ||
                    (ExpectsF0F1Pair(plan) && !document.F0F1Comparable))
                {
                    throw new InvalidDataException("session-status:" + document.Status);
                }
            }
            finally
            {
                sampler.Stop();
            }

            sessionWallSeconds = Seconds(Stopwatch.GetTimestamp() - sessionStart);
            double samplingOverheadMs = sampler.TotalSamplingOverheadMs;
            string environmentSamplesSha = A22Canon.Sha256File(envPath);
            TraceTiming traceTiming = ReadTraceTimings(scenarioDir, expectedRunIds);

            long verificationStart = Stopwatch.GetTimestamp();
            RecomputeReport recomputed = RecomputeEngine.Recompute(scenarioDir);
            RecomputeEngine.WriteReportFiles(scenarioDir, recomputed);
            List<RunManifestRecord> actualRuns = ReadActualRunsFromReceipts(scenarioDir, expectedRunIds);
            double totalScenarioWallSeconds = Seconds(Stopwatch.GetTimestamp() - totalStart);
            ScenarioTimings timings = new()
            {
                FixturePreparationSeconds = fixtureSeconds,
                TraceAlgorithmMs = traceTiming.TotalMs,
                BuildFirstFrameMs = traceTiming.FirstFrameMs,
                MeasurementWarmupMs = traceTiming.WarmupNonFirstMs,
                MeasurementFormalMs = traceTiming.FormalNonFirstMs,
                SessionWallSeconds = sessionWallSeconds,
                VerificationSeconds = 0,
                EnvironmentSamplingOverheadMs = samplingOverheadMs,
                TotalScenarioWallSeconds = totalScenarioWallSeconds,
                OrchestrationOutsideTraceSeconds = Math.Max(0, totalScenarioWallSeconds - traceTiming.TotalMs / 1000.0)
            };
            Dictionary<string, string> fileHashes = ComputeFileHashes(scenarioDir, expectedRunIds, EnvironmentSamplesFile);
            string manifestText = BuildScenarioManifest(
                plan,
                entry,
                source,
                fixture.ScriptSha256,
                expectedRunIds,
                actualRuns,
                environmentSamplesSha,
                timings,
                fileHashes);
            WriteAtomic(Path.Combine(scenarioDir, ScenarioManifestFile), manifestText);
            verificationSeconds = Seconds(Stopwatch.GetTimestamp() - verificationStart);
            timings.VerificationSeconds = verificationSeconds;
            // Rewrite manifest with measured verification seconds before final validation signs it.
            manifestText = BuildScenarioManifest(
                plan,
                entry,
                source,
                fixture.ScriptSha256,
                expectedRunIds,
                actualRuns,
                environmentSamplesSha,
                timings,
                fileHashes);
            WriteAtomic(Path.Combine(scenarioDir, ScenarioManifestFile), manifestText);
            string endedAt = DateTime.UtcNow.ToString("o", CultureInfo.InvariantCulture);
            return new ScenarioExecutionResult
            {
                StartedAtUtc = startedAt,
                EndedAtUtc = endedAt,
                TotalScenarioWallSeconds = timings.TotalScenarioWallSeconds,
                QuarantineDirForRerun = false
            };
        }
        finally
        {
            sampler.Dispose();
            if (File.Exists(Path.Combine(scenarioDir, ScenarioManifestFile)))
            {
                // 成功路径已写 manifest；失败路径仍由上层隔离。
            }
        }
    }

    private static Dictionary<string, string> ComputeFileHashes(string scenarioDir, string[] runIds, string envFile)
    {
        List<string> required = BuildRequiredFileList(runIds, envFile);
        Dictionary<string, string> hashes = new(StringComparer.Ordinal);
        for (int i = 0; i < required.Count; i++)
        {
            string rel = required[i];
            string full = Path.Combine(scenarioDir, rel.Replace('/', Path.DirectorySeparatorChar));
            hashes[rel] = A22Canon.Sha256File(full);
        }

        return hashes;
    }

    private static List<string> BuildRequiredFileList(string[] runIds, string envFile)
    {
        List<string> list = new() { "session.json" };
        for (int i = 0; i < runIds.Length; i++)
        {
            list.Add(runIds[i] + "/receipt.json");
            list.Add(runIds[i] + "/trace.jsonl");
            list.Add(runIds[i] + "/run.log");
        }

        list.Add("recomputed.json");
        list.Add("recomputed.txt");
        list.Add("recomputed.sha256");
        list.Add(envFile);
        list.Sort(StringComparer.Ordinal);
        return list;
    }

    private static string BuildScenarioManifest(
        BenchmarkOrchestrationPlan plan,
        OrchestrationScenario entry,
        SourceTreeSnapshot source,
        string scriptSha,
        string[] expectedRunIds,
        List<RunManifestRecord> actualRuns,
        string environmentSamplesSha,
        ScenarioTimings timings,
        Dictionary<string, string> fileHashes)
    {
        StringBuilder b = new();
        b.Append("{\"schema\":");
        A22Canon.AppendQuoted(b, ScenarioManifestSchema);
        b.Append(",\"orchestratorVersion\":");
        A22Canon.AppendQuoted(b, SchemaVersion);
        b.Append(",\"planName\":");
        A22Canon.AppendQuoted(b, plan.PlanName);
        b.Append(",\"planManifestHash\":");
        A22Canon.AppendQuoted(b, plan.ManifestHash);
        b.Append(",\"scenarioId\":");
        A22Canon.AppendQuoted(b, entry.ScenarioId);
        b.Append(",\"index\":").Append(entry.Index.ToString(CultureInfo.InvariantCulture));
        b.Append(",\"fixtureHash\":");
        A22Canon.AppendQuoted(b, entry.FixtureHash);
        b.Append(",\"scriptSha256\":");
        A22Canon.AppendQuoted(b, scriptSha);
        b.Append(",\"sourceTreeSha256\":");
        A22Canon.AppendQuoted(b, source.Sha256);
        b.Append(",\"sourceFileCount\":").Append(source.FileCount.ToString(CultureInfo.InvariantCulture));
        b.Append(",\"entityCount\":").Append(entry.Spec.EntityCount.ToString(CultureInfo.InvariantCulture));
        b.Append(",\"localSmoke\":").Append(plan.IsFullP01 ? "false" : "true");
        b.Append(",\"arms\":[");
        string[] arms = PlanArmLabels(plan);
        for (int i = 0; i < arms.Length; i++)
        {
            if (i > 0)
            {
                b.Append(',');
            }
            A22Canon.AppendQuoted(b, arms[i]);
        }

        b.Append("],\"rounds\":").Append(plan.Rounds.ToString(CultureInfo.InvariantCulture));
        b.Append(",\"warmupRounds\":").Append(plan.WarmupRounds.ToString(CultureInfo.InvariantCulture));
        b.Append(",\"seed\":").Append(plan.Seed.ToString(CultureInfo.InvariantCulture));
        b.Append(",\"environmentClass\":");
        A22Canon.AppendQuoted(b, plan.EnvironmentClass);
        b.Append(",\"environmentSamplesFile\":");
        A22Canon.AppendQuoted(b, EnvironmentSamplesFile);
        b.Append(",\"environmentSamplesSha256\":");
        A22Canon.AppendQuoted(b, environmentSamplesSha);
        b.Append(",\"status\":\"Completed\",\"expectedRunIds\":[");
        for (int i = 0; i < expectedRunIds.Length; i++)
        {
            if (i > 0)
            {
                b.Append(',');
            }
            A22Canon.AppendQuoted(b, expectedRunIds[i]);
        }

        b.Append("],\"runs\":[");
        for (int i = 0; i < actualRuns.Count; i++)
        {
            if (i > 0)
            {
                b.Append(',');
            }
            AppendRunRecord(b, actualRuns[i]);
        }

        b.Append("],\"timings\":");
        AppendTimings(b, timings);
        b.Append(",\"fileHashes\":{");
        List<string> files = new(fileHashes.Keys);
        files.Sort(StringComparer.Ordinal);
        for (int i = 0; i < files.Count; i++)
        {
            if (i > 0)
            {
                b.Append(',');
            }
            A22Canon.AppendQuoted(b, files[i]);
            b.Append(':');
            A22Canon.AppendQuoted(b, fileHashes[files[i]]);
        }

        b.Append("},\"measurementPolicy\":\"trace frame timings are algorithm-only including First frame; verification, logging, manifest hashing and environment sampling are reported separately and excluded from frame timings\"");
        b.Append(",\"completedAtUtc\":");
        A22Canon.AppendQuoted(b, DateTime.UtcNow.ToString("o", CultureInfo.InvariantCulture));
        b.Append("}");
        return b.ToString();
    }

    private static void AppendRunRecord(StringBuilder b, RunManifestRecord run)
    {
        b.Append("{\"runId\":");
        A22Canon.AppendQuoted(b, run.RunId);
        b.Append(",\"arm\":");
        A22Canon.AppendQuoted(b, run.Arm);
        b.Append(",\"warmup\":").Append(run.Warmup ? "true" : "false");
        b.Append(",\"round\":").Append(run.Round.ToString(CultureInfo.InvariantCulture));
        b.Append(",\"providerKind\":");
        A22Canon.AppendQuoted(b, run.ProviderKind);
        b.Append(",\"providerId\":");
        A22Canon.AppendQuoted(b, run.ProviderId);
        b.Append('}');
    }

    private static void AppendTimings(StringBuilder b, ScenarioTimings timings)
    {
        b.Append("{\"fixturePreparationSeconds\":").Append(A22Canon.D(timings.FixturePreparationSeconds));
        b.Append(",\"traceAlgorithmMs\":").Append(A22Canon.D(timings.TraceAlgorithmMs));
        b.Append(",\"buildFirstFrameMs\":").Append(A22Canon.D(timings.BuildFirstFrameMs));
        b.Append(",\"measurementWarmupMs\":").Append(A22Canon.D(timings.MeasurementWarmupMs));
        b.Append(",\"measurementFormalMs\":").Append(A22Canon.D(timings.MeasurementFormalMs));
        b.Append(",\"sessionWallSeconds\":").Append(A22Canon.D(timings.SessionWallSeconds));
        b.Append(",\"verificationSeconds\":").Append(A22Canon.D(timings.VerificationSeconds));
        b.Append(",\"environmentSamplingOverheadMs\":").Append(A22Canon.D(timings.EnvironmentSamplingOverheadMs));
        b.Append(",\"totalScenarioWallSeconds\":").Append(A22Canon.D(timings.TotalScenarioWallSeconds));
        b.Append(",\"orchestrationOutsideTraceSeconds\":").Append(A22Canon.D(timings.OrchestrationOutsideTraceSeconds));
        b.Append('}');
    }

    private static List<RunManifestRecord> ReadActualRunsFromReceipts(string scenarioDir, string[] expectedRunIds)
    {
        List<RunManifestRecord> list = new();
        for (int i = 0; i < expectedRunIds.Length; i++)
        {
            string runId = expectedRunIds[i];
            using JsonDocument doc = JsonDocument.Parse(File.ReadAllText(Path.Combine(scenarioDir, runId, "receipt.json")));
            JsonElement receipt = doc.RootElement;
            list.Add(new RunManifestRecord
            {
                RunId = runId,
                Arm = GetString(receipt, "arm"),
                Warmup = GetBool(receipt, "warmup"),
                Round = GetInt(receipt, "round"),
                ProviderKind = GetString(receipt, "actualProviderKind"),
                ProviderId = GetString(receipt, "actualProviderId")
            });
        }

        return list;
    }

    private static List<RunManifestRecord> ReadManifestRuns(JsonElement manifest)
    {
        if (!manifest.TryGetProperty("runs", out JsonElement runs) || runs.ValueKind != JsonValueKind.Array)
        {
            throw new InvalidDataException("manifest.runs-missing");
        }

        List<RunManifestRecord> list = new();
        foreach (JsonElement run in runs.EnumerateArray())
        {
            list.Add(new RunManifestRecord
            {
                RunId = GetString(run, "runId"),
                Arm = GetString(run, "arm"),
                Warmup = GetBool(run, "warmup"),
                Round = GetInt(run, "round"),
                ProviderKind = GetString(run, "providerKind"),
                ProviderId = GetString(run, "providerId")
            });
        }

        return list;
    }

    private static Dictionary<string, string> ReadFileHashes(JsonElement manifest)
    {
        if (!manifest.TryGetProperty("fileHashes", out JsonElement hashes) || hashes.ValueKind != JsonValueKind.Object)
        {
            throw new InvalidDataException("manifest.fileHashes-missing");
        }

        Dictionary<string, string> map = new(StringComparer.Ordinal);
        foreach (JsonProperty property in hashes.EnumerateObject())
        {
            if (property.Value.ValueKind != JsonValueKind.String)
            {
                throw new InvalidDataException("manifest.fileHash-value");
            }

            map[property.Name] = property.Value.GetString() ?? "";
        }

        return map;
    }

    private static ScenarioTimings ReadScenarioTimings(JsonElement manifest)
    {
        if (!manifest.TryGetProperty("timings", out JsonElement timings) || timings.ValueKind != JsonValueKind.Object)
        {
            throw new InvalidDataException("manifest.timings-missing");
        }

        ScenarioTimings result = new()
        {
            FixturePreparationSeconds = RequireNonNegativeDouble(timings, "fixturePreparationSeconds"),
            TraceAlgorithmMs = RequireNonNegativeDouble(timings, "traceAlgorithmMs"),
            BuildFirstFrameMs = RequireNonNegativeDouble(timings, "buildFirstFrameMs"),
            MeasurementWarmupMs = RequireNonNegativeDouble(timings, "measurementWarmupMs"),
            MeasurementFormalMs = RequireNonNegativeDouble(timings, "measurementFormalMs"),
            SessionWallSeconds = RequireNonNegativeDouble(timings, "sessionWallSeconds"),
            VerificationSeconds = RequireNonNegativeDouble(timings, "verificationSeconds"),
            EnvironmentSamplingOverheadMs = RequireNonNegativeDouble(timings, "environmentSamplingOverheadMs"),
            TotalScenarioWallSeconds = RequireNonNegativeDouble(timings, "totalScenarioWallSeconds"),
            OrchestrationOutsideTraceSeconds = RequireNonNegativeDouble(timings, "orchestrationOutsideTraceSeconds")
        };
        return result;
    }

    private static TraceTiming ReadTraceTimings(string scenarioDir, string[] expectedRunIds)
    {
        TraceTiming timing = new();
        long frequency = 0;
        for (int i = 0; i < expectedRunIds.Length; i++)
        {
            string runDir = Path.Combine(scenarioDir, expectedRunIds[i]);
            using JsonDocument receiptDoc = JsonDocument.Parse(File.ReadAllText(Path.Combine(runDir, "receipt.json")));
            JsonElement receipt = receiptDoc.RootElement;
            long runFrequency = GetLong(receipt, "stopwatchFrequency");
            if (frequency == 0)
            {
                frequency = runFrequency;
            }
            else if (frequency != runFrequency)
            {
                throw new InvalidDataException("trace-frequency-mismatch");
            }

            bool warmup = GetBool(receipt, "warmup");
            string[] lines = File.ReadAllLines(Path.Combine(runDir, "trace.jsonl"));
            for (int l = 0; l < lines.Length; l++)
            {
                if (lines[l].Length == 0)
                {
                    continue;
                }

                using JsonDocument frameDoc = JsonDocument.Parse(lines[l]);
                JsonElement frame = frameDoc.RootElement;
                long durationTicks = frame.GetProperty("durationTicks").GetInt64();
                double ms = durationTicks * 1000.0 / frequency;
                string segment = frame.GetProperty("segment").GetString() ?? "";
                timing.TotalMs += ms;
                if (segment == "First")
                {
                    timing.FirstFrameMs += ms;
                }
                else if (warmup)
                {
                    timing.WarmupNonFirstMs += ms;
                }
                else
                {
                    timing.FormalNonFirstMs += ms;
                }
            }
        }

        return timing;
    }

    private static bool ApplyValidatedToProgress(BenchmarkOrchestrationPlan plan, ProgressScenario pEntry, ScenarioValidation validation)
    {
        bool changed = false;
        if (pEntry.ManifestSha256 != validation.ManifestSha256)
        {
            pEntry.ManifestSha256 = validation.ManifestSha256;
            changed = true;
        }

        if (pEntry.SessionSha256 != validation.SessionSha256)
        {
            pEntry.SessionSha256 = validation.SessionSha256;
            changed = true;
        }

        if (pEntry.RecomputedJsonSha256 != validation.RecomputedJsonSha256)
        {
            pEntry.RecomputedJsonSha256 = validation.RecomputedJsonSha256;
            changed = true;
        }

        if (pEntry.RecomputedSha256FileHash != validation.RecomputedSidecarSha256)
        {
            pEntry.RecomputedSha256FileHash = validation.RecomputedSidecarSha256;
            changed = true;
        }

        if (pEntry.EnvironmentSamplesSha256 != validation.EnvironmentSamplesSha256)
        {
            pEntry.EnvironmentSamplesSha256 = validation.EnvironmentSamplesSha256;
            changed = true;
        }

        if (pEntry.Status != "Completed" || !pEntry.Completed || !pEntry.Validated)
        {
            pEntry.Status = "Completed";
            pEntry.Completed = true;
            pEntry.Validated = true;
            changed = true;
        }

        if (pEntry.EnvironmentSamplesFile.Length == 0)
        {
            pEntry.EnvironmentSamplesFile = pEntry.ScenarioId + "/" + EnvironmentSamplesFile;
            changed = true;
        }

        if (!RunListsEqual(pEntry.RunManifest, validation.RunManifest))
        {
            pEntry.RunManifest = CloneRuns(validation.RunManifest);
            changed = true;
        }

        if (pEntry.TraceAlgorithmMs != validation.Timings.TraceAlgorithmMs ||
            pEntry.FirstFrameMs != validation.Timings.BuildFirstFrameMs ||
            pEntry.VerificationSeconds != validation.Timings.VerificationSeconds ||
            pEntry.EnvironmentSamplingOverheadMs != validation.Timings.EnvironmentSamplingOverheadMs ||
            pEntry.ElapsedSeconds != validation.Timings.TotalScenarioWallSeconds ||
            pEntry.StartedAtUtc.Length == 0 || pEntry.EndedAtUtc.Length == 0)
        {
            pEntry.TraceAlgorithmMs = validation.Timings.TraceAlgorithmMs;
            pEntry.FirstFrameMs = validation.Timings.BuildFirstFrameMs;
            pEntry.VerificationSeconds = validation.Timings.VerificationSeconds;
            pEntry.EnvironmentSamplingOverheadMs = validation.Timings.EnvironmentSamplingOverheadMs;
            pEntry.ElapsedSeconds = validation.Timings.TotalScenarioWallSeconds;
            if (pEntry.StartedAtUtc.Length == 0 || pEntry.EndedAtUtc.Length == 0)
            {
                pEntry.StartedAtUtc = pEntry.StartedAtUtc.Length > 0 ? pEntry.StartedAtUtc : "unknown";
                pEntry.EndedAtUtc = pEntry.EndedAtUtc.Length > 0 ? pEntry.EndedAtUtc : "unknown";
            }

            changed = true;
        }

        if (pEntry.Directory.Length == 0)
        {
            pEntry.Directory = pEntry.ScenarioId;
            changed = true;
        }

        if (pEntry.ManifestFile.Length == 0)
        {
            pEntry.ManifestFile = pEntry.ScenarioId + "/" + ScenarioManifestFile;
            changed = true;
        }

        if (pEntry.ValidationDetail != "validated")
        {
            pEntry.ValidationDetail = "validated";
            changed = true;
        }

        pEntry.Validated = true;
        return changed || pEntry.Changed;
    }

    private static void PopulateAggregates(ProgressState progress)
    {
        progress.CompletedScenarios.Clear();
        progress.EnvironmentSampleFiles.Clear();
        progress.AllRuns.Clear();
        progress.TotalTraceAlgorithmMs = 0;
        progress.TotalFirstFrameMs = 0;
        progress.TotalVerificationSeconds = 0;
        progress.TotalEnvironmentSamplingOverheadMs = 0;
        progress.TotalScenarioWallSeconds = 0;
        for (int i = 0; i < progress.Scenarios.Count; i++)
        {
            ProgressScenario s = progress.Scenarios[i];
            if (!s.Completed)
            {
                continue;
            }

            progress.CompletedScenarios.Add(s.ScenarioId);
            if (s.EnvironmentSamplesFile.Length > 0)
            {
                progress.EnvironmentSampleFiles.Add(s.EnvironmentSamplesFile);
            }

            for (int r = 0; r < s.RunManifest.Count; r++)
            {
                progress.AllRuns.Add(s.RunManifest[r]);
            }

            progress.TotalTraceAlgorithmMs += s.TraceAlgorithmMs;
            progress.TotalFirstFrameMs += s.FirstFrameMs;
            progress.TotalVerificationSeconds += s.VerificationSeconds;
            progress.TotalEnvironmentSamplingOverheadMs += s.EnvironmentSamplingOverheadMs;
            progress.TotalScenarioWallSeconds += s.ElapsedSeconds;
        }

        progress.TotalRunCount = progress.AllRuns.Count;
    }

    private static string QuarantineScenario(string outputDirectory, string scenarioId)
    {
        string root = Path.Combine(outputDirectory, QuarantineDirectory);
        Directory.CreateDirectory(root);
        string baseName = scenarioId + "-" + DateTime.UtcNow.ToString("yyyyMMddTHHmmssfffZ", CultureInfo.InvariantCulture);
        string target = Path.Combine(root, baseName);
        int suffix = 1;
        while (Directory.Exists(target))
        {
            target = Path.Combine(root, baseName + "-" + suffix.ToString(CultureInfo.InvariantCulture));
            suffix++;
        }

        Directory.Move(Path.Combine(outputDirectory, scenarioId), target);
        return QuarantineDirectory + "/" + Path.GetFileName(target);
    }

    private static ProgressState? LoadProgressIfPresent(
        BenchmarkOrchestrationPlan plan,
        string outputDirectory,
        SourceTreeSnapshot source,
        out string error)
    {
        error = "";
        string progressPath = Path.Combine(outputDirectory, ProgressFile);
        string planPath = Path.Combine(outputDirectory, PlanManifestFile);
        if (File.Exists(planPath))
        {
            string planText = File.ReadAllText(planPath);
            if (planText != plan.PlanManifestFileText)
            {
                error = "plan-manifest-mismatch";
                return null;
            }
        }

        if (!File.Exists(progressPath))
        {
            return null;
        }

        if (!File.Exists(planPath))
        {
            error = "plan-manifest-missing";
            return null;
        }

        try
        {
            string text = File.ReadAllText(progressPath);
            using JsonDocument doc = JsonDocument.Parse(text);
            JsonElement root = doc.RootElement;
            RequireString(root, "schema", ProgressSchema, "progress.schema");
            RequireString(root, "taskId", "A22", "progress.taskId");
            RequireString(root, "planName", plan.PlanName, "progress.planName");
            RequireString(root, "planManifestHash", plan.ManifestHash, "progress.planHash");
            RequireString(root, "planManifestFileSha256", plan.PlanManifestFileSha256, "progress.planFileSha");
            RequireString(root, "sourceTreeSha256", source.Sha256, "progress.sourceSha");
            if (GetInt(root, "sourceFileCount") != source.FileCount ||
                GetString(root, "environmentClass") != plan.EnvironmentClass ||
                GetInt(root, "rounds") != plan.Rounds ||
                GetInt(root, "warmupRounds") != plan.WarmupRounds ||
                GetLong(root, "seed") != plan.Seed ||
                GetInt(root, "scenarioCount") != plan.ScenarioCount ||
                GetInt(root, "runsPerScenario") != plan.RunsPerScenario ||
                GetInt(root, "totalRuns") != plan.TotalRuns)
            {
                error = "progress-config-mismatch";
                return null;
            }

            string status = GetString(root, "status");
            if (status != "Running" && status != "Completed" && status != "Failed")
            {
                error = "progress-status-invalid";
                return null;
            }

            if (!root.TryGetProperty("scenarios", out JsonElement scenarios) || scenarios.ValueKind != JsonValueKind.Array)
            {
                error = "progress-scenarios-missing";
                return null;
            }

            ProgressState state = new()
            {
                Schema = ProgressSchema,
                TaskId = "A22",
                PlanName = plan.PlanName,
                PlanManifestHash = plan.ManifestHash,
                PlanManifestFileSha256 = plan.PlanManifestFileSha256,
                SourceTreeSha256 = source.Sha256,
                SourceFileCount = source.FileCount,
                EnvironmentClass = plan.EnvironmentClass,
                StartedAtUtc = GetString(root, "startedAtUtc"),
                EndedAtUtc = GetString(root, "endedAtUtc"),
                ElapsedSeconds = GetDouble(root, "elapsedSeconds"),
                Status = status,
                CurrentScenario = GetString(root, "currentScenario"),
                NextScenario = GetString(root, "nextScenario"),
                LastValidationSummary = GetString(root, "lastValidationSummary"),
                Rounds = plan.Rounds,
                WarmupRounds = plan.WarmupRounds,
                Seed = plan.Seed,
                RunsPerScenario = plan.RunsPerScenario,
                TotalRuns = plan.TotalRuns
            };
            int index = 0;
            foreach (JsonElement item in scenarios.EnumerateArray())
            {
                if (index >= plan.ScenarioCount)
                {
                    error = "progress-scenario-extra";
                    return null;
                }

                OrchestrationScenario expected = plan.GetScenario(index);
                string scenarioId = GetString(item, "scenarioId");
                if (GetInt(item, "index") != index || scenarioId != expected.ScenarioId ||
                    GetString(item, "fixtureHash") != expected.FixtureHash)
                {
                    error = "progress-scenario-mismatch";
                    return null;
                }

                string scenarioStatus = GetString(item, "status");
                if (scenarioStatus != "Pending" && scenarioStatus != "Completed" && scenarioStatus != "Failed")
                {
                    error = "progress-scenario-status-invalid";
                    return null;
                }

                ProgressScenario ps = new()
                {
                    Index = index,
                    ScenarioId = scenarioId,
                    FixtureHash = expected.FixtureHash,
                    Status = scenarioStatus,
                    Completed = GetBool(item, "completed"),
                    Directory = GetString(item, "directory"),
                    ManifestFile = GetString(item, "manifestFile"),
                    ManifestSha256 = GetString(item, "manifestSha256"),
                    SessionSha256 = GetString(item, "sessionSha256"),
                    RecomputedJsonSha256 = GetString(item, "recomputedJsonSha256"),
                    RecomputedSha256FileHash = GetString(item, "recomputedSha256FileHash"),
                    EnvironmentSamplesFile = GetString(item, "environmentSamplesFile"),
                    EnvironmentSamplesSha256 = GetString(item, "environmentSamplesSha256"),
                    StartedAtUtc = GetString(item, "startedAtUtc"),
                    EndedAtUtc = GetString(item, "endedAtUtc"),
                    ElapsedSeconds = GetDouble(item, "elapsedSeconds"),
                    TraceAlgorithmMs = GetDouble(item, "traceAlgorithmMs"),
                    FirstFrameMs = GetDouble(item, "firstFrameMs"),
                    VerificationSeconds = GetDouble(item, "verificationSeconds"),
                    EnvironmentSamplingOverheadMs = GetDouble(item, "environmentSamplingOverheadMs"),
                    Validated = GetBool(item, "validated"),
                    ValidationDetail = GetString(item, "validationDetail"),
                    LastQuarantineDir = GetString(item, "lastQuarantineDir")
                };
                ps.RunManifest = ReadProgressRunManifest(item);
                if (ps.Completed != (ps.Status == "Completed") || ps.Validated != ps.Completed ||
                    ps.Directory != scenarioId || ps.ManifestFile != scenarioId + "/" + ScenarioManifestFile ||
                    (ps.Completed && (ps.ManifestSha256.Length != 64 || ps.SessionSha256.Length != 64 ||
                        ps.EnvironmentSamplesFile != scenarioId + "/" + EnvironmentSamplesFile ||
                        !RunListsEqual(ps.RunManifest, BuildExpectedRunSequence(plan, index)))) ||
                    (!ps.Completed && ps.RunManifest.Count != 0))
                {
                    error = "progress-scenario-runs-mismatch";
                    return null;
                }

                state.Scenarios.Add(ps);
                index++;
            }

            if (index != plan.ScenarioCount)
            {
                error = "progress-scenario-count";
                return null;
            }

            PopulateAggregates(state);
            if ((status == "Completed" && state.TotalRunCount != plan.TotalRuns) ||
                GetInt(root, "completedScenarioCount") != state.CompletedScenarios.Count ||
                GetInt(root, "totalRunCount") != state.TotalRunCount ||
                !SequenceEqual(GetStringArray(root, "completedScenarios"), state.CompletedScenarios.ToArray()) ||
                !SequenceEqual(GetStringArray(root, "environmentSampleFiles"), state.EnvironmentSampleFiles.ToArray()) ||
                !RunListsEqual(ReadProgressRunManifest(root), state.AllRuns) ||
                GetDouble(root, "totalTraceAlgorithmMs") != state.TotalTraceAlgorithmMs ||
                GetDouble(root, "totalFirstFrameMs") != state.TotalFirstFrameMs ||
                GetDouble(root, "totalVerificationSeconds") != state.TotalVerificationSeconds ||
                GetDouble(root, "totalEnvironmentSamplingOverheadMs") != state.TotalEnvironmentSamplingOverheadMs ||
                GetDouble(root, "totalScenarioWallSeconds") != state.TotalScenarioWallSeconds)
            {
                error = "progress-aggregate-mismatch";
                return null;
            }

            return state;
        }
        catch (Exception exception)
        {
            error = "progress-malformed:" + SafeReason(exception.GetType().Name);
            return null;
        }
    }

    private static ProgressState CreateFreshProgress(BenchmarkOrchestrationPlan plan, SourceTreeSnapshot source, double startSeconds)
    {
        ProgressState state = new()
        {
            Schema = ProgressSchema,
            TaskId = "A22",
            PlanName = plan.PlanName,
            PlanManifestHash = plan.ManifestHash,
            PlanManifestFileSha256 = plan.PlanManifestFileSha256,
            SourceTreeSha256 = source.Sha256,
            SourceFileCount = source.FileCount,
            EnvironmentClass = plan.EnvironmentClass,
            StartedAtUtc = DateTime.UtcNow.ToString("o", CultureInfo.InvariantCulture),
            EndedAtUtc = "",
            ElapsedSeconds = 0,
            Status = "Running",
            CurrentScenario = "",
            NextScenario = plan.ScenarioCount > 0 ? plan.GetScenario(0).ScenarioId : "",
            LastValidationSummary = "",
            Rounds = plan.Rounds,
            WarmupRounds = plan.WarmupRounds,
            Seed = plan.Seed,
            RunsPerScenario = plan.RunsPerScenario,
            TotalRuns = plan.TotalRuns
        };
        for (int i = 0; i < plan.ScenarioCount; i++)
        {
            OrchestrationScenario entry = plan.GetScenario(i);
            state.Scenarios.Add(new ProgressScenario
            {
                Index = i,
                ScenarioId = entry.ScenarioId,
                FixtureHash = entry.FixtureHash,
                Status = "Pending",
                Completed = false,
                Directory = entry.ScenarioId,
                ManifestFile = entry.ScenarioId + "/" + ScenarioManifestFile
            });
        }

        return state;
    }

    private static void WriteProgressAtomic(string outputDirectory, ProgressState progress)
    {
        PopulateAggregates(progress);
        string path = Path.Combine(outputDirectory, ProgressFile);
        WriteAtomic(path, ProgressToJson(progress) + "\n");
        progress.Changed = false;
        progress.TotalRunCount = progress.AllRuns.Count;
    }

    private static string ProgressToJson(ProgressState p)
    {
        StringBuilder b = new();
        b.Append("{\"schema\":");
        A22Canon.AppendQuoted(b, p.Schema);
        b.Append(",\"taskId\":");
        A22Canon.AppendQuoted(b, p.TaskId);
        b.Append(",\"planName\":");
        A22Canon.AppendQuoted(b, p.PlanName);
        b.Append(",\"planManifestHash\":");
        A22Canon.AppendQuoted(b, p.PlanManifestHash);
        b.Append(",\"planManifestFileSha256\":");
        A22Canon.AppendQuoted(b, p.PlanManifestFileSha256);
        b.Append(",\"sourceTreeSha256\":");
        A22Canon.AppendQuoted(b, p.SourceTreeSha256);
        b.Append(",\"sourceFileCount\":").Append(p.SourceFileCount.ToString(CultureInfo.InvariantCulture));
        b.Append(",\"environmentClass\":");
        A22Canon.AppendQuoted(b, p.EnvironmentClass);
        b.Append(",\"rounds\":").Append(p.Rounds.ToString(CultureInfo.InvariantCulture));
        // Round/warmup/seed/scenario counts are supplied via plan values stored in progress instance naturally.
        b.Append(",\"warmupRounds\":").Append(p.WarmupRounds.ToString(CultureInfo.InvariantCulture));
        b.Append(",\"seed\":").Append(p.Seed.ToString(CultureInfo.InvariantCulture));
        b.Append(",\"scenarioCount\":").Append(p.Scenarios.Count.ToString(CultureInfo.InvariantCulture));
        b.Append(",\"runsPerScenario\":").Append(p.RunsPerScenario.ToString(CultureInfo.InvariantCulture));
        b.Append(",\"totalRuns\":").Append(p.TotalRuns.ToString(CultureInfo.InvariantCulture));
        b.Append(",\"status\":");
        A22Canon.AppendQuoted(b, p.Status);
        b.Append(",\"startedAtUtc\":");
        A22Canon.AppendQuoted(b, p.StartedAtUtc);
        b.Append(",\"endedAtUtc\":");
        A22Canon.AppendQuoted(b, p.EndedAtUtc);
        b.Append(",\"elapsedSeconds\":").Append(A22Canon.D(p.ElapsedSeconds));
        b.Append(",\"currentScenario\":");
        A22Canon.AppendQuoted(b, p.CurrentScenario);
        b.Append(",\"nextScenario\":");
        A22Canon.AppendQuoted(b, p.NextScenario);
        b.Append(",\"lastValidationSummary\":");
        A22Canon.AppendQuoted(b, p.LastValidationSummary);
        b.Append(",\"completedScenarioCount\":").Append(p.CompletedScenarios.Count.ToString(CultureInfo.InvariantCulture));
        b.Append(",\"completedScenarios\":[");
        for (int i = 0; i < p.CompletedScenarios.Count; i++)
        {
            if (i > 0)
            {
                b.Append(',');
            }
            A22Canon.AppendQuoted(b, p.CompletedScenarios[i]);
        }

        b.Append("],\"environmentSampleFiles\":[");
        for (int i = 0; i < p.EnvironmentSampleFiles.Count; i++)
        {
            if (i > 0)
            {
                b.Append(',');
            }
            A22Canon.AppendQuoted(b, p.EnvironmentSampleFiles[i]);
        }

        b.Append("],\"totalRunCount\":").Append(p.AllRuns.Count.ToString(CultureInfo.InvariantCulture));
        b.Append(",\"totalTraceAlgorithmMs\":").Append(A22Canon.D(p.TotalTraceAlgorithmMs));
        b.Append(",\"totalFirstFrameMs\":").Append(A22Canon.D(p.TotalFirstFrameMs));
        b.Append(",\"totalVerificationSeconds\":").Append(A22Canon.D(p.TotalVerificationSeconds));
        b.Append(",\"totalEnvironmentSamplingOverheadMs\":").Append(A22Canon.D(p.TotalEnvironmentSamplingOverheadMs));
        b.Append(",\"totalScenarioWallSeconds\":").Append(A22Canon.D(p.TotalScenarioWallSeconds));
        b.Append(",\"runManifest\":[");
        for (int i = 0; i < p.AllRuns.Count; i++)
        {
            if (i > 0)
            {
                b.Append(',');
            }
            AppendRunRecord(b, p.AllRuns[i]);
        }

        b.Append("],\"scenarios\":[");
        for (int i = 0; i < p.Scenarios.Count; i++)
        {
            if (i > 0)
            {
                b.Append(',');
            }
            ProgressScenario s = p.Scenarios[i];
            b.Append("{\"index\":").Append(s.Index.ToString(CultureInfo.InvariantCulture));
            b.Append(",\"scenarioId\":");
            A22Canon.AppendQuoted(b, s.ScenarioId);
            b.Append(",\"fixtureHash\":");
            A22Canon.AppendQuoted(b, s.FixtureHash);
            b.Append(",\"status\":");
            A22Canon.AppendQuoted(b, s.Status);
            b.Append(",\"completed\":").Append(s.Completed ? "true" : "false");
            b.Append(",\"directory\":");
            A22Canon.AppendQuoted(b, s.Directory);
            b.Append(",\"manifestFile\":");
            A22Canon.AppendQuoted(b, s.ManifestFile);
            b.Append(",\"manifestSha256\":");
            A22Canon.AppendQuoted(b, s.ManifestSha256);
            b.Append(",\"sessionSha256\":");
            A22Canon.AppendQuoted(b, s.SessionSha256);
            b.Append(",\"recomputedJsonSha256\":");
            A22Canon.AppendQuoted(b, s.RecomputedJsonSha256);
            b.Append(",\"recomputedSha256FileHash\":");
            A22Canon.AppendQuoted(b, s.RecomputedSha256FileHash);
            b.Append(",\"environmentSamplesFile\":");
            A22Canon.AppendQuoted(b, s.EnvironmentSamplesFile);
            b.Append(",\"environmentSamplesSha256\":");
            A22Canon.AppendQuoted(b, s.EnvironmentSamplesSha256);
            b.Append(",\"startedAtUtc\":");
            A22Canon.AppendQuoted(b, s.StartedAtUtc);
            b.Append(",\"endedAtUtc\":");
            A22Canon.AppendQuoted(b, s.EndedAtUtc);
            b.Append(",\"elapsedSeconds\":").Append(A22Canon.D(s.ElapsedSeconds));
            b.Append(",\"traceAlgorithmMs\":").Append(A22Canon.D(s.TraceAlgorithmMs));
            b.Append(",\"firstFrameMs\":").Append(A22Canon.D(s.FirstFrameMs));
            b.Append(",\"verificationSeconds\":").Append(A22Canon.D(s.VerificationSeconds));
            b.Append(",\"environmentSamplingOverheadMs\":").Append(A22Canon.D(s.EnvironmentSamplingOverheadMs));
            b.Append(",\"validated\":").Append(s.Validated ? "true" : "false");
            b.Append(",\"validationDetail\":");
            A22Canon.AppendQuoted(b, s.ValidationDetail);
            b.Append(",\"lastQuarantineDir\":");
            A22Canon.AppendQuoted(b, s.LastQuarantineDir);
            b.Append(",\"runManifest\":[");
            for (int r = 0; r < s.RunManifest.Count; r++)
            {
                if (r > 0)
                {
                    b.Append(',');
                }
                AppendRunRecord(b, s.RunManifest[r]);
            }

            b.Append("]}");
        }

        b.Append("]}");
        return b.ToString();
    }

    private static List<RunManifestRecord> ReadProgressRunManifest(JsonElement item)
    {
        List<RunManifestRecord> list = new();
        if (!item.TryGetProperty("runManifest", out JsonElement runs) || runs.ValueKind != JsonValueKind.Array)
        {
            throw new InvalidDataException("progress.runManifest");
        }

        foreach (JsonElement run in runs.EnumerateArray())
        {
            list.Add(new RunManifestRecord
            {
                RunId = GetString(run, "runId"),
                Arm = GetString(run, "arm"),
                Warmup = GetBool(run, "warmup"),
                Round = GetInt(run, "round"),
                ProviderKind = GetString(run, "providerKind"),
                ProviderId = GetString(run, "providerId")
            });
        }

        return list;
    }

    private static string? ValidateInfrastructure(
        BenchmarkOrchestrationPlan plan,
        string outputDirectory,
        SourceTreeSnapshot source,
        bool requireDirectory,
        out string? planManifestError,
        out string? progressError)
    {
        planManifestError = null;
        progressError = null;
        if (plan.ScenarioCount <= 0)
        {
            return "plan-empty";
        }

        if (source.FileCount <= 0 || source.Sha256.Length != 64)
        {
            return "source-invalid";
        }

        string planPath = Path.Combine(outputDirectory, PlanManifestFile);
        if (File.Exists(planPath))
        {
            string actual = File.ReadAllText(planPath);
            if (actual != plan.PlanManifestFileText)
            {
                planManifestError = "plan-manifest-mismatch";
                return planManifestError;
            }
        }

        if (File.Exists(Path.Combine(outputDirectory, ProgressFile)) && !File.Exists(planPath))
        {
            progressError = "plan-manifest-missing";
            return progressError;
        }

        return null;
    }

    private static OrchestrationOutcome InvalidOutcome(string errorCode)
    {
        return new OrchestrationOutcome
        {
            Status = "Invalid",
            ErrorCode = errorCode,
            Message = "orchestration blocked by integrity/version check: " + errorCode
        };
    }

    private static string FirstBlockedArmCode(BenchmarkOrchestrationPlan plan)
    {
        for (int i = 0; i < plan.Arms.Count; i++)
        {
            BenchmarkArmSpec spec = BenchmarkArmCatalog.Get(plan.Arms[i]);
            if (spec.IsBlocked)
            {
                return spec.BlockedCode;
            }
        }

        return "";
    }

    private static string[] PlanArmLabels(BenchmarkOrchestrationPlan plan)
    {
        string[] labels = new string[plan.Arms.Count];
        for (int i = 0; i < plan.Arms.Count; i++)
        {
            labels[i] = BenchmarkArmCatalog.Get(plan.Arms[i]).Label;
        }

        return labels;
    }

    private static bool ExpectsF0F1Pair(BenchmarkOrchestrationPlan plan)
    {
        return plan.HasArm(BenchmarkArmId.F0) && plan.HasArm(BenchmarkArmId.F1);
    }

    /// <summary>按真实两臂目录解析回执臂标签；旧 R0/R1、0/1 等已退役标签与未知标签一律立即拒绝。</summary>
    private static BenchmarkArmSpec RequireArmSpec(string arm, string context)
    {
        if (!BenchmarkArmCatalog.TryParse(arm, out BenchmarkArmId id))
        {
            throw new InvalidDataException("unknown-arm:" + context + ":" + arm);
        }

        return BenchmarkArmCatalog.Get(id);
    }

    private static List<RunManifestRecord> CloneRuns(List<RunManifestRecord> source)
    {
        List<RunManifestRecord> clone = new();
        for (int i = 0; i < source.Count; i++)
        {
            clone.Add(source[i]);
        }

        return clone;
    }

    private static bool RunListsEqual(List<RunManifestRecord> left, List<RunManifestRecord> right)
    {
        if (left.Count != right.Count)
        {
            return false;
        }

        for (int i = 0; i < left.Count; i++)
        {
            if (!left[i].Equals(right[i]))
            {
                return false;
            }
        }

        return true;
    }

    private static void AppendAudit(string auditPath, string eventName, string scenarioId, string reason, string detail)
    {
        StringBuilder b = new();
        b.Append("{\"timestampUtc\":");
        A22Canon.AppendQuoted(b, DateTime.UtcNow.ToString("o", CultureInfo.InvariantCulture));
        b.Append(",\"event\":");
        A22Canon.AppendQuoted(b, eventName);
        b.Append(",\"scenarioId\":");
        A22Canon.AppendQuoted(b, scenarioId);
        b.Append(",\"reason\":");
        A22Canon.AppendQuoted(b, SafeReason(reason));
        b.Append(",\"detail\":");
        A22Canon.AppendQuoted(b, SafeReason(detail));
        b.Append('}');
        File.AppendAllText(auditPath, b.ToString() + "\n", new UTF8Encoding(false));
    }

    private static string SafeExceptionReason(Exception exception)
    {
        return SafeReason(exception.GetType().Name + ":" + exception.Message);
    }

    private static string SafeReason(string text)
    {
        if (string.IsNullOrEmpty(text))
        {
            return "";
        }

        string result = text.Replace("\r", " ").Replace("\n", " ");
        result = result.Replace("/" + "Users" + "/", "~/");
        result = result.Replace("/" + "home" + "/", "~/");
        result = result.Replace("/" + "tmp" + "/", "~/");
        result = result.Replace("/" + "private" + "/", "~/");
        return result.Length > 200 ? result.Substring(0, 200) : result;
    }

    private static void WriteAtomic(string path, string text)
    {
        string temp = path + ".partial";
        File.WriteAllText(temp, text, new UTF8Encoding(false));
        File.Move(temp, path, true);
    }

    private static double Seconds(long ticks)
    {
        return ticks / (double)Stopwatch.Frequency;
    }

    private static string GetString(JsonElement element, string name)
    {
        if (!element.TryGetProperty(name, out JsonElement value) || value.ValueKind != JsonValueKind.String)
        {
            throw new InvalidDataException("missing-string:" + name);
        }

        return value.GetString() ?? "";
    }

    private static void RequireString(JsonElement element, string name, string expected, string label)
    {
        if (GetString(element, name) != expected)
        {
            throw new InvalidDataException(label);
        }
    }

    private static int GetInt(JsonElement element, string name)
    {
        if (!element.TryGetProperty(name, out JsonElement value) || value.ValueKind != JsonValueKind.Number)
        {
            throw new InvalidDataException("missing-number:" + name);
        }

        return value.GetInt32();
    }

    private static long GetLong(JsonElement element, string name)
    {
        if (!element.TryGetProperty(name, out JsonElement value) || value.ValueKind != JsonValueKind.Number)
        {
            throw new InvalidDataException("missing-number:" + name);
        }

        return value.GetInt64();
    }

    private static double GetDouble(JsonElement element, string name)
    {
        if (!element.TryGetProperty(name, out JsonElement value) || value.ValueKind != JsonValueKind.Number)
        {
            throw new InvalidDataException("missing-number:" + name);
        }

        return value.GetDouble();
    }

    private static bool GetBool(JsonElement element, string name)
    {
        if (!element.TryGetProperty(name, out JsonElement value) ||
            (value.ValueKind != JsonValueKind.True && value.ValueKind != JsonValueKind.False))
        {
            throw new InvalidDataException("missing-bool:" + name);
        }

        return value.GetBoolean();
    }

    private static double RequireNonNegativeDouble(JsonElement element, string name)
    {
        double value = GetDouble(element, name);
        if (!double.IsFinite(value) || value < 0)
        {
            throw new InvalidDataException("bad-timing:" + name);
        }

        return value;
    }

    private static string[] GetStringArray(JsonElement element, string name)
    {
        if (!element.TryGetProperty(name, out JsonElement array) || array.ValueKind != JsonValueKind.Array)
        {
            throw new InvalidDataException("missing-array:" + name);
        }

        List<string> list = new();
        foreach (JsonElement item in array.EnumerateArray())
        {
            if (item.ValueKind != JsonValueKind.String)
            {
                throw new InvalidDataException("bad-array-item:" + name);
            }

            list.Add(item.GetString() ?? "");
        }

        return list.ToArray();
    }

    private static bool SequenceEqual(string[] left, string[] right)
    {
        if (left.Length != right.Length)
        {
            return false;
        }

        for (int i = 0; i < left.Length; i++)
        {
            if (left[i] != right[i])
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>实际运行清单条目：绑定运行 ID、臂、预热/轮次与真实 provider 种类/ID，支持逐项相等比较。</summary>
    private sealed class RunManifestRecord : IEquatable<RunManifestRecord>
    {
        public string RunId { get; set; } = "";
        public string Arm { get; set; } = "";
        public bool Warmup { get; set; }
        public int Round { get; set; }
        public string ProviderKind { get; set; } = "";
        public string ProviderId { get; set; } = "";

        public bool Equals(RunManifestRecord? other)
        {
            return other != null && RunId == other.RunId && Arm == other.Arm && Warmup == other.Warmup &&
                Round == other.Round && ProviderKind == other.ProviderKind && ProviderId == other.ProviderId;
        }

        public override bool Equals(object? obj)
        {
            return Equals(obj as RunManifestRecord);
        }

        public override int GetHashCode()
        {
            return HashCode.Combine(RunId, Arm, Warmup, Round, ProviderKind, ProviderId);
        }
    }

    /// <summary>场景开销分离：建场首帧、预热/正式测量与验证/环境采样/总墙钟各自独立记录。</summary>
    private sealed class ScenarioTimings
    {
        public double FixturePreparationSeconds { get; set; }
        public double TraceAlgorithmMs { get; set; }
        public double BuildFirstFrameMs { get; set; }
        public double MeasurementWarmupMs { get; set; }
        public double MeasurementFormalMs { get; set; }
        public double SessionWallSeconds { get; set; }
        public double VerificationSeconds { get; set; }
        public double EnvironmentSamplingOverheadMs { get; set; }
        public double TotalScenarioWallSeconds { get; set; }
        public double OrchestrationOutsideTraceSeconds { get; set; }
    }

    /// <summary>从原始 trace 汇总的算法帧时长：区分首帧建场、预热非首帧与正式非首帧。</summary>
    private sealed class TraceTiming
    {
        public double TotalMs { get; set; }
        public double FirstFrameMs { get; set; }
        public double WarmupNonFirstMs { get; set; }
        public double FormalNonFirstMs { get; set; }
    }

    /// <summary>场景续跑校验结果：有效性/原因、哈希、计时、实际运行清单与隔离标记。</summary>
    private sealed class ScenarioValidation
    {
        public bool IsValid { get; set; }
        public bool HasDirectory { get; set; }
        public string Reason { get; set; } = "";
        public string ManifestSha256 { get; set; } = "";
        public string SessionSha256 { get; set; } = "";
        public string RecomputedJsonSha256 { get; set; } = "";
        public string RecomputedSidecarSha256 { get; set; } = "";
        public string EnvironmentSamplesSha256 { get; set; } = "";
        public ScenarioTimings Timings { get; set; } = new();
        public List<RunManifestRecord> RunManifest { get; set; } = new();
    }

    /// <summary>场景执行摘要：开始/结束时间戳与总墙钟秒数。</summary>
    private sealed class ScenarioExecutionResult
    {
        public string StartedAtUtc { get; set; } = "";
        public string EndedAtUtc { get; set; } = "";
        public double TotalScenarioWallSeconds { get; set; }
        public bool QuarantineDirForRerun { get; set; }
    }

    /// <summary>占位运行清单比较器保留类型供扩展校验，不参与当前主路径。</summary>
    private sealed class RunRecordComparer : IEqualityComparer<RunManifestRecord>
    {
        public bool Equals(RunManifestRecord? x, RunManifestRecord? y)
        {
            return x != null && x.Equals(y);
        }

        public int GetHashCode(RunManifestRecord obj)
        {
            return obj.GetHashCode();
        }
    }

    /// <summary>全局进度中的单场景状态：完成标记、哈希引用、计时、隔离记录与实际运行清单。</summary>
    private sealed class ProgressScenario
    {
        public int Index { get; set; }
        public string ScenarioId { get; set; } = "";
        public string FixtureHash { get; set; } = "";
        public string Status { get; set; } = "Pending";
        public bool Completed { get; set; }
        public bool Changed { get; set; }
        public string Directory { get; set; } = "";
        public string ManifestFile { get; set; } = "";
        public string ManifestSha256 { get; set; } = "";
        public string SessionSha256 { get; set; } = "";
        public string RecomputedJsonSha256 { get; set; } = "";
        public string RecomputedSha256FileHash { get; set; } = "";
        public string EnvironmentSamplesFile { get; set; } = "";
        public string EnvironmentSamplesSha256 { get; set; } = "";
        public string StartedAtUtc { get; set; } = "";
        public string EndedAtUtc { get; set; } = "";
        public double ElapsedSeconds { get; set; }
        public double TraceAlgorithmMs { get; set; }
        public double FirstFrameMs { get; set; }
        public double VerificationSeconds { get; set; }
        public double EnvironmentSamplingOverheadMs { get; set; }
        public bool Validated { get; set; }
        public string ValidationDetail { get; set; } = "";
        public string LastQuarantineDir { get; set; } = "";
        public List<RunManifestRecord> RunManifest { get; set; } = new();
    }

    /// <summary>全局原子进度模型：固定清单绑定、逐场景状态、聚合哈希/计时与运行清单。</summary>
    private sealed class ProgressState
    {
        public string Schema { get; set; } = ProgressSchema;
        public string TaskId { get; set; } = "A22";
        public string PlanName { get; set; } = "";
        public string PlanManifestHash { get; set; } = "";
        public string PlanManifestFileSha256 { get; set; } = "";
        public string SourceTreeSha256 { get; set; } = "";
        public int SourceFileCount { get; set; }
        public string EnvironmentClass { get; set; } = "";
        public int Rounds { get; set; }
        public int WarmupRounds { get; set; }
        public long Seed { get; set; }
        public int RunsPerScenario { get; set; }
        public int TotalRuns { get; set; }
        public string Status { get; set; } = "Running";
        public string StartedAtUtc { get; set; } = "";
        public string EndedAtUtc { get; set; } = "";
        public double ElapsedSeconds { get; set; }
        public string CurrentScenario { get; set; } = "";
        public string NextScenario { get; set; } = "";
        public string LastValidationSummary { get; set; } = "";
        public bool Changed { get; set; }
        public List<ProgressScenario> Scenarios { get; set; } = new();
        public List<string> CompletedScenarios { get; set; } = new();
        public List<string> EnvironmentSampleFiles { get; set; } = new();
        public List<RunManifestRecord> AllRuns { get; set; } = new();
        public int TotalRunCount { get; set; }
        public double TotalTraceAlgorithmMs { get; set; }
        public double TotalFirstFrameMs { get; set; }
        public double TotalVerificationSeconds { get; set; }
        public double TotalEnvironmentSamplingOverheadMs { get; set; }
        public double TotalScenarioWallSeconds { get; set; }
    }
}
