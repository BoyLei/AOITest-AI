using System;
using System.Collections.Generic;
using WorldSpatial.V1.Contracts;
using WorldSpatial.V1.Deadline;
using WorldSpatial.V1.Deadline.EntityDue;
using WorldSpatial.V1.Integration.Deadline;
using WorldSpatial.V1.Membership.LayerRouter;
using WorldSpatial.V1.ObserverSubscriptions;
using WorldSpatial.V1.Ports;
using WorldSpatial.V1.Prediction.Safety;
using WorldSpatial.V1.Precision;
using WorldSpatial.V1.Publication;
using WorldSpatial.V1.ScratchBuffers;
using WorldSpatial.V1.StaticIndex;

namespace WorldSpatial.V1.Integration.PublicFacade;

/// <summary>普通矩形的最近一次成功受理记录。仅供本完整观察者身份复用，包括实际连续视域和闭格签名。</summary>
internal sealed class ObserverRectangleCache
{
    internal ViewSpec View;
    internal ObserverRectangleGridRange Range;
    internal SubscriptionCellSet Cells;
}

/// <summary>
/// A24 七个外部接入能力的真实公共宿主外观：内部持有 A23 DeadlineAoiHost 活世界与真实 FishMMO 调度接线，
/// 以及 A04 静态场景索引；所有外部写先受理到待提交批，仅由一次有效 Tick 统一提交并发布单个可见版本。
/// </summary>
public sealed partial class PublicAoiWorld : IAoiWorld, IAoiEntityStateInput, IAoiStaticQueries, IDisposable
{
    private readonly DeadlineAoiHost host;
#if AOI_INTEREST_R2
    private readonly bool pointBatchLayer;
#endif
    private readonly StaticSpatialIndex staticIndex;
    private readonly ScratchBufferPool<ZoneChange> callbackPool;
    private readonly FrameInputBatch frameInput = new();
    private List<PublicBatchSlot> pending => frameInput.Timeline;
    private List<PublicPositionWrite> positionOperations => frameInput.Positions;
    private int mergedPositionWriteCount;
    private bool frameHasOrientation;
    private List<PublicMotionWrite> motionOperations => frameInput.CompatibilityMotions;
    // 槽页只记当前批的索引。位置首写借用已有命令，不为稀疏高槽分配整排变换。
    private const int SlotPageSize = 256;
    private const int TransformPageSize = 64;
    private ValidationSlot[][] validationPages = Array.Empty<ValidationSlot[]>();
    private ValidationRow[][] transformPages = Array.Empty<ValidationRow[]>();
    private int validationBatch = 1;
    private int validationCount;
    private int transformCount;
    private readonly List<ObserverHandle> reservedObservers = new();
    private readonly HashSet<ObserverHandle> pendingObservers = new();
    private readonly HashSet<ObserverHandle> pendingRemovedObservers = new();
    // 同一份完整观察者身份的记录既供格集复用，也供本批最终实际 View/Cells 准备。
    // 宿主仅查询本批实际更新的观察者；未更新者不参与本批准备。
    private Dictionary<ObserverHandle, ObserverRectangleCache> lastRectangles;
    private readonly List<CallbackFailure> callbackFailures = new();
    private readonly long ticksPerSecond;
    private int dispatchDepth;
    // 外部视域受理及封闭提交期间拒绝普通写；与正式通知深度独立。
    private int externalReadDepth;
    private bool readingPrecision;
    private long precisionEvaluationBefore;
    private long precisionBodyBuildBefore;
    private long callbackBatchCount;
    private long callbackChangeCount;
    private bool disposed;
    private bool disposeRequested;
    private bool hasTicked;
    private event NetZoneBatch changed;

    /// <summary>批号为负表示显式覆盖已关闭位置段，但末坐标仍供后继命令校验。</summary>
    private struct ValidationSlot
    {
        public int Batch;
        // 非负数为位置命令下标，负数为完整行下标的按位取反。
        public int Index;
    }

    /// <summary>新建、混写或重复位置写才需要缓存完整变换，按实际使用行数分页。</summary>
    private struct ValidationRow
    {
        public EntityHandle Entity;
        public PendingTransform Transform;
    }

    /// <summary>受理批内用于输入校验的临时位姿/体型工作副本；不作为已发布或第二套权威状态。</summary>
    private struct PendingTransform
    {
        public Position Position;
        public ShapeConfig Shape;
        public Rotation Orientation;
        public long? MotionRevision;
        public int? PositionIndex;
    }

    /// <summary>
    /// 创建真实公共宿主：校验并装配 A23 真实 FishMMO 调度后端、A03/A08/A10/A12/A13/A14/A15/A18 流水线
    /// 与 A04 静态索引；非法世界、provider、配置或静态阈值立即抛出参数异常，不建立半成品。
    /// </summary>
    public PublicAoiWorld(
        WorldSession owner,
        DeadlineProviderKind provider,
        DeadlineHostOptions hostOptions = null,
        int staticMaxBucketCells = 32)
    {
        DeadlineHostOptions effective = hostOptions ?? new DeadlineHostOptions();
        host = new DeadlineAoiHost(owner, provider, effective, publicWheel: true);
#if AOI_INTEREST_R2
        pointBatchLayer = effective.Layer is IndexLayer.Fine or IndexLayer.Coarse or IndexLayer.Large;
#endif
        try
        {
            staticIndex = new StaticSpatialIndex(owner, staticMaxBucketCells);
            ticksPerSecond = effective.TicksPerSecond;
            callbackPool = new ScratchBufferPool<ZoneChange>(4, 8);
            staticObservers = new WorldSpatial.V1.StaticObservers.StaticObserverTransaction(owner, effective.CellWidth);
            staticPrecision = new StaticPrecisionEvaluator(owner);
            staticGeometry = new StaticGeometrySource(staticIndex, effective.CellWidth);
            staticCallbackPool = new ScratchBufferPool<StaticZoneChange>(4, 8);
            diagnostics = new PublicFacadeDiagnostics(this);
        }
        catch
        {
            host.Dispose();
            throw;
        }
    }

    private readonly PublicFacadeDiagnostics diagnostics;

    /// <summary>只读诊断见证：密集行尾换、查询读取量与回调借用。</summary>
    public PublicFacadeDiagnostics Diagnostics => diagnostics;

    public WorldSession Owner => host.Owner;

    public long PublishedVersion => host.PublishedVersion;

    /// <summary>预约失败后进入无证书重核的累计次数。</summary>
    public long AppointmentFailures => host.AppointmentFailures;

    public long TicksPerSecond => ticksPerSecond;

    /// <summary>本世界会话构造时确定的调度后端种类。</summary>
    public DeadlineProviderKind ProviderKind => host.ProviderKind;

    /// <summary>当前真实 provider 标识，构造后不切换。</summary>
    public string ProviderId => host.ProviderId;

    public long NowTick => host.NowTick;

    public int ObserverCount => host.ObserverCount;

    public long ProcessedDueCount => host.ProcessedDueCount;

    public long ObserverSyncFailures => host.ObserverSyncFailures;

    public long PublishFailures => host.PublishFailures;

    public long BoundaryPredictionCount => host.BoundaryPredictionCount;

    public long PoseOnlySampleCount => host.PoseOnlySampleCount;

    public long IssuedCertificateCount => host.IssuedCertificateCount;

    public long RecheckCount => host.RecheckCount;

    public long RebuildCount => host.RebuildCount;

    public long ExpansionCount => host.ExpansionCount;

    public long TruncationCount => host.TruncationCount;

    public long RejectedDue => host.RejectedDue;

    public long RegistrationScalarCount => host.RegistrationScalarCount;

    public long BodyBuildCount => host.BodyBuildCount;

    public long PrecisionEvaluationCount => readingPrecision ? precisionEvaluationBefore : host.PrecisionEvaluationCount;

    public long PrecisionBodyBuildCount => readingPrecision ? precisionBodyBuildBefore : host.PrecisionBodyBuildCount;

    public long PrecisionBodyDirtyWriteCount => host.PrecisionBodyDirtyWriteCount;

    public long LayerRouterVersion => host.LayerRouterVersion;

    public long LayerCoverageApplyCount => host.LayerCoverageApplyCount;

    public long LargeObserverDiffCount => host.LargeObserverDiffCount;

    /// <summary>当前待提交批内的已受理写数量（含暂存与普通入口）。</summary>
#if AOI_INTEREST_R2
    public int PendingStagedCount => disposed ? failedStagedCount
        : checked(pending.Count + mergedPositionWriteCount + host.PendingColdCount + directPointAccepted + compatibilityExtraAccepted + frameInput.PlayerWrites);
#else
    public int PendingStagedCount => checked(pending.Count + mergedPositionWriteCount + directPointAccepted + compatibilityExtraAccepted);
#endif

    internal int DenseRowCount => host.DenseRowCount;

    internal long DenseTailSwapCount => host.DenseTailSwapCount;

    internal long DenseRemapFailureCount => host.DenseRemapFailureCount;

    internal long SubscriptionCellReads => host.SubscriptionCellReads;

    internal int QueuedWriteCount => PendingStagedCount;

    internal int ActiveCallbackLeaseCount => callbackPool.ActiveLeaseCount + staticCallbackPool.ActiveLeaseCount;

    internal long CallbackBatchCount => callbackBatchCount;

    internal long CallbackChangeCount => callbackChangeCount;

    /// <summary>外部回调异常隔离后的失败记录（按发生顺序保留，不阻止后续观察者与后续批次）。</summary>
    public IReadOnlyList<CallbackFailure> CallbackFailures => callbackFailures;

    /// <summary>提交后按观察者交付的净区带批次；借用 span 仅在本次回调期间有效，需保留请自行复制。</summary>
    public event NetZoneBatch Changed
    {
        add
        {
            RejectExternalControl();
            changed += value;
        }
        remove
        {
            RejectExternalControl();
            changed -= value;
        }
    }

    public long StaticVersion => staticIndex.Version;

    public int StaticSceneCount => staticIndex.SceneCount;

    public int StaticEntityCount => staticIndex.EntityCount;

    public int StaticBucketCount => staticIndex.BucketCount;

    public int StaticLargeCount => staticIndex.LargeCount;

    /// <summary>导入真实 A04 场景包；当场冻结校验并进入待提交静态暂存，仅在成功 Tick 后对外可见。</summary>
    public WriteStatus ImportStatic(IStaticSceneData package)
    {
        ThrowIfDisposed();
        if (externalReadDepth > 0)
        {
            return WriteStatus.Conflict;
        }
        if (package == null)
        {
            return WriteStatus.InvalidInput;
        }
        CheckPendingWriteCapacity();
        WriteStatus status;
        externalReadDepth++;
        try
        {
            status = staticIndex.StageImport(package);
        }
        finally
        {
            externalReadDepth--;
        }
        if (status == WriteStatus.Queued)
        {
            frameInput.AppendIndependent(new PublicBatchOperation { Kind = PublicBatchKind.ImportStatic });
        }
        return status;
    }

    /// <summary>卸载指定场景包；暂存至下一有效 Tick 统一提交，不影响其他场景包或动态登记。</summary>
    public WriteStatus UnloadStatic(long sceneId)
    {
        ThrowIfDisposed();
        if (externalReadDepth > 0)
        {
            return WriteStatus.Conflict;
        }
        CheckPendingWriteCapacity();
        WriteStatus status = staticIndex.StageUnload(sceneId);
        if (status == WriteStatus.Queued)
        {
            frameInput.AppendIndependent(new PublicBatchOperation { Kind = PublicBatchKind.UnloadStatic, SceneId = sceneId });
        }
        return status;
    }

    /// <summary>按真实烘焙格查询静态对象；只走 A04 静态路径，不触碰动态桶。调用方集合先清空后按完整 StaticKey 去重。</summary>
    public void QueryStaticCells(ReadOnlySpan<BakedCell> cells, HashSet<StaticKey> destination)
    {
        ThrowIfDisposed();
        staticIndex.Query(cells, destination);
    }

    /// <summary>按场景包与原场景局部 ID 查静态稳定键；卸载该包后查不到，也不被同局部 ID 的其他包混淆。</summary>
    public bool TryGetStatic(long sceneId, long localId, out StaticKey key)
    {
        ThrowIfDisposed();
        return staticIndex.TryResolve(sceneId, localId, out key);
    }

    /// <summary>按当前静态稳定键读取不可变静态视图；旧世代键拒绝。</summary>
    public bool TryGetStatic(StaticKey key, out StaticObjectView item)
    {
        ThrowIfDisposed();
        return staticIndex.TryGet(key, out item);
    }

    /// <summary>
    /// 公开创建：预留稳定 EntityHandle 并进入本批待提交状态；同批后续写可指向该句柄，提交前不可查询或读值。
    /// 重复活体业务 ID、非法位置/体型返回默认句柄；撤销后预留句柄永久失效。
    /// </summary>
    public EntityHandle Create(long entityId, Position initialPosition, ShapeConfig shape)
    {
        ThrowIfDisposed();
        if (externalReadDepth > 0)
        {
            return default;
        }
        if (!IsFinite(initialPosition) || !IsValidShape(shape) ||
            !host.PublicCanPlace(initialPosition, shape, Rotation.Identity))
        {
            return default(EntityHandle);
        }
        CheckPendingWriteCapacity();
        #if C2_ATOMIC_TEST
        int provisionalRow=host.DenseRowCount+pending.Count;
#else
        int provisionalRow=checked(host.DenseRowCount+PendingStagedCount);
#endif
        EntityHandle handle = host.PublicReserveCreate(entityId, provisionalRow);
        if (handle == default(EntityHandle))
        {
            return default(EntityHandle);
        }
        if(UsesOrdinary(handle))
        {
            AddOrdinaryCreate(handle,initialPosition,shape);
            return handle;
        }
        compatibilitySlots.Add(handle.Slot);
        ReserveTransformRow();
        frameInput.AppendEntity(new PublicBatchOperation
        {
            Kind = PublicBatchKind.Create,
            Entity = handle,
            EntityId = entityId,
            ReservedRow=provisionalRow,
            Position = initialPosition,
            Shape = shape
        });
        StoreTransform(handle, new PendingTransform
        {
            Position = initialPosition,
            Shape = shape,
            Orientation = Rotation.Identity
        });
        return handle;
    }

    /// <summary>公开注销：进入本批待提交状态，提交前旧版本仍可读；旧代、异世界或已排队移除句柄拒绝。</summary>
    public WriteStatus Remove(EntityHandle handle)
    {
        ThrowIfDisposed();
        if (externalReadDepth > 0)
        {
            return WriteStatus.Conflict;
        }
        if (!host.PublicIsWritableEntity(handle))
        {
            return WriteStatus.InvalidHandle;
        }
        CheckPendingWriteCapacity();
        if (!host.PublicStageRemoveHandle(handle))
        {
            return WriteStatus.InvalidHandle;
        }
        if (UsesOrdinary(handle))
        {
            AddOrdinaryRemove(handle);
            return WriteStatus.Queued;
        }
        compatibilitySlots.Add(handle.Slot);
        frameInput.AppendEntity(new PublicBatchOperation { Kind = PublicBatchKind.Remove, Entity = handle });
#if AOI_INTEREST_R2
        authority?.Removing(handle);
#endif
        RemoveTransform(handle);
        return WriteStatus.Queued;
    }

    /// <summary>只提交权威表现坐标：进入本批待提交状态，有效 Tick 时统一校验并发布末值。</summary>
#if AOI_INTEREST_R2
#if NET6_0_OR_GREATER && !UNITY_5_3_OR_NEWER
    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.AggressiveOptimization)]
#endif
#endif
    public WriteStatus SetPosition(EntityHandle handle, Position position)
    {
        ThrowIfDisposed();
        if (externalReadDepth > 0)
        {
            return WriteStatus.Conflict;
        }
#if !AOI_INTEREST_R2
        if(TryOrdinaryEdit(handle,PublicBatchKind.SetPosition,position,default,default,out WriteStatus direct))return direct;
#endif
#if AOI_INTEREST_R2
        if (authority?.Active(handle) is AuthorityEntry current)
        {
            return current.Removing ? WriteStatus.InvalidHandle : WriteStatus.Conflict;
        }
        return QueueMeasuredPosition(handle, position);
    }

    /// <summary>固定点流按顺序受理。首错停止，已成功的前缀保留，公开读取仍只看已发布版本。</summary>
#if NET6_0_OR_GREATER && !UNITY_5_3_OR_NEWER
    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.AggressiveOptimization)]
#endif
    public WriteStatus SetPointPositions(ReadOnlySpan<EntityHandle> handles, ReadOnlySpan<Position> points, out int accepted)
    {
        accepted = 0;
        ThrowIfDisposed();
        if (externalReadDepth != 0 || !host.PointFirst || authority != null)
        {
            return WriteStatus.Conflict;
        }
        if (handles.Length != points.Length)
        {
            return WriteStatus.InvalidInput;
        }
        // 单写者同步受理，无外部回调。逐点仍校验完整柄、工作批状态、坐标和累计容量。
        for (int i = 0; i < handles.Length; i++)
        {
            WriteStatus status = QueueMeasuredPosition(in handles[i], in points[i], pointBatchLayer);
            if (status != WriteStatus.Queued)
            {
                return status;
            }
            accepted = i + 1;
        }
        return WriteStatus.Queued;
    }

    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.AggressiveInlining)]
    private WriteStatus QueueMeasuredPosition(in EntityHandle handle, in Position position, bool fixedPointBatch = false)
    {
        // 空普通队列没有合并写。混排用物理槽作锚，达上限仍由原入口先判断错误身份。
        if (TryOrdinaryEdit(handle,PublicBatchKind.SetPosition,position,default,default,out WriteStatus direct)) return direct;
        int regular = pending.Count;
        if (authority == null && host.PointFirst) return QueueRegularPosition(handle, position, fixedPointBatch);
        if ((regular == 0 || (!coldBlocked && regular + mergedPositionWriteCount < int.MaxValue - host.PendingColdCount))
            && host.TryStageCold(in handle, in position, regular))
        {
            return WriteStatus.Queued;
        }
        return QueueRegularPosition(handle, position, fixedPointBatch);
    }

    private WriteStatus QueueRegularPosition(EntityHandle handle, Position position, bool fixedPointBatch)
    {
#endif
        if (!host.PublicIsWritableEntity(handle))
        {
            return WriteStatus.InvalidHandle;
        }
#if AOI_INTEREST_R2
        CheckPendingWriteCapacity(keepCold: !host.IsCold(handle));
#else
        CheckPendingWriteCapacity();
#endif
        if (!IsFinite(position))
        {
            return WriteStatus.InvalidInput;
        }
        ref ValidationSlot slot = ref GetValidationSlot(handle.Slot);
        if (slot.Batch == validationBatch && slot.Index < 0)
        {
            ref ValidationRow row = ref GetTransformRow(~slot.Index);
            if (row.Entity != handle)
            {
                return WriteStatus.InvalidHandle;
            }
            if (!host.PublicCanPlace(position, row.Transform.Shape, row.Transform.Orientation))
            {
                return WriteStatus.InvalidInput;
            }
            QueueValidatedPosition(handle, position, ref row.Transform);
            return WriteStatus.Queued;
        }

#if AOI_INTEREST_R2
        // 点流体型创建时已限域且禁止改形与转向。只对已发布点流纯首写复用该结论，
        // 混写、重复、超域、尚未发布及普通实体照旧补读完整变换。
        if (slot.Batch != validationBatch && slot.Batch != -validationBatch
            && host.IsMeasured(handle) && (fixedPointBatch || host.IsCold(handle)) && MeasuredGrid.Supports(in position))
        {
            slot.Index = QueuePositionOperation(handle, position);
            slot.Batch = validationBatch;
            validationCount++;
            return WriteStatus.Queued;
        }
#endif
        // 已发布态在受理批内不变。首写只保存位置下标；再次写入时再缓存完整校验值。
        if (!TryLoadPublishedTransform(handle, out PendingTransform transform) ||
            !host.PublicCanPlace(position, transform.Shape, transform.Orientation))
        {
            return WriteStatus.InvalidInput;
        }
        if (slot.Batch != validationBatch && slot.Batch != -validationBatch)
        {
            int index = QueuePositionOperation(handle, position);
            slot.Index = index;
            slot.Batch = validationBatch;
            validationCount++;
            return WriteStatus.Queued;
        }
        if (positionOperations[slot.Index].Entity != handle)
        {
            return WriteStatus.InvalidHandle;
        }
        if (slot.Batch == validationBatch)
        {
            transform.PositionIndex = slot.Index;
        }
        ReserveTransformRow();
        QueueValidatedPosition(handle, position, ref transform);
        StoreTransform(handle, transform);
        return WriteStatus.Queued;
    }

    private void QueueValidatedPosition(EntityHandle handle, Position position, ref PendingTransform transform)
    {
        if (transform.PositionIndex == null)
        {
            transform.PositionIndex = QueuePositionOperation(handle, position);
        }
        else
        {
            // 同一完整句柄的连续坐标段只保留末值，不移动已有命令或 Create 预留序号。
            int index = transform.PositionIndex.Value;
            PublicPositionWrite previous = positionOperations[index];
            positionOperations[index] = new PublicPositionWrite(previous.Entity, position, checked(previous.PositionWriteCount + 1));
            mergedPositionWriteCount++;
        }
        transform.Position = position;
    }

    /// <summary>只提交有效刚体朝向：进入本批待提交状态，统一提交时撤销旧证并重算实际覆盖。</summary>
    public WriteStatus SetOrientation(EntityHandle handle, Rotation orientation)
    {
        ThrowIfDisposed();
        if (externalReadDepth > 0)
        {
            return WriteStatus.Conflict;
        }
        int ordinaryIndex=FindFinal(handle);
        if(ordinaryIndex>=0 && !frameEntityChanges[ordinaryIndex].Removed &&
            TryOrdinaryEdit(handle,PublicBatchKind.SetOrientation,default,orientation,default,out WriteStatus repeated,knownIndex:ordinaryIndex))return repeated;
        if (!host.PublicIsWritableEntity(handle))
        {
            return WriteStatus.InvalidHandle;
        }
#if AOI_INTEREST_R2
        if (IsPositionStream(handle))
        {
            return WriteStatus.Conflict;
        }
#endif
        if(TryOrdinaryEdit(handle,PublicBatchKind.SetOrientation,default,orientation,default,out WriteStatus direct,writableChecked:true,knownIndex:ordinaryIndex))return direct;
        CheckPendingWriteCapacity();
        if (!IsValidRotation(orientation) || !TryGetValidationTransform(handle, out PendingTransform transform) ||
            !host.PublicCanPlace(transform.Position, transform.Shape, orientation))
        {
            return WriteStatus.InvalidInput;
        }
        frameInput.AppendEntity(new PublicBatchOperation
        {
            Kind = PublicBatchKind.SetOrientation,
            Entity = handle,
            Orientation = orientation
        });
        frameHasOrientation = true;
        PendingTransform updated = transform;
        updated.Orientation = orientation;
        updated.MotionRevision = null;
        updated.PositionIndex = null;
        StoreTransform(handle, updated);
        return WriteStatus.Queued;
    }

    /// <summary>提交有效体型变化：进入本批待提交状态，统一提交时失效旧计划并重算实际 G。</summary>
    public WriteStatus SetShape(EntityHandle handle, ShapeConfig shape)
    {
        ThrowIfDisposed();
        if (externalReadDepth > 0)
        {
            return WriteStatus.Conflict;
        }
        int ordinaryIndex=FindFinal(handle);
        if(ordinaryIndex>=0 && !frameEntityChanges[ordinaryIndex].Removed &&
            TryOrdinaryEdit(handle,PublicBatchKind.SetShape,default,default,shape,out WriteStatus repeated,knownIndex:ordinaryIndex))return repeated;
        if (!host.PublicIsWritableEntity(handle))
        {
            return WriteStatus.InvalidHandle;
        }
#if AOI_INTEREST_R2
        if (IsPositionStream(handle))
        {
            return WriteStatus.Conflict;
        }
#endif
        if(TryOrdinaryEdit(handle,PublicBatchKind.SetShape,default,default,shape,out WriteStatus direct,writableChecked:true,knownIndex:ordinaryIndex))return direct;
        CheckPendingWriteCapacity();
        if (!IsValidShape(shape) || !TryGetValidationTransform(handle, out PendingTransform transform) ||
            !host.PublicCanPlace(transform.Position, shape, transform.Orientation))
        {
            return WriteStatus.InvalidInput;
        }
        frameInput.AppendEntity(new PublicBatchOperation
        {
            Kind = PublicBatchKind.SetShape,
            Entity = handle,
            Shape = shape
        });
        PendingTransform updated = transform;
        updated.Shape = shape;
        updated.MotionRevision = null;
        updated.PositionIndex = null;
        StoreTransform(handle, updated);
        return WriteStatus.Queued;
    }

    /// <summary>替换运动计划：进入本批待提交状态，统一提交时替换真实票据并撤销旧证书。</summary>
    public WriteStatus SetMotion(EntityHandle handle, MotionPlan plan)
    {
        ThrowIfDisposed();
        if (externalReadDepth > 0)
        {
            return WriteStatus.Conflict;
        }
        if (!host.PublicIsWritableEntity(handle))
        {
            return WriteStatus.InvalidHandle;
        }
#if AOI_INTEREST_R2
        if (IsPositionStream(handle))
        {
            return WriteStatus.Conflict;
        }
        return QueueAuthorizedMotion(handle, plan);
    }

    private WriteStatus QueueAuthorizedMotion(EntityHandle handle, MotionPlan plan)
    {
#endif
        CheckPendingWriteCapacity();
        if (!IsValidMotionPlan(plan) || !TryGetValidationTransform(handle, out PendingTransform transform) ||
            DeadlineAoiHost.IsOlderMotionRevision(transform.MotionRevision, plan))
        {
            return WriteStatus.InvalidInput;
        }
        MakeCompatibility(handle);
        // Re-read just the affected legacy validation row after moving its ordinary prefix.
        if (!TryGetValidationTransform(handle,out transform)) return WriteStatus.InvalidHandle;
        QueueMotionOperation(handle, plan);
        transform.MotionRevision = plan.Revision;
        transform.PositionIndex = null;
        StoreTransform(handle, transform);
        return WriteStatus.Queued;
    }

    /// <summary>原子失效运动证据：进入本批待提交状态，统一提交时撤销证书与预约并保守重核。</summary>
    public WriteStatus InvalidateMotion(EntityHandle handle)
    {
        ThrowIfDisposed();
        if (externalReadDepth > 0)
        {
            return WriteStatus.Conflict;
        }
        if (!host.PublicIsWritableEntity(handle))
        {
            return WriteStatus.InvalidHandle;
        }
#if AOI_INTEREST_R2
        if (IsPositionStream(handle))
        {
            return WriteStatus.Conflict;
        }
        return QueueAuthorizedInvalidation(handle);
    }

    private WriteStatus QueueAuthorizedInvalidation(EntityHandle handle)
    {
#endif
        CheckPendingWriteCapacity();
        if (!TryGetValidationTransform(handle, out PendingTransform transform))
        {
            return WriteStatus.InvalidHandle;
        }
        MakeCompatibility(handle);
        if (!TryGetValidationTransform(handle,out transform)) return WriteStatus.InvalidHandle;
        frameInput.AppendCompatibilityDerivation(new PublicBatchOperation { Kind = PublicBatchKind.InvalidateMotion, Entity = handle });
        transform.MotionRevision = null;
        transform.PositionIndex = null;
        StoreTransform(handle, transform);
        return WriteStatus.Queued;
    }

    /// <summary>按本世界业务 ID 查询实际已提交的 A01 槽表映射；不返回预存或本批预留创建结果。</summary>
    public bool TryFindById(long entityId, out EntityHandle handle)
    {
        ThrowIfDisposed();
        return host.PublicTryFindById(entityId, out handle);
    }

    /// <summary>
    /// 显式登记独立观察者：预留稳定 ObserverHandle 并进入本批待提交状态，同批 Update/Remove 可指向该句柄；
    /// 提交前查询无效，非法视域返回默认句柄且无副作用。
    /// </summary>
    public ObserverHandle RegisterObserver(ViewSpec view)
    {
        ThrowIfDisposed();
        if (externalReadDepth > 0)
        {
            return default;
        }
        if (!TryResolveExternalView(default, view, out ObserverRectangleGridRange range, out SubscriptionCellSet cells, out ObserverRectangleCache previous))
        {
            return default(ObserverHandle);
        }
        CheckPendingWriteCapacity();
        ObserverHandle observer = host.PublicReserveObserver();
        if (observer == default(ObserverHandle))
        {
            return default(ObserverHandle);
        }
        reservedObservers.Add(observer);
        pendingObservers.Add(observer);
        frameInput.AppendIndependent(new PublicBatchOperation
        {
            Kind = PublicBatchKind.RegisterObserver,
            Observer = observer,
            View = view
        });
        frameDirectObservers=true;
        RememberRectangle(observer, view, range, cells, previous);
        return observer;
    }

    /// <summary>更新独立观察者视域：仅登记本批待提交状态，统一提交时按最终视域归约净区带。</summary>
    public WriteStatus UpdateObserver(ObserverHandle observer, ViewSpec view)
    {
        ThrowIfDisposed();
        if (externalReadDepth > 0)
        {
            return WriteStatus.Conflict;
        }
        if (!IsObserverWritable(observer) || pendingRemovedObservers.Contains(observer))
        {
            return WriteStatus.InvalidHandle;
        }
        if (!TryResolveExternalView(observer, view, out ObserverRectangleGridRange range, out SubscriptionCellSet cells, out ObserverRectangleCache previous))
        {
            return WriteStatus.InvalidInput;
        }
#if AOI_INTEREST_R2
        CheckPendingWriteCapacity(keepCold: true);
#else
        CheckPendingWriteCapacity();
#endif
        frameInput.AppendIndependent(new PublicBatchOperation
        {
            Kind = PublicBatchKind.UpdateObserver,
            Observer = observer,
            View = view
        });
        frameDirectObservers=true;
        RememberRectangle(observer, view, range, cells, previous);
        return WriteStatus.Queued;
    }

    /// <summary>销毁独立观察者：仅登记本批待提交状态，统一提交时清除其本地状态；旧柄永久失效。</summary>
    public WriteStatus RemoveObserver(ObserverHandle observer)
    {
        ThrowIfDisposed();
        if (externalReadDepth > 0)
        {
            return WriteStatus.Conflict;
        }
        if (!IsObserverWritable(observer) || pendingRemovedObservers.Contains(observer))
        {
            return WriteStatus.InvalidHandle;
        }
        CheckPendingWriteCapacity();
        if (!pendingObservers.Remove(observer))
        {
            pendingRemovedObservers.Add(observer);
        }
        frameInput.AppendIndependent(new PublicBatchOperation { Kind = PublicBatchKind.RemoveObserver, Observer = observer });
        frameDirectObservers=true;
        lastRectangles?.Remove(observer);
        return WriteStatus.Queued;
    }

    /// <summary>单查已提交区带：活体无关注 Hidden，实体失效/旧代/异世界或无效观察者 NotFound。</summary>
    public Zone GetState(ObserverHandle observer, EntityHandle entity)
    {
        ThrowIfDisposed();
        return host.PublicGetState(observer, entity);
    }

    /// <summary>批量读取已提交可见实体：只读本观察者局部记录；容量不足原子返回 Required 且 Written=0、目标不变。</summary>
    public ReadCount GetVisible(ObserverHandle observer, Span<EntityHandle> destination)
    {
        ThrowIfDisposed();
        return host.PublicGetVisible(observer, destination);
    }

    /// <summary>批量读取已提交仅预载实体（排除 Visible）：容量不足原子返回 Required 且 Written=0、目标不变。</summary>
    public ReadCount GetPreload(ObserverHandle observer, Span<EntityHandle> destination)
    {
        ThrowIfDisposed();
        return host.PublicGetPreload(observer, destination);
    }

    /// <summary>
    /// 显式推进宿主时钟并统一提交待提交批：首帧可等于 StartTick，之后需前进；重复或倒退时刻不消费新输入；
    /// 回调内嵌套返回 Reentrant；每次成功前进至多发布一个完整版本并交付一次净通知。
    /// </summary>
    public TickStatus Tick(long nowTick)
    {
        ThrowIfDisposed();
        if (externalReadDepth > 0 || dispatchDepth > 0)
        {
            return TickStatus.Reentrant;
        }
        host.CheckDeadlineResources();
        long oldTick = host.NowTick;
        if (nowTick < oldTick)
        {
            return TickStatus.Backwards;
        }
        if (hasTicked && nowTick == oldTick)
        {
            return TickStatus.Unchanged;
        }
        PublicBatchTickResult result;
#if AOI_INTEREST_R2
        // v1 在封闭故障后只清纯冷计数。普通批或已触发过恢复的批，仍能读取原逻辑数。
        int failureCount = pending.Count != 0 || directPointAccepted != 0 || frameInput.PlayerWrites != 0 || legacyRestored ? PendingStagedCount : 0;
#endif
        externalReadDepth++;
        try
        {
#if AOI_INTEREST_R2
            // 首次外读前即锁住全部控制入口。可恢复的拒绝在封闭失败处置之外返回。
            authority?.Prepare(nowTick);
#endif
            staticObservers.Begin();
            bool sealedEntities = false, entityLifecycle = false, entityObservers = false;
#if !C2_ATOMIC_TEST
            sealedEntities = TrySealEntityChanges(out entityLifecycle, out entityObservers);
#endif
            result = host.PublicCommitTick(nowTick, frameInput, BeginStaticDomain, staticObservers,
                validationCount, lastRectangles, frameHasOrientation,
                sealedEntities ? frameEntityChanges.AsSpan(0, frameEntityCount) : default, entityLifecycle, entityObservers, frameOrdinaryCreates, directPointAccepted);
            if (!result.Succeeded && host.ClosedWrite) throw new InvalidOperationException("Full33 failed during closed write. World unusable.");
            if (result.Succeeded) {
                CompleteStaticDomain();
                host.ClosedWrite=false;
            } else staticObservers.CancelPreparation();
        }
#if AOI_INTEREST_R2
        catch (AuthorityRejectedException) when (!host.ClosedWrite)
        {
            staticObservers.CancelPreparation();
            throw;
        }
#endif
        catch
        {
#if AOI_INTEREST_R2
            failedStagedCount = failureCount;
            host.ClearColdBatch();
            ResetColdPolicy();
#endif
            disposed=true;
            throw;
        }
        finally { externalReadDepth--; }
        if (!result.Succeeded)
        {
            ClearPendingState();
            return TickStatus.Unchanged;
        }
        hasTicked = true;
#if AOI_INTEREST_R2
#if W1_SCOPE
        if (authority != null)
        {
            LastAuthorityScope = authority.Scope;
            authority.Scope = new AuthorityScope();
        }
#endif
        authority?.Finish(true);
#endif
        pending.Clear();
        frameInput.ClearObjectLanes();
#if AOI_INTEREST_R2
        ResetColdPolicy();
        pendingMeasured?.Clear();
#endif
        mergedPositionWriteCount = 0;
        frameHasOrientation = false;
        ResetFinalRows();
        ClearTransforms();
        positionOperations.Clear();
        motionOperations.Clear();
        pendingObservers.Clear();
        pendingRemovedObservers.Clear();
        for (int i = 0; i < reservedObservers.Count; i++)
        {
#if C2_ATOMIC_TEST
            global::WorldSpatial.V1.Contracts.X07StructureDiagnostics.Count("Legacy.Visit.Observer.PublicAoiWorld.618", 1);
#endif
            ObserverHandle observer = reservedObservers[i];
            if (!host.PublicIsValidObserver(observer))
            {
                host.PublicReleaseObserverReservation(observer);
            }
        }
        reservedObservers.Clear();
        DispatchNewBatches();
        return result.VersionChanged ? TickStatus.Published : TickStatus.Unchanged;
    }

    /// <summary>
    /// 丢弃未发布操作：清空待提交批与预留身份/观察者，丢弃暂存静态与 A23 未提交候选；
    /// 回调内仅撤回调中受理的下一批写，不回拨已提交版本也不截断借用窗。
    /// </summary>
    public void AbortPending()
    {
        RejectExternalControl();
        ThrowIfDisposed();
        ClearPendingState();
    }

    /// <summary>读取已提交实体的姿态/形状/实际 G/计划与证书快照，用于外部核对真实空间；旧代或未登记返回 false。</summary>
    public bool TryGetPublishedEntity(EntityHandle handle, out HostEntitySnapshot snapshot)
    {
        ThrowIfDisposed();
        return host.TryGetPublishedEntity(handle, out snapshot);
    }

    /// <summary>读取已提交版本某成员格的真实动态桶内容（只读快照），用于外部核对桶成员；不提供修改入口。</summary>
    public ReadCount ReadPublishedCell(CellKey cell, Span<EntityHandle> destination)
    {
        ThrowIfDisposed();
#if AOI_INTEREST_R2
        if (!host.AllowsCell(cell))
        {
            throw new InvalidOperationException("Cell outside the declared observer union");
        }
#endif
        return host.ReadPublishedCell(cell, destination);
    }

    /// <summary>查询当前有效真实调度票据与期限。</summary>
    public bool TryGetAppointment(EntityHandle handle, out EntityAppointment appointment)
    {
        ThrowIfDisposed();
        return host.TryGetAppointment(handle, out appointment);
    }

    /// <summary>查询当前有效安全证书。</summary>
    public bool TryGetCertificate(EntityHandle handle, out SafetyCertificate certificate)
    {
        ThrowIfDisposed();
        return host.TryGetCertificate(handle, out certificate);
    }

    /// <summary>查询 A15 归约后的观察者粗区带；无效观察者或失效实体返回 false。</summary>
    public bool TryGetObserverZone(ObserverHandle observer, EntityHandle entity, out Zone zone)
    {
        ThrowIfDisposed();
        return host.TryGetObserverZone(observer, entity, out zone);
    }

    /// <summary>读取实体当前 A07 唯一动态路由（Fine/Coarse/Large）。</summary>
    public bool TryGetDynamicRoute(EntityHandle entity, out DynamicRoute route)
    {
        ThrowIfDisposed();
        return host.TryGetDynamicRoute(entity, out route);
    }

    /// <summary>暂存实体完整实际细格覆盖到统一待提交批，仅由下一次有效 Tick 应用。</summary>
    public WriteStatus StageLayerCoverage(EntityHandle entity, ReadOnlySpan<BakedCell> coverage)
    {
        ThrowIfDisposed();
        if (externalReadDepth > 0)
        {
            return WriteStatus.Conflict;
        }
        if (!host.PublicIsWritableEntity(entity))
        {
            return WriteStatus.InvalidHandle;
        }
#if AOI_INTEREST_R2
        if (IsPositionStream(entity))
        {
            return WriteStatus.Conflict;
        }
#endif
        if (coverage.IsEmpty || !HasUniqueCells(coverage))
        {
            return WriteStatus.InvalidInput;
        }
        CheckPendingWriteCapacity();
        MakeCompatibility(entity);
        frameInput.AppendCompatibilityDerivation(new PublicBatchOperation
        {
            Kind = PublicBatchKind.LayerCoverage,
            Entity = entity,
            Coverage = coverage.ToArray()
        });
        ClosePositionRun(entity);
        return WriteStatus.Queued;
    }

    /// <summary>暂存精确姿态写入，与普通写共用同一待提交批与受理顺序。</summary>
    public WriteStatus StageSetPosition(EntityHandle entity, Position position)
    {
        return SetPosition(entity, position);
    }

    /// <summary>暂存运动计划替换，与普通写共用同一待提交批与受理顺序。</summary>
    public WriteStatus StageSetMotion(EntityHandle entity, MotionPlan plan)
    {
        return SetMotion(entity, plan);
    }

    /// <summary>暂存实体注销，与普通写共用同一待提交批与受理顺序。</summary>
    public WriteStatus StageRemove(EntityHandle entity)
    {
        return Remove(entity);
    }

    /// <summary>暂存同批观察者视域更新，与普通写共用同一待提交批与受理顺序。</summary>
    public WriteStatus StageObserverUpdate(ObserverHandle observer, ViewSpec view)
    {
        return UpdateObserver(observer, view);
    }

    /// <summary>A24 延迟发布下只做无副作用兼容检查，不发布版本；返回 Unchanged、零变更与当前已发布版本。</summary>
    public HostBatchCommitResult CommitPending()
    {
        ThrowIfDisposed();
        return new HostBatchCommitResult(HostBatchStatus.Unchanged, 0, host.PublishedVersion);
    }

    /// <summary>
    /// 显式分层覆盖写入：受理后仅进入待提交批，不立即发布；返回当前路由与版本的 Unchanged 决策，
    /// 实际路由与成员变化须在下一有效 Tick 提交后读取；无效句柄或覆盖原地拒绝。
    /// </summary>
    public LayerDecision UpdateLayerCoverage(EntityHandle entity, ReadOnlySpan<BakedCell> coverage)
    {
        ThrowIfDisposed();
        DynamicRoute currentRoute = default(DynamicRoute);
        bool hasRoute = host.TryGetDynamicRoute(entity, out currentRoute);
        DynamicRoute routeForDecision = hasRoute ? currentRoute : DynamicRoute.None;
        if (externalReadDepth > 0)
        {
            return new LayerDecision(host.LayerRouterVersion, LayerRouteStatus.Conflict, routeForDecision, false, 0, 0, 0, 0);
        }
        if (!host.PublicIsWritableEntity(entity))
        {
            return new LayerDecision(host.LayerRouterVersion, LayerRouteStatus.InvalidHandle, DynamicRoute.None, false, 0, 0, 0, 0);
        }
#if AOI_INTEREST_R2
        if (IsPositionStream(entity))
        {
            return new LayerDecision(host.LayerRouterVersion, LayerRouteStatus.Conflict, routeForDecision, false, 0, 0, 0, 0);
        }
#endif
        if (coverage.IsEmpty || !HasUniqueCells(coverage))
        {
            return new LayerDecision(host.LayerRouterVersion, LayerRouteStatus.InvalidInput, routeForDecision, false, 0, 0, 0, 0);
        }
        CheckPendingWriteCapacity();
        MakeCompatibility(entity);
        frameInput.AppendCompatibilityDerivation(new PublicBatchOperation
        {
            Kind = PublicBatchKind.LayerCoverage,
            Entity = entity,
            Coverage = coverage.ToArray()
        });
        ClosePositionRun(entity);
        return new LayerDecision(host.LayerRouterVersion, LayerRouteStatus.Unchanged, routeForDecision, false, 0, 0, 0, 0);
    }

    /// <summary>
    /// A24 外部精判覆盖构造：统一按宿主 options.Layer 标记本次覆盖格，与发布格/观察者层一致；
    /// coverageProved=false 或显式覆盖签名过期时明确 IsComplete=false 供回退。
    /// </summary>
    public bool TryBuildPrecisionCoverage(EntityHandle entity, bool coverageProved, out PrecisionCoverage coverage)
    {
        ThrowIfDisposed();
        return host.PublicTryBuildPrecisionCoverage(entity, coverageProved, out coverage);
    }

    /// <summary>
    /// A24 外部精判入口：基于当前已提交版本、完整/回退覆盖与真实几何调用 A16；
    /// 完整证明快路不构建 B，证明不足/IsComplete=false 回退真实精判，结论只读且不反写粗区带或空间登记。
    /// </summary>
    public bool TryEvaluatePrecision(
        ObserverHandle observer,
        EntityHandle entity,
        IPrecisionView view,
        bool coverageProved,
        out PrecisionResult result)
    {
        ThrowIfDisposed();
        result = default;
#if AOI_INTEREST_R2
        if (host.IsCold(entity))
        {
            return false;
        }
#endif
        if (readingPrecision)
        {
            return false;
        }
        bool temporary = externalReadDepth > 0;
        precisionEvaluationBefore = host.PrecisionEvaluationCount;
        precisionBodyBuildBefore = host.PrecisionBodyBuildCount;
        readingPrecision = true;
        externalReadDepth++;
        try
        {
            return host.PublicTryEvaluatePrecision(observer, entity, view, coverageProved, temporary, out result);
        }
        finally
        {
            externalReadDepth--;
            readingPrecision = false;
        }
    }

    internal bool TryGetDenseRowIndex(EntityHandle handle, out int denseIndex)
    {
        return host.PublicTryGetDenseRow(handle, out denseIndex);
    }

    internal bool TryGetDenseHandleAt(int denseIndex, out EntityHandle handle)
    {
        return host.PublicTryGetDenseHandle(denseIndex, out handle);
    }

    /// <summary>每段只占一个物理槽和一个缓冲下标。槽追加失败时不遗留未受理的位置段。</summary>
    private int QueuePositionOperation(EntityHandle handle, Position position)
    {
        int index = positionOperations.Count;
        positionOperations.Add(new PublicPositionWrite(handle, position, 1));
        try
        {
            pending.Add(new PublicBatchSlot(index));
        }
        catch
        {
            positionOperations.RemoveAt(index);
            throw;
        }
        return index;
    }

    /// <summary>逐次保留完整的句柄和计划，即使相邻两条属于同一实体。</summary>
    private void QueueMotionOperation(EntityHandle handle, MotionPlan plan)
    {
        frameInput.AppendCompatibilityMotion(handle, plan);
    }

    /// <summary>在任何新增真实待受理操作的副作用前，检查原 int 逻辑受理数仍能表示下一项。</summary>
#if AOI_INTEREST_R2
    private void CheckPendingWriteCapacity(bool keepCold = false)
#else
    private void CheckPendingWriteCapacity()
#endif
    {
        if (PendingStagedCount == int.MaxValue)
        {
            throw new OverflowException("Pending write count cannot represent another accepted operation.");
        }
#if AOI_INTEREST_R2
        if (keepCold)
        {
            // 空批先前遭拒时未产生普通操作，后续首写仍可保留冷段。
            if (pending.Count == 0)
            {
                coldBlocked = false;
            }
            legacyRestored |= host.PendingColdCount != 0;
            return;
        }
        if (host.PendingColdCount != 0)
        {
            RestoreColdBatch();
        }
        coldBlocked = true;
#endif
    }

    /// <summary>只对已确认可写的槽按需分配小页。扩容只搬页引用，不移动已借用的行。</summary>
    private ref ValidationSlot GetValidationSlot(int slot)
    {
        int page = slot / SlotPageSize;
        if (page >= validationPages.Length)
        {
            Array.Resize(ref validationPages, Math.Max(page + 1, validationPages.Length * 2));
        }
        validationPages[page] ??= new ValidationSlot[SlotPageSize];
        return ref validationPages[page][slot % SlotPageSize];
    }

    private ref ValidationRow GetTransformRow(int index)
    {
        return ref transformPages[index / TransformPageSize][index % TransformPageSize];
    }

    private void ReserveTransformRow()
    {
        int page = transformCount / TransformPageSize;
        if (page >= transformPages.Length)
        {
            Array.Resize(ref transformPages, Math.Max(page + 1, transformPages.Length * 2));
        }
        transformPages[page] ??= new ValidationRow[TransformPageSize];
    }

    /// <summary>新增行在入队前已预留；已有位置段升级为完整行时不重复计数。</summary>
    private void StoreTransform(EntityHandle handle, in PendingTransform transform)
    {
        ref ValidationSlot slot = ref GetValidationSlot(handle.Slot);
        if (slot.Batch != validationBatch || slot.Index >= 0)
        {
            if (slot.Batch != validationBatch && slot.Batch != -validationBatch)
            {
                validationCount++;
            }
            slot.Batch = validationBatch;
            slot.Index = ~transformCount;
            transformCount++;
        }
        ref ValidationRow row = ref GetTransformRow(~slot.Index);
        row.Entity = handle;
        row.Transform = transform;
    }

    /// <summary>只有当前完整身份才能注销本批校验项。同槽新代会取得新的行。</summary>
    private void RemoveTransform(EntityHandle handle)
    {
        int page = handle.Slot / SlotPageSize;
        if (page >= validationPages.Length || validationPages[page] == null)
        {
            return;
        }
        ref ValidationSlot slot = ref validationPages[page][handle.Slot % SlotPageSize];
        if (slot.Batch != validationBatch && slot.Batch != -validationBatch)
        {
            return;
        }
        EntityHandle stored = slot.Index < 0
            ? GetTransformRow(~slot.Index).Entity
            : positionOperations[slot.Index].Entity;
        if (stored == handle)
        {
            slot = default;
            validationCount--;
        }
    }

    /// <summary>只关闭已有位置段；显式覆盖不改变待校验的坐标、朝向、体型和运动修订。</summary>
    private void ClosePositionRun(EntityHandle entity)
    {
        int page = entity.Slot / SlotPageSize;
        if (page >= validationPages.Length || validationPages[page] == null)
        {
            return;
        }
        ref ValidationSlot slot = ref validationPages[page][entity.Slot % SlotPageSize];
        if (slot.Batch != validationBatch)
        {
            return;
        }
        if (slot.Index < 0)
        {
            ref ValidationRow row = ref GetTransformRow(~slot.Index);
            if (row.Entity == entity)
            {
                row.Transform.PositionIndex = null;
            }
        }
        else if (positionOperations[slot.Index].Entity == entity)
        {
            slot.Batch = -validationBatch;
        }
    }

    /// <summary>首个纯位置段只改变末坐标。首次混写前补读同一批的已发布形状、朝向和计划修订。</summary>
    private bool TryGetValidationTransform(EntityHandle handle, out PendingTransform transform)
    {
        int direct=FindFinal(handle);
        if(direct>=0)
        {
            ref FrameEntityChange frame=ref frameEntityChanges[direct];
            if(frame.Removed || (frame.DeferredMeasuredShape && !MaterializeMeasuredShape(ref frame))){transform=default;return false;}
            transform=new PendingTransform {Position=frame.Position,Orientation=frame.Rotation,Shape=frame.Shape};
            if(!frame.Created && host.PublicTryGetPublishedTransform(handle,out _,out ShapeConfig actualShape,out Rotation actualRotation,out long? actualRevision)
                && actualShape==frame.Shape && actualRotation==frame.Rotation)
                transform.MotionRevision=actualRevision;
            return !frame.Removed;
        }
        ref ValidationSlot slot = ref GetValidationSlot(handle.Slot);
        bool present = slot.Batch == validationBatch || slot.Batch == -validationBatch;
        if (present && slot.Index < 0)
        {
            ref ValidationRow row = ref GetTransformRow(~slot.Index);
            transform = row.Transform;
            return row.Entity == handle;
        }
        if (!TryLoadPublishedTransform(handle, out transform))
        {
            return false;
        }
        if (present)
        {
            PublicPositionWrite sample = positionOperations[slot.Index];
            if (sample.Entity != handle)
            {
                return false;
            }
            transform.Position = sample.Position;
            if (slot.Batch == validationBatch)
            {
                transform.PositionIndex = slot.Index;
            }
        }
        ReserveTransformRow();
        return true;
    }

    private bool TryLoadPublishedTransform(EntityHandle handle, out PendingTransform transform)
    {
        transform.PositionIndex = null;
        bool ok = host.PublicTryGetPublishedTransform(handle, out transform.Position, out transform.Shape,
            out transform.Orientation, out transform.MotionRevision);
#if AOI_INTEREST_R2
        if (ok && authority?.Active(handle) is AuthorityEntry current)
        {
            if (host.IsCold(handle))
            {
                ok = host.ReadAuthority(handle, out transform.Position, out _, out _, out _);
            }
            if (current.EffectiveAt(NowTick))
            {
                transform.MotionRevision = current.LastPlan.Value.Revision;
            }
        }
#endif
        return ok;
    }

    /// <summary>正常清批仅推进批号。回绕前清除所有已分配页的旧标记，包括关闭的段。</summary>
    private void ClearTransforms()
    {
        validationCount = 0;
        transformCount = 0;
        if (validationBatch < int.MaxValue)
        {
            validationBatch++;
            return;
        }
        foreach (ValidationSlot[] page in validationPages)
        {
            if (page != null)
            {
                Array.Clear(page, 0, page.Length);
            }
        }
        validationBatch = 1;
    }

    /// <summary>真实外部视域分类仅受理读取；异常或拒绝都退出普通写守卫。</summary>
    private bool TryResolveExternalView(ObserverHandle observer, ViewSpec view,
        out ObserverRectangleGridRange range, out SubscriptionCellSet cells, out ObserverRectangleCache previous)
    {
        externalReadDepth++;
        try
        {
            range = default;
            previous = null;
            if (view.VisibleFootprint is not null || view.PreloadFootprint is not null)
            {
                return host.PublicTryResolveView(view, out cells);
            }
            if (lastRectangles != null && lastRectangles.TryGetValue(observer, out previous))
            {
                if (previous.View.Visible == view.Visible && previous.View.Preload == view.Preload)
                {
                    range = previous.Range;
                    cells = previous.Cells;
                    return true;
                }
                return host.PublicTryResolveRectangleView(view, previous.Range, previous.Cells, out range, out cells);
            }
            return host.PublicTryResolveRectangleView(view, default, null, out range, out cells);
        }
        finally
        {
            externalReadDepth--;
        }
    }

    private void RememberRectangle(ObserverHandle observer, ViewSpec view, ObserverRectangleGridRange range,
        SubscriptionCellSet cells, ObserverRectangleCache previous)
    {
        if (view.VisibleFootprint is not null || view.PreloadFootprint is not null)
        {
            lastRectangles?.Remove(observer);
            return;
        }
        if (previous == null)
        {
            previous = new ObserverRectangleCache();
            lastRectangles ??= new();
            lastRectangles.Add(observer, previous);
        }
        // 精确同矩形已用原记录，不再写；同闭格微移只刷新真实连续 View。
        if (!ReferenceEquals(previous.Cells, cells))
        {
            previous.Range = range;
            previous.Cells = cells;
        }
        if (previous.View.Visible != view.Visible || previous.View.Preload != view.Preload)
        {
            previous.View = view;
        }
    }

    /// <summary>外部分类不得清空封闭批、释放世界或改变通知订阅。</summary>
    private void RejectExternalControl()
    {
        if (externalReadDepth > 0)
        {
            throw new InvalidOperationException("External classification cannot change world control state.");
        }
    }

    private bool IsObserverWritable(ObserverHandle observer)
    {
        return pendingObservers.Contains(observer) || host.PublicIsValidObserver(observer);
    }

    private void ClearPendingState()
    {
        // 放弃受理批时不保留可能来自未提交或已释放观察者的格签名。
        lastRectangles = null;
#if AOI_INTEREST_R2
        host.RegionRequest = 0;
        acceptedBeforeClear |= pending.Count != 0 || directPointAccepted != 0 || host.PendingColdCount != 0;
        authority?.Finish(false);
#if W1_SCOPE
        if (authority != null) authority.Scope = new AuthorityScope();
#endif
        host.ClearColdBatch();
        ResetColdPolicy();
#endif
        pending.Clear();
        frameInput.ClearObjectLanes();
#if AOI_INTEREST_R2
        pendingMeasured?.Clear();
#endif
        mergedPositionWriteCount = 0;
        frameHasOrientation = false;
        ResetFinalRows();
        ClearTransforms();
        positionOperations.Clear();
        motionOperations.Clear();
        pendingObservers.Clear();
        pendingRemovedObservers.Clear();
        for (int i = 0; i < reservedObservers.Count; i++)
        {
#if C2_ATOMIC_TEST
            global::WorldSpatial.V1.Contracts.X07StructureDiagnostics.Count("Legacy.Visit.Observer.PublicAoiWorld.874", 1);
#endif
            host.PublicReleaseObserverReservation(reservedObservers[i]);
        }
        reservedObservers.Clear();
        staticIndex.AbortStaged();
        host.PublicAbortBatchReservations();
    }

    private void DispatchNewBatches()
    {
        IReadOnlyList<PublishedObserverBatch> batches = host.PublishedBatches;
        dispatchDepth++;
        try
        {
            for (int i = 0; i < batches.Count; i++)
            {
#if C2_ATOMIC_TEST
                global::WorldSpatial.V1.Contracts.X07StructureDiagnostics.Count("Legacy.Visit.Local.PublicAoiWorld.889", 1);
#endif
                DispatchBatch(batches[i]);
            }
            DispatchStaticBatches(PublishedVersion);
        }
        finally
        {
            dispatchDepth--;
            host.ClearPublishedBatches();
            preparedStaticBatches.Clear();
            staticObservers.ReleasePublishedChanges();
        }
    }

    private void DispatchBatch(PublishedObserverBatch batch)
    {
        NetZoneBatch handler = changed;
        if (handler == null || batch.Changes.Length == 0)
        {
            return;
        }
        ScratchBufferLease<ZoneChange> lease = callbackPool.Rent();
        try
        {
            lease.Append(batch.Changes);
            lease.Seal();
            ReadOnlySpan<ZoneChange> span = lease.Items;
            callbackBatchCount++;
            callbackChangeCount += batch.Changes.Length;
            Delegate[] invocationList = handler.GetInvocationList();
            dispatchDepth++;
            try
            {
                for (int i = 0; i < invocationList.Length; i++)
                {
#if C2_ATOMIC_TEST
                    global::WorldSpatial.V1.Contracts.X07StructureDiagnostics.Count("Legacy.Visit.Local.PublicAoiWorld.923", 1);
#endif
                    NetZoneBatch callback = (NetZoneBatch)invocationList[i];
                    try
                    {
                        callback(batch.Observer, batch.Version, span);
                    }
                    catch (Exception exception)
                    {
                        callbackFailures.Add(new CallbackFailure(
                            batch.Observer,
                            batch.Version,
                            FormatCallbackFailure(exception)));
                    }
                }
            }
            finally
            {
                dispatchDepth--;
            }
        }
        finally
        {
            lease.Release();
        }
    }

    /// <summary>订阅者异常的 Message 也可能抛错，此时只记录原异常类型。</summary>
    private static string FormatCallbackFailure(Exception exception)
    {
        string typeName = exception.GetType().Name;
        string message;
        try
        {
            message = exception.Message;
        }
        catch (Exception)
        {
            return typeName;
        }
        return typeName + ": " + message;
    }

    private static bool IsFinite(Position position)
    {
        return double.IsFinite(position.X) && double.IsFinite(position.Y) && double.IsFinite(position.Z);
    }

    /// <summary>动态体型受理和批几何预检共用的有效性条件。</summary>
    internal static bool IsValidShape(ShapeConfig shape)
    {
        if (!IsFinite(shape.LocalCenter) || !IsFinite(shape.Size) ||
            !double.IsFinite(shape.Radius) || !double.IsFinite(shape.Height))
        {
            return false;
        }
        switch (shape.Kind)
        {
            case ShapeKind.Box:
                return shape.Size.X > 0 && shape.Size.Y > 0 && shape.Size.Z > 0;
            case ShapeKind.Sphere:
                return shape.Radius > 0;
            case ShapeKind.Capsule:
                return shape.Radius > 0 && shape.Height > 0;
            default:
                return false;
        }
    }

    /// <summary>动态刚体朝向受理和批几何预检共用的单位四元数约束。</summary>
    internal static bool IsValidRotation(Rotation rotation)
    {
        if (!double.IsFinite(rotation.X) || !double.IsFinite(rotation.Y) ||
            !double.IsFinite(rotation.Z) || !double.IsFinite(rotation.W))
        {
            return false;
        }
        double normSq = rotation.X * rotation.X + rotation.Y * rotation.Y +
            rotation.Z * rotation.Z + rotation.W * rotation.W;
        return double.IsFinite(normSq) && Math.Abs(normSq - 1.0) <= 1e-6;
    }

#if AOI_INTEREST_R2
    internal static bool ValidSourcePlan(MotionPlan plan) => IsValidMotionPlan(plan);
#endif
    private static bool IsValidMotionPlan(MotionPlan plan)
    {
        if (!IsFinite(plan.VelocityPerSecond) || plan.ValidUntilTick < 0 || plan.Revision < 0)
        {
            return false;
        }
        return plan.Trust == MotionTrust.InstantaneousOnly || plan.Trust == MotionTrust.GuaranteedLinear;
    }

    private static bool HasUniqueCells(ReadOnlySpan<BakedCell> coverage)
    {
        if (coverage.IsEmpty)
        {
            return false;
        }
        HashSet<BakedCell> unique = new HashSet<BakedCell>();
        for (int i = 0; i < coverage.Length; i++)
        {
#if C2_ATOMIC_TEST
            global::WorldSpatial.V1.Contracts.X07StructureDiagnostics.Count("Legacy.Visit.Local.PublicAoiWorld.1005", 1);
#endif
            if (!unique.Add(coverage[i]))
            {
                return false;
            }
        }
        return true;
    }

    private void ThrowIfDisposed()
    {
        if(host.ClosedWrite) throw new InvalidOperationException("Closed world write");
        if (!disposed && disposeRequested && dispatchDepth == 0)
        {
            DisposeCore();
        }
        if (disposed)
        {
            throw new ObjectDisposedException(nameof(PublicAoiWorld));
        }
    }

    /// <summary>
    /// 释放真实调度器并停止接收外部调用；重复释放安全。回调内调用不立即释放（延后到当前回调批次结束后的
    /// 下一次非回调公开入口执行），保证本批后续订阅者仍看到完整已提交世界；未提交待提交批在延后释放时丢弃。
    /// </summary>
    public void Dispose()
    {
        RejectExternalControl();
        if (disposed)
        {
            return;
        }
        if (dispatchDepth > 0)
        {
            disposeRequested = true;
            return;
        }
        DisposeCore();
    }

    private void DisposeCore()
    {
        if (disposed)
        {
            return;
        }
        disposed = true;
        disposeRequested = false;
        lastRectangles = null;
        pending.Clear();
        frameInput.ClearObjectLanes();
#if AOI_INTEREST_R2
        pendingMeasured?.Clear();
        host.ClearColdBatch();
        ResetColdPolicy();
#endif
        mergedPositionWriteCount = 0;
        frameHasOrientation = false;
        ResetFinalRows();
        ClearTransforms();
        validationPages = Array.Empty<ValidationSlot[]>();
        transformPages = Array.Empty<ValidationRow[]>();
        positionOperations.Clear();
        positionOperations.TrimExcess();
        motionOperations.Clear();
        motionOperations.TrimExcess();
        pendingObservers.Clear();
        pendingRemovedObservers.Clear();
        for (int i = 0; i < reservedObservers.Count; i++)
        {
#if C2_ATOMIC_TEST
            global::WorldSpatial.V1.Contracts.X07StructureDiagnostics.Count("Legacy.Visit.Observer.PublicAoiWorld.1058", 1);
#endif
            host.PublicReleaseObserverReservation(reservedObservers[i]);
        }
        reservedObservers.Clear();
        staticIndex.AbortStaged();
        host.PublicAbortBatchReservations();
        host.Dispose();
    }
}
