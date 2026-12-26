using System;
using System.Collections.Generic;
using WorldSpatial.V1.Contracts;
using WorldSpatial.V1.Deadline;
using WorldSpatial.V1.Deadline.EntityDue;
using WorldSpatial.V1.Integration.Deadline;
using WorldSpatial.V1.Integration.PublicFacade;
using WorldSpatial.V1.Membership.LayerRouter;
using WorldSpatial.V1.Ports;

namespace Independent.A24;

/// <summary>A24 fix1 独立分册：暂存创建与到期顺序、回调 Abort 保留本次已提交批、延后 Dispose。</summary>
internal static partial class PublicFacadeSuite
{
    private static void TestFix1StagedCreateDueOrder(DeadlineProviderKind provider, string prefix, CheckLog log)
    {
        using PublicAoiWorld world = A24TestSupport.NewWorld(provider);
        EntityHandle dueEntity = world.Create(761, new Position(7.1, 0, 4), A24TestSupport.UnitBox);
        log.Expect(world.SetMotion(dueEntity, A24TestSupport.LinearPlan(5, 0, 1000, 1)) == WriteStatus.Queued &&
            !world.TryGetAppointment(dueEntity, out _), prefix + ".a24.fix1.dueOrder.appointmentUnpublished");
        EntityHandle trigger = world.Create(762, new Position(12, 0, 4), A24TestSupport.UnitBox);
        world.RegisterObserver(A24TestSupport.ViewAt(0, 0, 6, 0));
        world.Tick(0);
        log.Expect(world.TryGetAppointment(dueEntity, out EntityAppointment appointment) && appointment.DueTick == 80,
            prefix + ".a24.fix1.dueOrder.setupAppointment");
        EntityHandle staged = default;
        WriteStatus follow = WriteStatus.Conflict;
        List<long> versions = new();
        List<long> nowList = new();
        bool first = true;
        world.Changed += (obs, version, changes) =>
        {
            versions.Add(version);
            nowList.Add(world.NowTick);
            if (first)
            {
                first = false;
                staged = world.Create(9301, new Position(4, 0, 4), A24TestSupport.UnitBox);
                follow = world.SetPosition(staged, new Position(12, 0, 4));
            }
        };
        long before = world.PublishedVersion;
        long dueBefore = world.ProcessedDueCount;
        log.Expect(world.StageSetPosition(trigger, new Position(4, 0, 4)) == WriteStatus.Queued &&
            world.CommitPending().Status == HostBatchStatus.Unchanged && world.Tick(1) == TickStatus.Published && world.PublishedVersion == before + 1 &&
            staged != default && follow == WriteStatus.Queued && world.Diagnostics.QueuedWriteCount == 2,
            prefix + ".a24.fix1.dueOrder.triggerQueues");
        world.Tick(80);
        log.Expect(world.NowTick == 80 && world.ProcessedDueCount == dueBefore + 1,
            prefix + ".a24.fix1.dueOrder.dueProcessedAfterQueued");
        log.Expect(versions.Count == 1 && versions[0] == before + 1 && nowList.Count == 1 && nowList[0] == 1 &&
            world.PublishedVersion == before + 2, prefix + ".a24.fix1.dueOrder.oneNetBatchAndClock");
        log.Expect(world.TryFindById(9301, out EntityHandle found) && found == staged &&
            world.TryGetPublishedEntity(staged, out HostEntitySnapshot snap) && snap.X == 12 &&
            world.TryGetPublishedEntity(dueEntity, out _) && world.Diagnostics.QueuedWriteCount == 0,
            prefix + ".a24.fix1.dueOrder.finalState");
    }

    private static void TestFix1AbortPreservesPreStaged(DeadlineProviderKind provider, string prefix, CheckLog log)
    {
        using PublicAoiWorld world = A24TestSupport.NewWorld(provider);
        EntityHandle entity = world.Create(771, new Position(4, 0, 4), A24TestSupport.UnitBox);
        ObserverHandle observer = world.RegisterObserver(A24TestSupport.ViewAt(0, 0, 6, 0));
        world.Tick(0);
        log.Expect(world.StageSetPosition(entity, new Position(20, 0, 4)) == WriteStatus.Queued &&
            world.PendingStagedCount == 1, prefix + ".a24.fix1.abort.preStaged");
        EntityHandle staged = default;
        WriteStatus stagedWrite = WriteStatus.Conflict;
        int queuedInside = -1;
        int pendingBefore = -1;
        int pendingInside = -1;
        Zone stateAfter = Zone.NotFound;
        bool first = true;
        world.Changed += (obs, version, changes) =>
        {
            if (!first)
            {
                return;
            }
            first = false;
            staged = world.Create(9141, new Position(4, 0, 4), A24TestSupport.UnitBox);
            pendingBefore = world.PendingStagedCount;
            world.AbortPending();
            queuedInside = world.Diagnostics.QueuedWriteCount;
            pendingInside = world.PendingStagedCount;
            stagedWrite = world.SetPosition(staged, new Position(12, 0, 4));
            stateAfter = world.GetState(obs, staged);
        };
        EntityHandle second = world.Create(772, new Position(4, 0, 4), A24TestSupport.UnitBox);
        long oldVersion = world.PublishedVersion;
        world.Tick(1);
        log.Expect(second != default && staged != default && pendingBefore == 1 && pendingInside == 0 &&
            queuedInside == 0 && stagedWrite == WriteStatus.InvalidHandle && stateAfter == Zone.NotFound,
            prefix + ".a24.fix1.abort.callbackClearsOnlyOwn");
        log.Expect(world.PendingStagedCount == 0 && !world.TryFindById(9141, out _) && world.PublishedVersion == oldVersion + 1 &&
            world.TryGetPublishedEntity(entity, out HostEntitySnapshot outerPose) && outerPose.X == 20 &&
            world.GetState(observer, second) == Zone.Visible, prefix + ".a24.fix1.abort.outerCommitUntouched");
        HostBatchCommitResult commit = world.CommitPending();
        log.Expect(commit.Status == HostBatchStatus.Unchanged && world.Tick(2) == TickStatus.Unchanged && world.PendingStagedCount == 0 &&
            world.PublishedVersion == oldVersion + 1 && world.TryGetPublishedEntity(entity, out HostEntitySnapshot snap) && snap.X == 20 &&
            world.GetState(observer, entity) == Zone.Hidden, prefix + ".a24.fix1.abort.outerCommitRemainsAtNextTick");
    }

    private static void TestFix1DisposeDeferred(DeadlineProviderKind provider, string prefix, CheckLog log)
    {
        PublicAoiWorld world = A24TestSupport.NewWorld(provider);
        EntityHandle entity = world.Create(781, new Position(4, 0, 4), A24TestSupport.UnitBox);
        ObserverHandle obs1 = world.RegisterObserver(A24TestSupport.ViewAt(0, 0, 6, 0));
        ObserverHandle obs2 = world.RegisterObserver(A24TestSupport.ViewAt(0, 0, 6, 0));
        world.Tick(0);
        int disposerCalls = 0;
        int followerCalls = 0;
        bool disposerReadOk = true;
        bool followerReadOk = true;
        world.Changed += (obs, version, changes) =>
        {
            disposerCalls++;
            world.Dispose();
            if (world.GetState(obs, entity) != Zone.Hidden)
            {
                disposerReadOk = false;
            }
        };
        world.Changed += (obs, version, changes) =>
        {
            followerCalls++;
            if (world.GetState(obs, entity) != Zone.Hidden)
            {
                followerReadOk = false;
            }
        };
        long before = world.PublishedVersion;
        log.Expect(world.StageSetPosition(entity, new Position(12, 0, 4)) == WriteStatus.Queued,
            prefix + ".a24.fix1.dispose.stage");
        HostBatchCommitResult commit = world.CommitPending();
        log.Expect(commit.Status == HostBatchStatus.Unchanged && commit.PublishedVersion == before && world.Tick(1) == TickStatus.Published &&
            disposerCalls == 2 && followerCalls == 2 && disposerReadOk && followerReadOk &&
            world.Diagnostics.ActiveCallbackLeaseCount == 0, prefix + ".a24.fix1.dispose.deferredInsideCallback");
        bool threw = false;
        try
        {
            world.GetState(obs1, entity);
        }
        catch (ObjectDisposedException)
        {
            threw = true;
        }
        log.Expect(threw, prefix + ".a24.fix1.dispose.releasesOnNextNonCallbackCall");
        bool secondThrew = false;
        try
        {
            world.GetState(obs2, entity);
        }
        catch (ObjectDisposedException)
        {
            secondThrew = true;
        }
        bool idempotent = true;
        try
        {
            world.Dispose();
            world.Dispose();
        }
        catch (Exception)
        {
            idempotent = false;
        }
        log.Expect(secondThrew && idempotent, prefix + ".a24.fix1.dispose.staysDisposed");
    }
}
