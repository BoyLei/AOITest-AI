using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using WorldSpatial.V1.Contracts;
using WorldSpatial.V1.Deadline;
using WorldSpatial.V1.Deadline.EntityDue;
using WorldSpatial.V1.Geometry;
using WorldSpatial.V1.Integration.Deadline;
using WorldSpatial.V1.Ports;
using WorldSpatial.V1.Prediction.Safety;

namespace A23R0Independent;

/// <summary>单步真实世界观测快照：记录公开可读姿态/版本/G/区带/批次/计划/证明/预约/计数，用于真值断言与 On/Off 对照。</summary>
internal sealed class StepObservation
{
    public string Step { get; set; } = "";
    public bool Present { get; set; }
    public Position Position { get; set; }
    public Rotation Orientation { get; set; }
    public ShapeConfig Shape { get; set; }
    public long PoseVersion { get; set; }
    public long ShapeVersion { get; set; }
    public bool HasPlan { get; set; }
    public MotionPlan Plan { get; set; }
    public long PublishedVersion { get; set; }
    public HashSet<CellKey> Cells { get; set; } = new();
    public bool ZoneAValid { get; set; }
    public Zone ZoneA { get; set; }
    public bool ZoneBValid { get; set; }
    public Zone ZoneB { get; set; }
    public bool ZoneFarValid { get; set; }
    public Zone ZoneFar { get; set; }
    public string Batches { get; set; } = "";
    public int BatchRecords { get; set; }
    public bool HasCertificate { get; set; }
    public long CertIssued { get; set; }
    public long CertExpires { get; set; }
    public long CertPoseVersion { get; set; }
    public long CertReservationRevision { get; set; }
    public MotionPlan CertPlan { get; set; }
    public int CertCount { get; set; }
    public long BoundaryPredictions { get; set; }
    public long IssuedCertificates { get; set; }
    public long PoseOnlySamples { get; set; }
    public long RecheckSamples { get; set; }
    public long ProcessedDueCount { get; set; }
    public long RecheckCount { get; set; }
    public long RebuildCount { get; set; }
    public long ExpansionCount { get; set; }
    public long TruncationCount { get; set; }
    public bool HasAppointment { get; set; }
    public long AppointmentDue { get; set; }
    public long AppointmentRev { get; set; }
    public long AppointmentMotionRev { get; set; }
    public bool TicketIssued { get; set; }
    public long ReservationRevision { get; set; }
    public long ReservationDueTick { get; set; }
    public WorldBounds FatBounds { get; set; }
    public WorldBounds TightBounds { get; set; }
    public string TickStatus { get; set; } = "";
    public int TickProcessed { get; set; }
    public int TickChanges { get; set; }
    public string Extra { get; set; } = "";

    public string ObservableKey()
    {
        StringBuilder builder = new();
        builder.Append("present=").Append(Present ? "1" : "0");
        builder.Append("|pos=").Append(Format.PositionText(Position));
        builder.Append("|rot=").Append(Format.RotationText(Orientation));
        builder.Append("|shape=").Append(Format.ShapeText(Shape));
        builder.Append("|pv=").Append(PoseVersion.ToString(CultureInfo.InvariantCulture));
        builder.Append("|sv=").Append(ShapeVersion.ToString(CultureInfo.InvariantCulture));
        builder.Append("|ver=").Append(PublishedVersion.ToString(CultureInfo.InvariantCulture));
        builder.Append("|cells=").Append(Oracle.CellsText(Cells));
        builder.Append("|zones=").Append(ZoneText(ZoneAValid, ZoneA)).Append(',').Append(ZoneText(ZoneBValid, ZoneB))
            .Append(',').Append(ZoneText(ZoneFarValid, ZoneFar));
        builder.Append("|batches=").Append(Batches);
        return builder.ToString();
    }

    public string FullKey()
    {
        StringBuilder builder = new();
        builder.Append(ObservableKey());
        builder.Append("|hasPlan=").Append(HasPlan ? "1" : "0");
        builder.Append("|plan=").Append(Format.PlanText(Plan));
        builder.Append("|cert=").Append(HasCertificate ? "1" : "0").Append(':').Append(CertIssued.ToString(CultureInfo.InvariantCulture))
            .Append(':').Append(CertExpires.ToString(CultureInfo.InvariantCulture))
            .Append(':').Append(CertPoseVersion.ToString(CultureInfo.InvariantCulture))
            .Append(':').Append(CertReservationRevision.ToString(CultureInfo.InvariantCulture))
            .Append(':').Append(Format.PlanText(CertPlan));
        builder.Append("|certCount=").Append(CertCount.ToString(CultureInfo.InvariantCulture));
        builder.Append("|cnt=").Append(BoundaryPredictions.ToString(CultureInfo.InvariantCulture))
            .Append(',').Append(IssuedCertificates.ToString(CultureInfo.InvariantCulture))
            .Append(',').Append(PoseOnlySamples.ToString(CultureInfo.InvariantCulture))
            .Append(',').Append(RecheckSamples.ToString(CultureInfo.InvariantCulture))
            .Append(',').Append(ProcessedDueCount.ToString(CultureInfo.InvariantCulture))
            .Append(',').Append(RecheckCount.ToString(CultureInfo.InvariantCulture))
            .Append(',').Append(RebuildCount.ToString(CultureInfo.InvariantCulture))
            .Append(',').Append(ExpansionCount.ToString(CultureInfo.InvariantCulture))
            .Append(',').Append(TruncationCount.ToString(CultureInfo.InvariantCulture));
        builder.Append("|appt=").Append(HasAppointment ? "1" : "0").Append(':').Append(AppointmentDue.ToString(CultureInfo.InvariantCulture))
            .Append(':').Append(AppointmentRev.ToString(CultureInfo.InvariantCulture))
            .Append(':').Append(AppointmentMotionRev.ToString(CultureInfo.InvariantCulture))
            .Append(':').Append(TicketIssued ? "1" : "0");
        builder.Append("|res=").Append(ReservationRevision.ToString(CultureInfo.InvariantCulture))
            .Append(':').Append(ReservationDueTick.ToString(CultureInfo.InvariantCulture));
        builder.Append("|fat=").Append(Oracle.FatBoundsText(FatBounds));
        builder.Append("|tight=").Append(Oracle.FatBoundsText(TightBounds));
        builder.Append("|tick=").Append(TickStatus).Append(':').Append(TickProcessed.ToString(CultureInfo.InvariantCulture))
            .Append(':').Append(TickChanges.ToString(CultureInfo.InvariantCulture));
        builder.Append("|extra=").Append(Extra);
        return builder.ToString();
    }

    private static string ZoneText(bool valid, Zone zone)
    {
        return (valid ? "T:" : "F:") + zone.ToString();
    }
}

/// <summary>观测文本格式：全部使用不变量数字格式，避免区域设置影响对照与证据。</summary>
internal static class Format
{
    public static string PositionText(Position p)
    {
        return Check.FormatDouble(p.X) + "," + Check.FormatDouble(p.Y) + "," + Check.FormatDouble(p.Z);
    }

    public static string RotationText(Rotation r)
    {
        return Check.FormatDouble(r.X) + "," + Check.FormatDouble(r.Y) + "," + Check.FormatDouble(r.Z) + "," + Check.FormatDouble(r.W);
    }

    public static string ShapeText(ShapeConfig s)
    {
        return s.Kind + ":" + PositionText(s.LocalCenter) + ":" + PositionText(s.Size) + ":"
            + Check.FormatDouble(s.Radius) + ":" + Check.FormatDouble(s.Height);
    }

    public static string PlanText(MotionPlan p)
    {
        return PositionText(p.VelocityPerSecond) + ":" + p.ValidUntilTick.ToString(CultureInfo.InvariantCulture) + ":"
            + p.Revision.ToString(CultureInfo.InvariantCulture) + ":" + p.Trust;
    }
}

/// <summary>脚本执行结果：按步骤保存观测与 provider 标识；供默认 On/显式 On/Off 对照与重放比较。</summary>
internal sealed class ScriptResult
{
    public string Mode { get; set; } = "";
    public string ProviderId { get; set; } = "";
    public string ProviderKind { get; set; } = "";
    public List<StepObservation> Steps { get; set; } = new();

    public StepObservation Step(string name)
    {
        for (int i = 0; i < Steps.Count; i++)
        {
            if (Steps[i].Step == name)
            {
                return Steps[i];
            }
        }
        throw new InvalidOperationException("missing step " + name);
    }
}

/// <summary>
/// 同一固定脚本的真实 A23 执行器：与 On/Off 共用完全相同的位置公式、计划、观察者视域和显式 Tick 时刻；
/// 每步前清空已公布批次，随后断言模型 G/覆盖/版本/批次与独立真值一致。
/// </summary>
internal sealed class ScriptRunner
{
    private readonly DeadlineAoiHost host;
    private readonly DeadlineProviderKind provider;
    private readonly string tag;
    private readonly string modeTag;
    private readonly ShapeConfig shape = Fixture.UnitBox();
    private readonly ObserverHandle[] observers;
    private readonly ViewSpec[] views;
    private EntityHandle handle;
    private HashSet<CellKey> expectedG = new();
    private long expectedVersion;
    private long expectedPoseVersion;
    private Position expectedPosition;

    private ScriptRunner(DeadlineAoiHost host, DeadlineProviderKind provider, string modeTag)
    {
        this.host = host;
        this.provider = provider;
        this.modeTag = modeTag;
        tag = Fixture.ProviderTag(provider);
        observers = new ObserverHandle[3];
        views = new ViewSpec[]
        {
            Fixture.ViewVisibleCell0Preload01(),
            Fixture.ViewVisibleCell1Preload01(),
            Fixture.ViewFarCell55()
        };
        for (int i = 0; i < observers.Length; i++)
        {
            observers[i] = host.RegisterObserver(views[i]);
        }
    }

    public static ScriptResult Run(DeadlineProviderKind provider, DeadlineHostOptions options, string modeTag)
    {
        WorldSession owner = new WorldSession(Fixture.ScenarioWorldId(provider, 10), 1);
        using DeadlineAoiHost host = new DeadlineAoiHost(owner, provider, options);
        ScriptRunner runner = new ScriptRunner(host, provider, modeTag);
        return runner.Execute();
    }

    private ScriptResult Execute()
    {
        ScriptResult result = new ScriptResult { Mode = modeTag, ProviderId = host.ProviderId, ProviderKind = host.ProviderKind.ToString() };
        Check.Assert(observers[0] != default && observers[1] != default && observers[2] != default &&
            host.ObserverCount == 3 && host.ProviderId == DeadlineProviders.GetProviderId(provider) && host.ProviderKind == provider,
            "script." + tag + "." + modeTag + ".setup",
            "observers=" + host.ObserverCount.ToString(CultureInfo.InvariantCulture) + " provider=" + host.ProviderId);

        expectedG = new HashSet<CellKey>();
        expectedVersion = 0;
        expectedPoseVersion = 0;
        expectedPosition = new Position(7.0, 0.0, 4.0);
        host.ClearPublishedBatches();
        handle = host.Add(101, expectedPosition, shape);
        expectedG = Oracle.RegistrationCells(expectedPosition, shape);
        expectedVersion = 1;
        expectedPoseVersion = 1;
        result.Steps.Add(Capture("add", expectedPosition, expectedG, expectedVersion, expectedPoseVersion, new HashSet<CellKey>(), false, handle != default, false, 0, 0));

        MotionPlan fixturePlan = Fixture.Plan1();
        MotionPlan appliedPlan = modeTag.StartsWith("off", StringComparison.Ordinal) ? Fixture.PlanForOffApply(fixturePlan) : fixturePlan;
        host.ClearPublishedBatches();
        WriteStatus motionStatus = host.SetMotion(handle, appliedPlan);
        result.Steps.Add(Capture("setMotion", expectedPosition, expectedG, expectedVersion, expectedPoseVersion, new HashSet<CellKey>(expectedG), true, motionStatus == WriteStatus.Queued, false, 0, 0));

        long processedTotal = 0;
        for (int t = 10; t <= 90; t += 10)
        {
            bool onMode = !modeTag.StartsWith("off", StringComparison.Ordinal);
            host.ClearPublishedBatches();
            HostTickResult tick = host.Tick(t);
            int expectedProcessed = 0;
            if (onMode && t == 100)
            {
                expectedProcessed = 1;
            }
            processedTotal += expectedProcessed;
            bool tickOk = tick.Status == HostTickStatus.Advanced && tick.ProcessedDue == expectedProcessed && tick.MembershipChanges == 0;
            result.Steps.Add(Capture("tick" + t.ToString(CultureInfo.InvariantCulture), expectedPosition, expectedG, expectedVersion, expectedPoseVersion,
                new HashSet<CellKey>(expectedG), true, tickOk, true, expectedProcessed, processedTotal, tick));

            Position sample = new Position(7.0 + 5.0 * (t / 1000.0), 0.0, 4.0);
            HashSet<CellKey> nextG = Oracle.NextRegisteredCells(expectedG, sample, shape);
            bool changed = !SameSet(expectedG, nextG);
            HashSet<CellKey> beforeG = new HashSet<CellKey>(expectedG);
            if (changed)
            {
                expectedVersion++;
            }
            expectedG = nextG;
            expectedPoseVersion++;
            host.ClearPublishedBatches();
            WriteStatus sampleStatus = host.SetPosition(handle, sample);
            expectedPosition = sample;
            result.Steps.Add(Capture("sample" + t.ToString(CultureInfo.InvariantCulture), expectedPosition, expectedG, expectedVersion, expectedPoseVersion,
                beforeG, true, sampleStatus == WriteStatus.Queued, false, 0, 0));
        }

        bool on = !modeTag.StartsWith("off", StringComparison.Ordinal);
        host.ClearPublishedBatches();
        HostTickResult tick100 = host.Tick(100);
        int processed100 = on ? 1 : 0;
        processedTotal += processed100;
        bool tick100Ok = tick100.Status == HostTickStatus.Advanced && tick100.ProcessedDue == processed100 && tick100.MembershipChanges == 0;
        result.Steps.Add(Capture("tick100", expectedPosition, expectedG, expectedVersion, expectedPoseVersion,
            new HashSet<CellKey>(expectedG), true, tick100Ok, true, processed100, processedTotal, tick100));

        Position sample100 = new Position(7.5, 0.0, 4.0);
        HashSet<CellKey> g100 = Oracle.NextRegisteredCells(expectedG, sample100, shape);
        bool changed100 = !SameSet(expectedG, g100);
        HashSet<CellKey> before100 = new HashSet<CellKey>(expectedG);
        if (changed100)
        {
            expectedVersion++;
        }
        expectedG = g100;
        expectedPoseVersion++;
        host.ClearPublishedBatches();
        WriteStatus status100 = host.SetPosition(handle, sample100);
        expectedPosition = sample100;
        result.Steps.Add(Capture("sample100", expectedPosition, expectedG, expectedVersion, expectedPoseVersion, before100, true, status100 == WriteStatus.Queued, false, 0, 0));

        host.ClearPublishedBatches();
        HostTickResult tick110 = host.Tick(110);
        bool tick110Ok = tick110.Status == HostTickStatus.Advanced && tick110.ProcessedDue == 0 && tick110.MembershipChanges == 0;
        result.Steps.Add(Capture("tick110", expectedPosition, expectedG, expectedVersion, expectedPoseVersion,
            new HashSet<CellKey>(expectedG), true, tick110Ok, true, 0, processedTotal, tick110));

        host.ClearPublishedBatches();
        HostTickResult tick120 = host.Tick(120);
        bool tick120Ok = tick120.Status == HostTickStatus.Advanced && tick120.ProcessedDue == 0 && tick120.MembershipChanges == 0;
        result.Steps.Add(Capture("tick120", expectedPosition, expectedG, expectedVersion, expectedPoseVersion,
            new HashSet<CellKey>(expectedG), true, tick120Ok, true, 0, processedTotal, tick120));

        Position sample120 = new Position(18.0, 0.0, 4.0);
        HashSet<CellKey> g120 = Oracle.NextRegisteredCells(expectedG, sample120, shape);
        bool changed120 = !SameSet(expectedG, g120);
        HashSet<CellKey> before120 = new HashSet<CellKey>(expectedG);
        if (changed120)
        {
            expectedVersion++;
        }
        expectedG = g120;
        expectedPoseVersion++;
        host.ClearPublishedBatches();
        WriteStatus status120 = host.SetPosition(handle, sample120);
        expectedPosition = sample120;
        result.Steps.Add(Capture("sample120", expectedPosition, expectedG, expectedVersion, expectedPoseVersion, before120, true, status120 == WriteStatus.Queued, false, 0, 0));
        return result;
    }

    private StepObservation Capture(
        string step,
        Position expectedPos,
        HashSet<CellKey> expectedCells,
        long version,
        long poseVersion,
        HashSet<CellKey> beforeG,
        bool aliveBefore,
        bool operationOk,
        bool tickStep,
        int expectedTickProcessed,
        long expectedProcessedTotal,
        HostTickResult tickResult = default)
    {
        StepObservation observation = new StepObservation { Step = step };
        bool present = host.TryGetPublishedEntity(handle, out HostEntitySnapshot snapshot);
        observation.Present = present;
        if (present)
        {
            observation.Position = new Position(snapshot.X, snapshot.Y, snapshot.Z);
            observation.Orientation = snapshot.Orientation;
            observation.Shape = snapshot.Shape;
            observation.PoseVersion = snapshot.PoseVersion;
            observation.ShapeVersion = snapshot.ShapeVersion;
            observation.HasPlan = snapshot.HasPlan;
            observation.Plan = snapshot.HasPlan ? snapshot.Plan : default;
            observation.Cells = Oracle.ToSet(snapshot.RegisteredCells);
            observation.HasCertificate = snapshot.HasCertificate;
            if (snapshot.HasCertificate)
            {
                SafetyCertificate certificate = snapshot.Certificate;
                observation.CertIssued = certificate.IssuedTick;
                observation.CertExpires = certificate.ExpiresTick;
                observation.CertPoseVersion = certificate.PoseVersion;
                observation.CertReservationRevision = certificate.ReservationRevision;
                observation.CertPlan = certificate.Plan;
            }
            observation.HasAppointment = host.TryGetAppointment(handle, out EntityAppointment appointment);
            if (observation.HasAppointment)
            {
                observation.AppointmentDue = appointment.DueTick;
                observation.AppointmentRev = appointment.AppointmentRevision;
                observation.AppointmentMotionRev = appointment.MotionRevision;
                observation.TicketIssued = appointment.Ticket.IsIssued;
            }
            observation.ReservationRevision = snapshot.ReservationRevision;
            observation.ReservationDueTick = snapshot.ReservationDueTick;
            observation.FatBounds = snapshot.FatBounds;
            observation.TightBounds = snapshot.TightBounds;
        }
        observation.PublishedVersion = host.PublishedVersion;
        observation.ZoneAValid = host.TryGetObserverZone(observers[0], handle, out Zone zoneA);
        observation.ZoneA = zoneA;
        observation.ZoneBValid = host.TryGetObserverZone(observers[1], handle, out Zone zoneB);
        observation.ZoneB = zoneB;
        observation.ZoneFarValid = host.TryGetObserverZone(observers[2], handle, out Zone zoneFar);
        observation.ZoneFar = zoneFar;
        observation.Batches = Oracle.CanonicalBatches(host.PublishedBatches);
        observation.BatchRecords = host.PublishedBatches.Count;
        observation.CertCount = host.CertificateCount;
        observation.BoundaryPredictions = host.BoundaryPredictionCount;
        observation.IssuedCertificates = host.IssuedCertificateCount;
        observation.PoseOnlySamples = host.PoseOnlySampleCount;
        observation.RecheckSamples = host.RecheckSampleCount;
        observation.ProcessedDueCount = host.ProcessedDueCount;
        observation.RecheckCount = host.RecheckCount;
        observation.RebuildCount = host.RebuildCount;
        observation.ExpansionCount = host.ExpansionCount;
        observation.TruncationCount = host.TruncationCount;
        if (tickStep)
        {
            observation.TickStatus = tickResult.Status.ToString();
            observation.TickProcessed = tickResult.ProcessedDue;
            observation.TickChanges = tickResult.MembershipChanges;
        }
        observation.Extra = "rejectedDue=" + host.RejectedDue.ToString(CultureInfo.InvariantCulture)
            + ";syncFail=" + host.ObserverSyncFailures.ToString(CultureInfo.InvariantCulture)
            + ";pubFail=" + host.PublishFailures.ToString(CultureInfo.InvariantCulture)
            + ";routerVer=" + host.LayerRouterVersion.ToString(CultureInfo.InvariantCulture)
            + ";coverageApplies=" + host.LayerCoverageApplyCount.ToString(CultureInfo.InvariantCulture)
            + ";largeDiffs=" + host.LargeObserverDiffCount.ToString(CultureInfo.InvariantCulture);

        bool posOk = present && Math.Abs(snapshot.X - expectedPos.X) <= 1e-9 && Math.Abs(snapshot.Y - expectedPos.Y) <= 1e-9 && Math.Abs(snapshot.Z - expectedPos.Z) <= 1e-9;
        bool poseVersionOk = present && observation.PoseVersion == poseVersion && observation.ShapeVersion == 1;
        bool shapeOk = present && observation.Shape == shape && observation.Orientation == Rotation.Identity;
        HashSet<CellKey> tight = Oracle.TightCells(expectedPos, shape);
        bool cellsOk = present && Oracle.SameCells(snapshot.RegisteredCells, expectedCells) && Oracle.Covers(observation.Cells, tight);
        bool versionOk = observation.PublishedVersion == version;
        bool tickOk = true;
        if (tickStep)
        {
            tickOk = observation.TickStatus == "Advanced" && observation.TickProcessed == expectedTickProcessed &&
                observation.TickChanges == 0 && observation.ProcessedDueCount == expectedProcessedTotal;
        }
        string stateDetail = "present=" + present + ";pos=" + Format.PositionText(observation.Position)
            + ";pv=" + observation.PoseVersion.ToString(CultureInfo.InvariantCulture) + " expectedPv=" + poseVersion.ToString(CultureInfo.InvariantCulture)
            + ";cells=" + Oracle.CellsText(observation.Cells) + " expectedCells=" + Oracle.CellsText(expectedCells)
            + ";covers=" + Oracle.Covers(observation.Cells, tight) + ";ver=" + observation.PublishedVersion.ToString(CultureInfo.InvariantCulture)
            + ";tick=" + observation.TickStatus + ":" + observation.TickProcessed.ToString(CultureInfo.InvariantCulture) + ":"
            + observation.TickChanges.ToString(CultureInfo.InvariantCulture) + ";dueCount=" + observation.ProcessedDueCount.ToString(CultureInfo.InvariantCulture)
            + ";opOk=" + operationOk;
        Check.Assert(operationOk && present && posOk && poseVersionOk && shapeOk && cellsOk && versionOk && tickOk,
            "script." + tag + "." + modeTag + "." + step + ".stateOracle", stateDetail);

        string expectedBatches = Oracle.ExpectedBatches(handle, version, beforeG, expectedCells, aliveBefore, true, observers, views);
        Check.Assert(observation.Batches == expectedBatches,
            "script." + tag + "." + modeTag + "." + step + ".batchesOracle",
            "actual=[" + observation.Batches + "] records=" + observation.BatchRecords.ToString(CultureInfo.InvariantCulture) + " expected=[" + expectedBatches + "]");
        return observation;
    }

    private static bool SameSet(HashSet<CellKey> left, HashSet<CellKey> right)
    {
        if (left.Count != right.Count)
        {
            return false;
        }
        foreach (CellKey cell in left)
        {
            if (!right.Contains(cell))
            {
                return false;
            }
        }
        return true;
    }
}

/// <summary>On/Off 与默认/显式 On 对照：逐步骤断言可观察语义同义，并独立披露计数、FatBounds、计划与 A08 预约字段差异。</summary>
internal static class ScriptComparison
{
    public static void RunForProvider(DeadlineProviderKind provider)
    {
        string tag = Fixture.ProviderTag(provider);
        ScriptResult defaultOn = ScriptRunner.Run(provider, Fixture.DefaultOnOptions(), "onDefault");
        ScriptResult explicitOn = ScriptRunner.Run(provider, Fixture.ExplicitOnOptions(), "onExplicit");
        ScriptResult off = ScriptRunner.Run(provider, Fixture.OffOptions(), "off");
        ScriptResult offReplay = ScriptRunner.Run(provider, Fixture.OffOptions(), "offReplay");

        Check.Assert(defaultOn.ProviderId == DeadlineProviders.GetProviderId(provider) && explicitOn.ProviderId == defaultOn.ProviderId &&
            off.ProviderId == defaultOn.ProviderId && offReplay.ProviderId == defaultOn.ProviderId,
            "compare." + tag + ".providerIdentity", "default=" + defaultOn.ProviderId + ";explicit=" + explicitOn.ProviderId + ";off=" + off.ProviderId);

        for (int i = 0; i < defaultOn.Steps.Count; i++)
        {
            StepObservation a = defaultOn.Steps[i];
            StepObservation b = explicitOn.Steps[i];
            Check.Assert(string.Equals(a.FullKey(), b.FullKey(), StringComparison.Ordinal),
                "compare." + tag + ".defaultVsExplicit." + a.Step + ".fullState",
                "equal=" + string.Equals(a.FullKey(), b.FullKey(), StringComparison.Ordinal) + ";onDefault=" + a.FullKey() + ";onExplicit=" + b.FullKey());
        }

        for (int i = 0; i < defaultOn.Steps.Count; i++)
        {
            StepObservation onStep = defaultOn.Steps[i];
            StepObservation offStep = off.Steps[i];
            Check.Assert(string.Equals(onStep.ObservableKey(), offStep.ObservableKey(), StringComparison.Ordinal),
                "compare." + tag + ".onOff." + onStep.Step + ".observableEquivalence",
                "equal=" + string.Equals(onStep.ObservableKey(), offStep.ObservableKey(), StringComparison.Ordinal)
                + ";on=" + onStep.ObservableKey() + ";off=" + offStep.ObservableKey());
        }

        for (int i = 0; i < off.Steps.Count; i++)
        {
            StepObservation first = off.Steps[i];
            StepObservation second = offReplay.Steps[i];
            Check.Assert(string.Equals(first.FullKey(), second.FullKey(), StringComparison.Ordinal),
                "compare." + tag + ".offReplay." + first.Step + ".fullState",
                "equal=" + string.Equals(first.FullKey(), second.FullKey(), StringComparison.Ordinal) + ";first=" + first.FullKey() + ";second=" + second.FullKey());
        }

        VerifyDisclosures(provider, tag, defaultOn, off);
    }

    private static void VerifyDisclosures(DeadlineProviderKind provider, string tag, ScriptResult on, ScriptResult off)
    {
        StepObservation onMotion = on.Step("setMotion");
        StepObservation offMotion = off.Step("setMotion");
        bool motionPlanBoth = onMotion.HasPlan && offMotion.HasPlan && Oracle.SamePlan(onMotion.Plan, Fixture.Plan1())
            && Oracle.SamePlan(offMotion.Plan, Fixture.Plan1()) && onMotion.Plan.Trust == MotionTrust.GuaranteedLinear
            && offMotion.Plan.Trust == MotionTrust.GuaranteedLinear;
        Check.Assert(motionPlanBoth,
            "diff." + tag + ".setMotion.guaranteedLinearPlanStoredInBoth",
            "onHasPlan=" + onMotion.HasPlan + ";offHasPlan=" + offMotion.HasPlan + ";onPlan=" + Format.PlanText(onMotion.Plan) + ";offPlan=" + Format.PlanText(offMotion.Plan));

        bool a08SetMotionSame = onMotion.ReservationRevision == offMotion.ReservationRevision && onMotion.ReservationRevision > 0
            && onMotion.ReservationDueTick == 100 && offMotion.ReservationDueTick == 100
            && Oracle.SameBounds(onMotion.FatBounds, offMotion.FatBounds, 1e-12)
            && onMotion.ExpansionCount == 0 && offMotion.ExpansionCount == 0
            && onMotion.TruncationCount == 1 && offMotion.TruncationCount == 1
            && onMotion.RecheckCount == 1 && offMotion.RecheckCount == 1
            && onMotion.HasCertificate && onMotion.CertCount == 1 && onMotion.BoundaryPredictions == 1 && onMotion.IssuedCertificates == 1
            && !offMotion.HasCertificate && offMotion.CertCount == 0 && offMotion.BoundaryPredictions == 0 && offMotion.IssuedCertificates == 0
            && !offMotion.HasAppointment && onMotion.HasAppointment && onMotion.AppointmentDue == 100 && onMotion.TicketIssued;
        Check.Assert(a08SetMotionSame,
            "diff." + tag + ".setMotion.realPlanA08AndPredictionSplit",
            "onRes=" + onMotion.ReservationRevision.ToString(CultureInfo.InvariantCulture) + ":" + onMotion.ReservationDueTick.ToString(CultureInfo.InvariantCulture)
            + ";offRes=" + offMotion.ReservationRevision.ToString(CultureInfo.InvariantCulture) + ":" + offMotion.ReservationDueTick.ToString(CultureInfo.InvariantCulture)
            + ";onCert=" + onMotion.HasCertificate + ":" + onMotion.CertCount.ToString(CultureInfo.InvariantCulture)
            + ";offCert=" + offMotion.HasCertificate + ":" + offMotion.CertCount.ToString(CultureInfo.InvariantCulture)
            + ";onAppt=" + onMotion.HasAppointment + ":" + onMotion.AppointmentDue.ToString(CultureInfo.InvariantCulture)
            + ";offAppt=" + offMotion.HasAppointment
            + ";trunc=" + onMotion.TruncationCount.ToString(CultureInfo.InvariantCulture) + "/" + offMotion.TruncationCount.ToString(CultureInfo.InvariantCulture)
            + ";exp=" + onMotion.ExpansionCount.ToString(CultureInfo.InvariantCulture) + "/" + offMotion.ExpansionCount.ToString(CultureInfo.InvariantCulture));

        StepObservation on10 = on.Step("sample10");
        StepObservation off10 = off.Step("sample10");
        bool windowDifference = on10.HasPlan && Oracle.SamePlan(on10.Plan, Fixture.Plan1()) && !off10.HasPlan
            && on10.HasCertificate && on10.CertIssued == 0 && on10.CertExpires == 100 && on10.CertCount == 1
            && !off10.HasCertificate && off10.CertCount == 0 && !off10.HasAppointment
            && on10.PoseOnlySamples == 1 && off10.PoseOnlySamples == 0
            && on10.RecheckSamples == 0 && off10.RecheckSamples == 1;
        Check.Assert(windowDifference,
            "diff." + tag + ".window.sample10.planCertificateAndCountersDisclosed",
            "onPlan=" + on10.HasPlan + ";offPlan=" + off10.HasPlan + ";onCert=" + on10.HasCertificate + ":" + on10.CertExpires.ToString(CultureInfo.InvariantCulture)
            + ";offCert=" + off10.HasCertificate + ";poseOnly=" + on10.PoseOnlySamples.ToString(CultureInfo.InvariantCulture) + "/" + off10.PoseOnlySamples.ToString(CultureInfo.InvariantCulture)
            + ";recheckSamples=" + on10.RecheckSamples.ToString(CultureInfo.InvariantCulture) + "/" + off10.RecheckSamples.ToString(CultureInfo.InvariantCulture));

        int fatDiffSteps = 0;
        string firstFatDiff = "";
        for (int i = 0; i < on.Steps.Count; i++)
        {
            StepObservation a = on.Steps[i];
            StepObservation b = off.Steps[i];
            if (!Oracle.SameBounds(a.FatBounds, b.FatBounds, 1e-12))
            {
                fatDiffSteps++;
                if (firstFatDiff.Length == 0)
                {
                    firstFatDiff = a.Step + " on=" + Oracle.FatBoundsText(a.FatBounds) + " off=" + Oracle.FatBoundsText(b.FatBounds);
                }
            }
        }
        WorldBounds expectedOff10Fat = new WorldBounds(6.3, -0.75, 3.25, 7.8, 0.75, 4.75);
        bool fatDisclosed = fatDiffSteps > 0 && Oracle.SameBounds(off10.FatBounds, expectedOff10Fat, 1e-9)
            && !Oracle.SameBounds(on10.FatBounds, off10.FatBounds, 1e-12);
        Check.Assert(fatDisclosed,
            "diff." + tag + ".window.fatBoundsDifferenceDisclosed",
            "diffSteps=" + fatDiffSteps.ToString(CultureInfo.InvariantCulture) + ";first=" + firstFatDiff
            + ";off10=" + Oracle.FatBoundsText(off10.FatBounds) + ";expectedOff10=" + Oracle.FatBoundsText(expectedOff10Fat)
            + ";on10=" + Oracle.FatBoundsText(on10.FatBounds));

        StepObservation onSetMotion = on.Step("setMotion");
        bool reservationDisclosed = on10.ReservationRevision == onSetMotion.ReservationRevision && on10.ReservationDueTick == 100
            && off10.ReservationDueTick == 10 && off10.ReservationRevision > offMotion.ReservationRevision
            && !off10.HasAppointment && on10.HasAppointment && on10.AppointmentDue == 100;
        Check.Assert(reservationDisclosed,
            "diff." + tag + ".window.a08ReservationFieldsDisclosed",
            "on10Res=" + on10.ReservationRevision.ToString(CultureInfo.InvariantCulture) + ":" + on10.ReservationDueTick.ToString(CultureInfo.InvariantCulture)
            + ";off10Res=" + off10.ReservationRevision.ToString(CultureInfo.InvariantCulture) + ":" + off10.ReservationDueTick.ToString(CultureInfo.InvariantCulture)
            + ";setMotionRev=" + onSetMotion.ReservationRevision.ToString(CultureInfo.InvariantCulture));

        StepObservation onTick100 = on.Step("tick100");
        StepObservation offTick100 = off.Step("tick100");
        bool tick100Disclosed = onTick100.ProcessedDueCount == 1 && onTick100.RecheckCount == 2
            && onTick100.HasCertificate && onTick100.CertIssued == 100 && onTick100.CertExpires == 109
            && onTick100.HasAppointment && onTick100.AppointmentDue == 109 && onTick100.BoundaryPredictions == 2 && onTick100.IssuedCertificates == 2
            && offTick100.ProcessedDueCount == 0 && offTick100.RecheckCount == 10 && !offTick100.HasCertificate && !offTick100.HasAppointment
            && offTick100.BoundaryPredictions == 0 && offTick100.IssuedCertificates == 0;
        Check.Assert(tick100Disclosed,
            "diff." + tag + ".tick100.dueRenewalVersusNoneDisclosed",
            "onTick100Due=" + onTick100.ProcessedDueCount.ToString(CultureInfo.InvariantCulture) + ";onCert=" + onTick100.CertIssued.ToString(CultureInfo.InvariantCulture)
            + ":" + onTick100.CertExpires.ToString(CultureInfo.InvariantCulture) + ";onApptDue=" + onTick100.AppointmentDue.ToString(CultureInfo.InvariantCulture)
            + ";onRecheckCount=" + onTick100.RecheckCount.ToString(CultureInfo.InvariantCulture)
            + ";offProcessed=" + offTick100.ProcessedDueCount.ToString(CultureInfo.InvariantCulture) + ";offRecheckCount=" + offTick100.RecheckCount.ToString(CultureInfo.InvariantCulture)
            + ";offCert=" + offTick100.HasCertificate + ";offAppt=" + offTick100.HasAppointment);

        StepObservation onFinal = on.Step("sample120");
        StepObservation offFinal = off.Step("sample120");
        bool finalCounts = onFinal.BoundaryPredictions == 2 && onFinal.IssuedCertificates == 2 && onFinal.ProcessedDueCount == 1
            && onFinal.PoseOnlySamples == 9 && onFinal.RecheckSamples == 2 && onFinal.RecheckCount == 4
            && onFinal.RebuildCount == 2 && onFinal.ExpansionCount == 0 && onFinal.TruncationCount == 1
            && onFinal.CertCount == 0 && !onFinal.HasCertificate && !onFinal.HasAppointment && !onFinal.HasPlan && onFinal.PublishedVersion == 3
            && offFinal.BoundaryPredictions == 0 && offFinal.IssuedCertificates == 0 && offFinal.ProcessedDueCount == 0
            && offFinal.PoseOnlySamples == 0 && offFinal.RecheckSamples == 11 && offFinal.RecheckCount == 12
            && offFinal.RebuildCount == 2 && offFinal.ExpansionCount == 0 && offFinal.TruncationCount == 1
            && offFinal.CertCount == 0 && !offFinal.HasCertificate && !offFinal.HasAppointment && !offFinal.HasPlan && offFinal.PublishedVersion == 3;
        Check.Assert(finalCounts,
            "diff." + tag + ".final.countersAndDifferenceDisclosed",
            "on=" + onFinal.BoundaryPredictions.ToString(CultureInfo.InvariantCulture) + "/" + onFinal.IssuedCertificates.ToString(CultureInfo.InvariantCulture)
            + "/" + onFinal.ProcessedDueCount.ToString(CultureInfo.InvariantCulture) + "/" + onFinal.PoseOnlySamples.ToString(CultureInfo.InvariantCulture)
            + "/" + onFinal.RecheckSamples.ToString(CultureInfo.InvariantCulture) + "/" + onFinal.RecheckCount.ToString(CultureInfo.InvariantCulture)
            + "/" + onFinal.RebuildCount.ToString(CultureInfo.InvariantCulture) + "/" + onFinal.PublishedVersion.ToString(CultureInfo.InvariantCulture)
            + ";off=" + offFinal.BoundaryPredictions.ToString(CultureInfo.InvariantCulture) + "/" + offFinal.IssuedCertificates.ToString(CultureInfo.InvariantCulture)
            + "/" + offFinal.ProcessedDueCount.ToString(CultureInfo.InvariantCulture) + "/" + offFinal.PoseOnlySamples.ToString(CultureInfo.InvariantCulture)
            + "/" + offFinal.RecheckSamples.ToString(CultureInfo.InvariantCulture) + "/" + offFinal.RecheckCount.ToString(CultureInfo.InvariantCulture)
            + "/" + offFinal.RebuildCount.ToString(CultureInfo.InvariantCulture) + "/" + offFinal.PublishedVersion.ToString(CultureInfo.InvariantCulture));
    }
}
