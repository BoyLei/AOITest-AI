using WorldSpatial.V1.Contracts;
using WorldSpatial.V1.Integration.Deadline;

namespace WorldSpatial.V1.Independent.A21Motion;

/// <summary>M04 结果二：45ms 计划停住时旧预约不自动迁桶，到期仅保守复核实际改动。</summary>
internal static class M04PlanStopCheck
{
    public static void Run()
    {
        string tag = "M04.STOP.";
        using ProbeWorld probe = new ProbeWorld(
            new WorldSession(911, 1), "Reference", SupplementalSupport.Options(200, 200, 300, 500));
        EntityHandle entity = probe.Create(1, SupplementalSupport.Pos(7, 0, 4), SupplementalSupport.Box(1));
        probe.World.SetMotion(entity, SupplementalSupport.Plan(5, 0, 0, 45, 1));
        probe.Step(0);
        long version0 = probe.World.PublishedVersion;
        Suite.Equal(WriteStatus.Queued, probe.World.SetPosition(entity, SupplementalSupport.Pos(7.22, 0, 4)),
            tag + "SAMPLE44", "44ms sample accepted");
        probe.Step(44);
        HostEntitySnapshot at44 = probe.Snapshot(entity);
        SupplementalSupport.AssertCells(at44, tag + "CELLS44", SupplementalSupport.Cell(0, 0));
        Suite.Equal(45L, at44.Certificate.ExpiresTick, tag + "CERT44", "certificate still alive at 44");
        Suite.Equal(1L, probe.World.PoseOnlySampleCount, tag + "COUNT44", "sample at 44 pose-only");
        probe.Step(45);
        Suite.Equal(1L, probe.World.ProcessedDueCount, tag + "DUE45", "plan-limit due processed at 45");
        HostEntitySnapshot at45 = probe.Snapshot(entity);
        Suite.True(!at45.HasCertificate && !probe.HasAppointment(entity), tag + "DUE45.NOWINDOW", "no forward window after expiry");
        Suite.Near(7.22, at45.X, tag + "DUE45.POS", "expiry check does not advance or move position");
        SupplementalSupport.AssertCells(at45, tag + "CELLS45", SupplementalSupport.Cell(0, 0));
        Suite.Equal(0, probe.BucketMembers(1, 0).Count, tag + "NO_MIGRATION", "stopped entity not pre-registered into next cell");
        Suite.True(probe.BucketMembers(0, 0).Contains(entity), tag + "OLD_CELL", "entity remains only in actual covered cell");
        Suite.Equal(version0 + 2, probe.World.PublishedVersion, tag + "PUBLISHVERSION", "position and expiry each publish without bucket migration");
    }
}
