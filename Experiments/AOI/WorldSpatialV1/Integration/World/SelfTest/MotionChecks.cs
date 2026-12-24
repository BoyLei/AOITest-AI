using System;
using System.Collections.Generic;
using WorldSpatial.V1.Contracts;
using WorldSpatial.V1.Deadline;
using WorldSpatial.V1.Integration.World;

namespace A21SelfTest;

/// <summary>运动 campaign 正控断言集。</summary>
internal static partial class Program
{
    private static void RunMotion(DeadlineProviderKind provider)
    {
        string tag = "motion." + provider + ".";
        using WorldFrameDriver driver = WorldFrameDriver.Create("motion", provider);
        IReadOnlyList<WorldFrameReadout> frames = driver.Run();
        Expect(frames.Count == 33, tag + "frameCount");
        WorldFrameReadout f0 = Frame(driver, 0);
        WorldFrameReadout f40 = Frame(driver, 40);
        WorldFrameReadout f50 = Frame(driver, 50);
        WorldFrameReadout f60 = Frame(driver, 60);
        WorldFrameReadout f90 = Frame(driver, 90);
        WorldFrameReadout f100 = Frame(driver, 100);
        WorldFrameReadout f120 = Frame(driver, 120);
        WorldFrameReadout f140 = Frame(driver, 140);
        WorldFrameReadout f150 = Frame(driver, 150);
        WorldFrameReadout f180 = Frame(driver, 180);
        WorldFrameReadout f200 = Frame(driver, 200);
        WorldFrameReadout f220 = Frame(driver, 220);
        WorldFrameReadout f270 = Frame(driver, 270);
        WorldFrameReadout f320 = Frame(driver, 320);

        Expect(f0.Diagnostics.ProviderKind == provider.ToString() && f0.Diagnostics.ProviderId.Length > 0, tag + "providerRecorded");
        Expect(f0.Diagnostics.BoundaryPredictionCount == 5 && f0.Diagnostics.IssuedCertificateCount == 5, tag + "initialPredictions");
        ExpectDue(Entity(f0, "edge"), 100, 1, 100, tag + "edge100");
        ExpectDue(Entity(f0, "limit"), 50, 1, 50, tag + "limitPlan50");
        ExpectDue(Entity(f0, "slow"), 200, 1, 200, tag + "slowWorld200");
        WorldEntityReadout wake0 = Entity(f0, "wake");
        Expect(wake0.HasPlan && wake0.HasCertificate && !wake0.HasAppointment, tag + "stationaryParkedNoTicket");
        ExpectNear(Entity(f0, "edge").X, 7.0, tag + "initialEdgeX");

        Expect(f40.Diagnostics.PoseOnlySampleCount == 12, tag + "poseOnlyCountGrows");
        Expect(f40.Diagnostics.BoundaryPredictionCount == 5 && f40.Diagnostics.IssuedCertificateCount == 5, tag + "windowZeroPredictions");
        Expect(f40.VersionAfter == f0.VersionAfter + 4, tag + "poseOnlyAdvancesSingleVersionPerTick");
        ExpectNear(Entity(f40, "edge").X, 7.2, tag + "edgePoseWritten");
        ExpectNear(Entity(f40, "limit").X, 4.04, tag + "limitPoseWritten");
        ExpectNear(Entity(f40, "slow").X, 12.04, tag + "slowPoseWritten");
        Expect(Entity(f40, "edge").PoseVersion > Entity(f0, "edge").PoseVersion, tag + "authoritativePoseAdvanced");
        Expect(Entity(f40, "edge").Certificate == Entity(f0, "edge").Certificate && Entity(f40, "edge").AppointmentRevision == Entity(f0, "edge").AppointmentRevision, tag + "certificateKeptInWindow");
        Expect(f40.Callbacks.Length == 0, tag + "noObservationInWindow");

        Expect(f50.Diagnostics.ProcessedDueCount == 1, tag + "planLimitDueProcessed");
        WorldEntityReadout limit50 = Entity(f50, "limit");
        Expect(limit50.HasPlan && !limit50.HasCertificate && !limit50.HasAppointment, tag + "planExpiryNoForwardWindow");
        Expect(f50.Callbacks.Length == 0, tag + "planExpiryZoneStable");

        WorldEntityReadout limit60 = Entity(f60, "limit");
        Expect(limit60.Plan.Revision == 2 && limit60.HasCertificate && limit60.HasAppointment, tag + "limitReplanRev2");
        Expect(limit60.Certificate.IssuedTick == 60 && limit60.Certificate.ExpiresTick == 260 && limit60.AppointmentDueTick == 260, tag + "limitReplanDue260");
        Expect(limit60.AppointmentRevision > Entity(f50, "limit").AppointmentRevision || Entity(f50, "limit").AppointmentRevision == 0, tag + "ticketRevisionAdvanced");

        Expect(Entity(f90, "edge").Certificate.ExpiresTick == 100 && Entity(f90, "edge").AppointmentDueTick == 100, tag + "edgeBoundary100Before");
        Expect(f90.Diagnostics.BoundaryPredictionCount == f60.Diagnostics.BoundaryPredictionCount, tag + "noPredictionBetweenRenewals");
        Expect(f90.Diagnostics.PoseOnlySampleCount > f40.Diagnostics.PoseOnlySampleCount, tag + "poseOnlyContinues");

        Expect(f100.Diagnostics.ProcessedDueCount == 1, tag + "edgeDueProcessedOnceReplacedBySameTickSample");
        Expect(f100.Operations[0].Status == "Queued", tag + "edgeCrossSampleQueued");
        WorldEntityReadout edge100 = Entity(f100, "edge");
        Expect(edge100.Present && edge100.HasPlan && edge100.HasCertificate && edge100.HasAppointment && edge100.Certificate.IssuedTick == 100 && edge100.Certificate.ExpiresTick == 300, tag + "edgeBoundaryReissuedSameTick");
        ExpectNear(edge100.X, 7.5, tag + "edgeCrossPublished");
        Expect(ZonesEqual(edge100.RegisteredCells, "Coarse:0:0", "Coarse:1:0"), tag + "edgeCrossRealTargetCells");
        Expect(f100.Diagnostics.RebuildCount == 1, tag + "edgeCrossRebuildsActualG");
        Expect(f100.VersionAfter == f100.VersionBefore + 1, tag + "edgeCrossPublishes");
        Expect(HasCallback(f100, "east", 11, "edge", "Hidden", "Visible"), tag + "eastSeesCrossing");
        Expect(ZoneOf(f100, "east", "edge") == "Visible" && ZoneOf(f100, "west", "edge") == "Visible", tag + "crossZones");
        Expect(ZonesEqual(BucketOf(f100, "Coarse:1:0"), "edge"), tag + "eastBucketNewCell");
        Expect(f100.Diagnostics.RejectedDue == 0, tag + "noRejectedTickets");

        WorldEntityReadout edge120 = Entity(f120, "edge");
        Expect(edge120.Plan.Revision == 2 && edge120.Certificate.IssuedTick == 120 && edge120.Certificate.ExpiresTick == 320 && edge120.AppointmentDueTick == 320, tag + "edgeReplan320");
        WorldEntityReadout wake120 = Entity(f120, "wake");
        Expect(wake120.Plan.Revision == 2 && wake120.HasCertificate && wake120.HasAppointment && wake120.Certificate.ExpiresTick == 320 && wake120.AppointmentDueTick == 320, tag + "parkedWakeReliable");
        Expect(f120.Callbacks.Length == 0, tag + "replanSameCellNoNet");

        Expect(Op(f140, "StageSetPosition").Status == "Queued" && Op(f140, "AbortPending").Status == "Aborted", tag + "abortOps");
        ExpectNear(Entity(f140, "batch").X, 20.0, tag + "abortNoPositionLeak");
        Expect(f140.VersionAfter == f140.VersionBefore + 1 && f140.Callbacks.Length == 0, tag + "abortKeepsRegularSamplesOneVersion");

        WorldEntityReadout inv150 = Entity(f150, "inv");
        Expect(!inv150.HasPlan && !inv150.HasCertificate && !inv150.HasAppointment, tag + "invalidateClearsEvidence");
        ExpectNear(Entity(f150, "batch").X, 20.5, tag + "abortedMoveReplayedReal");
        Expect(f150.VersionAfter == f150.VersionBefore + 1, tag + "sameCellWritesStillAdvanceVersion");
        WorldEntityReadout inv180 = Entity(f180, "inv");
        Expect(!inv180.HasPlan && !inv180.HasCertificate && inv180.PoseVersion > inv150.PoseVersion, tag + "postInvalidationConservativePose");
        Expect(inv180.PoseVersion == inv150.PoseVersion + 3, tag + "postInvalidationRechecks");

        Expect(f200.Diagnostics.ProcessedDueCount == 2, tag + "slowDueProcessed");
        WorldEntityReadout slow200 = Entity(f200, "slow");
        Expect(slow200.Certificate.IssuedTick == 200 && slow200.Certificate.ExpiresTick == 400 && slow200.AppointmentDueTick == 400, tag + "slowReissue400");
        ExpectNear(slow200.X, 12.19, tag + "slowLastSampleKept");
        Expect(!Entity(f200, "edge").HasCertificate == false && Entity(f200, "edge").Certificate.ExpiresTick == 320, tag + "edgeStillValid200");

        ExpectNear(Entity(f220, "edge").X, 7.7, tag + "edgeSampleOnPathAfterDue");
        Expect(Entity(f220, "edge").Certificate == Entity(f120, "edge").Certificate, tag + "edgePoseOnlyKeepsCertificate");
        Expect(f220.VersionAfter == f220.VersionBefore + 1 && f220.Callbacks.Length == 0, tag + "edgePoseOnlyStillAdvanceVersion");
        Expect(f220.Diagnostics.PoseOnlySampleCount > f200.Diagnostics.PoseOnlySampleCount, tag + "edgePoseOnlyCounter");

        Expect(Op(f270, "FallbackToReference").Status == "Rebuilt", tag + "fallbackRebuilt");
        Expect(f270.Diagnostics.ProviderKind == "Reference" && driver.World.ProviderKind == DeadlineProviderKind.Reference, tag + "fallbackProviderReference");
        Expect(Entity(f270, "edge").AppointmentDueTick == 320 && Entity(f270, "wake").AppointmentDueTick == 320, tag + "fallbackPreservesDue320");
        Expect(Entity(f270, "slow").AppointmentDueTick == 400 && Entity(f270, "limit").AppointmentDueTick == 460, tag + "fallbackPreservesDue400_460");
        Expect(Entity(f270, "edge").Certificate.ExpiresTick == 320 && Entity(f270, "limit").Certificate.ExpiresTick == 460, tag + "fallbackNoCertificateDelay");
        Expect(f270.Diagnostics.RejectedDue == 0, tag + "fallbackNoWrongTicket");

        Expect(f320.Diagnostics.ProcessedDueCount == 5, tag + "dueRecheckAt320");
        WorldEntityReadout edge320 = Entity(f320, "edge");
        Expect(edge320.Certificate.IssuedTick == 320 && edge320.Certificate.ExpiresTick == 520 && edge320.AppointmentDueTick == 520, tag + "edgeReissuedBoundary");
        WorldEntityReadout wake320 = Entity(f320, "wake");
        Expect(wake320.Certificate.IssuedTick == 320 && wake320.Certificate.ExpiresTick == 520 && wake320.AppointmentDueTick == 520, tag + "wakeReissuedBoundary");
        Expect(Entity(f320, "limit").AppointmentDueTick == 460 && Entity(f320, "slow").AppointmentDueTick == 400, tag + "othersUnchangedAt320");
        Expect(f320.Diagnostics.RejectedDue == 0 && f320.Diagnostics.PublishFailures == 0, tag + "noRejectedOrPublishFailure");
    }

    private static void ExpectDue(WorldEntityReadout entity, long expiresTick, long revision, long dueTick, string label)
    {
        Expect(entity.HasPlan && entity.Plan.Revision == revision && entity.HasCertificate &&
            entity.Certificate.ExpiresTick == expiresTick && entity.AppointmentDueTick == dueTick && entity.HasAppointment, label);
    }
}
