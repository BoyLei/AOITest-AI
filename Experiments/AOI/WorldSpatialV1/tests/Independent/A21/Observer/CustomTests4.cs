using System;
using WorldSpatial.V1.Contracts;
using WorldSpatial.V1.Integration.Deadline;
using WorldSpatial.V1.Integration.PublicFacade;

namespace Independent.A21.Observer;

/// <summary>回调隔离、借用、重入下一Tick测试。</summary>
internal static partial class CustomTests
{
    private static void CallbackIsolationAndReentry()
    {
        using PublicAoiWorld world = CreateWorld(74);
        ObserverHandle observer = world.RegisterObserver(new ViewSpec(Oracle.ViewRectCell(0, 0), Oracle.ViewRectCell(0, 1)));
        Check.True(observer != default, "E06.register");
        bool thrown = false;
        world.Changed += (handle, version, changes) =>
        {
            if (!thrown)
            {
                thrown = true;
                throw new InvalidOperationException("boom-observer");
            }
        };
        bool leaseInside = false;
        bool observerMatched = false;
        long versionInside = 0;
        Zone zoneInside = Zone.NotFound;
        string firstChange = "";
        string secondChange = "";
        WriteStatus queued = WriteStatus.InvalidInput;
        TickStatus nestedTick = TickStatus.Unchanged;
        long versionAfterQueue = 0;
        Zone zoneAfterQueue = Zone.NotFound;
        int calls = 0;
        world.Changed += (handle, version, changes) =>
        {
            calls++;
            observerMatched = handle == observer;
            leaseInside = world.Diagnostics.ActiveCallbackLeaseCount > 0;
            versionInside = world.PublishedVersion;
            string text = changes[0].Old.ToString() + ">" + changes[0].New.ToString();
            if (calls == 1)
            {
                firstChange = text;
                zoneInside = world.GetState(observer, changes[0].Entity);
                queued = world.SetPosition(changes[0].Entity, new Position(12, 0, 4));
                nestedTick = world.Tick(2);
                versionAfterQueue = world.PublishedVersion;
                zoneAfterQueue = world.GetState(observer, changes[0].Entity);
            }
            else
            {
                secondChange = text;
            }
        };
        Check.Equal(world.Tick(0), TickStatus.Published, "baseline.register");
        EntityHandle entity = world.Create(701, new Position(4, 0, 4), Box(1, 1, 1));
        Check.True(entity != default, "E06.create");
        Check.Equal(calls, 0, "E06.beforeFirstPublish");
        Check.Equal(world.Tick(1), TickStatus.Published, "publish.1");
        Check.Equal(calls, 1, "E06.firstBatch.calls");
        Check.True(observerMatched, "E06.firstBatch.observer");
        Check.Equal(firstChange, "Hidden>Visible", "E06.firstBatch.change");
        Check.Equal(versionInside, world.PublishedVersion, "E06.firstBatch.version");
        Check.Equal(world.CallbackFailures.Count, 1, "E06.exception.count");
        CallbackFailure failure = world.CallbackFailures[0];
        Check.Equal(failure.Version, versionInside, "E06.exception.version");
        Check.True(failure.Message.Contains("boom-observer"), "E06.exception.message");
        Check.True(leaseInside, "O04.lease.activeInsideCallback");
        Check.Equal(world.Diagnostics.ActiveCallbackLeaseCount, 0, "O04.lease.releasedAfterCallback");
        Check.Equal(zoneInside, Zone.Visible, "E06.callbackReadsCommittedZone");
        Check.Equal(queued, WriteStatus.Queued, "E06.reentry.queued");
        Check.Equal(nestedTick, TickStatus.Reentrant, "E06.reentry.nestedTick");
        Check.Equal(versionAfterQueue, versionInside, "E06.reentry.noImmediateVersion");
        Check.Equal(zoneAfterQueue, Zone.Visible, "E06.reentry.noImmediateState");
        Check.Equal(world.Diagnostics.QueuedWriteCount, 1, "E06.reentry.pendingWrite");
        long versionBeforeTick = world.PublishedVersion;
        TickStatus advanced = world.Tick(2);
        Check.Equal(advanced, TickStatus.Published, "E06.nextTick.published");
        Check.True(world.PublishedVersion > versionBeforeTick, "E06.nextTick.version");
        Check.Equal(calls, 2, "E06.nextTick.secondBatch");
        Check.Equal(secondChange, "Visible>Hidden", "E06.nextTick.change");
        Check.Equal(world.CallbackFailures.Count, 1, "E06.exception.isolated");
        Check.Equal(world.Diagnostics.ActiveCallbackLeaseCount, 0, "O04.lease.releasedAfterSecond");
        Check.Equal(world.GetState(observer, entity), Zone.Hidden, "E06.nextTick.zone");
        Check.True(world.TryGetPublishedEntity(entity, out HostEntitySnapshot snapshot) && Math.Abs(snapshot.X - 12.0) < 1e-9, "E06.nextTick.position");
    }
}
