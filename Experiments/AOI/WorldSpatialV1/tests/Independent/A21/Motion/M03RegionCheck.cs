using WorldSpatial.V1.Contracts;
using WorldSpatial.V1.Integration.Deadline;

namespace WorldSpatial.V1.Independent.A21Motion;

/// <summary>M03/M06 补充场景：区域期限取最严格者，支持 200/300/500 配置与更早区域上限。</summary>
internal static class M03RegionCheck
{
    public static void Run()
    {
        AssertRegion(908, 200, 200, 300, 500, "M06.REGION.200");
        AssertRegion(909, 300, 300, 300, 500, "M06.REGION.300");
        AssertRegion(910, 500, 500, 500, 500, "M06.REGION.500");
        AssertEarliestRegion();
    }

    private static void AssertRegion(int worldId, long expected, long visible, long preload, long external, string tag)
    {
        using ProbeWorld probe = new ProbeWorld(
            new WorldSession(worldId, 1), "Reference", SupplementalSupport.Options(1000, visible, preload, external));
        ObserverHandle observer = probe.World.RegisterObserver(ObserverView());
        Suite.True(observer != default(ObserverHandle), tag + ".OBSERVER", "observer registered");
        EntityHandle visibleEntity = probe.Create(1, SupplementalSupport.Pos(4, 0, 4), SupplementalSupport.Box(1));
        EntityHandle preloadEntity = probe.Create(2, SupplementalSupport.Pos(12, 0, 4), SupplementalSupport.Box(1));
        EntityHandle externalEntity = probe.Create(3, SupplementalSupport.Pos(20, 0, 4), SupplementalSupport.Box(1));
        probe.World.SetMotion(visibleEntity, SupplementalSupport.Plan(1, 0, 0, 4000, 1));
        probe.World.SetMotion(preloadEntity, SupplementalSupport.Plan(1, 0, 0, 4000, 1));
        probe.World.SetMotion(externalEntity, SupplementalSupport.Plan(1, 0, 0, 4000, 1));
        probe.Step(0);
        Suite.Equal(Zone.Visible, probe.World.GetState(observer, visibleEntity), tag + ".ZONE.V", "visible zone");
        Suite.Equal(Zone.Preload, probe.World.GetState(observer, preloadEntity), tag + ".ZONE.P", "preload zone");
        Suite.Equal(Zone.Hidden, probe.World.GetState(observer, externalEntity), tag + ".ZONE.X", "external zone");
        Suite.Equal(expected, probe.Snapshot(visibleEntity).Certificate.ExpiresTick, tag + ".V", "strictest region upper bound");
        Suite.Equal(expected, probe.Snapshot(preloadEntity).Certificate.ExpiresTick, tag + ".P", "strictest region also caps preload");
        Suite.Equal(expected, probe.Snapshot(externalEntity).Certificate.ExpiresTick, tag + ".X", "strictest region also caps external");
    }

    private static ViewSpec ObserverView()
    {
        return new ViewSpec(new ViewRect(0, 0, 7.999, 7.999), new ViewRect(8, 0, 15.999, 7.999));
    }

    private static void AssertEarliestRegion()
    {
        using ProbeWorld probe = new ProbeWorld(
            new WorldSession(911, 1), "Reference", SupplementalSupport.Options(1000, 100, 300, 500));
        ObserverHandle observer = probe.World.RegisterObserver(ObserverView());
        EntityHandle entity = probe.Create(4, SupplementalSupport.Pos(4, 0, 4), SupplementalSupport.Box(1));
        probe.World.SetMotion(entity, SupplementalSupport.Plan(1, 0, 0, 4000, 1));
        probe.Step(0);
        Suite.Equal(Zone.Visible, probe.World.GetState(observer, entity), "M06.EARLY.ZONE", "visible zone");
        HostEntitySnapshot snapshot = probe.Snapshot(entity);
        Suite.Equal(100L, snapshot.Certificate.ExpiresTick, "M06.EARLY.EXPIRES", "earlier region 100 caps plan 4000 and world 1000");
        Suite.Equal(100L, snapshot.Certificate.EffectiveHorizonTicks, "M06.EARLY.HORIZON", "earlier region horizon 100");
        Suite.Equal(100L, probe.Appointment(entity).DueTick, "M06.EARLY.APPT", "ticket 100");
    }
}
