using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using WorldSpatial.V1.Contracts;
using WorldSpatial.V1.Precision;
using WorldSpatial.V1.ScratchBuffers;
using WorldSpatial.V1.StaticIndex;
using WorldSpatial.V1.StaticObservers;

[assembly: InternalsVisibleTo("WorldSpatial.A21")]
#if AOI_STATIC_TEST
[assembly: InternalsVisibleTo("WorldSpatial.T04.Static.Author")]
#endif

namespace WorldSpatial.V1.Integration.PublicFacade;

public sealed partial class PublicAoiWorld
{
    private readonly StaticObserverTransaction staticObservers;
    private readonly StaticPrecisionEvaluator staticPrecision;
    private readonly StaticGeometrySource staticGeometry;
    private readonly ScratchBufferPool<StaticZoneChange> staticCallbackPool;
    private readonly List<StaticObserverChangeBatch> preparedStaticBatches = new();
    private readonly List<StaticKey> staticReadScratch = new();
    private StaticZoneBatch staticChanged;
    private Delegate[] staticChangedCallbacks = Array.Empty<Delegate>();
    private long staticCallbackBatchCount;
    private long staticCallbackChangeCount;

    /// <summary>同一公共发布版本的静态净区带差量；借用区间仅在当前订阅者回调中有效。</summary>
    public event StaticZoneBatch StaticChanged
    {
        add
        {
            RejectExternalControl();
            SetStaticHandlers(staticChanged + value);
        }
        remove
        {
            RejectExternalControl();
            SetStaticHandlers(staticChanged - value);
        }
    }

    // Cold subscription changes materialize one immutable invocation snapshot; delivery does not allocate it.
    private void SetStaticHandlers(StaticZoneBatch handlers)
    {
        if (ReferenceEquals(staticChanged, handlers))
        {
            return;
        }

        Delegate[] snapshot = handlers?.GetInvocationList() ?? Array.Empty<Delegate>();
        staticChanged = handlers;
        staticChangedCallbacks = snapshot;
    }

    public bool TryFindStatic(long sceneId, long localId, out StaticKey key) =>
        TryGetStatic(sceneId, localId, out key);

    public Zone GetStaticState(ObserverHandle observer, StaticKey key)
    {
        ThrowIfDisposed();
        if (!host.PublicIsValidObserver(observer) || !staticObservers.Directory.HasObserver(observer)
            || !staticIndex.TryGet(key, out _))
        {
            return Zone.NotFound;
        }

        return staticObservers.ReadStore.TryGetCounts(observer, key, out StaticContributionCounts counts)
            ? counts.State : Zone.Hidden;
    }

    public ReadCount GetStaticVisible(ObserverHandle observer, Span<StaticKey> destination) =>
        CopyStaticKeys(observer, Zone.Visible, destination);

    public ReadCount GetStaticPreload(ObserverHandle observer, Span<StaticKey> destination) =>
        CopyStaticKeys(observer, Zone.Preload, destination);

    private ReadCount CopyStaticKeys(ObserverHandle observer, Zone state, Span<StaticKey> destination)
    {
        ThrowIfDisposed();
        long version = PublishedVersion;
        if (!host.PublicIsValidObserver(observer) || !staticObservers.Directory.HasObserver(observer))
        {
            return new ReadCount(ReadStatus.InvalidObserver, 0, 0, version);
        }

        staticReadScratch.Clear();
        int required = staticObservers.ReadStore.AppendKeys(observer, state, staticReadScratch);
        if (destination.Length < required)
        {
            staticReadScratch.Clear();
            return new ReadCount(ReadStatus.InsufficientCapacity, required, 0, version);
        }
        for (int i = 0; i < required; i++)
        {
#if C2_ATOMIC_TEST
            global::WorldSpatial.V1.Contracts.X07StructureDiagnostics.Count("New.Visit.Local.PublicFacadeStatic.96", 1);
#endif
            destination[i] = staticReadScratch[i];
        }
        staticReadScratch.Clear();
        return new ReadCount(ReadStatus.Complete, required, required, version);
    }

    /// <summary>真实静态A04原形与A16 typed精判；仅当前观察者局部候选进入，不改粗态。</summary>
    internal bool TryEvaluateStaticPrecision(ObserverHandle observer, StaticKey key,
        IPrecisionView view, out PrecisionResult result)
    {
        ThrowIfDisposed();
        result = default;
        if (readingPrecision || GetStaticState(observer, key) is not (Zone.Visible or Zone.Preload))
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
            return staticPrecision.TryEvaluateStatic(observer, key, view, staticGeometry, temporary, out result);
        }
        finally
        {
            externalReadDepth--;
            readingPrecision = false;
        }
    }

    internal int StaticCachedResultCount => staticPrecision.Diagnostics.CachedResultCount;
    internal long StaticPrecisionHitCount => staticPrecision.Diagnostics.CacheHitCount;
    internal long StaticPrecisionMissCount => staticPrecision.Diagnostics.CacheMissCount;
    internal long StaticPrecisionInvalidationCount => staticPrecision.Diagnostics.CacheInvalidationCount;
    internal long StaticCallbackBatchCount => staticCallbackBatchCount;
    internal long StaticCallbackChangeCount => staticCallbackChangeCount;

    // The dynamic host invokes this in its existing sealed commit, after all external view preparation
    // and before the one final identity installation. No external call is made here.
    private StaticCommitStatus BeginStaticDomain()
    {
        StaticCommitStatus status = staticIndex.BeginStagedCommit();
        if (status == StaticCommitStatus.Rejected)
        {
            return status;
        }
        if (!staticObservers.Install(staticIndex))
        {
            return StaticCommitStatus.Rejected;
        }

        staticPrecision.BeginCacheCommit(staticIndex.PreparedMembershipChanges, staticObservers.RetiredObservers);
        staticObservers.CollectNetChanges(staticIndex, preparedStaticBatches);
        return status;
    }

    private void CompleteStaticDomain()
    {
        staticPrecision.CompleteCacheCommit();
        staticObservers.Complete();
        staticIndex.CompleteStagedCommit();
    }

    private void RollbackStaticDomain()
    {
        try
        {
            staticPrecision.RollbackCacheCommit();
        }
        finally
        {
            try
            {
                staticObservers.Rollback();
            }
            finally
            {
                staticIndex.RollbackStagedCommit();
                preparedStaticBatches.Clear();
            }
        }
    }

    private void DispatchStaticBatches(long version)
    {
        foreach (StaticObserverChangeBatch batch in preparedStaticBatches)
        {
#if C2_ATOMIC_TEST
            global::WorldSpatial.V1.Contracts.X07StructureDiagnostics.Count("New.Visit.Observer.PublicFacadeStatic.186", 1);
#endif
            Delegate[] callbacks = staticChangedCallbacks;
            if (callbacks.Length == 0 || batch.Changes.Length == 0)
            {
                continue;
            }

            ScratchBufferLease<StaticZoneChange> lease = staticCallbackPool.Rent();
            try
            {
                lease.Append(batch.Changes);
#if C2_STATIC_TEST && C2_ATOMIC_TEST
                global::WorldSpatial.V1.Contracts.X07StructureDiagnostics.Count("L02.Copy.StaticNotificationElements", batch.Changes.Length);
#endif
                lease.Seal();
                ReadOnlySpan<StaticZoneChange> span = lease.Items;
                staticCallbackBatchCount++;
                staticCallbackChangeCount += batch.Changes.Length;
                foreach (Delegate callback in callbacks)
                {
#if C2_ATOMIC_TEST
                    global::WorldSpatial.V1.Contracts.X07StructureDiagnostics.Count("New.Visit.Local.PublicFacadeStatic.202", 1);
#endif
                    try
                    {
                        ((StaticZoneBatch)callback)(batch.Observer, version, span);
                    }
                    catch (Exception exception)
                    {
                        callbackFailures.Add(new CallbackFailure(batch.Observer, version,
                            exception.GetType().Name + ": " + exception.Message));
                    }
                }
            }
            finally
            {
                lease.Release();
            }
        }
    }
}
