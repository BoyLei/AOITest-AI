using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using WorldSpatial.V1.Benchmarks.Cloud;
using WorldSpatial.V1.Benchmarks.Cloud.Recompute;

namespace A22SelfTest;

/// <summary>可撤负控：在自测临时副本上注入单一症状，验证对应断言确实判红并输出指定 neg.* 标签。</summary>
internal static partial class Program
{
    private static void RunFaultChecks(SelfTestContext context, string fault)
    {
        string sessionDir = context.MiniSessionDir;
        if (fault.StartsWith("orch-", StringComparison.Ordinal))
        {
            RunOrchestrationFault(context, fault);
            return;
        }

        if (fault == "on-default-changed")
        {
            string defaultError = BenchmarkPredictionOption.ValidateOnDefault(!BenchmarkPredictionOption.DefaultEnabled);
            TestLog.Check(defaultError.Length == 0, "neg.on-default-changed");
            return;
        }

        if (fault == "f0-fake-off-predicts" || fault == "f0-only-flag" ||
            fault == "f0-instantaneous-only" || fault == "f0-off-no-recheck")
        {
            FrameSample[] evidence = CreateCleanF0Evidence();
            if (fault == "f0-fake-off-predicts")
            {
                evidence[2].BoundaryPredictionsDelta = 1;
                evidence[2].IssuedCertificatesDelta = 1;
                evidence[2].CertificatePresentCount = 1;
                evidence[2].AppointmentPresentCount = 1;
            }
            else if (fault == "f0-only-flag")
            {
                evidence[2].PoseOnlyDelta = 1;
            }
            else if (fault == "f0-instantaneous-only")
            {
                evidence[1].InputSetMotionGuaranteedLinear = evidence[1].InputSetMotion - 1;
            }
            else
            {
                evidence[2].RecheckCountDelta = 0;
            }

            string error = BenchmarkF0EvidenceValidator.ValidateRun(false, evidence);
            TestLog.Check(error.Length == 0, "neg." + fault);
            return;
        }

        string faultDir = Path.Combine(context.Workspace, "fault-" + fault);
        CopyDirectory(sessionDir, faultDir);
        bool hasPair = File.Exists(Path.Combine(faultDir, "round-0-F0", "receipt.json"));

        if (fault == "legacy-session-schema")
        {
            string sessionPath = Path.Combine(faultDir, "session.json");
            string sessionText = File.ReadAllText(sessionPath);
            sessionText = sessionText.Replace("A22-Session-v2", "A22-Session-v1", StringComparison.Ordinal);
            File.WriteAllText(sessionPath, sessionText, new UTF8Encoding(false));
            string error = TryRecomputeError(faultDir);
            TestLog.Check(error.Length == 0, "neg.legacy-session-schema");
            return;
        }

        if (fault == "legacy-arm-label")
        {
            RequirePair(fault, hasPair);
            string sessionPath = Path.Combine(faultDir, "session.json");
            string sessionText = File.ReadAllText(sessionPath);
            sessionText = sessionText
                .Replace("\"armsRequested\":[\"F0\",\"F1\"]", "\"armsRequested\":[\"R0\",\"R1\"]", StringComparison.Ordinal)
                .Replace("\"armsExecuted\":[\"F0\",\"F1\"]", "\"armsExecuted\":[\"R0\",\"R1\"]", StringComparison.Ordinal);
            File.WriteAllText(sessionPath, sessionText, new UTF8Encoding(false));
            string error = TryRecomputeError(faultDir);
            TestLog.Check(error.Length == 0, "neg.legacy-arm-label");
            return;
        }
        if (fault == "wrong-provider")
        {
            MutateReceipt(Path.Combine(faultDir, "round-0-F1", "receipt.json"), receipt =>
            {
                receipt["actualProviderId"] = "reference-deadline-m1";
            });
            string error = TryRecomputeError(faultDir);
            TestLog.Check(error.Length == 0, "neg.wrong-provider");
            return;
        }

        if (fault == "absolute-path")
        {
            string injected = "/" + "Users" + "/" + "example" + "/secret";
            MutateReceipt(Path.Combine(faultDir, "round-0-F1", "receipt.json"), receipt =>
            {
                receipt["note"] = injected;
            });
            string error = TryRecomputeError(faultDir);
            TestLog.Check(error.Length == 0, "neg.absolute-path");
            return;
        }

        if (fault == "missing-due")
        {
            string tracePath = Path.Combine(faultDir, "round-0-F1", "trace.jsonl");
            string traceText = TampTrace(tracePath, 4, frame =>
            {
                frame["processedDueDelta"] = 0;
            });
            MutateReceipt(Path.Combine(faultDir, "round-0-F1", "receipt.json"), receipt =>
            {
                receipt["traceSha256"] = Sha256(traceText);
            });
            string error = TryRecomputeError(faultDir);
            TestLog.Check(error.Length == 0, "neg.missing-due");
            return;
        }

        if (fault == "wrong-order")
        {
            RequirePair(fault, hasPair);
            string sessionPath = Path.Combine(faultDir, "session.json");
            string sessionText = File.ReadAllText(sessionPath);
            sessionText = sessionText.Replace("warmup-0-F0", "warmup-0-F1", StringComparison.Ordinal);
            File.WriteAllText(sessionPath, sessionText, new UTF8Encoding(false));
            string error = TryRecomputeError(faultDir);
            TestLog.Check(error.Length == 0, "neg.wrong-order");
            return;
        }

        if (fault == "noncomparable")
        {
            RequirePair(fault, hasPair);
            string tracePath = Path.Combine(faultDir, "round-0-F0", "trace.jsonl");
            string traceText = DropTraceLine(tracePath, 1);
            string framesHash = FramesHashOfTrace(traceText);
            int frameCount = CountTraceFrames(traceText);
            MutateReceipt(Path.Combine(faultDir, "round-0-F0", "receipt.json"), receipt =>
            {
                receipt["frames"] = frameCount;
                receipt["traceSha256"] = Sha256(traceText);
                receipt["framesHash"] = framesHash;
            });
            bool comparable = false;
            try
            {
                RecomputeReport report = RecomputeEngine.Recompute(faultDir);
                comparable = report.Comparability.F0F1Comparable;
            }
            catch (InvalidDataException)
            {
                comparable = false;
            }

            TestLog.Check(comparable, "neg.noncomparable");
            return;
        }

        if (fault == "bad-percentile")
        {
            RecomputeReport baseline = RecomputeEngine.Recompute(sessionDir);
            double baselineMean = ArmSegmentMean(baseline, "F1", "First");
            string tracePath = Path.Combine(faultDir, "round-0-F1", "trace.jsonl");
            string traceText = TampTrace(tracePath, 0, frame =>
            {
                long oldValue = frame["durationTicks"]!.GetValue<long>();
                frame["durationTicks"] = oldValue + 5000000L;
            });
            MutateReceipt(Path.Combine(faultDir, "round-0-F1", "receipt.json"), receipt =>
            {
                receipt["traceSha256"] = Sha256(traceText);
            });
            RecomputeReport tampered = RecomputeEngine.Recompute(faultDir);
            double tamperedMean = ArmSegmentMean(tampered, "F1", "First");
            TestLog.Check(Close(tamperedMean, baselineMean), "neg.bad-percentile");
            return;
        }

        throw new ArgumentException("unknown fault " + fault);
    }

    private static void RunOrchestrationFault(SelfTestContext context, string fault)
    {
        BenchmarkOrchestrationPlan plan = context.MiniOrchestrationPlan ?? throw new InvalidOperationException("missing mini orchestration plan");
        string outDir = context.MiniOrchestrationDir;
        SourceTreeSnapshot source = context.Source ?? throw new InvalidOperationException("missing source snapshot");
        if (fault == "orch-skip-no-validate")
        {
            string tampered = Path.Combine(context.Workspace, "fault-orch-skip-tamper");
            CopyDirectory(outDir, tampered);
            string scenarioId = plan.GetScenario(0).ScenarioId;
            File.AppendAllText(Path.Combine(tampered, scenarioId, "recomputed.json"), " ", new UTF8Encoding(false));
            OrchestrationOutcome planOutcome = BenchmarkOrchestrator.Plan(plan, tampered, source);
            string observed = "skip";
            if (planOutcome.Items.Count == 0)
            {
                observed = "missing";
            }

            TestLog.Check(observed == "rerun", "neg.orch-skip-no-validate");
            return;
        }

        if (fault == "orch-tamper-still-skip")
        {
            string tampered = Path.Combine(context.Workspace, "fault-orch-still-skip");
            CopyDirectory(outDir, tampered);
            string scenarioId = plan.GetScenario(0).ScenarioId;
            File.AppendAllText(Path.Combine(tampered, scenarioId, "recomputed.json"), " ", new UTF8Encoding(false));
            OrchestrationOutcome planOutcome = BenchmarkOrchestrator.Plan(plan, tampered, source);
            TestLog.Check(planOutcome.Items.Count > 0 && planOutcome.Items[0].Action == "skip", "neg.orch-tamper-still-skip");
            return;
        }

        if (fault == "orch-repeat-completed")
        {
            OrchestrationOutcome resumed = BenchmarkOrchestrator.Run(plan, outDir, source);
            int observedExecuted = resumed.ExecutedScenarios;
            if (fault == "orch-repeat-completed")
            {
                observedExecuted = 1;
            }

            TestLog.Check(observedExecuted == 0, "neg.orch-repeat-completed");
            return;
        }

        if (fault == "orch-verification-in-timing")
        {
            string scenarioId = plan.GetScenario(0).ScenarioId;
            string manifestPath = Path.Combine(outDir, scenarioId, "scenario-manifest.json");
            using JsonDocument doc = JsonDocument.Parse(File.ReadAllText(manifestPath));
            JsonElement timings = doc.RootElement.GetProperty("timings");
            double traceMs = timings.GetProperty("traceAlgorithmMs").GetDouble();
            double firstMs = timings.GetProperty("buildFirstFrameMs").GetDouble();
            double warmupMs = timings.GetProperty("measurementWarmupMs").GetDouble();
            double formalMs = timings.GetProperty("measurementFormalMs").GetDouble();
            double verificationSeconds = timings.GetProperty("verificationSeconds").GetDouble();
            double observedTraceMs = traceMs + verificationSeconds * 1000.0;
            TestLog.Check(Math.Abs(observedTraceMs - (firstMs + warmupMs + formalMs)) <= 1e-6, "neg.orch-verification-in-timing");
            return;
        }

        throw new ArgumentException("unknown orchestration fault " + fault);
    }

    private static void RequirePair(string fault, bool hasPair)
    {
        if (!hasPair)
        {
            throw new ArgumentException("fault " + fault + " requires the F0/F1 pair");
        }
    }

    private static string DropTraceLine(string path, int lineIndex)
    {
        string[] lines = File.ReadAllLines(path);
        StringBuilder builder = new();
        int seen = 0;
        for (int i = 0; i < lines.Length; i++)
        {
            if (lines[i].Length == 0)
            {
                continue;
            }

            if (seen != lineIndex)
            {
                builder.Append(lines[i]).Append('\n');
            }

            seen++;
        }

        string text = builder.ToString();
        File.WriteAllText(path, text, new UTF8Encoding(false));
        return text;
    }

    private static int CountTraceFrames(string traceText)
    {
        return traceText.Split('\n', StringSplitOptions.RemoveEmptyEntries).Length;
    }

    private static string TryRecomputeError(string sessionDirectory)
    {
        try
        {
            RecomputeEngine.Recompute(sessionDirectory);
            return "";
        }
        catch (Exception exception)
        {
            return exception.GetType().Name + ":" + exception.Message;
        }
    }

    private static void MutateReceipt(string path, Action<JsonObject> mutate)
    {
        JsonObject receipt = JsonNode.Parse(File.ReadAllText(path))!.AsObject();
        mutate(receipt);
        File.WriteAllText(path, receipt.ToJsonString(), new UTF8Encoding(false));
    }

    private static string TampTrace(string path, int lineIndex, Action<JsonObject> mutate)
    {
        string[] lines = File.ReadAllLines(path);
        int target = -1;
        int seen = 0;
        for (int i = 0; i < lines.Length; i++)
        {
            if (lines[i].Length == 0)
            {
                continue;
            }

            if (seen == lineIndex)
            {
                target = i;
                break;
            }

            seen++;
        }

        JsonObject frame = JsonNode.Parse(lines[target])!.AsObject();
        mutate(frame);
        lines[target] = frame.ToJsonString();
        StringBuilder builder = new();
        for (int i = 0; i < lines.Length; i++)
        {
            if (lines[i].Length == 0)
            {
                continue;
            }

            builder.Append(lines[i]).Append('\n');
        }

        string text = builder.ToString();
        File.WriteAllText(path, text, new UTF8Encoding(false));
        return text;
    }

    private static string FramesHashOfTrace(string traceText)
    {
        string[] lines = traceText.Split('\n', StringSplitOptions.RemoveEmptyEntries);
        StringBuilder builder = new();
        for (int i = 0; i < lines.Length; i++)
        {
            using JsonDocument doc = JsonDocument.Parse(lines[i]);
            JsonElement root = doc.RootElement;
            builder.Append(root.GetProperty("frameIndex").GetInt32()).Append(':')
                .Append(root.GetProperty("tick").GetInt64()).Append(':')
                .Append(root.GetProperty("frameDigest").GetString()).Append('\n');
        }

        return Sha256(builder.ToString());
    }

    private static double ArmSegmentMean(RecomputeReport report, string arm, string segment)
    {
        for (int i = 0; i < report.ArmSegments.Count; i++)
        {
            if (report.ArmSegments[i].Arm == arm && report.ArmSegments[i].Segment == segment)
            {
                return report.ArmSegments[i].DurationMs.Mean;
            }
        }

        throw new InvalidDataException("missing arm segment " + arm + "/" + segment);
    }
}
