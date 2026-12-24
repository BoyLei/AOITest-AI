using System;
using System.Collections.Generic;
using WorldSpatial.V1.Contracts;
using WorldSpatial.V1.Geometry;
using WorldSpatial.V1.Integration.Deadline;
using WorldSpatial.V1.Ports;

namespace WorldSpatial.V1.Integration.World;

/// <summary>联合 campaign 定义：同真实时间线上的双相机、静转动、跨多格、Large 迁移、形状朝向、Abort、旧代、静态卸载与参考回退。</summary>
internal static class WorldJointCampaign
{
    public static WorldCampaignSpec Build()
    {
        List<CellKey> probeCells = new();
        int[][] cells =
        {
            new[] { -2, 0 }, new[] { -1, 0 }, new[] { 0, 0 }, new[] { 1, 0 }, new[] { 2, 0 }, new[] { 3, 0 },
            new[] { 0, 1 }, new[] { 1, 1 }, new[] { 2, 1 }, new[] { 0, 2 }, new[] { 1, 2 }, new[] { 3, 1 }, new[] { 5, 1 }
        };
        for (int i = 0; i < cells.Length; i++)
        {
            probeCells.Add(new CellKey(IndexLayer.Coarse, cells[i][0], cells[i][1]));
        }

        int[][] staticCells =
        {
            new[] { 1, 1 }, new[] { 0, 0 }, new[] { 2, 2 }, new[] { 1, 0 }, new[] { 5, 1 }, new[] { 3, 0 }, new[] { 3, 1 }, new[] { 4, 1 }
        };
        List<BakedCell> staticProbes = new();
        for (int i = 0; i < staticCells.Length; i++)
        {
            staticProbes.Add(new BakedCell(staticCells[i][0], staticCells[i][1]));
        }

        List<(long, long)> identityProbes = new() { (1, 1), (1, 3), (2, 1) };
        List<WorldFrame> frames = new();

        WorldFrame initial = Frame(0, "joint-initial", "static+dynamic, two cameras, Large west, motion plans, real A09/A10/A12");
        initial.BucketProbes = probeCells;
        initial.StaticProbes = staticProbes;
        initial.PrecisionProbes = new List<WorldPrecisionProbe>
        {
            Probe("camA", "actor", 1, Bounds(0, 0, 0, 8, 8, 8), true),
            Probe("camC", "guest", 2, Bounds(8, 0, 8, 16, 8, 16), true),
            Probe("camA", "large", 3, Bounds(-100, -100, -100, 100, 100, 100), true),
            Probe("camB", "actor", 4, Bounds(-100, -100, -100, 100, 100, 100), true, false)
        };
        initial.Operations.AddRange(new[]
        {
            WorldOperation.ImportStatic("scene-core"),
            WorldOperation.ImportStatic("scene-dup"),
            WorldOperation.RegisterObserver("camA", View(0, 0, 2, 0)),
            WorldOperation.RegisterObserver("camB", View(1, 0, 3, 0)),
            WorldOperation.RegisterObserver("camC", View(1, 1, 2, 1)),
            WorldOperation.Create("actor", 501, new Position(4, 0, 4), Box(1, 1, 1)),
            WorldOperation.Create("large", 502, new Position(20, 0, 4), Box(1, 1, 1)),
            WorldOperation.Create("rotator", 504, new Position(12, 0, 4), Box(1, 1, 1)),
            WorldOperation.Create("guest", 505, new Position(12, 0, 12), Box(1, 1, 1)),
            WorldOperation.Create("abort", 506, new Position(28, 0, 4), Box(1, 1, 1)),
            WorldOperation.SetMotion("actor", Plan(1, 0, 0, 1000, 1)),
            WorldOperation.SetMotion("rotator", Plan(1, 0, 0, 1000, 1)),
            WorldOperation.UpdateLayerCoverage("large", BC(-2, 0), BC(0, 0))
        });
        frames.Add(initial);
        for (long tick = 20; tick <= 340; tick += 20)
        {
            string kind = "sample";
            string note = "";
            if (tick == 100)
            {
                kind = "large-move";
                note = "Large west->east while cameras stationary; assembly publishes net";
            }
            else if (tick == 120)
            {
                kind = "turn";
                note = "orientation change revokes certificate and plan conservatively";
            }
            else if (tick == 160)
            {
                kind = "shape-change";
                note = "shape change revokes proof and raises ShapeVersion";
            }
            else if (tick == 200)
            {
                kind = "due-actor";
                note = "actor world-limit due rechecks and reissues";
            }
            else if (tick == 220)
            {
                kind = "sample-after-due-abort";
                note = "post-due sample rechecks conservatively; aborted staged move leaks nothing";
            }
            else if (tick == 240)
            {
                kind = "replan-apply-aborted";
                note = "actor plan rev2; aborted move replayed and publishes";
            }
            else if (tick == 260)
            {
                kind = "batch";
                note = "staged move and camera view in one version with final net";
            }
            else if (tick == 280)
            {
                kind = "large-death-rebirth";
                note = "remove Large then reborn same business id new generation; old handle rejected";
            }
            else if (tick == 300)
            {
                kind = "static-unload";
                note = "unload scene-dup only";
            }
            else if (tick == 320)
            {
                kind = "fallback-reference";
                note = "explicit Reference fallback preserves due bounds";
            }
            else if (tick == 340)
            {
                kind = "joint-final";
                note = "final probes";
            }

            WorldFrame frame = Frame(tick, kind, note);
            frame.BucketProbes = probeCells;
            frame.StaticProbes = staticProbes;
            if (tick == 340)
            {
                frame.PrecisionProbes = new List<WorldPrecisionProbe>
                {
                    Probe("camA", "actor", 5, Bounds(0, 0, 0, 8, 8, 8), true)
                };
            }

            if (tick == 220)
            {
                frame.Operations.Add(WorldOperation.StageSetPosition("abort", new Position(20, 0, 4)));
                frame.Operations.Add(WorldOperation.AbortPending());
            }

            if (tick == 320)
            {
                frame.Operations.Add(WorldOperation.FallbackToReference());
            }

            if (tick <= 180)
            {
                frame.Operations.Add(WorldOperation.SetPosition("actor", new Position(4.0 + tick / 1000.0, 0, 4)));
            }

            if (tick == 220)
            {
                frame.Operations.Add(WorldOperation.SetPosition("actor", new Position(4.22, 0, 4)));
            }

            if (tick == 240)
            {
                frame.Operations.Add(WorldOperation.SetMotion("actor", Plan(2, 0, 0, 1000, 2)));
                frame.Operations.Add(WorldOperation.SetPosition("abort", new Position(20, 0, 4)));
            }

            if (tick >= 260 && tick <= 320)
            {
                double ax = 4.22 + 2.0 * (tick - 240) / 1000.0;
                frame.Operations.Add(WorldOperation.SetPosition("actor", new Position(ax, 0, 4)));
            }
            if (tick == 100)
            {
                frame.Operations.Add(WorldOperation.UpdateLayerCoverage("large", BC(1, 0), BC(3, 0)));
            }

            if (tick == 120)
            {
                frame.Operations.Add(WorldOperation.SetOrientation("rotator", new Rotation(0, Math.Sqrt(0.5), 0, Math.Sqrt(0.5))));
            }

            if (tick == 160)
            {
                frame.Operations.Add(WorldOperation.SetShape("rotator", Box(3, 3, 3)));
                frame.PrecisionProbes = new List<WorldPrecisionProbe>
                {
                    Probe("camB", "rotator", 6, Bounds(8, 0, 0, 16, 8, 8), true),
                    Probe("camB", "rotator", 7, Bounds(8, 0, 0, 16, 8, 8), true, false)
                };
            }

            if (tick == 260)
            {
                frame.Operations.Add(WorldOperation.StageSetPosition("abort", new Position(12, 0, 12)));
                frame.Operations.Add(WorldOperation.StageObserverUpdate("camA", View(0, 0, 0, 1)));
                frame.Operations.Add(WorldOperation.CommitPending());
            }

            if (tick == 280)
            {
                frame.Operations.Add(WorldOperation.Remove("large"));
                frame.Operations.Add(WorldOperation.UpdateLayerCoverage("large", BC(0, 0)));
                frame.Operations.Add(WorldOperation.Create("rebornLarge", 502, new Position(4, 0, 4), Box(1, 1, 1)));
                frame.PrecisionProbes = new List<WorldPrecisionProbe>
                {
                    Probe("camA", "rebornLarge", 8, Bounds(0, 0, 0, 8, 8, 8), true),
                    Probe("camA", "large", 9, Bounds(0, 0, 0, 8, 8, 8), true)
                };
            }

            if (tick == 300)
            {
                frame.Operations.Add(WorldOperation.UnloadStatic(2));
            }

            frames.Add(frame);
        }

        return new WorldCampaignSpec
        {
            Id = "joint",
            Version = "1",
            Description = "joint full timeline: static+dynamic, entity+camera same frame, Large move, turn/shape/due/post-due recheck, abort/batch, old-generation rebirth, static unload, fallback",
            Owner = new WorldSession(24, 1),
            Options = Options(),
            StaticMaxBucketCells = 32,
            PackageIds = new List<string> { "scene-core", "scene-dup" },
            StaticIdentityProbes = identityProbes,
            StaticQueryProbes = staticProbes,
            ProbeCells = probeCells,
            Frames = frames
        };
    }

    private static DeadlineHostOptions Options()
    {
        return new DeadlineHostOptions
        {
            Capacity = 64,
            CellWidth = 8.0,
            SafetyMargin = 0.25,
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
    }

    private static ShapeConfig Box(double x, double y, double z)
    {
        return new ShapeConfig(ShapeKind.Box, default, new Position(x, y, z), 0, 0);
    }

    private static MotionPlan Plan(double vx, double vy, double vz, long validUntil, long revision)
    {
        return new MotionPlan(new Position(vx, vy, vz), validUntil, revision, MotionTrust.GuaranteedLinear);
    }

    private static ViewRect Rect(int x, int z)
    {
        return new ViewRect(x * 8.0, z * 8.0, (x + 1) * 8.0 - 0.001, (z + 1) * 8.0 - 0.001);
    }

    private static ViewSpec View(int visualX, int visualZ, int preX, int preZ)
    {
        return new ViewSpec(Rect(visualX, visualZ), Rect(preX, preZ));
    }

    private static BakedCell BC(int x, int z)
    {
        return new BakedCell(x, z);
    }

    private static WorldBounds Bounds(double minX, double minY, double minZ, double maxX, double maxY, double maxZ)
    {
        return new WorldBounds(minX, minY, minZ, maxX, maxY, maxZ);
    }

    private static WorldFrame Frame(long tick, string kind, string note)
    {
        return new WorldFrame { Tick = tick, Kind = kind, Note = note };
    }

    private static WorldPrecisionProbe Probe(string observer, string entity, long version, WorldBounds bounds, bool unbounded, bool proved = true)
    {
        return new WorldPrecisionProbe
        {
            ObserverKey = observer,
            EntityKey = entity,
            ViewVersion = version,
            Bounds = bounds,
            HeightUnbounded = unbounded,
            CoverageProved = proved
        };
    }
}
