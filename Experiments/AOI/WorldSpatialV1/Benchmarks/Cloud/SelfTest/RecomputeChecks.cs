using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text.Json;
using WorldSpatial.V1.Benchmarks.Cloud;
using WorldSpatial.V1.Benchmarks.Cloud.Recompute;

namespace A22SelfTest;

/// <summary>独立复算统计公式、原始 trace 分组对照、差值/可比性与输出哈希绑定的自测。</summary>
internal static partial class Program
{
    private static void RunRecomputeChecks(SelfTestContext context)
    {
        double[] ascending = { 10, 20, 30, 40, 50, 60, 70, 80, 90, 100 };
        StatSummary simple = RecomputeStatistics.Compute(ascending);
        TestLog.Near(simple.Mean, 55.0, 1e-12, "recompute.meanFormula");
        TestLog.Near(simple.P95, 100.0, 1e-12, "recompute.p95NearestRank");
        TestLog.Near(simple.P99, 100.0, 1e-12, "recompute.p99NearestRank");
        TestLog.Near(simple.Max, 100.0, 1e-12, "recompute.max");
        TestLog.Near(simple.Min, 10.0, 1e-12, "recompute.min");
        TestLog.Near(simple.Variance, 825.0, 1e-12, "recompute.populationVariance");
        TestLog.Near(simple.StdDev, Math.Sqrt(825.0), 1e-12, "recompute.stdDev");
        TestLog.Check(simple.Count == 10 && simple.SortedValues[0] == 10 && simple.SortedValues[9] == 100, "recompute.sortedDistribution");

        double[] twenty = new double[20];
        for (int i = 0; i < twenty.Length; i++)
        {
            twenty[i] = i + 1;
        }

        StatSummary twentyStats = RecomputeStatistics.Compute(twenty);
        TestLog.Near(twentyStats.P95, 19.0, 1e-12, "recompute.p95DistinctFromP99");
        TestLog.Near(twentyStats.P99, 20.0, 1e-12, "recompute.p99NearestRankCeil");
        bool negativeRejected = false;
        try
        {
            RecomputeStatistics.Compute(new[] { -1.0 });
        }
        catch (ArgumentOutOfRangeException)
        {
            negativeRejected = true;
        }

        TestLog.Check(negativeRejected, "recompute.rejectNegativeSample");

        string sessionDir = context.MiniSessionDir;
        SessionDocument document = context.MiniDocument ?? throw new InvalidOperationException("missing mini session document");
        BenchmarkFixture fixture = context.MiniFixture ?? throw new InvalidOperationException("missing mini fixture");
        SourceTreeSnapshot source = context.Source ?? throw new InvalidOperationException("missing mini source");
        RecomputeReport report = RecomputeEngine.Recompute(sessionDir);
        TestLog.Check(report.Validation == "pass" && report.Hygiene == "pass", "recompute.validationAndHygiene");
        TestLog.Check(report.ScenarioId == fixture.Spec.ScenarioId && report.FixtureHash == fixture.FixtureHash &&
            report.ScriptSha256 == fixture.ScriptSha256 && report.SourceTreeSha256 == source.Sha256, "recompute.bindingMatchesSource");
        TestLog.Check(report.LocalSmoke && !report.P01Eligible && report.P01Conclusion.Contains("not-run", StringComparison.Ordinal), "recompute.noCloudClaim");
        bool hasPair = document.ArmsExecuted.Contains("F0") && document.ArmsExecuted.Contains("F1");
        TestLog.Check(report.Comparability.F0F1Comparable == hasPair && report.Comparability.MatchesSession &&
            report.Comparability.ComparedRounds == (hasPair ? 2 : 0), "recompute.independentComparability");
        TestLog.Check(report.F0CoverageDisclosure.Contains("F1-F0", StringComparison.Ordinal) &&
            !report.F0CoverageDisclosure.Contains("=0", StringComparison.Ordinal), "recompute.f0Disclosure");
        TestLog.Check(report.ReceiptSha256ByRun.Count == document.Runs.Count && report.TraceSha256ByRun.Count == document.Runs.Count, "recompute.inputHashesCount");
        TestLog.Check(report.InputsMergedSha256.Length == 64 && report.SessionSha256.Length == 64, "recompute.hashesPresent");
        TestLog.Check(report.SessionSha256 == Sha256(File.ReadAllText(Path.Combine(sessionDir, "session.json"))), "recompute.sessionHashActual");

        List<OracleFrame> oracleFrames = LoadOracleFrames(sessionDir, document);
        List<string> segments = OracleSegments(oracleFrames);
        TestLog.Check(segments.Count == 4 && segments.Contains("First") && segments.Contains("Due"), "recompute.segmentSet");
        TestLog.Check(report.ArmSegments.Count == segments.Count * document.ArmsExecuted.Count, "recompute.armSegmentCount");

        bool statsMatch = true;
        for (int i = 0; i < report.ArmSegments.Count; i++)
        {
            RecomputeArmSegment actual = report.ArmSegments[i];
            List<double> durations = new();
            List<double> allocations = new();
            for (int f = 0; f < oracleFrames.Count; f++)
            {
                OracleFrame frame = oracleFrames[f];
                if (frame.Arm == actual.Arm && frame.Segment == actual.Segment)
                {
                    durations.Add(frame.DurationMs);
                    allocations.Add(frame.AllocatedBytes);
                }
            }

            OracleStat durationStat = OracleStats(durations);
            OracleStat allocStat = OracleStats(allocations);
            if (actual.Count != durations.Count ||
                !Close(actual.DurationMs.Mean, durationStat.Mean) ||
                !Close(actual.DurationMs.P95, durationStat.P95) ||
                !Close(actual.DurationMs.P99, durationStat.P99) ||
                !Close(actual.DurationMs.Max, durationStat.Max) ||
                !Close(actual.DurationMs.Min, durationStat.Min) ||
                !Close(actual.DurationMs.Variance, durationStat.Variance) ||
                !Close(actual.DurationMs.StdDev, durationStat.StdDev) ||
                actual.DurationMs.SortedSamples.Length != durations.Count ||
                !Close(actual.MeanAllocatedBytes, allocStat.Mean) ||
                actual.TotalAllocatedBytes != (long)allocStat.SumAll ||
                actual.MaxAllocatedBytes != (long)allocStat.Max)
            {
                statsMatch = false;
            }
        }

        TestLog.Check(statsMatch, "recompute.statsMatchIndependentOracle");

        bool deltaStructure = true;
        bool deltasMatch = true;
        bool f0Policy = true;
        HashSet<string> pairNames = new();
        for (int i = 0; i < report.Deltas.Count; i++)
        {
            DeltaPairReport pair = report.Deltas[i];
            pairNames.Add(pair.Pair);
            if (pair.Metrics.Count != 5)
            {
                deltaStructure = false;
            }

            bool expectedAvailable = hasPair;
            for (int m = 0; m < pair.Metrics.Count; m++)
            {
                DeltaMetric metric = pair.Metrics[m];
                if (expectedAvailable)
                {
                    if (!metric.Available || metric.PairedRounds != 2 || metric.PerRound.Count != 2)
                    {
                        deltaStructure = false;
                        continue;
                    }

                    double sumDelta = 0;
                    double minDelta = double.MaxValue;
                    double maxDelta = double.MinValue;
                    for (int r = 0; r < metric.PerRound.Count; r++)
                    {
                        RoundDelta row = metric.PerRound[r];
                        double a = OracleMetric(oracleFrames, pair.ArmA, row.Round, pair.Segment, metric.Metric);
                        double b = OracleMetric(oracleFrames, pair.ArmB, row.Round, pair.Segment, metric.Metric);
                        if (!Close(row.ArmA, a) || !Close(row.ArmB, b) || !Close(row.Delta, a - b))
                        {
                            deltasMatch = false;
                        }

                        sumDelta += row.Delta;
                        if (row.Delta < minDelta)
                        {
                            minDelta = row.Delta;
                        }

                        if (row.Delta > maxDelta)
                        {
                            maxDelta = row.Delta;
                        }
                    }

                    if (!Close(metric.MeanDelta, sumDelta / metric.PairedRounds) ||
                        !Close(metric.MinDelta, minDelta) || !Close(metric.MaxDelta, maxDelta))
                    {
                        deltasMatch = false;
                    }
                }
                else
                {
                    if (metric.Available || metric.PairedRounds != 0 || metric.PerRound.Count != 0 ||
                        !metric.UnavailableReason.Contains(BenchmarkArmCatalog.F0GapCode, StringComparison.Ordinal))
                    {
                        f0Policy = false;
                    }
                }
            }
        }

        TestLog.Check(pairNames.Count == 1 && pairNames.Contains("F1-F0"), "recompute.singlePairLabel");
        TestLog.Check(deltaStructure, "recompute.deltaStructure");
        TestLog.Check(deltasMatch, "recompute.allAvailableDeltasMatchOracle");
        TestLog.Check(f0Policy, hasPair ? "recompute.f0PairAvailable" : "recompute.f0PairUnavailableNotZero");
        TestLog.Check(report.F0F1.Available == hasPair && report.F0F1.ComparedRounds == (hasPair ? 2 : 0), "recompute.f0f1Availability");
        if (hasPair)
        {
            TestLog.Check(report.F0F1.Summary.Length > 0 && !report.F0F1.Summary.Contains("unavailable", StringComparison.Ordinal), "recompute.f0f1Summary");
            bool expectedCoverage = true;
            bool expectedSemantic = true;
            int expectedCoverageDiffs = 0;
            int expectedSemanticDiffs = 0;
            for (int r = 0; r < 2; r++)
            {
                List<OracleFrame> f0Frames = OracleRoundFrames(oracleFrames, "F0", r);
                List<OracleFrame> f1Frames = OracleRoundFrames(oracleFrames, "F1", r);
                if (f0Frames.Count != f1Frames.Count)
                {
                    expectedCoverage = false;
                    expectedSemantic = false;
                    expectedCoverageDiffs++;
                    expectedSemanticDiffs++;
                    continue;
                }

                for (int i = 0; i < f0Frames.Count; i++)
                {
                    OracleFrame fa = f0Frames[i];
                    OracleFrame fb = f1Frames[i];
                    if (fa.CoverageDigest != fb.CoverageDigest)
                    {
                        expectedCoverage = false;
                        expectedCoverageDiffs++;
                    }

                    if (fa.Tick != fb.Tick || fa.Segment != fb.Segment ||
                        fa.OperationStatusDigest != fb.OperationStatusDigest ||
                        fa.EntityDigest != fb.EntityDigest || fa.ObserverDigest != fb.ObserverDigest ||
                        fa.CallbackChanges != fb.CallbackChanges || fa.CallbackChecksum != fb.CallbackChecksum)
                    {
                        expectedSemantic = false;
                        expectedSemanticDiffs++;
                    }
                }
            }

            TestLog.Check(report.F0F1.CoverageMatches == expectedCoverage && report.F0F1.SemanticMatches == expectedSemantic &&
                report.F0F1.CoverageDiffFrames.Count == expectedCoverageDiffs &&
                report.F0F1.SemanticDiffFrames.Count == expectedSemanticDiffs, "recompute.f0f1MatchesRawOracle");
        }
        else
        {
            TestLog.Check(report.F0F1.Summary.Contains("unavailable", StringComparison.Ordinal), "recompute.f0f1UnavailableSummary");
        }

        RecomputeReport secondRun = RecomputeEngine.Recompute(sessionDir);
        TestLog.Check(report.ToJson() == secondRun.ToJson(), "recompute.deterministicRawRecompute");
        RecomputeEngine.WriteReportFiles(sessionDir, report);
        string jsonPath = Path.Combine(sessionDir, "recomputed.json");
        string textPath = Path.Combine(sessionDir, "recomputed.txt");
        string shaPath = Path.Combine(sessionDir, "recomputed.sha256");
        TestLog.Check(File.Exists(jsonPath) && File.Exists(textPath) && File.Exists(shaPath), "recompute.outputFilesWritten");
        using (JsonDocument parsed = JsonDocument.Parse(File.ReadAllText(jsonPath)))
        {
            TestLog.Check(parsed.RootElement.GetProperty("schema").GetString() == "A22-Recompute-v2", "recompute.outputJsonSchema");
        }

        string sidecar = File.ReadAllText(shaPath);
        TestLog.Check(sidecar.Contains(Sha256(File.ReadAllText(jsonPath)) + "  recomputed.json", StringComparison.Ordinal) &&
            sidecar.Contains(Sha256(File.ReadAllText(textPath)) + "  recomputed.txt", StringComparison.Ordinal), "recompute.sidecarHashBinding");
        TestLog.Check(File.ReadAllText(textPath).Contains("inputsMergedSha256=" + report.InputsMergedSha256, StringComparison.Ordinal), "recompute.textReportsInputHash");
        CheckNoForbiddenPaths(sessionDir, "recompute.evidenceHygiene");
        CheckRejectedBindings(context, document);
    }

    // 仅在已通过复算的会话副本上改动元数据，保留原始轨迹和计时。
    private static void CheckRejectedBindings(SelfTestContext context, SessionDocument document)
    {
        string directory = Path.Combine(context.Workspace, "recompute-invalid-bindings");
        CopyDirectory(context.MiniSessionDir, directory);
        string sessionPath = Path.Combine(directory, "session.json");
        string receiptPath = Path.Combine(directory, document.Runs[0].Dir, "receipt.json");
        CheckDuplicateField(directory, sessionPath, "\"armsRequested\":[\"F0\",\"F0\"],", "recompute.rejectDuplicateArmField");
        CheckDuplicateField(directory, receiptPath, "\"actualProviderKind\":\"Reference\",", "recompute.rejectShadowedReference");

        string session = File.ReadAllText(sessionPath);
        File.WriteAllText(sessionPath, session.Replace(document.FixtureHash, "", StringComparison.Ordinal));
        foreach (RunManifestEntry entry in document.Runs)
        {
            MutateReceipt(Path.Combine(directory, entry.Dir, "receipt.json"), value => value["fixtureHash"] = "");
        }

        TestLog.Check(TryRecomputeError(directory) == "InvalidDataException:session-binding-invalid",
            "recompute.rejectMatchingEmptyFixtureHashes");
    }

    private static void CheckDuplicateField(string directory, string path, string field, string label)
    {
        string original = File.ReadAllText(path);
        File.WriteAllText(path, original.Insert(1, field));
        bool rejected = false;
        try
        {
            RecomputeEngine.Recompute(directory);
        }
        catch (JsonException)
        {
            rejected = true;
        }

        File.WriteAllText(path, original);
        TestLog.Check(rejected, label);
    }

    /// <summary>自测独立读取的原始帧要点：臂、轮次、分段、毫秒时长与分配字节。</summary>
    private sealed class OracleFrame
    {
        public string Arm { get; set; } = "";
        public int Round { get; set; }
        public string Segment { get; set; } = "";
        public double DurationMs { get; set; }
        public double AllocatedBytes { get; set; }
        public long Tick { get; set; }
        public string CoverageDigest { get; set; } = "";
        public string OperationStatusDigest { get; set; } = "";
        public string EntityDigest { get; set; } = "";
        public string ObserverDigest { get; set; } = "";
        public long CallbackChanges { get; set; }
        public string CallbackChecksum { get; set; } = "";
    }

    /// <summary>自测独立统计结果：均值、最近秩分位、总体方差与极值，不调用复算器统计实现。</summary>
    private sealed class OracleStat
    {
        public int Count { get; set; }
        public double SumAll { get; set; }
        public double Min { get; set; }
        public double Mean { get; set; }
        public double P95 { get; set; }
        public double P99 { get; set; }
        public double Max { get; set; }
        public double Variance { get; set; }
        public double StdDev { get; set; }
    }

    private static List<OracleFrame> LoadOracleFrames(string sessionDir, SessionDocument document)
    {
        List<OracleFrame> frames = new();
        for (int i = 0; i < document.Runs.Count; i++)
        {
            RunManifestEntry entry = document.Runs[i];
            if (entry.Warmup)
            {
                continue;
            }

            string runDir = Path.Combine(sessionDir, entry.Dir);
            long frequency;
            using (JsonDocument receiptDoc = JsonDocument.Parse(File.ReadAllText(Path.Combine(runDir, "receipt.json"))))
            {
                frequency = receiptDoc.RootElement.GetProperty("stopwatchFrequency").GetInt64();
            }

            string[] lines = File.ReadAllLines(Path.Combine(runDir, "trace.jsonl"));
            for (int l = 0; l < lines.Length; l++)
            {
                if (lines[l].Length == 0)
                {
                    continue;
                }

                using JsonDocument frameDoc = JsonDocument.Parse(lines[l]);
                JsonElement root = frameDoc.RootElement;
                frames.Add(new OracleFrame
                {
                    Arm = entry.Arm,
                    Round = entry.Round,
                    Segment = root.GetProperty("segment").GetString() ?? "",
                    DurationMs = root.GetProperty("durationTicks").GetInt64() * 1000.0 / frequency,
                    AllocatedBytes = root.GetProperty("allocatedBytes").GetInt64(),
                    Tick = root.GetProperty("tick").GetInt64(),
                    CoverageDigest = root.GetProperty("coverageDigest").GetString() ?? "",
                    OperationStatusDigest = root.GetProperty("operationStatusDigest").GetString() ?? "",
                    EntityDigest = root.GetProperty("entityDigest").GetString() ?? "",
                    ObserverDigest = root.GetProperty("observerDigest").GetString() ?? "",
                    CallbackChanges = root.GetProperty("callbackChanges").GetInt64(),
                    CallbackChecksum = root.GetProperty("callbackChecksum").GetString() ?? ""
                });
            }
        }

        return frames;
    }

    private static List<string> OracleSegments(List<OracleFrame> frames)
    {
        string[] canonical = { "First", "Command", "Normal", "Due", "Peak" };
        List<string> list = new();
        for (int i = 0; i < canonical.Length; i++)
        {
            for (int f = 0; f < frames.Count; f++)
            {
                if (frames[f].Segment == canonical[i])
                {
                    list.Add(canonical[i]);
                    break;
                }
            }
        }

        return list;
    }

    private static OracleStat OracleStats(List<double> values)
    {
        double[] sorted = values.ToArray();
        Array.Sort(sorted);
        double sum = 0;
        for (int i = 0; i < sorted.Length; i++)
        {
            sum += sorted[i];
        }

        double mean = sum / sorted.Length;
        double sq = 0;
        for (int i = 0; i < sorted.Length; i++)
        {
            double d = sorted[i] - mean;
            sq += d * d;
        }

        double variance = sq / sorted.Length;
        return new OracleStat
        {
            Count = sorted.Length,
            SumAll = sum,
            Min = sorted[0],
            Mean = mean,
            P95 = OracleRank(sorted, 0.95),
            P99 = OracleRank(sorted, 0.99),
            Max = sorted[sorted.Length - 1],
            Variance = variance,
            StdDev = Math.Sqrt(variance)
        };
    }

    private static double OracleRank(double[] sorted, double percentile)
    {
        int index = (int)Math.Ceiling(percentile * sorted.Length) - 1;
        if (index < 0)
        {
            index = 0;
        }

        if (index >= sorted.Length)
        {
            index = sorted.Length - 1;
        }
        return sorted[index];
    }

    private static List<OracleFrame> OracleRoundFrames(List<OracleFrame> frames, string arm, int round)
    {
        List<OracleFrame> result = new();
        for (int i = 0; i < frames.Count; i++)
        {
            if (frames[i].Arm == arm && frames[i].Round == round)
            {
                result.Add(frames[i]);
            }
        }

        return result;
    }

    private static double OracleMetric(List<OracleFrame> frames, string arm, int round, string segment, string metric)
    {
        List<double> durations = new();
        List<double> allocations = new();
        for (int i = 0; i < frames.Count; i++)
        {
            OracleFrame frame = frames[i];
            if (frame.Arm == arm && frame.Round == round && frame.Segment == segment)
            {
                durations.Add(frame.DurationMs);
                allocations.Add(frame.AllocatedBytes);
            }
        }

        if (metric == "meanAllocatedBytes")
        {
            return OracleStats(allocations).Mean;
        }

        OracleStat stat = OracleStats(durations);
        if (metric == "meanMs")
        {
            return stat.Mean;
        }

        if (metric == "p95Ms")
        {
            return stat.P95;
        }

        if (metric == "p99Ms")
        {
            return stat.P99;
        }
        return stat.Max;
    }

    private static bool Close(double actual, double expected)
    {
        return Math.Abs(actual - expected) <= 1e-9 * (1.0 + Math.Abs(expected));
    }
}
