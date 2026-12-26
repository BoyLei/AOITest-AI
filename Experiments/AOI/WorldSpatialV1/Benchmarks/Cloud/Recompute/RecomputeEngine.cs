using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace WorldSpatial.V1.Benchmarks.Cloud.Recompute;

/// <summary>原始 trace 单帧的最小独立解析结果：只读取计时、语义摘要、到期核对与复算用原始计数。</summary>
public sealed class RawRecomputeFrame
{
    public int FrameIndex { get; set; }
    public long Tick { get; set; }
    public string Segment { get; set; } = "";
    public long DurationTicks { get; set; }
    public long AllocatedBytes { get; set; }
    public long ExpectedDue { get; set; }
    public long ProcessedDueDelta { get; set; }
    public string OperationStatusDigest { get; set; } = "";
    public string EntityDigest { get; set; } = "";
    public string ObserverDigest { get; set; } = "";
    public string FrameDigest { get; set; } = "";
    public string CoverageDigest { get; set; } = "";
    public long CallbackChanges { get; set; }
    public string CallbackChecksum { get; set; } = "";
    public string FirstDifference { get; set; } = "";
    public Dictionary<string, long> Counters { get; set; } = new();
}

/// <summary>单次原始运行（receipt+trace）解析结果；记录真实 provider、开关、退出码与哈希绑定。</summary>
public sealed class ParsedRecomputeRun
{
    public string RunId { get; set; } = "";
    public string Dir { get; set; } = "";
    public string Arm { get; set; } = "";
    public bool Warmup { get; set; }
    public int Round { get; set; }
    public string FixtureHash { get; set; } = "";
    public string ScriptSha256 { get; set; } = "";
    public string SourceTreeSha256 { get; set; } = "";
    public bool PredictionEnabled { get; set; }
    public string ActualProviderKind { get; set; } = "";
    public string ActualProviderId { get; set; } = "";
    public int ExitCode { get; set; }
    public long StopwatchFrequency { get; set; }
    public string ReceiptSha256 { get; set; } = "";
    public string TraceSha256 { get; set; } = "";
    public List<RawRecomputeFrame> Frames { get; set; } = new();
}

/// <summary>复算后的单臂单分段统计：时长/分配原始分布、最近秩分位及原始计数合计。</summary>
public sealed class RecomputeArmSegment
{
    public string Arm { get; set; } = "";
    public string Segment { get; set; } = "";
    public int Count { get; set; }
    public StatsView DurationMs { get; set; } = new();
    public double MeanAllocatedBytes { get; set; }
    public long TotalAllocatedBytes { get; set; }
    public long MaxAllocatedBytes { get; set; }
    public Dictionary<string, long> CounterTotals { get; set; } = new();
}

/// <summary>数值统计视图：供复算报告 JSON/文本与自测读取。</summary>
public sealed class StatsView
{
    public double Min { get; set; }
    public double Mean { get; set; }
    public double P95 { get; set; }
    public double P99 { get; set; }
    public double Max { get; set; }
    public double Variance { get; set; }
    public double StdDev { get; set; }
    public double[] SortedSamples { get; set; } = Array.Empty<double>();
}

/// <summary>单指标在配对轮次内的差值聚合：每轮先算 armA−armB，再给均值/最小/最大与逐轮明细。</summary>
public sealed class DeltaMetric
{
    public string Metric { get; set; } = "";
    public bool Available { get; set; }
    public int PairedRounds { get; set; }
    public double MeanDelta { get; set; }
    public double MinDelta { get; set; }
    public double MaxDelta { get; set; }
    public List<RoundDelta> PerRound { get; set; } = new();
    public string UnavailableReason { get; set; } = "";
}

/// <summary>单个轮次的指标差值记录。</summary>
public sealed class RoundDelta
{
    public int Round { get; set; }
    public double ArmA { get; set; }
    public double ArmB { get; set; }
    public double Delta { get; set; }
}

/// <summary>唯一差值组（F1−F0，同 FishMMO 后端预测策略净差）在某分段的全部指标。</summary>
public sealed class DeltaPairReport
{
    public string Pair { get; set; } = "";
    public string ArmA { get; set; } = "";
    public string ArmB { get; set; } = "";
    public string Segment { get; set; } = "";
    public List<DeltaMetric> Metrics { get; set; } = new();
}

/// <summary>F0/F1 覆盖与用户可观察语义差异披露：只称预测策略工作范围净差，不称等义加速。</summary>
public sealed class RecomputeF0F1
{
    public bool Available { get; set; }
    public int ComparedRounds { get; set; }
    public bool CoverageMatches { get; set; }
    public bool SemanticMatches { get; set; }
    public List<string> CoverageDiffFrames { get; set; } = new();
    public List<string> SemanticDiffFrames { get; set; } = new();
    public string Summary { get; set; } = "";
}

/// <summary>独立复算的 F0/F1 同源配对结构核对结果。</summary>
public sealed class RecomputeComparability
{
    public bool F0F1Comparable { get; set; }
    public bool SessionDeclaredComparable { get; set; }
    public bool MatchesSession { get; set; }
    public int ComparedRounds { get; set; }
    public string Summary { get; set; } = "";
    public List<string> Mismatches { get; set; } = new();
}

/// <summary>独立复算报告：仅从原始 receipt/trace 重算，不引用候选自身计时统计或产品代码。</summary>
public sealed partial class RecomputeReport
{
    public string Schema { get; set; } = "A22-Recompute-v2";
    public string TaskId { get; set; } = "A22";
    public string ScenarioId { get; set; } = "";
    public string FixtureHash { get; set; } = "";
    public string ScriptSha256 { get; set; } = "";
    public string SourceTreeSha256 { get; set; } = "";
    public bool LocalSmoke { get; set; }
    public bool P01Eligible { get; set; }
    public string EnvironmentClass { get; set; } = "local-instrumented";
    public string P01Conclusion { get; set; } = "not-claimed-cloud-P01-not-run";
    public string FormulaVersion { get; set; } = RecomputeStatistics.FormulaVersion;
    public string MeanFormula { get; set; } = RecomputeStatistics.MeanFormula;
    public string PercentileFormula { get; set; } = RecomputeStatistics.PercentileFormula;
    public string VarianceFormula { get; set; } = RecomputeStatistics.VarianceFormula;
    public string Validation { get; set; } = "pass";
    public string Hygiene { get; set; } = "pass";
    public string SessionSha256 { get; set; } = "";
    public string InputsMergedSha256 { get; set; } = "";
    public Dictionary<string, string> ReceiptSha256ByRun { get; set; } = new();
    public Dictionary<string, string> TraceSha256ByRun { get; set; } = new();
    public RecomputeComparability Comparability { get; set; } = new();
    public RecomputeF0F1 F0F1 { get; set; } = new();
    public List<RecomputeArmSegment> ArmSegments { get; set; } = new();
    public List<DeltaPairReport> Deltas { get; set; } = new();
    public string F0CoverageDisclosure { get; set; } = "";
}

/// <summary>独立复算引擎：校验原始文件哈希/顺序/语义，按固定公式重算分段统计与唯一 F1−F0 差值并输出绑定哈希报告。</summary>
public static class RecomputeEngine
{
    // 禁止后一个同名字段覆盖前一个臂、后端或输入绑定。
    private static readonly JsonDocumentOptions inputJsonOptions = new() { AllowDuplicateProperties = false };
    private static readonly string[] segmentOrder = { "First", "Command", "Normal", "Due", "Peak" };
    private static readonly string[] armOrder = { "F0", "F1" };
    private static readonly string[] counterNames =
    {
        "inputOperations", "inputCreate", "inputSetMotion", "inputSetMotionGuaranteedLinear", "inputSetPosition", "inputRemove",
        "inputObserverRegister", "inputObserverUpdate", "actualWrites", "operationRejectCount",
        "queryVisibleCalls", "queryVisibleWritten", "queryPreloadCalls", "queryPreloadWritten",
        "queryStateCalls", "queryCellCalls", "queryCellWritten", "callbackBatches", "callbackChanges",
        "rejectedDueDelta", "poseOnlyDelta", "certificatePresentCount", "appointmentPresentCount", "recheckSamplesDelta", "issuedCertificatesDelta",
        "boundaryPredictionsDelta", "recheckCountDelta", "rebuildCountDelta", "expansionCountDelta",
        "truncationCountDelta", "registrationScalarDelta", "bodyBuildDelta", "precisionEvaluationDelta",
        "precisionBodyBuildDelta", "precisionDirtyWriteDelta", "layerCoverageApplyDelta",
        "largeObserverDiffDelta", "subscriptionCellReadsDelta", "denseTailSwapDelta",
        "publishFailuresDelta", "observerSyncFailuresDelta", "expectedPositionMismatches",
        "expectedExistenceMismatches", "expectedShapeMismatches", "expectedDue", "processedDueDelta"
    };

    public static RecomputeReport Recompute(string sessionDirectory)
    {
        string sessionPath = Path.Combine(sessionDirectory, "session.json");
        if (!File.Exists(sessionPath))
        {
            throw new InvalidDataException("missing session.json");
        }

        string sessionText = File.ReadAllText(sessionPath);
        CheckHygiene(sessionText, "session.json");
        string sessionSha = Sha256(sessionText);
        using JsonDocument sessionDoc = JsonDocument.Parse(sessionText, inputJsonOptions);
        JsonElement session = sessionDoc.RootElement;
        RequireString(session, "schema", "A22-Session-v2", "session.schema");
        RequireString(session, "taskId", "A22", "session.taskId");
        string status = GetString(session, "status");
        if (status == "Blocked")
        {
            throw new InvalidDataException("session-blocked:" + GetString(session, "blockedCode"));
        }

        if (status != "CompletedLocal")
        {
            throw new InvalidDataException("session-status:" + status);
        }

        string scenarioId = GetString(session, "scenarioId");
        string fixtureHash = GetString(session, "fixtureHash");
        string scriptSha = GetString(session, "scriptSha256");
        string sourceSha = GetString(session, "sourceTreeSha256");
        if (string.IsNullOrWhiteSpace(scenarioId) || !IsSha256(fixtureHash) || !IsSha256(scriptSha) || !IsSha256(sourceSha))
        {
            throw new InvalidDataException("session-binding-invalid");
        }

        bool localSmoke = GetBool(session, "localSmoke");
        bool p01Eligible = GetBool(session, "p01Eligible");
        int entityCount = GetInt(session, "entityCount");
        int rounds = GetInt(session, "rounds");
        int warmupRounds = GetInt(session, "warmupRounds");
        long seed = GetLong(session, "seed");
        if (rounds <= 0 || warmupRounds < 0)
        {
            throw new InvalidDataException("session.rounds");
        }

        List<string> armsRequested = ReadStringArray(session, "armsRequested");
        List<string> armsExecuted = ReadStringArray(session, "armsExecuted");
        ValidateArms(armsRequested, armsExecuted);
        bool paired = armsRequested.Count == 2;
        if (entityCount <= 0 || seed < 0 || GetInt(session, "sourceFileCount") <= 0 ||
            (p01Eligible && (!paired || localSmoke || entityCount != 17689 || seed != 20261224)))
        {
            throw new InvalidDataException("session-config-mismatch");
        }

        ValidateSessionOrder(session, armsRequested, rounds);
        List<RunManifest> manifest = ReadManifest(session);
        ValidateManifestOrder(manifest, armsRequested, rounds, warmupRounds);

        RecomputeReport report = new()
        {
            ScenarioId = scenarioId,
            FixtureHash = fixtureHash,
            ScriptSha256 = scriptSha,
            SourceTreeSha256 = sourceSha,
            LocalSmoke = localSmoke,
            P01Eligible = p01Eligible,
            SessionSha256 = sessionSha,
            F0CoverageDisclosure = paired ? BenchmarkStrings.F0CoverageDisclosureMeasured :
                "F1-F0 unavailable: missing " + (armsRequested[0] == "F0" ? "F1" : "F0") + " arm."
        };

        List<ParsedRecomputeRun> runs = new();
        long frequency = 0;
        for (int i = 0; i < manifest.Count; i++)
        {
            RunManifest entry = manifest[i];
            ParsedRecomputeRun run = ReadRun(sessionDirectory, entry, session);
            if (frequency == 0)
            {
                frequency = run.StopwatchFrequency;
            }
            else if (frequency != run.StopwatchFrequency)
            {
                throw new InvalidDataException("stopwatch-frequency-mismatch");
            }

            runs.Add(run);
            report.ReceiptSha256ByRun[run.RunId] = run.ReceiptSha256;
            report.TraceSha256ByRun[run.RunId] = run.TraceSha256;
        }

        report.InputsMergedSha256 = ComputeMergedHash(sessionSha, report.ReceiptSha256ByRun, report.TraceSha256ByRun);
        report.Comparability = CompareF0F1Pairing(runs, session);
        if (!report.Comparability.MatchesSession || report.Comparability.F0F1Comparable != paired)
        {
            throw new InvalidDataException("session-pair-mismatch: " + report.Comparability.Summary);
        }

        report.F0F1 = CompareF0F1Disclosure(runs);
        BuildStatistics(report, runs, armsRequested, frequency);
        return report;
    }

    public static void WriteReportFiles(string sessionDirectory, RecomputeReport report)
    {
        string json = report.ToJson() + "\n";
        string text = report.ToText();
        File.WriteAllText(Path.Combine(sessionDirectory, "recomputed.json"), json, new UTF8Encoding(false));
        File.WriteAllText(Path.Combine(sessionDirectory, "recomputed.txt"), text, new UTF8Encoding(false));
        StringBuilder sidecar = new();
        sidecar.Append(Sha256(json)).Append("  recomputed.json\n");
        sidecar.Append(Sha256(text)).Append("  recomputed.txt\n");
        File.WriteAllText(Path.Combine(sessionDirectory, "recomputed.sha256"), sidecar.ToString(), new UTF8Encoding(false));
    }

    private static ParsedRecomputeRun ReadRun(string sessionDirectory, RunManifest entry, JsonElement session)
    {
        string safeDir = ValidateRelativeDir(entry.Dir);
        string runDir = Path.Combine(sessionDirectory, safeDir);
        string receiptPath = Path.Combine(runDir, "receipt.json");
        string tracePath = Path.Combine(runDir, "trace.jsonl");
        if (!File.Exists(receiptPath) || !File.Exists(tracePath))
        {
            throw new InvalidDataException("missing run files " + entry.RunId);
        }

        string receiptText = File.ReadAllText(receiptPath);
        string traceText = File.ReadAllText(tracePath);
        CheckHygiene(receiptText, entry.RunId + "/receipt.json");
        CheckHygiene(traceText, entry.RunId + "/trace.jsonl");
        string receiptSha = Sha256(receiptText);
        string traceSha = Sha256(traceText);
        using JsonDocument receiptDoc = JsonDocument.Parse(receiptText, inputJsonOptions);
        JsonElement receipt = receiptDoc.RootElement;
        RequireString(receipt, "schema", "A22-Receipt-v2", "receipt.schema");
        RequireString(receipt, "taskId", "A22", "receipt.taskId");
        RequireString(receipt, "runId", entry.RunId, "receipt.runId");
        RequireString(receipt, "status", "Completed", "receipt.status");
        string arm = GetString(receipt, "arm");
        if (arm != entry.Arm)
        {
            throw new InvalidDataException("arm-mismatch " + entry.RunId);
        }

        bool warmup = GetBool(receipt, "warmup");
        int round = GetInt(receipt, "round");
        if (warmup != entry.Warmup || round != entry.Round)
        {
            throw new InvalidDataException("warmup-round-mismatch " + entry.RunId);
        }

        ExpectedArm(arm, out bool predictionEnabled, out string providerKind, out string providerId);
        if (GetBool(receipt, "predictionEnabled") != predictionEnabled)
        {
            throw new InvalidDataException("prediction-flag-mismatch " + entry.RunId);
        }

        if (!GetBool(receipt, "predictionOptionAvailable") ||
            GetBool(receipt, "appliedPredictionEnabled") != predictionEnabled)
        {
            throw new InvalidDataException("applied-prediction-mismatch " + entry.RunId);
        }

        if (GetString(receipt, "requestedProvider") != providerKind ||
            GetString(receipt, "actualProviderKind") != providerKind ||
            GetString(receipt, "actualProviderId") != providerId ||
            !GetBool(receipt, "providerExpected") || GetBool(receipt, "providerSwitched") ||
            GetInt(receipt, "providerSwitchFrame") != -1)
        {
            throw new InvalidDataException("provider-mismatch " + entry.RunId);
        }

        string fixtureHash = GetString(session, "fixtureHash");
        string scriptSha = GetString(session, "scriptSha256");
        string sourceSha = GetString(session, "sourceTreeSha256");
        if (GetString(receipt, "scenarioId") != GetString(session, "scenarioId") ||
            GetString(receipt, "fixtureHash") != fixtureHash ||
            GetString(receipt, "scriptSha256") != scriptSha ||
            GetString(receipt, "sourceTreeSha256") != sourceSha ||
            GetInt(receipt, "sourceFileCount") != GetInt(session, "sourceFileCount") ||
            GetLong(receipt, "seed") != GetLong(session, "seed") ||
            GetBool(receipt, "p01Eligible") != GetBool(session, "p01Eligible") ||
            GetBool(receipt, "localSmoke") != GetBool(session, "localSmoke") ||
            GetInt(receipt, "entityCount") != GetInt(session, "entityCount"))
        {
            throw new InvalidDataException("binding-mismatch " + entry.RunId);
        }

        if (GetInt(receipt, "exitCode") != 0 || GetString(receipt, "firstDifference").Length != 0)
        {
            throw new InvalidDataException("run-first-difference " + entry.RunId);
        }

        long frequency = GetLong(receipt, "stopwatchFrequency");
        if (frequency <= 0)
        {
            throw new InvalidDataException("bad-frequency " + entry.RunId);
        }

        string traceField = GetString(receipt, "traceFile");
        string logField = GetString(receipt, "runLogFile");
        if (traceField != "trace.jsonl" || logField != "run.log")
        {
            throw new InvalidDataException("bad-trace-name " + entry.RunId);
        }

        if (!File.Exists(Path.Combine(runDir, "run.log")))
        {
            throw new InvalidDataException("missing run.log " + entry.RunId);
        }

        CheckHygiene(File.ReadAllText(Path.Combine(runDir, "run.log")), entry.RunId + "/run.log");
        if (GetString(receipt, "traceSha256") != traceSha)
        {
            throw new InvalidDataException("trace-sha-mismatch " + entry.RunId);
        }

        int declaredFrames = GetInt(receipt, "frames");
        long dueTotal = 0;
        long rejectedTotal = 0;
        string[] lines = traceText.Split('\n');
        List<RawRecomputeFrame> frames = new();
        for (int i = 0; i < lines.Length; i++)
        {
            if (lines[i].Length == 0)
            {
                continue;
            }

            using JsonDocument frameDoc = JsonDocument.Parse(lines[i], inputJsonOptions);
            JsonElement frame = frameDoc.RootElement;
            if (GetString(frame, "recordType") != "frame")
            {
                throw new InvalidDataException("trace-record-type " + entry.RunId);
            }

            RawRecomputeFrame parsed = new()
            {
                FrameIndex = GetInt(frame, "frameIndex"),
                Tick = GetLong(frame, "tick"),
                Segment = GetString(frame, "segment"),
                DurationTicks = GetLong(frame, "durationTicks"),
                AllocatedBytes = GetLong(frame, "allocatedBytes"),
                ExpectedDue = GetLong(frame, "expectedDue"),
                ProcessedDueDelta = GetLong(frame, "processedDueDelta"),
                OperationStatusDigest = GetString(frame, "operationStatusDigest"),
                EntityDigest = GetString(frame, "entityDigest"),
                ObserverDigest = GetString(frame, "observerDigest"),
                FrameDigest = GetString(frame, "frameDigest"),
                CoverageDigest = GetString(frame, "coverageDigest"),
                CallbackChanges = GetLong(frame, "callbackChanges"),
                CallbackChecksum = GetString(frame, "callbackChecksum"),
                FirstDifference = GetString(frame, "firstDifference")
            };
            if (parsed.FrameIndex != frames.Count || parsed.Tick != frames.Count * 20L ||
                Array.IndexOf(segmentOrder, parsed.Segment) < 0 || parsed.DurationTicks < 0 || parsed.AllocatedBytes < 0 ||
                parsed.ExpectedDue < 0 || parsed.ProcessedDueDelta < 0 ||
                parsed.ExpectedDue != parsed.ProcessedDueDelta || parsed.FirstDifference.Length != 0 ||
                parsed.OperationStatusDigest.Length == 0 || parsed.EntityDigest.Length == 0 ||
                parsed.ObserverDigest.Length == 0 || parsed.FrameDigest.Length == 0 ||
                parsed.CoverageDigest.Length == 0)
            {
                throw new InvalidDataException("frame-invariant " + entry.RunId + " frame=" + parsed.FrameIndex);
            }

            for (int c = 0; c < counterNames.Length; c++)
            {
                string name = counterNames[c];
                long value = GetLong(frame, name);
                if (value < 0)
                {
                    throw new InvalidDataException("negative-counter-" + name + " " + entry.RunId);
                }

                parsed.Counters[name] = value;
            }

            dueTotal = checked(dueTotal + parsed.ProcessedDueDelta);
            rejectedTotal = checked(rejectedTotal + parsed.Counters["rejectedDueDelta"]);
            if (parsed.Counters["actualWrites"] != parsed.Counters["inputOperations"] ||
                parsed.Counters["inputSetMotionGuaranteedLinear"] != parsed.Counters["inputSetMotion"])
            {
                throw new InvalidDataException("input-mismatch " + entry.RunId);
            }

            RequireZeroCounter(parsed, "operationRejectCount", entry.RunId);
            RequireZeroCounter(parsed, "publishFailuresDelta", entry.RunId);
            RequireZeroCounter(parsed, "observerSyncFailuresDelta", entry.RunId);
            RequireZeroCounter(parsed, "expectedPositionMismatches", entry.RunId);
            RequireZeroCounter(parsed, "expectedExistenceMismatches", entry.RunId);
            RequireZeroCounter(parsed, "expectedShapeMismatches", entry.RunId);
            if (arm == "F0")
            {
                ValidateF0Frame(parsed, entry.RunId);
            }
            else if (parsed.Counters["inputSetMotion"] > 0 &&
                (parsed.Counters["boundaryPredictionsDelta"] == 0 || parsed.Counters["issuedCertificatesDelta"] == 0 ||
                    parsed.Counters["certificatePresentCount"] == 0 || parsed.Counters["appointmentPresentCount"] == 0))
            {
                throw new InvalidDataException("f1-missing-prediction " + entry.RunId);
            }

            frames.Add(parsed);
        }

        if (dueTotal != GetLong(receipt, "processedDueTotal") || dueTotal != GetLong(receipt, "expectedDueTotal") ||
            rejectedTotal != GetLong(receipt, "rejectedDueTotal"))
        {
            throw new InvalidDataException("due-total-mismatch " + entry.RunId);
        }

        if (frames.Count != 11 || frames.Count != declaredFrames)
        {
            throw new InvalidDataException("frame-count-mismatch " + entry.RunId);
        }

        StringBuilder framesHashBuilder = new();
        for (int i = 0; i < frames.Count; i++)
        {
            framesHashBuilder.Append(frames[i].FrameIndex).Append(':').Append(frames[i].Tick).Append(':')
                .Append(frames[i].FrameDigest).Append('\n');
        }

        if (Sha256(framesHashBuilder.ToString()) != GetString(receipt, "framesHash"))
        {
            throw new InvalidDataException("frames-hash-mismatch " + entry.RunId);
        }

        return new ParsedRecomputeRun
        {
            RunId = entry.RunId,
            Dir = safeDir,
            Arm = arm,
            Warmup = warmup,
            Round = round,
            FixtureHash = fixtureHash,
            ScriptSha256 = scriptSha,
            SourceTreeSha256 = sourceSha,
            PredictionEnabled = predictionEnabled,
            ActualProviderKind = providerKind,
            ActualProviderId = providerId,
            ExitCode = GetInt(receipt, "exitCode"),
            StopwatchFrequency = frequency,
            ReceiptSha256 = receiptSha,
            TraceSha256 = traceSha,
            Frames = frames
        };
    }

    private static void RequireZeroCounter(RawRecomputeFrame frame, string name, string runId)
    {
        if (frame.Counters[name] != 0)
        {
            throw new InvalidDataException("nonzero-" + name + " " + runId);
        }
    }

    private static void ValidateArms(List<string> requested, List<string> executed)
    {
        if (requested.Count == 0 || requested.Count != executed.Count)
        {
            throw new InvalidDataException("arms-mismatch");
        }

        HashSet<string> seen = new();
        for (int i = 0; i < requested.Count; i++)
        {
            if (requested[i] != executed[i] || !seen.Add(requested[i]))
            {
                throw new InvalidDataException("arms-invalid");
            }

            if (IsRetiredArmLabel(requested[i]))
            {
                throw new InvalidDataException("legacy-arm " + requested[i]);
            }

            if (requested[i] != "F0" && requested[i] != "F1")
            {
                throw new InvalidDataException("arms-invalid");
            }
        }
    }

    // 独立核对稳定编号与配对方向，拒绝旧枚举混入预热顺序或轮次对照。
    private static void ValidateSessionOrder(JsonElement session, List<string> arms, int rounds)
    {
        if (!session.TryGetProperty("warmupOrder", out JsonElement order) || order.ValueKind != JsonValueKind.Array ||
            order.GetArrayLength() != arms.Count)
        {
            throw new InvalidDataException("warmup-order-count");
        }

        for (int i = 0; i < arms.Count; i++)
        {
            if (order[i].GetInt32() != (arms[i] == "F0" ? 3 : 2))
            {
                throw new InvalidDataException("warmup-order-mismatch");
            }
        }

        if (!session.TryGetProperty("pairs", out JsonElement pairs) || pairs.ValueKind != JsonValueKind.Array ||
            pairs.GetArrayLength() != (arms.Count == 2 ? rounds : 0))
        {
            throw new InvalidDataException("pair-count");
        }

        int round = 0;
        foreach (JsonElement pair in pairs.EnumerateArray())
        {
            if (GetInt(pair, "round") != round || GetString(pair, "runA") != "round-" + round + "-F0" ||
                GetString(pair, "runB") != "round-" + round + "-F1" || !GetBool(pair, "comparable") ||
                GetString(pair, "mismatch").Length != 0)
            {
                throw new InvalidDataException("pair-order-mismatch");
            }

            round++;
        }
    }

    private static void ValidateManifestOrder(
        List<RunManifest> manifest,
        List<string> arms,
        int rounds,
        int warmupRounds)
    {
        long expectedCount = ((long)warmupRounds + rounds) * arms.Count;
        if (manifest.Count != expectedCount)
        {
            throw new InvalidDataException("run-order-count");
        }

        int index = 0;
        for (int w = 0; w < warmupRounds; w++)
        {
            for (int a = 0; a < arms.Count; a++)
            {
                RunManifest expected = new()
                {
                    RunId = "warmup-" + w + "-" + arms[a],
                    Dir = "warmup-" + w + "-" + arms[a],
                    Arm = arms[a],
                    Warmup = true,
                    Round = w
                };
                MatchManifest(manifest[index++], expected);
            }
        }

        for (int r = 0; r < rounds; r++)
        {
            string[] order = RoundOrder(arms, r);
            for (int a = 0; a < order.Length; a++)
            {
                RunManifest expected = new()
                {
                    RunId = "round-" + r + "-" + order[a],
                    Dir = "round-" + r + "-" + order[a],
                    Arm = order[a],
                    Warmup = false,
                    Round = r
                };
                MatchManifest(manifest[index++], expected);
            }
        }
    }

    private static string[] RoundOrder(List<string> arms, int round)
    {
        int n = arms.Count;
        int start = (round / 2) % n;
        string[] order = new string[n];
        for (int i = 0; i < n; i++)
        {
            order[i] = arms[(start + i) % n];
        }

        if (round % 2 != 0)
        {
            Array.Reverse(order);
        }

        return order;
    }

    private static void MatchManifest(RunManifest actual, RunManifest expected)
    {
        if (actual.RunId != expected.RunId || actual.Dir != expected.Dir || actual.Arm != expected.Arm ||
            actual.Warmup != expected.Warmup || actual.Round != expected.Round)
        {
            throw new InvalidDataException("run-order-mismatch expected=" + expected.RunId + " actual=" + actual.RunId);
        }
    }

    private static RecomputeComparability CompareF0F1Pairing(List<ParsedRecomputeRun> runs, JsonElement session)
    {
        bool declared = GetBool(session, "f0f1Comparable");
        RecomputeComparability result = new() { SessionDeclaredComparable = declared };
        Dictionary<int, ParsedRecomputeRun> f0 = new();
        Dictionary<int, ParsedRecomputeRun> f1 = new();
        for (int i = 0; i < runs.Count; i++)
        {
            ParsedRecomputeRun run = runs[i];
            if (run.Warmup)
            {
                continue;
            }

            if (run.Arm == "F0")
            {
                f0[run.Round] = run;
            }
            else if (run.Arm == "F1")
            {
                f1[run.Round] = run;
            }
        }

        List<int> rounds = new();
        foreach (int round in f0.Keys)
        {
            if (f1.ContainsKey(round))
            {
                rounds.Add(round);
            }
        }

        rounds.Sort();
        if (rounds.Count == 0)
        {
            result.F0F1Comparable = false;
            result.MatchesSession = !declared;
            result.Summary = "F0/F1 pair unavailable";
            return result;
        }

        for (int i = 0; i < rounds.Count; i++)
        {
            int round = rounds[i];
            ParsedRecomputeRun a = f0[round];
            ParsedRecomputeRun b = f1[round];
            result.ComparedRounds++;
            string mismatch = ComparePairF0F1(a, b);
            if (mismatch.Length > 0)
            {
                result.Mismatches.Add("round=" + round + ":" + mismatch);
            }
        }

        result.F0F1Comparable = result.Mismatches.Count == 0;
        result.MatchesSession = declared == result.F0F1Comparable;
        result.Summary = result.F0F1Comparable
            ? "F0/F1 same-source pair across " + rounds.Count + " normal round(s)"
            : result.Mismatches[0];
        return result;
    }

    /// <summary>
    /// F0/F1 同源配对结构核对：a 为 F0（关预测）、b 为 F1（开预测）；只要求同源绑定、同真实 provider、
    /// 预测旗标正确、两次运行正常退出、帧数一致且逐帧序号对齐；到期计数、覆盖与语义摘要按预测策略可不同，
    /// 由 CompareF0F1Disclosure 单独披露，不在此处判等。
    /// </summary>
    private static string ComparePairF0F1(ParsedRecomputeRun a, ParsedRecomputeRun b)
    {
        if (a.PredictionEnabled || !b.PredictionEnabled)
        {
            return "prediction-flag-mismatch";
        }

        if (a.FixtureHash != b.FixtureHash || a.ScriptSha256 != b.ScriptSha256 || a.SourceTreeSha256 != b.SourceTreeSha256)
        {
            return "binding-mismatch";
        }

        if (a.ActualProviderKind != b.ActualProviderKind || a.ActualProviderId != b.ActualProviderId)
        {
            return "provider-mismatch";
        }

        if (a.ExitCode != 0 || b.ExitCode != 0 || a.Frames.Count != b.Frames.Count)
        {
            return "run-or-frame-count";
        }

        for (int i = 0; i < a.Frames.Count; i++)
        {
            RawRecomputeFrame left = a.Frames[i];
            RawRecomputeFrame right = b.Frames[i];
            if (left.FrameIndex != right.FrameIndex || left.Tick != right.Tick || left.Segment != right.Segment ||
                left.Counters["inputOperations"] != right.Counters["inputOperations"] ||
                left.Counters["inputSetMotion"] != right.Counters["inputSetMotion"] ||
                left.Counters["inputSetPosition"] != right.Counters["inputSetPosition"])
            {
                return "frame-" + i + ".order";
            }
        }

        return "";
    }

    /// <summary>
    /// F0/F1 覆盖与用户可观察语义差异的独立披露：注册覆盖（coverageDigest）与用户可观察语义
    /// （tick/segment/操作结果/实体/观察者/callback）分别判定，不据此声称等义提速。
    /// </summary>
    private static RecomputeF0F1 CompareF0F1Disclosure(List<ParsedRecomputeRun> runs)
    {
        Dictionary<int, ParsedRecomputeRun> f0 = new();
        Dictionary<int, ParsedRecomputeRun> f1 = new();
        for (int i = 0; i < runs.Count; i++)
        {
            ParsedRecomputeRun run = runs[i];
            if (run.Warmup)
            {
                continue;
            }

            if (run.Arm == "F0")
            {
                f0[run.Round] = run;
            }
            else if (run.Arm == "F1")
            {
                f1[run.Round] = run;
            }
        }

        List<int> rounds = new();
        foreach (int round in f0.Keys)
        {
            if (f1.ContainsKey(round))
            {
                rounds.Add(round);
            }
        }

        rounds.Sort();
        RecomputeF0F1 result = new() { CoverageMatches = true, SemanticMatches = true };
        if (rounds.Count == 0)
        {
            result.Available = false;
            result.Summary = "F0/F1 pair unavailable: missing " + (f0.Count == 0 ? "F0" : "F1") + " arm.";
            return result;
        }

        result.Available = true;
        result.ComparedRounds = rounds.Count;
        for (int r = 0; r < rounds.Count; r++)
        {
            int round = rounds[r];
            ParsedRecomputeRun a = f0[round];
            ParsedRecomputeRun b = f1[round];
            if (a.Frames.Count != b.Frames.Count)
            {
                result.CoverageMatches = false;
                result.SemanticMatches = false;
                result.CoverageDiffFrames.Add("round=" + round + ":frameCount");
                result.SemanticDiffFrames.Add("round=" + round + ":frameCount");
                continue;
            }

            for (int i = 0; i < a.Frames.Count; i++)
            {
                RawRecomputeFrame fa = a.Frames[i];
                RawRecomputeFrame fb = b.Frames[i];
                string frameId = "round=" + round + ":frame=" + i;
                if (fa.CoverageDigest != fb.CoverageDigest)
                {
                    result.CoverageMatches = false;
                    result.CoverageDiffFrames.Add(frameId);
                }

                if (fa.Tick != fb.Tick || fa.Segment != fb.Segment || fa.OperationStatusDigest != fb.OperationStatusDigest ||
                    fa.EntityDigest != fb.EntityDigest || fa.ObserverDigest != fb.ObserverDigest ||
                    fa.CallbackChanges != fb.CallbackChanges || fa.CallbackChecksum != fb.CallbackChecksum)
                {
                    result.SemanticMatches = false;
                    result.SemanticDiffFrames.Add(frameId);
                }
            }
        }

        if (result.SemanticMatches && result.CoverageMatches)
        {
            result.Summary = "F0/F1 observable semantics and registered coverage match; still only prediction-policy work net difference";
        }
        else if (result.SemanticMatches)
        {
            result.Summary = "F0/F1 observable semantics match but registered coverage differs at " +
                result.CoverageDiffFrames.Count + " frame(s); only policy-work net difference claimed";
        }
        else
        {
            result.Summary = "F0/F1 differ: coverageDiffFrames=" + result.CoverageDiffFrames.Count +
                " semanticDiffFrames=" + result.SemanticDiffFrames.Count + "; not comparable as equivalent speedup";
        }

        return result;
    }

    private static void ValidateF0Frame(RawRecomputeFrame frame, string runId)
    {
        long inputSetMotion = RequireCounter(frame, "inputSetMotion", runId);
        long linear = RequireCounter(frame, "inputSetMotionGuaranteedLinear", runId);
        long poseOnly = RequireCounter(frame, "poseOnlyDelta", runId);
        long boundary = RequireCounter(frame, "boundaryPredictionsDelta", runId);
        long issued = RequireCounter(frame, "issuedCertificatesDelta", runId);
        long certificatePresent = RequireCounter(frame, "certificatePresentCount", runId);
        long appointmentPresent = RequireCounter(frame, "appointmentPresentCount", runId);
        long recheckSamples = RequireCounter(frame, "recheckSamplesDelta", runId);
        long inputPositions = RequireCounter(frame, "inputSetPosition", runId);
        long recheckCount = RequireCounter(frame, "recheckCountDelta", runId);
        long processedDue = frame.ProcessedDueDelta;
        if (linear != inputSetMotion)
        {
            throw new InvalidDataException("f0-not-guaranteed-linear " + runId);
        }

        if (poseOnly != 0)
        {
            throw new InvalidDataException("f0-off-pose-only " + runId);
        }

        if (boundary != 0)
        {
            throw new InvalidDataException("f0-off-boundary-prediction " + runId);
        }

        if (issued != 0)
        {
            throw new InvalidDataException("f0-off-issued-certificate " + runId);
        }

        if (certificatePresent != 0)
        {
            throw new InvalidDataException("f0-off-certificate-present " + runId);
        }

        if (appointmentPresent != 0)
        {
            throw new InvalidDataException("f0-off-prediction-appointment " + runId);
        }

        if (recheckSamples != inputPositions)
        {
            throw new InvalidDataException("f0-off-sample-recheck-mismatch " + runId);
        }

        if (recheckCount < inputPositions)
        {
            throw new InvalidDataException("f0-off-no-actual-recheck " + runId);
        }

        if (processedDue != 0)
        {
            throw new InvalidDataException("f0-off-due-processed " + runId);
        }
    }

    private static long RequireCounter(RawRecomputeFrame frame, string name, string runId)
    {
        if (!frame.Counters.TryGetValue(name, out long value))
        {
            throw new InvalidDataException("f0-missing-counter-" + name + " " + runId);
        }

        return value;
    }

    private static void BuildStatistics(
        RecomputeReport report,
        List<ParsedRecomputeRun> runs,
        List<string> armsRequested,
        long frequency)
    {
        Dictionary<string, List<SamplePoint>> pooled = new();
        Dictionary<string, List<SamplePoint>> perRound = new();
        for (int r = 0; r < runs.Count; r++)
        {
            ParsedRecomputeRun run = runs[r];
            if (run.Warmup)
            {
                continue;
            }

            for (int f = 0; f < run.Frames.Count; f++)
            {
                RawRecomputeFrame frame = run.Frames[f];
                double ms = frame.DurationTicks * 1000.0 / frequency;
                SamplePoint point = new()
                {
                    Arm = run.Arm,
                    Round = run.Round,
                    Segment = frame.Segment,
                    DurationMs = ms,
                    AllocatedBytes = frame.AllocatedBytes,
                    Counters = frame.Counters
                };
                AddPoint(pooled, run.Arm + "|" + frame.Segment, point);
                AddPoint(perRound, run.Arm + "|" + run.Round + "|" + frame.Segment, point);
            }
        }

        List<string> armList = new();
        for (int i = 0; i < armOrder.Length; i++)
        {
            if (armsRequested.Contains(armOrder[i]))
            {
                armList.Add(armOrder[i]);
            }
        }

        List<string> segmentsPresent = new();
        for (int s = 0; s < segmentOrder.Length; s++)
        {
            bool found = false;
            for (int a = 0; a < armList.Count; a++)
            {
                if (pooled.ContainsKey(armList[a] + "|" + segmentOrder[s]))
                {
                    found = true;
                    break;
                }
            }

            if (found)
            {
                segmentsPresent.Add(segmentOrder[s]);
            }
        }

        for (int a = 0; a < armList.Count; a++)
        {
            for (int s = 0; s < segmentsPresent.Count; s++)
            {
                string key = armList[a] + "|" + segmentsPresent[s];
                if (pooled.TryGetValue(key, out List<SamplePoint>? points))
                {
                    report.ArmSegments.Add(BuildArmSegment(armList[a], segmentsPresent[s], points));
                }
            }
        }

        string[][] pairs =
        {
            new[] { "F1-F0", "F1", "F0" }
        };
        for (int p = 0; p < pairs.Length; p++)
        {
            for (int s = 0; s < segmentsPresent.Count; s++)
            {
                report.Deltas.Add(BuildDeltaPair(pairs[p][0], pairs[p][1], pairs[p][2], segmentsPresent[s], perRound, armsRequested));
            }
        }
    }

    private static void AddPoint(Dictionary<string, List<SamplePoint>> map, string key, SamplePoint point)
    {
        if (!map.TryGetValue(key, out List<SamplePoint>? list))
        {
            list = new List<SamplePoint>();
            map[key] = list;
        }

        list.Add(point);
    }

    private static RecomputeArmSegment BuildArmSegment(string arm, string segment, List<SamplePoint> points)
    {
        double[] durations = new double[points.Count];
        double[] allocations = new double[points.Count];
        long allocatedTotal = 0;
        long allocatedMax = 0;
        Dictionary<string, long> counters = new();
        for (int i = 0; i < points.Count; i++)
        {
            durations[i] = points[i].DurationMs;
            allocations[i] = points[i].AllocatedBytes;
            allocatedTotal += points[i].AllocatedBytes;
            if (points[i].AllocatedBytes > allocatedMax)
            {
                allocatedMax = points[i].AllocatedBytes;
            }

            foreach (KeyValuePair<string, long> pair in points[i].Counters)
            {
                if (!counters.TryGetValue(pair.Key, out long current))
                {
                    current = 0;
                }

                counters[pair.Key] = current + pair.Value;
            }
        }

        StatSummary durationStats = RecomputeStatistics.Compute(durations);
        StatSummary allocStats = RecomputeStatistics.Compute(allocations);
        return new RecomputeArmSegment
        {
            Arm = arm,
            Segment = segment,
            Count = points.Count,
            DurationMs = ToView(durationStats),
            MeanAllocatedBytes = allocStats.Mean,
            TotalAllocatedBytes = allocatedTotal,
            MaxAllocatedBytes = allocatedMax,
            CounterTotals = counters
        };
    }

    private static DeltaPairReport BuildDeltaPair(
        string pairName,
        string armA,
        string armB,
        string segment,
        Dictionary<string, List<SamplePoint>> perRound,
        List<string> armsRequested)
    {
        List<int> rounds = new();
        HashSet<int> seen = new();
        foreach (KeyValuePair<string, List<SamplePoint>> entry in perRound)
        {
            string[] parts = entry.Key.Split('|');
            if (parts.Length == 3 && parts[0] == armA && parts[2] == segment)
            {
                int round = int.Parse(parts[1], CultureInfo.InvariantCulture);
                if (seen.Add(round))
                {
                    rounds.Add(round);
                }
            }
        }

        rounds.Sort();
        DeltaPairReport result = new() { Pair = pairName, ArmA = armA, ArmB = armB, Segment = segment };
        string reason = "";
        if (!armsRequested.Contains(armA) || !armsRequested.Contains(armB))
        {
            reason = "missing arm: " + (!armsRequested.Contains(armA) ? armA : armB);
            rounds.Clear();
        }

        List<DeltaMetric> metrics = new();
        string[] metricNames = { "meanMs", "p95Ms", "p99Ms", "maxMs", "meanAllocatedBytes" };
        for (int m = 0; m < metricNames.Length; m++)
        {
            DeltaMetric metric = new() { Metric = metricNames[m], Available = rounds.Count > 0, UnavailableReason = reason };
            double sum = 0;
            for (int r = 0; r < rounds.Count; r++)
            {
                int round = rounds[r];
                List<SamplePoint> pointsA = perRound[armA + "|" + round + "|" + segment];
                List<SamplePoint> pointsB = perRound[armB + "|" + round + "|" + segment];
                double valueA = MetricOf(pointsA, metricNames[m]);
                double valueB = MetricOf(pointsB, metricNames[m]);
                double delta = valueA - valueB;
                metric.PerRound.Add(new RoundDelta { Round = round, ArmA = valueA, ArmB = valueB, Delta = delta });
                sum += delta;
                if (metric.PerRound.Count == 1 || delta < metric.MinDelta)
                {
                    metric.MinDelta = delta;
                }

                if (metric.PerRound.Count == 1 || delta > metric.MaxDelta)
                {
                    metric.MaxDelta = delta;
                }
            }

            metric.PairedRounds = metric.PerRound.Count;
            if (metric.PairedRounds > 0)
            {
                metric.MeanDelta = sum / metric.PairedRounds;
            }

            metrics.Add(metric);
        }

        result.Metrics = metrics;
        return result;
    }

    private static double MetricOf(List<SamplePoint> points, string metric)
    {
        if (metric == "meanAllocatedBytes")
        {
            double sum = 0;
            for (int i = 0; i < points.Count; i++)
            {
                sum += points[i].AllocatedBytes;
            }

            return sum / points.Count;
        }

        double[] durations = new double[points.Count];
        for (int i = 0; i < points.Count; i++)
        {
            durations[i] = points[i].DurationMs;
        }

        StatSummary stats = RecomputeStatistics.Compute(durations);
        if (metric == "meanMs")
        {
            return stats.Mean;
        }

        if (metric == "p95Ms")
        {
            return stats.P95;
        }

        if (metric == "p99Ms")
        {
            return stats.P99;
        }

        return stats.Max;
    }

    private static StatsView ToView(StatSummary summary)
    {
        return new StatsView
        {
            Min = summary.Min,
            Mean = summary.Mean,
            P95 = summary.P95,
            P99 = summary.P99,
            Max = summary.Max,
            Variance = summary.Variance,
            StdDev = summary.StdDev,
            SortedSamples = summary.SortedValues
        };
    }

    private static string ComputeMergedHash(
        string sessionSha,
        Dictionary<string, string> receiptHashes,
        Dictionary<string, string> traceHashes)
    {
        List<string> keys = new(receiptHashes.Keys);
        keys.Sort(StringComparer.Ordinal);
        StringBuilder builder = new();
        builder.Append("session=").Append(sessionSha).Append('\n');
        for (int i = 0; i < keys.Count; i++)
        {
            string key = keys[i];
            builder.Append(key).Append(' ').Append(receiptHashes[key]).Append(' ')
                .Append(traceHashes[key]).Append('\n');
        }

        return Sha256(builder.ToString());
    }

    private static void CheckHygiene(string text, string fileName)
    {
        string[] forbidden =
        {
            "/" + "Users" + "/",
            "/" + "home" + "/",
            "/" + "tmp" + "/",
            "/" + "private" + "/",
            "C" + ":" + "\\"
        };
        for (int i = 0; i < forbidden.Length; i++)
        {
            if (text.IndexOf(forbidden[i], StringComparison.Ordinal) >= 0)
            {
                throw new InvalidDataException("forbidden-absolute-path " + fileName);
            }
        }
    }

    private static string ValidateRelativeDir(string dir)
    {
        if (string.IsNullOrEmpty(dir) || Path.IsPathRooted(dir) || dir.Contains("..", StringComparison.Ordinal) ||
            dir.Contains('/', StringComparison.Ordinal) || dir.Contains('\\', StringComparison.Ordinal))
        {
            throw new InvalidDataException("invalid-run-dir");
        }

        return dir;
    }

    /// <summary>已退役的旧臂标签与旧数值标签：读入时必须明确拒绝，不能被新流程误读。</summary>
    private static bool IsRetiredArmLabel(string arm)
    {
        return arm == "R0" || arm == "R1" || arm == "0" || arm == "1";
    }

    private static void ExpectedArm(string arm, out bool predictionEnabled, out string providerKind, out string providerId)
    {
        if (arm == "F0")
        {
            predictionEnabled = false;
            providerKind = "FishMMO";
            providerId = "fishmmo-timerwheel-1155a0dee2f9";
            return;
        }

        if (arm == "F1")
        {
            predictionEnabled = true;
            providerKind = "FishMMO";
            providerId = "fishmmo-timerwheel-1155a0dee2f9";
            return;
        }

        if (IsRetiredArmLabel(arm))
        {
            throw new InvalidDataException("legacy-arm " + arm);
        }

        throw new InvalidDataException("unknown-arm " + arm);
    }

    private static List<RunManifest> ReadManifest(JsonElement session)
    {
        if (!session.TryGetProperty("runs", out JsonElement runsElement) || runsElement.ValueKind != JsonValueKind.Array)
        {
            throw new InvalidDataException("session.runs");
        }

        List<RunManifest> list = new();
        foreach (JsonElement item in runsElement.EnumerateArray())
        {
            list.Add(new RunManifest
            {
                RunId = GetString(item, "runId"),
                Dir = GetString(item, "dir"),
                Arm = GetString(item, "arm"),
                Warmup = GetBool(item, "warmup"),
                Round = GetInt(item, "round")
            });
        }

        return list;
    }

    private static List<string> ReadStringArray(JsonElement element, string name)
    {
        if (!element.TryGetProperty(name, out JsonElement array) || array.ValueKind != JsonValueKind.Array)
        {
            throw new InvalidDataException("missing array " + name);
        }

        List<string> values = new();
        foreach (JsonElement item in array.EnumerateArray())
        {
            values.Add(item.GetString() ?? "");
        }

        return values;
    }

    private static string GetString(JsonElement element, string name)
    {
        if (!element.TryGetProperty(name, out JsonElement value) || value.ValueKind != JsonValueKind.String)
        {
            throw new InvalidDataException("missing string " + name);
        }

        return value.GetString() ?? "";
    }

    private static long GetLong(JsonElement element, string name)
    {
        if (!element.TryGetProperty(name, out JsonElement value) || value.ValueKind != JsonValueKind.Number)
        {
            throw new InvalidDataException("missing number " + name);
        }

        return value.GetInt64();
    }

    private static int GetInt(JsonElement element, string name)
    {
        return checked((int)GetLong(element, name));
    }

    private static bool GetBool(JsonElement element, string name)
    {
        if (!element.TryGetProperty(name, out JsonElement value) ||
            (value.ValueKind != JsonValueKind.True && value.ValueKind != JsonValueKind.False))
        {
            throw new InvalidDataException("missing bool " + name);
        }

        return value.GetBoolean();
    }

    private static void RequireString(JsonElement element, string name, string expected, string label)
    {
        if (GetString(element, name) != expected)
        {
            throw new InvalidDataException(label + "-mismatch");
        }
    }

    private static bool IsSha256(string value)
    {
        return value.Length == 64 && !value.AsSpan().ContainsAnyExcept("0123456789abcdefABCDEF");
    }

    private static string Sha256(string text)
    {
        byte[] bytes = Encoding.UTF8.GetBytes(text);
        return Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();
    }

    /// <summary>复算中间样本点：绑定臂/轮次/分段、毫秒时长、分配字节与原始计数。</summary>
    private sealed class SamplePoint
    {
        public string Arm { get; set; } = "";
        public int Round { get; set; }
        public string Segment { get; set; } = "";
        public double DurationMs { get; set; }
        public long AllocatedBytes { get; set; }
        public Dictionary<string, long> Counters { get; set; } = new();
    }

    /// <summary>会话清单条目解析模型：运行标识、相对目录、臂、预热标记与轮次。</summary>
    private sealed class RunManifest
    {
        public string RunId { get; set; } = "";
        public string Dir { get; set; } = "";
        public string Arm { get; set; } = "";
        public bool Warmup { get; set; }
        public int Round { get; set; }
    }
}

/// <summary>复算侧常量：固定 F0/F1 覆盖披露文本，不引用产品运行器。</summary>
internal static class BenchmarkStrings
{
    public const string F0CoverageDisclosureMeasured =
        "F1-F0 uses the same FishMMO backend with prediction enabled versus disabled and discloses only the net effect of the prediction policy; it does not establish provider causality or measured performance.";

}
