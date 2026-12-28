using System;
using WorldSpatial.V1.Contracts;
using WorldSpatial.V1.Geometry;
using WorldSpatial.V1.Ports;
using WorldSpatial.V1.Precision;

/// <summary>作者的 A16 正反自测：完整格域证明快路、边界/非矩形/Y敏感/未知谓词回退、缓存版本失效与远怪零 B；不替代独立测试。</summary>
internal static class Program
{
    private static int checks;
    private static readonly WorldSession testWorld = new WorldSession(21, 16);
    private static readonly ObserverHandle observerA = new ObserverHandle(testWorld, 1, 1);
    private static readonly ObserverHandle observerB = new ObserverHandle(testWorld, 2, 1);
    private static readonly EntityHandle entity = new EntityHandle(testWorld, 10, 1);
    private static readonly ShapeConfig unitBox = new ShapeConfig(ShapeKind.Box, default, new Position(2, 2, 2), 0, 0);

    private static int Main()
    {
        try
        {
            BoxProofFastPaths();
            BoundaryMixedCoverageFallback();
            HeightSensitivityAndNonRectView();
            StaticGeometryProofAndShapeChange();
            CacheInvalidationAndObservers();
            FarEntityZeroBuildAndNoDirty();
            NegativeInputs();
            Console.WriteLine("A16 SelfTest PASS: " + checks + " checks");
            return 0;
        }
        catch (Exception exception)
        {
            Console.Error.WriteLine("A16 SelfTest FAIL: " + exception.Message);
            return 1;
        }
    }

    private static void BoxProofFastPaths()
    {
        WorldBounds insideBounds = new WorldBounds(0, -10, 0, 24, 10, 24);
        BoxPrecisionView insideView = new BoxPrecisionView(1, insideBounds, true);
        LocalPrecisionEvaluator evaluator = new LocalPrecisionEvaluator(testWorld, 8);
        PrecisionCoverage insideCoverage = new PrecisionCoverage(IndexLayer.Fine, 1, true, FineCells((0, 0), (1, 0)));
        RealPose pose = new RealPose(entity, new Position(4, 1, 4), Rotation.Identity, 1, 1);
        PrecisionResult first = evaluator.EvaluateDynamic(observerA, entity, insideView, insideCoverage, pose, unitBox);
        Expect(first.IsVisible && first.Decision == PrecisionDecision.FullInsideProof && !first.FromCache && !first.BodyBuilt, "full inside proof first result");
        Expect(evaluator.EvaluationCount == 1 && evaluator.CacheMissCount == 1 && evaluator.CacheHitCount == 0, "first evaluation counters");
        Expect(evaluator.InsideProofCount == 1 && evaluator.OutsideProofCount == 0 && evaluator.ExactTestCount == 0, "first proof counters");
        Expect(evaluator.BodyBuildCount == 0 && evaluator.Geometry.BodyBuildCount == 0 && evaluator.BodyDirtyWriteCount == 0, "full inside proof builds no B and writes no dirty");
        PrecisionCoverage reorderedCoverage = new PrecisionCoverage(IndexLayer.Fine, 1, true, FineCells((1, 0), (0, 0)));
        PrecisionResult second = evaluator.EvaluateDynamic(observerA, entity, insideView, reorderedCoverage, pose, unitBox);
        Expect(second.FromCache && second.IsVisible && second.Decision == PrecisionDecision.FullInsideProof && !second.BodyBuilt, "same version cache hit");
        Expect(evaluator.EvaluationCount == 2 && evaluator.CacheHitCount == 1 && evaluator.CacheMissCount == 1 && evaluator.InsideProofCount == 1, "cache hit counters");
        Expect(evaluator.BodyBuildCount == 0 && evaluator.CachedResultCount == 1, "cache hit builds no B");

        BoxPrecisionView outsideView = new BoxPrecisionView(1, new WorldBounds(100, -10, 100, 124, 10, 124), true);
        LocalPrecisionEvaluator outsideEvaluator = new LocalPrecisionEvaluator(testWorld, 8);
        PrecisionResult outside = outsideEvaluator.EvaluateDynamic(observerA, entity, outsideView, insideCoverage, pose, unitBox);
        Expect(!outside.IsVisible && outside.Decision == PrecisionDecision.FullOutsideProof && !outside.BodyBuilt, "full outside proof result");
        Expect(outsideEvaluator.OutsideProofCount == 1 && outsideEvaluator.ExactTestCount == 0 && outsideEvaluator.BodyBuildCount == 0, "full outside proof builds no B");

        BoxPrecisionView edgeView = new BoxPrecisionView(1, new WorldBounds(4, -10, 0, 24, 10, 24), true);
        LocalPrecisionEvaluator edgeEvaluator = new LocalPrecisionEvaluator(testWorld, 8);
        PrecisionCoverage boundaryCell = new PrecisionCoverage(IndexLayer.Fine, 1, true, FineCells((0, 0)));
        Expect(edgeView.ClassifyCell(new CellKey(IndexLayer.Fine, 0, 0), 8) == RegionCellRelation.Boundary, "partial XZ overlap cell is boundary");
        PrecisionResult edge = edgeEvaluator.EvaluateDynamic(observerA, entity, edgeView, boundaryCell, pose, unitBox);
        Expect(edge.IsVisible && edge.Decision == PrecisionDecision.ExactGeometry && edge.BodyBuilt, "boundary cell falls back to exact and builds B");
        Expect(edgeEvaluator.ExactTestCount == 1 && edgeEvaluator.InsideProofCount == 0 && edgeEvaluator.OutsideProofCount == 0 && edgeEvaluator.BodyBuildCount == 1, "boundary fallback counters");
        PrecisionResult edgeCached = edgeEvaluator.EvaluateDynamic(observerA, entity, edgeView, boundaryCell, pose, unitBox);
        Expect(edgeCached.FromCache && edgeCached.IsVisible && !edgeCached.BodyBuilt && edgeEvaluator.BodyBuildCount == 1 && edgeEvaluator.ExactTestCount == 1, "boundary result cached without rebuild");
    }

    private static void BoundaryMixedCoverageFallback()
    {
        BoxPrecisionView mixedView = new BoxPrecisionView(1, new WorldBounds(0, -10, 0, 12, 10, 24), true);
        LocalPrecisionEvaluator mixedEvaluator = new LocalPrecisionEvaluator(testWorld, 8);
        PrecisionCoverage mixedCoverage = new PrecisionCoverage(IndexLayer.Fine, 1, true, FineCells((0, 0), (2, 0)));
        RealPose pose = new RealPose(entity, new Position(4, 1, 4), Rotation.Identity, 1, 1);
        PrecisionResult mixed = mixedEvaluator.EvaluateDynamic(observerA, entity, mixedView, mixedCoverage, pose, unitBox);
        Expect(mixed.IsVisible && mixed.Decision == PrecisionDecision.ExactGeometry && mixed.BodyBuilt, "mixed inside/outside cells exact fallback");
        Expect(mixedEvaluator.ExactTestCount == 1 && mixedEvaluator.InsideProofCount == 0 && mixedEvaluator.OutsideProofCount == 0 && mixedEvaluator.BodyBuildCount == 1, "mixed fallback counters");

        LocalPrecisionEvaluator incompleteEvaluator = new LocalPrecisionEvaluator(testWorld, 8);
        BoxPrecisionView insideView = new BoxPrecisionView(1, new WorldBounds(0, -10, 0, 24, 10, 24), true);
        PrecisionCoverage incomplete = new PrecisionCoverage(IndexLayer.Fine, 1, false, FineCells((0, 0)));
        PrecisionResult incompleteResult = incompleteEvaluator.EvaluateDynamic(observerA, entity, insideView, incomplete, pose, unitBox);
        Expect(incompleteResult.IsVisible && incompleteResult.Decision == PrecisionDecision.ExactGeometry && incompleteResult.BodyBuilt, "incomplete coverage cannot fast path");
        Expect(incompleteEvaluator.InsideProofCount == 0 && incompleteEvaluator.ExactTestCount == 1, "incomplete coverage falls back");

        LocalPrecisionEvaluator emptyEvaluator = new LocalPrecisionEvaluator(testWorld, 8);
        PrecisionCoverage empty = new PrecisionCoverage(IndexLayer.Fine, 1, true, Array.Empty<CellKey>());
        PrecisionResult emptyResult = emptyEvaluator.EvaluateDynamic(observerA, entity, insideView, empty, pose, unitBox);
        Expect(emptyResult.Decision == PrecisionDecision.ExactGeometry && emptyEvaluator.ExactTestCount == 1, "empty coverage falls back");

        LocalPrecisionEvaluator layerEvaluator = new LocalPrecisionEvaluator(testWorld, 8);
        PrecisionCoverage mismatchedLayer = new PrecisionCoverage(IndexLayer.Fine, 1, true, new CellKey[] { new CellKey(IndexLayer.Coarse, 0, 0) });
        PrecisionResult layerResult = layerEvaluator.EvaluateDynamic(observerA, entity, insideView, mismatchedLayer, pose, unitBox);
        Expect(layerResult.Decision == PrecisionDecision.ExactGeometry && layerEvaluator.ExactTestCount == 1, "cell layer mismatch falls back");
        Expect(layerEvaluator.BodyBuildCount == 1 && layerEvaluator.BodyDirtyWriteCount == 0, "layer mismatch exact build only");
    }

    private static void HeightSensitivityAndNonRectView()
    {
        WorldBounds finiteBounds = new WorldBounds(0, 0, 0, 24, 4, 24);
        BoxPrecisionView finiteView = new BoxPrecisionView(1, finiteBounds, false);
        Expect(finiteView.ClassifyCell(new CellKey(IndexLayer.Fine, 0, 0), 8) == RegionCellRelation.Boundary, "height bounded cell cannot be proven inside from XZ");
        Expect(finiteView.ClassifyCell(new CellKey(IndexLayer.Fine, 5, 5), 8) == RegionCellRelation.Outside, "height bounded XZ disjoint cell is outside");

        RealPose highPose = new RealPose(entity, new Position(4, 10, 4), Rotation.Identity, 1, 1);
        LocalPrecisionEvaluator finiteEvaluator = new LocalPrecisionEvaluator(testWorld, 8);
        PrecisionCoverage cell00 = new PrecisionCoverage(IndexLayer.Fine, 1, true, FineCells((0, 0)));
        PrecisionResult high = finiteEvaluator.EvaluateDynamic(observerA, entity, finiteView, cell00, highPose, unitBox);
        Expect(!high.IsVisible && high.Decision == PrecisionDecision.ExactGeometry && finiteEvaluator.BodyBuildCount == 1, "finite height view rejects shape above Y range by exact test");
        RealPose lowPose = new RealPose(entity, new Position(4, 2, 4), Rotation.Identity, 2, 1);
        PrecisionResult low = finiteEvaluator.EvaluateDynamic(observerA, entity, finiteView, cell00, lowPose, unitBox);
        Expect(low.IsVisible && low.Decision == PrecisionDecision.ExactGeometry && finiteEvaluator.BodyBuildCount == 2 && finiteEvaluator.ExactTestCount == 2, "finite height view accepts shape inside Y range by exact test");

        BoxPrecisionView unboundedView = new BoxPrecisionView(1, finiteBounds, true);
        LocalPrecisionEvaluator unboundedEvaluator = new LocalPrecisionEvaluator(testWorld, 8);
        PrecisionResult highUnbounded = unboundedEvaluator.EvaluateDynamic(observerA, entity, unboundedView, cell00, highPose, unitBox);
        Expect(highUnbounded.IsVisible && highUnbounded.Decision == PrecisionDecision.FullInsideProof && unboundedEvaluator.BodyBuildCount == 0, "height unbounded view proves inside from XZ cells without B");

        LShapedView lView = new LShapedView(1);
        Expect(lView.ClassifyCell(new CellKey(IndexLayer.Fine, 0, 1), 8) == RegionCellRelation.Inside, "non-rect L arm cell inside");
        Expect(lView.ClassifyCell(new CellKey(IndexLayer.Fine, 1, 1), 8) == RegionCellRelation.Boundary, "non-rect L touching corner cell falls back as boundary");
        Expect(lView.ClassifyCell(new CellKey(IndexLayer.Fine, 2, 2), 8) == RegionCellRelation.Outside, "non-rect L far hole cell outside");
        LocalPrecisionEvaluator lEvaluator = new LocalPrecisionEvaluator(testWorld, 8);
        PrecisionCoverage armCoverage = new PrecisionCoverage(IndexLayer.Fine, 1, true, FineCells((0, 1)));
        RealPose armPose = new RealPose(entity, new Position(4, 2, 12), Rotation.Identity, 1, 1);
        PrecisionResult armResult = lEvaluator.EvaluateDynamic(observerA, entity, lView, armCoverage, armPose, unitBox);
        Expect(armResult.IsVisible && armResult.Decision == PrecisionDecision.FullInsideProof && lEvaluator.BodyBuildCount == 0, "non-rect arm cell full inside proof no B");
        PrecisionCoverage holeCoverage = new PrecisionCoverage(IndexLayer.Fine, 1, true, FineCells((2, 2)));
        RealPose holePose = new RealPose(entity, new Position(20, 2, 20), Rotation.Identity, 2, 1);
        PrecisionResult holeResult = lEvaluator.EvaluateDynamic(observerA, entity, lView, holeCoverage, holePose, unitBox);
        Expect(!holeResult.IsVisible && holeResult.Decision == PrecisionDecision.FullOutsideProof && lEvaluator.BodyBuildCount == 0, "non-rect hole cell full outside proof no B");
        LocalPrecisionEvaluator lMixedEvaluator = new LocalPrecisionEvaluator(testWorld, 8);
        PrecisionCoverage armAndHole = new PrecisionCoverage(IndexLayer.Fine, 1, true, FineCells((0, 1), (1, 1)));
        RealPose straddlePose = new RealPose(entity, new Position(8, 2, 12), Rotation.Identity, 3, 1);
        PrecisionResult straddle = lMixedEvaluator.EvaluateDynamic(observerA, entity, lView, armAndHole, straddlePose, unitBox);
        Expect(straddle.IsVisible && straddle.Decision == PrecisionDecision.ExactGeometry && straddle.BodyBuilt, "non-rect mixed cell shape straddles L boundary exact true");
        Expect(lMixedEvaluator.BodyBuildCount == 1 && lMixedEvaluator.ExactTestCount == 1, "non-rect mixed fallback counters");

        ScriptedView occluded = new ScriptedView(1, cell => RegionCellRelation.Boundary, body => false, geometry => false);
        LocalPrecisionEvaluator occludedEvaluator = new LocalPrecisionEvaluator(testWorld, 8);
        PrecisionResult occludedResult = occludedEvaluator.EvaluateDynamic(observerA, entity, occluded, cell00, lowPose, unitBox);
        Expect(!occludedResult.IsVisible && occludedResult.Decision == PrecisionDecision.ExactGeometry && occluded.Calls == 1 && occluded.ClassifyCalls > 0, "occluded boundary defaults to real exact test false");
        Expect(occludedEvaluator.BodyBuildCount == 1 && occludedEvaluator.BodyDirtyWriteCount == 0, "occluded exact build count");

        ScriptedView unknownRelation = new ScriptedView(1, cell => (RegionCellRelation)99, body => true, geometry => true);
        LocalPrecisionEvaluator unknownEvaluator = new LocalPrecisionEvaluator(testWorld, 8);
        PrecisionResult unknownResult = unknownEvaluator.EvaluateDynamic(observerA, entity, unknownRelation, cell00, lowPose, unitBox);
        Expect(unknownResult.IsVisible && unknownResult.Decision == PrecisionDecision.ExactGeometry && unknownRelation.Calls == 1, "unknown classifier relation falls back to exact true");
    }

    private static void StaticGeometryProofAndShapeChange()
    {
        BakedCell[] baked = new BakedCell[]
        {
            new BakedCell(1, 1),
            new BakedCell(0, 1),
            new BakedCell(2, 1),
            new BakedCell(1, 0),
            new BakedCell(1, 2)
        };
        StaticGeometry sphere = new StaticGeometry(
            new StaticEntity(1, new Position(12, 0, 12), new ShapeConfig(ShapeKind.Sphere, default, default, 5, 0)),
            baked,
            Array.Empty<Position>(),
            Array.Empty<int>());
        CellKey[] staticCells = new CellKey[]
        {
            new CellKey(IndexLayer.Static, 1, 1),
            new CellKey(IndexLayer.Static, 0, 1),
            new CellKey(IndexLayer.Static, 2, 1),
            new CellKey(IndexLayer.Static, 1, 0),
            new CellKey(IndexLayer.Static, 1, 2)
        };
        PrecisionCoverage coverage = new PrecisionCoverage(IndexLayer.Static, 1, true, staticCells);
        BoxPrecisionView allInside = new BoxPrecisionView(1, new WorldBounds(0, -10, 0, 24, 10, 24), true);
        LocalPrecisionEvaluator evaluator = new LocalPrecisionEvaluator(testWorld, 8);
        PrecisionResult inside = evaluator.EvaluateStatic(observerA, entity, allInside, coverage, sphere);
        Expect(inside.IsVisible && inside.Decision == PrecisionDecision.FullInsideProof && !inside.BodyBuilt, "static all-inside proof result");
        Expect(evaluator.InsideProofCount == 1 && evaluator.ExactTestCount == 0 && evaluator.BodyBuildCount == 0, "static proof no B build");
        PrecisionResult cached = evaluator.EvaluateStatic(observerA, entity, allInside, coverage, sphere);
        Expect(cached.FromCache && cached.IsVisible && evaluator.CacheHitCount == 1 && evaluator.BodyBuildCount == 0, "static cache hit");

        BoxPrecisionView partial = new BoxPrecisionView(2, new WorldBounds(8, -10, 8, 16, 10, 16), true);
        PrecisionResult partialResult = evaluator.EvaluateStatic(observerA, entity, partial, coverage, sphere);
        Expect(partialResult.IsVisible && partialResult.Decision == PrecisionDecision.ExactGeometry && evaluator.ExactTestCount == 1 && evaluator.BodyBuildCount == 0, "static boundary exact uses original geometry without B");
        PrecisionResult partialCached = evaluator.EvaluateStatic(observerA, entity, partial, coverage, sphere);
        Expect(partialCached.FromCache && partialCached.IsVisible && evaluator.ExactTestCount == 1, "static exact result reused same version");
        Expect(evaluator.CacheInvalidationCount == 1, "view version change invalidated old static entry");

        StaticGeometry moved = new StaticGeometry(
            new StaticEntity(1, new Position(40, 0, 40), new ShapeConfig(ShapeKind.Sphere, default, default, 0.5, 0)),
            baked,
            Array.Empty<Position>(),
            Array.Empty<int>());
        PrecisionResult movedResult = evaluator.EvaluateStatic(observerA, entity, partial, coverage, moved);
        Expect(!movedResult.IsVisible && movedResult.Decision == PrecisionDecision.ExactGeometry && !movedResult.FromCache, "changed static geometry invalidates cache and result changes");
        Expect(evaluator.ExactTestCount == 2 && evaluator.CacheInvalidationCount == 2 && evaluator.BodyBuildCount == 0, "static shape change invalidation counters");
        Expect(evaluator.InsideProofCount == 1 && evaluator.OutsideProofCount == 0 && evaluator.BodyDirtyWriteCount == 0, "static proof counters stable");
    }

    private static void CacheInvalidationAndObservers()
    {
        LocalPrecisionEvaluator evaluator = new LocalPrecisionEvaluator(testWorld, 8);
        long version = 1;
        ScriptedView view = new ScriptedView(version, cell => RegionCellRelation.Boundary, body => true, geometry => true);
        PrecisionCoverage coverage = new PrecisionCoverage(IndexLayer.Fine, 1, true, FineCells((0, 0)));
        RealPose pose = new RealPose(entity, new Position(4, 1, 4), Rotation.Identity, 1, 1);
        PrecisionResult first = evaluator.EvaluateDynamic(observerA, entity, view, coverage, pose, unitBox);
        Expect(first.IsVisible && first.Decision == PrecisionDecision.ExactGeometry && first.BodyBuilt, "cache baseline exact build");
        Expect(evaluator.CacheMissCount == 1 && evaluator.ExactTestCount == 1 && evaluator.BodyBuildCount == 1, "cache baseline counters");
        PrecisionResult same = evaluator.EvaluateDynamic(observerA, entity, view, coverage, pose, unitBox);
        Expect(same.FromCache && same.IsVisible && !same.BodyBuilt && evaluator.CacheHitCount == 1 && evaluator.ExactTestCount == 1 && evaluator.BodyBuildCount == 1, "same version cache hit avoids rebuild and test");

        ScriptedView view2 = new ScriptedView(2, cell => RegionCellRelation.Boundary, body => true, geometry => true);
        PrecisionResult afterView = evaluator.EvaluateDynamic(observerA, entity, view2, coverage, pose, unitBox);
        Expect(!afterView.FromCache && evaluator.CacheInvalidationCount == 1 && evaluator.ExactTestCount == 2 && evaluator.BodyBuildCount == 1, "view version change invalidates result but reuses same-version B");
        Expect(!afterView.BodyBuilt && view2.Calls == 1, "view version invalidation exact test with cached body");

        RealPose poseMoved = pose with { Position = new Position(4.5, 1, 4) };
        PrecisionResult afterPosition = evaluator.EvaluateDynamic(observerA, entity, view2, coverage, poseMoved, unitBox);
        Expect(!afterPosition.FromCache && evaluator.CacheInvalidationCount == 2 && evaluator.BodyBuildCount == 2, "same version position content change invalidates and rebuilds B");

        RealPose poseVersion = poseMoved with { PoseVersion = 2 };
        PrecisionResult afterPoseVersion = evaluator.EvaluateDynamic(observerA, entity, view2, coverage, poseVersion, unitBox);
        Expect(!afterPoseVersion.FromCache && evaluator.CacheInvalidationCount == 3 && evaluator.BodyBuildCount == 3, "pose version change invalidates and rebuilds B");

        ShapeConfig bigBox = new ShapeConfig(ShapeKind.Box, default, new Position(4, 4, 4), 0, 0);
        PrecisionResult afterShape = evaluator.EvaluateDynamic(observerA, entity, view2, coverage, poseVersion, bigBox);
        Expect(!afterShape.FromCache && evaluator.CacheInvalidationCount == 4 && evaluator.BodyBuildCount == 4, "shape content change invalidates and rebuilds B");

        PrecisionCoverage coverageVersion2 = new PrecisionCoverage(IndexLayer.Fine, 2, true, FineCells((0, 0)));
        PrecisionResult afterCoverageVersion = evaluator.EvaluateDynamic(observerA, entity, view2, coverageVersion2, poseVersion, bigBox);
        Expect(!afterCoverageVersion.FromCache && evaluator.CacheInvalidationCount == 5 && evaluator.ExactTestCount == 6, "coverage version change invalidates proof and retests");
        PrecisionCoverage changedCells = new PrecisionCoverage(IndexLayer.Fine, 2, true, FineCells((0, 1)));
        PrecisionResult afterCoverageCells = evaluator.EvaluateDynamic(observerA, entity, view2, changedCells, poseVersion, bigBox);
        Expect(!afterCoverageCells.FromCache && evaluator.CacheInvalidationCount == 6, "same coverage version different cells invalidates");

        LocalPrecisionEvaluator observerEvaluator = new LocalPrecisionEvaluator(testWorld, 8);
        ScriptedView viewA = new ScriptedView(1, cell => RegionCellRelation.Boundary, body => true, geometry => true);
        ScriptedView viewB = new ScriptedView(1, cell => RegionCellRelation.Boundary, body => false, geometry => false);
        PrecisionResult resultA = observerEvaluator.EvaluateDynamic(observerA, entity, viewA, coverage, pose, unitBox);
        PrecisionResult resultB = observerEvaluator.EvaluateDynamic(observerB, entity, viewB, coverage, pose, unitBox);
        Expect(resultA.IsVisible && !resultB.IsVisible && !resultB.FromCache, "two observers keep independent cache and verdicts");
        Expect(observerEvaluator.CachedResultCount == 2 && observerEvaluator.ExactTestCount == 2 && observerEvaluator.BodyBuildCount == 1, "observers share B once but exact test twice");
        Expect(observerEvaluator.InvalidateObserver(observerA) == 1, "explicit observer invalidation");
        Expect(observerEvaluator.CachedResultCount == 1 && observerEvaluator.CacheInvalidationCount >= 1, "observer cache removed");
        Expect(observerEvaluator.InvalidateEntity(entity) == 1 && observerEvaluator.CachedResultCount == 0, "explicit entity invalidation");

        LocalPrecisionEvaluator generationEvaluator = new LocalPrecisionEvaluator(testWorld, 8);
        PrecisionResult gen1 = generationEvaluator.EvaluateDynamic(observerA, entity, viewA, coverage, pose, unitBox);
        EntityHandle entityGen2 = new EntityHandle(testWorld, entity.Slot, entity.Generation + 1);
        RealPose poseGen2 = new RealPose(entityGen2, new Position(4, 1, 4), Rotation.Identity, 5, 5);
        ScriptedView viewGen2 = new ScriptedView(1, cell => RegionCellRelation.Boundary, body => false, geometry => false);
        PrecisionResult gen2 = generationEvaluator.EvaluateDynamic(observerA, entityGen2, viewGen2, coverage, poseGen2, unitBox);
        Expect(!gen2.IsVisible && !gen2.FromCache && generationEvaluator.CacheInvalidationCount >= 1, "new entity generation invalidates old generation entries");
        ExpectThrows<ArgumentOutOfRangeException>(() => generationEvaluator.EvaluateDynamic(observerA, entity, viewA, coverage, pose, unitBox), "old entity generation rejected after newer observed");

        LocalPrecisionEvaluator observerGenEvaluator = new LocalPrecisionEvaluator(testWorld, 8);
        observerGenEvaluator.EvaluateDynamic(observerA, entity, viewA, coverage, pose, unitBox);
        ObserverHandle observerGen2 = new ObserverHandle(testWorld, observerA.Slot, observerA.Generation + 1);
        PrecisionResult observerNew = observerGenEvaluator.EvaluateDynamic(observerGen2, entity, viewA, coverage, pose, unitBox);
        Expect(!observerNew.FromCache && observerGenEvaluator.CacheInvalidationCount >= 1, "new observer generation invalidates old observer entries");
        ExpectThrows<ArgumentOutOfRangeException>(() => observerGenEvaluator.EvaluateDynamic(observerA, entity, viewA, coverage, pose, unitBox), "old observer generation rejected after newer observed");
        Expect(observerGenEvaluator.CachedResultCount == 1, "only newest observer generation remains cached");
    }

    private static void FarEntityZeroBuildAndNoDirty()
    {
        LocalPrecisionEvaluator evaluator = new LocalPrecisionEvaluator(testWorld, 8);
        BoxPrecisionView outsideView = new BoxPrecisionView(1, new WorldBounds(100, -10, 100, 124, 10, 124), true);
        PrecisionCoverage nearCoverage = new PrecisionCoverage(IndexLayer.Fine, 1, true, FineCells((0, 0)));
        RealPose nearPose = new RealPose(entity, new Position(4, 1, 4), Rotation.Identity, 1, 1);
        PrecisionResult near = evaluator.EvaluateDynamic(observerA, entity, outsideView, nearCoverage, nearPose, unitBox);
        Expect(!near.IsVisible && near.Decision == PrecisionDecision.FullOutsideProof, "near candidate proof");
        Expect(evaluator.EvaluationCount == 1 && evaluator.BodyBuildCount == 0 && evaluator.BodyDirtyWriteCount == 0, "far unrelated entity not evaluated and no global dirty writable path");
        Expect(evaluator.CachedResultCount == 1 && evaluator.OutsideProofCount == 1, "only local candidate cached");
        EntityHandle farEntity = new EntityHandle(testWorld, 99, 1);
        RealPose farPose = new RealPose(farEntity, new Position(4000, 0, 4000), Rotation.Identity, 9, 9);
        PrecisionResult nearAgain = evaluator.EvaluateDynamic(observerA, entity, outsideView, nearCoverage, nearPose, unitBox);
        Expect(nearAgain.FromCache && evaluator.EvaluationCount == 2 && evaluator.BodyBuildCount == 0 && evaluator.CacheHitCount == 1, "far entity still never evaluated");
        Expect(farPose.Position.X > 1000 && evaluator.CachedResultCount == 1, "far entity absent from local cache");
    }

    private static void NegativeInputs()
    {
        ExpectThrows<ArgumentOutOfRangeException>(() => new LocalPrecisionEvaluator(default, 8), "default owner rejected");
        ExpectThrows<ArgumentOutOfRangeException>(() => new LocalPrecisionEvaluator(testWorld, 0), "zero cell width rejected");
        ExpectThrows<ArgumentOutOfRangeException>(() => new LocalPrecisionEvaluator(testWorld, double.NaN), "nan cell width rejected");
        ExpectThrows<ArgumentOutOfRangeException>(() => new BoxPrecisionView(-1, new WorldBounds(0, 0, 0, 1, 1, 1)), "negative view version rejected");
        ExpectThrows<ArgumentOutOfRangeException>(() => new BoxPrecisionView(1, new WorldBounds(2, 0, 0, 1, 1, 1)), "invalid bounds view rejected");
        BoxPrecisionView view = new BoxPrecisionView(1, new WorldBounds(0, -10, 0, 24, 10, 24), true);
        ExpectThrows<ArgumentOutOfRangeException>(() => view.ClassifyCell(new CellKey(IndexLayer.Fine, 0, 0), 0), "view rejects zero cell width");
        ExpectThrows<ArgumentNullException>(() => view.Intersects((BodyGeometry)null!), "view rejects null body");
        ExpectThrows<ArgumentNullException>(() => view.Intersects((StaticGeometry)null!), "view rejects null static geometry");
        ExpectThrows<ArgumentOutOfRangeException>(() => new PrecisionCoverage((IndexLayer)99, 1, true, FineCells((0, 0))), "invalid coverage layer rejected");
        ExpectThrows<ArgumentOutOfRangeException>(() => new PrecisionCoverage(IndexLayer.Fine, -1, true, FineCells((0, 0))), "negative coverage version rejected");

        LocalPrecisionEvaluator evaluator = new LocalPrecisionEvaluator(testWorld, 8);
        PrecisionCoverage coverage = new PrecisionCoverage(IndexLayer.Fine, 1, true, FineCells((0, 0)));
        RealPose pose = new RealPose(entity, new Position(4, 1, 4), Rotation.Identity, 1, 1);
        ExpectThrows<ArgumentNullException>(() => evaluator.EvaluateDynamic(observerA, entity, null!, coverage, pose, unitBox), "null view rejected");
        ExpectThrows<ArgumentNullException>(() => evaluator.EvaluateDynamic(observerA, entity, view, null!, pose, unitBox), "null coverage rejected");
        ExpectThrows<ArgumentOutOfRangeException>(() => evaluator.EvaluateDynamic(default, entity, view, coverage, pose, unitBox), "invalid observer rejected");
        ExpectThrows<ArgumentOutOfRangeException>(() => evaluator.EvaluateDynamic(new ObserverHandle(new WorldSession(1, 2), 1, 1), entity, view, coverage, pose, unitBox), "foreign observer rejected");
        ExpectThrows<ArgumentOutOfRangeException>(() => evaluator.EvaluateDynamic(observerA, default, view, coverage, pose, unitBox), "invalid entity rejected");
        ExpectThrows<ArgumentOutOfRangeException>(() => evaluator.EvaluateDynamic(observerA, entity, view, coverage, pose with { Owner = new EntityHandle(testWorld, 11, 1) }, unitBox), "pose owner mismatch rejected");
        ExpectThrows<ArgumentOutOfRangeException>(() => evaluator.EvaluateDynamic(observerA, entity, view, coverage, pose with { Orientation = default }, unitBox), "invalid pose orientation rejected");
        ExpectThrows<ArgumentOutOfRangeException>(() => evaluator.EvaluateDynamic(observerA, entity, view, coverage, pose, new ShapeConfig(ShapeKind.Capsule, default, default, 2, 3)), "invalid shape rejected");
        ExpectThrows<ArgumentOutOfRangeException>(() => evaluator.EvaluateDynamic(observerA, entity, new BoxPrecisionView(-1, new WorldBounds(0, 0, 0, 1, 1, 1)), coverage, pose, unitBox), "negative view version rejected in evaluate");
        ExpectThrows<ArgumentNullException>(() => evaluator.EvaluateStatic(observerA, entity, view, coverage, null!), "null static geometry rejected");
        Expect(evaluator.EvaluationCount == 0 && evaluator.CacheHitCount == 0 && evaluator.CacheMissCount == 0 && evaluator.CacheInvalidationCount == 0 && evaluator.CachedResultCount == 0 && evaluator.BodyBuildCount == 0, "invalid inputs change no counters or cache");
        ExpectThrows<ArgumentOutOfRangeException>(() => evaluator.InvalidateObserver(default), "invalid invalidate observer rejected");
        ExpectThrows<ArgumentOutOfRangeException>(() => evaluator.InvalidateEntity(default), "invalid invalidate entity rejected");

        ScriptedView throwingView = new ScriptedView(1, cell => RegionClassBoundary(), body => throw new InvalidOperationException("view failure"), geometry => throw new InvalidOperationException("view failure"));
        ExpectThrows<InvalidOperationException>(() => evaluator.EvaluateDynamic(observerA, entity, throwingView, coverage, pose, unitBox), "view exception propagates");
        Expect(evaluator.CachedResultCount == 0 && evaluator.CacheMissCount == 1, "throwing exact view does not cache partial result");
    }

    private static RegionCellRelation RegionClassBoundary()
    {
        return RegionCellRelation.Boundary;
    }

    private static CellKey[] FineCells(params (int x, int z)[] coords)
    {
        CellKey[] cells = new CellKey[coords.Length];
        for (int i = 0; i < coords.Length; i++)
        {
            cells[i] = new CellKey(IndexLayer.Fine, coords[i].x, coords[i].z);
        }
        return cells;
    }

    private static void Expect(bool value, string label)
    {
        if (!value)
        {
            throw new InvalidOperationException(label);
        }
        checks++;
    }

    private static void ExpectThrows<T>(Action action, string label) where T : Exception
    {
        try
        {
            action();
        }
        catch (T)
        {
            checks++;
            return;
        }
        catch (Exception exception)
        {
            throw new InvalidOperationException(label + ": wrong exception " + exception.GetType().Name + " (" + exception.Message + ")");
        }
        throw new InvalidOperationException(label + ": no exception thrown");
    }
}

/// <summary>自测用的可编程视域：可控格分类关系与精确判定结果，并统计调用次数。</summary>
internal sealed class ScriptedView : IPrecisionView
{
    private readonly Func<CellKey, RegionCellRelation> classify;
    private readonly Func<BodyGeometry, bool> bodyTest;
    private readonly Func<StaticGeometry, bool> staticTest;

    public ScriptedView(
        long version,
        Func<CellKey, RegionCellRelation> classify,
        Func<BodyGeometry, bool> bodyTest,
        Func<StaticGeometry, bool> staticTest)
    {
        Version = version;
        this.classify = classify;
        this.bodyTest = bodyTest;
        this.staticTest = staticTest;
    }

    public long Version { get; }
    public int ClassifyCalls { get; private set; }
    public int Calls { get; private set; }

    public RegionCellRelation ClassifyCell(CellKey cell, double cellWidth)
    {
        ClassifyCalls++;
        return classify(cell);
    }

    public bool Intersects(BodyGeometry body)
    {
        Calls++;
        return bodyTest(body);
    }

    public bool Intersects(StaticGeometry geometry)
    {
        Calls++;
        return staticTest(geometry);
    }
}

/// <summary>自测用的非矩形 L 形视域：两矩形带并集，按真实几何并集执行精确判定。</summary>
internal sealed class LShapedView : IPrecisionView
{
    private readonly BoxPrecisionView horizontal;
    private readonly BoxPrecisionView vertical;

    public LShapedView(long version)
    {
        Version = version;
        horizontal = new BoxPrecisionView(version, new WorldBounds(0, -10, 0, 24, 10, 8), true);
        vertical = new BoxPrecisionView(version, new WorldBounds(0, -10, 0, 8, 10, 24), true);
    }

    public long Version { get; }
    public int ExactCalls { get; private set; }

    public RegionCellRelation ClassifyCell(CellKey cell, double cellWidth)
    {
        RegionCellRelation first = horizontal.ClassifyCell(cell, cellWidth);
        RegionCellRelation second = vertical.ClassifyCell(cell, cellWidth);
        if (first == RegionCellRelation.Inside || second == RegionCellRelation.Inside)
        {
            return RegionCellRelation.Inside;
        }
        if (first == RegionCellRelation.Outside && second == RegionCellRelation.Outside)
        {
            return RegionCellRelation.Outside;
        }
        return RegionCellRelation.Boundary;
    }

    public bool Intersects(BodyGeometry body)
    {
        ExactCalls++;
        return horizontal.Intersects(body) || vertical.Intersects(body);
    }

    public bool Intersects(StaticGeometry geometry)
    {
        ExactCalls++;
        return horizontal.Intersects(geometry) || vertical.Intersects(geometry);
    }
}
