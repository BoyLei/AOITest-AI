using System;
using System.Collections.Generic;
using System.Globalization;
using WorldSpatial.V1.Contracts;
using WorldSpatial.V1.Geometry;
using WorldSpatial.V1.Integration.Deadline;
using WorldSpatial.V1.Ports;

namespace WorldSpatial.V1.Integration.World;

/// <summary>四个固定整帧 campaign 的唯一定义与哈希入口：几何、运动、观察、联合；全部输入显式可复算。</summary>
public static class WorldCampaignCatalog
{
    private static readonly string[] campaignIds = { "geometry", "motion", "observer", "joint" };

    /// <summary>按固定顺序列出四个 campaign 标识。</summary>
    public static IReadOnlyList<string> Ids => campaignIds;

    /// <summary>返回固定 harness 协议与源码版本标签。</summary>
    public static string SchemaVersion => "A21-WorldScript-v1";

    /// <summary>返回固定静态夹具集合的规范文本哈希，供三席绑定同一输入。</summary>
    public static string FixtureHash => WorldFixtures.Hash();

    /// <summary>返回指定 campaign 的规范文本哈希；未知 ID 抛出参数异常。</summary>
    public static string CampaignHash(string campaignId)
    {
        return WorldCanon.Sha256(Resolve(campaignId).CanonicalText());
    }

    /// <summary>返回指定 campaign 的一句话说明。</summary>
    public static string Description(string campaignId)
    {
        return Resolve(campaignId).Description;
    }

    /// <summary>返回固定 campaign 的 Tick、帧数与探针数量摘要文本。</summary>
    public static string Describe(string campaignId)
    {
        WorldCampaignSpec spec = Resolve(campaignId);
        return "id=" + spec.Id + "|version=" + spec.Version + "|frames=" + spec.Frames.Count.ToString(CultureInfo.InvariantCulture) +
            "|ticksPerSecond=" + spec.Options.TicksPerSecond.ToString(CultureInfo.InvariantCulture) +
            "|campaignHash=" + CampaignHash(campaignId) + "|fixtureHash=" + FixtureHash;
    }

    internal static WorldCampaignSpec Resolve(string campaignId)
    {
        switch (campaignId)
        {
            case "geometry":
            {
                return BuildGeometry();
            }
            case "motion":
            {
                return BuildMotion();
            }
            case "observer":
            {
                return BuildObserver();
            }
            case "joint":
            {
                return BuildJoint();
            }
            default:
            {
                throw new ArgumentOutOfRangeException(nameof(campaignId), "unknown campaign " + campaignId);
            }
        }
    }

    private static DeadlineHostOptions Options(int fineLimit = 64, int coarseLimit = 16, int ratio = 2)
    {
        return new DeadlineHostOptions
        {
            Capacity = 64,
            CellWidth = 8.0,
            SafetyMargin = 0.25,
            TicksPerSecond = 1000,
            PredictionLimitTicks = 200,
            FishSpokes = 256,
            FineCellLimit = fineLimit,
            CoarseCellLimit = coarseLimit,
            CoarseRatio = ratio,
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

    private static ShapeConfig Sphere(double radius)
    {
        return new ShapeConfig(ShapeKind.Sphere, default, default, radius, 0);
    }

    private static MotionPlan Plan(double vx, double vy, double vz, long validUntil, long revision, MotionTrust trust = MotionTrust.GuaranteedLinear)
    {
        return new MotionPlan(new Position(vx, vy, vz), validUntil, revision, trust);
    }

    private static ViewRect Rect(int x, int z, double cell = 8.0)
    {
        return new ViewRect(x * cell, z * cell, (x + 1) * cell - 0.001, (z + 1) * cell - 0.001);
    }

    private static ViewSpec View(int visualX, int visualZ, int preX, int preZ)
    {
        return new ViewSpec(Rect(visualX, visualZ), Rect(preX, preZ));
    }

    private static CellKey Coarse(int x, int z)
    {
        return new CellKey(IndexLayer.Coarse, x, z);
    }

    private static BakedCell BC(int x, int z)
    {
        return new BakedCell(x, z);
    }

    private static WorldFrame Frame(long tick, string kind, string note)
    {
        return new WorldFrame { Tick = tick, Kind = kind, Note = note };
    }

    private static List<CellKey> CellKeys(params (int X, int Z)[] cells)
    {
        List<CellKey> list = new();
        for (int i = 0; i < cells.Length; i++)
        {
            list.Add(Coarse(cells[i].X, cells[i].Z));
        }

        return list;
    }

    private static List<BakedCell> Baked(params (int X, int Z)[] cells)
    {
        List<BakedCell> list = new();
        for (int i = 0; i < cells.Length; i++)
        {
            list.Add(BC(cells[i].X, cells[i].Z));
        }

        return list;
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

    private static WorldBounds Bounds(double minX, double minY, double minZ, double maxX, double maxY, double maxZ)
    {
        return new WorldBounds(minX, minY, minZ, maxX, maxY, maxZ);
    }

    private static WorldCampaignSpec BuildGeometry()
    {
        List<CellKey> probeCells = CellKeys(
            (0, 0), (1, 0), (2, 0), (3, 0), (4, 0), (5, 0), (-2, 0), (-1, 0),
            (0, 1), (1, 1), (2, 1), (3, 1), (4, 1), (5, 1), (7, 5), (1, 5),
            (0, 2), (1, 2), (2, 2), (-2, -1), (-1, -1));
        List<BakedCell> staticProbes = Baked((0, 0), (1, 1), (2, 2), (0, 1), (2, 1), (1, 0), (1, 2), (3, 0), (4, 0), (3, 1), (4, 1), (-2, -1), (5, 1), (7, 5), (1, 5));
        List<(long, long)> identityProbes = new() { (1, 1), (1, 2), (1, 3), (1, 4), (2, 1), (2, 10), (3, 1) };

        WorldFrame f0 = Frame(0, "geometry-initial", "static packages, dynamic multi-cell/sphere/L/negative/Large, observers, identities");
        f0.BucketProbes = probeCells;
        f0.StaticProbes = staticProbes;
        f0.PrecisionProbes = new List<WorldPrecisionProbe>
        {
            Probe("west", "fine", 1, Bounds(0, 0, 0, 8, 8, 8), true),
            Probe("west", "fine", 2, Bounds(16, 0, 16, 24, 8, 24), true),
            Probe("west", "fine", 3, Bounds(4, -1, 3, 10, 2, 5), false),
            Probe("west", "fine", 4, Bounds(0, 0, 0, 8, 8, 8), false, false),
            Probe("west", "big", 5, Bounds(-100, -100, -100, 100, 100, 100), true)
        };
        f0.Operations.AddRange(new[]
        {
            WorldOperation.ImportStatic("scene-core"),
            WorldOperation.ImportStatic("scene-dup"),
            WorldOperation.ImportStatic("scene-extra"),
            WorldOperation.RegisterObserver("west", View(-2, 0, -2, 1)),
            WorldOperation.RegisterObserver("east", View(3, 0, 4, 1)),
            WorldOperation.Create("fine", 101, new Position(4, 0, 4), Box(1, 1, 1)),
            WorldOperation.Create("multi", 102, new Position(20, 0, 4), Box(1, 1, 1)),
            WorldOperation.Create("ball", 103, new Position(4, 0, 20), Sphere(2)),
            WorldOperation.Create("big", 104, new Position(12, 0, 12), Box(16, 6, 16)),
            WorldOperation.Create("lbox", 105, new Position(28, 0, 4), Box(8, 4, 16)),
            WorldOperation.Create("neg", 106, new Position(-8, 0, -4), Box(14, 4, 6)),
            WorldOperation.Create("kid", 107, new Position(36, 0, 20), Box(3, 3, 3))
        });

        WorldFrame f100 = Frame(100, "geometry-coverage", "multi Fine->Coarse and coarsening to Large; large west coverage; negative coarse mapping");
        f100.BucketProbes = probeCells;
        f100.StaticProbes = staticProbes;
        f100.PrecisionProbes = new List<WorldPrecisionProbe>
        {
            Probe("west", "big", 6, Bounds(-100, -100, -100, 100, 100, 100), true),
            Probe("east", "big", 7, Bounds(-100, -100, -100, 100, 100, 100), true)
        };
        f100.Operations.AddRange(new[]
        {
            WorldOperation.UpdateLayerCoverage("multi", BC(0, 0), BC(1, 0), BC(0, 1), BC(1, 1)),
            WorldOperation.UpdateLayerCoverage("ball", BC(0, 0), BC(1, 0)),
            WorldOperation.UpdateLayerCoverage("big", BC(-2, 0), BC(0, 0)),
            WorldOperation.UpdateLayerCoverage("lbox", BC(0, 0), BC(2, 0))
        });

        WorldFrame f150 = Frame(150, "geometry-large-west", "large entity stays west; A07 Large route and dual stationary observer baseline");
        f150.BucketProbes = probeCells;
        f150.StaticProbes = staticProbes;

        WorldFrame f200 = Frame(200, "geometry-large-move", "Large west->east with A07 Unchanged: assembly publishes and dual stationary observers flip net once");
        f200.BucketProbes = probeCells;
        f200.StaticProbes = staticProbes;
        f200.Operations.Add(WorldOperation.UpdateLayerCoverage("big", BC(1, 0), BC(3, 0)));

        WorldFrame f300 = Frame(300, "geometry-batch", "staged coverage + observer update and roundtrip in one submitted version");
        f300.BucketProbes = probeCells;
        f300.StaticProbes = staticProbes;
        f300.Operations.AddRange(new[]
        {
            WorldOperation.StageLayerCoverage("big", BC(-2, 0), BC(0, 0)),
            WorldOperation.StageObserverUpdate("east", View(-2, 0, 4, 1)),
            WorldOperation.CommitPending()
        });

        WorldFrame f340 = Frame(340, "geometry-roundtrip", "staged west then east returns to current east: no net, no notification, no version");
        f340.BucketProbes = probeCells;
        f340.StaticProbes = staticProbes;
        f340.Operations.AddRange(new[]
        {
            WorldOperation.StageLayerCoverage("multi", BC(10, 0), BC(10, 1)),
            WorldOperation.StageLayerCoverage("multi", BC(0, 0), BC(1, 0), BC(0, 1), BC(1, 1)),
            WorldOperation.CommitPending()
        });

        WorldFrame f400 = Frame(400, "geometry-abort", "abort staged coverage/remove leaks nothing; later real removal and same-slot rebirth");
        f400.BucketProbes = probeCells;
        f400.StaticProbes = staticProbes;
        f400.Operations.AddRange(new[]
        {
            WorldOperation.StageLayerCoverage("big", BC(1, 0), BC(3, 0)),
            WorldOperation.StageRemove("kid"),
            WorldOperation.AbortPending()
        });

        WorldFrame f450 = Frame(450, "geometry-remove-rebirth", "remove kid then create same business id new generation; old handle coverage rejected");
        f450.BucketProbes = probeCells;
        f450.StaticProbes = staticProbes;
        f450.Operations.AddRange(new[]
        {
            WorldOperation.Remove("kid"),
            WorldOperation.UpdateLayerCoverage("kid", BC(0, 0)),
            WorldOperation.Create("reborn", 107, new Position(36, 0, 20), Box(3, 3, 3)),
            WorldOperation.UpdateLayerCoverage("reborn", BC(0, 0))
        });

        WorldFrame f500 = Frame(500, "geometry-unload", "unload scene-dup leaves other packages and static identity active");
        f500.BucketProbes = probeCells;
        f500.StaticProbes = staticProbes;
        f500.Operations.Add(WorldOperation.UnloadStatic(2));

        return new WorldCampaignSpec
        {
            Id = "geometry",
            Version = "1",
            Description = "A04 static big cube/sphere/L/negative/cross-scene identity + A07 Fine/Coarse/Large mutual routes, Large stationary dual observer move, transactions, old generation, unload",
            Owner = new WorldSession(21, 1),
            Options = Options(1, 1, 2),
            StaticMaxBucketCells = 32,
            PackageIds = new List<string>(WorldFixtures.AllIds),
            StaticIdentityProbes = identityProbes,
            StaticQueryProbes = staticProbes,
            ProbeCells = probeCells,
            Frames = new List<WorldFrame> { f0, f100, f150, f200, f300, f340, f400, f450, f500 }
        };
    }

    private static WorldCampaignSpec BuildMotion()
    {
        List<CellKey> probeCells = CellKeys(
            (0, 0), (1, 0), (2, 0), (0, 1), (1, 1), (2, 1), (0, 2), (3, 0));
        List<BakedCell> staticProbes = Baked((1, 1), (0, 0), (5, 1));
        List<(long, long)> identityProbes = new() { (1, 1), (1, 2), (2, 1) };
        List<WorldFrame> frames = new();

        WorldFrame f0 = Frame(0, "motion-initial", "real plans: 100ms edge, 50ms plan-limit, 200ms world-limit slow, parked zero velocity, invalidation, batch abort");
        f0.BucketProbes = probeCells;
        f0.StaticProbes = staticProbes;
        f0.PrecisionProbes = new List<WorldPrecisionProbe>
        {
            Probe("west", "edge", 1, Bounds(0, 0, 0, 8, 8, 8), true),
            Probe("east", "edge", 2, Bounds(0, 0, 0, 8, 8, 8), true)
        };
        f0.Operations.AddRange(new[]
        {
            WorldOperation.ImportStatic("scene-core"),
            WorldOperation.ImportStatic("scene-dup"),
            WorldOperation.RegisterObserver("west", View(0, 0, 0, 1)),
            WorldOperation.RegisterObserver("east", View(1, 0, 1, 1)),
            WorldOperation.Create("edge", 201, new Position(7.0, 0, 4), Box(1, 1, 1)),
            WorldOperation.Create("limit", 202, new Position(4.0, 0, 4), Box(1, 1, 1)),
            WorldOperation.Create("slow", 203, new Position(12.0, 0, 12), Box(1, 1, 1)),
            WorldOperation.Create("wake", 204, new Position(4.0, 0, 8), Box(1, 1, 1)),
            WorldOperation.Create("inv", 205, new Position(15.0, 0, 12), Box(1, 1, 1)),
            WorldOperation.Create("batch", 207, new Position(20.0, 0, 4), Box(1, 1, 1)),
            WorldOperation.SetMotion("edge", Plan(5, 0, 0, 1000, 1)),
            WorldOperation.SetMotion("limit", Plan(1, 0, 0, 50, 1)),
            WorldOperation.SetMotion("slow", Plan(1, 0, 0, 1000, 1)),
            WorldOperation.SetMotion("wake", Plan(0, 0, 0, 1000, 1)),
            WorldOperation.SetMotion("inv", Plan(2, 0, 0, 1000, 1))
        });
        frames.Add(f0);

        for (long tick = 10; tick <= 320; tick += 10)
        {
            string kind = "sample";
            string note = "";
            if (tick == 50)
            {
                kind = "due-plan-limit";
                note = "plan ValidUntilTick 50 recheck";
            }
            else if (tick == 100)
            {
                kind = "due-edge-cross";
                note = "100ms front edge due, on-path sample crosses cell and plan cleared conservatively";
            }
            else if (tick == 120)
            {
                kind = "replan";
                note = "new plans after crossings and parked wake";
            }
            else if (tick == 140)
            {
                kind = "abort-batch";
                note = "staged write aborted without publish";
            }
            else if (tick == 150)
            {
                kind = "invalidate-and-abort-apply";
                note = "forced invalidation clears plan; aborted write replayed";
            }
            else if (tick == 200)
            {
                kind = "due-world-limit";
                note = "200ms world prediction limit due reissue";
            }
            else if (tick == 270)
            {
                kind = "fallback-reference";
                note = "explicit provider fallback preserves due boundaries";
            }
            else if (tick == 320)
            {
                kind = "due-recheck";
                note = "reissued certificate boundary rechecks at 320; no stale window";
            }

            WorldFrame frame = Frame(tick, kind, note);
            frame.BucketProbes = probeCells;
            frame.StaticProbes = staticProbes;
            if (tick == 100)
            {
                frame.PrecisionProbes.Add(Probe("east", "edge", 10, Bounds(0, 0, 0, 16, 8, 8), true));
            }
            else if (tick == 320)
            {
                frame.PrecisionProbes.Add(Probe("east", "edge", 11, Bounds(0, 0, 0, 16, 8, 8), true));
                frame.PrecisionProbes.Add(Probe("west", "edge", 12, Bounds(100, 0, 100, 124, 8, 124), true));
            }

            if (tick <= 90)
            {
                frame.Operations.Add(WorldOperation.SetPosition("edge", new Position(7.0 + 5.0 * tick / 1000.0, 0, 4)));
            }

            if (tick == 100)
            {
                frame.Operations.Add(WorldOperation.SetPosition("edge", new Position(7.5, 0, 4)));
            }

            if (tick == 120)
            {
                frame.Operations.Add(WorldOperation.SetMotion("edge", Plan(2, 0, 0, 1000, 2)));
            }

            if (tick >= 130 && tick <= 310)
            {
                frame.Operations.Add(WorldOperation.SetPosition("edge", new Position(7.5 + 2.0 * (tick - 120) / 1000.0, 0, 4)));
            }

            if (tick <= 40)
            {
                frame.Operations.Add(WorldOperation.SetPosition("limit", new Position(4.0 + tick / 1000.0, 0, 4)));
            }

            if (tick == 60)
            {
                frame.Operations.Add(WorldOperation.SetMotion("limit", Plan(1, 0, 0, 1000, 2)));
            }

            if (tick >= 70 && tick <= 240)
            {
                frame.Operations.Add(WorldOperation.SetPosition("limit", new Position(4.04 + (tick - 60) / 1000.0, 0, 4)));
            }

            if (tick <= 190)
            {
                frame.Operations.Add(WorldOperation.SetPosition("slow", new Position(12.0 + tick / 1000.0, 0, 12)));
            }

            if (tick == 120)
            {
                frame.Operations.Add(WorldOperation.SetMotion("wake", Plan(0, 0, 2, 1000, 2)));
            }

            if (tick >= 130 && tick <= 310)
            {
                frame.Operations.Add(WorldOperation.SetPosition("wake", new Position(4, 0, 8.0 + 2.0 * (tick - 120) / 1000.0)));
            }

            if (tick == 140)
            {
                frame.Operations.Add(WorldOperation.StageSetPosition("batch", new Position(20.5, 0, 4)));
                frame.Operations.Add(WorldOperation.AbortPending());
            }

            if (tick == 150)
            {
                frame.Operations.Add(WorldOperation.InvalidateMotion("inv"));
                frame.Operations.Add(WorldOperation.SetPosition("batch", new Position(20.5, 0, 4)));
            }

            if (tick == 160 || tick == 170 || tick == 180)
            {
                double x = 15.0 + (tick - 150) / 1000.0;
                frame.Operations.Add(WorldOperation.SetPosition("inv", new Position(x, 0, 12)));
            }

            if (tick == 270)
            {
                frame.Operations.Add(WorldOperation.FallbackToReference());
            }

            frames.Add(frame);
        }

        return new WorldCampaignSpec
        {
            Id = "motion",
            Version = "1",
            Description = "real A10/A12/A11 two-provider timeline: 100ms front edge, 50ms plan limit, 200ms world cap, PoseOnly samples, replan/ticket invalidation, abort, invalidation, stationary wake, fallback",
            Owner = new WorldSession(22, 1),
            Options = Options(),
            StaticMaxBucketCells = 32,
            PackageIds = new List<string> { "scene-core", "scene-dup" },
            StaticIdentityProbes = identityProbes,
            StaticQueryProbes = staticProbes,
            ProbeCells = probeCells,
            Frames = frames
        };
    }

    private static WorldCampaignSpec BuildObserver()
    {
        List<CellKey> probeCells = CellKeys((0, 0), (1, 0), (0, 1), (1, 1), (2, 1), (1, 2), (6, 6));
        List<BakedCell> staticProbes = Baked((1, 1), (0, 0), (2, 2), (1, 0), (5, 1));
        List<(long, long)> identityProbes = new() { (1, 1), (1, 2), (2, 1) };
        List<WorldFrame> frames = new();

        WorldFrame f0 = Frame(0, "observer-baseline", "two independent observers V/U bands, third observer for static-dynamic overlap, precision probes");
        f0.BucketProbes = probeCells;
        f0.StaticProbes = staticProbes;
        f0.PrecisionProbes = new List<WorldPrecisionProbe>
        {
            Probe("obsA", "e1", 1, Bounds(0, 0, 0, 8, 8, 8), true),
            Probe("obsB", "e2", 2, Bounds(8, 0, 0, 16, 8, 8), true),
            Probe("obsA", "e1", 3, Bounds(0, 0, 0, 8, 8, 8), true, false),
            Probe("obsA", "e4", 4, Bounds(8, 0, 8, 16, 8, 16), true)
        };
        f0.Operations.AddRange(new[]
        {
            WorldOperation.ImportStatic("scene-core"),
            WorldOperation.ImportStatic("scene-dup"),
            WorldOperation.RegisterObserver("obsA", View(0, 0, 0, 1)),
            WorldOperation.RegisterObserver("obsB", View(1, 0, 1, 1)),
            WorldOperation.RegisterObserver("obsC", View(1, 1, 2, 1)),
            WorldOperation.Create("e1", 301, new Position(4, 0, 4), Box(1, 1, 1)),
            WorldOperation.Create("e2", 302, new Position(12, 0, 4), Box(1, 1, 1)),
            WorldOperation.Create("e3", 303, new Position(4, 0, 12), Box(1, 1, 1)),
            WorldOperation.Create("e4", 304, new Position(12, 0, 12), Box(1, 1, 1))
        });
        frames.Add(f0);

        WorldFrame f100 = Frame(100, "observer-jump-a", "obsA jump-cut V/U switch: three net changes in one version; obsB untouched no callback");
        f100.BucketProbes = probeCells;
        f100.StaticProbes = staticProbes;
        f100.Operations.Add(WorldOperation.UpdateObserver("obsA", View(0, 1, 1, 1)));
        frames.Add(f100);

        WorldFrame f200 = Frame(200, "observer-batch", "single staged version merges obsB view change and e1 member move; only final net to obsB");
        f200.BucketProbes = probeCells;
        f200.StaticProbes = staticProbes;
        f200.Operations.AddRange(new[]
        {
            WorldOperation.StageObserverUpdate("obsB", View(0, 0, 0, 1)),
            WorldOperation.StageSetPosition("e1", new Position(12, 0, 4)),
            WorldOperation.CommitPending()
        });
        frames.Add(f200);

        WorldFrame f300 = Frame(300, "observer-static-dynamic", "dynamic guest shares static big-cube cell; independent identity and precision");
        f300.BucketProbes = probeCells;
        f300.StaticProbes = staticProbes;
        f300.PrecisionProbes = new List<WorldPrecisionProbe>
        {
            Probe("obsC", "e4", 5, Bounds(8, 0, 8, 16, 8, 16), true),
            Probe("obsC", "guest", 6, Bounds(8, 0, 8, 16, 8, 16), true)
        };
        f300.Operations.Add(WorldOperation.Create("guest", 305, new Position(12, 0, 12), Box(1, 1, 1)));
        frames.Add(f300);

        WorldFrame f400 = Frame(400, "observer-death-rebirth", "remove e2 then same business id reborn new generation; old handle NotFound");
        f400.BucketProbes = probeCells;
        f400.StaticProbes = staticProbes;
        f400.Operations.AddRange(new[]
        {
            WorldOperation.Remove("e2"),
            WorldOperation.Create("reborn", 302, new Position(4, 0, 12), Box(1, 1, 1))
        });
        frames.Add(f400);

        WorldFrame f500 = Frame(500, "observer-far-jump", "obsA V/U jump far: all previously relevant entities leave net; obsB/obsC independent");
        f500.BucketProbes = probeCells;
        f500.StaticProbes = staticProbes;
        f500.Operations.Add(WorldOperation.UpdateObserver("obsA", View(6, 6, 6, 7)));
        frames.Add(f500);

        WorldFrame f600 = Frame(600, "observer-remove", "destroy obsB: world version and other observers unchanged; removed observer bulk read InvalidObserver");
        f600.BucketProbes = probeCells;
        f600.StaticProbes = staticProbes;
        f600.Operations.Add(WorldOperation.RemoveObserver("obsB"));
        frames.Add(f600);

        return new WorldCampaignSpec
        {
            Id = "observer",
            Version = "1",
            Description = "two independent observers V/U/preload, jump-cut V<->U, staged view+member single net, static-dynamic overlap, death/rebirth, far jump, observer removal",
            Owner = new WorldSession(23, 1),
            Options = Options(),
            StaticMaxBucketCells = 32,
            PackageIds = new List<string> { "scene-core", "scene-dup" },
            StaticIdentityProbes = identityProbes,
            StaticQueryProbes = staticProbes,
            ProbeCells = probeCells,
            Frames = frames
        };
    }

    private static WorldCampaignSpec BuildJoint()
    {
        return WorldJointCampaign.Build();
    }
}
