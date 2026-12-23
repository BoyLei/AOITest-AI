using WorldSpatial.V1.Contracts;
using WorldSpatial.V1.Prediction.Boundaries;

namespace WorldSpatial.V1.Prediction.Safety;

/// <summary>
/// 单实体可信安全时段证书：记录签发时的实际起点、单位姿态、完整体型、可信运动计划、
/// A09 证明的扫掠 P 与截至时刻、动态登记预约版本；只在本世界本世代该窗口内免空间判断。
/// </summary>
public readonly record struct SafetyCertificate
{
    /// <summary>以显式 camelCase 参数创建签发证书快照；属性 PascalCase 且支持 with 与值相等。</summary>
    public SafetyCertificate(
        EntityHandle entity,
        long issuedTick,
        long expiresTick,
        long effectiveHorizonTicks,
        MotionPlan plan,
        long poseVersion,
        long shapeVersion,
        long reservationRevision,
        Position startPosition,
        Rotation orientation,
        ShapeConfig shape,
        SweepBounds sweep)
    {
        Entity = entity;
        IssuedTick = issuedTick;
        ExpiresTick = expiresTick;
        EffectiveHorizonTicks = effectiveHorizonTicks;
        Plan = plan;
        PoseVersion = poseVersion;
        ShapeVersion = shapeVersion;
        ReservationRevision = reservationRevision;
        StartPosition = startPosition;
        Orientation = orientation;
        Shape = shape;
        Sweep = sweep;
    }

    /// <summary>证书绑定的稳定实体句柄（含世界会话、槽与世代）。</summary>
    public EntityHandle Entity { get; init; }

    /// <summary>签发时的绝对 tick。</summary>
    public long IssuedTick { get; init; }

    /// <summary>不晚于最早触边、世界/区域期限与计划余期的绝对截至 tick；到达该 tick 即失效。</summary>
    public long ExpiresTick { get; init; }

    /// <summary>A09 给出的向前整 tick 安全时长。</summary>
    public long EffectiveHorizonTicks { get; init; }

    /// <summary>签发依据的可信运动计划快照。</summary>
    public MotionPlan Plan { get; init; }

    /// <summary>签发时权威姿态版本；窗口内普通坐标写入可推进该版本。</summary>
    public long PoseVersion { get; init; }

    /// <summary>签发时权威体型版本；窗口内必须保持不变。</summary>
    public long ShapeVersion { get; init; }

    /// <summary>签发时 A08 当前预约修订；用于识别登记预约已被替换。</summary>
    public long ReservationRevision { get; init; }

    /// <summary>签发时权威起点。</summary>
    public Position StartPosition { get; init; }

    /// <summary>签发时朝向；窗口内必须保持不变。</summary>
    public Rotation Orientation { get; init; }

    /// <summary>签发时完整体型；窗口内必须保持不变。</summary>
    public ShapeConfig Shape { get; init; }

    /// <summary>A09 证明的完整形状临时扫掠盒 P。</summary>
    public SweepBounds Sweep { get; init; }

    /// <summary>运动计划修订号。</summary>
    public long MotionRevision => Plan.Revision;

    /// <summary>已证明直线速度，单位米每秒。</summary>
    public Position VelocityPerSecond => Plan.VelocityPerSecond;

    /// <summary>按签发字段顺序解构证书。</summary>
    public void Deconstruct(
        out EntityHandle entity,
        out long issuedTick,
        out long expiresTick,
        out long effectiveHorizonTicks,
        out MotionPlan plan,
        out long poseVersion,
        out long shapeVersion,
        out long reservationRevision,
        out Position startPosition,
        out Rotation orientation,
        out ShapeConfig shape,
        out SweepBounds sweep)
    {
        entity = Entity;
        issuedTick = IssuedTick;
        expiresTick = ExpiresTick;
        effectiveHorizonTicks = EffectiveHorizonTicks;
        plan = Plan;
        poseVersion = PoseVersion;
        shapeVersion = ShapeVersion;
        reservationRevision = ReservationRevision;
        startPosition = StartPosition;
        orientation = Orientation;
        shape = Shape;
        sweep = Sweep;
    }
}
