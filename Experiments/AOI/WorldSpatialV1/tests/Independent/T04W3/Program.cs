using System;
using System.Collections.Generic;
using System.Reflection;
using WorldSpatial.V1.Contracts;
using WorldSpatial.V1.Deadline;
using WorldSpatial.V1.Integration.Deadline;
using WorldSpatial.V1.Integration.PublicFacade;
using WorldSpatial.V1.MovementInput;

namespace WorldSpatial.T04.W3;

/// <summary>独立核对封闭采样的空提交边界、真实直调以及外层失败恢复。仅测试程序集观察私有维护容器。</summary>
internal static class Program
{
    private const BindingFlags Instance = BindingFlags.NonPublic | BindingFlags.Instance;
    private static readonly Position start = new(3, 0, 4);
    private static readonly Position far = new(20, 0, 4);
    private static readonly ShapeConfig box = new(ShapeKind.Box, default, new Position(1, 1, 1), 0, 0);
    private static readonly MotionPlan plan = new(new Position(0.5, 0, 0), 2000, 1, MotionTrust.GuaranteedLinear);

    private static void Main(string[] args)
    {
        if (args.Length != 2 || args[0] is not ("r7" or "w3") || args[1] is not ("release" or "atomic"))
        {
            throw new ArgumentException("Expected (r7|w3) (release|atomic)");
        }
        CheckStore(args[0] == "w3");
        CheckDirectHost();
        CheckWorld(args[1] == "atomic");
        Console.WriteLine($"T04W3 PASS {args[0]} {args[1]}");
    }

    private static void Require(bool ok, string name)
    {
        if (!ok)
        {
            throw new InvalidOperationException(name);
        }
    }

    private static T Field<T>(object target, string name) =>
        (T)(target.GetType().GetField(name, Instance)?.GetValue(target) ?? throw new MissingFieldException(name));

    // .NET 10 的 List.Clear 即使空表也会让已有枚举器失效。仅用作路径见证，业务断言单独检查。
    private static bool ListChanged(List<PendingMaintenance>.Enumerator probe)
    {
        try
        {
            probe.MoveNext();
            return false;
        }
        catch (InvalidOperationException)
        {
            return true;
        }
    }

    /// <summary>在同一真实工作集依次覆盖冷列表、冷索引、无工作快照、非空、空表拒绝与多写回滚。</summary>
    private static void CheckStore(bool skipEmpty)
    {
        var store = new MovementInputStore(new WorldSession(7301, 1));
        EntityHandle a = store.Create(1, start, box);
        EntityHandle b = store.Create(2, far, box, 1);
        Require(a != default && b != default && store.SetMotion(a, plan) == WriteStatus.Queued, "seed");
        store.Commit();
        Require(store.TryGetPublished(a, out var old) && old.HasMotionPlan, "seed plan");
        var list = Field<List<PendingMaintenance>>(store, "pending");
        var write = typeof(MovementInputStore).GetMethod("WriteAndCommitSample", Instance)!
            .CreateDelegate<Func<EntityHandle, Position, int, bool, bool, WriteStatus>>(store);
        store.BeginTransaction();
        typeof(MovementInputStore).GetMethod("BeginSnapshotTransaction", Instance)!.Invoke(store, null);
        list.Capacity = 0;
        Require(write(a, start, 1, true, true) == WriteStatus.Queued && list.Capacity > 0 && list.Count == 0, "cold list");

        // 已有活体的真实创建会预热两表。只在夹具内换入一个全新空索引，单独验证另一个容量条件。
        Require(Field<Dictionary<EntityHandle, int>>(store, "pendingIndex").Count == 0, "index empty");
        var index = new Dictionary<EntityHandle, int>();
        typeof(MovementInputStore).GetField("pendingIndex", Instance)!.SetValue(store, index);
        Require(write(a, start, 1, true, true) == WriteStatus.Queued && index.EnsureCapacity(0) > 0 &&
            index.Count == 0 && list.Count == 0, "cold index");
        var probe = list.GetEnumerator();
        Require(write(a, start, 1, true, false) == WriteStatus.Queued && ListChanged(probe), "no snapshot");
        Require(store.SetPosition(b, start) == WriteStatus.Queued, "peer queued");
        Require(store.TryGetPending(b, out var item), "peer retained");
        Require(write(a, start, 0, true, true) == WriteStatus.InvalidInput &&
            store.TryGetPending(b, out var retained) && retained.Equals(item), "reject retains peer");
        Require(write(a, start, 1, true, true) == WriteStatus.Queued &&
            list.Count == 0 && index.Count == 0 && !store.TryGetPending(b, out _), "consume peer");
        probe = list.GetEnumerator();
        Require(write(default, start, 1, true, true) == WriteStatus.InvalidHandle &&
            write(a, new Position(double.NaN, 0, 0), 1, true, true) == WriteStatus.InvalidInput &&
            !ListChanged(probe), "warm reject");
        Require(write(a, far, 3, true, true) == WriteStatus.Queued && ListChanged(probe) == !skipEmpty &&
            store.TryGetLatest(a, out var kept) && kept == (old with { Position = far, PoseVersion = old.PoseVersion + 7 }), "keep plan");
        probe = list.GetEnumerator();
        Require(write(a, start, 2, false, true) == WriteStatus.Queued && ListChanged(probe) == !skipEmpty &&
            store.TryGetLatest(a, out var cleared) && !cleared.HasMotionPlan && cleared.MotionPlan == default &&
            cleared.PoseVersion == old.PoseVersion + 9 && store.TryGetPublished(a, out var visible) && visible == old, "clear plan");
        store.AbortPending();
        store.EndTransaction();
        Require(store.TryGetLatest(a, out var restored) && restored == old &&
            store.TryGetLatest(b, out var peer) && peer.Position == far && store.PendingCount == 0, "restore first write");
    }

    private static void CheckDirectHost()
    {
        using var host = new DeadlineAoiHost(new WorldSession(7302, 1), DeadlineProviderKind.FishMMO,
            new DeadlineHostOptions { PredictionEnabled = false });
        EntityHandle entity = host.Add(1, start, box);
        Require(entity != default && host.SetPosition(entity, far) == WriteStatus.Queued &&
            host.TryGetPublishedEntity(entity, out var actual) && actual.X == far.X && actual.PoseVersion == 2 &&
            host.RecheckSampleCount == 1, "direct publication");
    }

    /// <summary>真实 A24 合并两次安全期坐标后跨格。原子构建在快照安装写后注入失败，再重投相同输入。</summary>
    private static void CheckWorld(bool atomic)
    {
        using var world = new PublicAoiWorld(new WorldSession(7303, 1), DeadlineProviderKind.FishMMO);
        var rect = new ViewRect(0, 0, 7.999, 7.999);
        ObserverHandle observer = world.RegisterObserver(new ViewSpec(rect, rect));
        EntityHandle entity = world.Create(1, start, box);
        Require(observer != default && entity != default && world.SetMotion(entity, plan) == WriteStatus.Queued &&
            world.Tick(0) == TickStatus.Published && world.GetState(observer, entity) == Zone.Visible, "world seed");
        int notices = 0;
        bool correct = false;
        long version = world.PublishedVersion;
        world.Changed += (who, published, changes) =>
        {
            notices++;
            correct = who == observer && published == version + 2 && published == world.PublishedVersion &&
                changes.Length == 1 && changes[0] == new ZoneChange(entity, Zone.Visible, Zone.Hidden);
        };
        Require(world.SetPosition(entity, start) == WriteStatus.Queued &&
            world.SetPosition(entity, new Position(3.005, 0, 4)) == WriteStatus.Queued &&
            world.Tick(10) == TickStatus.Published && world.PoseOnlySampleCount == 1 &&
            world.PublishedVersion == version + 1 && notices == 0, "merged pose only");
        Require(world.TryGetPublishedEntity(entity, out var before) && before.PoseVersion == 3 &&
            before.X == 3.005 && before.HasPlan && before.HasCertificate, "pose published");
        var movement = Field<MovementInputStore>(Field<DeadlineAoiHost>(world, "host"), "movement");
        var hook = typeof(MovementInputStore).GetProperty("AfterSnapshotInstallWrite", Instance);
        Require((hook != null) == atomic, "product macro mismatch");
        if (hook != null)
        {
            var fault = new InvalidOperationException("W3 after install write");
            hook.SetValue(movement, (Action<EntityHandle>)(_ => throw fault));
            bool failed = false;
            try
            {
                Require(world.SetPosition(entity, far) == WriteStatus.Queued, "queue fault");
                world.Tick(11);
            }
            catch (InvalidOperationException error) when (ReferenceEquals(error, fault))
            {
                failed = true;
            }
            finally
            {
                hook.SetValue(movement, null);
            }
            Require(failed && notices == 0 && world.NowTick == 10 && world.PublishedVersion == version + 1 &&
                world.PendingStagedCount == 0 && world.GetState(observer, entity) == Zone.Visible &&
                world.TryGetPublishedEntity(entity, out var after) && after.PoseVersion == before.PoseVersion &&
                after.X == before.X && after.HasCertificate && after.Certificate.Equals(before.Certificate) &&
                movement.TryGetLatest(entity, out var actual) && actual.Position.X == before.X && actual.MotionPlan == plan,
                "late failure restores world");
        }
        Require(world.SetPosition(entity, far) == WriteStatus.Queued && world.Tick(11) == TickStatus.Published &&
            world.TryGetPublishedEntity(entity, out var moved) && moved.X == far.X && moved.PoseVersion == 4 &&
            !moved.HasPlan && !moved.HasCertificate && world.GetState(observer, entity) == Zone.Hidden &&
            world.PublishedVersion == version + 2 &&
            notices == 1 && correct && world.CallbackFailures.Count == 0, "exactly one committed notification");
    }
}
