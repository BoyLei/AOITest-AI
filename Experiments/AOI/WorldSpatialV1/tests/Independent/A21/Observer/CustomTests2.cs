using System;
using System.Collections.Generic;
using System.Linq;
using WorldSpatial.V1.Contracts;
using WorldSpatial.V1.Integration.Deadline;
using WorldSpatial.V1.Integration.PublicFacade;
using WorldSpatial.V1.Ports;

namespace Independent.A21.Observer;

/// <summary>O02 订阅格变化与同拍成员变化的公开入口补充场景。</summary>
internal static partial class CustomTests
{
    private static void SubscriptionChanges()
    {
        using PublicAoiWorld world = CreateWorld(72);
        Dictionary<ObserverHandle, string> obsNames = new();
        Dictionary<EntityHandle, string> entNames = new();
        CustomRecorder recorder = new(obsNames, entNames);
        world.Changed += recorder.OnBatch;
        ObserverHandle observer = world.RegisterObserver(new ViewSpec(SpanRect(1, 3), Oracle.ViewRectCell(5, 0)));
        obsNames[observer] = "A";
        Check.True(observer != default, "O02.register");
        EntityHandle e3 = world.Create(801, new Position(12, 0, 4), Box(1, 1, 1));
        entNames[e3] = "e3";
        EntityHandle e2 = world.Create(802, new Position(36, 0, 4), Box(1, 1, 1));
        entNames[e2] = "e2";
        Check.True(e3 != default && e2 != default, "O02.create");
        Check.Equal(world.Tick(0), TickStatus.Published, "publish.0");
        Check.Equal(world.GetState(observer, e3), Zone.Visible, "O02.init.e3");
        Check.Equal(world.GetState(observer, e2), Zone.Hidden, "O02.init.e2");
        recorder.Clear();
        long readsBeforeMove = world.Diagnostics.SubscriptionCellReads;
        ViewSpec promoted = new ViewSpec(SpanRect(2, 4), Oracle.ViewRectCell(5, 0));
        Check.Equal(world.UpdateObserver(observer, promoted), WriteStatus.Queued, "O02.moveView.status");
        Check.Equal(world.Tick(1), TickStatus.Published, "publish.1");
        Check.Equal(world.Diagnostics.SubscriptionCellReads, readsBeforeMove + 1, "O02.moveView.readsOnlyEntering");
        Check.Equal(recorder.Batches.Count, 1, "O02.moveView.batchCount");
        BatchData moved = recorder.Batches[0];
        Check.Equal(moved.Observer, "A", "O02.moveView.observer");
        Check.Equal(moved.Version, world.PublishedVersion, "O02.moveView.version");
        ExpectChanges(moved, "O02.moveView", ("e3", "Visible", "Hidden"), ("e2", "Hidden", "Visible"));
        Check.Equal(world.GetState(observer, e3), Zone.Hidden, "O02.moveView.e3");
        Check.Equal(world.GetState(observer, e2), Zone.Visible, "O02.moveView.e2");
        recorder.Clear();
        long readsBeforeBatch = world.Diagnostics.SubscriptionCellReads;
        long versionBeforeBatch = world.PublishedVersion;
        ViewSpec switched = new ViewSpec(SpanRect(2, 3), SpanRect(4, 5));
        Check.Equal(world.StageObserverUpdate(observer, switched), WriteStatus.Queued, "O02.batch.stageView");
        Check.Equal(world.StageSetPosition(e2, new Position(44, 0, 4)), WriteStatus.Queued, "O02.batch.stageE2");
        Check.Equal(world.StageSetPosition(e3, new Position(36, 0, 4)), WriteStatus.Queued, "O02.batch.stageE3");
        HostBatchCommitResult commit = world.CommitPending();
        Check.Equal(commit.Status, HostBatchStatus.Unchanged, "O02.batch.commitStatus");
        Check.Equal(commit.PublishedVersion, versionBeforeBatch, "O02.probe.previousVersion");
        Check.Equal(world.GetState(observer, e2), Zone.Visible, "O02.probe.oldZone");
        Check.Equal(world.Tick(2), TickStatus.Published, "publish.2");
        Check.True(world.PublishedVersion > versionBeforeBatch, "O02.batch.versionAdvance");
        Check.Equal(world.Diagnostics.SubscriptionCellReads, readsBeforeBatch, "O02.batch.noRescan");
        Check.Equal(recorder.Batches.Count, 1, "O02.batch.batchCount");
        BatchData changed = recorder.Batches[0];
        Check.Equal(changed.Observer, "A", "O02.batch.observer");
        Check.Equal(changed.Version, world.PublishedVersion, "O02.batch.version");
        Check.Equal(changed.Version, commit.PublishedVersion + 1, "O02.batch.commitVersion");
        ExpectChanges(changed, "O02.batch", ("e2", "Visible", "Preload"), ("e3", "Hidden", "Preload"));
        ExpectCells(world, e2, "O02.batch.e2", (5, 0));
        ExpectCells(world, e3, "O02.batch.e3", (4, 0));
        Check.Equal(world.GetState(observer, e2), Zone.Preload, "O02.batch.e2.zone");
        Check.Equal(world.GetState(observer, e3), Zone.Preload, "O02.batch.e3.zone");
        HashSet<EntityHandle> cell4 = ReadCell(world, new CellKey(IndexLayer.Coarse, 4, 0), "O02.batch.cell4");
        HashSet<EntityHandle> cell5 = ReadCell(world, new CellKey(IndexLayer.Coarse, 5, 0), "O02.batch.cell5");
        Check.True(cell4.SetEquals(new[] { e3 }) && cell5.SetEquals(new[] { e2 }), "O02.batch.bucketMembers");
        EntityHandle[] visible = new EntityHandle[4];
        ReadCount visibleCount = world.GetVisible(observer, visible);
        Check.Equal(visibleCount.Status, ReadStatus.Complete, "O02.batch.visibleStatus");
        Check.Equal(visibleCount.Required, 0, "O02.batch.visibleRequired");
        EntityHandle[] preload = new EntityHandle[4];
        ReadCount preloadCount = world.GetPreload(observer, preload);
        Check.Equal(preloadCount.Written, 2, "O02.batch.preloadWritten");
        Check.True(new HashSet<EntityHandle>(preload.Take(preloadCount.Written)).SetEquals(new[] { e2, e3 }), "O02.batch.preloadSet");
    }
}
