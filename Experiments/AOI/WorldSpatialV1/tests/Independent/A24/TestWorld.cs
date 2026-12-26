using System;
using System.Collections.Generic;
using WorldSpatial.V1.Contracts;
using WorldSpatial.V1.Deadline;
using WorldSpatial.V1.Deadline.EntityDue;
using WorldSpatial.V1.Integration.Deadline;
using WorldSpatial.V1.Integration.PublicFacade;
using WorldSpatial.V1.Membership.LayerRouter;
using WorldSpatial.V1.Ports;
using WorldSpatial.V1.Prediction.Safety;
using WorldSpatial.V1.Precision;

namespace Independent.A24;

/// <summary>独立测试侧真实公共宿主包装：只转发 PublicAoiWorld 公开契约，记录 Changed 净批次，不改产品与桶。</summary>
internal sealed class TestWorld : IDisposable
{
    /// <summary>故障注入时对外返回的明显非法枚举哨兵，不是有效后端编号。</summary>
    internal const int InvalidFallbackProviderKind = -1;

    /// <summary>故障注入时对外返回的明显非法 ID 哨兵，不构造或别名为任何真实后端。</summary>
    internal const string InvalidFallbackProviderId = "invalid-test-provider-id";

    private readonly PublicAoiWorld world;

    public TestWorld(WorldSession owner, DeadlineProviderKind provider, DeadlineHostOptions options)
    {
        world = new PublicAoiWorld(owner, provider, options);
        world.Changed += OnChanged;
    }

    public List<PublishedObserverBatch> PublishedBatches { get; } = new();

    public WorldSession Owner => world.Owner;

    public long PublishedVersion => world.PublishedVersion;

    public long NowTick => world.NowTick;

    public int ObserverCount => world.ObserverCount;

    public long ProcessedDueCount => world.ProcessedDueCount;

    public long BodyBuildCount => world.BodyBuildCount;

    public long BoundaryPredictionCount => world.BoundaryPredictionCount;

    public long PoseOnlySampleCount => world.PoseOnlySampleCount;

    public long IssuedCertificateCount => world.IssuedCertificateCount;

    public long RecheckCount => world.RecheckCount;

    public long RebuildCount => world.RebuildCount;

    public long ExpansionCount => world.ExpansionCount;

    public long TruncationCount => world.TruncationCount;

    public long RejectedDue => world.RejectedDue;

    public long RegistrationScalarCount => world.RegistrationScalarCount;

    public long PrecisionEvaluationCount => world.PrecisionEvaluationCount;

    public long PrecisionBodyBuildCount => world.PrecisionBodyBuildCount;

    public long PrecisionBodyDirtyWriteCount => world.PrecisionBodyDirtyWriteCount;

    public long LayerRouterVersion => world.LayerRouterVersion;

    public long LayerCoverageApplyCount => world.LayerCoverageApplyCount;

    public long LargeObserverDiffCount => world.LargeObserverDiffCount;

    public int PendingOperationCount => world.PendingStagedCount;

    // 负控只篡改观察到的后端标识，不创建或切换调度器。
    public DeadlineProviderKind ProviderKind => FaultState.Has("silent-fallback") && world.ProviderKind == DeadlineProviderKind.FishMMO
        ? (DeadlineProviderKind)InvalidFallbackProviderKind
        : world.ProviderKind;

    public string ProviderId => FaultState.Has("silent-fallback") && world.ProviderKind == DeadlineProviderKind.FishMMO
        ? InvalidFallbackProviderId
        : world.ProviderId;

    public PublicFacadeDiagnostics Diagnostics => world.Diagnostics;

    public long CallbackBatchCount => world.Diagnostics.CallbackBatchCount;

    public int ActiveCallbackLeaseCount => world.Diagnostics.ActiveCallbackLeaseCount;

    public int QueuedWriteCount => world.Diagnostics.QueuedWriteCount;

    public long SubscriptionCellReads => world.Diagnostics.SubscriptionCellReads;

    public int ObserverSyncFailures => (int)world.ObserverSyncFailures;

    public long PublishFailures => world.PublishFailures;

    public void ClearPublishedBatches()
    {
        PublishedBatches.Clear();
    }

    public EntityHandle Add(long entityId, Position initialPosition, ShapeConfig shape)
    {
        return world.Create(entityId, initialPosition, shape);
    }

    public WriteStatus Remove(EntityHandle handle)
    {
        return world.Remove(handle);
    }

    public WriteStatus SetPosition(EntityHandle handle, Position position)
    {
        return world.SetPosition(handle, position);
    }

    public WriteStatus SetMotion(EntityHandle handle, MotionPlan plan)
    {
        return world.SetMotion(handle, plan);
    }

    public WriteStatus SetOrientation(EntityHandle handle, Rotation orientation)
    {
        return world.SetOrientation(handle, orientation);
    }

    public WriteStatus SetShape(EntityHandle handle, ShapeConfig shape)
    {
        return world.SetShape(handle, shape);
    }

    public WriteStatus InvalidateMotion(EntityHandle handle)
    {
        return world.InvalidateMotion(handle);
    }

    public bool TryFindById(long entityId, out EntityHandle handle)
    {
        return world.TryFindById(entityId, out handle);
    }

    public ObserverHandle RegisterObserver(ViewSpec view)
    {
        return world.RegisterObserver(view);
    }

    public WriteStatus UpdateObserver(ObserverHandle observer, ViewSpec view)
    {
        return world.UpdateObserver(observer, view);
    }

    public WriteStatus RemoveObserver(ObserverHandle observer)
    {
        return world.RemoveObserver(observer);
    }

    public HostTickResult Tick(long nowTick)
    {
        long oldTick = world.NowTick;
        long dueBefore = world.ProcessedDueCount;
        TickStatus status = world.Tick(nowTick);
        HostTickStatus mapped = status switch
        {
            TickStatus.Published => HostTickStatus.Advanced,
            TickStatus.Backwards => HostTickStatus.Backwards,
            TickStatus.Reentrant => HostTickStatus.Unchanged,
            _ => world.NowTick > oldTick ? HostTickStatus.Advanced : HostTickStatus.Unchanged
        };
        return new HostTickResult(mapped, (int)(world.ProcessedDueCount - dueBefore), 0, world.PublishedVersion);
    }

    public void AbortPending()
    {
        world.AbortPending();
    }

    public bool TryGetPublishedEntity(EntityHandle handle, out HostEntitySnapshot snapshot)
    {
        return world.TryGetPublishedEntity(handle, out snapshot);
    }

    public ReadCount ReadPublishedCell(CellKey cell, Span<EntityHandle> destination)
    {
        return world.ReadPublishedCell(cell, destination);
    }

    public bool TryGetAppointment(EntityHandle handle, out EntityAppointment appointment)
    {
        return world.TryGetAppointment(handle, out appointment);
    }

    public bool TryGetCertificate(EntityHandle handle, out SafetyCertificate certificate)
    {
        return world.TryGetCertificate(handle, out certificate);
    }

    public bool TryGetObserverZone(ObserverHandle observer, EntityHandle entity, out Zone zone)
    {
        return world.TryGetObserverZone(observer, entity, out zone);
    }

    public bool TryGetDynamicRoute(EntityHandle entity, out DynamicRoute route)
    {
        return world.TryGetDynamicRoute(entity, out route);
    }

    public WriteStatus StageLayerCoverage(EntityHandle entity, ReadOnlySpan<BakedCell> coverage)
    {
        return world.StageLayerCoverage(entity, coverage);
    }

    public WriteStatus StageSetPosition(EntityHandle entity, Position position)
    {
        return world.StageSetPosition(entity, position);
    }

    public WriteStatus StageSetMotion(EntityHandle entity, MotionPlan plan)
    {
        return world.StageSetMotion(entity, plan);
    }

    public WriteStatus StageRemove(EntityHandle entity)
    {
        return world.StageRemove(entity);
    }

    public WriteStatus StageObserverUpdate(ObserverHandle observer, ViewSpec view)
    {
        return world.StageObserverUpdate(observer, view);
    }

    public HostBatchCommitResult CommitPending()
    {
        return world.CommitPending();
    }

    public LayerDecision UpdateLayerCoverage(EntityHandle entity, ReadOnlySpan<BakedCell> coverage)
    {
        return world.UpdateLayerCoverage(entity, coverage);
    }

    public bool TryGetPrecisionCoverage(EntityHandle entity, bool coverageProved, out PrecisionCoverage coverage)
    {
        return world.TryBuildPrecisionCoverage(entity, coverageProved, out coverage);
    }

    public bool TryEvaluatePrecision(ObserverHandle observer, EntityHandle entity, IPrecisionView view, bool coverageProved, out PrecisionResult result)
    {
        return world.TryEvaluatePrecision(observer, entity, view, coverageProved, out result);
    }

    public void Dispose()
    {
        world.Changed -= OnChanged;
        world.Dispose();
    }

    private void OnChanged(ObserverHandle observer, long version, ReadOnlySpan<ZoneChange> changes)
    {
        ZoneChange[] copy = changes.ToArray();
        if (FaultState.Has("borrow-tamper") && copy.Length > 1)
        {
            Array.Resize(ref copy, copy.Length - 1);
        }
        if (FaultState.Has("duplicate-notify"))
        {
            PublishedBatches.Add(new PublishedObserverBatch(observer, version, copy));
        }
        PublishedBatches.Add(new PublishedObserverBatch(observer, version, copy));
    }
}
