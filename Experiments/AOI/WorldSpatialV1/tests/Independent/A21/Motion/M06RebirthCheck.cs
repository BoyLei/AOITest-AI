using WorldSpatial.V1.Contracts;
using WorldSpatial.V1.Integration.Deadline;

namespace WorldSpatial.V1.Independent.A21Motion;

/// <summary>M06 补充场景：死亡同槽重生后旧票不作用新世代，旧句柄写入与删除一律拒绝。</summary>
internal static class M06RebirthCheck
{
    public static void Run()
    {
        string tag = "M06.REBIRTH.";
        using ProbeWorld probe = new ProbeWorld(
            new WorldSession(932, 1), "Reference", SupplementalSupport.Options(200, 200, 300, 500));
        EntityHandle oldHandle = probe.Create(90, SupplementalSupport.Pos(4, 0, 12), SupplementalSupport.Box(1));
        probe.World.SetMotion(oldHandle, SupplementalSupport.Plan(1, 0, 0, 1000, 1));
        probe.Step(0);
        Suite.Equal(200L, probe.Appointment(oldHandle).DueTick, tag + "OLD.DUE200", "old generation ticket due 200");
        Suite.Equal(WriteStatus.Queued, probe.World.Remove(oldHandle), tag + "REMOVE", "old generation removed");
        EntityHandle newHandle = probe.Create(90, SupplementalSupport.Pos(4, 0, 12), SupplementalSupport.Box(1));
        Suite.True(newHandle != oldHandle, tag + "NEW.HANDLE", "reborn handle differs");
        Suite.Equal(oldHandle.Slot, newHandle.Slot, tag + "NEW.SLOT", "reborn reuses same slot");
        Suite.True(newHandle.Generation != oldHandle.Generation, tag + "NEW.GEN", "reborn advances generation");
        probe.Step(50);
        Suite.True(!probe.World.TryGetPublishedEntity(oldHandle, out _), tag + "OLD.NOTPUBLISHED", "old handle no longer published");
        Suite.True(!probe.HasAppointment(newHandle), tag + "NEW.NOTICKET", "new generation inherits no ticket from old");
        Suite.Equal(WriteStatus.InvalidHandle, probe.World.SetPosition(oldHandle, SupplementalSupport.Pos(5, 0, 12)),
            tag + "OLD.WRITE", "old handle write rejected");
        Suite.Equal(WriteStatus.InvalidHandle, probe.World.Remove(oldHandle), tag + "OLD.REMOVE", "old handle remove rejected");
        Suite.Equal(WriteStatus.InvalidHandle, probe.World.SetMotion(oldHandle, SupplementalSupport.Plan(1, 0, 0, 1000, 9)),
            tag + "OLD.MOTION", "old handle motion rejected");
        HostEntitySnapshot fresh = probe.Snapshot(newHandle);
        Suite.True(!fresh.HasPlan && !fresh.HasCertificate && !probe.HasAppointment(newHandle), tag + "BEFORE.NEWPLAN", "new generation owns no old motion state");
        Suite.Equal(WriteStatus.Queued, probe.World.SetMotion(newHandle, SupplementalSupport.Plan(1, 0, 0, 1000, 1)),
            tag + "NEW.PLAN", "new generation motion accepted");
        probe.Step(200);
        Suite.Equal(0L, probe.World.ProcessedDueCount, tag + "OLD.NOTFIRED", "old ticket does not fire at 200");
        HostEntitySnapshot reborn = probe.Snapshot(newHandle);
        Suite.True(reborn.HasPlan && reborn.Plan.Revision == 1 && reborn.Certificate.IssuedTick == 200, tag + "NEW.UNTOUCHED", "new generation untouched by old ticket");
        Suite.Equal(400L, probe.Appointment(newHandle).DueTick, tag + "NEW.DUE400", "new generation ticket 400");
        probe.Step(400);
        Suite.Equal(1L, probe.World.ProcessedDueCount, tag + "NEW.FIRED", "only new generation due fires");
        Suite.Equal(400L, probe.Snapshot(newHandle).Certificate.IssuedTick, tag + "NEW.ISSUED", "new generation reissued at 400");
        Suite.Equal(600L, probe.Snapshot(newHandle).Certificate.ExpiresTick, tag + "NEW.EXP", "new generation reissued to 600");
        Suite.True(!probe.World.TryGetPublishedEntity(oldHandle, out _), tag + "OLD.STAYDEAD", "old handle stays dead");
    }
}
