using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using WorldSpatial.V1.Contracts;
using WorldSpatial.V1.Membership.Delta;
using WorldSpatial.V1.Ports;
using WorldSpatial.V1.StaticIndex;

[assembly: System.Runtime.CompilerServices.InternalsVisibleTo("WorldSpatial.A23")]
[assembly: System.Runtime.CompilerServices.InternalsVisibleTo("WorldSpatial.A24")]

namespace WorldSpatial.V1.Membership.LayerRouter;

/// <summary>
/// 单世界单写者的动态层路由器：按可配置阈值给每个实体选择唯一 Fine/Coarse/Large 路径，
/// 以完整实际覆盖原子迁移并复用 A06 差量成员索引维护反向桶，提供与 A04 静态索引合并的
/// 去重查询和容量不足拒绝；不发布观察者事件、不拥有位姿或身份发号职责。
/// </summary>
public sealed class DynamicLayerRouter
{
    private static readonly CellKey largeCell = new CellKey(IndexLayer.Large, 0, 0);

    private readonly WorldSession owner;
    private readonly LayerPolicy policy;
    private readonly CellMembershipIndex membership;
    private readonly Dictionary<EntityHandle, RouteEntry> routes = new();
    private readonly HashSet<BakedCell> scratchFine = new();
    private readonly HashSet<CellKey> scratchCoarse = new();
    private readonly List<CellKey> scratchKeys = new();
    private readonly HashSet<EntityHandle> scratchDynamic = new();
    private readonly HashSet<StaticKey> scratchStatic = new();
    private readonly HashSet<CellKey> scratchReadCoarse = new();
    private EntityHandle[] cellScratch = Array.Empty<EntityHandle>();
    private long routeMigrations;
    private readonly Dictionary<EntityHandle, RouteEntry?> routeBefore = new();
    private bool routeTransactionActive;
    private long previousRouteMigrations;

    /// <summary>创建仅属于指定世界会话的路由器；世界会话无效或阈值策略无效时抛出参数越界。</summary>
    public DynamicLayerRouter(WorldSession owner, LayerPolicy policy)
    {
        if (owner.WorldId <= 0 || owner.SessionId <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(owner));
        }

        if (policy.FineCellLimit < 0 || policy.CoarseCellLimit < 0 || policy.CoarseRatio <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(policy));
        }

        this.owner = owner;
        this.policy = policy;
        membership = new CellMembershipIndex(owner);
    }

    /// <summary>开启本路由与其独立A06索引的同一事务，仅首次记录触及完整柄的旧路线。</summary>
    internal void BeginRouteTransaction()
    {
        if (routeTransactionActive)
        {
            throw new InvalidOperationException("A route transaction is already active.");
        }

        membership.BeginMembershipTransaction();
        previousRouteMigrations = routeMigrations;
        routeTransactionActive = true;
    }

    /// <summary>调用方确认真实A07写入成功后释放局部路线及成员账。</summary>
    internal void CompleteRouteTransaction()
    {
        RequireRouteTransaction();
        membership.CompleteMembershipTransaction();
        routeBefore.Clear();
        routeTransactionActive = false;
    }

    /// <summary>撤销本批真实A06成员变化和路线写入，恢复旧外包证明与迁移次数。</summary>
    internal void RollbackRouteTransaction()
    {
        RequireRouteTransaction();
        try
        {
            membership.RollbackMembershipTransaction();
        }
        finally
        {
            foreach (KeyValuePair<EntityHandle, RouteEntry?> entry in routeBefore)
            {
#if C2_ATOMIC_TEST
                global::WorldSpatial.V1.Contracts.X07StructureDiagnostics.Count("New.Visit.Entity.DynamicLayerRouter.89", 1);
#endif
                if (!entry.Value.HasValue)
                {
                    routes.Remove(entry.Key);
                }
            }

            foreach (KeyValuePair<EntityHandle, RouteEntry?> entry in routeBefore)
            {
#if C2_ATOMIC_TEST
                global::WorldSpatial.V1.Contracts.X07StructureDiagnostics.Count("New.Visit.Entity.DynamicLayerRouter.97", 1);
#endif
                if (entry.Value.HasValue)
                {
                    routes[entry.Key] = entry.Value.Value;
                }
            }

            routeMigrations = previousRouteMigrations;
            routeBefore.Clear();
            routeTransactionActive = false;
        }
    }

    private void RequireRouteTransaction()
    {
        if (!routeTransactionActive)
        {
            throw new InvalidOperationException("No active route transaction.");
        }
    }

    private void RememberRoute(EntityHandle entity, bool hadRoute, RouteEntry previous)
    {
        if (routeTransactionActive && !routeBefore.ContainsKey(entity))
        {
            routeBefore.Add(entity, hadRoute ? previous : null);
#if C2_ATOMIC_TEST
            global::WorldSpatial.V1.Contracts.X07StructureDiagnostics.Count("Spatial.Journal.Route", 1);
#endif
        }
    }

    /// <summary>本路由器校验句柄与本世界静态索引所用的世界会话。</summary>
    public WorldSession Owner => owner;

    /// <summary>当前生效的阈值策略。</summary>
    public LayerPolicy Policy => policy;

    /// <summary>成员索引当前已发布版本；仅实际成员改变或移除时递增。</summary>
    public long Version => membership.Version;

    /// <summary>实际写入反向桶的成员新增累计。</summary>
    public long BucketAdds => membership.BucketAdds;

    /// <summary>实际从反向桶移除的成员累计。</summary>
    public long BucketRemoves => membership.BucketRemoves;

    /// <summary>当前非空反向桶数量（含 Fine、Coarse 与 Large 代表格）。</summary>
    public int BucketCount => membership.BucketCount;

    /// <summary>当前拥有有效路径的实体数量。</summary>
    public int EntityCount => routes.Count;

    /// <summary>反向桶读取探测累计，用于核对查询只定位相关格。</summary>
    public long BucketVisits => membership.BucketVisits;

    /// <summary>已在两个有效动态路径之间迁移的累计次数；首次登记与移除不计。</summary>
    public long RouteMigrations => routeMigrations;

    /// <summary>当前走 Fine 路径的实体数量。</summary>
    public int FineEntityCount => CountRoute(DynamicRoute.Fine);

    /// <summary>当前走 Coarse 路径的实体数量。</summary>
    public int CoarseEntityCount => CountRoute(DynamicRoute.Coarse);

    /// <summary>当前走 Large 路径的实体数量。</summary>
    public int LargeEntityCount => CountRoute(DynamicRoute.Large);

    /// <summary>同步单个实际格时，路线、四至和当前代正式成员必须同时吻合。</summary>
    internal bool HasCurrentSingleFine(EntityHandle entity, int x, int z)
    {
        return policy.FineCellLimit > 0 && IsOwned(entity) && routes.TryGetValue(entity, out RouteEntry entry)
            && entry.Route == DynamicRoute.Fine && entry.MinX == x && entry.MaxX == x
            && entry.MinZ == z && entry.MaxZ == z
            && membership.HasCurrentSingleMember(entity, new CellKey(IndexLayer.Fine, x, z));
    }

    /// <summary>仅复用当前策略下仍属于 Fine 且成员与查询范围完全一致的有序覆盖。</summary>
    internal bool HasCurrentMultiFine(EntityHandle entity, ReadOnlySpan<CellKey> cells, IndexLayer sourceLayer)
    {
        if (cells.Length < 2 || cells.Length > policy.FineCellLimit || !IsOwned(entity)
            || !routes.TryGetValue(entity, out RouteEntry entry) || entry.Route != DynamicRoute.Fine
            || entry.MinX != cells[0].X || entry.MaxX != cells[^1].X)
        {
            return false;
        }
        // 成员核验同时证明 X、Z 字典序。Z 范围必须跨所有列计算。
        int minZ = cells[0].Z;
        int maxZ = minZ;
        for (int i = 1; i < cells.Length; i++)
        {
            minZ = Math.Min(minZ, cells[i].Z);
            maxZ = Math.Max(maxZ, cells[i].Z);
        }
        return entry.MinZ == minZ && entry.MaxZ == maxZ
            && membership.HasCurrentOrderedFineMembers(entity, cells, sourceLayer);
    }

    /// <summary>
    /// 按完整实际细格覆盖与当前阈值选择唯一正式路径并原子更新成员：
    /// 先用完整覆盖计数，Fine 超限时用同一覆盖映射完整粗格尝试 Coarse，仍超限则走 Large 并保存保守外包证明；
    /// 任何路径都不截断覆盖集；输入为空、重复格、无效句柄或旧世代时状态保持不变并返回对应失败类别。
    /// </summary>
    public LayerDecision ApplyCoverage(EntityHandle entity, ReadOnlySpan<BakedCell> coverage)
    {
        if (!IsOwned(entity))
        {
            return FailureDecision(LayerRouteStatus.InvalidHandle, entity);
        }

        if (coverage.IsEmpty)
        {
            return FailureDecision(LayerRouteStatus.InvalidInput, entity);
        }

        // 单格不会重复，映射到粗层后仍恰好一格。只在 Fine 可用时省去两套临时集。
        if (coverage.Length == 1 && policy.FineCellLimit > 0)
        {
            BakedCell cell = coverage[0];
            scratchKeys.Clear();
            scratchKeys.Add(new CellKey(IndexLayer.Fine, cell.X, cell.Z));
            RouteEntry single = new RouteEntry(DynamicRoute.Fine, cell.X, cell.X, cell.Z, cell.Z);
            return CommitCoverage(entity, single, 1, 1);
        }

        scratchFine.Clear();
        int minX = int.MaxValue;
        int maxX = int.MinValue;
        int minZ = int.MaxValue;
        int maxZ = int.MinValue;
        for (int i = 0; i < coverage.Length; i++)
        {
#if C2_ATOMIC_TEST
            global::WorldSpatial.V1.Contracts.X07StructureDiagnostics.Count("Legacy.Visit.Local.DynamicLayerRouter.185", 1);
#endif
            BakedCell cell = coverage[i];
            if (!scratchFine.Add(cell))
            {
                return FailureDecision(LayerRouteStatus.InvalidInput, entity);
            }

            minX = Math.Min(minX, cell.X);
            maxX = Math.Max(maxX, cell.X);
            minZ = Math.Min(minZ, cell.Z);
            maxZ = Math.Max(maxZ, cell.Z);
        }

        scratchCoarse.Clear();
        foreach (BakedCell cell in scratchFine)
        {
#if C2_ATOMIC_TEST
            global::WorldSpatial.V1.Contracts.X07StructureDiagnostics.Count("Legacy.Visit.Cell.DynamicLayerRouter.200", 1);
#endif
            CellKey coarse = new CellKey(
                IndexLayer.Coarse,
                FloorDiv(cell.X, policy.CoarseRatio),
                FloorDiv(cell.Z, policy.CoarseRatio));
            scratchCoarse.Add(coarse);
        }

        int fineCount = scratchFine.Count;
        int coarseCount = scratchCoarse.Count;
        scratchKeys.Clear();
        DynamicRoute route;
        if (fineCount <= policy.FineCellLimit)
        {
            route = DynamicRoute.Fine;
            foreach (BakedCell cell in scratchFine)
            {
#if C2_ATOMIC_TEST
                global::WorldSpatial.V1.Contracts.X07StructureDiagnostics.Count("Legacy.Visit.Cell.DynamicLayerRouter.216", 1);
#endif
                scratchKeys.Add(new CellKey(IndexLayer.Fine, cell.X, cell.Z));
            }
        }
        else if (coarseCount <= policy.CoarseCellLimit)
        {
            route = DynamicRoute.Coarse;
            foreach (CellKey cell in scratchCoarse)
            {
#if C2_ATOMIC_TEST
                global::WorldSpatial.V1.Contracts.X07StructureDiagnostics.Count("Legacy.Visit.Cell.DynamicLayerRouter.224", 1);
#endif
                scratchKeys.Add(cell);
            }
        }
        else
        {
            route = DynamicRoute.Large;
            scratchKeys.Add(largeCell);
        }

        return CommitCoverage(entity, new RouteEntry(route, minX, maxX, minZ, maxZ), fineCount, coarseCount);
    }

    /// <summary>按已选路线提交暂存格键，成员写入成功后才记录路线前像并更新迁移次数。</summary>
    private LayerDecision CommitCoverage(EntityHandle entity, RouteEntry next, int fineCount, int coarseCount)
    {
        MembershipUpdate update = membership.SetMembership(entity, CollectionsMarshal.AsSpan(scratchKeys));
        LayerRouteStatus status = MapStatus(update.Status);
        if (status != LayerRouteStatus.Applied && status != LayerRouteStatus.Unchanged)
        {
            DynamicRoute current = routes.TryGetValue(entity, out RouteEntry failed) ? failed.Route : DynamicRoute.None;
            return new LayerDecision(update.Version, status, current, false, 0, 0, 0, 0);
        }

        bool hadRoute = routes.TryGetValue(entity, out RouteEntry previous);
        bool routeChanged = hadRoute && previous.Route != next.Route;
        // Large 的代表格不变时，查询所用的实际格范围仍可能移动。
        bool unchanged = status == LayerRouteStatus.Unchanged && hadRoute && previous.Route == next.Route
            && previous.MinX == next.MinX && previous.MaxX == next.MaxX
            && previous.MinZ == next.MinZ && previous.MaxZ == next.MaxZ;
        if (!unchanged)
        {
            if (routeChanged)
            {
                routeMigrations++;
            }

            routes[entity] = next;
        }

        return new LayerDecision(
            update.Version,
            status,
            next.Route,
            routeChanged,
            fineCount,
            coarseCount,
            update.AddedCount,
            update.RemovedCount);
    }

    /// <summary>移除实体当前有效路径及全部成员；旧世代拒绝，无有效路径时返回 Unchanged 且不改版本。</summary>
    public LayerDecision Remove(EntityHandle entity)
    {
        if (!IsOwned(entity))
        {
            return FailureDecision(LayerRouteStatus.InvalidHandle, entity);
        }

        bool hadRoute = routes.TryGetValue(entity, out RouteEntry previous);
        MembershipUpdate update = membership.ClearMembership(entity);
        LayerRouteStatus status = MapStatus(update.Status);
        if (status != LayerRouteStatus.Applied && status != LayerRouteStatus.Unchanged)
        {
            return new LayerDecision(
                update.Version,
                status,
                hadRoute ? previous.Route : DynamicRoute.None,
                false,
                0,
                0,
                0,
                0);
        }

        if (hadRoute)
        {
            routes.Remove(entity);
        }

        return new LayerDecision(
            update.Version,
            status,
            DynamicRoute.None,
            hadRoute,
            0,
            0,
            update.AddedCount,
            update.RemovedCount);
    }

    /// <summary>读取实体当前唯一有效动态路径；未登记、已移除或失败句柄返回 false 与 None。</summary>
    public bool TryGetRoute(EntityHandle entity, out DynamicRoute route)
    {
        if (routes.TryGetValue(entity, out RouteEntry entry))
        {
            route = entry.Route;
            return true;
        }

        route = DynamicRoute.None;
        return false;
    }

    /// <summary>只读查看单个层/XZ 格的正式成员，透传 A06 原子读取语义；不暴露可绕过路由的写入入口。</summary>
    public CellReadResult ReadCell(CellKey cell, Span<EntityHandle> destination)
    {
        return membership.ReadCell(cell, destination);
    }

    /// <summary>
    /// 对关注细格执行动静联合查询：动态候选为 Fine 命中格、Coarse 映射命中格与保守外包命中的 Large 实体，
    /// 静态候选来自给定同世界 A04 索引；每类按稳定身份去重。任一目标缓冲不足时返回 InsufficientCapacity，
    /// 报告所需容量且两个目标缓冲都不写入，避免把残缺结果当作完整候选。
    /// </summary>
    public LayerQueryResult Query(
        ReadOnlySpan<BakedCell> attentionCells,
        StaticSpatialIndex staticIndex,
        Span<EntityHandle> dynamicDestination,
        Span<StaticKey> staticDestination)
    {
        if (staticIndex is null)
        {
            throw new ArgumentNullException(nameof(staticIndex));
        }

        long membershipVersion = membership.Version;
        long staticVersion = staticIndex.Version;
        if (staticIndex.Owner != owner)
        {
            return new LayerQueryResult(LayerQueryStatus.InvalidInput, membershipVersion, staticVersion, 0, 0, 0, 0);
        }

        scratchDynamic.Clear();
        scratchStatic.Clear();
        if (attentionCells.IsEmpty)
        {
            return new LayerQueryResult(LayerQueryStatus.Complete, membershipVersion, staticVersion, 0, 0, 0, 0);
        }

        scratchReadCoarse.Clear();
        for (int i = 0; i < attentionCells.Length; i++)
        {
#if C2_ATOMIC_TEST
            global::WorldSpatial.V1.Contracts.X07StructureDiagnostics.Count("Legacy.Visit.Cell.DynamicLayerRouter.354", 1);
#endif
            BakedCell cell = attentionCells[i];
            ReadBucketIntoDynamic(new CellKey(IndexLayer.Fine, cell.X, cell.Z));
            CellKey coarse = new CellKey(
                IndexLayer.Coarse,
                FloorDiv(cell.X, policy.CoarseRatio),
                FloorDiv(cell.Z, policy.CoarseRatio));
            if (scratchReadCoarse.Add(coarse))
            {
                ReadBucketIntoDynamic(coarse);
            }
        }

        ReadLargeIntoDynamic(attentionCells);
        staticIndex.Query(attentionCells, scratchStatic);

        int dynamicRequired = scratchDynamic.Count;
        int staticRequired = scratchStatic.Count;
        if (dynamicDestination.Length < dynamicRequired || staticDestination.Length < staticRequired)
        {
            return new LayerQueryResult(
                LayerQueryStatus.InsufficientCapacity,
                membershipVersion,
                staticVersion,
                dynamicRequired,
                0,
                staticRequired,
                0);
        }

        int dynamicWritten = 0;
        foreach (EntityHandle entity in scratchDynamic)
        {
#if C2_ATOMIC_TEST
            global::WorldSpatial.V1.Contracts.X07StructureDiagnostics.Count("Legacy.Visit.Entity.DynamicLayerRouter.386", 1);
#endif
            dynamicDestination[dynamicWritten] = entity;
            dynamicWritten++;
        }

        int staticWritten = 0;
        foreach (StaticKey key in scratchStatic)
        {
#if C2_ATOMIC_TEST
            global::WorldSpatial.V1.Contracts.X07StructureDiagnostics.Count("Legacy.Visit.Local.DynamicLayerRouter.393", 1);
#endif
            staticDestination[staticWritten] = key;
            staticWritten++;
        }

        return new LayerQueryResult(
            LayerQueryStatus.Complete,
            membershipVersion,
            staticVersion,
            dynamicRequired,
            dynamicWritten,
            staticRequired,
            staticWritten);
    }

    private void ReadBucketIntoDynamic(CellKey cell)
    {
        while (true)
        {
#if C2_ATOMIC_TEST
            global::WorldSpatial.V1.Contracts.X07StructureDiagnostics.Count("Legacy.Visit.Local.DynamicLayerRouter.411", 1);
#endif
            CellReadResult result = membership.ReadCell(cell, cellScratch);
            if (result.Status == CellReadStatus.InsufficientCapacity)
            {
                if (result.Required <= cellScratch.Length)
                {
                    throw new InvalidOperationException("成员索引所需容量与探测结果不一致。");
                }

                Array.Resize(ref cellScratch, result.Required);
                continue;
            }

            if (result.Status == CellReadStatus.InvalidCell)
            {
                throw new ArgumentOutOfRangeException(nameof(cell));
            }

            for (int i = 0; i < result.Written; i++)
            {
#if C2_ATOMIC_TEST
                global::WorldSpatial.V1.Contracts.X07StructureDiagnostics.Count("Legacy.Visit.Local.DynamicLayerRouter.430", 1);
#endif
                scratchDynamic.Add(cellScratch[i]);
            }

            return;
        }
    }

    private void ReadLargeIntoDynamic(ReadOnlySpan<BakedCell> attentionCells)
    {
        while (true)
        {
#if C2_ATOMIC_TEST
            global::WorldSpatial.V1.Contracts.X07StructureDiagnostics.Count("Legacy.Visit.Local.DynamicLayerRouter.441", 1);
#endif
            CellReadResult result = membership.ReadCell(largeCell, cellScratch);
            if (result.Status == CellReadStatus.InsufficientCapacity)
            {
                if (result.Required <= cellScratch.Length)
                {
                    throw new InvalidOperationException("Large 成员索引所需容量与探测结果不一致。");
                }

                Array.Resize(ref cellScratch, result.Required);
                continue;
            }

            for (int i = 0; i < result.Written; i++)
            {
#if C2_ATOMIC_TEST
                global::WorldSpatial.V1.Contracts.X07StructureDiagnostics.Count("Legacy.Visit.Local.DynamicLayerRouter.455", 1);
#endif
                EntityHandle entity = cellScratch[i];
                if (!routes.TryGetValue(entity, out RouteEntry entry) || entry.Route != DynamicRoute.Large)
                {
                    throw new InvalidOperationException("Large 成员与路由记录不一致。");
                }

                if (IntersectsLarge(entry, attentionCells))
                {
                    scratchDynamic.Add(entity);
                }
            }

            return;
        }
    }

    private static bool IntersectsLarge(RouteEntry entry, ReadOnlySpan<BakedCell> attentionCells)
    {
        for (int i = 0; i < attentionCells.Length; i++)
        {
#if C2_ATOMIC_TEST
            global::WorldSpatial.V1.Contracts.X07StructureDiagnostics.Count("Legacy.Visit.Cell.DynamicLayerRouter.475", 1);
#endif
            BakedCell cell = attentionCells[i];
            if (cell.X >= entry.MinX && cell.X <= entry.MaxX && cell.Z >= entry.MinZ && cell.Z <= entry.MaxZ)
            {
                return true;
            }
        }

        return false;
    }

    private int CountRoute(DynamicRoute route)
    {
        int count = 0;
        foreach (RouteEntry entry in routes.Values)
        {
#if C2_ATOMIC_TEST
            global::WorldSpatial.V1.Contracts.X07StructureDiagnostics.Count("Legacy.Visit.Local.DynamicLayerRouter.490", 1);
#endif
            if (entry.Route == route)
            {
                count++;
            }
        }

        return count;
    }

    private LayerDecision FailureDecision(LayerRouteStatus status, EntityHandle entity)
    {
        DynamicRoute current = routes.TryGetValue(entity, out RouteEntry entry) ? entry.Route : DynamicRoute.None;
        return new LayerDecision(membership.Version, status, current, false, 0, 0, 0, 0);
    }

    private bool IsOwned(EntityHandle entity)
    {
        return entity.Owner == owner && entity.Slot >= 0 && entity.Generation > 0;
    }

    private static LayerRouteStatus MapStatus(MembershipChangeStatus status)
    {
        switch (status)
        {
            case MembershipChangeStatus.Applied:
            {
                return LayerRouteStatus.Applied;
            }
            case MembershipChangeStatus.Unchanged:
            {
                return LayerRouteStatus.Unchanged;
            }
            case MembershipChangeStatus.InvalidHandle:
            {
                return LayerRouteStatus.InvalidHandle;
            }
            case MembershipChangeStatus.StaleGeneration:
            {
                return LayerRouteStatus.StaleGeneration;
            }
            case MembershipChangeStatus.InvalidInput:
            {
                return LayerRouteStatus.InvalidInput;
            }
            case MembershipChangeStatus.Conflict:
            {
                return LayerRouteStatus.Conflict;
            }
            default:
            {
                return LayerRouteStatus.Conflict;
            }
        }
    }

    private static int FloorDiv(int value, int divisor)
    {
        int quotient = value / divisor;
        int remainder = value % divisor;
        return remainder < 0 ? quotient - 1 : quotient;
    }

    private readonly struct RouteEntry
    {
        public RouteEntry(DynamicRoute route, int minX, int maxX, int minZ, int maxZ)
        {
            Route = route;
            MinX = minX;
            MaxX = maxX;
            MinZ = minZ;
            MaxZ = maxZ;
        }

        public DynamicRoute Route { get; }

        public int MinX { get; }

        public int MaxX { get; }

        public int MinZ { get; }

        public int MaxZ { get; }
    }
}
