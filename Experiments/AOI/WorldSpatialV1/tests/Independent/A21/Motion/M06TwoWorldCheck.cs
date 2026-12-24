using WorldSpatial.V1.Contracts;
using WorldSpatial.V1.Integration.Deadline;

namespace WorldSpatial.V1.Independent.A21Motion;

/// <summary>M06 补充场景：双世界同脚本隔离，同输入的状态与期限一致且写入互不串扰。</summary>
internal static class M06TwoWorldCheck
{
    public static void Run()
    {
        DeadlineHostOptions options = SupplementalSupport.Options(1000, 1000, 1000, 1000);
        using ProbeWorld first = new ProbeWorld(new WorldSession(941, 1), "Reference", options);
        using ProbeWorld second = new ProbeWorld(new WorldSession(941, 2), "Reference", options);
        EntityHandle firstEntity = first.Create(1, SupplementalSupport.Pos(1, 0, 0), SupplementalSupport.Box(1));
        EntityHandle secondEntity = second.Create(1, SupplementalSupport.Pos(1, 0, 0), SupplementalSupport.Box(1));
        first.World.SetMotion(firstEntity, SupplementalSupport.Plan(5, 0, 0, 1000, 1));
        second.World.SetMotion(secondEntity, SupplementalSupport.Plan(5, 0, 0, 1000, 1));
        first.Step(0);
        second.Step(0);
        first.World.SetPosition(firstEntity, SupplementalSupport.Pos(1.5, 0, 0));
        second.World.SetPosition(secondEntity, SupplementalSupport.Pos(1.5, 0, 0));
        first.Step(100);
        second.Step(100);
        Suite.Near(first.Snapshot(firstEntity).X, second.Snapshot(secondEntity).X, "M06.TWOWORLD.POS", "same script same position");
        Suite.Equal(first.Snapshot(firstEntity).Certificate.ExpiresTick, second.Snapshot(secondEntity).Certificate.ExpiresTick,
            "M06.TWOWORLD.CERT", "same script same certificate");
        Suite.Equal(first.World.PublishedVersion, second.World.PublishedVersion, "M06.TWOWORLD.VERSION", "same script same version");
        long secondVersion = second.World.PublishedVersion;
        first.Create(2, SupplementalSupport.Pos(40, 0, 40), SupplementalSupport.Box(1));
        first.Step(101);
        Suite.Equal(secondVersion, second.World.PublishedVersion, "M06.TWOWORLD.ISOLATED", "write in first world does not touch second");
        Suite.True(first.World.PublishedVersion > secondVersion, "M06.TWOWORLD.LOCAL", "version advanced only in owning world");
    }
}
