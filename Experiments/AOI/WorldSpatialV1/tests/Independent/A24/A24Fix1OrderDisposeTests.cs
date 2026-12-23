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

/// <summary>A24 fix1 独立分册：暂存创建与到期顺序、回调 Abort 保留回调前暂存批、延后 Dispose。</summary>
internal static partial class PublicFacadeSuite
{
    private static void TestFix1StagedCreateDueOrder(DeadlineProviderKind provider, string prefix, CheckLog log)
    {
        using PublicAoiWorld world = A24TestSupport.NewWorld(provider);
        EntityHandle dueEntity = world.Create(761, new Position(7.1, 0, 4), A24TestSupport.UnitBox);
        log.Expect(world.SetMotion(dueEntity, A24TestSupport.LinearPlan(5, 0, 1000, 1)) == WriteStatus.Queued &&
            world.TryGetAppointment(dueEntity, out EntityAppointment appointment) && appointment.DueTick == 80,
            prefix + ".a24.fix1.dueOrder.setupAppointment");
        EntityHandle trigger = world.Create(762, new Position(12, 0, 4), A24TestSupport.UnitBox);
        world.RegisterObserver(A24TestSupport.ViewAt(0, 0, 6, 0));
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
            world.CommitPending().Status == HostBatchStatus.Committed && world.PublishedVersion == before + 1 &&
            staged != default && follow == WriteStatus.Queued && world.Diagnostics.QueuedWriteCount == 2,
            prefix + ".a24.fix1.dueOrder.triggerQueues");
        world.Tick(80);
        log.Expect(world.NowTick == 80 && world.ProcessedDueCount == dueBefore + 1,
            prefix + ".a24.fix1.dueOrder.dueProcessedAfterQueued");
        bool prefixOk = versions.Count >= 3 && versions[0] == before + 1 && versions[1] == before + 2 && versions[2] == before + 3;
        bool nowOk = versions.Count == nowList.Count && nowList[0] == 0 && nowList[1] == 0 && nowList[2] == 0;
        for (int i = 3; i < versions.Count; i++)
        {
            if (versions[i] <= versions[i - 1])
            {
                prefixOk = false;
            }
            if (versions[i] >= before + 4 && nowList[i] != 80)
            {
                nowOk = false;
            }
        }
        log.Expect(prefixOk && nowOk, prefix + ".a24.fix1.dueOrder.createThenPositionThenClock");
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
        log.Expect(second != default && staged != default && pendingBefore == 1 && pendingInside == 1 &&
            queuedInside == 0 && stagedWrite == WriteStatus.InvalidHandle && stateAfter == Zone.NotFound,
            prefix + ".a24.fix1.abort.callbackClearsOnlyOwn");
        log.Expect(world.PendingStagedCount == 1 && !world.TryFindById(9141, out _) && world.PublishedVersion >= 2,
            prefix + ".a24.fix1.abort.preStagedUntouched");
        HostBatchCommitResult commit = world.CommitPending();
        log.Expect(commit.Status == HostBatchStatus.Committed && world.PendingStagedCount == 0 &&
            world.TryGetPublishedEntity(entity, out HostEntitySnapshot snap) && snap.X == 20 &&
            world.GetState(observer, entity) == Zone.Hidden, prefix + ".a24.fix1.abort.preStagedCommitStillWorks");
    }

    private static void TestFix1DisposeDeferred(DeadlineProviderKind provider, string prefix, CheckLog log)
    {
        PublicAoiWorld world = A24TestSupport.NewWorld(provider);
        EntityHandle entity = world.Create(781, new Position(4, 0, 4), A24TestSupport.UnitBox);
        ObserverHandle obs1 = world.RegisterObserver(A24TestSupport.ViewAt(0, 0, 6, 0));
        ObserverHandle obs2 = world.RegisterObserver(A24TestSupport.ViewAt(0, 0, 6, 0));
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
        log.Expect(commit.Status == HostBatchStatus.Committed && commit.PublishedVersion == before + 1 &&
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
