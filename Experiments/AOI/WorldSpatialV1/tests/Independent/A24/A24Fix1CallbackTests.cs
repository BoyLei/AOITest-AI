using System;
using System.Collections.Generic;
using WorldSpatial.V1.Contracts;
using WorldSpatial.V1.Deadline;
using WorldSpatial.V1.Deadline.EntityDue;
using WorldSpatial.V1.Integration.Deadline;
using WorldSpatial.V1.Integration.PublicFacade;
using WorldSpatial.V1.Membership.LayerRouter;
using WorldSpatial.V1.Ports;
using WorldSpatial.V1.Precision;

namespace Independent.A24;

/// <summary>A24 fix1 独立分册：P1-1 回调与排队期保护、排队写逐条应用及同 Tick 版本顺序。</summary>
internal static partial class PublicFacadeSuite
{
    private static bool LayerDeferredDecision(LayerDecision decision, long version, DynamicRoute route)
    {
        return decision.Status == LayerRouteStatus.Unchanged && decision.Version == version && decision.Route == route &&
            !decision.RouteChanged && decision.FineCellCount == 0 && decision.CoarseCellCount == 0 &&
            decision.AddedCells == 0 && decision.RemovedCells == 0;
    }

    private static void TestFix1CallbackLayerGuard(DeadlineProviderKind provider, string prefix, CheckLog log)
    {
        using PublicAoiWorld world = A24TestSupport.NewWorld(provider);
        EntityHandle entity = world.Create(701, new Position(12, 0, 4), A24TestSupport.UnitBox);
        ObserverHandle observer = world.RegisterObserver(A24TestSupport.ViewAt(0, 0, 6, 0));
        world.Tick(0);
        bool first = true;
        int callbacks = 0;
        LayerDecision decision = default;
        long versionInside = -1;
        long versionAfterUpdate = -1;
        long routerBefore = -1;
        long routerAfter = -1;
        long applyBefore = -1;
        long applyAfter = -1;
        long batchCountAtEntry = -1;
        long batchCountAfterUpdate = -1;
        DynamicRoute routeBefore = DynamicRoute.None;
        DynamicRoute routeAfter = DynamicRoute.None;
        Zone zoneBefore = Zone.NotFound;
        Zone zoneAfter = Zone.NotFound;
        WriteStatus stagePosition = WriteStatus.Conflict;
        WriteStatus stageMotion = WriteStatus.Conflict;
        WriteStatus stageLayer = WriteStatus.Conflict;
        WriteStatus stageObserver = WriteStatus.Conflict;
        WriteStatus stageRemove = WriteStatus.Conflict;
        HostBatchCommitResult commitInside = default;
        ObserverHandle registerDefault = default;
        TickStatus nestedTickStatus = TickStatus.Unchanged;
        long nestedClockBefore = -1;
        long nestedClockAfter = -1;
        long nestedVersionBefore = -1;
        long nestedVersionAfter = -1;
        int nestedQueueBefore = -1;
        int nestedQueueAfter = -1;
        bool nestedProviderFish = false;
        bool fishGuardedInside = false;
        int queuedInside = -1;
        world.Changed += (obs, version, changes) =>
        {
            callbacks++;
            if (!first)
            {
                return;
            }
            first = false;
            versionInside = world.PublishedVersion;
            zoneBefore = world.GetState(obs, entity);
            world.TryGetDynamicRoute(entity, out routeBefore);
            routerBefore = world.LayerRouterVersion;
            applyBefore = world.LayerCoverageApplyCount;
            batchCountAtEntry = world.Diagnostics.CallbackBatchCount;
            decision = world.UpdateLayerCoverage(entity, new[] { StaticBC(0, 0), StaticBC(1, 0) });
            if (FaultState.Has("callback-layer-immediate"))
            {
                decision = new LayerDecision(world.LayerRouterVersion, LayerRouteStatus.Applied, routeBefore, true, 0, 0, 0, 0);
            }
            versionAfterUpdate = world.PublishedVersion;
            zoneAfter = world.GetState(obs, entity);
            world.TryGetDynamicRoute(entity, out routeAfter);
            routerAfter = world.LayerRouterVersion;
            applyAfter = world.LayerCoverageApplyCount;
            batchCountAfterUpdate = world.Diagnostics.CallbackBatchCount;
            stagePosition = world.StageSetPosition(entity, new Position(4, 0, 4));
            stageMotion = world.StageSetMotion(entity, A24TestSupport.LinearPlan(1, 0, 1000, 2));
            stageLayer = world.StageLayerCoverage(entity, new[] { StaticBC(0, 0) });
            stageObserver = world.StageObserverUpdate(observer, A24TestSupport.ViewAt(0, 0, 6, 0));
            stageRemove = world.StageRemove(entity);
            commitInside = world.CommitPending();
            registerDefault = world.RegisterObserver(A24TestSupport.ViewAt(0, 0, 6, 0));
            nestedClockBefore = world.NowTick;
            nestedVersionBefore = world.PublishedVersion;
            nestedQueueBefore = world.Diagnostics.QueuedWriteCount;
            nestedProviderFish = world.ProviderKind == DeadlineProviderKind.FishMMO &&
                world.ProviderId == DeadlineProviders.FishMMOProviderId;
            nestedTickStatus = world.Tick(nestedClockBefore + 1);
            nestedClockAfter = world.NowTick;
            nestedVersionAfter = world.PublishedVersion;
            nestedQueueAfter = world.Diagnostics.QueuedWriteCount;
            fishGuardedInside = nestedClockBefore == 1 && nestedTickStatus == TickStatus.Reentrant && world.NowTick == 1 &&
                world.ProviderKind == provider && world.ProviderId == DeadlineProviders.FishMMOProviderId &&
                world.ProcessedDueCount == 0 && !world.TryGetAppointment(entity, out _);
            queuedInside = world.Diagnostics.QueuedWriteCount;
        };
        long beforeCommit = world.PublishedVersion;
        log.Expect(world.StageSetPosition(entity, new Position(4, 0, 4)) == WriteStatus.Queued, prefix + ".a24.fix1.callback.triggerStage");
        HostBatchCommitResult trigger = world.CommitPending();
        log.Expect(trigger.Status == HostBatchStatus.Unchanged && trigger.PublishedVersion == beforeCommit && world.Tick(1) == TickStatus.Published &&
            callbacks == 1 && world.PublishedVersion == beforeCommit + 1, prefix + ".a24.fix1.callback.triggerCommit");
        log.Expect(LayerDeferredDecision(decision, routerBefore, routeBefore), prefix + ".a24.fix1.callback.layerConflict");
        log.Expect(versionInside == versionAfterUpdate && versionAfterUpdate == world.PublishedVersion &&
            routerBefore == routerAfter && applyBefore == applyAfter && batchCountAtEntry == batchCountAfterUpdate &&
            callbacks == 1 && queuedInside == 7, prefix + ".a24.fix1.callback.layerNoImmediateEffect");
        log.Expect(zoneBefore == Zone.Visible && zoneAfter == Zone.Visible && routeAfter == routeBefore,
            prefix + ".a24.fix1.callback.layerZoneRouteUnchanged");
        log.Expect(stagePosition == WriteStatus.Queued && stageMotion == WriteStatus.Queued &&
            stageLayer == WriteStatus.Queued && stageObserver == WriteStatus.Queued && stageRemove == WriteStatus.Queued,
            prefix + ".a24.fix1.callback.stageDeferred");
        log.Expect(commitInside.Status == HostBatchStatus.Unchanged && commitInside.MembershipChanges == 0 &&
            commitInside.PublishedVersion == versionInside && registerDefault != default && world.ObserverCount == 1 &&
            world.GetState(registerDefault, entity) == Zone.NotFound, prefix + ".a24.fix1.callback.commitAndRegisterGuarded");
        log.Expect(nestedTickStatus == TickStatus.Reentrant && nestedClockBefore == nestedClockAfter &&
            nestedVersionBefore == nestedVersionAfter && nestedQueueBefore == nestedQueueAfter && queuedInside == 7 &&
            nestedProviderFish && world.ProviderKind == DeadlineProviderKind.FishMMO &&
            world.ProviderId == DeadlineProviders.FishMMOProviderId &&
            DeadlineProviders.GetProviderId(world.ProviderKind) == world.ProviderId,
            prefix + ".a24.fix1.callback.nestedTickReentrant");
        log.Expect(fishGuardedInside && world.NowTick == 1 && world.ProviderKind == provider &&
            world.ProviderId == DeadlineProviders.FishMMOProviderId, prefix + ".a24.fix1.callback.fishTickGuarded");
        log.Expect(world.TryGetPublishedEntity(entity, out HostEntitySnapshot snap) && snap.X == 4 &&
            world.GetState(observer, entity) == Zone.Visible && world.PublishedVersion == beforeCommit + 1,
            prefix + ".a24.fix1.callback.guardNoSideEffect");
        log.Expect(world.Diagnostics.ActiveCallbackLeaseCount == 0 && world.Diagnostics.DenseRemapFailureCount == 0,
            prefix + ".a24.fix1.callback.balanceAfterGuard");

        world.AbortPending();
        long beforeOutside = world.PublishedVersion;
        LayerDecision outside = world.UpdateLayerCoverage(entity, new[] { StaticBC(-2, 0), StaticBC(-1, 0) });
        log.Expect(outside.Status == LayerRouteStatus.Applied || outside.Status == LayerRouteStatus.Unchanged,
            prefix + ".a24.fix1.callback.normalOutsideApplied");
        world.Tick(2);
        log.Expect(world.PublishedVersion == beforeOutside + 1 && world.GetState(observer, entity) == Zone.Hidden &&
            callbacks == 2, prefix + ".a24.fix1.callback.normalOutsidePublishesAndNotifies");
    }

    private static void TestFix1CallbackQueuedWrites(DeadlineProviderKind provider, string prefix, CheckLog log)
    {
        using PublicAoiWorld world = A24TestSupport.NewWorld(provider);
        EntityHandle eA = world.Create(711, new Position(12, 0, 4), A24TestSupport.UnitBox);
        EntityHandle eB = world.Create(712, new Position(20, 0, 4), A24TestSupport.UnitBox);
        ObserverHandle obs1 = world.RegisterObserver(A24TestSupport.ViewAt(0, 0, 6, 0));
        ObserverHandle obs2 = world.RegisterObserver(A24TestSupport.ViewAt(5, 0, 6, 0));
        log.Expect(world.SetPosition(eA, new Position(4, 0, 4)) == WriteStatus.Queued, prefix + ".a24.fix1.queue.baselineMove");
        EntityHandle probeEntity = world.Create(713, new Position(100, 0, 4), A24TestSupport.UnitBox);
        world.Tick(0);
        ShapeConfig grown = new(ShapeKind.Box, default, new Position(10, 1, 2), 0, 0);
        ShapeConfig staticBox = new(ShapeKind.Box, default, new Position(2, 2, 2), 0, 0);
        StaticScenePackage package = new(7101, StaticRow(81, new Position(12, 0, 4), staticBox, new BakedCell(1, 0)));
        bool first = true;
        WriteStatus posStatus = WriteStatus.Conflict;
        WriteStatus motionStatus = WriteStatus.Conflict;
        WriteStatus orientStatus = WriteStatus.Conflict;
        WriteStatus shapeStatus = WriteStatus.Conflict;
        WriteStatus invalidateStatus = WriteStatus.Conflict;
        WriteStatus removeStatus = WriteStatus.Conflict;
        WriteStatus updateObsStatus = WriteStatus.Conflict;
        WriteStatus removeObsStatus = WriteStatus.Conflict;
        WriteStatus importStatus = WriteStatus.Conflict;
        WriteStatus unloadStatus = WriteStatus.Conflict;
        long versionInside = -1;
        long versionAfterQueue = -1;
        Zone zoneInsideBefore = Zone.NotFound;
        Zone zoneInsideAfter = Zone.NotFound;
        int observersInsideBefore = -1;
        int observersInsideAfter = -1;
        int staticInsideBefore = -1;
        int staticInsideAfter = -1;
        int queuedInside = -1;
        double posInside = -1;
        world.Changed += (obs, version, changes) =>
        {
            if (!first)
            {
                return;
            }
            first = false;
            versionInside = world.PublishedVersion;
            zoneInsideBefore = world.GetState(obs1, eA);
            observersInsideBefore = world.ObserverCount;
            staticInsideBefore = world.StaticSceneCount;
            posStatus = world.SetPosition(eA, new Position(4, 0, 4));
            motionStatus = world.SetMotion(eA, A24TestSupport.LinearPlan(1, 0, 1000, 9));
            orientStatus = world.SetOrientation(eA, A24TestSupport.Yaw90());
            shapeStatus = world.SetShape(eA, grown);
            invalidateStatus = world.InvalidateMotion(eA);
            removeStatus = world.Remove(eB);
            updateObsStatus = world.UpdateObserver(obs2, A24TestSupport.ViewAt(0, 0, 6, 0));
            removeObsStatus = world.RemoveObserver(obs2);
            importStatus = world.ImportStatic(package);
            unloadStatus = world.UnloadStatic(7101);
            versionAfterQueue = world.PublishedVersion;
            zoneInsideAfter = world.GetState(obs1, eA);
            observersInsideAfter = world.ObserverCount;
            staticInsideAfter = world.StaticSceneCount;
            queuedInside = world.Diagnostics.QueuedWriteCount;
            posInside = world.TryGetPublishedEntity(eA, out HostEntitySnapshot insideSnap) ? insideSnap.X : -1;
        };
        long triggerVersion = world.PublishedVersion;
        log.Expect(world.SetPosition(eA, new Position(12, 0, 4)) == WriteStatus.Queued &&
            world.PublishedVersion == triggerVersion && world.Tick(1) == TickStatus.Published && world.PublishedVersion == triggerVersion + 1, prefix + ".a24.fix1.queue.triggerPublish");
        log.Expect(posStatus == WriteStatus.Queued && motionStatus == WriteStatus.Queued && orientStatus == WriteStatus.Queued &&
            shapeStatus == WriteStatus.Queued && invalidateStatus == WriteStatus.Queued && removeStatus == WriteStatus.Queued &&
            updateObsStatus == WriteStatus.Queued && removeObsStatus == WriteStatus.Queued && importStatus == WriteStatus.Queued &&
            unloadStatus == WriteStatus.Queued, prefix + ".a24.fix1.queue.allWritesQueued");
        log.Expect(versionInside == versionAfterQueue && zoneInsideBefore == Zone.Hidden && zoneInsideAfter == Zone.Hidden &&
            observersInsideBefore == observersInsideAfter && observersInsideBefore == 2 && staticInsideBefore == staticInsideAfter &&
            staticInsideBefore == 0 && queuedInside == 10 && posInside == 12, prefix + ".a24.fix1.queue.noImmediateApply");
        log.Expect(world.PublishedVersion == triggerVersion + 1 && world.Diagnostics.QueuedWriteCount == 10 &&
            world.TryGetPublishedEntity(eA, out HostEntitySnapshot queuedSnap) && queuedSnap.X == 12, prefix + ".a24.fix1.queue.pendingBeforeTick");

        long routerVersion = world.LayerRouterVersion;
        world.TryGetDynamicRoute(probeEntity, out DynamicRoute route);
        log.Expect(LayerDeferredDecision(world.UpdateLayerCoverage(probeEntity, new[] { StaticBC(0, 0) }), routerVersion, route),
            prefix + ".a24.fix1.queue.layerDeferredWhileQueued");
        log.Expect(world.StageSetPosition(probeEntity, new Position(4, 0, 4)) == WriteStatus.Queued &&
            world.StageSetMotion(probeEntity, A24TestSupport.LinearPlan(1, 0, 1000, 3)) == WriteStatus.Queued &&
            world.StageLayerCoverage(probeEntity, new[] { StaticBC(0, 0) }) == WriteStatus.Queued &&
            world.StageObserverUpdate(obs1, A24TestSupport.ViewAt(0, 0, 6, 0)) == WriteStatus.Queued &&
            world.StageRemove(probeEntity) == WriteStatus.Queued &&
            world.CommitPending().Status == HostBatchStatus.Unchanged &&
            world.CommitPending().PublishedVersion == world.PublishedVersion, prefix + ".a24.fix1.queue.joinWithoutCommit");
        ObserverHandle probeObserver = world.RegisterObserver(A24TestSupport.ViewAt(0, 0, 6, 0));
        log.Expect(probeObserver != default && world.ObserverCount == 2 && world.RemoveObserver(probeObserver) == WriteStatus.Queued,
            prefix + ".a24.fix1.queue.registerDeferred");
        long clockBeforeSameTick = world.NowTick;
        long versionBeforeSameTick = world.PublishedVersion;
        int queuedBeforeSameTick = world.Diagnostics.QueuedWriteCount;
        TickStatus sameTickStatus = world.Tick(clockBeforeSameTick);
        log.Expect(sameTickStatus == TickStatus.Unchanged && world.NowTick == clockBeforeSameTick &&
            world.PublishedVersion == versionBeforeSameTick && world.Diagnostics.QueuedWriteCount == queuedBeforeSameTick &&
            queuedBeforeSameTick == 18 && world.ProviderKind == DeadlineProviderKind.FishMMO &&
            world.ProviderId == DeadlineProviders.FishMMOProviderId &&
            DeadlineProviders.GetProviderId(world.ProviderKind) == world.ProviderId,
            prefix + ".a24.fix1.queue.sameTickUnchanged");
        log.Expect(clockBeforeSameTick == 1 && sameTickStatus == TickStatus.Unchanged && world.NowTick == 1 && world.ProcessedDueCount == 0 &&
            world.ProviderKind == provider && world.ProviderId == DeadlineProviders.FishMMOProviderId &&
            !world.TryGetAppointment(eA, out _) && !world.TryGetAppointment(probeEntity, out _),
            prefix + ".a24.fix1.queue.fishTickUnchanged");
        log.Expect(world.Diagnostics.QueuedWriteCount == 18 && world.PublishedVersion == triggerVersion + 1,
            prefix + ".a24.fix1.queue.guardsLeaveQueue");

        long oldTick = world.NowTick;
        world.Tick(oldTick + 1);
        log.Expect(world.NowTick == oldTick + 1 && world.Diagnostics.QueuedWriteCount == 0 &&
            world.PublishedVersion == triggerVersion + 2, prefix + ".a24.fix1.queue.nextTickApplied");
        bool finalA = world.TryGetPublishedEntity(eA, out HostEntitySnapshot finalSnap) && finalSnap.X == 4 &&
            finalSnap.Z == 4 && finalSnap.Orientation == A24TestSupport.Yaw90() && finalSnap.Shape == grown &&
            !finalSnap.HasPlan && world.TryFindById(711, out EntityHandle foundA) && foundA == eA;
        log.Expect(finalA, prefix + ".a24.fix1.queue.finalEntityState");
        log.Expect(!world.TryFindById(712, out _) && !world.TryGetPublishedEntity(eB, out _) &&
            world.GetState(obs2, eA) == Zone.NotFound && world.ObserverCount == 1 &&
            world.GetState(obs1, eA) == Zone.Visible, prefix + ".a24.fix1.queue.removeAndObserverApplied");
        log.Expect(world.StaticSceneCount == 0 && world.StaticEntityCount == 0 && world.StaticVersion == 0,
            prefix + ".a24.fix1.queue.staticQueueOrder");
        log.Expect(world.Diagnostics.ActiveCallbackLeaseCount == 0 && world.Diagnostics.DenseRemapFailureCount == 0,
            prefix + ".a24.fix1.queue.balanceAfterTick");
        ObserverHandle retry = world.RegisterObserver(A24TestSupport.ViewAt(0, 0, 6, 0));
        world.Tick(3);
        log.Expect(retry != default && retry != obs2 && world.ObserverCount == 2, prefix + ".a24.fix1.queue.registerRetryAfterDrain");
    }

    private static void TestFix1SameTickVersionOrder(DeadlineProviderKind provider, string prefix, CheckLog log)
    {
        using PublicAoiWorld world = A24TestSupport.NewWorld(provider);
        EntityHandle entity = world.Create(721, new Position(12, 0, 4), A24TestSupport.UnitBox);
        ObserverHandle observer = world.RegisterObserver(A24TestSupport.ViewAt(0, 0, 6, 0));
        world.Tick(0);
        List<long> versions = new();
        List<Zone> zones = new();
        List<double> positions = new();
        bool first = true;
        WriteStatus q1 = WriteStatus.Conflict;
        WriteStatus q2 = WriteStatus.Conflict;
        long insideVersion = -1;
        int insideQueued = -1;
        double insidePos = -1;
        world.Changed += (obs, version, changes) =>
        {
            versions.Add(version);
            zones.Add(world.GetState(obs, entity));
            positions.Add(world.TryGetPublishedEntity(entity, out HostEntitySnapshot snap) ? snap.X : -999);
            if (first)
            {
                first = false;
                q1 = world.SetPosition(entity, new Position(12, 0, 4));
                q2 = world.SetPosition(entity, new Position(4, 0, 4));
                insideVersion = world.PublishedVersion;
                insideQueued = world.Diagnostics.QueuedWriteCount;
                insidePos = world.TryGetPublishedEntity(entity, out HostEntitySnapshot insideSnap) ? insideSnap.X : -999;
            }
        };
        long before = world.PublishedVersion;
        log.Expect(world.StageSetPosition(entity, new Position(4, 0, 4)) == WriteStatus.Queued &&
            world.CommitPending().Status == HostBatchStatus.Unchanged && world.Tick(1) == TickStatus.Published && world.PublishedVersion == before + 1,
            prefix + ".a24.fix1.order.trigger");
        log.Expect(q1 == WriteStatus.Queued && q2 == WriteStatus.Queued && insideVersion == before + 1 &&
            insideQueued == 2 && insidePos == 4 && world.Diagnostics.QueuedWriteCount == 2,
            prefix + ".a24.fix1.order.queuedNotApplied");
        world.Tick(world.NowTick + 1);
        log.Expect(world.PublishedVersion == before + 2 && world.Diagnostics.QueuedWriteCount == 0,
            prefix + ".a24.fix1.order.twoQueuedWritesOneVersion");
        bool seqOk = versions.Count == 1 && versions[0] == before + 1 &&
            zones.Count == 1 && zones[0] == Zone.Visible && positions.Count == 1 && positions[0] == 4;
        log.Expect(seqOk, prefix + ".a24.fix1.order.perVersionCallbackAndState");
        log.Expect(world.TryGetPublishedEntity(entity, out HostEntitySnapshot finalSnap) && finalSnap.X == 4 &&
            world.GetState(observer, entity) == Zone.Visible, prefix + ".a24.fix1.order.finalStateMatchesLastWrite");
    }
}
