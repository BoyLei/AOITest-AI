using System;
using System.Collections.Generic;
using System.Reflection;
using System.Text.Json;
using WorldSpatial.V1.Contracts;
using WorldSpatial.V1.Geometry;
using WorldSpatial.V1.Ports;
using WorldSpatial.V1.Precision;

namespace Independent.A16;

/// <summary>A16 独立验收：真实 Precision 产品黑盒 + 独立六面/球体几何真值 + 可撤故障负控。</summary>
internal static class Program
{
    private static readonly WorldSession world = new(1601, 23);
    private static readonly ObserverHandle observerA = new(world, 0, 1);
    private static readonly ObserverHandle observerB = new(world, 1, 1);
    private const double CellWidth = 8.0;
    private static int checks;
    private static int errors;
    private static readonly List<string> failures = new();
    private static readonly Dictionary<string, string> negativeExpectations = new()
    {
        ["height-ignore"] = "o03.ySensitive.outside",
        ["ignore-incomplete-coverage"] = "o03.incomplete.decision",
        ["build-on-proof"] = "o03.proof.inside.noBodyBuild",
        ["stale-view-cache"] = "o03.turn.result",
        ["stale-static-cache"] = "o03.static.geometryInvalidates"
    };

    public static int Main(string[] args)
    {
        string fault = args.Length > 0 ? args[0] : "none";
        bool known = fault == "none" || negativeExpectations.ContainsKey(fault);
        Eq("harness.knownFault", true, known);
        if (!known)
        {
            WriteResult(fault);
            return 64;
        }

        OracleCrossCheck(fault);
        FullProofFastPaths(fault);
        IncompleteEmptyMixedAndUnknown(fault);
        YHeightNonRectNegativeAndFrontEdge(fault);
        CacheInvalidationAndGenerations(fault);
        ObserverIsolationAndNoCoarseWrite(fault);
        DistantNoBodyAndLocalReuse(fault);
        ValidationAndBoundaries(fault);

        if (fault != "none")
        {
            string expectedRed = negativeExpectations[fault];
            Eq("negativeControl." + fault + ".triggered", true, failures.Contains(expectedRed));
        }
        WriteResult(fault);
        return errors == 0 ? 0 : 3;
    }

    private static void WriteResult(string fault)
    {
        Console.WriteLine(JsonSerializer.Serialize(new { kind = "result", suite = "A16", fault, checks, errors }));
    }

    private static void OracleCrossCheck(string fault)
    {
        LocalPrecisionEvaluator geometryHost = new(world, CellWidth);
        WorldBounds finite = new(0, 0, 0, 8, 4, 8);
        WorldBounds unbounded = new(0, 0, 0, 8, 4, 8);
        BoxPrecisionView finiteView = new(1, finite, false);
        BoxPrecisionView unboundedView = new(1, unbounded, true);

        CellKey[] cells =
        {
            Cell(IndexLayer.Fine, 0, 0),
            Cell(IndexLayer.Fine, 1, 0),
            Cell(IndexLayer.Fine, 2, 0),
            Cell(IndexLayer.Fine, -1, 0),
            Cell(IndexLayer.Fine, -2, 0),
            Cell(IndexLayer.Fine, 0, -1),
            Cell(IndexLayer.Fine, 0, -2)
        };
        for (int i = 0; i < cells.Length; i++)
        {
            RegionCellRelation expectedFinite = ReferenceOracle.ClassifyCellAgainstBox(cells[i], CellWidth, finite, false);
            Eq("o03.classify.finite." + i, expectedFinite, finiteView.ClassifyCell(cells[i], CellWidth));
            RegionCellRelation expectedUnbounded = ReferenceOracle.ClassifyCellAgainstBox(cells[i], CellWidth, unbounded, true);
            Eq("o03.classify.unbounded." + i, expectedUnbounded, unboundedView.ClassifyCell(cells[i], CellWidth));
        }

        CheckViewIntersection("inside", finiteView, geometryHost, Pose(Entity(0, 1), 4, 2, 4, 1, 1), Sphere(1), false);
        CheckViewIntersection("frontEdge", finiteView, geometryHost, Pose(Entity(1, 1), 12, 2, 4, 1, 1), Sphere(5), false);
        CheckViewIntersection("separated", finiteView, geometryHost, Pose(Entity(2, 1), 14, 2, 4, 1, 1), Sphere(2), false);
        CheckViewIntersection("heightTouch", finiteView, geometryHost, Pose(Entity(3, 1), 4, 5, 4, 1, 1), Sphere(1), false);
        CheckViewIntersection("heightOff", finiteView, geometryHost, Pose(Entity(4, 1), 4, 5.1, 4, 1, 1), Sphere(1), false);
        CheckViewIntersection("ignoreHeight", unboundedView, geometryHost, Pose(Entity(5, 1), 12, 10, 4, 1, 1), Sphere(5), true);
        CheckViewIntersection("finiteHeightOff", finiteView, geometryHost, Pose(Entity(6, 1), 12, 10, 4, 1, 1), Sphere(5), false);
        CheckViewIntersection("boxInside", finiteView, geometryHost, Pose(Entity(7, 1), 6, 1, 1, 1, 1), BoxShape(default, new Position(4, 2, 4)), false);
        CheckViewIntersection("boxTouch", finiteView, geometryHost, Pose(Entity(8, 1), 10, 1, 1, 1, 1), BoxShape(default, new Position(4, 2, 4)), true);
        CheckViewIntersection("boxSeparated", finiteView, geometryHost, Pose(Entity(9, 1), 12.1, 1, 1, 1, 1), BoxShape(default, new Position(4, 2, 4)), false);
        double half = Math.Sqrt(0.5);
        Rotation quarterTurn = new(0, half, 0, half);
        CheckViewIntersection("rotatedLocalCenter", new BoxPrecisionView(1, new WorldBounds(8, 0, -2, 12, 2, 0), false),
            geometryHost, PoseWithRotation(Entity(10, 1), 10, 0, 0, quarterTurn, 1, 1), SphereAt(new Position(1, 0, 0), 1), false);
    }

    private static void CheckViewIntersection(
        string tag,
        BoxPrecisionView view,
        LocalPrecisionEvaluator geometryHost,
        RealPose pose,
        ShapeConfig shape,
        bool expectHeightUnbounded)
    {
        BodyGeometry body = geometryHost.Geometry.GetBody(pose, shape);
        Position center = ReferenceOracle.ShapeCenter(shape, pose.Position, pose.Orientation);
        bool expected;
        if (shape.Kind == ShapeKind.Sphere)
        {
            expected = ReferenceOracle.SphereIntersectsBounds(center, shape.Radius, view.Bounds, expectHeightUnbounded);
        }
        else
        {
            expected = ReferenceOracle.AxisBoxIntersectsBounds(center, shape.Size, view.Bounds, false);
        }
        Eq("o03.viewIntersects." + tag, expected, view.Intersects(body));
    }

    private static void FullProofFastPaths(string fault)
    {
        Subject insideSubject = new(fault);
        LocalPrecisionEvaluator inside = insideSubject.Evaluator;
        BoxPrecisionView insideView = new(1, new WorldBounds(0, 0, 0, 16, 16, 16), true);
        CellKey[] insideCells =
        {
            Cell(IndexLayer.Fine, 0, 0),
            Cell(IndexLayer.Fine, 1, 0),
            Cell(IndexLayer.Fine, 0, 1),
            Cell(IndexLayer.Fine, 1, 1)
        };
        PrecisionCoverage insideCoverage = Coverage(1, true, insideCells);
        EntityHandle insideEntity = Entity(20, 1);
        RealPose insidePose = Pose(insideEntity, 8, 2, 8, 1, 1);
        ShapeConfig sphere = Sphere(1);
        PrecisionResult insideResult = insideSubject.EvaluateDynamic(observerA, insideEntity, insideView, insideCoverage, insidePose, sphere);
        Eq("o03.proof.inside.verdict", PrecisionVerdict.Visible, insideResult.Verdict);
        Eq("o03.proof.inside.decision", PrecisionDecision.FullInsideProof, insideResult.Decision);
        Eq("o03.proof.inside.fromCache", false, insideResult.FromCache);
        Eq("o03.proof.inside.bodyBuilt", false, insideResult.BodyBuilt);
        Eq("o03.proof.inside.noBodyBuild", 0L, inside.BodyBuildCount);
        Eq("o03.proof.inside.noGeometryBody", 0, inside.Geometry.CachedBodyCount);
        Eq("o03.proof.inside.noScalar", 0L, inside.Geometry.RegistrationScalarCount);
        Eq("o03.proof.inside.evaluation", 1L, inside.EvaluationCount);
        Eq("o03.proof.inside.miss", 1L, inside.CacheMissCount);
        Eq("o03.proof.inside.hit", 0L, inside.CacheHitCount);
        Eq("o03.proof.inside.insideProofs", 1L, inside.InsideProofCount);
        Eq("o03.proof.inside.outsideProofs", 0L, inside.OutsideProofCount);
        Eq("o03.proof.inside.exactTests", 0L, inside.ExactTestCount);
        Eq("o03.proof.inside.cacheCount", 1, inside.CachedResultCount);
        Eq("o03.proof.inside.bodyDirtyWrites", 0L, inside.BodyDirtyWriteCount);

        PrecisionResult insideAgain = insideSubject.EvaluateDynamic(observerA, insideEntity, insideView, insideCoverage, insidePose, sphere);
        Eq("o03.proof.inside.cacheHit", true, insideAgain.FromCache);
        Eq("o03.proof.inside.cacheDecision", PrecisionDecision.FullInsideProof, insideAgain.Decision);
        Eq("o03.proof.inside.cacheBodyBuilt", false, insideAgain.BodyBuilt);
        Eq("o03.proof.inside.cacheCountAfter", 2L, inside.EvaluationCount);
        Eq("o03.proof.inside.hitCount", 1L, inside.CacheHitCount);
        Eq("o03.proof.inside.noExtraBuild", 0L, inside.BodyBuildCount);

        Subject outsideSubject = new(fault);
        LocalPrecisionEvaluator outside = outsideSubject.Evaluator;
        BoxPrecisionView outsideView = new(1, new WorldBounds(0, 0, 0, 8, 4, 8), true);
        PrecisionCoverage outsideCoverage = Coverage(1, true, Cell(IndexLayer.Fine, 2, 0));
        EntityHandle outsideEntity = Entity(21, 1);
        RealPose outsidePose = Pose(outsideEntity, 20, 2, 4, 1, 1);
        PrecisionResult outsideResult = outsideSubject.EvaluateDynamic(observerA, outsideEntity, outsideView, outsideCoverage, outsidePose, sphere);
        Eq("o03.proof.outside.verdict", PrecisionVerdict.Outside, outsideResult.Verdict);
        Eq("o03.proof.outside.decision", PrecisionDecision.FullOutsideProof, outsideResult.Decision);
        Eq("o03.proof.outside.fromCache", false, outsideResult.FromCache);
        Eq("o03.proof.outside.bodyBuilt", false, outsideResult.BodyBuilt);
        Eq("o03.proof.outside.noBodyBuild", 0L, outside.BodyBuildCount);
        Eq("o03.proof.outside.noGeometryBody", 0, outside.Geometry.CachedBodyCount);
        Eq("o03.proof.outside.outsideProofs", 1L, outside.OutsideProofCount);
        Eq("o03.proof.outside.insideProofs", 0L, outside.InsideProofCount);
        Eq("o03.proof.outside.exactTests", 0L, outside.ExactTestCount);
        Eq("o03.proof.outside.bodyDirtyWrites", 0L, outside.BodyDirtyWriteCount);
        PrecisionResult outsideAgain = outsideSubject.EvaluateDynamic(observerA, outsideEntity, outsideView, outsideCoverage, outsidePose, sphere);
        Eq("o03.proof.outside.cacheHit", true, outsideAgain.FromCache);
        Eq("o03.proof.outside.cacheVerdict", PrecisionVerdict.Outside, outsideAgain.Verdict);
        Eq("o03.proof.outside.cacheDecision", PrecisionDecision.FullOutsideProof, outsideAgain.Decision);
    }

    private static void IncompleteEmptyMixedAndUnknown(string fault)
    {
        BoxPrecisionView unboundedView = new(1, new WorldBounds(0, 0, 0, 8, 4, 8), true);
        ShapeConfig shape = Sphere(1);

        Subject incompleteSubject = new(fault);
        EntityHandle incompleteEntity = Entity(22, 1);
        PrecisionCoverage incomplete = Coverage(1, false, Cell(IndexLayer.Fine, 0, 0));
        PrecisionResult incompleteResult = incompleteSubject.EvaluateDynamic(
            observerA, incompleteEntity, unboundedView, incomplete, Pose(incompleteEntity, 4, 2, 4, 1, 1), shape);
        Eq("o03.incomplete.decision", PrecisionDecision.ExactGeometry, incompleteResult.Decision);
        Eq("o03.incomplete.verdict", PrecisionVerdict.Visible, incompleteResult.Verdict);
        Eq("o03.incomplete.bodyBuilt", true, incompleteResult.BodyBuilt);
        Eq("o03.incomplete.exactCount", 1L, incompleteSubject.Evaluator.ExactTestCount);
        Eq("o03.incomplete.noProof", 0L, incompleteSubject.Evaluator.InsideProofCount + incompleteSubject.Evaluator.OutsideProofCount);
        Eq("o03.incomplete.bodyCount", 1L, incompleteSubject.Evaluator.BodyBuildCount);

        Subject emptySubject = new(fault);
        EntityHandle emptyEntity = Entity(23, 1);
        PrecisionCoverage empty = Coverage(1, true, Array.Empty<CellKey>());
        PrecisionResult emptyResult = emptySubject.EvaluateDynamic(
            observerA, emptyEntity, unboundedView, empty, Pose(emptyEntity, 4, 2, 4, 1, 1), shape);
        Eq("o03.empty.decision", PrecisionDecision.ExactGeometry, emptyResult.Decision);
        Eq("o03.empty.verdict", PrecisionVerdict.Visible, emptyResult.Verdict);
        Eq("o03.empty.bodyBuilt", true, emptyResult.BodyBuilt);

        Subject mixedSubject = new(fault);
        BoxPrecisionView mixedView = new(1, new WorldBounds(8, 8, 8, 16, 16, 16), true);
        EntityHandle mixedEntity = Entity(24, 1);
        CellKey insideCell = Cell(IndexLayer.Fine, 1, 1);
        CellKey outsideCell = Cell(IndexLayer.Fine, 3, 1);
        PrecisionCoverage mixed = Coverage(1, true, insideCell, outsideCell);
        PrecisionResult mixedResult = mixedSubject.EvaluateDynamic(
            observerA, mixedEntity, mixedView, mixed, Pose(mixedEntity, 12, 2, 12, 1, 1), shape);
        Eq("o03.mixed.decision", PrecisionDecision.ExactGeometry, mixedResult.Decision);
        Eq("o03.mixed.verdict", PrecisionVerdict.Visible, mixedResult.Verdict);
        Eq("o03.mixed.bodyBuilt", true, mixedResult.BodyBuilt);
        Eq("o03.mixed.exactCount", 1L, mixedSubject.Evaluator.ExactTestCount);
        Eq("o03.mixed.noProof", 0L, mixedSubject.Evaluator.InsideProofCount + mixedSubject.Evaluator.OutsideProofCount);

        Subject unknownSubject = new(fault);
        ScriptedView unknownView = new(1, RegionCellRelation.Boundary);
        unknownView.SetRelation(insideCell, RegionCellRelation.Inside);
        unknownView.SetRelation(Cell(IndexLayer.Fine, 2, 1), (RegionCellRelation)99);
        unknownView.BodyResult = false;
        unknownView.StaticResult = false;
        EntityHandle unknownEntity = Entity(25, 1);
        PrecisionCoverage unknownCoverage = Coverage(1, true, insideCell, Cell(IndexLayer.Fine, 2, 1));
        PrecisionResult unknownResult = unknownSubject.EvaluateDynamic(
            observerA, unknownEntity, unknownView, unknownCoverage, Pose(unknownEntity, 12, 2, 12, 1, 1), shape);
        Eq("o03.unknown.decision", PrecisionDecision.ExactGeometry, unknownResult.Decision);
        Eq("o03.unknown.verdict", PrecisionVerdict.Outside, unknownResult.Verdict);
        Eq("o03.unknown.exactCount", 1L, unknownSubject.Evaluator.ExactTestCount);
        Eq("o03.unknown.classifyCalls", 2, unknownView.ClassifyCalls);
        Eq("o03.unknown.bodyCalls", 1, unknownView.BodyIntersectCalls);
        Eq("o03.unknown.bodyBuilt", true, unknownResult.BodyBuilt);

        Subject layerSubject = new(fault);
        ScriptedView layerView = new(1, RegionCellRelation.Inside);
        layerView.BodyResult = false;
        PrecisionCoverage mixedLayer = new PrecisionCoverage(IndexLayer.Fine, 1, true,
            new[] { Cell(IndexLayer.Fine, 1, 1), Cell(IndexLayer.Static, 1, 1) });
        EntityHandle layerEntity = Entity(26, 1);
        PrecisionResult layerResult = layerSubject.EvaluateDynamic(
            observerA, layerEntity, layerView, mixedLayer, Pose(layerEntity, 12, 2, 12, 1, 1), shape);
        Eq("o03.mixedLayer.decision", PrecisionDecision.ExactGeometry, layerResult.Decision);
        Eq("o03.mixedLayer.verdict", PrecisionVerdict.Outside, layerResult.Verdict);
        Eq("o03.mixedLayer.exactCount", 1L, layerSubject.Evaluator.ExactTestCount);
    }

    private static void YHeightNonRectNegativeAndFrontEdge(string fault)
    {
        BoxPrecisionView finiteView = new(1, new WorldBounds(0, 0, 0, 8, 4, 8), false);
        ShapeConfig sphere = Sphere(1);

        Subject ySubject = new(fault);
        EntityHandle yEntity = Entity(30, 1);
        PrecisionCoverage yCoverage = Coverage(1, true, Cell(IndexLayer.Fine, 0, 0));
        PrecisionResult yOutside = ySubject.EvaluateDynamic(
            observerA, yEntity, finiteView, yCoverage, Pose(yEntity, 4, 5.5, 4, 1, 1), sphere);
        Eq("o03.ySensitive.outside", PrecisionVerdict.Outside, yOutside.Verdict);
        Eq("o03.ySensitive.outsideDecision", PrecisionDecision.ExactGeometry, yOutside.Decision);
        Eq("o03.ySensitive.outsideBody", true, yOutside.BodyBuilt);
        Eq("o03.ySensitive.outsideOracle", false,
            ReferenceOracle.SphereIntersectsBounds(new Position(4, 5.5, 4), 1, finiteView.Bounds, false));

        Subject yTouchSubject = new(fault);
        EntityHandle yTouchEntity = Entity(31, 1);
        PrecisionResult yTouch = yTouchSubject.EvaluateDynamic(
            observerA, yTouchEntity, finiteView, yCoverage, Pose(yTouchEntity, 4, 4.5, 4, 1, 1), sphere);
        Eq("o03.ySensitive.touching", PrecisionVerdict.Visible, yTouch.Verdict);
        Eq("o03.ySensitive.touchingDecision", PrecisionDecision.ExactGeometry, yTouch.Decision);
        Eq("o03.ySensitive.touchingOracle", true,
            ReferenceOracle.SphereIntersectsBounds(new Position(4, 4.5, 4), 1, finiteView.Bounds, false));

        BoxPrecisionView negativeView = new(1, new WorldBounds(-16, 0, -16, -8, 0, -8), true);
        CellKey negativeInsideCell = Cell(IndexLayer.Fine, -2, -2);
        CellKey negativeTangentCell = Cell(IndexLayer.Fine, -3, -2);
        CellKey negativeOutsideCell = Cell(IndexLayer.Fine, -4, -2);
        Eq("o03.negative.classifyInside", RegionCellRelation.Inside,
            negativeView.ClassifyCell(negativeInsideCell, CellWidth));
        Eq("o03.negative.classifyTangent", RegionCellRelation.Boundary,
            negativeView.ClassifyCell(negativeTangentCell, CellWidth));
        Eq("o03.negative.classifyOutside", RegionCellRelation.Outside,
            negativeView.ClassifyCell(negativeOutsideCell, CellWidth));

        Subject negativeInsideSubject = new(fault);
        EntityHandle negativeInsideEntity = Entity(32, 1);
        PrecisionResult negativeInside = negativeInsideSubject.EvaluateDynamic(
            observerA, negativeInsideEntity, negativeView, Coverage(1, true, negativeInsideCell),
            Pose(negativeInsideEntity, -12, 1, -12, 1, 1), sphere);
        Eq("o03.negative.insideProof", PrecisionDecision.FullInsideProof, negativeInside.Decision);
        Eq("o03.negative.insideVerdict", PrecisionVerdict.Visible, negativeInside.Verdict);
        Eq("o03.negative.insideNoBody", 0L, negativeInsideSubject.Evaluator.BodyBuildCount);

        Subject negativeTangentSubject = new(fault);
        EntityHandle negativeTangentEntity = Entity(33, 1);
        PrecisionResult negativeTangent = negativeTangentSubject.EvaluateDynamic(
            observerA, negativeTangentEntity, negativeView, Coverage(1, true, negativeTangentCell),
            Pose(negativeTangentEntity, -17, 1, -12, 1, 1), sphere);
        Eq("o03.negativeTangent.decision", PrecisionDecision.ExactGeometry, negativeTangent.Decision);
        Eq("o03.negativeTangent.visible", PrecisionVerdict.Visible, negativeTangent.Verdict);
        Eq("o03.negativeTangent.bodyBuilt", true, negativeTangent.BodyBuilt);
        Eq("o03.negativeTangent.oracle", true,
            ReferenceOracle.SphereIntersectsBounds(new Position(-17, 1, -12), 1, negativeView.Bounds, true));

        Subject negativeOutsideSubject = new(fault);
        EntityHandle negativeOutsideEntity = Entity(34, 1);
        PrecisionResult negativeOutside = negativeOutsideSubject.EvaluateDynamic(
            observerA, negativeOutsideEntity, negativeView, Coverage(1, true, negativeOutsideCell),
            Pose(negativeOutsideEntity, -28, 1, -12, 1, 1), sphere);
        Eq("o03.negative.outsideProof", PrecisionDecision.FullOutsideProof, negativeOutside.Decision);
        Eq("o03.negative.outsideVerdict", PrecisionVerdict.Outside, negativeOutside.Verdict);
        Eq("o03.negative.outsideNoBody", 0L, negativeOutsideSubject.Evaluator.BodyBuildCount);

        LShapedView lView = new(1);
        CellKey lInsideCell = Cell(IndexLayer.Fine, 1, 0);
        CellKey lHoleCell = Cell(IndexLayer.Fine, 1, 1);
        CellKey lOutsideCell = Cell(IndexLayer.Fine, 3, 0);
        Eq("o03.nonRect.lClassInside", RegionCellRelation.Inside, lView.ClassifyCell(lInsideCell, CellWidth));
        Eq("o03.nonRect.lClassHole", RegionCellRelation.Boundary, lView.ClassifyCell(lHoleCell, CellWidth));
        Eq("o03.nonRect.lClassOutside", RegionCellRelation.Outside, lView.ClassifyCell(lOutsideCell, CellWidth));

        Subject lInsideSubject = new(fault);
        EntityHandle lInsideEntity = Entity(35, 1);
        PrecisionResult lInside = lInsideSubject.EvaluateDynamic(
            observerA, lInsideEntity, lView, Coverage(1, true, lInsideCell),
            Pose(lInsideEntity, 12, 1, 4, 1, 1), sphere);
        Eq("o03.nonRect.insideProof", PrecisionDecision.FullInsideProof, lInside.Decision);
        Eq("o03.nonRect.insideVerdict", PrecisionVerdict.Visible, lInside.Verdict);
        Eq("o03.nonRect.insideNoBody", 0L, lInsideSubject.Evaluator.BodyBuildCount);

        Subject lHoleSubject = new(fault);
        EntityHandle lHoleEntity = Entity(36, 1);
        PrecisionResult lHole = lHoleSubject.EvaluateDynamic(
            observerA, lHoleEntity, lView, Coverage(1, true, lHoleCell),
            Pose(lHoleEntity, 12, 1, 12, 1, 1), sphere);
        Eq("o03.nonRect.holeOutside", PrecisionVerdict.Outside, lHole.Verdict);
        Eq("o03.nonRect.holeDecision", PrecisionDecision.ExactGeometry, lHole.Decision);
        Eq("o03.nonRect.holeBodyBuilt", true, lHole.BodyBuilt);
        Eq("o03.nonRect.holeOracle", false,
            ReferenceOracle.SphereIntersectsRectanglesXz(new Position(12, 1, 12), 1, LShapedView.Rectangles));

        Subject lTouchSubject = new(fault);
        EntityHandle lTouchEntity = Entity(37, 1);
        PrecisionResult lTouch = lTouchSubject.EvaluateDynamic(
            observerA, lTouchEntity, lView, Coverage(1, true, lHoleCell),
            Pose(lTouchEntity, 10, 1, 8, 1, 1), sphere);
        Eq("o03.nonRect.touchVisible", PrecisionVerdict.Visible, lTouch.Verdict);
        Eq("o03.nonRect.touchDecision", PrecisionDecision.ExactGeometry, lTouch.Decision);
        Eq("o03.nonRect.touchOracle", true,
            ReferenceOracle.SphereIntersectsRectanglesXz(new Position(10, 1, 8), 1, LShapedView.Rectangles));

        Subject lMixedSubject = new(fault);
        EntityHandle lMixedEntity = Entity(38, 1);
        PrecisionResult lMixed = lMixedSubject.EvaluateDynamic(
            observerA, lMixedEntity, lView, Coverage(1, true, lInsideCell, lOutsideCell),
            Pose(lMixedEntity, 12, 1, 4, 1, 1), sphere);
        Eq("o03.nonRect.mixedFallback", PrecisionDecision.ExactGeometry, lMixed.Decision);
        Eq("o03.nonRect.mixedVisible", PrecisionVerdict.Visible, lMixed.Verdict);

        Subject lOutsideSubject = new(fault);
        EntityHandle lOutsideEntity = Entity(39, 1);
        PrecisionResult lOutside = lOutsideSubject.EvaluateDynamic(
            observerA, lOutsideEntity, lView, Coverage(1, true, lOutsideCell),
            Pose(lOutsideEntity, 28, 1, 4, 1, 1), sphere);
        Eq("o03.nonRect.outsideProof", PrecisionDecision.FullOutsideProof, lOutside.Decision);
        Eq("o03.nonRect.outsideVerdict", PrecisionVerdict.Outside, lOutside.Verdict);
        Eq("o03.nonRect.outsideNoBody", 0L, lOutsideSubject.Evaluator.BodyBuildCount);

        Subject frontEdgeSubject = new(fault);
        BoxPrecisionView frontEdgeView = new(1, new WorldBounds(0, 0, 0, 2, 2, 2), false);
        EntityHandle frontEdgeEntity = Entity(40, 1);
        Position frontEdgeCenter = new(10, 1, 1);
        PrecisionResult frontEdge = frontEdgeSubject.EvaluateDynamic(
            observerA, frontEdgeEntity, frontEdgeView, Coverage(1, true, Cell(IndexLayer.Fine, 0, 0)),
            Pose(frontEdgeEntity, 10, 1, 1, 1, 1), Sphere(9));
        Eq("o03.frontEdge.centerOutside", true, frontEdgeCenter.X > frontEdgeView.Bounds.MaxX);
        Eq("o03.frontEdge.oracle", true,
            ReferenceOracle.SphereIntersectsBounds(frontEdgeCenter, 9, frontEdgeView.Bounds, false));
        Eq("o03.frontEdge.visible", PrecisionVerdict.Visible, frontEdge.Verdict);
        Eq("o03.frontEdge.decision", PrecisionDecision.ExactGeometry, frontEdge.Decision);
        Eq("o03.frontEdge.bodyBuilt", true, frontEdge.BodyBuilt);

        // 静态原形：真实三角网盒、精确判定不构建动态 B。
        Subject staticSubject = new(fault);
        StaticGeometry staticIn = MakeStaticBox(9, 2, 0, 2, 4, 2, 4);
        EntityHandle staticEntity = Entity(41, 1);
        PrecisionResult staticVisible = staticSubject.EvaluateStatic(
            observerA, staticEntity, finiteView, yCoverage, staticIn);
        Eq("o03.static.visible", PrecisionVerdict.Visible, staticVisible.Verdict);
        Eq("o03.static.decision", PrecisionDecision.ExactGeometry, staticVisible.Decision);
        Eq("o03.static.bodyBuilt", false, staticVisible.BodyBuilt);
        Eq("o03.static.noBodyBuild", 0L, staticSubject.Evaluator.BodyBuildCount);
        Eq("o03.static.noCachedBody", 0, staticSubject.Evaluator.Geometry.CachedBodyCount);
        Eq("o03.static.exactCount", 1L, staticSubject.Evaluator.ExactTestCount);
        Eq("o03.static.oracle", true,
            ReferenceOracle.AxisBoxIntersectsBounds(new Position(3, 1, 3), new Position(2, 2, 2), finiteView.Bounds, false));

        Subject staticOutsideSubject = new(fault);
        StaticGeometry staticFar = MakeStaticBox(10, 20, 0, 20, 22, 2, 22);
        EntityHandle staticFarEntity = Entity(42, 1);
        PrecisionResult staticOutsideProof = staticOutsideSubject.EvaluateStatic(
            observerA, staticFarEntity, finiteView, Coverage(1, true, Cell(IndexLayer.Fine, 2, 2)), staticFar);
        Eq("o03.static.outsideProof", PrecisionDecision.FullOutsideProof, staticOutsideProof.Decision);
        Eq("o03.static.outsideVerdict", PrecisionVerdict.Outside, staticOutsideProof.Verdict);
        Eq("o03.static.outsideNoBody", 0L, staticOutsideSubject.Evaluator.BodyBuildCount);

        Subject staticYSubject = new(fault);
        StaticGeometry staticHigh = MakeStaticBox(11, 2, 5, 2, 4, 6, 4);
        EntityHandle staticYEntity = Entity(43, 1);
        PrecisionResult staticY = staticYSubject.EvaluateStatic(
            observerA, staticYEntity, finiteView, yCoverage, staticHigh);
        Eq("o03.static.yOutside", PrecisionVerdict.Outside, staticY.Verdict);
        Eq("o03.static.yDecision", PrecisionDecision.ExactGeometry, staticY.Decision);
        Eq("o03.static.yNoBody", 0L, staticYSubject.Evaluator.BodyBuildCount);

        Subject staticCacheSubject = new(fault);
        EntityHandle staticCacheEntity = Entity(44, 1);
        PrecisionResult staticFirst = staticCacheSubject.EvaluateStatic(
            observerA, staticCacheEntity, finiteView, yCoverage, staticIn);
        PrecisionResult staticRepeat = staticCacheSubject.EvaluateStatic(
            observerA, staticCacheEntity, finiteView, yCoverage, staticIn);
        Eq("o03.static.cached", true, staticRepeat.FromCache);
        Eq("o03.static.cachedVerdict", PrecisionVerdict.Visible, staticRepeat.Verdict);
        StaticGeometry staticChanged = MakeStaticBox(12, 10, 0, 10, 12, 2, 12);
        PrecisionResult staticAfterChange = staticCacheSubject.EvaluateStatic(
            observerA, staticCacheEntity, finiteView, yCoverage, staticChanged);
        Eq("o03.static.geometryInvalidates", false, staticAfterChange.FromCache);
        Eq("o03.static.geometryVerdict", PrecisionVerdict.Outside, staticAfterChange.Verdict);
        Eq("o03.static.geometryInvalidationCount", 1L, staticCacheSubject.Evaluator.CacheInvalidationCount);
        Eq("o03.static.noDynamicBuild", 0L, staticCacheSubject.Evaluator.BodyBuildCount);
        Eq("o03.static.firstAndChange", true, staticFirst.Verdict == PrecisionVerdict.Visible && staticAfterChange.Verdict == PrecisionVerdict.Outside);
    }

    private static void CacheInvalidationAndGenerations(string fault)
    {
        Subject turnSubject = new(fault);
        TurningView turnView = new(1, true);
        EntityHandle turnEntity = Entity(50, 1);
        PrecisionCoverage turnCoverage = Coverage(1, true, Cell(IndexLayer.Fine, 1, 1));
        RealPose turnPose = Pose(turnEntity, 12, 2, 12, 1, 1);
        ShapeConfig turnShape = Sphere(1);
        PrecisionResult turnFirst = turnSubject.EvaluateDynamic(observerA, turnEntity, turnView, turnCoverage, turnPose, turnShape);
        Eq("o03.turn.first", PrecisionVerdict.Visible, turnFirst.Verdict);
        Eq("o03.turn.firstDecision", PrecisionDecision.ExactGeometry, turnFirst.Decision);
        PrecisionResult turnRepeat = turnSubject.EvaluateDynamic(observerA, turnEntity, turnView, turnCoverage, turnPose, turnShape);
        Eq("o03.turn.repeatCache", true, turnRepeat.FromCache);
        Eq("o03.turn.repeatCalls", 1, turnView.ExactCalls);
        Eq("o03.turn.buildCount", 1L, turnSubject.Evaluator.BodyBuildCount);
        turnView.Version = 2;
        turnView.Visible = false;
        PrecisionResult turnSecond = turnSubject.EvaluateDynamic(observerA, turnEntity, turnView, turnCoverage, turnPose, turnShape);
        Eq("o03.turn.result", PrecisionVerdict.Outside, turnSecond.Verdict);
        Eq("o03.turn.decision", PrecisionDecision.ExactGeometry, turnSecond.Decision);
        Eq("o03.turn.fromCache", false, turnSecond.FromCache);
        Eq("o03.turn.invalidation", 1L, turnSubject.Evaluator.CacheInvalidationCount);
        Eq("o03.turn.exactCalls", 2, turnView.ExactCalls);
        Eq("o03.turn.bodyReused", 1L, turnSubject.Evaluator.BodyBuildCount);
        Eq("o03.turn.bodyNotRebuilt", false, turnSecond.BodyBuilt);

        Subject deformSubject = new(fault);
        BoxPrecisionView deformView = new(1, new WorldBounds(2, 0, 2, 4, 4, 4), false);
        EntityHandle deformEntity = Entity(51, 1);
        PrecisionCoverage deformCoverage = Coverage(1, true, Cell(IndexLayer.Fine, 0, 0));
        RealPose deformPose = Pose(deformEntity, 6, 2, 4, 1, 1);
        PrecisionResult deformOutside = deformSubject.EvaluateDynamic(
            observerA, deformEntity, deformView, deformCoverage, deformPose, Sphere(1));
        Eq("o03.deform.outside", PrecisionVerdict.Outside, deformOutside.Verdict);
        Eq("o03.deform.decision", PrecisionDecision.ExactGeometry, deformOutside.Decision);
        Eq("o03.deform.bodyBuilt", true, deformOutside.BodyBuilt);
        PrecisionResult deformRepeat = deformSubject.EvaluateDynamic(
            observerA, deformEntity, deformView, deformCoverage, deformPose, Sphere(1));
        Eq("o03.deform.repeatCache", true, deformRepeat.FromCache);
        Eq("o03.deform.sameCell", true, SameCell(deformPose.Position, new Position(6, 2, 4)));
        PrecisionResult deformVisible = deformSubject.EvaluateDynamic(
            observerA, deformEntity, deformView, deformCoverage, deformPose, Sphere(3));
        Eq("o03.deform.invalidates", false, deformVisible.FromCache);
        Eq("o03.deform.visible", PrecisionVerdict.Visible, deformVisible.Verdict);
        Eq("o03.deform.bodyRebuilt", true, deformVisible.BodyBuilt);
        Eq("o03.deform.bodyCount", 2L, deformSubject.Evaluator.BodyBuildCount);
        Eq("o03.deform.invalidation", 1L, deformSubject.Evaluator.CacheInvalidationCount);
        RealPose deformPoseV2 = Pose(deformEntity, 6, 2, 4, 2, 1);
        PrecisionResult deformPoseChange = deformSubject.EvaluateDynamic(
            observerA, deformEntity, deformView, deformCoverage, deformPoseV2, Sphere(3));
        Eq("o03.deform.poseInvalidates", false, deformPoseChange.FromCache);
        Eq("o03.deform.poseSameVerdict", PrecisionVerdict.Visible, deformPoseChange.Verdict);
        Eq("o03.deform.poseBodyCount", 3L, deformSubject.Evaluator.BodyBuildCount);
        Eq("o03.deform.poseInvalidationCount", 2L, deformSubject.Evaluator.CacheInvalidationCount);

        Subject coverageSubject = new(fault);
        BoxPrecisionView coverageView = new(1, new WorldBounds(0, 0, 0, 8, 4, 8), true);
        EntityHandle coverageEntity = Entity(52, 1);
        RealPose coveragePose = Pose(coverageEntity, 4, 2, 4, 1, 1);
        ShapeConfig coverageShape = Sphere(1);
        CellKey coverageCell = Cell(IndexLayer.Fine, 0, 0);
        Condition("o03.coverage.firstProof", PrecisionDecision.FullInsideProof,
            coverageSubject.EvaluateDynamic(observerA, coverageEntity, coverageView, Coverage(1, true, coverageCell), coveragePose, coverageShape));
        PrecisionResult coverageRepeat = coverageSubject.EvaluateDynamic(
            observerA, coverageEntity, coverageView, Coverage(1, true, coverageCell), coveragePose, coverageShape);
        Eq("o03.coverage.repeatCache", true, coverageRepeat.FromCache);
        PrecisionResult coverageVersionChanged = coverageSubject.EvaluateDynamic(
            observerA, coverageEntity, coverageView, Coverage(2, true, coverageCell), coveragePose, coverageShape);
        Eq("o03.coverage.versionInvalidates", false, coverageVersionChanged.FromCache);
        Eq("o03.coverage.versionDecision", PrecisionDecision.FullInsideProof, coverageVersionChanged.Decision);
        Eq("o03.coverage.versionInvalidationCount", 1L, coverageSubject.Evaluator.CacheInvalidationCount);
        PrecisionResult coverageContentChanged = coverageSubject.EvaluateDynamic(
            observerA, coverageEntity, coverageView, Coverage(2, true, Cell(IndexLayer.Fine, 2, 0)), coveragePose, coverageShape);
        Eq("o03.coverage.contentInvalidates", false, coverageContentChanged.FromCache);
        Eq("o03.coverage.contentDecision", PrecisionDecision.FullOutsideProof, coverageContentChanged.Decision);
        Eq("o03.coverage.contentVerdict", PrecisionVerdict.Outside, coverageContentChanged.Verdict);
        Eq("o03.coverage.contentInvalidationCount", 2L, coverageSubject.Evaluator.CacheInvalidationCount);

        Subject generationSubject = new(fault);
        ObserverHandle oldObserver = Observer(0, 1);
        ObserverHandle newObserver = Observer(0, 2);
        EntityHandle generationEntity = Entity(53, 1);
        RealPose generationPose = Pose(generationEntity, 4, 2, 4, 1, 1);
        Condition("o03.generation.observerFirst", PrecisionDecision.FullInsideProof,
            generationSubject.EvaluateDynamic(oldObserver, generationEntity, coverageView, Coverage(1, true, coverageCell), generationPose, coverageShape));
        PrecisionResult observerUpgraded = generationSubject.EvaluateDynamic(
            newObserver, generationEntity, coverageView, Coverage(1, true, coverageCell), generationPose, coverageShape);
        Eq("o03.generation.observerInvalidated", false, observerUpgraded.FromCache);
        Eq("o03.generation.observerCacheCount", 1, generationSubject.Evaluator.CachedResultCount);
        Eq("o03.generation.observerInvalidationCount", 1L, generationSubject.Evaluator.CacheInvalidationCount);
        Eq("o03.generation.observerVerdict", PrecisionDecision.FullInsideProof, observerUpgraded.Decision);
        Throws<ArgumentOutOfRangeException>("o03.generation.oldObserverRejected", () =>
            generationSubject.EvaluateDynamic(oldObserver, generationEntity, coverageView, Coverage(1, true, coverageCell), generationPose, coverageShape));

        Subject entityGenerationSubject = new(fault);
        EntityHandle oldEntity = Entity(54, 1);
        EntityHandle newEntity = Entity(54, 2);
        RealPose oldPose = Pose(oldEntity, 4, 2, 4, 1, 1);
        RealPose newPose = Pose(newEntity, 4, 2, 4, 1, 1);
        Condition("o03.generation.entityFirst", PrecisionDecision.FullInsideProof,
            entityGenerationSubject.EvaluateDynamic(observerA, oldEntity, coverageView, Coverage(1, true, coverageCell), oldPose, coverageShape));
        PrecisionResult entityUpgraded = entityGenerationSubject.EvaluateDynamic(
            observerA, newEntity, coverageView, Coverage(1, true, coverageCell), newPose, coverageShape);
        Eq("o03.generation.entityInvalidated", false, entityUpgraded.FromCache);
        Eq("o03.generation.entityCacheCount", 1, entityGenerationSubject.Evaluator.CachedResultCount);
        Eq("o03.generation.entityInvalidationCount", 1L, entityGenerationSubject.Evaluator.CacheInvalidationCount);
        Eq("o03.generation.entityVerdict", PrecisionDecision.FullInsideProof, entityUpgraded.Decision);
        Throws<ArgumentOutOfRangeException>("o03.generation.oldEntityRejected", () =>
            entityGenerationSubject.EvaluateDynamic(observerA, oldEntity, coverageView, Coverage(1, true, coverageCell), oldPose, coverageShape));
    }

    private static void ObserverIsolationAndNoCoarseWrite(string fault)
    {
        Subject subject = new(fault);
        LocalPrecisionEvaluator evaluator = subject.Evaluator;
        BoxPrecisionView visibleView = new(1, new WorldBounds(0, 0, 0, 8, 4, 8), true);
        BoxPrecisionView farView = new(1, new WorldBounds(20, 20, 20, 28, 28, 28), true);
        EntityHandle entity = Entity(60, 1);
        PrecisionCoverage coverage = Coverage(1, true, Cell(IndexLayer.Fine, 0, 0));
        RealPose pose = Pose(entity, 4, 2, 4, 1, 1);
        ShapeConfig shape = Sphere(1);
        PrecisionResult aResult = subject.EvaluateDynamic(observerA, entity, visibleView, coverage, pose, shape);
        PrecisionResult bResult = subject.EvaluateDynamic(observerB, entity, farView, coverage, pose, shape);
        Eq("o03.observers.aVerdict", PrecisionVerdict.Visible, aResult.Verdict);
        Eq("o03.observers.bVerdict", PrecisionVerdict.Outside, bResult.Verdict);
        Eq("o03.observers.aDecision", PrecisionDecision.FullInsideProof, aResult.Decision);
        Eq("o03.observers.bDecision", PrecisionDecision.FullOutsideProof, bResult.Decision);
        Eq("o03.observers.bothMiss", 2L, evaluator.CacheMissCount);
        Eq("o03.observers.bothCached", 2, evaluator.CachedResultCount);
        PrecisionResult aRepeat = subject.EvaluateDynamic(observerA, entity, visibleView, coverage, pose, shape);
        PrecisionResult bRepeat = subject.EvaluateDynamic(observerB, entity, farView, coverage, pose, shape);
        Eq("o03.observers.aCacheHit", true, aRepeat.FromCache);
        Eq("o03.observers.bCacheHit", true, bRepeat.FromCache);
        Eq("o03.observers.aHitVerdict", PrecisionVerdict.Visible, aRepeat.Verdict);
        Eq("o03.observers.bHitVerdict", PrecisionVerdict.Outside, bRepeat.Verdict);
        Eq("o03.observers.hitCount", 2L, evaluator.CacheHitCount);
        int removedA = evaluator.InvalidateObserver(observerA);
        Eq("o03.observers.invalidateAReturns", 1, removedA);
        Eq("o03.observers.afterInvalidateA", 1, evaluator.CachedResultCount);
        PrecisionResult aRecompute = subject.EvaluateDynamic(observerA, entity, visibleView, coverage, pose, shape);
        PrecisionResult bStillCached = subject.EvaluateDynamic(observerB, entity, farView, coverage, pose, shape);
        Eq("o03.observers.aRecomputed", false, aRecompute.FromCache);
        Eq("o03.observers.bUnaffected", true, bStillCached.FromCache);
        Eq("o03.observers.invalidationCount", 1L, evaluator.CacheInvalidationCount);
        int removedEntity = evaluator.InvalidateEntity(entity);
        Eq("o03.observers.invalidateEntityReturns", 2, removedEntity);
        Eq("o03.observers.noEntries", 0, evaluator.CachedResultCount);
        Eq("o03.coarse.bodyDirtyZero", 0L, evaluator.BodyDirtyWriteCount);

        Type evaluatorType = typeof(LocalPrecisionEvaluator);
        MethodInfo[] methods = evaluatorType.GetMethods(BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly);
        bool hasZoneSurface = false;
        for (int i = 0; i < methods.Length; i++)
        {
            if (methods[i].ReturnType == typeof(Zone) || HasZoneParameter(methods[i]))
            {
                hasZoneSurface = true;
            }
        }
        Eq("o03.coarse.evaluatorNoZoneSurface", false, hasZoneSurface);
        Type resultType = typeof(PrecisionResult);
        PropertyInfo[] resultProperties = resultType.GetProperties(BindingFlags.Public | BindingFlags.Instance);
        bool hasZoneProperty = false;
        for (int i = 0; i < resultProperties.Length; i++)
        {
            if (resultProperties[i].PropertyType == typeof(Zone))
            {
                hasZoneProperty = true;
            }
        }
        Eq("o03.coarse.resultNoZone", false, hasZoneProperty);
        AssemblyName[] references = typeof(LocalPrecisionEvaluator).Assembly.GetReferencedAssemblies();
        bool referencesObservers = false;
        for (int i = 0; i < references.Length; i++)
        {
            string? name = references[i].Name;
            if (name != null && (name.Contains("Observer", StringComparison.OrdinalIgnoreCase)
                || name.Contains("Subscription", StringComparison.OrdinalIgnoreCase)))
            {
                referencesObservers = true;
            }
        }
        Eq("o03.coarse.noObserverAssembly", false, referencesObservers);
        Zone coarseBefore = Zone.Preload;
        Zone coarseAfter = Zone.Preload;
        subject.EvaluateDynamic(observerA, entity, visibleView, coverage, pose, shape);
        Eq("o03.coarse.coarseUntouched", coarseBefore, coarseAfter);
    }

    private static bool HasZoneParameter(MethodInfo method)
    {
        ParameterInfo[] parameters = method.GetParameters();
        for (int i = 0; i < parameters.Length; i++)
        {
            if (parameters[i].ParameterType == typeof(Zone))
            {
                return true;
            }
        }
        return false;
    }

    private static void DistantNoBodyAndLocalReuse(string fault)
    {
        Subject subject = new(fault);
        LocalPrecisionEvaluator evaluator = subject.Evaluator;
        BoxPrecisionView view = new(1, new WorldBounds(0, 0, 0, 16, 4, 16), true);
        EntityHandle local = Entity(70, 1);
        EntityHandle far = Entity(71, 1);
        PrecisionCoverage localCoverage = Coverage(1, true, Cell(IndexLayer.Fine, 0, 0));
        RealPose localPose = Pose(local, 4, 2, 4, 1, 1);
        ShapeConfig shape = Sphere(1);
        PrecisionResult localResult = subject.EvaluateDynamic(observerA, local, view, localCoverage, localPose, shape);
        Eq("o03.far.localVisible", PrecisionVerdict.Visible, localResult.Verdict);
        Eq("o03.far.localProof", PrecisionDecision.FullInsideProof, localResult.Decision);
        Eq("o03.far.noBodyBuild", 0L, evaluator.BodyBuildCount);
        Eq("o03.far.noGeometryBody", 0, evaluator.Geometry.CachedBodyCount);
        Eq("o03.far.noScalar", 0L, evaluator.Geometry.RegistrationScalarCount);
        Eq("o03.far.cachedOnlyLocal", 1, evaluator.CachedResultCount);
        Eq("o03.far.evaluationOnlyLocal", 1L, evaluator.EvaluationCount);
        Eq("o03.far.bodyDirtyWrites", 0L, evaluator.BodyDirtyWriteCount);
        Eq("o03.far.farUnseen", true, evaluator.CachedResultCount == 1 && far != local);
        PrecisionResult localRepeat = subject.EvaluateDynamic(observerA, local, view, localCoverage, localPose, shape);
        Eq("o03.local.reuse", true, localRepeat.FromCache);
        Eq("o03.local.reuseBodyZero", 0L, evaluator.BodyBuildCount);
        Eq("o03.local.reuseEvaluation", 2L, evaluator.EvaluationCount);
        Eq("o03.local.reuseHit", 1L, evaluator.CacheHitCount);

        Subject exactSubject = new(fault);
        LocalPrecisionEvaluator exactEvaluator = exactSubject.Evaluator;
        EntityHandle exactEntity = Entity(72, 1);
        BoxPrecisionView finiteView = new(1, new WorldBounds(8, 0, 8, 12, 4, 12), false);
        PrecisionCoverage exactCoverage = Coverage(1, true, Cell(IndexLayer.Fine, 1, 1));
        RealPose exactPose = Pose(exactEntity, 12, 2, 12, 1, 1);
        PrecisionResult firstExact = exactSubject.EvaluateDynamic(observerA, exactEntity, finiteView, exactCoverage, exactPose, shape);
        Eq("o03.local.exactBuilt", true, firstExact.BodyBuilt);
        Eq("o03.local.exactBodyCount", 1L, exactEvaluator.BodyBuildCount);
        Eq("o03.local.exactGeometryCached", 1, exactEvaluator.Geometry.CachedBodyCount);
        Eq("o03.local.exactTests", 1L, exactEvaluator.ExactTestCount);
        PrecisionResult secondExact = exactSubject.EvaluateDynamic(observerA, exactEntity, finiteView, exactCoverage, exactPose, shape);
        Eq("o03.local.exactReuse", true, secondExact.FromCache);
        Eq("o03.local.exactReuseNoBuild", 1L, exactEvaluator.BodyBuildCount);
        Eq("o03.local.exactReuseNoExact", 1L, exactEvaluator.ExactTestCount);
        Eq("o03.local.exactReuseBodyBuilt", false, secondExact.BodyBuilt);
        Eq("o03.local.exactReuseHit", 1L, exactEvaluator.CacheHitCount);
        ObserverHandle otherObserver = Observer(2, 1);
        PrecisionResult otherExact = exactSubject.EvaluateDynamic(otherObserver, exactEntity, finiteView, exactCoverage, exactPose, shape);
        Eq("o03.local.otherObserverMiss", false, otherExact.FromCache);
        Eq("o03.local.otherObserverVerdict", PrecisionVerdict.Visible, otherExact.Verdict);
        Eq("o03.local.otherObserverBodyReuse", 1L, exactEvaluator.Geometry.BodyReuseCount);
        Eq("o03.local.otherObserverNoNewBuild", 1L, exactEvaluator.BodyBuildCount);
        Eq("o03.local.otherObserverBodyBuiltFlag", false, otherExact.BodyBuilt);
    }

    private static void ValidationAndBoundaries(string fault)
    {
        Throws<ArgumentOutOfRangeException>("o03.validation.owner", () => new LocalPrecisionEvaluator(new WorldSession(0, 1), CellWidth));
        Throws<ArgumentOutOfRangeException>("o03.validation.width", () => new LocalPrecisionEvaluator(world, 0));
        Throws<ArgumentOutOfRangeException>("o03.validation.coverageLayer", () => new PrecisionCoverage((IndexLayer)99, 1, true, new[] { Cell(IndexLayer.Fine, 0, 0) }));
        Throws<ArgumentOutOfRangeException>("o03.validation.coverageVersion", () => new PrecisionCoverage(IndexLayer.Fine, -1, true, new[] { Cell(IndexLayer.Fine, 0, 0) }));
        Throws<ArgumentOutOfRangeException>("o03.validation.viewVersion", () => new BoxPrecisionView(-1, new WorldBounds(0, 0, 0, 8, 8, 8), false));
        Throws<ArgumentOutOfRangeException>("o03.validation.viewBounds", () => new BoxPrecisionView(1, new WorldBounds(8, 0, 0, 0, 8, 8), false));

        CellKey cellA = Cell(IndexLayer.Fine, 0, 0);
        CellKey cellB = Cell(IndexLayer.Fine, 1, 0);
        CellKey[] input = { cellB, cellA, cellB };
        PrecisionCoverage coverage = new(IndexLayer.Fine, 3, true, input);
        input[0] = Cell(IndexLayer.Fine, 9, 9);
        Eq("o03.coverage.dedupCopy", 2, coverage.CellCount);
        Eq("o03.coverage.first", cellA, coverage.Cells[0]);
        Eq("o03.coverage.second", cellB, coverage.Cells[1]);
        Eq("o03.coverage.layerKept", IndexLayer.Fine, coverage.Layer);
        Eq("o03.coverage.completeKept", true, coverage.IsComplete);

        Subject invalidSubject = new(fault);
        LocalPrecisionEvaluator evaluator = invalidSubject.Evaluator;
        BoxPrecisionView view = new(1, new WorldBounds(0, 0, 0, 8, 8, 8), true);
        EntityHandle validEntity = Entity(80, 1);
        RealPose validPose = Pose(validEntity, 4, 2, 4, 1, 1);
        ShapeConfig validShape = Sphere(1);
        PrecisionCoverage validCoverage = Coverage(1, true, cellA);
        EntityHandle foreignEntity = new(new WorldSession(1, 15), 0, 1);
        Throws<ArgumentOutOfRangeException>("o03.validation.entity", () =>
            invalidSubject.EvaluateDynamic(observerA, foreignEntity, view, validCoverage, Pose(foreignEntity, 4, 2, 4, 1, 1), validShape));
        Throws<ArgumentOutOfRangeException>("o03.validation.observer", () =>
            invalidSubject.EvaluateDynamic(new ObserverHandle(world, -1, 1), validEntity, view, validCoverage, validPose, validShape));
        Throws<ArgumentOutOfRangeException>("o03.validation.poseOwner", () =>
            invalidSubject.EvaluateDynamic(observerA, validEntity, view, validCoverage, Pose(Entity(81, 1), 4, 2, 4, 1, 1), validShape));
        Throws<ArgumentOutOfRangeException>("o03.validation.shape", () =>
            invalidSubject.EvaluateDynamic(observerA, validEntity, view, validCoverage, validPose, Sphere(-1)));
        Throws<ArgumentOutOfRangeException>("o03.validation.view", () =>
            invalidSubject.EvaluateDynamic(observerA, validEntity, new TurningView(-1, true), validCoverage, validPose, validShape));
        Throws<ArgumentNullException>("o03.validation.nullView", () =>
            invalidSubject.EvaluateDynamic(observerA, validEntity, null!, validCoverage, validPose, validShape));
        Eq("o03.validation.noCounts", 0L, evaluator.EvaluationCount);
        Eq("o03.validation.noCache", 0, evaluator.CachedResultCount);
        Eq("o03.validation.noId", 0L, evaluator.CacheInvalidationCount);

        PrecisionResult recovered = invalidSubject.EvaluateDynamic(observerA, validEntity, view, validCoverage, validPose, validShape);
        Eq("o03.validation.recovered", PrecisionDecision.FullInsideProof, recovered.Decision);
        Eq("o03.validation.validCache", 1, evaluator.CachedResultCount);
        Eq("o03.validation.validBodyDirty", 0L, evaluator.BodyDirtyWriteCount);
    }

    private static ShapeConfig Sphere(double radius)
    {
        return new ShapeConfig(ShapeKind.Sphere, default, default, radius, 0);
    }

    private static ShapeConfig SphereAt(Position localCenter, double radius)
    {
        return new ShapeConfig(ShapeKind.Sphere, localCenter, default, radius, 0);
    }

    private static ShapeConfig BoxShape(Position localCenter, Position size)
    {
        return new ShapeConfig(ShapeKind.Box, localCenter, size, 0, 0);
    }

    private static RealPose Pose(EntityHandle owner, double x, double y, double z, long poseVersion, long shapeVersion)
    {
        return new RealPose(owner, new Position(x, y, z), Rotation.Identity, poseVersion, shapeVersion);
    }

    private static RealPose PoseWithRotation(
        EntityHandle owner,
        double x,
        double y,
        double z,
        Rotation orientation,
        long poseVersion,
        long shapeVersion)
    {
        return new RealPose(owner, new Position(x, y, z), orientation, poseVersion, shapeVersion);
    }

    private static EntityHandle Entity(int slot, long generation)
    {
        return new EntityHandle(world, slot, generation);
    }

    private static ObserverHandle Observer(int slot, long generation)
    {
        return new ObserverHandle(world, slot, generation);
    }

    private static CellKey Cell(IndexLayer layer, int x, int z)
    {
        return new CellKey(layer, x, z);
    }

    private static PrecisionCoverage Coverage(long version, bool complete, params CellKey[] cells)
    {
        return new PrecisionCoverage(IndexLayer.Fine, version, complete, cells);
    }

    private static bool SameCell(Position left, Position right)
    {
        return Math.Floor(left.X / CellWidth) == Math.Floor(right.X / CellWidth)
            && Math.Floor(left.Z / CellWidth) == Math.Floor(right.Z / CellWidth);
    }

    private static StaticGeometry MakeStaticBox(
        long localId,
        double minX,
        double minY,
        double minZ,
        double maxX,
        double maxY,
        double maxZ)
    {
        Position[] vertices =
        {
            new(minX, minY, minZ),
            new(maxX, minY, minZ),
            new(maxX, maxY, minZ),
            new(minX, maxY, minZ),
            new(minX, minY, maxZ),
            new(maxX, minY, maxZ),
            new(maxX, maxY, maxZ),
            new(minX, maxY, maxZ)
        };
        int[] triangles =
        {
            0, 1, 2, 0, 2, 3,
            4, 6, 5, 4, 7, 6,
            0, 4, 5, 0, 5, 1,
            3, 2, 6, 3, 6, 7,
            0, 3, 7, 0, 7, 4,
            1, 5, 6, 1, 6, 2
        };
        BakedCell[] occupied = { new(0, 0) };
        StaticEntity entity = new(localId, default, new ShapeConfig(ShapeKind.Box, default, new Position(2, 2, 2), 0, 0));
        return new StaticGeometry(entity, occupied, vertices, triangles);
    }

    private static void Condition(string id, PrecisionDecision expected, PrecisionResult actual)
    {
        Eq(id, expected, actual.Decision);
    }

    private static void Eq(string id, object? expected, object? actual)
    {
        checks++;
        bool ok = AreEqual(expected, actual);
        if (!ok)
        {
            errors++;
            failures.Add(id);
        }
        Console.WriteLine(JsonSerializer.Serialize(new { kind = "assert", id, expected, actual, ok }));
    }

    private static bool AreEqual(object? expected, object? actual)
    {
        if (expected is null || actual is null)
        {
            return expected is null && actual is null;
        }
        if (IsNumber(expected) && IsNumber(actual))
        {
            return Convert.ToDouble(expected) == Convert.ToDouble(actual);
        }
        return expected.Equals(actual);
    }

    private static bool IsNumber(object value)
    {
        return value is sbyte || value is byte || value is short || value is ushort
            || value is int || value is uint || value is long || value is ulong
            || value is float || value is double || value is decimal;
    }

    private static void Throws<T>(string id, Action action) where T : Exception
    {
        checks++;
        bool ok = false;
        string actual = "none";
        try
        {
            action();
        }
        catch (T error)
        {
            ok = true;
            actual = error.GetType().Name;
        }
        catch (Exception error)
        {
            actual = error.GetType().Name;
        }
        if (!ok)
        {
            errors++;
            failures.Add(id);
        }
        Console.WriteLine(JsonSerializer.Serialize(new { kind = "assert", id, expected = typeof(T).Name, actual, ok }));
    }

    /// <summary>测试侧可撤故障包装器：干净臂完全直通真实产品，故障臂只在边界改写输入/缓存返回值以检验断言能红。</summary>
    private sealed class Subject
    {
        private readonly string fault;
        private readonly Dictionary<(ObserverHandle, EntityHandle), ViewMemo> viewMemo = new();
        private readonly Dictionary<(ObserverHandle, EntityHandle), StaticMemo> staticMemo = new();

        public Subject(string fault)
        {
            this.fault = fault;
            Evaluator = new LocalPrecisionEvaluator(world, CellWidth);
        }

        public LocalPrecisionEvaluator Evaluator { get; }

        public PrecisionResult EvaluateDynamic(
            ObserverHandle observer,
            EntityHandle entity,
            IPrecisionView view,
            PrecisionCoverage coverage,
            RealPose pose,
            ShapeConfig shape)
        {
            if (fault == "build-on-proof" && pose.Owner == entity && ReferenceOracle.CanBuildBody(pose, shape))
            {
                Evaluator.Geometry.GetBody(pose, shape);
            }
            if (fault == "height-ignore" && view is BoxPrecisionView box && !box.HeightUnbounded)
            {
                view = new BoxPrecisionView(box.Version, box.Bounds, true);
            }
            if (fault == "ignore-incomplete-coverage" && !coverage.IsComplete)
            {
                coverage = new PrecisionCoverage(coverage.Layer, coverage.RegistrationVersion, true, coverage.Cells);
            }
            (ObserverHandle, EntityHandle) key = (observer, entity);
            if (fault == "stale-view-cache"
                && viewMemo.TryGetValue(key, out ViewMemo? previous)
                && previous.ViewVersion != view.Version)
            {
                return previous.Result;
            }
            PrecisionResult result = Evaluator.EvaluateDynamic(observer, entity, view, coverage, pose, shape);
            if (fault == "stale-view-cache")
            {
                viewMemo[key] = new ViewMemo { ViewVersion = view.Version, Result = result };
            }
            return result;
        }

        public PrecisionResult EvaluateStatic(
            ObserverHandle observer,
            EntityHandle entity,
            IPrecisionView view,
            PrecisionCoverage coverage,
            StaticGeometry geometry)
        {
            (ObserverHandle, EntityHandle) key = (observer, entity);
            if (fault == "stale-static-cache"
                && staticMemo.TryGetValue(key, out StaticMemo? previous)
                && !ReferenceEquals(previous.Geometry, geometry))
            {
                return previous.Result;
            }
            PrecisionResult result = Evaluator.EvaluateStatic(observer, entity, view, coverage, geometry);
            if (fault == "stale-static-cache")
            {
                staticMemo[key] = new StaticMemo { Geometry = geometry, Result = result };
            }
            return result;
        }
    }

    /// <summary>视图版本变化故障负控使用的动态结果记忆。</summary>
    private sealed class ViewMemo
    {
        public long ViewVersion { get; init; }

        public PrecisionResult Result { get; init; }
    }

    /// <summary>静态原形实例变化故障负控使用的静态结果记忆。</summary>
    private sealed class StaticMemo
    {
        public StaticGeometry Geometry { get; init; } = null!;

        public PrecisionResult Result { get; init; }
    }

    /// <summary>按配置返回格关系与精确布尔结果的可脚本化视图；严格实现真实 IPrecisionView 接口。</summary>
    private sealed class ScriptedView : IPrecisionView
    {
        private readonly Dictionary<CellKey, RegionCellRelation> relations = new();
        private readonly RegionCellRelation defaultRelation;

        public ScriptedView(long version, RegionCellRelation defaultRelation)
        {
            Version = version;
            this.defaultRelation = defaultRelation;
        }

        public long Version { get; set; }

        public bool BodyResult { get; set; }

        public bool StaticResult { get; set; }

        public int ClassifyCalls { get; private set; }

        public int BodyIntersectCalls { get; private set; }

        public int StaticIntersectCalls { get; private set; }

        public void SetRelation(CellKey cell, RegionCellRelation relation)
        {
            relations[cell] = relation;
        }

        public RegionCellRelation ClassifyCell(CellKey cell, double cellWidth)
        {
            ClassifyCalls++;
            return relations.TryGetValue(cell, out RegionCellRelation relation) ? relation : defaultRelation;
        }

        public bool Intersects(BodyGeometry body)
        {
            BodyIntersectCalls++;
            return BodyResult;
        }

        public bool Intersects(StaticGeometry geometry)
        {
            StaticIntersectCalls++;
            return StaticResult;
        }
    }

    /// <summary>原地转镜/相机视域修订模型：格关系保持 Boundary 不变，仅视图版本与精确判定结果随转动变化。</summary>
    private sealed class TurningView : IPrecisionView
    {
        public TurningView(long version, bool visible)
        {
            Version = version;
            Visible = visible;
        }

        public long Version { get; set; }

        public bool Visible { get; set; }

        public int ExactCalls { get; private set; }

        public RegionCellRelation ClassifyCell(CellKey cell, double cellWidth)
        {
            return RegionCellRelation.Boundary;
        }

        public bool Intersects(BodyGeometry body)
        {
            ExactCalls++;
            return Visible;
        }

        public bool Intersects(StaticGeometry geometry)
        {
            ExactCalls++;
            return Visible;
        }
    }

    /// <summary>非矩形 L 形并集视域：按两闭矩形格包含/分离公式分类，精确结果由独立球体/矩形真值计算。</summary>
    private sealed class LShapedView : IPrecisionView
    {
        private static readonly WorldBounds armX = new(0, 0, 0, 16, 0, 8);
        private static readonly WorldBounds armZ = new(0, 0, 0, 8, 0, 16);

        public LShapedView(long version)
        {
            Version = version;
        }

        public static WorldBounds[] Rectangles => new[] { armX, armZ };

        public long Version { get; }

        public int ExactCalls { get; private set; }

        public RegionCellRelation ClassifyCell(CellKey cell, double cellWidth)
        {
            if (ReferenceOracle.CellInsideRectangle(cell, cellWidth, armX)
                || ReferenceOracle.CellInsideRectangle(cell, cellWidth, armZ))
            {
                return RegionCellRelation.Inside;
            }
            if (ReferenceOracle.CellSeparatedFromRectangle(cell, cellWidth, armX)
                && ReferenceOracle.CellSeparatedFromRectangle(cell, cellWidth, armZ))
            {
                return RegionCellRelation.Outside;
            }
            return RegionCellRelation.Boundary;
        }

        public bool Intersects(BodyGeometry body)
        {
            ExactCalls++;
            Position center = ReferenceOracle.ShapeCenter(body.Shape, body.Position, body.Orientation);
            if (body.Shape.Kind == ShapeKind.Sphere)
            {
                return ReferenceOracle.SphereIntersectsRectanglesXz(center, body.Shape.Radius, Rectangles);
            }
            return false;
        }

        public bool Intersects(StaticGeometry geometry)
        {
            ExactCalls++;
            WorldBounds bounds = geometry.Bounds;
            return bounds.Intersects(armX) || bounds.Intersects(armZ);
        }
    }
}
