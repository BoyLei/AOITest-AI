using System;
using WorldSpatial.V1.Contracts;
using WorldSpatial.V1.Deadline;
using WorldSpatial.V1.Integration.Deadline;
using WorldSpatial.V1.Integration.PublicFacade;
using WorldSpatial.V1.Membership.LayerRouter;
using WorldSpatial.V1.Ports;

namespace A21GeometryIndependent;

/// <summary>通过公开 PublicAoiWorld/IAoiWorld 入口补充验证闭区间跨格线端点与负坐标 Coarse 映射（固定 campaign 无零余量端点）。</summary>
internal static class SupplementalBoundary
{
    public static void Run(DeadlineProviderKind provider)
    {
        DeadlineHostOptions options = new DeadlineHostOptions
        {
            Capacity = 16,
            CellWidth = 8.0,
            SafetyMargin = 0,
            TicksPerSecond = 1000,
            PredictionLimitTicks = 200,
            FishSpokes = 256,
            FineCellLimit = 1,
            CoarseCellLimit = 1,
            CoarseRatio = 2,
            StartTick = 0,
            VisibleTicks = 200,
            PreloadTicks = 300,
            ExternalTicks = 500,
            Layer = IndexLayer.Coarse
        };
        using PublicAoiWorld world = new PublicAoiWorld(new WorldSession(941, 1), provider, options);
        EntityHandle positive = world.Create(991, new Position(7.5, 0, 4), new ShapeConfig(ShapeKind.Box, default, new Position(1, 1, 1), 0, 0));
        Check.Ok(positive != default, "supp.positive.created");
        Check.Ok(!world.TryGetPublishedEntity(positive, out _), "supp.positive.notPublishedBeforeTick");
        Check.Ok(world.Tick(0) == TickStatus.Published, "supp.positive.publishedAtFreshTick");
        HostEntitySnapshot positiveSnap;
        Check.Ok(world.TryGetPublishedEntity(positive, out positiveSnap), "supp.positive.snapshot");
        Check.Ok(HasCell(positiveSnap.RegisteredCells, 0, 0) && HasCell(positiveSnap.RegisteredCells, 1, 0), "supp.closedEndpoint.positiveIncludesBothEnds");
        DynamicRoute positiveRoute;
        Check.Ok(world.TryGetDynamicRoute(positive, out positiveRoute) && positiveRoute == DynamicRoute.Coarse, "supp.positive.routeCoarse");
        EntityHandle[] buffer = new EntityHandle[8];
        Check.Ok(world.ReadPublishedCell(new CellKey(IndexLayer.Coarse, 0, 0), buffer).Written == 1 && buffer[0] == positive, "supp.positive.publishedCell0");
        Check.Ok(world.ReadPublishedCell(new CellKey(IndexLayer.Coarse, 1, 0), buffer).Written == 1 && buffer[0] == positive, "supp.positive.publishedCell1");

        EntityHandle negative = world.Create(992, new Position(-8.5, 0, 4), new ShapeConfig(ShapeKind.Box, default, new Position(1, 1, 1), 0, 0));
        Check.Ok(negative != default, "supp.negative.created");
        Check.Ok(!world.TryGetPublishedEntity(negative, out _), "supp.negative.notPublishedBeforeTick");
        Check.Ok(world.Tick(1) == TickStatus.Published, "supp.negative.publishedAtFreshTick");
        HostEntitySnapshot negativeSnap;
        Check.Ok(world.TryGetPublishedEntity(negative, out negativeSnap), "supp.negative.snapshot");
        Check.Ok(HasCell(negativeSnap.RegisteredCells, -2, 0) && HasCell(negativeSnap.RegisteredCells, -1, 0), "supp.negative.negativeEndpointIncludesBothEnds");
        DynamicRoute negativeRoute;
        Check.Ok(world.TryGetDynamicRoute(negative, out negativeRoute) && negativeRoute == DynamicRoute.Coarse, "supp.negative.routeCoarse");
        Check.Ok(world.ReadPublishedCell(new CellKey(IndexLayer.Coarse, -2, 0), buffer).Written == 1 && buffer[0] == negative, "supp.negative.publishedCellMinus2");
        Check.Ok(world.ReadPublishedCell(new CellKey(IndexLayer.Coarse, -1, 0), buffer).Written == 1 && buffer[0] == negative, "supp.negative.publishedCellMinus1");
        Check.Ok(world.ReadPublishedCell(new CellKey(IndexLayer.Coarse, 0, 0), buffer).Written == 1 && buffer[0] == positive, "supp.positive.bucketUnaffectedByNegative");
    }

    private static bool HasCell(CellKey[] cells, int x, int z)
    {
        for (int i = 0; i < cells.Length; i++)
        {
            if (cells[i].Layer == IndexLayer.Coarse && cells[i].X == x && cells[i].Z == z)
            {
                return true;
            }
        }
        return false;
    }
}
