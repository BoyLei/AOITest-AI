using System;
using System.Collections.Generic;
using System.Globalization;
using WorldSpatial.V1.Contracts;
using WorldSpatial.V1.Deadline;
using WorldSpatial.V1.Integration.World;

namespace A21SelfTest;

/// <summary>几何 campaign 正控断言集。</summary>
internal static partial class Program
{
    private static void RunGeometry(DeadlineProviderKind provider)
    {
        string tag = "geometry." + provider + ".";
        using WorldFrameDriver driver = WorldFrameDriver.Create("geometry", provider);
        IReadOnlyList<WorldFrameReadout> frames = driver.Run();
        Expect(frames.Count == 9, tag + "frameCount");
        WorldFrameReadout f0 = Frame(driver, 0);
        WorldFrameReadout f100 = Frame(driver, 100);
        WorldFrameReadout f150 = Frame(driver, 150);
        WorldFrameReadout f200 = Frame(driver, 200);
        WorldFrameReadout f300 = Frame(driver, 300);
        WorldFrameReadout f340 = Frame(driver, 340);
        WorldFrameReadout f400 = Frame(driver, 400);
        WorldFrameReadout f450 = Frame(driver, 450);
        WorldFrameReadout f500 = Frame(driver, 500);

        Expect(f0.StaticState.Scenes == 3 && f0.StaticState.Entities == 7, tag + "staticCounts");
        Expect(Contains(f0.StaticState.Queries, "1,1=>s1:l1:e1,s1:l2:e1"), tag + "staticOverlapCell");
        Expect(Contains(f0.StaticState.Queries, "0,0=>s1:l1:e1"), tag + "staticBigCubeNine");
        Expect(Contains(f0.StaticState.Queries, "4,1=>"), tag + "staticLHoleEmpty");
        Expect(Contains(f0.StaticState.Queries, "3,1=>s1:l3:e1"), tag + "staticLOccupiedArm");
        Expect(Contains(f0.StaticState.Queries, "5,1=>s2:l1:e2"), tag + "staticDupSceneLocalOne");
        Expect(Contains(f0.StaticState.Queries, "1,5=>s3:l1:e3"), tag + "staticExtraScene");
        Expect(FindIdentity(f0, "1:1").Contains("cells=0,0;0,1;0,2;1,0;1,1;1,2;2,0;2,1;2,2", StringComparison.Ordinal), tag + "staticBigCubeCells");
        Expect(FindIdentity(f0, "1:2").Contains("cells=0,1;1,0;1,1;1,2;2,1", StringComparison.Ordinal), tag + "staticSphereFiveCellsNoCorners");
        Expect(!FindIdentity(f0, "1:2").Contains("2,2", StringComparison.Ordinal), tag + "staticSphereNoCorner");
        Expect(FindIdentity(f0, "1:3").Contains("cells=3,0;3,1;4,0", StringComparison.Ordinal), tag + "staticLCells");
        Expect(!FindIdentity(f0, "1:3").Contains("tris=24", StringComparison.Ordinal) || FindIdentity(f0, "1:3").Contains("cells=3,0;3,1;4,0", StringComparison.Ordinal), tag + "staticLMeshTruth");
        Expect(FindIdentity(f0, "1:4").Contains("cells=-1,-1;-2,-1", StringComparison.Ordinal), tag + "staticNegativeCells");
        Expect(FindIdentity(f0, "2:1").StartsWith("2:1=>s2:l1:e2", StringComparison.Ordinal) && !FindIdentity(f0, "2:1").Contains("s1:", StringComparison.Ordinal), tag + "staticSameLocalDifferentKey");

        Expect(Entity(f0, "fine").Route == "Fine" && Entity(f0, "multi").Route == "Fine" && Entity(f0, "kid").Route == "Fine", tag + "routesFine");
        Expect(Entity(f0, "neg").Route == "Coarse" && Entity(f0, "neg").RegisteredCells.Length == 2, tag + "routesNegativeCoarse");
        Expect(Entity(f0, "big").Route == "Large" && Entity(f0, "big").RegisteredCells.Length == 9, tag + "routesBigLarge");
        Expect(Entity(f0, "lbox").Route == "Large" && Entity(f0, "lbox").RegisteredCells.Length == 9, tag + "routesLBoxLarge");
        Expect(ZonesEqual(BucketOf(f0, "Coarse:0:0"), "big", "fine"), tag + "bucketSharedCellStaticDynamic");
        Expect(ZonesEqual(BucketOf(f0, "Coarse:2:0"), "big", "lbox", "multi"), tag + "bucketMultiMembers");
        Expect(ZoneOf(f0, "west", "big") == "Hidden" && ZoneOf(f0, "east", "lbox") == "Visible" && ZoneOf(f0, "west", "lbox") == "Hidden", tag + "baselineZones");

        Expect(Entity(f0, "fine").HasPlan == false && Entity(f0, "big").HasCertificate == false, tag + "noMotionIdle");
        WorldPrecisionReadout p0 = f0.Precision[0];
        Expect(p0.Built && p0.Layer == "Coarse" && p0.IsComplete && p0.Verdict == "Visible" && p0.Decision == "FullInsideProof" && !p0.BodyBuilt, tag + "precisionFullInside");
        Expect(p0.CoverageCells.Length == 1 && p0.CoverageCells[0] == "Coarse:0:0", tag + "precisionCoverageLayerAligned");
        WorldPrecisionReadout p1 = f0.Precision[1];
        Expect(p1.Decision == "FullOutsideProof" && p1.Verdict == "Outside" && !p1.BodyBuilt, tag + "precisionFullOutside");
        WorldPrecisionReadout p2 = f0.Precision[2];
        Expect(p2.Decision == "ExactGeometry" && p2.Verdict == "Visible" && p2.BodyBuilt, tag + "precisionMixedExactBuildsBody");
        WorldPrecisionReadout p3 = f0.Precision[3];
        Expect(!p3.IsComplete && p3.Decision == "ExactGeometry" && !p3.BodyBuilt, tag + "precisionIncompleteFallsBack");
        WorldPrecisionReadout p4 = f0.Precision[4];
        Expect(p4.CoverageCells.Length == 9 && p4.CoverageCells[0] == "Coarse:0:0" && p4.Decision == "FullInsideProof", tag + "precisionLargeFullCoverageNotRepresentative");
        Expect(f0.Diagnostics.PrecisionBodyDirtyWriteCount == 0 && f0.Diagnostics.ObserverSyncFailures == 0 && f0.Diagnostics.PublishFailures == 0, tag + "zeroFailures");

        Expect(Entity(f100, "multi").Route == "Coarse" && Entity(f100, "ball").Route == "Coarse", tag + "f100PromoteCoarse");
        Expect(Entity(f100, "big").Route == "Large" && Entity(f100, "lbox").Route == "Large", tag + "f100StayLarge");
        Expect(f100.VersionAfter == f100.VersionBefore + 4, tag + "f100PublishCount");
        Expect(HasCallback(f100, "west", 10, "big", "Hidden", "Visible"), tag + "f100WestNet");
        Expect(HasCallback(f100, "east", 11, "lbox", "Visible", "Hidden"), tag + "f100EastLBoxNet");
        Expect(ZonesEqual(BucketOf(f100, "Coarse:0:0"), "ball", "big", "fine", "lbox", "multi"), tag + "f100Bucket0");
        Expect(ZonesEqual(BucketOf(f100, "Coarse:1:0"), "ball", "multi"), tag + "f100BucketCoarse1");
        Expect(ZonesEqual(BucketOf(f100, "Coarse:0:1"), "multi") && ZonesEqual(BucketOf(f100, "Coarse:1:1"), "multi"), tag + "f100BucketCoarseEdge");
        Expect(ZoneOf(f100, "west", "big") == "Visible" && ZoneOf(f100, "east", "big") == "Hidden", tag + "f100WestCoverageZone");
        Expect(ZoneOf(f150, "west", "big") == "Visible" && ZoneOf(f150, "east", "big") == "Hidden", tag + "f150StationaryWest");

        Expect(f200.Operations[0].Status == "Unchanged" && f200.Operations[0].Route == "Large", tag + "f200A07LargeUnchanged");
        Expect(f200.VersionAfter == f200.VersionBefore + 1, tag + "f200AssemblyPublishes");
        Expect(HasCallback(f200, "west", 12, "big", "Visible", "Hidden"), tag + "f200WestNet");
        Expect(HasCallback(f200, "east", 12, "big", "Hidden", "Visible"), tag + "f200EastNet");
        Expect(CountCallbackRecords(f200, "west", 12) == 1 && CountCallbackRecords(f200, "east", 12) == 1, tag + "f200OneNetEach");
        Expect(ZonesEqual(BucketOf(f200, "Coarse:1:0"), "ball", "big", "multi") && ZonesEqual(BucketOf(f200, "Coarse:3:0"), "big"), tag + "f200EastBuckets");
        Expect(BucketOf(f200, "Coarse:-2:0").Length == 0 && BucketOf(f200, "Coarse:0:0").Length == 4, tag + "f200WestBucketCleared");
        Expect(f200.Diagnostics.LargeObserverDiffCount >= 2 && f150.Diagnostics.LayerRouterVersion == f200.Diagnostics.LayerRouterVersion, tag + "f200LargeTrackedVersionStable");

        Expect(f300.VersionAfter == f300.VersionBefore + 1, tag + "f300SingleVersion");
        Expect(f300.Operations[2].Status == "Committed", tag + "f300Committed");
        Expect(ZoneOf(f300, "west", "big") == "Visible" && ZoneOf(f300, "east", "big") == "Visible", tag + "f300FinalBothVisible");
        Expect(HasCallback(f300, "west", 13, "big", "Hidden", "Visible"), tag + "f300WestNet");
        Expect(CountCallbackRecords(f300, "east", 13) == 0, tag + "f300ViewChangeCancelsTransient");
        Expect(ZonesEqual(BucketOf(f300, "Coarse:-2:0"), "big") && !Contains(BucketOf(f300, "Coarse:1:0"), "big"), tag + "f300BatchBuckets");

        Expect(f340.VersionAfter == f340.VersionBefore, tag + "f340RoundtripVersionStable");
        Expect(f340.Operations[2].Status == "Committed" && f340.Callbacks.Length == 0, tag + "f340RoundtripNoNet");
        Expect(Entity(f340, "multi").RegisteredCells.Length == 1 && Entity(f340, "big").Route == "Large", tag + "f340StateStable");

        Expect(f400.VersionAfter == f400.VersionBefore && f400.Callbacks.Length == 0, tag + "f400AbortAtomic");
        Expect(Entity(f400, "kid").Present && Entity(f400, "big").Route == "Large", tag + "f400AbortNoLeak");
        Expect(ZonesEqual(BucketOf(f400, "Coarse:4:2"), "kid"), tag + "f400AbortBucketUnchanged");

        Expect(!Entity(f450, "kid").Present && Entity(f450, "reborn").Present, tag + "f450OldGoneRebornLive");
        Expect(f450.Operations[1].Status == "InvalidHandle" && f450.Operations[1].Route == "None", tag + "f450OldCoverageRejected");
        Expect(f450.Operations[3].Status == "Applied" && f450.Operations[3].Route == "Fine" && Entity(f450, "reborn").Route == "Fine", tag + "f450RebornRoute");
        Expect(Contains(BucketOf(f450, "Coarse:0:0"), "reborn") && BucketOf(f450, "Coarse:4:2").Length == 0, tag + "f450BucketRebornOnly");
        Expect(ZoneOf(f450, "east", "kid") == "NotFound" && ZoneOf(f450, "east", "reborn") == "Hidden", tag + "f450OldZoneGone");
        Expect(driver.World.TryFindById(107, out EntityHandle rebornHandle) && driver.World.TryGetPublishedEntity(rebornHandle, out WorldSpatial.V1.Integration.Deadline.HostEntitySnapshot rebornSnap) &&
            Math.Abs(rebornSnap.X - 36) < 1e-9, tag + "f450FindByIdNewGeneration");

        Expect(f500.StaticState.Scenes == 2 && f500.StaticState.Entities == 5, tag + "f500UnloadOnlyDup");
        Expect(Contains(f500.StaticState.Queries, "5,1=>") && Contains(f500.StaticState.Queries, "1,1=>s1:l1:e1,s1:l2:e1"), tag + "f500StaticQueries");
        Expect(FindIdentity(f500, "2:1") == "2:1=>absent" && FindIdentity(f500, "1:1").StartsWith("1:1=>s1:l1:e1", StringComparison.Ordinal), tag + "f500StaticIdentity");
        Expect(driver.World.Diagnostics.DenseRemapFailureCount == 0, tag + "denseRemapNoFailure");
        Expect(driver.World.Diagnostics.DenseRowCount == 7, tag + "denseRowsCount");
        Expect(driver.World.ProviderKind == provider && driver.World.ProviderId.Length > 0, tag + "providerRecorded");
    }

    private static string FindIdentity(WorldFrameReadout frame, string prefix)
    {
        string wanted = prefix + "=>";
        for (int i = 0; i < frame.StaticState.Identities.Length; i++)
        {
            if (frame.StaticState.Identities[i].StartsWith(wanted, StringComparison.Ordinal))
            {
                return frame.StaticState.Identities[i];
            }
        }

        throw new InvalidOperationException("missing static identity " + prefix);
    }

    private static bool ZonesEqual(string[] actual, params string[] expected)
    {
        if (actual.Length != expected.Length)
        {
            return false;
        }

        for (int i = 0; i < expected.Length; i++)
        {
            if (Array.IndexOf(actual, expected[i]) < 0)
            {
                return false;
            }
        }

        return true;
    }
}
