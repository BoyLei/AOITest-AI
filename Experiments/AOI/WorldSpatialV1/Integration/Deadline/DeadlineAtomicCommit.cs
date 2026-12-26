using System;
using System.Collections.Generic;
using System.Runtime.ExceptionServices;
using WorldSpatial.V1.Contracts;
using WorldSpatial.V1.MovementInput;

namespace WorldSpatial.V1.Integration.Deadline;

/// <summary>宿主唯一封闭提交范围：以各真实模块自己的局部撤销账协调同一批，宿主仅记录实际触及的本地映射和计数。</summary>
public sealed partial class DeadlineAoiHost
{
    [Flags]
    private enum AtomicDomain
    {
        None = 0,
        MovementMode = 1,
        MovementSnapshot = 2,
        Rows = 4,
        Geometry = 8,
        Spatial = 16,
        Route = 32,
        Safety = 64,
        Due = 128,
        Publication = 256,
        Subscriptions = 512,
        Dispatcher = 1024,
        Reducer = 2048,
        Precision = 4096
    }

    private AtomicDomain atomicDomains;
    private bool atomicHostActive;
    private readonly Dictionary<EntityHandle, bool> liveBefore = new();
    private readonly Dictionary<EntityHandle, LayerCoverageState> layerBefore = new();
    private readonly List<PublishedObserverBatch> preparedBatches = new();
    private (long Due, long Appointment, long Sync, long Publish, long Layer, long Large) hostCountersBefore;

    private void BeginHostCommitScope()
    {
        if (atomicHostActive || atomicDomains != AtomicDomain.None)
        {
            throw new InvalidOperationException("Host commit scope is already active.");
        }
        atomicHostActive = true;
        hostCountersBefore = (processedDueCount, AppointmentFailures, observerSyncFailures, PublishFailures, layerCoverageApplies, largeObserverDiffs);
        movement.BeginTransaction();
        atomicDomains |= AtomicDomain.MovementMode;
        movement.BeginSnapshotTransaction();
        atomicDomains |= AtomicDomain.MovementSnapshot;
        denseRows.BeginRowTransaction();
        atomicDomains |= AtomicDomain.Rows;
        geometry.BeginGeometryTransaction();
        atomicDomains |= AtomicDomain.Geometry;
        backend.BeginSpatialTransaction();
        atomicDomains |= AtomicDomain.Spatial;
        layerRouter.BeginRouteTransaction();
        atomicDomains |= AtomicDomain.Route;
        safety.BeginCertificateTransaction();
        atomicDomains |= AtomicDomain.Safety;
        dueBook.BeginTransaction();
        atomicDomains |= AtomicDomain.Due;
        publication.BeginCommitScope();
        atomicDomains |= AtomicDomain.Publication;
        subscriptions.BeginCommitScope();
        atomicDomains |= AtomicDomain.Subscriptions;
        dispatcher.BeginCommitScope();
        atomicDomains |= AtomicDomain.Dispatcher;
        reducer.BeginCommitScope();
        atomicDomains |= AtomicDomain.Reducer;
        precision.BeginPrecisionTransaction();
        atomicDomains |= AtomicDomain.Precision;
    }

    /// <summary>候选中使用本批最终工作快照；正常直接调用仍保持原已提交读语义。</summary>
    private bool TryGetMaintenanceEntity(EntityHandle entity, out EntitySnapshot snapshot)
    {
        return atomicHostActive ? movement.TryGetLatest(entity, out snapshot) : movement.TryGetPublished(entity, out snapshot);
    }

    private void AddLiveEntity(EntityHandle entity)
    {
        if (atomicHostActive && !ClosedWrite && !liveBefore.ContainsKey(entity))
        {
            liveBefore.Add(entity, liveEntities.Contains(entity));
#if C2_ATOMIC_TEST
            global::WorldSpatial.V1.Contracts.X07StructureDiagnostics.Count("New.Journal.HostLive", 1);
#endif
        }
        liveEntities.Add(entity);
    }

    private void RemoveLiveEntity(EntityHandle entity)
    {
        if (atomicHostActive && !ClosedWrite && !liveBefore.ContainsKey(entity))
        {
            liveBefore.Add(entity, liveEntities.Contains(entity));
#if C2_ATOMIC_TEST
            global::WorldSpatial.V1.Contracts.X07StructureDiagnostics.Count("New.Journal.HostLive", 1);
#endif
        }
        liveEntities.Remove(entity);
    }

    private void RememberLayerState(EntityHandle entity)
    {
        if (atomicHostActive && !ClosedWrite && !layerBefore.ContainsKey(entity))
        {
            layerStates.TryGetValue(entity, out LayerCoverageState previous);
            layerBefore.Add(entity, previous);
#if C2_ATOMIC_TEST
            global::WorldSpatial.V1.Contracts.X07StructureDiagnostics.Count("New.Journal.HostLayer", 1);
#endif
        }
    }

    private void SetLayerState(EntityHandle entity, LayerCoverageState state)
    {
        RememberLayerState(entity);
        layerStates[entity] = state;
    }

    private void RemoveLayerState(EntityHandle entity)
    {
        if (layerStates.ContainsKey(entity))
        {
            RememberLayerState(entity);
            layerStates.Remove(entity);
        }
    }

    private void AddPreparedBatch(PublishedObserverBatch batch)
    {
        if (atomicHostActive && !ClosedWrite)
        {
            preparedBatches.Add(batch);
#if C2_ATOMIC_TEST
            global::WorldSpatial.V1.Contracts.X07StructureDiagnostics.Count("New.Journal.PreparedNotice", 1);
#endif
        }
        else
        {
            publishedBatches.Add(batch);
        }
    }

    /// <summary>所有候选验证、空间写、观察者归约完成后，预留通知尾，再安装快照及身份；身份表自身安装失败会回旧值。</summary>
    private void InstallHostIdentity()
    {
        publishedBatches.EnsureCapacity(checked(publishedBatches.Count + preparedBatches.Count));
        movement.InstallSnapshotTransaction();
        movement.Handles.Commit();
    }

    /// <summary>在身份安装成功的唯一提交点后释放所有无外部回调的局部撤销账，再固化通知尾。</summary>
    private void CompleteHostCommitScope()
    {
        movement.CompleteSnapshotTransaction();
        movement.EndTransaction();
        denseRows.CompleteRowTransaction();
        dueBook.CompleteTransaction();
        safety.CompleteCertificateTransaction();
        backend.CompleteSpatialTransaction();
        layerRouter.CompleteRouteTransaction();
        geometry.CompleteGeometryTransaction();
        precision.CompletePrecisionTransaction();
        reducer.CompleteCommitScope();
        publishedBatches.AddRange(preparedBatches);
#if C2_ATOMIC_TEST
        global::WorldSpatial.V1.Contracts.X07StructureDiagnostics.Count("New.Copy.NoticeReference", preparedBatches.Count);
#endif
        ClearHostCommitLedger();
        atomicHostActive = false;
        // 三个原生内部通知出口均已安装完成。即使其某个订阅者异常，也必须释放其余出口，不得回滚已提交的世界。
        try
        {
            publication.CompleteCommitScope();
        }
        catch (Exception)
        {
            observerSyncFailures++;
        }
        try
        {
            subscriptions.CompleteCommitScope();
        }
        catch (Exception)
        {
            observerSyncFailures++;
        }
        try
        {
            dispatcher.CompleteCommitScope();
        }
        catch (Exception)
        {
            observerSyncFailures++;
        }
        atomicDomains = AtomicDomain.None;
    }

    private void RollbackDomain(AtomicDomain domain, Action rollback, ref Exception firstError)
    {
        if ((atomicDomains & domain) == 0)
        {
            return;
        }
        try
        {
            rollback();
        }
        catch (Exception error)
        {
            firstError ??= error;
        }
        atomicDomains &= ~domain;
    }

    /// <summary>失败只恢复已打开的真实域、首写宿主映射和原计数；物理资源不可恢复时仍尝试所有其他撤销，最后实报异常。</summary>
    private void RollbackHostCommitScope()
    {
        if (!atomicHostActive)
        {
            return;
        }
        Exception firstError = null;
        RollbackDomain(AtomicDomain.Precision, precision.RollbackPrecisionTransaction, ref firstError);
        RollbackDomain(AtomicDomain.Reducer, reducer.RollbackCommitScope, ref firstError);
        RollbackDomain(AtomicDomain.Dispatcher, dispatcher.RollbackCommitScope, ref firstError);
        RollbackDomain(AtomicDomain.Subscriptions, subscriptions.RollbackCommitScope, ref firstError);
        RollbackDomain(AtomicDomain.Publication, publication.RollbackCommitScope, ref firstError);
        RollbackDomain(AtomicDomain.Due, dueBook.RollbackTransaction, ref firstError);
        RollbackDomain(AtomicDomain.Safety, safety.RollbackCertificateTransaction, ref firstError);
        RollbackDomain(AtomicDomain.Route, layerRouter.RollbackRouteTransaction, ref firstError);
        RollbackDomain(AtomicDomain.Spatial, backend.RollbackSpatialTransaction, ref firstError);
        RollbackDomain(AtomicDomain.Geometry, geometry.RollbackGeometryTransaction, ref firstError);
        RollbackDomain(AtomicDomain.Rows, denseRows.RollbackRowTransaction, ref firstError);
        RollbackDomain(AtomicDomain.MovementSnapshot, movement.RollbackSnapshotTransaction, ref firstError);
        RollbackDomain(AtomicDomain.MovementMode, movement.EndTransaction, ref firstError);
        movement.Handles.AbortPending();
        // 先去新增再恢复旧键，沿用本批已分配容量；不扫描、替换整个正式表。
        foreach (KeyValuePair<EntityHandle, LayerCoverageState> entry in layerBefore)
        {
#if C2_ATOMIC_TEST
            global::WorldSpatial.V1.Contracts.X07StructureDiagnostics.Count("New.Visit.Entity.DeadlineAtomicCommit.226", 1);
#endif
            if (entry.Value == null)
            {
                layerStates.Remove(entry.Key);
            }
        }
        foreach (KeyValuePair<EntityHandle, LayerCoverageState> entry in layerBefore)
        {
#if C2_ATOMIC_TEST
            global::WorldSpatial.V1.Contracts.X07StructureDiagnostics.Count("New.Visit.Entity.DeadlineAtomicCommit.233", 1);
#endif
            if (entry.Value != null)
            {
                layerStates[entry.Key] = entry.Value;
            }
        }
        foreach (KeyValuePair<EntityHandle, bool> entry in liveBefore)
        {
#if C2_ATOMIC_TEST
            global::WorldSpatial.V1.Contracts.X07StructureDiagnostics.Count("New.Visit.Entity.DeadlineAtomicCommit.240", 1);
#endif
            if (!entry.Value)
            {
                liveEntities.Remove(entry.Key);
            }
        }
        foreach (KeyValuePair<EntityHandle, bool> entry in liveBefore)
        {
#if C2_ATOMIC_TEST
            global::WorldSpatial.V1.Contracts.X07StructureDiagnostics.Count("New.Visit.Entity.DeadlineAtomicCommit.247", 1);
#endif
            if (entry.Value)
            {
                liveEntities.Add(entry.Key);
            }
        }
        (processedDueCount, AppointmentFailures, observerSyncFailures, PublishFailures, layerCoverageApplies, largeObserverDiffs) = hostCountersBefore;
        ClearHostCommitLedger();
        atomicHostActive = false;
        if (firstError != null)
        {
            ExceptionDispatchInfo.Capture(firstError).Throw();
        }
    }

    private void ClearHostCommitLedger()
    {
        liveBefore.Clear();
        layerBefore.Clear();
        preparedBatches.Clear();
    }
}
