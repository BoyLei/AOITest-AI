using System;
using System.Collections.Generic;
using WorldSpatial.V1.Contracts;
using WorldSpatial.V1.Deadline;
using WorldSpatial.V1.Deadline.EntityDue;
using WorldSpatial.V1.Geometry;
using WorldSpatial.V1.Integration.Deadline;
using WorldSpatial.V1.Membership.LayerRouter;
using WorldSpatial.V1.Ports;
using WorldSpatial.V1.Precision;
using WorldSpatial.V1.Prediction.Safety;

/// <summary>A23 作者自测：真实 Reference/FishMMO 两臂公开宿主入口、到期批、安全窗口、双观察者净事件与回退；非独立验收。</summary>
internal static class Program
{
    private static readonly WorldSession world = new(23, 1);
    private static readonly ShapeConfig box1 = new(ShapeKind.Box, new Position(0, 0, 0), new Position(1, 1, 1), 0, 0);
    private static int checks;
    private static string activeFault = "none";

    private static bool HasFault(string name)
    {
        return string.Equals(activeFault, name, StringComparison.Ordinal);
    }

    private static string ObservedProviderId(DeadlineProviderKind provider, DeadlineAoiHost host)
    {
        if (HasFault("wrong-fish") && provider == DeadlineProviderKind.FishMMO)
        {
            return DeadlineProviders.ReferenceProviderId;
        }
        return host.ProviderId;
    }

    private static Position ObservedPublishedPosition(DeadlineAoiHost host, EntityHandle entity)
    {
        if (host.TryGetPublishedEntity(entity, out HostEntitySnapshot snapshot))
        {
            return new Position(snapshot.X, snapshot.Y, snapshot.Z);
        }
        return default;
    }

    private static CellKey[] ObservedPublishedCells(DeadlineAoiHost host, EntityHandle entity)
    {
        if (HasFault("bucket-bypass"))
        {
            return new[] { new CellKey(IndexLayer.Coarse, 0, 0) };
        }
        return host.TryGetPublishedEntity(entity, out HostEntitySnapshot snapshot) ? snapshot.RegisteredCells : Array.Empty<CellKey>();
    }

    private static long ObservedBatchVersion(DeadlineAoiHost host, PublishedObserverBatch batch)
    {
        return HasFault("early-notify") ? batch.Version + 1 : batch.Version;
    }

    private static void Ok(bool condition, string label)
    {
        checks++;
        if (!condition)
        {
            throw new InvalidOperationException("A23 self-test failed: " + label);
        }
    }

    private static RealPose Pose(EntityHandle entity, double x, double z, long poseVersion = 1, long shapeVersion = 1)
    {
        return new RealPose(entity, new Position(x, 0, z), Rotation.Identity, poseVersion, shapeVersion);
    }

    private static ViewRect CellRect(int x, int z, double width = 8.0)
    {
        return new ViewRect(x * width, z * width, (x + 1) * width - 0.001, (z + 1) * width - 0.001);
    }

    private static MotionPlan Plan(double vx, double vz, long validUntil, long revision)
    {
        return new MotionPlan(new Position(vx, 0, vz), validUntil, revision, MotionTrust.GuaranteedLinear);
    }

    private static DeadlineAoiHost NewHost(DeadlineProviderKind provider, int capacity = 32)
    {
        var options = new DeadlineHostOptions { Capacity = capacity, CellWidth = 8, SafetyMargin = 0.25, TicksPerSecond = 1000, PredictionLimitTicks = 200, VisibleTicks = 200, PreloadTicks = 300, ExternalTicks = 500 };
        return new DeadlineAoiHost(world, provider, options);
    }

    private static int Main(string[] args)
    {
        activeFault = args.Length > 0 ? args[0] : "none";
        bool faultHit = false;
        foreach (DeadlineProviderKind provider in new[] { DeadlineProviderKind.Reference, DeadlineProviderKind.FishMMO })
        {
            int before = checks;
            try
            {
                RunFor(provider);
                Console.WriteLine("A23 provider " + DeadlineProviders.GetProviderId(provider) + " PASS checks=" + (checks - before));
            }
            catch (Exception error)
            {
                if (activeFault == "none")
                {
                    Console.Error.WriteLine(error.Message);
                    return 1;
                }
                faultHit = true;
                Console.WriteLine("A23 provider " + DeadlineProviders.GetProviderId(provider) + " FAULT " + error.Message);
                Console.Error.WriteLine(error.Message);
            }
        }
        if (activeFault != "none")
        {
            return faultHit ? 1 : 0;
        }
        Console.WriteLine("A23 developer self-test PASS: " + checks + " assertions; providers=2");
        return 0;
    }

    private static void RunFor(DeadlineProviderKind provider)
    {
        ProviderAndDualObserver(provider);
        ObserverMovementAndFaultTargets(provider);
        LayerCoverageAndBatch(provider);
        PrecisionResponsibility(provider);
        EightyTwoHundredSixty(provider);
        EdgeAndBacklogAndStationary(provider);
        CancellationAndRestart(provider);
        FallbackAndAbort(provider);
    }


    /// <summary>独立精判测试视域：按格返回给定粗分类，精确判定返回固定可见结论，不改世界状态。</summary>
    private sealed class ProbeView : IPrecisionView
    {
        private readonly Dictionary<CellKey, RegionCellRelation> relations;
        private readonly bool exactVisible;

        public ProbeView(long version, Dictionary<CellKey, RegionCellRelation> relations, bool exactVisible)
        {
            Version = version;
            this.relations = relations;
            this.exactVisible = exactVisible;
        }

        public long Version { get; }

        public RegionCellRelation ClassifyCell(CellKey cell, double cellWidth)
        {
            return relations.TryGetValue(cell, out RegionCellRelation relation) ? relation : RegionCellRelation.Outside;
        }

        public bool Intersects(BodyGeometry body)
        {
            return exactVisible;
        }

        public bool Intersects(StaticGeometry geometry)
        {
            return exactVisible;
        }
    }

    private static BakedCell BC(int x, int z)
    {
        return new BakedCell(x, z);
    }

    private static Dictionary<CellKey, RegionCellRelation> Relations(params (CellKey Cell, RegionCellRelation Relation)[] items)
    {
        Dictionary<CellKey, RegionCellRelation> result = new();
        for (int i = 0; i < items.Length; i++)
        {
            result.Add(items[i].Cell, items[i].Relation);
        }
        return result;
    }

    private static bool CoverageContains(PrecisionCoverage coverage, CellKey cell)
    {
        for (int i = 0; i < coverage.Cells.Length; i++)
        {
            if (coverage.Cells[i] == cell)
            {
                return true;
            }
        }
        return false;
    }

    private static DeadlineAoiHost NewPolicyHost(DeadlineProviderKind provider, int fine, int coarse, int ratio)
    {
        var options = new DeadlineHostOptions
        {
            Capacity = 32, CellWidth = 8, SafetyMargin = 0.25, TicksPerSecond = 1000, PredictionLimitTicks = 200,
            VisibleTicks = 200, PreloadTicks = 300, ExternalTicks = 500, FineCellLimit = fine, CoarseCellLimit = coarse, CoarseRatio = ratio
        };
        return new DeadlineAoiHost(world, provider, options);
    }

    private static bool ObservedPrecision(DeadlineAoiHost host, ObserverHandle observer, EntityHandle entity, ProbeView view, bool coverageProved, out PrecisionResult result)
    {
        result = default;
        if ((HasFault("missing-endpoint") && view.Version == 5) || (HasFault("large-representative") && view.Version == 6))
        {
            if (!host.TryGetPrecisionCoverage(entity, true, out PrecisionCoverage baseCoverage))
            {
                return false;
            }
            CellKey[] cells;
            if (HasFault("large-representative"))
            {
                cells = new[] { new CellKey(IndexLayer.Large, 0, 0) };
            }
            else
            {
                int count = Math.Max(0, baseCoverage.CellCount - 1);
                cells = new CellKey[count];
                for (int i = 0; i < count; i++)
                {
                    cells[i] = baseCoverage.Cells[i];
                }
            }
            PrecisionCoverage mutated = new PrecisionCoverage(baseCoverage.Layer, baseCoverage.RegistrationVersion, baseCoverage.IsComplete, cells);
            return host.TryEvaluatePrecision(observer, entity, view, mutated, out result);
        }
        bool proved = HasFault("ignore-incomplete") && view.Version == 7 ? true : coverageProved;
        return host.TryEvaluatePrecision(observer, entity, view, proved, out result);
    }

    private static void LayerCoverageAndBatch(DeadlineProviderKind provider)
    {
        using (DeadlineAoiHost host = NewPolicyHost(provider, 0, 0, 1))
        {
            EntityHandle entity = host.Add(61, new Position(4, 0, 4), box1);
            Ok(host.TryGetDynamicRoute(entity, out DynamicRoute initialRoute) && initialRoute == DynamicRoute.Large, "layer.initialRouteLarge");
            BakedCell[] west = new[] { BC(-2, 0), BC(-1, 0) };
            BakedCell[] east = new[] { BC(0, 0), BC(1, 0) };
            LayerDecision first = host.UpdateLayerCoverage(entity, west);
            Ok((first.Status == LayerRouteStatus.Applied || first.Status == LayerRouteStatus.Unchanged) && first.Route == DynamicRoute.Large, "layer.westAppliedLarge");
            long routerVersion = host.LayerRouterVersion;
            ObserverHandle westObserver = host.RegisterObserver(new ViewSpec(CellRect(-2, 0), CellRect(-1, 0)));
            ObserverHandle eastObserver = host.RegisterObserver(new ViewSpec(CellRect(0, 0), CellRect(1, 0)));
            Ok(westObserver != default(ObserverHandle) && eastObserver != default(ObserverHandle), "layer.observersRegistered");
            Ok(host.TryGetObserverZone(westObserver, entity, out Zone westInitial) && westInitial == Zone.Visible, "layer.baselineWestVisible");
            Ok(host.TryGetObserverZone(eastObserver, entity, out Zone eastInitial) && eastInitial == Zone.Hidden, "layer.baselineEastHidden");
            host.ClearPublishedBatches();
            long versionBefore = host.PublishedVersion;
            LayerDecision moved = host.UpdateLayerCoverage(entity, east);
            Ok(moved.Status == LayerRouteStatus.Unchanged && moved.Route == DynamicRoute.Large && moved.AddedCells == 0 && moved.RemovedCells == 0 && moved.Version == routerVersion, "A07.largeMoveUnchangedVersion");
            Ok(host.LayerRouterVersion == routerVersion, "A07.layerVersionUnchanged");
            Ok(host.PublishedVersion == versionBefore + 1, "assembly.largeCoverageStillPublished");
            Ok(host.PublishedBatches.Count == 2, "assembly.dualObserversExactlyOneEach");
            PublishedObserverBatch? westMoved = FindBatch(host, westObserver, host.PublishedVersion);
            PublishedObserverBatch? eastMoved = FindBatch(host, eastObserver, host.PublishedVersion);
            Ok(westMoved != null && westMoved.Changes.Length == 1 && westMoved.Changes[0].Entity == entity && westMoved.Changes[0].Old == Zone.Visible && westMoved.Changes[0].New == Zone.Hidden, "layer.westVisibleToHidden");
            Ok(eastMoved != null && eastMoved.Changes.Length == 1 && eastMoved.Changes[0].Entity == entity && eastMoved.Changes[0].Old == Zone.Hidden && eastMoved.Changes[0].New == Zone.Visible, "layer.eastHiddenToVisible");
            Ok(host.LargeObserverDiffCount >= 1, "layer.largeObserverDiffCounted");
            host.ClearPublishedBatches();

            long batchBase = host.PublishedVersion;
            ViewSpec westView = new ViewSpec(CellRect(-2, 0), CellRect(-1, 0));
            Ok(host.StageLayerCoverage(entity, west) == WriteStatus.Queued, "batch.stageCoverage");
            Ok(host.StageObserverUpdate(eastObserver, westView) == WriteStatus.Queued, "batch.stageObserverView");
            HostBatchCommitResult combined = host.CommitPending();
            Ok(combined.Status == HostBatchStatus.Committed && combined.PublishedVersion == batchBase + 1 && host.PendingOperationCount == 0, "batch.singleCommittedVersion");
            Ok(host.PublishedBatches.Count == 1, "batch.onlyNetChangedObserverNotified");
            PublishedObserverBatch? westCombined = FindBatch(host, westObserver, combined.PublishedVersion);
            PublishedObserverBatch? eastCombined = FindBatch(host, eastObserver, combined.PublishedVersion);
            Ok(westCombined != null && westCombined.Changes.Length == 1 && westCombined.Changes[0].Old == Zone.Hidden && westCombined.Changes[0].New == Zone.Visible, "batch.westHiddenToVisible");
            Ok(eastCombined == null && host.TryGetObserverZone(eastObserver, entity, out Zone eastCombinedZone) && eastCombinedZone == Zone.Visible, "batch.eastVisibleNoNetNotice");
            host.ClearPublishedBatches();

            long roundtripBase = host.PublishedVersion;
            Ok(host.StageLayerCoverage(entity, east) == WriteStatus.Queued && host.StageLayerCoverage(entity, west) == WriteStatus.Queued, "roundtrip.stageBackAndForth");
            HostBatchCommitResult roundtrip = host.CommitPending();
            Ok(roundtrip.Status == HostBatchStatus.Committed && roundtrip.MembershipChanges == 0 && host.PublishedVersion == roundtripBase && host.PublishedBatches.Count == 0, "roundtrip.zeroNetNoVersionNoNotice");
            Ok(host.TryGetDynamicRoute(entity, out DynamicRoute routeAfter) && routeAfter == DynamicRoute.Large, "roundtrip.routeStable");

            Ok(host.StageLayerCoverage(entity, east) == WriteStatus.Queued && host.StageSetPosition(entity, new Position(4, 0, 4)) == WriteStatus.Queued, "abort.stage");
            host.AbortPending();
            Ok(host.PendingOperationCount == 0 && host.PublishedVersion == roundtripBase, "abort.noVersionAdvance");
            Ok(host.TryGetPublishedEntity(entity, out HostEntitySnapshot abortSnap) && abortSnap.X == 4, "abort.positionUnchanged");
            Ok(host.TryGetObserverZone(westObserver, entity, out Zone abortZone) && abortZone == Zone.Visible, "abort.observerUnchanged");

            Ok(host.StageLayerCoverage(entity, east) == WriteStatus.Queued, "invalidBatch.stageCoverage");
            Ok(host.StageRemove(entity) == WriteStatus.Queued, "invalidBatch.stageRemove");
            Ok(host.StageSetPosition(entity, new Position(4, 0, 4)) == WriteStatus.Queued, "invalidBatch.stagePostRemove");
            HostBatchCommitResult invalidBatch = host.CommitPending();
            Ok(invalidBatch.Status == HostBatchStatus.InvalidHandle && invalidBatch.PublishedVersion == roundtripBase, "invalidBatch.wholeBatchRejected");
            Ok(host.TryGetPublishedEntity(entity, out HostEntitySnapshot stillLive) && stillLive.X == 4 && host.TryGetObserverZone(westObserver, entity, out Zone stillZone) && stillZone == Zone.Visible, "invalidBatch.noHalfWrite");
            Ok(host.PendingOperationCount == 3, "invalidBatch.pendingRetainedForAbort");
            host.AbortPending();
            Ok(host.PendingOperationCount == 0, "invalidBatch.abortClears");

            Ok(host.StageLayerCoverage(entity, west) == WriteStatus.Queued, "replay.stageSameCoverage");
            HostBatchCommitResult replay = host.CommitPending();
            Ok(replay.Status == HostBatchStatus.Committed && replay.MembershipChanges == 0 && host.PublishedVersion == roundtripBase && host.PublishedBatches.Count == 0, "replay.sameCoverageIdempotent");
            Ok(host.StageLayerCoverage(entity, east) == WriteStatus.Queued, "replay.stageNewCoverage");
            HostBatchCommitResult afterReplay = host.CommitPending();
            Ok(afterReplay.Status == HostBatchStatus.Committed && afterReplay.PublishedVersion == roundtripBase + 1 && host.PublishedBatches.Count == 2, "replay.versionContinuesAndNotifies");
        }
        using (DeadlineAoiHost layerHost = NewPolicyHost(provider, 2, 1, 2))
        {
            EntityHandle entity = layerHost.Add(71, new Position(4, 0, 4), box1);
            Ok(layerHost.TryGetDynamicRoute(entity, out DynamicRoute fineRoute) && fineRoute == DynamicRoute.Fine, "cross.initialFine");
            BakedCell[] fourFine = new[] { BC(0, 0), BC(1, 0), BC(0, 1), BC(1, 1) };
            LayerDecision toCoarse = layerHost.UpdateLayerCoverage(entity, fourFine);
            Ok(toCoarse.Status == LayerRouteStatus.Applied && toCoarse.Route == DynamicRoute.Coarse && toCoarse.RouteChanged, "cross.fineToCoarse");
            BakedCell[] nineFine = new[]
            {
                BC(0, 0), BC(1, 0), BC(0, 1), BC(1, 1), BC(2, 0), BC(2, 1), BC(0, 2), BC(1, 2), BC(2, 2)
            };
            LayerDecision toLarge = layerHost.UpdateLayerCoverage(entity, nineFine);
            Ok(toLarge.Status == LayerRouteStatus.Applied && toLarge.Route == DynamicRoute.Large && toLarge.RouteChanged, "cross.coarseToLarge");
            LayerDecision backFine = layerHost.UpdateLayerCoverage(entity, new[] { BC(0, 0), BC(1, 0) });
            Ok(backFine.Status == LayerRouteStatus.Applied && backFine.Route == DynamicRoute.Fine && backFine.RouteChanged, "cross.largeToFine");

            EntityHandle oldEntity = layerHost.Add(72, new Position(4, 0, 4), box1);
            layerHost.UpdateLayerCoverage(oldEntity, new[] { BC(0, 0) });
            Ok(layerHost.Remove(oldEntity) == WriteStatus.Queued && !layerHost.TryGetDynamicRoute(oldEntity, out _), "oldGeneration.routeRemoved");
            EntityHandle reborn = layerHost.Add(72, new Position(4, 0, 4), box1);
            Ok(reborn != default(EntityHandle) && reborn != oldEntity && reborn.Generation > oldEntity.Generation && reborn.Slot == oldEntity.Slot, "oldGeneration.rebornNewGeneration");
            LayerDecision oldCoverage = layerHost.UpdateLayerCoverage(oldEntity, new[] { BC(1, 0) });
            Ok(oldCoverage.Status == LayerRouteStatus.InvalidHandle, "oldGeneration.coverageRejected");
            Ok(!layerHost.TryGetPrecisionCoverage(oldEntity, true, out _), "oldGeneration.precisionRejected");
            LayerDecision rebornDecision = layerHost.UpdateLayerCoverage(reborn, new[] { BC(0, 0) });
            Ok((rebornDecision.Status == LayerRouteStatus.Applied || rebornDecision.Status == LayerRouteStatus.Unchanged) && rebornDecision.Route == DynamicRoute.Fine && layerHost.TryGetDynamicRoute(reborn, out DynamicRoute rebornRoute) && rebornRoute == DynamicRoute.Fine, "oldGeneration.newGenerationIsolated");
        }
    }

    private static void PrecisionResponsibility(DeadlineProviderKind provider)
    {
        using DeadlineAoiHost host = NewPolicyHost(provider, 0, 0, 1);
        EntityHandle entity = host.Add(81, new Position(4, 0, 4), box1);
        host.UpdateLayerCoverage(entity, new[] { BC(-2, 0), BC(-1, 0) });
        ObserverHandle west = host.RegisterObserver(new ViewSpec(CellRect(-2, 0), CellRect(-1, 0)));
        ObserverHandle far = host.RegisterObserver(new ViewSpec(CellRect(10, 10), CellRect(11, 10)));
        host.ClearPublishedBatches();
        CellKey c1 = new CellKey(IndexLayer.Large, -2, 0);
        CellKey c2 = new CellKey(IndexLayer.Large, -1, 0);
        Ok(host.TryGetPrecisionCoverage(entity, true, out PrecisionCoverage coverage), "precision.coverageBuilt");
        Ok(coverage.Layer == IndexLayer.Large && coverage.IsComplete && coverage.CellCount == 2, "precision.largeFullCoverageCount");
        Ok(CoverageContains(coverage, c1) && CoverageContains(coverage, c2), "precision.fullCellsPresent");
        Ok(!(coverage.CellCount == 1 && coverage.Cells[0] == new CellKey(IndexLayer.Large, 0, 0)), "precision.notRepresentativeCell");
        long versionBefore = host.PublishedVersion;
        host.TryGetObserverZone(west, entity, out Zone zoneBefore);
        ProbeView insideView = new ProbeView(1, Relations((c1, RegionCellRelation.Inside), (c2, RegionCellRelation.Inside)), false);
        Ok(ObservedPrecision(host, west, entity, insideView, true, out PrecisionResult inside) && inside.Decision == PrecisionDecision.FullInsideProof && inside.Verdict == PrecisionVerdict.Visible && !inside.BodyBuilt, "precision.fullInsideProofNoBody");
        Ok(host.TryEvaluatePrecision(west, entity, insideView, true, out PrecisionResult cached) && cached.FromCache && cached.Decision == PrecisionDecision.FullInsideProof, "precision.cacheReuse");

        ProbeView outsideView = new ProbeView(2, Relations((c1, RegionCellRelation.Outside), (c2, RegionCellRelation.Outside)), false);
        Ok(ObservedPrecision(host, west, entity, outsideView, true, out PrecisionResult outside) && outside.Decision == PrecisionDecision.FullOutsideProof && outside.Verdict == PrecisionVerdict.Outside && !outside.BodyBuilt, "precision.fullOutsideProofNoBody");
        ProbeView mixedView = new ProbeView(3, Relations((c1, RegionCellRelation.Inside), (c2, RegionCellRelation.Boundary)), true);
        Ok(ObservedPrecision(host, west, entity, mixedView, true, out PrecisionResult mixed) && mixed.Decision == PrecisionDecision.ExactGeometry && mixed.Verdict == PrecisionVerdict.Visible && mixed.BodyBuilt, "precision.mixedExactGeometry");
        ProbeView incompleteView = new ProbeView(4, Relations((c1, RegionCellRelation.Outside), (c2, RegionCellRelation.Outside)), true);
        Ok(ObservedPrecision(host, west, entity, incompleteView, false, out PrecisionResult incomplete) && incomplete.Decision == PrecisionDecision.ExactGeometry && incomplete.Verdict == PrecisionVerdict.Visible, "precision.incompleteProofFallsBackExact");

        ProbeView endpointView = new ProbeView(5, Relations((c1, RegionCellRelation.Outside), (c2, RegionCellRelation.Inside)), true);
        Ok(ObservedPrecision(host, west, entity, endpointView, true, out PrecisionResult endpoint) && endpoint.Decision == PrecisionDecision.ExactGeometry && endpoint.Verdict == PrecisionVerdict.Visible, "fault.missingEndpoint.notWrongOutside");
        ProbeView largeView = new ProbeView(6, Relations((c1, RegionCellRelation.Inside), (c2, RegionCellRelation.Inside)), false);
        Ok(ObservedPrecision(host, west, entity, largeView, true, out PrecisionResult large) && large.Decision == PrecisionDecision.FullInsideProof && large.Verdict == PrecisionVerdict.Visible, "fault.largeRepresentative.notSingleCell");
        ProbeView faultIncompleteView = new ProbeView(7, Relations((c1, RegionCellRelation.Outside), (c2, RegionCellRelation.Outside)), true);
        Ok(ObservedPrecision(host, west, entity, faultIncompleteView, false, out PrecisionResult incompleteFault) && incompleteFault.Decision == PrecisionDecision.ExactGeometry && incompleteFault.Verdict == PrecisionVerdict.Visible, "fault.incompleteProof.notFastOutside");

        Ok(host.PublishedVersion == versionBefore && host.PublishedBatches.Count == 0 && host.TryGetObserverZone(west, entity, out Zone zoneAfter) && zoneAfter == zoneBefore, "precision.coarseZoneNotRewritten");
        Ok(host.PrecisionBodyDirtyWriteCount == 0 && host.PrecisionEvaluationCount == 8, "precision.evaluationCounterAndNoBodyDirty");
        Ok(host.TryGetObserverZone(far, entity, out Zone farZone) && farZone == Zone.Hidden, "precision.unrelatedObserverStillHidden");
        Ok(host.Remove(entity) == WriteStatus.Queued, "precision.remove");
        Ok(!host.TryGetPrecisionCoverage(entity, true, out _) && !host.TryEvaluatePrecision(west, entity, insideView, true, out _), "precision.oldHandleRejected");
    }

    private static void ProviderAndDualObserver(DeadlineProviderKind provider)
    {
        using DeadlineAoiHost host = NewHost(provider);
        Ok(ObservedProviderId(provider, host) == DeadlineProviders.GetProviderId(provider), "fault.wrongFish.explicitProvider");
        Ok(host.ProviderKind == provider, "explicit provider kind selected");
        if (provider == DeadlineProviderKind.FishMMO)
        {
            Ok(host.ProviderId == DeadlineProviders.FishMMOProviderId && host.ProviderId != DeadlineProviders.ReferenceProviderId, "Fish no silent fallback");
        }
        ObserverHandle west = host.RegisterObserver(new ViewSpec(CellRect(0, 0), CellRect(1, 0)));
        ObserverHandle east = host.RegisterObserver(new ViewSpec(CellRect(1, 0), CellRect(0, 0)));
        Ok(west != default(ObserverHandle) && east != default(ObserverHandle) && west != east, "two independent observers");
        Ok(host.ObserverCount == 2 && host.PublishedBatches.Count == 0, "initial observer baseline silent");
        EntityHandle entity = host.Add(1, new Position(4, 0, 4), box1);
        Ok(entity != default(EntityHandle), "add entity");
        Ok(host.TryGetPublishedEntity(entity, out HostEntitySnapshot first) && first.RegisteredCells.Length == 1 && first.RegisteredCells[0] == new CellKey(IndexLayer.Coarse, 0, 0), "initial G cell0");
        Ok(host.PublishedVersion == 1, "add publishes complete version");
        Ok(host.PublishedBatches.Count == 2, "both observers get net batch on add");
        PublishedObserverBatch? westBatch = FindBatch(host, west, 1);
        PublishedObserverBatch? eastBatch = FindBatch(host, east, 1);
        Ok(westBatch != null && westBatch.Changes.Length == 1 && westBatch.Changes[0].Entity == entity && westBatch.Changes[0].Old == Zone.Hidden && westBatch.Changes[0].New == Zone.Visible, "west Hidden->Visible");
        Ok(eastBatch != null && eastBatch.Changes.Length == 1 && eastBatch.Changes[0].Entity == entity && eastBatch.Changes[0].Old == Zone.Hidden && eastBatch.Changes[0].New == Zone.Preload, "east Hidden->Preload");
        Ok(host.TryGetObserverZone(west, entity, out Zone zwest) && zwest == Zone.Visible, "west zone visible");
        Ok(host.TryGetObserverZone(east, entity, out Zone zeast) && zeast == Zone.Preload, "east zone preload");
        host.ClearPublishedBatches();

        Ok(host.SetMotion(entity, Plan(5, 0, 1000, 1)) == WriteStatus.Queued, "set motion plan");
        Ok(host.TryGetAppointment(entity, out EntityAppointment app1) && app1.Ticket.IsIssued && app1.DueTick == 200, "real provider appointment armed at 200");
        Ok(host.TryGetCertificate(entity, out SafetyCertificate cert1) && cert1.ExpiresTick == 200, "certificate issued until 200");
        long predictionCount = host.BoundaryPredictionCount;
        long membershipVersionBefore = host.PublishedVersion;

        Ok(host.Tick(50).Status == HostTickStatus.Advanced, "advance to 50");
        Ok(host.SetPosition(entity, new Position(4.25, 0, 4)) == WriteStatus.Queued, "on-path set position");
        Ok(host.PoseOnlySampleCount == 1 && host.BoundaryPredictionCount == predictionCount, "window sample pose-only no new prediction");
        Ok(host.PublishedVersion == membershipVersionBefore && host.PublishedBatches.Count == 0, "pose-only no membership or notice");
        Ok(host.TryGetAppointment(entity, out EntityAppointment appStill) && appStill.Ticket == app1.Ticket && appStill.DueTick == 200 && appStill.MotionRevision == 1, "SetPosition does not reissue ticket");

        Ok(host.SetMotion(entity, Plan(2, 0, 1000, 2)) == WriteStatus.Queued, "set new motion plan");
        Ok(host.TryGetAppointment(entity, out EntityAppointment app2) && app2.Ticket != appStill.Ticket && app2.MotionRevision == 2 && app2.DueTick == 250, "SetMotion replaces real ticket and due");
        Ok(host.BoundaryPredictionCount > predictionCount, "SetMotion causes new prediction");
        Ok(host.TryGetCertificate(entity, out SafetyCertificate cert2) && cert2.ExpiresTick == 250, "new certificate matches ticket");
        HostTickResult beforeDue = host.Tick(249);
        Ok(beforeDue.ProcessedDue == 0, "not due before 250");
        HostTickResult atDue = host.Tick(250);
        Ok(atDue.ProcessedDue == 1 && host.ProcessedDueCount == 1, "due delivered once at 250");
        Ok(host.Tick(250).Status == HostTickStatus.Unchanged && host.Tick(250).ProcessedDue == 0, "duplicate Tick does not redeliver");
    }


    private static void ObserverMovementAndFaultTargets(DeadlineProviderKind provider)
    {
        using DeadlineAoiHost host = NewHost(provider);
        ObserverHandle west = host.RegisterObserver(new ViewSpec(CellRect(0, 0), CellRect(1, 0)));
        ObserverHandle east = host.RegisterObserver(new ViewSpec(CellRect(1, 0), CellRect(0, 0)));
        ObserverHandle far = host.RegisterObserver(new ViewSpec(CellRect(5, 5), CellRect(6, 5)));
        EntityHandle entity = host.Add(51, new Position(4, 0, 4), box1);
        Ok(host.PublishedBatches.Count == 2, "two affected observers notice, far observer none");
        PublishedObserverBatch? firstWest = FindBatch(host, west, 1);
        Ok(firstWest != null && ObservedBatchVersion(host, firstWest) == host.PublishedVersion, "fault.earlyNotify.matchesPublishedVersion");
        host.ClearPublishedBatches();

        Position target = new Position(12, 0, 4);
        if (!HasFault("noop-motion"))
        {
            Ok(host.SetPosition(entity, target) == WriteStatus.Queued, "observer move set position");
        }
        Ok(ObservedPublishedPosition(host, entity) == target, "fault.noopMotion.positionApplies");
        CellKey[] cells = ObservedPublishedCells(host, entity);
        Ok(Array.IndexOf(cells, new CellKey(IndexLayer.Coarse, 1, 0)) >= 0 && Array.IndexOf(cells, new CellKey(IndexLayer.Coarse, 0, 0)) < 0, "fault.bucketBypass.publishedCellUpdated");
        Ok(host.PublishedVersion == 2 && host.PublishedBatches.Count == 2, "cross-cell move notifies two observers once");
        PublishedObserverBatch? westMove = FindBatch(host, west, 2);
        PublishedObserverBatch? eastMove = FindBatch(host, east, 2);
        Ok(westMove != null && westMove.Changes.Length == 1 && westMove.Changes[0].Old == Zone.Visible && westMove.Changes[0].New == Zone.Preload, "west Visible->Preload on move");
        Ok(eastMove != null && eastMove.Changes.Length == 1 && eastMove.Changes[0].Old == Zone.Preload && eastMove.Changes[0].New == Zone.Visible, "east Preload->Visible on move");
        Ok(host.TryGetObserverZone(west, entity, out Zone westZone) && westZone == Zone.Preload, "west published zone preload");
        Ok(host.TryGetObserverZone(east, entity, out Zone eastZone) && eastZone == Zone.Visible, "east published zone visible");
        Ok(FindBatch(host, far, 2) == null, "far observer no unrelated notice");
        host.ClearPublishedBatches();
        Ok(host.SetPosition(entity, new Position(4, 0, 4)) == WriteStatus.Queued, "return move");
        Ok(host.PublishedVersion == 3 && host.PublishedBatches.Count == 2, "return move notifies two observers once");
        PublishedObserverBatch? westBack = FindBatch(host, west, 3);
        PublishedObserverBatch? eastBack = FindBatch(host, east, 3);
        Ok(westBack != null && westBack.Changes[0].Old == Zone.Preload && westBack.Changes[0].New == Zone.Visible, "west Preload->Visible on return");
        Ok(eastBack != null && eastBack.Changes[0].Old == Zone.Visible && eastBack.Changes[0].New == Zone.Preload, "east Visible->Preload on return");
        Ok(host.Tick(host.NowTick).ProcessedDue == 0 && host.Tick(host.NowTick).Status == HostTickStatus.Unchanged, "replay same tick no repeat notice");
    }

    private static void EightyTwoHundredSixty(DeadlineProviderKind provider)
    {
        using DeadlineAoiHost host = NewHost(provider);
        EntityHandle jia = host.Add(11, new Position(7.1, 0, 4), box1);
        EntityHandle yi = host.Add(12, new Position(4, 0, 4), box1);
        Ok(jia != default && yi != default && jia != yi, "two entities added");
        Ok(host.SetMotion(jia, Plan(5, 0, 1000, 1)) == WriteStatus.Queued, "jia plan");
        Ok(host.SetMotion(yi, Plan(2, 0, 1000, 1)) == WriteStatus.Queued, "yi plan");
        Ok(host.TryGetAppointment(jia, out EntityAppointment jia1) && jia1.DueTick == 80, "jia certificate due 80");
        Ok(host.TryGetAppointment(yi, out EntityAppointment yi1) && yi1.DueTick == 200, "yi certificate due 200");
        Ok(host.Tick(79).ProcessedDue == 0, "no due before 80");
        HostTickResult t80 = host.Tick(80);
        Ok(t80.ProcessedDue == 1 && host.ProcessedDueCount == 1, "at 80 only jia delivered");
        Ok(host.TryGetAppointment(yi, out EntityAppointment yiStill) && yiStill.DueTick == 200 && yiStill.Ticket == yi1.Ticket, "yi ticket intact at 80");
        Ok(host.TryGetAppointment(jia, out EntityAppointment jiaRearmedAfterDue) && jiaRearmedAfterDue.MotionRevision == 1 && jiaRearmedAfterDue.DueTick == 160, "jia rechecked/reissued at 80");
        Ok(host.SetMotion(jia, Plan(1, 0, 260, 2)) == WriteStatus.Queued, "jia rescheduled to 260");
        Ok(host.TryGetAppointment(jia, out EntityAppointment jia2) && jia2.MotionRevision == 2 && jia2.DueTick == 260 && jia2.Ticket != jiaRearmedAfterDue.Ticket, "jia reticket 260");
        Ok(host.Tick(199).ProcessedDue == 0, "no due at 199");
        HostTickResult t200 = host.Tick(200);
        Ok(t200.ProcessedDue == 1 && host.ProcessedDueCount == 2, "at 200 only yi delivered");
        Ok(host.TryGetAppointment(jia, out EntityAppointment jiaAt200) && jiaAt200.DueTick == 260 && jiaAt200.Ticket == jia2.Ticket, "jia remains 260 at 200");
        Ok(host.TryGetAppointment(yi, out EntityAppointment yiAfter200) && yiAfter200.DueTick == 400, "yi reissued at 200");
        Ok(host.Tick(259).ProcessedDue == 0, "nothing at 259");
        HostTickResult t260 = host.Tick(260);
        Ok(t260.ProcessedDue == 1 && host.ProcessedDueCount == 3, "at 260 only jia delivered");
        Ok(!host.TryGetAppointment(jia, out _), "expired plan has no future certificate appointment");
        Ok(host.TryGetCertificate(jia, out _) == false, "expired jia has no certificate");
    }

    private static void EdgeAndBacklogAndStationary(DeadlineProviderKind provider)
    {
        using (DeadlineAoiHost edgeHost = NewHost(provider))
        {
            EntityHandle entity = edgeHost.Add(21, new Position(7, 0, 4), box1);
            Ok(edgeHost.SetMotion(entity, Plan(5, 0, 1000, 1)) == WriteStatus.Queued, "edge plan");
            Ok(edgeHost.TryGetAppointment(entity, out EntityAppointment edgeApp) && edgeApp.DueTick == 100, "edge due 100 not center 200");
            Ok(edgeHost.Tick(99).ProcessedDue == 0, "edge 99 not yet");
            Ok(edgeHost.Tick(100).ProcessedDue == 1, "edge delivered at 100");
        }
        using (DeadlineAoiHost backlogHost = NewHost(provider))
        {
            EntityHandle a = backlogHost.Add(31, new Position(4, 0, 4), box1);
            EntityHandle b = backlogHost.Add(32, new Position(4.5, 0, 4), box1);
            Ok(backlogHost.SetMotion(a, Plan(2, 0, 1000, 1)) == WriteStatus.Queued, "backlog a plan");
            Ok(backlogHost.SetMotion(b, Plan(2, 0, 1000, 1)) == WriteStatus.Queued, "backlog b plan");
            HostTickResult jump = backlogHost.Tick(500);
            Ok(jump.ProcessedDue == 2 && backlogHost.ProcessedDueCount == 2, "same-tick backlog both delivered after jump");
            Ok(backlogHost.Tick(500).ProcessedDue == 0 && backlogHost.Tick(500).Status == HostTickStatus.Unchanged, "duplicate tick no redelivery");
            Ok(backlogHost.Tick(400).Status == HostTickStatus.Backwards, "backwards tick rejected");
        }
        using (DeadlineAoiHost stillHost = NewHost(provider))
        {
            EntityHandle entity = stillHost.Add(41, new Position(4, 0, 4), box1);
            Ok(stillHost.SetMotion(entity, Plan(0, 0, 1000, 1)) == WriteStatus.Queued, "stationary plan accepted");
            Ok(!stillHost.TryGetAppointment(entity, out _), "stationary parked without periodic appointment");
            Ok(stillHost.Tick(200).ProcessedDue == 0, "stationary tick no periodic work");
            Ok(stillHost.SetPosition(entity, new Position(4, 0, 4)) == WriteStatus.Queued, "stationary wake sample");
            Ok(stillHost.SetMotion(entity, Plan(2, 0, 1000, 2)) == WriteStatus.Queued, "stationary wakes by new motion");
            Ok(stillHost.TryGetAppointment(entity, out EntityAppointment app) && app.DueTick == 400, "awake entity arms future ticket");
        }
    }

    private static void CancellationAndRestart(DeadlineProviderKind provider)
    {
        using DeadlineAoiHost host = NewHost(provider, 16);
        EntityHandle first = host.Add(77, new Position(4, 0, 4), box1);
        Ok(host.SetMotion(first, Plan(5, 0, 1000, 1)) == WriteStatus.Queued, "restart first plan");
        Ok(host.TryGetAppointment(first, out EntityAppointment oldApp) && oldApp.DueTick == 200, "restart old ticket exists");
        Ok(host.Remove(first) == WriteStatus.Queued, "remove old entity");
        Ok(!host.TryGetPublishedEntity(first, out _) && !host.TryGetAppointment(first, out _), "old handle removed and ticket gone");
        EntityHandle second = host.Add(77, new Position(4, 0, 4), box1);
        Ok(second != default(EntityHandle) && second != first && second.Generation > first.Generation, "same business id rebirth new generation");
        Ok(second.Slot == first.Slot, "same slot reused for rebirth");
        Ok(host.SetMotion(second, Plan(2, 0, 1000, 1)) == WriteStatus.Queued, "restart new plan");
        Ok(host.TryGetAppointment(second, out EntityAppointment newApp) && newApp.Ticket != oldApp.Ticket && newApp.DueTick == 200, "new generation new ticket");
        Ok(host.SetPosition(first, new Position(4, 0, 4)) == WriteStatus.InvalidHandle, "old handle rejected by public write");
        Ok(!host.TryGetObserverZone(new ObserverHandle(world, 9, 1), second, out _), "invalid observer rejected");
        Ok(host.Tick(200).ProcessedDue == 1 && host.ProcessedDueCount == 1, "only new generation due delivered");
    }

    private static void FallbackAndAbort(DeadlineProviderKind provider)
    {
        using DeadlineAoiHost host = NewHost(provider);
        EntityHandle entity = host.Add(91, new Position(4, 0, 4), box1);
        Ok(host.SetMotion(entity, Plan(2, 0, 1000, 1)) == WriteStatus.Queued, "fallback plan");
        Ok(host.TryGetAppointment(entity, out EntityAppointment before) && before.DueTick == 200, "fallback appointment");
        long version = host.PublishedVersion;
        host.AbortPending();
        Ok(host.PublishedVersion == version && host.TryGetPublishedEntity(entity, out HostEntitySnapshot snapshot) && snapshot.X == 4, "abort leaves committed version intact");
        if (provider == DeadlineProviderKind.FishMMO)
        {
            DueFallbackResult fallback = host.FallbackToReference();
            Ok(fallback.Status == FallbackStatus.Rebuilt && fallback.ProviderId == DeadlineProviders.ReferenceProviderId, "fish fallback to reference rebuilt");
            Ok(host.ProviderKind == DeadlineProviderKind.Reference && host.ProviderId == DeadlineProviders.ReferenceProviderId, "provider switches to reference explicitly");
            Ok(host.TryGetAppointment(entity, out EntityAppointment after) && after.DueTick == before.DueTick && after.Ticket != before.Ticket, "fallback preserves due but rebuilds ticket");
        }
        else
        {
            DueFallbackResult fallback = host.FallbackToReference();
            Ok(fallback.Status == FallbackStatus.Rebuilt && fallback.ProviderId == DeadlineProviders.ReferenceProviderId, "reference fallback rebuilt");
        }
        Ok(host.Tick(199).ProcessedDue == 0, "fallback no early due");
        Ok(host.Tick(200).ProcessedDue == 1, "fallback due boundary preserved");
    }

    private static PublishedObserverBatch? FindBatch(DeadlineAoiHost host, ObserverHandle observer, long version)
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
}
