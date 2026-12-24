using WorldSpatial.V1.Contracts;
using WorldSpatial.V1.Integration.Deadline;

namespace WorldSpatial.V1.Independent.A21Motion;

/// <summary>M03 补充场景：前缘 100ms 触边、计划余期 45ms 与到期保守复核。</summary>
internal static class M03Check
{
    public static void Run()
    {
        string tag = "M03.EDGE.";
        DeadlineHostOptions options = SupplementalSupport.Options(200, 200, 300, 500);
        using (ProbeWorld probe = new ProbeWorld(new WorldSession(903, 1), "Reference", options))
        {
            EntityHandle edge = probe.Create(1, SupplementalSupport.Pos(7, 0, 4), SupplementalSupport.Box(1));
            probe.World.SetMotion(edge, SupplementalSupport.Plan(5, 0, 0, 1000, 1));
            probe.Step(0);
            HostEntitySnapshot start = probe.Snapshot(edge);
            Suite.Equal(0L, start.Certificate.IssuedTick, tag + "DUE.100.ISSUED", "edge issued 0");
            Suite.Equal(100L, start.Certificate.ExpiresTick, tag + "DUE.100.EXPIRES", "front edge expires 100 not center 200");
            Suite.Equal(100L, start.Certificate.EffectiveHorizonTicks, tag + "DUE.100.HORIZON", "horizon 100");
            Suite.Equal(100L, probe.Appointment(edge).DueTick, tag + "DUE.100.APPT", "ticket due 100");
            probe.Step(99);
            Suite.Equal(0L, probe.World.ProcessedDueCount, tag + "PRE.99", "not due before 100");
            Suite.Equal(100L, probe.Snapshot(edge).Certificate.ExpiresTick, tag + "PRE.99.CERT", "certificate still valid before 100");
            probe.Step(100);
            Suite.Equal(1L, probe.World.ProcessedDueCount, tag + "DUE.100.PROCESSED", "due processed at 100");
            HostEntitySnapshot at100 = probe.Snapshot(edge);
            Suite.Equal(100L, at100.Certificate.IssuedTick, tag + "DUE.100.REISSUED", "rechecked and reissued at 100");
            Suite.Equal(200L, at100.Certificate.ExpiresTick, tag + "DUE.100.NEXT", "next check at 200 from actual position");
            Suite.Equal(200L, probe.Appointment(edge).DueTick, tag + "DUE.100.NEXT.APPT", "ticket rearmed 200");
            Suite.Near(7.0, at100.X, tag + "DUE.100.POS", "recheck does not move entity");
        }

        string planTag = "M03.PLAN.";
        using (ProbeWorld probe = new ProbeWorld(new WorldSession(904, 1), "Reference", options))
        {
            EntityHandle limit = probe.Create(2, SupplementalSupport.Pos(4, 0, 20), SupplementalSupport.Box(1));
            probe.World.SetMotion(limit, SupplementalSupport.Plan(1, 0, 0, 45, 1));
            probe.Step(0);
            HostEntitySnapshot start = probe.Snapshot(limit);
            Suite.Equal(45L, start.Certificate.ExpiresTick, planTag + "EXPIRES.45", "plan remainder caps at 45");
            Suite.Equal(45L, start.Certificate.EffectiveHorizonTicks, planTag + "HORIZON.45", "horizon 45");
            Suite.Equal(45L, probe.Appointment(limit).DueTick, planTag + "APPT.45", "ticket due 45");
            long version0 = probe.World.PublishedVersion;
            probe.Step(44);
            Suite.Equal(0L, probe.World.ProcessedDueCount, planTag + "PRE.44", "not due at 44");
            Suite.True(probe.Snapshot(limit).HasCertificate, planTag + "PRE.44.CERT", "certificate alive at 44");
            probe.Step(45);
            Suite.Equal(1L, probe.World.ProcessedDueCount, planTag + "DUE.45", "due processed at 45");
            HostEntitySnapshot at45 = probe.Snapshot(limit);
            Suite.True(at45.HasPlan, planTag + "DUE.45.PLAN", "expired plan record retained");
            Suite.True(!at45.HasCertificate && !probe.HasAppointment(limit), planTag + "DUE.45.NOWINDOW",
                "plan expiry yields no forward window and no ticket");
            Suite.Equal(version0 + 1, probe.World.PublishedVersion, planTag + "DUE.45.PUBLISHVERSION", "expiry retires evidence once");
            SupplementalSupport.AssertCells(at45, planTag + "DUE.45.CELLS", SupplementalSupport.Cell(0, 2));
        }
    }
}
