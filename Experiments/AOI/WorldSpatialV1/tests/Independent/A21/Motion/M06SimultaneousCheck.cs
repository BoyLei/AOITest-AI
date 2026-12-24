using WorldSpatial.V1.Contracts;
using WorldSpatial.V1.Integration.Deadline;

namespace WorldSpatial.V1.Independent.A21Motion;

/// <summary>M06 补充场景：同刻积压、重复/倒退时钟、空帧、跳时与静止唤醒。</summary>
internal static class M06SimultaneousCheck
{
    public static void Run()
    {
        string tag = "M06.SIMUL.";
        using ProbeWorld probe = new ProbeWorld(
            new WorldSession(930, 1), "Reference", SupplementalSupport.Options(200, 200, 300, 500));
        EntityHandle first = probe.Create(1, SupplementalSupport.Pos(7, 0, 4), SupplementalSupport.Box(1));
        EntityHandle second = probe.Create(2, SupplementalSupport.Pos(7, 0, 12), SupplementalSupport.Box(1));
        EntityHandle parked = probe.Create(3, SupplementalSupport.Pos(4, 0, 20), SupplementalSupport.Box(1));
        probe.World.SetMotion(first, SupplementalSupport.Plan(5, 0, 0, 1000, 1));
        probe.World.SetMotion(second, SupplementalSupport.Plan(5, 0, 0, 1000, 1));
        probe.World.SetMotion(parked, SupplementalSupport.Plan(0, 0, 0, 1000, 1));
        probe.Step(0);
        Suite.Equal(100L, probe.Appointment(first).DueTick, tag + "FIRST.DUE100", "first edge due 100");
        Suite.Equal(100L, probe.Appointment(second).DueTick, tag + "SECOND.DUE100", "second edge due 100");
        Suite.True(probe.Snapshot(parked).HasCertificate && !probe.HasAppointment(parked),
            tag + "PARKED.NOTICKET", "zero velocity parked without ticket");
        Suite.Equal(200L, probe.Snapshot(parked).Certificate.ExpiresTick, tag + "PARKED.EXP", "parked certificate region 200");
        probe.Step(100);
        Suite.Equal(2L, probe.World.ProcessedDueCount, tag + "SAME100.TWO", "both same-tick dues processed");
        Suite.Equal(100L, probe.Snapshot(first).Certificate.IssuedTick, tag + "FIRST.REISSUED", "first reissued at 100");
        Suite.Equal(200L, probe.Snapshot(first).Certificate.ExpiresTick, tag + "FIRST.EXP200", "first front-edge reissue to 200");
        Suite.Equal(100L, probe.Snapshot(second).Certificate.IssuedTick, tag + "SECOND.REISSUED", "second reissued at 100");
        Suite.Equal(200L, probe.Snapshot(second).Certificate.ExpiresTick, tag + "SECOND.EXP200", "second front-edge reissue to 200");
        long versionAt100 = probe.World.PublishedVersion;
        Suite.Equal(TickStatus.Unchanged, probe.World.Tick(100), tag + "DUPLICATE", "duplicate tick returns Unchanged");
        Suite.Equal(2L, probe.World.ProcessedDueCount, tag + "DUPLICATE.NOREPLAY", "duplicate tick does not replay due");
        Suite.Equal(versionAt100, probe.World.PublishedVersion, tag + "DUPLICATE.NOVERSION", "duplicate tick keeps version");
        Suite.Equal(TickStatus.Backwards, probe.World.Tick(99), tag + "BACKWARDS", "backwards tick rejected");
        Suite.Equal(TickStatus.Unchanged, probe.World.Tick(150), tag + "EMPTY.STATUS", "empty frame returns status while advancing time");
        Suite.Equal(2L, probe.World.ProcessedDueCount, tag + "EMPTY.NODUE", "empty frame does not replay due");
        Suite.Equal(versionAt100, probe.World.PublishedVersion, tag + "EMPTY.NOVERSION", "empty frame keeps version");
        Suite.Equal(150L, probe.World.NowTick, tag + "EMPTY.NOW", "clock advanced to 150");
        Suite.Equal(TickStatus.Backwards, probe.World.Tick(149), tag + "BACKWARDS.AFTER", "backwards after advance rejected");
        Suite.Equal(150L, probe.World.NowTick, tag + "BACKWARDS.NOW", "backwards leaves clock unchanged");
        probe.Step(500);
        Suite.Equal(4L, probe.World.ProcessedDueCount, tag + "SKIP.BACKLOG", "skipped 200 dues processed at next explicit tick");
        Suite.Equal(500L, probe.Snapshot(first).Certificate.IssuedTick, tag + "SKIP.FIRST.ISSUED", "backlog recheck issued at 500 not stale 200");
        Suite.Equal(600L, probe.Snapshot(first).Certificate.ExpiresTick, tag + "SKIP.FIRST.EXP", "backlog recheck horizon from 500");
        Suite.Equal(600L, probe.Snapshot(second).Certificate.ExpiresTick, tag + "SKIP.SECOND.EXP", "second backlog recheck same");
        Suite.Equal(WriteStatus.Queued, probe.World.SetMotion(parked, SupplementalSupport.Plan(0, 0, 2, 1000, 2)),
            tag + "WAKE.PLAN", "parked entity resumes motion");
        probe.Step(520);
        HostEntitySnapshot woken = probe.Snapshot(parked);
        Suite.Equal(520L, woken.Certificate.IssuedTick, tag + "WAKE.ISSUED", "wake issued at 520");
        Suite.Equal(720L, woken.Certificate.ExpiresTick, tag + "WAKE.EXP", "wake region expiry 720");
        Suite.Equal(720L, probe.Appointment(parked).DueTick, tag + "WAKE.APPT", "wake gets reliable ticket 720");
        Suite.Equal(WriteStatus.Queued, probe.World.SetPosition(parked, SupplementalSupport.Pos(4, 0, 20.16)),
            tag + "WAKE.SAMPLE", "post-wake on-path sample accepted");
        probe.Step(600);
        Suite.Near(20.16, probe.Snapshot(parked).Z, tag + "WAKE.SAMPLE.Z", "wake sample writes real coordinate");
        Suite.Equal(1L, probe.World.PoseOnlySampleCount, tag + "WAKE.SAMPLE.COUNT", "post-wake sample pose-only");
        Suite.Equal(720L, probe.Snapshot(parked).Certificate.ExpiresTick, tag + "WAKE.SAMPLE.CERT", "woken certificate retained");
    }
}
