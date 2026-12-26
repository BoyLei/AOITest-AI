using System;
using System.Collections.Generic;
using System.Globalization;
using WorldSpatial.V1.Contracts;
using WorldSpatial.V1.Deadline;
using WorldSpatial.V1.Deadline.EntityDue;
using WorldSpatial.V1.DynamicBackend.FatRegion;
using WorldSpatial.V1.Geometry;
using WorldSpatial.V1.Integration.Deadline;
using WorldSpatial.V1.Integration.PublicFacade;
using WorldSpatial.V1.Integration.World;
using WorldSpatial.V1.Ports;
using WorldSpatial.V1.Prediction.Safety;

namespace A23R0Independent;

/// <summary>回调净批次副本：与产品 ReadOnlySpan/借用脱钩，供独立真值集合比较。</summary>
internal sealed class NetBatchCopy
{
    public ObserverHandle Observer { get; set; }
    public long Version { get; set; }
    public List<ZoneChange> Changes { get; set; } = new();
}

/// <summary>A24 公开入口与 A21 默认透传验证：同一真实 PublicAoiWorld(hostOptions) 的 Off/On、回调重入与默认 On 回归。</summary>
internal static class ScenariosFacade
{
    private static readonly ShapeConfig box = Fixture.UnitBox();

    public static void RunForProvider(DeadlineProviderKind provider)
    {
        string tag = Fixture.ProviderTag(provider);
        RunOffFacade(provider, tag);
        RunOnFacade(provider, tag);
        RunOffReentrant(provider, tag);
        RunA21MotionDefault(provider, tag);
    }

    private static string CallbackKey(NetBatchCopy record, EntityHandle entity, Zone oldZone, Zone newZone)
    {
        return Oracle.BatchKey(record.Observer, record.Version, entity, oldZone, newZone);
    }

    private static string CallbackCanonical(List<NetBatchCopy> records)
    {
        List<string> parts = new();
        for (int i = 0; i < records.Count; i++)
        {
            NetBatchCopy record = records[i];
            for (int j = 0; j < record.Changes.Count; j++)
            {
                ZoneChange change = record.Changes[j];
                parts.Add(Oracle.BatchKey(record.Observer, record.Version, change.Entity, change.Old, change.New));
            }
        }
        parts.Sort(StringComparer.Ordinal);
        return string.Concat(parts);
    }

    private static void RunOffFacade(DeadlineProviderKind provider, string tag)
    {
        WorldSession owner = new WorldSession(Fixture.ScenarioWorldId(provider, 50), 1);
        using PublicAoiWorld world = new PublicAoiWorld(owner, provider, Fixture.OffOptions());
        List<NetBatchCopy> callbacks = new();
        world.Changed += (observer, version, changes) =>
        {
            NetBatchCopy record = new NetBatchCopy { Observer = observer, Version = version };
            for (int i = 0; i < changes.Length; i++)
            {
                record.Changes.Add(changes[i]);
            }
            callbacks.Add(record);
        };
        EntityHandle entity = world.Create(701, new Position(7.0, 0.0, 4.0), box);
        ObserverHandle obsA = world.RegisterObserver(Fixture.ViewVisibleCell0Preload01());
        ObserverHandle obsB = world.RegisterObserver(Fixture.ViewVisibleCell1Preload01());
        ObserverHandle obsFar = world.RegisterObserver(Fixture.ViewFarCell55());
        Check.Assert(world.PublishedVersion == 0 && !world.TryGetPublishedEntity(entity, out _) && world.GetState(obsA, entity) == Zone.NotFound && callbacks.Count == 0,
            "a24.off." + tag + ".beforeFirstTick", "pending handles are not published");
        Check.Assert(world.Tick(0) == TickStatus.Published, "a24.off." + tag + ".firstTick", "publish initial batch");
        HashSet<CellKey> cell0 = Oracle.RegistrationCells(new Position(7.0, 0.0, 4.0), box);
        bool initialSnap = world.TryGetPublishedEntity(entity, out HostEntitySnapshot snap0);
        bool initialZones = world.TryGetObserverZone(obsA, entity, out Zone za0) && za0 == Zone.Visible
            && world.TryGetObserverZone(obsB, entity, out Zone zb0) && zb0 == Zone.Preload
            && world.TryGetObserverZone(obsFar, entity, out Zone zf0) && zf0 == Zone.Hidden
            && world.GetState(obsA, entity) == Zone.Visible && world.GetState(obsB, entity) == Zone.Preload && world.GetState(obsFar, entity) == Zone.Hidden;
        Check.Assert(entity != default && obsA != default && obsB != default && obsFar != default
            && world.ProviderKind == provider && world.ProviderId == DeadlineProviders.GetProviderId(provider)
            && world.BoundaryPredictionCount == 0 && world.IssuedCertificateCount == 0 && world.PoseOnlySampleCount == 0
            && world.ProcessedDueCount == 0 && world.RecheckCount == 0 && !world.TryGetCertificate(entity, out _)
            && !world.TryGetAppointment(entity, out _) && initialSnap && Oracle.SameCells(snap0.RegisteredCells, cell0)
            && initialZones && world.PublishedVersion == 1 && callbacks.Count == 0,
            "a24.off." + tag + ".setup",
            "provider=" + world.ProviderId + ";pred=" + world.BoundaryPredictionCount.ToString(CultureInfo.InvariantCulture)
            + ";recheck=" + world.RecheckCount.ToString(CultureInfo.InvariantCulture) + ";version=" + world.PublishedVersion.ToString(CultureInfo.InvariantCulture)
            + ";zones=" + world.GetState(obsA, entity) + "," + world.GetState(obsB, entity) + "," + world.GetState(obsFar, entity));

        MotionPlan plan = Fixture.Plan1();
        WriteStatus motion = world.SetMotion(entity, Fixture.PlanForOffApply(plan));
        Check.Assert(world.TryGetPublishedEntity(entity, out var prior) && !prior.HasPlan && world.PublishedVersion == 1 && callbacks.Count == 0,
            "a24.off." + tag + ".planNotYetPublished", "plan queued");
        Check.Assert(world.Tick(1) == TickStatus.Published, "a24.off." + tag + ".planTick", "only the new plan changes");
        bool snapMotion = world.TryGetPublishedEntity(entity, out HostEntitySnapshot snap1);
        Check.Assert(motion == WriteStatus.Queued && snapMotion && snap1.HasPlan && Oracle.SamePlan(snap1.Plan, plan)
            && snap1.Plan.Trust == MotionTrust.GuaranteedLinear && snap1.ReservationDueTick == 101 && snap1.ReservationRevision > 0
            && world.BoundaryPredictionCount == 0 && world.IssuedCertificateCount == 0 && world.PoseOnlySampleCount == 0
            && world.ProcessedDueCount == 0 && world.RecheckCount == 1 && !world.TryGetCertificate(entity, out _)
            && !world.TryGetAppointment(entity, out _) && world.ExpansionCount == 0 && world.TruncationCount == 1
            && world.PublishedVersion == 2 && callbacks.Count == 0 && Oracle.SameCells(snap1.RegisteredCells, cell0),
            "a24.off." + tag + ".setMotion.noPredictionRealPlan",
            "status=" + motion + ";hasPlan=" + (snapMotion && snap1.HasPlan) + ";plan=" + (snapMotion ? Format.PlanText(snap1.Plan) : "missing")
            + ";resDue=" + (snapMotion ? snap1.ReservationDueTick.ToString(CultureInfo.InvariantCulture) : "0")
            + ";pred=" + world.BoundaryPredictionCount.ToString(CultureInfo.InvariantCulture) + ";recheck=" + world.RecheckCount.ToString(CultureInfo.InvariantCulture));

        WriteStatus sample10 = world.SetPosition(entity, new Position(7.05, 0.0, 4.0));
        Check.Assert(world.TryGetPublishedEntity(entity, out var oldSample) && oldSample.X == 7.0 && callbacks.Count == 0,
            "a24.off." + tag + ".sampleBeforeTick", "old coordinate is still readable");
        TickStatus tick10 = world.Tick(10);
        bool snapSample = world.TryGetPublishedEntity(entity, out HostEntitySnapshot snap2);
        Check.Assert(tick10 == TickStatus.Published && sample10 == WriteStatus.Queued && snapSample
            && Math.Abs(snap2.X - 7.05) <= 1e-9 && snap2.PoseVersion == 2 && !snap2.HasPlan
            && world.RecheckCount == 2 && world.PoseOnlySampleCount == 0 && world.BoundaryPredictionCount == 0
            && world.IssuedCertificateCount == 0 && world.ProcessedDueCount == 0 && !world.TryGetCertificate(entity, out _)
            && !world.TryGetAppointment(entity, out _) && world.PublishedVersion == 3 && callbacks.Count == 0
            && Oracle.SameCells(snap2.RegisteredCells, cell0) && world.GetState(obsA, entity) == Zone.Visible
            && world.GetState(obsB, entity) == Zone.Preload,
            "a24.off." + tag + ".ordinarySample.rechecksWithoutPrediction",
            "tick10=" + tick10 + ";sample=" + sample10 + ";x=" + (snapSample ? Check.FormatDouble(snap2.X) : "missing")
            + ";pv=" + (snapSample ? snap2.PoseVersion.ToString(CultureInfo.InvariantCulture) : "0")
            + ";recheck=" + world.RecheckCount.ToString(CultureInfo.InvariantCulture) + ";poseOnly=" + world.PoseOnlySampleCount.ToString(CultureInfo.InvariantCulture)
            + ";version=" + world.PublishedVersion.ToString(CultureInfo.InvariantCulture));

        TickStatus tick100 = world.Tick(100);
        bool snapTick = world.TryGetPublishedEntity(entity, out HostEntitySnapshot snapTick100) && snapTick100.X == 7.05
            && Math.Abs(snapTick100.X - 7.05) <= 1e-9 && snapTick100.PoseVersion == 2 && !snapTick100.HasPlan;
        Check.Assert(tick100 == TickStatus.Unchanged && world.NowTick == 100 && world.ProcessedDueCount == 0
            && world.BoundaryPredictionCount == 0 && world.IssuedCertificateCount == 0 && world.PoseOnlySampleCount == 0
            && !world.TryGetCertificate(entity, out _) && !world.TryGetAppointment(entity, out _)
            && snapTick && callbacks.Count == 0 && world.PublishedVersion == 3,
            "a24.off." + tag + ".tick.noDueNoRenewal",
            "tick100=" + tick100 + ";now=" + world.NowTick.ToString(CultureInfo.InvariantCulture) + ";due=" + world.ProcessedDueCount.ToString(CultureInfo.InvariantCulture)
            + ";pred=" + world.BoundaryPredictionCount.ToString(CultureInfo.InvariantCulture) + ";issued=" + world.IssuedCertificateCount.ToString(CultureInfo.InvariantCulture));

        Position crossPos = new Position(7.5, 0.0, 4.0);
        HashSet<CellKey> crossG = Oracle.NextRegisteredCells(cell0, crossPos, box);
        callbacks.Clear();
        WriteStatus cross = world.SetPosition(entity, crossPos);
        Check.Assert(world.GetState(obsB, entity) == Zone.Preload && world.PublishedVersion == 3 && callbacks.Count == 0,
            "a24.off." + tag + ".crossQueued", "no eager cross");
        Check.Assert(world.Tick(101) == TickStatus.Published, "a24.off." + tag + ".crossTick", "publish cross");
        bool snapCross = world.TryGetPublishedEntity(entity, out HostEntitySnapshot snap3);
        string expectedCallback = Oracle.BatchKey(obsB, 4, entity, Zone.Preload, Zone.Visible);
        string actualCallback = CallbackCanonical(callbacks);
        bool crossOk = cross == WriteStatus.Queued && snapCross && Math.Abs(snap3.X - crossPos.X) <= 1e-9 && snap3.PoseVersion == 3
            && Oracle.SameCells(snap3.RegisteredCells, crossG) && !snap3.HasPlan && !snap3.HasCertificate
            && world.PublishedVersion == 4 && world.NowTick == 101 && world.RecheckCount == 3
            && world.BoundaryPredictionCount == 0 && world.IssuedCertificateCount == 0 && world.PoseOnlySampleCount == 0
            && world.ProcessedDueCount == 0 && !world.TryGetCertificate(entity, out _) && !world.TryGetAppointment(entity, out _)
            && world.GetState(obsA, entity) == Zone.Visible && world.GetState(obsB, entity) == Zone.Visible
            && world.GetState(obsFar, entity) == Zone.Hidden && actualCallback == expectedCallback && callbacks.Count == 1;
        Check.Assert(crossOk,
            "a24.off." + tag + ".crossCell.callbackNetBatchAndZones",
            "status=" + cross + ";version=" + world.PublishedVersion.ToString(CultureInfo.InvariantCulture)
            + ";cells=" + (snapCross ? Oracle.CellsText(Oracle.ToSet(snap3.RegisteredCells)) : "missing")
            + ";callback=[" + actualCallback + "] expected=[" + expectedCallback + "] records=" + callbacks.Count.ToString(CultureInfo.InvariantCulture)
            + ";zones=" + world.GetState(obsA, entity) + "," + world.GetState(obsB, entity) + "," + world.GetState(obsFar, entity));

        WriteStatus stage = world.StageSetPosition(entity, new Position(2.0, 0.0, 4.0));
        bool stagedBefore = world.PendingStagedCount == 1;
        world.AbortPending();
        bool afterAbort = world.PendingStagedCount == 0 && world.TryGetPublishedEntity(entity, out HostEntitySnapshot snapAbort)
            && Math.Abs(snapAbort.X - 7.5) <= 1e-9 && snapAbort.PoseVersion == 3 && world.PublishedVersion == 4;
        Check.Assert(stage == WriteStatus.Queued && stagedBefore && afterAbort,
            "a24.off." + tag + ".abortPending.noStagedSideEffect",
            "stage=" + stage + ";staged=" + stagedBefore + ";pending=" + world.PendingStagedCount.ToString(CultureInfo.InvariantCulture)
            + ";version=" + world.PublishedVersion.ToString(CultureInfo.InvariantCulture));

        callbacks.Clear();
        WriteStatus removed = world.Remove(entity);
        Check.Assert(world.GetState(obsA, entity) == Zone.Visible && world.Tick(102) == TickStatus.Published,
            "a24.off." + tag + ".removeTick", "before tick still visible");
        bool removedSnap = !world.TryGetPublishedEntity(entity, out _);
        string expectedRemove = CombineSorted(new[]
        {
            Oracle.BatchKey(obsA, 5, entity, Zone.Visible, Zone.Hidden),
            Oracle.BatchKey(obsB, 5, entity, Zone.Visible, Zone.Hidden)
        });
        string actualRemove = CallbackCanonical(callbacks);
        Check.Assert(removed == WriteStatus.Queued && removedSnap && world.PublishedVersion == 5
            && world.GetState(obsA, entity) == Zone.NotFound && world.GetState(obsB, entity) == Zone.NotFound
            && world.GetState(obsFar, entity) == Zone.NotFound && world.BoundaryPredictionCount == 0
            && world.IssuedCertificateCount == 0 && world.PoseOnlySampleCount == 0 && world.ProcessedDueCount == 0
            && !world.TryGetCertificate(entity, out _) && !world.TryGetAppointment(entity, out _)
            && actualRemove == expectedRemove,
            "a24.off." + tag + ".remove.clearsAndNotifiesWithoutResidue",
            "removed=" + removed + ";version=" + world.PublishedVersion.ToString(CultureInfo.InvariantCulture)
            + ";callback=[" + actualRemove + "] expected=[" + expectedRemove + "] state=" + world.GetState(obsA, entity));
    }

    private static string CombineSorted(string[] parts)
    {
        List<string> copy = new(parts);
        copy.Sort(StringComparer.Ordinal);
        return string.Concat(copy);
    }

    private static void RunOnFacade(DeadlineProviderKind provider, string tag)
    {
        WorldSession owner = new WorldSession(Fixture.ScenarioWorldId(provider, 51), 1);
        using PublicAoiWorld world = new PublicAoiWorld(owner, provider, Fixture.ExplicitOnOptions());
        List<NetBatchCopy> callbacks = new();
        world.Changed += (observer, version, changes) =>
        {
            NetBatchCopy record = new NetBatchCopy { Observer = observer, Version = version };
            for (int i = 0; i < changes.Length; i++)
            {
                record.Changes.Add(changes[i]);
            }
            callbacks.Add(record);
        };
        EntityHandle entity = world.Create(702, new Position(7.0, 0.0, 4.0), box);
        ObserverHandle obsA = world.RegisterObserver(Fixture.ViewVisibleCell0Preload01());
        ObserverHandle obsB = world.RegisterObserver(Fixture.ViewVisibleCell1Preload01());
        ObserverHandle obsFar = world.RegisterObserver(Fixture.ViewFarCell55());
        callbacks.Clear();
        HashSet<CellKey> cell0 = Oracle.RegistrationCells(new Position(7.0, 0.0, 4.0), box);

        MotionPlan plan = Fixture.Plan1();
        WriteStatus motion = world.SetMotion(entity, plan);
        Check.Assert(!world.TryGetPublishedEntity(entity, out _) && !world.TryGetAppointment(entity, out _) && callbacks.Count == 0 && world.PublishedVersion == 0,
            "a24.on." + tag + ".setupDeferred", "no leaked entity or ticket");
        Check.Assert(world.Tick(0) == TickStatus.Published, "a24.on." + tag + ".firstTick", "publish entity and plan");
        bool appt = world.TryGetAppointment(entity, out EntityAppointment appointment0);
        bool cert = world.TryGetCertificate(entity, out SafetyCertificate certificate0);
        Check.Assert(motion == WriteStatus.Queued && world.ProviderId == DeadlineProviders.GetProviderId(provider)
            && world.BoundaryPredictionCount == 1 && world.IssuedCertificateCount == 1 && world.PoseOnlySampleCount == 0
            && world.ProcessedDueCount == 0 && world.RecheckCount == 1 && cert && certificate0.IssuedTick == 0 && certificate0.ExpiresTick == 100
            && certificate0.EffectiveHorizonTicks == 100 && appt && appointment0.DueTick == 100 && appointment0.MotionRevision == 1
            && appointment0.Ticket.IsIssued && world.TryGetPublishedEntity(entity, out HostEntitySnapshot snap1)
            && snap1.HasPlan && Oracle.SamePlan(snap1.Plan, plan) && snap1.ReservationDueTick == 100
            && Oracle.SameCells(snap1.RegisteredCells, cell0) && world.PublishedVersion == 1 && callbacks.Count == 0,
            "a24.on." + tag + ".setMotion.predictionCertificateTicket",
            "status=" + motion + ";pred=" + world.BoundaryPredictionCount.ToString(CultureInfo.InvariantCulture)
            + ";issued=" + world.IssuedCertificateCount.ToString(CultureInfo.InvariantCulture)
            + ";certExp=" + certificate0.ExpiresTick.ToString(CultureInfo.InvariantCulture)
            + ";apptDue=" + appointment0.DueTick.ToString(CultureInfo.InvariantCulture) + ";ticket=" + appointment0.Ticket.IsIssued);

        WriteStatus sample10 = world.SetPosition(entity, new Position(7.05, 0.0, 4.0));
        Check.Assert(world.TryGetPublishedEntity(entity, out var oldSample) && oldSample.X == 7.0 && callbacks.Count == 0,
            "a24.on." + tag + ".sampleBeforeTick", "old coordinate is still readable");
        TickStatus tick10 = world.Tick(10);
        bool certKept = world.TryGetCertificate(entity, out SafetyCertificate certificate1) && certificate1 == certificate0;
        bool apptKept = world.TryGetAppointment(entity, out EntityAppointment appointment1) && appointment1.DueTick == 100
            && appointment1.AppointmentRevision == appointment0.AppointmentRevision && appointment1.Ticket == appointment0.Ticket;
        Check.Assert(tick10 == TickStatus.Published && sample10 == WriteStatus.Queued && world.PoseOnlySampleCount == 1
            && world.RecheckCount == 1 && world.BoundaryPredictionCount == 1 && world.IssuedCertificateCount == 1
            && certKept && apptKept && world.TryGetPublishedEntity(entity, out HostEntitySnapshot snap2)
            && Math.Abs(snap2.X - 7.05) <= 1e-9 && snap2.PoseVersion == 2 && snap2.HasPlan && world.PublishedVersion == 2
            && callbacks.Count == 0,
            "a24.on." + tag + ".ordinarySample.poseOnlyRetained",
            "poseOnly=" + world.PoseOnlySampleCount.ToString(CultureInfo.InvariantCulture) + ";recheck=" + world.RecheckCount.ToString(CultureInfo.InvariantCulture)
            + ";certKept=" + certKept + ";apptKept=" + apptKept + ";version=" + world.PublishedVersion.ToString(CultureInfo.InvariantCulture));

        TickStatus tick100 = world.Tick(100);
        bool cert110 = world.TryGetCertificate(entity, out SafetyCertificate certificate2) && certificate2.IssuedTick == 100 && certificate2.ExpiresTick == 190;
        bool appt110 = world.TryGetAppointment(entity, out EntityAppointment appointment2) && appointment2.DueTick == 190
            && appointment2.Ticket.IsIssued && appointment2.Ticket != appointment1.Ticket && appointment2.AppointmentRevision > appointment1.AppointmentRevision;
        Check.Assert(tick100 == TickStatus.Published && world.ProcessedDueCount == 1 && world.BoundaryPredictionCount == 2
            && world.IssuedCertificateCount == 2 && cert110 && appt110 && world.RecheckCount == 2
            && world.PublishedVersion == 3 && callbacks.Count == 0 && world.TryGetPublishedEntity(entity, out HostEntitySnapshot snap3)
            && snap3.PoseVersion == 2,
            "a24.on." + tag + ".tick100.dueRenewsCertificate",
            "processed=" + world.ProcessedDueCount.ToString(CultureInfo.InvariantCulture)
            + ";cert=" + certificate2.IssuedTick.ToString(CultureInfo.InvariantCulture) + ":" + certificate2.ExpiresTick.ToString(CultureInfo.InvariantCulture)
            + ";appt=" + appointment2.DueTick.ToString(CultureInfo.InvariantCulture) + ";ticketChanged=" + (appointment2.Ticket != appointment1.Ticket)
            + ";pred=" + world.BoundaryPredictionCount.ToString(CultureInfo.InvariantCulture));

        Position crossPos = new Position(7.5, 0.0, 4.0);
        HashSet<CellKey> crossG = Oracle.NextRegisteredCells(cell0, crossPos, box);
        callbacks.Clear();
        WriteStatus cross = world.SetPosition(entity, crossPos);
        Check.Assert(world.GetState(obsB, entity) == Zone.Preload && world.PublishedVersion == 3 && callbacks.Count == 0,
            "a24.on." + tag + ".crossQueued", "no eager cross");
        Check.Assert(world.Tick(101) == TickStatus.Published, "a24.on." + tag + ".crossTick", "publish cross");
        bool crossSnap = world.TryGetPublishedEntity(entity, out HostEntitySnapshot snap4);
        string expectedCallback = Oracle.BatchKey(obsB, 4, entity, Zone.Preload, Zone.Visible);
        string actualCallback = CallbackCanonical(callbacks);
        Check.Assert(cross == WriteStatus.Queued && crossSnap && Math.Abs(snap4.X - crossPos.X) <= 1e-9 && snap4.PoseVersion == 3
            && Oracle.SameCells(snap4.RegisteredCells, crossG) && !snap4.HasPlan && !snap4.HasCertificate
            && world.PublishedVersion == 4 && world.RecheckCount == 3 && world.PoseOnlySampleCount == 1
            && world.BoundaryPredictionCount == 2 && world.IssuedCertificateCount == 2 && world.ProcessedDueCount == 1
            && !world.TryGetCertificate(entity, out _) && !world.TryGetAppointment(entity, out _)
            && world.GetState(obsA, entity) == Zone.Visible && world.GetState(obsB, entity) == Zone.Visible
            && world.GetState(obsFar, entity) == Zone.Hidden && actualCallback == expectedCallback && callbacks.Count == 1,
            "a24.on." + tag + ".boundarySample.recheckClearsAndNotifies",
            "status=" + cross + ";version=" + world.PublishedVersion.ToString(CultureInfo.InvariantCulture)
            + ";recheck=" + world.RecheckCount.ToString(CultureInfo.InvariantCulture) + ";poseOnly=" + world.PoseOnlySampleCount.ToString(CultureInfo.InvariantCulture)
            + ";callback=[" + actualCallback + "] expected=[" + expectedCallback + "] records=" + callbacks.Count.ToString(CultureInfo.InvariantCulture));
    }

    private static void RunOffReentrant(DeadlineProviderKind provider, string tag)
    {
        WorldSession owner = new WorldSession(Fixture.ScenarioWorldId(provider, 52), 1);
        using PublicAoiWorld world = new PublicAoiWorld(owner, provider, Fixture.OffOptions());
        List<NetBatchCopy> callbacks = new();
        EntityHandle entity = default;
        TickStatus nestedStatus = TickStatus.Published;
        WriteStatus queuedStatus = WriteStatus.InvalidInput;
        bool reentered = false;
        world.Changed += (observer, version, changes) =>
        {
            NetBatchCopy record = new NetBatchCopy { Observer = observer, Version = version };
            for (int i = 0; i < changes.Length; i++)
            {
                record.Changes.Add(changes[i]);
            }
            callbacks.Add(record);
            if (!reentered)
            {
                reentered = true;
                nestedStatus = world.Tick(101);
                queuedStatus = world.SetPosition(entity, new Position(7.0, 0.0, 4.0));
            }
        };
        entity = world.Create(703, new Position(7.0, 0.0, 4.0), box);
        ObserverHandle obsA = world.RegisterObserver(Fixture.ViewVisibleCell0Preload01());
        world.RegisterObserver(Fixture.ViewVisibleCell1Preload01());
        callbacks.Clear();
        world.SetMotion(entity, Fixture.PlanForOffApply(Fixture.Plan1()));
        Check.Assert(world.Tick(0) == TickStatus.Published && !reentered,"a24.off."+tag+".reentrant.silentBaseline","create/observer/plan");
        world.SetPosition(entity, new Position(7.05, 0.0, 4.0));
        Check.Assert(world.Tick(10) == TickStatus.Published,"a24.off."+tag+".reentrant.sampleTick","ordinary sample");
        callbacks.Clear();
        WriteStatus cross = world.SetPosition(entity, new Position(7.5, 0.0, 4.0));
        Check.Assert(!reentered && world.GetState(obsA,entity) == Zone.Visible && world.Tick(100) == TickStatus.Published,
            "a24.off."+tag+".reentrant.publishCross", "callback belongs to tick, not setter");
        bool beforeNext = world.TryGetPublishedEntity(entity, out HostEntitySnapshot snapBefore)
            && Math.Abs(snapBefore.X - 7.5) <= 1e-9 && snapBefore.PoseVersion == 3 && world.PublishedVersion == 3;
        Check.Assert(cross == WriteStatus.Queued && reentered && nestedStatus == TickStatus.Reentrant && queuedStatus == WriteStatus.Queued
            && callbacks.Count == 1 && beforeNext && world.NowTick == 100 && world.BoundaryPredictionCount == 0
            && world.IssuedCertificateCount == 0 && world.PoseOnlySampleCount == 0 && world.ProcessedDueCount == 0
            && !world.TryGetCertificate(entity, out _) && !world.TryGetAppointment(entity, out _),
            "a24.off." + tag + ".reentrant.nestedTickRejectedAndWriteQueued",
            "cross=" + cross + ";nested=" + nestedStatus + ";queued=" + queuedStatus + ";callbacks=" + callbacks.Count.ToString(CultureInfo.InvariantCulture)
            + ";now=" + world.NowTick.ToString(CultureInfo.InvariantCulture) + ";version=" + world.PublishedVersion.ToString(CultureInfo.InvariantCulture));

        TickStatus nextTick = world.Tick(101);
        bool afterNext = world.TryGetPublishedEntity(entity, out HostEntitySnapshot snapAfter)
            && Math.Abs(snapAfter.X - 7.0) <= 1e-9 && snapAfter.PoseVersion == 4 && world.PublishedVersion == 4;
        Check.Assert(nextTick == TickStatus.Published && afterNext && world.NowTick == 101 && callbacks.Count == 1
            && world.RecheckCount == 4 && world.BoundaryPredictionCount == 0 && world.IssuedCertificateCount == 0
            && world.PoseOnlySampleCount == 0 && world.ProcessedDueCount == 0 && !world.TryGetCertificate(entity, out _)
            && !world.TryGetAppointment(entity, out _) && world.GetState(obsA, entity) == Zone.Visible,
            "a24.off." + tag + ".reentrant.queuedWriteAppliedNoPrediction",
            "tick=" + nextTick + ";x=" + (afterNext ? Check.FormatDouble(snapAfter.X) : "missing")
            + ";pv=" + (afterNext ? snapAfter.PoseVersion.ToString(CultureInfo.InvariantCulture) : "0")
            + ";recheck=" + world.RecheckCount.ToString(CultureInfo.InvariantCulture) + ";version=" + world.PublishedVersion.ToString(CultureInfo.InvariantCulture)
            + ";callbacks=" + callbacks.Count.ToString(CultureInfo.InvariantCulture));
    }

    private static void RunA21MotionDefault(DeadlineProviderKind provider, string tag)
    {
        using WorldFrameDriver driver = WorldFrameDriver.Create("motion", provider);
        IReadOnlyList<WorldFrameReadout> frames = driver.Run();
        WorldFrameReadout f0 = frames[0];
        bool edgeOk = f0.TryGetEntity("edge", out WorldEntityReadout edge);
        WorldEntityReadout edge100 = null;
        bool f40Found = false;
        bool f100Found = false;
        WorldFrameReadout f40 = null;
        WorldFrameReadout f100 = null;
        long dueBeforeBoundary = -1;
        for (int i = 0; i < frames.Count; i++)
        {
            if (frames[i].Tick == 40)
            {
                f40 = frames[i];
                f40Found = true;
            }
            if (frames[i].Tick == 100)
            {
                dueBeforeBoundary = i == 0 ? -1 : frames[i-1].Diagnostics.ProcessedDueCount;
                f100 = frames[i];
                f100Found = true;
            }
        }
        bool edge100Ok = f100Found && f100.TryGetEntity("edge", out edge100);
        bool defaultOn = frames.Count == 33 && f0.Diagnostics.ProviderKind == provider.ToString()
            && f0.Diagnostics.ProviderId == DeadlineProviders.GetProviderId(provider)
            && f0.Diagnostics.BoundaryPredictionCount > 0 && f0.Diagnostics.IssuedCertificateCount > 0
            && edgeOk && edge.HasPlan && edge.HasCertificate && edge.HasAppointment && edge.AppointmentDueTick == 100
            && edge.PoseVersion == 1 && edge.ShapeVersion == 1
            && f40Found && f40.Diagnostics.PoseOnlySampleCount > 0
            && f40.Diagnostics.BoundaryPredictionCount == f0.Diagnostics.BoundaryPredictionCount
            && edge100Ok && dueBeforeBoundary == 1 && f100.Diagnostics.ProcessedDueCount == dueBeforeBoundary
            && edge100.HasPlan && edge100.HasCertificate && edge100.HasAppointment
            && edge100.X == 7.5 && edge100.Certificate.IssuedTick == 100 && edge100.AppointmentDueTick == 300
            && edge100.Certificate.ExpiresTick == edge100.AppointmentDueTick
            && edge100.AppointmentMotionRevision == edge.AppointmentMotionRevision && edge100.AppointmentRevision > edge.AppointmentRevision && driver.FramesHash.Length == 64;
        Check.Assert(defaultOn,
            "a21." + tag + ".motionDefaultOn.predictionAndDueThroughPublicFacade",
            "frames=" + frames.Count.ToString(CultureInfo.InvariantCulture) + ";provider=" + f0.Diagnostics.ProviderId
            + ";pred0=" + f0.Diagnostics.BoundaryPredictionCount.ToString(CultureInfo.InvariantCulture)
            + ";issued0=" + f0.Diagnostics.IssuedCertificateCount.ToString(CultureInfo.InvariantCulture)
            + ";edgeDue=" + (edgeOk ? edge.AppointmentDueTick.ToString(CultureInfo.InvariantCulture) : "missing")
            + ";poseOnly40=" + (f40Found ? f40.Diagnostics.PoseOnlySampleCount.ToString(CultureInfo.InvariantCulture) : "missing")
            + ";due100=" + (f100Found ? f100.Diagnostics.ProcessedDueCount.ToString(CultureInfo.InvariantCulture) : "missing")
            + ";framesHashLen=" + driver.FramesHash.Length.ToString(CultureInfo.InvariantCulture));
    }
}
