using WorldSpatial.V1.Contracts;
using WorldSpatial.V1.Integration.Deadline;

namespace WorldSpatial.V1.Independent.A21Motion;

/// <summary>M06 补充场景：取消/重签旧票，旧到期不回放，只按新预约执行。</summary>
internal static class M06OldTicketCheck
{
    public static void Run()
    {
        string tag = "M06.OLDTICKET.";
        using ProbeWorld probe = new ProbeWorld(
            new WorldSession(931, 1), "Reference", SupplementalSupport.Options(200, 200, 300, 500));
        EntityHandle entity = probe.Create(1, SupplementalSupport.Pos(4, 0, 4), SupplementalSupport.Box(1));
        probe.World.SetMotion(entity, SupplementalSupport.Plan(1, 0, 0, 1000, 1));
        Suite.Equal(200L, probe.Appointment(entity).DueTick, tag + "OLD.200", "old ticket due 200");
        long oldRevision = probe.Appointment(entity).AppointmentRevision;
        probe.Step(40);
        Suite.Equal(WriteStatus.Queued, probe.World.SetPosition(entity, SupplementalSupport.Pos(4.04, 0, 4)),
            tag + "SAMPLE40", "on-path sample at 40");
        Suite.Equal(1L, probe.World.PoseOnlySampleCount, tag + "SAMPLE40.COUNT", "sample 40 pose-only");
        Suite.Equal(WriteStatus.Queued, probe.World.SetMotion(entity, SupplementalSupport.Plan(1, 0, 0, 1000, 2)),
            tag + "REARM", "replace plan with new ticket");
        HostEntitySnapshot rearmed = probe.Snapshot(entity);
        Suite.Equal(40L, rearmed.Certificate.IssuedTick, tag + "REARM.ISSUED", "reissued at 40");
        Suite.Equal(240L, rearmed.Certificate.ExpiresTick, tag + "REARM.EXP", "new ticket expires 240");
        Suite.Equal(240L, probe.Appointment(entity).DueTick, tag + "REARM.DUE", "new due 240");
        Suite.True(probe.Appointment(entity).AppointmentRevision > oldRevision, tag + "REARM.REV", "new appointment revision");
        probe.Step(200);
        Suite.Equal(0L, probe.World.ProcessedDueCount, tag + "OLD.NOTFIRED", "old due 200 does not fire");
        Suite.Equal(40L, probe.Snapshot(entity).Certificate.IssuedTick, tag + "OLD.CERTKEPT", "rearmed certificate untouched at old due");
        Suite.Equal(240L, probe.Snapshot(entity).Certificate.ExpiresTick, tag + "OLD.CERTEXP", "rearmed expiry unchanged");
        probe.Step(240);
        Suite.Equal(1L, probe.World.ProcessedDueCount, tag + "NEW.FIRED", "new due 240 fires once");
        Suite.Equal(240L, probe.Snapshot(entity).Certificate.IssuedTick, tag + "NEW.ISSUED", "reissued at 240");
        Suite.Equal(440L, probe.Snapshot(entity).Certificate.ExpiresTick, tag + "NEW.EXP", "reissued to 440");
        Suite.Equal(440L, probe.Appointment(entity).DueTick, tag + "NEW.DUE", "next ticket 440");
    }
}
