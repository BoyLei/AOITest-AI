using System;
using System.Collections.Generic;
using System.Globalization;
using WorldSpatial.V1.Contracts;
using WorldSpatial.V1.DynamicBackend.FatRegion;
using WorldSpatial.V1.MovementInput;
using WorldSpatial.V1.Ports;
using WorldSpatial.V1.Prediction.Boundaries;
using WorldSpatial.V1.Prediction.Safety;

namespace Independent.A10;

/// <summary>A10 非作者独立功能测试：真实 A03/A08/A09/A10 黑盒组合，独立手算安全窗口、边界与顺序真值。</summary>
internal static class Program
{
    private static readonly WorldSession world = new WorldSession(41, 7);
    private static readonly WorldSession foreignWorld = new WorldSession(99, 8);

    private static ShapeConfig UnitBox => new ShapeConfig(ShapeKind.Box, default, new Position(1, 1, 1), 0, 0);

    private static ShapeConfig GrownBox => new ShapeConfig(ShapeKind.Box, default, new Position(2, 1, 1), 0, 0);

    private static int Main(string[] args)
    {
        string fault = args.Length > 0 ? args[0] : "none";
        CheckLog log = new CheckLog(fault);
        RunCase("window", log, () => WindowZeroChecks(log, fault));
        RunCase("boundary", log, () => BoundaryExpiry(log, fault));
        RunCase("guards", log, () => IssueGuards(log, fault));
        RunCase("region", log, () => RegionCaps(log, fault));
        RunCase("staleForced", log, () => StaleA08Forced(log, fault));
        RunCase("staleOrientation", log, () => StaleA08Orientation(log, fault));
        RunCase("staleShape", log, () => StaleA08Shape(log, fault));
        RunCase("staleMotion", log, () => StaleA08Motion(log, fault));
        RunCase("staleInvalidation", log, () => StaleA08Invalidation(log, fault));
        RunCase("staleDeviation", log, () => StaleA08DeviationAndEarlyStop(log, fault));
        RunCase("probe", log, () => OldPlanProbe(log));
        RunCase("oldGen", log, () => OldGeneration(log, fault));
        RunCase("rejectConflict", log, () => RejectAndConflict(log, fault));
        RunCase("boundary499", log, () => ConservativeBoundary499(log, fault));
        RunCase("boundary79", log, () => ConservativeBoundary79(log, fault));
        RunCase("external", log, () => ExternalPrediction(log, fault));
        for (int i = 0; i < log.Lines.Count; i++)
        {
            Console.WriteLine(log.Lines[i]);
        }
        Console.WriteLine(log.ResultLine());
        return log.Errors == 0 ? 0 : 3;
    }

    private static void RunCase(string name, CheckLog log, Action action)
    {
        try
        {
            action();
        }
        catch (Exception error)
        {
            log.Check(name + ".unhandled", "no exception", error.GetType().Name + ":" + error.Message);
        }
    }

    private static Context StandardContext(long predictionLimit = 1000, RegionLimits? regions = null)
    {
        return new Context(world, 8.0, 0, 1000, predictionLimit, IndexLayer.Coarse, regions);
    }

    private static MotionPlan Plan(double velocityX, long revision, long validUntil = 10000, MotionTrust trust = MotionTrust.GuaranteedLinear)
    {
        return new MotionPlan(new Position(velocityX, 0, 0), validUntil, revision, trust);
    }

    private static void WindowZeroChecks(CheckLog log, string fault)
    {
        Context context = StandardContext();
        EntityHandle handle = context.CreateRegistered(10, new Position(4, 0, 4), UnitBox, Plan(2, 1));
        FatReservation reservation;
        context.Backend.TryGetReservation(handle, out reservation);
        Subject book = new Subject(context, fault);
        SafetyIssueResult issue = book.IssueCertificate(handle, 0);
        log.Check("window.issued", "Issued", issue.Status.ToString());
        log.Check("window.certificate", "0|1000|1000|m1|p1|s1|r" + reservation.Revision + "|4,0,4|sweep3.5..6.5", CertificateSummary(issue.Certificate));
        log.Check("window.predictionCount", "1", book.BoundaryPredictionCount.ToString());
        long[] ticks = new long[] { 16, 33, 50, 75, 100, 150, 200, 250, 300 };
        string backendBefore = BackendCounters(context);
        string membershipBefore = MembershipCounters(context);
        string staleBackend = BackendState(context, handle);
        for (int i = 0; i < ticks.Length; i++)
        {
            long tick = ticks[i];
            Position position = new Position(4 + 2.0 * tick / 1000.0, 0, 4);
            SafetySampleResult sample = book.ApplyOrdinarySample(handle, position, tick);
            string actual = sample.Status + "|" + B(sample.PosePublished) + "|" + B(sample.Certificate == issue.Certificate)
                + "|" + PublishedState(context, handle) + "|" + book.PoseOnlySampleCount
                + "|" + book.BoundaryPredictionCount + "|" + book.CertificateCount
                + "|" + B(BackendCounters(context) == backendBefore) + "|" + B(MembershipCounters(context) == membershipBefore);
            string expectedPublished = PositionKey(position) + "|pv" + (2 + i) + "|sv1|plantrue|rev1";
            string expected = "PoseOnly|true|true|" + expectedPublished + "|" + (i + 1) + "|1|1|true|true";
            log.Check("window.sample." + tick, expected, actual);
            if (i == 0)
            {
                log.Check("window.first.authoritative", expectedPublished, PublishedState(context, handle));
                log.Check("window.first.noChecks", "true|true|true",
                    B(BackendCounters(context) == backendBefore) + "|" + B(MembershipCounters(context) == membershipBefore)
                    + "|" + B(book.BoundaryPredictionCount == 1 && book.CertificateCount == 1));
            }
        }
        log.Check("window.a08Stale", staleBackend, BackendState(context, handle));
        SafetySyncResult retained = book.NotifyOrdinaryAttributeSync(handle, 500);
        log.Check("attribute.retained", "Retained|cert|true",
            retained.Status + "|" + (retained.Certificate == default ? "nocert" : "cert") + "|" + B(retained.Certificate == issue.Certificate));
        log.Check("attribute.noChecks", "true|true|true",
            B(BackendCounters(context) == backendBefore) + "|" + B(MembershipCounters(context) == membershipBefore)
            + "|" + B(book.BoundaryPredictionCount == 1));
        SafetySyncResult expired = book.NotifyOrdinaryAttributeSync(handle, 1000);
        log.Check("attribute.expired", "RecheckRequired|nocert|false|0|1",
            expired.Status + "|" + (expired.Certificate == default ? "nocert" : "cert")
            + "|" + B(HasCertificate(book, handle)) + "|" + book.CertificateCount + "|" + book.BoundaryPredictionCount);
        SafetySyncResult again = book.NotifyOrdinaryAttributeSync(handle, 1000);
        log.Check("attribute.noCertificate", "NoCertificate|nocert", again.Status + "|" + (again.Certificate == default ? "nocert" : "cert"));
        SafetySyncResult negative = book.NotifyOrdinaryAttributeSync(handle, -1);
        log.Check("attribute.negativeTick", "InvalidInput|nocert", negative.Status + "|" + (negative.Certificate == default ? "nocert" : "cert"));
        EntityHandle foreign = new EntityHandle(foreignWorld, 0, 1);
        SafetySyncResult foreignSync = book.NotifyOrdinaryAttributeSync(foreign, 0);
        log.Check("attribute.foreign", "InvalidHandle|nocert", foreignSync.Status + "|" + (foreignSync.Certificate == default ? "nocert" : "cert"));
    }

    private static void BoundaryExpiry(CheckLog log, string fault)
    {
        Context context = StandardContext(3000);
        EntityHandle handle = context.CreateRegistered(11, new Position(4, 0, 4), UnitBox, Plan(2, 1));
        FatReservation reservation;
        context.Backend.TryGetReservation(handle, out reservation);
        Subject book = new Subject(context, fault);
        SafetyIssueResult issue = book.IssueCertificate(handle, 0);
        log.Check("boundary.issued", "Issued|cert", IssueOutcome(issue));
        log.Check("boundary.certificate", "0|1750|1750|m1|p1|s1|r" + reservation.Revision + "|4,0,4|sweep3.5..8", CertificateSummary(issue.Certificate));
        string backendBefore = BackendCounters(context);
        Position beforePosition = new Position(4 + 2.0 * 1749 / 1000.0, 0, 4);
        SafetySampleResult beforeSample = book.ApplyOrdinarySample(handle, beforePosition, 1749);
        log.Check("boundary.beforeExpiry", "PoseOnly|true|true|" + PublishedState(context, handle) + "|true",
            beforeSample.Status + "|" + B(beforeSample.PosePublished) + "|" + B(beforeSample.Certificate == issue.Certificate)
            + "|" + PublishedState(context, handle) + "|" + B(BackendCounters(context) == backendBefore));
        long recheckBefore = context.Backend.RecheckCount;
        SafetyCertificate oldCertificate = issue.Certificate;
        Position atExpiry = new Position(4 + 2.0 * 1750 / 1000.0, 0, 4);
        SafetySampleResult boundarySample = book.ApplyOrdinarySample(handle, atExpiry, 1750);
        bool oldGone = !HasCertificate(book, handle) || !CertificateEquals(book, handle, oldCertificate);
        log.Check("boundary.atExpiry", "true|true|true|true",
            B(boundarySample.Status != SafetySampleStatus.PoseOnly) + "|" + B(boundarySample.PosePublished && Near(boundarySample.PublishedPosition, atExpiry))
            + "|" + B(context.Backend.RecheckCount > recheckBefore) + "|" + B(oldGone));
        log.Check("boundary.atExpiry.published", PositionKey(atExpiry) + "|pv3|sv1", PublishedStateCore(context, handle));

        Context crossContext = StandardContext(3000);
        EntityHandle crossHandle = crossContext.CreateRegistered(12, new Position(4, 0, 4), UnitBox, Plan(2, 1));
        Subject crossBook = new Subject(crossContext, fault);
        SafetyIssueResult crossIssue = crossBook.IssueCertificate(crossHandle, 0);
        long crossRecheck = crossContext.Backend.RecheckCount;
        Position crossPosition = new Position(4 + 2.0 * 1760 / 1000.0, 0, 4);
        SafetySampleResult crossSample = crossBook.ApplyOrdinarySample(crossHandle, crossPosition, 1760);
        bool crossOldGone = !HasCertificate(crossBook, crossHandle) || !CertificateEquals(crossBook, crossHandle, crossIssue.Certificate);
        log.Check("boundary.crossFrame", "true|true|true|true",
            B(crossSample.Status != SafetySampleStatus.PoseOnly) + "|" + B(crossSample.PosePublished && Near(crossSample.PublishedPosition, crossPosition))
            + "|" + B(crossContext.Backend.RecheckCount > crossRecheck) + "|" + B(crossOldGone));
        log.Check("boundary.crossFrame.published", PositionKey(crossPosition) + "|pv2|sv1|plantrue|rev1", PublishedState(crossContext, crossHandle));
    }

    private static void IssueGuards(CheckLog log, string fault)
    {
        Context shortContext = StandardContext();
        EntityHandle shortHandle = shortContext.CreateRegistered(20, new Position(4, 0, 4), UnitBox, Plan(2, 1, 50));
        FatReservation shortReservation;
        shortContext.Backend.TryGetReservation(shortHandle, out shortReservation);
        Subject shortBook = new Subject(shortContext, fault);
        SafetyIssueResult shortIssue = shortBook.IssueCertificate(shortHandle, 0);
        log.Check("short.issue", "Issued|cert|50|50|true",
            IssueOutcome(shortIssue) + "|" + shortIssue.Certificate.ExpiresTick + "|" + shortIssue.Certificate.EffectiveHorizonTicks
            + "|" + B(shortIssue.Certificate.ExpiresTick <= shortReservation.DueTick));
        SafetySampleResult shortSample = shortBook.ApplyOrdinarySample(shortHandle, new Position(4 + 2.0 * 0.05, 0, 4), 50);
        log.Check("short.expiredSample", "RecheckedPoseWritten|true|nocert|" + PublishedState(shortContext, shortHandle),
            SampleAndNothing(shortSample) + "|" + PublishedState(shortContext, shortHandle));
        FatRegionSnapshot shortBackend;
        shortContext.Backend.TryGetSnapshot(shortHandle, out shortBackend);
        log.Check("short.planCleared", "false|true|50",
            B(PublishedHasPlan(shortContext, shortHandle)) + "|" + B(!shortBackend.Plan.HasValue) + "|" + shortBackend.Reservation.DueTick);

        Context noPlanContext = StandardContext();
        EntityHandle noPlanHandle = noPlanContext.CreateRegistered(21, new Position(4, 0, 4), UnitBox, null);
        Subject noPlanBook = new Subject(noPlanContext, fault);
        SafetyIssueResult noPlanIssue = noPlanBook.IssueCertificate(noPlanHandle, 0);
        log.Check("noPlan.issue", "Unproven|default", IssueOutcome(noPlanIssue));
        log.Check("noPlan.noPrediction", "0|0", noPlanBook.BoundaryPredictionCount + "|" + noPlanBook.CertificateCount);
        long noPlanRechecks = noPlanContext.Backend.RecheckCount;
        SafetySampleResult noPlanSample = noPlanBook.ApplyOrdinarySample(noPlanHandle, new Position(4.05, 0, 4), 100);
        log.Check("noPlan.conservative", "RecheckedPoseWritten|true|nocert|4.05,0,4|pv2|sv1|planfalse|rev-|true",
            SampleAndNothing(noPlanSample) + "|" + PublishedState(noPlanContext, noPlanHandle) + "|" + B(noPlanContext.Backend.RecheckCount > noPlanRechecks));

        Context instantContext = StandardContext();
        MotionPlan instantPlan = new MotionPlan(new Position(2, 0, 0), 10000, 1, MotionTrust.InstantaneousOnly);
        EntityHandle instantHandle = instantContext.CreateRegistered(22, new Position(4, 0, 4), UnitBox, instantPlan);
        Subject instantBook = new Subject(instantContext, fault);
        SafetyIssueResult instantIssue = instantBook.IssueCertificate(instantHandle, 0);
        log.Check("unprovable.instantaneous.issue", "Unproven|default|0|1",
            IssueOutcome(instantIssue) + "|" + instantBook.CertificateCount + "|" + instantBook.BoundaryPredictionCount);
        long instantRechecks = instantContext.Backend.RecheckCount;
        SafetySampleResult instantSample = instantBook.ApplyOrdinarySample(instantHandle, new Position(4.02, 0, 4), 10);
        log.Check("unprovable.instantaneous.fallback", "RecheckedPoseWritten|true|nocert|4.02,0,4|pv2|sv1|planfalse|rev-|true",
            SampleAndNothing(instantSample) + "|" + PublishedState(instantContext, instantHandle) + "|" + B(instantContext.Backend.RecheckCount > instantRechecks));

        Context expiredContext = StandardContext();
        EntityHandle expiredHandle = expiredContext.CreateRegistered(23, new Position(4, 0, 4), UnitBox, Plan(2, 1, 10));
        Subject expiredBook = new Subject(expiredContext, fault);
        SafetyIssueResult expiredIssue = expiredBook.IssueCertificate(expiredHandle, 10);
        log.Check("expiredPlan.issue", "Unproven|default", IssueOutcome(expiredIssue));

        Context invalidContext = StandardContext();
        EntityHandle invalidHandle = invalidContext.CreateRegistered(24, new Position(4, 0, 4), UnitBox, Plan(2, 1));
        Subject invalidBook = new Subject(invalidContext, fault);
        log.Check("guards.invalidHandles", "InvalidHandle|InvalidHandle|InvalidInput",
            invalidBook.IssueCertificate(default(EntityHandle), 0).Status + "|"
            + invalidBook.IssueCertificate(new EntityHandle(foreignWorld, 0, 1), 0).Status + "|"
            + invalidBook.IssueCertificate(invalidHandle, -1).Status);
        EntityHandle liveOnly = invalidContext.Movement.Create(25, new Position(4, 0, 4), UnitBox);
        invalidContext.Movement.Commit();
        log.Check("guards.unregistered", "NotRegistered|default", IssueOutcome(invalidBook.IssueCertificate(liveOnly, 0)));
        invalidContext.Movement.SetPosition(invalidHandle, new Position(4.01, 0, 4));
        log.Check("guards.pendingConflict", "Conflict|default|0",
            IssueOutcome(invalidBook.IssueCertificate(invalidHandle, 0)) + "|" + invalidBook.CertificateCount);
        invalidContext.Movement.AbortPending();
        log.Check("guards.afterAbort", "Issued|cert", IssueOutcome(invalidBook.IssueCertificate(invalidHandle, 0)));
    }

    private static void RegionCaps(CheckLog log, string fault)
    {
        Context strictContext = StandardContext(1000, new RegionLimits(100, 200, 300));
        EntityHandle strictHandle = strictContext.CreateRegistered(30, new Position(4, 0, 4), UnitBox, Plan(2, 1));
        FatReservation strictReservation;
        strictContext.Backend.TryGetReservation(strictHandle, out strictReservation);
        Subject strictBook = new Subject(strictContext, fault);
        SafetyIssueResult strictIssue = strictBook.IssueCertificate(strictHandle, 0);
        log.Check("region.strict.initial", "Issued|cert|100|100|true",
            IssueOutcome(strictIssue) + "|" + strictIssue.Certificate.ExpiresTick + "|" + strictIssue.Certificate.EffectiveHorizonTicks
            + "|" + B(strictIssue.Certificate.ExpiresTick <= strictReservation.DueTick));
        SafetySampleResult strictSample = strictBook.ApplyOrdinarySample(strictHandle, new Position(4 + 2.0 * 0.1, 0, 4), 100);
        FatReservation strictAfter;
        strictContext.Backend.TryGetReservation(strictHandle, out strictAfter);
        log.Check("region.strict.reissue", "RecheckedAndReissued|200|100|true",
            strictSample.Status + "|" + strictSample.Certificate.ExpiresTick + "|" + strictSample.Certificate.EffectiveHorizonTicks
            + "|" + B(strictSample.Certificate.ExpiresTick <= strictAfter.DueTick));

        Context relaxedContext = StandardContext(1000);
        EntityHandle relaxedHandle = relaxedContext.CreateRegistered(31, new Position(4, 0, 4), UnitBox, Plan(2, 1));
        FatReservation relaxedReservation;
        relaxedContext.Backend.TryGetReservation(relaxedHandle, out relaxedReservation);
        Subject relaxedBook = new Subject(relaxedContext, fault);
        SafetyIssueResult relaxedIssue = relaxedBook.IssueCertificate(relaxedHandle, 100);
        log.Check("reservation.relaxed.capped", "Issued|cert|1000|900|true|1000",
            IssueOutcome(relaxedIssue) + "|" + relaxedIssue.Certificate.ExpiresTick + "|" + relaxedIssue.Certificate.EffectiveHorizonTicks
            + "|" + B(relaxedIssue.Certificate.ExpiresTick <= relaxedReservation.DueTick) + "|" + relaxedReservation.DueTick);
        log.Check("reservation.relaxed.notExtended", "1000|1100", relaxedIssue.Certificate.ExpiresTick + "|" + (relaxedIssue.Certificate.IssuedTick + 1000));
    }

    private static EntityHandle PrepareAdvanced(Context context, Subject book, long entityId)
    {
        EntityHandle handle = context.CreateRegistered(entityId, new Position(4, 0, 4), UnitBox, Plan(2, 1));
        book.IssueCertificate(handle, 0);
        book.ApplyOrdinarySample(handle, new Position(4.2, 0, 4), 100);
        book.ApplyOrdinarySample(handle, new Position(4.4, 0, 4), 200);
        book.ApplyOrdinarySample(handle, new Position(4.6, 0, 4), 300);
        return handle;
    }

    private static void StaleA08Forced(CheckLog log, string fault)
    {
        Context context = StandardContext();
        Subject book = new Subject(context, fault);
        EntityHandle handle = PrepareAdvanced(context, book, 40);
        log.Check("staleSetup.a03AdvancedA08Stale", "4.6,0,4|pv4|sv1|plantrue|rev1|3.5|6.5|3.5|4.5|d1000|plantrue|pose4,0,4|pv1|sv1",
            PublishedState(context, handle) + "|" + BackendState(context, handle));
        long expansionsBefore = context.Backend.ExpansionCount;
        long rebuildsBefore = context.Backend.RebuildCount;
        SafetySampleResult forced = book.ApplyForcedDisplacement(handle, new Position(9, 0, 4), 300);
        log.Check("forced.result", "RecheckedPoseWritten|true|nocert|9,0,4",
            SampleAndNothing(forced) + "|" + PositionKey(forced.PublishedPosition));
        log.Check("forced.published", "9,0,4|pv5|sv1|planfalse|rev-", PublishedState(context, handle));
        log.Check("forced.backend", "8.5|9.5|3.5|4.5|d300|planfalse|pose9,0,4|pv5|sv1", BackendState(context, handle));
        log.Check("forced.noOldPlanExpansion", "true|true|true",
            B(context.Backend.ExpansionCount == expansionsBefore) + "|" + B(context.Backend.RebuildCount > rebuildsBefore)
            + "|" + B(!HasCertificate(book, handle) && book.CertificateCount == 0));
    }

    private static void StaleA08Orientation(CheckLog log, string fault)
    {
        Context context = StandardContext();
        Subject book = new Subject(context, fault);
        EntityHandle handle = PrepareAdvanced(context, book, 41);
        double quarter = Math.Sqrt(0.5);
        Rotation turned = new Rotation(0, quarter, 0, quarter);
        SafetyOperationResult result = book.ApplyOrientationChange(handle, turned, 300);
        log.Check("staleA08.orientation.result", "AppliedNoWindow|nocert", OperationOutcome(result));
        FatRegionSnapshot snapshot;
        context.Backend.TryGetSnapshot(handle, out snapshot);
        log.Check("staleA08.orientation.usesAuthoritative", "4.6|5|true",
            Num(snapshot.Pose.Position.X) + "|" + snapshot.Pose.PoseVersion + "|" + B(snapshot.Pose.Orientation == turned));
        log.Check("staleA08.orientation.backend", "4.1|5.1|3.5|4.5|d300|planfalse|pose4.6,0,4|pv5|sv1", BackendState(context, handle));
        log.Check("staleA08.orientation.published", "4.6,0,4|pv5|sv1|planfalse|rev-", PublishedState(context, handle));
    }

    private static void StaleA08Shape(CheckLog log, string fault)
    {
        Context context = StandardContext();
        Subject book = new Subject(context, fault);
        EntityHandle handle = PrepareAdvanced(context, book, 42);
        SafetyOperationResult result = book.ApplyShapeChange(handle, GrownBox, 300);
        log.Check("staleA08.shape.result", "AppliedNoWindow|nocert", OperationOutcome(result));
        log.Check("staleA08.shape.backend", "3.6|5.6|3.5|4.5|d300|planfalse|pose4.6,0,4|pv4|sv2", BackendState(context, handle));
        FatRegionSnapshot snapshot;
        context.Backend.TryGetSnapshot(handle, out snapshot);
        log.Check("staleA08.shape.detail", "true|true", B(snapshot.Shape == GrownBox) + "|" + B(snapshot.Pose.Orientation == Rotation.Identity));
        log.Check("staleA08.shape.published", "4.6,0,4|pv4|sv2|planfalse|rev-", PublishedState(context, handle));
    }

    private static void StaleA08Motion(CheckLog log, string fault)
    {
        Context context = StandardContext();
        Subject book = new Subject(context, fault);
        EntityHandle handle = PrepareAdvanced(context, book, 43);
        MotionPlan changed = Plan(1, 2);
        SafetyOperationResult result = book.ApplyMotionChange(handle, changed, 300);
        log.Check("staleA08.motion.result", "Reissued|cert|1300|1000|m2|4.6,0,4",
            OperationOutcome(result) + "|" + result.Certificate.ExpiresTick + "|" + result.Certificate.EffectiveHorizonTicks
            + "|m" + result.Certificate.MotionRevision + "|" + PositionKey(result.Certificate.StartPosition));
        log.Check("staleA08.motion.backend", "4.1|6.1|3.5|4.5|d1300|plantrue|pose4.6,0,4|pv4|sv1", BackendState(context, handle));
        log.Check("staleA08.motion.published", "4.6,0,4|pv4|sv1|plantrue|rev2", PublishedState(context, handle));
    }

    private static void StaleA08Invalidation(CheckLog log, string fault)
    {
        Context context = StandardContext();
        Subject book = new Subject(context, fault);
        EntityHandle handle = PrepareAdvanced(context, book, 44);
        SafetyOperationResult result = book.NotifyInvalidation(handle, 300);
        log.Check("staleA08.invalidation.result", "AppliedNoWindow|nocert", OperationOutcome(result));
        log.Check("staleA08.invalidation.backend", "4.1|5.1|3.5|4.5|d300|planfalse|pose4.6,0,4|pv4|sv1", BackendState(context, handle));
        log.Check("staleA08.invalidation.published", "4.6,0,4|pv4|sv1|planfalse|rev-", PublishedState(context, handle));
        log.Check("staleA08.invalidation.certificate", "false|0", B(HasCertificate(book, handle)) + "|" + book.CertificateCount);
    }

    private static void StaleA08DeviationAndEarlyStop(CheckLog log, string fault)
    {
        Context deviationContext = StandardContext();
        Subject deviationBook = new Subject(deviationContext, fault);
        EntityHandle deviationHandle = PrepareAdvanced(deviationContext, deviationBook, 45);
        long deviationExpansions = deviationContext.Backend.ExpansionCount;
        long deviationRebuilds = deviationContext.Backend.RebuildCount;
        SafetySampleResult deviation = deviationBook.ApplyOrdinarySample(deviationHandle, new Position(8, 0, 4), 400);
        log.Check("deviation.oldPlanNotRescheduled", "7.5|8.5|3.5|4.5|d400|planfalse|pose8,0,4|pv5|sv1|true|true|RecheckedPoseWritten|true|nocert",
            BackendState(deviationContext, deviationHandle) + "|" + B(deviationContext.Backend.ExpansionCount == deviationExpansions)
            + "|" + B(deviationContext.Backend.RebuildCount > deviationRebuilds) + "|" + SampleAndNothing(deviation));
        log.Check("deviation.published", "8,0,4|pv5|sv1|planfalse|rev-", PublishedState(deviationContext, deviationHandle));

        Context stopContext = StandardContext();
        Subject stopBook = new Subject(stopContext, fault);
        EntityHandle stopHandle = PrepareAdvanced(stopContext, stopBook, 46);
        long stopExpansions = stopContext.Backend.ExpansionCount;
        SafetySampleResult stop = stopBook.ApplyOrdinarySample(stopHandle, new Position(4.6, 0, 4), 1000);
        log.Check("earlyStop.oldPlanNotRescheduled", "4.1|5.1|3.5|4.5|d1000|planfalse|pose4.6,0,4|pv5|sv1|true|true|RecheckedPoseWritten|true|nocert",
            BackendState(stopContext, stopHandle) + "|" + B(stopContext.Backend.ExpansionCount == stopExpansions)
            + "|" + B(!PublishedHasPlan(stopContext, stopHandle)) + "|" + SampleAndNothing(stop));
        log.Check("earlyStop.noOldPlanExpansion", "true", B(stopContext.Backend.ExpansionCount == stopExpansions));
        log.Check("earlyStop.published", "4.6,0,4|pv5|sv1|planfalse|rev-", PublishedState(stopContext, stopHandle));
    }

    private static void OldPlanProbe(CheckLog log)
    {
        Context context = StandardContext();
        EntityHandle handle = context.CreateRegistered(60, new Position(4, 0, 4), UnitBox, Plan(2, 1));
        long expansionsBefore = context.Backend.ExpansionCount;
        RealPose proposed = new RealPose(handle, new Position(9, 0, 4), Rotation.Identity, 2, 1);
        context.Backend.ApplyActual(handle, proposed, UnitBox, 300);
        FatRegionSnapshot snapshot;
        context.Backend.TryGetSnapshot(handle, out snapshot);
        log.Check("probe.oldPlanWouldExpand", "11.5|d1300|plantrue|plus1",
            Num(snapshot.FatBounds.MaxX) + "|d" + snapshot.Reservation.DueTick + "|plan" + B(snapshot.Plan.HasValue)
            + "|plus" + (context.Backend.ExpansionCount - expansionsBefore));
    }

    private static void OldGeneration(CheckLog log, string fault)
    {
        Context context = StandardContext();
        Subject book = new Subject(context, fault);
        EntityHandle first = context.CreateRegistered(50, new Position(4, 0, 4), UnitBox, Plan(2, 1));
        SafetyIssueResult firstIssue = book.IssueCertificate(first, 0);
        log.Check("oldGen.firstIssued", "Issued|cert", IssueOutcome(firstIssue));
        context.Movement.Remove(first);
        context.Movement.Commit();
        context.Backend.Remove(first);
        log.Check("oldGen.firstRemoved", "false", B(HasCertificate(book, first)));
        SafetySampleResult staleSample = book.ApplyOrdinarySample(first, new Position(4.02, 0, 4), 10);
        log.Check("oldGen.staleSampleRejected", "InvalidHandle|false|nocert", SampleAndNothing(staleSample));
        EntityHandle second = context.Movement.Create(51, new Position(4, 0, 4), UnitBox);
        context.Movement.SetMotion(second, Plan(2, 1));
        context.Movement.Commit();
        RealPose secondPose = new RealPose(second, new Position(4, 0, 4), Rotation.Identity, 1, 1);
        FatRegionResult registered = context.Backend.Register(second, secondPose, UnitBox, Plan(2, 1), 0);
        log.Check("oldGen.secondSameSlotNewGeneration", "true|Registered",
            B(second.Slot == first.Slot && second.Generation > first.Generation) + "|" + registered.Outcome);
        SafetyIssueResult secondIssue = book.IssueCertificate(second, 0);
        log.Check("oldGen.secondIssued", "Issued|cert", IssueOutcome(secondIssue));
        string secondBefore = PublishedState(context, second);
        SafetySampleResult oldOnNewSample = book.ApplyOrdinarySample(first, new Position(4.02, 0, 4), 10);
        log.Check("oldGen.noEffectOnNew", "InvalidHandle|true",
            oldOnNewSample.Status + "|" + B(PublishedState(context, second) == secondBefore));
        SafetyIssueResult staleIssue = book.IssueCertificate(first, 10);
        log.Check("oldGen.staleIssueNotRegistered", "NotRegistered|default|true",
            IssueOutcome(staleIssue) + "|" + B(HasCertificate(book, second)));
        SafetySampleResult staleForced = book.ApplyForcedDisplacement(first, new Position(9, 0, 4), 20);
        log.Check("oldGen.staleForcedRejected", "InvalidHandle|false|true",
            staleForced.Status + "|" + B(staleForced.PosePublished) + "|" + B(PublishedState(context, second) == secondBefore));
    }

    private static void RejectAndConflict(CheckLog log, string fault)
    {
        Context context = StandardContext();
        Subject book = new Subject(context, fault);
        EntityHandle handle = context.CreateRegistered(70, new Position(4, 0, 4), UnitBox, Plan(2, 1));
        book.IssueCertificate(handle, 0);
        book.ApplyOrdinarySample(handle, new Position(4.2, 0, 4), 100);
        string publishedBefore = PublishedState(context, handle);
        context.Backend.Remove(handle);
        SafetySampleResult rejected = book.ApplyForcedDisplacement(handle, new Position(9, 0, 4), 200);
        log.Check("reject.noPosePublished", "RecheckRejected|false|true|true",
            rejected.Status + "|" + B(rejected.PosePublished) + "|" + B(PublishedState(context, handle) == publishedBefore)
            + "|" + B(!HasCertificate(book, handle)));
        log.Check("reject.publishedPositionDefault", "true", B(rejected.PublishedPosition == default));
        log.Check("reject.counter", "1", book.RejectedSampleCount.ToString());

        Context conflictContext = StandardContext();
        Subject conflictBook = new Subject(conflictContext, fault);
        EntityHandle conflictHandle = conflictContext.CreateRegistered(71, new Position(4, 0, 4), UnitBox, Plan(2, 1));
        conflictBook.IssueCertificate(conflictHandle, 0);
        string conflictBefore = PublishedState(conflictContext, conflictHandle);
        conflictContext.Movement.SetPosition(conflictHandle, new Position(4.01, 0, 4));
        SafetySampleResult conflictSample = conflictBook.ApplyOrdinarySample(conflictHandle, new Position(4 + 2.0 * 0.05, 0, 4), 50);
        PendingMaintenance pendingSnapshot;
        bool stillPending = conflictContext.Movement.TryGetPending(conflictHandle, out pendingSnapshot);
        log.Check("conflict.sample", "Conflict|false|nocert|true|true",
            SampleAndNothing(conflictSample) + "|" + B(PublishedState(conflictContext, conflictHandle) == conflictBefore)
            + "|" + B(stillPending));
        conflictContext.Movement.AbortPending();
        log.Check("conflict.abortKeepsPublished", conflictBefore, PublishedState(conflictContext, conflictHandle));

        Context invalidContext = StandardContext();
        Subject invalidBook = new Subject(invalidContext, fault);
        EntityHandle invalidHandle = invalidContext.CreateRegistered(72, new Position(4, 0, 4), UnitBox, Plan(2, 1));
        invalidBook.IssueCertificate(invalidHandle, 0);
        string invalidBefore = PublishedState(invalidContext, invalidHandle);
        string statuses = invalidBook.ApplyOrdinarySample(invalidHandle, new Position(double.NaN, 0, 0), 10).Status
            + "|" + invalidBook.ApplyForcedDisplacement(invalidHandle, new Position(4, 0, double.PositiveInfinity), 10).Status
            + "|" + invalidBook.ApplyOrientationChange(invalidHandle, new Rotation(0, 0, 0, 0), 10).Status
            + "|" + invalidBook.ApplyShapeChange(invalidHandle, new ShapeConfig(ShapeKind.Box, default, new Position(-1, 1, 1), 0, 0), 10).Status
            + "|" + invalidBook.ApplyMotionChange(invalidHandle, new MotionPlan(new Position(0, 0, 0), -1, 1), 10).Status
            + "|" + invalidBook.NotifyInvalidation(invalidHandle, -1).Status;
        log.Check("invalidInput.allRejected", "InvalidInput|InvalidInput|InvalidInput|InvalidInput|InvalidInput|InvalidInput", statuses);
        log.Check("invalidInput.noPublish", "true|true|true",
            B(PublishedState(invalidContext, invalidHandle) == invalidBefore) + "|" + B(HasCertificate(invalidBook, invalidHandle))
            + "|" + B(invalidBook.RejectedSampleCount == 0));
    }

    private static void ConservativeBoundary499(CheckLog log, string fault)
    {
        Context context = new Context(world, 1.0, 0, 1000, 2000, IndexLayer.Fine, new RegionLimits(500, long.MaxValue, long.MaxValue));
        double justFaster = 2000000000.0 / 1999999999.0;
        MotionPlan plan = new MotionPlan(new Position(justFaster, 0, 0), 100000, 1, MotionTrust.GuaranteedLinear);
        EntityHandle handle = context.CreateRegistered(90, new Position(0, 0, 0), UnitBox, plan);
        Subject book = new Subject(context, fault);
        SafetyIssueResult issue = book.IssueCertificate(handle, 0);
        log.Check("boundary499.issue", "Issued|cert|499|499",
            IssueOutcome(issue) + "|" + issue.Certificate.ExpiresTick + "|" + issue.Certificate.EffectiveHorizonTicks);
        log.Check("boundary499.sweepInside", "true", B(issue.Certificate.Sweep.MaxX < 1.0));
        long rechecks = context.Backend.RecheckCount;
        string backendBefore = BackendCounters(context);
        string membershipBefore = MembershipCounters(context);
        Position at498 = new Position(justFaster * 0.498, 0, 0);
        SafetySampleResult before = book.ApplyOrdinarySample(handle, at498, 498);
        log.Check("boundary499.before", "PoseOnly|true|true|true|true",
            before.Status + "|" + B(before.PosePublished) + "|" + B(before.Certificate == issue.Certificate)
            + "|" + B(context.Backend.RecheckCount == rechecks)
            + "|" + B(BackendCounters(context) == backendBefore && MembershipCounters(context) == membershipBefore && book.BoundaryPredictionCount == 1));
        SafetyCertificate oldCertificate = issue.Certificate;
        Position at499 = new Position(justFaster * 0.499, 0, 0);
        SafetySampleResult boundary = book.ApplyOrdinarySample(handle, at499, 499);
        log.Check("boundary499.atExpiry", "true|true|true|true",
            B(boundary.Status != SafetySampleStatus.PoseOnly) + "|" + B(boundary.PosePublished)
            + "|" + B(context.Backend.RecheckCount > rechecks) + "|"
            + B(!HasCertificate(book, handle) || !CertificateEquals(book, handle, oldCertificate)));
        long rebuilds = context.Backend.RebuildCount;
        Position at500 = new Position(justFaster * 0.5, 0, 0);
        SafetySampleResult next = book.ApplyOrdinarySample(handle, at500, 500);
        log.Check("boundary499.nextTick", "true|true|true|true",
            B(next.PosePublished) + "|" + B(context.Backend.RebuildCount > rebuilds)
            + "|" + B(!PublishedHasPlan(context, handle)) + "|" + B(next.Certificate == default));
    }

    private static void ConservativeBoundary79(CheckLog log, string fault)
    {
        Context context = new Context(world, 8.0, 0, 1000, 200, IndexLayer.Coarse, new RegionLimits(100, long.MaxValue, long.MaxValue));
        ShapeConfig narrow = new ShapeConfig(ShapeKind.Box, default, new Position(0.8, 1, 1), 0, 0);
        MotionPlan plan = new MotionPlan(new Position(5, 0, 0), 100000, 1, MotionTrust.GuaranteedLinear);
        EntityHandle handle = context.CreateRegistered(91, new Position(7.2, 0, 0), narrow, plan);
        Subject book = new Subject(context, fault);
        SafetyIssueResult issue = book.IssueCertificate(handle, 0);
        log.Check("boundary79.issue", "Issued|cert|79|79",
            IssueOutcome(issue) + "|" + issue.Certificate.ExpiresTick + "|" + issue.Certificate.EffectiveHorizonTicks);
        log.Check("boundary79.sweepInside", "true", B(issue.Certificate.Sweep.MaxX < 8.0));
        long rechecks = context.Backend.RecheckCount;
        string backendBefore = BackendCounters(context);
        string membershipBefore = MembershipCounters(context);
        Position at78 = new Position(7.2 + 5.0 * 0.078, 0, 0);
        SafetySampleResult before = book.ApplyOrdinarySample(handle, at78, 78);
        log.Check("boundary79.before", "PoseOnly|true|true|true|true",
            before.Status + "|" + B(before.PosePublished) + "|" + B(before.Certificate == issue.Certificate)
            + "|" + B(context.Backend.RecheckCount == rechecks)
            + "|" + B(BackendCounters(context) == backendBefore && MembershipCounters(context) == membershipBefore && book.BoundaryPredictionCount == 1));
        SafetyCertificate oldCertificate = issue.Certificate;
        Position at79 = new Position(7.2 + 5.0 * 0.079, 0, 0);
        SafetySampleResult boundary = book.ApplyOrdinarySample(handle, at79, 79);
        log.Check("boundary79.atExpiry", "true|true|true|true",
            B(boundary.Status != SafetySampleStatus.PoseOnly) + "|" + B(boundary.PosePublished)
            + "|" + B(context.Backend.RecheckCount > rechecks) + "|"
            + B(!HasCertificate(book, handle) || !CertificateEquals(book, handle, oldCertificate)));
        log.Check("boundary79.published", PositionKey(at79) + "|pv3|sv1", PublishedStateCore(context, handle));
    }

    private static void ExternalPrediction(CheckLog log, string fault)
    {
        Context validContext = StandardContext();
        EntityHandle validHandle = validContext.CreateRegistered(80, new Position(4, 0, 4), UnitBox, Plan(2, 1));
        FatReservation validReservation;
        validContext.Backend.TryGetReservation(validHandle, out validReservation);
        BoundaryResult prediction = PredictFrom(validContext, validHandle, 0);
        log.Check("external.request.prediction", "true|0|1000|1000",
            B(prediction.IsProven) + "|" + prediction.NowTick + "|" + prediction.NextCheckTick + "|" + prediction.EffectiveHorizonTicks);
        Subject validBook = new Subject(validContext, fault);
        SafetyIssueResult externalIssue = validBook.IssueCertificate(validHandle, prediction, 0);
        log.Check("external.sameTick.valid", "Issued|cert|1000|1000|m1|p1|true",
            IssueOutcome(externalIssue) + "|" + externalIssue.Certificate.ExpiresTick + "|" + externalIssue.Certificate.EffectiveHorizonTicks
            + "|m" + externalIssue.Certificate.MotionRevision + "|p" + externalIssue.Certificate.PoseVersion + "|" + B(externalIssue.Certificate.ExpiresTick <= validReservation.DueTick));
        log.Check("external.sameTick.noInternalPrediction", "0", validBook.BoundaryPredictionCount.ToString());
        string backendBefore = BackendCounters(validContext);
        SafetySampleResult inside = validBook.ApplyOrdinarySample(validHandle, new Position(4.032, 0, 4), 16);
        log.Check("external.window.noRepeatPrediction", "PoseOnly|true|true|0|1|true",
            inside.Status + "|" + B(inside.PosePublished) + "|" + B(inside.Certificate == externalIssue.Certificate)
            + "|" + validBook.BoundaryPredictionCount + "|" + validBook.CertificateCount + "|" + B(BackendCounters(validContext) == backendBefore));

        Context leadingContext = StandardContext();
        EntityHandle leadingHandle = leadingContext.CreateRegistered(81, new Position(4, 0, 4), UnitBox, Plan(2, 1));
        BoundaryResult basePrediction = PredictFrom(leadingContext, leadingHandle, 0);
        BoundaryResult leading = new BoundaryResult(BoundaryOutcome.Proven, BoundaryFailure.None, basePrediction.Sweep, 5, 1005, 1000);
        Subject leadingBook = new Subject(leadingContext, fault);
        SafetyIssueResult leadingIssue = leadingBook.IssueCertificate(leadingHandle, leading, 0);
        log.Check("external.leading.rejected", "ClockMismatch|default|0",
            IssueOutcome(leadingIssue) + "|" + leadingBook.CertificateCount);
        long leadingRechecks = leadingContext.Backend.RecheckCount;
        SafetySampleResult leadingSample = leadingBook.ApplyOrdinarySample(leadingHandle, new Position(4, 0, 4), 0);
        log.Check("external.leading.immediateRecheck", "RecheckedPoseWritten|true|nocert|true|0",
            SampleAndNothing(leadingSample) + "|" + B(leadingContext.Backend.RecheckCount > leadingRechecks)
            + "|" + BackendDue(leadingContext, leadingHandle));
        log.Check("external.leading.published", "4,0,4|pv2|sv1|planfalse|rev-", PublishedState(leadingContext, leadingHandle));

        Context lagContext = StandardContext();
        EntityHandle lagHandle = lagContext.CreateRegistered(82, new Position(4, 0, 4), UnitBox, Plan(2, 1));
        BoundaryResult lagBase = PredictFrom(lagContext, lagHandle, 0);
        BoundaryResult lagging = new BoundaryResult(BoundaryOutcome.Proven, BoundaryFailure.None, lagBase.Sweep, 0, 1000, 1000);
        Subject lagBook = new Subject(lagContext, fault);
        SafetyIssueResult lagIssue = lagBook.IssueCertificate(lagHandle, lagging, 5);
        log.Check("external.lagging.rejected", "ClockMismatch|default|0",
            IssueOutcome(lagIssue) + "|" + lagBook.CertificateCount);
        long lagRechecks = lagContext.Backend.RecheckCount;
        SafetySampleResult lagSample = lagBook.ApplyOrdinarySample(lagHandle, new Position(4.01, 0, 4), 5);
        log.Check("external.lagging.immediateRecheck", "RecheckedPoseWritten|true|nocert|true|5",
            SampleAndNothing(lagSample) + "|" + B(lagContext.Backend.RecheckCount > lagRechecks)
            + "|" + BackendDue(lagContext, lagHandle));

        Context unprovenContext = StandardContext();
        EntityHandle unprovenHandle = unprovenContext.CreateRegistered(83, new Position(4, 0, 4), UnitBox, Plan(2, 1));
        BoundaryResult forged = new BoundaryResult(BoundaryOutcome.Unprovable, BoundaryFailure.UntrustedMotion, default, 5, 500, 495);
        Subject unprovenBook = new Subject(unprovenContext, fault);
        SafetyIssueResult unprovenIssue = unprovenBook.IssueCertificate(unprovenHandle, forged, 5);
        log.Check("external.unproven.future.status", "Unproven|default|0",
            IssueOutcome(unprovenIssue) + "|" + unprovenBook.CertificateCount);
        long unprovenRechecks = unprovenContext.Backend.RecheckCount;
        SafetySampleResult unprovenSample = unprovenBook.ApplyOrdinarySample(unprovenHandle, new Position(4.02, 0, 4), 10);
        log.Check("external.unproven.future.noDelay", "RecheckedPoseWritten|true|nocert|true|10",
            SampleAndNothing(unprovenSample) + "|" + B(unprovenContext.Backend.RecheckCount > unprovenRechecks)
            + "|" + BackendDue(unprovenContext, unprovenHandle));

        Context existingContext = StandardContext();
        EntityHandle existingHandle = existingContext.CreateRegistered(84, new Position(4, 0, 4), UnitBox, Plan(2, 1));
        BoundaryResult existingPrediction = PredictFrom(existingContext, existingHandle, 0);
        Subject existingBook = new Subject(existingContext, fault);
        SafetyIssueResult existingIssue = existingBook.IssueCertificate(existingHandle, existingPrediction, 0);
        BoundaryResult mismatched = new BoundaryResult(BoundaryOutcome.Proven, BoundaryFailure.None, existingPrediction.Sweep, 5, 1005, 1000);
        SafetyIssueResult wrongTick = existingBook.IssueCertificate(existingHandle, mismatched, 3);
        log.Check("external.existingWrong.status", "ClockMismatch|default", IssueOutcome(wrongTick));
        log.Check("external.existingWrong.cleared", "false|0",
            B(HasCertificate(existingBook, existingHandle)) + "|" + existingBook.CertificateCount);
        long existingRechecks = existingContext.Backend.RecheckCount;
        Position nextPosition = new Position(4 + 2.0 * 3 / 1000.0, 0, 4);
        SafetySampleResult existingSample = existingBook.ApplyOrdinarySample(existingHandle, nextPosition, 3);
        log.Check("external.existingWrong.immediateRecheck", "RecheckedPoseWritten|true|true",
            existingSample.Status + "|" + B(existingSample.PosePublished) + "|" + B(existingContext.Backend.RecheckCount > existingRechecks));

        Context oldContext = StandardContext();
        EntityHandle oldHandle = oldContext.CreateRegistered(85, new Position(4, 0, 4), UnitBox, Plan(2, 1));
        BoundaryResult oldPrediction = PredictFrom(oldContext, oldHandle, 0);
        MotionPlan newPlan = Plan(1, 2);
        oldContext.Movement.SetMotion(oldHandle, newPlan);
        oldContext.Movement.Commit();
        oldContext.Backend.ApplyMotion(oldHandle, newPlan, 0);
        Subject oldBook = new Subject(oldContext, fault);
        SafetyIssueResult oldAccepted = oldBook.IssueCertificate(oldHandle, oldPrediction, 0);
        log.Check("hostPrecondition.oldPlanAccepted", "Issued|cert|true|6.5",
            IssueOutcome(oldAccepted) + "|" + B(oldAccepted.Certificate.Plan.Revision == 2) + "|" + Num(oldAccepted.Certificate.Sweep.MaxX));

        Context boundsContext = StandardContext();
        EntityHandle boundsHandle = boundsContext.CreateRegistered(86, new Position(4, 0, 4), UnitBox, Plan(2, 1));
        BoundaryResult boundsPrediction = PredictFrom(boundsContext, boundsHandle, 0);
        MotionPlan shortNew = Plan(1, 2, 500);
        boundsContext.Movement.SetMotion(boundsHandle, shortNew);
        boundsContext.Movement.Commit();
        boundsContext.Backend.ApplyMotion(boundsHandle, shortNew, 0);
        Subject boundsBook = new Subject(boundsContext, fault);
        SafetyIssueResult boundsIssue = boundsBook.IssueCertificate(boundsHandle, boundsPrediction, 0);
        log.Check("hostPrecondition.stalePredictionBoundsRejected", "Unproven|default", IssueOutcome(boundsIssue));

        Context flagsContext = StandardContext();
        EntityHandle flagsHandle = flagsContext.CreateRegistered(87, new Position(4, 0, 4), UnitBox, Plan(2, 1));
        BoundaryResult flagsPrediction = PredictFrom(flagsContext, flagsHandle, 0);
        Subject flagsBook = new Subject(flagsContext, fault);
        BoundaryResult badFailure = new BoundaryResult(BoundaryOutcome.Proven, BoundaryFailure.UntrustedMotion, flagsPrediction.Sweep, 0, 1000, 1000);
        BoundaryResult badHorizon = new BoundaryResult(BoundaryOutcome.Proven, BoundaryFailure.None, flagsPrediction.Sweep, 0, 1000, 999);
        log.Check("hostPrecondition.inconsistentPredictionRejected", "Unproven|default|Unproven|default",
            IssueOutcome(flagsBook.IssueCertificate(flagsHandle, badFailure, 0)) + "|" + IssueOutcome(flagsBook.IssueCertificate(flagsHandle, badHorizon, 0)));
    }

    private static BoundaryResult PredictFrom(Context context, EntityHandle handle, long nowTick)
    {
        EntitySnapshot snapshot;
        context.Movement.TryGetPublished(handle, out snapshot);
        FatRegionSnapshot region;
        context.Backend.TryGetSnapshot(handle, out region);
        FatReservation reservation;
        context.Backend.TryGetReservation(handle, out reservation);
        HashSet<BakedCell> cells = new HashSet<BakedCell>();
        for (int i = 0; i < region.RegisteredCells.Count; i++)
        {
            CellKey cell = region.RegisteredCells[i];
            if (cell.Layer == context.Settings.Layer)
            {
                cells.Add(new BakedCell(cell.X, cell.Z));
            }
        }
        BoundaryRequest request = new BoundaryRequest(
            nowTick,
            context.Settings.TicksPerSecond,
            snapshot.Position,
            snapshot.Orientation,
            snapshot.Shape,
            snapshot.MotionPlan,
            context.Settings.CellWidth,
            cells,
            context.Settings.PredictionLimitTicks,
            context.Regions,
            reservation.DueTick);
        return BoundaryPredictor.Predict(request);
    }

    private static bool HasCertificate(Subject book, EntityHandle handle)
    {
        SafetyCertificate ignored;
        return book.TryGetCertificate(handle, out ignored);
    }

    private static bool CertificateEquals(Subject book, EntityHandle handle, SafetyCertificate expected)
    {
        SafetyCertificate actual;
        return book.TryGetCertificate(handle, out actual) && actual == expected;
    }

    private static long BackendDue(Context context, EntityHandle handle)
    {
        FatRegionSnapshot snapshot;
        return context.Backend.TryGetSnapshot(handle, out snapshot) ? snapshot.Reservation.DueTick : -1;
    }

    private static bool PublishedHasPlan(Context context, EntityHandle handle)
    {
        EntitySnapshot snapshot;
        return context.Movement.TryGetPublished(handle, out snapshot) && snapshot.HasMotionPlan;
    }

    private static bool Near(Position left, Position right, double tolerance = 1e-9)
    {
        return Math.Abs(left.X - right.X) <= tolerance && Math.Abs(left.Y - right.Y) <= tolerance && Math.Abs(left.Z - right.Z) <= tolerance;
    }

    private static string B(bool value)
    {
        return value ? "true" : "false";
    }

    private static string Num(double value)
    {
        return value.ToString("0.######", CultureInfo.InvariantCulture);
    }

    private static string PositionKey(Position position)
    {
        return Num(position.X) + "," + Num(position.Y) + "," + Num(position.Z);
    }

    private static string IssueOutcome(SafetyIssueResult result)
    {
        return result.Status + "|" + (result.Certificate == default ? "default" : "cert");
    }

    private static string CertificateSummary(SafetyCertificate certificate)
    {
        return certificate.IssuedTick + "|" + certificate.ExpiresTick + "|" + certificate.EffectiveHorizonTicks
            + "|m" + certificate.Plan.Revision + "|p" + certificate.PoseVersion + "|s" + certificate.ShapeVersion
            + "|r" + certificate.ReservationRevision + "|" + PositionKey(certificate.StartPosition)
            + "|sweep" + Num(certificate.Sweep.MinX) + ".." + Num(certificate.Sweep.MaxX);
    }

    private static string SampleAndNothing(SafetySampleResult sample)
    {
        return sample.Status + "|" + B(sample.PosePublished) + "|" + (sample.Certificate == default ? "nocert" : "cert");
    }

    private static string OperationOutcome(SafetyOperationResult result)
    {
        return result.Status + "|" + (result.Certificate == default ? "nocert" : "cert");
    }

    private static string PublishedState(Context context, EntityHandle handle)
    {
        EntitySnapshot snapshot;
        if (!context.Movement.TryGetPublished(handle, out snapshot))
        {
            return "missing";
        }
        return PositionKey(snapshot.Position) + "|pv" + snapshot.PoseVersion + "|sv" + snapshot.ShapeVersion
            + "|plan" + B(snapshot.HasMotionPlan) + "|rev" + (snapshot.HasMotionPlan ? snapshot.MotionPlan.Revision.ToString() : "-");
    }

    private static string PublishedStateCore(Context context, EntityHandle handle)
    {
        EntitySnapshot snapshot;
        if (!context.Movement.TryGetPublished(handle, out snapshot))
        {
            return "missing";
        }
        return PositionKey(snapshot.Position) + "|pv" + snapshot.PoseVersion + "|sv" + snapshot.ShapeVersion;
    }

    private static string BackendState(Context context, EntityHandle handle)
    {
        FatRegionSnapshot snapshot;
        if (!context.Backend.TryGetSnapshot(handle, out snapshot))
        {
            return "missing";
        }
        return Num(snapshot.FatBounds.MinX) + "|" + Num(snapshot.FatBounds.MaxX) + "|"
            + Num(snapshot.FatBounds.MinZ) + "|" + Num(snapshot.FatBounds.MaxZ)
            + "|d" + snapshot.Reservation.DueTick + "|plan" + B(snapshot.Plan.HasValue)
            + "|pose" + PositionKey(snapshot.Pose.Position) + "|pv" + snapshot.Pose.PoseVersion + "|sv" + snapshot.Pose.ShapeVersion;
    }

    private static string BackendCounters(Context context)
    {
        return context.Backend.RegistrationCount + "|" + context.Backend.RecheckCount + "|" + context.Backend.RebuildCount
            + "|" + context.Backend.ExpansionCount + "|" + context.Backend.TruncationCount
            + "|" + context.Backend.InvalidationCount + "|" + context.Backend.BodyBuildCount
            + "|" + context.Backend.RegistrationScalarCount;
    }

    private static string MembershipCounters(Context context)
    {
        return context.Membership.Version + "|" + context.Membership.BucketAdds + "|" + context.Membership.BucketRemoves
            + "|" + context.Membership.BucketVisits + "|" + context.Membership.BucketCount + "|" + context.Membership.EntityCount;
    }
}
