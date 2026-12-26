using System;
using System.Collections.Generic;
using WorldSpatial.V1.Contracts;
using WorldSpatial.V1.Membership.Delta;
using WorldSpatial.V1.Membership.LayerRouter;
using WorldSpatial.V1.Ports;
using WorldSpatial.V1.StaticIndex;

/// <summary>作者的动态层路由与动静联合读取正反自测；不替代独立测试，失败退出非零。</summary>
internal static class Program
{
    private static readonly WorldSession world = new WorldSession(11, 7);
    private static int checks;

    /// <summary>作者自测用静态场景包内的单条记录。</summary>
    private sealed class Row
    {
        public Row(long localId, BakedCell[] cells)
        {
            LocalId = localId;
            Cells = cells;
        }

        public long LocalId { get; }

        public BakedCell[] Cells { get; }
    }

    /// <summary>作者自测用不可变静态场景包替身，提供烘焙占格。</summary>
    private sealed class Package : IStaticSceneData
    {
        private readonly Row[] rows;

        public Package(long sceneId, params Row[] rows)
        {
            SceneId = sceneId;
            this.rows = rows;
        }

        public long SceneId { get; }

        public int Count => rows.Length;

        public StaticEntity At(int index)
        {
            ShapeConfig shape = new ShapeConfig(ShapeKind.Box, default, new Position(1, 1, 1), 0, 0);
            return new StaticEntity(rows[index].LocalId, default, shape);
        }

        public ReadOnlySpan<BakedCell> OccupiedCells(int index)
        {
            return rows[index].Cells;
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

    private static void Expect(bool condition, string label)
    {
        if (!condition)
        {
            throw new InvalidOperationException("FAIL " + label);
        }

        checks++;
    }

    private static void ExpectThrows<TException>(Action action, string label)
        where TException : Exception
    {
        try
        {
            action();
        }
        catch (TException)
        {
            checks++;
            return;
        }

        throw new InvalidOperationException("FAIL expected " + typeof(TException).Name + " " + label);
    }

    private static BakedCell[] Cells(params (int X, int Z)[] items)
    {
        BakedCell[] cells = new BakedCell[items.Length];
        for (int i = 0; i < items.Length; i++)
        {
            cells[i] = new BakedCell(items[i].X, items[i].Z);
        }

        return cells;
    }

    private static BakedCell[] Rect(int x0, int x1, int z0, int z1)
    {
        List<BakedCell> cells = new List<BakedCell>();
        for (int x = x0; x <= x1; x++)
        {
            for (int z = z0; z <= z1; z++)
            {
                cells.Add(new BakedCell(x, z));
            }
        }

        return cells.ToArray();
    }

    private static CellKey Fine(int x, int z)
    {
        return new CellKey(IndexLayer.Fine, x, z);
    }

    private static CellKey Coarse(int x, int z)
    {
        return new CellKey(IndexLayer.Coarse, x, z);
    }

    private static readonly CellKey largeCell = new CellKey(IndexLayer.Large, 0, 0);

    private static EntityHandle Handle(int slot, long generation)
    {
        return new EntityHandle(world, slot, generation);
    }

    private static List<EntityHandle> ReadBucket(DynamicLayerRouter router, CellKey cell)
    {
        EntityHandle[] buffer = new EntityHandle[64];
        CellReadResult result = router.ReadCell(cell, buffer);
        Expect(result.Status == CellReadStatus.Complete, "read cell complete " + cell);
        Expect(result.Required == result.Written, "read cell counts " + cell);
        List<EntityHandle> members = new List<EntityHandle>();
        for (int i = 0; i < result.Written; i++)
        {
            members.Add(buffer[i]);
        }

        return members;
    }

    private static bool ContainsOnly(List<EntityHandle> members, params EntityHandle[] expected)
    {
        HashSet<EntityHandle> actual = new HashSet<EntityHandle>(members);
        HashSet<EntityHandle> wanted = new HashSet<EntityHandle>(expected);
        return actual.Count == members.Count && actual.SetEquals(wanted);
    }

    private static void ExpectDynamicQuery(
        DynamicLayerRouter router,
        StaticSpatialIndex staticIndex,
        BakedCell[] attention,
        string label,
        params EntityHandle[] expected)
    {
        EntityHandle[] dynamic = new EntityHandle[16];
        StaticKey[] staticResult = new StaticKey[16];
        LayerQueryResult result = router.Query(attention, staticIndex, dynamic, staticResult);
        Expect(result.Status == LayerQueryStatus.Complete, label + " complete");
        Expect(result.DynamicRequired == expected.Length && result.DynamicWritten == expected.Length, label + " dynamic counts");
        HashSet<EntityHandle> actual = new HashSet<EntityHandle>();
        for (int i = 0; i < result.DynamicWritten; i++)
        {
            Expect(actual.Add(dynamic[i]), label + " dynamic duplicate");
        }

        Expect(actual.SetEquals(new HashSet<EntityHandle>(expected)), label + " dynamic set");
    }

    private static void PolicyAndRecords()
    {
        ExpectThrows<ArgumentOutOfRangeException>(() => new LayerPolicy(-1, 2, 2), "negative fine limit");
        ExpectThrows<ArgumentOutOfRangeException>(() => new LayerPolicy(2, -1, 2), "negative coarse limit");
        ExpectThrows<ArgumentOutOfRangeException>(() => new LayerPolicy(2, 2, 0), "zero ratio");
        ExpectThrows<ArgumentOutOfRangeException>(() => new LayerPolicy(2, 2, -3), "negative ratio");
        LayerPolicy policy = new LayerPolicy(3, 2, 2);
        var (fineLimit, coarseLimit, ratio) = policy;
        Expect(fineLimit == 3 && coarseLimit == 2 && ratio == 2, "policy deconstruct");
        LayerPolicy changed = policy with { FineCellLimit = 5 };
        Expect(changed.FineCellLimit == 5 && policy.FineCellLimit == 3, "policy with copies value");
        Expect(policy == new LayerPolicy(3, 2, 2), "policy value equality");
        ExpectThrows<ArgumentOutOfRangeException>(() => new DynamicLayerRouter(new WorldSession(0, 1), policy), "zero world");
        ExpectThrows<ArgumentOutOfRangeException>(() => new DynamicLayerRouter(new WorldSession(1, 0), policy), "zero session");
        ExpectThrows<ArgumentOutOfRangeException>(() => new DynamicLayerRouter(world, default(LayerPolicy)), "default policy ratio");
        DynamicLayerRouter router = new DynamicLayerRouter(world, policy);
        StaticSpatialIndex staticIndex = new StaticSpatialIndex(world, 100);
        EntityHandle entity = Handle(0, 1);
        LayerDecision decision = router.ApplyCoverage(entity, Cells((0, 0)));
        Expect(decision == new LayerDecision(1, LayerRouteStatus.Applied, DynamicRoute.Fine, false, 1, 1, 1, 0), "decision value equality");
        var (version, status, route, changedRoute, fineCount, coarseCount, added, removed) = decision;
        Expect(version == 1 && status == LayerRouteStatus.Applied && route == DynamicRoute.Fine, "decision deconstruct basic");
        Expect(!changedRoute && fineCount == 1 && coarseCount == 1 && added == 1 && removed == 0, "decision deconstruct counts");
        ExpectDynamicQuery(router, staticIndex, Cells((0, 0)), "record query", entity);
    }

    private static void ThresholdSwitchingAndMigrations()
    {
        DynamicLayerRouter router = new DynamicLayerRouter(world, new LayerPolicy(3, 2, 2));
        StaticSpatialIndex staticIndex = new StaticSpatialIndex(world, 100);
        EntityHandle entity = Handle(0, 1);

        LayerDecision first = router.ApplyCoverage(entity, Cells((0, 0), (1, 0)));
        Expect(first.Status == LayerRouteStatus.Applied && first.Route == DynamicRoute.Fine, "initial fine");
        Expect(!first.RouteChanged && first.FineCellCount == 2 && first.CoarseCellCount == 1, "initial counts");
        Expect(first.AddedCells == 2 && first.RemovedCells == 0 && first.Version == 1, "initial writes");
        Expect(router.TryGetRoute(entity, out DynamicRoute current) && current == DynamicRoute.Fine, "route lookup fine");
        Expect(router.FineEntityCount == 1 && router.CoarseEntityCount == 0 && router.LargeEntityCount == 0, "counts fine");
        Expect(ContainsOnly(ReadBucket(router, Fine(0, 0)), entity), "fine bucket 0,0");
        Expect(ContainsOnly(ReadBucket(router, Fine(1, 0)), entity), "fine bucket 1,0");
        Expect(ReadBucket(router, Coarse(0, 0)).Count == 0, "coarse empty on fine");
        Expect(ReadBucket(router, largeCell).Count == 0, "large empty on fine");

        LayerDecision same = router.ApplyCoverage(entity, Cells((1, 0), (0, 0)));
        Expect(same.Status == LayerRouteStatus.Unchanged && same.Version == 1, "same coverage unchanged");
        Expect(same.Route == DynamicRoute.Fine && !same.RouteChanged && same.AddedCells == 0 && same.RemovedCells == 0, "same no writes");
        Expect(router.RouteMigrations == 0, "same no migration");

        LayerDecision expanded = router.ApplyCoverage(entity, Cells((0, 0), (1, 0), (0, 1)));
        Expect(expanded.Status == LayerRouteStatus.Applied && expanded.Route == DynamicRoute.Fine, "still fine at limit");
        Expect(expanded.Version == 2 && !expanded.RouteChanged && expanded.FineCellCount == 3 && expanded.CoarseCellCount == 1, "expanded counts");
        Expect(expanded.AddedCells == 1 && expanded.RemovedCells == 0, "expanded delta only");
        Expect(ContainsOnly(ReadBucket(router, Fine(0, 1)), entity), "fine expanded cell");
        Expect(router.RouteMigrations == 0, "no migration yet");

        LayerDecision toCoarse = router.ApplyCoverage(entity, Rect(0, 1, 0, 1));
        Expect(toCoarse.Status == LayerRouteStatus.Applied && toCoarse.Route == DynamicRoute.Coarse, "promoted coarse");
        Expect(toCoarse.RouteChanged && toCoarse.Version == 3 && toCoarse.FineCellCount == 4 && toCoarse.CoarseCellCount == 1, "coarse counts");
        Expect(toCoarse.AddedCells == 1 && toCoarse.RemovedCells == 3, "coarse migration writes");
        Expect(router.RouteMigrations == 1 && router.FineEntityCount == 0 && router.CoarseEntityCount == 1, "migration stats");
        Expect(ReadBucket(router, Fine(0, 0)).Count == 0 && ReadBucket(router, Fine(1, 1)).Count == 0, "fine buckets cleared");
        Expect(ContainsOnly(ReadBucket(router, Coarse(0, 0)), entity), "coarse bucket holds entity");
        Expect(ReadBucket(router, largeCell).Count == 0, "large still empty");
        ExpectDynamicQuery(router, staticIndex, Cells((1, 1)), "coarse query finds", entity);
        ExpectDynamicQuery(router, staticIndex, Cells((2, 2)), "coarse query outside none");

        LayerDecision toLarge = router.ApplyCoverage(entity, Rect(0, 3, 0, 3));
        Expect(toLarge.Status == LayerRouteStatus.Applied && toLarge.Route == DynamicRoute.Large, "promoted large");
        Expect(toLarge.RouteChanged && toLarge.Version == 4 && toLarge.FineCellCount == 16 && toLarge.CoarseCellCount == 4, "large counts");
        Expect(toLarge.AddedCells == 1 && toLarge.RemovedCells == 1, "large migration writes");
        Expect(router.RouteMigrations == 2 && router.LargeEntityCount == 1 && router.CoarseEntityCount == 0, "large stats");
        Expect(ReadBucket(router, Coarse(0, 0)).Count == 0, "coarse cleared after large");
        Expect(ContainsOnly(ReadBucket(router, largeCell), entity), "large bucket holds entity");
        ExpectDynamicQuery(router, staticIndex, Cells((3, 3)), "large extreme corner found", entity);
        ExpectDynamicQuery(router, staticIndex, Cells((0, 0), (3, 3)), "large duplicate query dedup", entity);
        ExpectDynamicQuery(router, staticIndex, Cells((10, 10)), "large outside bounds none");

        LayerDecision backToFine = router.ApplyCoverage(entity, Cells((0, 0), (1, 0)));
        Expect(backToFine.Status == LayerRouteStatus.Applied && backToFine.Route == DynamicRoute.Fine, "shrink back fine");
        Expect(backToFine.RouteChanged && backToFine.Version == 5 && backToFine.AddedCells == 2 && backToFine.RemovedCells == 1, "shrink writes");
        Expect(router.RouteMigrations == 3 && router.FineEntityCount == 1, "shrink migration stats");
        Expect(ReadBucket(router, largeCell).Count == 0 && ReadBucket(router, Coarse(0, 0)).Count == 0, "higher layers cleared");
        Expect(ContainsOnly(ReadBucket(router, Fine(0, 0)), entity), "fine restored");
        ExpectDynamicQuery(router, staticIndex, Cells((1, 0)), "restored fine query", entity);
    }

    private static void PolicyVariationsAndNegativeCoordinates()
    {
        DynamicLayerRouter ratioThree = new DynamicLayerRouter(world, new LayerPolicy(1, 1, 3));
        StaticSpatialIndex staticIndex = new StaticSpatialIndex(world, 100);
        EntityHandle first = Handle(0, 1);
        LayerDecision coarse = ratioThree.ApplyCoverage(first, Cells((0, 0), (2, 0)));
        Expect(coarse.Status == LayerRouteStatus.Applied && coarse.Route == DynamicRoute.Coarse, "ratio three coarse");
        Expect(coarse.FineCellCount == 2 && coarse.CoarseCellCount == 1 && coarse.AddedCells == 1, "ratio three coarse counts");
        ExpectDynamicQuery(ratioThree, staticIndex, Cells((2, 0)), "ratio three query inside coarse", first);
        ExpectDynamicQuery(ratioThree, staticIndex, Cells((3, 0)), "ratio three query next coarse none");

        LayerDecision large = ratioThree.ApplyCoverage(first, Cells((0, 0), (3, 0)));
        Expect(large.Route == DynamicRoute.Large && large.RouteChanged && large.CoarseCellCount == 2, "ratio three large");
        ExpectDynamicQuery(ratioThree, staticIndex, Cells((3, 0)), "large bounding proof far cell", first);
        ExpectDynamicQuery(ratioThree, staticIndex, Cells((4, 0)), "large bounding proof outside", Array.Empty<EntityHandle>());

        DynamicLayerRouter negatives = new DynamicLayerRouter(world, new LayerPolicy(3, 2, 2));
        EntityHandle negative = Handle(1, 1);
        LayerDecision negativeCoarse = negatives.ApplyCoverage(negative, Rect(-2, -1, -2, -1));
        Expect(negativeCoarse.Route == DynamicRoute.Coarse && negativeCoarse.FineCellCount == 4 && negativeCoarse.CoarseCellCount == 1,
            "negative floor division coarse");
        ExpectDynamicQuery(negatives, staticIndex, Cells((-1, -1)), "negative coarse query maps correct", negative);
        ExpectDynamicQuery(negatives, staticIndex, Cells((0, 0)), "negative coarse not in zero cell");

        DynamicLayerRouter zeroLimits = new DynamicLayerRouter(world, new LayerPolicy(0, 0, 2));
        EntityHandle forced = Handle(2, 1);
        LayerDecision forcedLarge = zeroLimits.ApplyCoverage(forced, Cells((0, 0)));
        Expect(forcedLarge.Route == DynamicRoute.Large && forcedLarge.FineCellCount == 1 && forcedLarge.CoarseCellCount == 1, "zero limits force large");
        Expect(!forcedLarge.RouteChanged && forcedLarge.AddedCells == 1 && zeroLimits.LargeEntityCount == 1, "zero limits first registration");
        ExpectDynamicQuery(zeroLimits, staticIndex, Cells((0, 0)), "zero limits large query", forced);
    }

    private static void InputRejectionsAndGeneration()
    {
        DynamicLayerRouter router = new DynamicLayerRouter(world, new LayerPolicy(3, 2, 2));
        StaticSpatialIndex staticIndex = new StaticSpatialIndex(world, 100);
        EntityHandle first = Handle(0, 1);
        Expect(router.ApplyCoverage(first, Cells((0, 0), (1, 0))).Status == LayerRouteStatus.Applied, "setup applied");
        long version = router.Version;
        long adds = router.BucketAdds;
        long removes = router.BucketRemoves;

        LayerDecision duplicate = router.ApplyCoverage(first, Cells((0, 0), (0, 0)));
        Expect(duplicate.Status == LayerRouteStatus.InvalidInput && duplicate.Route == DynamicRoute.Fine, "duplicate coverage rejected");
        Expect(duplicate.Version == version && duplicate.FineCellCount == 0 && duplicate.CoarseCellCount == 0, "duplicate no counts");
        Expect(router.Version == version && router.BucketAdds == adds && router.BucketRemoves == removes, "duplicate no writes");
        ExpectDynamicQuery(router, staticIndex, Cells((1, 0)), "state preserved after duplicate", first);

        LayerDecision empty = router.ApplyCoverage(first, ReadOnlySpan<BakedCell>.Empty);
        Expect(empty.Status == LayerRouteStatus.InvalidInput && empty.Version == version, "empty coverage rejected");

        EntityHandle foreign = new EntityHandle(new WorldSession(99, 7), 0, 1);
        Expect(router.ApplyCoverage(foreign, Cells((0, 0))).Status == LayerRouteStatus.InvalidHandle, "foreign apply rejected");
        Expect(router.Remove(foreign).Status == LayerRouteStatus.InvalidHandle, "foreign remove rejected");
        Expect(router.ApplyCoverage(new EntityHandle(world, -1, 1), Cells((0, 0))).Status == LayerRouteStatus.InvalidHandle, "slot rejected");
        Expect(router.ApplyCoverage(new EntityHandle(world, 0, 0), Cells((0, 0))).Status == LayerRouteStatus.InvalidHandle, "generation rejected");
        Expect(router.Version == version, "invalid handles no version");

        EntityHandle newGen = Handle(1, 2);
        Expect(router.ApplyCoverage(newGen, Cells((2, 2))).Status == LayerRouteStatus.Applied, "new generation applied");
        LayerDecision stale = router.ApplyCoverage(Handle(1, 1), Cells((1, 0)));
        Expect(stale.Status == LayerRouteStatus.StaleGeneration && stale.Route == DynamicRoute.None, "stale generation rejected");
        Expect(!router.TryGetRoute(Handle(1, 1), out _) && router.TryGetRoute(newGen, out DynamicRoute live) && live == DynamicRoute.Fine, "stale route absent");
        ExpectDynamicQuery(router, staticIndex, Cells((2, 2)), "live generation preserved", newGen);

        EntityHandle oldActive = Handle(2, 1);
        Expect(router.ApplyCoverage(oldActive, Cells((5, 0))).Status == LayerRouteStatus.Applied, "old generation active");
        long beforeConflict = router.Version;
        LayerDecision conflict = router.ApplyCoverage(Handle(2, 2), Cells((6, 0)));
        Expect(conflict.Status == LayerRouteStatus.Conflict && conflict.Route == DynamicRoute.None, "new generation conflicts while old active");
        Expect(router.Version == beforeConflict && !router.TryGetRoute(Handle(2, 2), out _), "conflict leaves old only");
        LayerDecision removed = router.Remove(oldActive);
        Expect(removed.Status == LayerRouteStatus.Applied && removed.Route == DynamicRoute.None && removed.RouteChanged, "remove old active");
        Expect(router.ApplyCoverage(Handle(2, 2), Cells((6, 0))).Status == LayerRouteStatus.Applied, "new generation after removal");
        ExpectDynamicQuery(router, staticIndex, Cells((6, 0)), "new generation query", Handle(2, 2));
        Expect(!router.TryGetRoute(oldActive, out _), "old handle no route after reborn");
    }

    private static void RemoveBehavior()
    {
        DynamicLayerRouter router = new DynamicLayerRouter(world, new LayerPolicy(2, 2, 2));
        StaticSpatialIndex staticIndex = new StaticSpatialIndex(world, 100);
        EntityHandle entity = Handle(0, 1);
        Expect(router.ApplyCoverage(entity, Cells((0, 0), (1, 0))).Route == DynamicRoute.Fine, "remove setup fine");
        LayerDecision removed = router.Remove(entity);
        Expect(removed.Status == LayerRouteStatus.Applied && removed.Route == DynamicRoute.None, "remove applied");
        Expect(removed.RouteChanged && removed.RemovedCells == 2 && removed.AddedCells == 0, "remove writes");
        Expect(removed.Version == 2 && router.EntityCount == 0 && router.BucketCount == 0, "remove clears");
        ExpectDynamicQuery(router, staticIndex, Cells((0, 0)), "removed not found");
        LayerDecision again = router.Remove(entity);
        Expect(again.Status == LayerRouteStatus.Unchanged && again.Route == DynamicRoute.None, "remove again unchanged");
        Expect(!again.RouteChanged && again.Version == 2 && again.RemovedCells == 0, "remove again no writes");

        EntityHandle largeEntity = Handle(1, 1);
        LayerDecision large = router.ApplyCoverage(largeEntity, Rect(0, 4, 0, 1));
        Expect(large.Route == DynamicRoute.Large && large.FineCellCount == 10 && large.CoarseCellCount == 3, "large setup for removal");
        Expect(ContainsOnly(ReadBucket(router, largeCell), largeEntity), "large bucket before remove");
        LayerDecision largeRemoved = router.Remove(largeEntity);
        Expect(largeRemoved.Status == LayerRouteStatus.Applied && largeRemoved.RemovedCells == 1, "large removal");
        Expect(ReadBucket(router, largeCell).Count == 0 && router.LargeEntityCount == 0, "large cleared on remove");
        ExpectDynamicQuery(router, staticIndex, Cells((4, 1)), "large removed not found");
    }

    private static void MergedQueryAndCapacity()
    {
        StaticSpatialIndex staticIndex = new StaticSpatialIndex(world, 100);
        Package package = new Package(
            10,
            new Row(1, Cells((0, 0), (1, 0))),
            new Row(2, Cells((-1, -1))));
        Expect(staticIndex.Import(package) == WriteStatus.Queued, "static import");
        Expect(staticIndex.TryResolve(10, 1, out StaticKey staticKey1), "static key1");
        Expect(staticIndex.TryResolve(10, 2, out StaticKey staticKey2), "static key2");

        DynamicLayerRouter router = new DynamicLayerRouter(world, new LayerPolicy(3, 2, 2));
        EntityHandle eFine = Handle(0, 1);
        EntityHandle eCoarse = Handle(1, 1);
        EntityHandle eLarge = Handle(2, 1);
        EntityHandle eFar = Handle(3, 1);
        Expect(router.ApplyCoverage(eFine, Cells((0, 0), (1, 0))).Route == DynamicRoute.Fine, "merged fine");
        Expect(router.ApplyCoverage(eCoarse, Rect(0, 3, 0, 0)).Route == DynamicRoute.Coarse, "merged coarse");
        Expect(router.ApplyCoverage(eLarge, Rect(0, 4, 0, 2)).Route == DynamicRoute.Large, "merged large");
        Expect(router.ApplyCoverage(eFar, Cells((20, 20))).Route == DynamicRoute.Fine, "merged far");

        Expect(ContainsOnly(ReadBucket(router, Fine(0, 0)), eFine), "only fine entity in fine bucket");
        Expect(ContainsOnly(ReadBucket(router, Coarse(0, 0)), eCoarse), "only coarse entity in coarse bucket");
        Expect(ContainsOnly(ReadBucket(router, largeCell), eLarge), "only large entity in large bucket");
        Expect(ContainsOnly(ReadBucket(router, Fine(20, 20)), eFar), "far only in its cell");
        Expect(router.EntityCount == router.FineEntityCount + router.CoarseEntityCount + router.LargeEntityCount, "one route per entity");

        BakedCell[] attention = Cells((0, 0), (0, 0), (1, 0), (2, 0), (4, 2), (20, 20), (-1, -1));
        StaticKey sentinelStatic = default(StaticKey);
        EntityHandle sentinelHandle = new EntityHandle(new WorldSession(-9, -9), -1, 0);
        EntityHandle[] dynamic = new EntityHandle[8];
        StaticKey[] staticResult = new StaticKey[4];
        Array.Fill(dynamic, sentinelHandle);
        Array.Fill(staticResult, sentinelStatic);
        LayerQueryResult complete = router.Query(attention, staticIndex, dynamic, staticResult);
        Expect(complete.Status == LayerQueryStatus.Complete, "merged complete");
        Expect(complete.MembershipVersion == router.Version && complete.StaticVersion == staticIndex.Version, "merged versions");
        Expect(complete.DynamicRequired == 4 && complete.DynamicWritten == 4, "merged dynamic counts");
        Expect(complete.StaticRequired == 2 && complete.StaticWritten == 2, "merged static counts");
        HashSet<EntityHandle> dynamicSet = new HashSet<EntityHandle>();
        for (int i = 0; i < complete.DynamicWritten; i++)
        {
            Expect(dynamicSet.Add(dynamic[i]), "merged dynamic output unique");
        }

        Expect(dynamicSet.SetEquals(new HashSet<EntityHandle> { eFine, eCoarse, eLarge, eFar }), "merged dynamic set");
        HashSet<StaticKey> staticSet = new HashSet<StaticKey>();
        for (int i = 0; i < complete.StaticWritten; i++)
        {
            Expect(staticSet.Add(staticResult[i]), "merged static output unique");
        }

        Expect(staticSet.SetEquals(new HashSet<StaticKey> { staticKey1, staticKey2 }), "merged static set");
        Expect(dynamic[4] == sentinelHandle && staticResult[2] == sentinelStatic, "merged tail untouched");
        var (status, membershipVersion, staticVersion, dynamicRequired, dynamicWritten, staticRequired, staticWritten) = complete;
        Expect(status == LayerQueryStatus.Complete && membershipVersion == router.Version && staticVersion == staticIndex.Version, "query result deconstruct");
        Expect(dynamicRequired == 4 && dynamicWritten == 4 && staticRequired == 2 && staticWritten == 2, "query result deconstruct counts");

        EntityHandle[] shortDynamic = new EntityHandle[3];
        StaticKey[] enoughStatic = new StaticKey[4];
        Array.Fill(shortDynamic, sentinelHandle);
        Array.Fill(enoughStatic, sentinelStatic);
        LayerQueryResult shortDynamicResult = router.Query(attention, staticIndex, shortDynamic, enoughStatic);
        Expect(shortDynamicResult.Status == LayerQueryStatus.InsufficientCapacity, "short dynamic status");
        Expect(shortDynamicResult.DynamicRequired == 4 && shortDynamicResult.DynamicWritten == 0, "short dynamic counts");
        Expect(shortDynamicResult.StaticRequired == 2 && shortDynamicResult.StaticWritten == 0, "short dynamic static untouched");
        for (int i = 0; i < shortDynamic.Length; i++)
        {
            Expect(shortDynamic[i] == sentinelHandle, "short dynamic buffer untouched");
        }

        for (int i = 0; i < enoughStatic.Length; i++)
        {
            Expect(enoughStatic[i] == sentinelStatic, "short dynamic static buffer untouched");
        }

        EntityHandle[] enoughDynamic = new EntityHandle[8];
        StaticKey[] shortStatic = new StaticKey[1];
        Array.Fill(enoughDynamic, sentinelHandle);
        Array.Fill(shortStatic, sentinelStatic);
        LayerQueryResult shortStaticResult = router.Query(attention, staticIndex, enoughDynamic, shortStatic);
        Expect(shortStaticResult.Status == LayerQueryStatus.InsufficientCapacity, "short static status");
        Expect(shortStaticResult.DynamicWritten == 0 && shortStaticResult.StaticWritten == 0, "short static writes none");
        Expect(shortStaticResult.DynamicRequired == 4 && shortStaticResult.StaticRequired == 2, "short static requirements");
        for (int i = 0; i < enoughDynamic.Length; i++)
        {
            Expect(enoughDynamic[i] == sentinelHandle, "short static dynamic buffer untouched");
        }

        Expect(shortStatic[0] == sentinelStatic, "short static buffer untouched");

        EntityHandle[] emptyDynamic = new EntityHandle[2];
        StaticKey[] emptyStatic = new StaticKey[2];
        Array.Fill(emptyDynamic, sentinelHandle);
        Array.Fill(emptyStatic, sentinelStatic);
        LayerQueryResult emptyResult = router.Query(ReadOnlySpan<BakedCell>.Empty, staticIndex, emptyDynamic, emptyStatic);
        Expect(emptyResult.Status == LayerQueryStatus.Complete && emptyResult.DynamicRequired == 0 && emptyResult.StaticRequired == 0, "empty attention complete zero");
        Expect(emptyDynamic[0] == sentinelHandle && emptyStatic[0] == sentinelStatic, "empty attention untouched");

        StaticSpatialIndex foreignStatic = new StaticSpatialIndex(new WorldSession(99, 7), 100);
        LayerQueryResult foreignResult = router.Query(attention, foreignStatic, enoughDynamic, enoughStatic);
        Expect(foreignResult.Status == LayerQueryStatus.InvalidInput && foreignResult.DynamicWritten == 0 && foreignResult.StaticWritten == 0, "foreign static rejected");
        Expect(foreignResult.MembershipVersion == router.Version, "foreign static version untouched");
        Expect(enoughDynamic[0] == sentinelHandle && enoughStatic[0] == sentinelStatic, "foreign static buffers untouched");

        ExpectDynamicQuery(router, staticIndex, Cells((0, 0)), "same cell static and dynamic", eFine, eCoarse, eLarge);
        EntityHandle[] exactDynamic = new EntityHandle[4];
        StaticKey[] exactStatic = new StaticKey[2];
        LayerQueryResult exact = router.Query(attention, staticIndex, exactDynamic, exactStatic);
        Expect(exact.Status == LayerQueryStatus.Complete && exact.DynamicWritten == 4 && exact.StaticWritten == 2, "exact capacity complete");
    }

    private static int Main()
    {
        try
        {
            PolicyAndRecords();
            ThresholdSwitchingAndMigrations();
            PolicyVariationsAndNegativeCoordinates();
            InputRejectionsAndGeneration();
            RemoveBehavior();
            MergedQueryAndCapacity();
            Console.WriteLine("A07 author self-test PASS checks=" + checks);
            return 0;
        }
        catch (Exception exception)
        {
            Console.Error.WriteLine(exception.Message);
            return 1;
        }
    }
}
