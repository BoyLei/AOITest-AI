using System;
using System.Collections.Generic;
using WorldSpatial.V1.Contracts;
using WorldSpatial.V1.Deadline;
using WorldSpatial.V1.Integration.Deadline;
using WorldSpatial.V1.Integration.PublicFacade;

namespace Independent.A24;

/// <summary>A24 独立套件分册：E06 提交后逐观察者净批通知、借用寿命、异常隔离与回调内重入/排队/Abort。</summary>
internal static partial class PublicFacadeSuite
{
    private static bool HasChange(ZoneChange[] changes, EntityHandle entity, Zone oldZone, Zone newZone)
    {
        for (int i = 0; i < changes.Length; i++)
        {
            if (changes[i].Entity == entity && changes[i].Old == oldZone && changes[i].New == newZone)
            {
                return true;
            }
        }
        return false;
    }

    private static string ChangesText(ZoneChange[] changes)
    {
        List<string> parts = new();
        for (int i = 0; i < changes.Length; i++)
        {
            parts.Add(changes[i].Entity.Slot + ":" + changes[i].Entity.Generation + ":" + changes[i].Old + ">" + changes[i].New);
        }
        parts.Sort(StringComparer.Ordinal);
        return string.Join("|", parts);
    }

    private static void TestNotificationsAndReentrancy(DeadlineProviderKind provider, string prefix, CheckLog log)
    {
        TestNotificationBasics(provider, prefix, log);
        TestCallbackWriteQueue(provider, prefix, log);
        TestCallbackExceptionIsolation(provider, prefix, log);
    }

    private static void TestNotificationBasics(DeadlineProviderKind provider, string prefix, CheckLog log)
    {
        using PublicAoiWorld world = A24TestSupport.NewWorld(provider);
        EntityHandle a = world.Create(841, new Position(4, 0, 4), A24TestSupport.UnitBox);
        EntityHandle b = world.Create(842, new Position(12, 0, 4), A24TestSupport.UnitBox);
        EntityHandle preloadEntity = world.Create(843, new Position(52, 0, 4), A24TestSupport.UnitBox);
        ObserverHandle observer = world.RegisterObserver(A24TestSupport.ViewAt(0, 0, 6, 0));
        ObserverHandle far = world.RegisterObserver(A24TestSupport.ViewAt(5, 5, 6, 5));
        world.Tick(0);
        long callbacks = 0;
        int capturedInvocations = 0;
        long recordedVersion = -1;
        long publishedInside = -1;
        Zone stateAInside = default;
        Zone stateBInside = default;
        int leaseInside = -1;
        int changeCountInside = -1;
        bool visibleInside = false;
        bool preloadInside = false;
        EntityHandle[] visibleBuffer = new EntityHandle[2];
        EntityHandle[] preloadBuffer = new EntityHandle[2];
        ZoneChange[] firstCopy = Array.Empty<ZoneChange>();
        string firstCopyText = string.Empty;
        long batchBefore = world.Diagnostics.CallbackBatchCount;
        long changeBefore = world.Diagnostics.CallbackChangeCount;
        world.Changed += (obs, version, changes) =>
        {
            callbacks += FaultState.Has("duplicate-notify") ? 2 : 1;
            if (capturedInvocations++ == 0)
            {
                recordedVersion = FaultState.Has("early-notify") ? version + 1 : version;
                publishedInside = world.PublishedVersion;
                leaseInside = world.Diagnostics.ActiveCallbackLeaseCount;
                stateAInside = FaultState.Has("reentrant-pollute") ? Zone.NotFound : world.GetState(obs, a);
                stateBInside = world.GetState(obs, b);
                changeCountInside = changes.Length;
                visibleBuffer[1] = a;
                preloadBuffer[1] = a;
                ReadCount visibleRead = world.GetVisible(obs, visibleBuffer);
                ReadCount preloadRead = world.GetPreload(obs, preloadBuffer);
                visibleInside = visibleRead.Status == ReadStatus.Complete && visibleRead.Required == 1 &&
                    visibleRead.Written == 1 && visibleRead.Version == version && visibleBuffer[0] == b && visibleBuffer[1] == a;
                preloadInside = preloadRead.Status == ReadStatus.Complete && preloadRead.Required == 1 &&
                    preloadRead.Written == 1 && preloadRead.Version == version && preloadBuffer[0] == preloadEntity && preloadBuffer[1] == a;
                ZoneChange[] copy = changes.ToArray();
                if (FaultState.Has("borrow-tamper") && copy.Length > 1)
                {
                    Array.Resize(ref copy, copy.Length - 1);
                }
                firstCopy = copy;
                firstCopyText = ChangesText(copy);
            }
        };
        long versionBefore = world.PublishedVersion;
        log.Expect(world.StageSetPosition(a, new Position(12, 0, 4)) == WriteStatus.Queued &&
            world.StageSetPosition(b, new Position(4, 0, 4)) == WriteStatus.Queued, prefix + ".a24.notify.stageSwap");
        HostBatchCommitResult commit = world.CommitPending();
        log.Expect(commit.Status == HostBatchStatus.Unchanged && commit.PublishedVersion == versionBefore && commit.MembershipChanges == 0 &&
            callbacks == 0 && world.GetState(observer, a) == Zone.Visible && world.GetState(observer, b) == Zone.Hidden, prefix + ".a24.notify.commitPendingNoPublish");
        log.Expect(world.Tick(1) == TickStatus.Published && world.PublishedVersion == versionBefore + 1 &&
            A24TestSupport.CellHas(world, new WorldSpatial.V1.Ports.CellKey(WorldSpatial.V1.Ports.IndexLayer.Coarse, 0, 0), b) &&
            A24TestSupport.CellHas(world, new WorldSpatial.V1.Ports.CellKey(WorldSpatial.V1.Ports.IndexLayer.Coarse, 1, 0), a) &&
            !A24TestSupport.CellHas(world, new WorldSpatial.V1.Ports.CellKey(WorldSpatial.V1.Ports.IndexLayer.Coarse, 0, 0), a) &&
            !A24TestSupport.CellHas(world, new WorldSpatial.V1.Ports.CellKey(WorldSpatial.V1.Ports.IndexLayer.Coarse, 1, 0), b), prefix + ".a24.notify.swapCommitted");
        log.Expect(callbacks == 1 && world.Diagnostics.CallbackBatchCount == batchBefore + 1 &&
            world.Diagnostics.CallbackChangeCount == changeBefore + 2, prefix + ".a24.notify.singleCallbackPerObserver");
        log.Expect(recordedVersion == world.PublishedVersion && publishedInside == recordedVersion, prefix + ".a24.notify.callbackSameVersion");
        log.Expect(leaseInside == 1 && world.Diagnostics.ActiveCallbackLeaseCount == 0, prefix + ".a24.notify.leaseLifetime");
        log.Expect(stateAInside == Zone.Hidden && stateBInside == Zone.Visible, prefix + ".a24.notify.callbackSeesCommittedState");
        log.Expect(visibleInside, prefix + ".a24.notify.callbackVisibleBulkSameVersion");
        log.Expect(preloadInside, prefix + ".a24.notify.callbackPreloadBulkSameVersion");
        log.Expect(changeCountInside == 2 && firstCopy.Length == 2 && HasChange(firstCopy, a, Zone.Visible, Zone.Hidden) &&
            HasChange(firstCopy, b, Zone.Hidden, Zone.Visible), prefix + ".a24.notify.spanStableAcrossTicks");
        log.Expect(world.GetState(observer, a) == Zone.Hidden && world.GetState(observer, b) == Zone.Visible &&
            world.GetState(far, a) == Zone.Hidden && world.GetState(far, b) == Zone.Hidden, prefix + ".a24.notify.unrelatedObserverUnchanged");

        long versionAfterFirst = world.PublishedVersion;
        long callbacksAfterFirst = callbacks;
        long nowBefore = world.NowTick;
        TickStatus emptyForward = world.Tick(nowBefore + 1);
        TickStatus duplicateSame = world.Tick(nowBefore + 1);
        log.Expect(emptyForward == TickStatus.Unchanged && duplicateSame == TickStatus.Unchanged && callbacks == callbacksAfterFirst &&
            world.PublishedVersion == versionAfterFirst, prefix + ".a24.notify.emptyAndDuplicateTickNoCallback");

        log.Expect(world.StageRemove(a) == WriteStatus.Queued && world.StageSetPosition(a, new Position(4, 0, 4)) == WriteStatus.InvalidHandle,
            prefix + ".a24.notify.stageInvalidBatch");
        HostBatchCommitResult invalid = world.CommitPending();
        log.Expect(invalid.Status == HostBatchStatus.Unchanged && world.GetState(observer, a) == Zone.Hidden && invalid.PublishedVersion == versionAfterFirst &&
            callbacks == callbacksAfterFirst && world.Diagnostics.ActiveCallbackLeaseCount == 0, prefix + ".a24.notify.failedCommitNoCallback");
        world.AbortPending();

        WriteStatus back = world.SetPosition(a, new Position(4, 0, 4));
        world.Tick(3);
        log.Expect(back == WriteStatus.Queued && callbacks == callbacksAfterFirst + 1 &&
            world.TryGetPublishedEntity(a, out HostEntitySnapshot snapA) && snapA.X == 4 &&
            firstCopy.Length == 2 && ChangesText(firstCopy) == firstCopyText, prefix + ".a24.notify.copySurvivesLaterPublish");
    }

    private static void TestCallbackWriteQueue(DeadlineProviderKind provider, string prefix, CheckLog log)
    {
        using (PublicAoiWorld world = A24TestSupport.NewWorld(provider))
        {
            EntityHandle entity = world.Create(851, new Position(12, 0, 4), A24TestSupport.UnitBox);
            ObserverHandle observer = world.RegisterObserver(A24TestSupport.ViewAt(0, 0, 6, 0));
            bool ran = false;
            TickStatus nested = TickStatus.Unchanged;
            WriteStatus queueStatus = WriteStatus.Conflict;
            Zone stateInside = default;
            int queuedAfterAbort = -1;
            world.Tick(0);
            long nowBefore = world.NowTick;
            world.Changed += (obs, version, changes) =>
            {
                if (ran)
                {
                    return;
                }
                ran = true;
                nested = FaultState.Has("reentrant-nested-tick") ? TickStatus.Published : world.Tick(world.NowTick + 1);
                queueStatus = world.SetPosition(entity, new Position(20, 0, 4));
                stateInside = world.GetState(obs, entity);
                if (!FaultState.Has("reentrant-abort-drop"))
                {
                    world.AbortPending();
                }
                queuedAfterAbort = world.Diagnostics.QueuedWriteCount;
            };
            long versionBefore = world.PublishedVersion;
            log.Expect(world.StageSetPosition(entity, new Position(4, 0, 4)) == WriteStatus.Queued, prefix + ".a24.notify.reentrantStage");
            HostBatchCommitResult commit = world.CommitPending();
            log.Expect(commit.Status == HostBatchStatus.Unchanged && !ran && commit.PublishedVersion == versionBefore, prefix + ".a24.notify.reentrantDeferred");
            log.Expect(world.Tick(nowBefore + 1) == TickStatus.Published && ran &&
                world.PublishedVersion == versionBefore + 1, prefix + ".a24.notify.reentrantCommit");
            log.Expect(nested == TickStatus.Reentrant && world.NowTick == nowBefore + 1, prefix + ".a24.notify.nestedTickReentrant");
            log.Expect(queueStatus == WriteStatus.Queued && stateInside == Zone.Visible &&
                world.TryGetPublishedEntity(entity, out HostEntitySnapshot afterCommit) && afterCommit.X == 4,
                prefix + ".a24.notify.queuedWriteNotAppliedDuringCallback");
            log.Expect(queuedAfterAbort == 0 && world.Diagnostics.QueuedWriteCount == 0 && world.Diagnostics.ActiveCallbackLeaseCount == 0,
                prefix + ".a24.notify.abortedQueuedNotApplied");
            long versionAfterAbort = world.PublishedVersion;
            TickStatus nextTick = world.Tick(nowBefore + 2);
            log.Expect(world.TryGetPublishedEntity(entity, out HostEntitySnapshot afterAbort) && afterAbort.X == 4 &&
                world.PublishedVersion == versionAfterAbort, prefix + ".a24.notify.abortDropPersistsNextTick");
            log.Expect(nextTick == TickStatus.Unchanged, prefix + ".a24.notify.nextTickTerminated");
        }

        using (PublicAoiWorld world = A24TestSupport.NewWorld(provider))
        {
            EntityHandle entity = world.Create(861, new Position(12, 0, 4), A24TestSupport.UnitBox);
            world.RegisterObserver(A24TestSupport.ViewAt(0, 0, 6, 0));
            bool ran = false;
            WriteStatus queueStatus = WriteStatus.Conflict;
            Zone stateInside = default;
            world.Tick(0);
            long versionInside = -1;
            world.Changed += (obs, version, changes) =>
            {
                if (ran)
                {
                    return;
                }
                ran = true;
                versionInside = world.PublishedVersion;
                stateInside = world.GetState(obs, entity);
                queueStatus = world.SetPosition(entity, new Position(12, 0, 4));
            };
            long versionBefore = world.PublishedVersion;
            log.Expect(world.StageSetPosition(entity, new Position(4, 0, 4)) == WriteStatus.Queued, prefix + ".a24.notify.queuedStage");
            HostBatchCommitResult commit = world.CommitPending();
            log.Expect(commit.Status == HostBatchStatus.Unchanged && !ran, prefix + ".a24.notify.nextPreRead");
            log.Expect(world.Tick(1) == TickStatus.Published && ran && stateInside == Zone.Visible &&
                versionInside == world.PublishedVersion, prefix + ".a24.notify.queuedCallbackReadCommitted");
            log.Expect(queueStatus == WriteStatus.Queued && world.Diagnostics.QueuedWriteCount == 1 &&
                world.TryGetPublishedEntity(entity, out HostEntitySnapshot beforeNext) && beforeNext.X == 4,
                prefix + ".a24.notify.queuedWritePending");
            world.Tick(world.NowTick + 1);
            log.Expect(world.TryGetPublishedEntity(entity, out HostEntitySnapshot afterNext) && afterNext.X == 12 &&
                world.PublishedVersion > versionBefore + 1 && world.Diagnostics.QueuedWriteCount == 0,
                prefix + ".a24.notify.queuedWriteAppliedNextTick");
        }
    }

    private static void TestCallbackExceptionIsolation(DeadlineProviderKind provider, string prefix, CheckLog log)
    {
        using PublicAoiWorld world = A24TestSupport.NewWorld(provider);
        EntityHandle entity = world.Create(871, new Position(4, 0, 4), A24TestSupport.UnitBox);
        ObserverHandle observer = world.RegisterObserver(A24TestSupport.ViewAt(0, 0, 6, 0));
        world.Tick(0);
        int goodCalls = 0;
        world.Changed += (obs, version, changes) =>
        {
            throw new InvalidOperationException("a24-boom");
        };
        world.Changed += (obs, version, changes) =>
        {
            goodCalls++;
        };
        long versionBefore = world.PublishedVersion;
        log.Expect(world.StageSetPosition(entity, new Position(12, 0, 4)) == WriteStatus.Queued, prefix + ".a24.notify.throwStage");
        HostBatchCommitResult first = world.CommitPending();
        log.Expect(first.Status == HostBatchStatus.Unchanged && first.PublishedVersion == versionBefore && goodCalls == 0, prefix + ".a24.notify.handlerOnlyAfterCommit");
        log.Expect(world.Tick(1) == TickStatus.Published && world.PublishedVersion == versionBefore + 1 &&
            goodCalls == 1 && world.CallbackFailures.Count == 1, prefix + ".a24.notify.exceptionIsolatedOtherHandler");
        CallbackFailure failure = world.CallbackFailures.Count > 0 ? world.CallbackFailures[0] : default;
        log.Expect(failure.Observer == observer && failure.Version == versionBefore + 1 &&
            failure.Message.Contains("InvalidOperationException", StringComparison.Ordinal) &&
            failure.Message.Contains("a24-boom", StringComparison.Ordinal), prefix + ".a24.notify.failureRecordedCommittedVersion");
        log.Expect(world.Diagnostics.ActiveCallbackLeaseCount == 0 && world.TryGetPublishedEntity(entity, out HostEntitySnapshot snap) && snap.X == 12,
            prefix + ".a24.notify.exceptionLeavesWorldIntact");
        log.Expect(world.StageSetPosition(entity, new Position(4, 0, 4)) == WriteStatus.Queued, prefix + ".a24.notify.secondStage");
        HostBatchCommitResult second = world.CommitPending();
        log.Expect(second.Status == HostBatchStatus.Unchanged && second.PublishedVersion == versionBefore + 1, prefix + ".a24.notify.nextStillOld");
        log.Expect(world.Tick(2) == TickStatus.Published && world.PublishedVersion == versionBefore + 2 &&
            goodCalls == 2 && world.CallbackFailures.Count == 2 && world.GetState(observer, entity) == Zone.Visible,
            prefix + ".a24.notify.exceptionDoesNotBlockLaterBatches");
    }
}
