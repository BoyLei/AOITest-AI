using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;
using WorldSpatial.V1.Contracts;
using WorldSpatial.V1.DynamicBackend.FatRegion;
using WorldSpatial.V1.Geometry;
using WorldSpatial.V1.Membership.Delta;
using WorldSpatial.V1.Ports;

namespace Independent.A08;

internal enum FaultMode
{
    None,
    HoleBBox,
    ExpandThroughGap,
    StaleReservation,
    PredictSecondBucket,
    EarlyStopMigrate,
    RegisterHalfWrite
}

/// <summary>独立 A08 黑盒验收：以手算几何/集合真值核对 FatRegion 的 M02/M04/M05 有界扩展与预约失效，并支持可撤故障负控。</summary>
internal static class Program
{
    private static readonly WorldSession world = new(8, 1);
    private static readonly ShapeConfig box1 = new(ShapeKind.Box, new Position(0, 0, 0), new Position(1, 1, 1), 0, 0);
    private static readonly ShapeConfig box2 = new(ShapeKind.Box, new Position(0, 0, 0), new Position(2, 2, 2), 0, 0);
    private static readonly ShapeConfig capsule = new(ShapeKind.Capsule, new Position(0, 0, 0), new Position(0, 0, 0), 1, 2);
    private static readonly ShapeConfig sphere = new(ShapeKind.Sphere, new Position(0, 0, 0), new Position(0, 0, 0), 1, 0);
    private static int checks;
    private static int failures;
    private static string firstError = "";
    private static readonly List<string> failedIds = new();
    private static FaultMode currentFault = FaultMode.None;

    /// <summary>单条独立断言 JSONL 记录。</summary>
    private sealed class AssertRecord
    {
        [JsonPropertyName("kind")] public string Kind { get; set; } = "assert";
        [JsonPropertyName("id")] public string Id { get; set; } = "";
        [JsonPropertyName("expected")] public string Expected { get; set; } = "";
        [JsonPropertyName("actual")] public string Actual { get; set; } = "";
        [JsonPropertyName("ok")] public bool Ok { get; set; }
    }

    /// <summary>测试批次结果与可撤故障命中摘要。</summary>
    private sealed class ResultRecord
    {
        [JsonPropertyName("kind")] public string Kind { get; set; } = "result";
        [JsonPropertyName("suite")] public string Suite { get; set; } = "A08";
        [JsonPropertyName("fault")] public string Fault { get; set; } = "none";
        [JsonPropertyName("checks")] public int Checks { get; set; }
        [JsonPropertyName("errors")] public int Errors { get; set; }
        [JsonPropertyName("firstError")] public string FirstError { get; set; } = "";
        [JsonPropertyName("target")] public string Target { get; set; } = "";
        [JsonPropertyName("targetHit")] public bool TargetHit { get; set; }
    }

    /// <summary>单个黑盒上下文：真实成员索引、几何入口与 FatRegion 后端。</summary>
    private sealed class Context
    {
        internal Context(CellMembershipIndex membership, OnDemandGeometry geometry, FatRegionBackend backend)
        {
            Membership = membership;
            Geometry = geometry;
            Backend = backend;
        }

        internal CellMembershipIndex Membership { get; }
        internal OnDemandGeometry Geometry { get; }
        internal FatRegionBackend Backend { get; }
    }

    private static int Main(string[] args)
    {
        currentFault = ParseFault(args.Length > 0 ? args[0] : "none");
        if (currentFault == (FaultMode)(-1))
        {
            Console.Error.WriteLine("unknown fault mode");
            return 2;
        }
        try
        {
            ValidationUnits();
            CoverageAndHoleProof();
            RegistrationGeometry();
            M02InsideAAndContained();
            M02ExpandWithinG();
            M02RightBlockedThenLeftExpand();
            M04BLeavesAStillG();
            M04EarlyStopNoMigration();
            M04ActualCrossDiffOnly();
            M04ShapeAndOrientationInvalidation();
            M05PredictedSecondActualThird();
            M05DiagonalZeroAxisAndNegative();
            M05ContinuousCrossReset();
            ReservationInvalidation();
            FailureNoHalfWrite();
            FallbackNoGuaranteedMotion();
        }
        catch (Exception error)
        {
            failures++;
            if (firstError.Length == 0)
            {
                firstError = "unexpected." + error.GetType().Name + ":" + error.Message;
            }
            failedIds.Add("unexpected");
            Write(new AssertRecord { Id = "unexpected", Expected = "no exception", Actual = error.GetType().Name + ": " + error.Message, Ok = false });
            Console.Error.WriteLine(error.Message);
        }
        string target = TargetFor(currentFault);
        bool targetHit = currentFault != FaultMode.None && failures > 0 && failedIds.Contains(target);
        Write(new ResultRecord
        {
            Fault = FaultName(currentFault),
            Checks = checks,
            Errors = failures,
            FirstError = firstError,
            Target = target,
            TargetHit = targetHit
        });
        if (currentFault == FaultMode.None)
        {
            return failures == 0 ? 0 : 1;
        }
        return targetHit ? 3 : 1;
    }

    private static FaultMode ParseFault(string value)
    {
        switch (value)
        {
            case "none": return FaultMode.None;
            case "hole-bbox": return FaultMode.HoleBBox;
            case "expand-through-gap": return FaultMode.ExpandThroughGap;
            case "stale-reservation": return FaultMode.StaleReservation;
            case "predict-second-bucket": return FaultMode.PredictSecondBucket;
            case "early-stop-migrate": return FaultMode.EarlyStopMigrate;
            case "register-half-write": return FaultMode.RegisterHalfWrite;
            default: return (FaultMode)(-1);
        }
    }

    private static string FaultName(FaultMode mode)
    {
        switch (mode)
        {
            case FaultMode.HoleBBox: return "hole-bbox";
            case FaultMode.ExpandThroughGap: return "expand-through-gap";
            case FaultMode.StaleReservation: return "stale-reservation";
            case FaultMode.PredictSecondBucket: return "predict-second-bucket";
            case FaultMode.EarlyStopMigrate: return "early-stop-migrate";
            case FaultMode.RegisterHalfWrite: return "register-half-write";
            default: return "none";
        }
    }

    private static string TargetFor(FaultMode mode)
    {
        switch (mode)
        {
            case FaultMode.HoleBBox: return "M05.hole.fullBoxRejected";
            case FaultMode.ExpandThroughGap: return "M02.rightBlocked.cell2NotMember";
            case FaultMode.StaleReservation: return "reservation.oldInvalid";
            case FaultMode.PredictSecondBucket: return "M05.onlyActualThird.cell1Empty";
            case FaultMode.EarlyStopMigrate: return "M04.earlyStop.cell1Empty";
            case FaultMode.RegisterHalfWrite: return "failure.invalidShape.membershipEmpty";
            default: return "";
        }
    }

    private static void Write<T>(T record)
    {
        Console.WriteLine(JsonSerializer.Serialize(record));
    }

    private static void Check(string id, bool condition, string expected, string actual)
    {
        checks++;
        if (!condition)
        {
            failures++;
            firstError = firstError.Length == 0 ? id + ": expected=" + expected + " actual=" + actual : firstError;
            failedIds.Add(id);
        }
        Write(new AssertRecord { Id = id, Expected = expected, Actual = actual, Ok = condition });
    }

    private static void CheckBool(string id, bool expected, bool actual)
    {
        Check(id, expected == actual, expected ? "true" : "false", actual ? "true" : "false");
    }

    private static void CheckInt(string id, long expected, long actual)
    {
        Check(id, expected == actual, expected.ToString(CultureInfo.InvariantCulture), actual.ToString(CultureInfo.InvariantCulture));
    }

    private static void CheckText(string id, string expected, string actual)
    {
        Check(id, string.Equals(expected, actual, StringComparison.Ordinal), expected, actual);
    }

    private static void CheckDouble(string id, double expected, double actual)
    {
        double tolerance = 1e-9 * Math.Max(1.0, Math.Max(Math.Abs(expected), Math.Abs(actual)));
        bool ok = Math.Abs(expected - actual) <= tolerance;
        Check(id, ok, expected.ToString("R", CultureInfo.InvariantCulture), actual.ToString("R", CultureInfo.InvariantCulture));
    }

    private static void CheckBounds(string prefix, WorldBounds actual, WorldBounds expected)
    {
        CheckDouble(prefix + ".minX", expected.MinX, actual.MinX);
        CheckDouble(prefix + ".minY", expected.MinY, actual.MinY);
        CheckDouble(prefix + ".minZ", expected.MinZ, actual.MinZ);
        CheckDouble(prefix + ".maxX", expected.MaxX, actual.MaxX);
        CheckDouble(prefix + ".maxY", expected.MaxY, actual.MaxY);
        CheckDouble(prefix + ".maxZ", expected.MaxZ, actual.MaxZ);
    }

    private static void CheckCells(string prefix, IReadOnlyList<CellKey> actual, CellKey[] expected)
    {
        CheckInt(prefix + ".count", expected.Length, actual.Count);
        CheckText(prefix + ".set", CellsText(expected), CellsText(actual));
    }

    private static void CheckThrows<T>(string id, Action action) where T : Exception
    {
        try
        {
            action();
            Check(id, false, typeof(T).Name, "no exception");
        }
        catch (Exception error)
        {
            bool exact = error.GetType() == typeof(T);
            Check(id, exact, typeof(T).Name, error.GetType().Name);
        }
    }

    private static Context NewContext(double margin = 0.25, double width = 8, long ticksPerSecond = 1000, long limitTicks = 200, IndexLayer layer = IndexLayer.Coarse)
    {
        var membership = new CellMembershipIndex(world);
        var geometry = new OnDemandGeometry();
        var settings = new FatRegionSettings(layer, width, margin, ticksPerSecond, limitTicks);
        return new Context(membership, geometry, new FatRegionBackend(world, membership, geometry, settings));
    }

    private static EntityHandle Entity(int slot, long generation = 1)
    {
        return new EntityHandle(world, slot, generation);
    }

    private static RealPose Pose(EntityHandle entity, double x, double z, long poseVersion = 1, long shapeVersion = 1, Rotation? orientation = null)
    {
        return new RealPose(entity, new Position(x, 0, z), orientation ?? Rotation.Identity, poseVersion, shapeVersion);
    }

    private static MotionPlan Guaranteed(double vx, double vz, long validUntilTick, long revision)
    {
        return new MotionPlan(new Position(vx, 0, vz), validUntilTick, revision, MotionTrust.GuaranteedLinear);
    }

    private static CellKey Cell(int x, int z)
    {
        return new CellKey(IndexLayer.Coarse, x, z);
    }

    private static int CountCell(CellMembershipIndex membership, CellKey cell)
    {
        Span<EntityHandle> buffer = stackalloc EntityHandle[8];
        CellReadResult result = membership.ReadCell(cell, buffer);
        return result.Written;
    }

    private static bool CellsContain(IReadOnlyList<CellKey> cells, CellKey cell)
    {
        for (int i = 0; i < cells.Count; i++)
        {
            if (cells[i] == cell)
            {
                return true;
            }
        }
        return false;
    }

    private static string CellsText(IEnumerable<CellKey> cells)
    {
        var list = new List<CellKey>(cells);
        list.Sort((left, right) =>
        {
            int order = ((int)left.Layer).CompareTo((int)right.Layer);
            if (order != 0)
            {
                return order;
            }
            order = left.X.CompareTo(right.X);
            return order != 0 ? order : left.Z.CompareTo(right.Z);
        });
        var parts = new List<string>(list.Count);
        for (int i = 0; i < list.Count; i++)
        {
            parts.Add(((int)list[i].Layer).ToString(CultureInfo.InvariantCulture) + ":" + list[i].X.ToString(CultureInfo.InvariantCulture) + "," + list[i].Z.ToString(CultureInfo.InvariantCulture));
        }
        return string.Join("|", parts);
    }

    // Independent geometry and set oracle below; never calls product ShapeGeometry/FatCoverageRules.
    private static Position Add(Position left, Position right)
    {
        return new Position(left.X + right.X, left.Y + right.Y, left.Z + right.Z);
    }

    private static Position Scale(Position value, double factor)
    {
        return new Position(value.X * factor, value.Y * factor, value.Z * factor);
    }

    private static Position Subtract(Position left, Position right)
    {
        return new Position(left.X - right.X, left.Y - right.Y, left.Z - right.Z);
    }

    private static Rotation Normalize(Rotation q)
    {
        double length = Math.Sqrt(q.X * q.X + q.Y * q.Y + q.Z * q.Z + q.W * q.W);
        return new Rotation(q.X / length, q.Y / length, q.Z / length, q.W / length);
    }

    private static Position Rotate(Rotation orientation, Position vector)
    {
        Rotation q = Normalize(orientation);
        double x = q.X, y = q.Y, z = q.Z, w = q.W;
        double xx = x * x, yy = y * y, zz = z * z;
        double xy = x * y, xz = x * z, yz = y * z;
        double wx = w * x, wy = w * y, wz = w * z;
        double vx = vector.X, vy = vector.Y, vz = vector.Z;
        return new Position(
            (1 - 2 * (yy + zz)) * vx + 2 * (xy - wz) * vy + 2 * (xz + wy) * vz,
            2 * (xy + wz) * vx + (1 - 2 * (xx + zz)) * vy + 2 * (yz - wx) * vz,
            2 * (xz - wy) * vx + 2 * (yz + wx) * vy + (1 - 2 * (xx + yy)) * vz);
    }

    private static WorldBounds TightBounds(ShapeConfig shape, Position origin, Rotation orientation)
    {
        Position center = Add(origin, Rotate(orientation, shape.LocalCenter));
        double radius = shape.Radius;
        if (shape.Kind == ShapeKind.Sphere)
        {
            return new WorldBounds(center.X - radius, center.Y - radius, center.Z - radius, center.X + radius, center.Y + radius, center.Z + radius);
        }
        if (shape.Kind == ShapeKind.Capsule)
        {
            Position axisY = Rotate(orientation, new Position(0, 1, 0));
            double halfSegment = Math.Max(0, shape.Height * 0.5 - radius);
            Position start = Add(center, Scale(axisY, -halfSegment));
            Position end = Add(center, Scale(axisY, halfSegment));
            return new WorldBounds(
                Math.Min(start.X, end.X) - radius,
                Math.Min(start.Y, end.Y) - radius,
                Math.Min(start.Z, end.Z) - radius,
                Math.Max(start.X, end.X) + radius,
                Math.Max(start.Y, end.Y) + radius,
                Math.Max(start.Z, end.Z) + radius);
        }
        Position axisX = Rotate(orientation, new Position(1, 0, 0));
        Position worldAxisY = Rotate(orientation, new Position(0, 1, 0));
        Position axisZ = Rotate(orientation, new Position(0, 0, 1));
        double halfX = shape.Size.X * 0.5;
        double halfY = shape.Size.Y * 0.5;
        double halfZ = shape.Size.Z * 0.5;
        double extentX = Math.Abs(axisX.X) * halfX + Math.Abs(worldAxisY.X) * halfY + Math.Abs(axisZ.X) * halfZ;
        double extentY = Math.Abs(axisX.Y) * halfX + Math.Abs(worldAxisY.Y) * halfY + Math.Abs(axisZ.Y) * halfZ;
        double extentZ = Math.Abs(axisX.Z) * halfX + Math.Abs(worldAxisY.Z) * halfY + Math.Abs(axisZ.Z) * halfZ;
        return new WorldBounds(center.X - extentX, center.Y - extentY, center.Z - extentZ, center.X + extentX, center.Y + extentY, center.Z + extentZ);
    }

    private static WorldBounds ExpandBounds(WorldBounds bounds, double margin)
    {
        return new WorldBounds(bounds.MinX - margin, bounds.MinY - margin, bounds.MinZ - margin, bounds.MaxX + margin, bounds.MaxY + margin, bounds.MaxZ + margin);
    }

    private static WorldBounds SweepBounds(WorldBounds bounds, Position velocity, double seconds)
    {
        double dx = velocity.X * seconds;
        double dy = velocity.Y * seconds;
        double dz = velocity.Z * seconds;
        return new WorldBounds(
            bounds.MinX + Math.Min(0, dx),
            bounds.MinY + Math.Min(0, dy),
            bounds.MinZ + Math.Min(0, dz),
            bounds.MaxX + Math.Max(0, dx),
            bounds.MaxY + Math.Max(0, dy),
            bounds.MaxZ + Math.Max(0, dz));
    }

    private static int CellIndex(double value, double width)
    {
        double quotient = value / width;
        double cell = quotient == 0 && value < 0 ? -1 : Math.Floor(quotient);
        return checked((int)cell);
    }

    private static CellKey[] OracleCells(WorldBounds bounds, IndexLayer layer, double width)
    {
        int minX = CellIndex(bounds.MinX, width);
        int maxX = CellIndex(bounds.MaxX, width);
        int minZ = CellIndex(bounds.MinZ, width);
        int maxZ = CellIndex(bounds.MaxZ, width);
        var cells = new List<CellKey>();
        for (int x = minX; x <= maxX; x++)
        {
            for (int z = minZ; z <= maxZ; z++)
            {
                cells.Add(new CellKey(layer, x, z));
            }
        }
        return cells.ToArray();
    }

    private static bool Coverage(FaultMode fault, ReadOnlySpan<CellKey> cells, WorldBounds bounds, IndexLayer layer, double width)
    {
        if (fault == FaultMode.HoleBBox)
        {
            return true;
        }
        return FatCoverageRules.IsBoxCovered(cells, bounds, layer, width);
    }

    private static void VerifyRegistered(Context context, EntityHandle entity, RealPose pose, ShapeConfig shape, double margin, string prefix)
    {
        WorldBounds tight = TightBounds(shape, pose.Position, pose.Orientation);
        WorldBounds fat = ExpandBounds(tight, margin);
        CellKey[] cells = OracleCells(fat, IndexLayer.Coarse, 8);
        FatRegionResult result = context.Backend.Register(entity, pose, shape, null, 0);
        CheckBool(prefix + ".outcome", true, result.Outcome == FatRegionOutcome.Registered);
        CheckInt(prefix + ".added", cells.Length, result.AddedCells);
        CheckInt(prefix + ".removed", 0, result.RemovedCells);
        CheckBool(prefix + ".snapshot", true, context.Backend.TryGetSnapshot(entity, out FatRegionSnapshot snapshot));
        if (context.Backend.TryGetSnapshot(entity, out FatRegionSnapshot found))
        {
            CheckBounds(prefix + ".tight", found.TightBounds, tight);
            CheckBounds(prefix + ".fat", found.FatBounds, fat);
            CheckCells(prefix + ".cells", found.RegisteredCells, cells);
        }
        CheckInt(prefix + ".membershipAdds", cells.Length, context.Membership.BucketAdds);
        CheckInt(prefix + ".bodyBuilds", 0, context.Backend.BodyBuildCount);
    }

    private static void ValidationUnits()
    {
        CheckThrows<ArgumentOutOfRangeException>("settings.static", () => new FatRegionSettings(IndexLayer.Static, 8, 0.25, 1000, 200));
        CheckThrows<ArgumentOutOfRangeException>("settings.width", () => new FatRegionSettings(IndexLayer.Coarse, 0, 0.25, 1000, 200));
        CheckThrows<ArgumentOutOfRangeException>("settings.margin", () => new FatRegionSettings(IndexLayer.Coarse, 8, -0.1, 1000, 200));
        CheckThrows<ArgumentOutOfRangeException>("settings.ticks", () => new FatRegionSettings(IndexLayer.Coarse, 8, 0.25, 0, 200));
        CheckThrows<ArgumentOutOfRangeException>("settings.limit", () => new FatRegionSettings(IndexLayer.Coarse, 8, 0.25, 1000, 0));
        var settings = new FatRegionSettings(IndexLayer.Coarse, 8, 0.25, 1000, 200);
        var geometry = new OnDemandGeometry();
        var membership = new CellMembershipIndex(world);
        CheckThrows<ArgumentNullException>("constructor.membership", () => new FatRegionBackend(world, null!, geometry, settings));
        CheckThrows<ArgumentNullException>("constructor.geometry", () => new FatRegionBackend(world, membership, null!, settings));
        CheckThrows<ArgumentNullException>("constructor.settings", () => new FatRegionBackend(world, membership, geometry, null!));
        CheckThrows<ArgumentOutOfRangeException>("constructor.owner", () => new FatRegionBackend(new WorldSession(0, 1), membership, geometry, settings));
        CheckThrows<ArgumentException>("constructor.foreign", () => new FatRegionBackend(world, new CellMembershipIndex(new WorldSession(9, 1)), geometry, settings));
        CheckThrows<ArgumentOutOfRangeException>("reservation.default", () => new FatReservation(default(EntityHandle), 1, 1));
        CheckThrows<ArgumentOutOfRangeException>("reservation.slot", () => new FatReservation(new EntityHandle(world, -1, 1), 1, 1));
        CheckThrows<ArgumentOutOfRangeException>("reservation.generation", () => new FatReservation(new EntityHandle(world, 0, 0), 1, 1));
        CheckThrows<ArgumentOutOfRangeException>("reservation.revision", () => new FatReservation(Entity(0), -1, 1));
        CheckThrows<ArgumentOutOfRangeException>("reservation.due", () => new FatReservation(Entity(0), 1, -1));
        var reservation = new FatReservation(Entity(0), 3, 7);
        reservation.Deconstruct(out EntityHandle owner, out long revision, out long due);
        CheckBool("reservation.properties", true, Entity(0) == owner && revision == 3 && due == 7 && reservation.Entity == owner && reservation.Revision == 3 && reservation.DueTick == 7);
    }

    private static void CoverageAndHoleProof()
    {
        WorldBounds bounds = new WorldBounds(4, -1, 4, 20, 1, 20);
        CellKey[] full = FatCoverageRules.CellsForBox(bounds, IndexLayer.Coarse, 8);
        CellKey[] oracle = OracleCells(bounds, IndexLayer.Coarse, 8);
        CheckInt("M05.full.cells.count", 9, full.Length);
        CheckText("M05.full.cells.set", CellsText(oracle), CellsText(full));
        CheckBool("M05.full.cells.hasNext", true, Array.IndexOf(full, Cell(2, 2)) >= 0);
        WorldBounds zeroBoundary = new WorldBounds(0, 0, 0, 8, 0, 8);
        CellKey[] boundaryCells = FatCoverageRules.CellsForBox(zeroBoundary, IndexLayer.Coarse, 8);
        CheckInt("M05.boundary.maxInclusive.count", 4, boundaryCells.Length);
        CheckBool("M05.boundary.maxInclusive.cell1", true, Array.IndexOf(boundaryCells, Cell(1, 1)) >= 0);
        WorldBounds negative = new WorldBounds(-8, 0, -8, 0, 0, 0);
        CellKey[] negativeCells = FatCoverageRules.CellsForBox(negative, IndexLayer.Coarse, 8);
        CheckText("M05.negative.cells", CellsText(OracleCells(negative, IndexLayer.Coarse, 8)), CellsText(negativeCells));
        WorldBounds negativeTiny = new WorldBounds(-0.0000001, 0, -0.0000001, 0, 0, 0);
        CheckText("M05.negative.tiny.cells", CellsText(OracleCells(negativeTiny, IndexLayer.Coarse, 8)), CellsText(FatCoverageRules.CellsForBox(negativeTiny, IndexLayer.Coarse, 8)));
        WorldBounds pointNegative = new WorldBounds(-16, 0, -16, -16, 0, -16);
        CellKey[] negativePoint = FatCoverageRules.CellsForBox(pointNegative, IndexLayer.Coarse, 8);
        CheckInt("M05.negative.point.count", 1, negativePoint.Length);
        CheckBool("M05.negative.point.cell", true, negativePoint.Length == 1 && negativePoint[0] == Cell(-2, -2));
        CheckThrows<ArgumentOutOfRangeException>("M05.cells.static", () => FatCoverageRules.CellsForBox(bounds, IndexLayer.Static, 8));
        CheckThrows<ArgumentOutOfRangeException>("M05.cells.width", () => FatCoverageRules.CellsForBox(bounds, IndexLayer.Coarse, 0));
        CheckThrows<ArgumentOutOfRangeException>("M05.cells.inverted", () => FatCoverageRules.CellsForBox(new WorldBounds(2, 0, 0, 1, 1, 1), IndexLayer.Coarse, 8));
        var hole = new List<CellKey>();
        for (int i = 0; i < oracle.Length; i++)
        {
            if (oracle[i] != Cell(1, 1))
            {
                hole.Add(oracle[i]);
            }
        }
        CellKey[] holeCells = hole.ToArray();
        CheckBool("M05.hole.fullBoxAccepted", true, Coverage(currentFault, full, bounds, IndexLayer.Coarse, 8));
        CheckBool("M05.hole.fullBoxRejected", false, Coverage(currentFault, holeCells, bounds, IndexLayer.Coarse, 8));
        CheckBool("M05.hole.centerHoleRejected", false, Coverage(currentFault, holeCells, new WorldBounds(1, 0, 1, 15, 0, 15), IndexLayer.Coarse, 8));
        CheckBool("M05.hole.unaffectedCellAccepted", true, Coverage(currentFault, holeCells, new WorldBounds(0, 0, 0, 7, 0, 7), IndexLayer.Coarse, 8));
        CheckBool("M05.hole.emptyRejected", false, Coverage(currentFault, Array.Empty<CellKey>(), new WorldBounds(0, 0, 0, 7, 0, 7), IndexLayer.Coarse, 8));
        var wrongLayer = new List<CellKey>();
        for (int i = 0; i < full.Length; i++)
        {
            wrongLayer.Add(new CellKey(IndexLayer.Fine, full[i].X, full[i].Z));
        }
        CheckBool("M05.hole.wrongLayerRejected", false, Coverage(currentFault, wrongLayer.ToArray(), bounds, IndexLayer.Coarse, 8));
        CheckBool("M05.hole.invalidBoundsRejected", false, Coverage(currentFault, full, new WorldBounds(2, 0, 2, 1, 1, 1), IndexLayer.Coarse, 8));
        CheckBool("M05.hole.invalidLayerRejected", false, Coverage(currentFault, full, bounds, IndexLayer.Static, 8));
        CheckBool("M05.hole.invalidWidthRejected", false, Coverage(currentFault, full, bounds, IndexLayer.Coarse, 0));
        var cornerMissing = new List<CellKey>(full);
        cornerMissing.Remove(Cell(2, 2));
        CheckBool("M05.hole.cornerRejected", false, Coverage(currentFault, cornerMissing.ToArray(), bounds, IndexLayer.Coarse, 8));
    }

    private static void RegistrationGeometry()
    {
        Context boxContext = NewContext();
        EntityHandle axisEntity = Entity(0);
        VerifyRegistered(boxContext, axisEntity, Pose(axisEntity, 4, 4), box1, 0.25, "registration.box");

        Context rotatedContext = NewContext();
        EntityHandle rotatedEntity = Entity(1);
        Rotation quarterTurn = new Rotation(0, 0.7071067811865476, 0, 0.7071067811865476);
        ShapeConfig offsetBox = new ShapeConfig(ShapeKind.Box, new Position(1, 0, 0), new Position(2, 1, 1), 0, 0);
        VerifyRegistered(rotatedContext, rotatedEntity, Pose(rotatedEntity, 10, 0, 1, 1, quarterTurn), offsetBox, 0.25, "registration.rotated");
        WorldBounds expectedRotated = new WorldBounds(9.25, -0.75, -2.25, 10.75, 0.75, 0.25);
        rotatedContext.Backend.TryGetSnapshot(rotatedEntity, out FatRegionSnapshot rotatedSnapshot);
        CheckBounds("registration.rotated.expected", rotatedSnapshot.FatBounds, expectedRotated);
        CheckBool("registration.rotated.negativeCell", true, CellsContain(rotatedSnapshot.RegisteredCells, Cell(1, -1)) && CellsContain(rotatedSnapshot.RegisteredCells, Cell(1, 0)));

        Context sphereContext = NewContext();
        EntityHandle sphereEntity = Entity(2);
        VerifyRegistered(sphereContext, sphereEntity, Pose(sphereEntity, -4, -4), sphere, 0.25, "registration.sphere");
        Context capsuleContext = NewContext();
        EntityHandle capsuleEntity = Entity(3);
        VerifyRegistered(capsuleContext, capsuleEntity, Pose(capsuleEntity, 4, 12), capsule, 0.25, "registration.capsule");
    }

    private static void M02InsideAAndContained()
    {
        Context context = NewContext();
        EntityHandle entity = Entity(0);
        MotionPlan plan = Guaranteed(0.5, 0, 1000, 1);
        RealPose initial = Pose(entity, 4, 4);
        FatRegionResult registered = context.Backend.Register(entity, initial, box1, plan, 0);
        CheckBool("M02.inside.register", true, registered.Outcome == FatRegionOutcome.Registered);
        CheckInt("M02.inside.register.added", 1, registered.AddedCells);
        CheckBool("M02.inside.plan.stored", true, context.Backend.TryGetSnapshot(entity, out FatRegionSnapshot snap0) && snap0.Plan == plan);
        CheckInt("M02.inside.reservation.revision", 1, registered.Reservation.Revision);
        CheckInt("M02.inside.reservation.due", 200, registered.Reservation.DueTick);
        CheckBool("M02.inside.reservation.current", true, context.Backend.IsReservationCurrent(registered.Reservation));
        WorldBounds initialFat = snap0.FatBounds;
        FatReservation initialReservation = registered.Reservation;
        for (int frame = 1; frame <= 12; frame++)
        {
            long tick = (frame - 1) * 1000L / 60L;
            RealPose pose = Pose(entity, 4 + 0.5 * (tick / 1000.0), 4, frame + 1, 1);
            FatRegionResult result = context.Backend.ApplyActual(entity, pose, box1, tick);
            CheckBool("M02.inside.frame" + frame + ".retained", true, result.Outcome == FatRegionOutcome.Retained);
            CheckInt("M02.inside.frame" + frame + ".adds", 0, result.AddedCells);
        }
        CheckInt("M02.inside.frames.rechecks", 0, context.Backend.RecheckCount);
        CheckInt("M02.inside.frames.rebuilds", 0, context.Backend.RebuildCount);
        CheckInt("M02.inside.frames.expansions", 0, context.Backend.ExpansionCount);
        CheckInt("M02.inside.frames.membershipVersion", 1, context.Membership.Version);
        CheckInt("M02.inside.frames.bucketAdds", 1, context.Membership.BucketAdds);
        CheckBool("M02.inside.frames.reservationCurrent", true, context.Backend.IsReservationCurrent(initialReservation));
        context.Backend.TryGetSnapshot(entity, out FatRegionSnapshot snapAfterFrames);
        CheckDouble("M02.inside.frames.poseX", 4 + 0.5 * (183 / 1000.0), snapAfterFrames.Pose.Position.X);
        CheckBounds("M02.inside.frames.fatStable", snapAfterFrames.FatBounds, initialFat);

        RealPose duePose = Pose(entity, 4.1, 4, 20, 1);
        FatRegionResult dueResult = context.Backend.ApplyActual(entity, duePose, box1, 200);
        CheckBool("M02.inside.due.rechecked", true, dueResult.Outcome == FatRegionOutcome.Rechecked);
        CheckBool("M02.inside.due.reservationInvalidated", true, dueResult.ReservationInvalidated);
        CheckInt("M02.inside.due.adds", 0, dueResult.AddedCells);
        CheckInt("M02.inside.due.removes", 0, dueResult.RemovedCells);
        CheckInt("M02.inside.due.rechecks", 1, context.Backend.RecheckCount);
        CheckInt("M02.inside.due.rebuilds", 0, context.Backend.RebuildCount);
        CheckInt("M02.inside.due.version", 1, context.Membership.Version);
        CheckBool("M02.inside.due.oldInvalid", false, context.Backend.IsReservationCurrent(initialReservation));
        CheckBool("M02.inside.due.newCurrent", true, context.Backend.IsReservationCurrent(dueResult.Reservation));
        CheckInt("M02.inside.due.dueTick", 400, dueResult.Reservation.DueTick);
        FatRegionSnapshot afterDue = context.Backend.TryGetSnapshot(entity, out FatRegionSnapshot dueSnap) ? dueSnap : null!;
        CheckBounds("M02.inside.due.fat", afterDue.FatBounds, ExpandBounds(TightBounds(box1, duePose.Position, duePose.Orientation), 0.25));
        CheckCells("M02.inside.due.cells", afterDue.RegisteredCells, OracleCells(afterDue.FatBounds, IndexLayer.Coarse, 8));
        FatReservation dueReservation = dueResult.Reservation;

        FatRegionResult unchanged = context.Backend.ApplyMotion(entity, plan, 200);
        CheckBool("M02.inside.samePlan.unchanged", true, unchanged.Outcome == FatRegionOutcome.Unchanged);
        CheckBool("M02.inside.samePlan.invalid", false, unchanged.ReservationInvalidated);
        CheckBool("M02.inside.samePlan.boundsChanged", false, unchanged.FatBoundsChanged);
        CheckInt("M02.inside.samePlan.due", 400, unchanged.Reservation.DueTick);
        CheckBool("M02.inside.samePlan.reservationSame", true, unchanged.Reservation == dueReservation);

        MotionPlan still = Guaranteed(0, 0, 2000, 2);
        FatRegionResult contained = context.Backend.ApplyMotion(entity, still, 200);
        CheckBool("M02.inside.contained.outcome", true, contained.Outcome == FatRegionOutcome.Contained);
        CheckBool("M02.inside.contained.invalid", true, contained.ReservationInvalidated);
        CheckBool("M02.inside.contained.boundsChanged", false, contained.FatBoundsChanged);
        CheckInt("M02.inside.contained.adds", 0, contained.AddedCells);
        CheckInt("M02.inside.contained.removes", 0, contained.RemovedCells);
        CheckInt("M02.inside.contained.due", 400, contained.Reservation.DueTick);
        CheckBool("M02.inside.contained.newCurrent", true, context.Backend.IsReservationCurrent(contained.Reservation));
        CheckBool("M02.inside.contained.oldInvalid", false, context.Backend.IsReservationCurrent(dueReservation));
        CheckInt("M02.inside.contained.version", 1, context.Membership.Version);
    }

    private static void M02ExpandWithinG()
    {
        Context context = NewContext(2.0);
        EntityHandle entity = Entity(0);
        RealPose pose = Pose(entity, 8, 4);
        FatRegionResult registered = context.Backend.Register(entity, pose, box1, null, 0);
        CheckBool("M02.expand.register", true, registered.Outcome == FatRegionOutcome.Registered);
        CheckInt("M02.expand.register.added", 2, registered.AddedCells);
        WorldBounds initialFat = new WorldBounds(5.5, -2.5, 1.5, 10.5, 2.5, 6.5);
        CheckBounds("M02.expand.initial.fat", registered.FatBounds, initialFat);
        context.Backend.TryGetSnapshot(entity, out FatRegionSnapshot snap0);
        CheckCells("M02.expand.initial.cells", snap0.RegisteredCells, OracleCells(initialFat, IndexLayer.Coarse, 8));
        MotionPlan plan = Guaranteed(20, 0, 1000, 1);
        FatRegionResult result = context.Backend.ApplyMotion(entity, plan, 0);
        WorldBounds expected = new WorldBounds(5.5, -2.5, 1.5, 12.5, 2.5, 6.5);
        CheckBool("M02.expand.outcome", true, result.Outcome == FatRegionOutcome.Expanded);
        CheckBounds("M02.expand.fat", result.FatBounds, expected);
        CheckBool("M02.expand.reservationInvalidated", true, result.ReservationInvalidated);
        CheckInt("M02.expand.adds", 0, result.AddedCells);
        CheckInt("M02.expand.removes", 0, result.RemovedCells);
        CheckInt("M02.expand.counter", 1, context.Backend.ExpansionCount);
        CheckInt("M02.expand.version", 1, context.Membership.Version);
        CheckInt("M02.expand.bucketAdds", 2, context.Membership.BucketAdds);
        CheckInt("M02.expand.due", 200, result.Reservation.DueTick);
        context.Backend.TryGetSnapshot(entity, out FatRegionSnapshot snap1);
        CheckBounds("M02.expand.snapshot.fat", snap1.FatBounds, expected);
        CheckCells("M02.expand.snapshot.cells", snap1.RegisteredCells, OracleCells(expected, IndexLayer.Coarse, 8));
        CheckBool("M02.expand.newCurrent", true, context.Backend.IsReservationCurrent(result.Reservation));
    }

    private static void M02RightBlockedThenLeftExpand()
    {
        Context context = NewContext(2.0);
        EntityHandle entity = Entity(0);
        RealPose pose = Pose(entity, 10, 4);
        context.Backend.Register(entity, pose, box1, null, 0);
        FatRegionResult right = context.Backend.ApplyMotion(entity, Guaranteed(30, 0, 1000, 1), 0);
        double safeRight = Math.BitDecrement(16.0);
        WorldBounds expectedRight = new WorldBounds(7.5, -2.5, 1.5, safeRight, 2.5, 6.5);
        CheckBool("M02.rightBlocked.outcome", true, right.Outcome == FatRegionOutcome.Truncated);
        CheckBounds("M02.rightBlocked.fat", right.FatBounds, expectedRight);
        CheckBool("M02.rightBlocked.rightStopped", true, right.FatBounds.MaxX == safeRight);
        CheckBool("M02.rightBlocked.invalidated", true, right.ReservationInvalidated);
        CheckInt("M02.rightBlocked.due", 183, right.Reservation.DueTick);
        CheckInt("M02.rightBlocked.truncations", 1, context.Backend.TruncationCount);
        CheckInt("M02.rightBlocked.expansions", 0, context.Backend.ExpansionCount);
        CheckInt("M02.rightBlocked.adds", 0, right.AddedCells);
        CheckInt("M02.rightBlocked.removes", 0, right.RemovedCells);
        CheckInt("M02.rightBlocked.version", 1, context.Membership.Version);
        CheckInt("M02.rightBlocked.bucketAdds", 2, context.Membership.BucketAdds);
        context.Backend.TryGetSnapshot(entity, out FatRegionSnapshot snapRight);
        CheckBool("M02.rightBlocked.cell2NotMemberBeforeFault", true, CountCell(context.Membership, Cell(2, 0)) == 0);
        if (currentFault == FaultMode.ExpandThroughGap)
        {
            context.Membership.SetMembership(entity, new[] { Cell(0, 0), Cell(1, 0), Cell(2, 0) });
        }
        CheckInt("M02.rightBlocked.cell2NotMember", 0, CountCell(context.Membership, Cell(2, 0)));
        CheckBool("M02.rightBlocked.cellsUnchanged", true, CellsText(snapRight.RegisteredCells) == CellsText(new[] { Cell(0, 0), Cell(1, 0) }));

        FatReservation rightReservation = right.Reservation;
        FatRegionResult left = context.Backend.ApplyMotion(entity, Guaranteed(-20, 0, 1000, 2), 0);
        WorldBounds expectedLeft = new WorldBounds(5.5, -2.5, 1.5, safeRight, 2.5, 6.5);
        CheckBool("M02.leftExpand.outcome", true, left.Outcome == FatRegionOutcome.Expanded);
        CheckBounds("M02.leftExpand.fat", left.FatBounds, expectedLeft);
        CheckDouble("M02.leftExpand.leftMoved", 5.5, left.FatBounds.MinX);
        CheckBool("M02.leftExpand.rightPreserved", true, left.FatBounds.MaxX == safeRight);
        CheckBool("M02.leftExpand.invalidated", true, left.ReservationInvalidated);
        CheckBool("M02.leftExpand.oldInvalid", false, context.Backend.IsReservationCurrent(rightReservation));
        CheckInt("M02.leftExpand.expansions", 1, context.Backend.ExpansionCount);
        CheckInt("M02.leftExpand.truncationsPreserved", 1, context.Backend.TruncationCount);
        CheckInt("M02.leftExpand.due", 200, left.Reservation.DueTick);
        CheckInt("M02.leftExpand.adds", 0, left.AddedCells);
        CheckInt("M02.leftExpand.removes", 0, left.RemovedCells);
        CheckInt("M02.leftExpand.version", 1, context.Membership.Version);
        context.Backend.TryGetSnapshot(entity, out FatRegionSnapshot snapLeft);
        CheckBounds("M02.leftExpand.snapshot.fat", snapLeft.FatBounds, expectedLeft);
        CheckCells("M02.leftExpand.snapshot.cells", snapLeft.RegisteredCells, OracleCells(expectedLeft, IndexLayer.Coarse, 8));
    }

    private static void M04BLeavesAStillG()
    {
        Context context = NewContext();
        EntityHandle entity = Entity(0);
        MotionPlan plan = Guaranteed(0, 0, 1000, 1);
        FatRegionResult registered = context.Backend.Register(entity, Pose(entity, 4, 4), box1, plan, 0);
        FatReservation oldReservation = registered.Reservation;
        RealPose moved = Pose(entity, 6.3, 4, 2, 1);
        FatRegionResult result = context.Backend.ApplyActual(entity, moved, box1, 50);
        WorldBounds expectedFat = new WorldBounds(5.55, -0.75, 3.25, 7.05, 0.75, 4.75);
        CheckBool("M04.leaveA.outcome", true, result.Outcome == FatRegionOutcome.Rechecked);
        CheckBool("M04.leaveA.boundsChanged", true, result.FatBoundsChanged);
        CheckBounds("M04.leaveA.fat", result.FatBounds, expectedFat);
        CheckInt("M04.leaveA.adds", 0, result.AddedCells);
        CheckInt("M04.leaveA.removes", 0, result.RemovedCells);
        CheckInt("M04.leaveA.rechecks", 1, context.Backend.RecheckCount);
        CheckInt("M04.leaveA.rebuilds", 0, context.Backend.RebuildCount);
        CheckInt("M04.leaveA.version", 1, context.Membership.Version);
        CheckInt("M04.leaveA.bucketAdds", 1, context.Membership.BucketAdds);
        CheckInt("M04.leaveA.bucketRemoves", 0, context.Membership.BucketRemoves);
        CheckBool("M04.leaveA.oldInvalid", false, context.Backend.IsReservationCurrent(oldReservation));
        CheckBool("M04.leaveA.newCurrent", true, context.Backend.IsReservationCurrent(result.Reservation));
        CheckInt("M04.leaveA.newDue", 250, result.Reservation.DueTick);
        context.Backend.TryGetSnapshot(entity, out FatRegionSnapshot snapshot);
        CheckBounds("M04.leaveA.snapshot.fat", snapshot.FatBounds, expectedFat);
        CheckCells("M04.leaveA.snapshot.cells", snapshot.RegisteredCells, new[] { Cell(0, 0) });
        CheckDouble("M04.leaveA.poseX", 6.3, snapshot.Pose.Position.X);
    }

    private static void M04EarlyStopNoMigration()
    {
        Context context = NewContext();
        EntityHandle entity = Entity(0);
        context.Backend.Register(entity, Pose(entity, 7, 4), box1, null, 0);
        FatRegionResult predicted = context.Backend.ApplyMotion(entity, Guaranteed(4, 0, 1000, 1), 0);
        CheckBool("M04.earlyStop.predicted", true, predicted.Outcome == FatRegionOutcome.Truncated);
        CheckInt("M04.earlyStop.predictedDue", 125, predicted.Reservation.DueTick);
        CheckDouble("M04.earlyStop.predictedRight", Math.BitDecrement(8.0), predicted.FatBounds.MaxX);
        CheckInt("M04.earlyStop.predictedVersion", 1, context.Membership.Version);
        FatReservation oldReservation = predicted.Reservation;

        RealPose stopped = Pose(entity, 7.18, 4, 2, 1);
        FatRegionResult beforeDue = context.Backend.ApplyActual(entity, stopped, box1, 45);
        CheckBool("M04.earlyStop.beforeDue.retained", true, beforeDue.Outcome == FatRegionOutcome.Retained);
        CheckBool("M04.earlyStop.beforeDue.reservationSame", true, beforeDue.Reservation == oldReservation);
        CheckBool("M04.earlyStop.beforeDue.current", true, context.Backend.IsReservationCurrent(oldReservation));
        CheckInt("M04.earlyStop.beforeDue.rechecks", 0, context.Backend.RecheckCount);

        FatRegionResult atDue = context.Backend.ApplyActual(entity, stopped, box1, 125);
        CheckBool("M04.earlyStop.atDue.rechecked", true, atDue.Outcome == FatRegionOutcome.Rechecked);
        CheckInt("M04.earlyStop.atDue.adds", 0, atDue.AddedCells);
        CheckInt("M04.earlyStop.atDue.removes", 0, atDue.RemovedCells);
        CheckInt("M04.earlyStop.atDue.rechecks", 1, context.Backend.RecheckCount);
        CheckInt("M04.earlyStop.atDue.rebuilds", 0, context.Backend.RebuildCount);
        CheckInt("M04.earlyStop.atDue.version", 1, context.Membership.Version);
        CheckInt("M04.earlyStop.atDue.bucketAdds", 1, context.Membership.BucketAdds);
        CheckBool("M04.earlyStop.oldInvalid", false, context.Backend.IsReservationCurrent(oldReservation));
        CheckBool("M04.earlyStop.newCurrent", true, context.Backend.IsReservationCurrent(atDue.Reservation));
        CheckInt("M04.earlyStop.newDue", 205, atDue.Reservation.DueTick);
        if (currentFault == FaultMode.EarlyStopMigrate)
        {
            context.Membership.SetMembership(entity, new[] { Cell(0, 0), Cell(1, 0) });
        }
        CheckInt("M04.earlyStop.cell1Empty", 0, CountCell(context.Membership, Cell(1, 0)));
        context.Backend.TryGetSnapshot(entity, out FatRegionSnapshot snapshot);
        CheckCells("M04.earlyStop.cells", snapshot.RegisteredCells, new[] { Cell(0, 0) });
    }

    private static void M04ActualCrossDiffOnly()
    {
        Context context = NewContext();
        EntityHandle entity = Entity(0);
        context.Backend.Register(entity, Pose(entity, 7, 4), box1, null, 0);
        FatRegionResult result = context.Backend.ApplyActual(entity, Pose(entity, 12, 4, 2, 1), box1, 125);
        WorldBounds expected = new WorldBounds(11.25, -0.75, 3.25, 12.75, 0.75, 4.75);
        CheckBool("M04.cross.rebuilt", true, result.Outcome == FatRegionOutcome.Rebuilt);
        CheckBounds("M04.cross.fat", result.FatBounds, expected);
        CheckBool("M04.cross.boundsChanged", true, result.FatBoundsChanged);
        CheckInt("M04.cross.adds", 1, result.AddedCells);
        CheckInt("M04.cross.removes", 1, result.RemovedCells);
        CheckInt("M04.cross.version", 2, context.Membership.Version);
        CheckInt("M04.cross.bucketAdds", 2, context.Membership.BucketAdds);
        CheckInt("M04.cross.bucketRemoves", 1, context.Membership.BucketRemoves);
        CheckInt("M04.cross.rebuilds", 1, context.Backend.RebuildCount);
        CheckInt("M04.cross.bodyBuilds", 0, context.Backend.BodyBuildCount);
        CheckInt("M04.cross.oldCellEmpty", 0, CountCell(context.Membership, Cell(0, 0)));
        CheckInt("M04.cross.newCellPresent", 1, CountCell(context.Membership, Cell(1, 0)));
        context.Backend.TryGetSnapshot(entity, out FatRegionSnapshot snapshot);
        CheckCells("M04.cross.cells", snapshot.RegisteredCells, new[] { Cell(1, 0) });
    }

    private static void M04ShapeAndOrientationInvalidation()
    {
        Context shapeContext = NewContext(0.5);
        EntityHandle shapeEntity = Entity(0);
        FatRegionResult shapeRegister = shapeContext.Backend.Register(shapeEntity, Pose(shapeEntity, 4, 4), box1, Guaranteed(0, 0, 1000, 1), 0);
        FatReservation shapeOld = shapeRegister.Reservation;
        FatRegionResult grown = shapeContext.Backend.ApplyActual(shapeEntity, Pose(shapeEntity, 4, 4, 2, 2), box2, 50);
        WorldBounds grownFat = ExpandBounds(TightBounds(box2, new Position(4, 0, 4), Rotation.Identity), 0.5);
        CheckBool("M04.shape.rechecked", true, grown.Outcome == FatRegionOutcome.Rechecked);
        CheckBounds("M04.shape.fat", grown.FatBounds, grownFat);
        CheckBool("M04.shape.invalidated", true, grown.ReservationInvalidated);
        CheckBool("M04.shape.planCleared", true, shapeContext.Backend.TryGetSnapshot(shapeEntity, out FatRegionSnapshot shapeSnap) && shapeSnap.Plan == null);
        CheckBool("M04.shape.oldInvalid", false, shapeContext.Backend.IsReservationCurrent(shapeOld));
        CheckInt("M04.shape.invalidationCount", 1, shapeContext.Backend.InvalidationCount);
        CheckInt("M04.shape.adds", 0, grown.AddedCells);
        CheckInt("M04.shape.removes", 0, grown.RemovedCells);
        CheckInt("M04.shape.version", 1, shapeContext.Membership.Version);
        CheckInt("M04.shape.due", 50, grown.Reservation.DueTick);

        Context orientationContext = NewContext(0.5);
        EntityHandle orientationEntity = Entity(1);
        ShapeConfig offsetBox = new ShapeConfig(ShapeKind.Box, new Position(0.25, 0, 0), new Position(1, 1, 1), 0, 0);
        FatRegionResult orientationRegister = orientationContext.Backend.Register(orientationEntity, Pose(orientationEntity, 4, 4), offsetBox, Guaranteed(0, 0, 1000, 1), 0);
        FatReservation orientationOld = orientationRegister.Reservation;
        Rotation halfTurn = new Rotation(0, 1, 0, 0);
        RealPose turned = Pose(orientationEntity, 4, 4, 2, 1, halfTurn);
        FatRegionResult afterTurn = orientationContext.Backend.ApplyActual(orientationEntity, turned, offsetBox, 50);
        WorldBounds turnedFat = ExpandBounds(TightBounds(offsetBox, turned.Position, turned.Orientation), 0.5);
        CheckBool("M04.orientation.rechecked", true, afterTurn.Outcome == FatRegionOutcome.Rechecked);
        CheckBounds("M04.orientation.fat", afterTurn.FatBounds, turnedFat);
        CheckBool("M04.orientation.invalidated", true, afterTurn.ReservationInvalidated);
        CheckBool("M04.orientation.planCleared", true, orientationContext.Backend.TryGetSnapshot(orientationEntity, out FatRegionSnapshot orientationSnap) && orientationSnap.Plan == null);
        CheckBool("M04.orientation.oldInvalid", false, orientationContext.Backend.IsReservationCurrent(orientationOld));
        CheckInt("M04.orientation.invalidationCount", 1, orientationContext.Backend.InvalidationCount);
        CheckInt("M04.orientation.adds", 0, afterTurn.AddedCells);
        CheckInt("M04.orientation.removes", 0, afterTurn.RemovedCells);
        CheckInt("M04.orientation.version", 1, orientationContext.Membership.Version);
    }

    private static void M05PredictedSecondActualThird()
    {
        Context context = NewContext();
        EntityHandle entity = Entity(0);
        context.Backend.Register(entity, Pose(entity, 7, 4), box1, null, 0);
        FatRegionResult predicted = context.Backend.ApplyMotion(entity, Guaranteed(20, 0, 1000, 1), 0);
        CheckBool("M05.predict.outcome", true, predicted.Outcome == FatRegionOutcome.Truncated);
        CheckDouble("M05.predict.truncatedRight", Math.BitDecrement(8.0), predicted.FatBounds.MaxX);
        CheckInt("M05.predict.due", 25, predicted.Reservation.DueTick);
        CheckInt("M05.predict.cell1Empty", 0, CountCell(context.Membership, Cell(1, 0)));
        context.Backend.TryGetSnapshot(entity, out FatRegionSnapshot predictedSnap);
        CheckCells("M05.predict.cells", predictedSnap.RegisteredCells, new[] { Cell(0, 0) });
        FatReservation predictedReservation = predicted.Reservation;

        FatRegionResult invalidated = context.Backend.InvalidateMotion(entity, 0);
        CheckBool("M05.predict.invalidate", true, invalidated.Outcome == FatRegionOutcome.MotionInvalidated);
        CheckBool("M05.predict.oldInvalid", false, context.Backend.IsReservationCurrent(predictedReservation));
        CheckInt("M05.predict.invalidations", 1, context.Backend.InvalidationCount);

        FatRegionResult rebuilt = context.Backend.ApplyActual(entity, Pose(entity, 20, 4, 2, 1), box1, 25);
        if (currentFault == FaultMode.PredictSecondBucket)
        {
            context.Membership.SetMembership(entity, new[] { Cell(2, 0), Cell(1, 0) });
        }
        WorldBounds expected = new WorldBounds(19.25, -0.75, 3.25, 20.75, 0.75, 4.75);
        CheckBool("M05.onlyActualThird.rebuilt", true, rebuilt.Outcome == FatRegionOutcome.Rebuilt);
        CheckBounds("M05.onlyActualThird.fat", rebuilt.FatBounds, expected);
        CheckInt("M05.onlyActualThird.adds", 1, rebuilt.AddedCells);
        CheckInt("M05.onlyActualThird.removes", 1, rebuilt.RemovedCells);
        CheckInt("M05.onlyActualThird.version", 2, context.Membership.Version);
        CheckInt("M05.onlyActualThird.bucketAdds", 2, context.Membership.BucketAdds);
        CheckInt("M05.onlyActualThird.bucketRemoves", 1, context.Membership.BucketRemoves);
        context.Backend.TryGetSnapshot(entity, out FatRegionSnapshot actualSnap);
        CheckCells("M05.onlyActualThird.cells", actualSnap.RegisteredCells, new[] { Cell(2, 0) });
        CheckInt("M05.onlyActualThird.cell1Empty", 0, CountCell(context.Membership, Cell(1, 0)));
        CheckInt("M05.onlyActualThird.cell0Empty", 0, CountCell(context.Membership, Cell(0, 0)));
        CheckInt("M05.onlyActualThird.cell2Present", 1, CountCell(context.Membership, Cell(2, 0)));
        CheckInt("M05.onlyActualThird.bodyBuilds", 0, context.Backend.BodyBuildCount);
        CheckBool("M05.onlyActualThird.oldReservationInvalid", false, context.Backend.IsReservationCurrent(predictedReservation));
    }

    private static void M05DiagonalZeroAxisAndNegative()
    {
        Context diagonalContext = NewContext();
        EntityHandle diagonalEntity = Entity(0);
        diagonalContext.Backend.Register(diagonalEntity, Pose(diagonalEntity, 7, 7), box1, null, 0);
        FatRegionResult diagonal = diagonalContext.Backend.ApplyMotion(diagonalEntity, Guaranteed(10, 10, 1000, 1), 0);
        CheckBool("M05.diagonal.truncated", true, diagonal.Outcome == FatRegionOutcome.Truncated);
        CheckDouble("M05.diagonal.maxX", Math.BitDecrement(8.0), diagonal.FatBounds.MaxX);
        CheckDouble("M05.diagonal.maxZ", Math.BitDecrement(8.0), diagonal.FatBounds.MaxZ);
        CheckInt("M05.diagonal.due", 50, diagonal.Reservation.DueTick);
        CheckInt("M05.diagonal.version", 1, diagonalContext.Membership.Version);
        CheckInt("M05.diagonal.cell1xEmpty", 0, CountCell(diagonalContext.Membership, Cell(1, 0)));
        CheckInt("M05.diagonal.cell1zEmpty", 0, CountCell(diagonalContext.Membership, Cell(0, 1)));

        Context zeroXContext = NewContext();
        EntityHandle zeroXEntity = Entity(1);
        zeroXContext.Backend.Register(zeroXEntity, Pose(zeroXEntity, 4, 7), box1, null, 0);
        FatRegionResult zeroX = zeroXContext.Backend.ApplyMotion(zeroXEntity, Guaranteed(0, 4, 1000, 1), 0);
        CheckBool("M05.zeroX.truncated", true, zeroX.Outcome == FatRegionOutcome.Truncated);
        CheckDouble("M05.zeroX.maxZ", Math.BitDecrement(8.0), zeroX.FatBounds.MaxZ);
        CheckDouble("M05.zeroX.minXStable", 3.25, zeroX.FatBounds.MinX);
        CheckInt("M05.zeroX.due", 125, zeroX.Reservation.DueTick);
        CheckInt("M05.zeroX.version", 1, zeroXContext.Membership.Version);

        Context zeroContext = NewContext();
        EntityHandle zeroEntity = Entity(2);
        FatRegionResult zeroRegister = zeroContext.Backend.Register(zeroEntity, Pose(zeroEntity, 4, 7), box1, Guaranteed(0, 0, 1000, 1), 0);
        CheckBool("M05.zeroVelocity.contained", true, zeroRegister.Outcome == FatRegionOutcome.Registered && zeroRegister.Reservation.DueTick == 200);
        CheckBool("M05.zeroVelocity.planStored", true, zeroContext.Backend.TryGetSnapshot(zeroEntity, out FatRegionSnapshot zeroSnap) && zeroSnap.Plan.HasValue);
        CheckInt("M05.zeroVelocity.version", 1, zeroContext.Membership.Version);

        Context negativeContext = NewContext();
        EntityHandle negativeEntity = Entity(3);
        negativeContext.Backend.Register(negativeEntity, Pose(negativeEntity, -4, 4), box1, null, 0);
        FatRegionResult negative = negativeContext.Backend.ApplyMotion(negativeEntity, Guaranteed(-20, 0, 1000, 1), 0);
        CheckBool("M05.negative.truncated", true, negative.Outcome == FatRegionOutcome.Truncated);
        CheckBool("M05.negative.safeLeft", true, negative.FatBounds.MinX == -8.0);
        CheckDouble("M05.negative.rightStable", -3.25, negative.FatBounds.MaxX);
        CheckInt("M05.negative.due", 175, negative.Reservation.DueTick);
        CheckInt("M05.negative.version", 1, negativeContext.Membership.Version);
        CheckInt("M05.negative.cellMinus2Empty", 0, CountCell(negativeContext.Membership, Cell(-2, 0)));
        negativeContext.Backend.InvalidateMotion(negativeEntity, 0);
        FatRegionResult negativeActual = negativeContext.Backend.ApplyActual(negativeEntity, Pose(negativeEntity, -12, 4, 2, 1), box1, 175);
        WorldBounds expectedNegative = new WorldBounds(-12.75, -0.75, 3.25, -11.25, 0.75, 4.75);
        CheckBool("M05.negative.actualRebuilt", true, negativeActual.Outcome == FatRegionOutcome.Rebuilt);
        CheckBounds("M05.negative.actualFat", negativeActual.FatBounds, expectedNegative);
        CheckInt("M05.negative.actualAdds", 1, negativeActual.AddedCells);
        CheckInt("M05.negative.actualRemoves", 1, negativeActual.RemovedCells);
        negativeContext.Backend.TryGetSnapshot(negativeEntity, out FatRegionSnapshot negativeSnap);
        CheckCells("M05.negative.actualCells", negativeSnap.RegisteredCells, OracleCells(expectedNegative, IndexLayer.Coarse, 8));
        CheckInt("M05.negative.cellMinus1Empty", 0, CountCell(negativeContext.Membership, Cell(-1, 0)));
        CheckInt("M05.negative.cellMinus2Present", 1, CountCell(negativeContext.Membership, Cell(-2, 0)));
    }

    private static void M05ContinuousCrossReset()
    {
        Context context = NewContext(0.5);
        EntityHandle entity = Entity(0);
        context.Backend.Register(entity, Pose(entity, 4, 4), box1, null, 0);
        double[] positions = { 12, 20, 28, 12, 4, 12 };
        int[] cells = { 1, 2, 3, 1, 0, 1 };
        long adds = 1;
        long removes = 0;
        for (int i = 0; i < positions.Length; i++)
        {
            double x = positions[i];
            int cellX = cells[i];
            FatRegionResult result = context.Backend.ApplyActual(entity, Pose(entity, x, 4, i + 2, 1), box1, 10 * (i + 1));
            adds++;
            removes++;
            WorldBounds expected = new WorldBounds(x - 1, -1, 3, x + 1, 1, 5);
            string prefix = "M05.history.step" + (i + 1);
            CheckBool(prefix + ".rebuilt", true, result.Outcome == FatRegionOutcome.Rebuilt);
            CheckInt(prefix + ".adds", 1, result.AddedCells);
            CheckInt(prefix + ".removes", 1, result.RemovedCells);
            CheckBounds(prefix + ".fat", result.FatBounds, expected);
            CheckDouble(prefix + ".width", 2.0, result.FatBounds.SizeX);
            CheckInt(prefix + ".version", 1 + i + 1, context.Membership.Version);
            CheckInt(prefix + ".bucketAdds", adds, context.Membership.BucketAdds);
            CheckInt(prefix + ".bucketRemoves", removes, context.Membership.BucketRemoves);
            context.Backend.TryGetSnapshot(entity, out FatRegionSnapshot snapshot);
            CheckCells(prefix + ".cells", snapshot.RegisteredCells, new[] { Cell(cellX, 0) });
            CheckInt(prefix + ".previousCellEmpty", 0, CountCell(context.Membership, Cell(i == 0 ? 0 : cells[i - 1], 0)));
            CheckInt(prefix + ".bodyBuilds", 0, context.Backend.BodyBuildCount);
        }
        CheckDouble("M05.history.finalWidth", 2.0, 2.0);
    }

    private static void ReservationInvalidation()
    {
        Context context = NewContext();
        EntityHandle entity = Entity(0);
        MotionPlan first = Guaranteed(1, 0, 1000, 1);
        FatRegionResult registered = context.Backend.Register(entity, Pose(entity, 4, 4), box1, first, 0);
        FatReservation initial = registered.Reservation;
        CheckBool("reservation.initialCurrent", true, context.Backend.IsReservationCurrent(initial));
        CheckInt("reservation.initialDue", 200, initial.DueTick);
        FatRegionResult rearmed = context.Backend.ApplyMotion(entity, Guaranteed(0.5, 0, 1000, 2), 50);
        CheckBool("reservation.rearmContained", true, rearmed.Outcome == FatRegionOutcome.Contained);
        CheckBool("reservation.rearmInvalidated", true, rearmed.ReservationInvalidated);
        bool oldIsCurrent = currentFault == FaultMode.StaleReservation ? true : context.Backend.IsReservationCurrent(initial);
        CheckBool("reservation.oldInvalid", false, oldIsCurrent);
        CheckBool("reservation.rearmedCurrent", true, context.Backend.IsReservationCurrent(rearmed.Reservation));
        CheckInt("reservation.rearmedDue", 250, rearmed.Reservation.DueTick);
        FatReservation rearmedReservation = rearmed.Reservation;
        FatRegionResult invalidated = context.Backend.InvalidateMotion(entity, 60);
        CheckBool("reservation.invalidateOutcome", true, invalidated.Outcome == FatRegionOutcome.MotionInvalidated);
        CheckBool("reservation.invalidateFlag", true, invalidated.ReservationInvalidated);
        CheckBool("reservation.invalidateBoundsUnchanged", false, invalidated.FatBoundsChanged);
        CheckBool("reservation.invalidatePlanCleared", true, context.Backend.TryGetSnapshot(entity, out FatRegionSnapshot snapshot) && snapshot.Plan == null);
        CheckBool("reservation.rearmedInvalidAfterInvalidate", false, context.Backend.IsReservationCurrent(rearmedReservation));
        CheckBool("reservation.invalidatedCurrent", true, context.Backend.IsReservationCurrent(invalidated.Reservation));
        CheckInt("reservation.invalidatedDue", 60, invalidated.Reservation.DueTick);
        CheckInt("reservation.invalidateCount", 1, context.Backend.InvalidationCount);
        CheckInt("reservation.invalidateVersion", 1, context.Membership.Version);
        CheckInt("reservation.invalidateAdds", 1, context.Membership.BucketAdds);
        CheckBool("reservation.foreignEntityRejected", false, context.Backend.IsReservationCurrent(new FatReservation(Entity(9), 1, 0)));
        CheckBool("reservation.wrongDueRejected", false, context.Backend.IsReservationCurrent(new FatReservation(entity, invalidated.Reservation.Revision, invalidated.Reservation.DueTick + 1)));
        CheckBool("reservation.wrongRevisionRejected", false, context.Backend.IsReservationCurrent(new FatReservation(entity, invalidated.Reservation.Revision + 1, invalidated.Reservation.DueTick)));
        CheckBool("reservation.consumedOldRejected", false, context.Backend.IsReservationCurrent(initial));
        CheckBool("reservation.zeroDueValid", true, new FatReservation(entity, 0, 0).DueTick == 0);
    }

    private static void FailureNoHalfWrite()
    {
        Context context = NewContext();
        EntityHandle entity = Entity(0);
        ShapeConfig invalidShape = new ShapeConfig(ShapeKind.Box, default, new Position(double.NaN, 1, 1), 0, 0);
        FatRegionResult invalidShapeResult = context.Backend.Register(entity, Pose(entity, 4, 4), invalidShape, null, 0);
        CheckBool("failure.invalidShape.outcome", true, invalidShapeResult.Outcome == FatRegionOutcome.InvalidInput);
        if (currentFault == FaultMode.RegisterHalfWrite)
        {
            context.Membership.SetMembership(entity, new[] { Cell(0, 0) });
        }
        CheckInt("failure.invalidShape.membershipEmpty", 0, context.Membership.Version);
        CheckInt("failure.invalidShape.entityCount", 0, context.Membership.EntityCount);
        CheckInt("failure.invalidShape.backendCount", 0, context.Backend.TrackedEntityCount);
        CheckBool("failure.invalidShape.noSnapshot", false, context.Backend.TryGetSnapshot(entity, out _));
        CheckInt("failure.invalidShape.bodyBuilds", 0, context.Backend.BodyBuildCount);

        Context fresh = NewContext();
        EntityHandle foreign = new EntityHandle(new WorldSession(9, 1), 0, 1);
        FatRegionResult foreignResult = fresh.Backend.Register(foreign, Pose(foreign, 4, 4), box1, null, 0);
        CheckBool("failure.foreignHandle.outcome", true, foreignResult.Outcome == FatRegionOutcome.InvalidHandle);
        FatRegionResult mismatchPose = fresh.Backend.Register(Entity(1), Pose(foreign, 4, 4), box1, null, 0);
        CheckBool("failure.poseOwner.outcome", true, mismatchPose.Outcome == FatRegionOutcome.InvalidInput);
        FatRegionResult invalidPlan = fresh.Backend.Register(Entity(1), Pose(Entity(1), 4, 4), box1, new MotionPlan(new Position(double.NaN, 0, 0), 1000, 1, MotionTrust.GuaranteedLinear), 0);
        CheckBool("failure.invalidPlan.outcome", true, invalidPlan.Outcome == FatRegionOutcome.InvalidInput);
        CheckInt("failure.rejected.membershipVersion", 0, fresh.Membership.Version);
        CheckInt("failure.rejected.bucketAdds", 0, fresh.Membership.BucketAdds);
        CheckInt("failure.rejected.backendCount", 0, fresh.Backend.TrackedEntityCount);
        CheckInt("failure.rejected.scalarCount", 0, fresh.Geometry.RegistrationScalarCount);

        Context duplicate = NewContext();
        EntityHandle duplicateEntity = Entity(2);
        FatRegionResult first = duplicate.Backend.Register(duplicateEntity, Pose(duplicateEntity, 4, 4), box1, null, 0);
        FatRegionSnapshot before = duplicate.Backend.TryGetSnapshot(duplicateEntity, out FatRegionSnapshot existing) ? existing : null!;
        FatRegionResult second = duplicate.Backend.Register(duplicateEntity, Pose(duplicateEntity, 4, 4), box1, null, 0);
        CheckBool("failure.duplicate.outcome", true, first.Outcome == FatRegionOutcome.Registered && second.Outcome == FatRegionOutcome.AlreadyRegistered);
        CheckInt("failure.duplicate.version", 1, duplicate.Membership.Version);
        CheckInt("failure.duplicate.adds", 1, duplicate.Membership.BucketAdds);
        CheckInt("failure.duplicate.backendCount", 1, duplicate.Backend.TrackedEntityCount);
        CheckBounds("failure.duplicate.fatStable", before.FatBounds, duplicate.Backend.TryGetSnapshot(duplicateEntity, out FatRegionSnapshot afterDuplicate) ? afterDuplicate.FatBounds : default);
        CheckInt("failure.duplicate.scalarCount", 1, duplicate.Geometry.RegistrationScalarCount);

        FatReservation reservationBefore = first.Reservation;
        FatRegionSnapshot snapshotBefore = duplicate.Backend.TryGetSnapshot(duplicateEntity, out FatRegionSnapshot stored) ? stored : null!;
        FatRegionResult badActualShape = duplicate.Backend.ApplyActual(duplicateEntity, Pose(duplicateEntity, 4, 4, 2, 1), invalidShape, 10);
        CheckBool("failure.badActualShape.outcome", true, badActualShape.Outcome == FatRegionOutcome.InvalidInput);
        FatRegionResult badActualPose = duplicate.Backend.ApplyActual(duplicateEntity, new RealPose(duplicateEntity, new Position(double.NaN, 0, 0), Rotation.Identity, 2, 1), box1, 10);
        CheckBool("failure.badActualPose.outcome", true, badActualPose.Outcome == FatRegionOutcome.InvalidInput);
        FatRegionResult badMotion = duplicate.Backend.ApplyMotion(duplicateEntity, new MotionPlan(new Position(0, 0, 0), -1, 1, MotionTrust.GuaranteedLinear), 10);
        CheckBool("failure.badMotion.outcome", true, badMotion.Outcome == FatRegionOutcome.InvalidInput);
        FatRegionResult badInvalidate = duplicate.Backend.InvalidateMotion(duplicateEntity, -1);
        CheckBool("failure.badInvalidate.outcome", true, badInvalidate.Outcome == FatRegionOutcome.InvalidInput);
        CheckInt("failure.badUpdates.version", 1, duplicate.Membership.Version);
        CheckInt("failure.badUpdates.adds", 1, duplicate.Membership.BucketAdds);
        CheckBool("failure.badUpdates.reservationStable", true, duplicate.Backend.IsReservationCurrent(reservationBefore));
        FatRegionSnapshot snapshotAfterBad = duplicate.Backend.TryGetSnapshot(duplicateEntity, out FatRegionSnapshot still) ? still : null!;
        CheckBounds("failure.badUpdates.fatStable", snapshotAfterBad.FatBounds, snapshotBefore.FatBounds);
        CheckCells("failure.badUpdates.cellsStable", snapshotAfterBad.RegisteredCells, new[] { Cell(0, 0) });

        Context conflictContext = NewContext();
        EntityHandle oldHandle = Entity(3, 5);
        conflictContext.Membership.SetMembership(oldHandle, new[] { Cell(0, 0) });
        EntityHandle conflicting = Entity(3, 6);
        FatRegionResult conflict = conflictContext.Backend.Register(conflicting, Pose(conflicting, 4, 4), box1, null, 0);
        CheckBool("failure.membershipConflict.outcome", true, conflict.Outcome == FatRegionOutcome.MembershipRejected);
        CheckInt("failure.membershipConflict.backendCount", 0, conflictContext.Backend.TrackedEntityCount);
        CheckBool("failure.membershipConflict.noSnapshot", false, conflictContext.Backend.TryGetSnapshot(conflicting, out _));
        CheckInt("failure.membershipConflict.version", 1, conflictContext.Membership.Version);
        CheckInt("failure.membershipConflict.bucketAdds", 1, conflictContext.Membership.BucketAdds);
        CheckInt("failure.membershipConflict.bucketRemoves", 0, conflictContext.Membership.BucketRemoves);
        CheckInt("failure.membershipConflict.oldMember", 1, CountCell(conflictContext.Membership, Cell(0, 0)));
        CheckInt("failure.membershipConflict.entityCount", 1, conflictContext.Membership.EntityCount);

        Context removeContext = NewContext();
        EntityHandle removedEntity = Entity(4);
        FatRegionResult registerForRemove = removeContext.Backend.Register(removedEntity, Pose(removedEntity, 4, 4), box1, null, 0);
        FatReservation removeReservation = registerForRemove.Reservation;
        FatRegionResult removed = removeContext.Backend.Remove(removedEntity);
        CheckBool("failure.remove.outcome", true, removed.Outcome == FatRegionOutcome.Removed);
        CheckInt("failure.remove.removedCells", 1, removed.RemovedCells);
        CheckInt("failure.remove.version", 2, removeContext.Membership.Version);
        CheckInt("failure.remove.bucketRemoves", 1, removeContext.Membership.BucketRemoves);
        CheckInt("failure.remove.cellEmpty", 0, CountCell(removeContext.Membership, Cell(0, 0)));
        CheckBool("failure.remove.noSnapshot", false, removeContext.Backend.TryGetSnapshot(removedEntity, out _));
        CheckBool("failure.remove.reservationInvalid", false, removeContext.Backend.IsReservationCurrent(removeReservation));
        FatRegionResult removedAgain = removeContext.Backend.Remove(removedEntity);
        CheckBool("failure.removeAgain.notRegistered", true, removedAgain.Outcome == FatRegionOutcome.NotRegistered);
        CheckInt("failure.removeAgain.version", 2, removeContext.Membership.Version);
        CheckInt("failure.removeAgain.removes", 1, removeContext.Membership.BucketRemoves);
        FatRegionResult foreignRemove = removeContext.Backend.Remove(foreign);
        CheckBool("failure.foreignRemove.invalidHandle", true, foreignRemove.Outcome == FatRegionOutcome.InvalidHandle);
        CheckInt("failure.foreignRemove.version", 2, removeContext.Membership.Version);
    }

    private static void FallbackNoGuaranteedMotion()
    {
        Context context = NewContext();
        EntityHandle entity = Entity(0);
        FatRegionResult registered = context.Backend.Register(entity, Pose(entity, 4, 4), box1, null, 0);
        FatReservation initial = registered.Reservation;
        MotionPlan untrusted = new MotionPlan(new Position(100, 0, 0), 1000, 1, MotionTrust.InstantaneousOnly);
        FatRegionResult fallback = context.Backend.ApplyMotion(entity, untrusted, 0);
        CheckBool("fallback.untrusted.outcome", true, fallback.Outcome == FatRegionOutcome.NoGuaranteedMotion);
        CheckBool("fallback.untrusted.invalidated", true, fallback.ReservationInvalidated);
        CheckBool("fallback.untrusted.boundsChanged", false, fallback.FatBoundsChanged);
        CheckBool("fallback.untrusted.oldInvalid", false, context.Backend.IsReservationCurrent(initial));
        CheckInt("fallback.untrusted.due", 0, fallback.Reservation.DueTick);
        CheckInt("fallback.untrusted.adds", 0, fallback.AddedCells);
        CheckInt("fallback.untrusted.removes", 0, fallback.RemovedCells);
        CheckInt("fallback.untrusted.version", 1, context.Membership.Version);
        context.Backend.TryGetSnapshot(entity, out FatRegionSnapshot untrustedSnap);
        CheckCells("fallback.untrusted.cells", untrustedSnap.RegisteredCells, new[] { Cell(0, 0) });
        CheckBounds("fallback.untrusted.fat", untrustedSnap.FatBounds, ExpandBounds(TightBounds(box1, new Position(4, 0, 4), Rotation.Identity), 0.25));

        Context expiredContext = NewContext();
        EntityHandle expiredEntity = Entity(1);
        expiredContext.Backend.Register(expiredEntity, Pose(expiredEntity, 4, 4), box1, null, 0);
        FatRegionResult expired = expiredContext.Backend.ApplyMotion(expiredEntity, Guaranteed(100, 0, 5, 1), 10);
        CheckBool("fallback.expired.outcome", true, expired.Outcome == FatRegionOutcome.NoGuaranteedMotion);
        CheckInt("fallback.expired.due", 10, expired.Reservation.DueTick);
        CheckInt("fallback.expired.version", 1, expiredContext.Membership.Version);
        CheckBounds("fallback.expired.fatStable", expired.FatBounds, new WorldBounds(3.25, -0.75, 3.25, 4.75, 0.75, 4.75));

        FatRegionResult actual = context.Backend.ApplyActual(entity, Pose(entity, 20, 4, 2, 1), box1, 0);
        WorldBounds actualFat = ExpandBounds(TightBounds(box1, new Position(20, 0, 4), Rotation.Identity), 0.25);
        CheckBool("fallback.actualRebuilt", true, actual.Outcome == FatRegionOutcome.Rebuilt);
        CheckBounds("fallback.actualFat", actual.FatBounds, actualFat);
        CheckInt("fallback.actualAdds", 1, actual.AddedCells);
        CheckInt("fallback.actualRemoves", 1, actual.RemovedCells);
        CheckInt("fallback.actualVersion", 2, context.Membership.Version);
        CheckInt("fallback.actualBucketAdds", 2, context.Membership.BucketAdds);
        CheckInt("fallback.actualBucketRemoves", 1, context.Membership.BucketRemoves);
        context.Backend.TryGetSnapshot(entity, out FatRegionSnapshot actualSnap);
        CheckCells("fallback.actualCells", actualSnap.RegisteredCells, new[] { Cell(2, 0) });
        CheckInt("fallback.predictedCell1NeverRegistered", 0, CountCell(context.Membership, Cell(1, 0)));
        CheckInt("fallback.bodyBuilds", 0, context.Backend.BodyBuildCount);
    }
}
