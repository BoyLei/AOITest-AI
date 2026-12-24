using System;
using WorldSpatial.V1.Contracts;
using WorldSpatial.V1.Integration.Deadline;
using WorldSpatial.V1.Integration.PublicFacade;

namespace Independent.A21.Observer;

/// <summary>回调内Abort不回拨已提交状态测试。</summary>
internal static partial class CustomTests
{
    private static void AbortInsideCallback()
    {
        using PublicAoiWorld world = CreateWorld(75);
        ObserverHandle observer = world.RegisterObserver(new ViewSpec(Oracle.ViewRectCell(0, 0), Oracle.ViewRectCell(0, 1)));
        int calls = 0;
        bool queuedCleared = false;
        long versionInside = 0;
        Zone zoneInside = Zone.NotFound;
        world.Changed += (handle, version, changes) =>
        {
            calls++;
            world.SetPosition(changes[0].Entity, new Position(12, 0, 4));
            world.AbortPending();
            queuedCleared = world.Diagnostics.QueuedWriteCount == 0;
            versionInside = world.PublishedVersion;
            zoneInside = world.GetState(observer, changes[0].Entity);
        };
        Check.Equal(world.Tick(0), TickStatus.Published, "baseline.register");
        EntityHandle entity = world.Create(702, new Position(4, 0, 4), Box(1, 1, 1));
        Check.True(entity != default, "E06.abort.create");
        Check.Equal(calls, 0, "E06.beforeFirstPublish");
        Check.Equal(world.Tick(1), TickStatus.Published, "publish.1");
        Check.Equal(calls, 1, "E06.abort.calls");
        Check.True(queuedCleared, "E06.abort.queuedCleared");
        Check.Equal(versionInside, world.PublishedVersion, "E06.abort.committedVersionIntact");
        Check.Equal(zoneInside, Zone.Visible, "E06.abort.committedStateIntact");
        long version = world.PublishedVersion;
        TickStatus tick = world.Tick(2);
        Check.Equal(tick, TickStatus.Unchanged, "E06.abort.nextTickUnchanged");
        Check.Equal(world.PublishedVersion, version, "E06.abort.noPublish");
        Check.Equal(calls, 1, "E06.abort.noSecondBatch");
        Check.Equal(world.GetState(observer, entity), Zone.Visible, "E06.abort.zoneAfter");
        Check.True(world.TryGetPublishedEntity(entity, out HostEntitySnapshot snapshot) && Math.Abs(snapshot.X - 4.0) < 1e-9, "E06.abort.positionKept");
    }
}
