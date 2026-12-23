using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;
using WorldSpatial.V1.Contracts;
using WorldSpatial.V1.Prediction.Boundaries;

namespace Independent.A09
{
    /// <summary>A09 独立精确有理数验收；从请求输入独立枚举格边界事件，核对临时 P 扫掠盒与最早保守复查时刻。</summary>
    internal static class Program
    {
        private static int checks;
        private static int errors;
        private static int cases;
        private static string firstError = string.Empty;
        private static string evidenceDir = string.Empty;
        private static string currentCaseId = string.Empty;
        private static readonly List<string> caseFailures = new List<string>();
        private static readonly Dictionary<string, BoundaryRequest> requests = new Dictionary<string, BoundaryRequest>();

        public static int Main(string[] args)
        {
            if (args.Length == 2 && args[0] == "--evidence")
            {
                evidenceDir = args[1];
                Directory.CreateDirectory(evidenceDir);
            }
            else if (args.Length != 0)
            {
                Console.Error.WriteLine("Usage: [--evidence <dir>]");
                return 64;
            }

            List<CaseSpec> all = BuildCases();
            foreach (CaseSpec spec in all)
            {
                Run(spec);
            }

            Console.WriteLine(JsonSerializer.Serialize(new
            {
                kind = "result",
                suite = "A09",
                cases,
                checks,
                errors,
                firstError
            }));
            return errors == 0 ? 0 : 3;
        }

        private static void Check(string id, object expected, object actual)
        {
            bool ok = Equals(expected, actual);
            checks++;
            if (!ok)
            {
                errors++;
                if (firstError.Length == 0)
                {
                    firstError = id;
                }

                caseFailures.Add(JsonSerializer.Serialize(new { id, expected, actual }));
            }

            Console.WriteLine(JsonSerializer.Serialize(new
            {
                kind = "assert",
                id,
                expected,
                actual,
                ok
            }));
        }

        private static void SaveCounterexamples()
        {
            if (evidenceDir.Length == 0 || caseFailures.Count == 0)
            {
                return;
            }

            string caseId = currentCaseId;
            BoundaryRequest request = requests[caseId];
            string json = JsonSerializer.Serialize(new
            {
                caseId,
                failures = caseFailures,
                request = new
                {
                    request.NowTick,
                    request.TicksPerSecond,
                    request.Position,
                    request.Orientation,
                    request.Shape,
                    request.Plan,
                    request.CellWidth,
                    registeredCells = request.RegisteredCells == null ? null : SortedCells(request.RegisteredCells),
                    request.WorldLimitTicks,
                    request.Regions,
                    request.ExistingNextCheckTick
                }
            }, new JsonSerializerOptions { WriteIndented = true });
            File.WriteAllText(Path.Combine(evidenceDir, "counterexample-" + caseId + ".json"), json + "\n");
            if (caseId == "subtick.near.integer.below")
            {
                File.WriteAllText(Path.Combine(evidenceDir, "minimal-counterexample.json"), json + "\n");
            }
        }

        private static List<string> SortedCells(IReadOnlySet<BakedCell> cells)
        {
            List<string> items = new List<string>();
            foreach (BakedCell cell in cells)
            {
                items.Add(cell.X + "," + cell.Z);
            }

            items.Sort(StringComparer.Ordinal);
            return items;
        }

        private static void Run(CaseSpec spec)
        {
            cases++;
            currentCaseId = spec.Id;
            caseFailures.Clear();
            requests[spec.Id] = spec.Request;
            BoundaryResult result = BoundaryPredictor.Predict(spec.Request);
            string prefix = spec.Id;

            if (spec.ExpectedFailure.HasValue)
            {
                Check(prefix + ".outcome", BoundaryOutcome.Unprovable, result.Outcome);
                Check(prefix + ".isProven", false, result.IsProven);
                Check(prefix + ".failure", spec.ExpectedFailure.Value, result.Failure);
                Check(prefix + ".nowTick", spec.Request.NowTick, result.NowTick);
                Check(prefix + ".horizon", 0L, result.EffectiveHorizonTicks);
                Check(prefix + ".nextCheckTick", spec.Request.NowTick, result.NextCheckTick);
                Check(prefix + ".hasForwardSafety", false, result.HasForwardSafety);
                Check(prefix + ".sweep", default(SweepBounds), result.Sweep);
                SaveCounterexamples();
                return;
            }

            OracleOutcome oracle = ExactOracle.Solve(spec.Request, spec.Shape);
            Check(prefix + ".oracle.proven", true, oracle.Proven);
            long expectedHorizon = spec.ExpectedHorizon ?? oracle.HorizonTicks;
            SweepBounds expectedSweep = spec.ExpectedSweep ?? oracle.Sweep;

            Check(prefix + ".outcome", BoundaryOutcome.Proven, result.Outcome);
            Check(prefix + ".isProven", true, result.IsProven);
            Check(prefix + ".failure", BoundaryFailure.None, result.Failure);
            Check(prefix + ".nowTick", spec.Request.NowTick, result.NowTick);
            Check(prefix + ".horizon", expectedHorizon, result.EffectiveHorizonTicks);
            Check(prefix + ".nextCheckTick", spec.Request.NowTick + expectedHorizon, result.NextCheckTick);
            Check(prefix + ".hasForwardSafety", expectedHorizon > 0, result.HasForwardSafety);
            Check(prefix + ".sweep.minX", true, Close(expectedSweep.MinX, result.Sweep.MinX));
            Check(prefix + ".sweep.minY", true, Close(expectedSweep.MinY, result.Sweep.MinY));
            Check(prefix + ".sweep.minZ", true, Close(expectedSweep.MinZ, result.Sweep.MinZ));
            Check(prefix + ".sweep.maxX", true, Close(expectedSweep.MaxX, result.Sweep.MaxX));
            Check(prefix + ".sweep.maxY", true, Close(expectedSweep.MaxY, result.Sweep.MaxY));
            Check(prefix + ".sweep.maxZ", true, Close(expectedSweep.MaxZ, result.Sweep.MaxZ));
            SaveCounterexamples();
        }

        private static bool Close(double expected, double actual)
        {
            return Math.Abs(expected - actual) <= 1e-9 * Math.Max(1.0, Math.Abs(expected));
        }

        private static ShapeConfig Box(Position size, Position? localCenter = null)
        {
            return new ShapeConfig(ShapeKind.Box, localCenter ?? default, size, 0, 0);
        }

        private static SweepBounds AxisBounds(Position center, Position size)
        {
            return new SweepBounds(
                center.X - size.X * 0.5, center.Y - size.Y * 0.5, center.Z - size.Z * 0.5,
                center.X + size.X * 0.5, center.Y + size.Y * 0.5, center.Z + size.Z * 0.5);
        }

        private static HashSet<BakedCell> Rect(int x0, int x1, int z0, int z1)
        {
            HashSet<BakedCell> result = new HashSet<BakedCell>();
            for (int x = x0; x <= x1; x++)
            {
                for (int z = z0; z <= z1; z++)
                {
                    result.Add(new BakedCell(x, z));
                }
            }

            return result;
        }

        private static HashSet<BakedCell> Cells(params (int X, int Z)[] items)
        {
            HashSet<BakedCell> result = new HashSet<BakedCell>();
            foreach ((int x, int z) in items)
            {
                result.Add(new BakedCell(x, z));
            }

            return result;
        }

        private static BoundaryRequest Make(
            long now = 0,
            long tps = 1000,
            Position? position = null,
            Rotation? orientation = null,
            ShapeConfig? shape = null,
            Position? velocity = null,
            long planUntil = 100000,
            double cellWidth = 1.0,
            IReadOnlySet<BakedCell>? cells = null,
            long worldLimit = 200,
            RegionLimits? regions = null,
            long? existing = null,
            MotionTrust trust = MotionTrust.GuaranteedLinear)
        {
            return new BoundaryRequest(
                now,
                tps,
                position ?? default,
                orientation ?? Rotation.Identity,
                shape ?? Box(new Position(1, 1, 1)),
                new MotionPlan(velocity ?? default, planUntil, 1, trust),
                cellWidth,
                cells ?? Rect(-1, 0, -1, 0),
                worldLimit,
                regions ?? RegionLimits.None,
                existing);
        }

        private static CaseSpec Proven(string id, BoundaryRequest request, SweepBounds shape)
        {
            return new CaseSpec(id, request, shape, null, null, null);
        }

        private static CaseSpec Unprovable(string id, BoundaryRequest request, BoundaryFailure failure)
        {
            return new CaseSpec(id, request, default, failure, null, null);
        }

        private static List<CaseSpec> BuildCases()
        {
            List<CaseSpec> list = new List<CaseSpec>();
            SweepBounds unit = AxisBounds(default, new Position(1, 1, 1));
            HashSet<BakedCell> originCells = Rect(-1, 0, -1, 0);

            // 零速与零分量：无触边，期限取三项最小。
            list.Add(Proven("zero.velocity", Make(cells: originCells), unit));
            list.Add(Proven("zero.velocity.y.only", Make(velocity: new Position(0, 3, 0), cells: originCells), unit));
            list.Add(Proven("zero.axis.x", Make(velocity: new Position(0, 0, -2), cells: Rect(-1, 0, -2, 0)), unit));
            list.Add(Proven("zero.axis.z", Make(velocity: new Position(2, 0, 0), cells: Rect(-1, 1, -1, 0)), unit));

            // 前缘触边：正/负/对角/边边相切。
            HashSet<BakedCell> coarseCells = Rect(0, 1, -1, 0);
            SweepBounds frontShape = AxisBounds(new Position(7.2, 0, 0), new Position(0.8, 1, 1));
            list.Add(Proven("front.edge.positive",
                Make(position: new Position(7.2, 0, 0), shape: Box(new Position(0.8, 1, 1)),
                    velocity: new Position(5, 0, 0), cellWidth: 8.0, cells: coarseCells, worldLimit: 200),
                frontShape));
            list.Add(Proven("front.edge.negative",
                Make(velocity: new Position(-5, 0, 0), cells: originCells, worldLimit: 200), unit));
            list.Add(Proven("front.edge.negative.fast",
                Make(velocity: new Position(-50, 0, 0), cells: originCells, worldLimit: 200), unit));
            list.Add(Proven("diagonal.earliest.x",
                Make(velocity: new Position(4, 0, 2), cells: Rect(-1, 0, -1, 1), worldLimit: 200), unit));
            list.Add(Proven("diagonal.earliest.z",
                Make(velocity: new Position(2, 0, 4), cells: Rect(-1, 1, -1, 0), worldLimit: 200), unit));
            list.Add(Proven("corner.tangency",
                Make(velocity: new Position(2, 0, 2), cells: originCells, worldLimit: 500), unit));
            list.Add(Proven("corner.tangency.registered",
                Make(velocity: new Position(2, 0, 2), cells: Rect(-1, 1, -1, 1), worldLimit: 1000), unit));

            // 覆盖有洞与既有预约。
            HashSet<BakedCell> holeAtOrigin = Cells((-1, -1), (-1, 0), (0, -1));
            list.Add(Unprovable("hole.immediate", Make(cells: holeAtOrigin), BoundaryFailure.UncoveredPose));
            list.Add(Proven("hole.entered.later",
                Make(position: new Position(7.2, 0, 0), shape: Box(new Position(0.8, 1, 1)),
                    velocity: new Position(5, 0, 0), cellWidth: 8.0,
                    cells: Cells((0, -1), (0, 0), (1, -1)), worldLimit: 200),
                frontShape));
            list.Add(Proven("hole.after.first.cell",
                Make(position: new Position(7.2, 0, 0), shape: Box(new Position(0.8, 1, 1)),
                    velocity: new Position(5, 0, 0), cellWidth: 8.0,
                    cells: Cells((0, -1), (0, 0), (1, -1), (1, 0), (2, -1)), worldLimit: 200),
                frontShape));
            list.Add(Proven("existing.stricter",
                Make(velocity: new Position(5, 0, 0), cells: originCells, existing: 50, worldLimit: 200), unit));
            list.Add(Unprovable("existing.elapsed",
                Make(cells: originCells, existing: 0), BoundaryFailure.DeadlineElapsed));
            list.Add(Unprovable("existing.past",
                Make(now: 100, cells: originCells, existing: 90), BoundaryFailure.DeadlineElapsed));
            list.Add(Proven("existing.edge.equal",
                Make(velocity: new Position(-5, 0, 0), cells: originCells, existing: 100, worldLimit: 200), unit));

            // 期限取最小与多观察者更严格约束。
            list.Add(Proven("cap.world.limit", Make(cells: originCells, worldLimit: 37), unit));
            list.Add(Proven("cap.region.visible.strictest",
                Make(cells: originCells, regions: new RegionLimits(50, 200, 500)), unit));
            list.Add(Proven("cap.region.external.strictest",
                Make(cells: originCells, regions: new RegionLimits(500, 200, 30)), unit));
            list.Add(Proven("cap.plan.remaining",
                Make(now: 1000, planUntil: 1045, cells: originCells), unit));
            list.Add(Proven("cap.plan.remaining.with.edge",
                Make(now: 1000, planUntil: 1045, velocity: new Position(5, 0, 0),
                    position: new Position(7.2, 0, 0), shape: Box(new Position(0.8, 1, 1)),
                    cellWidth: 8.0, cells: coarseCells, worldLimit: 500),
                frontShape));
            list.Add(Proven("cap.edge.shorter.than.all",
                Make(position: new Position(7.2, 0, 0), shape: Box(new Position(0.8, 1, 1)),
                    velocity: new Position(5, 0, 0), cellWidth: 8.0, cells: coarseCells,
                    worldLimit: 500, regions: new RegionLimits(300, 500, 500)),
                frontShape));
            list.Add(Proven("multi.observer.stricter.than.existing",
                Make(now: 100, cells: originCells, worldLimit: 500,
                    regions: new RegionLimits(40, 200, 500), existing: 300), unit));
            list.Add(Proven("region.tightened.before.existing",
                Make(now: 100, cells: originCells, worldLimit: 500,
                    regions: new RegionLimits(10, 200, 500), existing: 150), unit));

            // 执行粒度、1e-9 容差边界与大 tick 跨度。
            list.Add(Proven("subtick.fractional",
                Make(velocity: new Position(3, 0, 0), cells: Rect(-1, 1, -1, 0), worldLimit: 200), unit));
            double justFaster = 2000000000.0 / 1999999999.0;
            list.Add(Proven("subtick.near.integer.below",
                Make(velocity: new Position(justFaster, 0, 0), cells: originCells, worldLimit: 2000), unit));
            double justSlower = 2000000000.0 / 2000000001.0;
            list.Add(Proven("subtick.near.integer.above",
                Make(velocity: new Position(justSlower, 0, 0), cells: originCells, worldLimit: 2000), unit));
            list.Add(Proven("subtick.outside.tolerance",
                Make(velocity: new Position(1.000001, 0, 0), cells: originCells, worldLimit: 2000), unit));
            list.Add(Proven("large.tick.span",
                Make(now: 5, tps: 1, cells: originCells, worldLimit: long.MaxValue - 10, planUntil: long.MaxValue), unit));
            list.Add(Proven("large.tick.span.max",
                Make(now: 10, tps: 1, cells: originCells, worldLimit: long.MaxValue, planUntil: long.MaxValue), unit));

            // 不可证明的负控。
            list.Add(Unprovable("untrusted.instantaneous",
                Make(cells: Rect(-1, 1, -1, 1), trust: MotionTrust.InstantaneousOnly), BoundaryFailure.UntrustedMotion));
            list.Add(Unprovable("plan.expired",
                Make(now: 50, planUntil: 50, cells: originCells), BoundaryFailure.PlanExpired));
            list.Add(Unprovable("deadline.world.zero",
                Make(cells: originCells, worldLimit: 0), BoundaryFailure.DeadlineElapsed));
            list.Add(Unprovable("deadline.region.zero",
                Make(cells: originCells, regions: new RegionLimits(0, 200, 500)), BoundaryFailure.DeadlineElapsed));
            list.Add(Unprovable("invalid.nan.position",
                Make(position: new Position(double.NaN, 0, 0), cells: originCells), BoundaryFailure.InvalidInput));
            list.Add(Unprovable("invalid.tps.zero",
                Make(tps: 0, cells: originCells), BoundaryFailure.InvalidInput));
            list.Add(Unprovable("invalid.worldlimit.negative",
                Make(cells: originCells, worldLimit: -1), BoundaryFailure.InvalidInput));
            list.Add(Unprovable("invalid.region.negative",
                Make(cells: originCells, regions: new RegionLimits(-1, 200, 500)), BoundaryFailure.InvalidInput));
            list.Add(Unprovable("invalid.existing.negative",
                Make(cells: originCells, existing: -1), BoundaryFailure.InvalidInput));
            list.Add(Unprovable("invalid.rotation.nonunit",
                Make(orientation: new Rotation(0, 0, 0, 2), cells: originCells), BoundaryFailure.InvalidInput));
            list.Add(Unprovable("invalid.shape.kind",
                Make(shape: new ShapeConfig((ShapeKind)9, default, new Position(1, 1, 1), 0, 0), cells: originCells),
                BoundaryFailure.InvalidInput));
            list.Add(Unprovable("invalid.velocity.nan",
                Make(velocity: new Position(double.NaN, 0, 0), cells: originCells), BoundaryFailure.InvalidInput));
            list.Add(Unprovable("no.registered.cells",
                Make(cells: new HashSet<BakedCell>()), BoundaryFailure.UncoveredPose));
            list.Add(Unprovable("null.registered.cells",
                Make() with { RegisteredCells = null }, BoundaryFailure.UncoveredPose));

            // 形状前缘：球、胶囊与旋转盒的独立手算包围范围。
            ShapeConfig sphere = new ShapeConfig(ShapeKind.Sphere, default, default, 0.5, 0);
            list.Add(Proven("sphere.front.edge",
                Make(shape: sphere, velocity: new Position(5, 0, 0), cells: originCells, worldLimit: 200), unit));
            ShapeConfig capsule = new ShapeConfig(ShapeKind.Capsule, default, default, 0.5, 3.0);
            SweepBounds capsuleShape = AxisBounds(default, new Position(1, 3, 1));
            list.Add(Proven("capsule.y.axis",
                Make(shape: capsule, velocity: new Position(0, 2, 0), cells: originCells, worldLimit: 200), capsuleShape));

            Rotation quarterY = new Rotation(0, Math.Sqrt(0.5), 0, Math.Sqrt(0.5));
            ShapeConfig offsetBox = Box(new Position(2, 1, 1), new Position(1, 0, 0));
            SweepBounds rotatedShape = new SweepBounds(-0.5, -0.5, -2.0, 0.5, 0.5, 0.0);
            list.Add(Proven("rotated.box.90y",
                Make(orientation: quarterY, shape: offsetBox, cells: Rect(-1, 0, -3, 0), worldLimit: 25),
                rotatedShape));

            return list;
        }

        /// <summary>单条用例的输入与期望绑定。</summary>
        private sealed class CaseSpec
        {
            public CaseSpec(
                string id,
                BoundaryRequest request,
                SweepBounds shape,
                BoundaryFailure? expectedFailure,
                long? expectedHorizon,
                SweepBounds? expectedSweep)
            {
                Id = id;
                Request = request;
                Shape = shape;
                ExpectedFailure = expectedFailure;
                ExpectedHorizon = expectedHorizon;
                ExpectedSweep = expectedSweep;
            }

            public string Id { get; }

            public BoundaryRequest Request { get; }

            public SweepBounds Shape { get; }

            public BoundaryFailure? ExpectedFailure { get; }

            public long? ExpectedHorizon { get; }

            public SweepBounds? ExpectedSweep { get; }
        }
    }
}
