using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using WorldSpatial.V1.Contracts;
using WorldSpatial.V1.Deadline;
using WorldSpatial.V1.Integration.Deadline;
using WorldSpatial.V1.Integration.PublicFacade;
using WorldSpatial.V1.MovementInput;
using WorldSpatial.V1.Ports;
using WorldSpatial.V1.StaticIndex;
using WorldSpatial.V1.StaticObservers;

namespace WorldSpatial.T04.Z01.PoolAtomic;

/// <summary>只验证Z01回收池新路径的真实晚故障；不走模拟世界、不改生产、不重复旧三组。</summary>
internal static class Program
{
    private const BindingFlags Flags = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
    private static readonly ShapeConfig Box = new(ShapeKind.Box, default, new Position(1, 1, 1), 0, 0);
    private static readonly HashSet<string> Seen = new();
    private static int Failed;

    private sealed class Scene : IStaticSceneData
    {
        private readonly StaticEntity value;
        private readonly BakedCell[] cells;
        internal Scene(int cell)
        {
            value = new StaticEntity(1, new Position(cell * 8 + 4, 0, 4), Box);
            cells = new[] { new BakedCell(cell, 0) };
            SceneId = 100 + cell;
        }
        public long SceneId { get; }
        public int Count => 1;
        public StaticEntity At(int index) => index == 0 ? value : throw new ArgumentOutOfRangeException(nameof(index));
        public ReadOnlySpan<BakedCell> OccupiedCells(int index) =>
            index == 0 ? cells : throw new ArgumentOutOfRangeException(nameof(index));
        public ReadOnlySpan<Position> OriginalVertices(int index) => default;
        public ReadOnlySpan<int> OriginalTriangles(int index) => default;
    }

    private static void Check(string label, bool passed)
    {
        bool ok = Seen.Add(label) && passed;
        if (!ok)
        {
            Failed++;
        }
        Console.WriteLine($"{(ok ? "PASS" : "FAIL")} {label}");
    }

    private static void Need(string label, bool passed)
    {
        Check(label, passed);
        if (!passed)
        {
            throw new InvalidOperationException("fixture: " + label);
        }
    }

    private static T Field<T>(object obj, string name) =>
        (T)(obj.GetType().GetField(name, Flags)?.GetValue(obj) ?? throw new MissingFieldException(name));

    private static T Property<T>(object obj, string name) =>
        (T)(obj.GetType().GetProperty(name, Flags)?.GetValue(obj) ?? throw new MissingMemberException(name));

    private static ViewSpec View(int cell)
    {
        ViewRect rect = new(cell * 8, 0, (cell + 1) * 8 - 0.001, 7.999);
        return new ViewSpec(rect, rect);
    }

    private static CellKey Cell(int x) => new(IndexLayer.Static, x, 0);

    private static StaticKey Key(IAoiStaticQueries view, int cell)
    {
        return view.TryFindStatic(100 + cell, 1, out StaticKey key) ? key : throw new InvalidOperationException("static key");
    }

    private static bool Exact(IAoiStaticQueries view, ObserverHandle observer, StaticKey[] all, StaticKey visible, long version)
    {
        StaticKey[] dst = new StaticKey[2];
        ReadCount r = view.GetStaticVisible(observer, dst);
        ReadCount p = view.GetStaticPreload(observer, Span<StaticKey>.Empty);
        return r.Status == ReadStatus.Complete && r.Required == 1 && r.Written == 1 && r.Version == version
            && dst[0] == visible && dst[1] == default && p.Status == ReadStatus.Complete && p.Required == 0 && p.Version == version
            && all.All(key => view.GetStaticState(observer, key) == (key == visible ? Zone.Visible : Zone.Hidden));
    }

    private static bool Invalid(IAoiStaticQueries view, ObserverHandle observer, StaticKey key, long version) =>
        view.GetStaticState(observer, key) == Zone.NotFound &&
        view.GetStaticVisible(observer, Span<StaticKey>.Empty) is { Status: ReadStatus.InvalidObserver, Required: 0, Written: 0 } r
        && r.Version == version;

    private static bool PoolClean(IDictionary active, IEnumerable free, Func<object, bool> isEmpty)
    {
        var owned = new HashSet<object>(ReferenceEqualityComparer.Instance);
        foreach (object value in active.Values)
        {
            if (!owned.Add(value))
            {
                return false;
            }
        }
        foreach (object value in free)
        {
            if (!owned.Add(value) || !isEmpty(value))
            {
                return false;
            }
        }
        return true;
    }

    private static bool EmptyRow(object row) => Property<IDictionary>(row, "Counts").Count == 0
        && Property<IEnumerable>(row, "Visible").Cast<object>().Count() == 0
        && Property<IEnumerable>(row, "Preload").Cast<object>().Count() == 0;

    private static bool EmptyBucket(object bucket) => !((IEnumerable)bucket).Cast<object>().Any();

    private static bool Relations(IDictionary buckets, Dictionary<CellKey, HashSet<ObserverHandle>> expected)
    {
        return expected.Values.All(set => set.Count > 0) &&
            buckets.Count == expected.Count && expected.All(pair => buckets.Contains(pair.Key)
                && ((IEnumerable)buckets[pair.Key]!).Cast<ObserverHandle>().ToHashSet().SetEquals(pair.Value));
    }

    private static Dictionary<CellKey, HashSet<ObserverHandle>> SnapshotBuckets(IDictionary buckets)
    {
        var result = new Dictionary<CellKey, HashSet<ObserverHandle>>();
        foreach (DictionaryEntry item in buckets)
        {
            result.Add((CellKey)item.Key, ((IEnumerable)item.Value!).Cast<ObserverHandle>().ToHashSet());
        }
        return result;
    }

    private static void Run()
    {
        using var world = new PublicAoiWorld(new WorldSession(9472, 1), DeadlineProviderKind.FishMMO,
            new DeadlineHostOptions { Capacity = 16, CellWidth = 8, SafetyMargin = 0.25,
                Layer = IndexLayer.Coarse, TicksPerSecond = 1000, PredictionLimitTicks = 200, FishSpokes = 256 });
        IAoiStaticQueries view = world;
        int[] occupied = { 0, 1, 4, 6, 7 };
        foreach (int cell in occupied)
        {
            Need("Z01.pool-atomic.import." + cell, world.ImportStatic(new Scene(cell)) == WriteStatus.Queued);
        }

        ObserverHandle old = world.RegisterObserver(View(0));
        ObserverHandle first = world.RegisterObserver(View(1));
        ObserverHandle second = world.RegisterObserver(View(1));
        ObserverHandle warm = world.RegisterObserver(View(6));
        Need("Z01.pool-atomic.initial", old != default && first != default && second != default && warm != default
            && world.Tick(0) == TickStatus.Published);
        StaticKey k0 = Key(view, 0), k1 = Key(view, 1), k4 = Key(view, 4), k6 = Key(view, 6), k7 = Key(view, 7);
        StaticKey[] keys = { k0, k1, k4, k6, k7 };
        var txn = Field<object>(world, "staticObservers");
        var directory = Property<StaticObserverCellDirectory>(txn, "Directory");
        var read = Property<StaticObserverReadStore>(txn, "ReadStore");
        IDictionary rows = Field<IDictionary>(read, "rows");
        IDictionary buckets = Field<IDictionary>(directory, "cellObservers");
        IEnumerable freeRows = Field<IEnumerable>(read, "freeRows");
        IEnumerable freeBuckets = Field<IEnumerable>(directory, "freeHostBuckets");
        IList published = Field<IList>(txn, "publishedChanges");
        IList pendingBatches = Field<IList>(world, "preparedStaticBatches");
        object retiredRow = rows[old]!;
        object warmedRow = rows[warm]!;
        object warmedBucket = buckets[Cell(6)]!;
        Need("Z01.pool-atomic.real-old-rows", retiredRow != null && warmedRow != null && warmedBucket != null &&
            !ReferenceEquals(retiredRow, warmedRow) && Exact(view, old, keys, k0, world.PublishedVersion) &&
            Exact(view, first, keys, k1, world.PublishedVersion) && Exact(view, second, keys, k1, world.PublishedVersion) &&
            Exact(view, warm, keys, k6, world.PublishedVersion));

        Need("Z01.pool-atomic.warm-pools", world.RemoveObserver(warm) == WriteStatus.Queued &&
            world.Tick(1) == TickStatus.Published && !rows.Contains(warm) && !buckets.Contains(Cell(6)) &&
            freeRows.Cast<object>().Any(item => ReferenceEquals(item, warmedRow)) &&
            freeBuckets.Cast<object>().Any(item => ReferenceEquals(item, warmedBucket)) &&
            PoolClean(rows, freeRows, EmptyRow) && PoolClean(buckets, freeBuckets, EmptyBucket));
        long version = world.PublishedVersion;
        long clock = world.NowTick;
        var before = SnapshotBuckets(buckets);
        var countBefore = (directory.ObserverCount, directory.ReverseCellCount, directory.ReverseEntryCount, read.ObserverCount);
        var notices = new List<(ObserverHandle Observer, long Version, StaticZoneChange[] Changes)>();
        int dynamicNotices = 0;
        bool callbackRead = true;
        view.StaticChanged += (observer, stamp, changes) =>
        {
            notices.Add((observer, stamp, changes.ToArray()));
            callbackRead &= stamp == world.PublishedVersion && published.Count == 4 &&
                Exact(view, observer, keys, observer == first ? k4 : k7, stamp);
        };
        world.Changed += (observer, stamp, changes) => dynamicNotices++;

        Need("Z01.pool-atomic.queue-old-changes", world.RemoveObserver(old) == WriteStatus.Queued &&
            world.UpdateObserver(first, View(4)) == WriteStatus.Queued && world.UpdateObserver(second, View(7)) == WriteStatus.Queued);
        ObserverHandle doomed = world.RegisterObserver(View(7));
        EntityHandle doomedEntity = world.Create(901, new Position(60, 0, 4), Box);
        Need("Z01.pool-atomic.real-draft", doomed != default && doomedEntity != default &&
            Invalid(view, doomed, k7, version) && Exact(view, old, keys, k0, version));
        var host = Field<DeadlineAoiHost>(world, "host");
        var handles = Field<MovementInputStore>(host, "movement").Handles;
        var hook = handles.GetType().GetProperty("AfterCommitWrite", Flags) ?? throw new MissingMemberException("AfterCommitWrite");
        FormatException fault = new("actual Z01 pool after-real-identity-write");
        int hit = 0;
        bool actualPoolUse = false;
        bool actualStatic = false;
        bool actualBorrow = false;
        hook.SetValue(handles, (Action<string>)(point =>
        {
            hit++;
            actualPoolUse = rows.Contains(doomed) &&
                (ReferenceEquals(rows[doomed], warmedRow) || ReferenceEquals(rows[doomed], retiredRow)) &&
                (ReferenceEquals(buckets[Cell(4)], warmedBucket) || ReferenceEquals(buckets[Cell(7)], warmedBucket)) &&
                PoolClean(rows, freeRows, EmptyRow); // directory may retain empty pending buckets until transaction finalization.
            actualStatic = !rows.Contains(old) && read.TryGetCounts(first, k4, out StaticContributionCounts a) && a.Visible == 1 &&
                read.TryGetCounts(second, k7, out StaticContributionCounts b) && b.Visible == 1 &&
                read.TryGetCounts(doomed, k7, out StaticContributionCounts c) && c.Visible == 1 &&
                !read.TryGetCounts(first, k1, out _) && !read.TryGetCounts(second, k1, out _)
                && world.NowTick == 2 && point == "mapping-add";
            actualBorrow = published.Count == 4 && pendingBatches.Count == 2 && notices.Count == 0 && dynamicNotices == 0;
            throw fault;
        }));
        bool rejected = false;
        try
        {
            world.Tick(2);
        }
        catch (FormatException actual)
        {
            rejected = ReferenceEquals(actual, fault);
        }
        finally
        {
            hook.SetValue(handles, null);
        }
        Check("Z01.pool-atomic.actual-late-identity-fault", rejected && hit == 1);
        Check("Z01.pool-atomic.candidate-used-pools", actualPoolUse && actualStatic && actualBorrow);
        Check("Z01.pool-atomic.old-published-state", world.NowTick == clock && world.PublishedVersion == version &&
            world.PendingStagedCount == 0 && notices.Count == 0 && dynamicNotices == 0 &&
            Exact(view, old, keys, k0, version) && Exact(view, first, keys, k1, version) && Exact(view, second, keys, k1, version) &&
            Invalid(view, doomed, k7, version) && Invalid(view, warm, k6, version) && !world.TryGetPublishedEntity(doomedEntity, out _));
        Check("Z01.pool-atomic.old-directory-counts", Relations(buckets, before) &&
            countBefore == (directory.ObserverCount, directory.ReverseCellCount, directory.ReverseEntryCount, read.ObserverCount));
        Check("Z01.pool-atomic.pool-clean-no-alias", !rows.Contains(doomed) &&
            PoolClean(rows, freeRows, EmptyRow) && PoolClean(buckets, freeBuckets, EmptyBucket));
        Check("Z01.pool-atomic.failed-borrow-discarded", published.Count == 0 && pendingBatches.Count == 0 &&
            world.Diagnostics.ActiveCallbackLeaseCount == 0);

        Need("Z01.pool-atomic.retry-old-changes", world.RemoveObserver(old) == WriteStatus.Queued &&
            world.UpdateObserver(first, View(4)) == WriteStatus.Queued && world.UpdateObserver(second, View(7)) == WriteStatus.Queued);
        ObserverHandle next = world.RegisterObserver(View(7));
        EntityHandle nextEntity = world.Create(901, new Position(60, 0, 4), Box);
        Need("Z01.pool-atomic.reservation-generation", next != default && next.Slot == doomed.Slot &&
            next.Generation > doomed.Generation && nextEntity != default && nextEntity != doomedEntity);
        Need("Z01.pool-atomic.retry-same-tick", world.Tick(2) == TickStatus.Published &&
            world.NowTick == 2 && world.PublishedVersion == version + 1 && world.TryGetPublishedEntity(nextEntity, out _));
        Check("Z01.pool-atomic.new-published-state", Exact(view, first, keys, k4, version + 1) &&
            Exact(view, second, keys, k7, version + 1) && Exact(view, next, keys, k7, version + 1) &&
            Invalid(view, old, k0, version + 1) && Invalid(view, doomed, k7, version + 1));
        Check("Z01.pool-atomic.net-two-isolated-batches", callbackRead && notices.Count == 2 &&
            notices.All(item => item.Version == version + 1 && item.Changes.Length == 2) &&
            notices.Single(item => item.Observer == first).Changes.ToHashSet().SetEquals(new[] {
                new StaticZoneChange(k1, Zone.Visible, Zone.Hidden), new StaticZoneChange(k4, Zone.Hidden, Zone.Visible) }) &&
            notices.Single(item => item.Observer == second).Changes.ToHashSet().SetEquals(new[] {
                new StaticZoneChange(k1, Zone.Visible, Zone.Hidden), new StaticZoneChange(k7, Zone.Hidden, Zone.Visible) }));
        Check("Z01.pool-atomic.success-borrow-released", published.Count == 0 && pendingBatches.Count == 0 &&
            world.Diagnostics.ActiveCallbackLeaseCount == 0 && PoolClean(rows, freeRows, EmptyRow) &&
            PoolClean(buckets, freeBuckets, EmptyBucket));
        notices.Clear();
        Need("Z01.pool-atomic.no-new-work-same-time", world.Tick(2) == TickStatus.Unchanged && notices.Count == 0);
        // A subsequent committed reuse must not resurrect any stale retired contribution.
        Need("Z01.pool-atomic.next-remove", world.RemoveObserver(next) == WriteStatus.Queued &&
            world.Tick(3) == TickStatus.Published && !rows.Contains(next));
        object[] freeBefore = freeRows.Cast<object>().ToArray();
        ObserverHandle nextAgain = world.RegisterObserver(View(0));
        Need("Z01.pool-atomic.next-register", nextAgain != default && nextAgain.Slot == next.Slot &&
            nextAgain.Generation > next.Generation && world.Tick(4) == TickStatus.Published);
        Check("Z01.pool-atomic.reuse-after-failure", freeBefore.Any(item => ReferenceEquals(item, rows[nextAgain])) &&
            Exact(view, nextAgain, keys, k0, world.PublishedVersion) && Invalid(view, next, k0, world.PublishedVersion) &&
            Exact(view, first, keys, k4, world.PublishedVersion) && Exact(view, second, keys, k7, world.PublishedVersion) &&
            notices.Count == 0 && PoolClean(rows, freeRows, EmptyRow) && PoolClean(buckets, freeBuckets, EmptyBucket));
    }

    private static int Main()
    {
        try
        {
            Run();
        }
        catch (Exception error)
        {
            Check("Z01.pool-atomic.unexpected." + error.GetType().Name, false);
            Console.Error.WriteLine(error);
        }
        Console.WriteLine($"Z01_POOL_ATOMIC unique={Seen.Count} failed={Failed}");
        return Failed == 0 ? 0 : 1;
    }
}
