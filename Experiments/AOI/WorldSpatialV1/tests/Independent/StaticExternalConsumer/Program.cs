using System;
using System.Collections.Generic;
using WorldSpatial.V1.Contracts;
using WorldSpatial.V1.Deadline;
using WorldSpatial.V1.Integration.Deadline;
using WorldSpatial.V1.Integration.PublicFacade;
using WorldSpatial.V1.Integration.StaticPresentation;
using WorldSpatial.V1.Presentation;
using WorldSpatial.V1.StaticIndex;

namespace WorldSpatial.ExternalConsumer;

/// <summary>普通外部程序集，真实Fish宿主调用；仅产品公开合同和表现适配接口。</summary>
internal static class Program
{
    private static readonly ShapeConfig box = new(ShapeKind.Box, default, new Position(2, 2, 2), 0, 0);
    private static readonly Position west = new(4, 0, 4);
    private static readonly Position east = new(12, 0, 4);
    private static readonly Position far = new(84, 0, 4);
    private static readonly ViewSpec view = new(new ViewRect(0, 0, 7.9, 7.9), new ViewRect(0, 0, 15.9, 7.9));
    private static int assertions;

    /// <summary>业务冻结的真实解析静态立方体和单格烘焙清单。</summary>
    private sealed class Package : IStaticSceneData
    {
        private readonly Position position;
        private readonly BakedCell[] cells;
        public Package(long scene, Position position, int x)
        {
            SceneId = scene;
            this.position = position;
            cells = new[] { new BakedCell(x, 0) };
        }
        public long SceneId { get; }
        public int Count => 1;
        public StaticEntity At(int index) => new(9, position, box);
        public ReadOnlySpan<BakedCell> OccupiedCells(int index) => cells;
        public ReadOnlySpan<Position> OriginalVertices(int index) => default;
        public ReadOnlySpan<int> OriginalTriangles(int index) => default;
    }

    /// <summary>仅作为外部表现值记录端，不维护AOI格或构造内部状态。</summary>
    private sealed class Consumer : IDualStreamObserverConsumer
    {
        public List<ZoneTransition> Dynamic { get; } = new();
        public List<StaticZoneTransition> Static { get; } = new();
        public Dictionary<ObserverHandle, (long Version, EntityHandle[] V, EntityHandle[] P, StaticKey[] SV, StaticKey[] SP)>
            Snapshots { get; } = new();
        public List<ObserverHandle> Released { get; } = new();
        public Action? OnInstall { get; set; }
        public bool ThrowNextStatic { get; set; }

        public void OnZoneChanged(ZoneTransition change) => Dynamic.Add(change);

        public void OnZoneChanged(StaticZoneTransition change)
        {
            Static.Add(change);
            if (ThrowNextStatic)
            {
                ThrowNextStatic = false;
                throw new InvalidOperationException("external sink failure");
            }
        }

        public void InstallSnapshot(ObserverHandle observer, long version, ReadOnlySpan<EntityHandle> visible,
            ReadOnlySpan<EntityHandle> preload, ReadOnlySpan<StaticKey> staticVisible, ReadOnlySpan<StaticKey> staticPreload)
        {
            Snapshots[observer] = (version, visible.ToArray(), preload.ToArray(), staticVisible.ToArray(), staticPreload.ToArray());
            OnInstall?.Invoke();
        }

        public void ReleaseObserver(ObserverHandle observer)
        {
            Snapshots.Remove(observer);
            Released.Add(observer);
        }
    }

    private static void Check(string label, bool passed)
    {
        if (!passed)
        {
            throw new InvalidOperationException(label);
        }
        assertions++;
        Console.WriteLine("PASS " + label);
    }

    private static PublicAoiWorld CreateWorld(long id) =>
        new(new WorldSession(id, 1), DeadlineProviderKind.FishMMO, new DeadlineHostOptions { Capacity = 8 });

    private static bool Throws<T>(Action action) where T : Exception
    {
        try
        {
            action();
        }
        catch (T)
        {
            return true;
        }
        return false;
    }

    private static void DynamicAndLeaf()
    {
        using PublicAoiWorld actual = CreateWorld(77001);
        IAoiWorld world = actual;
        Consumer sink = new();
        ZonePresentationBoundary dynamicBoundary = new(sink);
        StaticZonePresentationBoundary staticBoundary = new(sink);
        world.Changed += dynamicBoundary.OnZoneBatch;
        Check("provider-real-fish", actual.ProviderKind == DeadlineProviderKind.FishMMO && !string.IsNullOrEmpty(actual.ProviderId));
        Check("static-import-queued", world.ImportStatic(new Package(1, west, 0)) == WriteStatus.Queued);
        EntityHandle entity = world.Create(9, west, box);
        ObserverHandle observer = world.RegisterObserver(view);
        Check("pending-life-not-readable", entity != default && observer != default &&
            !world.TryFindById(9, out _) && world.GetState(observer, entity) == Zone.NotFound);
        Check("initial-movement-contract", world.SetPosition(entity, west) == WriteStatus.Queued &&
            world.SetOrientation(entity, Rotation.Identity) == WriteStatus.Queued &&
            world.SetShape(entity, box) == WriteStatus.Queued &&
            world.SetMotion(entity, new MotionPlan(default, 1000, 1)) == WriteStatus.Queued);
        Check("tick-publish-first", world.Tick(0) == TickStatus.Published && world.PublishedVersion == 1);
        Check("dynamic-id-and-initial-silent", world.TryFindById(9, out EntityHandle located) &&
            located == entity && world.GetState(observer, entity) == Zone.Visible && sink.Dynamic.Count == 0);
        Check("static-real-independent-key", actual.TryGetStatic(1, 9, out StaticKey key) &&
            key.Owner == world.Owner && key.SceneId == 1 && key.LocalId == 9 && key.SceneEpoch > 0);
        EntityHandle sentinel = new(new WorldSession(1, 1), 12, 1);
        EntityHandle[] data = { sentinel, sentinel };
        ReadCount visible = world.GetVisible(observer, data);
        ReadCount preload = world.GetPreload(observer, Span<EntityHandle>.Empty);
        Check("batch-visible-and-preload-compatible", visible == new ReadCount(ReadStatus.Complete, 1, 1, 1) &&
            data[0] == entity && data[1] == sentinel && preload == new ReadCount(ReadStatus.Complete, 0, 0, 1));
        ReadCount shortRead = world.GetVisible(observer, Span<EntityHandle>.Empty);
        Check("short-read-all-or-nothing", shortRead == new ReadCount(ReadStatus.InsufficientCapacity, 1, 0, 1));

        // Unit inputs for the actual typed A17 leaf, never a simulated host or a static world query.
        StaticZoneChange[] one = { new(key, Zone.Hidden, Zone.Preload) };
        staticBoundary.OnZoneBatch(observer, 2, one);
        staticBoundary.OnZoneBatch(observer, 2, one);
        staticBoundary.OnZoneBatch(observer, 1, one);
        Check("typed-static-watermark", sink.Static.Count == 1 && sink.Static[0].Key == key && sink.Static[0].Version == 2);
        Check("coordinate-plan-separate", world.InvalidateMotion(entity) == WriteStatus.Queued &&
            world.SetPosition(entity, far) == WriteStatus.Queued && world.Tick(0) == TickStatus.Unchanged &&
            world.GetState(observer, entity) == Zone.Visible);
        Check("second-real-tick-dynamic-same-version", world.Tick(1) == TickStatus.Published &&
            world.GetState(observer, entity) == Zone.Hidden && sink.Dynamic.Count == 1 &&
            sink.Dynamic[0].Entity == entity && sink.Dynamic[0].Version == sink.Static[0].Version);
        sink.ThrowNextStatic = true;
        StaticZoneChange[] two = { new(key, Zone.Preload, Zone.Visible), new(key with { SceneId = 2 }, Zone.Hidden, Zone.Visible) };
        Check("static-sink-exception-propagates", Throws<InvalidOperationException>(() => staticBoundary.OnZoneBatch(observer, 4, two)));
        staticBoundary.OnZoneBatch(observer, 4, two);
        Check("static-sink-no-repeat-after-partial", sink.Static.Count == 2);
        StaticZoneChange[] invalid = { new(key, Zone.Visible, Zone.Hidden), new(default, Zone.Hidden, Zone.Visible) };
        Check("invalid-static-batch-rejects-whole", Throws<ArgumentException>(() => staticBoundary.OnZoneBatch(observer, 5, invalid)) &&
            sink.Static.Count == 2);
        staticBoundary.OnZoneBatch(observer, 5, one);
        Check("invalid-batch-did-not-burn-watermark", sink.Static.Count == 3);

        Check("observer-and-abort", world.UpdateObserver(observer, new ViewSpec(new ViewRect(80, 0, 87.9, 7.9),
            new ViewRect(80, 0, 87.9, 7.9))) == WriteStatus.Queued);
        world.AbortPending();
        Check("abort-no-publish", world.Tick(1) == TickStatus.Unchanged && world.GetState(observer, entity) == Zone.Hidden);
        Check("separate-removal-endpoints", world.Remove(entity) == WriteStatus.Queued &&
            world.UnloadStatic(1) == WriteStatus.Queued && world.RemoveObserver(observer) == WriteStatus.Queued);
        Check("committed-removals", world.Tick(2) == TickStatus.Published && !world.TryFindById(9, out _) &&
            !actual.TryGetStatic(1, 9, out _) && world.GetState(observer, entity) == Zone.NotFound &&
            world.GetVisible(observer, data).Status == ReadStatus.InvalidObserver);
        world.Changed -= dynamicBoundary.OnZoneBatch;
    }

    private static bool Init(DualStreamObserverBinding binding, ObserverHandle observer, out DualStreamReadCounts reads) =>
        binding.TryCompleteInitialization(observer, new EntityHandle[4], new EntityHandle[4],
            new StaticKey[4], new StaticKey[4], out reads);

    private static void PostGate()
    {
        using PublicAoiWorld actual = CreateWorld(77002);
        IAoiWorld world = actual;
        Check("Z01-real-interface", world is IAoiStaticQueries);
        IAoiStaticQueries statics = (IAoiStaticQueries)world;
        Consumer sink = new();
        using DualStreamObserverBinding binding = new(world, sink);
        ObserverHandle first = world.RegisterObserver(view), second = world.RegisterObserver(view);
        Check("bind-two-observers-before-tick", binding.BeginInitialization(first) && binding.BeginInitialization(second));
        EntityHandle entity = world.Create(9, west, box);
        Check("queue-two-static-identities", entity != default &&
            world.ImportStatic(new Package(1, west, 0)) == WriteStatus.Queued &&
            world.ImportStatic(new Package(2, east, 1)) == WriteStatus.Queued &&
            !statics.TryFindStatic(1, 9, out _));
        Check("true-first-tick", world.Tick(0) == TickStatus.Published);
        StaticKey firstKey = default, secondKey = default;
        Check("typed-identities-distinct", statics.TryFindStatic(1, 9, out firstKey) &&
            statics.TryFindStatic(2, 9, out secondKey) && firstKey != secondKey);
        Check("typed-coarse-states", statics.GetStaticState(first, firstKey) == Zone.Visible &&
            statics.GetStaticState(first, secondKey) == Zone.Preload);
        Check("no-half-initialize-with-small-buffer",
            !binding.TryCompleteInitialization(first, Span<EntityHandle>.Empty, Span<EntityHandle>.Empty,
            Span<StaticKey>.Empty, Span<StaticKey>.Empty, out DualStreamReadCounts tooSmall) &&
            tooSmall.Visible.Status == ReadStatus.InsufficientCapacity &&
            tooSmall.StaticVisible.Status == ReadStatus.InsufficientCapacity && sink.Snapshots.Count == 0);
        Check("initial-complete-two-observers", Init(binding, first, out DualStreamReadCounts reads) &&
            Init(binding, second, out _) && reads.Visible.Version == world.PublishedVersion &&
            reads.StaticPreload.Version == world.PublishedVersion && sink.Snapshots.Count == 2 &&
            sink.Snapshots[first].V[0] == entity && sink.Snapshots[first].SV[0] == firstKey &&
            sink.Snapshots[first].SP[0] == secondKey && sink.Dynamic.Count == 0 && sink.Static.Count == 0);
        Check("same-tick-dynamic-and-static-input", world.SetPosition(entity, far) == WriteStatus.Queued &&
            world.UnloadStatic(1) == WriteStatus.Queued && world.Tick(1) == TickStatus.Published);
        Check("same-version-both-streams-both-observers", sink.Dynamic.Count == 2 && sink.Static.Count == 2 &&
            sink.Dynamic.TrueForAll(x => x.Version == world.PublishedVersion && x.Entity == entity) &&
            sink.Static.TrueForAll(x => x.Version == world.PublishedVersion && x.Key == firstKey && x.NewZone == Zone.NotFound));
        Check("no-old-key-after-unload", statics.GetStaticState(first, firstKey) == Zone.NotFound &&
            !statics.TryFindStatic(1, 9, out _));
        sink.ThrowNextStatic = true;
        StaticKey nextKey = default;
        Check("reimport-other-epoch", world.ImportStatic(new Package(1, west, 0)) == WriteStatus.Queued &&
            world.SetPosition(entity, west) == WriteStatus.Queued && world.Tick(2) == TickStatus.Published &&
            statics.TryFindStatic(1, 9, out nextKey) && nextKey != firstKey &&
            sink.Static.Count == 4 && sink.Dynamic.Count == 4);
        ObserverHandle failed = binding.NeedsReconcile(first) ? first : second;
        ObserverHandle healthy = failed == first ? second : first;
        Check("reconcile-only-failed-observer", binding.NeedsReconcile(failed) && !binding.NeedsReconcile(healthy) &&
            sink.Snapshots[failed].Version == 1 && binding.BeginReconciliation(failed));
        Check("explicit-four-list-reconcile", Init(binding, failed, out _) && !binding.NeedsReconcile(failed) &&
            sink.Snapshots[failed].SV[0] == nextKey && sink.Snapshots[healthy].Version == 1);
        Check("observer-removal-then-unbind", world.RemoveObserver(failed) == WriteStatus.Queued &&
            world.Tick(3) == TickStatus.Published && binding.Unbind(failed) && sink.Released.Count == 1 &&
            !sink.Snapshots.ContainsKey(failed) && sink.Snapshots.ContainsKey(healthy));
    }

    private static void InitializationWindow()
    {
        using PublicAoiWorld actual = CreateWorld(77004);
        IAoiWorld world = actual;
        Consumer sink = new();
        using DualStreamObserverBinding binding = new(world, sink);
        ObserverHandle first = world.RegisterObserver(view);
        EntityHandle entity = world.Create(9, west, box);
        Check("window-initialize-before-first-tick", binding.BeginInitialization(first) &&
            world.ImportStatic(new Package(1, west, 0)) == WriteStatus.Queued &&
            world.Tick(0) == TickStatus.Published);
        Check("window-staged-events-before-snapshot", world.SetPosition(entity, far) == WriteStatus.Queued &&
            world.UnloadStatic(1) == WriteStatus.Queued && world.Tick(1) == TickStatus.Published &&
            sink.Dynamic.Count == 0 && sink.Static.Count == 0);
        Check("window-snapshot-suppresses-both-old-streams", Init(binding, first, out _) &&
            sink.Snapshots[first].Version == world.PublishedVersion && sink.Snapshots[first].V.Length == 0 &&
            sink.Snapshots[first].SV.Length == 0 && sink.Dynamic.Count == 0 && sink.Static.Count == 0);

        ObserverHandle second = world.RegisterObserver(view);
        Check("window-new-observer", binding.BeginInitialization(second) &&
            world.SetPosition(entity, west) == WriteStatus.Queued &&
            world.ImportStatic(new Package(1, west, 0)) == WriteStatus.Queued &&
            world.Tick(2) == TickStatus.Published);
        long snapshotVersion = world.PublishedVersion;
        // External test driver deliberately advances the real host after all four reads and during
        // snapshot installation. The adapter never invokes the host or manufactures any event.
        sink.OnInstall = () =>
        {
            sink.OnInstall = null;
            Check("window-later-real-commit-during-install", world.SetPosition(entity, far) == WriteStatus.Queued &&
                world.UnloadStatic(1) == WriteStatus.Queued && world.Tick(3) == TickStatus.Published);
        };
        Check("window-install-baseline-and-replay-higher-both-streams", Init(binding, second, out _) &&
            sink.Snapshots[second].Version == snapshotVersion &&
            sink.Dynamic.FindAll(x => x.Observer == second).Count == 1 &&
            sink.Static.FindAll(x => x.Observer == second).Count == 1 &&
            sink.Dynamic.Exists(x => x.Observer == second && x.Version == snapshotVersion + 1 && x.NewZone == Zone.Hidden) &&
            sink.Static.Exists(x => x.Observer == second && x.Version == snapshotVersion + 1 && x.NewZone == Zone.NotFound));
    }

    public static int Main(string[] args)
    {
        if (args.Length != 1 || (args[0] != "--pre-z01" && args[0] != "--post-z01"))
        {
            return 2;
        }
        try
        {
            if (args[0] == "--pre-z01")
            {
                DynamicAndLeaf();
                using PublicAoiWorld actual = CreateWorld(77003);
                IAoiWorld world = actual;
                Check("pre-gate-not-advertised-by-real-host", world is not IAoiStaticQueries);
                Check("no-fake-static-world-accepted",
                    Throws<ArgumentException>(() => new DualStreamObserverBinding(world, new Consumer())));
            }
            else
            {
                PostGate();
                InitializationWindow();
            }
            Console.WriteLine($"total={assertions}");
            return 0;
        }
        catch (Exception error)
        {
            Console.Error.WriteLine("FAIL " + error);
            return 1;
        }
    }
}
