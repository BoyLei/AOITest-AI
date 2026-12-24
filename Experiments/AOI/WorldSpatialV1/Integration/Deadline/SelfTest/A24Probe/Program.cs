using System;
using System.Collections.Generic;
using WorldSpatial.V1.Contracts;
using WorldSpatial.V1.Deadline;
using WorldSpatial.V1.Deadline.EntityDue;
using WorldSpatial.V1.Integration.Deadline;
using WorldSpatial.V1.Integration.PublicFacade;
using WorldSpatial.V1.Ports;
using WorldSpatial.V1.Prediction.Safety;

/// <summary>D03.b.1 作者互操作探针：通过 A24 PublicAoiWorld 公开入口在 FishMMO 显式 Tick 合同下核对 PredictionEnabled Off/On，不改 A24 源码。</summary>
internal static class Program
{
    private const double PositionTolerance = 1e-9;
    private static readonly WorldSession session = new(23, 2);
    private static readonly ShapeConfig box1 = new(ShapeKind.Box, new Position(0, 0, 0), new Position(1, 1, 1), 0, 0);
    private static readonly HashSet<string> passedLabels = new();
    private static int checks;

    private static void Ok(bool condition, string label)
    {
        if (!condition)
        {
            throw new InvalidOperationException("A24 prediction probe failed: " + label);
        }
        if (!passedLabels.Add(label))
        {
            throw new InvalidOperationException("A24 prediction probe duplicate label: " + label);
        }
        checks++;
        Console.WriteLine("PASS " + label);
    }

    private static ViewRect CellRect(int x, int z, double width = 8.0)
    {
        return new ViewRect(x * width, z * width, (x + 1) * width - 0.001, (z + 1) * width - 0.001);
    }

    private static bool PublishedCellIs(PublicAoiWorld world, CellKey cell, EntityHandle entity)
    {
        EntityHandle[] buffer = new EntityHandle[4];
        ReadCount count = world.ReadPublishedCell(cell, buffer);
        return count.Status == ReadStatus.Complete && count.Written == 1 && buffer[0] == entity;
    }

    private static bool PublishedCellEmpty(PublicAoiWorld world, CellKey cell)
    {
        EntityHandle[] buffer = new EntityHandle[4];
        ReadCount count = world.ReadPublishedCell(cell, buffer);
        return count.Status == ReadStatus.Complete && count.Written == 0;
    }

    private static int Main()
    {
        CheckOff();
        CheckOnDefault();
        Console.WriteLine("A24 public prediction switch PASS: " + checks + " assertions");
        return 0;
    }

    private static void CheckOff()
    {
        DeadlineHostOptions options = new DeadlineHostOptions
        {
            Capacity = 32, CellWidth = 8, SafetyMargin = 0.25, TicksPerSecond = 1000, PredictionLimitTicks = 200,
            VisibleTicks = 200, PreloadTicks = 300, ExternalTicks = 500, PredictionEnabled = false
        };
        using PublicAoiWorld world = new PublicAoiWorld(session, DeadlineProviderKind.FishMMO, options);
        ObserverHandle west = world.RegisterObserver(new ViewSpec(CellRect(0, 0), CellRect(1, 0)));
        ObserverHandle east = world.RegisterObserver(new ViewSpec(CellRect(1, 0), CellRect(0, 0)));
        EntityHandle entity = world.Create(1, new Position(4, 0, 4), box1);
        Ok(west != default(ObserverHandle) && east != default(ObserverHandle) && entity != default(EntityHandle) &&
            world.PublishedVersion == 0 && world.NowTick == 0 && world.ObserverCount == 0 &&
            !world.TryGetPublishedEntity(entity, out _) &&
            world.BoundaryPredictionCount == 0 && world.IssuedCertificateCount == 0 &&
            !world.TryGetCertificate(entity, out _) && !world.TryGetAppointment(entity, out _),
            "a24.off.createNoPrediction");
        Ok(world.Tick(0) == TickStatus.Published && world.PublishedVersion == 1 && world.NowTick == 0 &&
            world.TryGetPublishedEntity(entity, out HostEntitySnapshot created) &&
            Math.Abs(created.X - 4.0) <= PositionTolerance && Math.Abs(created.Z - 4.0) <= PositionTolerance &&
            created.RegisteredCells.Length == 1 && created.RegisteredCells[0] == new CellKey(IndexLayer.Coarse, 0, 0) &&
            PublishedCellIs(world, new CellKey(IndexLayer.Coarse, 0, 0), entity) &&
            world.ObserverCount == 2 &&
            world.TryGetObserverZone(west, entity, out Zone westCreated) && westCreated == Zone.Visible &&
            world.TryGetObserverZone(east, entity, out Zone eastCreated) && eastCreated == Zone.Preload,
            "a24.off.createTick0Published");

        MotionPlan offPlan = new MotionPlan(new Position(5, 0, 0), 1000, 1, MotionTrust.GuaranteedLinear);
        bool offMotionQueued = world.SetMotion(entity, offPlan) == WriteStatus.Queued;
        bool offMotionBeforeFound = world.TryGetPublishedEntity(entity, out HostEntitySnapshot beforeMotion);
        Ok(offMotionQueued && world.PublishedVersion == 1 && world.NowTick == 0 &&
            offMotionBeforeFound && !beforeMotion.HasPlan && beforeMotion.Plan == default(MotionPlan) &&
            Math.Abs(beforeMotion.X - 4.0) <= PositionTolerance &&
            beforeMotion.RegisteredCells.Length == 1 && beforeMotion.RegisteredCells[0] == new CellKey(IndexLayer.Coarse, 0, 0) &&
            world.BoundaryPredictionCount == 0 && world.IssuedCertificateCount == 0 &&
            !world.TryGetCertificate(entity, out _) && !world.TryGetAppointment(entity, out _),
            "a24.off.setMotionQueued");
        Ok(world.Tick(1) == TickStatus.Published && world.PublishedVersion == 2 && world.NowTick == 1,
            "a24.off.setMotionTick1Published");
        bool offPlanFound = world.TryGetPublishedEntity(entity, out HostEntitySnapshot planned);
        Ok(offPlanFound && planned.HasPlan && planned.Plan == offPlan, "a24.off.realPlanWritten");
        Ok(world.BoundaryPredictionCount == 0 && world.IssuedCertificateCount == 0 &&
            !world.TryGetCertificate(entity, out _) && !world.TryGetAppointment(entity, out _) &&
            world.ProviderKind == DeadlineProviderKind.FishMMO &&
            world.ProviderId == DeadlineProviders.FishMMOProviderId,
            "a24.off.noPredictionCertificateAppointment");

        long recheckBefore = world.RecheckCount;
        long versionBefore = world.PublishedVersion;
        long predictionBefore = world.BoundaryPredictionCount;
        long issuedBefore = world.IssuedCertificateCount;
        long poseOnlyBefore = world.PoseOnlySampleCount;
        bool offSampleQueued = world.SetPosition(entity, new Position(4.25, 0, 4)) == WriteStatus.Queued;
        bool offSampleBeforeFound = world.TryGetPublishedEntity(entity, out HostEntitySnapshot beforeSample);
        Ok(offSampleQueued && versionBefore == 2 && world.PublishedVersion == 2 && world.NowTick == 1 &&
            offSampleBeforeFound && Math.Abs(beforeSample.X - 4.0) <= PositionTolerance &&
            Math.Abs(beforeSample.Z - 4.0) <= PositionTolerance && beforeSample.PoseVersion == 1 &&
            beforeSample.RegisteredCells.Length == 1 && beforeSample.RegisteredCells[0] == new CellKey(IndexLayer.Coarse, 0, 0) &&
            world.RecheckCount == recheckBefore && world.PoseOnlySampleCount == poseOnlyBefore &&
            world.BoundaryPredictionCount == predictionBefore && world.IssuedCertificateCount == issuedBefore,
            "a24.off.ordinarySampleQueued");
        Ok(world.Tick(51) == TickStatus.Published && world.PublishedVersion == versionBefore + 1 &&
            world.PublishedVersion == 3 && world.NowTick == 51,
            "a24.off.ordinarySampleTick51Published");
        bool offSampledFound = world.TryGetPublishedEntity(entity, out HostEntitySnapshot sampled);
        Ok(offSampledFound && Math.Abs(sampled.X - 4.25) <= PositionTolerance &&
            Math.Abs(sampled.Z - 4.0) <= PositionTolerance && sampled.PoseVersion == 2 &&
            sampled.RegisteredCells.Length == 1 && sampled.RegisteredCells[0] == new CellKey(IndexLayer.Coarse, 0, 0) &&
            PublishedCellIs(world, new CellKey(IndexLayer.Coarse, 0, 0), entity) &&
            world.RecheckCount > recheckBefore && world.PoseOnlySampleCount == 0 &&
            world.BoundaryPredictionCount == 0 && world.IssuedCertificateCount == 0 &&
            world.PublishedVersion == versionBefore + 1,
            "a24.off.ordinarySampleRecheckedNotPoseOnly");

        long versionBeforeCross = world.PublishedVersion;
        long recheckBeforeCross = world.RecheckCount;
        long predictionBeforeCross = world.BoundaryPredictionCount;
        long issuedBeforeCross = world.IssuedCertificateCount;
        long poseOnlyBeforeCross = world.PoseOnlySampleCount;
        bool offCrossQueued = world.SetPosition(entity, new Position(12, 0, 4)) == WriteStatus.Queued;
        bool offCrossBeforeFound = world.TryGetPublishedEntity(entity, out HostEntitySnapshot beforeCross);
        Ok(offCrossQueued && versionBeforeCross == 3 && world.PublishedVersion == 3 && world.NowTick == 51 &&
            offCrossBeforeFound && Math.Abs(beforeCross.X - 4.25) <= PositionTolerance &&
            Math.Abs(beforeCross.Z - 4.0) <= PositionTolerance &&
            beforeCross.RegisteredCells.Length == 1 && beforeCross.RegisteredCells[0] == new CellKey(IndexLayer.Coarse, 0, 0) &&
            PublishedCellIs(world, new CellKey(IndexLayer.Coarse, 0, 0), entity) &&
            world.TryGetObserverZone(west, entity, out Zone westBeforeCross) && westBeforeCross == Zone.Visible &&
            world.TryGetObserverZone(east, entity, out Zone eastBeforeCross) && eastBeforeCross == Zone.Preload &&
            world.RecheckCount == recheckBeforeCross && world.PoseOnlySampleCount == poseOnlyBeforeCross &&
            world.BoundaryPredictionCount == predictionBeforeCross && world.IssuedCertificateCount == issuedBeforeCross,
            "a24.off.crossCellQueued");
        Ok(world.Tick(100) == TickStatus.Published && world.PublishedVersion == versionBeforeCross + 1 &&
            world.PublishedVersion == 4 && world.NowTick == 100,
            "a24.off.crossCellTick100Published");
        bool offCrossFound = world.TryGetPublishedEntity(entity, out HostEntitySnapshot moved);
        Ok(offCrossFound && Math.Abs(moved.X - 12.0) <= PositionTolerance &&
            Math.Abs(moved.Z - 4.0) <= PositionTolerance &&
            moved.RegisteredCells.Length == 1 && moved.RegisteredCells[0] == new CellKey(IndexLayer.Coarse, 1, 0) &&
            PublishedCellIs(world, new CellKey(IndexLayer.Coarse, 1, 0), entity) &&
            PublishedCellEmpty(world, new CellKey(IndexLayer.Coarse, 0, 0)) &&
            world.PublishedVersion == versionBeforeCross + 1 && world.PoseOnlySampleCount == 0 &&
            world.BoundaryPredictionCount == 0 && world.IssuedCertificateCount == 0,
            "a24.off.crossCellPublishedActualG");
        Ok(world.TryGetObserverZone(west, entity, out Zone westZone) && westZone == Zone.Preload &&
            world.TryGetObserverZone(east, entity, out Zone eastZone) && eastZone == Zone.Visible,
            "a24.off.observerNetZones");
        long recheckBeforeIdle = world.RecheckCount;
        bool offIdleTickUnchanged = world.Tick(200) == TickStatus.Unchanged;
        bool offIdleFound = world.TryGetPublishedEntity(entity, out HostEntitySnapshot idle);
        Ok(offIdleTickUnchanged && world.NowTick == 200 && world.PublishedVersion == 4 &&
            offIdleFound && Math.Abs(idle.X - 12.0) <= PositionTolerance &&
            Math.Abs(idle.Z - 4.0) <= PositionTolerance &&
            idle.RegisteredCells.Length == 1 && idle.RegisteredCells[0] == new CellKey(IndexLayer.Coarse, 1, 0) &&
            PublishedCellIs(world, new CellKey(IndexLayer.Coarse, 1, 0), entity) &&
            PublishedCellEmpty(world, new CellKey(IndexLayer.Coarse, 0, 0)) &&
            world.RecheckCount == recheckBeforeIdle &&
            world.ProcessedDueCount == 0 && world.PoseOnlySampleCount == 0 &&
            world.BoundaryPredictionCount == 0 && world.IssuedCertificateCount == 0 &&
            !world.TryGetCertificate(entity, out _) && !world.TryGetAppointment(entity, out _),
            "a24.off.tickNoPredictiveDueOrResidual");
    }

    private static void CheckOnDefault()
    {
        DeadlineHostOptions options = new DeadlineHostOptions { Capacity = 32 };
        using PublicAoiWorld world = new PublicAoiWorld(session, DeadlineProviderKind.FishMMO, options);
        EntityHandle entity = world.Create(2, new Position(4, 0, 4), box1);
        MotionPlan plan = new MotionPlan(new Position(5, 0, 0), 1000, 1, MotionTrust.GuaranteedLinear);
        bool onMotionQueued = world.SetMotion(entity, plan) == WriteStatus.Queued;
        Ok(onMotionQueued && world.PublishedVersion == 0 && world.NowTick == 0 &&
            !world.TryGetPublishedEntity(entity, out _) &&
            world.BoundaryPredictionCount == 0 && world.IssuedCertificateCount == 0 &&
            !world.TryGetCertificate(entity, out _) && !world.TryGetAppointment(entity, out _) &&
            world.ProviderKind == DeadlineProviderKind.FishMMO &&
            world.ProviderId == DeadlineProviders.FishMMOProviderId,
            "a24.onDefault.setMotionQueued");
        Ok(world.Tick(0) == TickStatus.Published && world.PublishedVersion == 1 && world.NowTick == 0 &&
            world.TryGetPublishedEntity(entity, out HostEntitySnapshot created) &&
            Math.Abs(created.X - 4.0) <= PositionTolerance && Math.Abs(created.Z - 4.0) <= PositionTolerance &&
            created.HasPlan && created.Plan == plan &&
            created.RegisteredCells.Length == 1 && created.RegisteredCells[0] == new CellKey(IndexLayer.Coarse, 0, 0) &&
            PublishedCellIs(world, new CellKey(IndexLayer.Coarse, 0, 0), entity),
            "a24.onDefault.tick0Published");
        bool onCertificateFound = world.TryGetCertificate(entity, out SafetyCertificate initialCertificate);
        bool onAppointmentFound = world.TryGetAppointment(entity, out EntityAppointment initialAppointment);
        Ok(world.BoundaryPredictionCount > 0 && world.IssuedCertificateCount > 0 &&
            onCertificateFound && onAppointmentFound &&
            initialCertificate.ExpiresTick == 200 && initialCertificate.EffectiveHorizonTicks == 200 &&
            initialCertificate.IssuedTick == 0 &&
            Math.Abs(initialCertificate.StartPosition.X - 4.0) <= PositionTolerance &&
            Math.Abs(initialCertificate.StartPosition.Z - 4.0) <= PositionTolerance &&
            initialCertificate.MotionRevision == 1 && initialCertificate.Plan == plan &&
            initialAppointment.DueTick == 200 && initialAppointment.Ticket.IsIssued &&
            initialAppointment.MotionRevision == 1 && initialAppointment.AppointmentRevision > 0 &&
            world.ProviderKind == DeadlineProviderKind.FishMMO &&
            world.ProviderId == DeadlineProviders.FishMMOProviderId &&
            200.0 * 5.0 / 1000.0 < (8.0 - 0.25 - (4.0 + 0.5)),
            "a24.onDefault.predictsAndCertifies");

        long predictionBefore50 = world.BoundaryPredictionCount;
        long issuedBefore50 = world.IssuedCertificateCount;
        long poseOnlyBefore50 = world.PoseOnlySampleCount;
        long recheckBefore50 = world.RecheckCount;
        bool tick50 = world.Tick(50) == TickStatus.Unchanged;
        bool foundAt50 = world.TryGetPublishedEntity(entity, out HostEntitySnapshot at50);
        bool certAt50 = world.TryGetCertificate(entity, out SafetyCertificate certAt50Value);
        bool appAt50 = world.TryGetAppointment(entity, out EntityAppointment appAt50Value);
        Ok(tick50 && world.NowTick == 50 && world.PublishedVersion == 1 && world.ProcessedDueCount == 0 &&
            foundAt50 && Math.Abs(at50.X - 4.0) <= PositionTolerance && Math.Abs(at50.Z - 4.0) <= PositionTolerance &&
            at50.PoseVersion == 1 && at50.HasPlan && at50.Plan == plan &&
            at50.RegisteredCells.Length == 1 && at50.RegisteredCells[0] == new CellKey(IndexLayer.Coarse, 0, 0) &&
            certAt50 && certAt50Value == initialCertificate && appAt50 && appAt50Value == initialAppointment &&
            world.BoundaryPredictionCount == predictionBefore50 && world.IssuedCertificateCount == issuedBefore50 &&
            world.PoseOnlySampleCount == poseOnlyBefore50 && world.RecheckCount == recheckBefore50,
            "a24.onDefault.tick50NoPublish");

        long versionBeforePoseOnly = world.PublishedVersion;
        long predictionBeforePoseOnly = world.BoundaryPredictionCount;
        long issuedBeforePoseOnly = world.IssuedCertificateCount;
        long poseOnlyBefore = world.PoseOnlySampleCount;
        long recheckBeforePoseOnly = world.RecheckCount;
        bool poseSampleQueued = world.SetPosition(entity, new Position(4.255, 0, 4)) == WriteStatus.Queued;
        bool foundBeforePoseSample = world.TryGetPublishedEntity(entity, out HostEntitySnapshot beforePoseSample);
        bool certBeforePoseSample = world.TryGetCertificate(entity, out SafetyCertificate certBeforePoseSampleValue);
        bool appBeforePoseSample = world.TryGetAppointment(entity, out EntityAppointment appBeforePoseSampleValue);
        Ok(poseSampleQueued && versionBeforePoseOnly == 1 && world.PublishedVersion == 1 && world.NowTick == 50 &&
            foundBeforePoseSample && Math.Abs(beforePoseSample.X - 4.0) <= PositionTolerance &&
            Math.Abs(beforePoseSample.Z - 4.0) <= PositionTolerance && beforePoseSample.PoseVersion == 1 &&
            beforePoseSample.HasPlan && beforePoseSample.Plan == plan &&
            beforePoseSample.RegisteredCells.Length == 1 && beforePoseSample.RegisteredCells[0] == new CellKey(IndexLayer.Coarse, 0, 0) &&
            certBeforePoseSample && certBeforePoseSampleValue == initialCertificate &&
            appBeforePoseSample && appBeforePoseSampleValue == initialAppointment &&
            world.PoseOnlySampleCount == poseOnlyBefore && world.BoundaryPredictionCount == predictionBeforePoseOnly &&
            world.IssuedCertificateCount == issuedBeforePoseOnly && world.RecheckCount == recheckBeforePoseOnly,
            "a24.onDefault.poseSampleQueued");
        Ok(world.Tick(51) == TickStatus.Published && world.PublishedVersion == versionBeforePoseOnly + 1 &&
            world.PublishedVersion == 2 && world.NowTick == 51,
            "a24.onDefault.poseSampleTick51Published");
        bool foundPoseSample = world.TryGetPublishedEntity(entity, out HostEntitySnapshot poseSample);
        bool certPoseSample = world.TryGetCertificate(entity, out SafetyCertificate certPoseSampleValue);
        bool appPoseSample = world.TryGetAppointment(entity, out EntityAppointment appPoseSampleValue);
        Ok(foundPoseSample && Math.Abs(poseSample.X - 4.255) <= PositionTolerance &&
            Math.Abs(poseSample.Z - 4.0) <= PositionTolerance && poseSample.PoseVersion == 2 &&
            poseSample.HasPlan && poseSample.Plan == plan &&
            poseSample.RegisteredCells.Length == 1 && poseSample.RegisteredCells[0] == new CellKey(IndexLayer.Coarse, 0, 0) &&
            PublishedCellIs(world, new CellKey(IndexLayer.Coarse, 0, 0), entity) &&
            world.PoseOnlySampleCount == poseOnlyBefore + 1 && world.PoseOnlySampleCount == 1 &&
            world.BoundaryPredictionCount == predictionBeforePoseOnly &&
            world.IssuedCertificateCount == issuedBeforePoseOnly &&
            world.RecheckCount == recheckBeforePoseOnly &&
            certPoseSample && certPoseSampleValue == initialCertificate &&
            appPoseSample && appPoseSampleValue == initialAppointment &&
            appPoseSampleValue.Ticket == initialAppointment.Ticket &&
            appPoseSampleValue.AppointmentRevision == initialAppointment.AppointmentRevision &&
            appPoseSampleValue.MotionRevision == 1 &&
            world.PublishedVersion == versionBeforePoseOnly + 1,
            "a24.onDefault.poseOnlySample");

        long versionBeforeDue = world.PublishedVersion;
        long processedBeforeDue = world.ProcessedDueCount;
        TickStatus dueStatus = world.Tick(200);
        bool dueEntityFound = world.TryGetPublishedEntity(entity, out HostEntitySnapshot afterDueEntity);
        bool dueAppointmentFound = world.TryGetAppointment(entity, out EntityAppointment afterDueAppointment);
        bool dueCertificateFound = world.TryGetCertificate(entity, out SafetyCertificate afterDueCertificate);
        Ok(dueStatus == TickStatus.Published && world.NowTick == 200 &&
            world.PublishedVersion == versionBeforeDue + 1 && world.PublishedVersion == 3 &&
            world.ProcessedDueCount == processedBeforeDue + 1 && world.ProcessedDueCount == 1,
            "a24.onDefault.dueTick200Published");
        bool oldTicketConsumed = !dueAppointmentFound ||
            (afterDueAppointment.Ticket.IsIssued && afterDueAppointment.Ticket != initialAppointment.Ticket &&
            afterDueAppointment.AppointmentRevision > initialAppointment.AppointmentRevision);
        Ok(oldTicketConsumed, "a24.onDefault.dueOldTicketConsumed");
        Ok(dueEntityFound && Math.Abs(afterDueEntity.X - 4.255) <= PositionTolerance &&
            Math.Abs(afterDueEntity.Z - 4.0) <= PositionTolerance && afterDueEntity.PoseVersion == 2 &&
            afterDueEntity.HasPlan && afterDueEntity.Plan == plan &&
            afterDueEntity.RegisteredCells.Length == 1 && afterDueEntity.RegisteredCells[0] == new CellKey(IndexLayer.Coarse, 0, 0) &&
            PublishedCellIs(world, new CellKey(IndexLayer.Coarse, 0, 0), entity),
            "a24.onDefault.duePublishesActualPose");
        TickStatus repeatStatus = world.Tick(200);
        bool repeatAppointmentFound = world.TryGetAppointment(entity, out EntityAppointment repeatAppointment);
        bool repeatCertificateFound = world.TryGetCertificate(entity, out SafetyCertificate repeatCertificate);
        Ok(repeatStatus == TickStatus.Unchanged && world.NowTick == 200 &&
            world.PublishedVersion == versionBeforeDue + 1 && world.ProcessedDueCount == 1 &&
            repeatAppointmentFound == dueAppointmentFound &&
            (!repeatAppointmentFound || repeatAppointment == afterDueAppointment) &&
            repeatCertificateFound == dueCertificateFound &&
            (!repeatCertificateFound || repeatCertificate == afterDueCertificate),
            "a24.onDefault.repeatTick200Unchanged");
        Ok(dueStatus == TickStatus.Published && world.NowTick == 200 && world.ProcessedDueCount == 1 &&
            repeatStatus == TickStatus.Unchanged && world.ProcessedDueCount == 1 &&
            world.PublishedVersion == versionBeforeDue + 1 &&
            (!dueAppointmentFound || afterDueAppointment.Ticket != initialAppointment.Ticket) &&
            dueEntityFound && Math.Abs(afterDueEntity.X - 4.255) <= PositionTolerance &&
            afterDueEntity.HasPlan && afterDueEntity.Plan == plan,
            "a24.onDefault.dueProcessed");
    }
}
