using System;
using System.Collections.Generic;
using WorldSpatial.V1.Contracts;
using WorldSpatial.V1.Integration.Deadline;
using WorldSpatial.V1.Integration.PublicFacade;
using WorldSpatial.V1.Ports;

namespace Independent.A21.Observer;

/// <summary>O04/A20 大批次回调不截断与单次净批测试。</summary>
internal static partial class CustomTests
{
    private static void LargeBatchNoTruncation()
    {
        using PublicAoiWorld world = CreateWorld(77);
        Dictionary<ObserverHandle, string> obsNames = new();
        Dictionary<EntityHandle, string> entNames = new();
        CustomRecorder recorder = new(obsNames, entNames);
        world.Changed += recorder.OnBatch;
        ObserverHandle observer = world.RegisterObserver(new ViewSpec(SpanRect(0, 0), Oracle.ViewRectCell(0, 1)));
        obsNames[observer] = "A";
        List<EntityHandle> handles = new();
        for (int i = 0; i < 12; i++)
        {
            EntityHandle handle = world.Create(810 + i, new Position(1.0 + i * 0.45, 0, 4), Box(1, 1, 1));
            entNames[handle] = "e" + i;
            handles.Add(handle);
        }
        Check.Equal(world.Tick(0), TickStatus.Published, "publish.0");
        EntityHandle[] buffer = new EntityHandle[16];
        ReadCount before = world.GetVisible(observer, buffer);
        Check.Equal(before.Status, ReadStatus.Complete, "A20.before.status");
        Check.Equal(before.Written, 12, "A20.before.written");
        recorder.Clear();
        foreach (EntityHandle handle in handles)
        {
            Check.Equal(world.StageRemove(handle), WriteStatus.Queued, "A20.stageRemove");
        }
        long versionBefore = world.PublishedVersion;
        HostBatchCommitResult commit = world.CommitPending();
        Check.Equal(commit.Status, HostBatchStatus.Unchanged, "A20.commitStatus");
        Check.Equal(recorder.Batches.Count, 0, "A20.beforeCommit.noNotify");
        Check.Equal(world.GetVisible(observer, buffer).Written, 12, "A20.beforeCommit.noRemoval");
        Check.Equal(world.Tick(1), TickStatus.Published, "publish.1");
        Check.True(world.PublishedVersion > versionBefore, "A20.versionAdvance");
        Check.Equal(commit.PublishedVersion + 1, world.PublishedVersion, "A20.commitVersion");
        Check.Equal(recorder.Batches.Count, 1, "A20.singleBatch");
        BatchData batch = recorder.Batches[0];
        Check.Equal(batch.Observer, "A", "A20.batchObserver");
        Check.Equal(batch.Version, world.PublishedVersion, "A20.batchVersion");
        Check.Equal(batch.Changes.Count, 12, "A20.noTruncation");
        HashSet<string> seen = new();
        foreach (ChangeData change in batch.Changes)
        {
            Check.Equal(change.OldZone, "Visible", "A20.changeOld");
            Check.Equal(change.NewZone, "Hidden", "A20.changeNew");
            Check.True(seen.Add(change.Entity), "A20.changeUnique");
        }
        Check.Equal(world.Diagnostics.ActiveCallbackLeaseCount, 0, "A20.leaseReleased");
        Check.Equal(world.Diagnostics.QueuedWriteCount, 0, "A20.queueDrained");
        Check.Equal(world.PendingStagedCount, 0, "A20.stageDrained");
        Check.Equal(world.GetState(observer, handles[0]), Zone.NotFound, "A20.removedStateNotFound");
        EntityHandle[] after = new EntityHandle[16];
        ReadCount afterCount = world.GetVisible(observer, after);
        Check.Equal(afterCount.Status, ReadStatus.Complete, "A20.after.status");
        Check.Equal(afterCount.Written, 0, "A20.after.empty");
    }
}
