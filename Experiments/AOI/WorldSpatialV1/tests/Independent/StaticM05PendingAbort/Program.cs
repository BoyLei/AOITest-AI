using System;
using System.Collections.Generic;
using System.Text.Json;
using WorldSpatial.V1.Contracts;
using WorldSpatial.V1.Deadline;
using WorldSpatial.V1.Integration.Deadline;
using WorldSpatial.V1.Integration.PublicFacade;
using WorldSpatial.V1.StaticIndex;

namespace WorldSpatial.ST.M05.PendingAbort;

/// <summary>真实外部静态场景包；非法样本只欠缺必要的烘焙格，不改真实宿主或注入模拟后端。</summary>
internal sealed class Scene : IStaticSceneData
{
    private readonly Position center;
    private readonly BakedCell[] cells;
    private static readonly ShapeConfig box = new(ShapeKind.Box, default, new Position(1, 1, 1), 0, 0);

    internal Scene(long sceneId, int cellX, bool invalid = false)
    {
        SceneId = sceneId;
        center = new Position(cellX * 8 + 4, 0, 4);
        cells = invalid ? Array.Empty<BakedCell>() : new[] { new BakedCell(cellX, 0) };
    }

    public long SceneId { get; }
    public int Count => 1;
    public StaticEntity At(int index) => new(9, center, box);
    public ReadOnlySpan<BakedCell> OccupiedCells(int index) => cells;
    public ReadOnlySpan<Position> OriginalVertices(int index) => default;
    public ReadOnlySpan<int> OriginalTriangles(int index) => default;
}

/// <summary>ST-M05：拒绝不得丢失已经受理的静态暂存；Abort 不得改变已提交身份代次。</summary>
internal static class Program
{
    private static readonly HashSet<string> labels = new();

    private static void Need(string label, bool passed, object actual)
    {
        bool unique = labels.Add(label);
        Console.WriteLine(JsonSerializer.Serialize(new { label, status = unique && passed ? "PASS" : "FAIL", actual }));
        if (!unique || !passed)
        {
            throw new InvalidOperationException(label);
        }
    }

    private static bool BucketIs(PublicAoiWorld world, int cellX, params StaticKey[] keys)
    {
        HashSet<StaticKey> actual = new();
        world.QueryStaticCells(new[] { new BakedCell(cellX, 0) }, actual);
        return actual.SetEquals(keys);
    }

    private static object Snapshot(PublicAoiWorld world) => new
    {
        provider = (int)world.ProviderKind,
        providerId = world.ProviderId,
        now = world.NowTick,
        publication = world.PublishedVersion,
        staticVersion = world.StaticVersion,
        pending = world.PendingStagedCount,
        scenes = world.StaticSceneCount,
        entities = world.StaticEntityCount
    };

    private static int Main()
    {
        using PublicAoiWorld actual = new(new WorldSession(930518, 17), DeadlineProviderKind.FishMMO,
            new DeadlineHostOptions { Capacity = 8, CellWidth = 8 });
        IAoiWorld world = actual;
        IAoiStaticQueries query = actual;
        int callbacks = 0;
        bool callbacksCommitted = true;
        query.StaticChanged += (o, v, changes) =>
        {
            callbacks++;
            callbacksCommitted &= v == world.PublishedVersion;
        };
        ObserverHandle observer = world.RegisterObserver(new ViewSpec(new ViewRect(0, 0, 23.9, 7.9), new ViewRect(0, 0, 31.9, 7.9)));
        WriteStatus seed = world.ImportStatic(new Scene(1, 0));
        TickStatus seedTick = world.Tick(0);
        bool seedFound = query.TryFindStatic(1, 9, out StaticKey old);
        Need("M05.seed", actual.ProviderKind == DeadlineProviderKind.FishMMO && observer != default
            && seed == WriteStatus.Queued && seedTick == TickStatus.Published && seedFound
            && old.Owner == world.Owner && old.SceneId == 1 && old.LocalId == 9 && old.SceneEpoch > 0
            && query.GetStaticState(observer, old) == Zone.Visible && BucketIs(actual, 0, old),
            new { seed = seed.ToString(), tick = seedTick.ToString(), old, world = Snapshot(actual) });

        long version1 = world.PublishedVersion, static1 = actual.StaticVersion;
        int oldCallbacks = callbacks;
        WriteStatus accepted = world.ImportStatic(new Scene(2, 1));
        Need("M05.accept.pending", accepted == WriteStatus.Queued && actual.PendingStagedCount == 1
            && !query.TryFindStatic(2, 9, out _) && BucketIs(actual, 1)
            && query.TryFindStatic(1, 9, out StaticKey before) && before == old,
            new { write = accepted.ToString(), world = Snapshot(actual) });

        WriteStatus duplicate = world.ImportStatic(new Scene(1, 2));
        Need("M05.conflict.preserve.pending", duplicate == WriteStatus.Conflict
            && actual.PendingStagedCount == 1 && world.PublishedVersion == version1 && actual.StaticVersion == static1
            && query.TryFindStatic(1, 9, out StaticKey afterDuplicate) && afterDuplicate == old
            && !query.TryFindStatic(2, 9, out _) && BucketIs(actual, 0, old) && BucketIs(actual, 2),
            new { write = duplicate.ToString(), world = Snapshot(actual) });

        WriteStatus stagedDuplicate = world.ImportStatic(new Scene(2, 2));
        Need("M05.conflict.staged.original", stagedDuplicate == WriteStatus.Conflict
            && actual.PendingStagedCount == 1 && !query.TryFindStatic(2, 9, out _),
            new { write = stagedDuplicate.ToString(), world = Snapshot(actual) });

        WriteStatus invalid = world.ImportStatic(new Scene(3, 2, invalid: true));
        Need("M05.invalid.preserve.pending", invalid == WriteStatus.InvalidInput
            && actual.PendingStagedCount == 1 && !query.TryFindStatic(3, 9, out _)
            && world.PublishedVersion == version1 && actual.StaticVersion == static1
            && actual.NowTick == 0 && callbacks == oldCallbacks,
            new { write = invalid.ToString(), callbacks, world = Snapshot(actual) });

        TickStatus acceptedTick = world.Tick(1);
        bool found2 = query.TryFindStatic(2, 9, out StaticKey second);
        Need("M05.prior.pending.committed", acceptedTick == TickStatus.Published && world.PublishedVersion == version1 + 1
            && actual.StaticVersion == static1 + 1 && actual.PendingStagedCount == 0 && found2
            && actual.StaticSceneCount == 2 && actual.StaticEntityCount == 2
            && query.TryFindStatic(1, 9, out StaticKey stillOld) && stillOld == old
            && !query.TryFindStatic(3, 9, out _) && query.GetStaticState(observer, second) == Zone.Visible
            && BucketIs(actual, 0, old) && BucketIs(actual, 1, second) && BucketIs(actual, 2) && callbacksCommitted,
            new { tick = acceptedTick.ToString(), old, second, callbacks, world = Snapshot(actual) });

        long version2 = world.PublishedVersion, static2 = actual.StaticVersion;
        int beforeAbortCallbacks = callbacks;
        WriteStatus unload = world.UnloadStatic(1);
        WriteStatus reload = world.ImportStatic(new Scene(1, 2));
        Need("M05.abort.staged.reload", unload == WriteStatus.Queued && reload == WriteStatus.Queued
            && actual.PendingStagedCount == 2 && query.TryFindStatic(1, 9, out StaticKey stillCommitted)
            && stillCommitted == old && query.GetStaticState(observer, old) == Zone.Visible
            && BucketIs(actual, 2) && actual.NowTick == 1,
            new { unload = unload.ToString(), reload = reload.ToString(), world = Snapshot(actual) });

        world.AbortPending();
        bool afterAbortFound = query.TryFindStatic(1, 9, out StaticKey afterAbort);
        Need("M05.abort.old.epoch", afterAbortFound && afterAbort == old && afterAbort.SceneEpoch == old.SceneEpoch
            && actual.PendingStagedCount == 0 && actual.NowTick == 1 && world.PublishedVersion == version2
            && actual.StaticVersion == static2 && actual.StaticSceneCount == 2 && actual.StaticEntityCount == 2
            && query.TryFindStatic(2, 9, out StaticKey afterAbortSecond) && afterAbortSecond == second
            && query.GetStaticState(observer, old) == Zone.Visible && BucketIs(actual, 0, old)
            && BucketIs(actual, 1, second) && BucketIs(actual, 2) && callbacks == beforeAbortCallbacks,
            new { old, afterAbort, second, callbacks, world = Snapshot(actual) });

        TickStatus abortTick = world.Tick(2);
        Need("M05.abort.next.tick.unchanged", abortTick == TickStatus.Unchanged && actual.NowTick == 2
            && world.PublishedVersion == version2 && actual.StaticVersion == static2 && callbacks == beforeAbortCallbacks
            && query.TryFindStatic(1, 9, out StaticKey afterEmptyTick) && afterEmptyTick == old,
            new { tick = abortTick.ToString(), world = Snapshot(actual), callbacks });

        WriteStatus unload2 = world.UnloadStatic(1);
        WriteStatus reload2 = world.ImportStatic(new Scene(1, 2));
        TickStatus reloadTick = world.Tick(3);
        bool newFound = query.TryFindStatic(1, 9, out StaticKey current);
        Need("M05.reload.new.epoch", unload2 == WriteStatus.Queued && reload2 == WriteStatus.Queued
            && reloadTick == TickStatus.Published && newFound && current.Owner == old.Owner
            && current.SceneId == old.SceneId && current.LocalId == old.LocalId && current.SceneEpoch > second.SceneEpoch
            && current.SceneEpoch > old.SceneEpoch && world.PublishedVersion == version2 + 1
            && actual.StaticVersion == static2 + 1 && actual.PendingStagedCount == 0
            && actual.StaticSceneCount == 2 && actual.StaticEntityCount == 2,
            new { unload = unload2.ToString(), reload = reload2.ToString(), tick = reloadTick.ToString(), old, second, current, world = Snapshot(actual) });

        Zone oldZone = query.GetStaticState(observer, old);
        Zone newZone = query.GetStaticState(observer, current);
        Need("M05.old.key.rejected", oldZone == Zone.NotFound && newZone == Zone.Visible
            && query.TryFindStatic(2, 9, out StaticKey unaffected) && unaffected == second
            && BucketIs(actual, 0) && BucketIs(actual, 1, second) && BucketIs(actual, 2, current)
            && callbacksCommitted,
            new { oldZone = oldZone.ToString(), newZone = newZone.ToString(), old, current, second, callbacks, world = Snapshot(actual) });

        return 0;
    }
}
