using System;
using System.Collections.Generic;
using WorldSpatial.V1.Contracts;
using WorldSpatial.V1.Deadline;
using WorldSpatial.V1.Integration.Deadline;
using WorldSpatial.V1.Integration.PublicFacade;
using WorldSpatial.V1.Ports;
using WorldSpatial.V1.Storage.Rows;
using WorldSpatial.V1.StaticIndex;

namespace Independent.A24;

/// <summary>A24 独立套件分册：E01 静态场景包与 E02 稳定句柄/业务 ID 反查/密集行尾换公开入口验证。</summary>
internal static partial class PublicFacadeSuite
{
    /// <summary>独立静态包夹具：只提供不可变原形与烘焙占格，不同场景使用不同包对象。</summary>
    private sealed class StaticScenePackage : IStaticSceneData
    {
        private readonly StaticItem[] items;

        public StaticScenePackage(long sceneId, params StaticItem[] items)
        {
            SceneId = sceneId;
            this.items = items;
        }

        public long SceneId { get; }

        public int Count => items.Length;

        public StaticEntity At(int index)
        {
            StaticItem item = items[index];
            return new StaticEntity(item.LocalId, item.WorldPosition, item.Shape);
        }

        public ReadOnlySpan<BakedCell> OccupiedCells(int index)
        {
            return items[index].Cells;
        }

        public ReadOnlySpan<Position> OriginalVertices(int index)
        {
            return items[index].Vertices;
        }

        public ReadOnlySpan<int> OriginalTriangles(int index)
        {
            return items[index].Triangles;
        }
    }

    /// <summary>测试包内单条静态对象的原形、烘焙格与原始网格。</summary>
    private sealed class StaticItem
    {
        public StaticItem(long localId, Position worldPosition, ShapeConfig shape, BakedCell[] cells, Position[] vertices, int[] triangles)
        {
            LocalId = localId;
            WorldPosition = worldPosition;
            Shape = shape;
            Cells = cells;
            Vertices = vertices;
            Triangles = triangles;
        }

        public long LocalId { get; }

        public Position WorldPosition { get; }

        public ShapeConfig Shape { get; }

        public BakedCell[] Cells { get; }

        public Position[] Vertices { get; }

        public int[] Triangles { get; }
    }

    private static StaticItem StaticRow(long localId, Position position, ShapeConfig shape, params BakedCell[] cells)
    {
        return new StaticItem(localId, position, shape, cells, Array.Empty<Position>(), Array.Empty<int>());
    }

    private static void TestStaticScene(DeadlineProviderKind provider, string prefix, CheckLog log)
    {
        using PublicAoiWorld world = A24TestSupport.NewWorld(provider);
        long versionBefore = world.PublishedVersion;
        ShapeConfig staticBox = new(ShapeKind.Box, default, new Position(4, 3, 4), 0, 0);
        ShapeConfig staticPrism = new(ShapeKind.Box, default, new Position(2, 2, 2), 0, 0);
        StaticItem meshItem = new(72, new Position(37, 0, 6), staticPrism, new[] { new BakedCell(4, 0), new BakedCell(4, 1) },
            new[] { new Position(36, 0, 5), new Position(38, 0, 5), new Position(37, 0, 7) }, new[] { 0, 1, 2 });
        StaticScenePackage west = new(6101,
            StaticRow(71, new Position(29, 0, -3), staticBox, new BakedCell(3, -1), new BakedCell(3, 0)),
            meshItem);
        StaticScenePackage east = new(6102,
            StaticRow(71, new Position(29, 0, 35), staticBox, new BakedCell(3, -1), new BakedCell(6, 4)),
            StaticRow(73, new Position(51, 0, 35), staticBox, new BakedCell(6, 4)));

        log.Expect(world.ImportStatic(null) == WriteStatus.InvalidInput, prefix + ".a24.static.nullRejected");
        log.Expect(world.ImportStatic(west) == WriteStatus.Queued && world.StaticSceneCount == 0 && world.StaticEntityCount == 0 && !world.TryGetStatic(6101, 71, out _), prefix + ".a24.static.importWest");
        WriteStatus eastStatus = world.ImportStatic(east);
        if (FaultState.Has("static-dynamic"))
        {
            world.Create(999001, new Position(0, 0, 0), A24TestSupport.UnitBox);
        }
        log.Expect(eastStatus == WriteStatus.Queued && world.StaticSceneCount == 0 && !world.TryGetStatic(6102, 71, out _), prefix + ".a24.static.eastUnpublished");
        log.Expect(world.Tick(0) == TickStatus.Published && world.StaticSceneCount == 2 && world.StaticEntityCount == 4, prefix + ".a24.static.importEast");
        log.Expect(world.ImportStatic(new StaticScenePackage(6101, StaticRow(99, default, staticBox, new BakedCell(0, 0)))) == WriteStatus.Conflict &&
            world.StaticSceneCount == 2, prefix + ".a24.static.duplicateSceneConflict");
        log.Expect(world.StaticVersion == 1 && world.PublishedVersion == versionBefore + 1, prefix + ".a24.static.versionSeparate");
        log.Expect(!world.TryFindById(999001, out _) && world.Diagnostics.DenseRowCount == 0 && world.ObserverCount == 0 &&
            world.PublishedVersion == versionBefore + 1, prefix + ".a24.static.noDynamicEntity");

        bool westKeyOk = world.TryGetStatic(6101, 71, out StaticKey west71);
        bool westMeshKeyOk = world.TryGetStatic(6101, 72, out StaticKey west72);
        bool eastKeyOk = world.TryGetStatic(6102, 71, out StaticKey east71);
        log.Expect(westKeyOk && westMeshKeyOk && eastKeyOk && west71 != east71 && west71.SceneId == 6101 && east71.SceneId == 6102 &&
            west71.LocalId == 71 && east71.LocalId == 71 && west71.Owner == world.Owner, prefix + ".a24.static.sameLocalIdDistinctScene");
        bool westViewOk = world.TryGetStatic(west71, out StaticObjectView westView) &&
            A24TestSupport.SameBaked(westView.Cells.ToArray(), new[] { new BakedCell(3, -1), new BakedCell(3, 0) }) &&
            westView.Entity.LocalId == 71 && westView.Entity.WorldPosition == new Position(29, 0, -3) && westView.OriginalVertices.Length == 0;
        log.Expect(westViewOk, prefix + ".a24.static.westOriginalAndCells");
        bool meshOk = world.TryGetStatic(west72, out StaticObjectView meshView) &&
            A24TestSupport.SameBaked(meshView.Cells.ToArray(), new[] { new BakedCell(4, 0), new BakedCell(4, 1) }) &&
            meshView.OriginalVertices.Length == 3 && meshView.OriginalTriangles.Length == 3 &&
            meshView.OriginalVertices[2] == new Position(37, 0, 7) && meshView.OriginalTriangles[1] == 1;
        log.Expect(meshOk, prefix + ".a24.static.meshPreserved");
        StaticKey foreignKey = west71 with { Owner = new WorldSession(world.Owner.WorldId + 500, world.Owner.SessionId) };
        log.Expect(!world.TryGetStatic(foreignKey, out _), prefix + ".a24.static.foreignOwnerRejected");

        HashSet<StaticKey> found = new();
        world.QueryStaticCells(new[] { new BakedCell(3, -1) }, found);
        log.Expect(found.Count == 2 && found.Contains(west71) && found.Contains(east71), prefix + ".a24.static.querySharedCellTwoScenes");
        world.QueryStaticCells(new[] { new BakedCell(4, 0), new BakedCell(4, 0), new BakedCell(7, 7) }, found);
        log.Expect(found.Count == 1 && found.Contains(west72), prefix + ".a24.static.queryDedupAndFilter");
        world.QueryStaticCells(new[] { new BakedCell(6, 4) }, found);
        log.Expect(found.Count == 2 && found.Contains(east71) && world.TryGetStatic(6102, 73, out StaticKey east73) && found.Contains(east73),
            prefix + ".a24.static.queryTwoEntitiesSameSceneCell");
        world.QueryStaticCells(ReadOnlySpan<BakedCell>.Empty, found);
        log.Expect(found.Count == 0, prefix + ".a24.static.queryEmptyClears");

        log.Expect(world.UnloadStatic(6101) == WriteStatus.Queued && world.TryGetStatic(west71, out _) && world.StaticSceneCount == 2, prefix + ".a24.static.unloadDeferred");
        log.Expect(world.Tick(1) == TickStatus.Published && world.StaticSceneCount == 1 && world.StaticEntityCount == 2,
            prefix + ".a24.static.unloadWestOnly");
        log.Expect(!world.TryGetStatic(west71, out _) && !world.TryGetStatic(west72, out _) && !world.TryGetStatic(6101, 71, out _),
            prefix + ".a24.static.unloadedKeysGone");
        log.Expect(world.TryGetStatic(east71, out StaticObjectView eastView) && eastView.Entity.WorldPosition == new Position(29, 0, 35) &&
            eastView.Cells.Length == 2, prefix + ".a24.static.eastUnaffected");
        log.Expect(world.UnloadStatic(999999) == WriteStatus.InvalidInput && world.StaticSceneCount == 1, prefix + ".a24.static.unloadMissingRejected");
        StaticScenePackage westReload = new(6101, StaticRow(71, new Position(30, 0, -2), staticBox, new BakedCell(3, -1)));
        log.Expect(world.ImportStatic(westReload) == WriteStatus.Queued && world.StaticSceneCount == 1 && !world.TryGetStatic(6101, 71, out _), prefix + ".a24.static.reloadDeferred");
        log.Expect(world.Tick(2) == TickStatus.Published && world.StaticSceneCount == 2 && world.StaticEntityCount == 3,
            prefix + ".a24.static.reimportSameScene");
        log.Expect(world.TryGetStatic(6101, 71, out StaticKey reloaded) && reloaded != west71 && !world.TryGetStatic(west71, out _) &&
            world.TryGetStatic(reloaded, out StaticObjectView reloadedView) && reloadedView.Cells.Length == 1, prefix + ".a24.static.reloadNewEpoch");

        TestStaticQueuedDuringCallback(provider, prefix, log);
    }

    private static void TestStaticQueuedDuringCallback(DeadlineProviderKind provider, string prefix, CheckLog log)
    {
        using PublicAoiWorld world = A24TestSupport.NewWorld(provider);
        EntityHandle first = world.Create(811, new Position(4, 0, 4), A24TestSupport.UnitBox);
        ObserverHandle observer = world.RegisterObserver(A24TestSupport.ViewAt(0, 0, 6, 0));
        world.Tick(0);
        StaticScenePackage queuedPackage = new(6201, StaticRow(81, new Position(12, 0, 4), new ShapeConfig(ShapeKind.Box, default, new Position(2, 2, 2), 0, 0), new BakedCell(1, 0)));
        int phase = 0;
        int sceneCountInside = -1;
        WriteStatus callStatus = WriteStatus.Conflict;
        long versionInside = -1;
        world.Changed += (obs, version, changes) =>
        {
            if (obs != observer)
            {
                return;
            }
            if (phase == 0)
            {
                callStatus = world.ImportStatic(queuedPackage);
                sceneCountInside = world.StaticSceneCount;
                versionInside = world.PublishedVersion;
                phase = 1;
            }
            else if (phase == 1)
            {
                callStatus = world.UnloadStatic(6201);
                sceneCountInside = world.StaticSceneCount;
                versionInside = world.PublishedVersion;
                phase = 2;
            }
        };
        long versionBefore = world.PublishedVersion;
        world.Create(812, new Position(4, 0, 4), A24TestSupport.UnitBox);
        log.Expect(phase == 0 && world.PublishedVersion == versionBefore, prefix + ".a24.static.noCallbackBeforeTrigger");
        world.Tick(1);
        log.Expect(callStatus == WriteStatus.Queued && sceneCountInside == 0 && world.StaticSceneCount == 0 && world.StaticVersion == 0,
            prefix + ".a24.static.callbackQueuesImport");
        log.Expect(versionInside == world.PublishedVersion, prefix + ".a24.static.callbackVersionSame");
        world.Tick(world.NowTick + 1);
        log.Expect(world.StaticSceneCount == 1 && world.StaticEntityCount == 1 && world.StaticVersion == 1 &&
            world.TryGetStatic(6201, 81, out _), prefix + ".a24.static.queuedImportAppliedNextTick");
        log.Expect(world.PublishedVersion == versionBefore + 2, prefix + ".a24.static.importNextVersion");

        world.Create(813, new Position(4, 0, 4), A24TestSupport.UnitBox);
        world.Tick(3);
        log.Expect(callStatus == WriteStatus.Queued && sceneCountInside == 1 && world.StaticSceneCount == 1, prefix + ".a24.static.callbackQueuesUnload");
        world.Tick(world.NowTick + 1);
        log.Expect(world.StaticSceneCount == 0 && world.StaticEntityCount == 0 && world.StaticVersion == 2 && !world.TryGetStatic(6201, 81, out _),
            prefix + ".a24.static.queuedUnloadAppliedNextTick");
    }

    private static bool FindById(PublicAoiWorld world, long id, Dictionary<long, EntityHandle> firstById, out EntityHandle handle)
    {
        if (FaultState.Has("lookup-empty"))
        {
            handle = default;
            return false;
        }
        if (FaultState.Has("lookup-stale") && firstById.TryGetValue(id, out EntityHandle stale))
        {
            handle = stale;
            return true;
        }
        return world.TryFindById(id, out handle);
    }

    private static EntityHandle CreateTracked(PublicAoiWorld world, long id, Position position, Dictionary<long, EntityHandle> firstById)
    {
        EntityHandle handle = world.Create(id, position, A24TestSupport.UnitBox);
        if (handle != default && !firstById.ContainsKey(id))
        {
            firstById[id] = handle;
        }
        return handle;
    }

    private static void TestIdentityAndDenseRows(DeadlineProviderKind provider, string prefix, CheckLog log)
    {
        using PublicAoiWorld w1 = A24TestSupport.NewWorld(provider, worldId: 7401, sessionId: 17);
        using PublicAoiWorld w2 = A24TestSupport.NewWorld(provider, worldId: 7402, sessionId: 19);
        Dictionary<long, EntityHandle> first1 = new();
        Dictionary<long, EntityHandle> first2 = new();
        EntityHandle a = CreateTracked(w1, 501, new Position(4, 0, 4), first1);
        EntityHandle b = CreateTracked(w1, 502, new Position(12, 0, 4), first1);
        EntityHandle c = CreateTracked(w1, 503, new Position(16, 0, 4), first1);
        log.Expect(a != default && b != default && c != default && a != b && b != c && a != c, prefix + ".a24.identity.createThree");
        log.Expect(w1.Diagnostics.DenseRowCount == 0 && !w1.TryFindById(501, out _) && !w1.TryGetPublishedEntity(a, out _), prefix + ".a24.identity.pendingHidden");
        log.Expect(w1.Tick(0) == TickStatus.Published, prefix + ".a24.identity.createTick");
        log.Expect(w1.Diagnostics.DenseRowCount == 3 && w1.Diagnostics.DenseTailSwapCount == 0 && w1.Diagnostics.DenseRemapFailureCount == 0, prefix + ".a24.identity.denseInitialThree");
        log.Expect(w1.Diagnostics.TryGetDenseHandle(0, out EntityHandle row0) && row0 == a &&
            w1.Diagnostics.TryGetDenseHandle(1, out EntityHandle row1) && row1 == b &&
            w1.Diagnostics.TryGetDenseHandle(2, out EntityHandle row2) && row2 == c, prefix + ".a24.identity.denseOrder");
        bool findOk = FindById(w1, 501, first1, out EntityHandle foundA) && foundA == a &&
            FindById(w1, 502, first1, out EntityHandle foundB) && foundB == b &&
            FindById(w1, 503, first1, out EntityHandle foundC) && foundC == c;
        log.Expect(findOk, prefix + ".a24.identity.findAfterCreate");
        log.Expect(!FindById(w1, 404, first1, out EntityHandle missing) && missing == default, prefix + ".a24.identity.findMissingFalse");

        long dupVersion = w1.PublishedVersion;
        EntityHandle duplicate = w1.Create(501, new Position(28, 0, 4), A24TestSupport.UnitBox);
        log.Expect(duplicate == default && FindById(w1, 501, first1, out EntityHandle stillA) && stillA == a &&
            w1.TryGetPublishedEntity(a, out HostEntitySnapshot dupSnap) && dupSnap.X == 4 && w1.Diagnostics.DenseRowCount == 3 &&
            w1.PublishedVersion == dupVersion, prefix + ".a24.identity.duplicateIdRejectedNoOverwrite");

        long swapsBefore = w1.Diagnostics.DenseTailSwapCount;
        WriteStatus removeMiddle = w1.Remove(b);
        log.Expect(w1.TryFindById(502, out EntityHandle pendingB) && pendingB == b && w1.Diagnostics.DenseRowCount == 3, prefix + ".a24.identity.removeDeferred");
        w1.Tick(1);
        log.Expect(removeMiddle == WriteStatus.Queued && w1.Diagnostics.DenseTailSwapCount == swapsBefore + 1 &&
            w1.Diagnostics.DenseRowCount == 2, prefix + ".a24.identity.removeMiddleTailSwap");
        log.Expect(w1.Diagnostics.TryGetDenseRow(a, out HotRow aRow) && aRow.DenseIndex == 0 && aRow.Handle == a &&
            w1.Diagnostics.TryGetDenseRow(c, out HotRow cRow) && cRow.DenseIndex == 1 && cRow.Handle == c &&
            w1.Diagnostics.TryGetDenseHandle(1, out EntityHandle tail) && tail == c &&
            !w1.Diagnostics.TryGetDenseRow(b, out _), prefix + ".a24.identity.tailSwapBindsOldHandle");
        log.Expect(!FindById(w1, 502, first1, out EntityHandle removedFind) && removedFind == default &&
            FindById(w1, 503, first1, out EntityHandle foundC2) && foundC2 == c, prefix + ".a24.identity.findReflectsRemoval");
        CellKey cellB = new(IndexLayer.Coarse, 1, 0);
        CellKey cellC = new(IndexLayer.Coarse, 2, 0);
        log.Expect(!A24TestSupport.CellHas(w1, cellB, b) && A24TestSupport.CellHas(w1, cellC, c), prefix + ".a24.identity.tailSwapBucketMembers");

        long writeBase = w1.PublishedVersion;
        WriteStatus tailWrite = w1.SetPosition(c, new Position(26, 0, 4));
        log.Expect(w1.TryGetPublishedEntity(c, out HostEntitySnapshot oldC) && oldC.X == 16, prefix + ".a24.identity.moveDeferred");
        w1.Tick(2);
        log.Expect(tailWrite == WriteStatus.Queued && w1.PublishedVersion == writeBase + 1 &&
            w1.TryGetPublishedEntity(c, out HostEntitySnapshot cSnap) && cSnap.X == 26 &&
            A24TestSupport.CellHas(w1, new CellKey(IndexLayer.Coarse, 3, 0), c) && !A24TestSupport.CellHas(w1, cellC, c),
            prefix + ".a24.identity.writeAfterTailSwap");
        log.Expect(FindById(w1, 503, first1, out EntityHandle afterWrite) && afterWrite == c &&
            w1.Diagnostics.TryGetDenseRow(c, out HotRow cRowAfter) && cRowAfter.DenseIndex == 1 && cRowAfter.Handle == c, prefix + ".a24.identity.identityStableAfterWrite");

        EntityHandle d = CreateTracked(w1, 504, new Position(12, 0, 4), first1);
        w1.Tick(3);
        log.Expect(d != default && w1.Diagnostics.DenseRowCount == 3 &&
            w1.Diagnostics.TryGetDenseHandle(2, out EntityHandle tailD) && tailD == d, prefix + ".a24.identity.addTailRow");

        EntityHandle oldA = a;
        log.Expect(w1.Remove(oldA) == WriteStatus.Queued && w1.TryFindById(501, out EntityHandle stillOld) && stillOld == oldA, prefix + ".a24.identity.removeOldDeferred");
        w1.Tick(4);
        log.Expect(!FindById(w1, 501, first1, out _), prefix + ".a24.identity.removeThenNotFound");
        EntityHandle newA = CreateTracked(w1, 501, new Position(4, 0, 4), first1);
        w1.Tick(5);
        log.Expect(newA != default && newA != oldA && newA.Generation > oldA.Generation && newA.Slot == oldA.Slot,
            prefix + ".a24.identity.respawnNewGeneration");
        log.Expect(FindById(w1, 501, first1, out EntityHandle foundNew) && foundNew == newA,
            prefix + ".a24.identity.respawnFindNewGeneration");
        long oldEffectVersion = w1.PublishedVersion;
        log.Expect(!w1.TryGetPublishedEntity(oldA, out _) && !w1.Diagnostics.TryGetDenseRow(oldA, out _),
            prefix + ".a24.identity.oldGenerationReadableGone");
        WriteStatus oldWrite = FaultState.Has("old-generation-alias")
            ? w1.SetPosition(newA, new Position(36, 0, 4))
            : w1.SetPosition(oldA, new Position(36, 0, 4));
        log.Expect(oldWrite == WriteStatus.InvalidHandle, prefix + ".a24.identity.oldGenerationRejected");
        WriteStatus oldRemove = FaultState.Has("old-generation-alias") ? w1.Remove(newA) : w1.Remove(oldA);
        log.Expect(oldRemove == WriteStatus.InvalidHandle, prefix + ".a24.identity.oldGenerationRemoveRejected");
        log.Expect(w1.PublishedVersion == oldEffectVersion && w1.TryGetPublishedEntity(newA, out HostEntitySnapshot newSnap) &&
            newSnap.X == 4 && FindById(w1, 501, first1, out EntityHandle stillNew) && stillNew == newA,
            prefix + ".a24.identity.oldHandleNoEffectOnNew");

        EntityHandle w2Same = CreateTracked(w2, 501, new Position(44, 0, 4), first2);
        w2.Tick(0);
        log.Expect(w2Same != default && w2Same.Owner == w2.Owner && w2Same.Owner != w1.Owner && w2Same != newA, prefix + ".a24.identity.sameIdOtherWorldOwnHandle");
        log.Expect(FindById(w1, 501, first1, out EntityHandle w1Lookup) && w1Lookup == newA &&
            FindById(w2, 501, first2, out EntityHandle w2Lookup) && w2Lookup == w2Same,
            prefix + ".a24.identity.sameIdScopedPerWorld");
        ObserverHandle w1Obs = w1.RegisterObserver(A24TestSupport.ViewAt(1, 0, 6, 0));
        w1.Tick(6);
        log.Expect(!w1.TryGetPublishedEntity(w2Same, out _) && w1.GetState(w1Obs, w2Same) == Zone.NotFound &&
            w1.SetPosition(w2Same, new Position(52, 0, 4)) == WriteStatus.InvalidHandle &&
            w1.Remove(w2Same) == WriteStatus.InvalidHandle, prefix + ".a24.identity.foreignWorldHandleRejected");
        log.Expect(w2.TryGetPublishedEntity(w2Same, out HostEntitySnapshot w2Snap) && w2Snap.X == 44, prefix + ".a24.identity.foreignRejectNoSideEffect");

        HashSet<EntityHandle> live = new();
        for (int i = 0; i < 3; i++)
        {
            bool available = i < w1.Diagnostics.DenseRowCount;
            EntityHandle h = default;
            bool rowOk = available && w1.Diagnostics.TryGetDenseHandle(i, out h) && h != default &&
                w1.Diagnostics.TryGetDenseRow(h, out HotRow back) && back.DenseIndex == i && back.Handle == h;
            log.Expect(rowOk, prefix + ".a24.identity.denseEnumerateConsistent." + i);
            if (rowOk)
            {
                live.Add(h);
            }
        }
        log.Expect(live.Count == 3 && live.Contains(newA) && live.Contains(c) && live.Contains(d) && w1.Diagnostics.DenseRemapFailureCount == 0, prefix + ".a24.identity.denseMembersSet");
        log.Expect(FindById(w1, 501, first1, out EntityHandle f1) && f1 == newA &&
            FindById(w1, 503, first1, out EntityHandle f3) && f3 == c &&
            FindById(w1, 504, first1, out EntityHandle f4) && f4 == d, prefix + ".a24.identity.allLiveLookupsAfterChurn");
    }
}
