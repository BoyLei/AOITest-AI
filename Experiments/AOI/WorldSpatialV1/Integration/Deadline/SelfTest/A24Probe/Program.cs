using System;
using WorldSpatial.V1.Contracts;
using WorldSpatial.V1.Deadline;
using WorldSpatial.V1.Deadline.EntityDue;
using WorldSpatial.V1.Integration.Deadline;
using WorldSpatial.V1.Integration.PublicFacade;
using WorldSpatial.V1.Ports;

/// <summary>A23 R0 作者互操作探针：通过 A24 PublicAoiWorld 公开入口核对 PredictionEnabled Off/On，不改 A24 源码。</summary>
internal static class Program
{
    private static readonly WorldSession session = new(23, 2);
    private static readonly ShapeConfig box1 = new(ShapeKind.Box, new Position(0, 0, 0), new Position(1, 1, 1), 0, 0);
    private static int checks;

    private static void Ok(bool condition, string label)
    {
        checks++;
        if (!condition)
        {
            throw new InvalidOperationException("A24 prediction probe failed: " + label);
        }
    }

    private static ViewRect CellRect(int x, int z, double width = 8.0)
    {
        return new ViewRect(x * width, z * width, (x + 1) * width - 0.001, (z + 1) * width - 0.001);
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
        using PublicAoiWorld world = new PublicAoiWorld(session, DeadlineProviderKind.Reference, options);
        ObserverHandle west = world.RegisterObserver(new ViewSpec(CellRect(0, 0), CellRect(1, 0)));
        ObserverHandle east = world.RegisterObserver(new ViewSpec(CellRect(1, 0), CellRect(0, 0)));
        EntityHandle entity = world.Create(1, new Position(4, 0, 4), box1);
        Ok(entity != default(EntityHandle) && world.BoundaryPredictionCount == 0 && world.IssuedCertificateCount == 0,
            "a24.off.createNoPrediction");
        MotionPlan plan = new MotionPlan(new Position(5, 0, 0), 1000, 1, MotionTrust.GuaranteedLinear);
        Ok(world.SetMotion(entity, plan) == WriteStatus.Queued, "a24.off.setMotionQueued");
        Ok(world.TryGetPublishedEntity(entity, out HostEntitySnapshot planned) && planned.HasPlan && planned.Plan == plan,
            "a24.off.realPlanWritten");
        Ok(world.BoundaryPredictionCount == 0 && world.IssuedCertificateCount == 0 &&
            !world.TryGetCertificate(entity, out _) && !world.TryGetAppointment(entity, out _),
            "a24.off.noPredictionCertificateAppointment");
        long recheckBefore = world.RecheckCount;
        long versionBefore = world.PublishedVersion;
        Ok(world.SetPosition(entity, new Position(4.25, 0, 4)) == WriteStatus.Queued, "a24.off.ordinarySampleQueued");
        Ok(world.PoseOnlySampleCount == 0 && world.RecheckCount > recheckBefore &&
            world.BoundaryPredictionCount == 0 && world.IssuedCertificateCount == 0 && world.PublishedVersion == versionBefore,
            "a24.off.ordinarySampleRecheckedNotPoseOnly");
        Ok(world.SetPosition(entity, new Position(12, 0, 4)) == WriteStatus.Queued, "a24.off.crossCellQueued");
        Ok(world.PublishedVersion == versionBefore + 1 && world.PoseOnlySampleCount == 0 &&
            world.TryGetPublishedEntity(entity, out HostEntitySnapshot moved) &&
            moved.RegisteredCells.Length == 1 && moved.RegisteredCells[0] == new CellKey(IndexLayer.Coarse, 1, 0),
            "a24.off.crossCellPublishedActualG");
        Ok(world.TryGetObserverZone(west, entity, out Zone westZone) && westZone == Zone.Preload &&
            world.TryGetObserverZone(east, entity, out Zone eastZone) && eastZone == Zone.Visible,
            "a24.off.observerNetZones");
        world.Tick(200);
        Ok(world.ProcessedDueCount == 0 && world.BoundaryPredictionCount == 0 &&
            world.IssuedCertificateCount == 0 && !world.TryGetCertificate(entity, out _) &&
            !world.TryGetAppointment(entity, out _), "a24.off.tickNoPredictiveDueOrResidual");
    }

    private static void CheckOnDefault()
    {
        DeadlineHostOptions options = new DeadlineHostOptions { Capacity = 32 };
        using PublicAoiWorld world = new PublicAoiWorld(session, DeadlineProviderKind.Reference, options);
        EntityHandle entity = world.Create(2, new Position(4, 0, 4), box1);
        Ok(world.SetMotion(entity, new MotionPlan(new Position(5, 0, 0), 1000, 1, MotionTrust.GuaranteedLinear)) == WriteStatus.Queued,
            "a24.onDefault.setMotionQueued");
        Ok(world.BoundaryPredictionCount > 0 && world.IssuedCertificateCount > 0 &&
            world.TryGetCertificate(entity, out _) && world.TryGetAppointment(entity, out EntityAppointment appointment) &&
            appointment.DueTick == 200, "a24.onDefault.predictsAndCertifies");
        Ok(world.Tick(50) == TickStatus.Unchanged, "a24.onDefault.tick50NoPublish");
        Ok(world.SetPosition(entity, new Position(4.25, 0, 4)) == WriteStatus.Queued &&
            world.PoseOnlySampleCount == 1, "a24.onDefault.poseOnlySample");
        world.Tick(200);
        Ok(world.ProcessedDueCount == 1, "a24.onDefault.dueProcessed");
    }
}
