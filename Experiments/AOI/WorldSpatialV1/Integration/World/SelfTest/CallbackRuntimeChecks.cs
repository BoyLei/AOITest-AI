using System;
using System.Collections.Generic;
using WorldSpatial.V1.Contracts;
using WorldSpatial.V1.Deadline;
using WorldSpatial.V1.Integration.Deadline;
using WorldSpatial.V1.Integration.PublicFacade;
using WorldSpatial.V1.Integration.World;
using WorldSpatial.V1.Ports;
using WorldSpatial.V1.Prediction.Safety;

namespace A21SelfTest;

/// <summary>回调异常隔离、借用寿命、重入排队、回调内 Abort 与容量原子性场景。</summary>
internal static partial class Program
{
    private static DeadlineHostOptions DefaultWorldOptions()
    {
        return new DeadlineHostOptions
        {
            Capacity = 16,
            CellWidth = 8.0,
            SafetyMargin = 0.25,
            Layer = IndexLayer.Coarse,
            TicksPerSecond = 1000,
            PredictionLimitTicks = 200,
            FishSpokes = 256,
            FineCellLimit = 64,
            CoarseCellLimit = 16,
            CoarseRatio = 2,
            StartTick = 0,
            VisibleTicks = 200,
            PreloadTicks = 300,
            ExternalTicks = 500
        };
    }

    private static void RunCallbackIsolationAndReentry()
    {
        using (PublicAoiWorld world = new PublicAoiWorld(new WorldSession(41, 1), DeadlineProviderKind.FishMMO, DefaultWorldOptions()))
        {
            ObserverHandle observer = world.RegisterObserver(new ViewSpec(CellRect(0, 0, 8.0), CellRect(0, 1, 8.0)));
            EntityHandle e1 = world.Create(1, new Position(4, 0, 4), UnitBox());
            EntityHandle e2 = world.Create(2, new Position(4, 0, 5), UnitBox());
            EntityHandle e3 = world.Create(3, new Position(4, 0, 12), UnitBox());
            Expect(e1 != default && e2 != default && e3 != default, "callback.setup");
            Expect(world.Tick(0) == TickStatus.Published, "callback.setupCommit");
            Expect(world.PublishedVersion == 1 && world.GetState(observer, e1) == Zone.Visible && world.GetState(observer, e3) == Zone.Preload, "callback.baseline");

            List<(ObserverHandle Observer, long Version, ZoneChange[] Changes)> delivered = new();
            int leaseInside = -1;
            long versionInside = -1;
            long versionAfterReentryInside = -1;
            WriteStatus reentryStatus = WriteStatus.InvalidInput;
            bool reentered = false;
            world.Changed += (obs, version, changes) => throw new InvalidOperationException("callback-boom");
            world.Changed += (obs, version, changes) =>
            {
                leaseInside = world.Diagnostics.ActiveCallbackLeaseCount;
                versionInside = world.PublishedVersion;
                delivered.Add((obs, version, changes.ToArray()));
                if (!reentered)
                {
                    reentered = true;
                    reentryStatus = world.SetPosition(e2, new Position(12, 0, 5));
                    versionAfterReentryInside = world.PublishedVersion;
                }
            };
            long versionBeforeMove = world.PublishedVersion;
            Expect(world.SetPosition(e1, new Position(12, 0, 12)) == WriteStatus.Queued, "callback.moveTrigger");
            Expect(world.PublishedVersion == versionBeforeMove, "callback.queuedNotPublishedBeforeTick");
            Expect(world.Tick(world.NowTick + 1) == TickStatus.Published, "callback.triggerTickPublished");
            long movedVersion = world.PublishedVersion;
            Expect(movedVersion == versionBeforeMove + 1, "callback.publishedOneVersion");
            Expect(world.CallbackFailures.Count == 1 && world.CallbackFailures[0].Observer == observer && world.CallbackFailures[0].Version == movedVersion && world.CallbackFailures[0].Message.Contains("callback-boom", StringComparison.Ordinal), "callback.exceptionIsolatedAndRecorded");
            Expect(delivered.Count == 1 && delivered[0].Observer == observer && delivered[0].Version == movedVersion && delivered[0].Changes.Length == 1 &&
                delivered[0].Changes[0].Entity == e1 && delivered[0].Changes[0].Old == Zone.Visible && delivered[0].Changes[0].New == Zone.Hidden, "callback.secondSubscriberStillGetsNetOnce");
            Expect(leaseInside == 1 && world.Diagnostics.ActiveCallbackLeaseCount == 0, "callback.borrowLeaseLifetime");
            Expect(versionInside == movedVersion && versionAfterReentryInside == movedVersion, "callback.reentrantWriteQueuedNotImmediate");
            Expect(reentryStatus == WriteStatus.Queued, "callback.reentrantWriteReturnsQueued");
            Expect(world.GetState(observer, e2) == Zone.Visible, "callback.reentrantNotVisibleInCurrentVersion");
            Expect(world.Tick(world.NowTick + 1) == TickStatus.Published, "callback.reentrantAppliedNextTick");
            Expect(world.TryGetPublishedEntity(e2, out var e2Snap) && Math.Abs(e2Snap.X - 12) < 1e-9 && world.GetState(observer, e2) == Zone.Hidden, "callback.reentrantPublishedNextVersion");
            Expect(world.CallbackFailures.Count == 2 && delivered.Count == 2 && delivered[1].Changes.Length == 1 && delivered[1].Changes[0].Entity == e2 && delivered[1].Changes[0].Old == Zone.Visible && delivered[1].Changes[0].New == Zone.Hidden, "callback.nextBatchNormalAfterFailure");
            Expect(world.Diagnostics.ActiveCallbackLeaseCount == 0 && world.ObserverSyncFailures == 0 && world.PublishFailures == 0, "callback.noFailures");
        }
    }
    private static void RunAbortInsideCallbackAndCapacity()
    {
        using (PublicAoiWorld world = new PublicAoiWorld(new WorldSession(42, 1), DeadlineProviderKind.FishMMO, DefaultWorldOptions()))
        {
            ObserverHandle observer = world.RegisterObserver(new ViewSpec(CellRect(0, 0, 8.0), CellRect(0, 1, 8.0)));
            EntityHandle e1 = world.Create(1, new Position(4, 0, 4), UnitBox());
            EntityHandle e2 = world.Create(2, new Position(4, 0, 5), UnitBox());
            EntityHandle e3 = world.Create(3, new Position(4, 0, 12), UnitBox());
            Expect(world.Tick(0) == TickStatus.Published, "abortCallback.setupCommit");
            bool abortedInside = false;
            WriteStatus innerStatus = WriteStatus.InvalidInput;
            int callbacks = 0;
            world.Changed += (obs, version, changes) =>
            {
                callbacks++;
                if (!abortedInside)
                {
                    abortedInside = true;
                    innerStatus = world.SetPosition(e2, new Position(12, 0, 5));
                    world.AbortPending();
                }
            };
            long versionBefore = world.PublishedVersion;
            Expect(world.SetPosition(e1, new Position(12, 0, 12)) == WriteStatus.Queued, "abortCallback.trigger");
            Expect(world.Tick(world.NowTick + 1) == TickStatus.Published, "abortCallback.tickPublished");
            Expect(innerStatus == WriteStatus.Queued && abortedInside, "abortCallback.queuedInside");
            Expect(callbacks == 1 && world.PublishedVersion == versionBefore + 1 && world.Diagnostics.ActiveCallbackLeaseCount == 0, "abortCallback.oneVersionAndLeaseReleased");
            Expect(world.Tick(world.NowTick + 1) == TickStatus.Unchanged, "abortCallback.queuedWriteDiscardedNoPublish");
            Expect(world.TryGetPublishedEntity(e2, out var e2Snap) && Math.Abs(e2Snap.X - 4) < 1e-9 && world.GetState(observer, e2) == Zone.Visible, "abortCallback.queuedWriteNotApplied");
            Expect(callbacks == 1 && world.GetState(observer, e1) == Zone.Hidden && world.GetState(observer, e3) == Zone.Preload, "abortCallback.worldVersionIntact");

            EntityHandle e4 = world.Create(4, new Position(4, 0, 6), UnitBox());
            Expect(e4 != default, "capacity.secondVisibleCreated");
            Expect(world.Tick(world.NowTick + 1) == TickStatus.Published, "capacity.secondVisibleCommitted");
            EntityHandle[] one = new EntityHandle[1];
            EntityHandle sentinel = new EntityHandle(new WorldSession(999, 1), 77, 9);
            one[0] = sentinel;
            ReadCount shortVisible = world.GetVisible(observer, one);
            Expect(shortVisible.Status == ReadStatus.InsufficientCapacity && shortVisible.Required == 2 && shortVisible.Written == 0 && shortVisible.Version == world.PublishedVersion, "capacity.insufficientVisible");
            Expect(one[0] == sentinel, "capacity.bufferUntouchedWhenShort");
            EntityHandle[] two = new EntityHandle[2];
            ReadCount fullVisible = world.GetVisible(observer, two);
            Expect(fullVisible.Status == ReadStatus.Complete && fullVisible.Required == 2 && fullVisible.Written == 2 && ((two[0] == e2 && two[1] == e4) || (two[0] == e4 && two[1] == e2)), "capacity.exactVisible");
            EntityHandle[] preload = new EntityHandle[1];
            ReadCount preloadRead = world.GetPreload(observer, preload);
            Expect(preloadRead.Status == ReadStatus.Complete && preloadRead.Required == 1 && preloadRead.Written == 1 && preload[0] == e3, "capacity.preloadRead");
            ReadCount invalid = world.GetVisible(default(ObserverHandle), one);
            Expect(invalid.Status == ReadStatus.InvalidObserver && invalid.Required == 0 && invalid.Written == 0 && invalid.Version == world.PublishedVersion, "capacity.invalidObserver");
            Expect(world.GetState(default(ObserverHandle), e1) == Zone.NotFound, "capacity.invalidObserverState");
        }
    }
    private static void RunCrossWorldAndDeterminism()
    {
        using PublicAoiWorld worldA = new PublicAoiWorld(new WorldSession(43, 1), DeadlineProviderKind.FishMMO, DefaultWorldOptions());
        using PublicAoiWorld worldB = new PublicAoiWorld(new WorldSession(44, 1), DeadlineProviderKind.FishMMO, DefaultWorldOptions());
        ObserverHandle observerA = worldA.RegisterObserver(new ViewSpec(CellRect(0, 0, 8.0), CellRect(0, 1, 8.0)));
        ObserverHandle observerB = worldB.RegisterObserver(new ViewSpec(CellRect(0, 0, 8.0), CellRect(0, 1, 8.0)));
        EntityHandle entityA = worldA.Create(7, new Position(4, 0, 4), UnitBox());
        EntityHandle entityB = worldB.Create(7, new Position(4, 0, 4), UnitBox());
        Expect(entityA.Owner == worldA.Owner && entityB.Owner == worldB.Owner && entityA != entityB, "cross.identitySeparated");
        Expect(worldA.Tick(0) == TickStatus.Published && worldB.Tick(0) == TickStatus.Published, "cross.bothCommitted");
        Expect(worldA.GetState(observerA, entityB) == Zone.NotFound && worldB.GetState(observerB, entityA) == Zone.NotFound, "cross.stateNotFound");
        Expect(worldA.GetState(observerB, entityA) == Zone.NotFound && worldB.GetState(observerA, entityB) == Zone.NotFound, "cross.foreignObserverNotFound");
        Expect(worldA.SetPosition(entityB, new Position(12, 0, 4)) == WriteStatus.InvalidHandle, "cross.writeRejected");
        Expect(worldA.Remove(entityB) == WriteStatus.InvalidHandle, "cross.removeRejected");
        Expect(worldB.TryGetPublishedEntity(entityB, out HostEntitySnapshot snapB) && Math.Abs(snapB.X - 4) < 1e-9, "cross.otherWorldIntact");
        Expect(worldA.SetPosition(entityA, new Position(12, 0, 4)) == WriteStatus.Queued && worldA.Tick(worldA.NowTick + 1) == TickStatus.Published && worldA.GetState(observerA, entityA) == Zone.Hidden, "cross.ownWorldWritableAfterTick");
        Expect(worldB.GetState(observerB, entityB) == Zone.Visible && worldB.ObserverCount == 1 && worldA.ObserverCount == 1, "cross.otherWorldReadable");
        Expect(worldA.ProviderKind == DeadlineProviderKind.FishMMO && worldB.ProviderKind == DeadlineProviderKind.FishMMO &&
            worldA.ProviderId == DeadlineProviders.FishMMOProviderId && worldB.ProviderId == DeadlineProviders.FishMMOProviderId,
            "cross.bothFish");
        Expect(worldA.NowTick == 1 && worldB.NowTick == 0 && worldA.PublishedVersion == worldB.PublishedVersion + 1,
            "cross.independentClocksAndVersions");

        using WorldFrameDriver driverA = WorldFrameDriver.Create("motion", DeadlineProviderKind.FishMMO, new WorldSession(51, 1));
        using WorldFrameDriver driverB = WorldFrameDriver.Create("motion", DeadlineProviderKind.FishMMO, new WorldSession(52, 2));
        driverA.Run();
        driverB.Run();
        Expect(driverA.Frames.Count == 33 && driverB.Frames.Count == 33, "determinism.frameCount");
        Expect(driverA.FramesHash == driverB.FramesHash && driverA.CampaignHash == driverB.CampaignHash && driverA.FixtureHash == driverB.FixtureHash, "determinism.sameCampaignSameHashDifferentWorld");
        Expect(driverA.World.Owner != driverB.World.Owner && driverA.World.PublishedVersion == driverB.World.PublishedVersion, "determinism.independentWorldState");
    }
}
