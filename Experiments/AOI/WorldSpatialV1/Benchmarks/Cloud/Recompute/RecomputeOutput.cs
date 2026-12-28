using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;

namespace WorldSpatial.V1.Benchmarks.Cloud.Recompute;

/// <summary>独立复算报告序列化：确定性 JSON/文本输出与哈希绑定，不写绝对路径或候选自证统计。</summary>
public sealed partial class RecomputeReport
{
    public string ToJson()
    {
        StringBuilder b = new();
        b.Append("{\"schema\":");
        Quoted(b, Schema);
        b.Append(",\"taskId\":");
        Quoted(b, TaskId);
        b.Append(",\"scenarioId\":");
        Quoted(b, ScenarioId);
        b.Append(",\"fixtureHash\":");
        Quoted(b, FixtureHash);
        b.Append(",\"scriptSha256\":");
        Quoted(b, ScriptSha256);
        b.Append(",\"sourceTreeSha256\":");
        Quoted(b, SourceTreeSha256);
        b.Append(",\"localSmoke\":").Append(LocalSmoke ? "true" : "false");
        b.Append(",\"p01Eligible\":").Append(P01Eligible ? "true" : "false");
        b.Append(",\"environmentClass\":");
        Quoted(b, EnvironmentClass);
        b.Append(",\"p01Conclusion\":");
        Quoted(b, P01Conclusion);
        b.Append(",\"formulaVersion\":");
        Quoted(b, FormulaVersion);
        b.Append(",\"meanFormula\":");
        Quoted(b, MeanFormula);
        b.Append(",\"percentileFormula\":");
        Quoted(b, PercentileFormula);
        b.Append(",\"varianceFormula\":");
        Quoted(b, VarianceFormula);
        b.Append(",\"validation\":");
        Quoted(b, Validation);
        b.Append(",\"hygiene\":");
        Quoted(b, Hygiene);
        b.Append(",\"sessionSha256\":");
        Quoted(b, SessionSha256);
        b.Append(",\"inputsMergedSha256\":");
        Quoted(b, InputsMergedSha256);
        b.Append(",\"f0CoverageDisclosure\":");
        Quoted(b, F0CoverageDisclosure);
        b.Append(",\"comparability\":{");
        b.Append("\"f0f1Comparable\":").Append(Comparability.F0F1Comparable ? "true" : "false");
        b.Append(",\"sessionDeclaredComparable\":").Append(Comparability.SessionDeclaredComparable ? "true" : "false");
        b.Append(",\"matchesSession\":").Append(Comparability.MatchesSession ? "true" : "false");
        b.Append(",\"comparedRounds\":").Append(Comparability.ComparedRounds);
        b.Append(",\"summary\":");
        Quoted(b, Comparability.Summary);
        b.Append(",\"mismatches\":[");
        for (int i = 0; i < Comparability.Mismatches.Count; i++)
        {
            if (i > 0)
            {
                b.Append(',');
            }
            Quoted(b, Comparability.Mismatches[i]);
        }

        b.Append("]}");
        b.Append(",\"f0f1\":{");
        b.Append("\"available\":").Append(F0F1.Available ? "true" : "false");
        b.Append(",\"comparedRounds\":").Append(F0F1.ComparedRounds);
        b.Append(",\"coverageMatches\":").Append(F0F1.CoverageMatches ? "true" : "false");
        b.Append(",\"semanticMatches\":").Append(F0F1.SemanticMatches ? "true" : "false");
        b.Append(",\"summary\":");
        Quoted(b, F0F1.Summary);
        b.Append(",\"coverageDiffFrames\":[");
        for (int i = 0; i < F0F1.CoverageDiffFrames.Count; i++)
        {
            if (i > 0)
            {
                b.Append(',');
            }

            Quoted(b, F0F1.CoverageDiffFrames[i]);
        }

        b.Append("],\"semanticDiffFrames\":[");
        for (int i = 0; i < F0F1.SemanticDiffFrames.Count; i++)
        {
            if (i > 0)
            {
                b.Append(',');
            }

            Quoted(b, F0F1.SemanticDiffFrames[i]);
        }

        b.Append("]}");
        b.Append(",\"receiptSha256ByRun\":");
        AppendStringMap(b, ReceiptSha256ByRun);
        b.Append(",\"traceSha256ByRun\":");
        AppendStringMap(b, TraceSha256ByRun);
        b.Append(",\"armSegments\":[");
        for (int i = 0; i < ArmSegments.Count; i++)
        {
            if (i > 0)
            {
                b.Append(',');
            }
            AppendArmSegment(b, ArmSegments[i]);
        }

        b.Append("],\"deltas\":[");
        for (int i = 0; i < Deltas.Count; i++)
        {
            if (i > 0)
            {
                b.Append(',');
            }
            AppendDelta(b, Deltas[i]);
        }

        b.Append("]}");
        return b.ToString();
    }

    public string ToText()
    {
        StringBuilder b = new();
        b.Append("A22 independent recompute report\n");
        b.Append("schema=").Append(Schema).Append(" taskId=").Append(TaskId).Append('\n');
        b.Append("scenario=").Append(ScenarioId).Append(" fixtureHash=").Append(FixtureHash).Append('\n');
        b.Append("scriptSha256=").Append(ScriptSha256).Append(" sourceTreeSha256=").Append(SourceTreeSha256).Append('\n');
        b.Append("localSmoke=").Append(LocalSmoke ? "true" : "false")
            .Append(" p01Eligible=").Append(P01Eligible ? "true" : "false")
            .Append(" conclusion=").Append(P01Conclusion).Append('\n');
        b.Append("formula=").Append(FormulaVersion).Append(" mean=").Append(MeanFormula)
            .Append(" percentile=").Append(PercentileFormula).Append(" variance=").Append(VarianceFormula).Append('\n');
        b.Append("sessionSha256=").Append(SessionSha256).Append('\n');
        b.Append("inputsMergedSha256=").Append(InputsMergedSha256).Append('\n');
        b.Append("comparability f0f1=").Append(Comparability.F0F1Comparable ? "true" : "false")
            .Append(" sessionDeclared=").Append(Comparability.SessionDeclaredComparable ? "true" : "false")
            .Append(" matchesSession=").Append(Comparability.MatchesSession ? "true" : "false")
            .Append(" rounds=").Append(Comparability.ComparedRounds).Append(" summary=").Append(Comparability.Summary).Append('\n');
        b.Append("f0CoverageDisclosure=").Append(F0CoverageDisclosure).Append('\n');
        b.Append("f0f1 available=").Append(F0F1.Available ? "true" : "false")
            .Append(" rounds=").Append(F0F1.ComparedRounds)
            .Append(" coverageMatches=").Append(F0F1.CoverageMatches ? "true" : "false")
            .Append(" semanticMatches=").Append(F0F1.SemanticMatches ? "true" : "false")
            .Append(" coverageDiffFrames=").Append(F0F1.CoverageDiffFrames.Count)
            .Append(" semanticDiffFrames=").Append(F0F1.SemanticDiffFrames.Count)
            .Append(" summary=").Append(F0F1.Summary).Append('\n');
        for (int i = 0; i < ArmSegments.Count; i++)
        {
            RecomputeArmSegment s = ArmSegments[i];
            b.Append("armSegment arm=").Append(s.Arm).Append(" segment=").Append(s.Segment)
                .Append(" n=").Append(s.Count)
                .Append(" meanMs=").Append(D(s.DurationMs.Mean))
                .Append(" p95Ms=").Append(D(s.DurationMs.P95))
                .Append(" p99Ms=").Append(D(s.DurationMs.P99))
                .Append(" maxMs=").Append(D(s.DurationMs.Max))
                .Append(" minMs=").Append(D(s.DurationMs.Min))
                .Append(" variance=").Append(D(s.DurationMs.Variance))
                .Append(" stdDev=").Append(D(s.DurationMs.StdDev))
                .Append(" meanAllocatedBytes=").Append(D(s.MeanAllocatedBytes))
                .Append(" totalAllocatedBytes=").Append(s.TotalAllocatedBytes)
                .Append(" maxAllocatedBytes=").Append(s.MaxAllocatedBytes).Append('\n');
        }

        for (int i = 0; i < Deltas.Count; i++)
        {
            DeltaPairReport d = Deltas[i];
            for (int m = 0; m < d.Metrics.Count; m++)
            {
                DeltaMetric metric = d.Metrics[m];
                if (!metric.Available)
                {
                    b.Append("delta pair=").Append(d.Pair).Append(" segment=").Append(d.Segment)
                        .Append(" metric=").Append(metric.Metric)
                        .Append(" unavailable reason=").Append(metric.UnavailableReason).Append('\n');
                }
                else
                {
                    b.Append("delta pair=").Append(d.Pair).Append(" segment=").Append(d.Segment)
                        .Append(" metric=").Append(metric.Metric)
                        .Append(" pairedRounds=").Append(metric.PairedRounds)
                        .Append(" meanDelta=").Append(D(metric.MeanDelta))
                        .Append(" minDelta=").Append(D(metric.MinDelta))
                        .Append(" maxDelta=").Append(D(metric.MaxDelta)).Append('\n');
                }
            }
        }

        return b.ToString();
    }

    private static void AppendArmSegment(StringBuilder b, RecomputeArmSegment segment)
    {
        b.Append("{\"arm\":");
        Quoted(b, segment.Arm);
        b.Append(",\"segment\":");
        Quoted(b, segment.Segment);
        b.Append(",\"count\":").Append(segment.Count);
        b.Append(",\"durationMs\":");
        AppendStats(b, segment.DurationMs);
        b.Append(",\"allocatedBytes\":{\"mean\":").Append(D(segment.MeanAllocatedBytes))
            .Append(",\"total\":").Append(segment.TotalAllocatedBytes)
            .Append(",\"max\":").Append(segment.MaxAllocatedBytes).Append('}');
        b.Append(",\"counters\":");
        AppendLongMap(b, segment.CounterTotals);
        b.Append('}');
    }

    private static void AppendStats(StringBuilder b, StatsView stats)
    {
        b.Append("{\"min\":").Append(D(stats.Min))
            .Append(",\"mean\":").Append(D(stats.Mean))
            .Append(",\"p95\":").Append(D(stats.P95))
            .Append(",\"p99\":").Append(D(stats.P99))
            .Append(",\"max\":").Append(D(stats.Max))
            .Append(",\"variance\":").Append(D(stats.Variance))
            .Append(",\"stdDev\":").Append(D(stats.StdDev))
            .Append(",\"sortedSamples\":[");
        for (int i = 0; i < stats.SortedSamples.Length; i++)
        {
            if (i > 0)
            {
                b.Append(',');
            }
            b.Append(D(stats.SortedSamples[i]));
        }

        b.Append("]}");
    }

    private static void AppendDelta(StringBuilder b, DeltaPairReport delta)
    {
        b.Append("{\"pair\":");
        Quoted(b, delta.Pair);
        b.Append(",\"armA\":");
        Quoted(b, delta.ArmA);
        b.Append(",\"armB\":");
        Quoted(b, delta.ArmB);
        b.Append(",\"segment\":");
        Quoted(b, delta.Segment);
        b.Append(",\"metrics\":[");
        for (int i = 0; i < delta.Metrics.Count; i++)
        {
            if (i > 0)
            {
                b.Append(',');
            }
            DeltaMetric metric = delta.Metrics[i];
            b.Append("{\"metric\":");
            Quoted(b, metric.Metric);
            b.Append(",\"available\":").Append(metric.Available ? "true" : "false");
            b.Append(",\"pairedRounds\":").Append(metric.PairedRounds);
            b.Append(",\"meanDelta\":").Append(metric.Available ? D(metric.MeanDelta) : "null");
            b.Append(",\"minDelta\":").Append(metric.Available ? D(metric.MinDelta) : "null");
            b.Append(",\"maxDelta\":").Append(metric.Available ? D(metric.MaxDelta) : "null");
            b.Append(",\"unavailableReason\":");
            Quoted(b, metric.UnavailableReason);
            b.Append(",\"perRound\":[");
            for (int r = 0; r < metric.PerRound.Count; r++)
            {
                if (r > 0)
                {
                    b.Append(',');
                }
                RoundDelta row = metric.PerRound[r];
                b.Append("{\"round\":").Append(row.Round)
                    .Append(",\"armA\":").Append(D(row.ArmA))
                    .Append(",\"armB\":").Append(D(row.ArmB))
                    .Append(",\"delta\":").Append(D(row.Delta)).Append('}');
            }

            b.Append("]}");
        }

        b.Append("]}");
    }

    private static void AppendStringMap(StringBuilder b, Dictionary<string, string> map)
    {
        List<string> keys = new(map.Keys);
        keys.Sort(StringComparer.Ordinal);
        b.Append('{');
        for (int i = 0; i < keys.Count; i++)
        {
            if (i > 0)
            {
                b.Append(',');
            }
            Quoted(b, keys[i]);
            b.Append(':');
            Quoted(b, map[keys[i]]);
        }

        b.Append('}');
    }

    private static void AppendLongMap(StringBuilder b, Dictionary<string, long> map)
    {
        List<string> keys = new(map.Keys);
        keys.Sort(StringComparer.Ordinal);
        b.Append('{');
        for (int i = 0; i < keys.Count; i++)
        {
            if (i > 0)
            {
                b.Append(',');
            }
            Quoted(b, keys[i]);
            b.Append(':').Append(map[keys[i]]);
        }

        b.Append('}');
    }

    private static string D(double value)
    {
        return value.ToString("R", CultureInfo.InvariantCulture);
    }

    private static void Quoted(StringBuilder b, string value)
    {
        b.Append('"');
        for (int i = 0; i < value.Length; i++)
        {
            char c = value[i];
            if (c == '"' || c == '\\')
            {
                b.Append('\\').Append(c);
            }
            else if (c < 0x20)
            {
                b.Append("\\u").Append(((int)c).ToString("x4", CultureInfo.InvariantCulture));
            }
            else
            {
                b.Append(c);
            }
        }

        b.Append('"');
    }
}
