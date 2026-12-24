using System;
using System.Collections.Generic;
using WorldSpatial.V1.Contracts;
using WorldSpatial.V1.Geometry;
using WorldSpatial.V1.Ports;
using WorldSpatial.V1.Prediction.Safety;

namespace WorldSpatial.V1.Integration.Deadline;

/// <summary>A23 正式宿主配置：格层/格宽/安全余量、时基、预测上限、区域期限与调度容量。</summary>
public sealed class DeadlineHostOptions
{
    /// <summary>粗格宽度，正有限世界米。</summary>
    public double CellWidth { get; init; } = 8.0;

    /// <summary>正常登记 A 的安全余量。</summary>
    public double SafetyMargin { get; init; } = 0.25;

    /// <summary>动态正式登记层，支持 Fine/Coarse/Large。</summary>
    public IndexLayer Layer { get; init; } = IndexLayer.Coarse;

    /// <summary>每秒 tick 数。</summary>
    public long TicksPerSecond { get; init; } = 1000;

    /// <summary>世界允许向前预测的最长 tick。</summary>
    public long PredictionLimitTicks { get; init; } = 200;

    /// <summary>是否启用 A09 边界预测、A10 安全证书与预测型 A12 预约；默认 true 保持现有预测行为，false 时普通样本直接按实际几何重核。</summary>
    public bool PredictionEnabled { get; init; } = true;

    /// <summary>调度器及宿主初始容量预留提示，不作为实体数量上限。</summary>
    public int Capacity { get; init; } = 64;

    /// <summary>FishMMO 时间轮槽数。</summary>
    public int FishSpokes { get; init; } = 256;

    /// <summary>A07 Fine 路径允许的最大实际细格数。</summary>
    public int FineCellLimit { get; init; } = 64;

    /// <summary>A07 Coarse 路径允许的最大完整粗格数。</summary>
    public int CoarseCellLimit { get; init; } = 16;

    /// <summary>A07 粗格倍率（正整数）。</summary>
    public int CoarseRatio { get; init; } = 2;

    /// <summary>A12 调度器初始绝对 tick。</summary>
    public long StartTick { get; init; }

    /// <summary>可见区域期限 tick。</summary>
    public long VisibleTicks { get; init; } = 200;

    /// <summary>预载区域期限 tick。</summary>
    public long PreloadTicks { get; init; } = 300;

    /// <summary>外部区域期限 tick。</summary>
    public long ExternalTicks { get; init; } = 500;
}

/// <summary>显式 Tick 的结果状态。</summary>
public enum HostTickStatus
{
    /// <summary>时钟前进并完成本批到期处理。</summary>
    Advanced,
    /// <summary>重复同刻或无变化，不重投已消费事件。</summary>
    Unchanged,
    /// <summary>倒退时刻被拒绝且无副作用。</summary>
    Backwards
}

/// <summary>显式 Tick 摘要：状态、真实到期处理数、本批成员增删数与发布版本。</summary>
public readonly record struct HostTickResult
{
    /// <summary>以显式 camelCase 参数创建批次结果。</summary>
    public HostTickResult(HostTickStatus status, int processedDue, int membershipChanges, long publishedVersion)
    {
        Status = status;
        ProcessedDue = processedDue;
        MembershipChanges = membershipChanges;
        PublishedVersion = publishedVersion;
    }

    /// <summary>本批显式 Tick 状态。</summary>
    public HostTickStatus Status { get; init; }

    /// <summary>本批处理的真实到期实体数。</summary>
    public int ProcessedDue { get; init; }

    /// <summary>本批已提交的成员增删数。</summary>
    public int MembershipChanges { get; init; }

    /// <summary>本批完成后的已发布世界版本。</summary>
    public long PublishedVersion { get; init; }

    /// <summary>解构本批结果四元组。</summary>
    public void Deconstruct(out HostTickStatus status, out int processedDue, out int membershipChanges, out long publishedVersion)
    {
        status = Status;
        processedDue = ProcessedDue;
        membershipChanges = MembershipChanges;
        publishedVersion = PublishedVersion;
    }
}

/// <summary>宿主已发布版本的单个实体只读视图；用于外部核对姿态、实际 G 与安全窗口。</summary>
public sealed class HostEntitySnapshot
{
    /// <summary>创建只读发布实体视图。</summary>
    public HostEntitySnapshot(EntityHandle entity, double x, double y, double z, Rotation orientation, ShapeConfig shape,
        long poseVersion, long shapeVersion, bool hasPlan, MotionPlan plan, WorldBounds fatBounds, WorldBounds tightBounds,
        CellKey[] registeredCells, long reservationRevision, long reservationDueTick, bool hasCertificate,
        SafetyCertificate certificate)
    {
        Entity = entity;
        X = x;
        Y = y;
        Z = z;
        Orientation = orientation;
        Shape = shape;
        PoseVersion = poseVersion;
        ShapeVersion = shapeVersion;
        HasPlan = hasPlan;
        Plan = plan;
        FatBounds = fatBounds;
        TightBounds = tightBounds;
        RegisteredCells = registeredCells;
        ReservationRevision = reservationRevision;
        ReservationDueTick = reservationDueTick;
        HasCertificate = hasCertificate;
        Certificate = certificate;
    }

    public EntityHandle Entity { get; }
    public double X { get; }
    public double Y { get; }
    public double Z { get; }
    public Rotation Orientation { get; }
    public ShapeConfig Shape { get; }
    public long PoseVersion { get; }
    public long ShapeVersion { get; }
    public bool HasPlan { get; }
    public MotionPlan Plan { get; }
    public WorldBounds FatBounds { get; }
    public WorldBounds TightBounds { get; }
    public CellKey[] RegisteredCells { get; }
    public long ReservationRevision { get; }
    public long ReservationDueTick { get; }
    public bool HasCertificate { get; }
    public SafetyCertificate Certificate { get; }
}

/// <summary>某观察者在一个完整已提交世界版本上收到的净区带变化批次。</summary>
public sealed class PublishedObserverBatch
{
    /// <summary>创建观察者净批次副本；Changes 为提交后独立数组。</summary>
    public PublishedObserverBatch(ObserverHandle observer, long version, ZoneChange[] changes)
    {
        Observer = observer;
        Version = version;
        Changes = changes;
    }

    public ObserverHandle Observer { get; }
    public long Version { get; }
    public ZoneChange[] Changes { get; }
}
/// <summary>显式暂存批提交结果状态。</summary>
public enum HostBatchStatus
{
    /// <summary>整批校验并完整提交。</summary>
    Committed,
    /// <summary>没有待提交操作。</summary>
    Unchanged,
    /// <summary>包含无效/已移除句柄，整批未应用。</summary>
    InvalidHandle,
    /// <summary>包含无效位置/计划/覆盖/视域，整批未应用。</summary>
    InvalidInput,
    /// <summary>应用后发布/观察者同步失败，结果未伪装成功。</summary>
    PublishFailed
}

/// <summary>批提交结果：状态、净成员差量数与提交后版本。</summary>
public readonly record struct HostBatchCommitResult
{
    /// <summary>创建批次结果。</summary>
    public HostBatchCommitResult(HostBatchStatus status, int membershipChanges, long publishedVersion)
    {
        Status = status;
        MembershipChanges = membershipChanges;
        PublishedVersion = publishedVersion;
    }

    /// <summary>批次结果状态。</summary>
    public HostBatchStatus Status { get; init; }

    /// <summary>本次发布的实际净格增删数。</summary>
    public int MembershipChanges { get; init; }

    /// <summary>提交后的完整世界版本。</summary>
    public long PublishedVersion { get; init; }
}
