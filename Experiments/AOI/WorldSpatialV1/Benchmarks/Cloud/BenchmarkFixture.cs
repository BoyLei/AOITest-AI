using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using WorldSpatial.V1.Contracts;
using WorldSpatial.V1.Integration.Deadline;
using WorldSpatial.V1.Ports;

namespace WorldSpatial.V1.Benchmarks.Cloud;

/// <summary>P01 移动比例档：0%、10%、100% 的初始实体分配运动计划。</summary>
public enum FixtureMovement
{
    Zero,
    Ten,
    Hundred
}

/// <summary>P01 观察者数量档：0、1、2、3（2 与 3 覆盖 2+）。</summary>
public enum FixtureObservers
{
    Zero,
    One,
    Two,
    Three
}

/// <summary>视域密度档：Sparse 为较窄视域，Dense 为较大视域。</summary>
public enum ViewDensity
{
    Sparse,
    Dense
}

/// <summary>到期分布档：Simultaneous 同刻集中到期，Dispersed 按实体分散到期。</summary>
public enum DuePattern
{
    Simultaneous,
    Dispersed
}

/// <summary>固定输入脚本的操作种类；仅描述公开 A24 入口的真实调用。</summary>
public enum ScriptOpKind
{
    RegisterObserver,
    CreateEntity,
    SetPosition,
    SetMotion,
    RemoveEntity,
    UpdateObserver
}

/// <summary>固定夹具规格：场景名、17,689 或本地冒烟实体数、档位、固定种子与死亡/出生数量。</summary>
public sealed class BenchmarkFixtureSpec
{
    public BenchmarkFixtureSpec(
        string scenarioId,
        int entityCount,
        FixtureMovement movement,
        FixtureObservers observers,
        ViewDensity density,
        DuePattern due,
        long seed,
        int deathBirthCount)
    {
        if (string.IsNullOrEmpty(scenarioId))
        {
            throw new ArgumentException("scenario id is required", nameof(scenarioId));
        }

        if (entityCount <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(entityCount));
        }

        if (deathBirthCount < 0 || deathBirthCount > entityCount)
        {
            throw new ArgumentOutOfRangeException(nameof(deathBirthCount));
        }

        if (seed < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(seed));
        }

        ScenarioId = scenarioId;
        EntityCount = entityCount;
        Movement = movement;
        Observers = observers;
        Density = density;
        Due = due;
        Seed = seed;
        DeathBirthCount = deathBirthCount;
    }

    public string ScenarioId { get; }

    public int EntityCount { get; }

    public FixtureMovement Movement { get; }

    public FixtureObservers Observers { get; }

    public ViewDensity Density { get; }

    public DuePattern Due { get; }

    public long Seed { get; }

    public int DeathBirthCount { get; }

    public int ObserverCount => (int)Observers;

    public int MovementPercent
    {
        get
        {
            switch (Movement)
            {
                case FixtureMovement.Zero:
                    return 0;
                case FixtureMovement.Ten:
                    return 10;
                default:
                    return 100;
            }
        }
    }

    public string CanonicalText()
    {
        return "scenario=" + ScenarioId + ";entityCount=" + A22Canon.I(EntityCount) +
            ";movement=" + A22Canon.I(MovementPercent) + ";observers=" + A22Canon.I(ObserverCount) +
            ";density=" + Density + ";due=" + Due + ";seed=" + A22Canon.I(Seed) +
            ";deathBirth=" + A22Canon.I(DeathBirthCount);
    }
}

/// <summary>P01 固定宿主配置常量与本地/云端同源选项构造，供夹具哈希与真实 PublicAoiWorld 绑定。</summary>
public static class BenchmarkHostProfile
{
    public const double CellWidth = 8.0;
    public const double SafetyMargin = 0.25;
    public const IndexLayer Layer = IndexLayer.Coarse;
    public const long TicksPerSecond = 1000;
    public const long PredictionLimitTicks = 200;
    public const int FishSpokes = 256;
    public const int FineCellLimit = 64;
    public const int CoarseCellLimit = 16;
    public const int CoarseRatio = 2;
    public const long StartTick = 0;
    public const long VisibleTicks = 200;
    public const long PreloadTicks = 300;
    public const long ExternalTicks = 500;

    public static int CapacityFor(BenchmarkFixtureSpec spec)
    {
        return spec.EntityCount + spec.DeathBirthCount + 16;
    }

    public static DeadlineHostOptions CreateOptions(BenchmarkFixtureSpec spec)
    {
        return CreateOptions(spec, true);
    }

    internal static DeadlineHostOptions CreateOptions(BenchmarkFixtureSpec spec, bool predictionEnabled)
    {
        return new DeadlineHostOptions
        {
            PredictionEnabled = predictionEnabled,
            Capacity = CapacityFor(spec),
            CellWidth = CellWidth,
            SafetyMargin = SafetyMargin,
            Layer = Layer,
            TicksPerSecond = TicksPerSecond,
            PredictionLimitTicks = PredictionLimitTicks,
            FishSpokes = FishSpokes,
            FineCellLimit = FineCellLimit,
            CoarseCellLimit = CoarseCellLimit,
            CoarseRatio = CoarseRatio,
            StartTick = StartTick,
            VisibleTicks = VisibleTicks,
            PreloadTicks = PreloadTicks,
            ExternalTicks = ExternalTicks
        };
    }

    public static string CanonicalText(BenchmarkFixtureSpec spec)
    {
        return "host|cellWidth=" + A22Canon.D(CellWidth) + ";margin=" + A22Canon.D(SafetyMargin) +
            ";layer=" + Layer + ";tps=" + A22Canon.I(TicksPerSecond) +
            ";predictionLimit=" + A22Canon.I(PredictionLimitTicks) + ";fishSpokes=" + A22Canon.I(FishSpokes) +
            ";fineLimit=" + A22Canon.I(FineCellLimit) + ";coarseLimit=" + A22Canon.I(CoarseCellLimit) +
            ";coarseRatio=" + A22Canon.I(CoarseRatio) + ";start=" + A22Canon.I(StartTick) +
            ";visible=" + A22Canon.I(VisibleTicks) + ";preload=" + A22Canon.I(PreloadTicks) +
            ";external=" + A22Canon.I(ExternalTicks) + ";capacity=" + A22Canon.I(CapacityFor(spec));
    }
}

/// <summary>P01 固定夹具目录：移动 3 档 × 观察者 4 档 × 视域密度 2 档 × 到期分布 2 档，共 48 个固定场景。</summary>
public static class BenchmarkFixtureCatalog
{
    public const string SchemaVersion = "A22-Fixture-v1";
    public const int P01EntityCount = 17689;
    public const int P01DeathBirthCount = 64;
    public const long DefaultSeed = 20261224;
    public const int P01FrameCount = 11;

    private static readonly BenchmarkFixtureSpec[] catalog = BuildCatalog();

    public static IReadOnlyList<BenchmarkFixtureSpec> All => catalog;

    public static BenchmarkFixtureSpec Get(string scenarioId)
    {
        for (int i = 0; i < catalog.Length; i++)
        {
            if (catalog[i].ScenarioId == scenarioId)
            {
                return catalog[i];
            }
        }

        throw new ArgumentException("unknown scenario " + scenarioId, nameof(scenarioId));
    }

    public static string ComputeFixtureHash(BenchmarkFixtureSpec spec)
    {
        return A22Canon.Sha256(SchemaVersion + "\n" + spec.CanonicalText() + "\n" + BenchmarkHostProfile.CanonicalText(spec));
    }

    public static BenchmarkFixtureSpec ForLocalSmoke(BenchmarkFixtureSpec spec, int entityCount, int deathBirthCount)
    {
        return new BenchmarkFixtureSpec(
            "local-smoke-" + spec.ScenarioId + "-e" + entityCount.ToString(CultureInfo.InvariantCulture),
            entityCount,
            spec.Movement,
            spec.Observers,
            spec.Density,
            spec.Due,
            spec.Seed,
            deathBirthCount);
    }

    private static BenchmarkFixtureSpec[] BuildCatalog()
    {
        FixtureMovement[] movements = { FixtureMovement.Zero, FixtureMovement.Ten, FixtureMovement.Hundred };
        FixtureObservers[] observers = { FixtureObservers.Zero, FixtureObservers.One, FixtureObservers.Two, FixtureObservers.Three };
        ViewDensity[] densities = { ViewDensity.Sparse, ViewDensity.Dense };
        DuePattern[] dues = { DuePattern.Simultaneous, DuePattern.Dispersed };
        List<BenchmarkFixtureSpec> list = new();
        for (int m = 0; m < movements.Length; m++)
        {
            for (int o = 0; o < observers.Length; o++)
            {
                for (int d = 0; d < densities.Length; d++)
                {
                    for (int due = 0; due < dues.Length; due++)
                    {
                        FixtureMovement movement = movements[m];
                        FixtureObservers observer = observers[o];
                        ViewDensity density = densities[d];
                        DuePattern pattern = dues[due];
                        string id = "p01-move" + PercentText(movement) + "-obs" + ((int)observer).ToString(CultureInfo.InvariantCulture) +
                            "-" + density.ToString().ToLowerInvariant() + "-" + pattern.ToString().ToLowerInvariant();
                        list.Add(new BenchmarkFixtureSpec(
                            id,
                            P01EntityCount,
                            movement,
                            observer,
                            density,
                            pattern,
                            DefaultSeed,
                            P01DeathBirthCount));
                    }
                }
            }
        }

        return list.ToArray();
    }

    private static string PercentText(FixtureMovement movement)
    {
        if (movement == FixtureMovement.Zero)
        {
            return "0";
        }

        if (movement == FixtureMovement.Ten)
        {
            return "10";
        }

        return "100";
    }
}

/// <summary>单条固定输入操作，携带公开创建/写入/运动计划所需数据；不依赖任何运行时句柄。</summary>
public readonly struct BenchmarkScriptOp
{
    public BenchmarkScriptOp(
        ScriptOpKind kind,
        int index,
        long entityId,
        Position position,
        ShapeConfig shape,
        MotionPlan plan)
    {
        Kind = kind;
        Index = index;
        EntityId = entityId;
        Position = position;
        Shape = shape;
        Plan = plan;
    }

    public ScriptOpKind Kind { get; }

    public int Index { get; }

    public long EntityId { get; }

    public Position Position { get; }

    public ShapeConfig Shape { get; }

    public MotionPlan Plan { get; }

    public static BenchmarkScriptOp RegisterObserver(int observerIndex)
    {
        return new BenchmarkScriptOp(ScriptOpKind.RegisterObserver, observerIndex, 0, default, default, default);
    }

    public static BenchmarkScriptOp UpdateObserver(int observerIndex)
    {
        return new BenchmarkScriptOp(ScriptOpKind.UpdateObserver, observerIndex, 0, default, default, default);
    }

    public static BenchmarkScriptOp CreateEntity(int index, long entityId, Position position, ShapeConfig shape)
    {
        return new BenchmarkScriptOp(ScriptOpKind.CreateEntity, index, entityId, position, shape, default);
    }

    public static BenchmarkScriptOp SetPosition(int index, Position position)
    {
        return new BenchmarkScriptOp(ScriptOpKind.SetPosition, index, 0, position, default, default);
    }

    public static BenchmarkScriptOp SetMotion(int index, MotionPlan plan)
    {
        return new BenchmarkScriptOp(ScriptOpKind.SetMotion, index, 0, default, default, plan);
    }

    public static BenchmarkScriptOp RemoveEntity(int index)
    {
        return new BenchmarkScriptOp(ScriptOpKind.RemoveEntity, index, 0, default, default, default);
    }
}

/// <summary>固定夹具单帧：显式 tick、分段标签、顺序操作与独立计算的预期真实到期数。</summary>
public sealed class BenchmarkFramePlan
{
    public BenchmarkFramePlan(int frameIndex, long tick, string segment, BenchmarkScriptOp[] operations, long expectedDue)
    {
        FrameIndex = frameIndex;
        Tick = tick;
        Segment = segment;
        Operations = operations;
        ExpectedDue = expectedDue;
    }

    public int FrameIndex { get; }

    public long Tick { get; }

    public string Segment { get; }

    public BenchmarkScriptOp[] Operations { get; }

    public long ExpectedDue { get; }
}

/// <summary>
/// 固定可复现的 P01 本地输入夹具：17,689 实体（133×133 格心）、0/10/100% 移动、0/1/2+ 观察者、
/// 稀疏/密集视域、同时/分散到期、多格巨物、64 死亡与 64 新生，并输出 fixtureHash 与实际脚本哈希。
/// </summary>
public sealed class BenchmarkFixture
{
    private const int BirthIdBase = 1000000;
    private const int GiantStride = 4096;
    private const int SphereStride = 7;
    private const double SpeedX = 0.05;
    private const double SpeedXNegative = -0.04;
    private const double SpeedZ = 0.03;
    private const double SpeedZNegative = -0.02;

    private BenchmarkFixture(
        BenchmarkFixtureSpec spec,
        int side,
        BenchmarkFixtureSpec normalized,
        string fixtureHash,
        string scriptSha256,
        ViewSpec[] initialViews,
        ViewSpec[] updatedViews,
        BenchmarkFramePlan[] frames)
    {
        Spec = normalized;
        Side = side;
        FixtureHash = fixtureHash;
        ScriptSha256 = scriptSha256;
        InitialViews = initialViews;
        UpdatedViews = updatedViews;
        Frames = frames;
    }

    public BenchmarkFixtureSpec Spec { get; }

    public int Side { get; }

    public string FixtureHash { get; }

    public string ScriptSha256 { get; }

    public ViewSpec[] InitialViews { get; }

    public ViewSpec[] UpdatedViews { get; }

    public BenchmarkFramePlan[] Frames { get; }

    public int EntityCount => Spec.EntityCount;

    public int TotalLogicalEntities => Spec.EntityCount + Spec.DeathBirthCount;

    public static BenchmarkFixture Build(BenchmarkFixtureSpec spec)
    {
        ValidateSpec(spec);
        int side = (int)Math.Ceiling(Math.Sqrt(spec.EntityCount));
        ViewSpec[] initialViews = BuildViews(spec, side, false);
        ViewSpec[] updatedViews = BuildViews(spec, side, true);
        long[] ticks = { 0, 20, 40, 60, 80, 100, 120, 140, 160, 180, 200 };
        List<BenchmarkScriptOp>[] ops = new List<BenchmarkScriptOp>[ticks.Length];
        for (int i = 0; i < ops.Length; i++)
        {
            ops[i] = new List<BenchmarkScriptOp>();
        }

        BuildFrameOps(spec, side, ticks, ops);
        long[] dueCounts = SimulateExpectedDue(spec, ticks, ops);
        BenchmarkFramePlan[] frames = new BenchmarkFramePlan[ticks.Length];
        for (int f = 0; f < ticks.Length; f++)
        {
            string segment = SegmentForFrame(f, dueCounts[f], spec);
            frames[f] = new BenchmarkFramePlan(f, ticks[f], segment, ops[f].ToArray(), dueCounts[f]);
        }

        string fixtureHash = BenchmarkFixtureCatalog.ComputeFixtureHash(spec);
        string scriptSha = HashScript(spec, frames);
        return new BenchmarkFixture(spec, side, spec, fixtureHash, scriptSha, initialViews, updatedViews, frames);
    }

    public static string ScriptSha256For(BenchmarkFixture fixture)
    {
        return fixture.ScriptSha256;
    }

    private static void ValidateSpec(BenchmarkFixtureSpec spec)
    {
        if (spec.Density != ViewDensity.Sparse && spec.Density != ViewDensity.Dense)
        {
            throw new ArgumentOutOfRangeException(nameof(spec));
        }

        if (spec.Due != DuePattern.Simultaneous && spec.Due != DuePattern.Dispersed)
        {
            throw new ArgumentOutOfRangeException(nameof(spec));
        }

        if (spec.ObserverCount < 0 || spec.ObserverCount > 3)
        {
            throw new ArgumentOutOfRangeException(nameof(spec));
        }
    }

    private static void BuildFrameOps(BenchmarkFixtureSpec spec, int side, long[] ticks, List<BenchmarkScriptOp>[] ops)
    {
        int entityCount = spec.EntityCount;
        int deathCount = spec.DeathBirthCount;
        int deadStart = entityCount - deathCount;
        for (int i = 0; i < spec.ObserverCount; i++)
        {
            ops[0].Add(BenchmarkScriptOp.RegisterObserver(i));
        }

        for (int i = 0; i < entityCount; i++)
        {
            ops[0].Add(BenchmarkScriptOp.CreateEntity(i, i + 1L, InitialPosition(i, side), ShapeForIndex(i)));
        }

        for (int i = 0; i < entityCount; i++)
        {
            if (IsMoving(spec, i))
            {
                ops[1].Add(BenchmarkScriptOp.SetMotion(i, MotionPlanFor(spec, i, 1, ticks[1], false)));
            }
        }

        AddSamples(spec, side, ops[2], 0, deadStart, ticks[2]);
        AddSamples(spec, side, ops[3], 0, deadStart, ticks[3]);
        for (int j = 0; j < deathCount; j++)
        {
            ops[3].Add(BenchmarkScriptOp.RemoveEntity(deadStart + j));
        }

        for (int j = 0; j < deathCount; j++)
        {
            int index = entityCount + j;
            ops[3].Add(BenchmarkScriptOp.CreateEntity(index, BirthIdBase + j, BirthPosition(j, side), UnitBox()));
        }

        AddSamples(spec, side, ops[4], 0, deadStart, ticks[4]);
        AddSamples(spec, side, ops[5], 0, deadStart, ticks[5]);
        for (int o = 0; o < spec.ObserverCount; o++)
        {
            ops[5].Add(BenchmarkScriptOp.UpdateObserver(o));
        }

        for (int i = 0; i < deadStart; i++)
        {
            if (IsMoving(spec, i))
            {
                ops[5].Add(BenchmarkScriptOp.SetMotion(i, MotionPlanFor(spec, i, 2, ticks[5], true)));
            }
        }

        AddSamples(spec, side, ops[6], 0, deadStart, ticks[6]);
        AddSamples(spec, side, ops[7], 0, deadStart, ticks[7]);
        AddSamples(spec, side, ops[8], 0, deadStart, ticks[8]);
        AddSamples(spec, side, ops[9], 0, deadStart, ticks[9]);
        AddSamples(spec, side, ops[10], 0, deadStart, ticks[10]);
    }

    private static void AddSamples(
        BenchmarkFixtureSpec spec,
        int side,
        List<BenchmarkScriptOp> destination,
        int start,
        int deadStart,
        long tick)
    {
        for (int i = start; i < deadStart; i++)
        {
            // A24 先提交输入再收票。到期帧给本次重核留出票，避免同实体的普通采样先撤销预约。
            // tick 100 是显式换计划，保留该帧的权威位置和续签，两臂始终共用同一组操作。
            long until = tick < 100 ? InitialUntil(spec, i) : RenewalUntil(spec, i);
            if (IsMoving(spec, i) && !(tick - 20 < until && until <= tick))
            {
                destination.Add(BenchmarkScriptOp.SetPosition(i, SamplePosition(i, side, tick)));
            }
        }
    }

    private static long[] SimulateExpectedDue(BenchmarkFixtureSpec spec, long[] ticks, List<BenchmarkScriptOp>[] ops)
    {
        int total = spec.EntityCount + spec.DeathBirthCount;
        bool[] live = new bool[total];
        bool[] active = new bool[total];
        long[] until = new long[total];
        for (int i = 0; i < spec.EntityCount; i++)
        {
            live[i] = true;
        }

        long[] due = new long[ticks.Length];
        for (int f = 0; f < ticks.Length; f++)
        {
            List<BenchmarkScriptOp> frameOps = ops[f];
            for (int i = 0; i < frameOps.Count; i++)
            {
                BenchmarkScriptOp op = frameOps[i];
                if (op.Kind == ScriptOpKind.CreateEntity)
                {
                    live[op.Index] = true;
                }
                else if (op.Kind == ScriptOpKind.RemoveEntity)
                {
                    live[op.Index] = false;
                    active[op.Index] = false;
                }
                else if (op.Kind == ScriptOpKind.SetMotion)
                {
                    if (live[op.Index])
                    {
                        active[op.Index] = true;
                        until[op.Index] = op.Plan.ValidUntilTick;
                    }
                }
            }

            // 同批移除或续签会先取消旧票，只有仍存活的当前预约可以交付。
            long count = 0;
            for (int i = 0; i < total; i++)
            {
                if (live[i] && active[i] && until[i] <= ticks[f])
                {
                    count++;
                    active[i] = false;
                }
            }

            due[f] = count;
        }

        return due;
    }

    private static string SegmentForFrame(int frameIndex, long expectedDue, BenchmarkFixtureSpec spec)
    {
        switch (frameIndex)
        {
            case 0:
                return "First";
            case 1:
                return "Command";
            case 2:
                return "Normal";
            case 3:
                return "Command";
            case 5:
                return "Command";
            case 6:
                return "Normal";
            case 10:
                return "Normal";
            default:
                if (expectedDue > 0)
                {
                    if (spec.Due == DuePattern.Simultaneous && (frameIndex == 4 || frameIndex == 9))
                    {
                        return "Peak";
                    }

                    return "Due";
                }

                return "Normal";
        }
    }

    private static bool IsMoving(BenchmarkFixtureSpec spec, int index)
    {
        if (spec.Movement == FixtureMovement.Zero)
        {
            return false;
        }

        if (spec.Movement == FixtureMovement.Hundred)
        {
            return true;
        }

        return index % 10 == 0;
    }

    private static Position VelocityFor(int index)
    {
        double vx = index % 2 == 0 ? SpeedX : SpeedXNegative;
        double vz = index % 3 == 0 ? SpeedZ : SpeedZNegative;
        return new Position(vx, 0, vz);
    }

    private static Position InitialPosition(int index, int side)
    {
        double x = 4.5 + (index % side) * BenchmarkHostProfile.CellWidth;
        double z = 4.5 + (index / side) * BenchmarkHostProfile.CellWidth;
        return new Position(x, 0, z);
    }

    private static Position BirthPosition(int birthIndex, int side)
    {
        int ix = birthIndex % side;
        int iz = birthIndex / side;
        return new Position(4.5 + ix * BenchmarkHostProfile.CellWidth, 0, 4.5 + iz * BenchmarkHostProfile.CellWidth);
    }

    private static Position SamplePosition(int index, int side, long tick)
    {
        Position initial = InitialPosition(index, side);
        Position velocity = VelocityFor(index);
        double seconds = (tick - 20) / 1000.0;
        return new Position(
            initial.X + velocity.X * seconds,
            initial.Y + velocity.Y * seconds,
            initial.Z + velocity.Z * seconds);
    }

    private static long InitialUntil(BenchmarkFixtureSpec spec, int index)
    {
        if (spec.Due == DuePattern.Simultaneous)
        {
            return 80;
        }

        return 80 + (index % 8) * 5;
    }

    private static long RenewalUntil(BenchmarkFixtureSpec spec, int index)
    {
        if (spec.Due == DuePattern.Simultaneous)
        {
            return 180;
        }

        return 140 + (index % 8) * 5;
    }

    private static MotionPlan MotionPlanFor(
        BenchmarkFixtureSpec spec,
        int index,
        long revision,
        long startTick,
        bool renewal)
    {
        long validUntil = renewal ? RenewalUntil(spec, index) : InitialUntil(spec, index);
        return new MotionPlan(VelocityFor(index), validUntil, revision, MotionTrust.GuaranteedLinear);
    }

    private static ShapeConfig UnitBox()
    {
        return new ShapeConfig(ShapeKind.Box, default, new Position(1, 1, 1), 0, 0);
    }

    private static ShapeConfig ShapeForIndex(int index)
    {
        if (index % GiantStride == 0)
        {
            return new ShapeConfig(ShapeKind.Box, default, new Position(40, 1, 40), 0, 0);
        }

        if (index % SphereStride == 0)
        {
            return new ShapeConfig(ShapeKind.Sphere, default, default, 0.75, 0);
        }

        return UnitBox();
    }

    private static ViewSpec[] BuildViews(BenchmarkFixtureSpec spec, int side, bool updated)
    {
        ViewSpec[] views = new ViewSpec[spec.ObserverCount];
        if (spec.ObserverCount == 0)
        {
            return views;
        }

        int visibleCells = spec.Density == ViewDensity.Sparse ? Math.Max(1, side / 8) : Math.Max(1, side / 2);
        int pad = spec.Density == ViewDensity.Sparse ? Math.Max(1, side / 8) : Math.Max(1, side / 16);
        int maxStart = side - visibleCells;
        int[][] bases =
        {
            new[] { 0, 0 },
            new[] { maxStart, maxStart },
            new[] { maxStart, 0 }
        };
        int delta = Math.Max(1, side / 16);
        for (int o = 0; o < spec.ObserverCount; o++)
        {
            int startX = bases[o][0];
            int startZ = bases[o][1];
            if (updated)
            {
                startX = startX + delta <= maxStart ? startX + delta : Math.Max(0, startX - delta);
                startZ = startZ + delta <= maxStart ? startZ + delta : Math.Max(0, startZ - delta);
            }

            int preMinX = Math.Max(0, startX - pad);
            int preMinZ = Math.Max(0, startZ - pad);
            int preMaxX = Math.Min(side - 1, startX + visibleCells - 1 + pad);
            int preMaxZ = Math.Min(side - 1, startZ + visibleCells - 1 + pad);
            ViewRect visible = CellRect(startX, startZ, startX + visibleCells - 1, startZ + visibleCells - 1);
            ViewRect preload = CellRect(preMinX, preMinZ, preMaxX, preMaxZ);
            views[o] = new ViewSpec(visible, preload);
        }

        return views;
    }

    private static ViewRect CellRect(int minCellX, int minCellZ, int maxCellX, int maxCellZ)
    {
        double width = BenchmarkHostProfile.CellWidth;
        double eps = width * 1e-6;
        return new ViewRect(
            minCellX * width,
            minCellZ * width,
            (maxCellX + 1) * width - eps,
            (maxCellZ + 1) * width - eps);
    }

    private static string HashScript(BenchmarkFixtureSpec spec, BenchmarkFramePlan[] frames)
    {
        StringBuilder builder = new();
        builder.Append("A22-Script-v1|").Append(spec.CanonicalText()).Append('\n');
        for (int f = 0; f < frames.Length; f++)
        {
            BenchmarkFramePlan frame = frames[f];
            builder.Append("frame|").Append(A22Canon.I(frame.FrameIndex)).Append('|').Append(A22Canon.I(frame.Tick))
                .Append('|').Append(frame.Segment).Append('|').Append(A22Canon.I(frame.ExpectedDue))
                .Append('|').Append(A22Canon.I(frame.Operations.Length)).Append('\n');
            for (int i = 0; i < frame.Operations.Length; i++)
            {
                BenchmarkScriptOp op = frame.Operations[i];
                builder.Append("op|").Append(op.Kind).Append('|').Append(A22Canon.I(op.Index));
                if (op.Kind == ScriptOpKind.CreateEntity)
                {
                    builder.Append('|').Append(A22Canon.I(op.EntityId)).Append('|').Append(A22Canon.Pos(op.Position))
                        .Append('|').Append(A22Canon.Shape(op.Shape));
                }
                else if (op.Kind == ScriptOpKind.SetPosition)
                {
                    builder.Append('|').Append(A22Canon.Pos(op.Position));
                }
                else if (op.Kind == ScriptOpKind.SetMotion)
                {
                    builder.Append('|').Append(A22Canon.Plan(op.Plan));
                }

                builder.Append('\n');
            }
        }

        return A22Canon.Sha256(builder.ToString());
    }
}
