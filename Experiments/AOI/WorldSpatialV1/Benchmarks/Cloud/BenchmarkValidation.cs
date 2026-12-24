using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;

namespace WorldSpatial.V1.Benchmarks.Cloud;

/// <summary>基准轮次与预热顺序：固定种子多轮，偶数轮旋转正序、奇数轮同旋转反序，并记录实际清单。</summary>
public static class SessionOrder
{
    public static BenchmarkArmId[] WarmupOrder(BenchmarkArmId[] requested)
    {
        Validate(requested);
        BenchmarkArmId[] copy = new BenchmarkArmId[requested.Length];
        Array.Copy(requested, copy, requested.Length);
        return copy;
    }

    public static BenchmarkArmId[] RoundOrder(BenchmarkArmId[] requested, int round)
    {
        Validate(requested);
        if (round < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(round));
        }

        int n = requested.Length;
        int start = (round / 2) % n;
        BenchmarkArmId[] order = new BenchmarkArmId[n];
        for (int i = 0; i < n; i++)
        {
            order[i] = requested[(start + i) % n];
        }

        if (round % 2 != 0)
        {
            Array.Reverse(order);
        }

        return order;
    }

    private static void Validate(BenchmarkArmId[] requested)
    {
        if (requested == null || requested.Length == 0)
        {
            throw new ArgumentException("at least one arm is required", nameof(requested));
        }

        HashSet<BenchmarkArmId> seen = new();
        for (int i = 0; i < requested.Length; i++)
        {
            // 目录外枚举值必须立即拒绝，不能靠旧长度 3 的布尔数组越界来隐式拦截。
            BenchmarkArmCatalog.Get(requested[i]);
            if (!seen.Add(requested[i]))
            {
                throw new ArgumentException("duplicate arm", nameof(requested));
            }
        }
    }
}

/// <summary>从 trace.jsonl 独立读取的逐帧结构与语义要点：用于 F0/F1 同源配对核对与差异披露，不含计时。</summary>
public sealed class TraceFrameEssence
{
    public int FrameIndex { get; set; }
    public long Tick { get; set; }
    public string Segment { get; set; } = "";
    public long ExpectedDue { get; set; }
    public long ProcessedDueDelta { get; set; }
    public string OperationStatusDigest { get; set; } = "";
    public string EntityDigest { get; set; } = "";
    public string ObserverDigest { get; set; } = "";
    public string FrameDigest { get; set; } = "";
    public string FirstDifference { get; set; } = "";
}

/// <summary>产品运行器内的原始 trace 读取与 F0/F1 同源配对结构核对；到期计数、覆盖与语义差异由复算器独立披露。</summary>
public static class TraceComparison
{
    public static List<TraceFrameEssence> ReadTrace(string path)
    {
        if (!File.Exists(path))
        {
            throw new FileNotFoundException("trace.jsonl missing", path);
        }

        List<TraceFrameEssence> frames = new();
        string[] lines = File.ReadAllLines(path);
        for (int i = 0; i < lines.Length; i++)
        {
            if (lines[i].Length == 0)
            {
                continue;
            }

            using JsonDocument document = JsonDocument.Parse(lines[i]);
            JsonElement root = document.RootElement;
            if (root.GetProperty("recordType").GetString() != "frame")
            {
                throw new InvalidDataException("unexpected trace recordType at line " + (i + 1));
            }

            frames.Add(new TraceFrameEssence
            {
                FrameIndex = root.GetProperty("frameIndex").GetInt32(),
                Tick = root.GetProperty("tick").GetInt64(),
                Segment = root.GetProperty("segment").GetString() ?? "",
                ExpectedDue = root.GetProperty("expectedDue").GetInt64(),
                ProcessedDueDelta = root.GetProperty("processedDueDelta").GetInt64(),
                OperationStatusDigest = root.GetProperty("operationStatusDigest").GetString() ?? "",
                EntityDigest = root.GetProperty("entityDigest").GetString() ?? "",
                ObserverDigest = root.GetProperty("observerDigest").GetString() ?? "",
                FrameDigest = root.GetProperty("frameDigest").GetString() ?? "",
                FirstDifference = root.GetProperty("firstDifference").GetString() ?? ""
            });
        }

        return frames;
    }

    public static string ValidateProviderAndStatus(RunReceipt receipt, BenchmarkArmSpec arm)
    {
        if (receipt.Arm != arm.Label)
        {
            return "arm-label";
        }

        if (receipt.PredictionEnabled != arm.PredictionEnabled || !receipt.PredictionOptionAvailable ||
            receipt.AppliedPredictionEnabled != arm.PredictionEnabled)
        {
            return "prediction-flag";
        }

        if (receipt.RequestedProvider != arm.RequestedProvider.ToString())
        {
            return "requested-provider";
        }

        if (receipt.ActualProviderKind != arm.RequestedProvider.ToString())
        {
            return "actual-provider-kind";
        }

        if (receipt.ActualProviderId != arm.ExpectedProviderId)
        {
            return "actual-provider-id";
        }

        if (!receipt.ProviderExpected || receipt.ProviderSwitched || receipt.ProviderSwitchFrame != -1)
        {
            return "provider-switch";
        }

        if (receipt.Status != "Completed" || receipt.ExitCode != 0 || receipt.FirstDifference.Length != 0)
        {
            return "run-first-difference";
        }

        return "";
    }

    /// <summary>
    /// F0/F1 同源配对结构核对：A 为 F0（关预测）、B 为 F1（开预测）；只要求同源绑定、同真实 provider、
    /// 预测旗标正确、两次运行均正常退出、帧数一致且逐帧序号对齐；到期计数、覆盖与语义摘要按预测策略可不同，
    /// 不在此处判等，由独立复算单独披露。
    /// </summary>
    public static PairComparison CompareFrames(
        string runA,
        RunReceipt receiptA,
        List<TraceFrameEssence> framesA,
        string runB,
        RunReceipt receiptB,
        List<TraceFrameEssence> framesB,
        int round)
    {
        PairComparison pair = new()
        {
            Round = round,
            RunA = runA,
            RunB = runB,
            Comparable = false,
            Mismatch = ""
        };
        if (receiptA.PredictionEnabled || !receiptB.PredictionEnabled)
        {
            pair.Mismatch = "prediction-flag-mismatch";
            return pair;
        }

        if (receiptA.FixtureHash != receiptB.FixtureHash || receiptA.ScriptSha256 != receiptB.ScriptSha256 ||
            receiptA.SourceTreeSha256 != receiptB.SourceTreeSha256)
        {
            pair.Mismatch = "binding-mismatch";
            return pair;
        }

        if (receiptA.ActualProviderKind != receiptB.ActualProviderKind || receiptA.ActualProviderId != receiptB.ActualProviderId)
        {
            pair.Mismatch = "provider-mismatch";
            return pair;
        }

        if (receiptA.ExitCode != 0 || receiptB.ExitCode != 0 || framesA.Count == 0 || framesA.Count != framesB.Count)
        {
            pair.Mismatch = "run-or-frame-count";
            return pair;
        }

        for (int i = 0; i < framesA.Count; i++)
        {
            TraceFrameEssence a = framesA[i];
            TraceFrameEssence b = framesB[i];
            if (a.FrameIndex != i || b.FrameIndex != i || a.Tick != b.Tick || a.Segment != b.Segment)
            {
                pair.Mismatch = "frame-" + i + ".order";
                return pair;
            }
        }

        pair.Comparable = true;
        return pair;
    }
}

/// <summary>
/// F0 关预测证据门：确认输入仍为 GuaranteedLinear，Boundary/Issued/Certificate/PredictionAppointment 均为零，
/// 且每个普通样本都触发实际重核（Recheck 计数）而不是 PoseOnly；返回固定失败码或空串。
/// </summary>
public static class BenchmarkF0EvidenceValidator
{
    public static string ValidateRun(bool predictionEnabled, IReadOnlyList<FrameSample> samples)
    {
        if (predictionEnabled)
        {
            return "";
        }

        if (samples == null || samples.Count == 0)
        {
            return "no-frames";
        }

        for (int i = 0; i < samples.Count; i++)
        {
            FrameSample frame = samples[i];
            if (frame.InputSetMotionGuaranteedLinear != frame.InputSetMotion)
            {
                return "not-guaranteed-linear";
            }

            if (frame.PoseOnlyDelta != 0)
            {
                return "off-pose-only";
            }

            if (frame.BoundaryPredictionsDelta != 0)
            {
                return "off-boundary-prediction";
            }

            if (frame.IssuedCertificatesDelta != 0)
            {
                return "off-issued-certificate";
            }

            if (frame.CertificatePresentCount != 0)
            {
                return "off-certificate-present";
            }

            if (frame.AppointmentPresentCount != 0)
            {
                return "off-prediction-appointment";
            }

            if (frame.RecheckSamplesDelta != frame.InputSetPosition)
            {
                return "off-sample-recheck-mismatch";
            }

            if (frame.RecheckCountDelta < frame.InputSetPosition)
            {
                return "off-no-actual-recheck";
            }

            if (frame.ProcessedDueDelta != 0)
            {
                return "off-due-processed";
            }
        }

        return "";
    }
}
