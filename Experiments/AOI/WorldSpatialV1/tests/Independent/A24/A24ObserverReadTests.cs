using System;
using System.Collections.Generic;
using WorldSpatial.V1.Contracts;
using WorldSpatial.V1.Deadline;
using WorldSpatial.V1.Integration.Deadline;
using WorldSpatial.V1.Integration.PublicFacade;
using WorldSpatial.V1.Ports;

namespace Independent.A24;

/// <summary>A24 独立套件分册：E04 独立观察者生命周期与 E05 单查/批量读同版原子语义。</summary>
internal static partial class PublicFacadeSuite
{
    private static void TestObserverLifecycleAndReads(DeadlineProviderKind provider, string prefix, CheckLog log)
    {
        TestObserverLifecycle(provider, prefix, log);
        TestBulkReads(provider, prefix, log);
    }

    private static void TestObserverLifecycle(DeadlineProviderKind provider, string prefix, CheckLog log)
    {
        using PublicAoiWorld world = A24TestSupport.NewWorld(provider);
        log.Expect(world.ObserverCount == 0, prefix + ".a24.e04.initialNoObserver");
        EntityHandle first = world.Create(821, new Position(4, 0, 4), A24TestSupport.UnitBox);
        log.Expect(world.Diagnostics.DenseRowCount == 0 && !world.TryFindById(821, out _), prefix + ".a24.e04.entityDeferred");
        world.Tick(0);
        log.Expect(first != default && world.ObserverCount == 0 && world.Diagnostics.DenseRowCount == 1, prefix + ".a24.e04.entityDoesNotCreateObserver");
        ObserverHandle main = world.RegisterObserver(A24TestSupport.ViewAt(0, 0, 6, 0));
        ObserverHandle aux = world.RegisterObserver(A24TestSupport.ViewAt(1, 0, 6, 0));
        log.Expect(world.ObserverCount == 0 && world.GetVisible(main, Span<EntityHandle>.Empty).Status == ReadStatus.InvalidObserver, prefix + ".a24.e04.observerReservedHidden");
        world.Tick(1);
        log.Expect(main != default && aux != default && main != aux && world.ObserverCount == 2, prefix + ".a24.e04.registerTwoIndependent");
        log.Expect(world.TryFindById(821, out EntityHandle stillFirst) && stillFirst == first && world.Diagnostics.DenseRowCount == 1 &&
            world.ObserverCount == 2, prefix + ".a24.e04.observerDoesNotCreateEntity");
        EntityHandle second = world.Create(822, new Position(12, 0, 4), A24TestSupport.UnitBox);
        EntityHandle hidden = world.Create(823, new Position(20, 0, 4), A24TestSupport.UnitBox);
        world.Tick(2);
        A24TestSupport.CheckZone(world, main, first, Zone.Visible, log, prefix + ".a24.e04.mainFirstVisible");
        A24TestSupport.CheckZone(world, main, second, Zone.Hidden, log, prefix + ".a24.e04.mainSecondHidden");
        A24TestSupport.CheckZone(world, aux, first, Zone.Hidden, log, prefix + ".a24.e04.auxFirstHidden");
        A24TestSupport.CheckZone(world, aux, second, Zone.Visible, log, prefix + ".a24.e04.auxSecondVisible");
        long versionBeforeUpdate = world.PublishedVersion;
        WriteStatus updateAux = world.UpdateObserver(aux, A24TestSupport.ViewAt(2, 0, 6, 0));
        log.Expect(world.GetState(aux, second) == Zone.Visible && world.GetState(aux, hidden) == Zone.Hidden, prefix + ".a24.e04.oldViewUntilTick");
        world.Tick(3);
        log.Expect(updateAux == WriteStatus.Queued && world.ObserverCount == 2 && world.PublishedVersion == versionBeforeUpdate + 1 &&
            world.GetState(main, first) == Zone.Visible && world.GetState(main, second) == Zone.Hidden &&
            world.GetState(aux, second) == Zone.Hidden && world.GetState(aux, hidden) == Zone.Visible,
            prefix + ".a24.e04.updateOneIsolated");
        log.Expect(world.TryGetPublishedEntity(second, out HostEntitySnapshot secondSnap) && secondSnap.X == 12 &&
            world.TryGetPublishedEntity(hidden, out HostEntitySnapshot hiddenSnap) && hiddenSnap.X == 20, prefix + ".a24.e04.observerUpdateNoEntityChange");

        long versionBeforeRemoveObs = world.PublishedVersion;
        WriteStatus removeAux = world.RemoveObserver(aux);
        log.Expect(world.ObserverCount == 2 && world.GetState(aux, hidden) == Zone.Visible, prefix + ".a24.e04.removedViewStillCommitted");
        world.Tick(4);
        log.Expect(removeAux == WriteStatus.Queued && world.ObserverCount == 1 && world.PublishedVersion == versionBeforeRemoveObs + 1,
            prefix + ".a24.e04.removeObserverCountAndVersion");
        log.Expect(world.GetState(aux, first) == Zone.NotFound && world.GetState(aux, hidden) == Zone.NotFound &&
            world.GetVisible(aux, Span<EntityHandle>.Empty).Status == ReadStatus.InvalidObserver &&
            world.GetState(main, first) == Zone.Visible, prefix + ".a24.e04.removedObserverInvalidMainUntouched");
        log.Expect(world.TryGetPublishedEntity(first, out _) && A24TestSupport.CellHas(world, new CellKey(IndexLayer.Coarse, 0, 0), first),
            prefix + ".a24.e04.observerRemoveKeepsEntity");
        ObserverHandle replacement = world.RegisterObserver(A24TestSupport.ViewAt(0, 0, 6, 0));
        world.Tick(5);
        log.Expect(replacement != default && replacement != aux && world.ObserverCount == 2 &&
            world.GetState(aux, first) == Zone.NotFound && world.GetState(replacement, first) == Zone.Visible &&
            world.GetState(main, first) == Zone.Visible, prefix + ".a24.e04.newObserverAfterRemoveIsolated");
        WriteStatus removeEntity = world.Remove(first);
        world.Tick(6);
        log.Expect(removeEntity == WriteStatus.Queued && world.ObserverCount == 2 &&
            world.GetState(main, first) == Zone.NotFound && world.GetState(replacement, first) == Zone.NotFound &&
            !A24TestSupport.CellHas(world, new CellKey(IndexLayer.Coarse, 0, 0), first) &&
            world.GetState(main, second) == Zone.Hidden && world.GetState(replacement, second) == Zone.Hidden,
            prefix + ".a24.e04.entityRemoveDoesNotRemoveObserver");
    }

    private static ReadCount ReadVisibleWithFaultOption(PublicAoiWorld world, ObserverHandle observer, Span<EntityHandle> destination)
    {
        if (FaultState.Has("bulk-truncate"))
        {
            EntityHandle[] temp = new EntityHandle[Math.Max(1, destination.Length + 1)];
            ReadCount full = world.GetVisible(observer, temp);
            int written = Math.Min(destination.Length, full.Written);
            for (int i = 0; i < written; i++)
            {
                destination[i] = temp[i];
            }
            return new ReadCount(ReadStatus.Complete, full.Written, written, full.Version);
        }
        return world.GetVisible(observer, destination);
    }

    private static void TestBulkReads(DeadlineProviderKind provider, string prefix, CheckLog log)
    {
        using PublicAoiWorld world = A24TestSupport.NewWorld(provider);
        EntityHandle visibleA = world.Create(831, new Position(26, 0, 19), A24TestSupport.UnitBox);
        EntityHandle visibleB = world.Create(832, new Position(34, 0, 19), A24TestSupport.UnitBox);
        EntityHandle preloadEntity = world.Create(833, new Position(42, 0, 19), A24TestSupport.UnitBox);
        EntityHandle hiddenEntity = world.Create(834, new Position(60, 0, 19), A24TestSupport.UnitBox);
        ObserverHandle observer = world.RegisterObserver(new ViewSpec(new ViewRect(24, 16, 39.999, 23.999), new ViewRect(40, 16, 47.999, 23.999)));
        ObserverHandle emptyObserver = world.RegisterObserver(new ViewSpec(new ViewRect(72, 72, 79.999, 79.999), new ViewRect(80, 72, 87.999, 79.999)));
        log.Expect(world.GetState(observer, visibleA) == Zone.NotFound, prefix + ".a24.e05.prepublishHidden");
        world.Tick(0);
        log.Expect(visibleA != default && visibleB != default && preloadEntity != default && hiddenEntity != default &&
            observer != default && emptyObserver != default, prefix + ".a24.e05.setup");
        log.Expect(world.GetState(observer, visibleA) == Zone.Visible && world.GetState(observer, visibleB) == Zone.Visible &&
            world.GetState(observer, preloadEntity) == Zone.Preload && world.GetState(observer, hiddenEntity) == Zone.Hidden,
            prefix + ".a24.e05.stateTruth");
        ObserverHandle invalidObserver = new(world.Owner, 77, 5);
        EntityHandle foreignEntity = new(new WorldSession(world.Owner.WorldId + 77, world.Owner.SessionId), 0, 1);
        log.Expect(world.GetState(invalidObserver, visibleA) == Zone.NotFound &&
            world.GetState(observer, default) == Zone.NotFound &&
            world.GetState(observer, foreignEntity) == Zone.NotFound, prefix + ".a24.e05.singleInvalidNotFound");

        long version = world.PublishedVersion;
        long readsBefore = world.Diagnostics.SubscriptionCellReads;
        EntityHandle sentinel = new(world.Owner, 99, 999);
        EntityHandle[] one = new[] { sentinel };
        ReadCount insufficient = ReadVisibleWithFaultOption(world, observer, one);
        log.Expect(insufficient.Status == ReadStatus.InsufficientCapacity && insufficient.Required == 2 && insufficient.Written == 0 &&
            insufficient.Version == version && one[0] == sentinel, prefix + ".a24.e05.visibleInsufficientAtomic");
        EntityHandle[] exact = new[] { sentinel, sentinel };
        ReadCount visibleExact = ReadVisibleWithFaultOption(world, observer, exact);
        HashSet<EntityHandle> exactSet = new();
        for (int i = 0; i < visibleExact.Written; i++)
        {
            exactSet.Add(exact[i]);
        }
        log.Expect(visibleExact.Status == ReadStatus.Complete && visibleExact.Required == 2 && visibleExact.Written == 2 &&
            visibleExact.Version == version && exactSet.Count == 2 && exactSet.Contains(visibleA) && exactSet.Contains(visibleB),
            prefix + ".a24.e05.visibleExactSet");
        EntityHandle[] extra = new[] { sentinel, sentinel, sentinel, sentinel };
        ReadCount visibleExtra = ReadVisibleWithFaultOption(world, observer, extra);
        HashSet<EntityHandle> extraSet = new();
        for (int i = 0; i < visibleExtra.Written; i++)
        {
            extraSet.Add(extra[i]);
        }
        log.Expect(visibleExtra.Status == ReadStatus.Complete && visibleExtra.Required == 2 && visibleExtra.Written == 2 &&
            visibleExtra.Version == version && extraSet.SetEquals(exactSet) && extra[2] == sentinel && extra[3] == sentinel,
            prefix + ".a24.e05.visibleExtraCapacityUntouched");

        ReadCount preloadEmpty = world.GetPreload(observer, Span<EntityHandle>.Empty);
        log.Expect(preloadEmpty.Status == ReadStatus.InsufficientCapacity && preloadEmpty.Required == 1 && preloadEmpty.Written == 0 &&
            preloadEmpty.Version == version, prefix + ".a24.e05.preloadInsufficientEmptyBuffer");
        EntityHandle[] preloadOne = new[] { sentinel };
        ReadCount preloadExact = world.GetPreload(observer, preloadOne);
        log.Expect(preloadExact.Status == ReadStatus.Complete && preloadExact.Required == 1 && preloadExact.Written == 1 &&
            preloadExact.Version == version && preloadOne[0] == preloadEntity, prefix + ".a24.e05.preloadExactSet");
        EntityHandle[] preloadExtra = new[] { sentinel, sentinel, sentinel };
        ReadCount preloadMore = world.GetPreload(observer, preloadExtra);
        log.Expect(preloadMore.Status == ReadStatus.Complete && preloadMore.Required == 1 && preloadMore.Written == 1 &&
            preloadExtra[0] == preloadEntity && preloadExtra[1] == sentinel && preloadExtra[2] == sentinel,
            prefix + ".a24.e05.preloadExtraCapacityUntouched");

        EntityHandle[] emptyBuffer = new[] { sentinel, sentinel, sentinel };
        ReadCount emptyVisible = world.GetVisible(emptyObserver, emptyBuffer);
        ReadCount emptyPreload = world.GetPreload(emptyObserver, emptyBuffer);
        log.Expect(emptyVisible.Status == ReadStatus.Complete && emptyVisible.Required == 0 && emptyVisible.Written == 0 &&
            emptyVisible.Version == version && emptyPreload.Status == ReadStatus.Complete && emptyPreload.Required == 0 &&
            emptyPreload.Written == 0 && emptyPreload.Version == version && emptyBuffer[0] == sentinel, prefix + ".a24.e05.emptyCompleteZero");
        EntityHandle[] invalidBuffer = new[] { sentinel, sentinel };
        ReadCount invalidVisible = world.GetVisible(invalidObserver, invalidBuffer);
        ReadCount invalidPreload = world.GetPreload(invalidObserver, invalidBuffer);
        log.Expect(invalidVisible.Status == ReadStatus.InvalidObserver && invalidVisible.Required == 0 && invalidVisible.Written == 0 &&
            invalidVisible.Version == version && invalidPreload.Status == ReadStatus.InvalidObserver && invalidPreload.Required == 0 &&
            invalidPreload.Written == 0 && invalidPreload.Version == version && invalidBuffer[0] == sentinel && invalidBuffer[1] == sentinel,
            prefix + ".a24.e05.invalidObserverAtomicSameVersion");

        EntityHandle[] singleTruthVisible = new[] { visibleA, visibleB, preloadEntity, hiddenEntity };
        HashSet<EntityHandle> truthVisible = new();
        HashSet<EntityHandle> truthPreload = new();
        foreach (EntityHandle candidate in singleTruthVisible)
        {
            Zone zone = world.GetState(observer, candidate);
            if (zone == Zone.Visible)
            {
                truthVisible.Add(candidate);
            }
            else if (zone == Zone.Preload)
            {
                truthPreload.Add(candidate);
            }
        }
        bool bulkMatchesSingle = truthVisible.SetEquals(exactSet) && truthPreload.Count == 1 && truthPreload.Contains(preloadEntity) &&
            !truthVisible.Contains(preloadEntity) && !truthPreload.Contains(visibleA) && !truthVisible.Contains(hiddenEntity);
        log.Expect(bulkMatchesSingle, prefix + ".a24.e05.batchEqualsSingleTruth");
        log.Expect(world.Diagnostics.SubscriptionCellReads == readsBefore, prefix + ".a24.e05.noWorldScanReadsStable");

        long removeVersionBefore = world.PublishedVersion;
        WriteStatus removeStatus = world.Remove(visibleA);
        log.Expect(world.GetState(observer, visibleA) == Zone.Visible && world.PublishedVersion == removeVersionBefore, prefix + ".a24.e05.oldBeforeRemoveTick");
        world.Tick(1);
        log.Expect(removeStatus == WriteStatus.Queued && world.PublishedVersion == removeVersionBefore + 1 &&
            world.GetState(observer, visibleA) == Zone.NotFound, prefix + ".a24.e05.removeUpdatesState");
        EntityHandle[] afterRemove = new[] { sentinel };
        ReadCount afterRemoveCount = ReadVisibleWithFaultOption(world, observer, afterRemove);
        log.Expect(afterRemoveCount.Status == ReadStatus.Complete && afterRemoveCount.Required == 1 && afterRemoveCount.Written == 1 &&
            afterRemoveCount.Version == world.PublishedVersion && afterRemove[0] == visibleB,
            prefix + ".a24.e05.afterRemoveBatchExcludesDead");
    }
}
