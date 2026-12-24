using System;
using System.Collections.Generic;
using WorldSpatial.V1.Contracts;
using WorldSpatial.V1.Deadline;
using WorldSpatial.V1.Integration.World;

namespace A21SelfTest;

/// <summary>联合 campaign 正控断言集。</summary>
internal static partial class Program
{
    private static void RunJoint(DeadlineProviderKind provider)
    {
        string tag = "joint." + provider + ".";
        using WorldFrameDriver driver = WorldFrameDriver.Create("joint", provider);
        IReadOnlyList<WorldFrameReadout> frames = driver.Run();
        Expect(frames.Count == 18, tag + "frameCount");
        WorldFrameReadout f0 = Frame(driver, 0);
        WorldFrameReadout f100 = Frame(driver, 100);
        WorldFrameReadout f120 = Frame(driver, 120);
        WorldFrameReadout f160 = Frame(driver, 160);
        WorldFrameReadout f200 = Frame(driver, 200);
        WorldFrameReadout f220 = Frame(driver, 220);
        WorldFrameReadout f240 = Frame(driver, 240);
        WorldFrameReadout f260 = Frame(driver, 260);
        WorldFrameReadout f280 = Frame(driver, 280);
        WorldFrameReadout f300 = Frame(driver, 300);
        WorldFrameReadout f320 = Frame(driver, 320);
        WorldFrameReadout f340 = Frame(driver, 340);

        Expect(f0.Diagnostics.ProviderKind == provider.ToString(), tag + "initialProvider");
        Expect(Entity(f0, "actor").Route == "Fine" && Entity(f0, "large").Route == "Large", tag + "layerRoutes");
        Expect(ZoneOf(f0, "camA", "actor") == "Visible" && ZoneOf(f0, "camB", "actor") == "Hidden", tag + "twoCameras");
        Expect(ZoneOf(f0, "camA", "large") == "Visible" && ZoneOf(f0, "camB", "large") == "Hidden", tag + "largeWest");
        Expect(ZoneOf(f0, "camC", "guest") == "Visible" && Contains(f0.StaticState.Queries, "1,1=>s1:l1:e1,s1:l2:e1"), tag + "staticDynamicOverlap");
        Expect(f0.Diagnostics.LargeObserverDiffCount == 1 && f0.Precision[2].Layer == "Coarse" && f0.Precision[3].IsComplete == false, tag + "initialTrackingAndPrecision");

        Expect(f100.Operations[1].Status == "Unchanged" && f100.Operations[1].Route == "Large", tag + "largeMoveA07Unchanged");
        Expect(f100.VersionAfter == f100.VersionBefore + 1, tag + "largeMoveVersion");
        Expect(HasCallback(f100, "camA", 6, "large", "Visible", "Hidden") && HasCallback(f100, "camB", 6, "large", "Hidden", "Visible"), tag + "largeMoveNet");
        Expect(CountCallbackRecords(f100, "camA", 6) == 1 && CountCallbackRecords(f100, "camB", 6) == 1, tag + "largeMoveOneEach");
        Expect(ZoneOf(f100, "camA", "actor") == "Visible" && ZoneOf(f100, "camB", "rotator") == "Visible", tag + "staticCamerasAfterMove");

        Expect(f120.Operations[1].Status == "Queued", tag + "turnQueued");
        WorldEntityReadout rotator120 = Entity(f120, "rotator");
        Expect(!rotator120.HasPlan && !rotator120.HasCertificate && !rotator120.HasAppointment && rotator120.Orientation.W < 0.71 && rotator120.Orientation.W > 0.70, tag + "turnRevokesAndClears");
        Expect(f120.Callbacks.Length == 0, tag + "turnNoZoneNet");
        Expect(f160.Operations[1].Status == "Queued", tag + "shapeQueued");
        WorldEntityReadout rotator160 = Entity(f160, "rotator");
        Expect(!rotator160.HasPlan && !rotator160.HasCertificate && rotator160.ShapeVersion == 2 && Math.Abs(rotator160.Shape.Size.X - 3) < 1e-9, tag + "shapeChangeVersionAndRevoke");
        Expect(f160.Precision[0].Layer == "Coarse" && f160.Precision[0].Decision == "FullInsideProof" && !f160.Precision[1].IsComplete && f160.Precision[1].Decision == "ExactGeometry" && f160.Precision[1].BodyBuilt, tag + "shapePrecisionFallback");

        Expect(f200.Diagnostics.ProcessedDueCount == 1, tag + "actorDue200");
        Expect(Entity(f200, "actor").Certificate.IssuedTick == 200 && Entity(f200, "actor").Certificate.ExpiresTick == 400 && Entity(f200, "actor").AppointmentDueTick == 400, tag + "actorDueReissued");
        ExpectNear(Entity(f200, "actor").X, 4.18, tag + "actorDueLastPose");

        ExpectNear(Entity(f220, "actor").X, 4.22, tag + "postDueSampleWritten");
        Expect(!Entity(f220, "actor").HasPlan && !Entity(f220, "actor").HasCertificate, tag + "postDueConservativeRecheck");
        ExpectNear(Entity(f220, "abort").X, 28.0, tag + "abortLeaksNothing");
        Expect(f220.VersionAfter == f220.VersionBefore + 1 && f220.Callbacks.Length == 0, tag + "postDueSampleAndRegularWritePublishOnce");

        WorldEntityReadout actor240 = Entity(f240, "actor");
        Expect(actor240.Plan.Revision == 2 && actor240.HasCertificate && actor240.Certificate.IssuedTick == 240 && actor240.AppointmentDueTick >= 440, tag + "actorReplanRev2");
        ExpectNear(Entity(f240, "abort").X, 20.0, tag + "abortMoveApplied");
        Expect(f240.VersionAfter == f240.VersionBefore + 1, tag + "abortMovePublished");
        Expect(HasCallback(f240, "camA", 13, "abort", "Hidden", "Preload") && HasCallback(f240, "camB", 13, "abort", "Preload", "Hidden"), tag + "abortMoveNet");

        Expect(f260.Operations[f260.Operations.Length - 1].Status == "Unchanged" && f260.VersionAfter == f260.VersionBefore + 1, tag + "batchSingleVersion");
        ExpectNear(Entity(f260, "abort").X, 12.0, tag + "batchMoveApplied");
        ExpectNear(Entity(f260, "abort").Z, 12.0, tag + "batchMoveAppliedZ");
        Expect(HasCallback(f260, "camA", 14, "abort", "Preload", "Hidden") && HasCallback(f260, "camC", 14, "abort", "Hidden", "Visible"), tag + "batchFinalNet");
        Expect(CountCallbackRecords(f260, "camA", 14) == 1 && CountCallbackRecords(f260, "camB", 14) == 0 && CountCallbackRecords(f260, "camC", 14) == 1, tag + "batchMergedOnlyNet");
        Expect(f260.Diagnostics.LargeObserverDiffCount == 2, tag + "batchCoverageCounted");

        Expect(!Entity(f280, "large").Present && Entity(f280, "rebornLarge").Present, tag + "largeDeathRebirth");
        Expect(Op(f280, "UpdateLayerCoverage").Status == "InvalidHandle" && Op(f280, "UpdateLayerCoverage").Route == "None", tag + "oldLargeCoverageRejected");
        Expect(f280.VersionAfter == f280.VersionBefore + 1, tag + "largeDeathSingleVersion");
        Expect(HasCallback(f280, "camB", 15, "large", "Visible", "Hidden") && HasCallback(f280, "camA", 15, "rebornLarge", "Hidden", "Visible"), tag + "rebirthNetSeparate");
        Expect(ZoneOf(f280, "camA", "large") == "NotFound" && ZoneOf(f280, "camA", "rebornLarge") == "Visible", tag + "oldLargeNotFound");
        Expect(!f280.Precision[1].Built, tag + "oldLargePrecisionRejected");
        Expect(f280.Precision[0].Built && f280.Precision[0].Layer == "Coarse" && f280.Precision[0].Decision == "FullInsideProof", tag + "rebornPrecision");

        Expect(f300.VersionAfter == f300.VersionBefore + 1 && f300.Operations[1].Status == "Queued", tag + "unloadAdvancesWorldVersion");
        Expect(f300.StaticState.Scenes == 1 && f300.StaticState.Entities == 4, tag + "unloadCounts");
        Expect(Contains(f300.StaticState.Queries, "5,1=>") && Contains(f300.StaticState.Queries, "1,1=>s1:l1:e1,s1:l2:e1"), tag + "unloadQueries");
        Expect(FindIdentity(f300, "2:1") == "2:1=>absent" && FindIdentity(f300, "1:3").StartsWith("1:3=>s1:l3:e1", StringComparison.Ordinal), tag + "unloadIdentities");

        ExpectFishContinuity(f300, f320, tag, "actor");
        ExpectKeptAppointment(f300, f320, "actor", 440, tag);
        ExpectKeptAppointment(f320, f340, "actor", 440, tag + "final.");
        Expect(f340.Diagnostics.ProviderKind == nameof(DeadlineProviderKind.FishMMO) &&
            f340.Diagnostics.ProviderId == DeadlineProviders.FishMMOProviderId &&
            driver.World.ProviderKind == DeadlineProviderKind.FishMMO &&
            driver.World.ProviderId == DeadlineProviders.FishMMOProviderId, tag + "finalFish");
        ExpectNear(Entity(f340, "actor").X, 4.38, tag + "actorTrajectoryContinuous");
        Expect(f340.Precision[0].Layer == "Coarse" && f340.Precision[0].Decision == "FullInsideProof", tag + "finalPrecision");
        Expect(f340.Diagnostics.PublishFailures == 0 && f340.Diagnostics.ObserverSyncFailures == 0 && f340.Diagnostics.PrecisionBodyDirtyWriteCount == 0 && f340.Diagnostics.RejectedDue == 0, tag + "jointNoFailures");
        Expect(driver.World.Diagnostics.DenseTailSwapCount >= 1 && driver.World.Diagnostics.DenseRemapFailureCount == 0, tag + "jointTailSwap");
    }


}
