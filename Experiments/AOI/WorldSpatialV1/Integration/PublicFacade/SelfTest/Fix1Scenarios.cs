using System;
using System.Collections.Generic;
using WorldSpatial.V1.Contracts;
using WorldSpatial.V1.Deadline;
using WorldSpatial.V1.Deadline.EntityDue;
using WorldSpatial.V1.Integration.Deadline;
using WorldSpatial.V1.Integration.PublicFacade;
using WorldSpatial.V1.Membership.LayerRouter;
using WorldSpatial.V1.Ports;
using WorldSpatial.V1.Publication;

namespace A24SelfTest;

/// <summary>A24 fix1 自测场景：P1-1 回调内层覆盖拒绝、P2-4 回退/释放回调保护、P1-2 暂存创建与 P2-1 同 Tick 多版本核对。</summary>
internal static partial class Program
{
    private static void CallbackLayerGuardScenario(DeadlineProviderKind provider, string fault)
    {
        using FaultWorld world = NewWorld(provider, LayerOptions(0, 0, 1), fault);
        EntityHandle target = world.Create(541, new Position(4, 0, 4), Box(1));
        BakedCell[] west = new[] { BC(-2, 0), BC(-1, 0) };
        BakedCell[] east = new[] { BC(0, 0), BC(1, 0) };
        LayerDecision initial = world.UpdateLayerCoverage(target, west);
        Ok((initial.Status == LayerRouteStatus.Applied || initial.Status == LayerRouteStatus.Unchanged) && initial.Route == DynamicRoute.Large, "layer.guardInitialCoverage");
        ObserverHandle westObs = world.RegisterObserver(new ViewSpec(Rect(-2, 0), Rect(-1, 0)));
        ObserverHandle eastObs = world.RegisterObserver(new ViewSpec(Rect(0, 0), Rect(1, 0)));
        Ok(world.GetState(westObs, target) == Zone.Visible && world.GetState(eastObs, target) == Zone.Hidden, "layer.guardBaseline");
        List<CallbackRecord> records = new();
        bool armed = false;
        bool fired = false;
        bool insideDecisionSet = false;
        LayerDecision insideDecision = default;
        long versionDuring = -1;
        DynamicRoute routeBefore = DynamicRoute.None;
        DynamicRoute routeAfter = DynamicRoute.None;
        WriteStatus insideStageStatus = WriteStatus.InvalidInput;
        HostBatchCommitResult insideCommitResult = default;
        world.Changed += (observer, version, changes) =>
        {
            records.Add(new CallbackRecord(observer, version, changes.ToArray()));
            if (!armed)
            {
                return;
            }
            armed = false;
            fired = true;
            versionDuring = world.PublishedVersion;
            world.TryGetDynamicRoute(target, out routeBefore);
            insideDecision = world.UpdateLayerCoverage(target, east);
            insideDecisionSet = true;
            world.TryGetDynamicRoute(target, out routeAfter);
            insideStageStatus = world.StageSetPosition(target, new Position(4, 0, 4));
            insideCommitResult = world.CommitPending();
        };
        EntityHandle guardTrigger = world.Create(543, new Position(44, 0, 44), Box(1));
        long versionBeforeTrigger = world.PublishedVersion;
        int recordsBeforeTrigger = records.Count;
        armed = true;
        Ok(world.SetPosition(guardTrigger, new Position(4, 0, 4)) == WriteStatus.Queued, "layer.guardTriggerQueued");
        Ok(fired, "layer.guardCallbackFired");
        Ok(insideDecisionSet && insideDecision.Status == LayerRouteStatus.Conflict, "notify.layerCallbackConflict");
        Ok(routeBefore == DynamicRoute.Large && routeAfter == DynamicRoute.Large, "layer.guardRouteUnchangedInCallback");
        Ok(versionDuring == world.PublishedVersion && world.PublishedVersion == versionBeforeTrigger + 1, "layer.guardNoVersionFromRejected");
        Ok(insideStageStatus == WriteStatus.Conflict && insideCommitResult.Status == HostBatchStatus.InvalidInput && insideCommitResult.PublishedVersion == world.PublishedVersion, "layer.guardStageCommitRejectedInCallback");
        Ok(records.Count == recordsBeforeTrigger + 1 && CountRecords(records, eastObs, world.PublishedVersion) == 1, "layer.guardNoNestedCallback");
        Ok(world.GetState(westObs, target) == Zone.Visible && world.GetState(eastObs, target) == Zone.Hidden, "layer.guardTargetZoneUnchanged");
        int recordsBeforeOutside = records.Count;
        long versionBeforeOutside = world.PublishedVersion;
        LayerDecision outside = world.UpdateLayerCoverage(target, east);
        Ok(outside.Status == LayerRouteStatus.Unchanged && outside.Route == DynamicRoute.Large && world.PublishedVersion == versionBeforeOutside + 1, "layer.guardOutsideApplies");
        Ok(CountRecords(records, westObs, world.PublishedVersion) == 1 && CountRecords(records, eastObs, world.PublishedVersion) == 1, "layer.guardOutsideNotifiesBoth");
        Ok(records.Count == recordsBeforeOutside + 2, "layer.guardOutsideTwoObservers");
    }

    private static void CallbackFallbackAndDisposeScenario(DeadlineProviderKind provider, string fault)
    {
        using (FaultWorld world = NewWorld(provider, DefaultOptions(), fault))
        {
            ObserverHandle obs = world.RegisterObserver(View(0, 0));
            EntityHandle entity = world.Create(551, new Position(4, 0, 4), Box(1));
            Ok(world.SetMotion(entity, Plan(1, 0, 200, 1)) == WriteStatus.Queued, "notify.fallbackSetupMotion");
            EntityAppointment appointmentBefore;
            Ok(world.TryGetAppointment(entity, out appointmentBefore), "notify.fallbackSetupAppointment");
            EntityHandle trigger = world.Create(552, new Position(44, 0, 44), Box(1));
            string providerBefore = world.ProviderId;
            DeadlineProviderKind kindBefore = world.ProviderKind;
            bool armed = false;
            bool fired = false;
            bool resultSet = false;
            DueFallbackResult insideResult = default;
            world.Changed += (observer, version, changes) =>
            {
                if (!armed)
                {
                    return;
                }
                armed = false;
                fired = true;
                insideResult = world.FallbackToReference();
                resultSet = true;
            };
            armed = true;
            long versionBefore = world.PublishedVersion;
            Ok(world.SetPosition(trigger, new Position(4, 0, 4)) == WriteStatus.Queued, "notify.fallbackTriggerQueued");
            Ok(fired && resultSet && insideResult.Status == FallbackStatus.Failed, "notify.fallbackRejectedInCallback");
            Ok(world.ProviderId == providerBefore && world.ProviderKind == kindBefore, "notify.fallbackProviderUnchanged");
            EntityAppointment appointmentAfter;
            Ok(world.TryGetAppointment(entity, out appointmentAfter) && appointmentAfter.DueTick == appointmentBefore.DueTick && appointmentAfter.MotionRevision == appointmentBefore.MotionRevision, "notify.fallbackAppointmentPreserved");
            Ok(world.PublishedVersion == versionBefore + 1, "notify.fallbackNoExtraVersion");
            DueFallbackResult outside = world.FallbackToReference();
            Ok(outside.Status == FallbackStatus.Rebuilt && world.ProviderKind == DeadlineProviderKind.Reference, "notify.fallbackOutsideRebuilt");
        }

        using (PublicAoiWorld raw = new PublicAoiWorld(new WorldSession(nextWorldId++, 1), provider, DefaultOptions()))
        {
            ObserverHandle obsA = raw.RegisterObserver(View(0, 0));
            ObserverHandle obsB = raw.RegisterObserver(View(0, 0));
            EntityHandle entity = raw.Create(561, new Position(44, 0, 44), Box(1));
            List<CallbackRecord> records = new();
            bool firstHandler = true;
            int secondCalls = 0;
            long seenVersion = -1;
            Zone seenZone = Zone.NotFound;
            raw.Changed += (observer, version, changes) =>
            {
                records.Add(new CallbackRecord(observer, version, changes.ToArray()));
                if (firstHandler)
                {
                    firstHandler = false;
                    raw.Dispose();
                }
            };
            raw.Changed += (observer, version, changes) =>
            {
                secondCalls++;
                seenVersion = version;
                seenZone = raw.GetState(observer, entity);
            };
            Ok(raw.SetPosition(entity, new Position(4, 0, 4)) == WriteStatus.Queued, "notify.disposeTriggerQueued");
            long version = raw.PublishedVersion;
            Ok(records.Count == 2 && CountRecords(records, obsA, version) == 1 && CountRecords(records, obsB, version) == 1, "notify.disposeDeferredOtherObserversDelivered");
            Ok(secondCalls == 2 && seenVersion == version && seenZone == Zone.Visible, "notify.disposeDeferredSubscriberSeesWorld");
            ExpectThrows<ObjectDisposedException>(() => raw.GetState(obsA, entity), "notify.disposeDeferredOnNextNonCallbackEntry");
            raw.Dispose();
        }
    }

    private static void StagedCreateCallbacksScenario(DeadlineProviderKind provider, string fault)
    {
        using (FaultWorld world = NewWorld(provider, DefaultOptions(), fault))
        {
            ObserverHandle obs = world.RegisterObserver(View(0, 0));
            EntityHandle trigger = world.Create(601, new Position(44, 0, 44), Box(1));
            List<CallbackRecord> records = new();
            world.Changed += (observer, version, changes) =>
            {
                records.Add(new CallbackRecord(observer, version, changes.ToArray()));
            };
            bool armed = false;
            bool fired = false;
            EntityHandle staged = default;
            WriteStatus insideWrite = WriteStatus.InvalidInput;
            bool insideLookup = false;
            Zone insideState = Zone.NotFound;
            EntityHandle insideLookupHandle = default;
            int denseBeforeStaged = -1;
            world.Changed += (observer, version, changes) =>
            {
                if (!armed)
                {
                    return;
                }
                armed = false;
                fired = true;
                denseBeforeStaged = world.Diagnostics.DenseRowCount;
                staged = world.Create(602, new Position(4, 0, 4), Box(1));
                insideWrite = world.SetPosition(staged, new Position(12, 0, 4));
                insideLookup = world.TryFindById(602, out insideLookupHandle);
                insideState = world.GetState(observer, staged);
            };
            armed = true;
            Ok(world.SetPosition(trigger, new Position(4, 0, 4)) == WriteStatus.Queued, "staged.triggerQueued");
            Ok(fired && staged != default, "staged.triggerAndHandle");
            Ok(insideWrite == WriteStatus.Queued, "staged.pendingHandleAcceptsQueuedWrite");
            Ok(!insideLookup && insideLookupHandle == default, "staged.notLookupBeforePublish");
            Ok(insideState == Zone.NotFound && denseBeforeStaged == 1, "staged.notVisibleAndNoDenseBeforePublish");
            EntityHandle outsideLookup;
            Ok(!world.TryFindById(602, out outsideLookup) && outsideLookup == default, "staged.notLookupOutsideCallback");
            Ok(world.GetState(obs, staged) == Zone.NotFound, "staged.notStateBeforeTick");
            ReadCount readCount;
            List<EntityHandle> cell0 = ReadCell(world, Key(IndexLayer.Coarse, 0, 0), out readCount);
            Ok(!ContainsHandle(cell0, staged), "staged.notInPublishedBucketBeforeTick");
            Ok(world.Diagnostics.DenseRowCount == 1, "staged.noDenseBeforeTick");
            long versionBeforeTick = world.PublishedVersion;
            int recordsBeforeTick = records.Count;
            TickStatus tickStatus = world.Tick(world.NowTick + 10);
            Ok(tickStatus == TickStatus.Published, "staged.tickPublished");
            Ok(world.PublishedVersion == versionBeforeTick + 2, "staged.createAndFollowupTwoVersions");
            EntityHandle foundAfterTick;
            Ok(world.TryFindById(602, out foundAfterTick) && foundAfterTick == staged, "staged.lookupAfterPublish");
            Ok(world.Diagnostics.DenseRowCount == 2 && world.Diagnostics.DenseRemapFailureCount == 0, "staged.denseAppended");
            HostEntitySnapshot snapshot;
            Ok(world.TryGetPublishedEntity(staged, out snapshot) && Math.Abs(snapshot.X - 12) < 1e-9, "staged.followupWriteApplied");
            Ok(world.GetState(obs, staged) == Zone.Hidden, "staged.finalZoneAfterMove");
            Ok(records.Count == recordsBeforeTick + 2, "staged.twoSequentialCallbacks");
            Ok(FindRecord(records, recordsBeforeTick, obs, versionBeforeTick + 1) != null && FindRecord(records, recordsBeforeTick, obs, versionBeforeTick + 2) != null, "staged.callbackVersionsSequential");
            Ok(world.Diagnostics.QueuedWriteCount == 0, "staged.queueDrained");
        }

        using (FaultWorld world = NewWorld(provider, DefaultOptions(), fault))
        {
            ObserverHandle obs = world.RegisterObserver(View(0, 0));
            EntityHandle trigger = world.Create(611, new Position(44, 0, 44), Box(1));
            bool armed = false;
            bool fired = false;
            EntityHandle staged = default;
            world.Changed += (observer, version, changes) =>
            {
                if (!armed)
                {
                    return;
                }
                armed = false;
                fired = true;
                staged = world.Create(612, new Position(4, 0, 4), Box(1));
                world.SetPosition(staged, new Position(12, 0, 4));
                world.AbortPending();
            };
            armed = true;
            Ok(world.SetPosition(trigger, new Position(4, 0, 4)) == WriteStatus.Queued, "staged.abortOuterQueued");
            long versionAfterOuter = world.PublishedVersion;
            Ok(fired && staged != default, "staged.abortStagedHandle");
            EntityHandle foundBefore;
            Ok(!world.TryFindById(612, out foundBefore) && foundBefore == default, "staged.abortNotLookup");
            Ok(world.SetPosition(staged, new Position(4, 0, 4)) == WriteStatus.InvalidHandle, "staged.abortHandleDeadWrite");
            Ok(world.GetState(obs, staged) == Zone.NotFound, "staged.abortStateNotFound");
            TickStatus abortTick = world.Tick(world.NowTick + 10);
            Ok(abortTick == TickStatus.Unchanged, "staged.abortTickUnchanged");
            EntityHandle foundAfter;
            Ok(!world.TryFindById(612, out foundAfter) && foundAfter == default, "staged.abortNeverPublished");
            Ok(world.Diagnostics.DenseRowCount == 1, "staged.abortNoDenseAppend");
            Ok(world.GetState(obs, staged) == Zone.NotFound, "staged.abortStillNotFound");
            Ok(world.PublishedVersion == versionAfterOuter, "staged.abortTickNoVersion");
        }

        using (FaultWorld world = NewWorld(provider, DefaultOptions(), fault))
        {
            ObserverHandle obs = world.RegisterObserver(View(0, 0));
            EntityHandle trigger = world.Create(621, new Position(44, 0, 44), Box(1));
            List<CallbackRecord> records = new();
            world.Changed += (observer, version, changes) =>
            {
                records.Add(new CallbackRecord(observer, version, changes.ToArray()));
            };
            bool armed = false;
            EntityHandle first = default;
            EntityHandle second = default;
            EntityHandle duplicate = default;
            world.Changed += (observer, version, changes) =>
            {
                if (!armed)
                {
                    return;
                }
                armed = false;
                first = world.Create(622, new Position(4, 0, 4), Box(1));
                second = world.Create(623, new Position(4, 0, 5), Box(1));
                duplicate = world.Create(622, new Position(6, 0, 6), Box(1));
            };
            armed = true;
            Ok(world.SetPosition(trigger, new Position(4, 0, 4)) == WriteStatus.Queued, "staged.multipleOuterQueued");
            Ok(first != default && second != default && first != second && duplicate == default, "staged.multipleCreatedHandles");
            long versionBeforeTick = world.PublishedVersion;
            int recordsBeforeTick = records.Count;
            TickStatus status = world.Tick(world.NowTick + 10);
            Ok(status == TickStatus.Published, "staged.multipleTickPublished");
            Ok(world.PublishedVersion == versionBeforeTick + 1, "staged.multipleCreatesOneVersion");
            Ok(world.Diagnostics.DenseRowCount == 3 && world.Diagnostics.DenseRemapFailureCount == 0, "staged.multipleDenseRows");
            EntityHandle foundFirst;
            EntityHandle foundSecond;
            Ok(world.TryFindById(622, out foundFirst) && foundFirst == first && world.TryFindById(623, out foundSecond) && foundSecond == second, "staged.multipleLookupAfterPublish");
            Ok(world.GetState(obs, first) == Zone.Visible && world.GetState(obs, second) == Zone.Visible, "staged.multipleVisible");
            CallbackRecord batch = FindRecord(records, recordsBeforeTick, obs, world.PublishedVersion);
            Ok(batch != null && batch.Changes.Length == 2, "staged.multipleCreateAggregatedBatch");
            Ok(CountRecords(records, obs, world.PublishedVersion) == 1, "staged.multipleOneCallback");
        }

        using (FaultWorld world = NewWorld(provider, DefaultOptions(), fault))
        {
            ObserverHandle obs = world.RegisterObserver(View(0, 0));
            EntityHandle entity = world.Create(631, new Position(4, 0, 4), Box(1));
            List<CallbackRecord> records = new();
            bool armed = false;
            world.Changed += (observer, version, changes) =>
            {
                records.Add(new CallbackRecord(observer, version, changes.ToArray()));
                if (!armed)
                {
                    return;
                }
                armed = false;
                world.SetPosition(entity, new Position(4, 0, 4));
                world.SetPosition(entity, new Position(12, 0, 4));
            };
            armed = true;
            long versionBeforeOuter = world.PublishedVersion;
            Ok(world.SetPosition(entity, new Position(12, 0, 4)) == WriteStatus.Queued, "queued.multiOuterMoveQueued");
            long versionAfterOuter = world.PublishedVersion;
            Ok(versionAfterOuter == versionBeforeOuter + 1, "queued.multiOuterOneVersion");
            Ok(world.Diagnostics.QueuedWriteCount == 2, "queued.multiTwoQueued");
            int recordsBeforeTick = records.Count;
            TickStatus status = world.Tick(world.NowTick + 10);
            Ok(status == TickStatus.Published, "queued.multiTickPublished");
            Ok(world.PublishedVersion == versionAfterOuter + 2, "queued.multiSameTickTwoVersions");
            Ok(records.Count == recordsBeforeTick + 2, "queued.multiTwoSequentialCallbacks");
            Ok(FindRecord(records, recordsBeforeTick, obs, versionAfterOuter + 1) != null && FindRecord(records, recordsBeforeTick, obs, versionAfterOuter + 2) != null, "queued.multiVersionCallbacksSequential");
            Ok(world.GetState(obs, entity) == Zone.Hidden, "queued.multiFinalStateLastWrite");
            Ok(world.Diagnostics.QueuedWriteCount == 0, "queued.multiQueueDrained");
        }
    }
}
