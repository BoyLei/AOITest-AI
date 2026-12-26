using System;
using System.Collections.Generic;
using WorldSpatial.V1.Contracts;
using WorldSpatial.V1.Deadline;
using WorldSpatial.V1.Deadline.EntityDue;
using WorldSpatial.V1.Integration.Deadline;
using WorldSpatial.V1.Integration.PublicFacade;
using WorldSpatial.V1.Membership.LayerRouter;
using WorldSpatial.V1.Ports;
using WorldSpatial.V1.Prediction.Safety;
using WorldSpatial.V1.Precision;

namespace Independent.A24;

/// <summary>A24 独立套件分册：E03 朝向/体型/运动失效真实几何与净事件、A16 统一层标签精判、E07 同 Fish 续期与撤销后交付。</summary>
internal static partial class PublicFacadeSuite
{
    private static BakedCell StaticBC(int x, int z)
    {
        return new BakedCell(x, z);
    }

    private static void TestOrientationShapeInvalidation(DeadlineProviderKind provider, string prefix, CheckLog log)
    {
        using TestWorld host = A24TestSupport.NewTestWorld(provider);
        Position basePosition = new(20, 0, 0);
        ShapeConfig offsetBox = new(ShapeKind.Box, new Position(10, 0, 0), new Position(1, 1, 1), 0, 0);
        CellKey[] initialTruth = A24TestSupport.FatBoxCells(basePosition, Rotation.Identity, offsetBox, 8.0, 0.25, IndexLayer.Coarse);
        log.Expect(A24TestSupport.SameCells(initialTruth, new[] { new CellKey(IndexLayer.Coarse, 3, -1), new CellKey(IndexLayer.Coarse, 3, 0) }),
            prefix + ".a24.geom.initialTruth");
        EntityHandle entity = host.Add(661, basePosition, offsetBox);
        log.Expect(!host.TryGetPublishedEntity(entity, out _), prefix + ".a24.geom.createUnpublished");
        host.Tick(0);
        log.Expect(entity != default && host.PublishedVersion == 1, prefix + ".a24.geom.create");
        bool initialSnap = host.TryGetPublishedEntity(entity, out HostEntitySnapshot snap0) && snap0.X == 20 &&
            A24TestSupport.SameCells(snap0.RegisteredCells, initialTruth) && snap0.PoseVersion > 0 && snap0.ShapeVersion > 0;
        log.Expect(initialSnap, prefix + ".a24.geom.initialCellsTruth");

        ObserverHandle west = host.RegisterObserver(A24TestSupport.ViewAt(0, 0, 6, 0));
        ObserverHandle after = host.RegisterObserver(A24TestSupport.ViewAt(2, -2, 6, 0));
        ObserverHandle oldCell = host.RegisterObserver(A24TestSupport.ViewAt(3, 0, 6, 0));
        ObserverHandle extra = host.RegisterObserver(A24TestSupport.ViewAt(2, -1, 6, 0));
        ObserverHandle far = host.RegisterObserver(A24TestSupport.ViewAt(5, 5, 6, 5));
        host.Tick(1);
        log.Expect(host.ObserverCount == 5 && west != default && after != default && oldCell != default && extra != default && far != default,
            prefix + ".a24.geom.observers");
        A24TestSupport.CheckZone(host, west, entity, Zone.Hidden, log, prefix + ".a24.geom.baselineWestHidden");
        A24TestSupport.CheckZone(host, after, entity, Zone.Hidden, log, prefix + ".a24.geom.baselineAfterHidden");
        A24TestSupport.CheckZone(host, oldCell, entity, Zone.Visible, log, prefix + ".a24.geom.baselineOldVisible");
        A24TestSupport.CheckZone(host, extra, entity, Zone.Hidden, log, prefix + ".a24.geom.baselineExtraHidden");

        host.ClearPublishedBatches();
        BakedCell[] westCoverage = new[] { StaticBC(0, 0), StaticBC(1, 0) };
        host.UpdateLayerCoverage(entity, westCoverage);
        log.Expect(host.PublishedVersion == 2 && host.PublishedBatches.Count == 0, prefix + ".a24.geom.coverageUnpublished");
        host.Tick(2);
        log.Expect(host.PublishedVersion == 3 && host.PublishedBatches.Count == 2, prefix + ".a24.geom.explicitSetup");
        A24TestSupport.CheckZone(host, west, entity, Zone.Visible, log, prefix + ".a24.geom.explicitWestVisible");
        A24TestSupport.CheckZone(host, after, entity, Zone.Hidden, log, prefix + ".a24.geom.explicitAfterHidden");
        A24TestSupport.CheckZone(host, oldCell, entity, Zone.Hidden, log, prefix + ".a24.geom.explicitOldHidden");
        log.Expect(A24TestSupport.BatchExact(host, west, 3, entity, Zone.Hidden, Zone.Visible) &&
            A24TestSupport.BatchExact(host, oldCell, 3, entity, Zone.Visible, Zone.Hidden) &&
            A24TestSupport.FindBatch(host, after, 3) == null && A24TestSupport.FindBatch(host, far, 3) == null, prefix + ".a24.geom.explicitBatches");
        log.Expect(host.TryGetPrecisionCoverage(entity, true, out PrecisionCoverage explicitCoverage) && explicitCoverage != null &&
            explicitCoverage.Layer == IndexLayer.Coarse && explicitCoverage.IsComplete &&
            A24TestSupport.SameCells(explicitCoverage.Cells.ToArray(), new[] { new CellKey(IndexLayer.Coarse, 0, 0), new CellKey(IndexLayer.Coarse, 1, 0) }),
            prefix + ".a24.geom.explicitPrecisionLabel");

        host.ClearPublishedBatches();
        long orientBase = host.PublishedVersion;
        long poseBefore = snap0.PoseVersion;
        long shapeBefore = snap0.ShapeVersion;
        Rotation yaw = A24TestSupport.Yaw90();
        CellKey[] rotatedTruth = A24TestSupport.FatBoxCells(basePosition, yaw, offsetBox, 8.0, 0.25, IndexLayer.Coarse);
        log.Expect(A24TestSupport.SameCells(rotatedTruth, new[] { new CellKey(IndexLayer.Coarse, 2, -2) }), prefix + ".a24.geom.rotatedTruth");
        WriteStatus orientStatus = host.SetOrientation(entity, yaw);
        host.Tick(3);
        log.Expect(orientStatus == WriteStatus.Queued && host.PublishedVersion == orientBase + 1, prefix + ".a24.geom.orientAccepted");
        bool orientSnap = host.TryGetPublishedEntity(entity, out HostEntitySnapshot snap1) && snap1.PoseVersion > poseBefore &&
            snap1.ShapeVersion == shapeBefore && snap1.Orientation == yaw && A24TestSupport.SameCells(snap1.RegisteredCells, rotatedTruth) &&
            !snap1.HasPlan;
        log.Expect(orientSnap, prefix + ".a24.geom.orientRecomputesGeometry");
        log.Expect(A24TestSupport.CellHas(host, new CellKey(IndexLayer.Coarse, 2, -2), entity) &&
            !A24TestSupport.CellHas(host, new CellKey(IndexLayer.Coarse, 0, 0), entity) &&
            !A24TestSupport.CellHas(host, new CellKey(IndexLayer.Coarse, 1, 0), entity) &&
            !A24TestSupport.CellHas(host, new CellKey(IndexLayer.Coarse, 3, 0), entity),
            prefix + ".a24.geom.orientInvalidatesExplicitCoverage");
        A24TestSupport.CheckZone(host, west, entity, Zone.Hidden, log, prefix + ".a24.geom.orientWestHidden");
        A24TestSupport.CheckZone(host, after, entity, Zone.Visible, log, prefix + ".a24.geom.orientAfterVisible");
        A24TestSupport.CheckZone(host, oldCell, entity, Zone.Hidden, log, prefix + ".a24.geom.orientOldHidden");
        A24TestSupport.CheckZone(host, extra, entity, Zone.Hidden, log, prefix + ".a24.geom.orientExtraHidden");
        log.Expect(host.PublishedBatches.Count == 2 &&
            A24TestSupport.BatchExact(host, west, orientBase + 1, entity, Zone.Visible, Zone.Hidden) &&
            A24TestSupport.BatchExact(host, after, orientBase + 1, entity, Zone.Hidden, Zone.Visible) &&
            A24TestSupport.FindBatch(host, oldCell, orientBase + 1) == null &&
            A24TestSupport.FindBatch(host, extra, orientBase + 1) == null &&
            A24TestSupport.FindBatch(host, far, orientBase + 1) == null, prefix + ".a24.geom.orientNetBatches");
        bool orientPrecision = host.TryGetPrecisionCoverage(entity, true, out PrecisionCoverage orientCoverage) && orientCoverage != null &&
            orientCoverage.Layer == IndexLayer.Coarse && orientCoverage.IsComplete &&
            A24TestSupport.SameCells(orientCoverage.Cells.ToArray(), rotatedTruth) && orientCoverage.RegistrationVersion == host.PublishedVersion;
        log.Expect(orientPrecision, prefix + ".a24.geom.orientPrecisionCoverage");
        PrecisionProbeView orientView = new(31, A24TestSupport.MakeRelations((new CellKey(IndexLayer.Coarse, 2, -2), RegionCellRelation.Inside)), false);
        long evalVersion = host.PublishedVersion;
        bool orientEval = host.TryEvaluatePrecision(after, entity, orientView, true, out PrecisionResult orientResult) &&
            orientResult.Decision == PrecisionDecision.FullInsideProof && orientResult.Verdict == PrecisionVerdict.Visible && !orientResult.BodyBuilt;
        log.Expect(orientEval && host.PrecisionBodyDirtyWriteCount == 0 && host.PublishedVersion == evalVersion &&
            host.TryGetObserverZone(after, entity, out Zone afterEvalZone) && afterEvalZone == Zone.Visible, prefix + ".a24.geom.orientPrecisionNoRewrite");

        WriteStatus motionStatus = host.SetMotion(entity, A24TestSupport.LinearPlan(1, 0, 1000, 5));
        host.Tick(4);
        log.Expect(motionStatus == WriteStatus.Queued && host.TryGetAppointment(entity, out EntityAppointment planApp) && planApp.Ticket.IsIssued &&
            host.TryGetCertificate(entity, out _), prefix + ".a24.geom.shapePlanArmed");
        long afterMotionVersion = host.PublishedVersion;
        host.ClearPublishedBatches();
        ShapeConfig grown = new(ShapeKind.Box, new Position(10, 0, 0), new Position(6, 1, 2), 0, 0);
        CellKey[] shapeTruth = A24TestSupport.FatBoxCells(basePosition, yaw, grown, 8.0, 0.25, IndexLayer.Coarse);
        log.Expect(A24TestSupport.SameCells(shapeTruth, new[] { new CellKey(IndexLayer.Coarse, 2, -2), new CellKey(IndexLayer.Coarse, 2, -1) }),
            prefix + ".a24.geom.shapeTruth");
        WriteStatus shapeStatus = host.SetShape(entity, grown);
        host.Tick(5);
        log.Expect(shapeStatus == WriteStatus.Queued && host.PublishedVersion == afterMotionVersion + 1, prefix + ".a24.geom.shapeAccepted");
        bool shapeSnap = host.TryGetPublishedEntity(entity, out HostEntitySnapshot snap2) && snap2.ShapeVersion > shapeBefore &&
            snap2.PoseVersion == snap1.PoseVersion && snap2.Orientation == yaw &&
            A24TestSupport.SameCells(snap2.RegisteredCells, shapeTruth) && !snap2.HasPlan &&
            !host.TryGetAppointment(entity, out _) && !host.TryGetCertificate(entity, out _);
        log.Expect(shapeSnap, prefix + ".a24.geom.shapeRecomputesAndCancelsPlan");
        log.Expect(A24TestSupport.CellHas(host, new CellKey(IndexLayer.Coarse, 2, -2), entity) &&
            A24TestSupport.CellHas(host, new CellKey(IndexLayer.Coarse, 2, -1), entity), prefix + ".a24.geom.shapePublishedCells");
        A24TestSupport.CheckZone(host, after, entity, Zone.Visible, log, prefix + ".a24.geom.shapeAfterVisible");
        A24TestSupport.CheckZone(host, extra, entity, Zone.Visible, log, prefix + ".a24.geom.shapeExtraVisible");
        A24TestSupport.CheckZone(host, oldCell, entity, Zone.Hidden, log, prefix + ".a24.geom.shapeOldHidden");
        log.Expect(host.PublishedBatches.Count == 1 &&
            A24TestSupport.BatchExact(host, extra, afterMotionVersion + 1, entity, Zone.Hidden, Zone.Visible) &&
            A24TestSupport.FindBatch(host, after, afterMotionVersion + 1) == null &&
            A24TestSupport.FindBatch(host, west, afterMotionVersion + 1) == null, prefix + ".a24.geom.shapeNetBatch");

        host.ClearPublishedBatches();
        WriteStatus secondPlan = host.SetMotion(entity, A24TestSupport.LinearPlan(1, 0, 1000, 6));
        host.Tick(6);
        EntityAppointment app2 = default;
        log.Expect(secondPlan == WriteStatus.Queued && host.TryGetAppointment(entity, out app2) && app2.Ticket.IsIssued,
            prefix + ".a24.geom.invalidatePlanArmed");
        long dueTick = app2.DueTick;
        host.UpdateLayerCoverage(entity, westCoverage);
        host.Tick(7);
        long explicitVersion = host.PublishedVersion;
        host.ClearPublishedBatches();
        WriteStatus invalidateStatus = host.InvalidateMotion(entity);
        host.Tick(8);
        log.Expect(invalidateStatus == WriteStatus.Queued && host.PublishedVersion == explicitVersion + 1, prefix + ".a24.geom.invalidateAccepted");
        bool invalidSnap = host.TryGetPublishedEntity(entity, out HostEntitySnapshot snap3) && !snap3.HasPlan &&
            snap3.PoseVersion == snap2.PoseVersion && snap3.ShapeVersion == snap2.ShapeVersion &&
            A24TestSupport.SameCells(snap3.RegisteredCells, shapeTruth) &&
            !host.TryGetAppointment(entity, out _) && !host.TryGetCertificate(entity, out _);
        log.Expect(invalidSnap, prefix + ".a24.geom.invalidateCornersAndActualGeometry");
        log.Expect(A24TestSupport.CellHas(host, new CellKey(IndexLayer.Coarse, 2, -2), entity) &&
            A24TestSupport.CellHas(host, new CellKey(IndexLayer.Coarse, 2, -1), entity) &&
            !A24TestSupport.CellHas(host, new CellKey(IndexLayer.Coarse, 0, 0), entity) &&
            !A24TestSupport.CellHas(host, new CellKey(IndexLayer.Coarse, 1, 0), entity), prefix + ".a24.geom.invalidateClearsExplicitCoverage");
        A24TestSupport.CheckZone(host, west, entity, Zone.Hidden, log, prefix + ".a24.geom.invalidateWestHidden");
        A24TestSupport.CheckZone(host, after, entity, Zone.Visible, log, prefix + ".a24.geom.invalidateAfterVisible");
        A24TestSupport.CheckZone(host, extra, entity, Zone.Visible, log, prefix + ".a24.geom.invalidateExtraVisible");
        log.Expect(host.PublishedBatches.Count == 3 &&
            A24TestSupport.BatchExact(host, west, explicitVersion + 1, entity, Zone.Visible, Zone.Hidden) &&
            A24TestSupport.BatchExact(host, after, explicitVersion + 1, entity, Zone.Hidden, Zone.Visible) &&
            A24TestSupport.BatchExact(host, extra, explicitVersion + 1, entity, Zone.Hidden, Zone.Visible) &&
            A24TestSupport.FindBatch(host, oldCell, explicitVersion + 1) == null &&
            A24TestSupport.FindBatch(host, far, explicitVersion + 1) == null, prefix + ".a24.geom.invalidateNetBatches");
        bool invalidPrecision = host.TryGetPrecisionCoverage(entity, true, out PrecisionCoverage invalidCoverage) && invalidCoverage != null &&
            invalidCoverage.Layer == IndexLayer.Coarse && invalidCoverage.IsComplete &&
            A24TestSupport.SameCells(invalidCoverage.Cells.ToArray(), shapeTruth);
        log.Expect(invalidPrecision, prefix + ".a24.geom.invalidatePrecisionCoverage");
        log.Expect(host.Tick(dueTick).ProcessedDue == 0 && host.NowTick == dueTick, prefix + ".a24.geom.invalidateOldTicketNotDelivered");

        long guardVersion = host.PublishedVersion;
        log.Expect(host.SetOrientation(entity, new Rotation(0, 0, 0, 0)) == WriteStatus.InvalidInput &&
            host.SetOrientation(entity, new Rotation(double.NaN, 0, 0, 1)) == WriteStatus.InvalidInput &&
            host.SetShape(entity, new ShapeConfig(ShapeKind.Box, default, new Position(-1, 1, 1), 0, 0)) == WriteStatus.InvalidInput &&
            host.SetMotion(entity, new MotionPlan(new Position(0, 0, 0), -1, 0, MotionTrust.GuaranteedLinear)) == WriteStatus.InvalidInput &&
            host.SetOrientation(default, Rotation.Identity) == WriteStatus.InvalidHandle &&
            host.SetShape(default, grown) == WriteStatus.InvalidHandle &&
            host.InvalidateMotion(default) == WriteStatus.InvalidHandle, prefix + ".a24.geom.invalidInputsRejected");
        log.Expect(host.PublishedVersion == guardVersion && host.TryGetPublishedEntity(entity, out HostEntitySnapshot guardSnap) &&
            guardSnap.X == basePosition.X && guardSnap.Z == basePosition.Z, prefix + ".a24.geom.invalidInputsNoSideEffect");
    }

    private static void TestPrecisionLayerAlignment(DeadlineProviderKind provider, string prefix, CheckLog log)
    {
        using TestWorld host = A24TestSupport.NewTestWorld(provider, fine: 2, coarse: 1, ratio: 2);
        EntityHandle entity = host.Add(671, new Position(4, 0, 4), A24TestSupport.UnitBox);
        host.Tick(0);
        log.Expect(host.TryGetDynamicRoute(entity, out DynamicRoute route) && route == DynamicRoute.Fine, prefix + ".a24.a16.routeFine");
        bool baseCoarse = host.TryGetPublishedEntity(entity, out HostEntitySnapshot snap) && snap.RegisteredCells.Length == 1 && snap.RegisteredCells[0].Layer == IndexLayer.Coarse &&
            snap.RegisteredCells[0].X == 0 && snap.RegisteredCells[0].Z == 0;
        log.Expect(baseCoarse, prefix + ".a24.a16.publishedLayerCoarse");
        bool coverageOk = host.TryGetPrecisionCoverage(entity, true, out PrecisionCoverage coverage) && coverage != null;
        log.Expect(coverageOk && coverage.Layer == IndexLayer.Coarse && coverage.IsComplete && coverage.CellCount == 1 &&
            A24TestSupport.SameCells(coverage.Cells.ToArray(), new[] { new CellKey(IndexLayer.Coarse, 0, 0) }) &&
            coverage.RegistrationVersion == host.PublishedVersion, prefix + ".a24.a16.coverageLayerCoarse");
        ObserverHandle observer = host.RegisterObserver(A24TestSupport.ViewAt(0, 0, 6, 0));
        host.Tick(1);
        A24TestSupport.CheckZone(host, observer, entity, Zone.Visible, log, prefix + ".a24.a16.observerVisible");
        CellKey coarseCell = new(IndexLayer.Coarse, 0, 0);
        CellKey wrongLayerCell = new(IndexLayer.Fine, 0, 0);
        PrecisionProbeView alignedView = new(41, A24TestSupport.MakeRelations((coarseCell, RegionCellRelation.Inside)), false);
        PrecisionProbeView mismatchedView = new(42, A24TestSupport.MakeRelations((wrongLayerCell, RegionCellRelation.Inside)), false);
        PrecisionProbeView selectedView = FaultState.Has("precision-layer-mismatch") ? mismatchedView : alignedView;
        long versionBefore = host.PublishedVersion;
        bool evalOk = host.TryEvaluatePrecision(observer, entity, selectedView, true, out PrecisionResult result) &&
            result.Decision == PrecisionDecision.FullInsideProof && result.Verdict == PrecisionVerdict.Visible && !result.BodyBuilt;
        log.Expect(evalOk, prefix + ".a24.a16.layerAlignedInsideNoBody");
        log.Expect(host.PublishedVersion == versionBefore && host.PrecisionBodyDirtyWriteCount == 0 && host.BodyBuildCount == 0 &&
            host.TryGetObserverZone(observer, entity, out Zone zoneAfter) && zoneAfter == Zone.Visible, prefix + ".a24.a16.fastPathReadOnly");

        BakedCell[] westCoverage = new[] { StaticBC(-2, 0), StaticBC(-1, 0) };
        host.UpdateLayerCoverage(entity, westCoverage);
        host.Tick(2);
        bool explicitCoverageOk = host.TryGetPrecisionCoverage(entity, true, out PrecisionCoverage explicitCoverage) && explicitCoverage != null &&
            explicitCoverage.Layer == IndexLayer.Coarse && explicitCoverage.IsComplete && explicitCoverage.CellCount == 2 &&
            A24TestSupport.SameCells(explicitCoverage.Cells.ToArray(), new[] { new CellKey(IndexLayer.Coarse, -2, 0), new CellKey(IndexLayer.Coarse, -1, 0) });
        log.Expect(explicitCoverageOk, prefix + ".a24.a16.explicitCoverageLayerCoarse");
        PrecisionProbeView westView = new(43, A24TestSupport.MakeRelations(
            (new CellKey(IndexLayer.Coarse, -2, 0), RegionCellRelation.Inside),
            (new CellKey(IndexLayer.Coarse, -1, 0), RegionCellRelation.Inside)), true);
        bool westEval = host.TryEvaluatePrecision(observer, entity, westView, true, out PrecisionResult westResult) &&
            westResult.Decision == PrecisionDecision.FullInsideProof && westResult.Verdict == PrecisionVerdict.Visible && !westResult.BodyBuilt;
        log.Expect(westEval, prefix + ".a24.a16.explicitLayerAlignedInside");
        bool unprovedOk = host.TryGetPrecisionCoverage(entity, false, out PrecisionCoverage unproved) && unproved != null && !unproved.IsComplete &&
            unproved.Layer == IndexLayer.Coarse;
        bool fallbackOk = host.TryEvaluatePrecision(observer, entity, westView, false, out PrecisionResult fallback) &&
            fallback.Decision == PrecisionDecision.ExactGeometry && fallback.Verdict == PrecisionVerdict.Visible;
        log.Expect(unprovedOk && fallbackOk, prefix + ".a24.a16.unprovedFallsBackExact");
        log.Expect(host.PrecisionBodyDirtyWriteCount == 0, prefix + ".a24.a16.bodyDirtyZero");
    }

    private static void TestFishRenewal(DeadlineProviderKind provider, string prefix, CheckLog log)
    {
        TestFishAbortPreservesAppointment(provider, prefix, log);
        using PublicAoiWorld world = A24TestSupport.NewWorld(provider);
        bool providerAlwaysFish = world.ProviderKind == DeadlineProviderKind.FishMMO &&
            world.ProviderId == DeadlineProviders.FishMMOProviderId;
        log.Expect(world.ProviderKind == provider && world.ProviderId == DeadlineProviders.GetProviderId(provider) &&
            world.ProviderId.Length > 0, prefix + ".a24.e07.providerExplicit");
        if (provider == DeadlineProviderKind.FishMMO)
        {
            log.Expect(world.ProviderKind == DeadlineProviderKind.FishMMO && world.ProviderId == DeadlineProviders.FishMMOProviderId &&
                world.ProviderId != TestWorld.InvalidFallbackProviderId, prefix + ".a24.e07.fishNoSilentFallback");
        }
        EntityHandle entity = world.Create(781, new Position(20, 0, 4), A24TestSupport.UnitBox);
        log.Expect(entity != default && world.SetMotion(entity, A24TestSupport.LinearPlan(1, 0, 1000, 3)) == WriteStatus.Queued,
            prefix + ".a24.e07.planSetup");
        TickStatus firstTick = world.Tick(0);
        providerAlwaysFish &= world.ProviderKind == DeadlineProviderKind.FishMMO &&
            world.ProviderId == DeadlineProviders.FishMMOProviderId;
        EntityAppointment appointment = default;
        bool appBefore = firstTick == TickStatus.Published && world.TryGetAppointment(entity, out appointment) &&
            appointment.Ticket.IsIssued && appointment.MotionRevision == 3 && appointment.AppointmentRevision > 0;
        long dueTick = appointment.DueTick;
        long initialTruth = TruthOracle.ExpectedDueX(new Position(20, 0, 4), 0.5, 1, 8, 1000, 0, 1000, 200, 200);
        log.Expect(appBefore && dueTick == 200 && initialTruth == 200, prefix + ".a24.e07.appointmentBeforeFallback");

        long renewTruth = TruthOracle.ExpectedDueX(new Position(20, 0, 4), 0.5, 1, 8, 1000, 1, 200, 200, 200);
        WriteStatus renewStatus = world.SetMotion(entity, A24TestSupport.LinearPlan(1, 0, 200, 4));
        TickStatus renewTick = world.Tick(1);
        providerAlwaysFish &= world.ProviderKind == DeadlineProviderKind.FishMMO &&
            world.ProviderId == DeadlineProviders.FishMMOProviderId;
        bool renewedFound = world.TryGetAppointment(entity, out EntityAppointment renewed);
        bool renewalAccepted = renewStatus == WriteStatus.Queued && renewTick == TickStatus.Published && world.NowTick == 1 &&
            renewTruth == 200 && renewedFound && renewed.Ticket.IsIssued && renewed.DueTick == 200;
        log.Expect(renewalAccepted, prefix + ".a24.e07.renewalAccepted");
        log.Expect(renewedFound && renewed.Ticket.IsIssued && renewed.Ticket != appointment.Ticket &&
            renewed.MotionRevision == 4 && renewed.AppointmentRevision > appointment.AppointmentRevision &&
            renewed.DueTick == appointment.DueTick && renewed.DueTick == 200,
            prefix + ".a24.e07.appointmentPreservedAfterRenewal");
        long processedBefore = world.ProcessedDueCount;
        TickStatus tick199 = world.Tick(199);
        providerAlwaysFish &= world.ProviderKind == DeadlineProviderKind.FishMMO &&
            world.ProviderId == DeadlineProviders.FishMMOProviderId;
        bool noneAt199 = tick199 == TickStatus.Unchanged && world.NowTick == 199 && world.ProcessedDueCount == processedBefore;
        TickStatus tick200 = world.Tick(200);
        providerAlwaysFish &= world.ProviderKind == DeadlineProviderKind.FishMMO &&
            world.ProviderId == DeadlineProviders.FishMMOProviderId;
        bool onceAt200 = tick200 == TickStatus.Published && world.NowTick == 200 &&
            world.ProcessedDueCount == processedBefore + 1;
        TickStatus repeat200 = world.Tick(200);
        log.Expect(noneAt199 && onceAt200 && repeat200 == TickStatus.Unchanged && world.NowTick == 200 &&
            world.ProcessedDueCount == processedBefore + 1 && world.ProviderKind == DeadlineProviderKind.FishMMO &&
            world.ProviderId == DeadlineProviders.FishMMOProviderId, prefix + ".a24.e07.renewalDeliversDue");
        log.Expect(providerAlwaysFish && world.ProviderKind == DeadlineProviderKind.FishMMO &&
            world.ProviderId == DeadlineProviders.FishMMOProviderId &&
            world.ProviderId != TestWorld.InvalidFallbackProviderId, prefix + ".a24.e07.renewalStaysFish");
    }

    /// <summary>验证撤销待提交的运动变更后，原 Fish 预约仍按时交付。</summary>
    private static void TestFishAbortPreservesAppointment(DeadlineProviderKind provider, string prefix, CheckLog log)
    {
        using PublicAoiWorld world = A24TestSupport.NewWorld(provider);
        log.Expect(world.ProviderKind == provider && world.ProviderId == DeadlineProviders.GetProviderId(provider) && world.ProviderId.Length > 0,
            prefix + ".a24.e07.abort.providerExplicit");
        log.Expect(world.ProviderKind == DeadlineProviderKind.FishMMO && world.ProviderId == DeadlineProviders.FishMMOProviderId,
            prefix + ".a24.e07.abort.fishNoSilentFallback");
        EntityHandle entity = world.Create(781, new Position(20, 0, 4), A24TestSupport.UnitBox);
        log.Expect(entity != default && world.SetMotion(entity, A24TestSupport.LinearPlan(1, 0, 1000, 3)) == WriteStatus.Queued, prefix + ".a24.e07.abort.planSetup");
        world.Tick(0);
        bool appBefore = world.TryGetAppointment(entity, out EntityAppointment appointment) && appointment.Ticket.IsIssued &&
            appointment.MotionRevision == 3;
        long dueTick = appointment.DueTick;
        log.Expect(appBefore && dueTick == 200, prefix + ".a24.e07.appointmentBeforeAbort");
        long version = world.PublishedVersion;
        WriteStatus queued = world.SetMotion(entity, A24TestSupport.LinearPlan(1, 0, 1000, 4));
        world.AbortPending();
        log.Expect(queued == WriteStatus.Queued && world.PendingStagedCount == 0 && world.PublishedVersion == version &&
            world.NowTick == 0 && world.ProviderKind == DeadlineProviderKind.FishMMO && world.ProviderId == DeadlineProviders.FishMMOProviderId,
            prefix + ".a24.e07.abortKeepsFish");
        log.Expect(world.TryGetAppointment(entity, out EntityAppointment afterAbort) && afterAbort.Ticket.IsIssued &&
            afterAbort.DueTick == dueTick && afterAbort.MotionRevision == 3 && afterAbort == appointment,
            prefix + ".a24.e07.appointmentPreservedAfterAbort");
        long processedBefore = world.ProcessedDueCount;
        world.Tick(199);
        bool noneAt199 = world.NowTick == 199 && world.ProcessedDueCount == processedBefore;
        world.Tick(200);
        log.Expect(noneAt199 && world.NowTick == 200 && world.ProcessedDueCount == processedBefore + 1,
            prefix + ".a24.e07.fishDeliversDue");
        log.Expect(world.ProviderKind == DeadlineProviderKind.FishMMO && world.ProviderId == DeadlineProviders.FishMMOProviderId,
            prefix + ".a24.e07.fishStaysExplicit");
    }
}
