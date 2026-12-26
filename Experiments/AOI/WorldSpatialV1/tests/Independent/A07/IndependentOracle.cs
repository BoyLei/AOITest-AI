using System;
using System.Collections.Generic;
using WorldSpatial.V1.Contracts;
using WorldSpatial.V1.Membership.Delta;
using WorldSpatial.V1.Membership.LayerRouter;
using WorldSpatial.V1.Ports;
using WorldSpatial.V1.StaticIndex;

namespace WorldSpatial.V1.Independent.A07;

/// <summary>独立断言失败异常，携带可核对的指定断言编号。</summary>
internal sealed class A07AssertionException : Exception
{
    public A07AssertionException(string assertionId, string message)
        : base(assertionId + ": " + message)
    {
        AssertionId = assertionId;
    }

    public string AssertionId { get; }
}

/// <summary>独立断言基础操作；失败时为指定断言编号。</summary>
internal static class A07Assert
{
    public static void True(bool condition, string assertionId, string message)
    {
        if (!condition)
        {
            throw new A07AssertionException(assertionId, message);
        }
    }

    public static void Equal<T>(T expected, T actual, string assertionId, string label)
    {
        if (!EqualityComparer<T>.Default.Equals(expected, actual))
        {
            throw new A07AssertionException(assertionId, label + " expected=" + expected + " actual=" + actual);
        }
    }

    public static void Throws<TException>(Action action, string assertionId, string label)
        where TException : Exception
    {
        try
        {
            action();
        }
        catch (TException)
        {
            return;
        }
        catch (Exception exception)
        {
            throw new A07AssertionException(
                assertionId,
                label + " expected " + typeof(TException).Name + " but got " + exception.GetType().Name);
        }

        throw new A07AssertionException(assertionId, label + " expected " + typeof(TException).Name + " but no exception");
    }
}

/// <summary>独立场景静态包构造器；只提供原始烘焙格，不调用产品场景工具。</summary>
internal sealed class TestStaticScene : IStaticSceneData
{
    private readonly List<long> localIds = new List<long>();
    private readonly List<BakedCell[]> rows = new List<BakedCell[]>();

    public TestStaticScene(long sceneId)
    {
        SceneId = sceneId;
    }

    public long SceneId { get; }

    public int Count => localIds.Count;

    public void Add(long localId, params BakedCell[] cells)
    {
        BakedCell[] copy = new BakedCell[cells.Length];
        Array.Copy(cells, copy, cells.Length);
        localIds.Add(localId);
        rows.Add(copy);
    }

    public StaticEntity At(int index)
    {
        return new StaticEntity(localIds[index], default, new ShapeConfig(ShapeKind.Box, default, default, 0, 0));
    }

    public ReadOnlySpan<BakedCell> OccupiedCells(int index)
    {
        return rows[index];
    }

    public ReadOnlySpan<Position> OriginalVertices(int index)
    {
        return ReadOnlySpan<Position>.Empty;
    }

    public ReadOnlySpan<int> OriginalTriangles(int index)
    {
        return ReadOnlySpan<int>.Empty;
    }
}

/// <summary>静态场景成员独立集合模型；只记录包对象与其实际烘焙格。</summary>
internal sealed class StaticModel
{
    private readonly Dictionary<(long SceneId, long LocalId), HashSet<BakedCell>> objects =
        new Dictionary<(long SceneId, long LocalId), HashSet<BakedCell>>();

    public void Add(long sceneId, long localId, params BakedCell[] cells)
    {
        objects[(sceneId, localId)] = new HashSet<BakedCell>(cells);
    }

    public void Remove(long sceneId, long localId)
    {
        objects.Remove((sceneId, localId));
    }

    public HashSet<(long SceneId, long LocalId)> Expected(IReadOnlyList<BakedCell> attention)
    {
        HashSet<BakedCell> query = new HashSet<BakedCell>(attention);
        HashSet<(long SceneId, long LocalId)> result = new HashSet<(long SceneId, long LocalId)>();
        foreach (KeyValuePair<(long SceneId, long LocalId), HashSet<BakedCell>> pair in objects)
        {
            if (pair.Value.Overlaps(query))
            {
                result.Add(pair.Key);
            }
        }

        return result;
    }
}

/// <summary>静态索引公开计数器快照，用于核对动态操作不写静态桶。</summary>
internal sealed class StaticStateView
{
    public long Version { get; init; }

    public int EntityCount { get; init; }

    public int BucketCount { get; init; }

    public int LargeCount { get; init; }

    public long BucketAdds { get; init; }

    public long BucketRemoves { get; init; }

    public long LargeAdds { get; init; }

    public long LargeRemoves { get; init; }
}

/// <summary>静态索引快照采集与只读性断言。</summary>
internal static class StaticStateCapture
{
    public static StaticStateView Capture(StaticSpatialIndex index)
    {
        return new StaticStateView
        {
            Version = index.Version,
            EntityCount = index.EntityCount,
            BucketCount = index.BucketCount,
            LargeCount = index.LargeCount,
            BucketAdds = index.BucketAdds,
            BucketRemoves = index.BucketRemoves,
            LargeAdds = index.LargeAdds,
            LargeRemoves = index.LargeRemoves
        };
    }

    public static void RequireSame(StaticStateView before, StaticStateView after, string assertionId)
    {
        A07Assert.Equal(before.Version, after.Version, assertionId, "static version changed");
        A07Assert.Equal(before.EntityCount, after.EntityCount, assertionId, "static entity count changed");
        A07Assert.Equal(before.BucketCount, after.BucketCount, assertionId, "static bucket count changed");
        A07Assert.Equal(before.LargeCount, after.LargeCount, assertionId, "static large count changed");
        A07Assert.Equal(before.BucketAdds, after.BucketAdds, assertionId, "static bucket adds changed");
        A07Assert.Equal(before.BucketRemoves, after.BucketRemoves, assertionId, "static bucket removes changed");
        A07Assert.Equal(before.LargeAdds, after.LargeAdds, assertionId, "static large adds changed");
        A07Assert.Equal(before.LargeRemoves, after.LargeRemoves, assertionId, "static large removes changed");
    }
}

/// <summary>独立层决策期望值。</summary>
internal sealed class OracleDecision
{
    public long Version { get; init; }

    public LayerRouteStatus Status { get; init; }

    public DynamicRoute Route { get; init; }

    public bool RouteChanged { get; init; }

    public int FineCellCount { get; init; }

    public int CoarseCellCount { get; init; }

    public int AddedCells { get; init; }

    public int RemovedCells { get; init; }
}

/// <summary>集合真值模型中的单个已登记动态实体。</summary>
internal sealed class OracleEntity
{
    public OracleEntity(EntityHandle handle)
    {
        Handle = handle;
    }

    public EntityHandle Handle { get; }

    public HashSet<BakedCell> Coverage { get; set; } = new HashSet<BakedCell>();

    public HashSet<CellKey> RegisteredKeys { get; set; } = new HashSet<CellKey>();

    public DynamicRoute Route { get; set; }

    public int MinX { get; set; }

    public int MaxX { get; set; }

    public int MinZ { get; set; }

    public int MaxZ { get; set; }
}

/// <summary>
/// A07 独立集合真值：按实际细格覆盖与阈值独立推导路由、层键、包围证明、差量计数、
/// 反向桶成员和查询候选；不调用产品内部计算，也不复制作者自测期望。
/// </summary>
internal sealed class A07Oracle
{
    private readonly Dictionary<EntityHandle, OracleEntity> entities = new Dictionary<EntityHandle, OracleEntity>();
    private readonly Dictionary<CellKey, HashSet<EntityHandle>> buckets = new Dictionary<CellKey, HashSet<EntityHandle>>();
    private readonly HashSet<EntityHandle> knownHandles = new HashSet<EntityHandle>();
    private readonly HashSet<CellKey> knownKeys = new HashSet<CellKey>();

    public A07Oracle(WorldSession owner, LayerPolicy policy)
    {
        Owner = owner;
        Policy = policy;
    }

    public WorldSession Owner { get; }

    public LayerPolicy Policy { get; }

    public long Version { get; private set; }

    public long BucketAdds { get; private set; }

    public long BucketRemoves { get; private set; }

    public long RouteMigrations { get; private set; }

    public int EntityCount => entities.Count;

    public int BucketCount => buckets.Count;

    public int FineEntityCount => CountRoute(DynamicRoute.Fine);

    public int CoarseEntityCount => CountRoute(DynamicRoute.Coarse);

    public int LargeEntityCount => CountRoute(DynamicRoute.Large);

    public IEnumerable<EntityHandle> KnownHandles => knownHandles;

    public IEnumerable<CellKey> KnownKeys => knownKeys;

    public static int FloorDiv(int value, int ratio)
    {
        int quotient = value / ratio;
        int remainder = value % ratio;
        return remainder < 0 ? quotient - 1 : quotient;
    }

    public static HashSet<BakedCell> CoverageOf(params BakedCell[] cells)
    {
        return new HashSet<BakedCell>(cells);
    }

    public bool TryGetRoute(EntityHandle handle, out DynamicRoute route)
    {
        if (entities.TryGetValue(handle, out OracleEntity? entity))
        {
            route = entity.Route;
            return true;
        }

        route = DynamicRoute.None;
        return false;
    }

    public IReadOnlyCollection<EntityHandle> BucketMembers(CellKey cell)
    {
        if (buckets.TryGetValue(cell, out HashSet<EntityHandle>? members))
        {
            return members;
        }

        return Array.Empty<EntityHandle>();
    }

    public OracleDecision Apply(EntityHandle entity, IReadOnlyList<BakedCell> coverage)
    {
        knownHandles.Add(entity);
        HashSet<BakedCell> coverageSet = new HashSet<BakedCell>(coverage);
        HashSet<CellKey> coarseKeys = new HashSet<CellKey>();
        int minX = int.MaxValue;
        int maxX = int.MinValue;
        int minZ = int.MaxValue;
        int maxZ = int.MinValue;
        for (int index = 0; index < coverage.Count; index++)
        {
            BakedCell cell = coverage[index];
            minX = Math.Min(minX, cell.X);
            maxX = Math.Max(maxX, cell.X);
            minZ = Math.Min(minZ, cell.Z);
            maxZ = Math.Max(maxZ, cell.Z);
            coarseKeys.Add(new CellKey(IndexLayer.Coarse, FloorDiv(cell.X, Policy.CoarseRatio), FloorDiv(cell.Z, Policy.CoarseRatio)));
        }

        int fineCount = coverageSet.Count;
        int coarseCount = coarseKeys.Count;
        DynamicRoute route;
        HashSet<CellKey> targetKeys = new HashSet<CellKey>();
        if (fineCount <= Policy.FineCellLimit)
        {
            route = DynamicRoute.Fine;
            foreach (BakedCell cell in coverageSet)
            {
                targetKeys.Add(new CellKey(IndexLayer.Fine, cell.X, cell.Z));
            }
        }
        else if (coarseCount <= Policy.CoarseCellLimit)
        {
            route = DynamicRoute.Coarse;
            targetKeys = coarseKeys;
        }
        else
        {
            route = DynamicRoute.Large;
            targetKeys.Add(new CellKey(IndexLayer.Large, 0, 0));
        }

        bool hadEntity = entities.TryGetValue(entity, out OracleEntity? existing);
        HashSet<CellKey> oldKeys = hadEntity ? existing!.RegisteredKeys : new HashSet<CellKey>();
        List<CellKey> added = new List<CellKey>();
        List<CellKey> removed = new List<CellKey>();
        foreach (CellKey key in targetKeys)
        {
            if (!oldKeys.Contains(key))
            {
                added.Add(key);
            }
        }

        foreach (CellKey key in oldKeys)
        {
            if (!targetKeys.Contains(key))
            {
                removed.Add(key);
            }
        }

        LayerRouteStatus status = added.Count == 0 && removed.Count == 0
            ? LayerRouteStatus.Unchanged
            : LayerRouteStatus.Applied;
        bool routeChanged = hadEntity && existing!.Route != route;
        if (added.Count > 0 || removed.Count > 0)
        {
            Version++;
            BucketAdds += added.Count;
            BucketRemoves += removed.Count;
            foreach (CellKey key in removed)
            {
                HashSet<EntityHandle> members = buckets[key];
                members.Remove(entity);
                if (members.Count == 0)
                {
                    buckets.Remove(key);
                }
            }

            foreach (CellKey key in added)
            {
                if (!buckets.TryGetValue(key, out HashSet<EntityHandle>? members))
                {
                    members = new HashSet<EntityHandle>();
                    buckets.Add(key, members);
                }

                members.Add(entity);
            }
        }

        if (routeChanged)
        {
            RouteMigrations++;
        }

        OracleEntity target;
        if (hadEntity && existing != null)
        {
            target = existing;
        }
        else
        {
            target = new OracleEntity(entity);
            entities.Add(entity, target);
        }

        target.Route = route;
        target.RegisteredKeys = targetKeys;
        target.Coverage = coverageSet;
        target.MinX = minX;
        target.MaxX = maxX;
        target.MinZ = minZ;
        target.MaxZ = maxZ;
        foreach (CellKey key in oldKeys)
        {
            knownKeys.Add(key);
        }

        foreach (CellKey key in targetKeys)
        {
            knownKeys.Add(key);
        }

        return new OracleDecision
        {
            Version = Version,
            Status = status,
            Route = route,
            RouteChanged = routeChanged,
            FineCellCount = fineCount,
            CoarseCellCount = coarseCount,
            AddedCells = added.Count,
            RemovedCells = removed.Count
        };
    }

    public OracleDecision Remove(EntityHandle entity)
    {
        knownHandles.Add(entity);
        if (!entities.TryGetValue(entity, out OracleEntity? existing))
        {
            return new OracleDecision
            {
                Version = Version,
                Status = LayerRouteStatus.Unchanged,
                Route = DynamicRoute.None,
                RouteChanged = false,
                FineCellCount = 0,
                CoarseCellCount = 0,
                AddedCells = 0,
                RemovedCells = 0
            };
        }

        int removedCount = existing.RegisteredKeys.Count;
        foreach (CellKey key in existing.RegisteredKeys)
        {
            HashSet<EntityHandle> members = buckets[key];
            members.Remove(entity);
            if (members.Count == 0)
            {
                buckets.Remove(key);
            }

            knownKeys.Add(key);
        }

        entities.Remove(entity);
        Version++;
        BucketRemoves += removedCount;
        return new OracleDecision
        {
            Version = Version,
            Status = LayerRouteStatus.Applied,
            Route = DynamicRoute.None,
            RouteChanged = true,
            FineCellCount = 0,
            CoarseCellCount = 0,
            AddedCells = 0,
            RemovedCells = removedCount
        };
    }

    public HashSet<EntityHandle> ExpectedDynamicCandidates(IReadOnlyList<BakedCell> attention)
    {
        HashSet<EntityHandle> result = new HashSet<EntityHandle>();
        HashSet<BakedCell> attentionSet = new HashSet<BakedCell>(attention);
        HashSet<CellKey> coarseAttention = new HashSet<CellKey>();
        for (int index = 0; index < attention.Count; index++)
        {
            BakedCell cell = attention[index];
            coarseAttention.Add(new CellKey(IndexLayer.Coarse, FloorDiv(cell.X, Policy.CoarseRatio), FloorDiv(cell.Z, Policy.CoarseRatio)));
        }

        foreach (OracleEntity entity in entities.Values)
        {
            switch (entity.Route)
            {
                case DynamicRoute.Fine:
                {
                    if (entity.Coverage.Overlaps(attentionSet))
                    {
                        result.Add(entity.Handle);
                    }

                    break;
                }

                case DynamicRoute.Coarse:
                {
                    foreach (CellKey key in coarseAttention)
                    {
                        if (entity.RegisteredKeys.Contains(key))
                        {
                            result.Add(entity.Handle);
                            break;
                        }
                    }

                    break;
                }

                case DynamicRoute.Large:
                {
                    for (int index = 0; index < attention.Count; index++)
                    {
                        BakedCell cell = attention[index];
                        if (cell.X >= entity.MinX && cell.X <= entity.MaxX && cell.Z >= entity.MinZ && cell.Z <= entity.MaxZ)
                        {
                            result.Add(entity.Handle);
                            break;
                        }
                    }

                    break;
                }

                default:
                    break;
            }
        }

        return result;
    }

    public HashSet<EntityHandle> RequiredActualHits(IReadOnlyList<BakedCell> attention)
    {
        HashSet<EntityHandle> result = new HashSet<EntityHandle>();
        HashSet<BakedCell> attentionSet = new HashSet<BakedCell>(attention);
        foreach (OracleEntity entity in entities.Values)
        {
            if (entity.Coverage.Overlaps(attentionSet))
            {
                result.Add(entity.Handle);
            }
        }

        return result;
    }

    private int CountRoute(DynamicRoute route)
    {
        int count = 0;
        foreach (OracleEntity entity in entities.Values)
        {
            if (entity.Route == route)
            {
                count++;
            }
        }

        return count;
    }
}

/// <summary>独立断言库：集合、决策、容量拒绝、快照原子性与只读产品状态核对。</summary>
internal static class A07Checks
{
    public static void RequireDistinct<T>(IReadOnlyList<T> actual, string assertionId, string label)
    {
        HashSet<T> seen = new HashSet<T>();
        for (int index = 0; index < actual.Count; index++)
        {
            if (!seen.Add(actual[index]))
            {
                throw new A07AssertionException(assertionId, label + " duplicate value " + actual[index]);
            }
        }
    }

    public static void RequireNoMissing<T>(IEnumerable<T> required, IReadOnlyList<T> actual, string assertionId, string label)
    {
        HashSet<T> actualSet = new HashSet<T>(actual);
        foreach (T item in required)
        {
            if (!actualSet.Contains(item))
            {
                throw new A07AssertionException(assertionId, label + " missing value " + item);
            }
        }
    }

    public static void RequireSetEqual<T>(IEnumerable<T> expected, IReadOnlyList<T> actual, string assertionId, string label)
    {
        RequireDistinct(actual, assertionId, label);
        HashSet<T> expectedSet = new HashSet<T>(expected);
        HashSet<T> actualSet = new HashSet<T>(actual);
        if (expectedSet.Count != actualSet.Count)
        {
            throw new A07AssertionException(
                assertionId,
                label + " size expected=" + expectedSet.Count + " actual=" + actualSet.Count);
        }

        foreach (T item in expectedSet)
        {
            if (!actualSet.Contains(item))
            {
                throw new A07AssertionException(assertionId, label + " missing value " + item);
            }
        }
    }

    public static void RequireBucketMembers(
        IEnumerable<EntityHandle> expected,
        IReadOnlyList<EntityHandle> actual,
        string assertionId,
        string label)
    {
        RequireSetEqual(expected, actual, assertionId, label);
    }

    public static void RequireRoute(DynamicRoute actual, DynamicRoute expected, string assertionId, string label)
    {
        A07Assert.Equal(expected, actual, assertionId, label);
    }

    public static void RequireCoverageCounts(
        int fineCount,
        int coarseCount,
        int expectedFine,
        int expectedCoarse,
        string assertionId,
        string label)
    {
        A07Assert.Equal(expectedFine, fineCount, assertionId, label + " fine count");
        A07Assert.Equal(expectedCoarse, coarseCount, assertionId, label + " coarse count");
    }

    public static void RequireDecision(OracleDecision expected, LayerDecision actual, string assertionId)
    {
        A07Assert.Equal(expected.Version, actual.Version, assertionId, "decision version");
        A07Assert.Equal(expected.Status, actual.Status, assertionId, "decision status");
        A07Assert.Equal(expected.Route, actual.Route, assertionId, "decision route");
        A07Assert.Equal(expected.RouteChanged, actual.RouteChanged, assertionId, "decision route changed");
        A07Assert.Equal(expected.FineCellCount, actual.FineCellCount, assertionId, "decision fine count");
        A07Assert.Equal(expected.CoarseCellCount, actual.CoarseCellCount, assertionId, "decision coarse count");
        A07Assert.Equal(expected.AddedCells, actual.AddedCells, assertionId, "decision added cells");
        A07Assert.Equal(expected.RemovedCells, actual.RemovedCells, assertionId, "decision removed cells");
    }

    public static void VerifyRouterState(DynamicLayerRouter router, A07Oracle oracle, string assertionId)
    {
        A07Assert.Equal(oracle.Version, router.Version, assertionId, "router version");
        A07Assert.Equal(oracle.BucketAdds, router.BucketAdds, assertionId, "router bucket adds");
        A07Assert.Equal(oracle.BucketRemoves, router.BucketRemoves, assertionId, "router bucket removes");
        A07Assert.Equal(oracle.BucketCount, router.BucketCount, assertionId, "router bucket count");
        A07Assert.Equal(oracle.EntityCount, router.EntityCount, assertionId, "router entity count");
        A07Assert.Equal(oracle.FineEntityCount, router.FineEntityCount, assertionId, "router fine entity count");
        A07Assert.Equal(oracle.CoarseEntityCount, router.CoarseEntityCount, assertionId, "router coarse entity count");
        A07Assert.Equal(oracle.LargeEntityCount, router.LargeEntityCount, assertionId, "router large entity count");
        A07Assert.Equal(oracle.RouteMigrations, router.RouteMigrations, assertionId, "router route migrations");
        foreach (EntityHandle handle in oracle.KnownHandles)
        {
            bool expectedFound = oracle.TryGetRoute(handle, out DynamicRoute expectedRoute);
            bool actualFound = router.TryGetRoute(handle, out DynamicRoute actualRoute);
            A07Assert.Equal(expectedFound, actualFound, assertionId, "route presence for " + handle);
            if (expectedFound)
            {
                RequireRoute(actualRoute, expectedRoute, assertionId, "route for " + handle);
            }
            else
            {
                A07Assert.Equal(DynamicRoute.None, actualRoute, assertionId, "unregistered handle route for " + handle);
            }
        }

        foreach (CellKey key in oracle.KnownKeys)
        {
            List<EntityHandle> actualMembers = RouterStateCapture.ReadBucket(router, key);
            RequireBucketMembers(oracle.BucketMembers(key), actualMembers, assertionId, "bucket " + key);
        }
    }

    public static void RequireCapacityRejected(
        LayerQueryResult result,
        long expectedMembershipVersion,
        long expectedStaticVersion,
        int expectedDynamicRequired,
        int expectedStaticRequired,
        IReadOnlyList<EntityHandle> dynamicBefore,
        IReadOnlyList<EntityHandle> dynamicAfter,
        IReadOnlyList<StaticKey> staticBefore,
        IReadOnlyList<StaticKey> staticAfter,
        string assertionId)
    {
        A07Assert.Equal(LayerQueryStatus.InsufficientCapacity, result.Status, assertionId, "capacity status");
        A07Assert.Equal(expectedMembershipVersion, result.MembershipVersion, assertionId, "capacity membership version");
        A07Assert.Equal(expectedStaticVersion, result.StaticVersion, assertionId, "capacity static version");
        A07Assert.Equal(expectedDynamicRequired, result.DynamicRequired, assertionId, "capacity dynamic required");
        A07Assert.Equal(expectedStaticRequired, result.StaticRequired, assertionId, "capacity static required");
        A07Assert.Equal(0, result.DynamicWritten, assertionId, "capacity dynamic written");
        A07Assert.Equal(0, result.StaticWritten, assertionId, "capacity static written");
        A07Assert.Equal(dynamicBefore.Count, dynamicAfter.Count, assertionId, "capacity dynamic buffer length");
        A07Assert.Equal(staticBefore.Count, staticAfter.Count, assertionId, "capacity static buffer length");
        for (int index = 0; index < dynamicBefore.Count; index++)
        {
            A07Assert.Equal(dynamicBefore[index], dynamicAfter[index], assertionId, "capacity dynamic buffer untouched");
        }

        for (int index = 0; index < staticBefore.Count; index++)
        {
            A07Assert.Equal(staticBefore[index], staticAfter[index], assertionId, "capacity static buffer untouched");
        }
    }
}

/// <summary>路由器公开状态快照，用于失败原子性及失败后无副作用核对。</summary>
internal sealed class RouterStateView
{
    public long Version { get; init; }

    public long BucketAdds { get; init; }

    public long BucketRemoves { get; init; }

    public long RouteMigrations { get; init; }

    public int BucketCount { get; init; }

    public int EntityCount { get; init; }

    public int FineEntityCount { get; init; }

    public int CoarseEntityCount { get; init; }

    public int LargeEntityCount { get; init; }

    public Dictionary<EntityHandle, DynamicRoute?> Routes { get; init; } = new Dictionary<EntityHandle, DynamicRoute?>();

    public Dictionary<CellKey, List<EntityHandle>> Buckets { get; init; } = new Dictionary<CellKey, List<EntityHandle>>();
}

/// <summary>路由器状态采集、桶读取与原子性比较。</summary>
internal static class RouterStateCapture
{
    public static List<EntityHandle> ReadBucket(DynamicLayerRouter router, CellKey key)
    {
        int capacity = 1;
        while (true)
        {
            EntityHandle[] buffer = new EntityHandle[capacity];
            CellReadResult result = router.ReadCell(key, buffer);
            if (result.Status == CellReadStatus.Complete)
            {
                List<EntityHandle> list = new List<EntityHandle>(result.Written);
                for (int index = 0; index < result.Written; index++)
                {
                    list.Add(buffer[index]);
                }

                return list;
            }

            if (result.Status == CellReadStatus.InsufficientCapacity)
            {
                capacity = result.Required;
                continue;
            }

            throw new A07AssertionException("A07-F04-LAYER-ISOLATION", "ReadCell invalid cell " + key);
        }
    }

    public static RouterStateView Capture(DynamicLayerRouter router, A07Oracle oracle, params EntityHandle[] extraHandles)
    {
        RouterStateView view = new RouterStateView
        {
            Version = router.Version,
            BucketAdds = router.BucketAdds,
            BucketRemoves = router.BucketRemoves,
            RouteMigrations = router.RouteMigrations,
            BucketCount = router.BucketCount,
            EntityCount = router.EntityCount,
            FineEntityCount = router.FineEntityCount,
            CoarseEntityCount = router.CoarseEntityCount,
            LargeEntityCount = router.LargeEntityCount
        };
        foreach (EntityHandle handle in oracle.KnownHandles)
        {
            view.Routes[handle] = router.TryGetRoute(handle, out DynamicRoute route) ? route : (DynamicRoute?)null;
        }

        for (int index = 0; index < extraHandles.Length; index++)
        {
            EntityHandle handle = extraHandles[index];
            view.Routes[handle] = router.TryGetRoute(handle, out DynamicRoute route) ? route : (DynamicRoute?)null;
        }

        foreach (CellKey key in oracle.KnownKeys)
        {
            view.Buckets[key] = ReadBucket(router, key);
        }

        return view;
    }

    public static void RequireSame(RouterStateView before, RouterStateView after, string assertionId)
    {
        A07Assert.Equal(before.Version, after.Version, assertionId, "snapshot version");
        A07Assert.Equal(before.BucketAdds, after.BucketAdds, assertionId, "snapshot bucket adds");
        A07Assert.Equal(before.BucketRemoves, after.BucketRemoves, assertionId, "snapshot bucket removes");
        A07Assert.Equal(before.RouteMigrations, after.RouteMigrations, assertionId, "snapshot route migrations");
        A07Assert.Equal(before.BucketCount, after.BucketCount, assertionId, "snapshot bucket count");
        A07Assert.Equal(before.EntityCount, after.EntityCount, assertionId, "snapshot entity count");
        A07Assert.Equal(before.FineEntityCount, after.FineEntityCount, assertionId, "snapshot fine count");
        A07Assert.Equal(before.CoarseEntityCount, after.CoarseEntityCount, assertionId, "snapshot coarse count");
        A07Assert.Equal(before.LargeEntityCount, after.LargeEntityCount, assertionId, "snapshot large count");
        RequireSetEqual(before.Routes.Keys, after.Routes.Keys, assertionId, "snapshot route keys");
        foreach (KeyValuePair<EntityHandle, DynamicRoute?> pair in before.Routes)
        {
            A07Assert.True(after.Routes.TryGetValue(pair.Key, out DynamicRoute? actual), assertionId, "snapshot missing route " + pair.Key);
            A07Assert.Equal(pair.Value, actual, assertionId, "snapshot route for " + pair.Key);
        }

        HashSet<CellKey> keys = new HashSet<CellKey>(before.Buckets.Keys);
        foreach (CellKey key in after.Buckets.Keys)
        {
            keys.Add(key);
        }

        foreach (CellKey key in keys)
        {
            List<EntityHandle> beforeMembers = before.Buckets.TryGetValue(key, out List<EntityHandle>? left)
                ? left
                : new List<EntityHandle>();
            List<EntityHandle> afterMembers = after.Buckets.TryGetValue(key, out List<EntityHandle>? right)
                ? right
                : new List<EntityHandle>();
            A07Checks.RequireSetEqual(beforeMembers, afterMembers, assertionId, "snapshot bucket " + key);
        }
    }

    private static void RequireSetEqual<T>(IEnumerable<T> expected, IEnumerable<T> actual, string assertionId, string label)
    {
        List<T> actualList = new List<T>();
        foreach (T item in actual)
        {
            actualList.Add(item);
        }

        A07Checks.RequireSetEqual(expected, actualList, assertionId, label);
    }
}
