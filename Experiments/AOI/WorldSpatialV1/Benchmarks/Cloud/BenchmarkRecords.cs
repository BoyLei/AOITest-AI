using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;

namespace WorldSpatial.V1.Benchmarks.Cloud;

/// <summary>单帧原始基准记录：不含日志/复算耗时，包含真实公开入口调用、租约通知、到期与诊断增量及语义摘要。</summary>
public sealed class FrameSample
{
    public int FrameIndex { get; set; }
    public long Tick { get; set; }
    public string Segment { get; set; } = "";
    public long DurationTicks { get; set; }
    public long AllocatedBytes { get; set; }
    public string TickStatusText { get; set; } = "";
    public long PublishedVersionBefore { get; set; }
    public long PublishedVersionAfter { get; set; }
    public int InputOperations { get; set; }
    public int InputCreate { get; set; }
    public int InputSetMotion { get; set; }
    public int InputSetMotionGuaranteedLinear { get; set; }
    public int InputSetPosition { get; set; }
    public int InputRemove { get; set; }
    public int InputObserverRegister { get; set; }
    public int InputObserverUpdate { get; set; }
    public int ActualWrites { get; set; }
    public int OperationRejectCount { get; set; }
    public ulong OperationStatusDigest { get; set; }
    public int QueryVisibleCalls { get; set; }
    public int QueryVisibleWritten { get; set; }
    public int QueryPreloadCalls { get; set; }
    public int QueryPreloadWritten { get; set; }
    public int QueryStateCalls { get; set; }
    public int QueryCellCalls { get; set; }
    public int QueryCellWritten { get; set; }
    public long CallbackBatches { get; set; }
    public long CallbackChanges { get; set; }
    public ulong CallbackChecksum { get; set; }
    public long ExpectedDue { get; set; }
    public long ProcessedDueDelta { get; set; }
    public long RejectedDueDelta { get; set; }
    public long PoseOnlyDelta { get; set; }
    public long CertificatePresentCount { get; set; }
    public long AppointmentPresentCount { get; set; }
    public long RecheckSamplesDelta { get; set; }
    public long IssuedCertificatesDelta { get; set; }
    public long BoundaryPredictionsDelta { get; set; }
    public long RecheckCountDelta { get; set; }
    public long RebuildCountDelta { get; set; }
    public long ExpansionCountDelta { get; set; }
    public long TruncationCountDelta { get; set; }
    public long RegistrationScalarDelta { get; set; }
    public long BodyBuildDelta { get; set; }
    public long PrecisionEvaluationDelta { get; set; }
    public long PrecisionBodyBuildDelta { get; set; }
    public long PrecisionDirtyWriteDelta { get; set; }
    public long LayerCoverageApplyDelta { get; set; }
    public long LargeObserverDiffDelta { get; set; }
    public long SubscriptionCellReadsDelta { get; set; }
    public long DenseTailSwapDelta { get; set; }
    public long PublishFailuresDelta { get; set; }
    public long ObserverSyncFailuresDelta { get; set; }
    public long ExpectedPositionMismatches { get; set; }
    public long ExpectedExistenceMismatches { get; set; }
    public long ExpectedShapeMismatches { get; set; }
    public ulong EntityDigest { get; set; }
    public ulong ObserverDigest { get; set; }
    public ulong FrameDigest { get; set; }
    public ulong CoverageDigest { get; set; }
    public string FirstDifference { get; set; } = "";
}

/// <summary>只读源树快照：按相对路径排序的 .cs/.csproj/NuGet.Config 哈希，排除 bin/obj/evidence/tests。</summary>
public sealed class SourceTreeSnapshot
{
    private SourceTreeSnapshot(int fileCount, string sha256, string sourceRoot)
    {
        FileCount = fileCount;
        Sha256 = sha256;
        SourceRoot = sourceRoot;
    }

    public int FileCount { get; }

    public string Sha256 { get; }

    public string SourceRoot { get; }

    public static SourceTreeSnapshot Compute(string sourceRoot)
    {
        string full = Path.GetFullPath(sourceRoot);
        if (!Directory.Exists(full))
        {
            throw new DirectoryNotFoundException("source root not found: " + sourceRoot);
        }

        List<string> files = new();
        Collect(full, files);
        files.Sort(StringComparer.Ordinal);
        StringBuilder builder = new();
        for (int i = 0; i < files.Count; i++)
        {
            string rel = Path.GetRelativePath(full, files[i]).Replace('\\', '/');
            string sha = A22Canon.Sha256File(files[i]);
            builder.Append(sha).Append("  ").Append(rel).Append('\n');
        }

        return new SourceTreeSnapshot(files.Count, A22Canon.Sha256(builder.ToString()), Path.GetFileName(full));
    }

    public static string DiscoverRoot(string startDirectory)
    {
        string current = Path.GetFullPath(startDirectory);
        for (int guard = 0; guard < 16; guard++)
        {
            string candidate = Path.Combine(current, "Experiments", "AOI", "WorldSpatialV1");
            if (Directory.Exists(candidate))
            {
                return candidate;
            }

            DirectoryInfo? parent = Directory.GetParent(current);
            if (parent == null)
            {
                break;
            }

            current = parent.FullName;
        }

        throw new DirectoryNotFoundException("Experiments/AOI/WorldSpatialV1 not found above " + startDirectory);
    }

    private static void Collect(string directory, List<string> destination)
    {
        string[] entries = Directory.GetFiles(directory);
        for (int i = 0; i < entries.Length; i++)
        {
            string file = entries[i];
            string name = Path.GetFileName(file);
            string ext = Path.GetExtension(file);
            if (ext == ".cs" || ext == ".csproj" || name == "NuGet.Config")
            {
                destination.Add(file);
            }
        }

        string[] dirs = Directory.GetDirectories(directory);
        for (int i = 0; i < dirs.Length; i++)
        {
            string name = Path.GetFileName(dirs[i]);
            if (name == "bin" || name == "obj" || name == "evidence" || name == "tests")
            {
                continue;
            }

            Collect(dirs[i], destination);
        }
    }
}

/// <summary>机器与运行时摘要；只记录公开技术环境，不写主机名、用户名或绝对路径。</summary>
public sealed class MachineInfo
{
    private MachineInfo(string os, string architecture, string runtime, int processors)
    {
        Os = os;
        Architecture = architecture;
        Runtime = runtime;
        Processors = processors;
    }

    public string Os { get; }
    public string Architecture { get; }
    public string Runtime { get; }
    public int Processors { get; }

    public static MachineInfo Capture()
    {
        return new MachineInfo(
            RuntimeInformation.OSDescription,
            RuntimeInformation.ProcessArchitecture.ToString(),
            RuntimeInformation.FrameworkDescription,
            Environment.ProcessorCount);
    }

    public static void AppendJson(StringBuilder builder, MachineInfo machine)
    {
        builder.Append("{\"os\":");
        A22Canon.AppendQuoted(builder, machine.Os);
        builder.Append(",\"architecture\":");
        A22Canon.AppendQuoted(builder, machine.Architecture);
        builder.Append(",\"runtime\":");
        A22Canon.AppendQuoted(builder, machine.Runtime);
        builder.Append(",\"processors\":").Append(machine.Processors).Append('}');
    }
}

/// <summary>单次运行回执模型：绑定案例/夹具/源树/机器/时钟/公开入口/退出码/首差异/范围与评审回退字段。</summary>
public sealed class RunReceipt
{
    public string Schema { get; set; } = "A22-Receipt-v2";
    public string TaskId { get; set; } = "A22";
    public string Feature { get; set; } = "P01/29";
    public string RunId { get; set; } = "";
    public string ScenarioId { get; set; } = "";
    public string FixtureHash { get; set; } = "";
    public string ScriptSha256 { get; set; } = "";
    public string SourceTreeSha256 { get; set; } = "";
    public int SourceFileCount { get; set; }
    public int EntityCount { get; set; }
    public bool LocalSmoke { get; set; }
    public bool P01Eligible { get; set; }
    public string Arm { get; set; } = "";
    public bool PredictionEnabled { get; set; }
    public bool PredictionOptionAvailable { get; set; }
    public bool AppliedPredictionEnabled { get; set; }
    public string RequestedProvider { get; set; } = "";
    public string ActualProviderKind { get; set; } = "";
    public string ActualProviderId { get; set; } = "";
    public bool ProviderExpected { get; set; }
    public bool ProviderSwitched { get; set; }
    public int ProviderSwitchFrame { get; set; } = -1;
    public bool Warmup { get; set; }
    public int Round { get; set; }
    public long Seed { get; set; }
    public int Frames { get; set; }
    public string FramesHash { get; set; } = "";
    public string TraceSha256 { get; set; } = "";
    public string TraceFile { get; set; } = "trace.jsonl";
    public string RunLogFile { get; set; } = "run.log";
    public int ExitCode { get; set; }
    public string FirstDifference { get; set; } = "";
    public long StopwatchFrequency { get; set; }
    public long ExpectedDueTotal { get; set; }
    public long ProcessedDueTotal { get; set; }
    public long RejectedDueTotal { get; set; }
    public long CallbackBatches { get; set; }
    public long CallbackChanges { get; set; }
    public string Status { get; set; } = "Completed";
    public string BlockedCode { get; set; } = "";
    public string BlockedReason { get; set; } = "";
    public string Clock { get; set; } = "Stopwatch.GetTimestamp";
    public string PublicEntry { get; set; } = "WorldSpatial.V1.Integration.PublicFacade.PublicAoiWorld";
    public string TruthSource { get; set; } =
        "Fixture script positions/existence/due compared to public snapshots; functional truth covered by A21 independent campaigns";
    public string ReviewStatus { get; set; } = "pending-independent-review";
    public string RevertScope { get; set; } =
        "Delete Experiments/AOI/WorldSpatialV1/Benchmarks/Cloud and J/dsf-A22-*; published baseline 7d6567e unchanged";
    public MachineInfo Machine { get; set; } = MachineInfo.Capture();

    public string ToJson()
    {
        StringBuilder b = new();
        b.Append("{\"schema\":");
        A22Canon.AppendQuoted(b, Schema);
        b.Append(",\"taskId\":");
        A22Canon.AppendQuoted(b, TaskId);
        b.Append(",\"feature\":");
        A22Canon.AppendQuoted(b, Feature);
        AppendString(b, "runId", RunId);
        AppendString(b, "scenarioId", ScenarioId);
        AppendString(b, "fixtureHash", FixtureHash);
        AppendString(b, "scriptSha256", ScriptSha256);
        AppendString(b, "sourceTreeSha256", SourceTreeSha256);
        b.Append(",\"sourceFileCount\":").Append(SourceFileCount);
        b.Append(",\"entityCount\":").Append(EntityCount);
        AppendBool(b, "localSmoke", LocalSmoke);
        AppendBool(b, "p01Eligible", P01Eligible);
        AppendString(b, "arm", Arm);
        AppendBool(b, "predictionEnabled", PredictionEnabled);
        AppendBool(b, "predictionOptionAvailable", PredictionOptionAvailable);
        AppendBool(b, "appliedPredictionEnabled", AppliedPredictionEnabled);
        AppendString(b, "requestedProvider", RequestedProvider);
        AppendString(b, "actualProviderKind", ActualProviderKind);
        AppendString(b, "actualProviderId", ActualProviderId);
        AppendBool(b, "providerExpected", ProviderExpected);
        AppendBool(b, "providerSwitched", ProviderSwitched);
        b.Append(",\"providerSwitchFrame\":").Append(ProviderSwitchFrame);
        AppendBool(b, "warmup", Warmup);
        b.Append(",\"round\":").Append(Round);
        b.Append(",\"seed\":").Append(Seed);
        b.Append(",\"frames\":").Append(Frames);
        AppendString(b, "framesHash", FramesHash);
        AppendString(b, "traceSha256", TraceSha256);
        AppendString(b, "traceFile", TraceFile);
        AppendString(b, "runLogFile", RunLogFile);
        b.Append(",\"exitCode\":").Append(ExitCode);
        AppendString(b, "firstDifference", FirstDifference);
        b.Append(",\"stopwatchFrequency\":").Append(StopwatchFrequency);
        b.Append(",\"expectedDueTotal\":").Append(ExpectedDueTotal);
        b.Append(",\"processedDueTotal\":").Append(ProcessedDueTotal);
        b.Append(",\"rejectedDueTotal\":").Append(RejectedDueTotal);
        b.Append(",\"callbackBatches\":").Append(CallbackBatches);
        b.Append(",\"callbackChanges\":").Append(CallbackChanges);
        AppendString(b, "status", Status);
        AppendString(b, "blockedCode", BlockedCode);
        AppendString(b, "blockedReason", BlockedReason);
        AppendString(b, "clock", Clock);
        AppendString(b, "publicEntry", PublicEntry);
        AppendString(b, "truthSource", TruthSource);
        AppendString(b, "reviewStatus", ReviewStatus);
        AppendString(b, "revertScope", RevertScope);
        b.Append(",\"machine\":");
        MachineInfo.AppendJson(b, Machine);
        b.Append('}');
        return b.ToString();
    }

    private static void AppendString(StringBuilder b, string name, string value)
    {
        b.Append(",\"").Append(name).Append("\":");
        A22Canon.AppendQuoted(b, value);
    }

    private static void AppendBool(StringBuilder b, string name, bool value)
    {
        b.Append(",\"").Append(name).Append("\":").Append(value ? "true" : "false");
    }
}

/// <summary>会话运行清单条目：runId、相对目录、臂、预热标记与轮次。</summary>
public sealed class RunManifestEntry
{
    public string RunId { get; set; } = "";
    public string Dir { get; set; } = "";
    public string Arm { get; set; } = "";
    public bool Warmup { get; set; }
    public int Round { get; set; }
}

/// <summary>单个轮次的 F0/F1 同源配对结果：结构配对是否成立及首个不可比原因；到期计数、覆盖与语义差异由独立复算单独披露。</summary>
public sealed class PairComparison
{
    public int Round { get; set; }
    public string RunA { get; set; } = "";
    public string RunB { get; set; } = "";
    public bool Comparable { get; set; }
    public string Mismatch { get; set; } = "";
}

/// <summary>基准会话文档：实际运行顺序清单、阻塞状态、F0/F1 同源配对可比性及 F0 覆盖缺口披露。</summary>
public sealed class SessionDocument
{
    public string Schema { get; set; } = "A22-Session-v2";
    public string TaskId { get; set; } = "A22";
    public string ScenarioId { get; set; } = "";
    public string FixtureHash { get; set; } = "";
    public string ScriptSha256 { get; set; } = "";
    public string SourceTreeSha256 { get; set; } = "";
    public int SourceFileCount { get; set; }
    public int EntityCount { get; set; }
    public bool LocalSmoke { get; set; }
    public bool P01Eligible { get; set; }
    public long Seed { get; set; }
    public int Rounds { get; set; }
    public int WarmupRounds { get; set; }
    public List<string> ArmsRequested { get; set; } = new();
    public List<string> ArmsExecuted { get; set; } = new();
    public string Status { get; set; } = "";
    public string BlockedCode { get; set; } = "";
    public string BlockedReason { get; set; } = "";
    public List<RunManifestEntry> Runs { get; set; } = new();
    public List<int> WarmupOrder { get; set; } = new();
    public bool F0F1Comparable { get; set; }
    public string ComparabilitySummary { get; set; } = "";
    public List<PairComparison> Pairs { get; set; } = new();
    public string F0CoverageDisclosure { get; set; } = "";
    public string ReviewStatus { get; set; } = "pending-independent-review";
    public string RevertScope { get; set; } =
        "Delete Experiments/AOI/WorldSpatialV1/Benchmarks/Cloud and J/dsf-A22-*; published baseline 7d6567e unchanged";

    public string ToJson()
    {
        StringBuilder b = new();
        b.Append("{\"schema\":");
        A22Canon.AppendQuoted(b, Schema);
        b.Append(",\"taskId\":");
        A22Canon.AppendQuoted(b, TaskId);
        AppendString(b, "scenarioId", ScenarioId);
        AppendString(b, "fixtureHash", FixtureHash);
        AppendString(b, "scriptSha256", ScriptSha256);
        AppendString(b, "sourceTreeSha256", SourceTreeSha256);
        b.Append(",\"sourceFileCount\":").Append(SourceFileCount);
        b.Append(",\"entityCount\":").Append(EntityCount);
        AppendBool(b, "localSmoke", LocalSmoke);
        AppendBool(b, "p01Eligible", P01Eligible);
        b.Append(",\"seed\":").Append(Seed);
        b.Append(",\"rounds\":").Append(Rounds);
        b.Append(",\"warmupRounds\":").Append(WarmupRounds);
        b.Append(",\"armsRequested\":[");
        for (int i = 0; i < ArmsRequested.Count; i++)
        {
            if (i > 0)
            {
                b.Append(',');
            }
            A22Canon.AppendQuoted(b, ArmsRequested[i]);
        }

        b.Append("],\"armsExecuted\":[");
        for (int i = 0; i < ArmsExecuted.Count; i++)
        {
            if (i > 0)
            {
                b.Append(',');
            }
            A22Canon.AppendQuoted(b, ArmsExecuted[i]);
        }

        b.Append(']');
        AppendString(b, "status", Status);
        AppendString(b, "blockedCode", BlockedCode);
        AppendString(b, "blockedReason", BlockedReason);
        b.Append(",\"warmupOrder\":[");
        for (int i = 0; i < WarmupOrder.Count; i++)
        {
            if (i > 0)
            {
                b.Append(',');
            }
            b.Append(WarmupOrder[i]);
        }

        b.Append("],\"runs\":[");
        for (int i = 0; i < Runs.Count; i++)
        {
            if (i > 0)
            {
                b.Append(',');
            }
            RunManifestEntry r = Runs[i];
            b.Append("{\"runId\":");
            A22Canon.AppendQuoted(b, r.RunId);
            b.Append(",\"dir\":");
            A22Canon.AppendQuoted(b, r.Dir);
            b.Append(",\"arm\":");
            A22Canon.AppendQuoted(b, r.Arm);
            b.Append(",\"warmup\":").Append(r.Warmup ? "true" : "false");
            b.Append(",\"round\":").Append(r.Round).Append('}');
        }

        b.Append(']');
        AppendBool(b, "f0f1Comparable", F0F1Comparable);
        AppendString(b, "comparabilitySummary", ComparabilitySummary);
        b.Append(",\"pairs\":[");
        for (int i = 0; i < Pairs.Count; i++)
        {
            if (i > 0)
            {
                b.Append(',');
            }
            PairComparison p = Pairs[i];
            b.Append("{\"round\":").Append(p.Round).Append(",\"runA\":");
            A22Canon.AppendQuoted(b, p.RunA);
            b.Append(",\"runB\":");
            A22Canon.AppendQuoted(b, p.RunB);
            b.Append(",\"comparable\":").Append(p.Comparable ? "true" : "false");
            b.Append(",\"mismatch\":");
            A22Canon.AppendQuoted(b, p.Mismatch);
            b.Append('}');
        }

        b.Append(']');
        AppendString(b, "f0CoverageDisclosure", F0CoverageDisclosure);
        AppendString(b, "reviewStatus", ReviewStatus);
        AppendString(b, "revertScope", RevertScope);
        b.Append('}');
        return b.ToString();
    }

    private static void AppendString(StringBuilder b, string name, string value)
    {
        b.Append(",\"").Append(name).Append("\":");
        A22Canon.AppendQuoted(b, value);
    }

    private static void AppendBool(StringBuilder b, string name, bool value)
    {
        b.Append(",\"").Append(name).Append("\":").Append(value ? "true" : "false");
    }
}

/// <summary>生成证据的脱敏扫描：拒绝个人绝对路径、临时目录前缀或 Windows 盘符。</summary>
public static class A22EvidenceHygiene
{
    private static readonly string[] forbidden =
    {
        "/" + "Users" + "/",
        "/" + "home" + "/",
        "/" + "tmp" + "/",
        "/" + "private" + "/",
        "C" + ":" + "\\"
    };

    public static string FindForbiddenPath(string text)
    {
        for (int i = 0; i < forbidden.Length; i++)
        {
            if (text.IndexOf(forbidden[i], StringComparison.Ordinal) >= 0)
            {
                return forbidden[i];
            }
        }

        return "";
    }
}
