using System;
using System.Collections.Generic;
using WorldSpatial.V1.Contracts;
using WorldSpatial.V1.Deadline;
using WorldSpatial.V1.Integration.Deadline;
using WorldSpatial.V1.Integration.PublicFacade;
using WorldSpatial.V1.Membership.LayerRouter;
using WorldSpatial.V1.Ports;
using WorldSpatial.V1.Storage.Rows;

namespace Independent.A24;

/// <summary>A24 fix1 独立分册：P1-2 回调内暂存创建发布、后继写、Abort 永久失效、多创建合并与重复/非法输入。</summary>
internal static partial class PublicFacadeSuite
{
    private static void TestFix1StagedCreate(DeadlineProviderKind provider, string prefix, CheckLog log)
    {
        TestFix1StagedCreatePublishAndFollowup(provider, prefix, log);
        TestFix1StagedCreateAbort(provider, prefix, log);
        TestFix1StagedCreateMulti(provider, prefix, log);
        TestFix1StagedCreateDueOrder(provider, prefix, log);
        TestFix1AbortPreservesPreStaged(provider, prefix, log);
    }

    private static void TestFix1StagedCreatePublishAndFollowup(DeadlineProviderKind provider, string prefix, CheckLog log)
    {
        using PublicAoiWorld world = A24TestSupport.NewWorld(provider);
        EntityHandle existing = world.Create(731, new Position(4, 0, 4), A24TestSupport.UnitBox);
        ObserverHandle observer = world.RegisterObserver(A24TestSupport.ViewAt(0, 0, 6, 0));
        world.Tick(0);
        long denseBefore = world.Diagnostics.DenseRowCount;
        EntityHandle staged = default;
        WriteStatus follow = WriteStatus.Conflict;
        bool insideFind = false;
        Zone insideZone = Zone.NotFound;
        bool insideCell = false;
        bool insideVisible = false;
        int insidePreloadWritten = -1;
        int insideDense = -1;
        bool insideRow = false;
        int insideQueued = -1;
        long insideVersion = -1;
        List<long> versions = new();
        List<Zone> stagedZones = new();
        bool first = true;
        EntityHandle sentinel = new(world.Owner, 999, 999);
        world.Changed += (obs, version, changes) =>
        {
            versions.Add(version);
            if (staged != default)
            {
                stagedZones.Add(world.GetState(obs, staged));
            }
            if (!first)
            {
                return;
            }
            first = false;
            staged = world.Create(9111, new Position(4, 0, 4), A24TestSupport.UnitBox);
            follow = world.SetPosition(staged, new Position(12, 0, 4));
            insideVersion = world.PublishedVersion;
            insideFind = FaultState.Has("staged-create-early-visible") || world.TryFindById(9111, out _);
            insideZone = world.GetState(obs, staged);
            insideCell = A24TestSupport.CellHas(world, new CellKey(IndexLayer.Coarse, 0, 0), staged) ||
                A24TestSupport.CellHas(world, new CellKey(IndexLayer.Coarse, 1, 0), staged);
            EntityHandle[] visibleBuffer = new[] { sentinel, sentinel };
            ReadCount visible = world.GetVisible(obs, visibleBuffer);
            for (int i = 0; i < visible.Written; i++)
            {
                if (visibleBuffer[i] == staged)
                {
                    insideVisible = true;
                }
            }
            EntityHandle[] preloadBuffer = new[] { sentinel, sentinel };
            ReadCount preload = world.GetPreload(obs, preloadBuffer);
            insidePreloadWritten = preload.Written;
            insideDense = world.Diagnostics.DenseRowCount;
            insideRow = world.Diagnostics.TryGetDenseRow(staged, out _);
            insideQueued = world.Diagnostics.QueuedWriteCount;
        };
        log.Expect(world.StageSetPosition(existing, new Position(12, 0, 4)) == WriteStatus.Queued &&
            world.CommitPending().Status == HostBatchStatus.Unchanged && world.Tick(1) == TickStatus.Published, prefix + ".a24.fix1.create.trigger");
        long triggerVersion = world.PublishedVersion;
        log.Expect(staged != default && follow == WriteStatus.Queued && insideVersion == triggerVersion &&
            !insideFind && insideZone == Zone.NotFound && !insideCell && !insideVisible && insidePreloadWritten == 0 &&
            insideDense == denseBefore && !insideRow && insideQueued == 2, prefix + ".a24.fix1.create.invisibleBeforeTick");
        log.Expect(world.PublishedVersion == triggerVersion && !world.TryFindById(9111, out _) &&
            !world.TryGetPublishedEntity(staged, out _) && world.GetState(observer, staged) == Zone.NotFound &&
            world.Diagnostics.DenseRowCount == denseBefore && world.Diagnostics.QueuedWriteCount == 2 &&
            world.PendingStagedCount == 2, prefix + ".a24.fix1.create.queuedPeriodInvisible");
        log.Expect(world.StageSetPosition(staged, new Position(12, 0, 4)) == WriteStatus.Queued && !world.TryFindById(9111, out _),
            prefix + ".a24.fix1.create.stageJoinsNextBatch");
        long tick = world.NowTick;
        world.Tick(tick + 1);
        log.Expect(world.PublishedVersion == triggerVersion + 1 && world.NowTick == tick + 1,
            prefix + ".a24.fix1.create.createAndFollowupOneVersion");
        bool live = world.TryFindById(9111, out EntityHandle found) && found == staged &&
            world.TryGetPublishedEntity(staged, out HostEntitySnapshot snap) && snap.X == 12 && snap.Z == 4 &&
            world.GetState(observer, staged) == Zone.Hidden &&
            !A24TestSupport.CellHas(world, new CellKey(IndexLayer.Coarse, 0, 0), staged) &&
            A24TestSupport.CellHas(world, new CellKey(IndexLayer.Coarse, 1, 0), staged);
        log.Expect(live, prefix + ".a24.fix1.create.liveAndMovedAfterTick");
        log.Expect(world.Diagnostics.DenseRowCount == denseBefore + 1 &&
            world.Diagnostics.TryGetDenseRow(staged, out HotRow stagedRow) && stagedRow.Handle == staged &&
            world.Diagnostics.DenseRemapFailureCount == 0, prefix + ".a24.fix1.create.denseRowAppended");
        bool orderOk = versions.Count == 1 && versions[0] == triggerVersion && stagedZones.Count == 0;
        log.Expect(orderOk, prefix + ".a24.fix1.create.callbackOrderConsistent");
    }

    private static void TestFix1StagedCreateAbort(DeadlineProviderKind provider, string prefix, CheckLog log)
    {
        using PublicAoiWorld world = A24TestSupport.NewWorld(provider);
        EntityHandle entity = world.Create(741, new Position(4, 0, 4), A24TestSupport.UnitBox);
        ObserverHandle observer = world.RegisterObserver(A24TestSupport.ViewAt(0, 0, 6, 0));
        world.Tick(0);
        EntityHandle staged = default;
        WriteStatus firstWrite = WriteStatus.Conflict;
        WriteStatus afterAbortWrite = WriteStatus.Conflict;
        int queuedAfterAbort = -1;
        Zone stateAfterAbort = Zone.NotFound;
        long versionInside = -1;
        bool first = true;
        world.Changed += (obs, version, changes) =>
        {
            if (!first)
            {
                return;
            }
            first = false;
            staged = world.Create(9131, new Position(4, 0, 4), A24TestSupport.UnitBox);
            firstWrite = world.SetPosition(staged, new Position(12, 0, 4));
            if (!FaultState.Has("staged-create-abort-alive"))
            {
                world.AbortPending();
            }
            afterAbortWrite = world.SetPosition(staged, new Position(4, 0, 4));
            queuedAfterAbort = world.Diagnostics.QueuedWriteCount;
            stateAfterAbort = world.GetState(obs, staged);
            versionInside = world.PublishedVersion;
        };
        long before = world.PublishedVersion;
        log.Expect(world.StageSetPosition(entity, new Position(12, 0, 4)) == WriteStatus.Queued &&
            world.CommitPending().Status == HostBatchStatus.Unchanged && world.Tick(1) == TickStatus.Published && world.PublishedVersion == before + 1,
            prefix + ".a24.fix1.abort.trigger");
        log.Expect(staged != default && firstWrite == WriteStatus.Queued && afterAbortWrite == WriteStatus.InvalidHandle &&
            queuedAfterAbort == 0 && stateAfterAbort == Zone.NotFound && versionInside == before + 1,
            prefix + ".a24.fix1.create.abortPermanentInvalid");
        log.Expect(world.PublishedVersion == before + 1 && world.Diagnostics.DenseRowCount == 1 &&
            !world.TryFindById(9131, out _) && !world.TryGetPublishedEntity(staged, out _) &&
            !A24TestSupport.CellHas(world, new CellKey(IndexLayer.Coarse, 0, 0), staged),
            prefix + ".a24.fix1.create.abortNoVisibility");
        world.Tick(world.NowTick + 1);
        world.Tick(world.NowTick + 1);
        log.Expect(world.PublishedVersion == before + 1 && world.Diagnostics.DenseRowCount == 1 &&
            !world.TryFindById(9131, out _) && world.GetState(observer, staged) == Zone.NotFound &&
            !A24TestSupport.CellHas(world, new CellKey(IndexLayer.Coarse, 0, 0), staged),
            prefix + ".a24.fix1.create.abortNoLaterAppear");
    }

    private static void TestFix1StagedCreateMulti(DeadlineProviderKind provider, string prefix, CheckLog log)
    {
        using PublicAoiWorld world = A24TestSupport.NewWorld(provider);
        EntityHandle existing = world.Create(751, new Position(12, 0, 4), A24TestSupport.UnitBox);
        ObserverHandle observer = world.RegisterObserver(A24TestSupport.ViewAt(0, 0, 6, 0));
        world.Tick(0);
        int denseBefore = world.Diagnostics.DenseRowCount;
        EntityHandle s1 = default;
        EntityHandle s2 = default;
        EntityHandle s3 = default;
        EntityHandle duplicateStaged = default;
        EntityHandle duplicateCommitted = default;
        EntityHandle invalidPosition = default;
        EntityHandle invalidShape = default;
        int queuedInside = -1;
        int denseInside = -1;
        bool findInside = false;
        Zone stateInside = Zone.NotFound;
        bool cellInside = false;
        List<long> versions = new();
        List<int> changeCounts = new();
        List<Zone> s1Zones = new();
        bool first = true;
        world.Changed += (obs, version, changes) =>
        {
            versions.Add(version);
            changeCounts.Add(changes.Length);
            if (s1 != default)
            {
                s1Zones.Add(world.GetState(obs, s1));
            }
            if (!first)
            {
                return;
            }
            first = false;
            s1 = world.Create(9201, new Position(4, 0, 4), A24TestSupport.UnitBox);
            duplicateStaged = world.Create(9201, new Position(12, 0, 4), A24TestSupport.UnitBox);
            duplicateCommitted = world.Create(751, new Position(4, 0, 4), A24TestSupport.UnitBox);
            invalidPosition = world.Create(9202, new Position(double.NaN, 0, 4), A24TestSupport.UnitBox);
            invalidShape = world.Create(9203, new Position(4, 0, 4), new ShapeConfig(ShapeKind.Box, default, new Position(-1, 1, 1), 0, 0));
            s2 = world.Create(9204, new Position(4, 0, 4), A24TestSupport.UnitBox);
            s3 = world.Create(9205, new Position(12, 0, 4), A24TestSupport.UnitBox);
            queuedInside = world.Diagnostics.QueuedWriteCount;
            denseInside = world.Diagnostics.DenseRowCount;
            findInside = world.TryFindById(9201, out _) || world.TryFindById(9204, out _) || world.TryFindById(9205, out _);
            stateInside = world.GetState(obs, s1);
            cellInside = A24TestSupport.CellHas(world, new CellKey(IndexLayer.Coarse, 0, 0), s1) ||
                A24TestSupport.CellHas(world, new CellKey(IndexLayer.Coarse, 0, 0), s2);
        };
        log.Expect(world.StageSetPosition(existing, new Position(4, 0, 4)) == WriteStatus.Queued &&
            world.CommitPending().Status == HostBatchStatus.Unchanged && world.Tick(1) == TickStatus.Published, prefix + ".a24.fix1.multi.trigger");
        long triggerVersion = world.PublishedVersion;
        log.Expect(s1 != default && s2 != default && s3 != default && s1 != s2 && s2 != s3 &&
            duplicateStaged == default && duplicateCommitted == default && invalidPosition == default && invalidShape == default,
            prefix + ".a24.fix1.create.multiAndDuplicateHandles");
        log.Expect(queuedInside == 3 && denseInside == denseBefore && !findInside && stateInside == Zone.NotFound && !cellInside,
            prefix + ".a24.fix1.create.multiInvisibleBeforeTick");
        log.Expect(!world.TryFindById(9201, out _) && !world.TryFindById(9204, out _) && !world.TryFindById(9205, out _) &&
            !world.TryFindById(9202, out _) && !world.TryFindById(9203, out _) &&
            world.Diagnostics.DenseRowCount == denseBefore && world.Diagnostics.QueuedWriteCount == 3 &&
            world.PendingStagedCount == 3, prefix + ".a24.fix1.create.invalidAndDuplicateNoPending");
        world.Tick(world.NowTick + 1);
        log.Expect(world.PublishedVersion == triggerVersion + 1, prefix + ".a24.fix1.create.multiOneVersion");
        bool allLive = world.TryFindById(9201, out EntityHandle f1) && f1 == s1 &&
            world.TryFindById(9204, out EntityHandle f2) && f2 == s2 &&
            world.TryFindById(9205, out EntityHandle f3) && f3 == s3 &&
            world.GetState(observer, s1) == Zone.Visible && world.GetState(observer, s2) == Zone.Visible &&
            world.GetState(observer, s3) == Zone.Hidden &&
            A24TestSupport.CellHas(world, new CellKey(IndexLayer.Coarse, 0, 0), s1) &&
            A24TestSupport.CellHas(world, new CellKey(IndexLayer.Coarse, 0, 0), s2) &&
            A24TestSupport.CellHas(world, new CellKey(IndexLayer.Coarse, 1, 0), s3);
        log.Expect(allLive, prefix + ".a24.fix1.create.allLiveAndQueryableAfterTick");
        log.Expect(world.Diagnostics.DenseRowCount == denseBefore + 3 &&
            world.Diagnostics.TryGetDenseRow(s1, out _) && world.Diagnostics.TryGetDenseRow(s2, out _) &&
            world.Diagnostics.TryGetDenseRow(s3, out _) && world.Diagnostics.DenseRemapFailureCount == 0,
            prefix + ".a24.fix1.create.multiDenseRowsAppended");
        log.Expect(versions.Count == 2 && versions[0] == triggerVersion && versions[1] == triggerVersion + 1 &&
            changeCounts.Count == 2 && changeCounts[1] == 2 && s1Zones.Count == 1 && s1Zones[0] == Zone.Visible,
            prefix + ".a24.fix1.create.multiSingleNetBatch");
    }
}
