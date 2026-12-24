using WorldSpatial.V1.Contracts;
using WorldSpatial.V1.Integration.Deadline;

namespace WorldSpatial.V1.Independent.A21Motion;

/// <summary>M04 结果一：预测触边后按实际真跨只写新旧集合差并发布一次。</summary>
internal static class M04CrossingCheck
{
    public static void Run()
    {
        string tag = "M04.CROSS.";
        using ProbeWorld probe = new ProbeWorld(
            new WorldSession(910, 1), "Reference", SupplementalSupport.Options(200, 200, 300, 500));
        EntityHandle entity = probe.Create(1, SupplementalSupport.Pos(7, 0, 4), SupplementalSupport.Box(1));
        probe.World.SetMotion(entity, SupplementalSupport.Plan(5, 0, 0, 1000, 1));
        probe.Step(0);
        Suite.Equal(WriteStatus.Queued, probe.World.SetPosition(entity, SupplementalSupport.Pos(7.3, 0, 4)),
            tag + "POSE", "on-path sample at 60 accepted");
        probe.Step(60);
        HostEntitySnapshot at60 = probe.Snapshot(entity);
        Suite.Near(7.3, at60.X, tag + "POSE.X", "real sample written");
        Suite.Equal(1L, probe.World.PoseOnlySampleCount, tag + "POSE.COUNT", "pose-only counted");
        SupplementalSupport.AssertCells(at60, tag + "POSE.CELLS", SupplementalSupport.Cell(0, 0));
        Suite.Equal(0, probe.BucketMembers(1, 0).Count, tag + "PRE.BUCKET1", "future cell has no member before crossing");
        probe.Step(100);
        HostEntitySnapshot at100 = probe.Snapshot(entity);
        Suite.Equal(100L, at100.Certificate.IssuedTick, tag + "DUE.ISSUED", "due recheck reissued at 100");
        Suite.Equal(140L, at100.Certificate.ExpiresTick, tag + "DUE.EXPIRES", "front edge from 7.3 expires at 140");
        long versionBefore = probe.World.PublishedVersion;
        Suite.Equal(WriteStatus.Queued, probe.World.SetPosition(entity, SupplementalSupport.Pos(7.5, 0, 4)),
            tag + "CROSS", "crossing sample accepted");
        probe.Step(101);
        HostEntitySnapshot crossed = probe.Snapshot(entity);
        Suite.Near(7.5, crossed.X, tag + "CROSS.X", "crossing published real position");
        SupplementalSupport.AssertCells(crossed, tag + "CROSS.CELLS",
            SupplementalSupport.Cell(0, 0), SupplementalSupport.Cell(1, 0));
        Suite.True(!crossed.HasPlan && !crossed.HasCertificate && !probe.HasAppointment(entity),
            tag + "CROSS.CLEAR", "crossing revokes stale plan and window");
        Suite.Equal(versionBefore + 1, probe.World.PublishedVersion, tag + "CROSS.ONEVERSION", "crossing publishes one version");
        Suite.Equal(1L, probe.World.RebuildCount, tag + "CROSS.REBUILD", "one real rebuild");
        Suite.True(probe.BucketMembers(0, 0).Contains(entity), tag + "BUCKET0", "old cell keeps entity");
        Suite.True(probe.BucketMembers(1, 0).Contains(entity), tag + "BUCKET1", "new cell gains entity");
        Suite.Equal(1L, probe.World.PoseOnlySampleCount, tag + "POSECOUNT", "crossing sample is not pose-only");
    }
}
