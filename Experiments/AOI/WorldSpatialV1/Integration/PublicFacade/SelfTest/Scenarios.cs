using System;
using System.Collections.Generic;
using WorldSpatial.V1.Contracts;
using WorldSpatial.V1.Deadline;
using WorldSpatial.V1.Deadline.EntityDue;
using WorldSpatial.V1.Integration.Deadline;
using WorldSpatial.V1.Integration.PublicFacade;
using WorldSpatial.V1.Storage.Rows;
using WorldSpatial.V1.Membership.LayerRouter;
using WorldSpatial.V1.Ports;
using WorldSpatial.V1.Prediction.Safety;
using WorldSpatial.V1.StaticIndex;

namespace A24SelfTest;

/// <summary>A24 作者自测场景（第一组）：静态入口、稳定身份与尾换、位姿计划分离、独立观察者及单查批读。</summary>
internal static partial class Program
{
    private static void StaticScenario(DeadlineProviderKind provider, string fault)
    {
        using FaultWorld world = NewWorld(provider, DefaultOptions(), fault);
        EntityHandle dynamicEntity = world.Create(2001, new Position(4, 0, 4), Box(1));
        ObserverHandle observer = world.RegisterObserver(View(0, 0));
        Ok(world.GetState(observer, dynamicEntity) == Zone.NotFound, "static.setupNotPublished");
        world.Tick(0);
        int denseBefore = world.Diagnostics.DenseRowCount;
        int observerCountBefore = world.ObserverCount;
        long publishedBefore = world.PublishedVersion;
        long staticVersionBefore = world.StaticVersion;
        int staticBucketsBefore = world.StaticBucketCount;
        int staticLargeBefore = world.StaticLargeCount;

        StaticEntity a1 = new StaticEntity(1, new Position(12, 0, 12), Box(8));
        StaticEntity a2 = new StaticEntity(2, new Position(44, 0, 44), Box(4));
        TestStaticPackage packageA = new TestStaticPackage(
            1,
            new[] { a1, a2 },
            new[] { new[] { BC(1, 1), BC(2, 1) }, new[] { BC(5, 5) } },
            new[] { Array.Empty<Position>(), Array.Empty<Position>() },
            new[] { Array.Empty<int>(), Array.Empty<int>() });
        StaticEntity b1 = new StaticEntity(1, new Position(4, 0, 4), Box(8));
        BakedCell[] lCells = new[] { BC(0, 0), BC(1, 0), BC(2, 0), BC(0, 1), BC(0, 2) };
        TestStaticPackage packageB = new TestStaticPackage(
            2,
            new[] { b1 },
            new[] { lCells },
            new[] { Array.Empty<Position>() },
            new[] { Array.Empty<int>() });

        Ok(world.ImportStatic(packageA) == WriteStatus.Queued, "static.importAQueued");
        Ok(world.ImportStatic(packageB) == WriteStatus.Queued, "static.importBQueued");
        Ok(world.StaticSceneCount == 0 && world.StaticVersion == staticVersionBefore && world.PublishedVersion == publishedBefore, "static.stagedBothInvisible");
        Ok(world.StaticEntityCount == 0 && world.StaticBucketCount == staticBucketsBefore && world.StaticLargeCount == staticLargeBefore, "static.stagedEntityBucketCountsInvisible");
        Ok(!world.TryGetStatic(1, 1, out StaticKey pendingA1) && pendingA1 == default &&
            !world.TryGetStatic(1, 2, out StaticKey pendingA2) && pendingA2 == default &&
            !world.TryGetStatic(2, 1, out StaticKey pendingB1) && pendingB1 == default, "static.stagedKeysInvisible");
        BakedCell[] everyImportedCell = new[] { BC(0, 0), BC(1, 0), BC(2, 0), BC(0, 1), BC(0, 2), BC(1, 1), BC(2, 1), BC(5, 5) };
        HashSet<StaticKey> pendingFound = new();
        world.QueryStaticCells(everyImportedCell, pendingFound);
        Ok(pendingFound.Count == 0, "static.stagedBucketsInvisible");
        world.Tick(1);
        Ok(world.StaticSceneCount == 2, "static.importCounts");
        Ok(world.StaticEntityCount == 3, "static.entityCount");
        Ok(world.StaticVersion == staticVersionBefore + 1, "static.versionAdvanced");

        HashSet<StaticKey> found = new();
        world.QueryStaticCells(new[] { BC(1, 1) }, found);
        Ok(found.Count == 1, "static.queryCellOnePackage");
        StaticKey keyA1;
        StaticKey keyB1;
        Ok(world.TryGetStatic(1, 1, out keyA1), "static.resolveA1");
        Ok(world.TryGetStatic(2, 1, out keyB1), "static.resolveB1");
        Ok(keyA1 != keyB1 && keyA1.SceneId == 1 && keyB1.SceneId == 2, "static.sameLocalDifferentPackage");
        Ok(found.Contains(keyA1), "static.queryReturnsA1");
        Ok(world.TryGetStatic(1, 2, out StaticKey keyA2) && keyA2.SceneId == 1 && keyA2 != keyA1, "static.resolveA2");
        world.QueryStaticCells(everyImportedCell, pendingFound);
        Ok(pendingFound.SetEquals(new[] { keyA1, keyA2, keyB1 }), "static.publishedAllImportedBuckets");
        found.Clear();
        world.QueryStaticCells(lCells, found);
        Ok(found.Count == 1 && found.Contains(keyB1), "static.crossSeamOneIdentity");
        found.Clear();
        world.QueryStaticCells(new[] { BC(1, 1) }, found);
        Ok(!found.Contains(keyB1), "static.sameLocalNotMixed");
        StaticObjectView viewA1;
        Ok(world.TryGetStatic(keyA1, out viewA1) && viewA1.CellCount == 2 && viewA1.Entity.LocalId == 1, "static.viewA1Cells");
        Ok(world.PublishedVersion == publishedBefore + 1, "static.oneWorldVersionForBothImports");
        Ok(world.Diagnostics.DenseRowCount == denseBefore && world.ObserverCount == observerCountBefore, "static.noDynamicOrObserverCreated");
        EntityHandle noDynamic;
        Ok(!world.TryFindById(1, out noDynamic) && noDynamic == default, "static.localIdNotDynamic");
        Ok(world.GetState(observer, dynamicEntity) == Zone.Visible, "static.dynamicZoneUnchanged");

        Ok(world.UnloadStatic(1) == WriteStatus.Queued, "static.unloadAQueued");
        Ok(world.StaticSceneCount == 2 && world.TryGetStatic(1, 1, out _), "static.pendingUnloadStillReadable");
        world.Tick(2);
        Ok(world.StaticSceneCount == 1 && world.StaticEntityCount == 1, "static.unloadOnlyOnePackage");
        StaticKey removedKey;
        Ok(!world.TryGetStatic(1, 1, out removedKey), "static.unloadResolvedGone");
        StaticKey stillB;
        Ok(world.TryGetStatic(2, 1, out stillB) && stillB == keyB1, "static.otherPackageUnaffected");
        found.Clear();
        world.QueryStaticCells(new[] { BC(1, 1) }, found);
        Ok(found.Count == 0, "static.unloadedCellsGone");
        found.Clear();
        world.QueryStaticCells(lCells, found);
        Ok(found.Count == 1 && found.Contains(keyB1), "static.otherPackageStillQueryable");
        Ok(world.GetState(observer, dynamicEntity) == Zone.Visible, "static.dynamicStillVisible");

        long staticVersionAfterUnload = world.StaticVersion;
        world.Create(2002, new Position(12, 0, 12), Box(1));
        world.SetPosition(dynamicEntity, new Position(12, 0, 12));
        world.Tick(3);
        Ok(world.StaticVersion == staticVersionAfterUnload && world.StaticEntityCount == 1, "static.unaffectedByDynamic");
        found.Clear();
        world.QueryStaticCells(new[] { BC(1, 1) }, found);
        Ok(found.Count == 0, "static.queryDoesNotSeeDynamic");
        Ok(world.ObserverCount == observerCountBefore && world.Diagnostics.DenseRowCount == denseBefore + 1, "static.entrySeparation");
    }

    private static void IdentityScenario(DeadlineProviderKind provider, string fault)
    {
        using FaultWorld world = NewWorld(provider, DefaultOptions(), fault);
        using FaultWorld other = NewWorld(provider, DefaultOptions(), "none");
        ObserverHandle observer = world.RegisterObserver(ViewWithPreload(1, 1, 2, 1));
        EntityHandle a = world.Create(101, new Position(12, 0, 12), Box(1));
        EntityHandle b = world.Create(102, new Position(12, 0, 14), Box(1));
        EntityHandle c = world.Create(103, new Position(20, 0, 12), Box(1));
        Ok(a != default && b != default && c != default && a != b && b != c, "identity.createThree");
        EntityHandle foundA;
        Ok(!world.TryGetPublishedEntity(a, out _) && !world.TryFindById(101, out _) && world.GetVisible(observer, Span<EntityHandle>.Empty).Status == ReadStatus.InvalidObserver, "identity.pendingNotInPublishedWorld");
        world.Tick(0);
        bool hasA = world.TryFindById(101, out foundA);
        Ok(hasA && foundA == a, "identity.lookupAfterCreate");
        EntityHandle foundB;
        EntityHandle foundC;
        Ok(world.TryFindById(102, out foundB) && foundB == b, "identity.lookupMiddle");
        Ok(world.TryFindById(103, out foundC) && foundC == c, "identity.lookupTail");
        Ok(world.Diagnostics.DenseRowCount == 3, "identity.denseThree");
        HotRow rowA;
        HotRow rowB;
        HotRow rowC;
        Ok(world.Diagnostics.TryGetDenseRow(a, out rowA) && rowA.DenseIndex == 0 && rowA.Handle == a, "identity.rowA");
        Ok(world.Diagnostics.TryGetDenseRow(b, out rowB) && rowB.DenseIndex == 1, "identity.rowB");
        Ok(world.Diagnostics.TryGetDenseRow(c, out rowC) && rowC.DenseIndex == 2, "identity.rowC");
        Ok(world.GetState(observer, a) == Zone.Visible && world.GetState(observer, b) == Zone.Visible && world.GetState(observer, c) == Zone.Preload, "identity.initialZones");
        ReadCount readCount;
        List<EntityHandle> initialCell = ReadCell(world, Key(IndexLayer.Coarse, 1, 1), out readCount);
        Ok(SameHandleSet(initialCell, a, b), "identity.initialBucketMembers");
        List<EntityHandle> preloadCell = ReadCell(world, Key(IndexLayer.Coarse, 2, 1), out readCount);
        Ok(SameHandleSet(preloadCell, c), "identity.initialPreloadBucket");

        Ok(world.Remove(b) == WriteStatus.Queued, "identity.removeMiddleQueued");
        Ok(world.GetState(observer, b) == Zone.Visible, "identity.pendingRemoveOldState");
        world.Tick(1);
        Ok(world.Diagnostics.DenseRowCount == 2 && world.Diagnostics.DenseTailSwapCount == 1, "identity.tailSwapCount");
        EntityHandle gone;
        Ok(!world.TryFindById(102, out gone) && gone == default, "identity.removedLookupGone");
        EntityHandle foundC2;
        Ok(world.TryFindById(103, out foundC2) && foundC2 == c, "identity.tailSameHandleAfterSwap");
        HotRow rowC2;
        Ok(world.Diagnostics.TryGetDenseRow(c, out rowC2) && rowC2.DenseIndex == 1, "identity.tailMovedToMiddleRow");
        EntityHandle rowOne;
        Ok(world.Diagnostics.TryGetDenseHandle(1, out rowOne) && rowOne == c, "identity.denseHandleAtMiddle");
        HotRow rowA2;
        Ok(world.Diagnostics.TryGetDenseRow(a, out rowA2) && rowA2.DenseIndex == 0, "identity.frontRowStable");
        Ok(world.GetState(observer, c) == Zone.Preload, "identity.tailZoneAfterSwap");
        List<EntityHandle> cellAfterRemove = ReadCell(world, Key(IndexLayer.Coarse, 1, 1), out readCount);
        Ok(SameHandleSet(cellAfterRemove, a), "identity.bucketRemovedMiddleOnly");
        List<EntityHandle> preloadAfterRemove = ReadCell(world, Key(IndexLayer.Coarse, 2, 1), out readCount);
        Ok(SameHandleSet(preloadAfterRemove, c), "identity.bucketTailStillInCell");

        long versionBeforeMove = world.PublishedVersion;
        Ok(world.SetPosition(c, new Position(12, 0, 12)) == WriteStatus.Queued, "identity.tailSwapWriteQueued");
        Ok(world.PublishedVersion == versionBeforeMove && world.GetState(observer, c) == Zone.Preload, "identity.beforeMoveTickStillPreload");
        world.Tick(2);
        Ok(world.PublishedVersion > versionBeforeMove, "identity.tailSwapMovePublished");
        Ok(world.GetState(observer, c) == Zone.Visible, "identity.tailSwapWriteReadable");
        Ok(world.TryFindById(103, out foundC) && foundC == c, "identity.tailLogicalIdentityStable");
        List<EntityHandle> movedCell = ReadCell(world, Key(IndexLayer.Coarse, 1, 1), out readCount);
        Ok(SameHandleSet(movedCell, a, c), "identity.bucketMembershipChanged");
        List<EntityHandle> oldPreloadCell = ReadCell(world, Key(IndexLayer.Coarse, 2, 1), out readCount);
        Ok(oldPreloadCell.Count == 0, "identity.oldPreloadBucketCleared");
        HotRow rowC3;
        Ok(world.Diagnostics.TryGetDenseRow(c, out rowC3) && rowC3.DenseIndex == 1, "identity.tailRowAfterMove");

        EntityHandle duplicate = world.Create(101, new Position(4, 0, 4), Box(1));
        Ok(duplicate == default, "identity.duplicateIdRejected");
        Ok(world.TryFindById(101, out foundA) && foundA == a, "identity.duplicateDoesNotOverwrite");
        Ok(world.Diagnostics.DenseRowCount == 2 && world.Diagnostics.DenseRemapFailureCount == 0, "identity.duplicateNoDenseAppend");
        HostEntitySnapshot dupSnap;
        Ok(world.TryGetPublishedEntity(a, out dupSnap) && Math.Abs(dupSnap.X - 12) < 1e-9, "identity.duplicateStateUnchanged");

        Ok(world.Remove(a) == WriteStatus.Queued, "identity.removeFrontQueued");
        world.Tick(3);
        Ok(world.Diagnostics.DenseRowCount == 1 && world.Diagnostics.DenseTailSwapCount == 2, "identity.secondTailSwapCount");
        HotRow rowC4;
        Ok(world.Diagnostics.TryGetDenseRow(c, out rowC4) && rowC4.DenseIndex == 0, "identity.tailMovedToFront");
        EntityHandle goneA;
        Ok(!world.TryFindById(101, out goneA) && goneA == default, "identity.deadLookupGone");
        EntityHandle reborn = world.Create(101, new Position(12, 0, 12), Box(1));
        Ok(reborn != default && reborn != a && reborn.Generation > a.Generation, "identity.respawnNewGeneration");
        EntityHandle resolved;
        world.Tick(4);
        bool resolvedOk = world.TryFindById(101, out resolved);
        Ok(resolvedOk && resolved == reborn, "identity.respawnLookupNewGeneration");
        HotRow newRow;
        Ok(world.Diagnostics.DenseRowCount == 2 && world.Diagnostics.TryGetDenseRow(reborn, out newRow) && newRow.DenseIndex == 1, "identity.respawnDenseAppend");
        Ok(world.GetState(observer, reborn) == Zone.Visible, "identity.respawnReadable");
        Ok(world.GetState(observer, a) == Zone.NotFound, "identity.oldGenerationNotFound");
        Ok(world.SetPosition(a, new Position(20, 0, 12)) == WriteStatus.InvalidHandle, "identity.oldHandleWriteRejected");
        Ok(world.Remove(a) == WriteStatus.InvalidHandle, "identity.oldHandleRemoveRejected");
        Ok(world.GetState(observer, a) == Zone.NotFound, "identity.oldHandleQueryRejected");
        HostEntitySnapshot rebornSnap;
        Ok(world.TryGetPublishedEntity(reborn, out rebornSnap) && Math.Abs(rebornSnap.X - 12) < 1e-9 && rebornSnap.Shape == Box(1), "identity.oldOperationsDoNotPolluteNew");

        EntityHandle secondA = other.Create(101, new Position(4, 0, 4), Box(1));
        other.Tick(0);
        EntityHandle inA;
        EntityHandle inB;
        Ok(world.TryFindById(101, out inA) && inA == reborn && inA.Owner == world.Owner, "identity.worldALookupOwnHandle");
        Ok(other.TryFindById(101, out inB) && inB == secondA && inB.Owner == other.Owner && inA != inB, "identity.worldBLookupOwnHandle");
        Ok(world.SetPosition(secondA, new Position(12, 0, 12)) == WriteStatus.InvalidHandle, "identity.crossWorldWriteRejected");
        Ok(world.Remove(secondA) == WriteStatus.InvalidHandle, "identity.crossWorldRemoveRejected");
        ObserverHandle otherObserver = other.RegisterObserver(View(0, 0));
        other.Tick(1);
        Ok(world.GetState(observer, secondA) == Zone.NotFound, "identity.crossWorldStateRejected");
        HostEntitySnapshot otherSnap;
        Ok(other.TryGetPublishedEntity(secondA, out otherSnap) && Math.Abs(otherSnap.X - 4) < 1e-9, "identity.crossWorldOtherIntact");
        Ok(other.GetState(otherObserver, secondA) == Zone.Visible, "identity.crossWorldOtherReadable");
        Ok(world.TryGetPublishedEntity(reborn, out rebornSnap) && Math.Abs(rebornSnap.X - 12) < 1e-9, "identity.worldAStillIntact");
    }

    private static void PosePlanScenario(DeadlineProviderKind provider, string fault)
    {
        using (FaultWorld world = NewWorld(provider, DefaultOptions(), fault))
        {
            ObserverHandle west = world.RegisterObserver(View(0, 0));
            ObserverHandle east = world.RegisterObserver(View(1, 0));
            List<CallbackRecord> records = new();
            world.Changed += (observer, version, changes) =>
            {
                records.Add(new CallbackRecord(observer, version, changes.ToArray()));
            };
            EntityHandle moving = world.Create(201, new Position(7.1, 0, 4), Box(1));
            EntityHandle idle = world.Create(202, new Position(3, 0, 4), Box(1));
            Ok(moving != default && idle != default, "pose.createTwo");
            Ok(world.GetState(west, moving) == Zone.NotFound, "pose.baselinePendingInvisible");


            long predictionsBefore = world.BoundaryPredictionCount;
            long issuedBefore = world.IssuedCertificateCount;
            Ok(world.SetMotion(moving, Plan(5, 0, 200, 1)) == WriteStatus.Queued, "pose.setMotionQueued");
            world.Tick(0);
            Ok(world.GetState(west, moving) == Zone.Visible && world.GetState(west, idle) == Zone.Visible, "pose.baselineWestVisibleBoth");
            Ok(world.GetState(east, moving) == Zone.Hidden && world.GetState(east, idle) == Zone.Hidden, "pose.baselineEastHiddenBoth");
            Ok(world.BoundaryPredictionCount > predictionsBefore, "pose.setMotionPredicts");
            Ok(world.IssuedCertificateCount > issuedBefore, "pose.setMotionIssuesCertificate");
            SafetyCertificate cert1;
            Ok(world.TryGetCertificate(moving, out cert1) && cert1.Plan.Revision == 1 && cert1.ExpiresTick == 80, "pose.certRevision1Due80");
            EntityAppointment appt1;
            Ok(world.TryGetAppointment(moving, out appt1) && appt1.MotionRevision == 1 && appt1.DueTick == 80, "pose.appointmentDue80");
            long versionAfterMotion = world.PublishedVersion;
            Ok(world.Tick(39) == TickStatus.Unchanged && world.NowTick == 39, "pose.tick39AdvancesNoPublish");
            Ok(world.ProcessedDueCount == 0, "pose.tick40NoDue");
            Ok(world.GetState(west, moving) == Zone.Visible, "pose.tick40StillVisible");

            long poseOnlyBefore = world.PoseOnlySampleCount;
            long predictionsBeforePos = world.BoundaryPredictionCount;
            long issuedBeforePos = world.IssuedCertificateCount;
            int recordsBeforePos = records.Count;
            Ok(world.SetPosition(moving, new Position(7.3, 0, 4)) == WriteStatus.Queued, "pose.onPathSetPositionQueued");
            Ok(world.TryGetPublishedEntity(moving, out HostEntitySnapshot oldPose) && Math.Abs(oldPose.X - 7.1) < 1e-9, "pose.onPathStillOldBeforeTick");
            world.Tick(40);
            HostEntitySnapshot movingSnap;
            Ok(world.TryGetPublishedEntity(moving, out movingSnap) && Math.Abs(movingSnap.X - 7.3) < 1e-9, "pose.onPathWrotePosition");
            EntityAppointment apptAfterPos;
            SafetyCertificate certAfterPos;
            Ok(world.TryGetAppointment(moving, out apptAfterPos) && apptAfterPos.MotionRevision == 1 && apptAfterPos.DueTick == appt1.DueTick && apptAfterPos.AppointmentRevision == appt1.AppointmentRevision, "pose.onPathNoRekey");
            Ok(world.TryGetCertificate(moving, out certAfterPos) && certAfterPos.ExpiresTick == cert1.ExpiresTick && certAfterPos.Plan.Revision == 1, "pose.onPathNoReissue");
            Ok(world.PoseOnlySampleCount == poseOnlyBefore + 1 && world.BoundaryPredictionCount == predictionsBeforePos && world.IssuedCertificateCount == issuedBeforePos, "pose.onPathPoseOnlyCounters");
            Ok(world.PublishedVersion == versionAfterMotion + 1, "pose.onPathOnePoseVersionNoZoneEvent");
            Ok(records.Count == recordsBeforePos, "pose.onPathNoObserverEvent");
            HostEntitySnapshot idleSnap;
            Ok(world.TryGetPublishedEntity(idle, out idleSnap) && Math.Abs(idleSnap.X - 3) < 1e-9 && !idleSnap.HasPlan, "pose.otherEntityUnaffected");

            long predictionsBeforePlan2 = world.BoundaryPredictionCount;
            long issuedBeforePlan2 = world.IssuedCertificateCount;
            Ok(world.SetMotion(moving, Plan(1, 0, 300, 2)) == WriteStatus.Queued, "pose.setMotionRev2Queued");
            world.Tick(41);
            SafetyCertificate cert2;
            Ok(world.TryGetCertificate(moving, out cert2) && cert2.Plan.Revision == 2, "pose.certRevision2");
            EntityAppointment appt2;
            Ok(world.TryGetAppointment(moving, out appt2) && appt2.MotionRevision == 2 && appt2.DueTick > 40, "pose.ticketReplaced");
            Ok(appt2.AppointmentRevision > appt1.AppointmentRevision && appt2.DueTick != appt1.DueTick, "pose.oldTicketInvalidated");
            Ok(world.BoundaryPredictionCount > predictionsBeforePlan2 && world.IssuedCertificateCount > issuedBeforePlan2, "pose.setMotionRev2Counters");

            int recordsBeforeCross = records.Count;
            long versionBeforeCross = world.PublishedVersion;
            Ok(world.SetPosition(moving, new Position(12.5, 0, 4)) == WriteStatus.Queued, "pose.crossSetPositionQueued");
            world.Tick(42);
            Ok(world.PublishedVersion > versionBeforeCross, "pose.crossPublished");
            Ok(world.GetState(west, moving) == Zone.Hidden && world.GetState(east, moving) == Zone.Visible, "pose.crossZones");
            CallbackRecord westCross = FindRecord(records, recordsBeforeCross, west, world.PublishedVersion);
            CallbackRecord eastCross = FindRecord(records, recordsBeforeCross, east, world.PublishedVersion);
            Ok(westCross != null && westCross.Changes.Length == 1 && westCross.Changes[0].Entity == moving && westCross.Changes[0].Old == Zone.Visible && westCross.Changes[0].New == Zone.Hidden, "pose.crossWestNet");
            Ok(eastCross != null && eastCross.Changes.Length == 1 && eastCross.Changes[0].Old == Zone.Hidden && eastCross.Changes[0].New == Zone.Visible, "pose.crossEastNet");
            Ok(CountRecords(records, west, world.PublishedVersion) == 1 && CountRecords(records, east, world.PublishedVersion) == 1, "pose.crossOneBatchEach");
            SafetyCertificate certAfterCross;
            Ok(!world.TryGetCertificate(moving, out certAfterCross), "pose.crossOldProofRevoked");
            EntityAppointment apptAfterCross;
            Ok(!world.TryGetAppointment(moving, out apptAfterCross), "pose.crossOldTicketCleared");
            ReadCount readCount;
            List<EntityHandle> oldCell = ReadCell(world, Key(IndexLayer.Coarse, 0, 0), out readCount);
            List<EntityHandle> newCell = ReadCell(world, Key(IndexLayer.Coarse, 1, 0), out readCount);
            Ok(!ContainsHandle(oldCell, moving) && ContainsHandle(oldCell, idle) && ContainsHandle(newCell, moving), "pose.crossBucketMoved");
            Ok(world.GetState(west, idle) == Zone.Visible && world.GetState(east, idle) == Zone.Hidden, "pose.crossOtherEntityZonesStable");
            Ok(world.TryGetPublishedEntity(idle, out idleSnap) && Math.Abs(idleSnap.X - 3) < 1e-9, "pose.crossOtherEntityStateStable");
        }

        using (FaultWorld world = NewWorld(provider, DefaultOptions(), fault))
        {
            ObserverHandle oldCellObserver = world.RegisterObserver(View(2, 1));
            ObserverHandle newCellObserver = world.RegisterObserver(View(1, 0));
            ObserverHandle farCellObserver = world.RegisterObserver(View(1, 2));
            List<CallbackRecord> records = new();
            world.Changed += (observer, version, changes) =>
            {
                records.Add(new CallbackRecord(observer, version, changes.ToArray()));
            };
            EntityHandle rotating = world.Create(203, new Position(12, 0, 12), OffsetBox(4, 0, 0, 2, 2, 2));
            Ok(rotating != default, "orient.createOffsetBox");
            world.Tick(0);
            Ok(world.GetState(oldCellObserver, rotating) == Zone.Visible && world.GetState(newCellObserver, rotating) == Zone.Hidden && world.GetState(farCellObserver, rotating) == Zone.Hidden, "orient.baselineZones");
            Ok(world.SetMotion(rotating, Plan(1, 0, 200, 1)) == WriteStatus.Queued, "orient.setMotionBeforeRotate");
            world.Tick(1);
            SafetyCertificate certBeforeRotate;
            Ok(world.TryGetCertificate(rotating, out certBeforeRotate), "orient.certBeforeRotate");
            HostEntitySnapshot beforeRotate;
            Ok(world.TryGetPublishedEntity(rotating, out beforeRotate), "orient.snapshotBeforeRotate");
            long versionBeforeOrient = world.PublishedVersion;
            int recordsBeforeOrient = records.Count;
            Rotation quarterY = new Rotation(0, Math.Sqrt(0.5), 0, Math.Sqrt(0.5));
            Ok(world.SetOrientation(rotating, quarterY) == WriteStatus.Queued, "orient.setQueued");
            world.Tick(2);
            HostEntitySnapshot afterRotate;
            Ok(world.TryGetPublishedEntity(rotating, out afterRotate) && afterRotate.Orientation == quarterY && afterRotate.PoseVersion > beforeRotate.PoseVersion && afterRotate.ShapeVersion == beforeRotate.ShapeVersion, "orient.poseAdvancedShapeStable");
            SafetyCertificate certAfterRotate;
            EntityAppointment apptAfterRotate;
            Ok(!world.TryGetCertificate(rotating, out certAfterRotate), "orient.certRevoked");
            Ok(!world.TryGetAppointment(rotating, out apptAfterRotate), "orient.appointmentCleared");
            Ok(world.PublishedVersion > versionBeforeOrient, "orient.published");
            Ok(world.GetState(oldCellObserver, rotating) == Zone.Hidden && world.GetState(newCellObserver, rotating) == Zone.Visible, "orient.zonesFollowGeometry");
            ReadCount readCount;
            List<EntityHandle> lostCell = ReadCell(world, Key(IndexLayer.Coarse, 2, 1), out readCount);
            List<EntityHandle> gainedCell = ReadCell(world, Key(IndexLayer.Coarse, 1, 0), out readCount);
            Ok(!ContainsHandle(lostCell, rotating) && ContainsHandle(gainedCell, rotating), "orient.bucketsFollowGeometry");
            CallbackRecord oldRecord = FindRecord(records, recordsBeforeOrient, oldCellObserver, world.PublishedVersion);
            CallbackRecord newRecord = FindRecord(records, recordsBeforeOrient, newCellObserver, world.PublishedVersion);
            Ok(oldRecord != null && oldRecord.Changes.Length == 1 && oldRecord.Changes[0].New == Zone.Hidden, "orient.oldObserverNet");
            Ok(newRecord != null && newRecord.Changes.Length == 1 && newRecord.Changes[0].Old == Zone.Hidden && newRecord.Changes[0].New == Zone.Visible, "orient.newObserverNet");
            Ok(CountRecords(records, oldCellObserver, world.PublishedVersion) == 1 && CountRecords(records, newCellObserver, world.PublishedVersion) == 1, "orient.oneBatchEach");

            Ok(world.SetMotion(rotating, Plan(1, 0, 300, 2)) == WriteStatus.Queued, "shape.setMotionBeforeShape");
            world.Tick(3);
            SafetyCertificate certBeforeShape;
            Ok(world.TryGetCertificate(rotating, out certBeforeShape), "shape.certBeforeShape");
            HostEntitySnapshot beforeShape;
            Ok(world.TryGetPublishedEntity(rotating, out beforeShape), "shape.snapshotBeforeShape");
            long versionBeforeShape = world.PublishedVersion;
            int recordsBeforeShape = records.Count;
            Ok(world.SetShape(rotating, OffsetBox(4, 0, 0, 20, 2, 2)) == WriteStatus.Queued, "shape.setQueued");
            world.Tick(4);
            HostEntitySnapshot afterShape;
            Ok(world.TryGetPublishedEntity(rotating, out afterShape) && afterShape.ShapeVersion > beforeShape.ShapeVersion && afterShape.PoseVersion == beforeShape.PoseVersion, "shape.versionAdvanced");
            SafetyCertificate certAfterShape;
            EntityAppointment apptAfterShape;
            Ok(!world.TryGetCertificate(rotating, out certAfterShape) && !world.TryGetAppointment(rotating, out apptAfterShape), "shape.oldProofInvalidated");
            Ok(world.PublishedVersion > versionBeforeShape, "shape.published");
            Ok(world.GetState(farCellObserver, rotating) == Zone.Visible, "shape.newFarCellVisible");
            List<EntityHandle> farCell = ReadCell(world, Key(IndexLayer.Coarse, 1, 2), out readCount);
            Ok(ContainsHandle(farCell, rotating), "shape.bucketExpanded");
            CallbackRecord farRecord = FindRecord(records, recordsBeforeShape, farCellObserver, world.PublishedVersion);
            Ok(farRecord != null && farRecord.Changes.Length == 1 && farRecord.Changes[0].Old == Zone.Hidden && farRecord.Changes[0].New == Zone.Visible, "shape.farObserverNet");
            Ok(CountRecords(records, oldCellObserver, world.PublishedVersion) == 0 && CountRecords(records, newCellObserver, world.PublishedVersion) == 0, "shape.unchangedObserversNoNet");

            EntityHandle inv = world.Create(204, new Position(4, 0, 4), Box(1));
            ObserverHandle invObserver = world.RegisterObserver(View(0, 0));
            Ok(world.SetMotion(inv, Plan(1, 0, 200, 1)) == WriteStatus.Queued, "invalidMotion.setMotion");
            world.Tick(5);
            SafetyCertificate invCert;
            EntityAppointment invAppt;
            Ok(world.TryGetCertificate(inv, out invCert) && world.TryGetAppointment(inv, out invAppt), "invalidMotion.hasProof");
            long versionBeforeInvalidate = world.PublishedVersion;
            int recordsBeforeInvalidate = records.Count;
            Ok(world.InvalidateMotion(inv) == WriteStatus.Queued, "invalidMotion.invalidateQueued");
            world.Tick(6);
            HostEntitySnapshot invSnap;
            Ok(world.TryGetPublishedEntity(inv, out invSnap) && !invSnap.HasPlan, "invalidMotion.planCleared");
            SafetyCertificate invCertAfter;
            EntityAppointment invApptAfter;
            Ok(!world.TryGetCertificate(inv, out invCertAfter) && !world.TryGetAppointment(inv, out invApptAfter), "invalidMotion.proofInvalidated");
            Ok(world.PublishedVersion == versionBeforeInvalidate + 1, "invalidMotion.planChangePublishedOnce");
            Ok(records.Count == recordsBeforeInvalidate, "invalidMotion.noObserverNet");
            Ok(world.GetState(invObserver, inv) == Zone.Visible, "invalidMotion.zoneStable");

            Ok(world.SetOrientation(inv, new Rotation(0, 0, 0, 0)) == WriteStatus.InvalidInput, "invalid.orientationRejected");
            Ok(world.SetShape(inv, new ShapeConfig(ShapeKind.Box, default, new Position(0, 1, 1), 0, 0)) == WriteStatus.InvalidInput, "invalid.shapeRejected");
            Ok(world.SetMotion(inv, new MotionPlan(new Position(double.NaN, 0, 0), 10, 1, MotionTrust.GuaranteedLinear)) == WriteStatus.InvalidInput, "invalid.planRejected");
            EntityHandle ghost = new EntityHandle(world.Owner, 999, 1);
            Ok(world.SetOrientation(ghost, quarterY) == WriteStatus.InvalidHandle && world.SetShape(ghost, Box(1)) == WriteStatus.InvalidHandle && world.InvalidateMotion(ghost) == WriteStatus.InvalidHandle, "invalid.ghostRejected");
            Ok(world.SetOrientation(inv, new Rotation(double.NaN, 0, 0, 1)) == WriteStatus.InvalidInput, "invalid.nonFiniteRotation");
            Ok(world.SetShape(inv, new ShapeConfig(ShapeKind.Sphere, default, default, -1, 0)) == WriteStatus.InvalidInput, "invalid.negativeRadius");
        }
    }

    private static void ObserverScenario(DeadlineProviderKind provider, string fault)
    {
        using FaultWorld world = NewWorld(provider, DefaultOptions(), fault);
        EntityHandle e1 = world.Create(301, new Position(4, 0, 4), Box(1));
        ObserverHandle player = world.RegisterObserver(View(0, 0));
        ObserverHandle camera = world.RegisterObserver(View(2, 0));
        Ok(player != default && camera != default && player != camera, "observer.independentRegistrations");
        world.Tick(0);
        Ok(world.ObserverCount == 2, "observer.countTwo");
        Ok(world.GetState(player, e1) == Zone.Visible && world.GetState(camera, e1) == Zone.Hidden, "observer.baselineZones");
        List<CallbackRecord> records = new();
        world.Changed += (observer, version, changes) =>
        {
            records.Add(new CallbackRecord(observer, version, changes.ToArray()));
        };
        EntityHandle e2 = world.Create(302, new Position(20, 0, 4), Box(1));
        Ok(world.GetState(camera, e2) == Zone.NotFound && records.Count == 0, "observer.newEntityHiddenUntilCommit");
        world.Tick(1);
        Ok(world.ObserverCount == 2, "observer.noImplicitObserverCreated");
        Ok(world.GetState(player, e2) == Zone.Hidden && world.GetState(camera, e2) == Zone.Visible, "observer.newEntityOnlyCameraVisible");
        Ok(FindRecord(records, 0, camera, world.PublishedVersion) != null && FindRecord(records, 0, player, world.PublishedVersion) == null, "observer.cameraOnlyNet");

        HostEntitySnapshot e1Snap;
        Ok(world.TryGetPublishedEntity(e1, out e1Snap), "observer.e1Snapshot");
        ReadCount readCount;
        List<EntityHandle> cameraBucketBefore = ReadCell(world, Key(IndexLayer.Coarse, 2, 0), out readCount);
        long versionBeforeUpdate = world.PublishedVersion;
        Ok(world.UpdateObserver(player, View(1, 0)) == WriteStatus.Queued, "observer.updatePlayerView");
        world.Tick(2);
        Ok(world.ObserverCount == 2, "observer.updateNoImplicitEntity");
        Ok(world.GetState(player, e1) == Zone.Hidden, "observer.playerViewChanged");
        Ok(world.GetState(camera, e2) == Zone.Visible, "observer.cameraUnaffectedByPlayerUpdate");
        List<EntityHandle> cameraBucketAfter = ReadCell(world, Key(IndexLayer.Coarse, 2, 0), out readCount);
        Ok(SameHandleSet(cameraBucketAfter, cameraBucketBefore.ToArray()), "observer.worldRegistrationUnchanged");

        long versionBeforeRemove = world.PublishedVersion;
        Ok(world.RemoveObserver(camera) == WriteStatus.Queued, "observer.removeCamera");
        Ok(world.ObserverCount == 2 && world.GetState(camera, e2) == Zone.Visible, "observer.removeStillReadableBeforeTick");
        world.Tick(3);
        Ok(world.ObserverCount == 1, "observer.countOneAfterRemove");
        Ok(world.PublishedVersion == versionBeforeRemove + 1, "observer.removeOneVersion");
        Ok(!world.TryGetObserverZone(camera, e2, out Zone removedZone), "observer.removedCameraZoneQueryFails");
        Ok(world.GetState(camera, e2) == Zone.NotFound, "observer.removedCameraStateNotFound");
        EntityHandle[] buffer = new EntityHandle[4];
        ReadCount cameraRead = world.GetVisible(camera, buffer);
        Ok(cameraRead.Status == ReadStatus.InvalidObserver && cameraRead.Written == 0 && cameraRead.Version == world.PublishedVersion, "observer.removedCameraBulkInvalid");
        Ok(world.RemoveObserver(camera) == WriteStatus.InvalidHandle, "observer.secondRemoveRejected");
        Ok(world.TryGetPublishedEntity(e2, out HostEntitySnapshot e2Snap) && Math.Abs(e2Snap.X - 20) < 1e-9, "observer.removedCameraWorldEntityIntact");
        ReadCell(world, Key(IndexLayer.Coarse, 2, 0), out readCount);
        Ok(readCount.Status == ReadStatus.Complete && readCount.Written == 1, "observer.removedCameraBucketIntact");
        Ok(world.GetState(player, e2) == Zone.Hidden, "observer.playerStillFunctional");
        EntityHandle e3 = world.Create(303, new Position(20, 0, 4), Box(1));
        world.Tick(4);
        Ok(world.ObserverCount == 1, "observer.createDoesNotAutoCreateObserver");
        EntityHandle missing;
        Ok(!world.TryFindById(999, out missing), "observer.registerDoesNotCreateEntity");
    }

    private static void QueryScenario(DeadlineProviderKind provider, string fault)
    {
        using FaultWorld world = NewWorld(provider, DefaultOptions(), fault);
        EntityHandle e1 = world.Create(401, new Position(4, 0, 4), Box(1));
        EntityHandle e2 = world.Create(402, new Position(4, 0, 5), Box(1));
        EntityHandle e3 = world.Create(403, new Position(12, 0, 4), Box(1));
        EntityHandle e4 = world.Create(404, new Position(44, 0, 44), Box(1));
        ObserverHandle observer = world.RegisterObserver(ViewWithPreload(0, 0, 1, 0));
        ObserverHandle emptyObserver = world.RegisterObserver(View(20, 20));
        Ok(world.GetVisible(observer, Span<EntityHandle>.Empty).Status == ReadStatus.InvalidObserver, "query.pendingObserverNotReadable");
        world.Tick(0);
        Ok(world.GetState(observer, e1) == Zone.Visible && world.GetState(observer, e2) == Zone.Visible && world.GetState(observer, e3) == Zone.Preload && world.GetState(observer, e4) == Zone.Hidden, "query.singleStates");
        Ok(world.GetState(observer, default) == Zone.NotFound && world.GetState(observer, new EntityHandle(new WorldSession(999, 1), 0, 1)) == Zone.NotFound, "query.invalidEntityNotFound");
        Ok(world.GetState(default, e1) == Zone.NotFound && world.GetState(new ObserverHandle(new WorldSession(999, 1), 0, 1), e1) == Zone.NotFound, "query.invalidObserverNotFound");

        EntityHandle sentinel = new EntityHandle(world.Owner, 77, 7);
        EntityHandle[] small = new EntityHandle[1];
        small[0] = sentinel;
        long version = world.PublishedVersion;
        ReadCount visSmall = world.GetVisible(observer, small);
        Ok(visSmall.Status == ReadStatus.InsufficientCapacity && visSmall.Required == 2 && visSmall.Written == 0 && visSmall.Version == version && small[0] == sentinel, "query.visibleInsufficientAtomic");
        ReadCount preSmall = world.GetPreload(observer, Span<EntityHandle>.Empty);
        Ok(preSmall.Status == ReadStatus.InsufficientCapacity && preSmall.Required == 1 && preSmall.Written == 0 && preSmall.Version == version, "query.preloadInsufficientAtomic");

        EntityHandle[] exact = new EntityHandle[3];
        exact[0] = sentinel;
        exact[1] = sentinel;
        exact[2] = sentinel;
        ReadCount visExact = world.GetVisible(observer, exact.AsSpan(0, 2));
        Ok(visExact.Status == ReadStatus.Complete && visExact.Required == 2 && visExact.Written == 2 && visExact.Version == version, "query.visibleExactCount");
        List<EntityHandle> visibleSet = new() { exact[0], exact[1] };
        Ok(SameHandleSet(visibleSet, e1, e2), "query.visibleSetTruth");
        EntityHandle[] visibleWithExtra = new EntityHandle[3];
        visibleWithExtra[2] = sentinel;
        ReadCount visExtra = world.GetVisible(observer, visibleWithExtra);
        Ok(visExtra.Status == ReadStatus.Complete && visExtra.Required == 2 && visExtra.Written == 2 && visibleWithExtra[2] == sentinel, "query.visibleExtraSlotUntouched");
        EntityHandle[] preloadDest = new EntityHandle[2];
        preloadDest[1] = sentinel;
        ReadCount preExact = world.GetPreload(observer, preloadDest.AsSpan(0, 1));
        Ok(preExact.Status == ReadStatus.Complete && preExact.Required == 1 && preExact.Written == 1 && preloadDest[0] == e3 && preloadDest[1] == sentinel, "query.preloadExcludesVisible");
        EntityHandle[] emptyDest = Array.Empty<EntityHandle>();
        ReadCount emptyVis = world.GetVisible(emptyObserver, emptyDest);
        ReadCount emptyPre = world.GetPreload(emptyObserver, emptyDest);
        Ok(emptyVis.Status == ReadStatus.Complete && emptyVis.Required == 0 && emptyVis.Written == 0 && emptyVis.Version == version, "query.emptyObserverVisibleCompleteZero");
        Ok(emptyPre.Status == ReadStatus.Complete && emptyPre.Required == 0 && emptyPre.Written == 0 && emptyPre.Version == version, "query.emptyObserverPreloadCompleteZero");
        ObserverHandle foreignObserver = new ObserverHandle(new WorldSession(998, 1), 0, 1);
        EntityHandle[] foreignDest = new EntityHandle[2];
        foreignDest[0] = sentinel;
        foreignDest[1] = sentinel;
        ReadCount invalidVis = world.GetVisible(foreignObserver, foreignDest);
        ReadCount invalidPre = world.GetPreload(foreignObserver, foreignDest);
        Ok(invalidVis.Status == ReadStatus.InvalidObserver && invalidVis.Required == 0 && invalidVis.Written == 0 && invalidVis.Version == version && foreignDest[0] == sentinel, "query.invalidObserverZeroSameVersion");
        Ok(invalidPre.Status == ReadStatus.InvalidObserver && invalidPre.Required == 0 && invalidPre.Written == 0 && invalidPre.Version == version, "query.invalidObserverPreloadZero");

        for (int i = 0; i < visibleSet.Count; i++)
        {
            Ok(world.GetState(observer, visibleSet[i]) == Zone.Visible, "query.batchMatchesSingleVisible");
        }
        Ok(world.GetState(observer, preExact.Written == 1 ? preloadDest[0] : sentinel) == Zone.Preload, "query.batchMatchesSinglePreload");
        Ok(!ContainsHandle(visibleSet, e3) && !ContainsHandle(visibleSet, e4) && preloadDest[0] != e1 && preloadDest[0] != e2, "query.zoneSetsDisjoint");

        long readsBefore = world.Diagnostics.SubscriptionCellReads;
        world.GetState(observer, e1);
        world.GetVisible(observer, exact);
        world.GetPreload(observer, preloadDest);
        Ok(world.Diagnostics.SubscriptionCellReads == readsBefore, "query.noWorldScanOrCellReads");
        Ok(world.PublishedVersion == version && world.ObserverCount == 2, "query.readOnlyNoSideEffects");

        Ok(world.SetPosition(e3, new Position(4, 0, 6)) == WriteStatus.Queued, "query.movePreloadIntoVisibleQueued");
        Ok(world.GetState(observer, e3) == Zone.Preload && world.PublishedVersion == version, "query.preTickOldSingleAndVersion");
        world.Tick(1);
        long newVersion = world.PublishedVersion;
        Ok(newVersion > version, "query.movePublishedNewVersion");
        EntityHandle[] newVisible = new EntityHandle[3];
        ReadCount visNew = world.GetVisible(observer, newVisible);
        Ok(visNew.Status == ReadStatus.Complete && visNew.Required == 3 && visNew.Written == 3 && visNew.Version == newVersion, "query.newVersionVisibleCount");
        List<EntityHandle> newVisibleSet = new() { newVisible[0], newVisible[1], newVisible[2] };
        Ok(SameHandleSet(newVisibleSet, e1, e2, e3), "query.newVisibleSetTruth");
        Ok(world.GetState(observer, e3) == Zone.Visible, "query.newSingleMatchesBatch");
        ReadCount preNew = world.GetPreload(observer, preloadDest.AsSpan(0, 1));
        Ok(preNew.Status == ReadStatus.Complete && preNew.Required == 0 && preNew.Written == 0 && preNew.Version == newVersion, "query.newPreloadEmptyComplete");

        Ok(world.Remove(e4) == WriteStatus.Queued, "query.removeHiddenEntityQueued");
        world.Tick(2);
        EntityHandle removed = e4;
        Ok(world.GetState(observer, removed) == Zone.NotFound, "query.removedEntityNotFound");
        ReadCount visAfterRemove = world.GetVisible(observer, newVisible);
        Ok(visAfterRemove.Status == ReadStatus.Complete && visAfterRemove.Required == 3 && visAfterRemove.Version == world.PublishedVersion, "query.removedHiddenNotInVisible");
    }
}
