using System;
using System.Collections.Generic;
using WorldSpatial.V1.Contracts;
using WorldSpatial.V1.Integration.PublicFacade;

namespace Independent.A21.Observer;

/// <summary>E05/O04 批量容量不足原子与无效观察者测试。</summary>
internal static partial class CustomTests
{
    private static void BulkCapacityAndInvalidObserver()
    {
        using PublicAoiWorld world = CreateWorld(76);
        ObserverHandle observer = world.RegisterObserver(new ViewSpec(SpanRect(0, 1), Oracle.ViewRectCell(2, 0)));
        EntityHandle e1 = world.Create(801, new Position(4, 0, 4), Box(1, 1, 1));
        EntityHandle e2 = world.Create(802, new Position(12, 0, 4), Box(1, 1, 1));
        Check.True(e1 != default && e2 != default, "O04.capacity.create");
        Check.Equal(world.Tick(0), TickStatus.Published, "publish.0");
        EntityHandle sentinel = new EntityHandle(new WorldSession(999, 1), 9, 9);
        ReadCount empty = world.GetVisible(observer, Span<EntityHandle>.Empty);
        Check.Equal(empty.Status, ReadStatus.InsufficientCapacity, "O04.capacity.emptyStatus");
        Check.Equal(empty.Required, 2, "O04.capacity.emptyRequired");
        Check.Equal(empty.Written, 0, "O04.capacity.emptyWritten");
        EntityHandle[] one = new[] { sentinel };
        ReadCount small = world.GetVisible(observer, one);
        Check.Equal(small.Status, ReadStatus.InsufficientCapacity, "O04.capacity.smallStatus");
        Check.Equal(small.Required, 2, "O04.capacity.smallRequired");
        Check.Equal(small.Written, 0, "O04.capacity.smallWritten");
        Check.Equal(one[0], sentinel, "O04.capacity.smallBufferUnchanged");
        Check.Equal(small.Version, world.PublishedVersion, "O04.capacity.smallVersion");
        EntityHandle[] two = new EntityHandle[2];
        ReadCount fit = world.GetVisible(observer, two);
        Check.Equal(fit.Status, ReadStatus.Complete, "O04.capacity.fitStatus");
        Check.Equal(fit.Required, 2, "O04.capacity.fitRequired");
        Check.Equal(fit.Written, 2, "O04.capacity.fitWritten");
        Check.True(new HashSet<EntityHandle>(two).SetEquals(new[] { e1, e2 }), "O04.capacity.fitSet");
        ReadCount preloadEmpty = world.GetPreload(observer, Span<EntityHandle>.Empty);
        Check.Equal(preloadEmpty.Status, ReadStatus.Complete, "O04.capacity.preloadEmptyStatus");
        Check.Equal(preloadEmpty.Required, 0, "O04.capacity.preloadEmptyRequired");
        Check.Equal(preloadEmpty.Written, 0, "O04.capacity.preloadEmptyWritten");
        ReadCount invalid = world.GetVisible(default, two);
        Check.Equal(invalid.Status, ReadStatus.InvalidObserver, "O04.invalid.defaultStatus");
        Check.Equal(invalid.Required, 0, "O04.invalid.defaultRequired");
        Check.Equal(invalid.Written, 0, "O04.invalid.defaultWritten");
        Check.Equal(invalid.Version, world.PublishedVersion, "O04.invalid.defaultVersion");
        Check.Equal(world.RemoveObserver(observer), WriteStatus.Queued, "O04.remove.status");
        Check.Equal(world.GetState(observer, e1), Zone.Visible, "O04.remove.beforePublish");
        Check.Equal(world.Tick(1), TickStatus.Published, "publish.1");
        ReadCount stale = world.GetVisible(observer, two);
        Check.Equal(stale.Status, ReadStatus.InvalidObserver, "O04.invalid.staleStatus");
        Check.Equal(stale.Required, 0, "O04.invalid.staleRequired");
        Check.Equal(stale.Written, 0, "O04.invalid.staleWritten");
        Check.Equal(world.GetState(observer, e1), Zone.NotFound, "O04.invalid.staleState");
    }
}
