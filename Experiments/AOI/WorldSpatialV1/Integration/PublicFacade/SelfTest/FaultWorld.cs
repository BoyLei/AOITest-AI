using System;
using System.Collections.Generic;
using WorldSpatial.V1.Contracts;
using WorldSpatial.V1.Deadline;
using WorldSpatial.V1.Deadline.EntityDue;
using WorldSpatial.V1.Geometry;
using WorldSpatial.V1.Integration.Deadline;
using WorldSpatial.V1.Integration.PublicFacade;
using WorldSpatial.V1.Membership.LayerRouter;
using WorldSpatial.V1.Ports;
using WorldSpatial.V1.Prediction.Safety;
using WorldSpatial.V1.Precision;
using WorldSpatial.V1.Publication;
using WorldSpatial.V1.StaticIndex;

namespace A24SelfTest;

/// <summary>测试侧可撤故障包装：正常时透传真实公共宿主；指定故障时在测试边界注入症状以验证断言能判红。</summary>
internal sealed class FaultWorld : IAoiWorld, IDisposable
{
    // 显式无效观察哨兵：仅模拟错误观察值，不伪造 provider，也不使用已退休的 0 兼容值。
    private static readonly DeadlineProviderKind invalidObservedProviderKind = (DeadlineProviderKind)(-1);
    private const string InvalidObservedProviderId = "invalid-observed-provider";
    private readonly PublicAoiWorld inner;
    private readonly string fault;
    private readonly List<CallbackFailure> localFailures = new();
    private readonly Dictionary<long, EntityHandle> lastHandles = new();
    private readonly Dictionary<long, EntityHandle> lastRemoved = new();
    private NetZoneBatch external;
    private ObserverHandle lastObserver;
    private EntityHandle lastChangedEntity;
    private bool inCallback;
    private EntityHandle pollutionEntity;
    private bool pollutionSet;

    public FaultWorld(PublicAoiWorld inner, string fault)
    {
        this.inner = inner;
        this.fault = fault;
        this.inner.Changed += OnInnerBatch;
    }

    public PublicAoiWorld Product => inner;

    public WorldSession Owner => inner.Owner;

    public long PublishedVersion => inner.PublishedVersion;

    public long TicksPerSecond => inner.TicksPerSecond;

    public DeadlineProviderKind ProviderKind =>
        fault == "wrong-fish" || fault == "silent-fallback" ? invalidObservedProviderKind : inner.ProviderKind;

    public string ProviderId =>
        fault == "wrong-fish" || fault == "silent-fallback" ? InvalidObservedProviderId : inner.ProviderId;

    public long NowTick => inner.NowTick;

    public int ObserverCount => inner.ObserverCount;

    public long ProcessedDueCount => inner.ProcessedDueCount;

    public long BoundaryPredictionCount => inner.BoundaryPredictionCount;

    public long PoseOnlySampleCount => inner.PoseOnlySampleCount;

    public long IssuedCertificateCount => inner.IssuedCertificateCount;

    public long RecheckCount => inner.RecheckCount;

    public long RebuildCount => inner.RebuildCount;

    public long ExpansionCount => inner.ExpansionCount;

    public long TruncationCount => inner.TruncationCount;

    public long RejectedDue => inner.RejectedDue;

    public long RegistrationScalarCount => inner.RegistrationScalarCount;

    public long BodyBuildCount => inner.BodyBuildCount;

    public long PrecisionEvaluationCount => inner.PrecisionEvaluationCount;

    public long PrecisionBodyBuildCount => inner.PrecisionBodyBuildCount;

    public long PrecisionBodyDirtyWriteCount => inner.PrecisionBodyDirtyWriteCount;

    public long LayerRouterVersion => inner.LayerRouterVersion;

    public long LayerCoverageApplyCount => inner.LayerCoverageApplyCount;

    public long LargeObserverDiffCount => inner.LargeObserverDiffCount;

    public long StaticVersion => inner.StaticVersion;

    public int StaticSceneCount => inner.StaticSceneCount;

    public int StaticEntityCount => inner.StaticEntityCount;

    public int StaticBucketCount => inner.StaticBucketCount;

    public int StaticLargeCount => inner.StaticLargeCount;

    public PublicFacadeDiagnostics Diagnostics => inner.Diagnostics;

    public int PendingStagedCount => inner.PendingStagedCount;

    public IReadOnlyList<CallbackFailure> CallbackFailures
    {
        get
        {
            List<CallbackFailure> combined = new(inner.CallbackFailures);
            combined.AddRange(localFailures);
            return combined;
        }
    }

    public event NetZoneBatch Changed
    {
        add
        {
            external += value;
        }
        remove
        {
            external -= value;
        }
    }

    public WriteStatus ImportStatic(IStaticSceneData package)
    {
        if (fault == "static-dynamic")
        {
            if (package == null)
            {
                return WriteStatus.InvalidInput;
            }
            for (int i = 0; i < package.Count; i++)
            {
                StaticEntity entity = package.At(i);
                inner.Create(entity.LocalId, entity.WorldPosition, entity.BroadGeometry);
            }
            return WriteStatus.Queued;
        }
        return inner.ImportStatic(package);
    }

    public WriteStatus UnloadStatic(long sceneId)
    {
        return inner.UnloadStatic(sceneId);
    }

    public void QueryStaticCells(ReadOnlySpan<BakedCell> cells, HashSet<StaticKey> destination)
    {
        inner.QueryStaticCells(cells, destination);
    }

    public bool TryGetStatic(long sceneId, long localId, out StaticKey key)
    {
        return inner.TryGetStatic(sceneId, localId, out key);
    }

    public bool TryGetStatic(StaticKey key, out StaticObjectView item)
    {
        return inner.TryGetStatic(key, out item);
    }

    public EntityHandle Create(long entityId, Position initialPosition, ShapeConfig shape)
    {
        EntityHandle handle = inner.Create(entityId, initialPosition, shape);
        if (handle != default)
        {
            lastHandles[entityId] = handle;
        }
        return handle;
    }

    public WriteStatus Remove(EntityHandle handle)
    {
        WriteStatus status = inner.Remove(handle);
        if (status == WriteStatus.Queued)
        {
            foreach (KeyValuePair<long, EntityHandle> pair in lastHandles)
            {
                if (pair.Value == handle)
                {
                    lastRemoved[pair.Key] = handle;
                    break;
                }
            }
        }
        return status;
    }

    public WriteStatus SetPosition(EntityHandle handle, Position position)
    {
        if (fault == "bucket-bypass")
        {
            return WriteStatus.Queued;
        }
        if (fault == "early-notify" && !inCallback)
        {
            long fakeVersion = inner.PublishedVersion + 1;
            ZoneChange[] fake = new[] { new ZoneChange(lastChangedEntity, Zone.Visible, Zone.Hidden) };
            inCallback = true;
            try
            {
                InvokeSubscribers(lastObserver, fakeVersion, fake);
            }
            finally
            {
                inCallback = false;
            }
        }
        if (fault == "reentrant-pollute" && inCallback)
        {
            pollutionEntity = handle;
            pollutionSet = true;
        }
        return inner.SetPosition(handle, position);
    }

    public WriteStatus SetOrientation(EntityHandle handle, Rotation orientation)
    {
        return inner.SetOrientation(handle, orientation);
    }

    public WriteStatus SetShape(EntityHandle handle, ShapeConfig shape)
    {
        return inner.SetShape(handle, shape);
    }

    public WriteStatus SetMotion(EntityHandle handle, MotionPlan plan)
    {
        return inner.SetMotion(handle, plan);
    }

    public WriteStatus InvalidateMotion(EntityHandle handle)
    {
        return inner.InvalidateMotion(handle);
    }

    public bool TryFindById(long entityId, out EntityHandle handle)
    {
        if (fault == "lookup-empty")
        {
            handle = default;
            return false;
        }
        bool found = inner.TryFindById(entityId, out handle);
        if (fault == "lookup-stale" && found && lastRemoved.TryGetValue(entityId, out EntityHandle old) && old != handle)
        {
            handle = old;
            return true;
        }
        return found;
    }

    public ObserverHandle RegisterObserver(ViewSpec view)
    {
        return inner.RegisterObserver(view);
    }

    public WriteStatus UpdateObserver(ObserverHandle observer, ViewSpec view)
    {
        return inner.UpdateObserver(observer, view);
    }

    public WriteStatus RemoveObserver(ObserverHandle observer)
    {
        return inner.RemoveObserver(observer);
    }

    public Zone GetState(ObserverHandle observer, EntityHandle entity)
    {
        Zone zone = inner.GetState(observer, entity);
        if (fault == "old-generation-alias" && zone == Zone.NotFound && entity.Owner == inner.Owner && entity.Slot >= 0)
        {
            return Zone.Visible;
        }
        if (fault == "reentrant-pollute" && inCallback && pollutionSet && entity == pollutionEntity)
        {
            return Zone.Visible;
        }
        return zone;
    }

    public ReadCount GetVisible(ObserverHandle observer, Span<EntityHandle> destination)
    {
        ReadCount count = inner.GetVisible(observer, destination);
        if (fault == "bulk-truncate" && count.Status == ReadStatus.InsufficientCapacity && count.Required > destination.Length)
        {
            return new ReadCount(ReadStatus.Complete, count.Required, destination.Length, count.Version);
        }
        return count;
    }

    public ReadCount GetPreload(ObserverHandle observer, Span<EntityHandle> destination)
    {
        ReadCount count = inner.GetPreload(observer, destination);
        if (fault == "bulk-truncate" && count.Status == ReadStatus.InsufficientCapacity && count.Required > destination.Length)
        {
            return new ReadCount(ReadStatus.Complete, count.Required, destination.Length, count.Version);
        }
        return count;
    }

    public TickStatus Tick(long nowTick)
    {
        if (fault == "reentrant-nested-tick" && inCallback)
        {
            return TickStatus.Published;
        }
        return inner.Tick(nowTick);
    }

    public void AbortPending()
    {
        if (fault == "reentrant-abort-drop" && inCallback)
        {
            return;
        }
        inner.AbortPending();
    }

    public bool TryGetPublishedEntity(EntityHandle handle, out HostEntitySnapshot snapshot)
    {
        return inner.TryGetPublishedEntity(handle, out snapshot);
    }

    public ReadCount ReadPublishedCell(CellKey cell, Span<EntityHandle> destination)
    {
        return inner.ReadPublishedCell(cell, destination);
    }

    public bool TryGetAppointment(EntityHandle handle, out EntityAppointment appointment)
    {
        return inner.TryGetAppointment(handle, out appointment);
    }

    public bool TryGetCertificate(EntityHandle handle, out SafetyCertificate certificate)
    {
        return inner.TryGetCertificate(handle, out certificate);
    }

    public bool TryGetObserverZone(ObserverHandle observer, EntityHandle entity, out Zone zone)
    {
        return inner.TryGetObserverZone(observer, entity, out zone);
    }

    public bool TryGetDynamicRoute(EntityHandle entity, out DynamicRoute route)
    {
        return inner.TryGetDynamicRoute(entity, out route);
    }

    public LayerDecision UpdateLayerCoverage(EntityHandle entity, ReadOnlySpan<BakedCell> coverage)
    {
        if (fault == "callback-layer-immediate" && inCallback)
        {
            return new LayerDecision(inner.LayerRouterVersion + 1, LayerRouteStatus.Applied, DynamicRoute.Large, true, 1, 1, 1, 0);
        }
        return inner.UpdateLayerCoverage(entity, coverage);
    }

    public WriteStatus StageLayerCoverage(EntityHandle entity, ReadOnlySpan<BakedCell> coverage)
    {
        return inner.StageLayerCoverage(entity, coverage);
    }

    public WriteStatus StageSetPosition(EntityHandle entity, Position position)
    {
        return inner.StageSetPosition(entity, position);
    }

    public WriteStatus StageSetMotion(EntityHandle entity, MotionPlan plan)
    {
        return inner.StageSetMotion(entity, plan);
    }

    public WriteStatus StageRemove(EntityHandle entity)
    {
        return inner.StageRemove(entity);
    }

    public WriteStatus StageObserverUpdate(ObserverHandle observer, ViewSpec view)
    {
        return inner.StageObserverUpdate(observer, view);
    }

    public HostBatchCommitResult CommitPending()
    {
        return inner.CommitPending();
    }

    public bool TryBuildPrecisionCoverage(EntityHandle entity, bool coverageProved, out PrecisionCoverage coverage)
    {
        return inner.TryBuildPrecisionCoverage(entity, coverageProved, out coverage);
    }

    public bool TryEvaluatePrecision(
        ObserverHandle observer,
        EntityHandle entity,
        IPrecisionView view,
        bool coverageProved,
        out PrecisionResult result)
    {
        IPrecisionView effective = fault == "precision-layer-mismatch" ? new LayerShiftView(view) : view;
        return inner.TryEvaluatePrecision(observer, entity, effective, coverageProved, out result);
    }

    public void Dispose()
    {
        inner.Changed -= OnInnerBatch;
        inner.Dispose();
    }

    private void OnInnerBatch(ObserverHandle observer, long version, ReadOnlySpan<ZoneChange> changes)
    {
        lastObserver = observer;
        if (changes.Length > 0)
        {
            lastChangedEntity = changes[0].Entity;
        }
        bool wasInCallback = inCallback;
        inCallback = true;
        try
        {
            if (fault == "duplicate-notify")
            {
                InvokeSubscribers(observer, version, changes);
                InvokeSubscribers(observer, version, changes);
                return;
            }
            if (fault == "borrow-tamper")
            {
                ZoneChange[] tampered = changes.Length > 0
                    ? changes.Slice(0, changes.Length - 1).ToArray()
                    : Array.Empty<ZoneChange>();
                InvokeSubscribers(observer, version, tampered);
                return;
            }
            InvokeSubscribers(observer, version, changes);
        }
        finally
        {
            inCallback = wasInCallback;
        }
    }

    private void InvokeSubscribers(ObserverHandle observer, long version, ReadOnlySpan<ZoneChange> changes)
    {
        NetZoneBatch handlers = external;
        if (handlers == null)
        {
            return;
        }
        Delegate[] invocationList = handlers.GetInvocationList();
        for (int i = 0; i < invocationList.Length; i++)
        {
            NetZoneBatch callback = (NetZoneBatch)invocationList[i];
            try
            {
                callback(observer, version, changes);
            }
            catch (Exception exception)
            {
                localFailures.Add(new CallbackFailure(
                    observer,
                    version,
                    exception.GetType().Name + ": " + exception.Message));
            }
        }
    }
}

/// <summary>测试视域：仅当覆盖格层标签等于期望层且格在期望集合内才给 Inside，层标签错配直接 Outside（复现 P2-1 错配排除）。</summary>
internal sealed class LayerSensitiveView : IPrecisionView
{
    private readonly IndexLayer expectedLayer;
    private readonly HashSet<CellKey> matchingCells;
    private readonly bool exactVisible;
    private readonly IPrecisionView innerView;

    public LayerSensitiveView(long version, IndexLayer expectedLayer, HashSet<CellKey> matchingCells, bool exactVisible)
        : this(version, expectedLayer, matchingCells, exactVisible, null)
    {
    }

    private LayerSensitiveView(long version, IndexLayer expectedLayer, HashSet<CellKey> matchingCells, bool exactVisible, IPrecisionView innerView)
    {
        Version = version;
        this.expectedLayer = expectedLayer;
        this.matchingCells = matchingCells;
        this.exactVisible = exactVisible;
        this.innerView = innerView;
    }

    public long Version { get; }

    public RegionCellRelation ClassifyCell(CellKey cell, double cellWidth)
    {
        if (innerView != null)
        {
            cell = ShiftLayer(cell);
        }
        if (cell.Layer != expectedLayer)
        {
            return RegionCellRelation.Outside;
        }
        return matchingCells.Contains(cell) ? RegionCellRelation.Inside : RegionCellRelation.Outside;
    }

    public bool Intersects(BodyGeometry body)
    {
        return innerView != null ? innerView.Intersects(body) : exactVisible;
    }

    public bool Intersects(StaticGeometry geometry)
    {
        return innerView != null ? innerView.Intersects(geometry) : exactVisible;
    }

    private static CellKey ShiftLayer(CellKey cell)
    {
        if (cell.Layer == IndexLayer.Coarse)
        {
            return new CellKey(IndexLayer.Fine, cell.X, cell.Z);
        }
        return cell;
    }
}

/// <summary>测试视域包装：把覆盖格的层标签从 Coarse 偏成 Fine，用于在测试边界注入旧 P2-1 层错配症状。</summary>
internal sealed class LayerShiftView : IPrecisionView
{
    private readonly IPrecisionView inner;

    public LayerShiftView(IPrecisionView inner)
    {
        this.inner = inner;
    }

    public long Version => inner.Version;

    public RegionCellRelation ClassifyCell(CellKey cell, double cellWidth)
    {
        CellKey shifted = cell.Layer == IndexLayer.Coarse ? new CellKey(IndexLayer.Fine, cell.X, cell.Z) : cell;
        return inner.ClassifyCell(shifted, cellWidth);
    }

    public bool Intersects(BodyGeometry body)
    {
        return inner.Intersects(body);
    }

    public bool Intersects(StaticGeometry geometry)
    {
        return inner.Intersects(geometry);
    }
}

/// <summary>测试视域：分类集合与精确结论可控，并统计精确判定调用次数。</summary>
internal sealed class ScriptedPrecisionView : IPrecisionView
{
    private readonly HashSet<CellKey> inside;
    private readonly HashSet<CellKey> outside;
    private readonly bool exactVisible;

    public ScriptedPrecisionView(long version, HashSet<CellKey> inside, HashSet<CellKey> outside, bool exactVisible)
    {
        Version = version;
        this.inside = inside;
        this.outside = outside;
        this.exactVisible = exactVisible;
    }

    public long Version { get; }

    public int ExactCalls { get; private set; }

    public RegionCellRelation ClassifyCell(CellKey cell, double cellWidth)
    {
        if (inside.Contains(cell))
        {
            return RegionCellRelation.Inside;
        }
        if (outside.Contains(cell))
        {
            return RegionCellRelation.Outside;
        }
        return RegionCellRelation.Boundary;
    }

    public bool Intersects(BodyGeometry body)
    {
        ExactCalls++;
        return exactVisible;
    }

    public bool Intersects(StaticGeometry geometry)
    {
        ExactCalls++;
        return exactVisible;
    }
}

/// <summary>测试静态场景包：提供原形与真实烘焙占格，不实现任何动态行为。</summary>
internal sealed class TestStaticPackage : IStaticSceneData
{
    private readonly StaticEntity[] entities;
    private readonly BakedCell[][] cells;
    private readonly Position[][] vertices;
    private readonly int[][] triangles;

    public TestStaticPackage(long sceneId, StaticEntity[] entities, BakedCell[][] cells, Position[][] vertices, int[][] triangles)
    {
        SceneId = sceneId;
        this.entities = entities;
        this.cells = cells;
        this.vertices = vertices;
        this.triangles = triangles;
    }

    public long SceneId { get; }

    public int Count => entities.Length;

    public StaticEntity At(int index)
    {
        return entities[index];
    }

    public ReadOnlySpan<BakedCell> OccupiedCells(int index)
    {
        return cells[index];
    }

    public ReadOnlySpan<Position> OriginalVertices(int index)
    {
        return vertices[index];
    }

    public ReadOnlySpan<int> OriginalTriangles(int index)
    {
        return triangles[index];
    }
}
