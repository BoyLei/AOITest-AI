using System;
using System.Collections.Generic;
using System.Text.Json;
using WorldSpatial.V1.Contracts;
using WorldSpatial.V1.Deadline;
using WorldSpatial.V1.Deadline.EntityDue;
using WorldSpatial.V1.Integration.Deadline;
using WorldSpatial.V1.Membership.LayerRouter;
using WorldSpatial.V1.Ports;
using WorldSpatial.V1.Precision;
using WorldSpatial.V1.Prediction.Safety;

namespace Independent.A24;

/// <summary>A24 非作者独立黑盒测试：真实 FishMMO 单臂、真实 A03/A07/A08/A10/A11/A12/A13/A14/A15/A16/A18 依赖、公开宿主入口、独立集合/时间/格映射真值与可撤故障负控。</summary>
internal static class Program
{
    private static readonly ShapeConfig boxUnit = new(ShapeKind.Box, default, new Position(1, 1, 1), 0, 0);
    private static int nextWorldId = 1001;

    private const string WrongFishSentinelId = "invalid-test-provider-id";

    private static int Main(string[] args)
    {
        if (args.Length > 2)
        {
            Console.Error.WriteLine("A24 rejects more than two arguments.");
            return 2;
        }
        string fault = args.Length > 0 ? args[0] : "none";
        if (fault != "none" && !IsKnownFault(fault))
        {
            Console.Error.WriteLine("A24 rejects unknown fault: " + fault);
            return 2;
        }
        string block = args.Length > 1 ? args[1] : null;
        if (block != null && !IsKnownBlock(block))
        {
            Console.Error.WriteLine("A24 rejects unknown block: " + block);
            return 2;
        }

        FaultState.Active = fault;
        bool normal = fault == "none";
        CheckLog log = new(normal);
        const DeadlineProviderKind Provider = DeadlineProviderKind.FishMMO;
        const string Prefix = "fish";
        bool unhandled = false;
        try
        {
            if (block != null)
            {
                if (block == "layer")
                {
                    TestLayerCoverageAndBatches(Provider, Prefix, log);
                }
                else
                {
                    PublicFacadeSuite.RunBlock(block, Provider, Prefix, log);
                }
            }
            else
            {
                RunProvider(Provider, Prefix, log);
            }
        }
        catch (Exception error)
        {
            unhandled = true;
            log.Expect(false, Prefix + ".unhandled." + error.GetType().Name);
            Console.Error.WriteLine(Prefix + " " + error);
        }
        if (!normal)
        {
            List<string> expected = ExpectedFaultRed(fault);
            bool hit = expected.Count > 0 && !unhandled;
            foreach (string id in expected)
            {
                if (!log.RedIds.Contains(id))
                {
                    hit = false;
                }
            }
            Console.WriteLine(JsonSerializer.Serialize(new
            {
                kind = "faultResult",
                fault = fault,
                expectedRed = expected,
                redIds = log.RedIds,
                hit,
                checks = log.Checks,
                failures = log.Failures
            }));
            return hit ? 3 : 2;
        }
        Console.WriteLine(JsonSerializer.Serialize(new
        {
            kind = "result",
            suite = "A24",
            checks = log.Checks,
            failures = log.Failures,
            firstError = log.FirstError,
            providers = 1,
            result = log.Failures == 0 ? "PASS" : "FAIL"
        }));
        return log.Failures == 0 ? 0 : 1;
    }

    private static bool IsKnownFault(string fault)
    {
        return ExpectedFaultRed(fault).Count > 0;
    }

    private static bool IsKnownBlock(string block)
    {
        return block == "layer" || block == "entity" || block == "static" || block == "observer" ||
            block == "geometry" || block == "atomic" || block == "callback" || block == "staged";
    }

    private static List<string> ExpectedFaultRed(string fault)
    {
        List<string> ids = new();
        if (fault == "wrong-fish")
        {
            ids.Add("fish.provider.id");
        }
        else if (fault == "noop-motion")
        {
            ids.Add("fish.observer.targetPosition");
        }
        else if (fault == "bucket-bypass")
        {
            ids.Add("fish.observer.publishedCells");
        }
        else if (fault == "missing-endpoint")
        {
            ids.Add("fish.precision.endpointFallback");
        }
        else if (fault == "large-representative")
        {
            ids.Add("fish.precision.largeFullCoverage");
        }
        else if (fault == "ignore-incomplete")
        {
            ids.Add("fish.precision.incompleteFallback");
        }
        else if (fault == "wrong-coverage-scale")
        {
            ids.Add("fish.p1_1.ratio2Zones");
        }
        else if (fault == "stale-explicit-coverage")
        {
            ids.Add("fish.p1_2.positionZones");
        }
        else if (fault == "due-recheck-stale-coverage")
        {
            ids.Add("fish.p1_2.dueVersion");
        }
        else if (fault == "lookup-empty")
        {
            ids.Add("fish.a24.identity.findAfterCreate");
        }
        else if (fault == "lookup-stale")
        {
            ids.Add("fish.a24.identity.respawnFindNewGeneration");
        }
        else if (fault == "old-generation-alias")
        {
            ids.Add("fish.a24.identity.oldGenerationRejected");
        }
        else if (fault == "static-dynamic")
        {
            ids.Add("fish.a24.static.noDynamicEntity");
        }
        else if (fault == "bulk-truncate")
        {
            ids.Add("fish.a24.e05.visibleInsufficientAtomic");
        }
        else if (fault == "early-notify")
        {
            ids.Add("fish.a24.notify.callbackSameVersion");
            ids.Add("fish.observer.batchVersion");
        }
        else if (fault == "duplicate-notify")
        {
            ids.Add("fish.a24.notify.singleCallbackPerObserver");
        }
        else if (fault == "borrow-tamper")
        {
            ids.Add("fish.a24.notify.spanStableAcrossTicks");
        }
        else if (fault == "reentrant-pollute")
        {
            ids.Add("fish.a24.notify.callbackSeesCommittedState");
        }
        else if (fault == "reentrant-nested-tick")
        {
            ids.Add("fish.a24.notify.nestedTickReentrant");
        }
        else if (fault == "reentrant-abort-drop")
        {
            ids.Add("fish.a24.notify.abortedQueuedNotApplied");
        }
        else if (fault == "silent-fallback")
        {
            ids.Add("fish.provider.kind");
            ids.Add("fish.provider.explicitFish");
        }
        else if (fault == "precision-layer-mismatch")
        {
            ids.Add("fish.a24.a16.layerAlignedInsideNoBody");
        }
        else if (fault == "callback-layer-immediate")
        {
            ids.Add("fish.a24.fix1.callback.layerConflict");
        }
        else if (fault == "staged-create-early-visible")
        {
            ids.Add("fish.a24.fix1.create.invisibleBeforeTick");
        }
        else if (fault == "staged-create-abort-alive")
        {
            ids.Add("fish.a24.fix1.create.abortPermanentInvalid");
        }
        return ids;
    }

    private static void RunProvider(DeadlineProviderKind provider, string prefix, CheckLog log)
    {
        TestProviderObserversAndMovement(provider, prefix, log);
        TestDeadlineSchedule(provider, prefix, log);
        TestCancellationRestartAndRearm(provider, prefix, log);
        TestLayerCoverageAndBatches(provider, prefix, log);
        TestPrecisionResponsibility(provider, prefix, log);
        TestStagedTransactions(provider, prefix, log);
        TestP1ExplicitCoverageScale(provider, prefix, log);
        TestP1ExplicitCoverageInvalidation(provider, prefix, log);
        TestP2RegionAndClosedEndpoints(provider, prefix, log);
        PublicFacadeSuite.Run(provider, prefix, log);
    }

    private static TestWorld CreateHost(DeadlineProviderKind provider, int fine = 64, int coarse = 16, int ratio = 2, int capacity = 32,
        IndexLayer layer = IndexLayer.Coarse, double safetyMargin = 0.25, long visibleTicks = 200, long preloadTicks = 300, long externalTicks = 500)
    {
        DeadlineHostOptions options = new()
        {
            Capacity = capacity,
            CellWidth = 8.0,
            SafetyMargin = safetyMargin,
            Layer = layer,
            TicksPerSecond = 1000,
            PredictionLimitTicks = 200,
            FishSpokes = 256,
            FineCellLimit = fine,
            CoarseCellLimit = coarse,
            CoarseRatio = ratio,
            StartTick = 0,
            VisibleTicks = visibleTicks,
            PreloadTicks = preloadTicks,
            ExternalTicks = externalTicks
        };
        return new TestWorld(new WorldSession(23, nextWorldId++), provider, options);
    }

    private static ViewRect CellRect(int x, int z, double width = 8.0)
    {
        return new ViewRect(x * width, z * width, (x + 1) * width - 0.001, (z + 1) * width - 0.001);
    }

    private static ViewSpec View(int visibleX, int visibleZ, int preloadX, int preloadZ)
    {
        return new ViewSpec(CellRect(visibleX, visibleZ), CellRect(preloadX, preloadZ));
    }

    private static MotionPlan Plan(double vx, double vz, long validUntil, long revision)
    {
        return new MotionPlan(new Position(vx, 0, vz), validUntil, revision, MotionTrust.GuaranteedLinear);
    }

    private static BakedCell BC(int x, int z)
    {
        return new BakedCell(x, z);
    }

    private static PublishedObserverBatch FindBatch(TestWorld host, ObserverHandle observer, long version)
    {
        for (int i = 0; i < host.PublishedBatches.Count; i++)
        {
            PublishedObserverBatch batch = host.PublishedBatches[i];
            if (batch.Observer == observer && batch.Version == version)
            {
                return batch;
            }
        }
        return null;
    }

    private static void CheckBatchExact(TestWorld host, ObserverHandle observer, long version, EntityHandle entity, Zone oldZone, Zone newZone, CheckLog log, string id)
    {
        PublishedObserverBatch batch = FindBatch(host, observer, version);
        bool ok = batch != null && batch.Observer == observer && batch.Version == version &&
            batch.Changes.Length == 1 && batch.Changes[0].Entity == entity &&
            batch.Changes[0].Old == oldZone && batch.Changes[0].New == newZone;
        log.Expect(ok, id);
    }

    private static bool HasZoneChange(PublishedObserverBatch batch, EntityHandle entity, Zone oldZone, Zone newZone)
    {
        if (batch == null)
        {
            return false;
        }
        for (int i = 0; i < batch.Changes.Length; i++)
        {
            ZoneChange change = batch.Changes[i];
            if (change.Entity == entity && change.Old == oldZone && change.New == newZone)
            {
                return true;
            }
        }
        return false;
    }

    private static List<EntityHandle> ReadPublishedCell(TestWorld host, CellKey cell, out ReadCount count)
    {
        EntityHandle[] buffer = new EntityHandle[16];
        count = host.ReadPublishedCell(cell, buffer);
        if (count.Status == ReadStatus.InsufficientCapacity)
        {
            buffer = new EntityHandle[count.Required];
            count = host.ReadPublishedCell(cell, buffer);
        }
        List<EntityHandle> result = new();
        for (int i = 0; i < count.Written; i++)
        {
            result.Add(buffer[i]);
        }
        return result;
    }

    private static bool CellContains(TestWorld host, CellKey cell, EntityHandle entity)
    {
        List<EntityHandle> members = ReadPublishedCell(host, cell, out ReadCount count);
        if (count.Status != ReadStatus.Complete)
        {
            return false;
        }
        return members.Contains(entity);
    }

    /// <summary>按独立真值读本夹具所有可能被影响的格；该单实体夹具中格必须完整为一柄或空。</summary>
    private static bool PublishedBucketsMatch(TestWorld host, EntityHandle entity, CellKey[] expected, CellKey[] affected, long version)
    {
        HashSet<CellKey> expectedSet = new(expected);
        foreach (CellKey cell in affected)
        {
            List<EntityHandle> members = ReadPublishedCell(host, cell, out ReadCount count);
            int size = expectedSet.Contains(cell) ? 1 : 0;
            if (count.Status != ReadStatus.Complete || count.Required != size || count.Written != size ||
                count.Version != version || members.Count != size || (size == 1 && members[0] != entity))
            {
                return false;
            }
        }
        return true;
    }

    private static void CheckZone(TestWorld host, ObserverHandle observer, EntityHandle entity, Zone expected, CheckLog log, string id)
    {
        bool ok = host.TryGetObserverZone(observer, entity, out Zone zone) && zone == expected;
        log.Expect(ok, id);
    }

    private static void CheckAppointment(TestWorld host, EntityHandle entity, long expectedDue, long expectedRevision, CheckLog log, string id)
    {
        bool ok = host.TryGetAppointment(entity, out EntityAppointment appointment) &&
            appointment.Ticket.IsIssued && appointment.DueTick == expectedDue && appointment.MotionRevision == expectedRevision;
        log.Expect(ok, id);
    }

    private static void CheckCertificate(TestWorld host, EntityHandle entity, long expectedExpiry, CheckLog log, string id)
    {
        bool ok = host.TryGetCertificate(entity, out SafetyCertificate certificate) && certificate.ExpiresTick == expectedExpiry;
        log.Expect(ok, id);
    }

    private static string ObservedProviderId(DeadlineProviderKind provider, TestWorld host)
    {
        if (FaultState.Has("wrong-fish") && provider == DeadlineProviderKind.FishMMO)
        {
            return WrongFishSentinelId;
        }
        return host.ProviderId;
    }

    private static WriteStatus MovePosition(TestWorld host, EntityHandle entity, Position target)
    {
        if (FaultState.Has("noop-motion"))
        {
            return WriteStatus.Queued;
        }
        return host.SetPosition(entity, target);
    }

    private static Position PublishedPosition(TestWorld host, EntityHandle entity)
    {
        if (host.TryGetPublishedEntity(entity, out HostEntitySnapshot snapshot))
        {
            return new Position(snapshot.X, snapshot.Y, snapshot.Z);
        }
        return default;
    }

    private static CellKey[] ObservedPublishedCells(TestWorld host, EntityHandle entity)
    {
        if (FaultState.Has("bucket-bypass"))
        {
            return new[] { new CellKey(IndexLayer.Coarse, 0, 0) };
        }
        return host.TryGetPublishedEntity(entity, out HostEntitySnapshot snapshot) ? snapshot.RegisteredCells : Array.Empty<CellKey>();
    }

    private static long ObservedBatchVersion(TestWorld host, PublishedObserverBatch batch)
    {
        return FaultState.Has("early-notify") ? batch.Version + 1 : batch.Version;
    }

    private static bool ObservedPrecision(TestWorld host, ObserverHandle observer, EntityHandle entity, PrecisionProbeView view, bool coverageProved, out PrecisionResult result)
    {
        result = default;
        if ((FaultState.Has("missing-endpoint") && view.Version == 5) ||
            (FaultState.Has("large-representative") && view.Version == 6))
        {
            return false;
        }
        bool proved = coverageProved;
        if (FaultState.Has("ignore-incomplete") && view.Version == 7)
        {
            proved = true;
        }
        return host.TryEvaluatePrecision(observer, entity, view, proved, out result);
    }

    private static Dictionary<CellKey, RegionCellRelation> MakeRelations(params (CellKey Cell, RegionCellRelation Relation)[] items)
    {
        Dictionary<CellKey, RegionCellRelation> result = new();
        for (int i = 0; i < items.Length; i++)
        {
            result[items[i].Cell] = items[i].Relation;
        }
        return result;
    }

    private static void TestProviderObserversAndMovement(DeadlineProviderKind provider, string prefix, CheckLog log)
    {
        using TestWorld host = CreateHost(provider);
        log.Expect(ObservedProviderId(provider, host) == DeadlineProviders.GetProviderId(provider), prefix + ".provider.id");
        log.Expect(host.ProviderKind == provider, prefix + ".provider.kind");
        if (provider == DeadlineProviderKind.FishMMO)
        {
            log.Expect(host.ProviderKind == DeadlineProviderKind.FishMMO && host.ProviderId == DeadlineProviders.FishMMOProviderId &&
                host.ProviderId != TestWorld.InvalidFallbackProviderId, prefix + ".provider.explicitFish");
        }
        ObserverHandle west = host.RegisterObserver(View(0, 0, 1, 0));
        ObserverHandle east = host.RegisterObserver(View(1, 0, 0, 0));
        ObserverHandle far = host.RegisterObserver(View(5, 5, 6, 5));
        log.Expect(west != default && east != default && far != default && west != east && east != far, prefix + ".observer.register");
        host.Tick(0);
        log.Expect(host.ObserverCount == 3 && host.PublishedBatches.Count == 0, prefix + ".observer.silentBaseline");

        EntityHandle entity = host.Add(1, new Position(4, 0, 4), boxUnit);
        CellKey c0 = new(IndexLayer.Coarse, 0, 0);
        CellKey c1 = new(IndexLayer.Coarse, 1, 0);
        CellKey[] expectedAddCells = TruthOracle.BoxCells(new Position(4, 0, 4), 1, 1, 8, IndexLayer.Coarse);
        log.Expect(entity != default, prefix + ".add.handle");
        host.Tick(1);
        log.Expect(host.PublishedVersion == 2, prefix + ".add.version");
        HostEntitySnapshot addSnap = default;
        bool snapOk = host.TryGetPublishedEntity(entity, out addSnap) && addSnap.X == 4 && addSnap.Y == 0 && addSnap.Z == 4 &&
            addSnap.PoseVersion > 0 && addSnap.ShapeVersion > 0;
        log.Expect(snapOk && TruthOracle.SameCells(ObservedPublishedCells(host, entity), expectedAddCells), prefix + ".add.snapshotCells");
        log.Expect(TruthOracle.SameCells(expectedAddCells, new[] { c0 }), prefix + ".truth.boxCells");
        ReadCount emptyRead = host.ReadPublishedCell(c0, Span<EntityHandle>.Empty);
        log.Expect(emptyRead.Status == ReadStatus.InsufficientCapacity && emptyRead.Required == 1 && emptyRead.Written == 0, prefix + ".publish.capacityReject");
        log.Expect(CellContains(host, c0, entity) && !CellContains(host, c1, entity), prefix + ".publish.cellMembers");
        log.Expect(host.BodyBuildCount == 0, prefix + ".add.normalPathNoBody");
        CheckZone(host, west, entity, Zone.Visible, log, prefix + ".add.westVisible");
        CheckZone(host, east, entity, Zone.Preload, log, prefix + ".add.eastPreload");
        CheckZone(host, far, entity, Zone.Hidden, log, prefix + ".add.farHidden");
        CheckBatchExact(host, west, 2, entity, Zone.Hidden, Zone.Visible, log, prefix + ".add.westBatch");
        CheckBatchExact(host, east, 2, entity, Zone.Hidden, Zone.Preload, log, prefix + ".add.eastBatch");
        log.Expect(FindBatch(host, far, 2) == null && host.PublishedBatches.Count == 2, prefix + ".add.unrelatedNoBatch");
        log.Expect(host.PublishedBatches.Count > 0 && host.PublishedBatches[0].Changes != null, prefix + ".publish.copyArrayPresent");

        long predictionBefore = host.BoundaryPredictionCount;
        log.Expect(host.SetMotion(entity, Plan(5, 0, 1000, 1)) == WriteStatus.Queued, prefix + ".motion.set");
        host.Tick(2);
        long due202 = TruthOracle.ExpectedDueX(new Position(4, 0, 4), 0.5, 5, 8, 1000, 2, 1000, 200, 200);
        log.Expect(due202 == 202, prefix + ".truth.due202");
        CheckAppointment(host, entity, due202, 1, log, prefix + ".motion.appointment");
        CheckCertificate(host, entity, due202, log, prefix + ".motion.certificate");
        log.Expect(host.BoundaryPredictionCount > predictionBefore && host.PublishedVersion == 3 && host.PublishedBatches.Count == 2, prefix + ".motion.predictionNoMembership");
        log.Expect(host.Tick(50).Status == HostTickStatus.Advanced && host.NowTick == 50 && host.ProcessedDueCount == 0, prefix + ".tick.advance50");
        long poseOnlyBefore = host.PoseOnlySampleCount;
        long boundaryBeforePose = host.BoundaryPredictionCount;
        log.Expect(host.SetPosition(entity, new Position(4.25, 0, 4)) == WriteStatus.Queued, prefix + ".poseWithinWindow.write");
        host.Tick(52);
        log.Expect(host.PoseOnlySampleCount == poseOnlyBefore + 1 && host.BoundaryPredictionCount == boundaryBeforePose, prefix + ".poseWithinWindow.scalar");
        log.Expect(host.PublishedVersion == 4 && host.PublishedBatches.Count == 2, prefix + ".poseWithinWindow.noGridCallback");
        log.Expect(PublishedPosition(host, entity) == new Position(4.25, 0, 4), prefix + ".poseWithinWindow.publishedPosition");
        bool keptTicket = host.TryGetAppointment(entity, out EntityAppointment originalApp) && originalApp.DueTick == 202 && originalApp.MotionRevision == 1;
        log.Expect(keptTicket, prefix + ".poseWithinWindow.ticketKept");
        log.Expect(host.SetMotion(entity, Plan(2, 0, 1000, 2)) == WriteStatus.Queued, prefix + ".motion.reschedule");
        host.Tick(53);
        long due253 = TruthOracle.ExpectedDueX(new Position(4.25, 0, 4), 0.5, 2, 8, 1000, 53, 1000, 200, 200);
        log.Expect(due253 == 253, prefix + ".truth.due253");
        CheckAppointment(host, entity, due253, 2, log, prefix + ".motion.rescheduleAppointment");
        CheckCertificate(host, entity, due253, log, prefix + ".motion.rescheduleCertificate");
        log.Expect(host.Tick(249).ProcessedDue == 0, prefix + ".tick.beforeRescheduleDue");
        HostTickResult at250 = host.Tick(253);
        log.Expect(at250.Status == HostTickStatus.Advanced && at250.ProcessedDue == 1 && host.ProcessedDueCount == 1, prefix + ".tick.rescheduleDue");
        HostTickResult duplicate = host.Tick(253);
        log.Expect(duplicate.Status == HostTickStatus.Unchanged && duplicate.ProcessedDue == 0 && host.ProcessedDueCount == 1, prefix + ".tick.duplicateNoRedeliver");

        host.ClearPublishedBatches();
        long moveBase = host.PublishedVersion;
        Position target = new(12, 0, 4);
        log.Expect(MovePosition(host, entity, target) == WriteStatus.Queued, prefix + ".observer.moveStatus");
        host.Tick(254);
        log.Expect(PublishedPosition(host, entity) == target, prefix + ".observer.targetPosition");
        CellKey[] movedCells = ObservedPublishedCells(host, entity);
        log.Expect(ContainsCell(movedCells, c1) && !ContainsCell(movedCells, c0), prefix + ".observer.publishedCells");
        log.Expect(host.PublishedVersion == moveBase + 1, prefix + ".observer.moveVersion");
        PublishedObserverBatch westMoved = FindBatch(host, west, moveBase + 1);
        PublishedObserverBatch eastMoved = FindBatch(host, east, moveBase + 1);
        log.Expect(westMoved != null && eastMoved != null && FindBatch(host, far, moveBase + 1) == null && host.PublishedBatches.Count == 2, prefix + ".observer.moveBatches");
        if (westMoved != null)
        {
            log.Expect(ObservedBatchVersion(host, westMoved) == host.PublishedVersion, prefix + ".observer.batchVersion");
        }
        else
        {
            log.Expect(false, prefix + ".observer.batchVersion");
        }
        CheckBatchExact(host, west, moveBase + 1, entity, Zone.Visible, Zone.Preload, log, prefix + ".observer.westBatch");
        CheckBatchExact(host, east, moveBase + 1, entity, Zone.Preload, Zone.Visible, log, prefix + ".observer.eastBatch");
        CheckZone(host, west, entity, Zone.Preload, log, prefix + ".observer.westZone");
        CheckZone(host, east, entity, Zone.Visible, log, prefix + ".observer.eastZone");
        log.Expect(CellContains(host, c1, entity) && !CellContains(host, c0, entity), prefix + ".observer.movePublishedMembership");

        host.ClearPublishedBatches();
        long versionBeforeUpdate = host.PublishedVersion;
        log.Expect(host.UpdateObserver(west, View(1, 0, 0, 0)) == WriteStatus.Queued, prefix + ".updateObserver.status");
        host.Tick(255);
        log.Expect(host.PublishedVersion == versionBeforeUpdate + 1, prefix + ".updateObserver.noWorldVersion");
        CheckZone(host, west, entity, Zone.Visible, log, prefix + ".updateObserver.westVisible");
        CheckBatchExact(host, west, host.PublishedVersion, entity, Zone.Preload, Zone.Visible, log, prefix + ".updateObserver.westBatch");
        log.Expect(FindBatch(host, east, host.PublishedVersion) == null && host.PublishedBatches.Count == 1, prefix + ".updateObserver.onlyWest");

        host.ClearPublishedBatches();
        log.Expect(host.SetPosition(entity, new Position(4, 0, 4)) == WriteStatus.Queued, prefix + ".observer.returnMove");
        host.Tick(256);
        log.Expect(host.PublishedVersion == versionBeforeUpdate + 2, prefix + ".observer.returnVersion");
        CheckZone(host, west, entity, Zone.Preload, log, prefix + ".observer.returnWestZone");
        CheckZone(host, east, entity, Zone.Preload, log, prefix + ".observer.returnEastZone");
        CheckBatchExact(host, west, host.PublishedVersion, entity, Zone.Visible, Zone.Preload, log, prefix + ".observer.returnWestBatch");
        CheckBatchExact(host, east, host.PublishedVersion, entity, Zone.Visible, Zone.Preload, log, prefix + ".observer.returnEastBatch");
        log.Expect(host.PublishedBatches.Count == 2, prefix + ".observer.returnTwoBatches");
    }

    private static bool ContainsCell(CellKey[] cells, CellKey target)
    {
        for (int i = 0; i < cells.Length; i++)
        {
            if (cells[i] == target)
            {
                return true;
            }
        }
        return false;
    }

    private static void TestDeadlineSchedule(DeadlineProviderKind provider, string prefix, CheckLog log)
    {
        using (TestWorld host = CreateHost(provider, capacity: 16))
        {
            EntityHandle jia = host.Add(11, new Position(7.1, 0, 4), boxUnit);
            EntityHandle yi = host.Add(12, new Position(4, 0, 4), boxUnit);
            log.Expect(jia != default && yi != default && jia != yi, prefix + ".schedule.addEntities");
            log.Expect(host.SetMotion(jia, Plan(5, 0, 1000, 1)) == WriteStatus.Queued, prefix + ".schedule.jiaPlan");
            log.Expect(host.SetMotion(yi, Plan(2, 0, 1000, 1)) == WriteStatus.Queued, prefix + ".schedule.yiPlan");
            host.Tick(0);
            long jia80 = TruthOracle.ExpectedDueX(new Position(7.1, 0, 4), 0.5, 5, 8, 1000, 0, 1000, 200, 200);
            long yi200 = TruthOracle.ExpectedDueX(new Position(4, 0, 4), 0.5, 2, 8, 1000, 0, 1000, 200, 200);
            log.Expect(jia80 == 80 && yi200 == 200, prefix + ".schedule.truth80_200");
            CheckAppointment(host, jia, 80, 1, log, prefix + ".schedule.jiaDue80");
            CheckAppointment(host, yi, 200, 1, log, prefix + ".schedule.yiDue200");
            CheckCertificate(host, jia, 80, log, prefix + ".schedule.jiaCert80");
            CheckCertificate(host, yi, 200, log, prefix + ".schedule.yiCert200");
            log.Expect(host.TryGetAppointment(yi, out EntityAppointment yiOriginal), prefix + ".schedule.yiOriginal");
            log.Expect(host.Tick(79).ProcessedDue == 0 && host.ProcessedDueCount == 0, prefix + ".schedule.noneBefore80");
            HostTickResult t80 = host.Tick(80);
            log.Expect(t80.ProcessedDue == 1 && host.ProcessedDueCount == 1, prefix + ".schedule.onlyJiaAt80");
            CheckAppointment(host, yi, 200, 1, log, prefix + ".schedule.yiIntactAt80");
            log.Expect(host.TryGetAppointment(yi, out EntityAppointment yiStill80) && yiStill80.Ticket == yiOriginal.Ticket, prefix + ".schedule.yiTicketIntactAt80");
            long jia160 = TruthOracle.ExpectedDueX(new Position(7.1, 0, 4), 0.5, 5, 8, 1000, 80, 1000, 200, 200);
            CheckAppointment(host, jia, jia160, 1, log, prefix + ".schedule.jiaReissued160");
            log.Expect(host.TryGetAppointment(jia, out EntityAppointment jiaAfter80), prefix + ".schedule.jiaAfter80");
            log.Expect(host.SetMotion(jia, Plan(1, 0, 260, 2)) == WriteStatus.Queued, prefix + ".schedule.jiaReschedule");
            host.Tick(81);
            long jia260 = TruthOracle.ExpectedDueX(new Position(7.1, 0, 4), 0.5, 1, 8, 1000, 80, 260, 200, 200);
            log.Expect(jia260 == 260, prefix + ".schedule.truth260");
            CheckAppointment(host, jia, 260, 2, log, prefix + ".schedule.jiaDue260");
            log.Expect(host.TryGetAppointment(jia, out EntityAppointment jia2) && jia2.Ticket != jiaAfter80.Ticket, prefix + ".schedule.jiaNewTicket");
            CheckCertificate(host, jia, 260, log, prefix + ".schedule.jiaCert260");
            log.Expect(host.Tick(199).ProcessedDue == 0, prefix + ".schedule.noneAt199");
            HostTickResult t200 = host.Tick(200);
            log.Expect(t200.ProcessedDue == 1 && host.ProcessedDueCount == 2, prefix + ".schedule.onlyYiAt200");
            CheckAppointment(host, jia, 260, 2, log, prefix + ".schedule.jiaStill260At200");
            log.Expect(host.TryGetAppointment(jia, out EntityAppointment jiaAt200) && jiaAt200.Ticket == jia2.Ticket, prefix + ".schedule.jiaTicketKeptAt200");
            long yi400 = TruthOracle.ExpectedDueX(new Position(4, 0, 4), 0.5, 2, 8, 1000, 200, 1000, 200, 200);
            CheckAppointment(host, yi, yi400, 1, log, prefix + ".schedule.yiReissued400");
            log.Expect(host.Tick(259).ProcessedDue == 0, prefix + ".schedule.noneAt259");
            HostTickResult t260 = host.Tick(260);
            log.Expect(t260.ProcessedDue == 1 && host.ProcessedDueCount == 3, prefix + ".schedule.onlyJiaAt260");
            log.Expect(!host.TryGetAppointment(jia, out _) && !host.TryGetCertificate(jia, out _), prefix + ".schedule.expiredJiaNoFuture");
        }

        using (TestWorld edgeHost = CreateHost(provider))
        {
            EntityHandle edge = edgeHost.Add(21, new Position(7, 0, 4), boxUnit);
            log.Expect(edgeHost.SetMotion(edge, Plan(5, 0, 1000, 1)) == WriteStatus.Queued, prefix + ".edge.plan");
            edgeHost.Tick(0);
            long due100 = TruthOracle.ExpectedDueX(new Position(7, 0, 4), 0.5, 5, 8, 1000, 0, 1000, 200, 200);
            CheckAppointment(edgeHost, edge, due100, 1, log, prefix + ".edge.due100");
            CheckCertificate(edgeHost, edge, due100, log, prefix + ".edge.cert100");
            log.Expect(edgeHost.Tick(99).ProcessedDue == 0, prefix + ".edge.notAt99");
            log.Expect(edgeHost.Tick(100).ProcessedDue == 1, prefix + ".edge.deliveredAt100");
        }

        using (TestWorld shortHost = CreateHost(provider))
        {
            EntityHandle shortPlan = shortHost.Add(22, new Position(4, 0, 4), boxUnit);
            log.Expect(shortHost.SetMotion(shortPlan, Plan(5, 0, 45, 1)) == WriteStatus.Queued, prefix + ".shortPlan.set");
            long due45 = TruthOracle.ExpectedDueX(new Position(4, 0, 4), 0.5, 5, 8, 1000, 0, 45, 200, 200);
            log.Expect(due45 == 45, prefix + ".shortPlan.truth45");
            shortHost.Tick(0);
            CheckAppointment(shortHost, shortPlan, 45, 1, log, prefix + ".shortPlan.due45");
            CheckCertificate(shortHost, shortPlan, 45, log, prefix + ".shortPlan.cert45");
            log.Expect(shortHost.Tick(44).ProcessedDue == 0, prefix + ".shortPlan.notAt44");
            log.Expect(shortHost.Tick(45).ProcessedDue == 1, prefix + ".shortPlan.deliveredAt45");
            log.Expect(!shortHost.TryGetCertificate(shortPlan, out _) && !shortHost.TryGetAppointment(shortPlan, out _), prefix + ".shortPlan.expiredNoFuture");
        }

        using (TestWorld backlogHost = CreateHost(provider, capacity: 16))
        {
            EntityHandle a = backlogHost.Add(31, new Position(4, 0, 4), boxUnit);
            EntityHandle b = backlogHost.Add(32, new Position(4.5, 0, 4), boxUnit);
            log.Expect(backlogHost.SetMotion(a, Plan(2, 0, 1000, 1)) == WriteStatus.Queued, prefix + ".backlog.a");
            log.Expect(backlogHost.SetMotion(b, Plan(2, 0, 1000, 1)) == WriteStatus.Queued, prefix + ".backlog.b");
            backlogHost.Tick(0);
            HostTickResult jump = backlogHost.Tick(500);
            log.Expect(jump.Status == HostTickStatus.Advanced && jump.ProcessedDue == 2 && backlogHost.ProcessedDueCount == 2, prefix + ".backlog.jumpDeliversBoth");
            HostTickResult duplicate = backlogHost.Tick(500);
            log.Expect(duplicate.Status == HostTickStatus.Unchanged && duplicate.ProcessedDue == 0 && backlogHost.ProcessedDueCount == 2, prefix + ".backlog.duplicateNoRedeliver");
            HostTickResult backwards = backlogHost.Tick(400);
            log.Expect(backwards.Status == HostTickStatus.Backwards && backwards.ProcessedDue == 0 && backlogHost.NowTick == 500 && backlogHost.ProcessedDueCount == 2, prefix + ".backlog.backwardsRejected");
        }

        using (TestWorld stillHost = CreateHost(provider))
        {
            EntityHandle still = stillHost.Add(41, new Position(4, 0, 4), boxUnit);
            log.Expect(stillHost.SetMotion(still, Plan(0, 0, 1000, 1)) == WriteStatus.Queued, prefix + ".still.plan");
            stillHost.Tick(0);
            log.Expect(!stillHost.TryGetAppointment(still, out _), prefix + ".still.parkedNoAppointment");
            HostTickResult stillTick = stillHost.Tick(200);
            log.Expect(stillTick.Status == HostTickStatus.Advanced && stillTick.ProcessedDue == 0 && stillHost.ProcessedDueCount == 0, prefix + ".still.noPeriodicWork");
            log.Expect(stillHost.SetPosition(still, new Position(4, 0, 4)) == WriteStatus.Queued, prefix + ".still.wakeSample");
            stillHost.Tick(201);
            log.Expect(!stillHost.TryGetAppointment(still, out _), prefix + ".still.sampleAloneStillParked");
            log.Expect(stillHost.SetMotion(still, Plan(2, 0, 1000, 2)) == WriteStatus.Queued, prefix + ".still.wakeMotion");
            stillHost.Tick(202);
            long dueWoke = TruthOracle.ExpectedDueX(new Position(4, 0, 4), 0.5, 2, 8, 1000, 202, 1000, 200, 200);
            CheckAppointment(stillHost, still, dueWoke, 2, log, prefix + ".still.awakeAppointment");
            CheckCertificate(stillHost, still, dueWoke, log, prefix + ".still.awakeCertificate");
        }
    }

    private static void TestCancellationRestartAndRearm(DeadlineProviderKind provider, string prefix, CheckLog log)
    {
        using (TestWorld host = CreateHost(provider))
        {
            EntityHandle entity = host.Add(30, new Position(7.1, 0, 4), boxUnit);
            log.Expect(host.SetMotion(entity, Plan(5, 0, 1000, 1)) == WriteStatus.Queued, prefix + ".cancel.plan80");
            host.Tick(0);
            CheckAppointment(host, entity, TruthOracle.ExpectedDueX(new Position(7.1, 0, 4), 0.5, 5, 8, 1000, 0, 1000, 200, 200), 1, log, prefix + ".cancel.app80");
            log.Expect(host.Tick(39).ProcessedDue == 0 && host.NowTick == 39, prefix + ".cancel.advance40");
            log.Expect(host.SetMotion(entity, Plan(2, 0, 1000, 2)) == WriteStatus.Queued, prefix + ".cancel.reschedule");
            host.Tick(40);
            long expected240 = TruthOracle.ExpectedDueX(new Position(7.1, 0, 4), 0.5, 2, 8, 1000, 40, 1000, 200, 200);
            log.Expect(expected240 == 240, prefix + ".cancel.truth240");
            CheckAppointment(host, entity, 240, 2, log, prefix + ".cancel.newDue240");
            log.Expect(host.Tick(80).ProcessedDue == 0, prefix + ".cancel.oldDueCanceled");
            log.Expect(host.Tick(239).ProcessedDue == 0, prefix + ".cancel.noneAt239");
            log.Expect(host.Tick(240).ProcessedDue == 1 && host.ProcessedDueCount == 1, prefix + ".cancel.newDueDelivered");
        }

        using (TestWorld host = CreateHost(provider, capacity: 16))
        {
            EntityHandle first = host.Add(77, new Position(4, 0, 4), boxUnit);
            log.Expect(host.SetMotion(first, Plan(2, 0, 1000, 1)) == WriteStatus.Queued, prefix + ".restart.firstPlan");
            host.Tick(0);
            log.Expect(host.TryGetAppointment(first, out EntityAppointment oldAppointment) && oldAppointment.DueTick == 200, prefix + ".restart.oldAppointment");
            log.Expect(host.Remove(first) == WriteStatus.Queued, prefix + ".restart.removeFirst");
            host.Tick(1);
            log.Expect(!host.TryGetPublishedEntity(first, out _) && !host.TryGetAppointment(first, out _), prefix + ".restart.oldGone");
            EntityHandle second = host.Add(77, new Position(4, 0, 4), boxUnit);
            log.Expect(second != default && second != first && second.Generation > first.Generation, prefix + ".restart.newGeneration");
            log.Expect(second.Slot == first.Slot, prefix + ".restart.reusedSlot");
            log.Expect(host.SetMotion(second, Plan(2, 0, 1000, 1)) == WriteStatus.Queued, prefix + ".restart.newPlan");
            host.Tick(2);
            log.Expect(host.TryGetAppointment(second, out EntityAppointment newAppointment) && newAppointment.DueTick == 202 &&
                newAppointment.Ticket != oldAppointment.Ticket, prefix + ".restart.newTicket");
            log.Expect(host.SetPosition(first, new Position(4, 0, 4)) == WriteStatus.InvalidHandle, prefix + ".restart.oldHandleRejected");
            HostTickResult due = host.Tick(202);
            log.Expect(due.ProcessedDue == 1 && host.ProcessedDueCount == 1, prefix + ".restart.onlyNewGenerationDelivered");
        }

        using (TestWorld host = CreateHost(provider))
        {
            EntityHandle entity = host.Add(91, new Position(4, 0, 4), boxUnit);
            log.Expect(host.SetMotion(entity, Plan(2, 0, 1000, 1)) == WriteStatus.Queued, prefix + ".fallback.plan");
            host.Tick(0);
            bool beforeOk = host.TryGetAppointment(entity, out EntityAppointment before) && before.HasProviderTicket &&
                before.Entity == entity && before.MotionRevision == 1 && before.AppointmentRevision > 0 && before.DueTick == 200;
            log.Expect(beforeOk && TruthOracle.ExpectedDueX(new Position(4, 0, 4), 0.5, 2, 8, 1000, 0, 1000, 200, 200) == 200,
                prefix + ".fallback.before");
            long version = host.PublishedVersion;
            host.AbortPending();
            log.Expect(host.PendingOperationCount == 0 && host.PublishedVersion == version &&
                PublishedPosition(host, entity) == new Position(4, 0, 4), prefix + ".fallback.abortIntact");
            bool abortKeepsOk = host.TryGetAppointment(entity, out EntityAppointment still) && still == before &&
                still.Entity == entity && still.Ticket.IsIssued && still.Ticket == before.Ticket &&
                still.MotionRevision == 1 && still.AppointmentRevision == before.AppointmentRevision &&
                still.DueTick == 200;
            log.Expect(abortKeepsOk, prefix + ".fallback.abortKeepsAppointment");
            long renewalDue = TruthOracle.ExpectedDueX(new Position(4, 0, 4), 0.5, 2, 8, 1000, 1, 200, 200, 200);
            WriteStatus renewalStatus = host.SetMotion(entity, Plan(2, 0, 200, 2));
            log.Expect(renewalStatus == WriteStatus.Queued, prefix + ".rearm.queued");
            HostTickResult renewalTick = host.Tick(1);
            bool renewedOk = host.TryGetAppointment(entity, out EntityAppointment renewed) && renewed.Ticket.IsIssued &&
                renewed.Ticket != before.Ticket && renewed.MotionRevision == 2 &&
                renewed.AppointmentRevision > before.AppointmentRevision && renewed.DueTick == 200;
            log.Expect(renewalStatus == WriteStatus.Queued && renewalTick.Status == HostTickStatus.Advanced &&
                renewalTick.ProcessedDue == 0 && host.NowTick == 1 && renewalDue == 200 && renewedOk,
                prefix + ".fallback.renewalAccepted");
            log.Expect(host.ProviderKind == DeadlineProviderKind.FishMMO && host.ProviderId == DeadlineProviders.FishMMOProviderId &&
                host.ProviderKind == provider && host.ProviderId == DeadlineProviders.GetProviderId(provider),
                prefix + ".fallback.renewalStaysFish");
            log.Expect(renewedOk && renewed.DueTick == before.DueTick &&
                renewed.Ticket != before.Ticket && renewed.AppointmentRevision > before.AppointmentRevision &&
                renewed.MotionRevision == 2, prefix + ".fallback.renewalDuePreservedNewTicket");
            log.Expect(host.ProviderKind == DeadlineProviderKind.FishMMO && host.ProviderId == DeadlineProviders.FishMMOProviderId,
                prefix + ".rearm.providerFish");
            log.Expect(renewedOk && renewed.HasProviderTicket &&
                renewed.Entity == entity && renewed.MotionRevision == 2 && renewed.DueTick == before.DueTick &&
                renewed.Ticket != before.Ticket, prefix + ".fallback.duePreservedNewTicket");
            HostTickResult at199 = host.Tick(199);
            log.Expect(at199.ProcessedDue == 0 && host.NowTick == 199 && host.ProcessedDueCount == 0, prefix + ".fallback.notAt199");
            HostTickResult at200 = host.Tick(200);
            log.Expect(at200.ProcessedDue == 1 && host.NowTick == 200 && host.ProcessedDueCount == 1, prefix + ".fallback.dueAt200");
            long versionAt200 = host.PublishedVersion;
            HostTickResult repeat200 = host.Tick(200);
            log.Expect(repeat200.Status == HostTickStatus.Unchanged && repeat200.ProcessedDue == 0 &&
                host.NowTick == 200 && host.ProcessedDueCount == 1 && host.PublishedVersion == versionAt200 &&
                host.ProviderKind == DeadlineProviderKind.FishMMO && host.ProviderId == DeadlineProviders.FishMMOProviderId,
                prefix + ".fallback.repeat200NoRedeliver");
        }
    }

    private static void TestLayerCoverageAndBatches(DeadlineProviderKind provider, string prefix, CheckLog log)
    {
        using (TestWorld host = CreateHost(provider, 0, 0, 1))
        {
            EntityHandle entity = host.Add(61, new Position(4, 0, 4), boxUnit);
            host.Tick(0);
            log.Expect(host.TryGetDynamicRoute(entity, out DynamicRoute initialRoute) && initialRoute == DynamicRoute.Large, prefix + ".layer.initialLarge");
            BakedCell[] westCoverage = new[] { BC(-2, 0), BC(-1, 0) };
            BakedCell[] eastCoverage = new[] { BC(0, 0), BC(1, 0) };
            LayerDecision first = host.UpdateLayerCoverage(entity, westCoverage);
            log.Expect((first.Status == LayerRouteStatus.Applied || first.Status == LayerRouteStatus.Unchanged) && first.Route == DynamicRoute.Large, prefix + ".layer.westSetup");
            host.Tick(1);
            log.Expect(host.TryGetDynamicRoute(entity, out DynamicRoute westRoute) && westRoute == DynamicRoute.Large, prefix + ".layer.westRouteLarge");
            ObserverHandle west = host.RegisterObserver(View(-2, 0, -1, 0));
            ObserverHandle east = host.RegisterObserver(View(0, 0, 1, 0));
            ObserverHandle far = host.RegisterObserver(View(5, 5, 6, 5));
            host.Tick(2);
            log.Expect(west != default && east != default && far != default && host.ObserverCount == 3, prefix + ".layer.observers");
            log.Expect(host.PublishedBatches.Count == 0, prefix + ".layer.silentRegistration");
            CheckZone(host, west, entity, Zone.Visible, log, prefix + ".layer.baselineWestVisible");
            CheckZone(host, east, entity, Zone.Hidden, log, prefix + ".layer.baselineEastHidden");
            CheckZone(host, far, entity, Zone.Hidden, log, prefix + ".layer.baselineFarHidden");

            host.ClearPublishedBatches();
            long routerVersion = host.LayerRouterVersion;
            long versionBeforeMove = host.PublishedVersion;
            long largeDiffBefore = host.LargeObserverDiffCount;
            LayerDecision moved = host.UpdateLayerCoverage(entity, eastCoverage);
            log.Expect(moved.Status == LayerRouteStatus.Unchanged && moved.Route == DynamicRoute.Large &&
                moved.AddedCells == 0 && moved.RemovedCells == 0 && moved.Version == routerVersion, prefix + ".layer.a07UnchangedVersion");
            log.Expect(host.LayerRouterVersion == routerVersion, prefix + ".layer.routerVersionUnchanged");
            host.Tick(3);
            log.Expect(host.PublishedVersion == versionBeforeMove + 1, prefix + ".layer.mustPublishCoverageChange");
            log.Expect(host.PublishedBatches.Count == 2 && FindBatch(host, far, host.PublishedVersion) == null, prefix + ".layer.staticDualObserversOnce");
            CheckBatchExact(host, west, host.PublishedVersion, entity, Zone.Visible, Zone.Hidden, log, prefix + ".layer.westVisibleToHidden");
            CheckBatchExact(host, east, host.PublishedVersion, entity, Zone.Hidden, Zone.Visible, log, prefix + ".layer.eastHiddenToVisible");
            CheckZone(host, west, entity, Zone.Hidden, log, prefix + ".layer.westHidden");
            CheckZone(host, east, entity, Zone.Visible, log, prefix + ".layer.eastVisible");
            log.Expect(host.LargeObserverDiffCount >= largeDiffBefore + 1, prefix + ".layer.largeDiffCounted");

            host.ClearPublishedBatches();
            long batchBase = host.PublishedVersion;
            log.Expect(host.StageLayerCoverage(entity, westCoverage) == WriteStatus.Queued, prefix + ".batch.stageCoverage");
            log.Expect(host.StageObserverUpdate(east, View(-2, 0, -1, 0)) == WriteStatus.Queued, prefix + ".batch.stageObserver");
            log.Expect(host.PendingOperationCount == 2 && host.PublishedVersion == batchBase && PublishedPosition(host, entity) == new Position(4, 0, 4), prefix + ".batch.stagedIsolated");
            HostBatchCommitResult combined = host.CommitPending();
            host.Tick(4);
            log.Expect(combined.Status == HostBatchStatus.Unchanged && combined.PublishedVersion == batchBase && host.PublishedVersion == batchBase + 1 && host.PendingOperationCount == 0, prefix + ".batch.singleVersion");
            log.Expect(host.PublishedBatches.Count == 1, prefix + ".batch.onlyWestNetNotice");
            CheckBatchExact(host, west, host.PublishedVersion, entity, Zone.Hidden, Zone.Visible, log, prefix + ".batch.westHiddenToVisible");
            log.Expect(FindBatch(host, east, host.PublishedVersion) == null && host.TryGetObserverZone(east, entity, out Zone eastCombinedZone) && eastCombinedZone == Zone.Visible, prefix + ".batch.eastVisibleNoNet");

            host.ClearPublishedBatches();
            long roundBase = host.PublishedVersion;
            CellKey[] westTruth = TruthOracle.ExplicitObserverCells(IndexLayer.Coarse, westCoverage);
            CellKey[] eastTruth = TruthOracle.ExplicitObserverCells(IndexLayer.Coarse, eastCoverage);
            CellKey[] affectedCells = new CellKey[westTruth.Length + eastTruth.Length];
            Array.Copy(westTruth, affectedCells, westTruth.Length);
            Array.Copy(eastTruth, 0, affectedCells, westTruth.Length, eastTruth.Length);
            log.Expect(PublishedBucketsMatch(host, entity, westTruth, affectedCells, roundBase), prefix + ".roundtrip.baselineBucketsTruth");
            log.Expect(host.StageLayerCoverage(entity, eastCoverage) == WriteStatus.Queued && host.StageLayerCoverage(entity, westCoverage) == WriteStatus.Queued, prefix + ".roundtrip.stage");
            HostBatchCommitResult roundtrip = host.CommitPending();
            log.Expect(roundtrip.Status == HostBatchStatus.Unchanged && roundtrip.PublishedVersion == roundBase &&
                PublishedBucketsMatch(host, entity, westTruth, affectedCells, roundBase), prefix + ".roundtrip.pendingReadOldBuckets");
            host.Tick(5);
            log.Expect(host.NowTick == 5 && host.PendingOperationCount == 0 && host.PublishedVersion == roundBase &&
                host.PublishedBatches.Count == 0 && PublishedBucketsMatch(host, entity, westTruth, affectedCells, roundBase) &&
                host.TryGetPrecisionCoverage(entity, true, out PrecisionCoverage roundCoverage) &&
                TruthOracle.SameCells(roundCoverage.Cells.ToArray(), westTruth), prefix + ".roundtrip.zeroNet");
            log.Expect(host.TryGetDynamicRoute(entity, out DynamicRoute roundRoute) && roundRoute == DynamicRoute.Large, prefix + ".roundtrip.route");

            log.Expect(host.StageLayerCoverage(entity, eastCoverage) == WriteStatus.Queued && host.StageSetPosition(entity, new Position(12, 0, 4)) == WriteStatus.Queued, prefix + ".abort.stage");
            host.AbortPending();
            log.Expect(host.PendingOperationCount == 0 && host.PublishedVersion == roundBase && PublishedPosition(host, entity) == new Position(4, 0, 4), prefix + ".abort.noLeak");
            CheckZone(host, west, entity, Zone.Visible, log, prefix + ".abort.westStillVisible");

            log.Expect(host.StageLayerCoverage(entity, eastCoverage) == WriteStatus.Queued, prefix + ".invalidBatch.stageCoverage");
            log.Expect(host.StageRemove(entity) == WriteStatus.Queued, prefix + ".invalidBatch.stageRemove");
            log.Expect(host.StageSetPosition(entity, new Position(4, 0, 4)) == WriteStatus.InvalidHandle, prefix + ".invalidBatch.stagePostRemove");
            HostBatchCommitResult invalid = host.CommitPending();
            log.Expect(invalid.Status == HostBatchStatus.Unchanged && invalid.PublishedVersion == roundBase && host.PendingOperationCount == 2, prefix + ".invalidBatch.wholeRejected");
            log.Expect(PublishedPosition(host, entity) == new Position(4, 0, 4) && host.TryGetDynamicRoute(entity, out _), prefix + ".invalidBatch.noHalfWrite");
            CheckZone(host, west, entity, Zone.Visible, log, prefix + ".invalidBatch.westVisibleIntact");
            host.AbortPending();
            log.Expect(host.PendingOperationCount == 0, prefix + ".invalidBatch.abortClears");

            log.Expect(host.StageLayerCoverage(entity, westCoverage) == WriteStatus.Queued, prefix + ".replay.stageSame");
            HostBatchCommitResult replay = host.CommitPending();
            log.Expect(replay.Status == HostBatchStatus.Unchanged && replay.PublishedVersion == roundBase &&
                PublishedBucketsMatch(host, entity, westTruth, affectedCells, roundBase), prefix + ".replay.pendingReadOldBuckets");
            host.Tick(6);
            log.Expect(host.NowTick == 6 && host.PendingOperationCount == 0 && host.PublishedVersion == roundBase &&
                host.PublishedBatches.Count == 0 && PublishedBucketsMatch(host, entity, westTruth, affectedCells, roundBase) &&
                host.TryGetPrecisionCoverage(entity, true, out PrecisionCoverage replayCoverage) &&
                TruthOracle.SameCells(replayCoverage.Cells.ToArray(), westTruth), prefix + ".replay.idempotent");
            log.Expect(host.StageLayerCoverage(entity, eastCoverage) == WriteStatus.Queued, prefix + ".replay.stageNew");
            HostBatchCommitResult afterReplay = host.CommitPending();
            host.Tick(7);
            log.Expect(afterReplay.Status == HostBatchStatus.Unchanged && afterReplay.PublishedVersion == roundBase && host.PublishedVersion == roundBase + 1 && host.PublishedBatches.Count == 2, prefix + ".replay.versionContinues");
            log.Expect(PublishedBucketsMatch(host, entity, eastTruth, affectedCells, roundBase + 1), prefix + ".replay.changedBucketsPositiveControl");
        }

        using (TestWorld layerHost = CreateHost(provider, 2, 1, 2))
        {
            EntityHandle entity = layerHost.Add(71, new Position(4, 0, 4), boxUnit);
            layerHost.Tick(0);
            log.Expect(layerHost.TryGetDynamicRoute(entity, out DynamicRoute fineRoute) && fineRoute == DynamicRoute.Fine, prefix + ".cross.initialFine");
            BakedCell[] fourFine = new[] { BC(0, 0), BC(1, 0), BC(0, 1), BC(1, 1) };
            LayerDecision toCoarse = layerHost.UpdateLayerCoverage(entity, fourFine);
            log.Expect(toCoarse.Status == LayerRouteStatus.Unchanged && toCoarse.Route == DynamicRoute.Fine && !toCoarse.RouteChanged, prefix + ".cross.fineToCoarse");
            layerHost.Tick(1);
            log.Expect(layerHost.TryGetDynamicRoute(entity, out DynamicRoute cRoute) && cRoute == DynamicRoute.Coarse && TruthOracle.CoarseCells(fourFine, 2).Length == 1 && layerHost.TryGetPrecisionCoverage(entity, true, out PrecisionCoverage cov4) && TruthOracle.SameCells(cov4.Cells.ToArray(), TruthOracle.ExplicitObserverCells(IndexLayer.Coarse, fourFine)), prefix + ".cross.coarseCountTruth");
            BakedCell[] nineFine = new[] { BC(0, 0), BC(1, 0), BC(0, 1), BC(1, 1), BC(2, 0), BC(2, 1), BC(0, 2), BC(1, 2), BC(2, 2) };
            LayerDecision toLarge = layerHost.UpdateLayerCoverage(entity, nineFine);
            log.Expect(toLarge.Status == LayerRouteStatus.Unchanged && toLarge.Route == DynamicRoute.Coarse && !toLarge.RouteChanged, prefix + ".cross.coarseToLarge");
            layerHost.Tick(2);
            log.Expect(layerHost.TryGetDynamicRoute(entity, out DynamicRoute lRoute) && lRoute == DynamicRoute.Large && TruthOracle.CoarseCells(nineFine, 2).Length == 4 && layerHost.TryGetPrecisionCoverage(entity, true, out PrecisionCoverage cov9) && TruthOracle.SameCells(cov9.Cells.ToArray(), TruthOracle.ExplicitObserverCells(IndexLayer.Coarse, nineFine)), prefix + ".cross.largeCoarseCountTruth");
            LayerDecision backFine = layerHost.UpdateLayerCoverage(entity, new[] { BC(0, 0), BC(1, 0) });
            log.Expect(backFine.Status == LayerRouteStatus.Unchanged && backFine.Route == DynamicRoute.Large && !backFine.RouteChanged, prefix + ".cross.largeToFine");
            layerHost.Tick(3);
            log.Expect(layerHost.TryGetDynamicRoute(entity, out DynamicRoute finalRoute) && finalRoute == DynamicRoute.Fine, prefix + ".cross.finalRoute");

            EntityHandle oldEntity = layerHost.Add(72, new Position(4, 0, 4), boxUnit);
            log.Expect(layerHost.UpdateLayerCoverage(oldEntity, new[] { BC(0, 0) }).Status is LayerRouteStatus.Applied or LayerRouteStatus.Unchanged, prefix + ".old.routeSetup");
            layerHost.Tick(4);
            CellKey sharedCell = new(IndexLayer.Coarse, 0, 0);
            long removalBase = layerHost.PublishedVersion;
            WriteStatus removal = layerHost.Remove(oldEntity);
            List<EntityHandle> beforeRemovalMembers = ReadPublishedCell(layerHost, sharedCell, out ReadCount beforeRemovalRead);
            log.Expect(removal == WriteStatus.Queued && layerHost.TryGetDynamicRoute(oldEntity, out DynamicRoute stillFine) &&
                stillFine == DynamicRoute.Fine && beforeRemovalRead.Status == ReadStatus.Complete &&
                beforeRemovalRead.Version == removalBase && beforeRemovalRead.Required == 2 && beforeRemovalRead.Written == 2 &&
                beforeRemovalMembers.Count == 2 && beforeRemovalMembers.Contains(oldEntity) && beforeRemovalMembers.Contains(entity),
                prefix + ".old.pendingRemovalKeepsRouteAndBucket");
            layerHost.Tick(5);
            List<EntityHandle> afterRemovalMembers = ReadPublishedCell(layerHost, sharedCell, out ReadCount afterRemovalRead);
            log.Expect(!layerHost.TryGetDynamicRoute(oldEntity, out _) && afterRemovalRead.Status == ReadStatus.Complete &&
                afterRemovalRead.Version == removalBase + 1 && afterRemovalRead.Required == 1 && afterRemovalRead.Written == 1 &&
                afterRemovalMembers.Count == 1 && afterRemovalMembers[0] == entity, prefix + ".old.removedRouteGone");
            EntityHandle reborn = layerHost.Add(72, new Position(4, 0, 4), boxUnit);
            log.Expect(reborn != default && reborn != oldEntity && reborn.Generation > oldEntity.Generation && reborn.Slot == oldEntity.Slot, prefix + ".old.rebornNewGeneration");
            LayerDecision oldCoverage = layerHost.UpdateLayerCoverage(oldEntity, new[] { BC(1, 0) });
            log.Expect(oldCoverage.Status == LayerRouteStatus.InvalidHandle, prefix + ".old.coverageRejected");
            log.Expect(!layerHost.TryGetPrecisionCoverage(oldEntity, true, out _), prefix + ".old.precisionRejected");
            LayerDecision rebornDecision = layerHost.UpdateLayerCoverage(reborn, new[] { BC(0, 0) });
            layerHost.Tick(6);
            log.Expect((rebornDecision.Status == LayerRouteStatus.Applied || rebornDecision.Status == LayerRouteStatus.Unchanged) &&
                rebornDecision.Route == DynamicRoute.None && layerHost.TryGetDynamicRoute(reborn, out DynamicRoute rebornRoute) && rebornRoute == DynamicRoute.Fine, prefix + ".old.newGenerationIsolated");
        }
    }

    private static void TestPrecisionResponsibility(DeadlineProviderKind provider, string prefix, CheckLog log)
    {
        using TestWorld host = CreateHost(provider, 0, 0, 1);
        EntityHandle entity = host.Add(81, new Position(4, 0, 4), boxUnit);
        BakedCell[] westCoverage = new[] { BC(-2, 0), BC(-1, 0) };
        host.UpdateLayerCoverage(entity, westCoverage);
        ObserverHandle west = host.RegisterObserver(View(-2, 0, -1, 0));
        ObserverHandle far = host.RegisterObserver(View(10, 10, 11, 10));
        host.Tick(0);
        host.ClearPublishedBatches();
        CellKey c1 = new(IndexLayer.Coarse, -2, 0);
        CellKey c2 = new(IndexLayer.Coarse, -1, 0);
        bool coverageOk = host.TryGetPrecisionCoverage(entity, true, out PrecisionCoverage coverage);
        CellKey[] expectedCoverage = TruthOracle.ExplicitObserverCells(IndexLayer.Coarse, westCoverage);
        log.Expect(coverageOk && coverage != null, prefix + ".precision.coverageBuilt");
        if (coverageOk && coverage != null)
        {
            log.Expect(coverage.Layer == IndexLayer.Coarse && coverage.IsComplete && coverage.RegistrationVersion == host.PublishedVersion, prefix + ".precision.coverageMeta");
            log.Expect(TruthOracle.SameCells(coverage.Cells.ToArray(), expectedCoverage) && coverage.CellCount == 2, prefix + ".precision.fullCoverage");
            log.Expect(coverage.CellCount != 1 || coverage.Cells[0] != new CellKey(IndexLayer.Coarse, 0, 0), prefix + ".precision.notRepresentative");
        }
        long versionBefore = host.PublishedVersion;
        host.TryGetObserverZone(west, entity, out Zone zoneBefore);
        long evalBefore = host.PrecisionEvaluationCount;
        long bodyBuildBefore = host.PrecisionBodyBuildCount;

        PrecisionProbeView insideView = new(1, MakeRelations((c1, RegionCellRelation.Inside), (c2, RegionCellRelation.Inside)), false);
        bool insideOk = ObservedPrecision(host, west, entity, insideView, true, out PrecisionResult inside);
        log.Expect(insideOk && inside.Decision == PrecisionDecision.FullInsideProof && inside.Verdict == PrecisionVerdict.Visible && !inside.BodyBuilt, prefix + ".precision.fullInsideNoBody");
        bool cachedOk = ObservedPrecision(host, west, entity, insideView, true, out PrecisionResult cached);
        log.Expect(cachedOk && cached.FromCache && cached.Decision == PrecisionDecision.FullInsideProof && cached.Verdict == PrecisionVerdict.Visible && !cached.BodyBuilt, prefix + ".precision.cacheReuse");

        PrecisionProbeView outsideView = new(2, MakeRelations((c1, RegionCellRelation.Outside), (c2, RegionCellRelation.Outside)), false);
        bool outsideOk = ObservedPrecision(host, west, entity, outsideView, true, out PrecisionResult outside);
        log.Expect(outsideOk && outside.Decision == PrecisionDecision.FullOutsideProof && outside.Verdict == PrecisionVerdict.Outside && !outside.BodyBuilt, prefix + ".precision.fullOutsideNoBody");

        PrecisionProbeView mixedView = new(3, MakeRelations((c1, RegionCellRelation.Inside), (c2, RegionCellRelation.Boundary)), true);
        bool mixedOk = ObservedPrecision(host, west, entity, mixedView, true, out PrecisionResult mixed);
        log.Expect(mixedOk && mixed.Decision == PrecisionDecision.ExactGeometry && mixed.Verdict == PrecisionVerdict.Visible && mixed.BodyBuilt, prefix + ".precision.mixedExactGeometry");
        log.Expect(host.PrecisionBodyBuildCount > bodyBuildBefore, prefix + ".precision.bodyBuiltOnExact");

        PrecisionProbeView incompleteView = new(4, MakeRelations((c1, RegionCellRelation.Outside), (c2, RegionCellRelation.Outside)), true);
        bool incompleteOk = ObservedPrecision(host, west, entity, incompleteView, false, out PrecisionResult incomplete);
        log.Expect(incompleteOk && incomplete.Decision == PrecisionDecision.ExactGeometry && incomplete.Verdict == PrecisionVerdict.Visible, prefix + ".precision.incompleteProofFallback");

        PrecisionProbeView endpointView = new(5, MakeRelations((c1, RegionCellRelation.Outside), (c2, RegionCellRelation.Inside)), true);
        bool endpointOk = ObservedPrecision(host, west, entity, endpointView, true, out PrecisionResult endpoint);
        log.Expect(endpointOk && endpoint.Decision == PrecisionDecision.ExactGeometry && endpoint.Verdict == PrecisionVerdict.Visible, prefix + ".precision.endpointFallback");

        PrecisionProbeView largeView = new(6, MakeRelations((c1, RegionCellRelation.Inside), (c2, RegionCellRelation.Inside)), false);
        bool largeOk = ObservedPrecision(host, west, entity, largeView, true, out PrecisionResult largeResult);
        log.Expect(largeOk && largeResult.Decision == PrecisionDecision.FullInsideProof && largeResult.Verdict == PrecisionVerdict.Visible, prefix + ".precision.largeFullCoverage");

        PrecisionProbeView incompleteFaultView = new(7, MakeRelations((c1, RegionCellRelation.Outside), (c2, RegionCellRelation.Outside)), true);
        bool incompleteFaultOk = ObservedPrecision(host, west, entity, incompleteFaultView, false, out PrecisionResult incompleteFault);
        log.Expect(incompleteFaultOk && incompleteFault.Decision == PrecisionDecision.ExactGeometry && incompleteFault.Verdict == PrecisionVerdict.Visible, prefix + ".precision.incompleteFallback");

        log.Expect(host.PublishedVersion == versionBefore && host.PublishedBatches.Count == 0, prefix + ".precision.noSpatialPublication");
        log.Expect(host.TryGetObserverZone(west, entity, out Zone zoneAfter) && zoneAfter == zoneBefore && zoneAfter == Zone.Visible, prefix + ".precision.coarseZoneNotRewritten");
        log.Expect(host.TryGetObserverZone(far, entity, out Zone farZone) && farZone == Zone.Hidden, prefix + ".precision.unrelatedHidden");
        log.Expect(host.PrecisionBodyDirtyWriteCount == 0 && host.PrecisionEvaluationCount > evalBefore, prefix + ".precision.bodyDirtyZero");
        log.Expect(host.Remove(entity) == WriteStatus.Queued, prefix + ".precision.remove");
        host.Tick(1);
        log.Expect(!host.TryGetPrecisionCoverage(entity, true, out _) && !host.TryEvaluatePrecision(west, entity, insideView, true, out _), prefix + ".precision.oldHandleRejected");

        using TestWorld negHost = CreateHost(provider, 0, 0, 1);
        EntityHandle negEntity = negHost.Add(82, new Position(-8, 0, 4), boxUnit);
        negHost.Tick(0);
        CellKey[] negExpected = TruthOracle.BoxCells(new Position(-8, 0, 4), 1, 1, 8, IndexLayer.Coarse);
        log.Expect(TruthOracle.SameCells(negExpected, new[] { new CellKey(IndexLayer.Coarse, -2, 0), new CellKey(IndexLayer.Coarse, -1, 0) }), prefix + ".precision.negTruth");
        bool negCoverageOk = negHost.TryGetPrecisionCoverage(negEntity, true, out PrecisionCoverage negCoverage);
        CellKey[] negExpectedPrec = TruthOracle.ExplicitObserverCells(IndexLayer.Coarse, BC(-2, 0), BC(-1, 0));
        log.Expect(negCoverageOk && negCoverage != null && TruthOracle.SameCells(negCoverage.Cells.ToArray(), negExpectedPrec) &&
            negCoverage.Layer == IndexLayer.Coarse && negCoverage.CellCount == 2, prefix + ".precision.negativeGridLineCoverage");
    }

    private static void TestStagedTransactions(DeadlineProviderKind provider, string prefix, CheckLog log)
    {
        using (TestWorld host = CreateHost(provider, capacity: 32))
        {
            EntityHandle e1 = host.Add(101, new Position(4, 0, 4), boxUnit);
            EntityHandle e2 = host.Add(102, new Position(4, 0, 4), boxUnit);
            ObserverHandle west = host.RegisterObserver(View(0, 0, 1, 0));
            ObserverHandle east = host.RegisterObserver(View(1, 0, 5, 0));
            host.Tick(0);
            host.ClearPublishedBatches();
            long versionBefore = host.PublishedVersion;
            log.Expect(host.StageSetPosition(e1, new Position(12, 0, 4)) == WriteStatus.Queued &&
                host.StageSetPosition(e2, new Position(12, 0, 4)) == WriteStatus.Queued, prefix + ".staged.stageTwo");
            log.Expect(host.PendingOperationCount == 2 && host.PublishedVersion == versionBefore, prefix + ".staged.noVersionBeforeCommit");
            log.Expect(PublishedPosition(host, e1) == new Position(4, 0, 4) && PublishedPosition(host, e2) == new Position(4, 0, 4), prefix + ".staged.noPositionBeforeCommit");
            log.Expect(host.PublishedBatches.Count == 0 && CellContains(host, new CellKey(IndexLayer.Coarse, 0, 0), e1) &&
                CellContains(host, new CellKey(IndexLayer.Coarse, 0, 0), e2), prefix + ".staged.noHalfPublish");
            HostBatchCommitResult commit = host.CommitPending();
            host.Tick(1);
            log.Expect(commit.Status == HostBatchStatus.Unchanged && commit.PublishedVersion == versionBefore && host.PublishedVersion == versionBefore + 1 &&
                commit.MembershipChanges == 0 && host.PendingOperationCount == 0, prefix + ".staged.singleCommit");
            log.Expect(host.PublishedBatches.Count == 2, prefix + ".staged.twoObserverNetBatches");
            PublishedObserverBatch westBatch = FindBatch(host, west, host.PublishedVersion);
            PublishedObserverBatch eastBatch = FindBatch(host, east, host.PublishedVersion);
            bool westBatchOk = westBatch != null && westBatch.Changes.Length == 2 &&
                HasZoneChange(westBatch, e1, Zone.Visible, Zone.Preload) && HasZoneChange(westBatch, e2, Zone.Visible, Zone.Preload);
            bool eastBatchOk = eastBatch != null && eastBatch.Changes.Length == 2 &&
                HasZoneChange(eastBatch, e1, Zone.Hidden, Zone.Visible) && HasZoneChange(eastBatch, e2, Zone.Hidden, Zone.Visible);
            log.Expect(westBatchOk && eastBatchOk, prefix + ".staged.batchContents");
            CheckZone(host, west, e1, Zone.Preload, log, prefix + ".staged.westZone");
            CheckZone(host, east, e1, Zone.Visible, log, prefix + ".staged.eastZone");
            log.Expect(PublishedPosition(host, e1) == new Position(12, 0, 4) && PublishedPosition(host, e2) == new Position(12, 0, 4), prefix + ".staged.positionsCommitted");
            log.Expect(CellContains(host, new CellKey(IndexLayer.Coarse, 1, 0), e1) && CellContains(host, new CellKey(IndexLayer.Coarse, 1, 0), e2) &&
                !CellContains(host, new CellKey(IndexLayer.Coarse, 0, 0), e1) && !CellContains(host, new CellKey(IndexLayer.Coarse, 0, 0), e2), prefix + ".staged.publishedCellsCommitted");
            ZoneChange[] earlierWestChanges = westBatch != null ? (ZoneChange[])westBatch.Changes.Clone() : Array.Empty<ZoneChange>();
            long earlierWestVersion = westBatch != null ? westBatch.Version : 0;

            long motionVersion = host.PublishedVersion;
            int motionBatchesBefore = host.PublishedBatches.Count;
            log.Expect(host.StageSetMotion(e1, Plan(2, 0, 1000, 1)) == WriteStatus.Queued, prefix + ".staged.stageMotion");
            log.Expect(!host.TryGetAppointment(e1, out _) && host.PendingOperationCount == 1, prefix + ".staged.motionIsolated");
            HostBatchCommitResult motionCommit = host.CommitPending();
            host.Tick(2);
            log.Expect(motionCommit.Status == HostBatchStatus.Unchanged && host.PublishedVersion == motionVersion + 1 && motionCommit.PublishedVersion == motionVersion && motionCommit.MembershipChanges == 0, prefix + ".staged.motionCommitNoMembership");
            long expectedDueMotion = TruthOracle.ExpectedDueX(new Position(12, 0, 4), 0.5, 2, 8, 1000, 2, 1000, 200, 200);
            CheckAppointment(host, e1, expectedDueMotion, 1, log, prefix + ".staged.motionAppointment");
            CheckCertificate(host, e1, expectedDueMotion, log, prefix + ".staged.motionCertificate");
            log.Expect(host.PublishedBatches.Count == motionBatchesBefore, prefix + ".staged.motionNoObserverChange");

            long removeBase = host.PublishedVersion;
            bool appointmentBeforeInvalid = host.TryGetAppointment(e2, out _);
            host.ClearPublishedBatches();
            log.Expect(host.StageRemove(e2) == WriteStatus.Queued && host.StageSetMotion(e2, Plan(1, 0, 1000, 1)) == WriteStatus.InvalidHandle, prefix + ".staged.stageRemoveThenMotion");
            HostBatchCommitResult removeCommit = host.CommitPending();
            log.Expect(removeCommit.Status == HostBatchStatus.Unchanged && host.PublishedVersion == removeBase && host.PendingOperationCount == 1, prefix + ".staged.removePostWriteRejected");
            log.Expect(PublishedPosition(host, e2) == new Position(12, 0, 4) && host.TryGetAppointment(e2, out _) == appointmentBeforeInvalid, prefix + ".staged.invalidRemoveNoHalf");
            host.AbortPending();
            log.Expect(host.PendingOperationCount == 0, prefix + ".staged.invalidRemoveAbort");

            log.Expect(host.StageRemove(e2) == WriteStatus.Queued && host.CommitPending().Status == HostBatchStatus.Unchanged, prefix + ".staged.removeCommitted");
            host.Tick(3);
            log.Expect(!host.TryGetPublishedEntity(e2, out _) && !host.TryGetAppointment(e2, out _), prefix + ".staged.removedStateGone");
            log.Expect(westBatch != null && westBatch.Version == earlierWestVersion && SameZoneChanges(westBatch.Changes, earlierWestChanges), prefix + ".staged.firstBatchLifetimeUnchanged");

            log.Expect(host.StageLayerCoverage(e1, new[] { BC(0, 0), BC(0, 0) }) == WriteStatus.InvalidInput, prefix + ".stage.invalidDuplicateCoverage");
            log.Expect(host.StageSetPosition(e1, new Position(double.NaN, 0, 0)) == WriteStatus.InvalidInput, prefix + ".stage.invalidPosition");
            log.Expect(host.StageSetMotion(e1, new MotionPlan(new Position(double.NaN, 0, 0), 100, 1)) == WriteStatus.InvalidInput, prefix + ".stage.invalidMotion");
            log.Expect(host.StageObserverUpdate(new ObserverHandle(new WorldSession(23, 1), 9, 1), View(0, 0, 1, 0)) == WriteStatus.InvalidHandle, prefix + ".stage.invalidObserver");
            log.Expect(host.PendingOperationCount == 0, prefix + ".stage.invalidDoesNotQueue");
        }

        using (TestWorld isolationHost = CreateHost(provider, capacity: 16))
        {
            EntityHandle a = isolationHost.Add(111, new Position(4, 0, 4), boxUnit);
            EntityHandle b = isolationHost.Add(112, new Position(4, 0, 4), boxUnit);
            isolationHost.Tick(0);
            long baseVersion = isolationHost.PublishedVersion;
            log.Expect(isolationHost.StageSetPosition(a, new Position(12, 0, 4)) == WriteStatus.Queued, prefix + ".a03.stageA");
            log.Expect(isolationHost.SetPosition(b, new Position(12, 0, 4)) == WriteStatus.Queued, prefix + ".a03.directB");
            log.Expect(PublishedPosition(isolationHost, b) == new Position(4, 0, 4) && PublishedPosition(isolationHost, a) == new Position(4, 0, 4), prefix + ".a03.directDoesNotDrainStaged");
            log.Expect(isolationHost.PublishedVersion == baseVersion && isolationHost.PendingOperationCount == 2, prefix + ".a03.versionAndPending");
            isolationHost.AbortPending();
            log.Expect(isolationHost.PendingOperationCount == 0 && PublishedPosition(isolationHost, a) == new Position(4, 0, 4) &&
                PublishedPosition(isolationHost, b) == new Position(4, 0, 4) && isolationHost.PublishedVersion == baseVersion, prefix + ".a03.abortDiscardsOnlyStaged");
        }
    }

    private static WriteStatus MoveWithStaleCoverage(TestWorld host, EntityHandle entity, Position target, BakedCell[] staleCoverage)
    {
        WriteStatus status = host.SetPosition(entity, target);
        if (FaultState.Has("stale-explicit-coverage"))
        {
            host.UpdateLayerCoverage(entity, staleCoverage);
        }
        return status;
    }

    private static void TestP1ExplicitCoverageScale(DeadlineProviderKind provider, string prefix, CheckLog log)
    {
        using TestWorld host = CreateHost(provider);
        Position basePosition = new(5.5, 0, 6.5);
        EntityHandle entity = host.Add(901, basePosition, boxUnit);
        ObserverHandle west = host.RegisterObserver(View(0, 0, 2, 0));
        ObserverHandle east = host.RegisterObserver(View(1, 0, 3, 0));
        ObserverHandle far = host.RegisterObserver(View(5, 5, 6, 5));
        host.Tick(0);
        log.Expect(entity != default && west != default && east != default && far != default && host.ObserverCount == 3, prefix + ".p1_1.observers");
        CheckZone(host, west, entity, Zone.Visible, log, prefix + ".p1_1.baselineWest");
        CheckZone(host, east, entity, Zone.Hidden, log, prefix + ".p1_1.baselineEast");
        host.ClearPublishedBatches();
        long baseVersion = host.PublishedVersion;
        BakedCell[] intendedCoverage = new[] { BC(1, 0) };
        BakedCell[] effectiveCoverage = FaultState.Has("wrong-coverage-scale") ? new[] { BC(0, 0) } : intendedCoverage;
        LayerDecision decision = host.UpdateLayerCoverage(entity, effectiveCoverage);
        log.Expect(decision.Status == LayerRouteStatus.Applied || decision.Status == LayerRouteStatus.Unchanged, prefix + ".p1_1.ratio2Status");
        host.Tick(1);
        log.Expect(host.PublishedVersion == baseVersion + 1, prefix + ".p1_1.ratio2Version");
        CellKey c0 = new(IndexLayer.Coarse, 0, 0);
        CellKey c1 = new(IndexLayer.Coarse, 1, 0);
        bool ratioZones = host.TryGetObserverZone(west, entity, out Zone westZone) && westZone == Zone.Hidden &&
            host.TryGetObserverZone(east, entity, out Zone eastZone) && eastZone == Zone.Visible;
        log.Expect(ratioZones, prefix + ".p1_1.ratio2Zones");
        CheckZone(host, far, entity, Zone.Hidden, log, prefix + ".p1_1.ratio2FarHidden");
        log.Expect(CellContains(host, c1, entity) && !CellContains(host, c0, entity), prefix + ".p1_1.ratio2PublishedCell");
        CheckBatchExact(host, west, host.PublishedVersion, entity, Zone.Visible, Zone.Hidden, log, prefix + ".p1_1.ratio2WestBatch");
        CheckBatchExact(host, east, host.PublishedVersion, entity, Zone.Hidden, Zone.Visible, log, prefix + ".p1_1.ratio2EastBatch");
        log.Expect(host.PublishedBatches.Count == 2 && FindBatch(host, far, host.PublishedVersion) == null, prefix + ".p1_1.ratio2OnlyWestEast");

        host.ClearPublishedBatches();
        long backVersion = host.PublishedVersion;
        LayerDecision back = host.UpdateLayerCoverage(entity, new[] { BC(0, 0) });
        host.Tick(2);
        log.Expect((back.Status == LayerRouteStatus.Applied || back.Status == LayerRouteStatus.Unchanged) && host.PublishedVersion == backVersion + 1, prefix + ".p1_1.backVersion");
        bool backZones = host.TryGetObserverZone(west, entity, out Zone westBack) && westBack == Zone.Visible &&
            host.TryGetObserverZone(east, entity, out Zone eastBack) && eastBack == Zone.Hidden;
        log.Expect(backZones, prefix + ".p1_1.backZones");
        log.Expect(CellContains(host, c0, entity) && !CellContains(host, c1, entity), prefix + ".p1_1.backPublishedCell");
        CheckBatchExact(host, west, host.PublishedVersion, entity, Zone.Hidden, Zone.Visible, log, prefix + ".p1_1.backWestBatch");
        CheckBatchExact(host, east, host.PublishedVersion, entity, Zone.Visible, Zone.Hidden, log, prefix + ".p1_1.backEastBatch");
        log.Expect(host.PublishedBatches.Count == 2, prefix + ".p1_1.backOnlyWestEast");

        using TestWorld fineHost = CreateHost(provider, layer: IndexLayer.Fine);
        EntityHandle fineEntity = fineHost.Add(902, basePosition, boxUnit);
        ObserverHandle fineWest = fineHost.RegisterObserver(View(0, 0, 2, 0));
        ObserverHandle fineEast = fineHost.RegisterObserver(View(1, 0, 3, 0));
        fineHost.Tick(0);
        fineHost.ClearPublishedBatches();
        fineHost.UpdateLayerCoverage(fineEntity, new[] { BC(1, 0) });
        fineHost.Tick(1);
        bool fineZones = fineHost.TryGetObserverZone(fineWest, fineEntity, out Zone fineWestZone) && fineWestZone == Zone.Hidden &&
            fineHost.TryGetObserverZone(fineEast, fineEntity, out Zone fineEastZone) && fineEastZone == Zone.Visible;
        log.Expect(fineZones, prefix + ".p1_1.fineLayerZones");
        CellKey fine0 = new(IndexLayer.Fine, 0, 0);
        CellKey fine1 = new(IndexLayer.Fine, 1, 0);
        log.Expect(CellContains(fineHost, fine1, fineEntity) && !CellContains(fineHost, fine0, fineEntity), prefix + ".p1_1.fineLayerPublished");
        bool fineCoverageOk = fineHost.TryGetPrecisionCoverage(fineEntity, true, out PrecisionCoverage fineCoverage) && fineCoverage != null;
        CellKey[] fineExpected = TruthOracle.ExplicitPrecisionCells(DynamicRoute.Fine, BC(1, 0));
        log.Expect(fineCoverageOk && fineCoverage.Layer == IndexLayer.Fine && TruthOracle.SameCells(fineCoverage.Cells.ToArray(), fineExpected), prefix + ".p1_1.fineLayerPrecision");
    }

    private static void TestP1ExplicitCoverageInvalidation(DeadlineProviderKind provider, string prefix, CheckLog log)
    {
        using TestWorld host = CreateHost(provider, 0, 0, 1);
        Position basePosition = new(5.5, 0, 6.5);
        Position eastPosition = new(13.5, 0, 5.5);
        EntityHandle entity = host.Add(911, basePosition, boxUnit);
        ObserverHandle west = host.RegisterObserver(View(-2, 0, -1, 0));
        ObserverHandle east = host.RegisterObserver(View(1, 0, 3, 0));
        ObserverHandle far = host.RegisterObserver(View(5, 5, 6, 5));
        BakedCell[] westCoverage = new[] { BC(-2, 0), BC(-1, 0) };
        CellKey westA = new(IndexLayer.Coarse, -2, 0);
        CellKey westB = new(IndexLayer.Coarse, -1, 0);
        CellKey eastCell = new(IndexLayer.Coarse, 1, 0);
        host.Tick(0);
        host.ClearPublishedBatches();
        long baseVersion = host.PublishedVersion;
        host.UpdateLayerCoverage(entity, westCoverage);
        host.Tick(1);
        log.Expect(host.PublishedVersion == baseVersion + 1, prefix + ".p1_2.westSetupVersion");
        bool westSetup = host.TryGetObserverZone(west, entity, out Zone westSetupZone) && westSetupZone == Zone.Visible &&
            host.TryGetObserverZone(east, entity, out Zone eastSetupZone) && eastSetupZone == Zone.Hidden;
        log.Expect(westSetup, prefix + ".p1_2.westSetupZones");
        log.Expect(CellContains(host, westA, entity) && CellContains(host, westB, entity), prefix + ".p1_2.westSetupPublished");
        log.Expect(host.TryGetPrecisionCoverage(entity, true, out PrecisionCoverage westCoverageProof) && westCoverageProof != null &&
            TruthOracle.SameCells(westCoverageProof.Cells.ToArray(), TruthOracle.ExplicitObserverCells(IndexLayer.Coarse, BC(-2, 0), BC(-1, 0))),
            prefix + ".p1_2.westSetupPrecision");

        host.ClearPublishedBatches();
        long moveBase = host.PublishedVersion;
        log.Expect(MoveWithStaleCoverage(host, entity, eastPosition, westCoverage) == WriteStatus.Queued, prefix + ".p1_2.moveStatus");
        host.Tick(2);
        log.Expect(PublishedPosition(host, entity) == eastPosition, prefix + ".p1_2.position");
        log.Expect(host.PublishedVersion == moveBase + 1, prefix + ".p1_2.positionVersion");
        bool positionZones = host.TryGetObserverZone(west, entity, out Zone westMoved) && westMoved == Zone.Hidden &&
            host.TryGetObserverZone(east, entity, out Zone eastMoved) && eastMoved == Zone.Visible;
        log.Expect(positionZones, prefix + ".p1_2.positionZones");
        CheckZone(host, far, entity, Zone.Hidden, log, prefix + ".p1_2.positionFarHidden");
        CellKey[] expectedPositionCells = TruthOracle.BoxCells(eastPosition, 1, 1, 8, IndexLayer.Coarse);
        log.Expect(TruthOracle.SameCells(expectedPositionCells, new[] { eastCell }), prefix + ".p1_2.positionTruthCells");
        bool snapshotOk = host.TryGetPublishedEntity(entity, out HostEntitySnapshot movedSnapshot) && TruthOracle.SameCells(movedSnapshot.RegisteredCells, expectedPositionCells);
        log.Expect(snapshotOk, prefix + ".p1_2.positionSnapshotCells");
        log.Expect(CellContains(host, eastCell, entity) && !CellContains(host, westA, entity) && !CellContains(host, westB, entity),
            prefix + ".p1_2.positionPublishedCells");
        CheckBatchExact(host, west, host.PublishedVersion, entity, Zone.Visible, Zone.Hidden, log, prefix + ".p1_2.positionWestBatch");
        CheckBatchExact(host, east, host.PublishedVersion, entity, Zone.Hidden, Zone.Visible, log, prefix + ".p1_2.positionEastBatch");
        log.Expect(host.PublishedBatches.Count == 2 && FindBatch(host, far, host.PublishedVersion) == null, prefix + ".p1_2.positionOnlyWestEast");

        CellKey currentPrecisionCell = new(IndexLayer.Coarse, 1, 0);
        PrecisionProbeView currentView = new(11, MakeRelations((currentPrecisionCell, RegionCellRelation.Inside)), false);
        long precisionVersionBefore = host.PublishedVersion;
        int precisionBatchesBefore = host.PublishedBatches.Count;
        bool currentOk = ObservedPrecision(host, east, entity, currentView, true, out PrecisionResult currentResult);
        log.Expect(currentOk && currentResult.Decision == PrecisionDecision.FullInsideProof && currentResult.Verdict == PrecisionVerdict.Visible && !currentResult.BodyBuilt,
            prefix + ".p1_2.precisionCurrent");
        log.Expect(host.PublishedVersion == precisionVersionBefore && host.PublishedBatches.Count == precisionBatchesBefore &&
            host.TryGetObserverZone(east, entity, out Zone afterPrecisionZone) && afterPrecisionZone == Zone.Visible, prefix + ".p1_2.precisionNoRewrite");
        log.Expect(host.PrecisionBodyDirtyWriteCount == 0, prefix + ".p1_2.precisionBodyDirtyZero");

        bool coverageCurrentOk = host.TryGetPrecisionCoverage(entity, true, out PrecisionCoverage currentCoverage) && currentCoverage != null;
        log.Expect(coverageCurrentOk && currentCoverage.Layer == IndexLayer.Coarse &&
            TruthOracle.SameCells(currentCoverage.Cells.ToArray(), TruthOracle.ExplicitObserverCells(IndexLayer.Coarse, BC(1, 0))) &&
            currentCoverage.IsComplete, prefix + ".p1_2.precisionCoverageCurrent");
        if (coverageCurrentOk && currentCoverage != null)
        {
            log.Expect(!host.TryEvaluatePrecision(default(ObserverHandle), entity, currentView, true, out _), prefix + ".p1_2.forgedMissingEndpoint");
            log.Expect(!host.TryEvaluatePrecision(east, entity, null, true, out _), prefix + ".p1_2.forgedRepresentative");
            PrecisionProbeView negativeVersion = new(-1, MakeRelations((currentPrecisionCell, RegionCellRelation.Inside)), false);
            log.Expect(!host.TryEvaluatePrecision(east, entity, negativeVersion, true, out _), prefix + ".p1_2.forgedVersion");
            log.Expect(host.TryGetPrecisionCoverage(entity, false, out PrecisionCoverage unprovedCoverage) && unprovedCoverage != null && !unprovedCoverage.IsComplete,
                prefix + ".p1_2.forgedLayer");
            bool sameAccepted = host.TryEvaluatePrecision(east, entity, currentView, true, out PrecisionResult accepted) &&
                accepted.Decision == PrecisionDecision.FullInsideProof && accepted.Verdict == PrecisionVerdict.Visible;
            log.Expect(sameAccepted, prefix + ".p1_2.currentCoverageAccepted");
            ObserverHandle foreignObserver = new(new WorldSession(entity.Owner.WorldId + 9999, entity.Owner.SessionId), east.Slot, east.Generation);
            log.Expect(!host.TryEvaluatePrecision(foreignObserver, entity, currentView, true, out _), prefix + ".p1_2.nullCoverageRejected");
        }
        PrecisionProbeView incompleteView = new(12, MakeRelations((currentPrecisionCell, RegionCellRelation.Outside)), true);
        bool incompleteFallbackOk = ObservedPrecision(host, east, entity, incompleteView, false, out PrecisionResult incompleteFallback);
        log.Expect(incompleteFallbackOk && incompleteFallback.Decision == PrecisionDecision.ExactGeometry && incompleteFallback.Verdict == PrecisionVerdict.Visible,
            prefix + ".p1_2.incompleteFallbackCurrent");
        log.Expect(host.TryGetPrecisionCoverage(entity, false, out PrecisionCoverage incompleteCoverage) && incompleteCoverage != null && !incompleteCoverage.IsComplete,
            prefix + ".p1_2.incompleteFlagNotProven");

        using (TestWorld stagedHost = CreateHost(provider, 0, 0, 1))
        {
            EntityHandle stagedEntity = stagedHost.Add(912, basePosition, boxUnit);
            ObserverHandle stagedWest = stagedHost.RegisterObserver(View(-2, 0, -1, 0));
            ObserverHandle stagedEast = stagedHost.RegisterObserver(View(1, 0, 3, 0));
            stagedHost.UpdateLayerCoverage(stagedEntity, westCoverage);
            stagedHost.Tick(0);
            stagedHost.ClearPublishedBatches();
            long stagedBase = stagedHost.PublishedVersion;
            log.Expect(stagedHost.StageSetPosition(stagedEntity, eastPosition) == WriteStatus.Queued, prefix + ".p1_2.stagedStage");
            log.Expect(PublishedPosition(stagedHost, stagedEntity) == basePosition && stagedHost.PublishedVersion == stagedBase, prefix + ".p1_2.stagedIsolated");
            HostBatchCommitResult stagedCommit = stagedHost.CommitPending();
            stagedHost.Tick(1);
            log.Expect(stagedCommit.Status == HostBatchStatus.Unchanged && stagedHost.PublishedVersion == stagedBase + 1 && stagedCommit.PublishedVersion == stagedBase, prefix + ".p1_2.stagedCommit");
            bool stagedZones = stagedHost.TryGetObserverZone(stagedWest, stagedEntity, out Zone stagedWestZone) && stagedWestZone == Zone.Hidden &&
                stagedHost.TryGetObserverZone(stagedEast, stagedEntity, out Zone stagedEastZone) && stagedEastZone == Zone.Visible;
            log.Expect(stagedZones, prefix + ".p1_2.stagedZones");
            log.Expect(CellContains(stagedHost, eastCell, stagedEntity) && !CellContains(stagedHost, westA, stagedEntity) && !CellContains(stagedHost, westB, stagedEntity),
                prefix + ".p1_2.stagedPublishedCells");
            CheckBatchExact(stagedHost, stagedWest, stagedHost.PublishedVersion, stagedEntity, Zone.Visible, Zone.Hidden, log, prefix + ".p1_2.stagedWestBatch");
            CheckBatchExact(stagedHost, stagedEast, stagedHost.PublishedVersion, stagedEntity, Zone.Hidden, Zone.Visible, log, prefix + ".p1_2.stagedEastBatch");
            bool stagedCoverageOk = stagedHost.TryGetPrecisionCoverage(stagedEntity, true, out PrecisionCoverage stagedCoverage) && stagedCoverage != null &&
                TruthOracle.SameCells(stagedCoverage.Cells.ToArray(), TruthOracle.ExplicitObserverCells(IndexLayer.Coarse, BC(1, 0)));
            log.Expect(stagedCoverageOk, prefix + ".p1_2.stagedPrecisionCoverageCurrent");
        }

        using (TestWorld dueHost = CreateHost(provider, 0, 0, 1))
        {
            Position duePosition = new(7.1, 0, 4);
            EntityHandle dueEntity = dueHost.Add(913, duePosition, boxUnit);
            ObserverHandle dueWest = dueHost.RegisterObserver(View(-2, 0, -1, 0));
            ObserverHandle dueEast = dueHost.RegisterObserver(View(0, 0, 2, 0));
            ObserverHandle dueFar = dueHost.RegisterObserver(View(5, 5, 6, 5));
            dueHost.UpdateLayerCoverage(dueEntity, westCoverage);
            dueHost.Tick(0);
            dueHost.ClearPublishedBatches();
            long dueBase = dueHost.PublishedVersion;
            log.Expect(dueHost.SetMotion(dueEntity, Plan(5, 0, 1000, 1)) == WriteStatus.Queued, prefix + ".p1_2.dueMotion");
            dueHost.Tick(1);
            long dueTick = TruthOracle.ExpectedDueX(duePosition, 0.5, 5, 8, 1000, 1, 1000, 200, 200);
            CheckAppointment(dueHost, dueEntity, dueTick, 1, log, prefix + ".p1_2.dueAppointment");
            log.Expect(dueHost.PublishedVersion == dueBase + 1, prefix + ".p1_2.dueMotionInvalidatesExplicit");
            log.Expect(TriggerDueTick(dueHost, dueTick, dueEntity, westCoverage).ProcessedDue == 1, prefix + ".p1_2.dueProcessed");
            log.Expect(dueHost.PublishedVersion == dueBase + 2, prefix + ".p1_2.dueVersion");
            bool dueZones = dueHost.TryGetObserverZone(dueWest, dueEntity, out Zone dueWestZone) && dueWestZone == Zone.Hidden &&
                dueHost.TryGetObserverZone(dueEast, dueEntity, out Zone dueEastZone) && dueEastZone == Zone.Visible;
            log.Expect(dueZones, prefix + ".p1_2.dueZones");
            CellKey dueG = new(IndexLayer.Coarse, 0, 0);
            log.Expect(CellContains(dueHost, dueG, dueEntity) && !CellContains(dueHost, westA, dueEntity) && !CellContains(dueHost, westB, dueEntity),
                prefix + ".p1_2.duePublishedCells");
            bool dueSnapshotOk = dueHost.TryGetPublishedEntity(dueEntity, out HostEntitySnapshot dueSnapshot) &&
                TruthOracle.SameCells(dueSnapshot.RegisteredCells, new[] { dueG });
            log.Expect(dueSnapshotOk, prefix + ".p1_2.dueSnapshotCells");
            CheckBatchExact(dueHost, dueWest, dueBase + 1, dueEntity, Zone.Visible, Zone.Hidden, log, prefix + ".p1_2.dueWestBatch");
            CheckBatchExact(dueHost, dueEast, dueBase + 1, dueEntity, Zone.Hidden, Zone.Visible, log, prefix + ".p1_2.dueEastBatch");
            log.Expect(FindBatch(dueHost, dueFar, dueBase + 1) == null && dueHost.PublishedBatches.Count == 2, prefix + ".p1_2.dueUnrelatedNoBatch");
            long dueAfterVersion = dueHost.PublishedVersion;
            int dueAfterBatches = dueHost.PublishedBatches.Count;
            HostTickResult repeatDue = dueHost.Tick(dueTick);
            log.Expect(repeatDue.Status == HostTickStatus.Unchanged && repeatDue.ProcessedDue == 0 &&
                dueHost.PublishedVersion == dueAfterVersion && dueHost.PublishedBatches.Count == dueAfterBatches, prefix + ".p1_2.dueRepeatNoRedeliver");
            bool dueCoverageOk = dueHost.TryGetPrecisionCoverage(dueEntity, true, out PrecisionCoverage dueCoverage) && dueCoverage != null &&
                dueCoverage.IsComplete && TruthOracle.SameCells(dueCoverage.Cells.ToArray(), TruthOracle.ExplicitObserverCells(IndexLayer.Coarse, BC(0, 0)));
            log.Expect(dueCoverageOk, prefix + ".p1_2.duePrecisionCoverageCurrent");
        }
    }

    private static HostTickResult TriggerDueTick(TestWorld host, long tick, EntityHandle entity, BakedCell[] staleCoverage)
    {
        HostTickResult result = host.Tick(tick);
        if (FaultState.Has("due-recheck-stale-coverage"))
        {
            host.UpdateLayerCoverage(entity, staleCoverage);
        host.Tick(tick + 1);
        }
        return result;
    }

    private static void TestP2RegionAndClosedEndpoints(DeadlineProviderKind provider, string prefix, CheckLog log)
    {
        using (TestWorld visibleHost = CreateHost(provider, visibleTicks: 120, preloadTicks: 300, externalTicks: 500))
        {
            EntityHandle entity = visibleHost.Add(921, new Position(4, 0, 4), boxUnit);
            log.Expect(visibleHost.SetMotion(entity, Plan(5, 0, 1000, 1)) == WriteStatus.Queued, prefix + ".p2_6.visiblePlan");
            visibleHost.Tick(0);
            long due = TruthOracle.ExpectedDueX(new Position(4, 0, 4), 0.5, 5, 8, 1000, 0, 1000, 200, 120);
            log.Expect(due == 120, prefix + ".p2_6.visibleTruth");
            CheckAppointment(visibleHost, entity, 120, 1, log, prefix + ".p2_6.visibleDue120");
            CheckCertificate(visibleHost, entity, 120, log, prefix + ".p2_6.visibleCert120");
            log.Expect(visibleHost.Tick(119).ProcessedDue == 0, prefix + ".p2_6.visibleNot119");
            log.Expect(visibleHost.Tick(120).ProcessedDue == 1, prefix + ".p2_6.visibleAt120");
        }

        using (TestWorld preloadHost = CreateHost(provider, visibleTicks: 150, preloadTicks: 90, externalTicks: 300))
        {
            EntityHandle entity = preloadHost.Add(922, new Position(4, 0, 4), boxUnit);
            log.Expect(preloadHost.SetMotion(entity, Plan(2, 0, 1000, 1)) == WriteStatus.Queued, prefix + ".p2_6.preloadPlan");
            preloadHost.Tick(0);
            long due = TruthOracle.ExpectedDueX(new Position(4, 0, 4), 0.5, 2, 8, 1000, 0, 1000, 200, 90);
            log.Expect(due == 90, prefix + ".p2_6.preloadTruth");
            CheckAppointment(preloadHost, entity, 90, 1, log, prefix + ".p2_6.preloadDue90");
            CheckCertificate(preloadHost, entity, 90, log, prefix + ".p2_6.preloadCert90");
            log.Expect(preloadHost.Tick(89).ProcessedDue == 0, prefix + ".p2_6.preloadNot89");
            log.Expect(preloadHost.Tick(90).ProcessedDue == 1, prefix + ".p2_6.preloadAt90");
        }

        using TestWorld endpointHost = CreateHost(provider, safetyMargin: 0.0);
        Position linePosition = new(7.5, 0, 4.5);
        EntityHandle lineEntity = endpointHost.Add(931, linePosition, boxUnit);
        endpointHost.Tick(0);
        CellKey[] lineExpected = TruthOracle.BoxCells(linePosition, 1, 1, 8, IndexLayer.Coarse);
        CellKey line0 = new(IndexLayer.Coarse, 0, 0);
        CellKey line1 = new(IndexLayer.Coarse, 1, 0);
        log.Expect(TruthOracle.SameCells(lineExpected, new[] { line0, line1 }), prefix + ".p2_7.lineTruth");
        bool lineSnap = endpointHost.TryGetPublishedEntity(lineEntity, out HostEntitySnapshot lineSnapshot) && TruthOracle.SameCells(lineSnapshot.RegisteredCells, lineExpected);
        log.Expect(lineSnap, prefix + ".p2_7.lineSnapshot");
        log.Expect(CellContains(endpointHost, line0, lineEntity) && CellContains(endpointHost, line1, lineEntity), prefix + ".p2_7.linePublished");
        bool linePrecision = endpointHost.TryGetPrecisionCoverage(lineEntity, true, out PrecisionCoverage lineCoverage) && lineCoverage != null &&
            lineCoverage.IsComplete && TruthOracle.SameCells(lineCoverage.Cells.ToArray(), TruthOracle.ExplicitObserverCells(IndexLayer.Coarse, BC(0, 0), BC(1, 0)));
        log.Expect(linePrecision, prefix + ".p2_7.linePrecisionEndpoint");

        Position negPosition = new(-8.5, 0, 4.5);
        EntityHandle negEntity = endpointHost.Add(932, negPosition, boxUnit);
        endpointHost.Tick(1);
        CellKey[] negExpected = TruthOracle.BoxCells(negPosition, 1, 1, 8, IndexLayer.Coarse);
        CellKey negA = new(IndexLayer.Coarse, -2, 0);
        CellKey negB = new(IndexLayer.Coarse, -1, 0);
        log.Expect(TruthOracle.SameCells(negExpected, new[] { negA, negB }), prefix + ".p2_7.negTruth");
        bool negSnap = endpointHost.TryGetPublishedEntity(negEntity, out HostEntitySnapshot negSnapshot) && TruthOracle.SameCells(negSnapshot.RegisteredCells, negExpected);
        log.Expect(negSnap, prefix + ".p2_7.negSnapshot");
        log.Expect(CellContains(endpointHost, negA, negEntity) && CellContains(endpointHost, negB, negEntity), prefix + ".p2_7.negPublished");
        bool negPrecision = endpointHost.TryGetPrecisionCoverage(negEntity, true, out PrecisionCoverage negCoverage) && negCoverage != null &&
            negCoverage.IsComplete && TruthOracle.SameCells(negCoverage.Cells.ToArray(), TruthOracle.ExplicitObserverCells(IndexLayer.Coarse, BC(-2, 0), BC(-1, 0)));
        log.Expect(negPrecision, prefix + ".p2_7.negPrecisionEndpoint");

        using TestWorld rejectHost = CreateHost(provider);
        EntityHandle rejectEntity = rejectHost.Add(941, new Position(4, 0, 4), boxUnit);
        rejectHost.Tick(0);
        long rejectVersion = rejectHost.PublishedVersion;
        log.Expect(rejectHost.StageRemove(rejectEntity) == WriteStatus.Queued && rejectHost.StageSetPosition(rejectEntity, new Position(12, 0, 4)) == WriteStatus.InvalidHandle,
            prefix + ".p2_1.stageInvalid");
        HostBatchCommitResult rejected = rejectHost.CommitPending();
        log.Expect(rejected.Status == HostBatchStatus.Unchanged && rejected.Status != HostBatchStatus.Committed &&
            rejected.MembershipChanges == 0 && rejected.PublishedVersion == rejectVersion, prefix + ".p2_1.precheckRejected");
        log.Expect(PublishedPosition(rejectHost, rejectEntity) == new Position(4, 0, 4) && rejectHost.TryGetPublishedEntity(rejectEntity, out _) &&
            rejectHost.PublishedBatches.Count == 0, prefix + ".p2_1.noSideEffects");
        rejectHost.AbortPending();
        log.Expect(rejectHost.PendingOperationCount == 0, prefix + ".p2_1.abortClean");
    }

    private static bool SameZoneChanges(ZoneChange[] left, ZoneChange[] right)
    {
        if (left.Length != right.Length)
        {
            return false;
        }
        for (int i = 0; i < left.Length; i++)
        {
            if (left[i] != right[i])
            {
                return false;
            }
        }
        return true;
    }
}
