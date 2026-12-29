using System;
using System.Collections.Generic;
using WorldSpatial.V1.Contracts;
using WorldSpatial.V1.Deadline.EntityDue;
using WorldSpatial.V1.DynamicBackend.FatRegion;
using WorldSpatial.V1.Geometry;
using WorldSpatial.V1.Integration.PublicFacade;
using WorldSpatial.V1.Membership.LayerRouter;
using WorldSpatial.V1.MovementInput;
using WorldSpatial.V1.ObserverChanges;
using WorldSpatial.V1.ObserverSubscriptions;
using WorldSpatial.V1.Ports;
using WorldSpatial.V1.Prediction.Safety;
using WorldSpatial.V1.Publication;
using WorldSpatial.V1.StaticIndex;
using WorldSpatial.V1.StaticObservers;

namespace WorldSpatial.V1.Integration.Deadline;

/// <summary>A24 延迟发布批次中的单条已受理输入种类。</summary>
internal enum PublicBatchKind
{
    Create,
    Remove,
    SetPosition,
    SetMotion,
    SetOrientation,
    SetShape,
    InvalidateMotion,
    LayerCoverage,
    RegisterObserver,
    UpdateObserver,
    RemoveObserver,
    ImportStatic,
    UnloadStatic,
    FinalSnapshot
}

/// <summary>唯一受理序列的物理槽。位置和运动共用下标字段，合并坐标不改变槽序。</summary>
internal readonly struct PublicBatchSlot
{
    // Position (+) and legacy motion (-) are typed index tokens. Object slots contain only an owning
    // frame, lane/index and cached discriminant; the actual payload lives in exactly one lane.
    private readonly FrameInputBatch owner;
    private readonly int token;
    private readonly FrameInputLane lane;
    private readonly byte objectKind;
    public PublicBatchOperation Command => owner == null ? null : owner.GetObject(lane, token);
    public int PositionIndex => owner == null ? token - 1 : -1;
    public int MotionIndex => owner == null ? ~token : -1;
    public PublicBatchKind Kind => owner != null ? (PublicBatchKind)objectKind
        : token > 0 ? PublicBatchKind.SetPosition : token < 0 ? PublicBatchKind.SetMotion : throw new InvalidOperationException("Invalid unfilled frame token.");

    internal PublicBatchSlot(int positionIndex) : this(null, checked(positionIndex + 1), default, default) { }
    internal static PublicBatchSlot ForMotion(int index) => new(null, ~index, default, default);
    internal static PublicBatchSlot ForObject(FrameInputBatch owner, FrameInputLane lane, int index, PublicBatchKind kind)
        => new(owner, index, lane, checked((byte)kind));

    private PublicBatchSlot(FrameInputBatch owner, int token, FrameInputLane lane, byte objectKind)
    {
        this.owner = owner;
        this.token = token;
        this.lane = lane;
        this.objectKind = objectKind;
    }
}

/// <summary>同一完整句柄的一段位置写。按值存放，扩容时不保留元素引用。</summary>
internal readonly struct PublicPositionWrite
{
    public EntityHandle Entity { get; init; }
    public Position Position { get; init; }
    public int PositionWriteCount { get; }

    internal PublicPositionWrite(EntityHandle entity, Position position, int count)
    {
        Entity = entity;
        Position = position;
        PositionWriteCount = count;
    }
}

internal readonly record struct PublicMotionWrite(EntityHandle Entity, MotionPlan Plan);

/// <summary>除位置段和运动计划外的命令，创建仍携带初始位置。</summary>
internal sealed class PublicBatchOperation
{
#if AOI_INTEREST_R2
    public bool Measured { get; set; }
#endif
    public PublicBatchKind Kind { get; init; }
    public EntityHandle Entity { get; init; }
    public long EntityId { get; init; }
    public int ReservedRow { get; init; } = -1;
    internal FrameEntityChange FinalSnapshot { get; init; }
    internal int FinalAccepted { get; init; }
    public Position Position { get; init; }
    public Rotation Orientation { get; init; }
    public ShapeConfig Shape { get; init; }
    public BakedCell[] Coverage { get; init; }

    /// <summary>仅观察者命令按需持有本条命令的句柄和视域。</summary>
    private sealed class ObserverData
    {
        internal ObserverHandle Handle;
        internal ViewSpec View;
    }

    private ObserverData observerData;

    public ObserverHandle Observer
    {
        get => observerData == null ? default : observerData.Handle;
        init => (observerData ??= new ObserverData()).Handle = value;
    }

    public ViewSpec View
    {
        get => observerData == null ? default : observerData.View;
        init => (observerData ??= new ObserverData()).View = value;
    }

    public long SceneId { get; init; }
}

/// <summary>一次 A24 Tick 批提交的结果摘要。</summary>
internal readonly struct PublicBatchTickResult
{
    /// <summary>以显式 camelCase 参数保存提交结果摘要。</summary>
    public PublicBatchTickResult(bool succeeded, bool versionChanged, int processedDue, int appliedOperations, long publishedVersion)
    {
        Succeeded = succeeded;
        VersionChanged = versionChanged;
        ProcessedDue = processedDue;
        AppliedOperations = appliedOperations;
        PublishedVersion = publishedVersion;
    }

    public bool Succeeded { get; }
    public bool VersionChanged { get; }
    public int ProcessedDue { get; }
    public int AppliedOperations { get; }
    public long PublishedVersion { get; }
}

/// <summary>A24 公共外观的延迟发布批引擎：统一提交创建、写入、静态、观察者与到期并只发布一次。</summary>
public sealed partial class DeadlineAoiHost
{
    /// <summary>校验当前句柄是否可作为本批或已发布实体写入目标；含工作层预留创建与移除。</summary>
    internal bool PublicIsWritableEntity(EntityHandle entity)
    {
        return movement.Handles.TryResolveWritable(entity, out _);
    }

    internal bool PublicTryReadFinalAdmission(EntityHandle entity,bool skipPoint,bool skipShape,bool skipOrientation,out Position position,out ShapeConfig shape,out Rotation orientation)
        => movement.TryReadFinalAdmission(entity,skipPoint,skipShape,skipOrientation,out position,out shape,out orientation);

    // 严格单位朝向、零局部中心时，各轴原界在 ±2L 内，扩张后仍在 ±4L 内。
    // 4L 正是 ValidateCellsForBox 的 2^14 格快判界。只证明可表示，不生成或替代真实登记盒。
    private bool CanProveSimplePlacement(in Position position, in ShapeConfig shape, in Rotation orientation)
    {
        // 负零、退化尺寸和临界值交给原算法。
        static bool PositiveZero(double value) => BitConverter.DoubleToInt64Bits(value) == 0;
        static bool Inside(double value, double bound) =>
            Math.Abs(value) < bound && BitConverter.DoubleToInt64Bits(value) != long.MinValue;
        static bool PositiveBelow(double value, double bound) => value > 0 && value < bound;

        double width = options.CellWidth;
        double limit = width * (1 << 12);
        if (!(width > 0 && double.IsNormal(width) && double.IsFinite(4 * limit)
            && (options.Layer is IndexLayer.Fine or IndexLayer.Coarse or IndexLayer.Large)
            && PositiveBelow(options.SafetyMargin, limit)
            && Inside(position.X, limit) && Inside(position.Y, limit) && Inside(position.Z, limit)
            && orientation.W == 1 && PositiveZero(orientation.X) && PositiveZero(orientation.Y) && PositiveZero(orientation.Z)
            && PositiveZero(shape.LocalCenter.X) && PositiveZero(shape.LocalCenter.Y) && PositiveZero(shape.LocalCenter.Z)
            && ShapeGeometry.IsValidShape(shape)))
        {
            return false;
        }
        return shape.Kind switch
        {
            ShapeKind.Box => PositiveBelow(shape.Size.X * 0.5, limit) && PositiveBelow(shape.Size.Y * 0.5, limit)
                && PositiveBelow(shape.Size.Z * 0.5, limit),
            ShapeKind.Sphere => PositiveBelow(shape.Radius, limit),
            _ => false
        };
    }

#if W1_PLACEMENT_TEST
    private int placementFallbackCount;
#endif

    /// <summary>校验给定实际位姿/体型能否映射到有限动态格索引，不改变任何状态。</summary>
    internal bool PublicCanPlace(Position position, ShapeConfig shape, Rotation orientation)
    {
#if AOI_INTEREST_R2
        // 固定宽度 8、余量 .25 的受限坐标流。每轴远小于 2^14 格，未实算冷体包围盒。
        if (PointFirst && MeasuredGrid.Supports(in position) && orientation == Rotation.Identity
            && options.Layer is IndexLayer.Fine or IndexLayer.Coarse or IndexLayer.Large
            && ShapeGeometry.IsValidShape(shape)
            && Math.Abs(shape.LocalCenter.X) <= 512 && Math.Abs(shape.LocalCenter.Y) <= 512
            && Math.Abs(shape.LocalCenter.Z) <= 512 && shape.Size.X <= 1024 && shape.Size.Y <= 1024
            && shape.Size.Z <= 1024 && shape.Radius <= 512 && shape.Height <= 1024)
        {
            return true;
        }
#endif
        if (CanProveSimplePlacement(in position, in shape, in orientation))
        {
            return true;
        }
#if W1_PLACEMENT_TEST
        placementFallbackCount++;
#endif
        if (!double.IsFinite(position.X) || !double.IsFinite(position.Y) || !double.IsFinite(position.Z))
        {
            return false;
        }
        try
        {
            WorldBounds bounds = ShapeGeometry.ComputeBounds(shape, position, orientation);
            WorldBounds extent = bounds.Expand(options.SafetyMargin);
            FatCoverageRules.ValidateCellsForBox(extent, options.Layer, options.CellWidth);
            return true;
        }
        catch (ArgumentException)
        {
            return false;
        }
        catch (OverflowException)
        {
            return false;
        }
    }

    /// <summary>读取已提交实体的权威姿态/体型用于待提交批的输入校验，不泄漏未提交预留状态。</summary>
    internal bool PublicTryGetPublishedTransform(EntityHandle entity, out Position position, out ShapeConfig shape,
        out Rotation orientation, out long? motionRevision)
        => movement.TryReadAdmissionTransform(entity, out position, out shape, out orientation, out motionRevision);

    /// <summary>结合实体当前已提交几何校验待写入坐标/朝向/体型；尚未登记的预留创建返回 true 交由批提交预检。</summary>
    internal bool PublicCanPlaceEntity(EntityHandle entity, Position? positionOverride, ShapeConfig? shapeOverride, Rotation? rotationOverride)
    {
        if (!movement.TryGetPublished(entity, out EntitySnapshot state))
        {
            return true;
        }
        ShapeConfig shape = shapeOverride ?? state.Shape;
        Rotation orientation = rotationOverride ?? state.Orientation;
        Position position = positionOverride ?? state.Position;
        return PublicCanPlace(position, shape, orientation);
    }

    /// <summary>为待提交创建预留稳定句柄；不在 A03/A08 或任何可读版本发布实体。</summary>
    internal EntityHandle PublicReserveCreate(long entityId, int provisionalRow)
    {
        ThrowIfDisposed();
        return movement.Handles.StageCreate(entityId, provisionalRow);
    }

    /// <summary>在句柄槽表工作层登记本批移除；提交前公开读仍见旧版身份。</summary>
    internal bool PublicStageRemoveHandle(EntityHandle entity)
    {
        ThrowIfDisposed();
        return movement.Handles.StageRemove(entity);
    }

    /// <summary>为待提交观察者预留独立稳定句柄；提交前查询保持无效。</summary>
    internal ObserverHandle PublicReserveObserver()
    {
        ThrowIfDisposed();
        return subscriptions.ReserveObserverHandle();
    }

    /// <summary>释放尚未提交的观察者预留句柄，已发代次不回绕。</summary>
    internal void PublicReleaseObserverReservation(ObserverHandle observer)
    {
        ThrowIfDisposed();
        subscriptions.ReleaseReservedObserver(observer);
    }

    /// <summary>丢弃尚未提交的身份与观察者预留，不影响任何已发布版本。</summary>
    internal void PublicAbortBatchReservations()
    {
        ThrowIfDisposed();
        movement.AbortPending();
    }

    /// <summary>
    /// 执行一次 A24 有效 Tick：先收走到期前票据，再登记时钟前进，按受理顺序应用本批实体/覆盖命令，
    /// 提交静态暂存与有效到期项，最后仅发布 0 或 1 个完整版本并同步观察者净变化。
    /// </summary>
#if AOI_INTEREST_R2 && W1_SCOPE
    internal readonly List<EntityDue> ScopeDue = new();
#endif
    internal bool ClosedWrite;
    internal PublicBatchTickResult PublicCommitTick(long nowTick, FrameInputBatch input, Func<StaticCommitStatus> beginStatic,
        StaticObserverTransaction staticObservers, int transformCapacityHint,
        IReadOnlyDictionary<ObserverHandle, ObserverRectangleCache> acceptedRectangles = null, bool frameHasOrientation = false,
        Span<FrameEntityChange> sealedEntities = default, bool entityLifecycle = false, bool entityObservers = false, int ordinaryCreates=0,int ordinaryAccepted=0)
    {
        ThrowIfDisposed();
        // Compatibility timeline replays all old semantics unchanged; ordinary inputs reside in their own lane.
        IReadOnlyList<PublicBatchSlot> operations = input.Timeline;
        List<PublicPositionWrite> positions = input.Positions;
        List<PublicMotionWrite> motions = input.CompatibilityMotions;
        long oldVersion = publication.PublishedVersion;
        long oldTick = dueBook.NowTick;
        // 所有真实外部视域分类先完成；不允许封闭候选已经写入后再调用外部分类器。
        if (oldVersion == long.MaxValue || nowTick < oldTick)
            return new PublicBatchTickResult(false, false, 0, 0, oldVersion);
        // Admission already checked each intermediate ordinary pose. Before entering closed state, seal and
        // validate final records exactly once; only the complete pure-pose proof replaces the old replay.
        // Other commands and all unfitted rows retain original geometry validation and execution.
        // Only compatibility/lifecycle tokens present in the legacy lane need old validation.
        bool finalPosePreflight = !sealedEntities.IsEmpty && input.EntityOperations.Count==0
            && positions.Count==0 && motions.Count==0 && input.CompatibilityDerivations.Count==0
#if AOI_INTEREST_R2
            && PendingColdCount==0
#endif
            ;
        // Legacy trusted motion/invalidation/coverage may split one measured entity into several ordered
        // samples. Preserve the original count and safety path for any frame with such a dependency.
        bool effectivePoints = false;
#if AOI_INTEREST_R2 && !C2_ATOMIC_TEST
        effectivePoints = Authority == null && input.CompatibilityMotions.Count == 0
            && input.CompatibilityDerivations.Count == 0 && layerStates.Count == 0;
#endif
        bool useFramePoses = false;
#if !C2_ATOMIC_TEST
        if (sealedEntities.IsEmpty && frameHasOrientation)
            useFramePoses = PrepareFramePoses(operations, positions, motions, out finalPosePreflight);
#endif
        int acceptedCreateCount = 0;
        bool hasLayerCoverage = false, hasObserverOperations = entityObservers, orderedPointArray = false;
        if ((!finalPosePreflight && !ValidateBatchGeometry(operations, positions, motions, transformCapacityHint,
                out acceptedCreateCount, out hasLayerCoverage, out hasObserverOperations, out orderedPointArray))
            || !TryPrepareObserverBatch(operations, hasObserverOperations, staticObservers, acceptedRectangles, out PreparedObserverBatch observerBatch))
        {
            return new PublicBatchTickResult(false, false, 0, 0, oldVersion);
        }
#if AOI_INTEREST_R2
        if (Authority != null)
        {
            interest.CheckObservers(observerBatch);
#if W1_SCOPE
            Authority.Scope.CompactBeforeCommit = PendingColdCount;
            Authority.Scope.CompactRuns = PendingColdRuns.Length;
            Authority.Scope.Steps.Add("sealed");
#endif
        }
#endif
#if C2_ATOMIC_TEST
        useFramePoses = frameHasOrientation && PrepareFramePoses(operations, positions, motions, out _);
#endif
        ReserveForRegistrations(checked(acceptedCreateCount+ordinaryCreates));
        int processedDue = 0;
        int applied = 0;
        bool staticChanged = false;
        List<EntityDue> dueItems = new List<EntityDue>();
        ClosedWrite = true;
        atomicHostActive = transactionStaging = safety.DirectHost = true;
        movement.BeginTransaction();
        publication.OpenNotices();
        subscriptions.OpenNotices();
        dispatcher.OpenNotices();
        {
#if AOI_INTEREST_R2
            interest?.BeginRegion();
            bool reconcile = interest != null && interest.Prepare(observerBatch, acceptedRectangles);
#if AOI_INTEREST_R2 && W1_SCOPE
        Authority?.Scope.Steps.Add("prepare");
#endif
#endif
            if (nowTick > oldTick)
            {
                dueBook.AdvanceTo(nowTick);
#if AOI_INTEREST_R2 && W1_SCOPE
        Authority?.Scope.Steps.Add("advance");
#endif
            }
            bool ordinaryChanged=false;
            // Distinct ordinary records are owned by this Span; compatibility events retain their
            // affected slot only. Ordinary removals must precede later same-slot legacy reservations.
            if (!sealedEntities.IsEmpty && !ApplyFinalEntityStates(sealedEntities,entityLifecycle,ref applied,out ordinaryChanged))
                return new PublicBatchTickResult(false,false,0,0,oldVersion);
            applied += ordinaryAccepted;
            if (!ApplyEntityOperations(operations, positions, motions, hasLayerCoverage, useFramePoses, orderedPointArray, effectivePoints, ref applied, out bool entityChanged))
                return new PublicBatchTickResult(false,false,0,0,oldVersion);
            entityChanged |= ordinaryChanged;
#if AOI_INTEREST_R2
    #if W1_SCOPE
        Authority?.Scope.Steps.Add("apply");
#endif
        if (Authority != null && !interest.Recover(ref entityChanged))
        {
            return new PublicBatchTickResult(false, false, 0, 0, oldVersion);
        }
#if W1_SCOPE
        if (reconcile) Authority?.Scope.Steps.Add("reconcile");
#endif
        if ((reconcile && !interest.Reconcile()) || (interest != null && !interest.FinishRegion()))
            {
                return new PublicBatchTickResult(false, false, 0, 0, oldVersion);
            }
#endif
    #if AOI_INTEREST_R2 && W1_SCOPE
        Authority?.Scope.Steps.Add("static");
#endif
        if (beginStatic != null)
            {
                StaticCommitStatus staticStatus = beginStatic();
                if (staticStatus != StaticCommitStatus.Changed && staticStatus != StaticCommitStatus.Unchanged)
                {
                    return new PublicBatchTickResult(false, false, 0, 0, oldVersion);
                }
                staticChanged = staticStatus == StaticCommitStatus.Changed;
            }
    #if AOI_INTEREST_R2 && W1_SCOPE
        Authority?.Scope.Steps.Add("drain");
#endif
#if AOI_INTEREST_R2 && W1_SCOPE
        Authority?.Scope.Capture(dueBook, nowTick);
#endif
        DrainDueInto(dueItems);
#if AOI_INTEREST_R2 && W1_SCOPE
        Authority?.Scope.Drained.AddRange(dueItems);
#endif
    #if AOI_INTEREST_R2 && W1_SCOPE
        Authority?.Scope.Steps.Add("process");
#endif
        if (!ProcessDueItems(dueItems, nowTick, ref processedDue))
            {
                return new PublicBatchTickResult(false, false, 0, 0, oldVersion);
            }
            bool observerChanged = observerBatch != null && HasEffectiveObserverChange(operations);
            bool stateChanged = entityChanged
#if AOI_INTEREST_R2
                || interest?.HasQualification == true
#endif
                || staticChanged || processedDue > 0 || observerChanged;
    #if AOI_INTEREST_R2 && W1_SCOPE
        Authority?.Scope.Steps.Add("publish");
#endif
        bool versionChanged = false;
            if ((stateChanged || publication.HasPending) && !PublishBatchState(stateChanged, out versionChanged))
            {
                return new PublicBatchTickResult(false, false, 0, 0, oldVersion);
            }
            CellDelta[] netChanges = versionChanged ? publication.LastPublishedChanges : Array.Empty<CellDelta>();
#if AOI_INTEREST_R2
            if (versionChanged && interest != null)
            {
                netChanges = interest.ActiveChanges(netChanges);
            }
#endif
            if (versionChanged && !SyncBatchObservers(observerBatch, netChanges, publication.PublishedVersion))
            {
                return new PublicBatchTickResult(false, false, 0, 0, oldVersion);
            }
            // 所有真实可失败的数据写入及归约均已成功；身份安装是最终可见提交点，过去的票据/时钟还可在此前恢复。
            movement.Handles.Commit();
            movement.EndTransaction();
            atomicHostActive = transactionStaging = safety.DirectHost = false;
            publication.FlushNotices();
            subscriptions.FlushNotices();
            dispatcher.FlushNotices();
            return new PublicBatchTickResult(true, versionChanged, processedDue, applied, publication.PublishedVersion);
        }
    }

    private struct SimulatedTransform
    {
        public ShapeConfig Shape;
        public Rotation Rotation;
        public Position Position;
    }

#if AOI_INTEREST_R2 && !C2_ATOMIC_TEST
    /// <summary>逐槽确认位置下标，不按列表长度推定命令类型或冷段展开次序。</summary>
    private static bool HasOrderedPositions(List<PublicBatchSlot> slots)
    {
        int index = 0;
        foreach (PublicBatchSlot slot in slots)
        {
            if (slot.Kind != PublicBatchKind.SetPosition || slot.PositionIndex != index)
            {
                return false;
            }

            index++;
        }

        return true;
    }

    /// <summary>同一条已发布点流预检共用一次完整会话和代次查找。</summary>
    private sealed partial class InterestPartition
    {
        /// <summary>仅在顺序纯位置批中调用。热实体仍校验已发布完整键，普通和超域实体回到完整几何校验。</summary>
        internal bool ValidateOrderedPositions(List<PublicPositionWrite> positions)
        {
            foreach (PublicPositionWrite sample in positions)
            {
                EntityHandle entity = sample.Entity;
                if (IsMeasuredEntry(entity) && MeasuredGrid.Supports(sample.Position))
                {
                    if (!entries[entity.Slot].Cold && !host.movement.ContainsEntity(entity, latest: false))
                    {
                        return false;
                    }
                }
                else if (!host.ValidatePublishedPoint(in sample))
                {
                    return false;
                }
            }

            return true;
        }
    }

    /// <summary>只认全位置前缀和全删建尾部。冷点展开后位置下标可能乱序，仍按命令槽读取。</summary>
    private static bool HasLifecycleTail(List<PublicBatchSlot> slots, int split)
    {
        for (int i = slots.Count - 1; i >= split; i--)
        {
            if (slots[i].Command?.Kind is not (PublicBatchKind.Remove or PublicBatchKind.Create))
            {
                return false;
            }
        }
        for (int i = 0; i < split; i++)
        {
            PublicBatchSlot slot = slots[i];
            if (slot.Command != null || slot.PositionIndex < 0 || slot.Kind != PublicBatchKind.SetPosition)
            {
                return false;
            }
        }
        return true;
    }
#endif

    private bool ValidatePublishedPoint(in PublicPositionWrite sample)
    {
#if AOI_INTEREST_R2 && !C2_ATOMIC_TEST
        // Registered point-stream shapes are bounded at creation and cannot rotate or change shape.
        // Check the same complete published key without copying a snapshot just to prove placement again.
        if (PointFirst && IsMeasured(sample.Entity) && MeasuredGrid.Supports(sample.Position)
            && options.Layer is IndexLayer.Fine or IndexLayer.Coarse or IndexLayer.Large)
        {
            return movement.ContainsEntity(sample.Entity, latest: false);
        }
#endif
        return movement.TryGetPublished(sample.Entity, out EntitySnapshot state)
            && PublicCanPlace(sample.Position, state.Shape, state.Orientation);
    }

    private bool ValidateBatchGeometry(IReadOnlyList<PublicBatchSlot> operations, List<PublicPositionWrite> positions, List<PublicMotionWrite> motions,
        int transformCapacityHint,
        out int acceptedCreateCount, out bool hasLayerCoverage, out bool hasObserverOperations, out bool orderedPointArray)
    {
        orderedPointArray = false;
        acceptedCreateCount = 0;
        hasLayerCoverage = false;
        hasObserverOperations = false;
#if AOI_INTEREST_R2
        bool compact = PendingColdCount != 0;
        if (compact)
        {
            if (operations.Count == 0)
            {
                return positions.Count == 0 && motions.Count == 0 && transformCapacityHint == 0 && PendingColdRuns.IsEmpty;
            }
            if (motions.Count != 0 || !ValidColdRuns(operations.Count))
            {
                return false;
            }
        }
#endif
        // 这三类命令不改变实体身份、体型或朝向。若含其他操作，整批仍从第一项开始模拟。
        static bool CanUsePublishedGeometry(PublicBatchKind kind)
        {
            return kind is PublicBatchKind.SetPosition or PublicBatchKind.SetMotion or PublicBatchKind.UpdateObserver;
        }

        bool publishedOnly = false;
        if (operations is List<PublicBatchSlot> batch && batch.Count > 0)
        {
#if AOI_INTEREST_R2 && !C2_ATOMIC_TEST
            if (!compact && PointFirst && positions.Count == batch.Count && operations.GetType() == typeof(List<PublicBatchSlot>) && options.Layer is IndexLayer.Fine or IndexLayer.Coarse or IndexLayer.Large && HasOrderedPositions(batch))
            {
                bool valid = interest.ValidateOrderedPositions(positions);
                // Same validation certifies the compact typed array is exactly the admitted physical order.
                orderedPointArray = valid && Authority == null;
                return valid;
            }
#endif
            publishedOnly = CanUsePublishedGeometry(batch[0].Kind);
            for (int i = batch.Count - 1; publishedOnly && i > 0; i--)
            {
#if C2_ATOMIC_TEST
                global::WorldSpatial.V1.Contracts.X07StructureDiagnostics.Count("New.Visit.Local.PublicFacadeBatch.BatchKind", 1);
#endif
                publishedOnly = CanUsePublishedGeometry(batch[i].Kind);
            }
        }
        int simulationStart = 0;
#if AOI_INTEREST_R2 && !C2_ATOMIC_TEST
        if (!publishedOnly && !compact && PointFirst && positions.Count > 0 && operations.Count > positions.Count
            && operations.GetType() == typeof(List<PublicBatchSlot>)
            && HasLifecycleTail((List<PublicBatchSlot>)operations, positions.Count))
        {
            // 位置不改身份、形状或朝向。尾部只检查移除身份和新建几何，不读旧位置。
            simulationStart = positions.Count;
            for (int i = 0; i < simulationStart; i++)
            {
                PublicPositionWrite sample = positions[operations[i].PositionIndex];
                if (!ValidatePublishedPoint(in sample))
                {
                    return false;
                }
            }
            transformCapacityHint = Math.Min(transformCapacityHint, operations.Count - simulationStart);
        }
#endif
        // 删建沿用原命令序号、预留行和完整代次校验。其余混批从头模拟。
        Dictionary<EntityHandle, SimulatedTransform> transforms = publishedOnly
            ? null
            : new Dictionary<EntityHandle, SimulatedTransform>(transformCapacityHint);
        HashSet<EntityHandle> removed = null;
        for (int i = simulationStart; i < operations.Count; i++)
        {
#if C2_ATOMIC_TEST
            global::WorldSpatial.V1.Contracts.X07StructureDiagnostics.Count("Legacy.Visit.Local.PublicFacadeBatch.262", 1);
#endif
            PublicBatchSlot slot = operations[i];
#if AOI_INTEREST_R2
            // publishedOnly 还接受运动命令，不能用它替代混排白名单。
            if (compact && slot.Kind != PublicBatchKind.SetPosition && slot.Kind != PublicBatchKind.UpdateObserver)
            {
                return false;
            }
#endif
            if (slot.Kind == PublicBatchKind.SetPosition)
            {
                PublicPositionWrite sample = positions[slot.PositionIndex];
                if (publishedOnly)
                {
#if AOI_INTEREST_R2
                    if (IsCold(sample.Entity))
                    {
                        if (compact)
                        {
                            return false;
                        }
                        if (MeasuredGrid.Supports(sample.Position))
                        {
                            continue;
                        }
                    }
#endif
                    if (!ValidatePublishedPoint(in sample))
                    {
                        return false;
                    }
                    continue;
                }
                if ((removed != null && removed.Contains(sample.Entity))
                    || !ResolveSimulated(sample.Entity, transforms, out SimulatedTransform simulated, cacheOnRead: false)
                    || !PublicCanPlace(sample.Position, simulated.Shape, simulated.Rotation))
                {
                    return false;
                }
                simulated.Position = sample.Position;
                transforms[sample.Entity] = simulated;
                continue;
            }
            if (slot.Kind == PublicBatchKind.SetMotion)
            {
                EntityHandle entity = motions[slot.MotionIndex].Entity;
                // 计划修订在执行时按原序核验。混批不得退回读取本批已删除的身份。
                if (publishedOnly ? !movement.ContainsEntity(entity, latest: false)
                    : (removed != null && removed.Contains(entity)) || !ResolveSimulated(entity, transforms, out _))
                {
                    return false;
                }
                continue;
            }
            PublicBatchOperation op = slot.Command;
            if (publishedOnly)
            {
                // 此路径剩余的只有观察者更新。
                hasObserverOperations = true;
                continue;
            }
            // 已在本批移除的旧身份不能再回退查找上一次发布的几何。
            if (removed != null && removed.Contains(op.Entity))
            {
                return false;
            }
            switch (op.Kind)
            {
                case PublicBatchKind.Create:
                    // Create必须对应受理时锁定的本批预留行，不能把已发布或无关候选身份当成新建。
                    // RecordedRow同时保留同批已经净取消的预留；不能只查最终可写层。
                    if (op.Entity == default || transforms.ContainsKey(op.Entity)
                        || movement.Handles.TryResolveCommitted(op.Entity, out _)
                        || !movement.Handles.TryResolveRecordedRow(op.Entity, out int reservedRow)
                        || reservedRow != (op.ReservedRow>=0 ? op.ReservedRow : (long)DenseRowCount + i)
                        || !PublicAoiWorld.IsValidShape(op.Shape)
                        || !PublicCanPlace(op.Position, op.Shape, Rotation.Identity))
                    {
                        return false;
                    }
                    transforms[op.Entity] = new SimulatedTransform
                    {
                        Shape = op.Shape,
                        Rotation = Rotation.Identity,
                        Position = op.Position
                    };
                    // 净取消、删后重生仍是已受理 Create，保守上界不使用净活体数。
                    acceptedCreateCount++;
                    break;
                case PublicBatchKind.FinalSnapshot:
                {
                    FrameEntityChange final=op.FinalSnapshot;
                    if(final.Entity!=op.Entity || final.Removed || !PublicAoiWorld.IsValidShape(final.Shape)
                        || !PublicAoiWorld.IsValidRotation(final.Rotation) || !PublicCanPlace(final.Position,final.Shape,final.Rotation))
                        return false;
                    if(final.Created)
                    {
                        if (transforms.ContainsKey(final.Entity) || movement.Handles.TryResolveCommitted(final.Entity,out _)
                            || !movement.Handles.TryResolveRecordedRow(final.Entity,out _))return false;
                        acceptedCreateCount++;
                    }
                    else if(!ResolveSimulated(final.Entity,transforms,out _)) return false;
                    transforms[final.Entity]=new SimulatedTransform{Position=final.Position,Rotation=final.Rotation,Shape=final.Shape};
                    break;
                }
                case PublicBatchKind.SetShape:
                {
                    if (!ResolveSimulated(op.Entity, transforms, out SimulatedTransform transform, cacheOnRead: false))
                    {
                        return false;
                    }
                    transform.Shape = op.Shape;
                    if (!PublicAoiWorld.IsValidShape(transform.Shape)
                        || !PublicCanPlace(transform.Position, transform.Shape, transform.Rotation))
                    {
                        return false;
                    }
                    transforms[op.Entity] = transform;
                    break;
                }
                case PublicBatchKind.SetOrientation:
                {
                    if (!ResolveSimulated(op.Entity, transforms, out SimulatedTransform transform, cacheOnRead: false))
                    {
                        return false;
                    }
                    transform.Rotation = op.Orientation;
                    if (!PublicAoiWorld.IsValidRotation(transform.Rotation)
                        || !PublicCanPlace(transform.Position, transform.Shape, transform.Rotation))
                    {
                        return false;
                    }
                    transforms[op.Entity] = transform;
                    break;
                }
                case PublicBatchKind.Remove:
                    if (!ResolveSimulated(op.Entity, transforms, out _))
                    {
                        return false;
                    }
                    removed ??= new HashSet<EntityHandle>();
                    removed.Add(op.Entity);
                    transforms.Remove(op.Entity);
                    break;
                case PublicBatchKind.InvalidateMotion:
                case PublicBatchKind.LayerCoverage:
                    // 只核实体目标在本批顺序下存在，不在此卡更改运动计划或覆盖语义。
                    if (!ResolveSimulated(op.Entity, transforms, out _))
                    {
                        return false;
                    }
                    hasLayerCoverage |= op.Kind == PublicBatchKind.LayerCoverage;
                    break;
                case PublicBatchKind.RegisterObserver:
                case PublicBatchKind.UpdateObserver:
                case PublicBatchKind.RemoveObserver:
                    hasObserverOperations = true;
                    break;
                default:
                    break;
            }
        }
        return true;
    }

    private bool ResolveSimulated(EntityHandle entity, Dictionary<EntityHandle, SimulatedTransform> transforms,
        out SimulatedTransform transform, bool cacheOnRead = true)
    {
        if (transforms.TryGetValue(entity, out transform))
        {
            return true;
        }
        if (movement.TryGetPublished(entity, out EntitySnapshot state))
        {
            transform = new SimulatedTransform
            {
                Shape = state.Shape,
                Rotation = state.Orientation,
                Position = state.Position
            };
            // 变换命令在校验成功后写入新值，避免在同一键上先写旧值。
            if (cacheOnRead)
            {
                transforms[entity] = transform;
            }
            return true;
        }
        transform = new SimulatedTransform { Rotation = Rotation.Identity };
        return false;
    }

    // Stable entity-slot indexed frame reduction; do not move/remove any admitted command slots.
    // Lifecycle, explicit geometry/plan barriers, measured streams and authority retain their original route.
    private struct FramePose
    {
        internal int Stamp, First, Count;
        internal EntityHandle Entity;
        internal Position Position;
        internal Rotation Rotation, OriginalRotation;
        internal bool HasPosition, HasOrientation, Blocked, Ready;
    }
    private FramePose[] framePoses = Array.Empty<FramePose>();
    private int framePoseStamp;
    private readonly List<int> frameTouched = new();

    private bool PrepareFramePoses(IReadOnlyList<PublicBatchSlot> operations, List<PublicPositionWrite> positions, List<PublicMotionWrite> motions,
        out bool finalPosePreflight)
    {
        finalPosePreflight = false;
        bool pure = operations.Count != 0 && motions.Count == 0;
        int nextPosition = 0;
#if AOI_INTEREST_R2
        if (PendingColdCount != 0 || Authority != null) return false;
#endif
        if (framePoseStamp == int.MaxValue) { Array.Clear(framePoses, 0, framePoses.Length); framePoseStamp = 0; }
        framePoseStamp++;
        frameTouched.Clear();
        for (int i = 0; i < operations.Count; i++)
        {
            PublicBatchSlot slot = operations[i];
            if (slot.Command == null && slot.PositionIndex < 0) return false;
            EntityHandle entity;
            switch (slot.Kind)
            {
                case PublicBatchKind.SetPosition:
                    if ((uint)slot.PositionIndex >= (uint)positions.Count) return false;
                    pure &= slot.PositionIndex == nextPosition++;
                    entity = positions[slot.PositionIndex].Entity;
                    break;
                case PublicBatchKind.SetOrientation: entity = slot.Command.Entity; break;
                // Real ordered events are not yet reduced across entities. Keep the whole mixed batch on the old route.
                case PublicBatchKind.SetMotion:
                case PublicBatchKind.SetShape:
                case PublicBatchKind.InvalidateMotion:
                case PublicBatchKind.LayerCoverage:
                case PublicBatchKind.Create:
                case PublicBatchKind.Remove: return false;
                default: pure = false; continue;
            }
            if (entity.Generation <= 0 || entity.Slot < 0 || entity.Owner != owner) return false;
            int index = entity.Slot;
            if (index >= framePoses.Length) Array.Resize(ref framePoses, Math.Max(index + 1, framePoses.Length * 2));
            ref FramePose row = ref framePoses[index];
            if (row.Stamp != framePoseStamp)
            {
                row = new FramePose { Stamp = framePoseStamp, Entity = entity, First = i };
                frameTouched.Add(index);
            }
            if (row.Entity != entity) { row.Blocked = true; continue; }
            if (slot.Kind == PublicBatchKind.SetPosition)
            {
                PublicPositionWrite sample = positions[slot.PositionIndex];
                row.Position = sample.Position;
                row.HasPosition = true;
                row.Count = checked(row.Count + sample.PositionWriteCount);
            }
            else if (slot.Kind == PublicBatchKind.SetOrientation)
            {
                row.Rotation = slot.Command.Orientation;
                row.HasOrientation = true;
                row.Count = checked(row.Count + 1);
            }
            else row.Blocked = true;
        }
        bool ready = false;
        bool all = pure && nextPosition == positions.Count;
        foreach (int index in frameTouched)
        {
            ref FramePose row = ref framePoses[index];
            if (row.Blocked || row.Count <= 0 || layerStates.ContainsKey(row.Entity)) { all = false; continue; }
#if AOI_INTEREST_R2
            if (IsMeasured(row.Entity)) { all = false; continue; }
#endif
            if (!movement.TryGetPublished(row.Entity, out EntitySnapshot initial)) { all = false; continue; }
            row.OriginalRotation = initial.Orientation;
            if (!row.HasPosition) row.Position = initial.Position;
            if (!row.HasOrientation) row.Rotation = initial.Orientation;
            if (!PublicAoiWorld.IsValidRotation(row.Rotation)
                || !PublicCanPlace(row.Position, initial.Shape, row.Rotation)) { all = false; continue; }
            // Pose-only rows without orientation can also consume their already admitted final point.
            row.Ready = row.HasOrientation || pure;
            ready |= row.Ready;
            all &= row.Ready;
        }
        finalPosePreflight = all && ready;
        return ready;
    }

    private WriteStatus ApplyFramePose(in FramePose pose)
    {
        if (pose.Rotation != pose.OriginalRotation)
            return PublicSetFrameOrientation(pose.Entity, pose.Rotation, pose.Position, pose.Count, allowRetention:!pose.HasPosition);
        if (pose.HasPosition)
            return SetPositionCore(pose.Entity, pose.Position, pose.Count);
        // Exact same final rotation and no position sample: advance logical pose version without invalidating
        // the unchanged geometry, movement evidence or appointment. The ordinary certificate fast path likewise
        // keeps backend actual geometry while advancing the authoritative A03 pose version.
        return movement.WriteAndCommitSample(pose.Entity, pose.Position, pose.Count,
            keepMotion: true, hasWorkingSnapshot: true);
    }

    // AOI manager: consume the externally sealed final state array exactly once. Derivations remain here.
    private bool ApplyFinalEntityStates(Span<FrameEntityChange> frame, bool lifecycle, ref int applied, out bool changed)
    {
        changed = false;
#if AOI_INTEREST_R2 && !C2_ATOMIC_TEST
        if (interest != null && interest.CanPartitionFinalStates)
            return interest.ApplyFinalStates(frame, lifecycle, ref applied, out changed);
#endif
        foreach (ref readonly FrameEntityChange row in frame)
        {
#if AOI_INTEREST_R2 && !C2_ATOMIC_TEST
            if (!row.Removed && interest != null && !interest.LeaveGenericForLegacy(row.Entity)) return false;
#endif
            if (!ApplyFinalEntity(in row, ref applied, ref changed)) return false;
        }
        return true;
    }

    private bool ApplyFinalEntity(in FrameEntityChange row, ref int applied, ref bool changed, EntitySnapshot? current=null,bool allowOrientationRetention=true)
    {
        {
            if (row.Removed)
            {
                // A transient generation never became visible. Handle reservation still commits removal/generation watermark.
                if (!row.Created)
                {
                    if (Remove(row.Entity) != WriteStatus.Queued) return false;
#if AOI_INTEREST_R2
                    interest?.Forget(row.Entity);
#endif
                    changed = true;
                }
            }
            else if (row.Created)
            {
                PublicBatchOperation measuredOperation = null;
#if AOI_INTEREST_R2
                if (row.Measured)
                    measuredOperation = new PublicBatchOperation { Kind = PublicBatchKind.Create, Entity = row.Entity,
                        Position = row.Position, Shape = row.Shape, Measured = true };
#endif
                if (!ApplyReservedCreateCore(row.Entity, row.Position, row.Rotation, row.Shape, measuredOperation)) return false;
                changed = true;
            }
            else
            {
#if AOI_INTEREST_R2
                if (row.Measured)
                {
                    var final = new PublicPositionWrite(row.Entity, row.Position, 1);
                    if (!interest.TryMoveFinalMeasured(in final, out WriteStatus status, out bool pointChanged)
                        || status != WriteStatus.Queued) return false;
                    changed |= pointChanged;
                    return true;
                }
#endif
                EntitySnapshot previous;
                if(current.HasValue)previous=current.Value;
                else if(!TryGetMaintenanceEntity(row.Entity,out previous))return false;
                bool positionChanged=previous.Position!=row.Position,rotationChanged=previous.Orientation!=row.Rotation,shapeChanged=previous.Shape!=row.Shape;
#if !C2_ATOMIC_TEST
                if (allowOrientationRetention && rotationChanged && !shapeChanged &&
                    atomicHostActive && previous.HasMotionPlan && !layerStates.ContainsKey(row.Entity))
                {
                    WriteStatus retained=safety.TryOrient(row.Entity,in previous,row.Rotation,row.Position);
                    if (retained != WriteStatus.InvalidInput)
                    {
                        if (retained != WriteStatus.Queued) return false;
                        changed=true;
                        return true;
                    }
                }
#endif
                if (rotationChanged || shapeChanged)
                {
                    if (PublicSetEffectiveTransform(row.Entity, row.Position, row.Rotation, row.Shape) != WriteStatus.Queued) return false;
                }
                else if (positionChanged)
                {
                    // Actual final sample and real tick drive safety. Do not manufacture a guaranteed-linear plan.
                    if (ApplyPositionFromSnapshot(row.Entity, row.Position, 1, in previous) != WriteStatus.Queued) return false;
                }
                changed |= positionChanged || rotationChanged || shapeChanged;
            }
        }
        return true;
    }

    private bool ApplyEntityOperations(IReadOnlyList<PublicBatchSlot> operations, List<PublicPositionWrite> positions, List<PublicMotionWrite> motions,
        bool hasLayerCoverage, bool useFramePoses, bool orderedPointArray, bool effectivePoints,
        ref int applied, out bool stateChanged)
    {
        stateChanged = false;
#if AOI_INTEREST_R2
        int coldCount = PendingColdCount;
#if !C2_ATOMIC_TEST
        if (orderedPointArray)
        {
            if (!interest.ApplyOrderedPositions(positions, ref applied, effectivePoints, out stateChanged)) return false;
            return true;
        }
#endif
        int nextRun = 0;
        if (coldCount != 0 && operations.Count == 0)
        {
            if (!interest.ApplyPending(0, coldCount, effectivePoints, out stateChanged))
            {
                return false;
            }
            interest.FinishPending();
            applied += coldCount;
            return true;
        }
#endif
        // 预检已确认有显式覆盖时，仍须在任何实体写入前捕获首触前像。
        Dictionary<EntityHandle, LayerSnapshot> coverageBefore = hasLayerCoverage ? new Dictionary<EntityHandle, LayerSnapshot>() : null;
        List<EntityHandle> coverageEntities = hasLayerCoverage ? new List<EntityHandle>() : null;
        for (int i = 0; hasLayerCoverage && i < operations.Count; i++)
        {
#if C2_ATOMIC_TEST
            global::WorldSpatial.V1.Contracts.X07StructureDiagnostics.Count("Legacy.Visit.Local.PublicFacadeBatch.392", 1);
#endif
            PublicBatchOperation coverage = operations[i].Command;
            if (coverage != null && coverage.Kind == PublicBatchKind.LayerCoverage && !coverageBefore.ContainsKey(coverage.Entity))
            {
                coverageBefore.Add(coverage.Entity, CaptureLayerSnapshot(coverage.Entity));
#if C2_ATOMIC_TEST
                global::WorldSpatial.V1.Contracts.X07StructureDiagnostics.Count("Legacy.Journal.CoverageBefore", 1);
#endif
                coverageEntities.Add(coverage.Entity);
            }
        }
        HashSet<EntityHandle> explicitMotionEntities = null;
        for (int i = 0; i < operations.Count; i++)
        {
#if C2_ATOMIC_TEST
            global::WorldSpatial.V1.Contracts.X07StructureDiagnostics.Count("Legacy.Visit.Local.PublicFacadeBatch.400", 1);
#endif
#if AOI_INTEREST_R2
            if (coldCount != 0 && !ApplyColdBefore(i, ref nextRun, ref applied, ref stateChanged, effectivePoints))
            {
                return false;
            }
#endif
            PublicBatchSlot slot = operations[i];
            PublicBatchOperation op = slot.Command;
#if AOI_INTEREST_R2 && !C2_ATOMIC_TEST
            if (interest != null)
            {
                EntityHandle legacyEntity = slot.Kind == PublicBatchKind.SetPosition ? positions[slot.PositionIndex].Entity :
                    slot.Kind == PublicBatchKind.SetMotion ? motions[slot.MotionIndex].Entity : op != null ? op.Entity : default;
                if (slot.Kind != PublicBatchKind.Remove && legacyEntity != default && !interest.LeaveGenericForLegacy(legacyEntity)) return false;
            }
#endif
            if (useFramePoses && (slot.Kind == PublicBatchKind.SetPosition || slot.Kind == PublicBatchKind.SetOrientation))
            {
                EntityHandle entity = slot.Kind == PublicBatchKind.SetPosition ? positions[slot.PositionIndex].Entity : op.Entity;
                ref FramePose change = ref framePoses[entity.Slot];
                if (change.Stamp == framePoseStamp && change.Entity == entity && change.Ready)
                {
                    if (i != change.First) continue;
                    if (ApplyFramePose(in change) != WriteStatus.Queued) return false;
                    applied += change.Count;
                    stateChanged = true;
                    continue;
                }
            }
            switch (slot.Kind)
            {
                case PublicBatchKind.FinalSnapshot:
                    FrameEntityChange prefix=op.FinalSnapshot;
                    if(!ApplyFinalEntity(in prefix,ref applied,ref stateChanged,allowOrientationRetention:false))return false;
                    applied+=op.FinalAccepted;
                    break;
                case PublicBatchKind.Create:
                    if (!ApplyReservedCreate(op))
                    {
                        return false;
                    }
                    applied++;
                    stateChanged = true;
                    break;
                case PublicBatchKind.Remove:
                    if (Remove(op.Entity) != WriteStatus.Queued)
                    {
                        return false;
                    }
#if AOI_INTEREST_R2
                    interest?.Forget(op.Entity);
#endif
                    applied++;
                    stateChanged = true;
                    break;
                case PublicBatchKind.SetPosition:
                    PublicPositionWrite sample = positions[slot.PositionIndex];
#if AOI_INTEREST_R2
#if !C2_ATOMIC_TEST
                    if (effectivePoints && interest != null && interest.TryMoveFinalMeasured(in sample, out WriteStatus finalStatus, out bool effectivePoint))
                    {
                        if (finalStatus != WriteStatus.Queued) return false;
                        applied += sample.PositionWriteCount;
                        stateChanged |= effectivePoint;
                        break;
                    }
#endif
                    WriteStatus appliedPosition = interest == null
                        ? SetPositionCore(sample.Entity, sample.Position, sample.PositionWriteCount)
                        : interest.Move(in sample);
                    if (appliedPosition != WriteStatus.Queued)
#else
                    if (SetPositionCore(sample.Entity, sample.Position, sample.PositionWriteCount) != WriteStatus.Queued)
#endif
                    {
                        return false;
                    }
                    applied += sample.PositionWriteCount;
                    stateChanged = true;
                    break;
                case PublicBatchKind.SetMotion:
                    PublicMotionWrite motion = motions[slot.MotionIndex];
    #if AOI_INTEREST_R2
                if ((Authority != null ? interest.SetPlan(motion.Entity, motion.Plan) :
                    PointFirst ? interest.OfferMotion(motion.Entity, motion.Plan) :
                    PublicSetMotion(motion.Entity, motion.Plan)) != WriteStatus.Queued)
#else
                if (PublicSetMotion(motion.Entity, motion.Plan) != WriteStatus.Queued)
#endif
                    {
                        return false;
                    }
                    applied++;
                    stateChanged = true;
                    break;
                case PublicBatchKind.SetOrientation:
                    // An explicit same-handle Motion within this batch retains its legacy ordering.
                    if (motions.Count != 0 && explicitMotionEntities == null)
                    {
                        explicitMotionEntities = new HashSet<EntityHandle>();
                        for (int m = 0; m < motions.Count; m++)
                            explicitMotionEntities.Add(motions[m].Entity);
                    }
                    if (PublicSetOrientation(op.Entity, op.Orientation,
                            explicitMotionEntities == null || !explicitMotionEntities.Contains(op.Entity)) != WriteStatus.Queued)
                    {
                        return false;
                    }
                    applied++;
                    stateChanged = true;
                    break;
                case PublicBatchKind.SetShape:
                    if (PublicSetShape(op.Entity, op.Shape) != WriteStatus.Queued)
                    {
                        return false;
                    }
                    applied++;
                    stateChanged = true;
                    break;
                case PublicBatchKind.InvalidateMotion:
    #if AOI_INTEREST_R2
                if ((Authority != null ? interest.InvalidatePlan(op.Entity) :
                    PublicInvalidateMotion(op.Entity)) != WriteStatus.Queued)
#else
                if (PublicInvalidateMotion(op.Entity) != WriteStatus.Queued)
#endif
                    {
                        return false;
                    }
                    applied++;
                    stateChanged = true;
                    break;
                case PublicBatchKind.LayerCoverage:
                    LayerDecision decision = UpdateLayerCoverage(op.Entity, op.Coverage);
                    if (decision.Status != LayerRouteStatus.Applied && decision.Status != LayerRouteStatus.Unchanged)
                    {
                        return false;
                    }
                    applied++;
                    break;
                case PublicBatchKind.ImportStatic:
                case PublicBatchKind.UnloadStatic:
                    break;
                default:
                    break;
            }
        }
#if AOI_INTEREST_R2
        if (coldCount != 0)
        {
            if (!ApplyColdBefore(operations.Count, ref nextRun, ref applied, ref stateChanged, effectivePoints))
            {
                return false;
            }
            interest.FinishPending();
        }
#endif
        for (int i = 0; hasLayerCoverage && i < coverageEntities.Count; i++)
        {
#if C2_ATOMIC_TEST
            global::WorldSpatial.V1.Contracts.X07StructureDiagnostics.Count("Legacy.Visit.Local.PublicFacadeBatch.476", 1);
#endif
            EntityHandle entity = coverageEntities[i];
            if (!SameLayerSnapshot(coverageBefore[entity], CaptureLayerSnapshot(entity)))
            {
                stateChanged = true;
            }
        }
        return true;
    }

#if AOI_INTEREST_R2
    /// <summary>按普通槽锚点应用隐式前缀或唯一匹配的连续冷段。失败原地停止，不能触及后段。</summary>
    private bool ApplyColdBefore(int anchor, ref int nextRun, ref int applied, ref bool stateChanged, bool effectivePoints)
    {
        ReadOnlySpan<ColdRun> runs = interest.PendingRuns;
        int start;
        int length;
        if (anchor == 0)
        {
            start = 0;
            length = runs.IsEmpty ? interest.Count : runs[0].Start;
            if (length == 0)
            {
                return true;
            }
        }
        else
        {
            if (nextRun == runs.Length || runs[nextRun].BeforeRegularCount != anchor)
            {
                return true;
            }
            start = runs[nextRun].Start;
            length = runs[nextRun].Count;
            nextRun++;
        }
        if (!interest.ApplyPending(start, length, effectivePoints, out bool coldChanged))
        {
            return false;
        }
        applied += length;
        stateChanged |= coldChanged;
        return true;
    }
#endif

    private bool HasEffectiveObserverChange(IReadOnlyList<PublicBatchSlot> operations)
    {
        HashSet<ObserverHandle> pendingNew = new HashSet<ObserverHandle>();
        for (int i = 0; i < operations.Count; i++)
        {
#if C2_ATOMIC_TEST
            global::WorldSpatial.V1.Contracts.X07StructureDiagnostics.Count("Legacy.Visit.Local.PublicFacadeBatch.490", 1);
#endif
            PublicBatchOperation op = operations[i].Command;
            if (op == null)
            {
                continue;
            }
            if (op.Kind == PublicBatchKind.RegisterObserver)
            {
                pendingNew.Add(op.Observer);
            }
            else if (op.Kind == PublicBatchKind.UpdateObserver)
            {
                if (pendingNew.Contains(op.Observer))
                {
                    continue;
                }
                return true;
            }
            else if (op.Kind == PublicBatchKind.RemoveObserver)
            {
                if (pendingNew.Remove(op.Observer))
                {
                    continue;
                }
                return true;
            }
        }
        return pendingNew.Count > 0;
    }

    /// <summary>单实体分层覆盖与路由的批前或批后快照。</summary>
    private readonly struct LayerSnapshot
    {
        public LayerSnapshot(CellKey[] cells, DynamicRoute route, BakedCell[] coverage)
        {
            Cells = cells;
            Route = route;
            Coverage = coverage;
        }

        public CellKey[] Cells { get; }
        public DynamicRoute Route { get; }
        public BakedCell[] Coverage { get; }
    }

    private LayerSnapshot CaptureLayerSnapshot(EntityHandle entity)
    {
        CellKey[] cells = GetObserverCells(entity);
        bool hasRoute = layerRouter.TryGetRoute(entity, out DynamicRoute route);
        BakedCell[] coverage = layerStates.TryGetValue(entity, out LayerCoverageState state)
            ? (BakedCell[])state.Coverage.Clone()
            : Array.Empty<BakedCell>();
#if C2_ATOMIC_TEST
            global::WorldSpatial.V1.Contracts.X07StructureDiagnostics.Count("Legacy.Copy.ExplicitCoverage", coverage.Length);
#endif
        return new LayerSnapshot(cells, hasRoute ? route : DynamicRoute.None, coverage);
    }

    private static bool SameLayerSnapshot(LayerSnapshot left, LayerSnapshot right)
    {
        if (left.Route != right.Route || left.Cells.Length != right.Cells.Length ||
            left.Coverage.Length != right.Coverage.Length)
        {
            return false;
        }
        for (int i = 0; i < left.Cells.Length; i++)
        {
#if C2_ATOMIC_TEST
            global::WorldSpatial.V1.Contracts.X07StructureDiagnostics.Count("Legacy.Visit.Cell.PublicFacadeBatch.549", 1);
#endif
            if (left.Cells[i] != right.Cells[i])
            {
                return false;
            }
        }
        for (int i = 0; i < left.Coverage.Length; i++)
        {
#if C2_ATOMIC_TEST
            global::WorldSpatial.V1.Contracts.X07StructureDiagnostics.Count("Legacy.Visit.Local.PublicFacadeBatch.556", 1);
#endif
            if (left.Coverage[i] != right.Coverage[i])
            {
                return false;
            }
        }
        return true;
    }

    private bool ApplyReservedCreate(PublicBatchOperation op)
        => ApplyReservedCreateCore(op.Entity, op.Position, Rotation.Identity, op.Shape, op);

    private bool ApplyReservedCreateCore(EntityHandle entity, Position position, Rotation orientation, ShapeConfig shape, PublicBatchOperation measuredOperation, bool? classifiedHot = null)
    {
        if (entity == default(EntityHandle))
        {
            return false;
        }
        if (movement.CreateReservedFinal(entity, position, orientation, shape) != WriteStatus.Queued)
        {
            return false;
        }
        if (!movement.TryGetLatest(entity, out EntitySnapshot staged))
        {
            if (!atomicHostActive)
            {
                movement.AbortPending();
            }
            return false;
        }
#if AOI_INTEREST_R2
        bool cold = measuredOperation != null && measuredOperation.Measured ? interest.Start(measuredOperation, classifiedHot) : classifiedHot == false;
        if (!cold)
#endif
        {
            RealPose pose = ToRealPose(entity, staged);
            FatRegionResult registered = backend.Register(entity, pose, shape, null, dueBook.NowTick);
            if (registered.Outcome != FatRegionOutcome.Registered)
            {
                if (!atomicHostActive)
                {
                    movement.AbortPending();
                }
                return false;
            }
        }
        int row = denseRows.Count;
        if (!movement.Handles.StageRemap(entity, row))
        {
            if (!atomicHostActive)
            {
                backend.Remove(entity);
                movement.AbortPending();
            }
            return false;
        }
        movement.Commit();
        denseRows.Append(entity);
        AddLiveEntity(entity);
#if AOI_INTEREST_R2
        if (cold)
        {
            return true;
        }
#endif
        return SyncRouterFromA08(entity, allowReuse: false) && PublishMembershipChanges(DiffCells(entity, ReadOnlySpan<CellKey>.Empty, backend.ReadRegisteredCells(entity)));
    }

    private bool PublishBatchState(bool stateChanged, out bool versionChanged)
    {
        versionChanged = false;
        if (publication.HasPending)
        {
            PublishStatus status = publication.Commit();
            if (status == PublishStatus.Published)
            {
                versionChanged = true;
                return true;
            }
            if (status != PublishStatus.Unchanged)
            {
                PublishFailures++;
                return false;
            }
        }
        if (stateChanged)
        {
            PublishStatus empty = publication.CommitEmptyVersion();
            if (empty == PublishStatus.Published)
            {
                versionChanged = true;
                return true;
            }
            PublishFailures++;
            return false;
        }
        return true;
    }

    private void DrainDueInto(List<EntityDue> destination)
    {
        if (dueBook.TryCollectPublicBatch(destination))
            return;
        for (int guard = 0; guard < 1024; guard++)
        {
#if C2_ATOMIC_TEST
            global::WorldSpatial.V1.Contracts.X07StructureDiagnostics.Count("Legacy.Visit.Local.PublicFacadeBatch.634", 1);
#endif
            DueCollectResult collected = dueBook.DrainDueForDecision(dueScratch);
            if (collected.Status == DueCollectStatus.InsufficientCapacity)
            {
                EnsureDueScratchCapacity(collected.Required);
                continue;
            }
            // 两次领取共用本批列表，只为本轮实际追加的到期项预留容量。
            if (collected.Written > 0)
            {
                destination.EnsureCapacity(checked(destination.Count + collected.Written));
            }
            for (int i = 0; i < collected.Written; i++)
            {
#if C2_ATOMIC_TEST
                global::WorldSpatial.V1.Contracts.X07StructureDiagnostics.Count("Legacy.Visit.Local.PublicFacadeBatch.642", 1);
#endif
                destination.Add(dueScratch[i]);
            }
            return;
        }
    }

    private bool ProcessDueItems(List<EntityDue> dueItems, long tick, ref int processedDue)
    {
        if (dueItems.Count == 0)
        {
            return true;
        }

        // 单次领取，每槽仅有一个有效待决项。
        List<(EntityHandle Entity, ReadOnlyMemory<CellKey> Before)> touched = new();
        for (int i = 0; i < dueItems.Count; i++)
        {
#if C2_ATOMIC_TEST
            global::WorldSpatial.V1.Contracts.X07StructureDiagnostics.Count("Legacy.Visit.Local.PublicFacadeBatch.658", 1);
#endif
            EntityDue due = dueItems[i];
            if (!dueBook.TryConsumePendingDue(due))
            {
                continue;
            }
#if AOI_INTEREST_R2 && W1_SCOPE
            Authority?.Scope.Accepted.Add(due);
#endif
            if (!movement.Handles.TryResolveWritable(due.Entity, out _))
            {
                continue;
            }
            if (!movement.TryGetLatest(due.Entity, out EntitySnapshot state))
            {
                return false;
            }
            if (!state.HasMotionPlan || state.MotionPlan.Revision != due.MotionRevision)
            {
                continue;
            }
            // 单轮每槽仅消费一次。保留初始观察格供显式覆盖失效、重建或重签后比较。
            bool hadExplicitCoverage = layerStates.TryGetValue(due.Entity, out LayerCoverageState coverage);
            ReadOnlyMemory<CellKey> before = hadExplicitCoverage
                ? coverage.ObserverCells
                : backend.BorrowRegisteredCells(due.Entity);
            RealPose actual = ToRealPose(due.Entity, state);
            FatRegionResult rechecked = backend.ApplyActual(due.Entity, actual, state.Shape, tick);
            if (!IsActualAccepted(rechecked.Outcome))
            {
                return false;
            }
            InvalidateExplicitCoverage(due.Entity);
            SafetyIssueResult issued = safety.IssueCertificate(due.Entity, tick);
            if (!FinishDueAppointment(due.Entity, issued))
            {
                return false;
            }
            // 未换格且未重签时沿用原观察格。显式覆盖、重建、重签和故障钩子保留末格比较。
#if !C2_ATOMIC_TEST
            if (hadExplicitCoverage || rechecked.Outcome != FatRegionOutcome.Rechecked
                || issued.Status != SafetyIssueStatus.Unproven)
#endif
            {
                if (touched.Count == 0)
                {
                    touched.EnsureCapacity(dueItems.Count - i);
                }
                touched.Add((due.Entity, before));
            }
#if AOI_INTEREST_R2 && W1_SCOPE
            ScopeDue.Add(due);
#endif
            processedDue++;
            processedDueCount++;
        }
        List<CellDelta> batchChanges = new List<CellDelta>();
        for (int i = 0; i < touched.Count; i++)
        {
#if C2_ATOMIC_TEST
            global::WorldSpatial.V1.Contracts.X07StructureDiagnostics.Count("Legacy.Visit.Local.PublicFacadeBatch.698", 1);
#endif
            (EntityHandle entity, ReadOnlyMemory<CellKey> before) = touched[i];
            ReadOnlySpan<CellKey> original = before.Span;
            ReadOnlySpan<CellKey> after = ReadObserverCells(entity);
            // 只有起点和长度都相同才可省略归并，其他情况仍比较实际格差。
            if (original != after)
            {
                AppendCellChanges(entity, original, after, batchChanges);
            }
        }
        if (batchChanges.Count > 0)
        {
            return PublishMembershipChanges(batchChanges);
        }
        return true;
    }

    /// <summary>本次Tick局部冻结的最终观察者格及既有处理顺序；不会持有外部分类器或已发布成员副本。</summary>
    private sealed class PreparedObserverBatch
    {
        public List<ObserverHandle> UpdateOrder { get; } = new List<ObserverHandle>();
        public List<ObserverHandle> Removals { get; } = new List<ObserverHandle>();
        public List<ObserverHandle> NewOrder { get; } = new List<ObserverHandle>();
        public Dictionary<ObserverHandle, SubscriptionCellSet> Cells { get; } = new Dictionary<ObserverHandle, SubscriptionCellSet>();
    }

    /// <summary>按原最终视域规约顺序，先解析全部实际格；任一分类失败不能进入真实状态写阶段。</summary>
    private bool TryPrepareObserverBatch(IReadOnlyList<PublicBatchSlot> operations, bool hasObserverOperations,
        StaticObserverTransaction staticObservers, IReadOnlyDictionary<ObserverHandle, ObserverRectangleCache> acceptedRectangles,
        out PreparedObserverBatch prepared)
    {
        prepared = null;
        if (!hasObserverOperations)
        {
            return true;
        }
        // 普通矩形没有外部分类器，正式提交只借用本批已校验的最终视域。静态域仍独立准备。
        bool TryResolveFinalView(ObserverHandle observer, ViewSpec view, out SubscriptionCellSet cells)
        {
            if (view.VisibleFootprint is null && view.PreloadFootprint is null &&
                acceptedRectangles != null && acceptedRectangles.TryGetValue(observer, out var accepted) &&
                accepted.View.Visible == view.Visible && accepted.View.Preload == view.Preload)
            {
                cells = accepted.Cells;
                return true;
            }
            return PublicTryResolveView(view, out cells);
        }

        prepared = new PreparedObserverBatch();
        Dictionary<ObserverHandle, ViewSpec> updates = new Dictionary<ObserverHandle, ViewSpec>();
        HashSet<ObserverHandle> removed = new HashSet<ObserverHandle>();
        Dictionary<ObserverHandle, ViewSpec> newViews = new Dictionary<ObserverHandle, ViewSpec>();
        for (int i = 0; i < operations.Count; i++)
        {
#if C2_ATOMIC_TEST
            global::WorldSpatial.V1.Contracts.X07StructureDiagnostics.Count("Legacy.Visit.Local.PublicFacadeBatch.746", 1);
#endif
            PublicBatchOperation op = operations[i].Command;
            if (op == null)
            {
                continue;
            }
            switch (op.Kind)
            {
                case PublicBatchKind.RegisterObserver:
                    if (!newViews.ContainsKey(op.Observer))
                    {
                        newViews.Add(op.Observer, op.View);
                        prepared.NewOrder.Add(op.Observer);
                    }
                    break;
                case PublicBatchKind.UpdateObserver:
                    if (newViews.ContainsKey(op.Observer))
                    {
                        newViews[op.Observer] = op.View;
                    }
                    else if (PublicIsValidObserver(op.Observer) && !removed.Contains(op.Observer))
                    {
                        if (!updates.ContainsKey(op.Observer))
                        {
                            prepared.UpdateOrder.Add(op.Observer);
                        }
                        updates[op.Observer] = op.View;
                    }
                    break;
                case PublicBatchKind.RemoveObserver:
                    if (newViews.Remove(op.Observer))
                    {
                        prepared.NewOrder.Remove(op.Observer);
                    }
                    else if (PublicIsValidObserver(op.Observer) && removed.Add(op.Observer))
                    {
                        prepared.Removals.Add(op.Observer);
                        updates.Remove(op.Observer);
                        prepared.UpdateOrder.Remove(op.Observer);
                    }
                    break;
                default:
                    break;
            }
        }
        foreach (ObserverHandle observer in prepared.Removals)
        {
#if C2_ATOMIC_TEST
            global::WorldSpatial.V1.Contracts.X07StructureDiagnostics.Count("New.Visit.Observer.PublicFacadeBatch.788", 1);
#endif
            if (!staticObservers.PrepareRemove(observer))
            {
                return false;
            }
        }
        foreach (ObserverHandle observer in prepared.UpdateOrder)
        {
#if C2_ATOMIC_TEST
            global::WorldSpatial.V1.Contracts.X07StructureDiagnostics.Count("New.Visit.Observer.PublicFacadeBatch.795", 1);
#endif
            if (!TryResolveFinalView(observer, updates[observer], out SubscriptionCellSet cells)
                || !staticObservers.PrepareUpdate(observer, updates[observer]))
            {
                return false;
            }
            prepared.Cells.Add(observer, cells);
        }
        foreach (ObserverHandle observer in prepared.NewOrder)
        {
#if C2_ATOMIC_TEST
            global::WorldSpatial.V1.Contracts.X07StructureDiagnostics.Count("New.Visit.Observer.PublicFacadeBatch.804", 1);
#endif
            if (!TryResolveFinalView(observer, newViews[observer], out SubscriptionCellSet cells)
                || !staticObservers.PrepareRegister(observer, newViews[observer]))
            {
                return false;
            }
            prepared.Cells.Add(observer, cells);
        }
        return true;
    }

    private bool RemoveCommittedObserver(ObserverHandle observer)
    {
        if (!dispatcher.TryGetLocalState(observer, out ObserverLocalSnapshot previous)
            || publication.UnregisterObserver(observer) != WriteStatus.Queued
            || dispatcher.RemoveObserver(observer) != MemberDispatchStatus.Applied)
        {
            return false;
        }
        bool cleared = reducer.ClearObserver(observer);
        if (previous.Members.Count > 0 && !cleared)
        {
            return false;
        }
        precision.InvalidateObserver(observer);
        return subscriptions.RemoveObserver(observer) == WriteStatus.Queued;
    }

    private bool SyncBatchObservers(PreparedObserverBatch prepared, CellDelta[] netChanges, long version)
    {
        for (int i = 0; prepared != null && i < prepared.Removals.Count; i++)
        {
#if C2_ATOMIC_TEST
            global::WorldSpatial.V1.Contracts.X07StructureDiagnostics.Count("New.Visit.Local.PublicFacadeBatch.835", 1);
#endif
            ObserverHandle observer = prepared.Removals[i];
            if (!RemoveCommittedObserver(observer))
            {
                return false;
            }
        }
        List<CellDelta> changes = new List<CellDelta>(netChanges.Length);
        for (int i = 0; i < netChanges.Length; i++)
        {
#if C2_ATOMIC_TEST
            global::WorldSpatial.V1.Contracts.X07StructureDiagnostics.Count("Legacy.Visit.Local.PublicFacadeBatch.844", 1);
#endif
            changes.Add(netChanges[i]);
        }
        CellMembershipChange[] subscriptionChanges = new CellMembershipChange[changes.Count];
        for (int i = 0; i < changes.Count; i++)
        {
#if C2_ATOMIC_TEST
            global::WorldSpatial.V1.Contracts.X07StructureDiagnostics.Count("Legacy.Visit.Local.PublicFacadeBatch.849", 1);
#endif
            CellDelta change = changes[i];
            subscriptionChanges[i] = new CellMembershipChange(change.Cell, change.Entity, change.Added);
        }
        WriteStatus membership;
#if !C2_ATOMIC_TEST
        if (ClosedWrite && atomicHostActive && transactionStaging && prepared == null && changes.Count > 0
            && subscriptions.ObserverCount > 0 && subscriptions.ObserverCount == dispatcher.ObserverCount
            && version > 0 && dispatcher.LastPublishedVersion == version - 1)
        {
            // 对照上一发布版的分带格键，不能把 A13 的订阅修订号当作发布版本。
            membership = subscriptions.ApplyMemberChangesCore(subscriptionChanges, changes, dispatcher,
                static (source, observer) =>
                {
                    if (!source.TryGetLocalState(observer, out ObserverLocalSnapshot state)
                        || state.Version != source.LastPublishedVersion)
                    {
                        return null;
                    }
                    return (state.VisibleCells, state.PreloadOnlyCells);
                }, out int kept);
            if (membership == WriteStatus.Queued && kept < changes.Count)
            {
                changes.RemoveRange(kept, changes.Count - kept);
            }
        }
        else
#endif
        {
            membership = subscriptions.ApplyMemberChanges(subscriptionChanges);
        }
        if (membership != WriteStatus.Queued)
        {
            return false;
        }
        List<ObserverSubscriptionUpdate> pendingUpdates = new List<ObserverSubscriptionUpdate>();
        for (int i = 0; prepared != null && i < prepared.UpdateOrder.Count; i++)
        {
#if C2_ATOMIC_TEST
            global::WorldSpatial.V1.Contracts.X07StructureDiagnostics.Count("New.Visit.Local.PublicFacadeBatch.859", 1);
#endif
            ObserverHandle observer = prepared.UpdateOrder[i];
            // 本批最终视域已冻结。A13 按此集合更新自己的槽，A14 同步读取同一输入并独立建态。
            SubscriptionCellSet cells = prepared.Cells[observer];
            SubscriptionUpdateResult update = subscriptions.UpdateObserver(observer, cells);
            if (update.Status != WriteStatus.Queued || !subscriptions.IsAlive(observer))
            {
                return false;
            }
            pendingUpdates.Add(new ObserverSubscriptionUpdate(observer, cells, update.Diff));
        }
        // A13 已校验全部实体。两端都无观察者且本批无订阅操作时，A14 仍须推进发布版本。
        CellMemberDelta[] deltas = prepared == null && subscriptions.ObserverCount == 0 && dispatcher.ObserverCount == 0
            ? Array.Empty<CellMemberDelta>()
            : BuildMemberDeltas(changes);
        MemberDispatchStatus dispatch = dispatcher.ApplyVersionCore(version, deltas, pendingUpdates.ToArray(), frozenSubscriptions: true);
        if (dispatch != MemberDispatchStatus.Applied && dispatch != MemberDispatchStatus.Unchanged)
        {
            observerSyncFailures++;
            PublishFailures++;
            return false;
        }
        for (int i = 0; prepared != null && i < prepared.NewOrder.Count; i++)
        {
#if C2_ATOMIC_TEST
            global::WorldSpatial.V1.Contracts.X07StructureDiagnostics.Count("New.Visit.Local.PublicFacadeBatch.877", 1);
#endif
            ObserverHandle observer = prepared.NewOrder[i];
            SubscriptionCellSet cells = prepared.Cells[observer];
            if (subscriptions.CommitReservedObserver(observer, cells) != WriteStatus.Queued)
            {
                observerSyncFailures++;
                PublishFailures++;
                return false;
            }
            if (!subscriptions.IsAlive(observer))
            {
                observerSyncFailures++;
                PublishFailures++;
                return false;
            }
            if (publication.RegisterObserver(observer) != WriteStatus.Queued)
            {
                return false;
            }
            MemberDispatchStatus registered = dispatcher.RegisterObserver(observer, version, cells);
            if (registered != MemberDispatchStatus.Applied)
            {
                observerSyncFailures++;
                PublishFailures++;
                return false;
            }
        }
        ReduceCurrentBatch(version);
        return true;
    }
}
