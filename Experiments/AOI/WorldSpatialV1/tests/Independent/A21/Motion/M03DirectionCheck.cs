using WorldSpatial.V1.Contracts;
using WorldSpatial.V1.Integration.Deadline;

namespace WorldSpatial.V1.Independent.A21Motion;

/// <summary>M03/M05 补充场景：对角双轴、负方向与零轴速度的最早触边。</summary>
internal static class M03DirectionCheck
{
    public static void Run()
    {
        DeadlineHostOptions options = SupplementalSupport.Options(200, 200, 300, 500);
        using (ProbeWorld probe = new ProbeWorld(new WorldSession(905, 1), "Reference", options))
        {
            EntityHandle diagonal = probe.Create(1, SupplementalSupport.Pos(4, 0, 4), SupplementalSupport.Box(1));
            probe.World.SetMotion(diagonal, SupplementalSupport.Plan(20, 0, 20, 1000, 1));
            probe.Step(0);
            HostEntitySnapshot snapshot = probe.Snapshot(diagonal);
            Suite.Equal(175L, snapshot.Certificate.ExpiresTick, "M03.DIAG.EXPIRES", "diagonal earliest axis 175ms");
            Suite.Equal(175L, snapshot.Certificate.EffectiveHorizonTicks, "M03.DIAG.HORIZON", "diagonal horizon 175");
            Suite.Equal(175L, probe.Appointment(diagonal).DueTick, "M03.DIAG.APPT", "diagonal ticket 175");
        }

        using (ProbeWorld probe = new ProbeWorld(new WorldSession(906, 1), "Reference", options))
        {
            EntityHandle negative = probe.Create(2, SupplementalSupport.Pos(-7.1, 0, 4), SupplementalSupport.Box(1));
            probe.World.SetMotion(negative, SupplementalSupport.Plan(-20, 0, 0, 1000, 1));
            probe.Step(0);
            SupplementalSupport.AssertCells(probe.Snapshot(negative), "M03.NEG.CELLS", SupplementalSupport.Cell(-1, 0));
            HostEntitySnapshot snapshot = probe.Snapshot(negative);
            Suite.Equal(20L, snapshot.Certificate.ExpiresTick, "M03.NEG.EXPIRES", "negative direction front edge 20ms");
            Suite.Equal(20L, snapshot.Certificate.EffectiveHorizonTicks, "M03.NEG.HORIZON", "negative direction horizon 20");
            Suite.Equal(20L, probe.Appointment(negative).DueTick, "M03.NEG.APPT", "negative direction ticket 20");
        }

        using (ProbeWorld probe = new ProbeWorld(new WorldSession(907, 1), "Reference", options))
        {
            EntityHandle zeroAxis = probe.Create(3, SupplementalSupport.Pos(4, 0, 56), SupplementalSupport.Box(1));
            probe.World.SetMotion(zeroAxis, SupplementalSupport.Plan(0, 0, 2, 1000, 1));
            probe.Step(0);
            HostEntitySnapshot snapshot = probe.Snapshot(zeroAxis);
            SupplementalSupport.AssertCells(snapshot, "M03.ZERO.CELLS",
                SupplementalSupport.Cell(0, 6), SupplementalSupport.Cell(0, 7));
            Suite.Equal(200L, snapshot.Certificate.ExpiresTick, "M03.ZERO.REGION", "zero x axis region limit 200");
            Suite.Equal(200L, probe.Appointment(zeroAxis).DueTick, "M03.ZERO.APPT", "zero x axis ticket 200");
        }
    }
}
