using System;
using System.Collections.Generic;
using WorldSpatial.V1.Contracts;
using WorldSpatial.V1.Deadline;
using WorldSpatial.V1.Integration.Deadline;
using WorldSpatial.V1.Integration.World;

namespace A21SelfTest;

/// <summary>观察者 campaign 正控断言集。</summary>
internal static partial class Program
{
    private static void RunObserver(DeadlineProviderKind provider)
    {
        string tag = "observer." + provider + ".";
        using WorldFrameDriver driver = WorldFrameDriver.Create("observer", provider);
        IReadOnlyList<WorldFrameReadout> frames = driver.Run();
        Expect(frames.Count == 7, tag + "frameCount");
        WorldFrameReadout f0 = Frame(driver, 0);
        WorldFrameReadout f100 = Frame(driver, 100);
        WorldFrameReadout f200 = Frame(driver, 200);
        WorldFrameReadout f300 = Frame(driver, 300);
        WorldFrameReadout f400 = Frame(driver, 400);
        WorldFrameReadout f500 = Frame(driver, 500);
        WorldFrameReadout f600 = Frame(driver, 600);

        Expect(f0.VersionAfter == f0.VersionBefore + 1, tag + "sameTickSinglePublishedVersion");
        Expect(ZoneOf(f0, "obsA", "e1") == "Visible" && ZoneOf(f0, "obsA", "e2") == "Hidden" && ZoneOf(f0, "obsA", "e3") == "Preload" && ZoneOf(f0, "obsA", "e4") == "Hidden", tag + "obsABaseline");
        Expect(ZoneOf(f0, "obsB", "e1") == "Hidden" && ZoneOf(f0, "obsB", "e2") == "Visible" && ZoneOf(f0, "obsB", "e3") == "Hidden" && ZoneOf(f0, "obsB", "e4") == "Preload", tag + "obsBBaseline");
        Expect(ZoneOf(f0, "obsC", "e4") == "Visible", tag + "obsCBaseline");
        Expect(ZonesEqual(Observer(f0, "obsA").Visible, "e1") && ZonesEqual(Observer(f0, "obsB").Visible, "e2") && ZonesEqual(Observer(f0, "obsC").Visible, "e4"), tag + "batchVisibleReads");
        Expect(ZonesEqual(Observer(f0, "obsA").Preload, "e3") && ZonesEqual(Observer(f0, "obsB").Preload, "e4"), tag + "batchPreloadReads");
        Expect(ReducedZoneOf(f0, "obsA", "e3") == "Preload" && ReducedZoneOf(f0, "obsB", "e4") == "Preload", tag + "reducerCrossCheck");
        Expect(ZonesEqual(BucketOf(f0, "Coarse:0:0"), "e1") && ZonesEqual(BucketOf(f0, "Coarse:0:1"), "e3"), tag + "baselineBuckets");
        WorldPrecisionReadout p0 = f0.Precision[0];
        WorldPrecisionReadout p1 = f0.Precision[1];
        WorldPrecisionReadout p2 = f0.Precision[2];
        WorldPrecisionReadout p3 = f0.Precision[3];
        Expect(p0.Layer == "Coarse" && p0.IsComplete && p0.Decision == "FullInsideProof" && !p0.BodyBuilt, tag + "precisionInside");
        Expect(p1.Layer == "Coarse" && p1.Verdict == "Visible" && p1.Decision == "FullInsideProof", tag + "precisionObsB");
        Expect(!p2.IsComplete && p2.Decision == "ExactGeometry", tag + "precisionIncomplete");
        Expect(p3.CoverageCells.Length == 1 && p3.CoverageCells[0] == "Coarse:1:1" && p3.Decision == "FullInsideProof", tag + "precisionCellLayer");
        Expect(f0.Diagnostics.PrecisionBodyDirtyWriteCount == 0, tag + "precisionNoDirtyWrite");

        Expect(f100.VersionAfter == f100.VersionBefore + 1, tag + "observerJumpAdvancesVersion");
        Expect(ZoneOf(f100, "obsA", "e1") == "Hidden" && ZoneOf(f100, "obsA", "e3") == "Visible" && ZoneOf(f100, "obsA", "e4") == "Preload", tag + "obsAJumpFinal");
        Expect(ZoneOf(f100, "obsB", "e2") == "Visible" && ZoneOf(f100, "obsB", "e4") == "Preload", tag + "obsBIndependent");
        Expect(HasCallback(f100, "obsA", 2, "e1", "Visible", "Hidden") && HasCallback(f100, "obsA", 2, "e3", "Preload", "Visible") && HasCallback(f100, "obsA", 2, "e4", "Hidden", "Preload"), tag + "obsAJumpThreeNet");
        Expect(CountCallbackRecords(f100, "obsA", 2) == 1 && CountCallbackRecords(f100, "obsB", 2) == 0 && CountCallbackRecords(f100, "obsC", 2) == 0, tag + "obsAOneBatchOnly");
        Expect(ZonesEqual(Observer(f100, "obsA").Visible, "e3") && ZonesEqual(Observer(f100, "obsA").Preload, "e4"), tag + "obsAJumpReads");

        Expect(f200.VersionAfter == f200.VersionBefore + 1, tag + "batchSingleVersion");
        Expect(f200.Operations[f200.Operations.Length - 1].Status == "Unchanged", tag + "batchCommitOnlyChecks");
        ExpectNear(Entity(f200, "e1").X, 12.0, tag + "batchMoveApplied");
        Expect(ZoneOf(f200, "obsA", "e1") == "Hidden" && ZoneOf(f200, "obsA", "e3") == "Visible" && ZoneOf(f200, "obsA", "e4") == "Preload", tag + "batchObsAFinal");
        Expect(ZoneOf(f200, "obsB", "e1") == "Hidden" && ZoneOf(f200, "obsB", "e2") == "Hidden" && ZoneOf(f200, "obsB", "e3") == "Preload" && ZoneOf(f200, "obsB", "e4") == "Hidden", tag + "batchObsBFinal");
        Expect(HasCallback(f200, "obsB", 3, "e2", "Visible", "Hidden") && HasCallback(f200, "obsB", 3, "e3", "Hidden", "Preload") && HasCallback(f200, "obsB", 3, "e4", "Preload", "Hidden"), tag + "batchObsBNet");
        Expect(CountCallbackRecords(f200, "obsB", 3) == 1 && CountCallbackRecords(f200, "obsA", 3) == 0, tag + "batchOnlyChangedObserver");
        Expect(ZonesEqual(BucketOf(f200, "Coarse:1:0"), "e1", "e2") && ZonesEqual(Observer(f200, "obsB").Preload, "e3"), tag + "batchBucketsAndReads");
        Expect(f200.Diagnostics.ObserverSyncFailures == 0 && f200.Diagnostics.PublishFailures == 0, tag + "batchNoFailure");

        Expect(f300.VersionAfter == f300.VersionBefore + 1, tag + "guestCreationVersion");
        Expect(ZoneOf(f300, "obsC", "e4") == "Visible" && ZoneOf(f300, "obsC", "guest") == "Visible", tag + "guestAndDynamicSameCell");
        Expect(HasCallback(f300, "obsA", 4, "guest", "Hidden", "Preload") && HasCallback(f300, "obsC", 4, "guest", "Hidden", "Visible"), tag + "guestNet");
        Expect(Contains(f300.StaticState.Queries, "1,1=>s1:l1:e1,s1:l2:e1") && ZonesEqual(BucketOf(f300, "Coarse:1:1"), "e4", "guest"), tag + "staticDynamicSeparateBuckets");
        Expect(f300.StaticState.Scenes == 2 && f300.StaticState.Entities == 6, tag + "staticUnaffectedByDynamic");
        Expect(f300.Precision[0].CoverageCells.Length == 1 && f300.Precision[0].Decision == "FullInsideProof" && f300.Precision[1].Layer == "Coarse" && f300.Precision[1].Decision == "FullInsideProof", tag + "guestPrecision");
        Expect(Entity(f300, "guest").Route == "Fine" && Entity(f300, "e4").Route == "Fine", tag + "sameIdentityIndependentRoutes");

        Expect(!Entity(f400, "e2").Present && Entity(f400, "reborn").Present, tag + "deathRebirthPresent");
        Expect(f400.VersionAfter == f400.VersionBefore + 1, tag + "deathRebirthSingleVersion");
        Expect(ZoneOf(f400, "obsA", "e2") == "NotFound" && ZoneOf(f400, "obsA", "reborn") == "Visible", tag + "oldHandleGoneNewVisible");
        Expect(HasCallback(f400, "obsA", 5, "reborn", "Hidden", "Visible") && HasCallback(f400, "obsB", 5, "reborn", "Hidden", "Preload"), tag + "rebornNetOnly");
        Expect(!HasCallback(f400, "obsA", 5, "e2", "Hidden", "Visible") && CountCallbackRecords(f400, "obsA", 5) == 1 && CountCallbackRecords(f400, "obsB", 5) == 1, tag + "oldNewNotCanceled");
        Expect(ZonesEqual(BucketOf(f400, "Coarse:1:0"), "e1") && ZonesEqual(BucketOf(f400, "Coarse:0:1"), "e3", "reborn"), tag + "rebornBucket");
        Expect(driver.World.TryFindById(302, out EntityHandle reborn) && driver.World.TryGetPublishedEntity(reborn, out HostEntitySnapshot rebornSnap) && Math.Abs(rebornSnap.X - 4) < 1e-9 && Math.Abs(rebornSnap.Z - 12) < 1e-9, tag + "lookupMapsNewGeneration");
        Expect(driver.World.Diagnostics.DenseTailSwapCount == 1 && driver.World.Diagnostics.DenseRemapFailureCount == 0, tag + "middleRemoveTailSwap");

        Expect(f500.VersionAfter == f500.VersionBefore + 1, tag + "farJumpAdvancesVersion");
        Expect(ZoneOf(f500, "obsA", "e3") == "Hidden" && ZoneOf(f500, "obsA", "reborn") == "Hidden" && Observer(f500, "obsA").Visible.Length == 0 && Observer(f500, "obsA").Preload.Length == 0, tag + "obsAFarAllHidden");
        Expect(HasCallback(f500, "obsA", 6, "e3", "Visible", "Hidden") && HasCallback(f500, "obsA", 6, "reborn", "Visible", "Hidden") && HasCallback(f500, "obsA", 6, "e4", "Preload", "Hidden") && HasCallback(f500, "obsA", 6, "guest", "Preload", "Hidden"), tag + "farJumpFourNet");
        Expect(CountCallbackRecords(f500, "obsA", 6) == 1 && CountCallbackRecords(f500, "obsB", 6) == 0 && CountCallbackRecords(f500, "obsC", 6) == 0, tag + "farJumpOthersUntouched");
        Expect(ZoneOf(f500, "obsB", "e3") == "Preload" && ZoneOf(f500, "obsC", "e4") == "Visible", tag + "otherObserversKeepState");

        Expect(f600.VersionAfter == f600.VersionBefore + 1 && f600.Callbacks.Length == 0, tag + "removeObserverAdvancesVersion");
        Expect(!Observer(f600, "obsB").Valid && !Observer(f600, "obsA").Valid == false && Observer(f600, "obsC").Valid, tag + "observerValidity");
        Expect(ZoneOf(f600, "obsB", "e2") == "NotFound" && Observer(f600, "obsB").Visible.Length == 0 && Observer(f600, "obsB").Preload.Length == 0, tag + "removedObserverReadsEmpty");
        Expect(ZoneOf(f600, "obsA", "reborn") == "Hidden" && ZoneOf(f600, "obsC", "guest") == "Visible" && driver.World.ObserverCount == 2, tag + "otherObserversSurviveRemove");
        Expect(f600.Diagnostics.ObserverSyncFailures == 0 && f600.Diagnostics.PublishFailures == 0 && f600.Diagnostics.PrecisionBodyDirtyWriteCount == 0, tag + "observerNoFailures");
    }
}
