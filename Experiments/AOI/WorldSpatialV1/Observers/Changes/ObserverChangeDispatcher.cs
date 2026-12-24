using System;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using System.Runtime.CompilerServices;
using System.Runtime.ExceptionServices;
using WorldSpatial.V1.Contracts;
using WorldSpatial.V1.ObserverSubscriptions;
using WorldSpatial.V1.Ports;

[assembly: InternalsVisibleTo("WorldSpatial.A23")]
[assembly: InternalsVisibleTo("WorldSpatial.A24")]

namespace WorldSpatial.V1.ObserverChanges;

/// <summary>单世界单写者的订阅格净成员分发器；按发布版本向相关观察者输出本地成员流，不修改订阅登记或其他观察者。</summary>
public sealed class ObserverChangeDispatcher
{
    private readonly WorldSession owner;
    private readonly ICellSnapshotSource snapshotSource;
    private readonly Dictionary<ObserverHandle, ObserverState> observers = new();
    private readonly List<EntityHandle> readBuffer = new();
    private readonly Dictionary<ObserverHandle, ObserverUndo> undoObservers = new();
    private readonly Dictionary<MemberUndoKey, bool> undoMembers = new();
    private readonly List<PendingFlow> pendingFlows = new();
    private bool notifying;
    private bool readingSnapshot;
    private bool scopeActive;
    private long oldPublishedVersion;
    private long oldSnapshotCellReads;
    private long oldLocalRebuilds;
    private long oldBatchCount;

    /// <summary>绑定世界会话与只读成员快照源；发布版本从 initialPublishedVersion 起单调递增。</summary>
    public ObserverChangeDispatcher(WorldSession owner, ICellSnapshotSource snapshotSource, long initialPublishedVersion = 0)
    {
        if (owner.WorldId <= 0 || owner.SessionId <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(owner));
        }
        if (snapshotSource is null)
        {
            throw new ArgumentNullException(nameof(snapshotSource));
        }
        if (initialPublishedVersion < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(initialPublishedVersion));
        }
        this.owner = owner;
        this.snapshotSource = snapshotSource;
        LastPublishedVersion = initialPublishedVersion;
    }

    public WorldSession Owner => owner;
    public long LastPublishedVersion { get; private set; }
    public int ObserverCount => observers.Count;
    /// <summary>向快照源读取单格的累计次数，用于证明连续差量不重扫。</summary>
    public long SnapshotCellReads { get; private set; }
    /// <summary>已提交的观察者局部全量重建累计次数。</summary>
    public long LocalRebuilds { get; private set; }
    /// <summary>已发出的非空本地成员流批次累计次数。</summary>
    public long BatchCount { get; private set; }

    public event ObserverMemberFlowHandler? MemberFlow;

    /// <summary>仅宿主的同步内部成员流：在正式发布之前更新真实归约器，内部故障向联合事务传播。</summary>
    internal event ObserverMemberFlowHandler? PreparedMemberFlow;

    /// <summary>开启联合事务局部首写账；不复制已发布观察者列表或格成员。</summary>
    internal void BeginCommitScope()
    {
        if (scopeActive || notifying || readingSnapshot)
        {
            throw new InvalidOperationException("观察者分发事务当前不可开始。");
        }
        oldPublishedVersion = LastPublishedVersion;
        oldSnapshotCellReads = SnapshotCellReads;
        oldLocalRebuilds = LocalRebuilds;
        oldBatchCount = BatchCount;
        scopeActive = true;
    }

    /// <summary>联合成功后释放旧态日志，再发送已准备的公开成员流；调用者须在所有域固化后执行，通知失败不撤回已提交状态。</summary>
    internal void CompleteCommitScope()
    {
        if (!scopeActive || notifying || readingSnapshot)
        {
            throw new InvalidOperationException("观察者分发事务当前不可完成。");
        }
        CloseScope();
        if (pendingFlows.Count == 0)
        {
            return;
        }
        Exception? firstError = null;
        notifying = true;
        try
        {
            foreach (PendingFlow flow in pendingFlows)
            {
                ObserverMemberFlowHandler? subscribers = MemberFlow;
                if (subscribers == null)
                {
                    continue;
                }
                foreach (Delegate subscriber in subscribers.GetInvocationList())
                {
                    try
                    {
                        ((ObserverMemberFlowHandler)subscriber)(flow.Observer, flow.Version, flow.Kind, flow.Changes);
                    }
                    catch (Exception error)
                    {
                        firstError ??= error;
                    }
                }
            }
        }
        finally
        {
            pendingFlows.Clear();
            notifying = false;
        }
        if (firstError != null)
        {
            ExceptionDispatchInfo.Capture(firstError).Throw();
        }
    }

    /// <summary>联合失败恢复原观察者记录引用/版本、实际改写的成员和累计计数，未正式发送的流直接丢弃。</summary>
    internal void RollbackCommitScope()
    {
        if (!scopeActive)
        {
            return;
        }
        if (notifying || readingSnapshot)
        {
            throw new InvalidOperationException("观察者分发正在执行，不能重入撤销。");
        }

        // 删除原来不存在的成员，再补回原成员，避免撤回阶段不必要的容器扩容。
        foreach (KeyValuePair<MemberUndoKey, bool> member in undoMembers)
        {
            if (!member.Value)
            {
                undoObservers[member.Key.Observer].State!.CellMembers[member.Key.Cell].Remove(member.Key.Entity);
            }
        }
        foreach (KeyValuePair<MemberUndoKey, bool> member in undoMembers)
        {
            if (member.Value)
            {
                undoObservers[member.Key.Observer].State!.CellMembers[member.Key.Cell].Add(member.Key.Entity);
            }
        }
        foreach (KeyValuePair<ObserverHandle, ObserverUndo> previous in undoObservers)
        {
            if (previous.Value.State == null)
            {
                observers.Remove(previous.Key);
            }
        }
        foreach (KeyValuePair<ObserverHandle, ObserverUndo> previous in undoObservers)
        {
            ObserverState? state = previous.Value.State;
            if (state != null)
            {
                state.Version = previous.Value.Version;
                observers[previous.Key] = state;
            }
        }
        LastPublishedVersion = oldPublishedVersion;
        SnapshotCellReads = oldSnapshotCellReads;
        LocalRebuilds = oldLocalRebuilds;
        BatchCount = oldBatchCount;
        pendingFlows.Clear();
        CloseScope();
    }

    private void CloseScope()
    {
        undoMembers.Clear();
        undoObservers.Clear();
        scopeActive = false;
    }

    private void RememberObserver(ObserverHandle observer)
    {
        if (!undoObservers.ContainsKey(observer))
        {
            observers.TryGetValue(observer, out ObserverState? previous);
            undoObservers.Add(observer, new ObserverUndo(previous));
        }
    }

    private void RememberMember(ObserverPlan plan, ObserverMemberChange change, HashSet<EntityHandle> members)
    {
        if (ReferenceEquals(undoObservers[plan.Handle].State, plan.State))
        {
            MemberUndoKey key = new MemberUndoKey(plan.Handle, change.Cell, change.Entity);
            undoMembers.TryAdd(key, members.Contains(change.Entity));
        }
    }

    private long ReadSourceVersion()
    {
        readingSnapshot = true;
        try
        {
            return snapshotSource.Version;
        }
        finally
        {
            readingSnapshot = false;
        }
    }

    /// <summary>首订：读取指定一致版本的本观察者格快照建立本地成员基线并发一条 Snapshot 流；同版重复注册幂等。</summary>
    public MemberDispatchStatus RegisterObserver(ObserverHandle observer, long version, SubscriptionCellSet cells)
    {
        if (notifying || readingSnapshot)
        {
            return MemberDispatchStatus.Reentrant;
        }
        if (cells is null || version < 0)
        {
            return MemberDispatchStatus.InvalidInput;
        }
        if (!IsOwnedObserverHandle(observer))
        {
            return MemberDispatchStatus.InvalidObserver;
        }
        if (observers.TryGetValue(observer, out ObserverState? existing))
        {
            return existing.Version == version && SameCells(existing, cells)
                ? MemberDispatchStatus.Unchanged
                : MemberDispatchStatus.Conflict;
        }
        if (ReadSourceVersion() != version || version < LastPublishedVersion)
        {
            return MemberDispatchStatus.VersionMismatch;
        }
        MemberDispatchStatus readStatus = ReadSnapshotCells(SubscribedCells(cells), version, out Dictionary<CellKey, HashSet<EntityHandle>>? map);
        if (readStatus != MemberDispatchStatus.Applied)
        {
            return readStatus;
        }
        ObserverState state = BuildState(cells, map!, version);
        ObserverMemberChange[] changes = BuildInitialChanges(state);
        if (scopeActive)
        {
            RememberObserver(observer);
        }
        observers.Add(observer, state);
        Notify(observer, version, MemberFlowKind.Snapshot, changes);
        return MemberDispatchStatus.Applied;
    }

    /// <summary>订阅格差：只更新本观察者受影响格的本地关系；连续连续差量发一条 Delta，落后版本用快照局部重建；同版重复为空返回 Unchanged。</summary>
    public MemberDispatchStatus UpdateSubscription(ObserverHandle observer, long version, SubscriptionCellSet nextCells, SubscriptionDiff? diff = null)
    {
        if (notifying || readingSnapshot)
        {
            return MemberDispatchStatus.Reentrant;
        }
        if (nextCells is null || version < 0)
        {
            return MemberDispatchStatus.InvalidInput;
        }
        if (!IsOwnedObserverHandle(observer))
        {
            return MemberDispatchStatus.InvalidObserver;
        }
        if (!observers.TryGetValue(observer, out ObserverState? old))
        {
            return MemberDispatchStatus.InvalidObserver;
        }
        Dictionary<CellKey, SubscriptionCellChange> transitions = ComputeTransitions(old, nextCells);
        if (!DiffMatches(transitions, diff))
        {
            return MemberDispatchStatus.InvalidInput;
        }
        if (version < old.Version)
        {
            return MemberDispatchStatus.VersionMismatch;
        }
        if (version == old.Version)
        {
            if (transitions.Count == 0)
            {
                return MemberDispatchStatus.Unchanged;
            }
            List<CellKey> entering = CollectEnteringCells(transitions);
            Dictionary<CellKey, HashSet<EntityHandle>>? snapshotMap = null;
            if (entering.Count > 0)
            {
                if (ReadSourceVersion() != version)
                {
                    return MemberDispatchStatus.VersionMismatch;
                }
                MemberDispatchStatus readStatus = ReadSnapshotCells(entering, version, out snapshotMap);
                if (readStatus != MemberDispatchStatus.Applied)
                {
                    return readStatus;
                }
            }
            ObserverState next = BuildTransitionedState(old, nextCells, snapshotMap, version);
            ObserverMemberChange[] changes = BuildNetChanges(old, next);
            if (scopeActive)
            {
                RememberObserver(observer);
            }
            observers[observer] = next;
            Notify(observer, version, MemberFlowKind.Delta, changes);
            return MemberDispatchStatus.Applied;
        }
        long snapshotVersion = ReadSourceVersion();
        if (snapshotVersion < version)
        {
            return MemberDispatchStatus.SnapshotStale;
        }
        MemberDispatchStatus rebuildReadStatus = ReadSnapshotCells(SubscribedCells(nextCells), snapshotVersion, out Dictionary<CellKey, HashSet<EntityHandle>>? fresh);
        if (rebuildReadStatus != MemberDispatchStatus.Applied)
        {
            return rebuildReadStatus;
        }
        ObserverState rebuilt = BuildState(nextCells, fresh!, snapshotVersion);
        ObserverMemberChange[] rebuiltChanges = BuildNetChanges(old, rebuilt);
        if (scopeActive)
        {
            RememberObserver(observer);
        }
        observers[observer] = rebuilt;
        LocalRebuilds++;
        Notify(observer, snapshotVersion, MemberFlowKind.Rebuild, rebuiltChanges);
        return MemberDispatchStatus.Applied;
    }

    /// <summary>发布一个完整版本：只向订阅受影响格的观察者输出净本地成员流；落后观察者按一致快照局部重建；同版或旧版重放幂等。</summary>
    public MemberDispatchStatus PublishVersion(long version, ReadOnlySpan<CellMemberDelta> deltas)
    {
        return ApplyVersion(version, deltas, ReadOnlySpan<ObserverSubscriptionUpdate>.Empty);
    }

    /// <summary>同批合并发布净成员增删与订阅变化：仅出每观察者一条净局部成员流，连续未知格差只读进入格，不重扫未变格，不做区带归约。</summary>
    public MemberDispatchStatus ApplyVersion(long version, ReadOnlySpan<CellMemberDelta> deltas, ReadOnlySpan<ObserverSubscriptionUpdate> subscriptionUpdates)
    {
        if (notifying || readingSnapshot)
        {
            return MemberDispatchStatus.Reentrant;
        }
        if (version < 0)
        {
            return MemberDispatchStatus.InvalidInput;
        }
        if (version <= LastPublishedVersion)
        {
            return MemberDispatchStatus.Unchanged;
        }
        if (!TryNormalizeDeltas(deltas, out Dictionary<CellKey, CellNetChange>? net) || net is null)
        {
            return MemberDispatchStatus.InvalidInput;
        }
        Dictionary<ObserverHandle, ObserverSubscriptionUpdate> updates = new();
        for (int i = 0; i < subscriptionUpdates.Length; i++)
        {
            ObserverSubscriptionUpdate update = subscriptionUpdates[i];
            if (update.Cells is null)
            {
                return MemberDispatchStatus.InvalidInput;
            }
            if (!IsOwnedObserverHandle(update.Observer))
            {
                return MemberDispatchStatus.InvalidObserver;
            }
            if (updates.ContainsKey(update.Observer))
            {
                return MemberDispatchStatus.InvalidInput;
            }
            if (observers.TryGetValue(update.Observer, out ObserverState? existing))
            {
                Dictionary<CellKey, SubscriptionCellChange> transitions = ComputeTransitions(existing, update.Cells);
                if (!DiffMatches(transitions, update.Diff))
                {
                    return MemberDispatchStatus.InvalidInput;
                }
            }
            else if (update.Diff is not null && update.Diff.Count != 0)
            {
                return MemberDispatchStatus.InvalidInput;
            }
            updates.Add(update.Observer, update);
        }
        List<ObserverHandle> handles = new(observers.Keys);
        foreach (ObserverHandle handle in updates.Keys)
        {
            if (!observers.ContainsKey(handle))
            {
                handles.Add(handle);
            }
        }
        handles.Sort(CompareObservers);
        long snapshotVersion = ReadSourceVersion();
        Dictionary<ObserverHandle, List<CellKey>> requests = new();
        foreach (ObserverHandle handle in handles)
        {
            bool hasUpdate = updates.TryGetValue(handle, out ObserverSubscriptionUpdate update);
            ObserverState? old = observers.TryGetValue(handle, out ObserverState? found) ? found : null;
            if (old is not null)
            {
                if (old.Version > version)
                {
                    if (hasUpdate)
                    {
                        return MemberDispatchStatus.VersionMismatch;
                    }
                    continue;
                }
                if (old.Version == version)
                {
                    if (!hasUpdate)
                    {
                        continue;
                    }
                    SubscriptionCellSet cells = update.Cells!;
                    Dictionary<CellKey, SubscriptionCellChange> transitions = ComputeTransitions(old, cells);
                    List<CellKey> entering = CollectEnteringCells(transitions);
                    if (entering.Count > 0)
                    {
                        if (snapshotVersion != version)
                        {
                            return MemberDispatchStatus.VersionMismatch;
                        }
                        requests.Add(handle, entering);
                    }
                    continue;
                }
                if (old.Version + 1 == version)
                {
                    if (hasUpdate)
                    {
                        SubscriptionCellSet cells = update.Cells!;
                        Dictionary<CellKey, SubscriptionCellChange> transitions = ComputeTransitions(old, cells);
                        List<CellKey> entering = CollectEnteringCells(transitions);
                        if (entering.Count > 0)
                        {
                            if (snapshotVersion != version)
                            {
                                return MemberDispatchStatus.VersionMismatch;
                            }
                            requests.Add(handle, entering);
                        }
                    }
                    continue;
                }
                if (snapshotVersion < version)
                {
                    return MemberDispatchStatus.SnapshotStale;
                }
                IEnumerable<CellKey> target = hasUpdate ? SubscribedCells(update.Cells!) : SubscribedCells(old);
                requests.Add(handle, new List<CellKey>(target));
                continue;
            }
            if (!hasUpdate)
            {
                continue;
            }
            if (snapshotVersion != version)
            {
                return MemberDispatchStatus.VersionMismatch;
            }
            requests.Add(handle, new List<CellKey>(SubscribedCells(update.Cells!)));
        }
        Dictionary<ObserverHandle, Dictionary<CellKey, HashSet<EntityHandle>>> snapshots = new();
        foreach (KeyValuePair<ObserverHandle, List<CellKey>> pair in requests)
        {
            MemberDispatchStatus readStatus = ReadSnapshotCells(pair.Value, snapshotVersion, out Dictionary<CellKey, HashSet<EntityHandle>>? map);
            if (readStatus != MemberDispatchStatus.Applied)
            {
                return readStatus;
            }
            snapshots.Add(pair.Key, map!);
        }
        List<ObserverPlan> plans = new();
        foreach (ObserverHandle handle in handles)
        {
            bool hasUpdate = updates.TryGetValue(handle, out ObserverSubscriptionUpdate update);
            if (observers.TryGetValue(handle, out ObserverState? old))
            {
                if (old.Version > version)
                {
                    continue;
                }
                if (old.Version == version)
                {
                    if (!hasUpdate)
                    {
                        continue;
                    }
                    SubscriptionCellSet cells = update.Cells!;
                    Dictionary<CellKey, SubscriptionCellChange> transitions = ComputeTransitions(old, cells);
                    if (transitions.Count == 0)
                    {
                        continue;
                    }
                    Dictionary<CellKey, HashSet<EntityHandle>>? map = snapshots.TryGetValue(handle, out Dictionary<CellKey, HashSet<EntityHandle>>? foundMap) ? foundMap : null;
                    ObserverState transitioned = BuildTransitionedState(old, cells, map, version);
                    ObserverMemberChange[] transitionedChanges = BuildNetChanges(old, transitioned);
                    plans.Add(new ObserverPlan(handle, transitioned, transitionedChanges, MemberFlowKind.Delta, version, false));
                    continue;
                }
                if (old.Version + 1 == version)
                {
                    ObserverState next;
                    if (hasUpdate)
                    {
                        SubscriptionCellSet cells = update.Cells!;
                        Dictionary<CellKey, HashSet<EntityHandle>>? map = snapshots.TryGetValue(handle, out Dictionary<CellKey, HashSet<EntityHandle>>? foundMap) ? foundMap : null;
                        next = BuildMergedState(old, cells, map, net, version);
                    }
                    else
                    {
                        ObserverMemberChange[] delta = PlanDelta(old, net);
                        plans.Add(new ObserverPlan(handle, old, delta, MemberFlowKind.Delta, version, false));
                        continue;
                    }
                    ObserverMemberChange[] mergedChanges = BuildNetChanges(old, next);
                    plans.Add(new ObserverPlan(handle, next, mergedChanges, MemberFlowKind.Delta, version, false));
                    continue;
                }
                ObserverState rebuilt;
                long eventVersion;
                if (hasUpdate)
                {
                    rebuilt = BuildState(update.Cells!, snapshots[handle], snapshotVersion);
                }
                else
                {
                    rebuilt = BuildRebuiltState(old, snapshots[handle], snapshotVersion);
                }
                eventVersion = snapshotVersion;
                ObserverMemberChange[] rebuiltChanges = BuildNetChanges(old, rebuilt);
                plans.Add(new ObserverPlan(handle, rebuilt, rebuiltChanges, MemberFlowKind.Rebuild, eventVersion, true));
                continue;
            }
            if (!hasUpdate)
            {
                continue;
            }
            ObserverState initial = BuildState(update.Cells!, snapshots[handle], version);
            ObserverMemberChange[] initialChanges = BuildInitialChanges(initial);
            plans.Add(new ObserverPlan(handle, initial, initialChanges, MemberFlowKind.Snapshot, version, false));
        }
        foreach (ObserverPlan plan in plans)
        {
            if (scopeActive)
            {
                RememberObserver(plan.Handle);
            }
            if (plan.State.Version != plan.Version)
            {
                // 一致的连续版本只写入受影响格。所有快照读取和净差准备完成后才修改已发布状态。
                foreach (ObserverMemberChange change in plan.Changes)
                {
                    HashSet<EntityHandle> members = plan.State.CellMembers[change.Cell];
                    if (scopeActive)
                    {
                        RememberMember(plan, change, members);
                    }
                    if (change.Added)
                    {
                        members.Add(change.Entity);
                    }
                    else
                    {
                        members.Remove(change.Entity);
                    }
                }
                plan.State.Version = plan.Version;
            }
            observers[plan.Handle] = plan.State;
            if (plan.Rebuild)
            {
                LocalRebuilds++;
            }
        }
        LastPublishedVersion = version;
        foreach (ObserverPlan plan in plans)
        {
            Notify(plan.Handle, plan.Version, plan.Kind, plan.Changes);
        }
        return MemberDispatchStatus.Applied;
    }

    /// <summary>销毁观察者本地记录且不通知其他观察者；未知或失效观察者返回 InvalidObserver。</summary>
    public MemberDispatchStatus RemoveObserver(ObserverHandle observer)
    {
        if (notifying || readingSnapshot)
        {
            return MemberDispatchStatus.Reentrant;
        }
        if (!IsOwnedObserverHandle(observer))
        {
            return MemberDispatchStatus.InvalidObserver;
        }
        if (scopeActive && observers.ContainsKey(observer))
        {
            RememberObserver(observer);
        }
        return observers.Remove(observer) ? MemberDispatchStatus.Applied : MemberDispatchStatus.InvalidObserver;
    }

    /// <summary>读取该观察者当前本地一致快照副本；未注册、异世界或失效返回 false。</summary>
    public bool TryGetLocalState(ObserverHandle observer, [NotNullWhen(true)] out ObserverLocalSnapshot? snapshot)
    {
        if (!observers.TryGetValue(observer, out ObserverState? state))
        {
            snapshot = null;
            return false;
        }
        List<CellKey> visible = new(state.VisibleCells);
        visible.Sort(CompareCells);
        List<CellKey> preload = new(state.PreloadOnlyCells);
        preload.Sort(CompareCells);
        List<LocalMemberRelation> relations = new(BuildRelations(state));
        relations.Sort(CompareRelations);
        snapshot = new ObserverLocalSnapshot(state.Version, visible, preload, relations);
        return true;
    }

    private List<ObserverHandle> OrderedHandles()
    {
        List<ObserverHandle> handles = new(observers.Keys);
        handles.Sort(CompareObservers);
        return handles;
    }

    private bool TryNormalizeDeltas(ReadOnlySpan<CellMemberDelta> deltas, out Dictionary<CellKey, CellNetChange>? net)
    {
        Dictionary<CellKey, CellNetChange> result = new();
        for (int i = 0; i < deltas.Length; i++)
        {
            CellMemberDelta? delta = deltas[i];
            if (delta is null)
            {
                net = null;
                return false;
            }
            foreach (EntityHandle entity in delta.Removed)
            {
                if (!IsOwnedEntityHandle(entity))
                {
                    net = null;
                    return false;
                }
            }
            foreach (EntityHandle entity in delta.Added)
            {
                if (!IsOwnedEntityHandle(entity))
                {
                    net = null;
                    return false;
                }
            }
            if (!result.TryGetValue(delta.Cell, out CellNetChange? change))
            {
                change = new CellNetChange();
                result.Add(delta.Cell, change);
            }
            foreach (EntityHandle entity in delta.Removed)
            {
                if (!change.Added.Remove(entity))
                {
                    change.Removed.Add(entity);
                }
            }
            foreach (EntityHandle entity in delta.Added)
            {
                if (!change.Removed.Remove(entity))
                {
                    change.Added.Add(entity);
                }
            }
        }
        net = result;
        return true;
    }

    private static ObserverMemberChange[] PlanDelta(ObserverState state, Dictionary<CellKey, CellNetChange> net)
    {
        List<ObserverMemberChange>? changes = null;
        foreach (KeyValuePair<CellKey, CellNetChange> pair in net)
        {
            if (!state.CellMembers.TryGetValue(pair.Key, out HashSet<EntityHandle>? members))
            {
                continue;
            }
            MemberBand band = state.VisibleCells.Contains(pair.Key) ? MemberBand.Visible : MemberBand.PreloadOnly;
            foreach (EntityHandle entity in pair.Value.Removed)
            {
                if (members.Contains(entity))
                {
                    changes ??= new List<ObserverMemberChange>();
                    changes.Add(new ObserverMemberChange(pair.Key, entity, band, false));
                }
            }
            foreach (EntityHandle entity in pair.Value.Added)
            {
                if (!members.Contains(entity))
                {
                    changes ??= new List<ObserverMemberChange>();
                    changes.Add(new ObserverMemberChange(pair.Key, entity, band, true));
                }
            }
        }
        if (changes is null)
        {
            return Array.Empty<ObserverMemberChange>();
        }
        changes.Sort(CompareMemberChanges);
        return changes.ToArray();
    }

    private MemberDispatchStatus ReadSnapshotCells(IEnumerable<CellKey> cells, long expectedVersion, out Dictionary<CellKey, HashSet<EntityHandle>>? result)
    {
        result = null;
        readingSnapshot = true;
        try
        {
            if (snapshotSource.Version != expectedVersion)
            {
                return MemberDispatchStatus.VersionMismatch;
            }
            List<CellKey> ordered = new(cells);
            ordered.Sort(CompareCells);
            Dictionary<CellKey, HashSet<EntityHandle>> map = new();
            foreach (CellKey cell in ordered)
            {
                if (map.ContainsKey(cell))
                {
                    continue;
                }
                if (snapshotSource.Version != expectedVersion)
                {
                    return MemberDispatchStatus.VersionMismatch;
                }
                readBuffer.Clear();
                snapshotSource.ReadCell(cell, readBuffer);
                SnapshotCellReads++;
                if (snapshotSource.Version != expectedVersion)
                {
                    return MemberDispatchStatus.VersionMismatch;
                }
                HashSet<EntityHandle> members = new();
                foreach (EntityHandle entity in readBuffer)
                {
                    if (!IsOwnedEntityHandle(entity))
                    {
                        return MemberDispatchStatus.InvalidInput;
                    }
                    members.Add(entity);
                }
                map.Add(cell, members);
            }
            result = map;
            return MemberDispatchStatus.Applied;
        }
        finally
        {
            readBuffer.Clear();
            readingSnapshot = false;
        }
    }

    private static ObserverState BuildState(SubscriptionCellSet cells, Dictionary<CellKey, HashSet<EntityHandle>> map, long version)
    {
        ObserverState state = new ObserverState { Version = version };
        foreach (CellKey cell in cells.VisibleCells)
        {
            state.VisibleCells.Add(cell);
            state.CellMembers.Add(cell, new HashSet<EntityHandle>(map[cell]));
        }
        foreach (CellKey cell in cells.PreloadOnlyCells)
        {
            state.PreloadOnlyCells.Add(cell);
            state.CellMembers.Add(cell, new HashSet<EntityHandle>(map[cell]));
        }
        return state;
    }

    private static ObserverState BuildTransitionedState(ObserverState old, SubscriptionCellSet nextCells,
        Dictionary<CellKey, HashSet<EntityHandle>>? snapshotMap, long version)
    {
        ObserverState state = new ObserverState { Version = version };
        foreach (CellKey cell in nextCells.VisibleCells)
        {
            state.VisibleCells.Add(cell);
            state.CellMembers.Add(cell, TakeCellMembers(old, cell, snapshotMap));
        }
        foreach (CellKey cell in nextCells.PreloadOnlyCells)
        {
            state.PreloadOnlyCells.Add(cell);
            state.CellMembers.Add(cell, TakeCellMembers(old, cell, snapshotMap));
        }
        return state;
    }

    private static HashSet<EntityHandle> TakeCellMembers(ObserverState old, CellKey cell,
        Dictionary<CellKey, HashSet<EntityHandle>>? snapshotMap)
    {
        if (old.CellMembers.TryGetValue(cell, out HashSet<EntityHandle>? existing))
        {
            return new HashSet<EntityHandle>(existing);
        }
        if (snapshotMap is not null && snapshotMap.TryGetValue(cell, out HashSet<EntityHandle>? fresh))
        {
            return new HashSet<EntityHandle>(fresh);
        }
        throw new InvalidOperationException("进入格缺少本地或快照成员。");
    }

    private static ObserverState BuildMergedState(ObserverState old, SubscriptionCellSet nextCells,
        Dictionary<CellKey, HashSet<EntityHandle>>? snapshotMap, Dictionary<CellKey, CellNetChange> net, long version)
    {
        ObserverState state = new ObserverState { Version = version };
        foreach (CellKey cell in nextCells.VisibleCells)
        {
            state.VisibleCells.Add(cell);
            state.CellMembers.Add(cell, TakeMergedCellMembers(old, cell, snapshotMap, net));
        }
        foreach (CellKey cell in nextCells.PreloadOnlyCells)
        {
            state.PreloadOnlyCells.Add(cell);
            state.CellMembers.Add(cell, TakeMergedCellMembers(old, cell, snapshotMap, net));
        }
        return state;
    }

    private static HashSet<EntityHandle> TakeMergedCellMembers(ObserverState old, CellKey cell,
        Dictionary<CellKey, HashSet<EntityHandle>>? snapshotMap, Dictionary<CellKey, CellNetChange> net)
    {
        if (old.CellMembers.TryGetValue(cell, out HashSet<EntityHandle>? existing))
        {
            HashSet<EntityHandle> copy = new(existing);
            if (net.TryGetValue(cell, out CellNetChange? change))
            {
                foreach (EntityHandle entity in change.Removed)
                {
                    copy.Remove(entity);
                }
                foreach (EntityHandle entity in change.Added)
                {
                    copy.Add(entity);
                }
            }
            return copy;
        }
        if (snapshotMap is not null && snapshotMap.TryGetValue(cell, out HashSet<EntityHandle>? fresh))
        {
            return new HashSet<EntityHandle>(fresh);
        }
        throw new InvalidOperationException("进入格缺少快照成员。");
    }

    private static ObserverState BuildRebuiltState(ObserverState old, Dictionary<CellKey, HashSet<EntityHandle>> map, long version)
    {
        ObserverState state = new ObserverState { Version = version };
        foreach (CellKey cell in old.VisibleCells)
        {
            state.VisibleCells.Add(cell);
            state.CellMembers.Add(cell, new HashSet<EntityHandle>(map[cell]));
        }
        foreach (CellKey cell in old.PreloadOnlyCells)
        {
            state.PreloadOnlyCells.Add(cell);
            state.CellMembers.Add(cell, new HashSet<EntityHandle>(map[cell]));
        }
        return state;
    }

    private static Dictionary<CellKey, SubscriptionCellChange> ComputeTransitions(ObserverState old, SubscriptionCellSet nextCells)
    {
        Dictionary<CellKey, SubscriptionCellChange> transitions = new();
        foreach (CellKey cell in old.VisibleCells)
        {
            if (nextCells.ContainsVisible(cell))
            {
                continue;
            }
            transitions.Add(cell, nextCells.ContainsPreloadOnly(cell)
                ? SubscriptionCellChange.VisibleToPreload
                : SubscriptionCellChange.LeaveVisible);
        }
        foreach (CellKey cell in old.PreloadOnlyCells)
        {
            if (nextCells.ContainsPreloadOnly(cell))
            {
                continue;
            }
            transitions.Add(cell, nextCells.ContainsVisible(cell)
                ? SubscriptionCellChange.PreloadToVisible
                : SubscriptionCellChange.LeavePreload);
        }
        foreach (CellKey cell in nextCells.VisibleCells)
        {
            if (!old.VisibleCells.Contains(cell) && !old.PreloadOnlyCells.Contains(cell))
            {
                transitions.Add(cell, SubscriptionCellChange.EnterVisible);
            }
        }
        foreach (CellKey cell in nextCells.PreloadOnlyCells)
        {
            if (!old.VisibleCells.Contains(cell) && !old.PreloadOnlyCells.Contains(cell))
            {
                transitions.Add(cell, SubscriptionCellChange.EnterPreload);
            }
        }
        return transitions;
    }

    private static bool DiffMatches(Dictionary<CellKey, SubscriptionCellChange> transitions, SubscriptionDiff? diff)
    {
        if (diff is null)
        {
            return true;
        }
        if (diff.Count != transitions.Count)
        {
            return false;
        }
        foreach (KeyValuePair<CellKey, SubscriptionCellChange> pair in transitions)
        {
            if (!diff.Contains(pair.Key, pair.Value))
            {
                return false;
            }
        }
        return true;
    }

    private static List<CellKey> CollectEnteringCells(Dictionary<CellKey, SubscriptionCellChange> transitions)
    {
        List<CellKey> entering = new();
        foreach (KeyValuePair<CellKey, SubscriptionCellChange> pair in transitions)
        {
            if (pair.Value == SubscriptionCellChange.EnterVisible || pair.Value == SubscriptionCellChange.EnterPreload)
            {
                entering.Add(pair.Key);
            }
        }
        entering.Sort(CompareCells);
        return entering;
    }

    private static bool SameCells(ObserverState state, SubscriptionCellSet cells)
    {
        return state.VisibleCells.SetEquals(cells.VisibleCells) && state.PreloadOnlyCells.SetEquals(cells.PreloadOnlyCells);
    }

    private static IEnumerable<CellKey> SubscribedCells(SubscriptionCellSet cells)
    {
        foreach (CellKey cell in cells.VisibleCells)
        {
            yield return cell;
        }
        foreach (CellKey cell in cells.PreloadOnlyCells)
        {
            yield return cell;
        }
    }

    private static IEnumerable<CellKey> SubscribedCells(ObserverState state)
    {
        foreach (CellKey cell in state.CellMembers.Keys)
        {
            yield return cell;
        }
    }

    private static HashSet<LocalMemberRelation> BuildRelations(ObserverState state)
    {
        HashSet<LocalMemberRelation> relations = new();
        foreach (KeyValuePair<CellKey, HashSet<EntityHandle>> pair in state.CellMembers)
        {
            MemberBand band = state.VisibleCells.Contains(pair.Key) ? MemberBand.Visible : MemberBand.PreloadOnly;
            foreach (EntityHandle entity in pair.Value)
            {
                relations.Add(new LocalMemberRelation(pair.Key, entity, band));
            }
        }
        return relations;
    }

    private static ObserverMemberChange[] BuildInitialChanges(ObserverState state)
    {
        List<ObserverMemberChange> changes = new();
        foreach (LocalMemberRelation relation in BuildRelations(state))
        {
            changes.Add(new ObserverMemberChange(relation.Cell, relation.Entity, relation.Band, true));
        }
        changes.Sort(CompareMemberChanges);
        return changes.ToArray();
    }

    private static ObserverMemberChange[] BuildNetChanges(ObserverState before, ObserverState after)
    {
        HashSet<LocalMemberRelation> oldRelations = BuildRelations(before);
        HashSet<LocalMemberRelation> newRelations = BuildRelations(after);
        List<ObserverMemberChange> changes = new();
        foreach (LocalMemberRelation relation in oldRelations)
        {
            if (!newRelations.Contains(relation))
            {
                changes.Add(new ObserverMemberChange(relation.Cell, relation.Entity, relation.Band, false));
            }
        }
        foreach (LocalMemberRelation relation in newRelations)
        {
            if (!oldRelations.Contains(relation))
            {
                changes.Add(new ObserverMemberChange(relation.Cell, relation.Entity, relation.Band, true));
            }
        }
        changes.Sort(CompareMemberChanges);
        return changes.ToArray();
    }

    private void Notify(ObserverHandle observer, long version, MemberFlowKind kind, ObserverMemberChange[] changes)
    {
        if (changes.Length == 0)
        {
            return;
        }
        BatchCount++;
        notifying = true;
        try
        {
            if (scopeActive)
            {
                if (MemberFlow != null)
                {
                    pendingFlows.Add(new PendingFlow(observer, version, kind, changes));
                }
                PreparedMemberFlow?.Invoke(observer, version, kind, changes);
            }
            else
            {
                PreparedMemberFlow?.Invoke(observer, version, kind, changes);
                MemberFlow?.Invoke(observer, version, kind, changes);
            }
        }
        finally
        {
            notifying = false;
        }
    }

    private bool IsOwnedObserverHandle(ObserverHandle observer)
    {
        return observer.Owner == owner && observer.Slot >= 0 && observer.Generation > 0;
    }

    private bool IsOwnedEntityHandle(EntityHandle entity)
    {
        return entity.Owner == owner && entity.Slot >= 0 && entity.Generation > 0;
    }

    private static int CompareCells(CellKey left, CellKey right)
    {
        int byLayer = left.Layer.CompareTo(right.Layer);
        if (byLayer != 0)
        {
            return byLayer;
        }
        int byX = left.X.CompareTo(right.X);
        return byX != 0 ? byX : left.Z.CompareTo(right.Z);
    }

    private static int CompareEntities(EntityHandle left, EntityHandle right)
    {
        int byWorld = left.Owner.WorldId.CompareTo(right.Owner.WorldId);
        if (byWorld != 0)
        {
            return byWorld;
        }
        int bySession = left.Owner.SessionId.CompareTo(right.Owner.SessionId);
        if (bySession != 0)
        {
            return bySession;
        }
        int bySlot = left.Slot.CompareTo(right.Slot);
        return bySlot != 0 ? bySlot : left.Generation.CompareTo(right.Generation);
    }

    private static int CompareObservers(ObserverHandle left, ObserverHandle right)
    {
        int byWorld = left.Owner.WorldId.CompareTo(right.Owner.WorldId);
        if (byWorld != 0)
        {
            return byWorld;
        }
        int bySession = left.Owner.SessionId.CompareTo(right.Owner.SessionId);
        if (bySession != 0)
        {
            return bySession;
        }
        int bySlot = left.Slot.CompareTo(right.Slot);
        return bySlot != 0 ? bySlot : left.Generation.CompareTo(right.Generation);
    }

    private static int CompareRelations(LocalMemberRelation left, LocalMemberRelation right)
    {
        int byCell = CompareCells(left.Cell, right.Cell);
        if (byCell != 0)
        {
            return byCell;
        }
        int byBand = left.Band.CompareTo(right.Band);
        return byBand != 0 ? byBand : CompareEntities(left.Entity, right.Entity);
    }

    private static int CompareMemberChanges(ObserverMemberChange left, ObserverMemberChange right)
    {
        int byCell = CompareCells(left.Cell, right.Cell);
        if (byCell != 0)
        {
            return byCell;
        }
        int byBand = left.Band.CompareTo(right.Band);
        if (byBand != 0)
        {
            return byBand;
        }
        int byEntity = CompareEntities(left.Entity, right.Entity);
        return byEntity != 0 ? byEntity : left.Added.CompareTo(right.Added);
    }

    /// <summary>单观察者本地订阅格集合、格成员集合及一致发布版本。</summary>
    private sealed class ObserverState
    {
        public long Version;
        public readonly HashSet<CellKey> VisibleCells = new();
        public readonly HashSet<CellKey> PreloadOnlyCells = new();
        public readonly Dictionary<CellKey, HashSet<EntityHandle>> CellMembers = new();
    }

    /// <summary>观察者首写前的本地记录引用及实际版本；替换新记录时无须复制旧成员。</summary>
    private readonly struct ObserverUndo
    {
        public ObserverUndo(ObserverState? state)
        {
            State = state;
            Version = state?.Version ?? 0;
        }

        public ObserverState? State { get; }
        public long Version { get; }
    }

    /// <summary>同一观察者、格和实体的初始命中关系键，记录原对象真实成员的首写。</summary>
    private readonly record struct MemberUndoKey
    {
        public MemberUndoKey(ObserverHandle observer, CellKey cell, EntityHandle entity)
        {
            Observer = observer;
            Cell = cell;
            Entity = entity;
        }

        public ObserverHandle Observer { get; }
        public CellKey Cell { get; }
        public EntityHandle Entity { get; }
    }

    /// <summary>已准备的公开成员流；复用本次计算出的差量数组，正式提交前不调用外部订阅者。</summary>
    private readonly struct PendingFlow
    {
        public PendingFlow(ObserverHandle observer, long version, MemberFlowKind kind, ObserverMemberChange[] changes)
        {
            Observer = observer;
            Version = version;
            Kind = kind;
            Changes = changes;
        }

        public ObserverHandle Observer { get; }
        public long Version { get; }
        public MemberFlowKind Kind { get; }
        public ObserverMemberChange[] Changes { get; }
    }

    /// <summary>单格净增删集合，用于抵消同批往返并去重身份。</summary>
    private sealed class CellNetChange
    {
        public HashSet<EntityHandle> Added { get; } = new();
        public HashSet<EntityHandle> Removed { get; } = new();
    }

    /// <summary>一次发布版本计算出的单观察者替换状态、净变化批次和事件版本。</summary>
    private sealed class ObserverPlan
    {
        public ObserverPlan(ObserverHandle handle, ObserverState state, ObserverMemberChange[] changes, MemberFlowKind kind,
            long version, bool rebuild)
        {
            Handle = handle;
            State = state;
            Changes = changes;
            Kind = kind;
            Version = version;
            Rebuild = rebuild;
        }

        public ObserverHandle Handle { get; }
        public ObserverState State { get; }
        public ObserverMemberChange[] Changes { get; }
        public MemberFlowKind Kind { get; }
        public long Version { get; }
        public bool Rebuild { get; }
    }
}
