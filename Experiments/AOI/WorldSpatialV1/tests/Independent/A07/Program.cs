using System;
using System.Collections.Generic;
using WorldSpatial.V1.Contracts;
using WorldSpatial.V1.Membership.Delta;
using WorldSpatial.V1.Membership.LayerRouter;
using WorldSpatial.V1.Ports;
using WorldSpatial.V1.StaticIndex;

namespace WorldSpatial.V1.Independent.A07;

/// <summary>A07 F04 非作者独立验收执行器：真实产品黑盒、独立集合真值与故障负控。</summary>
internal static class Program
{
    private static int caseCount;
    private static int passedCount;
    private static int failedCount;
    private static string firstError = string.Empty;

    private static int Main()
    {
        RunCase("P01_StaticDynamicSameCellAndStaticReadOnly", StaticDynamicSameCellAndStaticReadOnly);
        RunCase("P02_StaticDynamicSwapAndStableIdentity", StaticDynamicSwapAndStableIdentity);
        RunCase("P03_ThresholdExactAndBothSides", ThresholdExactAndBothSides);
        RunCase("P04_PolicyValidation", PolicyValidation);
        RunCase("P05_FineCoarseLargeBidirectionalMigration", FineCoarseLargeBidirectionalMigration);
        RunCase("P06_FailureAtomicity", FailureAtomicity);
        RunCase("P07_NegativeCoordinatesAndLayerIsolation", NegativeCoordinatesAndLayerIsolation);
        RunCase("P08_LargeFarFromRepresentativeCell", LargeFarFromRepresentativeCell);
        RunCase("P09_NoCoverageTruncation", NoCoverageTruncation);
        RunCase("P10_JointQueryIdentityDedup", JointQueryIdentityDedup);
        RunCase("P11_CapacityInsufficientNoWrite", CapacityInsufficientNoWrite);
        RunCase("P12_ReadCellCapacityAndLayerIsolation", ReadCellCapacityAndLayerIsolation);
        RunCase("P13_LargeCoverageProofUpdate", LargeCoverageProofUpdate);
        RunCase("N01_DuplicateDynamicCandidateCaught", DuplicateDynamicCandidateCaught);
        RunCase("N02_LargeOmissionCaught", LargeOmissionCaught);
        RunCase("N03_CapacityPartialWriteCaught", CapacityPartialWriteCaught);
        RunCase("N04_LayerCollisionCaught", LayerCollisionCaught);
        RunCase("N05_ThresholdBoundaryShiftCaught", ThresholdBoundaryShiftCaught);
        RunCase("N06_IncompleteCoverageTruncationCaught", IncompleteCoverageTruncationCaught);
        RunCase("N07_FailureAtomicityMutationCaught", FailureAtomicityMutationCaught);
        Console.WriteLine("CASES=" + caseCount + " PASS=" + passedCount + " FAIL=" + failedCount);
        if (firstError.Length > 0)
        {
            Console.WriteLine("FIRST_ERROR=" + firstError);
        }

        return failedCount == 0 ? 0 : 1;
    }

    private static void RunCase(string id, Action body)
    {
        caseCount++;
        try
        {
            body();
            passedCount++;
            Console.WriteLine("PASS " + id);
        }
        catch (Exception exception)
        {
            failedCount++;
            string detail = exception.GetType().Name + ": " + exception.Message;
            if (firstError.Length == 0)
            {
                firstError = id + " " + detail;
            }

            Console.WriteLine("FAIL " + id + " " + detail);
        }
    }

    private static BakedCell B(int x, int z)
    {
        return new BakedCell(x, z);
    }

    private static EntityHandle H(WorldSession owner, int slot, long generation)
    {
        return new EntityHandle(owner, slot, generation);
    }

    private static LayerDecision ApplyChecked(
        DynamicLayerRouter router,
        A07Oracle oracle,
        EntityHandle entity,
        BakedCell[] coverage,
        string assertionId)
    {
        OracleDecision expected = oracle.Apply(entity, coverage);
        LayerDecision actual = router.ApplyCoverage(entity, coverage);
        A07Checks.RequireDecision(expected, actual, assertionId);
        A07Checks.VerifyRouterState(router, oracle, assertionId);
        return actual;
    }

    private static LayerDecision RemoveChecked(
        DynamicLayerRouter router,
        A07Oracle oracle,
        EntityHandle entity,
        string assertionId)
    {
        OracleDecision expected = oracle.Remove(entity);
        LayerDecision actual = router.Remove(entity);
        A07Checks.RequireDecision(expected, actual, assertionId);
        A07Checks.VerifyRouterState(router, oracle, assertionId);
        return actual;
    }

    private static List<EntityHandle> QueryAndVerify(
        DynamicLayerRouter router,
        A07Oracle oracle,
        StaticSpatialIndex staticIndex,
        StaticModel staticModel,
        BakedCell[] attention,
        string assertionId)
    {
        HashSet<EntityHandle> expectedDynamic = oracle.ExpectedDynamicCandidates(attention);
        HashSet<(long SceneId, long LocalId)> expectedStatic = staticModel.Expected(attention);
        long membershipVersion = router.Version;
        long staticVersion = staticIndex.Version;
        EntityHandle dynamicSentinel = new EntityHandle(new WorldSession(891, 892), 91, 9);
        StaticKey staticSentinel = new StaticKey(new WorldSession(891, 892), 93, 94, 9);
        EntityHandle[] dynamicBuffer = new EntityHandle[expectedDynamic.Count + 3];
        StaticKey[] staticBuffer = new StaticKey[expectedStatic.Count + 3];
        for (int index = 0; index < dynamicBuffer.Length; index++)
        {
            dynamicBuffer[index] = dynamicSentinel;
        }

        for (int index = 0; index < staticBuffer.Length; index++)
        {
            staticBuffer[index] = staticSentinel;
        }

        LayerQueryResult result = router.Query(attention, staticIndex, dynamicBuffer, staticBuffer);
        A07Assert.Equal(LayerQueryStatus.Complete, result.Status, assertionId, "query status");
        A07Assert.Equal(membershipVersion, result.MembershipVersion, assertionId, "query membership version");
        A07Assert.Equal(staticVersion, result.StaticVersion, assertionId, "query static version");
        A07Assert.Equal(expectedDynamic.Count, result.DynamicRequired, assertionId, "query dynamic required");
        A07Assert.Equal(expectedDynamic.Count, result.DynamicWritten, assertionId, "query dynamic written");
        A07Assert.Equal(expectedStatic.Count, result.StaticRequired, assertionId, "query static required");
        A07Assert.Equal(expectedStatic.Count, result.StaticWritten, assertionId, "query static written");
        List<EntityHandle> actualDynamic = new List<EntityHandle>();
        for (int index = 0; index < result.DynamicWritten; index++)
        {
            actualDynamic.Add(dynamicBuffer[index]);
        }

        A07Checks.RequireSetEqual(expectedDynamic, actualDynamic, "A07-F04-DEDUP-DYNAMIC", "query dynamic candidates");
        List<(long SceneId, long LocalId)> actualStatic = new List<(long SceneId, long LocalId)>();
        for (int index = 0; index < result.StaticWritten; index++)
        {
            StaticKey key = staticBuffer[index];
            A07Assert.Equal(staticIndex.Owner, key.Owner, "A07-F04-DEDUP-STATIC", "static key owner");
            A07Assert.True(staticIndex.TryGet(key, out StaticObjectView? view) && view.Key == key,
                "A07-F04-DEDUP-STATIC", "static key is current");
            actualStatic.Add((key.SceneId, key.LocalId));
        }

        A07Checks.RequireSetEqual(expectedStatic, actualStatic, "A07-F04-DEDUP-STATIC", "query static candidates");
        HashSet<EntityHandle> requiredHits = oracle.RequiredActualHits(attention);
        A07Checks.RequireNoMissing(requiredHits, actualDynamic, "A07-F04-LARGE-NOMISS", "query required coverage hits");
        for (int index = result.DynamicWritten; index < dynamicBuffer.Length; index++)
        {
            A07Assert.Equal(dynamicSentinel, dynamicBuffer[index], assertionId, "dynamic buffer tail untouched");
        }

        for (int index = result.StaticWritten; index < staticBuffer.Length; index++)
        {
            A07Assert.Equal(staticSentinel, staticBuffer[index], assertionId, "static buffer tail untouched");
        }

        A07Assert.Equal(membershipVersion, router.Version, assertionId, "query leaves router version unchanged");
        A07Assert.Equal(staticVersion, staticIndex.Version, assertionId, "query leaves static version unchanged");
        return actualDynamic;
    }

    private static void ExpectCapacityFailure(
        DynamicLayerRouter router,
        A07Oracle oracle,
        StaticSpatialIndex staticIndex,
        StaticModel staticModel,
        BakedCell[] attention,
        int dynamicCapacity,
        int staticCapacity,
        string assertionId)
    {
        HashSet<EntityHandle> expectedDynamic = oracle.ExpectedDynamicCandidates(attention);
        HashSet<(long SceneId, long LocalId)> expectedStatic = staticModel.Expected(attention);
        EntityHandle dynamicSentinel = new EntityHandle(new WorldSession(871, 872), 71, 7);
        StaticKey staticSentinel = new StaticKey(new WorldSession(871, 872), 73, 74, 7);
        EntityHandle[] dynamicBefore = new EntityHandle[dynamicCapacity];
        StaticKey[] staticBefore = new StaticKey[staticCapacity];
        for (int index = 0; index < dynamicBefore.Length; index++)
        {
            dynamicBefore[index] = dynamicSentinel;
        }

        for (int index = 0; index < staticBefore.Length; index++)
        {
            staticBefore[index] = staticSentinel;
        }

        EntityHandle[] dynamicAfter = new EntityHandle[dynamicCapacity];
        StaticKey[] staticAfter = new StaticKey[staticCapacity];
        Array.Copy(dynamicBefore, dynamicAfter, dynamicBefore.Length);
        Array.Copy(staticBefore, staticAfter, staticBefore.Length);
        long membershipVersion = router.Version;
        long staticVersion = staticIndex.Version;
        LayerQueryResult result = router.Query(attention, staticIndex, dynamicAfter, staticAfter);
        A07Checks.RequireCapacityRejected(
            result,
            membershipVersion,
            staticVersion,
            expectedDynamic.Count,
            expectedStatic.Count,
            dynamicBefore,
            dynamicAfter,
            staticBefore,
            staticAfter,
            assertionId);
        A07Assert.Equal(membershipVersion, router.Version, assertionId, "capacity router version unchanged");
        A07Assert.Equal(staticVersion, staticIndex.Version, assertionId, "capacity static version unchanged");
    }

    private static void ExpectFailureDecision(
        LayerDecision actual,
        long expectedVersion,
        LayerRouteStatus expectedStatus,
        DynamicRoute expectedRoute,
        string assertionId,
        string label)
    {
        A07Assert.Equal(expectedVersion, actual.Version, assertionId, label + " version");
        A07Assert.Equal(expectedStatus, actual.Status, assertionId, label + " status");
        A07Assert.Equal(expectedRoute, actual.Route, assertionId, label + " route");
        A07Assert.Equal(false, actual.RouteChanged, assertionId, label + " routeChanged");
        A07Assert.Equal(0, actual.FineCellCount, assertionId, label + " fine count");
        A07Assert.Equal(0, actual.CoarseCellCount, assertionId, label + " coarse count");
        A07Assert.Equal(0, actual.AddedCells, assertionId, label + " added");
        A07Assert.Equal(0, actual.RemovedCells, assertionId, label + " removed");
    }

    private static void ExpectAssertion(string expectedId, Action action)
    {
        try
        {
            action();
        }
        catch (A07AssertionException exception)
        {
            if (exception.AssertionId != expectedId)
            {
                throw new A07AssertionException(
                    "A07-NEGCTRL",
                    "expected assertion " + expectedId + " got " + exception.AssertionId + " detail=" + exception.Message);
            }

            Console.WriteLine("RED_HIT assertion=" + expectedId);
            return;
        }

        throw new A07AssertionException("A07-NEGCTRL", "expected assertion " + expectedId + " did not fire");
    }

    private static void StaticDynamicSameCellAndStaticReadOnly()
    {
        string assertionId = "A07-F04-STATIC-SAME-CELL";
        WorldSession owner = new WorldSession(101, 1);
        StaticSpatialIndex staticIndex = new StaticSpatialIndex(owner, 2);
        StaticModel staticModel = new StaticModel();
        TestStaticScene scene = new TestStaticScene(11);
        BakedCell[] s1 = new[] { B(0, 0), B(1, 0) };
        BakedCell[] s2 = new[] { B(0, 0), B(0, 1) };
        BakedCell[] s3 = new[] { B(5, 5), B(6, 5), B(5, 6) };
        scene.Add(100, s1);
        scene.Add(200, s2);
        scene.Add(300, s3);
        staticModel.Add(11, 100, s1);
        staticModel.Add(11, 200, s2);
        staticModel.Add(11, 300, s3);
        A07Assert.Equal(WriteStatus.Queued, staticIndex.Import(scene), assertionId, "import scene");
        StaticStateView staticBefore = StaticStateCapture.Capture(staticIndex);
        DynamicLayerRouter router = new DynamicLayerRouter(owner, new LayerPolicy(2, 1, 3));
        A07Oracle oracle = new A07Oracle(owner, router.Policy);
        EntityHandle fine = H(owner, 0, 1);
        EntityHandle coarse = H(owner, 1, 1);
        EntityHandle large = H(owner, 2, 1);
        ApplyChecked(router, oracle, fine, new[] { B(0, 0), B(1, 0) }, assertionId);
        ApplyChecked(router, oracle, coarse, new[] { B(0, 0), B(1, 0), B(2, 0) }, assertionId);
        ApplyChecked(router, oracle, large, new[] { B(0, 0), B(1, 0), B(2, 0), B(3, 0) }, assertionId);
        BakedCell[] attention = new[] { B(0, 0) };
        List<EntityHandle> result = QueryAndVerify(router, oracle, staticIndex, staticModel, attention, assertionId);
        A07Checks.RequireNoMissing(new[] { fine, coarse, large }, result, assertionId, "same cell dynamic presence");
        QueryAndVerify(router, oracle, staticIndex, staticModel, new[] { B(1, 0) }, assertionId);
        QueryAndVerify(router, oracle, staticIndex, staticModel, new[] { B(6, 5) }, assertionId);
        ApplyChecked(router, oracle, fine, new[] { B(7, 7) }, assertionId);
        RemoveChecked(router, oracle, large, assertionId);
        QueryAndVerify(router, oracle, staticIndex, staticModel, new[] { B(0, 0) }, assertionId);
        StaticStateCapture.RequireSame(staticBefore, StaticStateCapture.Capture(staticIndex), "A07-F04-STATIC-READONLY");
    }

    private static void StaticDynamicSwapAndStableIdentity()
    {
        string assertionId = "A07-F04-STATIC-DYNAMIC-SWAP";
        WorldSession owner = new WorldSession(102, 1);
        StaticSpatialIndex staticIndex = new StaticSpatialIndex(owner, 1);
        StaticModel staticModel = new StaticModel();
        BakedCell[] cells = new[] { B(10, 10), B(11, 10) };
        TestStaticScene scene = new TestStaticScene(10);
        scene.Add(1, cells);
        staticModel.Add(10, 1, cells);
        A07Assert.Equal(WriteStatus.Queued, staticIndex.Import(scene), assertionId, "import scene 10");
        A07Assert.True(staticIndex.TryResolve(10, 1, out StaticKey oldKey), assertionId, "resolve old static key");
        DynamicLayerRouter router = new DynamicLayerRouter(owner, new LayerPolicy(2, 1, 3));
        A07Oracle oracle = new A07Oracle(owner, router.Policy);
        A07Assert.True(QueryAndVerify(router, oracle, staticIndex, staticModel, new[] { B(10, 10) }, assertionId).Count == 0,
            assertionId, "initial static only query");
        EntityHandle entity = H(owner, 0, 1);
        ApplyChecked(router, oracle, entity, cells, assertionId);
        List<EntityHandle> both = QueryAndVerify(router, oracle, staticIndex, staticModel, new[] { B(10, 10) }, assertionId);
        A07Checks.RequireNoMissing(new[] { entity }, both, assertionId, "dynamic joined static");
        A07Assert.Equal(WriteStatus.Queued, staticIndex.Remove(oldKey), assertionId, "remove static");
        staticModel.Remove(10, 1);
        List<EntityHandle> afterRemove = QueryAndVerify(router, oracle, staticIndex, staticModel, new[] { B(10, 10) }, assertionId);
        A07Checks.RequireSetEqual(new[] { entity }, afterRemove, assertionId, "dynamic remains after static removal");
        RemoveChecked(router, oracle, entity, assertionId);
        A07Assert.True(QueryAndVerify(router, oracle, staticIndex, staticModel, new[] { B(10, 10) }, assertionId).Count == 0,
            assertionId, "both removed query empty");
        TestStaticScene nextScene = new TestStaticScene(11);
        nextScene.Add(1, cells);
        staticModel.Add(11, 1, cells);
        A07Assert.Equal(WriteStatus.Queued, staticIndex.Import(nextScene), assertionId, "import scene 11");
        List<EntityHandle> nextStatic = QueryAndVerify(router, oracle, staticIndex, staticModel, new[] { B(10, 10) }, assertionId);
        A07Assert.True(nextStatic.Count == 0, assertionId, "swapped static only has no dynamic");
        A07Assert.True(!staticIndex.TryGet(oldKey, out _), assertionId, "old static key stale");
        A07Assert.True(staticIndex.TryResolve(11, 1, out StaticKey newKey) && newKey != oldKey, assertionId, "new static epoch identity");
    }

    private static void ThresholdExactAndBothSides()
    {
        string assertionId = "A07-F04-THRESHOLD-EXACT";
        WorldSession owner = new WorldSession(103, 1);
        DynamicLayerRouter router = new DynamicLayerRouter(owner, new LayerPolicy(2, 1, 3));
        A07Oracle oracle = new A07Oracle(owner, router.Policy);
        EntityHandle exact = H(owner, 0, 1);
        EntityHandle overFine = H(owner, 1, 1);
        EntityHandle overCoarse = H(owner, 2, 1);
        LayerDecision exactDecision = ApplyChecked(router, oracle, exact, new[] { B(0, 0), B(1, 0) }, assertionId);
        A07Checks.RequireCoverageCounts(exactDecision.FineCellCount, exactDecision.CoarseCellCount, 2, 1, assertionId, "fine exact limit");
        A07Checks.RequireRoute(exactDecision.Route, DynamicRoute.Fine, assertionId, "fine exact route");
        LayerDecision coarseDecision = ApplyChecked(router, oracle, overFine, new[] { B(0, 0), B(1, 0), B(2, 0) }, assertionId);
        A07Checks.RequireCoverageCounts(coarseDecision.FineCellCount, coarseDecision.CoarseCellCount, 3, 1, assertionId, "coarse exact limit");
        A07Checks.RequireRoute(coarseDecision.Route, DynamicRoute.Coarse, assertionId, "coarse exact route");
        LayerDecision largeDecision = ApplyChecked(router, oracle, overCoarse, new[] { B(0, 0), B(1, 0), B(2, 0), B(3, 0) }, assertionId);
        A07Checks.RequireCoverageCounts(largeDecision.FineCellCount, largeDecision.CoarseCellCount, 4, 2, assertionId, "coarse over limit");
        A07Checks.RequireRoute(largeDecision.Route, DynamicRoute.Large, assertionId, "over coarse route");

        DynamicLayerRouter ratioOne = new DynamicLayerRouter(owner, new LayerPolicy(0, 2, 1));
        A07Oracle ratioOracle = new A07Oracle(owner, ratioOne.Policy);
        LayerDecision ratioCoarse = ApplyChecked(ratioOne, ratioOracle, H(owner, 3, 1), new[] { B(0, 0), B(2, 0) }, assertionId);
        A07Checks.RequireRoute(ratioCoarse.Route, DynamicRoute.Coarse, assertionId, "ratio one coarse exact");
        LayerDecision ratioLarge = ApplyChecked(ratioOne, ratioOracle, H(owner, 4, 1), new[] { B(0, 0), B(2, 0), B(4, 0) }, assertionId);
        A07Checks.RequireRoute(ratioLarge.Route, DynamicRoute.Large, assertionId, "ratio one large");

        DynamicLayerRouter zeroCoarse = new DynamicLayerRouter(owner, new LayerPolicy(1, 0, 3));
        A07Oracle zeroCoarseOracle = new A07Oracle(owner, zeroCoarse.Policy);
        A07Checks.RequireRoute(ApplyChecked(zeroCoarse, zeroCoarseOracle, H(owner, 5, 1), new[] { B(0, 0) }, assertionId).Route,
            DynamicRoute.Fine, assertionId, "zero coarse fine single");
        A07Checks.RequireRoute(ApplyChecked(zeroCoarse, zeroCoarseOracle, H(owner, 6, 1), new[] { B(0, 0), B(1, 0) }, assertionId).Route,
            DynamicRoute.Large, assertionId, "zero coarse large");

        DynamicLayerRouter zeroFine = new DynamicLayerRouter(owner, new LayerPolicy(0, 1, 3));
        A07Oracle zeroFineOracle = new A07Oracle(owner, zeroFine.Policy);
        A07Checks.RequireRoute(ApplyChecked(zeroFine, zeroFineOracle, H(owner, 7, 1), new[] { B(0, 0) }, assertionId).Route,
            DynamicRoute.Coarse, assertionId, "zero fine coarse single");
        A07Checks.RequireRoute(ApplyChecked(zeroFine, zeroFineOracle, H(owner, 8, 1), new[] { B(0, 0), B(3, 0) }, assertionId).Route,
            DynamicRoute.Large, assertionId, "zero fine large two coarse");
    }

    private static void PolicyValidation()
    {
        string assertionId = "A07-F04-POLICY-VALID";
        WorldSession owner = new WorldSession(104, 1);
        A07Assert.Throws<ArgumentOutOfRangeException>(() => new LayerPolicy(-1, 0, 1), assertionId, "negative fine limit");
        A07Assert.Throws<ArgumentOutOfRangeException>(() => new LayerPolicy(0, -1, 1), assertionId, "negative coarse limit");
        A07Assert.Throws<ArgumentOutOfRangeException>(() => new LayerPolicy(0, 0, 0), assertionId, "zero ratio");
        A07Assert.Throws<ArgumentOutOfRangeException>(() => new LayerPolicy(0, 0, -2), assertionId, "negative ratio");
        A07Assert.Throws<ArgumentOutOfRangeException>(() => new DynamicLayerRouter(new WorldSession(0, 1), new LayerPolicy(1, 1, 1)),
            assertionId, "zero world");
        A07Assert.Throws<ArgumentOutOfRangeException>(() => new DynamicLayerRouter(new WorldSession(1, 0), new LayerPolicy(1, 1, 1)),
            assertionId, "zero session");
        A07Assert.Throws<ArgumentOutOfRangeException>(() =>
            new DynamicLayerRouter(owner, new LayerPolicy { FineCellLimit = -1, CoarseCellLimit = 0, CoarseRatio = 1 }),
            assertionId, "init negative fine");
        A07Assert.Throws<ArgumentOutOfRangeException>(() =>
            new DynamicLayerRouter(owner, new LayerPolicy { FineCellLimit = 0, CoarseCellLimit = -1, CoarseRatio = 1 }),
            assertionId, "init negative coarse");
        A07Assert.Throws<ArgumentOutOfRangeException>(() =>
            new DynamicLayerRouter(owner, new LayerPolicy { FineCellLimit = 0, CoarseCellLimit = 0, CoarseRatio = 0 }),
            assertionId, "init zero ratio");
        A07Assert.Throws<ArgumentOutOfRangeException>(() => new DynamicLayerRouter(owner, default(LayerPolicy)),
            assertionId, "default policy invalid ratio");
        LayerPolicy policy = new LayerPolicy(0, 0, 2);
        LayerPolicy withPolicy = policy with { FineCellLimit = 3 };
        DynamicLayerRouter router = new DynamicLayerRouter(owner, withPolicy);
        A07Assert.Equal(owner, router.Owner, assertionId, "router owner");
        A07Assert.Equal(withPolicy, router.Policy, assertionId, "router policy");
        A07Assert.Equal(3, router.Policy.FineCellLimit, assertionId, "policy with value");
    }

    private static void FineCoarseLargeBidirectionalMigration()
    {
        string assertionId = "A07-F04-MIGRATION-VISIBLE";
        WorldSession owner = new WorldSession(105, 1);
        StaticSpatialIndex staticIndex = new StaticSpatialIndex(owner, 1);
        StaticModel staticModel = new StaticModel();
        DynamicLayerRouter router = new DynamicLayerRouter(owner, new LayerPolicy(2, 1, 3));
        A07Oracle oracle = new A07Oracle(owner, router.Policy);
        EntityHandle entity = H(owner, 0, 1);

        LayerDecision first = ApplyChecked(router, oracle, entity, new[] { B(0, 0) }, assertionId);
        A07Checks.RequireRoute(first.Route, DynamicRoute.Fine, assertionId, "initial fine");
        A07Assert.Equal(false, first.RouteChanged, assertionId, "initial registration not migration");
        List<EntityHandle> atOrigin = QueryAndVerify(router, oracle, staticIndex, staticModel, new[] { B(0, 0) }, assertionId);
        A07Checks.RequireSetEqual(new[] { entity }, atOrigin, assertionId, "fine visible at origin");

        LayerDecision toCoarse = ApplyChecked(router, oracle, entity, new[] { B(0, 0), B(1, 0), B(2, 0) }, assertionId);
        A07Checks.RequireRoute(toCoarse.Route, DynamicRoute.Coarse, assertionId, "grow to coarse");
        A07Assert.Equal(true, toCoarse.RouteChanged, assertionId, "fine to coarse changed");
        A07Assert.Equal(1, toCoarse.AddedCells, assertionId, "fine to coarse added");
        A07Assert.Equal(1, toCoarse.RemovedCells, assertionId, "fine to coarse removed");
        A07Assert.Equal(1L, router.RouteMigrations, assertionId, "migration count after coarse");
        QueryAndVerify(router, oracle, staticIndex, staticModel, new[] { B(2, 0) }, assertionId);
        QueryAndVerify(router, oracle, staticIndex, staticModel, new[] { B(3, 0) }, assertionId);

        LayerDecision toLarge = ApplyChecked(router, oracle, entity, new[] { B(0, 0), B(1, 0), B(2, 0), B(3, 0) }, assertionId);
        A07Checks.RequireRoute(toLarge.Route, DynamicRoute.Large, assertionId, "grow to large");
        A07Assert.Equal(true, toLarge.RouteChanged, assertionId, "coarse to large changed");
        A07Assert.Equal(1, toLarge.AddedCells, assertionId, "coarse to large added");
        A07Assert.Equal(1, toLarge.RemovedCells, assertionId, "coarse to large removed");
        A07Assert.Equal(2L, router.RouteMigrations, assertionId, "migration count after large");
        List<EntityHandle> farLarge = QueryAndVerify(router, oracle, staticIndex, staticModel, new[] { B(3, 0) }, assertionId);
        A07Checks.RequireSetEqual(new[] { entity }, farLarge, assertionId, "large visible far edge");
        A07Assert.True(QueryAndVerify(router, oracle, staticIndex, staticModel, new[] { B(4, 0) }, assertionId).Count == 0,
            assertionId, "large outside proof empty");

        LayerDecision shrinkCoarse = ApplyChecked(router, oracle, entity, new[] { B(9, 0), B(10, 0), B(11, 0) }, assertionId);
        A07Checks.RequireRoute(shrinkCoarse.Route, DynamicRoute.Coarse, assertionId, "shrink to coarse");
        A07Assert.Equal(true, shrinkCoarse.RouteChanged, assertionId, "large to coarse changed");
        A07Assert.Equal(3L, router.RouteMigrations, assertionId, "migration count after shrink coarse");
        QueryAndVerify(router, oracle, staticIndex, staticModel, new[] { B(9, 0) }, assertionId);
        A07Assert.True(QueryAndVerify(router, oracle, staticIndex, staticModel, new[] { B(0, 0) }, assertionId).Count == 0,
            assertionId, "old large place empty after shrink");

        LayerDecision shrinkFine = ApplyChecked(router, oracle, entity, new[] { B(9, 0), B(10, 0) }, assertionId);
        A07Checks.RequireRoute(shrinkFine.Route, DynamicRoute.Fine, assertionId, "shrink to fine");
        A07Assert.Equal(true, shrinkFine.RouteChanged, assertionId, "coarse to fine changed");
        A07Assert.Equal(2, shrinkFine.AddedCells, assertionId, "coarse to fine added");
        A07Assert.Equal(1, shrinkFine.RemovedCells, assertionId, "coarse to fine removed");
        A07Assert.Equal(4L, router.RouteMigrations, assertionId, "migration count after shrink fine");
        List<EntityHandle> fineAgain = QueryAndVerify(router, oracle, staticIndex, staticModel, new[] { B(9, 0), B(10, 0), B(9, 0) }, assertionId);
        A07Checks.RequireSetEqual(new[] { entity }, fineAgain, assertionId, "fine again single deduped entity");
        A07Assert.True(QueryAndVerify(router, oracle, staticIndex, staticModel, new[] { B(11, 0) }, assertionId).Count == 0,
            assertionId, "removed coarse candidate empty");
    }

    private static void FailureAtomicity()
    {
        string assertionId = "A07-F04-FAILURE-ATOMIC";
        WorldSession owner = new WorldSession(106, 1);
        StaticSpatialIndex staticIndex = new StaticSpatialIndex(owner, 1);
        StaticModel staticModel = new StaticModel();
        DynamicLayerRouter router = new DynamicLayerRouter(owner, new LayerPolicy(2, 1, 3));
        A07Oracle oracle = new A07Oracle(owner, router.Policy);
        EntityHandle e1 = H(owner, 0, 1);
        EntityHandle e2 = H(owner, 1, 1);
        EntityHandle e3 = H(owner, 2, 1);
        EntityHandle staleOld = H(owner, 10, 1);
        EntityHandle staleNew = H(owner, 10, 2);
        ApplyChecked(router, oracle, e1, new[] { B(0, 0), B(1, 0) }, assertionId);
        ApplyChecked(router, oracle, e2, new[] { B(0, 0), B(1, 0), B(2, 0) }, assertionId);
        ApplyChecked(router, oracle, e3, new[] { B(0, 0), B(1, 0), B(2, 0), B(3, 0) }, assertionId);
        ApplyChecked(router, oracle, staleNew, new[] { B(10, 10) }, assertionId);
        EntityHandle[] badHandles = new[]
        {
            default(EntityHandle),
            new EntityHandle(new WorldSession(owner.WorldId + 1, owner.SessionId), 0, 1),
            new EntityHandle(new WorldSession(owner.WorldId, owner.SessionId + 1), 0, 1),
            new EntityHandle(owner, -1, 1),
            new EntityHandle(owner, 3, 0)
        };
        RouterStateView snapshot = RouterStateCapture.Capture(router, oracle, badHandles);
        for (int index = 0; index < badHandles.Length; index++)
        {
            EntityHandle bad = badHandles[index];
            LayerDecision applyBad = router.ApplyCoverage(bad, new[] { B(9, 9) });
            ExpectFailureDecision(applyBad, router.Version, LayerRouteStatus.InvalidHandle, DynamicRoute.None, assertionId, "bad handle apply " + index);
            LayerDecision removeBad = router.Remove(bad);
            ExpectFailureDecision(removeBad, router.Version, LayerRouteStatus.InvalidHandle, DynamicRoute.None, assertionId, "bad handle remove " + index);
        }

        EntityHandle fresh = H(owner, 5, 1);
        ExpectFailureDecision(router.ApplyCoverage(fresh, ReadOnlySpan<BakedCell>.Empty), router.Version,
            LayerRouteStatus.InvalidInput, DynamicRoute.None, assertionId, "empty new coverage");
        ExpectFailureDecision(router.ApplyCoverage(fresh, new[] { B(6, 6), B(6, 6) }), router.Version,
            LayerRouteStatus.InvalidInput, DynamicRoute.None, assertionId, "duplicate new coverage");
        ExpectFailureDecision(router.ApplyCoverage(e1, ReadOnlySpan<BakedCell>.Empty), router.Version,
            LayerRouteStatus.InvalidInput, DynamicRoute.Fine, assertionId, "empty existing coverage");
        ExpectFailureDecision(router.ApplyCoverage(e1, new[] { B(0, 0), B(0, 0) }), router.Version,
            LayerRouteStatus.InvalidInput, DynamicRoute.Fine, assertionId, "duplicate existing coverage");
        RouterStateCapture.RequireSame(snapshot, RouterStateCapture.Capture(router, oracle, badHandles), assertionId);
        A07Checks.VerifyRouterState(router, oracle, assertionId);

        EntityHandle conflictOld = H(owner, 7, 1);
        EntityHandle conflictNew = H(owner, 7, 2);
        ApplyChecked(router, oracle, conflictOld, new[] { B(7, 7) }, assertionId);
        RouterStateView conflictSnapshot = RouterStateCapture.Capture(router, oracle, conflictNew);
        ExpectFailureDecision(router.ApplyCoverage(conflictNew, new[] { B(7, 7) }), router.Version,
            LayerRouteStatus.Conflict, DynamicRoute.None, assertionId, "new generation while old live");
        RouterStateCapture.RequireSame(conflictSnapshot, RouterStateCapture.Capture(router, oracle, conflictNew), assertionId);
        ExpectFailureDecision(router.Remove(conflictNew), router.Version,
            LayerRouteStatus.Conflict, DynamicRoute.None, assertionId, "remove new generation while old live");
        RouterStateCapture.RequireSame(conflictSnapshot, RouterStateCapture.Capture(router, oracle, conflictNew), assertionId);
        RemoveChecked(router, oracle, conflictOld, assertionId);
        ApplyChecked(router, oracle, conflictNew, new[] { B(7, 7) }, assertionId);

        RouterStateView staleSnapshot = RouterStateCapture.Capture(router, oracle, staleOld);
        ExpectFailureDecision(router.ApplyCoverage(staleOld, new[] { B(10, 10) }), router.Version,
            LayerRouteStatus.StaleGeneration, DynamicRoute.None, assertionId, "stale generation apply");
        ExpectFailureDecision(router.Remove(staleOld), router.Version,
            LayerRouteStatus.StaleGeneration, DynamicRoute.None, assertionId, "stale generation remove");
        RouterStateCapture.RequireSame(staleSnapshot, RouterStateCapture.Capture(router, oracle, staleOld), assertionId);
        A07Checks.VerifyRouterState(router, oracle, assertionId);

        StaticSpatialIndex foreignIndex = new StaticSpatialIndex(new WorldSession(owner.WorldId + 1, owner.SessionId), 1);
        TestStaticScene foreignScene = new TestStaticScene(1);
        foreignScene.Add(1, B(0, 0));
        A07Assert.Equal(WriteStatus.Queued, foreignIndex.Import(foreignScene), assertionId, "import foreign static scene");
        RouterStateView querySnapshot = RouterStateCapture.Capture(router, oracle, badHandles);
        EntityHandle[] dynamicBuffer = new EntityHandle[] { H(owner, 90, 1), H(owner, 91, 1) };
        StaticKey[] staticBuffer = new StaticKey[] { new StaticKey(owner, 90, 1, 1) };
        EntityHandle[] dynamicBefore = new EntityHandle[dynamicBuffer.Length];
        StaticKey[] staticBefore = new StaticKey[staticBuffer.Length];
        Array.Copy(dynamicBuffer, dynamicBefore, dynamicBuffer.Length);
        Array.Copy(staticBuffer, staticBefore, staticBuffer.Length);
        LayerQueryResult foreignResult = router.Query(new[] { B(0, 0) }, foreignIndex, dynamicBuffer, staticBuffer);
        A07Assert.Equal(LayerQueryStatus.InvalidInput, foreignResult.Status, assertionId, "foreign static status");
        A07Assert.Equal(router.Version, foreignResult.MembershipVersion, assertionId, "foreign static membership version");
        A07Assert.Equal(foreignIndex.Version, foreignResult.StaticVersion, assertionId, "foreign static version");
        A07Assert.Equal(0, foreignResult.DynamicRequired, assertionId, "foreign static dynamic required");
        A07Assert.Equal(0, foreignResult.StaticRequired, assertionId, "foreign static static required");
        A07Assert.Equal(0, foreignResult.DynamicWritten, assertionId, "foreign static dynamic written");
        A07Assert.Equal(0, foreignResult.StaticWritten, assertionId, "foreign static static written");
        for (int index = 0; index < dynamicBuffer.Length; index++)
        {
            A07Assert.Equal(dynamicBefore[index], dynamicBuffer[index], assertionId, "foreign query dynamic buffer untouched");
        }

        for (int index = 0; index < staticBuffer.Length; index++)
        {
            A07Assert.Equal(staticBefore[index], staticBuffer[index], assertionId, "foreign query static buffer untouched");
        }

        RouterStateCapture.RequireSame(querySnapshot, RouterStateCapture.Capture(router, oracle, badHandles), assertionId);
        A07Assert.Throws<ArgumentNullException>(() => router.Query(new[] { B(0, 0) }, null!, dynamicBuffer, staticBuffer),
            assertionId, "null static index rejected");
        ApplyChecked(router, oracle, fresh, new[] { B(8, 8) }, assertionId);
    }

    private static void NegativeCoordinatesAndLayerIsolation()
    {
        string assertionId = "A07-F04-LAYER-ISOLATION";
        WorldSession owner = new WorldSession(107, 1);
        DynamicLayerRouter router = new DynamicLayerRouter(owner, new LayerPolicy(1, 1, 3));
        A07Oracle oracle = new A07Oracle(owner, router.Policy);
        StaticSpatialIndex staticIndex = new StaticSpatialIndex(owner, 1);
        StaticModel staticModel = new StaticModel();
        EntityHandle fine = H(owner, 0, 1);
        EntityHandle coarse = H(owner, 1, 1);
        EntityHandle fineNegative = H(owner, 2, 2);
        EntityHandle coarseNegative = H(owner, 3, 3);
        EntityHandle coarseNegativeTwo = H(owner, 4, 4);
        EntityHandle large = H(owner, 5, 5);
        ApplyChecked(router, oracle, fine, new[] { B(0, 0) }, assertionId);
        ApplyChecked(router, oracle, coarse, new[] { B(0, 1), B(1, 1) }, assertionId);
        ApplyChecked(router, oracle, fineNegative, new[] { B(-1, 0) }, assertionId);
        ApplyChecked(router, oracle, coarseNegative, new[] { B(-1, 1), B(-2, 1) }, assertionId);
        ApplyChecked(router, oracle, coarseNegativeTwo, new[] { B(-4, 0), B(-5, 0) }, assertionId);
        ApplyChecked(router, oracle, large, new[] { B(0, 0), B(3, 0), B(4, 0) }, assertionId);

        A07Checks.RequireBucketMembers(new[] { fine }, RouterStateCapture.ReadBucket(router, new CellKey(IndexLayer.Fine, 0, 0)), assertionId, "Fine(0,0)");
        A07Checks.RequireBucketMembers(new[] { coarse }, RouterStateCapture.ReadBucket(router, new CellKey(IndexLayer.Coarse, 0, 0)), assertionId, "Coarse(0,0)");
        A07Checks.RequireBucketMembers(new[] { large }, RouterStateCapture.ReadBucket(router, new CellKey(IndexLayer.Large, 0, 0)), assertionId, "Large(0,0)");
        A07Checks.RequireBucketMembers(new[] { fineNegative }, RouterStateCapture.ReadBucket(router, new CellKey(IndexLayer.Fine, -1, 0)), assertionId, "Fine(-1,0)");
        A07Checks.RequireBucketMembers(new[] { coarseNegative }, RouterStateCapture.ReadBucket(router, new CellKey(IndexLayer.Coarse, -1, 0)), assertionId, "Coarse(-1,0)");
        A07Checks.RequireBucketMembers(new[] { coarseNegativeTwo }, RouterStateCapture.ReadBucket(router, new CellKey(IndexLayer.Coarse, -2, 0)), assertionId, "Coarse(-2,0)");
        A07Checks.RequireBucketMembers(Array.Empty<EntityHandle>(), RouterStateCapture.ReadBucket(router, new CellKey(IndexLayer.Fine, 1, 0)), assertionId, "Fine(1,0) empty");

        List<EntityHandle> origin = QueryAndVerify(router, oracle, staticIndex, staticModel, new[] { B(0, 0) }, assertionId);
        A07Checks.RequireSetEqual(new[] { fine, coarse, large }, origin, assertionId, "attention (0,0) layer union");
        List<EntityHandle> one = QueryAndVerify(router, oracle, staticIndex, staticModel, new[] { B(1, 0) }, assertionId);
        A07Checks.RequireSetEqual(new[] { coarse, large }, one, assertionId, "attention (1,0) no fine leak");
        List<EntityHandle> negativeOne = QueryAndVerify(router, oracle, staticIndex, staticModel, new[] { B(-1, 0) }, assertionId);
        A07Checks.RequireSetEqual(new[] { fineNegative, coarseNegative }, negativeOne, assertionId, "attention (-1,0) fine and coarse distinct");
        List<EntityHandle> negativeThree = QueryAndVerify(router, oracle, staticIndex, staticModel, new[] { B(-3, 0) }, assertionId);
        A07Checks.RequireSetEqual(new[] { coarseNegative }, negativeThree, assertionId, "attention (-3,0) floor coarse -1");
        List<EntityHandle> negativeFour = QueryAndVerify(router, oracle, staticIndex, staticModel, new[] { B(-4, 0) }, assertionId);
        A07Checks.RequireSetEqual(new[] { coarseNegativeTwo }, negativeFour, assertionId, "attention (-4,0) floor coarse -2");
        List<EntityHandle> negativeFive = QueryAndVerify(router, oracle, staticIndex, staticModel, new[] { B(-5, 0) }, assertionId);
        A07Checks.RequireSetEqual(new[] { coarseNegativeTwo }, negativeFive, assertionId, "attention (-5,0) floor coarse -2");
        List<EntityHandle> farRight = QueryAndVerify(router, oracle, staticIndex, staticModel, new[] { B(4, 0) }, assertionId);
        A07Checks.RequireSetEqual(new[] { large }, farRight, assertionId, "attention (4,0) large proof");
        A07Assert.True(QueryAndVerify(router, oracle, staticIndex, staticModel, new[] { B(5, 0) }, assertionId).Count == 0,
            assertionId, "attention (5,0) outside all layers");
    }

    private static void LargeFarFromRepresentativeCell()
    {
        string assertionId = "A07-F04-LARGE-NOMISS";
        WorldSession owner = new WorldSession(108, 1);
        DynamicLayerRouter router = new DynamicLayerRouter(owner, new LayerPolicy(1, 1, 3));
        A07Oracle oracle = new A07Oracle(owner, router.Policy);
        StaticSpatialIndex staticIndex = new StaticSpatialIndex(owner, 1);
        StaticModel staticModel = new StaticModel();
        EntityHandle farLarge = H(owner, 0, 1);
        BakedCell[] farCells = new BakedCell[16];
        int cursor = 0;
        for (int x = 100; x <= 103; x++)
        {
            for (int z = 200; z <= 203; z++)
            {
                farCells[cursor++] = B(x, z);
            }
        }

        LayerDecision farDecision = ApplyChecked(router, oracle, farLarge, farCells, assertionId);
        A07Checks.RequireCoverageCounts(farDecision.FineCellCount, farDecision.CoarseCellCount, 16, 4, assertionId, "far large counts");
        A07Checks.RequireRoute(farDecision.Route, DynamicRoute.Large, assertionId, "far large route");
        List<EntityHandle> farCorner = QueryAndVerify(router, oracle, staticIndex, staticModel, new[] { B(103, 203) }, assertionId);
        A07Checks.RequireNoMissing(new[] { farLarge }, farCorner, assertionId, "far corner large candidate");
        QueryAndVerify(router, oracle, staticIndex, staticModel, new[] { B(100, 200) }, assertionId);
        QueryAndVerify(router, oracle, staticIndex, staticModel, new[] { B(101, 202) }, assertionId);
        A07Assert.True(QueryAndVerify(router, oracle, staticIndex, staticModel, new[] { B(99, 203) }, assertionId).Count == 0,
            assertionId, "outside bbox x rejected");
        A07Assert.True(QueryAndVerify(router, oracle, staticIndex, staticModel, new[] { B(104, 200) }, assertionId).Count == 0,
            assertionId, "outside bbox x+1 rejected");

        EntityHandle negativeLarge = H(owner, 1, 1);
        BakedCell[] negativeCells = new[] { B(-10, 5), B(-9, 5), B(-8, 5), B(-7, 5) };
        LayerDecision negativeDecision = ApplyChecked(router, oracle, negativeLarge, negativeCells, assertionId);
        A07Checks.RequireCoverageCounts(negativeDecision.FineCellCount, negativeDecision.CoarseCellCount, 4, 2, assertionId, "negative large counts");
        A07Checks.RequireRoute(negativeDecision.Route, DynamicRoute.Large, assertionId, "negative large route");
        QueryAndVerify(router, oracle, staticIndex, staticModel, new[] { B(-10, 5) }, assertionId);
        QueryAndVerify(router, oracle, staticIndex, staticModel, new[] { B(-7, 5) }, assertionId);
        A07Assert.True(QueryAndVerify(router, oracle, staticIndex, staticModel, new[] { B(-11, 5) }, assertionId).Count == 0,
            assertionId, "negative bbox left outside rejected");
        A07Assert.True(QueryAndVerify(router, oracle, staticIndex, staticModel, new[] { B(-6, 5) }, assertionId).Count == 0,
            assertionId, "negative bbox right outside rejected");
    }

    private static void NoCoverageTruncation()
    {
        string assertionId = "A07-F04-INCOMPLETE-COVERAGE";
        WorldSession owner = new WorldSession(109, 1);
        DynamicLayerRouter router = new DynamicLayerRouter(owner, new LayerPolicy(2, 1, 3));
        A07Oracle oracle = new A07Oracle(owner, router.Policy);
        StaticSpatialIndex staticIndex = new StaticSpatialIndex(owner, 1);
        StaticModel staticModel = new StaticModel();
        EntityHandle entity = H(owner, 0, 1);
        BakedCell[] coverage = new BakedCell[100];
        int cursor = 0;
        for (int x = 200; x <= 209; x++)
        {
            for (int z = 300; z <= 309; z++)
            {
                coverage[cursor++] = B(x, z);
            }
        }

        LayerDecision decision = ApplyChecked(router, oracle, entity, coverage, assertionId);
        A07Checks.RequireCoverageCounts(decision.FineCellCount, decision.CoarseCellCount, 100, 16, assertionId, "full coverage counts");
        A07Checks.RequireRoute(decision.Route, DynamicRoute.Large, assertionId, "full coverage large route");
        A07Assert.Equal(1, decision.AddedCells, assertionId, "large adds single representative member");
        A07Assert.True(RouterStateCapture.ReadBucket(router, new CellKey(IndexLayer.Fine, 200, 300)).Count == 0,
            assertionId, "no truncated fine registration");
        A07Assert.True(RouterStateCapture.ReadBucket(router, new CellKey(IndexLayer.Coarse, 66, 100)).Count == 0,
            assertionId, "no truncated coarse registration");
        QueryAndVerify(router, oracle, staticIndex, staticModel, new[] { B(209, 309) }, assertionId);
        QueryAndVerify(router, oracle, staticIndex, staticModel, new[] { B(200, 300) }, assertionId);
        A07Assert.True(QueryAndVerify(router, oracle, staticIndex, staticModel, new[] { B(210, 309) }, assertionId).Count == 0,
            assertionId, "outside full coverage proof empty");
        ExpectCapacityFailure(router, oracle, staticIndex, staticModel, new[] { B(209, 309) }, 0, 0, "A07-F04-CAPACITY-NO-WRITE");
    }

    private static void JointQueryIdentityDedup()
    {
        string assertionId = "A07-F04-DEDUP-DYNAMIC";
        WorldSession owner = new WorldSession(110, 1);
        StaticSpatialIndex staticIndex = new StaticSpatialIndex(owner, 2);
        StaticModel staticModel = new StaticModel();
        TestStaticScene sceneA = new TestStaticScene(1);
        sceneA.Add(5, B(0, 0), B(1, 0), B(2, 0));
        sceneA.Add(6, B(0, 0));
        TestStaticScene sceneB = new TestStaticScene(2);
        sceneB.Add(5, B(0, 0), B(2, 0));
        staticModel.Add(1, 5, B(0, 0), B(1, 0), B(2, 0));
        staticModel.Add(1, 6, B(0, 0));
        staticModel.Add(2, 5, B(0, 0), B(2, 0));
        A07Assert.Equal(WriteStatus.Queued, staticIndex.Import(sceneA), assertionId, "import scene A");
        A07Assert.Equal(WriteStatus.Queued, staticIndex.Import(sceneB), assertionId, "import scene B");
        DynamicLayerRouter router = new DynamicLayerRouter(owner, new LayerPolicy(2, 1, 3));
        A07Oracle oracle = new A07Oracle(owner, router.Policy);
        EntityHandle e1 = H(owner, 0, 1);
        EntityHandle e2 = H(owner, 1, 2);
        EntityHandle e3 = H(owner, 2, 3);
        EntityHandle e4 = H(owner, 3, 4);
        ApplyChecked(router, oracle, e1, new[] { B(0, 0), B(1, 0) }, assertionId);
        ApplyChecked(router, oracle, e2, new[] { B(0, 0), B(1, 0), B(2, 0) }, assertionId);
        ApplyChecked(router, oracle, e3, new[] { B(0, 0), B(1, 0), B(2, 0), B(3, 0) }, assertionId);
        ApplyChecked(router, oracle, e4, new[] { B(1, 0), B(2, 0) }, assertionId);
        BakedCell[] duplicatedAttention = new[] { B(0, 0), B(0, 0), B(1, 0), B(2, 0), B(0, 0) };
        List<EntityHandle> union = QueryAndVerify(router, oracle, staticIndex, staticModel, duplicatedAttention, assertionId);
        A07Checks.RequireSetEqual(new[] { e1, e2, e3, e4 }, union, "A07-F04-DEDUP-DYNAMIC", "multi attention dynamic union");
        List<EntityHandle> onlyLarge = QueryAndVerify(router, oracle, staticIndex, staticModel, new[] { B(3, 0) }, assertionId);
        A07Checks.RequireSetEqual(new[] { e3 }, onlyLarge, assertionId, "attention 3 only large");
        A07Assert.True(QueryAndVerify(router, oracle, staticIndex, staticModel, Array.Empty<BakedCell>(), assertionId).Count == 0,
            assertionId, "empty attention complete");
        A07Checks.VerifyRouterState(router, oracle, assertionId);
    }

    private static void CapacityInsufficientNoWrite()
    {
        string assertionId = "A07-F04-CAPACITY-NO-WRITE";
        WorldSession owner = new WorldSession(111, 1);
        StaticSpatialIndex staticIndex = new StaticSpatialIndex(owner, 2);
        StaticModel staticModel = new StaticModel();
        TestStaticScene scene = new TestStaticScene(3);
        scene.Add(1, B(0, 0));
        scene.Add(2, B(1, 0));
        scene.Add(3, B(50, 50));
        staticModel.Add(3, 1, B(0, 0));
        staticModel.Add(3, 2, B(1, 0));
        staticModel.Add(3, 3, B(50, 50));
        A07Assert.Equal(WriteStatus.Queued, staticIndex.Import(scene), assertionId, "import scene");
        DynamicLayerRouter router = new DynamicLayerRouter(owner, new LayerPolicy(2, 1, 3));
        A07Oracle oracle = new A07Oracle(owner, router.Policy);
        ApplyChecked(router, oracle, H(owner, 0, 1), new[] { B(0, 0), B(1, 0) }, assertionId);
        ApplyChecked(router, oracle, H(owner, 1, 1), new[] { B(0, 0) }, assertionId);
        ApplyChecked(router, oracle, H(owner, 2, 1), new[] { B(0, 0), B(1, 0), B(2, 0) }, assertionId);
        ApplyChecked(router, oracle, H(owner, 3, 1), new[] { B(0, 0), B(1, 0), B(2, 0), B(3, 0) }, assertionId);
        BakedCell[] attention = new[] { B(0, 0), B(1, 0) };
        HashSet<EntityHandle> expectedDynamic = oracle.ExpectedDynamicCandidates(attention);
        HashSet<(long SceneId, long LocalId)> expectedStatic = staticModel.Expected(attention);
        A07Assert.Equal(4, expectedDynamic.Count, assertionId, "expected dynamic count");
        A07Assert.Equal(2, expectedStatic.Count, assertionId, "expected static count");
        ExpectCapacityFailure(router, oracle, staticIndex, staticModel, attention, 3, 2, assertionId);
        ExpectCapacityFailure(router, oracle, staticIndex, staticModel, attention, 4, 1, assertionId);
        ExpectCapacityFailure(router, oracle, staticIndex, staticModel, attention, 3, 1, assertionId);
        ExpectCapacityFailure(router, oracle, staticIndex, staticModel, attention, 0, 2, assertionId);
        ExpectCapacityFailure(router, oracle, staticIndex, staticModel, attention, 4, 0, assertionId);
        EntityHandle[] exactDynamic = new EntityHandle[4];
        StaticKey[] exactStatic = new StaticKey[2];
        LayerQueryResult exact = router.Query(attention, staticIndex, exactDynamic, exactStatic);
        A07Assert.Equal(LayerQueryStatus.Complete, exact.Status, assertionId, "exact capacity status");
        A07Assert.Equal(4, exact.DynamicRequired, assertionId, "exact capacity dynamic required");
        A07Assert.Equal(4, exact.DynamicWritten, assertionId, "exact capacity dynamic written");
        A07Assert.Equal(2, exact.StaticRequired, assertionId, "exact capacity static required");
        A07Assert.Equal(2, exact.StaticWritten, assertionId, "exact capacity static written");
        QueryAndVerify(router, oracle, staticIndex, staticModel, attention, assertionId);
        LayerQueryResult emptyZero = router.Query(Array.Empty<BakedCell>(), staticIndex, Span<EntityHandle>.Empty, Span<StaticKey>.Empty);
        A07Assert.Equal(LayerQueryStatus.Complete, emptyZero.Status, assertionId, "empty attention zero buffers complete");
        A07Assert.Equal(0, emptyZero.DynamicRequired, assertionId, "empty attention dynamic required");
        A07Assert.Equal(0, emptyZero.StaticRequired, assertionId, "empty attention static required");
        StaticKey staticSentinel = new StaticKey(owner, 9, 9, 9);
        StaticKey[] oneStatic = new StaticKey[2];
        oneStatic[0] = staticSentinel;
        oneStatic[1] = staticSentinel;
        LayerQueryResult zeroDynamic = router.Query(new[] { B(50, 50) }, staticIndex, Span<EntityHandle>.Empty, oneStatic);
        A07Assert.Equal(LayerQueryStatus.Complete, zeroDynamic.Status, assertionId, "zero dynamic required complete");
        A07Assert.Equal(0, zeroDynamic.DynamicRequired, assertionId, "zero dynamic required value");
        A07Assert.Equal(0, zeroDynamic.DynamicWritten, assertionId, "zero dynamic written value");
        A07Assert.Equal(1, zeroDynamic.StaticRequired, assertionId, "one static required value");
        A07Assert.Equal(1, zeroDynamic.StaticWritten, assertionId, "one static written value");
        A07Assert.True(staticIndex.TryGet(oneStatic[0], out _) && oneStatic[0].SceneId == 3 && oneStatic[0].LocalId == 3,
            assertionId, "zero dynamic static result");
        A07Assert.Equal(staticSentinel, oneStatic[1], assertionId, "zero dynamic static tail untouched");
    }

    private static void ReadCellCapacityAndLayerIsolation()
    {
        string assertionId = "A07-F04-CAPACITY-NO-WRITE";
        WorldSession owner = new WorldSession(112, 1);
        DynamicLayerRouter router = new DynamicLayerRouter(owner, new LayerPolicy(2, 1, 3));
        A07Oracle oracle = new A07Oracle(owner, router.Policy);
        EntityHandle first = H(owner, 0, 1);
        EntityHandle second = H(owner, 1, 1);
        ApplyChecked(router, oracle, first, new[] { B(0, 0) }, assertionId);
        ApplyChecked(router, oracle, second, new[] { B(0, 0) }, assertionId);
        CellKey key = new CellKey(IndexLayer.Fine, 0, 0);
        EntityHandle sentinel = H(owner, 77, 7);
        EntityHandle[] shortBuffer = new EntityHandle[] { sentinel };
        CellReadResult shortResult = router.ReadCell(key, shortBuffer);
        A07Assert.Equal(CellReadStatus.InsufficientCapacity, shortResult.Status, assertionId, "read cell insufficient status");
        A07Assert.Equal(2, shortResult.Required, assertionId, "read cell insufficient required");
        A07Assert.Equal(0, shortResult.Written, assertionId, "read cell insufficient written");
        A07Assert.Equal(router.Version, shortResult.Version, assertionId, "read cell insufficient version");
        A07Assert.Equal(sentinel, shortBuffer[0], assertionId, "read cell short buffer untouched");
        CellReadResult emptyResult = router.ReadCell(key, Span<EntityHandle>.Empty);
        A07Assert.Equal(CellReadStatus.InsufficientCapacity, emptyResult.Status, assertionId, "read cell empty buffer insufficient");
        A07Assert.Equal(2, emptyResult.Required, assertionId, "read cell empty buffer required");
        EntityHandle[] exact = new EntityHandle[] { sentinel, sentinel };
        CellReadResult exactResult = router.ReadCell(key, exact);
        A07Assert.Equal(CellReadStatus.Complete, exactResult.Status, assertionId, "read cell exact status");
        A07Assert.Equal(2, exactResult.Required, assertionId, "read cell exact required");
        A07Assert.Equal(2, exactResult.Written, assertionId, "read cell exact written");
        A07Checks.RequireSetEqual(new[] { first, second }, new List<EntityHandle> { exact[0], exact[1] },
            "A07-F04-LAYER-ISOLATION", "read cell exact members");
        EntityHandle[] withTail = new EntityHandle[] { sentinel, sentinel, sentinel };
        CellReadResult tailResult = router.ReadCell(key, withTail);
        A07Assert.Equal(CellReadStatus.Complete, tailResult.Status, assertionId, "read cell tail status");
        A07Assert.Equal(sentinel, withTail[2], assertionId, "read cell tail untouched");
        CellKey emptyKey = new CellKey(IndexLayer.Coarse, 0, 0);
        EntityHandle[] emptyBuffer = new EntityHandle[] { sentinel };
        CellReadResult emptyBucket = router.ReadCell(emptyKey, emptyBuffer);
        A07Assert.Equal(CellReadStatus.Complete, emptyBucket.Status, assertionId, "read empty bucket complete");
        A07Assert.Equal(0, emptyBucket.Required, assertionId, "read empty bucket required");
        A07Assert.Equal(0, emptyBucket.Written, assertionId, "read empty bucket written");
        A07Assert.Equal(sentinel, emptyBuffer[0], assertionId, "read empty bucket untouched");
        A07Checks.VerifyRouterState(router, oracle, assertionId);
    }

    private static void LargeCoverageProofUpdate()
    {
        string assertionId = "A07-F04-LARGE-NOMISS";
        WorldSession owner = new WorldSession(113, 1);
        DynamicLayerRouter router = new DynamicLayerRouter(owner, new LayerPolicy(1, 1, 3));
        A07Oracle oracle = new A07Oracle(owner, router.Policy);
        StaticSpatialIndex staticIndex = new StaticSpatialIndex(owner, 1);
        StaticModel staticModel = new StaticModel();
        EntityHandle entity = H(owner, 0, 1);
        ApplyChecked(router, oracle, entity, new[] { B(0, 0), B(1, 0), B(2, 0), B(3, 0) }, assertionId);
        long versionBefore = router.Version;
        LayerDecision moved = ApplyChecked(router, oracle, entity, new[] { B(20, 0), B(21, 0), B(22, 0), B(23, 0) }, assertionId);
        A07Checks.RequireRoute(moved.Route, DynamicRoute.Large, assertionId, "large stays large");
        A07Assert.Equal(LayerRouteStatus.Unchanged, moved.Status, assertionId, "large proof change same member set");
        A07Assert.Equal(versionBefore, moved.Version, assertionId, "large proof update version unchanged");
        A07Assert.Equal(0, moved.AddedCells, assertionId, "large proof update no bucket add");
        A07Assert.Equal(0, moved.RemovedCells, assertionId, "large proof update no bucket remove");
        A07Assert.True(QueryAndVerify(router, oracle, staticIndex, staticModel, new[] { B(0, 0) }, assertionId).Count == 0,
            assertionId, "old large proof no longer hits");
        QueryAndVerify(router, oracle, staticIndex, staticModel, new[] { B(20, 0) }, assertionId);
        QueryAndVerify(router, oracle, staticIndex, staticModel, new[] { B(23, 0) }, assertionId);
    }

    private static void DuplicateDynamicCandidateCaught()
    {
        EntityHandle handle = new EntityHandle(new WorldSession(1, 1), 0, 1);
        HashSet<EntityHandle> expected = new HashSet<EntityHandle> { handle };
        List<EntityHandle> corrupted = new List<EntityHandle> { handle, handle };
        ExpectAssertion("A07-F04-DEDUP-DYNAMIC", () =>
            A07Checks.RequireSetEqual(expected, corrupted, "A07-F04-DEDUP-DYNAMIC", "injected duplicate dynamic candidate"));
    }

    private static void LargeOmissionCaught()
    {
        EntityHandle large = new EntityHandle(new WorldSession(1, 1), 2, 2);
        List<EntityHandle> corrupted = new List<EntityHandle>();
        ExpectAssertion("A07-F04-LARGE-NOMISS", () =>
            A07Checks.RequireNoMissing(new[] { large }, corrupted, "A07-F04-LARGE-NOMISS", "injected large omission"));
    }

    private static void CapacityPartialWriteCaught()
    {
        EntityHandle sentinel = new EntityHandle(new WorldSession(1, 1), 9, 9);
        StaticKey staticSentinel = new StaticKey(new WorldSession(1, 1), 9, 9, 9);
        List<EntityHandle> dynamicBefore = new List<EntityHandle> { sentinel };
        List<EntityHandle> dynamicAfterSame = new List<EntityHandle> { sentinel };
        List<StaticKey> staticBefore = new List<StaticKey> { staticSentinel };
        List<StaticKey> staticAfterSame = new List<StaticKey> { staticSentinel };
        LayerQueryResult writtenResult = new LayerQueryResult(
            LayerQueryStatus.InsufficientCapacity,
            5,
            2,
            1,
            0,
            1,
            0);
        ExpectAssertion("A07-F04-CAPACITY-NO-WRITE", () => A07Checks.RequireCapacityRejected(
            writtenResult,
            5,
            2,
            1,
            0,
            dynamicBefore,
            dynamicAfterSame,
            staticBefore,
            staticAfterSame,
            "A07-F04-CAPACITY-NO-WRITE"));
        List<EntityHandle> dynamicAfterMutated = new List<EntityHandle> { new EntityHandle(new WorldSession(1, 1), 8, 8) };
        LayerQueryResult cleanResult = new LayerQueryResult(
            LayerQueryStatus.InsufficientCapacity,
            5,
            2,
            1,
            0,
            0,
            0);
        ExpectAssertion("A07-F04-CAPACITY-NO-WRITE", () => A07Checks.RequireCapacityRejected(
            cleanResult,
            5,
            2,
            1,
            0,
            dynamicBefore,
            dynamicAfterMutated,
            staticBefore,
            staticAfterSame,
            "A07-F04-CAPACITY-NO-WRITE"));
    }

    private static void LayerCollisionCaught()
    {
        EntityHandle fine = new EntityHandle(new WorldSession(1, 1), 0, 1);
        EntityHandle coarse = new EntityHandle(new WorldSession(1, 1), 1, 1);
        List<EntityHandle> mixed = new List<EntityHandle> { fine, coarse };
        ExpectAssertion("A07-F04-LAYER-ISOLATION", () =>
            A07Checks.RequireBucketMembers(new[] { coarse }, mixed, "A07-F04-LAYER-ISOLATION", "injected layer collision"));
    }

    private static void ThresholdBoundaryShiftCaught()
    {
        ExpectAssertion("A07-F04-THRESHOLD-EXACT", () =>
            A07Checks.RequireRoute(DynamicRoute.Coarse, DynamicRoute.Fine, "A07-F04-THRESHOLD-EXACT", "injected boundary route"));
    }

    private static void IncompleteCoverageTruncationCaught()
    {
        ExpectAssertion("A07-F04-INCOMPLETE-COVERAGE", () =>
            A07Checks.RequireCoverageCounts(2, 1, 100, 16, "A07-F04-INCOMPLETE-COVERAGE", "injected truncated coverage count"));
    }

    private static void FailureAtomicityMutationCaught()
    {
        RouterStateView before = new RouterStateView { Version = 4, BucketAdds = 6, BucketRemoves = 2, RouteMigrations = 1 };
        RouterStateView after = new RouterStateView { Version = 5, BucketAdds = 6, BucketRemoves = 2, RouteMigrations = 1 };
        ExpectAssertion("A07-F04-FAILURE-ATOMIC", () =>
            RouterStateCapture.RequireSame(before, after, "A07-F04-FAILURE-ATOMIC"));
    }
}
