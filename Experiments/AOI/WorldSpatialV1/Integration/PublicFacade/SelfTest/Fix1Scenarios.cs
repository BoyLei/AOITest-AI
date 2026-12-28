using System;
using System.Collections.Generic;
using WorldSpatial.V1.Contracts;
using WorldSpatial.V1.Deadline;
using WorldSpatial.V1.Deadline.EntityDue;
using WorldSpatial.V1.Integration.Deadline;
using WorldSpatial.V1.Integration.PublicFacade;
using WorldSpatial.V1.Membership.LayerRouter;
using WorldSpatial.V1.Ports;
using WorldSpatial.V1.Prediction.Safety;
using WorldSpatial.V1.Publication;

namespace A24SelfTest;

/// <summary>A24 fix1 自测场景：P1-1 回调内分层写延迟、回退/释放保护、暂存创建与单 Tick 单版本核对。</summary>
internal static partial class Program
{
    /// <summary>区分受理时的单条命令拒绝、整批撤销和空帧；业务侧创建只作为 AOI 注册输入。</summary>
    private static void FailureBoundaryScenario(DeadlineProviderKind provider, string fault)
    {
        using FaultWorld world = NewWorld(provider, DefaultOptions(), fault);
        EntityHandle subject = world.Create(7400, new Position(4, 0, 4), Box(1));
        ObserverHandle observer = world.RegisterObserver(View(0, 0));
        Ok(world.Tick(0) == TickStatus.Published, "failure.baselinePublished");
        int notifications = 0;
        world.Changed += (who, version, changes) =>
        {
            notifications++;
        };
        long before = world.PublishedVersion;
        Ok(world.SetPosition(subject, new Position(12, 0, 4)) == WriteStatus.Queued, "failure.validAccepted");
        Ok(world.SetPosition(subject, new Position(double.NaN, 0, 4)) == WriteStatus.InvalidInput, "failure.invalidPositionRejected");
        Ok(world.PendingStagedCount == 1 && world.GetState(observer, subject) == Zone.Visible, "failure.rejectedCommandLeavesValidPending");
        Ok(world.Tick(0) == TickStatus.Unchanged && world.Tick(-1) == TickStatus.Backwards, "failure.sameAndPastDoNotFlush");
        Ok(world.NowTick == 0 && world.PublishedVersion == before && notifications == 0 && world.PendingStagedCount == 1, "failure.invalidTickHasNoSideEffects");
        Ok(world.Tick(1) == TickStatus.Published && world.PublishedVersion == before + 1, "failure.validSurvivorPublishedOnce");
        Ok(world.GetState(observer, subject) == Zone.Hidden && notifications == 1, "failure.validSurvivorOnlyNotification");
        Ok(world.TryGetPublishedEntity(subject, out HostEntitySnapshot snapshot) && snapshot.X == 12, "failure.validSurvivorOnlyPose");

        EntityHandle canceled = world.Create(7401, new Position(4, 0, 4), Box(1));
        Ok(canceled != default && world.StageSetPosition(canceled, new Position(20, 0, 4)) == WriteStatus.Queued, "failure.pendingRegistrationWritable");
        Ok(world.StageSetPosition(subject, new Position(4, 0, 4)) == WriteStatus.Queued, "failure.otherValidStaged");
        world.AbortPending();
        Ok(world.NowTick == 1 && world.PublishedVersion == before + 1 && notifications == 1, "failure.abortTimeVersionAndNotificationsUnchanged");
        Ok(world.Tick(2) == TickStatus.Unchanged && world.PendingStagedCount == 0, "failure.emptyTickAfterAbort");
        Ok(!world.TryFindById(7401, out _) && world.GetState(observer, canceled) == Zone.NotFound, "failure.abortNeverPublishes");
        EntityHandle later = world.Create(7401, new Position(4, 0, 4), Box(1));
        Ok(later != default && later != canceled && world.SetPosition(canceled, new Position(20, 0, 4)) == WriteStatus.InvalidHandle, "failure.abortedHandleNeverAliasesReusedId");
        Ok(world.Tick(3) == TickStatus.Published && world.GetState(observer, later) == Zone.Visible, "failure.reusedIdPublishesNewHandle");
        Ok(world.GetState(observer, subject) == Zone.Hidden && world.GetState(observer, canceled) == Zone.NotFound, "failure.noLeakedAbortedWrites");
    }

    /// <summary>在旧票到点的同一个合法 Tick 替换运动计划，旧修订不能被当作有效到期处理。</summary>
    private static void SameTickInputBeforeDueScenario(DeadlineProviderKind provider)
    {
        using FaultWorld world = NewWorld(provider, DefaultOptions(), "none");
        EntityHandle entity = world.Create(7410, new Position(7.1, 0, 4), Box(1));
        Ok(world.SetMotion(entity, Plan(5, 0, 200, 1)) == WriteStatus.Queued, "dueOrder.stageInitial");
        Ok(world.Tick(0) == TickStatus.Published && world.TryGetAppointment(entity, out EntityAppointment ticket) && ticket.DueTick == 80 && ticket.MotionRevision == 1, "dueOrder.realOldDeadline");
        Ok(world.Tick(79) == TickStatus.Unchanged && world.ProcessedDueCount == 0, "dueOrder.notEarly");
        long before = world.PublishedVersion;
        Ok(world.SetMotion(entity, Plan(-1, 0, 400, 2)) == WriteStatus.Queued, "dueOrder.replaceAtOldDeadline");
        Ok(world.TryGetAppointment(entity, out EntityAppointment old) && old.MotionRevision == 1 && world.PublishedVersion == before, "dueOrder.oldStateBeforeTick");
        Ok(world.Tick(80) == TickStatus.Published && world.PublishedVersion == before + 1, "dueOrder.onePublish");
        Ok(world.ProcessedDueCount == 0, "dueOrder.staleTicketDidNotExecute");
        Ok(world.TryGetCertificate(entity, out SafetyCertificate next) && next.Plan.Revision == 2, "dueOrder.newPlanSurvives");
        Ok(world.TryGetAppointment(entity, out EntityAppointment renewed) && renewed.MotionRevision == 2 && renewed.DueTick > 80, "dueOrder.onlyNewFutureTicket");
    }

    private static void CallbackLayerGuardScenario(DeadlineProviderKind provider, string fault)
    {
        using FaultWorld world = NewWorld(provider, LayerOptions(0, 0, 1), fault);
        EntityHandle target = world.Create(541, new Position(4, 0, 4), Box(1));
        BakedCell[] west = new[] { BC(-2, 0), BC(-1, 0) };
        BakedCell[] east = new[] { BC(0, 0), BC(1, 0) };
        LayerDecision initial = world.UpdateLayerCoverage(target, west);
        Ok(initial.Status == LayerRouteStatus.Unchanged && initial.Route == DynamicRoute.None, "layer.guardInitialCoverage");
        ObserverHandle westObs = world.RegisterObserver(new ViewSpec(Rect(-2, 0), Rect(-1, 0)));
        ObserverHandle eastObs = world.RegisterObserver(new ViewSpec(Rect(0, 0), Rect(1, 0)));
        world.Tick(0);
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
        world.Tick(1);
        long versionBeforeTrigger = world.PublishedVersion;
        int recordsBeforeTrigger = records.Count;
        armed = true;
        Ok(world.SetPosition(guardTrigger, new Position(4, 0, 4)) == WriteStatus.Queued, "layer.guardTriggerQueued");
        world.Tick(2);
        Ok(fired, "layer.guardCallbackFired");
        Ok(insideDecisionSet && insideDecision.Status == LayerRouteStatus.Unchanged && insideDecision.Route == DynamicRoute.Large, "notify.layerCallbackDeferredRoute");
        Ok(routeBefore == DynamicRoute.Large && routeAfter == DynamicRoute.Large, "layer.guardRouteUnchangedInCallback");
        Ok(versionDuring == world.PublishedVersion && world.PublishedVersion == versionBeforeTrigger + 1, "layer.guardSingleOuterVersion");
        Ok(insideStageStatus == WriteStatus.Queued && insideCommitResult.Status == HostBatchStatus.Unchanged && insideCommitResult.PublishedVersion == world.PublishedVersion, "layer.guardCallbackStageAcceptedCommitDoesNotPublish");
        Ok(records.Count == recordsBeforeTrigger + 1 && CountRecords(records, eastObs, world.PublishedVersion) == 1, "layer.guardNoNestedCallback");
        Ok(world.GetState(westObs, target) == Zone.Visible && world.GetState(eastObs, target) == Zone.Hidden, "layer.guardTargetZoneUnchanged");
        int recordsBeforeOutside = records.Count;
        long versionBeforeOutside = world.PublishedVersion;
        Ok(world.PendingStagedCount == 2, "layer.callbackQueuedForNextTick");
        world.Tick(3);
        Ok(world.PendingStagedCount == 0 && world.PublishedVersion == versionBeforeOutside + 1, "layer.callbackChangesPublishOnceOnNextTick");
        Ok(world.GetState(westObs, target) == Zone.Hidden && world.GetState(eastObs, target) == Zone.Visible, "layer.callbackActualNewCoverage");
        Ok(records.Count == recordsBeforeOutside + 2, "layer.callbackNextTickNotifiesBoth");
        recordsBeforeOutside = records.Count;
        versionBeforeOutside = world.PublishedVersion;
        LayerDecision outside = world.UpdateLayerCoverage(target, west);
        Ok(world.GetState(eastObs, target) == Zone.Visible && records.Count == recordsBeforeOutside, "layer.nonCallbackWritesDeferredToo");
        world.Tick(4);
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
            world.Tick(0);
            EntityAppointment appointmentBefore;
            Ok(world.TryGetAppointment(entity, out appointmentBefore) &&
                appointmentBefore.HasProviderTicket &&
                appointmentBefore.Entity == entity &&
                appointmentBefore.MotionRevision == 1 &&
                appointmentBefore.AppointmentRevision > 0 &&
                appointmentBefore.DueTick == 200, "notify.fallbackSetupAppointment");
            EntityHandle trigger = world.Create(552, new Position(44, 0, 44), Box(1));
            world.Tick(1);
            string providerBefore = world.ProviderId;
            DeadlineProviderKind kindBefore = world.ProviderKind;
            bool armed = false;
            bool fired = false;
            TickStatus nestedStatus = TickStatus.Unchanged;
            long nowDuringCallback = -1;
            long versionDuringCallback = -1;
            world.Changed += (observer, version, changes) =>
            {
                if (!armed)
                {
                    return;
                }
                armed = false;
                fired = true;
                nestedStatus = world.Tick(world.NowTick + 10);
                nowDuringCallback = world.NowTick;
                versionDuringCallback = world.PublishedVersion;
            };
            armed = true;
            long versionBefore = world.PublishedVersion;
            long nowBefore = world.NowTick;
            Ok(world.SetPosition(trigger, new Position(4, 0, 4)) == WriteStatus.Queued, "notify.fallbackTriggerQueued");
            world.Tick(2);
            Ok(fired && nestedStatus == TickStatus.Reentrant, "continuity.callbackNestedTickReentrant");
            Ok(nowBefore == 1 && nowDuringCallback == 2 && versionDuringCallback == versionBefore + 1 && world.NowTick == 2, "continuity.callbackClockAndVersionUnchanged");
            Ok(world.ProviderId == providerBefore && world.ProviderKind == kindBefore, "notify.fallbackProviderUnchanged");
            EntityAppointment appointmentAfter;
            Ok(world.TryGetAppointment(entity, out appointmentAfter) && appointmentAfter == appointmentBefore, "notify.fallbackAppointmentPreserved");
            Ok(world.PublishedVersion == versionBefore + 1, "notify.fallbackNoExtraVersion");
            Ok(world.SetMotion(entity, Plan(1, 0, 200, 2)) == WriteStatus.Queued, "continuity.rearmSameSpeedRev2Queued");
            EntityAppointment oldTicketBeforeTick;
            Ok(world.TryGetAppointment(entity, out oldTicketBeforeTick) && oldTicketBeforeTick == appointmentBefore, "continuity.rearmOldTicketUnchangedBeforeTick");
            TickStatus rearmTick = world.Tick(world.NowTick + 1);
            EntityAppointment appointmentRearmed;
            Ok(rearmTick == TickStatus.Published && world.TryGetAppointment(entity, out appointmentRearmed) &&
                appointmentRearmed.HasProviderTicket &&
                appointmentRearmed.Entity == entity &&
                appointmentRearmed.MotionRevision == 2 &&
                appointmentRearmed.AppointmentRevision > appointmentBefore.AppointmentRevision &&
                appointmentRearmed.DueTick == 200 &&
                appointmentRearmed.Ticket != appointmentBefore.Ticket, "continuity.rearmNextTickNewRealTicket");
            Ok(world.ProviderKind == DeadlineProviderKind.FishMMO && world.ProviderKind == kindBefore && world.ProviderId == providerBefore, "continuity.rearmFishRemainsSelected");
        }

        using (PublicAoiWorld raw = new PublicAoiWorld(new WorldSession(nextWorldId++, 1), provider, DefaultOptions()))
        {
            ObserverHandle obsA = raw.RegisterObserver(View(0, 0));
            ObserverHandle obsB = raw.RegisterObserver(View(0, 0));
            EntityHandle entity = raw.Create(561, new Position(44, 0, 44), Box(1));
            raw.Tick(0);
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
            raw.Tick(1);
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
            world.Tick(0);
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
            world.Tick(1);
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
            Ok(world.PublishedVersion == versionBeforeTick + 1, "staged.createAndFollowupOneVersion");
            EntityHandle foundAfterTick;
            Ok(world.TryFindById(602, out foundAfterTick) && foundAfterTick == staged, "staged.lookupAfterPublish");
            Ok(world.Diagnostics.DenseRowCount == 2 && world.Diagnostics.DenseRemapFailureCount == 0, "staged.denseAppended");
            HostEntitySnapshot snapshot;
            Ok(world.TryGetPublishedEntity(staged, out snapshot) && Math.Abs(snapshot.X - 12) < 1e-9, "staged.followupWriteApplied");
            Ok(world.GetState(obs, staged) == Zone.Hidden, "staged.finalZoneAfterMove");
            Ok(records.Count == recordsBeforeTick, "staged.hiddenFinalCreateNoTransientVisible");
            Ok(CountRecords(records, obs, versionBeforeTick + 1) == 0 && CountRecords(records, obs, versionBeforeTick + 2) == 0, "staged.noIntermediateOrPhantomObserverVersion");
            Ok(world.Diagnostics.QueuedWriteCount == 0, "staged.queueDrained");
        }

        using (FaultWorld world = NewWorld(provider, DefaultOptions(), fault))
        {
            ObserverHandle obs = world.RegisterObserver(View(0, 0));
            EntityHandle trigger = world.Create(611, new Position(44, 0, 44), Box(1));
            world.Tick(0);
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
            world.Tick(1);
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
            world.Tick(0);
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
            world.Tick(1);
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
            world.Tick(0);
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
            world.Tick(1);
            long versionAfterOuter = world.PublishedVersion;
            Ok(versionAfterOuter == versionBeforeOuter + 1, "queued.multiOuterOneVersion");
            Ok(world.Diagnostics.QueuedWriteCount == 2, "queued.multiTwoQueued");
            int recordsBeforeTick = records.Count;
            TickStatus status = world.Tick(world.NowTick + 10);
            Ok(status == TickStatus.Published, "queued.multiTickPublished");
            Ok(world.PublishedVersion == versionAfterOuter + 1, "queued.multiSameTickOneVersion");
            Ok(records.Count == recordsBeforeTick, "queued.multiNoTransientZoneEvents");
            Ok(CountRecords(records, obs, versionAfterOuter + 1) == 0 && CountRecords(records, obs, versionAfterOuter + 2) == 0, "queued.multiNoIntermediateCallbacks");
            Ok(world.GetState(obs, entity) == Zone.Hidden, "queued.multiFinalStateLastWrite");
            Ok(world.Diagnostics.QueuedWriteCount == 0, "queued.multiQueueDrained");
        }
    }
}
