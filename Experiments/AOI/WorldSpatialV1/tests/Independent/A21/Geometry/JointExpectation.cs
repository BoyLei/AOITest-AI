using System;
using System.Collections.Generic;
using WorldSpatial.V1.Contracts;

namespace A21GeometryIndependent;

/// <summary>joint 固定 campaign 的独立几何期望状态机构建：双相机、静态、Large、跨层跨格、旧代、Abort、批量、卸载与回退。</summary>
internal static class JointExpectation
{
    public static CampaignEngine Build()
    {
        List<GridCell> queries = new List<GridCell>
        {
            new GridCell(1, 1), new GridCell(0, 0), new GridCell(2, 2), new GridCell(1, 0),
            new GridCell(5, 1), new GridCell(3, 0), new GridCell(3, 1), new GridCell(4, 1)
        };
        List<(long Scene, long Local)> identities = new List<(long Scene, long Local)>
        {
            (1, 1), (1, 3), (2, 1)
        };
        CampaignEngine engine = new CampaignEngine(queries, identities);

        engine.BeginFrame(0, "joint-initial");
        engine.ImportStatic("scene-core");
        engine.ImportStatic("scene-dup");
        engine.RegisterObserver("camA", new GridCell(0, 0), new GridCell(2, 0));
        engine.RegisterObserver("camB", new GridCell(1, 0), new GridCell(3, 0));
        engine.RegisterObserver("camC", new GridCell(1, 1), new GridCell(2, 1));
        engine.Create("actor", new Position(4, 0, 4), Box(1, 1, 1));
        engine.Create("large", new Position(20, 0, 4), Box(1, 1, 1));
        engine.Create("rotator", new Position(12, 0, 4), Box(1, 1, 1));
        engine.Create("guest", new Position(12, 0, 12), Box(1, 1, 1));
        engine.Create("abort", new Position(28, 0, 4), Box(1, 1, 1));
        engine.SetMotion("actor");
        engine.SetMotion("rotator");
        engine.UpdateLayerCoverage("large", Cells((-2, 0), (0, 0)));
        engine.SetProbes(
            Probe("camA", "actor", 1, 0, 0, 0, 8, 8, 8, true, true),
            Probe("camC", "guest", 2, 8, 0, 8, 16, 8, 16, true, true),
            Probe("camA", "large", 3, -100, -100, -100, 100, 100, 100, true, true),
            Probe("camB", "actor", 4, -100, -100, -100, 100, 100, 100, true, false));
        engine.EndFrame();

        for (long tick = 20; tick <= 340; tick += 20)
        {
            string kind = KindFor(tick);
            engine.BeginFrame(tick, kind);
            if (tick == 220)
            {
                engine.StageSetPosition("abort", new Position(20, 0, 4));
                engine.AbortPending();
            }
            if (tick == 320)
            {
                engine.FallbackToReference();
            }
            if (tick == 200)
            {
                // actor：t=0 签发的第一段保证运动在 t=200 到期，中间未换计划。
                engine.ExpectDue();
            }
            if (tick <= 180)
            {
                engine.SetPosition("actor", new Position(4.0 + tick / 1000.0, 0, 4));
            }
            if (tick == 220)
            {
                engine.SetPosition("actor", new Position(4.22, 0, 4));
            }
            if (tick == 240)
            {
                engine.SetMotion("actor");
                engine.SetPosition("abort", new Position(20, 0, 4));
            }
            if (tick >= 260 && tick <= 320)
            {
                double ax = 4.22 + 2.0 * (tick - 240) / 1000.0;
                engine.SetPosition("actor", new Position(ax, 0, 4));
            }
            if (tick == 100)
            {
                engine.UpdateLayerCoverage("large", Cells((1, 0), (3, 0)));
            }
            if (tick == 120)
            {
                engine.SetOrientation("rotator", new Rotation(0, Math.Sqrt(0.5), 0, Math.Sqrt(0.5)));
            }
            if (tick == 160)
            {
                engine.SetShape("rotator", Box(3, 3, 3));
                engine.SetProbes(
                    Probe("camB", "rotator", 6, 8, 0, 0, 16, 8, 8, true, true),
                    Probe("camB", "rotator", 7, 8, 0, 0, 16, 8, 8, true, false));
            }
            if (tick == 260)
            {
                engine.StageSetPosition("abort", new Position(12, 0, 12));
                engine.StageObserverUpdate("camA", new GridCell(0, 0), new GridCell(0, 1));
                engine.CommitPending();
            }
            if (tick == 280)
            {
                engine.Remove("large");
                engine.UpdateLayerCoverage("large", Cells((0, 0)));
                engine.Create("rebornLarge", new Position(4, 0, 4), Box(1, 1, 1));
                engine.SetProbes(
                    Probe("camA", "rebornLarge", 8, 0, 0, 0, 8, 8, 8, true, true),
                    Probe("camA", "large", 9, 0, 0, 0, 8, 8, 8, true, true));
            }
            if (tick == 300)
            {
                engine.UnloadStatic(2);
            }
            if (tick == 340)
            {
                engine.SetProbes(Probe("camA", "actor", 5, 0, 0, 0, 8, 8, 8, true, true));
            }
            engine.EndFrame();
        }
        return engine;
    }

    private static string KindFor(long tick)
    {
        switch (tick)
        {
            case 100:
                return "large-move";
            case 120:
                return "turn";
            case 160:
                return "shape-change";
            case 200:
                return "due-actor";
            case 220:
                return "sample-after-due-abort";
            case 240:
                return "replan-apply-aborted";
            case 260:
                return "batch";
            case 280:
                return "large-death-rebirth";
            case 300:
                return "static-unload";
            case 320:
                return "fallback-reference";
            case 340:
                return "joint-final";
            default:
                return "sample";
        }
    }

    private static ShapeConfig Box(double x, double y, double z)
    {
        return new ShapeConfig(ShapeKind.Box, default, new Position(x, y, z), 0, 0);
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
