using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using WorldSpatial.V1.Contracts;
using WorldSpatial.V1.Deadline;
using WorldSpatial.V1.Geometry;
using WorldSpatial.V1.Integration.Deadline;
using WorldSpatial.V1.Ports;
using WorldSpatial.V1.Prediction.Safety;
using WorldSpatial.V1.Publication;

namespace A23R0Independent;

/// <summary>独立断言失败异常：携带命中的断言标签与实测摘要，供正常档与测试侧负控统一报告。</summary>
internal sealed class AssertionFailureException : Exception
{
    public AssertionFailureException(string label, string detail)
        : base("ASSERT_FAIL " + label + " | actual=" + detail)
    {
        Label = label;
        Detail = detail;
    }

    public string Label { get; }

    public string Detail { get; }
}

/// <summary>测试侧唯一可撤负控开关；仅改变独立测试自己的选项、夹具或观察适配，不替换产品与真实依赖。</summary>
internal static class Fault
{
    private static string active = "none";

    public static string Active => active;

    public static void Set(string name)
    {
        active = string.IsNullOrEmpty(name) ? "none" : name;
    }

    public static bool Is(string name)
    {
        return string.Equals(active, name, StringComparison.Ordinal);
    }
}

/// <summary>独立断言与原始证据记录器：逐条输出 PASS/FAIL 与实际计数，并写入运行日志、trace 与 receipt。</summary>
internal static class Check
{
    private static int assertionCount;
    private static int providerStart;
    private static string providerTag = "";
    private static string outputDir = "";
    private static readonly Dictionary<string, int> caseCounts = new(StringComparer.Ordinal);

    public static int AssertionCount => assertionCount;

    public static void ConfigureOutput(string directory)
    {
        outputDir = directory ?? "";
        if (outputDir.Length == 0)
        {
            return;
        }
        Directory.CreateDirectory(outputDir);
        File.WriteAllText(Path.Combine(outputDir, "run.log"), "");
        File.WriteAllText(Path.Combine(outputDir, "trace.jsonl"), "");
    }

    public static void BeginProvider(string tag)
    {
        providerTag = tag;
        providerStart = assertionCount;
    }

    public static int ProviderAssertions => assertionCount - providerStart;

    public static void Note(string line)
    {
        Console.WriteLine(line);
        AppendRunLine(line);
    }

    public static void Assert(bool condition, string label, string actual)
    {
        assertionCount++;
        string status = condition ? "PASS" : "FAIL";
        string line = "ASSERT " + assertionCount.ToString(CultureInfo.InvariantCulture) + " " + status + " " + label + " | actual=" + actual;
        Console.WriteLine(line);
        AppendRunLine(line);
        AppendTraceLine(assertionCount, providerTag, label, condition, actual);
        string caseKey = CaseOf(label);
        caseCounts.TryGetValue(caseKey, out int current);
        caseCounts[caseKey] = current + 1;
        if (!condition)
        {
            throw new AssertionFailureException(label, actual);
        }
    }

    public static void AssertNear(double actual, double expected, double tolerance, string label)
    {
        bool ok = double.IsFinite(actual) && Math.Abs(actual - expected) <= tolerance;
        Assert(ok, label, FormatDouble(actual) + " expected=" + FormatDouble(expected) + " tol=" + FormatDouble(tolerance));
    }

    public static string FormatDouble(double value)
    {
        return value.ToString("R", CultureInfo.InvariantCulture);
    }

    public static void WriteReceipt(string status, string failureLabel)
    {
        if (outputDir.Length == 0)
        {
            return;
        }
        Dictionary<string, int> orderedCases = new(StringComparer.Ordinal);
        List<string> keys = new(caseCounts.Keys);
        keys.Sort(StringComparer.Ordinal);
        for (int i = 0; i < keys.Count; i++)
        {
            orderedCases[keys[i]] = caseCounts[keys[i]];
        }
        Dictionary<string, object> receipt = new()
        {
            ["taskId"] = "it-A23-r0",
            ["window"] = Fixture.WindowId,
            ["card"] = "A23-R0",
            ["productSha"] = Fixture.ProductSha,
            ["baselineSha"] = Fixture.BaselineSha,
            ["providers"] = new object[]
            {
                new Dictionary<string, object>
                {
                    ["kind"] = "Reference",
                    ["id"] = DeadlineProviders.ReferenceProviderId
                },
                new Dictionary<string, object>
                {
                    ["kind"] = "FishMMO",
                    ["id"] = DeadlineProviders.FishMMOProviderId,
                    ["upstreamCommit"] = DeadlineProviders.FishMMOUpstreamCommit
                }
            },
            ["clock"] = "FakeClock host explicit Tick only; TicksPerSecond=1000; seed=none deterministic",
            ["assertions"] = assertionCount,
            ["cases"] = orderedCases,
            ["status"] = status,
            ["firstFailure"] = failureLabel ?? "",
            ["sdk"] = RuntimeInformation.FrameworkDescription,
            ["os"] = RuntimeInformation.OSDescription,
            ["architecture"] = RuntimeInformation.ProcessArchitecture.ToString()
        };
        string json = System.Text.Json.JsonSerializer.Serialize(receipt, new System.Text.Json.JsonSerializerOptions { WriteIndented = true });
        File.WriteAllText(Path.Combine(outputDir, "receipt.json"), json + Environment.NewLine);
    }

    private static string CaseOf(string label)
    {
        int index = label.IndexOf('.', StringComparison.Ordinal);
        return index > 0 ? label.Substring(0, index) : label;
    }

    private static void AppendRunLine(string line)
    {
        if (outputDir.Length == 0)
        {
            return;
        }
        File.AppendAllText(Path.Combine(outputDir, "run.log"), line + Environment.NewLine);
    }

    private static void AppendTraceLine(int number, string provider, string label, bool ok, string actual)
    {
        if (outputDir.Length == 0)
        {
            return;
        }
        StringBuilder builder = new();
        builder.Append("{\"n\":").Append(number.ToString(CultureInfo.InvariantCulture));
        builder.Append(",\"provider\":\"").Append(JsonEscape(provider)).Append('\"');
        builder.Append(",\"label\":\"").Append(JsonEscape(label)).Append('\"');
        builder.Append(",\"ok\":").Append(ok ? "true" : "false");
        builder.Append(",\"actual\":\"").Append(JsonEscape(actual)).Append("\"}");
        File.AppendAllText(Path.Combine(outputDir, "trace.jsonl"), builder.ToString() + "\n");
    }

    private static string JsonEscape(string value)
    {
        if (value == null)
        {
            return "";
        }
        string text = value.Replace("\\", "\\\\", StringComparison.Ordinal)
            .Replace("\"", "\\\"", StringComparison.Ordinal)
            .Replace("\r", " ", StringComparison.Ordinal)
            .Replace("\n", " ", StringComparison.Ordinal)
            .Replace("\t", " ", StringComparison.Ordinal);
        return text;
    }
}

/// <summary>固定夹具：仓库冻结格宽/时基/形状/运动计划/观察者视域与真实 provider 标识；On/Off 使用同一输入。</summary>
internal static class Fixture
{
    public const string WindowId = "c2-resume-20261224-r0-functional";
    public const string ProductSha = "4d8c66caf6a8b7e5484232595901ebe82012966f";
    public const string BaselineSha = "7d6567ecc1598f2fb1a24d8fa5567eda7976fa02";
    public const double CellWidth = 8.0;
    public const double SafetyMargin = 0.25;
    public const long TicksPerSecond = 1000;
    public const long PredictionLimitTicks = 200;
    public const long VisibleTicks = 200;
    public const long PreloadTicks = 300;
    public const long ExternalTicks = 500;

    public static DeadlineHostOptions DefaultOnOptions()
    {
        if (Fault.Is("on-default-off"))
        {
            return new DeadlineHostOptions { PredictionEnabled = false };
        }
        return new DeadlineHostOptions();
    }

    public static DeadlineHostOptions ExplicitOnOptions()
    {
        return new DeadlineHostOptions { PredictionEnabled = true };
    }

    public static DeadlineHostOptions OffOptions()
    {
        if (Fault.Is("fake-off"))
        {
            return new DeadlineHostOptions { PredictionEnabled = true };
        }
        return new DeadlineHostOptions { PredictionEnabled = false };
    }

    public static ShapeConfig UnitBox()
    {
        return new ShapeConfig(ShapeKind.Box, default, new Position(1.0, 1.0, 1.0), 0.0, 0.0);
    }

    public static MotionPlan Plan1()
    {
        return new MotionPlan(new Position(5.0, 0.0, 0.0), 5000, 1, MotionTrust.GuaranteedLinear);
    }

    public static MotionPlan PlanForOffApply(MotionPlan fixturePlan)
    {
        if (Fault.Is("instantaneous-only"))
        {
            return fixturePlan with { Trust = MotionTrust.InstantaneousOnly };
        }
        return fixturePlan;
    }

    public static ViewRect CellRect(int x, int z)
    {
        return new ViewRect(x * CellWidth, z * CellWidth, (x + 1) * CellWidth - 0.001, (z + 1) * CellWidth - 0.001);
    }

    public static ViewSpec ViewVisibleCell0Preload01()
    {
        ViewRect union = new ViewRect(0.0, 0.0, 2.0 * CellWidth - 0.001, CellWidth - 0.001);
        return new ViewSpec(CellRect(0, 0), union);
    }

    public static ViewSpec ViewVisibleCell1Preload01()
    {
        ViewRect union = new ViewRect(0.0, 0.0, 2.0 * CellWidth - 0.001, CellWidth - 0.001);
        return new ViewSpec(CellRect(1, 0), union);
    }

    public static ViewSpec ViewVisibleCell2Preload12()
    {
        ViewRect union = new ViewRect(CellWidth, 0.0, 3.0 * CellWidth - 0.001, CellWidth - 0.001);
        return new ViewSpec(CellRect(2, 0), union);
    }

    public static ViewSpec ViewFarCell55()
    {
        ViewRect cell = CellRect(5, 5);
        return new ViewSpec(cell, cell);
    }

    public static ViewSpec ViewVisibleCell1Preload12()
    {
        ViewRect union = new ViewRect(CellWidth, 0.0, 3.0 * CellWidth - 0.001, 2.0 * CellWidth - 0.001);
        return new ViewSpec(CellRect(1, 0), union);
    }

    public static int ObservedCertificateCount(DeadlineAoiHost host)
    {
        if (Fault.Is("off-residual-cert"))
        {
            return host.CertificateCount + 1;
        }
        return host.CertificateCount;
    }

    public static WriteStatus ApplyOffOrdinarySample(DeadlineAoiHost host, EntityHandle handle, Position position)
    {
        if (Fault.Is("off-no-recheck"))
        {
            return WriteStatus.Queued;
        }
        return host.SetPosition(handle, position);
    }

    public static List<PublishedObserverBatch> ObservedBatches(DeadlineAoiHost host)
    {
        if (Fault.Is("off-no-net-diff"))
        {
            return new List<PublishedObserverBatch>();
        }
        return new List<PublishedObserverBatch>(host.PublishedBatches);
    }

    public static string ProviderTag(DeadlineProviderKind provider)
    {
        return provider == DeadlineProviderKind.Reference ? "ref" : "fish";
    }

    public static long ScenarioWorldId(DeadlineProviderKind provider, int scenario)
    {
        long baseId = provider == DeadlineProviderKind.Reference ? 31000L : 32000L;
        return baseId + scenario;
    }
}

/// <summary>独立几何与观察者真值：只用闭区间格约定、形状尺寸/余量与视域矩形重算，不调用产品几何或空间查询。</summary>
internal static class Oracle
{
    public static int CellIndex(double value, double width)
    {
        double quotient = value / width;
        double floor = quotient == 0.0 && value < 0.0 ? -1.0 : Math.Floor(quotient);
        return (int)floor;
    }

    public static HashSet<CellKey> BoxBoundsCells(double minX, double minZ, double maxX, double maxZ)
    {
        HashSet<CellKey> cells = new();
        int x0 = CellIndex(minX, Fixture.CellWidth);
        int x1 = CellIndex(maxX, Fixture.CellWidth);
        int z0 = CellIndex(minZ, Fixture.CellWidth);
        int z1 = CellIndex(maxZ, Fixture.CellWidth);
        for (int x = x0; x <= x1; x++)
        {
            for (int z = z0; z <= z1; z++)
            {
                cells.Add(new CellKey(IndexLayer.Coarse, x, z));
            }
        }
        return cells;
    }

    public static HashSet<CellKey> TightCells(Position position, ShapeConfig shape)
    {
        double centerX = position.X + shape.LocalCenter.X;
        double centerZ = position.Z + shape.LocalCenter.Z;
        double halfX = shape.Size.X * 0.5;
        double halfZ = shape.Size.Z * 0.5;
        return BoxBoundsCells(centerX - halfX, centerZ - halfZ, centerX + halfX, centerZ + halfZ);
    }

    public static HashSet<CellKey> RegistrationCells(Position position, ShapeConfig shape)
    {
        double centerX = position.X + shape.LocalCenter.X;
        double centerZ = position.Z + shape.LocalCenter.Z;
        double halfX = shape.Size.X * 0.5 + Fixture.SafetyMargin;
        double halfZ = shape.Size.Z * 0.5 + Fixture.SafetyMargin;
        return BoxBoundsCells(centerX - halfX, centerZ - halfZ, centerX + halfX, centerZ + halfZ);
    }

    public static HashSet<CellKey> NextRegisteredCells(HashSet<CellKey> current, Position nextPosition, ShapeConfig shape)
    {
        HashSet<CellKey> tight = TightCells(nextPosition, shape);
        bool covered = true;
        foreach (CellKey cell in tight)
        {
            if (!current.Contains(cell))
            {
                covered = false;
                break;
            }
        }
        if (covered)
        {
            return new HashSet<CellKey>(current);
        }
        return RegistrationCells(nextPosition, shape);
    }

    public static bool Covers(HashSet<CellKey> registered, HashSet<CellKey> tight)
    {
        foreach (CellKey cell in tight)
        {
            if (!registered.Contains(cell))
            {
                return false;
            }
        }
        return true;
    }

    public static HashSet<CellKey> ToSet(CellKey[] cells)
    {
        return new HashSet<CellKey>(cells ?? Array.Empty<CellKey>());
    }

    public static string CellsText(HashSet<CellKey> cells)
    {
        List<CellKey> ordered = new(cells);
        ordered.Sort(CompareCells);
        StringBuilder builder = new();
        for (int i = 0; i < ordered.Count; i++)
        {
            CellKey cell = ordered[i];
            builder.Append(cell.Layer.ToString()).Append(':').Append(cell.X.ToString(CultureInfo.InvariantCulture))
                .Append(',').Append(cell.Z.ToString(CultureInfo.InvariantCulture)).Append(';');
        }
        return builder.ToString();
    }

    public static int CompareCells(CellKey left, CellKey right)
    {
        int layer = ((int)left.Layer).CompareTo((int)right.Layer);
        if (layer != 0)
        {
            return layer;
        }
        int x = left.X.CompareTo(right.X);
        return x != 0 ? x : left.Z.CompareTo(right.Z);
    }

    public static bool SameCells(CellKey[] actualCells, HashSet<CellKey> expected)
    {
        HashSet<CellKey> actual = ToSet(actualCells);
        if (actual.Count != expected.Count)
        {
            return false;
        }
        foreach (CellKey cell in expected)
        {
            if (!actual.Contains(cell))
            {
                return false;
            }
        }
        return true;
    }

    public static void ViewCellSets(ViewSpec view, out HashSet<CellKey> visible, out HashSet<CellKey> preloadOnly)
    {
        visible = BoxBoundsCells(view.Visible.MinX, view.Visible.MinZ, view.Visible.MaxX, view.Visible.MaxZ);
        HashSet<CellKey> preload = BoxBoundsCells(view.Preload.MinX, view.Preload.MinZ, view.Preload.MaxX, view.Preload.MaxZ);
        preload.ExceptWith(visible);
        preloadOnly = preload;
    }

    public static Zone ZoneFor(HashSet<CellKey> entityCells, ViewSpec view, bool alive)
    {
        if (!alive)
        {
            return Zone.Hidden;
        }
        ViewCellSets(view, out HashSet<CellKey> visible, out HashSet<CellKey> preloadOnly);
        bool anyPreload = false;
        foreach (CellKey cell in entityCells)
        {
            if (visible.Contains(cell))
            {
                return Zone.Visible;
            }
            if (preloadOnly.Contains(cell))
            {
                anyPreload = true;
            }
        }
        return anyPreload ? Zone.Preload : Zone.Hidden;
    }

    public static string BatchKey(ObserverHandle observer, long version, EntityHandle entity, Zone oldZone, Zone newZone)
    {
        return "o:" + observer.Slot.ToString(CultureInfo.InvariantCulture) + "/" + observer.Generation.ToString(CultureInfo.InvariantCulture)
            + ":v:" + version.ToString(CultureInfo.InvariantCulture)
            + ":e:" + entity.Slot.ToString(CultureInfo.InvariantCulture) + "/" + entity.Generation.ToString(CultureInfo.InvariantCulture)
            + ":" + oldZone + ">" + newZone + ";";
    }

    public static string CanonicalBatches(IReadOnlyList<PublishedObserverBatch> batches)
    {
        List<string> parts = new();
        for (int i = 0; i < batches.Count; i++)
        {
            PublishedObserverBatch batch = batches[i];
            for (int j = 0; j < batch.Changes.Length; j++)
            {
                ZoneChange change = batch.Changes[j];
                parts.Add(BatchKey(batch.Observer, batch.Version, change.Entity, change.Old, change.New));
            }
        }
        parts.Sort(StringComparer.Ordinal);
        return string.Concat(parts);
    }

    public static string ExpectedBatches(
        EntityHandle entity,
        long version,
        HashSet<CellKey> before,
        HashSet<CellKey> after,
        bool aliveBefore,
        bool aliveAfter,
        ObserverHandle[] observers,
        ViewSpec[] views)
    {
        List<string> parts = new();
        for (int i = 0; i < observers.Length; i++)
        {
            Zone oldZone = ZoneFor(before, views[i], aliveBefore);
            Zone newZone = ZoneFor(after, views[i], aliveAfter);
            if (oldZone != newZone)
            {
                parts.Add(BatchKey(observers[i], version, entity, oldZone, newZone));
            }
        }
        parts.Sort(StringComparer.Ordinal);
        return string.Concat(parts);
    }

    public static string FatBoundsText(WorldBounds bounds)
    {
        return Check.FormatDouble(bounds.MinX) + "," + Check.FormatDouble(bounds.MinY) + "," + Check.FormatDouble(bounds.MinZ)
            + "," + Check.FormatDouble(bounds.MaxX) + "," + Check.FormatDouble(bounds.MaxY) + "," + Check.FormatDouble(bounds.MaxZ);
    }

    public static bool SameBounds(WorldBounds left, WorldBounds right, double tolerance)
    {
        return Math.Abs(left.MinX - right.MinX) <= tolerance && Math.Abs(left.MinY - right.MinY) <= tolerance
            && Math.Abs(left.MinZ - right.MinZ) <= tolerance && Math.Abs(left.MaxX - right.MaxX) <= tolerance
            && Math.Abs(left.MaxY - right.MaxY) <= tolerance && Math.Abs(left.MaxZ - right.MaxZ) <= tolerance;
    }

    public static bool SamePlan(MotionPlan left, MotionPlan right)
    {
        return left.VelocityPerSecond == right.VelocityPerSecond && left.ValidUntilTick == right.ValidUntilTick
            && left.Revision == right.Revision && left.Trust == right.Trust;
    }
}
