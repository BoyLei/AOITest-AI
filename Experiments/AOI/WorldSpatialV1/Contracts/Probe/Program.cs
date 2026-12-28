using System;
using WorldSpatial.V1.Contracts;
using WorldSpatial.V1.Ports;

namespace WorldSpatial.V1.ContractProbe;

/// <summary>实现方合同冒烟，不是产品或独立验收；每项输出非空的可复述结果。</summary>
internal static class Program
{
    private static int count;
    private static void Check(string id, bool correct)
    {
        count++;
        if (!correct)
        {
            throw new InvalidOperationException(id);
        }
        Console.WriteLine($"OK {count:D2} {id}");
    }

    public static int Main()
    {
        ScriptWorld world = new(new WorldSession(7, 11));
        IAoiWorld api = world;
        ScriptWorld second = new(new WorldSession(8, 11));
        ShapeConfig box = new(ShapeKind.Box, default, new Position(1, 1, 1), 0, 0);
        ViewSpec view = new(new ViewRect(0, 0, 2, 2), new ViewRect(-2, -2, 4, 4));
        ObserverHandle o = api.RegisterObserver(view);
        EntityHandle e = api.Create(42, new Position(6, 0, 0), box);
        Check("staged read sees no identity", !api.TryFindById(42, out _) && api.GetState(o, e) == Zone.NotFound);
        Check("first tick 0; committed live Hidden", api.Tick(0) == TickStatus.Published && api.GetState(o, e) == Zone.Hidden);
        Check("lookup uses committed scope", api.TryFindById(42, out EntityHandle looked) && looked == e && !api.TryFindById(43, out _));
        EntityHandle cross = second.Create(42, default, box);
        second.Tick(0);
        Check("same ID and local pair, wrong world rejected", cross.Slot == e.Slot && cross.Generation == e.Generation && api.SetPosition(cross, default) == WriteStatus.InvalidHandle);
        ScriptWorld resumed = new(new WorldSession(7, 12));
        EntityHandle nextSession = resumed.Create(42, default, box);
        Check("same world new session foreign pair rejected", api.SetPosition(nextSession, default) == WriteStatus.InvalidHandle);
        Check("full identity pair, not sum", new EntityHandle(world.Owner, 7, 3) != new EntityHandle(world.Owner, 8, 2));
        Check("invalid input rejects staged mutation", api.SetPosition(e, new Position(double.NaN, 0, 0)) == WriteStatus.InvalidInput);
        world.ArmExampleDue(8);
        Check("tick 8 delivers once", api.Tick(8) == TickStatus.Unchanged && world.ExampleDeliveries == 1);
        Check("duplicate and rollback not redelivered", api.Tick(8) == TickStatus.Unchanged && api.Tick(7) == TickStatus.Backwards && world.ExampleDeliveries == 1);
        ZoneChange[] retained = Array.Empty<ZoneChange>();
        int callbacks = 0;
        api.Changed += (obs, version, changes) =>
        {
            callbacks++;
            Check("callback reads committed state/version", api.GetState(obs, changes[0].Entity) == changes[0].New && version == api.PublishedVersion && changes.Length == 1);
            if (callbacks == 1)
            {
                retained = changes.ToArray();
                Check("callback write deferred; tick reentrancy rejected", api.SetPosition(e, new Position(3, 1, 0)) == WriteStatus.Queued && api.Tick(10) == TickStatus.Reentrant && api.GetState(o, e) == Zone.Visible);
            }
        };
        api.SetPosition(e, new Position(1, 8, 1));
        Check("precommit state and duplicate tick unchanged", api.Tick(8) == TickStatus.Unchanged && api.GetState(o, e) == Zone.Hidden);
        api.Tick(9);
        Check("visible only after tick; callback fired", callbacks == 1 && api.GetState(o, e) == Zone.Visible);
        ReadCount shortage = api.GetVisible(o, Span<EntityHandle>.Empty);
        Check("no partial buffer; capacity reported", shortage.Status == ReadStatus.InsufficientCapacity && shortage.Required == 1 && shortage.Written == 0);
        EntityHandle sentinel = new(world.Owner, 99, 3);
        EntityHandle[] output = { sentinel, sentinel };
        Check("valid prefix; untouched tail", api.GetVisible(o, output).Written == 1 && output[0] == e && output[1] == sentinel);
        api.Tick(10);
        Check("next tick applies callback write; original copy persists", callbacks == 2 && api.GetState(o, e) == Zone.Preload && retained[0].New == Zone.Visible && api.GetPreload(o, output).Written == 1);
        api.Remove(e);
        api.AbortPending();
        Check("abort preserves published world", api.Tick(11) == TickStatus.Unchanged && api.TryFindById(42, out looked) && looked == e);
        api.Remove(e);
        api.Tick(12);
        Check("remove publishes NotFound", !api.TryFindById(42, out _) && api.GetState(o, e) == Zone.NotFound);
        EntityHandle aborted = api.Create(42, default, box);
        api.AbortPending();
        EntityHandle respawn = api.Create(42, new Position(6, 3, 0), box);
        api.Tick(13);
        Check("aborted/previous generations cannot affect respawn", e.Slot == respawn.Slot && e.Generation != respawn.Generation && aborted != respawn && api.SetPosition(aborted, default) == WriteStatus.InvalidHandle && api.Remove(e) == WriteStatus.InvalidHandle && api.TryFindById(42, out looked) && looked == respawn);
        Check("negative floor and exact boundaries", WorldConventions.PointCell(-0.01, 8) == -1 && WorldConventions.PointCell(0, 8) == 0 && WorldConventions.PointCell(8, 8) == 1);
        Check("negative subnormal is still left of zero", WorldConventions.PointCell(-double.Epsilon, 8) == -1);
        Check("instant speed is not a guarantee", new MotionPlan(default, 200, 1).Trust == MotionTrust.InstantaneousOnly && new MotionPlan(default, 200, 1, MotionTrust.GuaranteedLinear).Trust == MotionTrust.GuaranteedLinear);
        RealPose p = new(e, default, Rotation.Identity, 1, 1);
        Check("orientation participates in pose identity", p != p with { Orientation = new Rotation(0, Math.Sqrt(0.5), 0, Math.Sqrt(0.5)), PoseVersion = 2 });
        Check("closed body and point have different cell coverage", WorldConventions.ClosedAxisCells(-8, 0, 8) == (-1, 0) && WorldConventions.ClosedAxisCells(-8, -8, 8) == (-1, -1));
        Check("conservative due rounding", WorldConventions.LastSafeTick(799, 100) == 7 && WorldConventions.LastSafeTick(800, 100) == 8 && WorldConventions.LastSafeTick(801, 100) == 8);
        Console.WriteLine($"PASS A00 AUTHOR CONTRACT_ONLY assertions={count} product=false");
        return 0;
    }
}
