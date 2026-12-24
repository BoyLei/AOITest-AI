using WorldSpatial.V1.Contracts;
using WorldSpatial.V1.Integration.Deadline;

namespace WorldSpatial.V1.Independent.A21Motion;

/// <summary>M05 补充场景：多格实体真实跨格后的新旧集合与单次发布。</summary>
internal static class M05Check
{
    public static void Run()
    {
        string tag = "M05.MULTICELL.";
        using ProbeWorld probe = new ProbeWorld(
            new WorldSession(913, 1), "Reference", SupplementalSupport.Options(1000, 1000, 1000, 1000));
        EntityHandle entity = probe.Create(1, SupplementalSupport.Pos(6, 0, 6), SupplementalSupport.Box(5));
        probe.World.SetMotion(entity, SupplementalSupport.Plan(10, 0, 0, 4000, 1));
        probe.Step(0);
        SupplementalSupport.AssertCells(probe.Snapshot(entity), tag + "INITIAL",
            SupplementalSupport.Cell(0, 0), SupplementalSupport.Cell(0, 1),
            SupplementalSupport.Cell(1, 0), SupplementalSupport.Cell(1, 1));
        HostEntitySnapshot start = probe.Snapshot(entity);
        Suite.Equal(750L, start.Certificate.ExpiresTick, tag + "PLAN1.EXPIRES", "front edge of 5m box at 750ms");
        Suite.Equal(750L, start.Certificate.EffectiveHorizonTicks, tag + "PLAN1.HORIZON", "horizon 750");
        Suite.Equal(750L, probe.Appointment(entity).DueTick, tag + "PLAN1.APPT", "ticket 750");
        probe.World.SetPosition(entity, SupplementalSupport.Pos(13, 0, 6));
        probe.Step(700);
        Suite.Near(13.0, probe.Snapshot(entity).X, tag + "INWINDOW.X", "in-window continuous coordinate at 700");
        Suite.Equal(1L, probe.World.PoseOnlySampleCount, tag + "INWINDOW.COUNT", "in-window sample pose-only");
        probe.Step(750);
        HostEntitySnapshot due = probe.Snapshot(entity);
        Suite.Equal(750L, due.Certificate.IssuedTick, tag + "DUE.ISSUED", "due recheck issued 750");
        Suite.Equal(800L, due.Certificate.ExpiresTick, tag + "DUE.EXPIRES", "front edge from 13 expires at 800");
        long versionBeforeCross = probe.World.PublishedVersion;
        Suite.Equal(WriteStatus.Queued, probe.World.SetPosition(entity, SupplementalSupport.Pos(13.6, 0, 6)),
            tag + "CROSS", "actual crossing beyond old coverage accepted");
        probe.Step(760);
        HostEntitySnapshot crossed = probe.Snapshot(entity);
        SupplementalSupport.AssertCells(crossed, tag + "CROSS.CELLS",
            SupplementalSupport.Cell(1, 0), SupplementalSupport.Cell(1, 1),
            SupplementalSupport.Cell(2, 0), SupplementalSupport.Cell(2, 1));
        Suite.True(!crossed.HasPlan && !crossed.HasCertificate && !probe.HasAppointment(entity),
            tag + "CROSS.CLEAR", "off-path conservative crossing revokes plan and window");
        Suite.Equal(versionBeforeCross + 1, probe.World.PublishedVersion, tag + "CROSS.ONEVERSION", "crossing publishes one version");
        Suite.Equal(1L, probe.World.PoseOnlySampleCount, tag + "CROSS.COUNT", "conservative crossing not pose-only");
    }
}
