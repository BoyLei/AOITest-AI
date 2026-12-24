using WorldSpatial.V1.Contracts;
using WorldSpatial.V1.Integration.Deadline;

namespace WorldSpatial.V1.Independent.A21Motion;

/// <summary>M05 补充场景：连续真跨多格后折返，正式覆盖只反映当前真实覆盖而非历史路径累加。</summary>
internal static class M05ReverseCheck
{
    public static void Run()
    {
        string tag = "M05.REVERSE.";
        using ProbeWorld probe = new ProbeWorld(
            new WorldSession(914, 1), "Reference", SupplementalSupport.Options(1000, 1000, 1000, 1000));
        EntityHandle entity = probe.Create(1, SupplementalSupport.Pos(6, 0, 6), SupplementalSupport.Box(5));
        probe.World.SetMotion(entity, SupplementalSupport.Plan(10, 0, 0, 4000, 1));
        probe.Step(0);
        probe.World.SetPosition(entity, SupplementalSupport.Pos(13, 0, 6));
        probe.Step(700);
        probe.Step(750);
        probe.World.SetPosition(entity, SupplementalSupport.Pos(13.6, 0, 6));
        probe.Step(760);
        SupplementalSupport.AssertCells(probe.Snapshot(entity), tag + "CROSSED",
            SupplementalSupport.Cell(1, 0), SupplementalSupport.Cell(1, 1),
            SupplementalSupport.Cell(2, 0), SupplementalSupport.Cell(2, 1));
        Suite.True(!probe.Snapshot(entity).HasPlan, tag + "CROSSED.NOPLAN", "off-path crossing cleared plan");
        Suite.Equal(WriteStatus.Queued, probe.World.SetMotion(entity, SupplementalSupport.Plan(-10, 0, 0, 4000, 2)),
            tag + "REVERSE.PLAN", "reverse plan accepted from crossed truth");
        probe.Step(800);
        HostEntitySnapshot reverse = probe.Snapshot(entity);
        Suite.Equal(800L, reverse.Certificate.IssuedTick, tag + "REVERSE.ISSUED", "reverse issued 800");
        Suite.True(reverse.Certificate.ExpiresTick <= 1110L && reverse.Certificate.ExpiresTick >= 1100L,
            tag + "REVERSE.EXPIRES", "negative front edge expiry no later than 1110 and conservative");
        Suite.Equal(reverse.Certificate.ExpiresTick - 800L, reverse.Certificate.EffectiveHorizonTicks,
            tag + "REVERSE.HORIZON", "horizon matches reverse expiry");
        Suite.Equal(reverse.Certificate.ExpiresTick, probe.Appointment(entity).DueTick, tag + "REVERSE.APPT", "reverse ticket equals expiry");
        Suite.Equal(WriteStatus.Queued, probe.World.SetPosition(entity, SupplementalSupport.Pos(11.6, 0, 6)),
            tag + "RETURN.SAMPLE", "on-path return sample accepted");
        probe.Step(1000);
        Suite.Near(11.6, probe.Snapshot(entity).X, tag + "RETURN.X", "return coordinate");
        Suite.Equal(2L, probe.World.PoseOnlySampleCount, tag + "RETURN.COUNT", "return sample pose-only");
        Suite.Equal(4, probe.Snapshot(entity).RegisteredCells.Length, tag + "RETURN.COVERAGE",
            "in-window return keeps proven coverage until due");
        probe.Step(1110);
        HostEntitySnapshot due = probe.Snapshot(entity);
        Suite.Equal(1110L, due.Certificate.IssuedTick, tag + "DUE2.ISSUED", "second due reissued at 1110");
        Suite.True(due.Certificate.ExpiresTick <= 1220L && due.Certificate.ExpiresTick >= 1210L,
            tag + "DUE2.EXPIRES", "remaining negative edge no later than 1220");
        Suite.Equal(due.Certificate.ExpiresTick - 1110L, due.Certificate.EffectiveHorizonTicks,
            tag + "DUE2.HORIZON", "horizon matches second reissue");
        Suite.Equal(due.Certificate.ExpiresTick, probe.Appointment(entity).DueTick, tag + "DUE2.APPT", "ticket equals expiry");
        Suite.Equal(2L, probe.World.ProcessedDueCount, tag + "DUE2.PROCESSED", "two due processed so far");
        long versionBefore = probe.World.PublishedVersion;
        Suite.Equal(WriteStatus.Queued, probe.World.SetPosition(entity, SupplementalSupport.Pos(8.4, 0, 6)),
            tag + "BACK", "return crossing accepted");
        probe.Step(1120);
        HostEntitySnapshot back = probe.Snapshot(entity);
        SupplementalSupport.AssertCells(back, tag + "BACK.CELLS",
            SupplementalSupport.Cell(0, 0), SupplementalSupport.Cell(0, 1),
            SupplementalSupport.Cell(1, 0), SupplementalSupport.Cell(1, 1));
        Suite.True(!back.HasPlan && !back.HasCertificate && !probe.HasAppointment(entity),
            tag + "BACK.CLEAR", "return crossing revokes old proof");
        Suite.Equal(versionBefore + 1, probe.World.PublishedVersion, tag + "BACK.ONEVERSION", "return crossing publishes once");
        Suite.Equal(2L, probe.World.RebuildCount, tag + "BACK.REBUILD2", "second real rebuild reset from current truth");
    }
}
