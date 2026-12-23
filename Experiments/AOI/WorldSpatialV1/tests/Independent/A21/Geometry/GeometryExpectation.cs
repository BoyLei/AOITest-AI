using System.Collections.Generic;
using WorldSpatial.V1.Contracts;

namespace A21GeometryIndependent;

/// <summary>geometry 固定 campaign 的独立期望状态机构建：按输入脚本顺序推导 F01–F06 与 A07/A16 几何读出台账。</summary>
internal static class GeometryExpectation
{
    public static CampaignEngine Build()
    {
        List<GridCell> queries = new List<GridCell>
        {
            new GridCell(0, 0), new GridCell(1, 1), new GridCell(2, 2), new GridCell(0, 1), new GridCell(2, 1),
            new GridCell(1, 0), new GridCell(1, 2), new GridCell(3, 0), new GridCell(4, 0), new GridCell(3, 1),
            new GridCell(4, 1), new GridCell(-2, -1), new GridCell(5, 1), new GridCell(7, 5), new GridCell(1, 5)
        };
        List<(long Scene, long Local)> identities = new List<(long Scene, long Local)>
        {
            (1, 1), (1, 2), (1, 3), (1, 4), (2, 1), (2, 10), (3, 1)
        };
        CampaignEngine engine = new CampaignEngine(queries, identities);

        engine.BeginFrame(0, "geometry-initial");
        engine.ImportStatic("scene-core");
        engine.ImportStatic("scene-dup");
        engine.ImportStatic("scene-extra");
        engine.RegisterObserver("west", new GridCell(-2, 0), new GridCell(-2, 1));
        engine.RegisterObserver("east", new GridCell(3, 0), new GridCell(4, 1));
        engine.Create("fine", new Position(4, 0, 4), Box(1, 1, 1));
        engine.Create("multi", new Position(20, 0, 4), Box(1, 1, 1));
        engine.Create("ball", new Position(4, 0, 20), Sphere(2));
        engine.Create("big", new Position(12, 0, 12), Box(16, 6, 16));
        engine.Create("lbox", new Position(28, 0, 4), Box(8, 4, 16));
        engine.Create("neg", new Position(-8, 0, -4), Box(14, 4, 6));
        engine.Create("kid", new Position(36, 0, 20), Box(3, 3, 3));
        engine.SetProbes(
            Probe("west", "fine", 1, 0, 0, 0, 8, 8, 8, true, true),
            Probe("west", "fine", 2, 16, 0, 16, 24, 8, 24, true, true),
            Probe("west", "fine", 3, 4, -1, 3, 10, 2, 5, false, true),
            Probe("west", "fine", 4, 4, -1, 3, 10, 2, 5, false, false),
            Probe("west", "big", 5, -100, -100, -100, 100, 100, 100, true, true));
        engine.EndFrame();

        engine.BeginFrame(100, "geometry-coverage");
        engine.UpdateLayerCoverage("multi", Cells((0, 0), (1, 0), (0, 1), (1, 1)));
        engine.UpdateLayerCoverage("ball", Cells((0, 0), (1, 0)));
        engine.UpdateLayerCoverage("big", Cells((-2, 0), (0, 0)));
        engine.UpdateLayerCoverage("lbox", Cells((0, 0), (2, 0)));
        engine.SetProbes(
            Probe("west", "big", 6, -100, -100, -100, 100, 100, 100, true, true),
            Probe("east", "big", 7, -100, -100, -100, 100, 100, 100, true, true));
        engine.EndFrame();

        engine.BeginFrame(150, "geometry-large-west");
        engine.EndFrame();

        engine.BeginFrame(200, "geometry-large-move");
        engine.UpdateLayerCoverage("big", Cells((1, 0), (3, 0)));
        engine.EndFrame();

        engine.BeginFrame(300, "geometry-batch");
        engine.StageLayerCoverage("big", Cells((-2, 0), (0, 0)));
        engine.StageObserverUpdate("east", new GridCell(-2, 0), new GridCell(4, 1));
        engine.CommitPending();
        engine.EndFrame();

        engine.BeginFrame(340, "geometry-roundtrip");
        engine.StageLayerCoverage("multi", Cells((10, 0), (10, 1)));
        engine.StageLayerCoverage("multi", Cells((0, 0), (1, 0), (0, 1), (1, 1)));
        engine.CommitPending();
        engine.EndFrame();

        engine.BeginFrame(400, "geometry-abort");
        engine.StageLayerCoverage("big", Cells((1, 0), (3, 0)));
        engine.StageRemove("kid");
        engine.AbortPending();
        engine.EndFrame();

        engine.BeginFrame(450, "geometry-remove-rebirth");
        engine.Remove("kid");
        engine.UpdateLayerCoverage("kid", Cells((0, 0)));
        engine.Create("reborn", new Position(36, 0, 20), Box(3, 3, 3));
        engine.UpdateLayerCoverage("reborn", Cells((0, 0)));
        engine.EndFrame();

        engine.BeginFrame(500, "geometry-unload");
        engine.UnloadStatic(2);
        engine.EndFrame();
        return engine;
    }

    private static ShapeConfig Box(double x, double y, double z)
    {
        return new ShapeConfig(ShapeKind.Box, default, new Position(x, y, z), 0, 0);
    }

    private static ShapeConfig Sphere(double radius)
    {
        return new ShapeConfig(ShapeKind.Sphere, default, default, radius, 0);
    }

    private static GridCell[] Cells(params (int X, int Z)[] cells)
    {
        GridCell[] result = new GridCell[cells.Length];
        for (int i = 0; i < cells.Length; i++)
        {
            result[i] = new GridCell(cells[i].X, cells[i].Z);
        }
        return result;
    }

    private static ProbeDef Probe(string observer, string entity, long version, double minX, double minY, double minZ, double maxX, double maxY, double maxZ, bool unbounded, bool proved)
    {
        return new ProbeDef(observer, entity, version, minX, minY, minZ, maxX, maxY, maxZ, unbounded, proved);
    }
}
