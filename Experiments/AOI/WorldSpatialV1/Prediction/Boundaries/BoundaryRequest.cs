using System.Collections.Generic;
using WorldSpatial.V1.Contracts;

namespace WorldSpatial.V1.Prediction.Boundaries;

/// <summary>Read-only borrowed view of an actual registered set. The source owner keeps it stable
/// during prediction; no copy, boxing, new set or mutable collection is exposed by this value.</summary>
public readonly record struct RegisteredCellView
{
    private readonly ISet<BakedCell>? source;

    public RegisteredCellView(ISet<BakedCell> source)
    {
        this.source = source ?? throw new System.ArgumentNullException(nameof(source));
    }

    public int Count => source?.Count ?? 0;
    public bool Contains(BakedCell cell) => source != null && source.Contains(cell);

    public static implicit operator RegisteredCellView(HashSet<BakedCell> source) => new(source);

    /// <summary>为可空视图保留缺失的登记集合，非空时只读借用原集合。</summary>
    public static implicit operator RegisteredCellView?(HashSet<BakedCell>? source) =>
        source is null ? (RegisteredCellView?)null : new RegisteredCellView(source);
}

/// <summary>一次临时扫掠与最早复查时刻计算的输入；所有字段同刻有效，不持有或改写旧登记。</summary>
public readonly record struct BoundaryRequest
{
    /// <summary>按同刻权威姿态、完整形状、可信计划、旧登记覆盖和适用期限创建请求快照。</summary>
    public BoundaryRequest(
        long nowTick,
        long ticksPerSecond,
        Position position,
        Rotation orientation,
        ShapeConfig shape,
        MotionPlan plan,
        double cellWidth,
        ISet<BakedCell>? registeredCells,
        long worldLimitTicks,
        RegionLimits regions,
        long? existingNextCheckTick = null)
    {
        NowTick = nowTick;
        TicksPerSecond = ticksPerSecond;
        Position = position;
        Orientation = orientation;
        Shape = shape;
        Plan = plan;
        CellWidth = cellWidth;
        RegisteredCells = registeredCells is null ? (RegisteredCellView?)null : new RegisteredCellView(registeredCells);
        WorldLimitTicks = worldLimitTicks;
        Regions = regions;
        ExistingNextCheckTick = existingNextCheckTick;
    }

    /// <summary>当前主机绝对 tick。</summary>
    public long NowTick { get; init; }

    /// <summary>世界固定的正整数每秒 tick 数。</summary>
    public long TicksPerSecond { get; init; }

    /// <summary>当前权威世界位置。</summary>
    public Position Position { get; init; }

    /// <summary>当前单位四元数世界姿态。</summary>
    public Rotation Orientation { get; init; }

    /// <summary>实体完整体型。</summary>
    public ShapeConfig Shape { get; init; }

    /// <summary>连续运动计划及其可信保证。</summary>
    public MotionPlan Plan { get; init; }

    /// <summary>XZ 粗格宽度，正有限米数。</summary>
    public double CellWidth { get; init; }

    /// <summary>旧正式登记覆盖的格集合；为空或 null 时不能证明覆盖。</summary>
    public RegisteredCellView? RegisteredCells { get; init; }

    /// <summary>世界配置允许向前预测的最长时长，单位 tick。</summary>
    public long WorldLimitTicks { get; init; }

    /// <summary>按可见、缓冲和外部情形给出的最严格区域期限候选。</summary>
    public RegionLimits Regions { get; init; }

    /// <summary>已有未到期预约的复查时刻；传入结果不晚于该时刻。</summary>
    public long? ExistingNextCheckTick { get; init; }
}
