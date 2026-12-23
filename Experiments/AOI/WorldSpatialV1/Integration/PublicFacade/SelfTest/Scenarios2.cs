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
using WorldSpatial.V1.Precision;

namespace A24SelfTest;

/// <summary>A24 作者自测场景（第二组）：净批通知与重入、显式 Tick 两 provider、A07 Large 回归与 A16 精判对齐。</summary>
internal static partial class Program
{
    private static bool CoverageContains(PrecisionCoverage coverage, CellKey cell)
    {
        for (int i = 0; i < coverage.CellCount; i++)
        {
            if (coverage.Cells[i] == cell)
            {
                return true;
            }
        }
        return false;
    }

    private static void NotifyScenario(DeadlineProviderKind provider, string fault)
    {
        using (FaultWorld world = NewWorld(provider, DefaultOptions(), fault))
        {
            ObserverHandle obsA = world.RegisterObserver(View(0, 0));
            ObserverHandle obsB = world.RegisterObserver(View(1, 0));
            List<CallbackRecord> records = new();
            int consistencyFailures = 0;
            world.Changed += (observer, version, changes) =>
            {
                ZoneChange[] copy = changes.ToArray();
                records.Add(new CallbackRecord(observer, version, copy));
                if (world.PublishedVersion != version)
                {
                    consistencyFailures++;
                }
                for (int i = 0; i < copy.Length; i++)
                {
                    if (world.GetState(observer, copy[i].Entity) != copy[i].New)
                    {
                        consistencyFailures++;
                    }
                }
            };
            EntityHandle e1 = world.Create(301, new Position(4, 0, 4), Box(1));
            long versionA = world.PublishedVersion;
            Ok(records.Count == 1, "notify.singleCallback");
            Ok(records[0].Observer == obsA && records[0].Version == versionA, "notify.singleObserverVersion");
            Ok(records[0].Changes.Length == 1 && records[0].Changes[0].Entity == e1 && records[0].Changes[0].Old == Zone.Hidden && records[0].Changes[0].New == Zone.Visible, "notify.singleNetChangeDelivered");
            Ok(consistencyFailures == 0, "notify.callbackSameCommittedVersion");

            int recordsBeforeB = records.Count;
            Ok(world.SetPosition(e1, new Position(12, 0, 4)) == WriteStatus.Queued, "notify.moveQueued");
            long versionB = world.PublishedVersion;
            Ok(versionB > versionA, "notify.movePublished");
            Ok(consistencyFailures == 0, "notify.callbackSameCommittedVersion");
            Ok(CountRecords(records, obsA, versionB) == 1 && CountRecords(records, obsB, versionB) == 1, "notify.oneBatchPerChangedObserver");
            CallbackRecord recA = FindRecord(records, recordsBeforeB, obsA, versionB);
            CallbackRecord recB = FindRecord(records, recordsBeforeB, obsB, versionB);
            Ok(recA != null && recA.Changes.Length == 1 && recA.Changes[0].Old == Zone.Visible && recA.Changes[0].New == Zone.Hidden, "notify.obsANetMove");
            Ok(recB != null && recB.Changes.Length == 1 && recB.Changes[0].Old == Zone.Hidden && recB.Changes[0].New == Zone.Visible, "notify.obsBNetMove");

            int recordsBeforeSame = records.Count;
            long versionBeforeSame = world.PublishedVersion;
            Ok(world.SetPosition(e1, new Position(12.5, 0, 4)) == WriteStatus.Queued, "notify.sameCellQueued");
            Ok(world.PublishedVersion == versionBeforeSame && records.Count == recordsBeforeSame, "notify.sameCellNoNotification");

            EntityHandle e2 = world.Create(302, new Position(4, 0, 5), Box(1));
            long versionCreateE2 = world.PublishedVersion;
            Ok(CountRecords(records, obsA, versionCreateE2) == 1 && CountRecords(records, obsB, versionCreateE2) == 0, "notify.createAffectsOnlyRelevantObserver");

            int recordsBeforeBatch = records.Count;
            long versionBeforeBatch = world.PublishedVersion;
            Ok(world.StageSetPosition(e1, new Position(4, 0, 4)) == WriteStatus.Queued, "notify.batchStageE1");
            Ok(world.StageSetPosition(e2, new Position(12, 0, 6)) == WriteStatus.Queued, "notify.batchStageE2");
            HostBatchCommitResult batchResult = world.CommitPending();
            long versionBatch = world.PublishedVersion;
            Ok(batchResult.Status == HostBatchStatus.Committed && versionBatch == versionBeforeBatch + 1, "notify.batchSingleVersion");
            Ok(CountRecords(records, obsA, versionBatch) == 1 && CountRecords(records, obsB, versionBatch) == 1, "notify.batchOneCallbackPerObserver");
            CallbackRecord batchA = FindRecord(records, recordsBeforeBatch, obsA, versionBatch);
            CallbackRecord batchB = FindRecord(records, recordsBeforeBatch, obsB, versionBatch);
            Ok(batchA != null && batchA.Changes.Length == 2, "notify.batchObsATwoChangesOneCallback");
            Ok(batchB != null && batchB.Changes.Length == 2, "notify.batchObsBTwoChangesOneCallback");
            Ok(consistencyFailures == 0, "notify.batchCallbackConsistent");
            Ok(records[0].Changes.Length == 1 && records[0].Changes[0].Entity == e1 && records[0].Changes[0].Old == Zone.Hidden && records[0].Changes[0].New == Zone.Visible, "notify.copiedChangesStable");
            Ok(world.Diagnostics.ActiveCallbackLeaseCount == 0, "notify.leaseReleased");
            Ok(world.Diagnostics.CallbackBatchCount >= 5, "notify.callbackBatchCounter");

            long versionBeforeAbort = world.PublishedVersion;
            Ok(world.StageSetPosition(e1, new Position(20, 0, 4)) == WriteStatus.Queued, "notify.stageBeforeAbort");
            Ok(world.PendingStagedCount == 1, "notify.pendingStagedOne");
            world.AbortPending();
            Ok(world.PendingStagedCount == 0 && world.PublishedVersion == versionBeforeAbort, "notify.abortDropsPendingNoVersion");
            HostBatchCommitResult afterAbort = world.CommitPending();
            Ok(afterAbort.Status == HostBatchStatus.Unchanged && world.PublishedVersion == versionBeforeAbort, "notify.commitAfterAbortUnchanged");
            HostEntitySnapshot e1Snap;
            Ok(world.TryGetPublishedEntity(e1, out e1Snap) && Math.Abs(e1Snap.X - 4) < 1e-9, "notify.abortStateUnchanged");
        }

        using (PublicAoiWorld raw = new PublicAoiWorld(new WorldSession(nextWorldId++, 1), provider, DefaultOptions()))
        {
            ObserverHandle obsA = raw.RegisterObserver(View(0, 0));
            ObserverHandle obsB = raw.RegisterObserver(View(1, 0));
            List<CallbackRecord> rawRecords = new();
            raw.Changed += (observer, version, changes) =>
            {
                rawRecords.Add(new CallbackRecord(observer, version, changes.ToArray()));
                if (observer == obsA)
                {
                    throw new InvalidOperationException("first observer callback failure");
                }
            };
            raw.Changed += (observer, version, changes) =>
            {
                rawRecords.Add(new CallbackRecord(observer, version, changes.ToArray()));
            };
            EntityHandle entity = raw.Create(401, new Position(4, 0, 4), Box(1));
            Ok(rawRecords.Count == 2, "notify.exceptionOtherSubscriberStillDelivered");
            Ok(raw.CallbackFailures.Count == 1 && raw.CallbackFailures[0].Observer == obsA, "notify.exceptionRecorded");
            long versionAfterFail = raw.PublishedVersion;
            rawRecords.Clear();
            Ok(raw.SetPosition(entity, new Position(12, 0, 4)) == WriteStatus.Queued, "notify.afterFailureMoveQueued");
            Ok(raw.PublishedVersion > versionAfterFail, "notify.afterFailureVersionContinues");
            Ok(rawRecords.Count == 4, "notify.afterFailureAllDelivered");
            Ok(raw.CallbackFailures.Count == 2, "notify.afterFailureSecondRecorded");
            Ok(raw.GetState(obsB, entity) == Zone.Visible, "notify.afterFailureStateConsistent");
        }

        using (FaultWorld world = NewWorld(provider, DefaultOptions(), fault))
        {
            ObserverHandle obs = world.RegisterObserver(View(0, 0));
            EntityHandle e = world.Create(501, new Position(4, 0, 4), Box(1));
            bool armed = false;
            bool fired = false;
            WriteStatus insideWrite = WriteStatus.InvalidInput;
            Zone zoneDuring = Zone.NotFound;
            TickStatus nested = TickStatus.Unchanged;
            long versionDuring = -1;
            world.Changed += (observer, version, changes) =>
            {
                if (!armed)
                {
                    return;
                }
                armed = false;
                fired = true;
                insideWrite = world.SetPosition(e, new Position(4, 0, 4));
                zoneDuring = world.GetState(observer, e);
                nested = world.Tick(world.NowTick + 10);
                versionDuring = world.PublishedVersion;
            };
            armed = true;
            Ok(world.SetPosition(e, new Position(12, 0, 4)) == WriteStatus.Queued, "notify.reentrantOuterQueued");
            long outerVersion = world.PublishedVersion;
            Ok(fired, "notify.reentrantCallbackRan");
            Ok(insideWrite == WriteStatus.Queued, "notify.reentrantWriteReturnsQueued");
            Ok(versionDuring == outerVersion, "notify.reentrantVersionDuringCallback");
            Ok(zoneDuring == Zone.Hidden, "notify.duringCallbackOldState");
            Ok(nested == TickStatus.Reentrant, "notify.nestedTickReentrant");
            Ok(world.PublishedVersion == outerVersion, "notify.reentrantNoImmediatePublish");
            Ok(world.Diagnostics.QueuedWriteCount == 1, "notify.reentrantQueuedOne");
            Ok(world.GetState(obs, e) == Zone.Hidden, "notify.reentrantStateUnchangedUntilTick");
            TickStatus tickStatus = world.Tick(world.NowTick + 10);
            Ok(tickStatus == TickStatus.Published && world.PublishedVersion > outerVersion, "notify.reentrantNextTickApplies");
            Ok(world.GetState(obs, e) == Zone.Visible, "notify.reentrantQueuedApplied");
            HostEntitySnapshot snap;
            Ok(world.TryGetPublishedEntity(e, out snap) && Math.Abs(snap.X - 4) < 1e-9, "notify.reentrantPositionApplied");
            Ok(world.Diagnostics.QueuedWriteCount == 0, "notify.reentrantQueueDrained");
        }

        using (FaultWorld world = NewWorld(provider, DefaultOptions(), fault))
        {
            ObserverHandle obs = world.RegisterObserver(View(0, 0));
            EntityHandle e = world.Create(502, new Position(12, 0, 4), Box(1));
            bool armed = false;
            bool fired = false;
            WriteStatus insideWrite = WriteStatus.InvalidInput;
            world.Changed += (observer, version, changes) =>
            {
                if (!armed)
                {
                    return;
                }
                armed = false;
                fired = true;
                if (changes.Length == 1 && changes[0].New == Zone.Visible)
                {
                    insideWrite = world.SetPosition(e, new Position(20, 0, 4));
                    world.AbortPending();
                }
            };
            armed = true;
            Ok(world.SetPosition(e, new Position(4, 0, 4)) == WriteStatus.Queued, "notify.abortOuterMoveQueued");
            long outerVersion = world.PublishedVersion;
            Ok(fired && insideWrite == WriteStatus.Queued, "notify.abortInsideQueuedThenAborted");
            world.Tick(world.NowTick + 10);
            HostEntitySnapshot snap;
            Zone zoneAfter = world.GetState(obs, e);
            bool stateOk = zoneAfter == Zone.Visible && world.TryGetPublishedEntity(e, out snap) && Math.Abs(snap.X - 4) < 1e-9 && world.PublishedVersion == outerVersion;
            Ok(stateOk, "notify.abortedQueuedNotApplied");
        }
    }

    private static void TickProviderScenario(DeadlineProviderKind provider, string fault)
    {
        using FaultWorld world = NewWorld(provider, DefaultOptions(), fault);
        Ok(world.ProviderKind == provider, "tick.providerKindExplicit");
        Ok(world.ProviderId == DeadlineProviders.GetProviderId(provider), "tick.providerIdExplicit");
        ObserverHandle west = world.RegisterObserver(View(0, 0));
        ObserverHandle east = world.RegisterObserver(View(1, 0));
        EntityHandle e = world.Create(601, new Position(7.1, 0, 4), Box(1));
        Ok(world.GetState(west, e) == Zone.Visible && world.GetState(east, e) == Zone.Hidden, "tick.baselineZones");
        Ok(world.SetMotion(e, Plan(5, 0, 200, 1)) == WriteStatus.Queued, "tick.setMotionQueued");
        EntityAppointment appt1;
        SafetyCertificate cert1;
        Ok(world.TryGetAppointment(e, out appt1) && appt1.DueTick == 80 && appt1.MotionRevision == 1, "tick.appointmentDue80");
        Ok(world.TryGetCertificate(e, out cert1) && cert1.ExpiresTick == 80, "tick.certificateDue80");
        Ok(world.Tick(79) == TickStatus.Unchanged && world.NowTick == 79, "tick.advanceEmptyFrameNoPublish");
        Ok(world.ProcessedDueCount == 0, "tick.noEarlyDue");
        Ok(world.Tick(79) == TickStatus.Unchanged && world.ProcessedDueCount == 0, "tick.repeatSameTickNoReprocess");
        long versionAt79 = world.PublishedVersion;
        Ok(world.Tick(78) == TickStatus.Backwards && world.NowTick == 79 && world.PublishedVersion == versionAt79, "tick.backwardsRejectedNoSideEffect");
        long rechecksBefore = world.RecheckCount;
        TickStatus expireStatus = world.Tick(80);
        Ok(world.ProcessedDueCount == 1, "tick.dueProcessedOnce");
        Ok(world.RecheckCount > rechecksBefore, "tick.dueConservativelyRechecked");
        Ok(world.NowTick == 80, "tick.advancedToDue");
        Ok(expireStatus == TickStatus.Unchanged || expireStatus == TickStatus.Published, "tick.dueStatusValid");
        Ok(world.Tick(80) == TickStatus.Unchanged && world.ProcessedDueCount == 1, "tick.repeatDueNotRedelivered");
        Ok(world.Tick(79) == TickStatus.Backwards, "tick.backwardsAfterDue");
        Ok(world.GetState(west, e) == Zone.Visible && world.GetState(east, e) == Zone.Hidden, "tick.zonesStableWithoutPositionWrite");
        ReadCount readCount;
        List<EntityHandle> cellMembers = ReadCell(world, Key(IndexLayer.Coarse, 0, 0), out readCount);
        Ok(ContainsHandle(cellMembers, e), "tick.publishedBucketConsistent");

        long versionBeforeAbort = world.PublishedVersion;
        HostEntitySnapshot snapBefore;
        Ok(world.TryGetPublishedEntity(e, out snapBefore), "tick.snapshotBeforeAbort");
        Ok(world.StageSetPosition(e, new Position(4, 0, 4)) == WriteStatus.Queued, "tick.stagePosition");
        world.AbortPending();
        Ok(world.PendingStagedCount == 0 && world.PublishedVersion == versionBeforeAbort, "tick.abortNoVersionSideEffect");
        HostEntitySnapshot snapAfter;
        Ok(world.TryGetPublishedEntity(e, out snapAfter) && snapAfter.X == snapBefore.X, "tick.abortStateUnchanged");

        if (provider == DeadlineProviderKind.FishMMO)
        {
            DueFallbackResult fallback = world.FallbackToReference();
            Ok(fallback.Status == FallbackStatus.Rebuilt && fallback.ProviderId == DeadlineProviders.ReferenceProviderId, "tick.explicitFallbackRebuilt");
            Ok(world.ProviderKind == DeadlineProviderKind.Reference && world.ProviderId == DeadlineProviders.ReferenceProviderId, "tick.fallbackProviderSwitched");
        }

        using (FaultWorld strict = NewWorld(provider, StrictOptions(120, 300, 500), fault))
        {
            EntityHandle strictEntity = strict.Create(611, new Position(4, 0, 4), Box(1));
            Ok(strict.SetMotion(strictEntity, Plan(1, 0, 1000, 1)) == WriteStatus.Queued, "strict.planQueued");
            EntityAppointment strictAppt;
            Ok(strict.TryGetAppointment(strictEntity, out strictAppt) && strictAppt.DueTick == 120, "strict.visibleTicksEarlierThanPrediction");
            Ok(strict.Tick(119) == TickStatus.Unchanged && strict.ProcessedDueCount == 0, "strict.notBefore120");
            strict.Tick(120);
            Ok(strict.ProcessedDueCount == 1, "strict.deliveredAt120");
        }
        using (FaultWorld strict = NewWorld(provider, StrictOptions(150, 90, 300), fault))
        {
            EntityHandle strictEntity = strict.Create(612, new Position(4, 0, 4), Box(1));
            Ok(strict.SetMotion(strictEntity, Plan(1, 0, 1000, 1)) == WriteStatus.Queued, "strict.preloadPlanQueued");
            EntityAppointment strictAppt;
            Ok(strict.TryGetAppointment(strictEntity, out strictAppt) && strictAppt.DueTick == 90, "strict.preloadTicksStrictest");
        }
        using (FaultWorld closed = NewWorld(provider, ClosedOptions(), fault))
        {
            EntityHandle positive = closed.Create(613, new Position(7.5, 0, 4), Box(1));
            HostEntitySnapshot positiveSnap;
            Ok(closed.TryGetPublishedEntity(positive, out positiveSnap) && ContainsKey(positiveSnap.RegisteredCells, Key(IndexLayer.Coarse, 0, 0)) && ContainsKey(positiveSnap.RegisteredCells, Key(IndexLayer.Coarse, 1, 0)), "closed.maxOnGridIncludesNextCell");
            EntityHandle negative = closed.Create(614, new Position(-8.5, 0, 4), Box(1));
            HostEntitySnapshot negativeSnap;
            Ok(closed.TryGetPublishedEntity(negative, out negativeSnap) && ContainsKey(negativeSnap.RegisteredCells, Key(IndexLayer.Coarse, -2, 0)) && ContainsKey(negativeSnap.RegisteredCells, Key(IndexLayer.Coarse, -1, 0)), "closed.negativeMaxIncludesRightCell");
            PrecisionCoverage closedCoverage;
            Ok(closed.TryBuildPrecisionCoverage(positive, true, out closedCoverage) && CoverageContains(closedCoverage, Key(IndexLayer.Coarse, 1, 0)), "closed.precisionIncludesEndpointCell");
        }
    }

    private static void LargeLayerScenario(DeadlineProviderKind provider, string fault)
    {
        using (FaultWorld world = NewWorld(provider, LayerOptions(0, 0, 1), fault))
        {
            EntityHandle entity = world.Create(701, new Position(4, 0, 4), Box(1));
            DynamicRoute route0;
            Ok(world.TryGetDynamicRoute(entity, out route0) && route0 == DynamicRoute.Large, "layer.initialLargeRoute");
            BakedCell[] west = new[] { BC(-2, 0), BC(-1, 0) };
            BakedCell[] east = new[] { BC(0, 0), BC(1, 0) };
            LayerDecision first = world.UpdateLayerCoverage(entity, west);
            Ok((first.Status == LayerRouteStatus.Applied || first.Status == LayerRouteStatus.Unchanged) && first.Route == DynamicRoute.Large, "layer.westAppliedLarge");
            long routerVersion = world.LayerRouterVersion;
            ObserverHandle westObs = world.RegisterObserver(new ViewSpec(Rect(-2, 0), Rect(-1, 0)));
            ObserverHandle eastObs = world.RegisterObserver(new ViewSpec(Rect(0, 0), Rect(1, 0)));
            Ok(world.GetState(westObs, entity) == Zone.Visible && world.GetState(eastObs, entity) == Zone.Hidden, "layer.baselineDualZones");
            List<CallbackRecord> records = new();
            world.Changed += (observer, version, changes) =>
            {
                records.Add(new CallbackRecord(observer, version, changes.ToArray()));
            };
            long versionBeforeMove = world.PublishedVersion;
            int recordsBeforeMove = records.Count;
            long largeDiffsBefore = world.LargeObserverDiffCount;
            LayerDecision moved = world.UpdateLayerCoverage(entity, east);
            Ok(moved.Status == LayerRouteStatus.Unchanged && moved.Route == DynamicRoute.Large && moved.AddedCells == 0 && moved.RemovedCells == 0 && moved.Version == routerVersion, "layer.a07LargeUnchangedVersion");
            Ok(world.LayerRouterVersion == routerVersion, "layer.a07VersionUnchanged");
            long versionMoved = world.PublishedVersion;
            Ok(versionMoved == versionBeforeMove + 1, "layer.assemblyPublishedCoverageMove");
            Ok(world.LargeObserverDiffCount > largeDiffsBefore, "layer.largeObserverDiffTracked");
            CallbackRecord westMoved = FindRecord(records, recordsBeforeMove, westObs, versionMoved);
            CallbackRecord eastMoved = FindRecord(records, recordsBeforeMove, eastObs, versionMoved);
            Ok(westMoved != null && westMoved.Changes.Length == 1 && westMoved.Changes[0].Old == Zone.Visible && westMoved.Changes[0].New == Zone.Hidden, "layer.westMovedNet");
            Ok(eastMoved != null && eastMoved.Changes.Length == 1 && eastMoved.Changes[0].Old == Zone.Hidden && eastMoved.Changes[0].New == Zone.Visible, "layer.eastMovedNet");
            Ok(CountRecords(records, westObs, versionMoved) == 1 && CountRecords(records, eastObs, versionMoved) == 1, "layer.oneNetEach");

            int recordsBeforeCombined = records.Count;
            long versionBeforeCombined = world.PublishedVersion;
            Ok(world.StageLayerCoverage(entity, west) == WriteStatus.Queued, "layer.batchStageCoverage");
            Ok(world.StageObserverUpdate(eastObs, new ViewSpec(Rect(-2, 0), Rect(-1, 0))) == WriteStatus.Queued, "layer.batchStageObserverView");
            HostBatchCommitResult combined = world.CommitPending();
            long versionCombined = world.PublishedVersion;
            Ok(combined.Status == HostBatchStatus.Committed && versionCombined == versionBeforeCombined + 1, "layer.batchSingleVersion");
            Ok(world.GetState(westObs, entity) == Zone.Visible && world.GetState(eastObs, entity) == Zone.Visible, "layer.batchFinalZonesBothVisible");
            Ok(CountRecords(records, westObs, versionCombined) == 1 && CountRecords(records, eastObs, versionCombined) == 0, "layer.batchOnlyNetChangedObserver");
            CallbackRecord westCombined = FindRecord(records, recordsBeforeCombined, westObs, versionCombined);
            Ok(westCombined != null && westCombined.Changes.Length == 1 && westCombined.Changes[0].Old == Zone.Hidden && westCombined.Changes[0].New == Zone.Visible, "layer.batchWestHiddenToVisible");

            int recordsBeforeRoundtrip = records.Count;
            long versionBeforeRoundtrip = world.PublishedVersion;
            Ok(world.StageLayerCoverage(entity, east) == WriteStatus.Queued && world.StageLayerCoverage(entity, west) == WriteStatus.Queued, "layer.roundtripStage");
            HostBatchCommitResult roundtrip = world.CommitPending();
            Ok(roundtrip.Status == HostBatchStatus.Committed && roundtrip.MembershipChanges == 0 && world.PublishedVersion == versionBeforeRoundtrip && records.Count == recordsBeforeRoundtrip, "layer.roundtripNoNet");
            DynamicRoute routeAfter;
            Ok(world.TryGetDynamicRoute(entity, out routeAfter) && routeAfter == DynamicRoute.Large, "layer.routeStable");

            int recordsBeforeAbort = records.Count;
            long versionBeforeAbort = world.PublishedVersion;
            Ok(world.StageLayerCoverage(entity, east) == WriteStatus.Queued && world.StageSetPosition(entity, new Position(4, 0, 4)) == WriteStatus.Queued, "layer.abortStage");
            world.AbortPending();
            Ok(world.PendingStagedCount == 0 && world.PublishedVersion == versionBeforeAbort && records.Count == recordsBeforeAbort, "layer.abortNoSideEffect");
            Ok(world.GetState(westObs, entity) == Zone.Visible && world.GetState(eastObs, entity) == Zone.Visible, "layer.abortZonesUnchanged");

            Ok(world.StageLayerCoverage(entity, east) == WriteStatus.Queued && world.StageRemove(entity) == WriteStatus.Queued && world.StageSetPosition(entity, new Position(4, 0, 4)) == WriteStatus.Queued, "layer.invalidStage");
            HostBatchCommitResult invalid = world.CommitPending();
            Ok(invalid.Status == HostBatchStatus.InvalidHandle && world.PublishedVersion == versionBeforeAbort && world.PendingStagedCount == 3, "layer.invalidWholeRejected");
            HostEntitySnapshot invalidSnap;
            Ok(world.TryGetPublishedEntity(entity, out invalidSnap) && Math.Abs(invalidSnap.X - 4) < 1e-9 && world.GetState(westObs, entity) == Zone.Visible, "layer.invalidNoHalfWrite");
            world.AbortPending();
            Ok(world.PendingStagedCount == 0, "layer.invalidAbortClears");

            int recordsBeforeReplay = records.Count;
            long versionBeforeReplay = world.PublishedVersion;
            Ok(world.StageLayerCoverage(entity, west) == WriteStatus.Queued, "layer.replaySameStage");
            HostBatchCommitResult replaySame = world.CommitPending();
            Ok(replaySame.Status == HostBatchStatus.Committed && replaySame.MembershipChanges == 0 && world.PublishedVersion == versionBeforeReplay && records.Count == recordsBeforeReplay, "layer.replaySameIdempotent");
            Ok(world.StageLayerCoverage(entity, east) == WriteStatus.Queued, "layer.replayNewStage");
            HostBatchCommitResult replayNew = world.CommitPending();
            long versionReplayNew = world.PublishedVersion;
            Ok(replayNew.Status == HostBatchStatus.Committed && versionReplayNew == versionBeforeReplay + 1, "layer.replayNewPublishes");
            Ok(CountRecords(records, westObs, versionReplayNew) == 1 && CountRecords(records, eastObs, versionReplayNew) == 1, "layer.replayNewNotifiesBoth");
        }

        using (FaultWorld layered = NewWorld(provider, LayerOptions(2, 1, 2), fault))
        {
            EntityHandle cross = layered.Create(702, new Position(4, 0, 4), Box(1));
            DynamicRoute fineRoute;
            Ok(layered.TryGetDynamicRoute(cross, out fineRoute) && fineRoute == DynamicRoute.Fine, "layer.crossInitialFine");
            BakedCell[] four = new[] { BC(0, 0), BC(1, 0), BC(0, 1), BC(1, 1) };
            LayerDecision toCoarse = layered.UpdateLayerCoverage(cross, four);
            Ok(toCoarse.Status == LayerRouteStatus.Applied && toCoarse.Route == DynamicRoute.Coarse && toCoarse.RouteChanged, "layer.crossFineToCoarse");
            BakedCell[] nine = new[] { BC(0, 0), BC(1, 0), BC(0, 1), BC(1, 1), BC(2, 0), BC(2, 1), BC(0, 2), BC(1, 2), BC(2, 2) };
            LayerDecision toLarge = layered.UpdateLayerCoverage(cross, nine);
            Ok(toLarge.Status == LayerRouteStatus.Applied && toLarge.Route == DynamicRoute.Large && toLarge.RouteChanged, "layer.crossCoarseToLarge");
            LayerDecision backFine = layered.UpdateLayerCoverage(cross, new[] { BC(0, 0), BC(1, 0) });
            Ok(backFine.Status == LayerRouteStatus.Applied && backFine.Route == DynamicRoute.Fine && backFine.RouteChanged, "layer.crossLargeToFine");
            EntityHandle oldEntity = layered.Create(703, new Position(4, 0, 4), Box(1));
            layered.UpdateLayerCoverage(oldEntity, new[] { BC(0, 0) });
            DynamicRoute removedRoute;
            Ok(layered.Remove(oldEntity) == WriteStatus.Queued && !layered.TryGetDynamicRoute(oldEntity, out removedRoute), "layer.oldGenerationRouteRemoved");
            EntityHandle reborn = layered.Create(703, new Position(4, 0, 4), Box(1));
            Ok(reborn != default && reborn != oldEntity && reborn.Generation > oldEntity.Generation, "layer.oldGenerationRespawn");
            LayerDecision oldCoverage = layered.UpdateLayerCoverage(oldEntity, new[] { BC(1, 0) });
            Ok(oldCoverage.Status == LayerRouteStatus.InvalidHandle, "layer.oldGenerationCoverageRejected");
            PrecisionCoverage oldProof;
            Ok(!layered.TryBuildPrecisionCoverage(oldEntity, true, out oldProof), "layer.oldGenerationPrecisionRejected");
            LayerDecision rebornDecision = layered.UpdateLayerCoverage(reborn, new[] { BC(0, 0) });
            DynamicRoute rebornRoute;
            Ok((rebornDecision.Status == LayerRouteStatus.Applied || rebornDecision.Status == LayerRouteStatus.Unchanged) && layered.TryGetDynamicRoute(reborn, out rebornRoute) && rebornRoute == DynamicRoute.Fine, "layer.newGenerationIsolated");
        }
    }

    private static void PrecisionScenario(DeadlineProviderKind provider, string fault)
    {
        using (FaultWorld world = NewWorld(provider, DefaultOptions(), fault))
        {
            ObserverHandle obs = world.RegisterObserver(View(0, 0));
            ObserverHandle far = world.RegisterObserver(View(9, 9));
            EntityHandle entity = world.Create(801, new Position(4, 0, 4), Box(1));
            DynamicRoute route;
            Ok(world.TryGetDynamicRoute(entity, out route) && route == DynamicRoute.Fine, "precision.routeFineVsPublishedCoarse");
            Ok(world.GetState(obs, entity) == Zone.Visible && world.GetState(far, entity) == Zone.Hidden, "precision.baselineZones");
            PrecisionCoverage coverage;
            Ok(world.TryBuildPrecisionCoverage(entity, true, out coverage) && coverage.Layer == IndexLayer.Coarse && coverage.IsComplete && coverage.RegistrationVersion == world.PublishedVersion, "precision.coverageMatchesPublishLayer");
            Ok(coverage.CellCount == 1 && CoverageContains(coverage, Key(IndexLayer.Coarse, 0, 0)), "precision.coverageCells");
            long versionBeforePrecision = world.PublishedVersion;
            HashSet<CellKey> coarseCell = CellSet(Key(IndexLayer.Coarse, 0, 0));
            LayerSensitiveView layerView = new LayerSensitiveView(1, IndexLayer.Coarse, coarseCell, true);
            PrecisionResult layerResult;
            Ok(world.TryEvaluatePrecision(obs, entity, layerView, true, out layerResult), "precision.layerViewEvaluated");
            Ok(layerResult.IsVisible && layerResult.Decision == PrecisionDecision.FullInsideProof && !layerResult.BodyBuilt, "precision.layerAlignedInsideNoBody");
            Ok(world.PrecisionBodyBuildCount == 0 && world.GetState(obs, entity) == Zone.Visible && world.PublishedVersion == versionBeforePrecision, "precision.noBodyNoSideEffect");

            ScriptedPrecisionView coordView = new ScriptedPrecisionView(2, coarseCell, new HashSet<CellKey>(), false);
            PrecisionResult coordResult;
            Ok(world.TryEvaluatePrecision(obs, entity, coordView, true, out coordResult) && coordResult.IsVisible && coordResult.Decision == PrecisionDecision.FullInsideProof && !coordResult.BodyBuilt && coordView.ExactCalls == 0, "precision.coordinateOnlyFastPath");

            ScriptedPrecisionView outsideView = new ScriptedPrecisionView(3, new HashSet<CellKey>(), coarseCell, false);
            PrecisionResult outsideResult;
            Ok(world.TryEvaluatePrecision(obs, entity, outsideView, true, out outsideResult) && outsideResult.Verdict == PrecisionVerdict.Outside && outsideResult.Decision == PrecisionDecision.FullOutsideProof && !outsideResult.BodyBuilt, "precision.fullOutsideProofNoBody");

            long bodyBuildsBefore = world.PrecisionBodyBuildCount;
            ScriptedPrecisionView boundaryView = new ScriptedPrecisionView(4, new HashSet<CellKey>(), new HashSet<CellKey>(), true);
            PrecisionResult boundaryResult;
            Ok(world.TryEvaluatePrecision(obs, entity, boundaryView, true, out boundaryResult) && boundaryResult.IsVisible && boundaryResult.Decision == PrecisionDecision.ExactGeometry && boundaryResult.BodyBuilt && boundaryView.ExactCalls == 1 && world.PrecisionBodyBuildCount == bodyBuildsBefore + 1, "precision.boundaryExactBuildsBody");
            PrecisionResult boundaryCached;
            Ok(world.TryEvaluatePrecision(obs, entity, boundaryView, true, out boundaryCached) && boundaryCached.FromCache && !boundaryCached.BodyBuilt && boundaryView.ExactCalls == 1 && world.PrecisionBodyBuildCount == bodyBuildsBefore + 1, "precision.cacheReuseNoRebuild");

            PrecisionCoverage incompleteCoverage;
            Ok(world.TryBuildPrecisionCoverage(entity, false, out incompleteCoverage) && !incompleteCoverage.IsComplete && incompleteCoverage.Layer == IndexLayer.Coarse, "precision.incompleteCoverageFlagged");
            ScriptedPrecisionView incompleteView = new ScriptedPrecisionView(5, new HashSet<CellKey>(), coarseCell, true);
            PrecisionResult incompleteResult;
            Ok(world.TryEvaluatePrecision(obs, entity, incompleteView, false, out incompleteResult) && incompleteResult.IsVisible && incompleteResult.Decision == PrecisionDecision.ExactGeometry && incompleteView.ExactCalls == 1 && !incompleteResult.BodyBuilt, "precision.incompleteFallsBackExact");

            ScriptedPrecisionView versionedView = new ScriptedPrecisionView(6, coarseCell, new HashSet<CellKey>(), false);
            PrecisionResult versionedFirst;
            Ok(world.TryEvaluatePrecision(obs, entity, versionedView, true, out versionedFirst) && !versionedFirst.FromCache && versionedFirst.IsVisible, "precision.viewVersionFirst");
            ScriptedPrecisionView versionedView2 = new ScriptedPrecisionView(7, coarseCell, new HashSet<CellKey>(), false);
            PrecisionResult versionedSecond;
            Ok(world.TryEvaluatePrecision(obs, entity, versionedView2, true, out versionedSecond) && !versionedSecond.FromCache && versionedSecond.IsVisible, "precision.viewVersionInvalidates");

            long versionBeforeMove = world.PublishedVersion;
            Ok(world.SetPosition(entity, new Position(4.2, 0, 4)) == WriteStatus.Queued, "precision.poseMoveQueued");
            PrecisionResult afterPose;
            Ok(world.TryEvaluatePrecision(obs, entity, layerView, true, out afterPose) && !afterPose.FromCache && afterPose.IsVisible, "precision.poseChangeInvalidatesCache");
            Ok(world.PublishedVersion >= versionBeforeMove, "precision.poseMoveVersionMonotonic");

            EntityHandle old = entity;
            Ok(world.Remove(old) == WriteStatus.Queued, "precision.removeQueued");
            PrecisionCoverage removedCoverage;
            PrecisionResult removedResult;
            Ok(!world.TryBuildPrecisionCoverage(old, true, out removedCoverage), "precision.oldHandleCoverageRejected");
            Ok(!world.TryEvaluatePrecision(obs, old, layerView, true, out removedResult), "precision.oldHandleEvalRejected");
            EntityHandle reborn = world.Create(801, new Position(4, 0, 4), Box(1));
            EntityHandle resolved;
            Ok(world.TryFindById(801, out resolved) && resolved == reborn, "precision.respawnLookup");
            long versionBeforeRebornEval = world.PublishedVersion;
            PrecisionResult rebornResult;
            Ok(world.TryEvaluatePrecision(obs, reborn, layerView, true, out rebornResult) && rebornResult.IsVisible, "precision.rebornEvaluates");
            Ok(world.PublishedVersion == versionBeforeRebornEval, "precision.evalNoVersionChange");
            Ok(world.GetState(far, reborn) == Zone.Hidden, "precision.unrelatedObserverHidden");
            Ok(world.PrecisionBodyDirtyWriteCount == 0, "precision.noBodyDirty");
        }

        using (FaultWorld world = NewWorld(provider, DefaultOptions(), fault))
        {
            ObserverHandle obs = world.RegisterObserver(View(9, 9));
            EntityHandle entity = world.Create(802, new Position(4, 0, 4), Box(1));
            world.UpdateLayerCoverage(entity, new[] { BC(-2, 0), BC(-1, 0) });
            PrecisionCoverage coverage;
            Ok(world.TryBuildPrecisionCoverage(entity, true, out coverage) && coverage.Layer == IndexLayer.Coarse && coverage.CellCount == 2, "precision.explicitCoverageFullCells");
            Ok(CoverageContains(coverage, Key(IndexLayer.Coarse, -2, 0)) && CoverageContains(coverage, Key(IndexLayer.Coarse, -1, 0)) && !CoverageContains(coverage, Key(IndexLayer.Coarse, 0, 0)), "precision.explicitNotRepresentative");
            HashSet<CellKey> westCells = CellSet(Key(IndexLayer.Coarse, -2, 0), Key(IndexLayer.Coarse, -1, 0));
            LayerSensitiveView explicitView = new LayerSensitiveView(1, IndexLayer.Coarse, westCells, false);
            PrecisionResult explicitResult;
            Ok(world.TryEvaluatePrecision(obs, entity, explicitView, true, out explicitResult) && explicitResult.IsVisible && explicitResult.Decision == PrecisionDecision.FullInsideProof && !explicitResult.BodyBuilt, "precision.explicitLayerAlignedInside");
        }
    }
}
