using WorldSpatial.V1.Contracts;
using WorldSpatial.V1.Integration.Deadline;

namespace WorldSpatial.V1.Independent.A21Motion;

/// <summary>M01 补充场景：证明窗口内真实坐标连续续接，新计划从当前真值起点而非出生点或旧目标开始。</summary>
internal static class M01Check
{
    public static void Run()
    {
        string tag = "M01.TRAJ.";
        DeadlineHostOptions options = SupplementalSupport.Options(1000, 1000, 1000, 1000);
        using ProbeWorld probe = new ProbeWorld(new WorldSession(901, 1), "Reference", options);
        EntityHandle entity = probe.Create(1, SupplementalSupport.Pos(1, 0, 0), SupplementalSupport.Box(1));
        Suite.Equal(WriteStatus.Queued, probe.World.SetMotion(entity, SupplementalSupport.Plan(5, 0, 0, 1000, 1)),
            tag + "PLAN1", "first motion queued");
        probe.Step(0);
        HostEntitySnapshot start = probe.Snapshot(entity);
        Suite.Equal(0L, start.Certificate.IssuedTick, tag + "PLAN1.ISSUED", "issued tick 0");
        Suite.Equal(1000L, start.Certificate.ExpiresTick, tag + "PLAN1.EXPIRES", "plan-limited expires 1000");
        Suite.Equal(1000L, start.Certificate.EffectiveHorizonTicks, tag + "PLAN1.HORIZON", "horizon 1000");
        Suite.Equal(1000L, probe.Appointment(entity).DueTick, tag + "PLAN1.APPT", "appointment 1000");
        long versionAfterCreate = probe.World.PublishedVersion;
        Suite.Equal(WriteStatus.Queued, probe.World.SetPosition(entity, SupplementalSupport.Pos(1.5, 0, 0)),
            tag + "SAMPLE100", "sample 100 accepted");
        probe.Step(100);
        HostEntitySnapshot after100 = probe.Snapshot(entity);
        Suite.Near(1.5, after100.X, tag + "SAMPLE100.X", "real x at 100ms");
        Suite.Equal(2L, after100.PoseVersion, tag + "SAMPLE100.POSE", "pose version advanced");
        Suite.Equal(0L, after100.Certificate.IssuedTick, tag + "SAMPLE100.CERT", "certificate kept");
        Suite.Equal(1000L, after100.Certificate.ExpiresTick, tag + "SAMPLE100.CERT.EXPIRES", "expiry kept");
        SupplementalSupport.AssertCells(after100, tag + "SAMPLE100.CELLS",
            SupplementalSupport.Cell(0, -1), SupplementalSupport.Cell(0, 0));
        Suite.Equal(versionAfterCreate + 1, probe.World.PublishedVersion, tag + "SAMPLE100.VERSION", "pose changed, no grid rebuild");
        Suite.Equal(1L, probe.World.PoseOnlySampleCount, tag + "SAMPLE100.COUNT", "pose-only counted");
        Suite.Equal(WriteStatus.Queued, probe.World.SetPosition(entity, SupplementalSupport.Pos(2.0, 0, 0)),
            tag + "SAMPLE200", "sample 200 accepted");
        Suite.Equal(WriteStatus.Queued, probe.World.SetMotion(entity, SupplementalSupport.Plan(5, 0, 0, 1000, 2)),
            tag + "REPLAN.REV2", "replan rev2 queued");
        probe.Step(200);
        Suite.Near(2.0, probe.Snapshot(entity).X, tag + "SAMPLE200.X", "real x at 200ms");
        Suite.Equal(2L, probe.World.PoseOnlySampleCount, tag + "SAMPLE200.COUNT", "pose-only counted twice");
        HostEntitySnapshot rev2 = probe.Snapshot(entity);
        Suite.Equal(2L, rev2.Plan.Revision, tag + "REPLAN.REV", "plan revision 2 recorded");
        Suite.Equal(200L, rev2.Certificate.IssuedTick, tag + "REPLAN.ISSUED", "replan issued at 200");
        Suite.Equal(1000L, rev2.Certificate.ExpiresTick, tag + "REPLAN.EXPIRES", "replan expires 1000");
        Suite.Equal(1000L, probe.Appointment(entity).DueTick, tag + "REPLAN.APPT", "replan appointment 1000");
        Suite.Equal(WriteStatus.Queued, probe.World.SetPosition(entity, SupplementalSupport.Pos(2.5, 0, 0)),
            tag + "SAMPLE300", "sample 300 accepted");
        Suite.Equal(WriteStatus.Queued, probe.World.SetMotion(entity, SupplementalSupport.Plan(-5, 0, 0, 1000, 3)),
            tag + "TURN", "reverse plan rev3 queued");
        probe.Step(300);
        Suite.Near(2.5, probe.Snapshot(entity).X, tag + "SAMPLE300.X", "real x at 300ms");
        Suite.Equal(3L, probe.World.PoseOnlySampleCount, tag + "SAMPLE300.COUNT", "pose-only counted three times");
        HostEntitySnapshot turn = probe.Snapshot(entity);
        Suite.Equal(300L, turn.Certificate.IssuedTick, tag + "TURN.ISSUED", "turn issued at 300");
        Suite.Equal(700L, turn.Certificate.ExpiresTick, tag + "TURN.EXPIRES", "reverse front-edge expires 700");
        Suite.Equal(400L, turn.Certificate.EffectiveHorizonTicks, tag + "TURN.HORIZON", "reverse edge horizon 400");
        Suite.Equal(3L, turn.Plan.Revision, tag + "TURN.REV", "revision 3");
        Suite.Equal(700L, probe.Appointment(entity).DueTick, tag + "TURN.APPT", "reverse appointment 700");
        Suite.Equal(WriteStatus.Queued, probe.World.SetPosition(entity, SupplementalSupport.Pos(2.0, 0, 0)),
            tag + "SAMPLE400", "sample 400 accepted");
        probe.Step(400);
        HostEntitySnapshot end = probe.Snapshot(entity);
        Suite.Near(2.0, end.X, tag + "SAMPLE400.X", "real x back to 2");
        Suite.Equal(4L, probe.World.PoseOnlySampleCount, tag + "SAMPLE400.COUNT", "pose-only counted four times");
        Suite.Equal(versionAfterCreate + 4, probe.World.PublishedVersion, tag + "VERSION", "four published sample ticks, no grid rebuild");
        Suite.Equal(0L, probe.World.RebuildCount, tag + "REBUILD0", "no spatial rebuild on smooth path");
        Suite.Equal(0L, probe.World.ProcessedDueCount, tag + "NODUE", "no due processed before 700");
    }
}
