using System;
using System.Collections.Generic;
using System.Runtime.ExceptionServices;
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

/// <summary>
/// A24 七个外部接入能力的真实公共宿主外观：内部持有 A23 DeadlineAoiHost 活世界与真实 FishMMO 调度接线，
/// 与 A04 静态索引。默认及兼容写经 Tick 消费，专用世界的纯位置拍支持同步直写。
/// </summary>
public sealed partial class PublicAoiWorld : IAoiWorld, IAoiStaticQueries, IDisposable
{
    private DeadlineAoiHost host;
    private readonly StaticSpatialIndex staticIndex;
    private readonly ScratchBufferPool<ZoneChange> callbackPool;
    private readonly List<PublicBatchSlot> pending = new();
    private readonly List<PublicPositionWrite> positionOperations = new();
    private int mergedPositionWriteCount;
    private readonly List<PublicMotionWrite> motionOperations = new(AoiRuntimeDefaults.MotionCommandInitialCapacity);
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
    // 每个完整观察者身份只保留本批最后一次成功受理的普通矩形，清批即释放。
    private Dictionary<ObserverHandle, (ViewSpec View, SubscriptionCellSet Cells)> pendingRectangles;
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
    private readonly bool directPositions;
    private ExceptionDispatchInfo firstFault;
    private Exception cleanupFailure;
    private ObserverHandle untrackedObserver;
    private bool preparingStatic;
    private bool installingStatic;
    private bool staticInstalled;
    private bool callbacksCleared;
    private bool reservationsCleared;
    private bool pendingCleared;
    private bool hostReleased;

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
        : this(owner, provider, hostOptions, staticMaxBucketCells, false)
    {
    }

#if NET10_0_OR_GREATER && !UNITY_5_3_OR_NEWER && !C2_ATOMIC_TEST && !C2_STATIC_TEST
    /// <summary>
    /// 创建专用的单写者世界。身份、静态和混合变更仍走兼容 Tick。只在封闭写之外提供完整读取。
    /// 必须使用独立会话。写入中途故障会停用世界，已写前缀不回滚。
    /// </summary>
    public static PublicAoiWorld CreateDirectPositionsWorld(WorldSession owner, DeadlineProviderKind provider,
        DeadlineHostOptions hostOptions = null, int staticMaxBucketCells = 32)
    {
        return new PublicAoiWorld(owner, provider, hostOptions, staticMaxBucketCells, true);
    }
#endif

    private PublicAoiWorld(WorldSession owner, DeadlineProviderKind provider,
        DeadlineHostOptions hostOptions, int staticMaxBucketCells, bool directPositions)
    {
        this.directPositions = directPositions;
        DeadlineHostOptions effective = hostOptions ?? new DeadlineHostOptions();
        host = new DeadlineAoiHost(owner, provider, effective, publicWheel: true, directPositions: directPositions);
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
    public PublicFacadeDiagnostics Diagnostics => Readable.diagnostics;

    public WorldSession Owner => Readable.host.Owner;

    public long PublishedVersion => Readable.host.PublishedVersion;

    /// <summary>预约失败后进入无证书重核的累计次数。</summary>
    public long AppointmentFailures => Readable.host.AppointmentFailures;

    public long TicksPerSecond => Readable.ticksPerSecond;

    /// <summary>本世界会话构造时确定的调度后端种类。</summary>
    public DeadlineProviderKind ProviderKind => Readable.host.ProviderKind;

    /// <summary>当前真实 provider 标识，构造后不切换。</summary>
    public string ProviderId => Readable.host.ProviderId;

    public long NowTick => Readable.host.NowTick;

    public int ObserverCount => Readable.host.ObserverCount;

    public long ProcessedDueCount => Readable.host.ProcessedDueCount;

    public long ObserverSyncFailures => Readable.host.ObserverSyncFailures;

    public long PublishFailures => Readable.host.PublishFailures;

    public long BoundaryPredictionCount => Readable.host.BoundaryPredictionCount;

    public long PoseOnlySampleCount => Readable.host.PoseOnlySampleCount;

    public long IssuedCertificateCount => Readable.host.IssuedCertificateCount;

    public long RecheckCount => Readable.host.RecheckCount;

    public long RebuildCount => Readable.host.RebuildCount;

    public long ExpansionCount => Readable.host.ExpansionCount;

    public long TruncationCount => Readable.host.TruncationCount;

    public long RejectedDue => Readable.host.RejectedDue;

    public long RegistrationScalarCount => Readable.host.RegistrationScalarCount;

    public long BodyBuildCount => Readable.host.BodyBuildCount;

    public long PrecisionEvaluationCount => Readable.readingPrecision ? precisionEvaluationBefore : host.PrecisionEvaluationCount;

    public long PrecisionBodyBuildCount => Readable.readingPrecision ? precisionBodyBuildBefore : host.PrecisionBodyBuildCount;

    public long PrecisionBodyDirtyWriteCount => Readable.host.PrecisionBodyDirtyWriteCount;

    public long LayerRouterVersion => Readable.host.LayerRouterVersion;

    public long LayerCoverageApplyCount => Readable.host.LayerCoverageApplyCount;

    public long LargeObserverDiffCount => Readable.host.LargeObserverDiffCount;

    /// <summary>当前待提交批内的已受理写数量（含暂存与普通入口）。</summary>
    public int PendingStagedCount
    {
        get
        {
            if (directPositions)
            {
                CheckWrite();
            }
            return checked(pending.Count + mergedPositionWriteCount);
        }
    }

    internal int DenseRowCount => host.DenseRowCount;

    internal long DenseTailSwapCount => host.DenseTailSwapCount;

    internal long DenseRemapFailureCount => host.DenseRemapFailureCount;

    internal long SubscriptionCellReads => host.SubscriptionCellReads;

    internal int QueuedWriteCount => PendingStagedCount;

    internal int ActiveCallbackLeaseCount => callbackPool.ActiveLeaseCount + staticCallbackPool.ActiveLeaseCount;

    internal long CallbackBatchCount => callbackBatchCount;

    internal long CallbackChangeCount => callbackChangeCount;

    /// <summary>外部回调异常隔离后的失败记录（按发生顺序保留，不阻止后续观察者与后续批次）。</summary>
    public IReadOnlyList<CallbackFailure> CallbackFailures => Readable.callbackFailures;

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

    public long StaticVersion => Readable.staticIndex.Version;

    public int StaticSceneCount => Readable.staticIndex.SceneCount;

    public int StaticEntityCount => Readable.staticIndex.EntityCount;

    public int StaticBucketCount => Readable.staticIndex.BucketCount;

    public int StaticLargeCount => Readable.staticIndex.LargeCount;

    /// <summary>导入真实 A04 场景包；当场冻结校验并进入待提交静态暂存，仅在成功 Tick 后对外可见。</summary>
    public WriteStatus ImportStatic(IStaticSceneData package)
    {
        CheckWrite();
        if (externalReadDepth > 0)
        {
            return WriteStatus.Conflict;
        }
        if (package == null)
        {
            return WriteStatus.InvalidInput;
        }
        CheckPendingWriteCapacity();
        try
        {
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
                pending.Add(new PublicBatchOperation { Kind = PublicBatchKind.ImportStatic });
            }
            return status;
        }
        catch (Exception error) when (directPositions)
        {
            StopWorld(error);
            throw;
        }
    }

    /// <summary>卸载指定场景包；暂存至下一有效 Tick 统一提交，不影响其他场景包或动态登记。</summary>
    public WriteStatus UnloadStatic(long sceneId)
    {
        CheckWrite();
        if (externalReadDepth > 0)
        {
            return WriteStatus.Conflict;
        }
        CheckPendingWriteCapacity();
        try
        {
            WriteStatus status = staticIndex.StageUnload(sceneId);
            if (status == WriteStatus.Queued)
            {
                pending.Add(new PublicBatchOperation { Kind = PublicBatchKind.UnloadStatic, SceneId = sceneId });
            }
            return status;
        }
        catch (Exception error) when (directPositions)
        {
            StopWorld(error);
            throw;
        }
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
        CheckWrite();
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
        try
        {
            int provisionalRow = host.DenseRowCount + pending.Count;
            EntityHandle handle = host.PublicReserveCreate(entityId, provisionalRow);
            if (handle == default(EntityHandle))
            {
                return default(EntityHandle);
            }
            ReserveTransformRow();
            pending.Add(new PublicBatchOperation
            {
                Kind = PublicBatchKind.Create,
                Entity = handle,
                EntityId = entityId,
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
        catch (Exception error) when (directPositions)
        {
            StopWorld(error);
            throw;
        }
    }

    /// <summary>公开注销：进入本批待提交状态，提交前旧版本仍可读；旧代、异世界或已排队移除句柄拒绝。</summary>
    public WriteStatus Remove(EntityHandle handle)
    {
        CheckWrite();
        if (externalReadDepth > 0)
        {
            return WriteStatus.Conflict;
        }
        if (!host.PublicIsWritableEntity(handle))
        {
            return WriteStatus.InvalidHandle;
        }
        CheckPendingWriteCapacity();
        try
        {
            if (!host.PublicStageRemoveHandle(handle))
            {
                return WriteStatus.InvalidHandle;
            }
            pending.Add(new PublicBatchOperation { Kind = PublicBatchKind.Remove, Entity = handle });
            RemoveTransform(handle);
            return WriteStatus.Queued;
        }
        catch (Exception error) when (directPositions)
        {
            StopWorld(error);
            throw;
        }
    }

    /// <summary>只提交权威表现坐标：进入本批待提交状态，有效 Tick 时统一校验并发布末值。</summary>
    public WriteStatus SetPosition(EntityHandle handle, Position position)
    {
        CheckWrite();
        if (externalReadDepth > 0)
        {
            return WriteStatus.Conflict;
        }
        if (!host.PublicIsWritableEntity(handle))
        {
            return WriteStatus.InvalidHandle;
        }
        CheckPendingWriteCapacity();
        if (!IsFinite(position))
        {
            return WriteStatus.InvalidInput;
        }
        try
        {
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
        catch (Exception error) when (directPositions)
        {
            StopWorld(error);
            throw;
        }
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
        CheckWrite();
        if (externalReadDepth > 0)
        {
            return WriteStatus.Conflict;
        }
        if (!host.PublicIsWritableEntity(handle))
        {
            return WriteStatus.InvalidHandle;
        }
        CheckPendingWriteCapacity();
        try
        {
            if (!IsValidRotation(orientation) || !TryGetValidationTransform(handle, out PendingTransform transform) ||
                !host.PublicCanPlace(transform.Position, transform.Shape, orientation))
            {
                return WriteStatus.InvalidInput;
            }
            pending.Add(new PublicBatchOperation
            {
                Kind = PublicBatchKind.SetOrientation,
                Entity = handle,
                Orientation = orientation
            });
            PendingTransform updated = transform;
            updated.Orientation = orientation;
            updated.MotionRevision = null;
            updated.PositionIndex = null;
            StoreTransform(handle, updated);
            return WriteStatus.Queued;
        }
        catch (Exception error) when (directPositions)
        {
            StopWorld(error);
            throw;
        }
    }

    /// <summary>提交有效体型变化：进入本批待提交状态，统一提交时失效旧计划并重算实际 G。</summary>
    public WriteStatus SetShape(EntityHandle handle, ShapeConfig shape)
    {
        CheckWrite();
        if (externalReadDepth > 0)
        {
            return WriteStatus.Conflict;
        }
        if (!host.PublicIsWritableEntity(handle))
        {
            return WriteStatus.InvalidHandle;
        }
        CheckPendingWriteCapacity();
        try
        {
            if (!IsValidShape(shape) || !TryGetValidationTransform(handle, out PendingTransform transform) ||
                !host.PublicCanPlace(transform.Position, shape, transform.Orientation))
            {
                return WriteStatus.InvalidInput;
            }
            pending.Add(new PublicBatchOperation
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
        catch (Exception error) when (directPositions)
        {
            StopWorld(error);
            throw;
        }
    }

    /// <summary>替换运动计划：进入本批待提交状态，统一提交时替换真实票据并撤销旧证书。</summary>
    public WriteStatus SetMotion(EntityHandle handle, MotionPlan plan)
    {
        CheckWrite();
        if (externalReadDepth > 0)
        {
            return WriteStatus.Conflict;
        }
        if (!host.PublicIsWritableEntity(handle))
        {
            return WriteStatus.InvalidHandle;
        }
        CheckPendingWriteCapacity();
        try
        {
            if (!IsValidMotionPlan(plan) || !TryGetValidationTransform(handle, out PendingTransform transform) ||
                DeadlineAoiHost.IsOlderMotionRevision(transform.MotionRevision, plan))
            {
                return WriteStatus.InvalidInput;
            }
            QueueMotionOperation(handle, plan);
            transform.MotionRevision = plan.Revision;
            transform.PositionIndex = null;
            StoreTransform(handle, transform);
            return WriteStatus.Queued;
        }
        catch (Exception error) when (directPositions)
        {
            StopWorld(error);
            throw;
        }
    }

    /// <summary>原子失效运动证据：进入本批待提交状态，统一提交时撤销证书与预约并保守重核。</summary>
    public WriteStatus InvalidateMotion(EntityHandle handle)
    {
        CheckWrite();
        if (externalReadDepth > 0)
        {
            return WriteStatus.Conflict;
        }
        if (!host.PublicIsWritableEntity(handle))
        {
            return WriteStatus.InvalidHandle;
        }
        CheckPendingWriteCapacity();
        try
        {
            if (!TryGetValidationTransform(handle, out PendingTransform transform))
            {
                return WriteStatus.InvalidHandle;
            }
            pending.Add(new PublicBatchOperation { Kind = PublicBatchKind.InvalidateMotion, Entity = handle });
            transform.MotionRevision = null;
            transform.PositionIndex = null;
            StoreTransform(handle, transform);
            return WriteStatus.Queued;
        }
        catch (Exception error) when (directPositions)
        {
            StopWorld(error);
            throw;
        }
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
        CheckWrite();
        if (externalReadDepth > 0)
        {
            return default;
        }
        if (!TryResolveExternalView(view, out SubscriptionCellSet cells))
        {
            return default(ObserverHandle);
        }
        CheckPendingWriteCapacity();
        try
        {
            ObserverHandle observer;
            if (directPositions)
            {
                untrackedObserver = host.PublicReserveObserver();
                observer = untrackedObserver;
            }
            else
            {
                observer = host.PublicReserveObserver();
            }
            if (observer == default)
            {
                return default;
            }
            reservedObservers.Add(observer);
            untrackedObserver = default;
            pendingObservers.Add(observer);
            pending.Add(new PublicBatchOperation
            {
                Kind = PublicBatchKind.RegisterObserver,
                Observer = observer,
                View = view
            });
            RememberRectangle(observer, view, cells);
            return observer;
        }
        catch (Exception error) when (directPositions)
        {
            StopWorld(error);
            throw;
        }
    }

    /// <summary>更新独立观察者视域：仅登记本批待提交状态，统一提交时按最终视域归约净区带。</summary>
    public WriteStatus UpdateObserver(ObserverHandle observer, ViewSpec view)
    {
        CheckWrite();
        if (externalReadDepth > 0)
        {
            return WriteStatus.Conflict;
        }
        if (!IsObserverWritable(observer) || pendingRemovedObservers.Contains(observer))
        {
            return WriteStatus.InvalidHandle;
        }
        if (!TryResolveExternalView(view, out SubscriptionCellSet cells))
        {
            return WriteStatus.InvalidInput;
        }
        CheckPendingWriteCapacity();
        try
        {
            pending.Add(new PublicBatchOperation
            {
                Kind = PublicBatchKind.UpdateObserver,
                Observer = observer,
                View = view
            });
            RememberRectangle(observer, view, cells);
            return WriteStatus.Queued;
        }
        catch (Exception error) when (directPositions)
        {
            StopWorld(error);
            throw;
        }
    }

    /// <summary>销毁独立观察者：仅登记本批待提交状态，统一提交时清除其本地状态；旧柄永久失效。</summary>
    public WriteStatus RemoveObserver(ObserverHandle observer)
    {
        CheckWrite();
        if (externalReadDepth > 0)
        {
            return WriteStatus.Conflict;
        }
        if (!IsObserverWritable(observer) || pendingRemovedObservers.Contains(observer))
        {
            return WriteStatus.InvalidHandle;
        }
        CheckPendingWriteCapacity();
        try
        {
            if (!pendingObservers.Remove(observer))
            {
                pendingRemovedObservers.Add(observer);
            }
            pending.Add(new PublicBatchOperation { Kind = PublicBatchKind.RemoveObserver, Observer = observer });
            pendingRectangles?.Remove(observer);
            return WriteStatus.Queued;
        }
        catch (Exception error) when (directPositions)
        {
            StopWorld(error);
            throw;
        }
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

#if NET10_0_OR_GREATER && !UNITY_5_3_OR_NEWER && !C2_ATOMIC_TEST && !C2_STATIC_TEST
    /// <summary>
    /// 同步消费一个纯坐标整拍。调用者在返回前保持两个输入的长度、次序与内容稳定。
    /// 空批、混批、待办和纯到期拍请事先选择兼容 Tick。此入口不自动重放。
    /// </summary>
    public DirectPositionResult AdvancePositions(long nowTick, ReadOnlySpan<EntityHandle> handles,
        ReadOnlySpan<Position> positions)
    {
        ThrowIfDisposed(inspectBusy: true);
        if (!directPositions)
        {
            return new(DirectPositionStatus.WrongMode);
        }
        if (externalReadDepth > 0 || dispatchDepth > 0)
        {
            return new(DirectPositionStatus.Reentrant);
        }
        if (!hasTicked)
        {
            return new(DirectPositionStatus.NotInitialized);
        }
        host.CheckDeadlineResources();
        long oldTick = host.NowTick;
        if (nowTick < oldTick)
        {
            return new(DirectPositionStatus.Backwards);
        }
        if (nowTick == oldTick)
        {
            return new(DirectPositionStatus.Unchanged);
        }
        try
        {
            externalReadDepth++;
            try
            {
                if (!ReadyForPositions())
                {
                    return new(DirectPositionStatus.Pending);
                }
                if (handles.Length != positions.Length)
                {
                    return new(DirectPositionStatus.LengthMismatch);
                }
                if (handles.IsEmpty)
                {
                    return new(DirectPositionStatus.Empty);
                }
                try
                {
                    if (!ValidatePositions(handles, positions, out DirectPositionResult rejection))
                    {
                        return rejection;
                    }
                    host.ApplyPositions(nowTick, handles, positions);
                    host.ClosedWrite = false;
                }
                finally
                {
                    ClearTransforms();
                }
            }
            finally
            {
                externalReadDepth--;
            }
            DispatchNewBatches();
            return new(DirectPositionStatus.Published);
        }
        catch (Exception error)
        {
            StopWorld(error);
            throw;
        }
    }

    private bool ReadyForPositions()
    {
        return pending.Count == 0 && positionOperations.Count == 0 && motionOperations.Count == 0
            && mergedPositionWriteCount == 0 && validationCount == 0 && transformCount == 0
            && reservedObservers.Count == 0 && pendingObservers.Count == 0 && pendingRemovedObservers.Count == 0
            && untrackedObserver == default && pendingRectangles == null && preparedStaticBatches.Count == 0
            && !preparingStatic && !installingStatic && !staticInstalled && host.CanAdvancePositions;
    }

    /// <summary>先按完整句柄与实际体型、朝向判第一处错误，最后判断整拍版本余量。</summary>
    private bool ValidatePositions(ReadOnlySpan<EntityHandle> handles, ReadOnlySpan<Position> positions,
        out DirectPositionResult rejection)
    {
        bool exhausted = host.PublishedVersion == long.MaxValue;
        for (int i = 0; i < handles.Length; i++)
        {
            EntityHandle handle = handles[i];
            if (!host.PublicIsWritableEntity(handle) ||
                !host.TryReadPlacement(handle, out ShapeConfig shape, out Rotation rotation, out long version))
            {
                rejection = new(i, WriteStatus.InvalidHandle);
                return false;
            }
            Position position = positions[i];
            if (!IsFinite(position) || !host.PublicCanPlace(position, shape, rotation))
            {
                rejection = new(i, WriteStatus.InvalidInput);
                return false;
            }
            // 同一可写槽只可能有一个有效代。页标记只在本次调用内有效。
            ref ValidationSlot slot = ref GetValidationSlot(handle.Slot);
            if (slot.Batch == validationBatch)
            {
                rejection = new(i, WriteStatus.Conflict);
                return false;
            }
            slot.Batch = validationBatch;
            validationCount++;
            exhausted |= version == long.MaxValue;
        }
        rejection = exhausted ? new(DirectPositionStatus.VersionExhausted) : default;
        return !exhausted;
    }
#endif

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
        try
        {
            return ConsumePendingTick(nowTick);
        }
        catch (Exception error) when (directPositions)
        {
            StopWorld(error);
            throw;
        }
    }

    /// <summary>区分未安装、安装中与已安装的静态域，停用时只允许结束已经装好的工作表。</summary>
    private StaticCommitStatus BeginDirectStaticDomain()
    {
        StaticCommitStatus status = staticIndex.BeginStagedCommit();
        if (status == StaticCommitStatus.Rejected)
        {
            return status;
        }
        preparingStatic = false;
        installingStatic = true;
        if (!staticObservers.Install(staticIndex))
        {
            return StaticCommitStatus.Rejected;
        }
        staticInstalled = true;
        staticPrecision.InvalidateRemoved(staticIndex.PreparedMembershipChanges, staticObservers.RetiredObservers);
        staticObservers.CollectNetChanges(staticIndex, preparedStaticBatches);
        return status;
    }

    private void FinishInstalledObservers()
    {
        staticObservers.Complete();
        staticInstalled = false;
        installingStatic = false;
    }

    private TickStatus ConsumePendingTick(long nowTick)
    {
        PublicBatchTickResult result;
        externalReadDepth++;
        try
        {
            staticObservers.Begin();
            preparingStatic = directPositions;
            result = host.PublicCommitTick(nowTick, pending, positionOperations, motionOperations,
                directPositions ? BeginDirectStaticDomain : BeginStaticDomain, staticObservers, validationCount, pendingRectangles);
            if (!result.Succeeded && host.ClosedWrite)
            {
                throw new InvalidOperationException("Full33 failed during closed write. World unusable.");
            }
            if (result.Succeeded)
            {
                if (directPositions)
                {
                    FinishInstalledObservers();
                    staticIndex.CompleteStagedCommit();
                }
                else
                {
                    CompleteStaticDomain();
                }
                host.ClosedWrite = false;
            }
            else
            {
                staticObservers.CancelPreparation();
                preparingStatic = false;
            }
        }
        catch when (!directPositions)
        {
            disposed = true;
            throw;
        }
        finally
        {
            externalReadDepth--;
        }
        if (!result.Succeeded)
        {
            ClearPendingState();
            return TickStatus.Unchanged;
        }
        hasTicked = true;
        pending.Clear();
        pendingRectangles = null;
        mergedPositionWriteCount = 0;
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
        CheckWrite();
        try
        {
            ClearPendingState();
        }
        catch (Exception error) when (directPositions)
        {
            StopWorld(error);
            throw;
        }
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
        CheckWrite();
        if (externalReadDepth > 0)
        {
            return WriteStatus.Conflict;
        }
        if (!host.PublicIsWritableEntity(entity))
        {
            return WriteStatus.InvalidHandle;
        }
        if (coverage.IsEmpty || !HasUniqueCells(coverage))
        {
            return WriteStatus.InvalidInput;
        }
        CheckPendingWriteCapacity();
        try
        {
            pending.Add(new PublicBatchOperation
            {
                Kind = PublicBatchKind.LayerCoverage,
                Entity = entity,
                Coverage = coverage.ToArray()
            });
            ClosePositionRun(entity);
            return WriteStatus.Queued;
        }
        catch (Exception error) when (directPositions)
        {
            StopWorld(error);
            throw;
        }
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
        CheckWrite();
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
        if (coverage.IsEmpty || !HasUniqueCells(coverage))
        {
            return new LayerDecision(host.LayerRouterVersion, LayerRouteStatus.InvalidInput, routeForDecision, false, 0, 0, 0, 0);
        }
        CheckPendingWriteCapacity();
        try
        {
            pending.Add(new PublicBatchOperation
            {
                Kind = PublicBatchKind.LayerCoverage,
                Entity = entity,
                Coverage = coverage.ToArray()
            });
            ClosePositionRun(entity);
            return new LayerDecision(host.LayerRouterVersion, LayerRouteStatus.Unchanged, routeForDecision, false, 0, 0, 0, 0);
        }
        catch (Exception error) when (directPositions)
        {
            StopWorld(error);
            throw;
        }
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
        int index = motionOperations.Count;
        motionOperations.Add(new PublicMotionWrite(handle, plan));
        try
        {
            pending.Add(PublicBatchSlot.ForMotion(index));
        }
        catch
        {
            motionOperations.RemoveAt(index);
            throw;
        }
    }

    /// <summary>在任何新增真实待受理操作的副作用前，检查原 int 逻辑受理数仍能表示下一项。</summary>
    private void CheckPendingWriteCapacity()
    {
        if (PendingStagedCount == int.MaxValue)
        {
            throw new OverflowException("Pending write count cannot represent another accepted operation.");
        }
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
        return host.PublicTryGetPublishedTransform(handle, out transform.Position, out transform.Shape,
            out transform.Orientation, out transform.MotionRevision);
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
    private bool TryResolveExternalView(ViewSpec view, out SubscriptionCellSet cells)
    {
        externalReadDepth++;
        try
        {
            return host.PublicTryResolveView(view, out cells);
        }
        finally
        {
            externalReadDepth--;
        }
    }

    private void RememberRectangle(ObserverHandle observer, ViewSpec view, SubscriptionCellSet cells)
    {
        if (view.VisibleFootprint is not null || view.PreloadFootprint is not null)
        {
            pendingRectangles?.Remove(observer);
            return;
        }
        pendingRectangles ??= new();
        pendingRectangles[observer] = (view, cells);
    }

    /// <summary>外部分类不得清空封闭批、释放世界或改变通知订阅。</summary>
    private void RejectExternalControl()
    {
        if (directPositions)
        {
            CheckWrite();
        }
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
        pending.Clear();
        pendingRectangles = null;
        mergedPositionWriteCount = 0;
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
        firstFault?.Throw();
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

    /// <summary>缓存的诊断对象与所有标量通过同一读取守卫，回调期间只允许读取已完成的本拍。</summary>
    internal PublicAoiWorld Readable
    {
        get
        {
            if (directPositions)
            {
                ThrowIfDisposed();
            }
            return this;
        }
    }

    private void CheckWrite()
    {
        ThrowIfDisposed();
        if (firstFault != null)
        {
            throw new InvalidOperationException("The failed world cannot accept new work.");
        }
    }

    /// <summary>内部首错独立于订阅者异常。外层还在派发时仅转为只读，退出最后一个借用窗后再清理。</summary>
    private void StopWorld(Exception error)
    {
        firstFault ??= ExceptionDispatchInfo.Capture(error);
        if (dispatchDepth == 0 && externalReadDepth == 0)
        {
            try
            {
                ReleaseDirectWorld();
            }
            catch (Exception secondary)
            {
                cleanupFailure ??= secondary;
            }
            if (!ReferenceEquals(firstFault.SourceException, error))
            {
                firstFault.Throw();
            }
        }
    }

    /// <summary>无论世界清理进行到何处，宿主都必须收到释放。已完成的项目不重做。</summary>
    private void ReleaseDirectWorld()
    {
        // 清理本身可能处在外层的异常处理器内，不能让宿主次错从 finally 直接逸出。
        ExceptionDispatchInfo hostFailure = null;
        try
        {
            if (!callbacksCleared)
            {
                changed = null;
                SetStaticHandlers(null);
                preparedStaticBatches.Clear();
                callbacksCleared = true;
            }
            if (!reservationsCleared)
            {
                if (untrackedObserver != default)
                {
                    // Add 已成功但尚未清除临时持有者时，只由表尾释放。
                    if (reservedObservers.Count == 0 || reservedObservers[reservedObservers.Count - 1] != untrackedObserver)
                    {
                        host.DiscardObserverReservation(untrackedObserver);
                    }
                    untrackedObserver = default;
                }
                while (reservedObservers.Count > 0)
                {
                    int last = reservedObservers.Count - 1;
                    host.DiscardObserverReservation(reservedObservers[last]);
                    reservedObservers.RemoveAt(last);
                }
                host.DiscardReservations();
                reservationsCleared = true;
            }
            if (!pendingCleared)
            {
                pending.Clear();
                pendingRectangles = null;
                mergedPositionWriteCount = 0;
                validationCount = transformCount = 0;
                validationPages = Array.Empty<ValidationSlot[]>();
                transformPages = Array.Empty<ValidationRow[]>();
                positionOperations.Clear();
                motionOperations.Clear();
                pendingObservers.Clear();
                pendingRemovedObservers.Clear();
                if (preparingStatic)
                {
                    staticObservers.CancelPreparation();
                    preparingStatic = false;
                }
                if (staticInstalled)
                {
                    FinishInstalledObservers();
                }
                if (!installingStatic)
                {
                    staticObservers.ReleasePublishedChanges();
                }
                // 仅丢弃 A04 暂存，绝不撤销已写入的空间、身份或观察结果。
                staticIndex.AbortStaged();
                pendingCleared = true;
            }
        }
        finally
        {
            if (!hostReleased)
            {
                try
                {
                    host.Dispose();
                    hostReleased = true;
                }
                catch (Exception error)
                {
                    hostFailure = ExceptionDispatchInfo.Capture(error);
                }
            }
        }
        hostFailure?.Throw();
        // 不调用未交付流的 Flush。全部清理完成后放弃宿主及其剩余私有工作缓冲。
        host = null;
        diagnostics.Retire(firstFault != null);
        disposeRequested = false;
        disposed = true;
    }

    private void ThrowIfDisposed(bool inspectBusy = false)
    {
        if (firstFault != null && dispatchDepth == 0)
        {
            throw new InvalidOperationException("The failed world is no longer accessible.", firstFault.SourceException);
        }
        if (host != null && host.ClosedWrite && !(inspectBusy && directPositions))
        {
            throw new InvalidOperationException("Closed world write");
        }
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
        if (externalReadDepth > 0)
        {
            throw new InvalidOperationException("External classification cannot change world control state.");
        }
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
        if (directPositions)
        {
            try
            {
                ReleaseDirectWorld();
            }
            catch (Exception error)
            {
                firstFault ??= ExceptionDispatchInfo.Capture(error);
                cleanupFailure ??= error;
                throw;
            }
            return;
        }
        disposed = true;
        disposeRequested = false;
        pending.Clear();
        pendingRectangles = null;
        mergedPositionWriteCount = 0;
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
