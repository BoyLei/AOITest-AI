using System;
using System.Collections.Generic;
using System.Reflection;
using WorldSpatial.V1.Contracts;
using WorldSpatial.V1.Deadline;
using WorldSpatial.V1.Integration.Deadline;
using WorldSpatial.V1.Integration.PublicFacade;
using WorldSpatial.V1.MovementInput;

/// <summary>从真实安装写钩子验证晚故障回滚，再按相同时刻重提。</summary>
internal static class LateCase
{
    private const BindingFlags Flags = BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public;
    /// <summary>只从第二个实际安装写入点抛出的故障。</summary>
    private sealed class InstallFault : Exception
    {
    }

    private static T Field<T>(object owner, string name) where T : class =>
        owner.GetType().GetField(name, Flags)?.GetValue(owner) as T ?? throw new MissingFieldException(name);

    private static void Check(bool ok, string step)
    {
        if (!ok)
        {
            throw new InvalidOperationException("POS01 late " + step);
        }
    }

    public static void Run()
    {
        using var world = new PublicAoiWorld(new WorldSession(9711, 1), DeadlineProviderKind.FishMMO,
            new DeadlineHostOptions { Capacity = 16, CellWidth = 8, SafetyMargin = 0.25 });
        var rect = new ViewRect(0, 0, 7.999, 7.999);
        var observer = world.RegisterObserver(new ViewSpec(rect, rect));
        var box = new ShapeConfig(ShapeKind.Box, default, new Position(1, 1, 1), 0, 0);
        var a = world.Create(711, new Position(3, 0, 4), box);
        var b = world.Create(712, new Position(5, 0, 4), box);
        Check(a != default && b != default && a != b && observer != default &&
            world.Tick(0) == TickStatus.Published && world.NowTick == 0 &&
            world.GetState(observer, a) == Zone.Visible && world.GetState(observer, b) == Zone.Visible, "seed");
        long version = world.PublishedVersion;
        var host = Field<DeadlineAoiHost>(world, "host");
        var movement = Field<MovementInputStore>(host, "movement");
        var installed = Field<Dictionary<EntityHandle, EntitySnapshot>>(movement, "publishedStates");
        var hook = movement.GetType().GetProperty("AfterSnapshotInstallWrite", Flags)
            ?? throw new MissingMemberException("AfterSnapshotInstallWrite requires C2_ATOMIC_TEST");
        Check(hook.PropertyType == typeof(Action<EntityHandle>) && hook.GetValue(movement) == null, "hook");
        EntitySnapshot oldA = installed[a], oldB = installed[b];
        var plan = new MotionPlan(new Position(1, 0, 0), 190, 1, MotionTrust.GuaranteedLinear);
        var nextA = oldA with { Position = new Position(20, 0, 4), PoseVersion = oldA.PoseVersion + 2,
            HasMotionPlan = true, MotionPlan = plan };
        var nextB = oldB with { Position = new Position(6, 0, 4), PoseVersion = oldB.PoseVersion + 1 };
        void Enqueue()
        {
            Check(world.SetPosition(a, new Position(12, 0, 4)) == WriteStatus.Queued &&
                world.SetPosition(a, nextA.Position) == WriteStatus.Queued &&
                world.SetMotion(a, plan) == WriteStatus.Queued &&
                world.SetPosition(b, nextB.Position) == WriteStatus.Queued &&
                world.PendingStagedCount == 4, "queue");
        }

        int notices = 0, writes = 0, oldReads = 0, mask = 0;
        bool correctNotice = false;
        world.Changed += (who, v, changes) =>
        {
            notices++;
            correctNotice = who == observer && v == version + 1 && changes.Length == 1 &&
                changes[0] == new ZoneChange(a, Zone.Visible, Zone.Hidden);
        };
        Enqueue();
        hook.SetValue(movement, (Action<EntityHandle>)(h =>
        {
            writes++;
            int bit = h == a ? 1 : h == b ? 2 : 0;
            Check(bit != 0 && (mask & bit) == 0, "unexpected install");
            mask |= bit;
            // 物理安装已发生，公开读取必须仍然得到旧值。
            Check(installed[h] == (h == a ? nextA : nextB) && movement.TryGetLatest(h, out var current)
                && current == installed[h], "installed candidate");
            Check(movement.TryGetPublished(h, out var published) && published == (h == a ? oldA : oldB)
                && notices == 0, "old read");
            oldReads++;
            if (mask == 3)
            {
                throw new InstallFault();
            }
        }));
        bool failed = false;
        try
        {
            world.Tick(10);
        }
        catch (InstallFault)
        {
            failed = true;
        }
        finally
        {
            hook.SetValue(movement, null);
        }

        Check(failed && writes == 2 && oldReads == 2 && mask == 3, "missed fault");
        Check(world.NowTick == 0 && world.PublishedVersion == version && world.PendingStagedCount == 0 &&
            notices == 0 && installed[a] == oldA && installed[b] == oldB &&
            movement.TryGetLatest(a, out var restoredA) && restoredA == oldA &&
            movement.TryGetLatest(b, out var restoredB) && restoredB == oldB &&
            !world.TryGetAppointment(a, out _) && !world.TryGetCertificate(a, out _) &&
            world.GetState(observer, a) == Zone.Visible && world.GetState(observer, b) == Zone.Visible, "rollback");
        Console.WriteLine($"POS01_LATE writes={writes} oldReads={oldReads} tick={world.NowTick} version={world.PublishedVersion} pending={world.PendingStagedCount} notices={notices}");
        Enqueue();
        Check(world.Tick(10) == TickStatus.Published && world.NowTick == 10 && world.PublishedVersion == version + 1 &&
            world.PendingStagedCount == 0 && installed[a] == nextA && installed[b] == nextB &&
            world.GetState(observer, a) == Zone.Hidden && world.GetState(observer, b) == Zone.Visible &&
            notices == 1 && correctNotice && world.CallbackFailures.Count == 0, "retry");
        Console.WriteLine($"POS01_RETRY tick={world.NowTick} version={world.PublishedVersion} poseA={installed[a].PoseVersion} poseB={installed[b].PoseVersion} plan={installed[a].MotionPlan.Revision} pending={world.PendingStagedCount} notices={notices}");
    }
}
