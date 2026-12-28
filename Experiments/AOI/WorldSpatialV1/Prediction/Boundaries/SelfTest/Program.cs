using System;
using System.Collections.Generic;
using WorldSpatial.V1.Contracts;
using WorldSpatial.V1.Prediction.Boundaries;

/// <summary>作者对临时扫掠 P 与最早复查时刻的手算回归；不替代独立测试，任何断言失败退出非零。</summary>
internal static class Program
{
    private static int checks;

    private static ShapeConfig UnitBox => new(ShapeKind.Box, default, new Position(1, 1, 1), 0, 0);

    private static void Expect(bool condition, string label)
    {
        if (!condition)
        {
            throw new InvalidOperationException("FAIL " + label);
        }

        checks++;
    }

    private static void ExpectClose(double actual, double expected, string label, double tolerance = 1e-9)
    {
        Expect(Math.Abs(actual - expected) <= tolerance,
            label + " expected=" + expected.ToString("R") + " actual=" + actual.ToString("R"));
    }

    private static HashSet<BakedCell> Cells(params (int X, int Z)[] cells)
    {
        HashSet<BakedCell> set = new HashSet<BakedCell>();
        foreach ((int x, int z) in cells)
        {
            set.Add(new BakedCell(x, z));
        }

        return set;
    }

    private static Rotation QuarterTurnY()
    {
        double s = Math.Sqrt(0.5);
        return new Rotation(0, s, 0, s);
    }

    private static BoundaryRequest Make(
        long now = 0,
        long ticksPerSecond = 1000,
        Position? position = null,
        ShapeConfig? shape = null,
        Position? velocity = null,
        long planUntil = 100000,
        long worldLimit = 200,
        RegionLimits? regions = null,
        IReadOnlySet<BakedCell>? cells = null,
        long? existing = null,
        Rotation? orientation = null,
        MotionTrust trust = MotionTrust.GuaranteedLinear,
        double width = 8.0)
    {
        return new BoundaryRequest(
            now,
            ticksPerSecond,
            position ?? new Position(4, 0, 4),
            orientation ?? Rotation.Identity,
            shape ?? UnitBox,
            new MotionPlan(velocity ?? default, planUntil, 1, trust),
            width,
            cells,
            worldLimit,
            regions ?? RegionLimits.None,
            existing);
    }

    private static void ExpectUnprovable(BoundaryResult result, BoundaryFailure failure, long now, string label)
    {
        Expect(result.Outcome == BoundaryOutcome.Unprovable && !result.IsProven, label + " unprovable");
        Expect(result.Failure == failure, label + " failure=" + result.Failure);
        Expect(result.Sweep == default, label + " default sweep");
        Expect(result.NowTick == now && result.NextCheckTick == now, label + " immediate recheck");
        Expect(result.EffectiveHorizonTicks == 0 && !result.HasForwardSafety, label + " no forward safety");
    }

    private static void ZeroVelocity()
    {
        BoundaryRequest request = Make(
            now: 100,
            position: new Position(4, 0, 4),
            velocity: new Position(0, 0, 0),
            worldLimit: 200,
            cells: Cells((0, 0)));
        BoundaryResult result = BoundaryPredictor.Predict(request);
        Expect(result.IsProven && result.Failure == BoundaryFailure.None, "zero velocity proven");
        Expect(result.NowTick == 100 && result.NextCheckTick == 300 && result.EffectiveHorizonTicks == 200, "zero velocity horizon");
        Expect(result.HasForwardSafety, "zero velocity forward safety");
        ExpectClose(result.Sweep.MinX, 3.5, "zero minX");
        ExpectClose(result.Sweep.MaxX, 4.5, "zero maxX");
        ExpectClose(result.Sweep.MinY, -0.5, "zero minY");
        ExpectClose(result.Sweep.MaxY, 0.5, "zero maxY");
        ExpectClose(result.Sweep.MinZ, 3.5, "zero minZ");
        ExpectClose(result.Sweep.MaxZ, 4.5, "zero maxZ");
    }

    private static void NegativeDirections()
    {
        BoundaryResult left = BoundaryPredictor.Predict(Make(
            position: new Position(2, 0, 4),
            velocity: new Position(-5, 0, 0),
            worldLimit: 500,
            cells: Cells((0, 0))));
        Expect(left.IsProven && left.NextCheckTick == 300 && left.EffectiveHorizonTicks == 300, "negative x edge");
        ExpectClose(left.Sweep.MinX, 0.0, "negative x sweep min");
        ExpectClose(left.Sweep.MaxX, 2.5, "negative x sweep max");

        BoundaryResult negativeCell = BoundaryPredictor.Predict(Make(
            position: new Position(-2, 0, -2),
            velocity: new Position(-50, 0, 0),
            worldLimit: 500,
            cells: Cells((-1, -1))));
        Expect(negativeCell.IsProven && negativeCell.NextCheckTick == 110, "negative coordinate cell edge");
        ExpectClose(negativeCell.Sweep.MinX, -8.0, "negative coordinate sweep min");
        ExpectClose(negativeCell.Sweep.MaxX, -1.5, "negative coordinate sweep max");
    }

    private static void DiagonalAndHole()
    {
        BoundaryResult corner = BoundaryPredictor.Predict(Make(
            position: new Position(5, 0, 5),
            velocity: new Position(5, 0, 5),
            worldLimit: 800,
            cells: Cells((0, 0), (1, 0), (0, 1))));
        Expect(corner.IsProven && corner.NextCheckTick == 500 && corner.EffectiveHorizonTicks == 500, "diagonal corner hole edge");
        ExpectClose(corner.Sweep.MinX, 4.5, "diagonal minX");
        ExpectClose(corner.Sweep.MaxX, 8.0, "diagonal maxX");
        ExpectClose(corner.Sweep.MinZ, 4.5, "diagonal minZ");
        ExpectClose(corner.Sweep.MaxZ, 8.0, "diagonal maxZ");

        BoundaryResult sequential = BoundaryPredictor.Predict(Make(
            position: new Position(6, 0, 4),
            velocity: new Position(5, 0, 5),
            worldLimit: 900,
            cells: Cells((0, 0), (1, 0))));
        Expect(sequential.IsProven && sequential.NextCheckTick == 700, "diagonal sequential axis then hole");
        ExpectClose(sequential.Sweep.MaxX, 10.0, "diagonal sequential sweep maxX");
        ExpectClose(sequential.Sweep.MaxZ, 8.0, "diagonal sequential sweep maxZ");
    }

    private static void FrontEdgeTangency()
    {
        BoundaryResult right = BoundaryPredictor.Predict(Make(
            position: new Position(7, 0, 4),
            velocity: new Position(5, 0, 0),
            planUntil: 1000,
            worldLimit: 200,
            cells: Cells((0, 0))));
        Expect(right.IsProven && right.NextCheckTick == 100 && right.EffectiveHorizonTicks == 100, "M03 right front edge 100ms");
        ExpectClose(right.Sweep.MinX, 6.5, "tangent right minX");
        ExpectClose(right.Sweep.MaxX, 8.0, "tangent right maxX");
        ExpectClose(right.Sweep.MinZ, 3.5, "tangent right minZ");
        ExpectClose(right.Sweep.MaxZ, 4.5, "tangent right maxZ");

        BoundaryResult left = BoundaryPredictor.Predict(Make(
            position: new Position(1, 0, 4),
            velocity: new Position(-5, 0, 0),
            worldLimit: 200,
            cells: Cells((0, 0))));
        Expect(left.IsProven && left.NextCheckTick == 100, "left front edge tangency");
        ExpectClose(left.Sweep.MinX, 0.0, "tangent left minX");
    }

    private static void FrameCrossingThreshold()
    {
        BoundaryResult result = BoundaryPredictor.Predict(Make(
            ticksPerSecond: 60,
            position: new Position(2, 0, 4),
            velocity: new Position(-4, 0, 0),
            planUntil: 1000,
            worldLimit: 100,
            cells: Cells((0, 0))));
        Expect(result.IsProven && result.NextCheckTick == 22 && result.EffectiveHorizonTicks == 22, "fractional boundary floors to last safe frame");
        ExpectClose(result.Sweep.MinX, 1.5 - 88.0 / 60.0, "frame threshold sweep minX");
        Expect(result.Sweep.MinX > 0 && result.Sweep.MinX < 0.05, "frame threshold keeps shape inside coverage");
    }

    private static void StrictestDeadlineAndExisting()
    {
        BoundaryResult region = BoundaryPredictor.Predict(Make(
            now: 100,
            position: new Position(4, 0, 4),
            velocity: default,
            planUntil: 2000,
            worldLimit: 300,
            regions: new RegionLimits(500, 250, 400),
            cells: Cells((0, 0))));
        Expect(region.IsProven && region.EffectiveHorizonTicks == 250 && region.NextCheckTick == 350, "strictest region");

        BoundaryResult plan = BoundaryPredictor.Predict(Make(
            now: 100,
            position: new Position(4, 0, 4),
            velocity: default,
            planUntil: 300,
            worldLimit: 300,
            regions: new RegionLimits(500, 250, 400),
            cells: Cells((0, 0))));
        Expect(plan.IsProven && plan.EffectiveHorizonTicks == 200 && plan.NextCheckTick == 300, "plan remaining wins");

        BoundaryResult world = BoundaryPredictor.Predict(Make(
            now: 100,
            position: new Position(4, 0, 4),
            velocity: default,
            planUntil: 3000,
            worldLimit: 180,
            regions: new RegionLimits(400, long.MaxValue, long.MaxValue),
            cells: Cells((0, 0))));
        Expect(world.IsProven && world.EffectiveHorizonTicks == 180 && world.NextCheckTick == 280, "world limit wins");

        BoundaryResult none = BoundaryPredictor.Predict(Make(
            now: 100,
            position: new Position(4, 0, 4),
            velocity: default,
            planUntil: 3000,
            worldLimit: 300,
            regions: RegionLimits.None,
            cells: Cells((0, 0))));
        Expect(none.IsProven && none.EffectiveHorizonTicks == 300 && none.NextCheckTick == 400, "unconstrained regions");

        BoundaryResult existingEarlier = BoundaryPredictor.Predict(Make(
            now: 100,
            position: new Position(4, 0, 4),
            velocity: new Position(2, 0, 0),
            planUntil: 3000,
            worldLimit: 300,
            regions: new RegionLimits(500, 250, 400),
            cells: Cells((0, 0)),
            existing: 220));
        Expect(existingEarlier.IsProven && existingEarlier.NextCheckTick == 220 && existingEarlier.EffectiveHorizonTicks == 120, "existing earlier reservation kept");
        ExpectClose(existingEarlier.Sweep.MaxX, 4.5 + 2.0 * 0.12, "existing horizon bounds sweep");

        BoundaryResult stricterWins = BoundaryPredictor.Predict(Make(
            now: 100,
            position: new Position(4, 0, 4),
            velocity: default,
            planUntil: 3000,
            worldLimit: 300,
            regions: new RegionLimits(80, 500, 400),
            cells: Cells((0, 0)),
            existing: 400));
        Expect(stricterWins.IsProven && stricterWins.NextCheckTick == 180 && stricterWins.EffectiveHorizonTicks == 80, "stricter new region forces earlier recheck");

        BoundaryResult existingDue = BoundaryPredictor.Predict(Make(
            now: 100,
            position: new Position(4, 0, 4),
            velocity: default,
            planUntil: 3000,
            cells: Cells((0, 0)),
            existing: 100));
        ExpectUnprovable(existingDue, BoundaryFailure.DeadlineElapsed, 100, "existing appointment due now");

        BoundaryResult existingMissed = BoundaryPredictor.Predict(Make(
            now: 100,
            position: new Position(4, 0, 4),
            velocity: default,
            planUntil: 3000,
            cells: Cells((0, 0)),
            existing: 90));
        ExpectUnprovable(existingMissed, BoundaryFailure.DeadlineElapsed, 100, "existing appointment missed");

        BoundaryResult zeroWorld = BoundaryPredictor.Predict(Make(
            position: new Position(4, 0, 4),
            velocity: default,
            worldLimit: 0,
            cells: Cells((0, 0))));
        ExpectUnprovable(zeroWorld, BoundaryFailure.DeadlineElapsed, 0, "zero world limit");

        BoundaryResult zeroRegion = BoundaryPredictor.Predict(Make(
            position: new Position(4, 0, 4),
            velocity: default,
            regions: new RegionLimits(long.MaxValue, 0, long.MaxValue),
            cells: Cells((0, 0))));
        ExpectUnprovable(zeroRegion, BoundaryFailure.DeadlineElapsed, 0, "zero strictest region limit");
    }

    private static void PlanAndTrust()
    {
        BoundaryResult remaining = BoundaryPredictor.Predict(Make(
            now: 1000,
            position: new Position(4, 0, 4),
            velocity: default,
            planUntil: 1045,
            worldLimit: 200,
            cells: Cells((0, 0))));
        Expect(remaining.IsProven && remaining.EffectiveHorizonTicks == 45 && remaining.NextCheckTick == 1045, "plan remaining 45ms");

        BoundaryResult expired = BoundaryPredictor.Predict(Make(
            now: 1000,
            position: new Position(4, 0, 4),
            velocity: default,
            planUntil: 1000,
            cells: Cells((0, 0))));
        ExpectUnprovable(expired, BoundaryFailure.PlanExpired, 1000, "plan expires at now");

        BoundaryResult expiredPast = BoundaryPredictor.Predict(Make(
            now: 1000,
            position: new Position(4, 0, 4),
            velocity: default,
            planUntil: 999,
            cells: Cells((0, 0))));
        ExpectUnprovable(expiredPast, BoundaryFailure.PlanExpired, 1000, "plan expired before now");

        BoundaryResult curved = BoundaryPredictor.Predict(Make(
            position: new Position(4, 0, 4),
            velocity: new Position(3, 0, 0),
            planUntil: 10000,
            worldLimit: 200,
            cells: Cells((0, 0)),
            trust: MotionTrust.InstantaneousOnly));
        ExpectUnprovable(curved, BoundaryFailure.UntrustedMotion, 0, "instantaneous-only curved path rejected even if endpoints inside");

        BoundaryResult idleUntrusted = BoundaryPredictor.Predict(Make(
            position: new Position(4, 0, 4),
            velocity: default,
            planUntil: 10000,
            cells: Cells((0, 0)),
            trust: MotionTrust.InstantaneousOnly));
        ExpectUnprovable(idleUntrusted, BoundaryFailure.UntrustedMotion, 0, "zero velocity still needs linear guarantee");
    }

    private static void CoverageRules()
    {
        BoundaryResult noSet = BoundaryPredictor.Predict(Make(
            position: new Position(4, 0, 4),
            velocity: default,
            cells: null));
        ExpectUnprovable(noSet, BoundaryFailure.UncoveredPose, 0, "null coverage");

        BoundaryResult empty = BoundaryPredictor.Predict(Make(
            position: new Position(4, 0, 4),
            velocity: default,
            cells: Cells()));
        ExpectUnprovable(empty, BoundaryFailure.UncoveredPose, 0, "empty coverage");

        BoundaryResult wrongCell = BoundaryPredictor.Predict(Make(
            position: new Position(4, 0, 4),
            velocity: default,
            cells: Cells((1, 0))));
        ExpectUnprovable(wrongCell, BoundaryFailure.UncoveredPose, 0, "pose cell not registered");

        ShapeConfig spanBox = new ShapeConfig(ShapeKind.Box, default, new Position(4, 1, 1), 0, 0);
        BoundaryResult closedMax = BoundaryPredictor.Predict(Make(
            position: new Position(6, 0, 4),
            shape: spanBox,
            velocity: default,
            cells: Cells((0, 0))));
        ExpectUnprovable(closedMax, BoundaryFailure.UncoveredPose, 0, "closed max on grid line includes next cell");

        BoundaryResult coveredBoundary = BoundaryPredictor.Predict(Make(
            position: new Position(6, 0, 4),
            shape: spanBox,
            velocity: new Position(5, 0, 0),
            worldLimit: 2000,
            cells: Cells((0, 0), (1, 0))));
        Expect(coveredBoundary.IsProven && coveredBoundary.NextCheckTick == 1600, "closed max covered then exits at 16m");
        ExpectClose(coveredBoundary.Sweep.MaxX, 16.0, "covered boundary sweep maxX");

        HashSet<BakedCell> preserved = Cells((0, 0));
        BoundaryResult readOnly = BoundaryPredictor.Predict(Make(
            position: new Position(4, 0, 4),
            velocity: new Position(0, 0, 0),
            cells: preserved));
        Expect(readOnly.IsProven && preserved.Count == 1 && preserved.Contains(new BakedCell(0, 0)), "prediction does not mutate or extend registration");
    }

    private static void ShapeExtents()
    {
        ShapeConfig sphere = new ShapeConfig(ShapeKind.Sphere, default, default, 2, 0);
        BoundaryResult ball = BoundaryPredictor.Predict(Make(
            position: new Position(12, 0, 12),
            shape: sphere,
            velocity: default,
            cells: Cells((1, 1))));
        Expect(ball.IsProven && ball.EffectiveHorizonTicks == 200, "sphere proven");
        ExpectClose(ball.Sweep.MinX, 10.0, "sphere minX");
        ExpectClose(ball.Sweep.MaxX, 14.0, "sphere maxX");
        ExpectClose(ball.Sweep.MinY, -2.0, "sphere minY");
        ExpectClose(ball.Sweep.MaxY, 2.0, "sphere maxY");

        ShapeConfig capsule = new ShapeConfig(ShapeKind.Capsule, default, default, 1, 4);
        BoundaryResult upright = BoundaryPredictor.Predict(Make(
            position: new Position(12, 0, 12),
            shape: capsule,
            velocity: new Position(0, 1, 0),
            cells: Cells((1, 1))));
        Expect(upright.IsProven && upright.EffectiveHorizonTicks == 200, "capsule upright proven");
        ExpectClose(upright.Sweep.MinX, 11.0, "capsule minX");
        ExpectClose(upright.Sweep.MaxX, 13.0, "capsule maxX");
        ExpectClose(upright.Sweep.MinY, -2.0, "capsule sweep minY");
        ExpectClose(upright.Sweep.MaxY, 2.2, "capsule sweep maxY");

        double s = Math.Sqrt(0.5);
        Rotation quarterZ = new Rotation(0, 0, s, s);
        BoundaryResult sideways = BoundaryPredictor.Predict(Make(
            position: new Position(12, 0, 12),
            shape: capsule,
            velocity: default,
            orientation: quarterZ,
            cells: Cells((1, 1))));
        Expect(sideways.IsProven, "capsule sideways proven");
        ExpectClose(sideways.Sweep.MinX, 10.0, "capsule sideways minX");
        ExpectClose(sideways.Sweep.MaxX, 14.0, "capsule sideways maxX");
        ExpectClose(sideways.Sweep.MinY, -1.0, "capsule sideways minY");
        ExpectClose(sideways.Sweep.MaxY, 1.0, "capsule sideways maxY");

        Rotation eighthY = new Rotation(0, Math.Sin(Math.PI / 8.0), 0, Math.Cos(Math.PI / 8.0));
        ShapeConfig box2 = new ShapeConfig(ShapeKind.Box, default, new Position(2, 2, 2), 0, 0);
        BoundaryResult diagonalBox = BoundaryPredictor.Predict(Make(
            position: new Position(4, 0, 4),
            shape: box2,
            velocity: default,
            orientation: eighthY,
            cells: Cells((0, 0))));
        Expect(diagonalBox.IsProven, "rotated box proven");
        ExpectClose(diagonalBox.Sweep.MinX, 4.0 - Math.Sqrt(2.0), "rotated box minX");
        ExpectClose(diagonalBox.Sweep.MaxX, 4.0 + Math.Sqrt(2.0), "rotated box maxX");
        ExpectClose(diagonalBox.Sweep.MinZ, 4.0 - Math.Sqrt(2.0), "rotated box minZ");
        ExpectClose(diagonalBox.Sweep.MaxZ, 4.0 + Math.Sqrt(2.0), "rotated box maxZ");

        ShapeConfig offsetBox = new ShapeConfig(ShapeKind.Box, new Position(1, 0, 0), new Position(1, 1, 1), 0, 0);
        BoundaryResult rotatedCenter = BoundaryPredictor.Predict(Make(
            position: new Position(10, 0, 0),
            shape: offsetBox,
            velocity: default,
            orientation: QuarterTurnY(),
            cells: Cells((1, -1))));
        Expect(rotatedCenter.IsProven, "rotated local center proven");
        ExpectClose(rotatedCenter.Sweep.MinX, 9.5, "rotated center minX");
        ExpectClose(rotatedCenter.Sweep.MaxX, 10.5, "rotated center maxX");
        ExpectClose(rotatedCenter.Sweep.MinZ, -1.5, "rotated center minZ");
        ExpectClose(rotatedCenter.Sweep.MaxZ, -0.5, "rotated center maxZ");
    }

    private static void DiagonalSweepExtents()
    {
        BoundaryResult result = BoundaryPredictor.Predict(Make(
            position: new Position(2, 0, 4),
            velocity: new Position(1, 3, 0),
            worldLimit: 500,
            cells: Cells((0, 0))));
        Expect(result.IsProven && result.EffectiveHorizonTicks == 500, "diagonal translation stays covered to world limit");
        ExpectClose(result.Sweep.MinX, 1.5, "diagonal sweep minX");
        ExpectClose(result.Sweep.MaxX, 3.0, "diagonal sweep maxX");
        ExpectClose(result.Sweep.MinY, -0.5, "diagonal sweep minY");
        ExpectClose(result.Sweep.MaxY, 2.0, "diagonal sweep maxY");
        ExpectClose(result.Sweep.MinZ, 3.5, "diagonal sweep minZ");
        ExpectClose(result.Sweep.MaxZ, 4.5, "diagonal sweep maxZ");
    }

    private static void InvalidInputs()
    {
        BoundaryRequest good = Make(
            position: new Position(4, 0, 4),
            velocity: default,
            cells: Cells((0, 0)));
        BoundaryRequest[] bad =
        [
            good with { NowTick = -1 },
            good with { TicksPerSecond = 0 },
            good with { TicksPerSecond = -100 },
            good with { CellWidth = 0 },
            good with { CellWidth = -8 },
            good with { CellWidth = double.NaN },
            good with { CellWidth = double.PositiveInfinity },
            good with { Position = new Position(double.NaN, 0, 0) },
            good with { Position = new Position(0, double.PositiveInfinity, 0) },
            good with { Orientation = default },
            good with { Orientation = new Rotation(0, 0, 0, 2) },
            good with { Orientation = new Rotation(double.NaN, 0, 0, 1) },
            good with { Shape = new ShapeConfig(ShapeKind.Box, default, new Position(-1, 1, 1), 0, 0) },
            good with { Shape = new ShapeConfig(ShapeKind.Box, default, new Position(1, double.NaN, 1), 0, 0) },
            good with { Shape = new ShapeConfig(ShapeKind.Sphere, default, default, 0, 0) },
            good with { Shape = new ShapeConfig(ShapeKind.Sphere, default, default, -1, 0) },
            good with { Shape = new ShapeConfig(ShapeKind.Capsule, default, default, 1, 1) },
            good with { Shape = new ShapeConfig(ShapeKind.Capsule, default, default, 1, double.PositiveInfinity) },
            good with { Shape = new ShapeConfig((ShapeKind)99, default, new Position(1, 1, 1), 0, 0) },
            good with { Shape = new ShapeConfig(ShapeKind.Sphere, new Position(double.NaN, 0, 0), default, 1, 0) },
            good with { Plan = new MotionPlan(new Position(double.NaN, 0, 0), 100000, 1, MotionTrust.GuaranteedLinear) },
            good with { Plan = new MotionPlan(new Position(0, 0, double.PositiveInfinity), 100000, 1, MotionTrust.GuaranteedLinear) },
            good with { WorldLimitTicks = -1 },
            good with { Regions = new RegionLimits(-1, long.MaxValue, long.MaxValue) },
            good with { Regions = new RegionLimits(long.MaxValue, -1, long.MaxValue) },
            good with { Regions = new RegionLimits(long.MaxValue, long.MaxValue, -1) },
            good with { ExistingNextCheckTick = -1 }
        ];

        foreach (BoundaryRequest request in bad)
        {
            BoundaryResult result = BoundaryPredictor.Predict(request);
            ExpectUnprovable(result, BoundaryFailure.InvalidInput, request.NowTick, "invalid input");
        }
    }

    private static void OutOfRange()
    {
        BoundaryRequest huge = Make(
            position: new Position(1e20, 0, 4),
            velocity: default,
            cells: Cells((0, 0)));
        ExpectUnprovable(BoundaryPredictor.Predict(huge), BoundaryFailure.OutOfRange, 0, "cell index overflow");

        ShapeConfig hugeBox = new ShapeConfig(ShapeKind.Box, default, new Position(1e308, 1e308, 1e308), 0, 0);
        BoundaryRequest overflow = Make(
            position: new Position(1e308, 0, 0),
            shape: hugeBox,
            velocity: default,
            cells: Cells((0, 0)));
        ExpectUnprovable(BoundaryPredictor.Predict(overflow), BoundaryFailure.OutOfRange, 0, "shape extent overflow");

        BoundaryResult longHorizon = BoundaryPredictor.Predict(Make(
            now: 1,
            ticksPerSecond: 1,
            position: new Position(4, 0, 4),
            velocity: default,
            planUntil: long.MaxValue,
            worldLimit: long.MaxValue,
            cells: Cells((0, 0))));
        Expect(longHorizon.IsProven && longHorizon.NextCheckTick == long.MaxValue &&
            longHorizon.EffectiveHorizonTicks == long.MaxValue - 1, "long safe horizon caps at plan and tick range");
    }

    private static void NearIntegerAndHoleCounterexamples()
    {
        double justFaster = 2000000000.0 / 1999999999.0;
        BoundaryResult subTick = BoundaryPredictor.Predict(Make(
            position: new Position(0, 0, 0),
            velocity: new Position(justFaster, 0, 0),
            planUntil: 100000,
            worldLimit: 2000,
            cells: Cells((-1, -1), (-1, 0), (0, -1), (0, 0)),
            width: 1.0));
        Expect(subTick.IsProven && subTick.EffectiveHorizonTicks == 499 && subTick.NextCheckTick == 499,
            "near-integer below must floor conservatively to 499");
        Expect(subTick.Sweep.MaxX < 1.0, "near-integer below sweep stays inside registered edge");
        ExpectClose(subTick.Sweep.MaxX, 0.5 + justFaster * 0.499, "near-integer below sweep maxX", 1e-12);

        ShapeConfig narrowBox = new ShapeConfig(ShapeKind.Box, default, new Position(0.8, 1, 1), 0, 0);
        BoundaryResult hole = BoundaryPredictor.Predict(Make(
            position: new Position(7.2, 0, 0),
            shape: narrowBox,
            velocity: new Position(5, 0, 0),
            planUntil: 100000,
            worldLimit: 200,
            cells: Cells((0, -1), (0, 0), (1, -1)),
            width: 8.0));
        Expect(hole.IsProven && hole.EffectiveHorizonTicks == 79 && hole.NextCheckTick == 79,
            "hole entry with 79.99999999999989 tick boundary must floor to 79");
        Expect(hole.Sweep.MaxX < 8.0, "hole entry sweep does not cross registered boundary");
        ExpectClose(hole.Sweep.MaxX, 7.2 + 0.4 + 5.0 * 0.079, "hole entry sweep maxX", 1e-12);
    }

    private static int Main()
    {
        try
        {
            ZeroVelocity();
            NegativeDirections();
            DiagonalAndHole();
            FrontEdgeTangency();
            FrameCrossingThreshold();
            StrictestDeadlineAndExisting();
            PlanAndTrust();
            CoverageRules();
            ShapeExtents();
            DiagonalSweepExtents();
            NearIntegerAndHoleCounterexamples();
            InvalidInputs();
            OutOfRange();
            Console.WriteLine("A09 author self-test PASS checks=" + checks);
            return 0;
        }
        catch (Exception exception)
        {
            Console.Error.WriteLine(exception.Message);
            return 1;
        }
    }
}
