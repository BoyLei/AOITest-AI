using System;
using System.Collections.Generic;
using WorldSpatial.V1.Contracts;
using WorldSpatial.V1.Geometry;
using WorldSpatial.V1.Integration.Deadline;
using WorldSpatial.V1.Integration.PublicFacade;
using WorldSpatial.V1.Ports;
using WorldSpatial.V1.Precision;

namespace Independent.A21.Observer;

/// <summary>O03 精粗分离与 A16 层标签/回退的公开入口补充场景。</summary>
internal static partial class CustomTests
{
    private static void PrecisionSeparation()
    {
        using PublicAoiWorld world = CreateWorld(73);
        Dictionary<ObserverHandle, string> obsNames = new();
        Dictionary<EntityHandle, string> entNames = new();
        CustomRecorder recorder = new(obsNames, entNames);
        world.Changed += recorder.OnBatch;
        ObserverHandle observer = world.RegisterObserver(new ViewSpec(Oracle.ViewRectCell(1, 1), Oracle.ViewRectCell(2, 1)));
        obsNames[observer] = "obsC";
        EntityHandle entity = world.Create(901, new Position(12, 0, 12), Box(1, 1, 1));
        entNames[entity] = "target";
        Check.True(entity != default, "O03.create");
        Check.Equal(world.Tick(0), TickStatus.Published, "publish.0");
        Check.Equal(world.GetState(observer, entity), Zone.Visible, "O03.coarse.before");
        ExpectCells(world, entity, "O03.coarse.cells", (1, 1));
        Check.True(world.TryBuildPrecisionCoverage(entity, true, out PrecisionCoverage coverage), "O03.coverage.built");
        Check.Equal(coverage.Layer, IndexLayer.Coarse, "O03.coverage.layerCoarse");
        Check.Equal(coverage.IsComplete, true, "O03.coverage.complete");
        Check.Equal(coverage.RegistrationVersion, world.PublishedVersion, "O03.coverage.version");
        HashSet<CellKey> coverageCells = new();
        foreach (CellKey cell in coverage.Cells)
        {
            coverageCells.Add(cell);
            Check.Equal(cell.Layer, IndexLayer.Coarse, "O03.coverage.cellLayer");
        }
        Check.True(coverageCells.SetEquals(new[] { new CellKey(IndexLayer.Coarse, 1, 1) }), "O03.coverage cells");
        long dirtyBefore = world.PrecisionBodyDirtyWriteCount;
        BoxPrecisionView inside = new BoxPrecisionView(1, new WorldBounds(8, 0, 8, 16, 8, 16), true);
        Check.True(world.TryEvaluatePrecision(observer, entity, inside, true, out PrecisionResult insideResult), "O03.inside.built");
        Check.True(insideResult.IsVisible && insideResult.Decision == PrecisionDecision.FullInsideProof && !insideResult.BodyBuilt && !insideResult.FromCache, "O03.inside.result");
        Check.True(world.TryEvaluatePrecision(observer, entity, inside, true, out PrecisionResult cacheResult), "O03.cache.built");
        Check.True(cacheResult.IsVisible && cacheResult.Decision == PrecisionDecision.FullInsideProof && cacheResult.FromCache && !cacheResult.BodyBuilt, "O03.cache.reuse");
        Check.True(world.TryBuildPrecisionCoverage(entity, false, out PrecisionCoverage partialCoverage), "O03.partialCoverage.built");
        Check.True(!partialCoverage.IsComplete && partialCoverage.Layer == IndexLayer.Coarse, "O03.partialCoverage.marked");
        Check.True(world.TryEvaluatePrecision(observer, entity, inside, false, out PrecisionResult exactResult), "O03.exact.built");
        Check.True(exactResult.IsVisible && exactResult.Decision == PrecisionDecision.ExactGeometry && exactResult.BodyBuilt && !exactResult.FromCache, "O03.exact.fallback");
        BoxPrecisionView outside = new BoxPrecisionView(2, new WorldBounds(100, 0, 100, 108, 8, 108), true);
        Check.True(world.TryEvaluatePrecision(observer, entity, outside, true, out PrecisionResult outsideResult), "O03.outside.built");
        Check.True(!outsideResult.IsVisible && outsideResult.Decision == PrecisionDecision.FullOutsideProof && !outsideResult.BodyBuilt, "O03.outside.proof");
        BoxPrecisionView boundary = new BoxPrecisionView(3, new WorldBounds(8, 0, 8, 12.2, 8, 16), false);
        Check.True(world.TryEvaluatePrecision(observer, entity, boundary, true, out PrecisionResult boundaryResult), "O03.boundary.built");
        Check.True(boundaryResult.IsVisible && boundaryResult.Decision == PrecisionDecision.ExactGeometry, "O03.boundary.exact");
        Check.Equal(world.GetState(observer, entity), Zone.Visible, "O03.coarse.after");
        Check.True(world.TryGetObserverZone(observer, entity, out Zone zone) && zone == Zone.Visible, "O03.coarse.observerZone");
        ExpectCells(world, entity, "O03.coarse.afterCells", (1, 1));
        Check.True(ReadCell(world, new CellKey(IndexLayer.Coarse, 1, 1), "O03.coarse.bucket").Contains(entity), "O03.coarse.bucketMember");
        Check.Equal(world.PrecisionBodyDirtyWriteCount, dirtyBefore, "O03.noBodyDirtyWrite");
        Check.Equal(world.GetState(observer, entity), Zone.Visible, "O03.coarseUnchangedAfterPrecision");
    }
}
