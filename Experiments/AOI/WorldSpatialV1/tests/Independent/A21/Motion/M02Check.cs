using WorldSpatial.V1.Contracts;
using WorldSpatial.V1.Integration.Deadline;

namespace WorldSpatial.V1.Independent.A21Motion;

/// <summary>M02 补充场景：窗口内普通移动不重查空间，反向运动仍可继续且不误迁桶。</summary>
internal static class M02Check
{
    public static void Run()
    {
        string tag = "M02.WINDOW.";
        DeadlineHostOptions options = SupplementalSupport.Options(200, 200, 300, 500);
        using ProbeWorld probe = new ProbeWorld(new WorldSession(902, 1), "Reference", options);
        EntityHandle entity = probe.Create(1, SupplementalSupport.Pos(4, 0, 4), SupplementalSupport.Box(1));
        probe.World.SetMotion(entity, SupplementalSupport.Plan(1, 0, 0, 1000, 1));
        probe.Step(0);
        long version0 = probe.World.PublishedVersion;
        long predictions0 = probe.World.BoundaryPredictionCount;
        long issued0 = probe.World.IssuedCertificateCount;
        long due0 = probe.Appointment(entity).DueTick;
        for (int frame = 1; frame <= 12; frame++)
        {
            long tick = frame * 16;
            Suite.Equal(WriteStatus.Queued, probe.World.SetPosition(entity, SupplementalSupport.Pos(4.0 + tick / 1000.0, 0, 4)),
                tag + "SAMPLE" + tick, "move sample accepted");
            probe.Step(tick);
            HostEntitySnapshot snapshot = probe.Snapshot(entity);
            Suite.Equal((long)frame, probe.World.PoseOnlySampleCount, tag + "COUNT" + frame, "pose-only count grows");
            Suite.Equal(version0 + frame, probe.World.PublishedVersion, tag + "VERSION" + frame, "one pose version per sample tick");
            Suite.Equal(0L, probe.World.RebuildCount, tag + "REBUILD" + frame, "window performs no rebuild");
            Suite.Equal(predictions0, probe.World.BoundaryPredictionCount, tag + "PRED" + frame, "window performs no prediction");
            Suite.Equal(issued0, probe.World.IssuedCertificateCount, tag + "ISSUED" + frame, "window issues no certificate");
            Suite.Equal(0L, snapshot.Certificate.IssuedTick, tag + "CERT" + frame, "certificate retained");
            Suite.Equal(200L, snapshot.Certificate.ExpiresTick, tag + "CERT.EXP" + frame, "certificate expiry retained");
            SupplementalSupport.AssertCells(snapshot, tag + "CELLS" + frame, SupplementalSupport.Cell(0, 0));
        }

        Suite.Equal(due0, probe.Appointment(entity).DueTick, tag + "DUE", "ticket due unchanged in window");
        Suite.Near(4.192, probe.Snapshot(entity).X, tag + "POS192", "twelve frame pose written");
        probe.Step(200);
        Suite.Equal(1L, probe.World.ProcessedDueCount, tag + "DUE200", "due processed at 200");
        HostEntitySnapshot atDue = probe.Snapshot(entity);
        Suite.Equal(200L, atDue.Certificate.IssuedTick, tag + "DUE200.ISSUED", "reissued at 200");
        Suite.Equal(400L, atDue.Certificate.ExpiresTick, tag + "DUE200.EXPIRES", "reissued to 400");
        Suite.Equal(400L, probe.Appointment(entity).DueTick, tag + "DUE200.APPT", "ticket rearmed 400");
        probe.World.SetPosition(entity, SupplementalSupport.Pos(4.202, 0, 4));
        probe.Step(210);
        Suite.Equal(13L, probe.World.PoseOnlySampleCount, tag + "SAMPLE210", "post-due on-path sample stays pose-only");
        probe.World.SetPosition(entity, SupplementalSupport.Pos(4.242, 0, 4));
        Suite.Equal(WriteStatus.Queued, probe.World.SetMotion(entity, SupplementalSupport.Plan(-1, 0, 0, 1000, 2)),
            tag + "REVERSE", "reverse plan accepted");
        probe.Step(250);
        Suite.Equal(14L, probe.World.PoseOnlySampleCount, tag + "SAMPLE250", "sample before reverse accepted");
        HostEntitySnapshot reverse = probe.Snapshot(entity);
        Suite.Equal(2L, reverse.Plan.Revision, tag + "REVERSE.REV", "reverse revision 2");
        Suite.Equal(250L, reverse.Certificate.IssuedTick, tag + "REVERSE.ISSUED", "reverse certificate issued 250");
        Suite.Equal(450L, reverse.Certificate.ExpiresTick, tag + "REVERSE.EXPIRES", "reverse region limit 450");
        Suite.Equal(450L, probe.Appointment(entity).DueTick, tag + "REVERSE.APPT", "reverse ticket 450");
        Suite.Equal(version0 + 15, probe.World.PublishedVersion, tag + "REVERSE.VERSION", "pose and reverse publish once");
        probe.World.SetPosition(entity, SupplementalSupport.Pos(4.192, 0, 4));
        probe.Step(300);
        HostEntitySnapshot after = probe.Snapshot(entity);
        Suite.Near(4.192, after.X, tag + "REVERSE.SAMPLE", "reverse sample on new path");
        Suite.Equal(15L, probe.World.PoseOnlySampleCount, tag + "REVERSE.COUNT", "reverse sample pose-only");
        Suite.Equal(version0 + 16, probe.World.PublishedVersion, tag + "REVERSE.SAMECELL", "new pose publishes with unchanged cells");
        Suite.Equal(0L, probe.World.RebuildCount, tag + "REVERSE.REBUILD", "reverse triggers no rebuild");
        SupplementalSupport.AssertCells(after, tag + "REVERSE.CELLS", SupplementalSupport.Cell(0, 0));
    }
}
