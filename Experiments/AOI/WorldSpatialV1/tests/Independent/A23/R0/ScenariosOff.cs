using System;
using System.Collections.Generic;
using System.Globalization;
using WorldSpatial.V1.Contracts;
using WorldSpatial.V1.Deadline;
using WorldSpatial.V1.Deadline.EntityDue;
using WorldSpatial.V1.Geometry;
using WorldSpatial.V1.Integration.Deadline;
using WorldSpatial.V1.Ports;
using WorldSpatial.V1.Prediction.Safety;

namespace A23R0Independent;

/// <summary>Off 真实无预测路径：不调用边界预测、不签发/保留证书、不建预测预约，普通样本按实际 A08/A07 重核并发布真实 G/区带/批。</summary>
internal static class ScenariosOff
{
    private static readonly ShapeConfig box = Fixture.UnitBox();

    public static void RunForProvider(DeadlineProviderKind provider)
    {
        string tag = Fixture.ProviderTag(provider);
        RunOffMotion(provider, tag);
        RunOffOrdinary(provider, tag);
        RunOffStagedLifecycle(provider, tag);
        RunOffReuseFish(provider, tag);
    }

    private static DeadlineAoiHost NewHost(DeadlineProviderKind provider, int scenario, DeadlineHostOptions options)
    {
        WorldSession owner = new WorldSession(Fixture.ScenarioWorldId(provider, scenario), 1);
        return new DeadlineAoiHost(owner, provider, options);
    }

    private static void AssertNoResidue(DeadlineAoiHost host, EntityHandle entity, string label)
    {
        bool snapCert = host.TryGetPublishedEntity(entity, out HostEntitySnapshot snapshot) && snapshot.HasCertificate;
        bool tryCert = host.TryGetCertificate(entity, out _);
        bool tryAppt = host.TryGetAppointment(entity, out _);
        int observedCert = Fixture.ObservedCertificateCount(host);
        string detail = "pred=" + host.BoundaryPredictionCount.ToString(CultureInfo.InvariantCulture)
            + ";issued=" + host.IssuedCertificateCount.ToString(CultureInfo.InvariantCulture)
            + ";cert=" + host.CertificateCount.ToString(CultureInfo.InvariantCulture)
            + ";observedCert=" + observedCert.ToString(CultureInfo.InvariantCulture)
            + ";tryCert=" + tryCert + ";tryAppt=" + tryAppt + ";snapCert=" + snapCert
            + ";rejectedDue=" + host.RejectedDue.ToString(CultureInfo.InvariantCulture)
            + ";processedDue=" + host.ProcessedDueCount.ToString(CultureInfo.InvariantCulture)
            + ";poseOnly=" + host.PoseOnlySampleCount.ToString(CultureInfo.InvariantCulture);
        Check.Assert(host.BoundaryPredictionCount == 0 && host.IssuedCertificateCount == 0 && host.CertificateCount == 0 && observedCert == 0
            && !tryCert && !tryAppt && !snapCert && host.RejectedDue == 0 && host.ProcessedDueCount == 0 && host.PoseOnlySampleCount == 0,
            label, detail);
    }

    public static void RunOffMotion(DeadlineProviderKind provider, string tag)
    {
        using DeadlineAoiHost host = NewHost(provider, 30, Fixture.OffOptions());
        ObserverHandle obsA = host.RegisterObserver(Fixture.ViewVisibleCell0Preload01());
        ObserverHandle obsB = host.RegisterObserver(Fixture.ViewVisibleCell1Preload01());
        ObserverHandle obsFar = host.RegisterObserver(Fixture.ViewFarCell55());
        EntityHandle entity = host.Add(501, new Position(7.0, 0.0, 4.0), box);
        Check.Assert(obsA != default && obsB != default && obsFar != default && entity != default && host.ProviderId == DeadlineProviders.GetProviderId(provider),
            "off." + tag + ".motion.initial", "provider=" + host.ProviderId + ";entity=" + entity.Slot.ToString(CultureInfo.InvariantCulture));
        AssertNoResidue(host, entity, "off." + tag + ".residue.afterAdd");

        MotionPlan fixturePlan = Fixture.Plan1();
        MotionPlan appliedPlan = Fixture.PlanForOffApply(fixturePlan);
        host.ClearPublishedBatches();
        WriteStatus motion = host.SetMotion(entity, appliedPlan);
        Check.Assert(motion == WriteStatus.Queued && host.BoundaryPredictionCount == 0 && host.IssuedCertificateCount == 0
            && host.CertificateCount == 0 && !host.TryGetCertificate(entity, out _) && !host.TryGetAppointment(entity, out _)
            && host.ProcessedDueCount == 0 && host.PoseOnlySampleCount == 0 && host.RecheckSampleCount == 0,
            "off." + tag + ".setMotion.noPredictionAndNoCertificate",
            "status=" + motion + ";pred=" + host.BoundaryPredictionCount.ToString(CultureInfo.InvariantCulture)
            + ";issued=" + host.IssuedCertificateCount.ToString(CultureInfo.InvariantCulture)
            + ";cert=" + host.CertificateCount.ToString(CultureInfo.InvariantCulture)
            + ";poseOnly=" + host.PoseOnlySampleCount.ToString(CultureInfo.InvariantCulture)
            + ";recheckSamples=" + host.RecheckSampleCount.ToString(CultureInfo.InvariantCulture));

        bool snapshotOk = host.TryGetPublishedEntity(entity, out HostEntitySnapshot snap);
        Check.Assert(snapshotOk && snap.HasPlan && Oracle.SamePlan(snap.Plan, fixturePlan)
            && snap.Plan.Trust == MotionTrust.GuaranteedLinear && snap.Plan.VelocityPerSecond == new Position(5.0, 0.0, 0.0)
            && snap.Plan.ValidUntilTick == 5000 && snap.Plan.Revision == 1,
            "off." + tag + ".setMotion.realGuaranteedLinearPlanStored",
            "hasPlan=" + snap.HasPlan + ";plan=" + Format.PlanText(snap.Plan) + ";expected=" + Format.PlanText(fixturePlan));

        HashSet<CellKey> cell0 = Oracle.RegistrationCells(new Position(7.0, 0.0, 4.0), box);
        HashSet<CellKey> tight0 = Oracle.TightCells(new Position(7.0, 0.0, 4.0), box);
        Check.Assert(snapshotOk && snap.ReservationRevision > 0 && snap.ReservationDueTick == 100 && host.ExpansionCount == 0
            && host.TruncationCount == 1 && host.RecheckCount == 1 && host.PublishedVersion == 1
            && Oracle.SameCells(snap.RegisteredCells, cell0) && Oracle.Covers(Oracle.ToSet(snap.RegisteredCells), tight0)
            && host.PublishedBatches.Count == 0,
            "off." + tag + ".setMotion.a08RealPlanReservationDisclosed",
            "resRev=" + snap.ReservationRevision.ToString(CultureInfo.InvariantCulture) + ";resDue=" + snap.ReservationDueTick.ToString(CultureInfo.InvariantCulture)
            + ";expansion=" + host.ExpansionCount.ToString(CultureInfo.InvariantCulture) + ";truncation=" + host.TruncationCount.ToString(CultureInfo.InvariantCulture)
            + ";recheck=" + host.RecheckCount.ToString(CultureInfo.InvariantCulture) + ";version=" + host.PublishedVersion.ToString(CultureInfo.InvariantCulture)
            + ";cells=" + Oracle.CellsText(Oracle.ToSet(snap.RegisteredCells)));
        AssertNoResidue(host, entity, "off." + tag + ".residue.setMotionZeroPredictionCertificateAppointment");

        HostTickResult tick10 = host.Tick(10);
        bool zonesBefore = host.TryGetObserverZone(obsA, entity, out Zone zoneA0) && zoneA0 == Zone.Visible
            && host.TryGetObserverZone(obsB, entity, out Zone zoneB0) && zoneB0 == Zone.Preload
            && host.TryGetObserverZone(obsFar, entity, out Zone zoneFar0) && zoneFar0 == Zone.Hidden;
        Check.Assert(tick10.Status == HostTickStatus.Advanced && tick10.ProcessedDue == 0 && tick10.MembershipChanges == 0
            && host.NowTick == 10 && host.PublishedVersion == 1 && zonesBefore,
            "off." + tag + ".tick.advanceWithoutDue", "tick=" + tick10.Status + ";processed=" + tick10.ProcessedDue.ToString(CultureInfo.InvariantCulture)
            + ";version=" + host.PublishedVersion.ToString(CultureInfo.InvariantCulture) + ";zones=" + zonesBefore);
        AssertNoResidue(host, entity, "off." + tag + ".residue.afterTick");

        host.ClearPublishedBatches();
        Position sample = new Position(7.05, 0.0, 4.0);
        WriteStatus sampleStatus = Fixture.ApplyOffOrdinarySample(host, entity, sample);
        bool snapSample = host.TryGetPublishedEntity(entity, out HostEntitySnapshot snapAfter);
        string zonesAfter = ZoneText(host, obsA, entity) + "," + ZoneText(host, obsB, entity) + "," + ZoneText(host, obsFar, entity);
        bool sampleOk = sampleStatus == WriteStatus.Queued && snapSample
            && Math.Abs(snapAfter.X - sample.X) <= 1e-9 && snapAfter.PoseVersion == 2 && host.RecheckSampleCount == 1
            && host.RecheckCount == 2 && host.PoseOnlySampleCount == 0 && host.PublishedVersion == 1
            && Oracle.SameCells(snapAfter.RegisteredCells, cell0) && zonesAfter == "T:Visible,T:Preload,T:Hidden" && host.PublishedBatches.Count == 0;
        Check.Assert(sampleOk,
            "off." + tag + ".ordinary.sameCellRecheckPublished",
            "status=" + sampleStatus + ";x=" + (snapSample ? Check.FormatDouble(snapAfter.X) : "missing")
            + ";pv=" + (snapSample ? snapAfter.PoseVersion.ToString(CultureInfo.InvariantCulture) : "0")
            + ";recheckSamples=" + host.RecheckSampleCount.ToString(CultureInfo.InvariantCulture)
            + ";recheck=" + host.RecheckCount.ToString(CultureInfo.InvariantCulture)
            + ";poseOnly=" + host.PoseOnlySampleCount.ToString(CultureInfo.InvariantCulture)
            + ";version=" + host.PublishedVersion.ToString(CultureInfo.InvariantCulture)
            + ";zones=" + zonesAfter + ";batches=" + host.PublishedBatches.Count.ToString(CultureInfo.InvariantCulture));
        AssertNoResidue(host, entity, "off." + tag + ".residue.afterOrdinarySample");
    }

    public static void RunOffOrdinary(DeadlineProviderKind provider, string tag)
    {
        using DeadlineAoiHost host = NewHost(provider, 31, Fixture.OffOptions());
        ObserverHandle obsA = host.RegisterObserver(Fixture.ViewVisibleCell0Preload01());
        ObserverHandle obsB = host.RegisterObserver(Fixture.ViewVisibleCell1Preload01());
        ObserverHandle obsFar = host.RegisterObserver(Fixture.ViewFarCell55());
        ObserverHandle[] observers = new[] { obsA, obsB, obsFar };
        ViewSpec[] views = new[]
        {
            Fixture.ViewVisibleCell0Preload01(),
            Fixture.ViewVisibleCell1Preload01(),
            Fixture.ViewFarCell55()
        };
        Position initial = new Position(2.0, 0.0, 4.0);
        EntityHandle entity = host.Add(307, initial, box);
        HashSet<CellKey> expectedG = Oracle.RegistrationCells(initial, box);
        bool snapshot0 = host.TryGetPublishedEntity(entity, out HostEntitySnapshot snap0);
        bool zones0 = host.TryGetObserverZone(obsA, entity, out Zone za0) && za0 == Zone.Visible
            && host.TryGetObserverZone(obsB, entity, out Zone zb0) && zb0 == Zone.Preload
            && host.TryGetObserverZone(obsFar, entity, out Zone zf0) && zf0 == Zone.Hidden;
        EntityHandle[] cellProbe = new EntityHandle[4];
        ReadCount readCell0 = host.ReadPublishedCell(new CellKey(IndexLayer.Coarse, 0, 0), cellProbe);
        bool bucketOk = readCell0.Status == ReadStatus.Complete && readCell0.Written == 1 && cellProbe[0] == entity;
        Check.Assert(snapshot0 && host.PublishedVersion == 1 && Oracle.SameCells(snap0.RegisteredCells, expectedG) && zones0 && bucketOk
            && host.BoundaryPredictionCount == 0 && host.IssuedCertificateCount == 0 && host.CertificateCount == 0,
            "off." + tag + ".ordinary.setupInitialGAndZones",
            "version=" + host.PublishedVersion.ToString(CultureInfo.InvariantCulture) + ";cells=" + Oracle.CellsText(Oracle.ToSet(snap0.RegisteredCells))
            + ";zones=" + zones0 + ";bucket=" + bucketOk);
        host.ClearPublishedBatches();

        Position sameCell = new Position(2.5, 0.0, 4.0);
        WriteStatus same = host.SetPosition(entity, sameCell);
        bool snapSame = host.TryGetPublishedEntity(entity, out HostEntitySnapshot snap1);
        bool sameOk = same == WriteStatus.Queued && snapSame && Math.Abs(snap1.X - sameCell.X) <= 1e-9 && snap1.PoseVersion == 2
            && host.RecheckSampleCount == 1 && host.RecheckCount == 1 && host.PoseOnlySampleCount == 0
            && host.PublishedVersion == 1 && Oracle.SameCells(snap1.RegisteredCells, Oracle.NextRegisteredCells(expectedG, sameCell, box))
            && host.PublishedBatches.Count == 0
            && host.TryGetObserverZone(obsA, entity, out Zone za1) && za1 == Zone.Visible
            && host.TryGetObserverZone(obsB, entity, out Zone zb1) && zb1 == Zone.Preload
            && host.TryGetObserverZone(obsFar, entity, out Zone zf1) && zf1 == Zone.Hidden;
        Check.Assert(sameOk,
            "off." + tag + ".ordinary.sameCellRecheckNoVersionNoBatch",
            "status=" + same + ";x=" + (snapSame ? Check.FormatDouble(snap1.X) : "missing")
            + ";pv=" + (snapSame ? snap1.PoseVersion.ToString(CultureInfo.InvariantCulture) : "0")
            + ";recheckSamples=" + host.RecheckSampleCount.ToString(CultureInfo.InvariantCulture)
            + ";recheck=" + host.RecheckCount.ToString(CultureInfo.InvariantCulture)
            + ";version=" + host.PublishedVersion.ToString(CultureInfo.InvariantCulture)
            + ";batches=" + host.PublishedBatches.Count.ToString(CultureInfo.InvariantCulture));

        Position crossCell = new Position(10.0, 0.0, 4.0);
        host.ClearPublishedBatches();
        WriteStatus cross = host.SetPosition(entity, crossCell);
        HashSet<CellKey> crossG = Oracle.NextRegisteredCells(expectedG, crossCell, box);
        bool snapCross = host.TryGetPublishedEntity(entity, out HostEntitySnapshot snap2);
        bool zonesCross = host.TryGetObserverZone(obsA, entity, out Zone za2) && za2 == Zone.Preload
            && host.TryGetObserverZone(obsB, entity, out Zone zb2) && zb2 == Zone.Visible
            && host.TryGetObserverZone(obsFar, entity, out Zone zf2) && zf2 == Zone.Hidden;
        EntityHandle[] probe1 = new EntityHandle[4];
        ReadCount read1 = host.ReadPublishedCell(new CellKey(IndexLayer.Coarse, 1, 0), probe1);
        bool crossStateOk = cross == WriteStatus.Queued && snapCross && Math.Abs(snap2.X - crossCell.X) <= 1e-9 && snap2.PoseVersion == 3
            && host.RecheckSampleCount == 2 && host.RecheckCount == 2 && host.RebuildCount == 1 && host.PoseOnlySampleCount == 0
            && host.PublishedVersion == 2 && Oracle.SameCells(snap2.RegisteredCells, crossG) && zonesCross
            && read1.Status == ReadStatus.Complete && read1.Written == 1 && probe1[0] == entity;
        Check.Assert(crossStateOk,
            "off." + tag + ".crossCell.gVersionZonesRechecked",
            "status=" + cross + ";version=" + host.PublishedVersion.ToString(CultureInfo.InvariantCulture)
            + ";pv=" + (snapCross ? snap2.PoseVersion.ToString(CultureInfo.InvariantCulture) : "0")
            + ";recheckSamples=" + host.RecheckSampleCount.ToString(CultureInfo.InvariantCulture) + ";recheck=" + host.RecheckCount.ToString(CultureInfo.InvariantCulture)
            + ";rebuild=" + host.RebuildCount.ToString(CultureInfo.InvariantCulture) + ";cells=" + (snapCross ? Oracle.CellsText(Oracle.ToSet(snap2.RegisteredCells)) : "missing")
            + ";zones=" + ZoneText(host, obsA, entity) + "," + ZoneText(host, obsB, entity) + "," + ZoneText(host, obsFar, entity));

        List<PublishedObserverBatch> observed = Fixture.ObservedBatches(host);
        string actualBatches = Oracle.CanonicalBatches(observed);
        string expectedBatches = Oracle.ExpectedBatches(entity, 2, expectedG, crossG, true, true, observers, views);
        Check.Assert(actualBatches == expectedBatches,
            "off." + tag + ".crossCell.dualObserversNetBatches",
            "actual=[" + actualBatches + "] records=" + observed.Count.ToString(CultureInfo.InvariantCulture) + " expected=[" + expectedBatches + "]");
        AssertNoResidue(host, entity, "off." + tag + ".residue.afterCrossCell");

        host.ClearPublishedBatches();
        WriteStatus updateA = host.UpdateObserver(obsA, Fixture.ViewVisibleCell1Preload01());
        string expectedUpdateA = Oracle.BatchKey(obsA, 2, entity, Zone.Preload, Zone.Visible);
        string actualUpdateA = Oracle.CanonicalBatches(Fixture.ObservedBatches(host));
        bool updateAOk = updateA == WriteStatus.Queued && host.PublishedVersion == 2
            && host.TryGetObserverZone(obsA, entity, out Zone za3) && za3 == Zone.Visible
            && host.TryGetObserverZone(obsB, entity, out Zone zb3) && zb3 == Zone.Visible
            && host.TryGetObserverZone(obsFar, entity, out Zone zf3) && zf3 == Zone.Hidden
            && actualUpdateA == expectedUpdateA && Fixture.ObservedBatches(host).Count == 1;
        Check.Assert(updateAOk,
            "off." + tag + ".observerUpdate.onlyAffectedObserverNotified",
            "status=" + updateA + ";version=" + host.PublishedVersion.ToString(CultureInfo.InvariantCulture)
            + ";actual=[" + actualUpdateA + "] expected=[" + expectedUpdateA + "]");

        host.ClearPublishedBatches();
        WriteStatus updateB = host.UpdateObserver(obsB, Fixture.ViewVisibleCell2Preload12());
        string expectedUpdateB = Oracle.BatchKey(obsB, 2, entity, Zone.Visible, Zone.Preload);
        string actualUpdateB = Oracle.CanonicalBatches(Fixture.ObservedBatches(host));
        bool updateBOk = updateB == WriteStatus.Queued && host.PublishedVersion == 2
            && host.TryGetObserverZone(obsA, entity, out Zone za4) && za4 == Zone.Visible
            && host.TryGetObserverZone(obsB, entity, out Zone zb4) && zb4 == Zone.Preload
            && host.TryGetObserverZone(obsFar, entity, out Zone zf4) && zf4 == Zone.Hidden
            && actualUpdateB == expectedUpdateB && Fixture.ObservedBatches(host).Count == 1;
        Check.Assert(updateBOk,
            "off." + tag + ".observerUpdate.secondObserverZoneDiff",
            "status=" + updateB + ";version=" + host.PublishedVersion.ToString(CultureInfo.InvariantCulture)
            + ";actual=[" + actualUpdateB + "] expected=[" + expectedUpdateB + "]");

        long versionBeforeInvalid = host.PublishedVersion;
        host.ClearPublishedBatches();
        bool snapBefore = host.TryGetPublishedEntity(entity, out HostEntitySnapshot beforeInvalid) && Math.Abs(beforeInvalid.X - 10.0) <= 1e-9
            && beforeInvalid.PoseVersion == 3;
        WriteStatus invalidPos = host.SetPosition(entity, new Position(double.NaN, 0.0, 0.0));
        bool snapAfterPos = host.TryGetPublishedEntity(entity, out HostEntitySnapshot afterInvalidPos);
        bool posInvalidOk = invalidPos == WriteStatus.InvalidInput && snapBefore && snapAfterPos && afterInvalidPos.X == beforeInvalid.X
            && afterInvalidPos.PoseVersion == beforeInvalid.PoseVersion && host.PublishedVersion == versionBeforeInvalid
            && host.RecheckSampleCount == 2 && host.RecheckCount == 2 && host.PublishedBatches.Count == 0;
        Check.Assert(posInvalidOk,
            "off." + tag + ".invalid.positionRejectedNoSideEffect",
            "status=" + invalidPos + ";x=" + Check.FormatDouble(afterInvalidPos.X) + ";pv=" + afterInvalidPos.PoseVersion.ToString(CultureInfo.InvariantCulture)
            + ";recheckSamples=" + host.RecheckSampleCount.ToString(CultureInfo.InvariantCulture) + ";version=" + host.PublishedVersion.ToString(CultureInfo.InvariantCulture));

        WriteStatus invalidMotionNaN = host.SetMotion(entity, new MotionPlan(new Position(double.NaN, 0.0, 0.0), 5000, 1, MotionTrust.GuaranteedLinear));
        WriteStatus invalidMotionUntil = host.SetMotion(entity, new MotionPlan(new Position(1.0, 0.0, 0.0), -1, 1, MotionTrust.GuaranteedLinear));
        WriteStatus invalidMotionTrust = host.SetMotion(entity, new MotionPlan(new Position(1.0, 0.0, 0.0), 5000, 1, (MotionTrust)99));
        bool snapAfterMotion = host.TryGetPublishedEntity(entity, out HostEntitySnapshot afterInvalidMotion);
        bool motionInvalidOk = invalidMotionNaN == WriteStatus.InvalidInput && invalidMotionUntil == WriteStatus.InvalidInput
            && invalidMotionTrust == WriteStatus.InvalidInput && snapAfterMotion && !afterInvalidMotion.HasPlan
            && afterInvalidMotion.PoseVersion == 3 && host.PublishedVersion == versionBeforeInvalid
            && host.RecheckSampleCount == 2 && host.RecheckCount == 2 && host.PublishedBatches.Count == 0;
        Check.Assert(motionInvalidOk,
            "off." + tag + ".invalid.motionRejectedNoSideEffect",
            "nan=" + invalidMotionNaN + ";until=" + invalidMotionUntil + ";trust=" + invalidMotionTrust
            + ";hasPlan=" + (snapAfterMotion && afterInvalidMotion.HasPlan)
            + ";recheckSamples=" + host.RecheckSampleCount.ToString(CultureInfo.InvariantCulture)
            + ";recheck=" + host.RecheckCount.ToString(CultureInfo.InvariantCulture));

        EntityHandle invalidAdd = host.Add(999, new Position(double.NaN, 0.0, 0.0), box);
        EntityHandle duplicateAdd = host.Add(307, new Position(2.0, 0.0, 4.0), box);
        bool snapAfterAdds = host.TryGetPublishedEntity(entity, out HostEntitySnapshot afterAdds) && Math.Abs(afterAdds.X - 10.0) <= 1e-9;
        Check.Assert(invalidAdd == default(EntityHandle) && duplicateAdd == default(EntityHandle) && snapAfterAdds
            && host.PublishedVersion == versionBeforeInvalid && host.RecheckSampleCount == 2 && host.RecheckCount == 2,
            "off." + tag + ".invalid.addAndDuplicateNoOverwrite",
            "invalidAdd=" + (invalidAdd == default(EntityHandle)) + ";duplicateAdd=" + (duplicateAdd == default(EntityHandle))
            + ";alive=" + snapAfterAdds + ";version=" + host.PublishedVersion.ToString(CultureInfo.InvariantCulture));
        AssertNoResidue(host, entity, "off." + tag + ".residue.afterInvalidInputs");
    }

    public static void RunOffStagedLifecycle(DeadlineProviderKind provider, string tag)
    {
        DeadlineAoiHost host = NewHost(provider, 32, Fixture.OffOptions());
        host.RegisterObserver(Fixture.ViewVisibleCell0Preload01());
        EntityHandle entity = host.Add(401, new Position(2.0, 0.0, 4.0), box);
        AssertNoResidue(host, entity, "off." + tag + ".residue.beforeStaged");

        WriteStatus abortStage = host.StageSetPosition(entity, new Position(2.5, 0.0, 4.0));
        bool pending1 = host.PendingOperationCount == 1;
        host.AbortPending();
        bool abortSnapshot = host.TryGetPublishedEntity(entity, out HostEntitySnapshot afterAbort) && afterAbort.X == 2.0 && afterAbort.PoseVersion == 1;
        Check.Assert(abortStage == WriteStatus.Queued && pending1 && host.PendingOperationCount == 0 && abortSnapshot
            && host.PublishedVersion == 1 && host.RecheckSampleCount == 0 && host.RecheckCount == 0,
            "off." + tag + ".staged.abortPendingNoEffect",
            "stage=" + abortStage + ";pending=" + pending1 + ";afterPending=" + host.PendingOperationCount.ToString(CultureInfo.InvariantCulture)
            + ";version=" + host.PublishedVersion.ToString(CultureInfo.InvariantCulture));
        AssertNoResidue(host, entity, "off." + tag + ".residue.afterAbort");

        WriteStatus commitStage = host.StageSetPosition(entity, new Position(2.5, 0.0, 4.0));
        HostBatchCommitResult commit = host.CommitPending();
        bool commitSnap = host.TryGetPublishedEntity(entity, out HostEntitySnapshot afterCommit) && Math.Abs(afterCommit.X - 2.5) <= 1e-9
            && afterCommit.PoseVersion == 2;
        Check.Assert(commitStage == WriteStatus.Queued && commit.Status == HostBatchStatus.Committed && commit.MembershipChanges == 0
            && commit.PublishedVersion == 1 && host.PendingOperationCount == 0 && commitSnap && host.RecheckSampleCount == 1
            && host.RecheckCount == 1 && host.PoseOnlySampleCount == 0 && host.PublishedVersion == 1,
            "off." + tag + ".staged.commitPositionRechecksNoPrediction",
            "commit=" + commit.Status + ":" + commit.MembershipChanges.ToString(CultureInfo.InvariantCulture)
            + ";x=" + (commitSnap ? Check.FormatDouble(afterCommit.X) : "missing")
            + ";recheckSamples=" + host.RecheckSampleCount.ToString(CultureInfo.InvariantCulture)
            + ";recheck=" + host.RecheckCount.ToString(CultureInfo.InvariantCulture));

        host.ClearPublishedBatches();
        WriteStatus s1 = host.StageSetPosition(entity, new Position(2.6, 0.0, 4.0));
        WriteStatus s2 = host.StageRemove(entity);
        WriteStatus s3 = host.StageRemove(entity);
        HostBatchCommitResult badCommit = host.CommitPending();
        bool badSnap = host.TryGetPublishedEntity(entity, out HostEntitySnapshot afterBad) && Math.Abs(afterBad.X - 2.5) <= 1e-9
            && afterBad.PoseVersion == 2;
        Check.Assert(s1 == WriteStatus.Queued && s2 == WriteStatus.Queued && s3 == WriteStatus.Queued
            && badCommit.Status == HostBatchStatus.InvalidHandle && badCommit.MembershipChanges == 0 && badCommit.PublishedVersion == 1
            && host.PendingOperationCount == 3 && badSnap && host.RecheckSampleCount == 1 && host.RecheckCount == 1
            && host.PublishedVersion == 1 && host.PublishedBatches.Count == 0,
            "off." + tag + ".staged.invalidBatchRejectedAtomicNoSideEffect",
            "stages=" + s1 + "/" + s2 + "/" + s3 + ";commit=" + badCommit.Status
            + ";pending=" + host.PendingOperationCount.ToString(CultureInfo.InvariantCulture)
            + ";x=" + (badSnap ? Check.FormatDouble(afterBad.X) : "missing")
            + ";recheckSamples=" + host.RecheckSampleCount.ToString(CultureInfo.InvariantCulture)
            + ";recheck=" + host.RecheckCount.ToString(CultureInfo.InvariantCulture)
            + ";version=" + host.PublishedVersion.ToString(CultureInfo.InvariantCulture)
            + ";batches=" + host.PublishedBatches.Count.ToString(CultureInfo.InvariantCulture));
        host.AbortPending();
        HostBatchCommitResult afterAbortCommit = host.CommitPending();
        bool abortSnap = host.TryGetPublishedEntity(entity, out HostEntitySnapshot afterAbortSnap) && Math.Abs(afterAbortSnap.X - 2.5) <= 1e-9
            && afterAbortSnap.PoseVersion == 2;
        Check.Assert(host.PendingOperationCount == 0 && afterAbortCommit.Status == HostBatchStatus.Unchanged
            && afterAbortCommit.PublishedVersion == 1 && abortSnap && host.RecheckSampleCount == 1 && host.RecheckCount == 1,
            "off." + tag + ".staged.invalidBatchAbortClearsPending",
            "pending=" + host.PendingOperationCount.ToString(CultureInfo.InvariantCulture) + ";commit=" + afterAbortCommit.Status
            + ";version=" + host.PublishedVersion.ToString(CultureInfo.InvariantCulture)
            + ";recheckSamples=" + host.RecheckSampleCount.ToString(CultureInfo.InvariantCulture)
            + ";recheck=" + host.RecheckCount.ToString(CultureInfo.InvariantCulture));
        AssertNoResidue(host, entity, "off." + tag + ".residue.afterInvalidBatch");

        MotionPlan fixturePlan = Fixture.Plan1();
        WriteStatus stageMotion = host.StageSetMotion(entity, Fixture.PlanForOffApply(fixturePlan));
        bool beforeMotion = host.TryGetPublishedEntity(entity, out HostEntitySnapshot snapBeforeMotion) && !snapBeforeMotion.HasPlan;
        HostBatchCommitResult motionCommit = host.CommitPending();
        bool afterMotionSnap = host.TryGetPublishedEntity(entity, out HostEntitySnapshot snapMotion);
        bool motionOk = stageMotion == WriteStatus.Queued && beforeMotion && motionCommit.Status == HostBatchStatus.Committed
            && motionCommit.MembershipChanges == 0 && motionCommit.PublishedVersion == 1 && host.PendingOperationCount == 0
            && afterMotionSnap && snapMotion.HasPlan && Oracle.SamePlan(snapMotion.Plan, fixturePlan)
            && snapMotion.Plan.Trust == MotionTrust.GuaranteedLinear && snapMotion.ReservationRevision > 0
            && snapMotion.ReservationDueTick == 200 && host.ExpansionCount == 1 && host.TruncationCount == 0
            && host.RecheckCount == 2 && host.RecheckSampleCount == 1 && host.ProcessedDueCount == 0;
        Check.Assert(motionOk,
            "off." + tag + ".staged.commitMotionWritesRealPlanNoCertificate",
            "stage=" + stageMotion + ";commit=" + motionCommit.Status + ";hasPlan=" + (afterMotionSnap && snapMotion.HasPlan)
            + ";plan=" + (afterMotionSnap ? Format.PlanText(snapMotion.Plan) : "missing")
            + ";resDue=" + (afterMotionSnap ? snapMotion.ReservationDueTick.ToString(CultureInfo.InvariantCulture) : "0")
            + ";exp=" + host.ExpansionCount.ToString(CultureInfo.InvariantCulture) + ";trunc=" + host.TruncationCount.ToString(CultureInfo.InvariantCulture)
            + ";recheck=" + host.RecheckCount.ToString(CultureInfo.InvariantCulture)
            + ";recheckSamples=" + host.RecheckSampleCount.ToString(CultureInfo.InvariantCulture));
        AssertNoResidue(host, entity, "off." + tag + ".residue.afterStagedMotion");

        bool beforeInputs = host.TryGetPublishedEntity(entity, out HostEntitySnapshot snapBeforeInputs);
        WriteStatus badPos = host.SetPosition(entity, new Position(double.NaN, 0.0, 4.0));
        WriteStatus badMotion = host.SetMotion(entity, new MotionPlan(new Position(double.NaN, 0.0, 0.0), 5000, 2, MotionTrust.GuaranteedLinear));
        bool afterInputs = host.TryGetPublishedEntity(entity, out HostEntitySnapshot snapAfterInputs);
        bool inputsOk = badPos == WriteStatus.InvalidInput && badMotion == WriteStatus.InvalidInput && beforeInputs && afterInputs
            && snapAfterInputs.HasPlan && Oracle.SamePlan(snapAfterInputs.Plan, fixturePlan) && snapAfterInputs.PoseVersion == 2
            && Math.Abs(snapAfterInputs.X - 2.5) <= 1e-9 && host.PublishedVersion == 1
            && host.RecheckSampleCount == 1 && host.RecheckCount == 2;
        Check.Assert(inputsOk,
            "off." + tag + ".invalid.directInputsRejectedNoSideEffect",
            "pos=" + badPos + ";motion=" + badMotion + ";hasPlan=" + (afterInputs && snapAfterInputs.HasPlan)
            + ";recheckSamples=" + host.RecheckSampleCount.ToString(CultureInfo.InvariantCulture)
            + ";recheck=" + host.RecheckCount.ToString(CultureInfo.InvariantCulture));
        AssertNoResidue(host, entity, "off." + tag + ".residue.afterInvalidDirectInputs");

        HostTickResult tick100 = host.Tick(100);
        bool planStill = host.TryGetPublishedEntity(entity, out HostEntitySnapshot snapTick) && snapTick.HasPlan
            && Oracle.SamePlan(snapTick.Plan, fixturePlan) && snapTick.ReservationDueTick == 200;
        Check.Assert(tick100.Status == HostTickStatus.Advanced && tick100.ProcessedDue == 0 && host.ProcessedDueCount == 0
            && planStill && host.PublishedVersion == 1 && host.RecheckCount == 2 && host.RecheckSampleCount == 1,
            "off." + tag + ".tick.noA12DueForA08Reservation",
            "tick=" + tick100.Status + ":" + tick100.ProcessedDue.ToString(CultureInfo.InvariantCulture)
            + ";hasPlan=" + planStill + ";dueCount=" + host.ProcessedDueCount.ToString(CultureInfo.InvariantCulture)
            + ";recheck=" + host.RecheckCount.ToString(CultureInfo.InvariantCulture));

        HostTickResult tick250 = host.Tick(250);
        HostTickResult tick250Repeat = host.Tick(250);
        HostTickResult tick249 = host.Tick(249);
        Check.Assert(tick250.Status == HostTickStatus.Advanced && tick250.ProcessedDue == 0 && tick250Repeat.Status == HostTickStatus.Unchanged
            && tick249.Status == HostTickStatus.Backwards && host.NowTick == 250 && host.PublishedVersion == 1
            && host.TryGetPublishedEntity(entity, out HostEntitySnapshot snap250) && snap250.HasPlan && host.ProcessedDueCount == 0,
            "off." + tag + ".tick.jumpRepeatBackwardsSemanticsNoDue",
            "jump=" + tick250.Status + ":" + tick250.ProcessedDue.ToString(CultureInfo.InvariantCulture)
            + ";repeat=" + tick250Repeat.Status + ";back=" + tick249.Status + ";now=" + host.NowTick.ToString(CultureInfo.InvariantCulture));
        AssertNoResidue(host, entity, "off." + tag + ".residue.afterTicks");

        WriteStatus stageRemove = host.StageRemove(entity);
        HostBatchCommitResult removeCommit = host.CommitPending();
        bool oldRejected = host.SetPosition(entity, new Position(3.0, 0.0, 4.0)) == WriteStatus.InvalidHandle
            && host.SetMotion(entity, Fixture.Plan1()) == WriteStatus.InvalidHandle && host.Remove(entity) == WriteStatus.InvalidHandle;
        bool removed = !host.TryGetPublishedEntity(entity, out _);
        Check.Assert(stageRemove == WriteStatus.Queued && removeCommit.Status == HostBatchStatus.Committed
            && removeCommit.PublishedVersion == 2 && host.PublishedVersion == 2 && removed && oldRejected
            && host.RecheckSampleCount == 1 && host.RecheckCount == 2 && host.ProcessedDueCount == 0,
            "off." + tag + ".remove.publishesAndRejectsOldHandleNoResidue",
            "commit=" + removeCommit.Status + ";version=" + host.PublishedVersion.ToString(CultureInfo.InvariantCulture)
            + ";removed=" + removed + ";oldRejected=" + oldRejected);
        AssertNoResidue(host, entity, "off." + tag + ".residue.afterRemove");

        HostTickResult tick300 = host.Tick(300);
        Check.Assert(tick300.Status == HostTickStatus.Advanced && tick300.ProcessedDue == 0 && host.PublishedVersion == 2
            && host.ProcessedDueCount == 0 && !host.TryGetPublishedEntity(entity, out _),
            "off." + tag + ".tick.afterRemoveNoStaleDue",
            "tick=" + tick300.Status + ":" + tick300.ProcessedDue.ToString(CultureInfo.InvariantCulture)
            + ";version=" + host.PublishedVersion.ToString(CultureInfo.InvariantCulture));

        host.Dispose();
        host.Dispose();
        bool disposedTick = false;
        bool disposedAdd = false;
        try
        {
            host.Tick(400);
        }
        catch (ObjectDisposedException)
        {
            disposedTick = true;
        }
        try
        {
            host.Add(402, new Position(2.0, 0.0, 4.0), box);
        }
        catch (ObjectDisposedException)
        {
            disposedAdd = true;
        }
        Check.Assert(disposedTick && disposedAdd, "off." + tag + ".dispose.idempotentAndThrowsObjectDisposed",
            "disposedTick=" + disposedTick + ";disposedAdd=" + disposedAdd);
    }

    public static void RunOffReuseFish(DeadlineProviderKind provider, string tag)
    {
        using DeadlineAoiHost host = NewHost(provider, 33, Fixture.OffOptions());
        EntityHandle oldHandle = host.Add(601, new Position(7.0, 0.0, 4.0), box);
        host.SetMotion(oldHandle, Fixture.PlanForOffApply(Fixture.Plan1()));
        WriteStatus removed = host.Remove(oldHandle);
        HostTickResult tick100 = host.Tick(100);
        EntityHandle newHandle = host.Add(601, new Position(2.0, 0.0, 4.0), box);
        bool reusedSlot = newHandle != default && oldHandle.Slot == newHandle.Slot;
        bool oldRejected = host.SetPosition(oldHandle, new Position(2.5, 0.0, 4.0)) == WriteStatus.InvalidHandle
            && host.Remove(oldHandle) == WriteStatus.InvalidHandle;
        bool newAlive = host.TryGetPublishedEntity(newHandle, out HostEntitySnapshot snapNew) && snapNew.X == 2.0 && snapNew.PoseVersion == 1;
        Check.Assert(removed == WriteStatus.Queued && tick100.Status == HostTickStatus.Advanced && tick100.ProcessedDue == 0
            && host.ProcessedDueCount == 0 && newHandle != default && newHandle != oldHandle && newHandle.Generation > oldHandle.Generation
            && newAlive && oldRejected && !host.TryGetCertificate(newHandle, out _) && !host.TryGetAppointment(newHandle, out _),
            "off." + tag + ".reuse.sameSlotNewGenerationNoStalePrediction",
            "removed=" + removed + ";old=" + oldHandle.Slot.ToString(CultureInfo.InvariantCulture) + "/" + oldHandle.Generation.ToString(CultureInfo.InvariantCulture)
            + ";new=" + newHandle.Slot.ToString(CultureInfo.InvariantCulture) + "/" + newHandle.Generation.ToString(CultureInfo.InvariantCulture)
            + ";sameSlot=" + reusedSlot + ";oldRejected=" + oldRejected + ";newAlive=" + newAlive);
        AssertNoResidue(host, newHandle, "off." + tag + ".residue.afterReuse");

        WriteStatus motion = host.SetMotion(newHandle, Fixture.PlanForOffApply(Fixture.Plan1()));
        long nowAt100 = host.NowTick;
        bool fishAt100 = host.ProviderKind == provider && host.ProviderKind == DeadlineProviderKind.FishMMO
            && host.ProviderId == DeadlineProviders.GetProviderId(provider) && nowAt100 == 100;
        bool snapAt100 = host.TryGetPublishedEntity(newHandle, out HostEntitySnapshot snapMotion);
        bool planAt100 = snapAt100 && snapMotion.HasPlan && Oracle.SamePlan(snapMotion.Plan, Fixture.Plan1())
            && snapMotion.Plan.Trust == MotionTrust.GuaranteedLinear && snapMotion.ReservationDueTick == 300;
        bool noPredictionAt100 = host.BoundaryPredictionCount == 0 && host.IssuedCertificateCount == 0 && host.CertificateCount == 0
            && !host.TryGetCertificate(newHandle, out _) && !host.TryGetAppointment(newHandle, out _)
            && host.ProcessedDueCount == 0 && host.PoseOnlySampleCount == 0 && host.RejectedDue == 0;
        long versionBeforeTick = host.PublishedVersion;
        HostTickResult tick300 = host.Tick(300);
        bool snapAt300 = host.TryGetPublishedEntity(newHandle, out HostEntitySnapshot snapAfter);
        bool planAt300 = snapAt300 && snapAfter.HasPlan && Oracle.SamePlan(snapAfter.Plan, Fixture.Plan1())
            && snapAfter.Plan.Trust == MotionTrust.GuaranteedLinear && snapAfter.ReservationDueTick == 300;
        bool fishAt300 = host.ProviderKind == provider && host.ProviderKind == DeadlineProviderKind.FishMMO
            && host.ProviderId == DeadlineProviders.GetProviderId(provider) && host.NowTick == 300;
        Check.Assert(motion == WriteStatus.Queued && fishAt100 && planAt100 && noPredictionAt100
            && tick300.Status == HostTickStatus.Advanced && tick300.ProcessedDue == 0 && fishAt300 && planAt300
            && host.ProcessedDueCount == 0 && host.PublishedVersion == versionBeforeTick
            && host.BoundaryPredictionCount == 0 && host.IssuedCertificateCount == 0 && host.CertificateCount == 0
            && !host.TryGetCertificate(newHandle, out _) && !host.TryGetAppointment(newHandle, out _),
            "off." + tag + ".fishContinue.planKeptFishNoPredictionNoAppointment",
            "motion=" + motion + ";fish100=" + fishAt100 + ";now100=" + nowAt100.ToString(CultureInfo.InvariantCulture)
            + ";hasPlan=" + planAt100
            + ";plan=" + (snapAt100 && snapMotion.HasPlan ? Format.PlanText(snapMotion.Plan) : "missing")
            + ";resDue=" + (snapAt100 ? snapMotion.ReservationDueTick.ToString(CultureInfo.InvariantCulture) : "missing")
            + ";noPrediction=" + noPredictionAt100
            + ";tick300=" + tick300.Status + ":" + tick300.ProcessedDue.ToString(CultureInfo.InvariantCulture)
            + ";now300=" + host.NowTick.ToString(CultureInfo.InvariantCulture)
            + ";fish300=" + fishAt300 + ";provider=" + host.ProviderKind + ":" + host.ProviderId
            + ";planKept=" + planAt300
            + ";resDue300=" + (snapAt300 ? snapAfter.ReservationDueTick.ToString(CultureInfo.InvariantCulture) : "missing")
            + ";version=" + host.PublishedVersion.ToString(CultureInfo.InvariantCulture)
            + ";processed=" + host.ProcessedDueCount.ToString(CultureInfo.InvariantCulture)
            + ";pred=" + host.BoundaryPredictionCount.ToString(CultureInfo.InvariantCulture)
            + ";issued=" + host.IssuedCertificateCount.ToString(CultureInfo.InvariantCulture)
            + ";cert=" + host.CertificateCount.ToString(CultureInfo.InvariantCulture));
        AssertNoResidue(host, newHandle, "off." + tag + ".fishContinue.residue.afterTick300");
    }

    private static string ZoneText(DeadlineAoiHost host, ObserverHandle observer, EntityHandle entity)
    {
        return host.TryGetObserverZone(observer, entity, out Zone zone) ? "T:" + zone : "F";
    }
}
