using WorldSpatial.V1.Deadline.EntityDue;
using WorldSpatial.V1.Contracts;
using WorldSpatial.V1.Integration.Deadline;

namespace WorldSpatial.V1.Independent.A21Motion;

/// <summary>M06 补充场景：真实 FishMMO 下甲80/乙200/甲改签260的公平到期与旧票替换。</summary>
internal static class M06ScheduleCheck
{
    public static void Run()
    {
        const string providerName = "FishMMO";
        string tag = "M06.SCHEDULE." + providerName + ".";
        DeadlineHostOptions options = SupplementalSupport.Options(200, 200, 300, 500);
        using ProbeWorld probe = new ProbeWorld(new WorldSession(920, 1), providerName, options);
        Suite.Equal(providerName, probe.World.ProviderKind.ToString(), tag + "PROVIDER.KIND", "provider recorded");
        Suite.Equal("fishmmo-timerwheel-1155a0dee2f9", probe.World.ProviderId, tag + "PROVIDER.ID", "exact Fish provider");
        EntityHandle a = probe.Create(1, SupplementalSupport.Pos(4, 0, 4), SupplementalSupport.Box(1));
        EntityHandle b = probe.Create(2, SupplementalSupport.Pos(4, 0, 12), SupplementalSupport.Box(1));
        probe.World.SetMotion(a, SupplementalSupport.Plan(1, 0, 0, 80, 1));
        probe.World.SetMotion(b, SupplementalSupport.Plan(1, 0, 0, 1000, 1));
        probe.Step(0);
        Suite.Equal(80L, probe.Appointment(a).DueTick, tag + "A.DUE80", "A due 80");
        Suite.Equal(80L, probe.Snapshot(a).Certificate.EffectiveHorizonTicks, tag + "A.HORIZON80", "A plan remainder 80");
        Suite.Equal(200L, probe.Appointment(b).DueTick, tag + "B.DUE200", "B due 200");
        Suite.Equal(200L, probe.Snapshot(b).Certificate.EffectiveHorizonTicks, tag + "B.HORIZON200", "B world limit 200");
        EntityAppointment oldA = probe.Appointment(a);
        EntityAppointment oldB = probe.Appointment(b);
        Suite.True(oldA.Entity == a && oldB.Entity == b && oldA.HasProviderTicket &&
            oldB.HasProviderTicket && oldA.Ticket != oldB.Ticket, tag + "INITIAL.TICKETS", "distinct real provider tickets");
        long bRevision = oldB.AppointmentRevision;
        probe.Step(80);
        Suite.Equal(1L, probe.World.ProcessedDueCount, tag + "T80.ONLYA", "only A due at 80");
        Suite.True(!probe.Snapshot(a).HasCertificate && !probe.HasAppointment(a), tag + "T80.AWINDOW",
            "A plan-limit expiry grants no window");
        Suite.Equal(0L, probe.Snapshot(b).Certificate.IssuedTick, tag + "T80.BUNTOUCHED", "B certificate untouched");
        Suite.Equal(bRevision, probe.Appointment(b).AppointmentRevision, tag + "T80.BREV", "B ticket untouched");
        Suite.Equal(oldB, probe.Appointment(b), tag + "T80.BTICKET", "entire unaffected ticket kept");
        probe.World.SetMotion(a, SupplementalSupport.Plan(1, 0, 0, 260, 2));
        probe.Step(81);
        HostEntitySnapshot aRearm = probe.Snapshot(a);
        Suite.Equal(81L, aRearm.Certificate.IssuedTick, tag + "T80.AISSUED", "A replacement accepted on next tick (81)");
        Suite.Equal(260L, aRearm.Certificate.ExpiresTick, tag + "T80.AEXP260", "A re-sign expires 260");
        Suite.Equal(260L, probe.Appointment(a).DueTick, tag + "T80.ADUE260", "A ticket 260");
        EntityAppointment newA = probe.Appointment(a);
        Suite.True(newA.Entity == a && newA.MotionRevision == 2 && newA.HasProviderTicket &&
            newA.Ticket != oldA.Ticket && newA.AppointmentRevision > oldA.AppointmentRevision,
            tag + "T81.ANEW", "real replacement ticket");
        probe.Step(200);
        Suite.Equal(2L, probe.World.ProcessedDueCount, tag + "T200.ONLYB", "only B due at 200");
        Suite.Equal(400L, probe.Snapshot(b).Certificate.ExpiresTick, tag + "T200.BEXP400", "B reissued to 400");
        Suite.Equal(400L, probe.Appointment(b).DueTick, tag + "T200.BDUE400", "B ticket 400");
        Suite.Equal(260L, probe.Appointment(a).DueTick, tag + "T200.AKEPT", "A ticket not pulled early");
        Suite.Equal(81L, probe.Snapshot(a).Certificate.IssuedTick, tag + "T200.ACERT", "A certificate untouched at 200");
        Suite.Equal(newA, probe.Appointment(a), tag + "T200.AIDENTITY", "A physical appointment kept");
        EntityAppointment newB = probe.Appointment(b);
        Suite.True(newB.Entity == b && newB.HasProviderTicket && newB.Ticket != oldB.Ticket &&
            newB.AppointmentRevision > oldB.AppointmentRevision, tag + "T200.BNEW", "B real replacement ticket");
        probe.Step(260);
        Suite.Equal(3L, probe.World.ProcessedDueCount, tag + "T260.AAGAIN", "third due at 260");
        Suite.True(!probe.Snapshot(a).HasCertificate && !probe.HasAppointment(a), tag + "T260.AWINDOW",
            "A plan expired at 260 no window");
        Suite.Equal(400L, probe.Appointment(b).DueTick, tag + "T260.BKEPT", "B still due 400");
        Suite.Equal(newB, probe.Appointment(b), tag + "T260.BIDENTITY", "only A fires at 260; B physical ticket stays");
    }
}
