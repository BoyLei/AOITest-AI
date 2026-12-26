using System;
using System.Buffers;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using System.Runtime.ExceptionServices;
using WorldSpatial.V1.Contracts;
using WorldSpatial.V1.Ports;

[assembly: InternalsVisibleTo("WorldSpatial.A23")]
[assembly: InternalsVisibleTo("WorldSpatial.A24")]

namespace WorldSpatial.V1.Publication;

/// <summary>单写者的格成员发布边界：候选批只写工作副本，提交后一次切换已读版本并同步净差；读者只访问已提交副本。</summary>
public sealed class SpatialPublication
{
    private readonly record struct Touched
    {
        public Touched(CellKey cell, EntityHandle entity)
        {
            Cell = cell;
            Entity = entity;
        }

        public CellKey Cell { get; }

        public EntityHandle Entity { get; }
    }

    /// <summary>单个观察者的独立游标与可选发布通知。</summary>
    private sealed class ObserverState
    {
        public ObserverHandle handle;
        public long cursor;
        public PublicationNotice? notice;
    }

    private readonly WorldSession owner;
    private readonly int journalCapacity;
    private readonly Dictionary<long, CellDelta[]> journal = new();
    private readonly Queue<long> journalOrder = new();
    private readonly Dictionary<Touched, bool> pending = new();
    private readonly List<CellDelta> netScratch = new();
    private readonly Dictionary<ObserverState, long> cursorUndo = new();
    private readonly Dictionary<ObserverHandle, ObserverState?> observerUndo = new();
    private readonly Dictionary<ObserverHandle, ObserverState> observers = new();
    private ICellMembershipStore committed;
    private ICellMembershipStore working;
    private bool publishing;
    private bool faulted;
    private CellDelta[] lastPublishedChanges = Array.Empty<CellDelta>();
    private bool scopeActive;
    private bool preparing;
    private bool syncOldRead;
    private bool swapped;
    private bool installedVersion;
    private long oldVersion;
    private CellDelta[] oldLastChanges = Array.Empty<CellDelta>();
    private CellDelta[] scopeChanges = Array.Empty<CellDelta>();
    private int workingAttempts;
    private int committedAttempts;
    private bool appendedJournal;
    private long appendedVersion;
    private bool evictedJournal;
    private long evictedVersion;
    private CellDelta[]? evictedChanges;

    /// <summary>用两个互异且初始内容一致的存储建立发布边界；已提交副本只读，工作副本承接候选批。</summary>
    public SpatialPublication(WorldSession owner, ICellMembershipStore committed, ICellMembershipStore working,
        int journalCapacity = 64, long initialVersion = 0)
    {
        if (owner.WorldId <= 0 || owner.SessionId <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(owner));
        }
        ArgumentNullException.ThrowIfNull(committed);
        ArgumentNullException.ThrowIfNull(working);
        if (ReferenceEquals(committed, working))
        {
            throw new ArgumentException("Committed and working stores must be distinct.", nameof(working));
        }
        if (journalCapacity <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(journalCapacity));
        }
        if (initialVersion < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(initialVersion));
        }
        this.owner = owner;
        this.committed = committed;
        this.working = working;
        this.journalCapacity = journalCapacity;
        PublishedVersion = initialVersion;
    }

    /// <summary>用两个全新的默认稀疏成员存储建立发布边界。</summary>
    public static SpatialPublication Create(WorldSession owner, int journalCapacity = 64, long initialVersion = 0)
    {
        return new SpatialPublication(owner, new MembershipBuckets(), new MembershipBuckets(), journalCapacity, initialVersion);
    }

    public WorldSession Owner => owner;

    /// <summary>对外可读的最近完整版本；未提交的工作副本和失败事务不改变它。</summary>
    public long PublishedVersion { get; private set; }

    /// <summary>是否已有待提交的候选成员写入；仅表示暂存区非空。</summary>
    public bool HasPending => pending.Count > 0;

    /// <summary>最近一次发布版本的净成员差量副本；空版本或未发布时为空数组。</summary>
    public CellDelta[] LastPublishedChanges => lastPublishedChanges;

    /// <summary>登记本批候选成员增删；只写待提交序列，不触碰任一快照。</summary>
    public WriteStatus Stage(in CellDelta change)
    {
        if (faulted || preparing || installedVersion)
        {
            return WriteStatus.Conflict;
        }
        if (!ValidEntity(change.Entity))
        {
            return WriteStatus.InvalidHandle;
        }
        if (!ValidLayer(change.Cell.Layer))
        {
            return WriteStatus.InvalidInput;
        }
        pending[new Touched(change.Cell, change.Entity)] = change.Added;
        return WriteStatus.Queued;
    }

    /// <summary>丢弃未提交事务；回调中调用只丢弃回调登记的下一批写入，不回拨已发布版本。</summary>
    public void AbortPending()
    {
        if (preparing)
        {
            throw new InvalidOperationException("不能在发布准备过程中丢弃当前批。");
        }
        ClearPending();
    }

    /// <summary>应用净成员差量，独立调用成功后立即完成并通知；宿主显式范围内只安装，不通知。</summary>
    public PublishStatus Commit()
    {
        return CommitCore(false);
    }

    /// <summary>无成员净差时只推进一次版本；不修改桶、不发成员通知。</summary>
    public PublishStatus CommitEmptyVersion()
    {
        return CommitCore(true);
    }

    /// <summary>宿主在联合事务开始时打开发布写账；其间可暂装一版，最终成功或撤回，由宿主决定。</summary>
    internal void BeginCommitScope()
    {
        if (scopeActive || publishing || preparing || faulted)
        {
            throw new InvalidOperationException("发布事务当前不可开始。");
        }
        scopeActive = true;
        oldVersion = PublishedVersion;
        oldLastChanges = lastPublishedChanges;
    }

    /// <summary>联合提交成功后固化journal尾标，释放写账，最后才允许通知；通知异常不回拨成功状态。</summary>
    internal void CompleteCommitScope()
    {
        if (!scopeActive || preparing || publishing)
        {
            throw new InvalidOperationException("发布事务当前不可完成。");
        }
        if (appendedJournal)
        {
            if (evictedJournal)
            {
                journalOrder.Dequeue();
            }
            journalOrder.Enqueue(appendedVersion);
        }
        bool notify = installedVersion && scopeChanges.Length > 0;
        ResetScope();
        if (notify)
        {
            Dispatch();
        }
    }

    /// <summary>联合提交失败，撤销两份实桶的实际差量、单个新增/逐出历史和真实游标首写，不发通知。</summary>
    internal void RollbackCommitScope()
    {
        if (!scopeActive)
        {
            return;
        }
        if (preparing || publishing)
        {
            throw new InvalidOperationException("发布事务正在执行，不能重入撤销。");
        }
        RestoreScope();
    }

    private bool deferNotices;
    internal void OpenNotices()
    {
        if (scopeActive || deferNotices || publishing || preparing || faulted)
            throw new InvalidOperationException("Invalid publication boundary.");
        deferNotices = true;
    }

    internal void FlushNotices()
    {
        if (!deferNotices || preparing || publishing || faulted)
            throw new InvalidOperationException("Invalid publication flush.");
        bool notify = installedVersion && scopeChanges.Length > 0;
        installedVersion = false;
        deferNotices = false;
        scopeChanges = Array.Empty<CellDelta>();
        if (notify) Dispatch();
    }

    private PublishStatus PublishDirect(bool emptyVersion)
    {
        preparing = true;
        try
        {
            scopeChanges = emptyVersion ? Array.Empty<CellDelta>() : BuildNetChanges();
            if (!emptyVersion && scopeChanges.Length == 0)
            {
                ClearPending();
                lastPublishedChanges = Array.Empty<CellDelta>();
                return PublishStatus.Unchanged;
            }
            if (journalOrder.Count < journalCapacity)
                journalOrder.EnsureCapacity(journalOrder.Count + 1);
            foreach (CellDelta change in scopeChanges) ApplyMemberChecked(working, change);
            syncOldRead = scopeChanges.Length > 0;
            foreach (CellDelta change in scopeChanges) ApplyMemberChecked(committed, change);
            long version = PublishedVersion + 1;
            journal.Add(version, scopeChanges);
            if (journalOrder.Count == journalCapacity && !journal.Remove(journalOrder.Dequeue()))
                throw new InvalidOperationException("Publication history out of sync.");
            journalOrder.Enqueue(version);
            if (scopeChanges.Length > 0) (committed, working) = (working, committed);
            syncOldRead = false;
            PublishedVersion = version;
            lastPublishedChanges = scopeChanges;
            installedVersion = true;
            ClearPending();
            return PublishStatus.Published;
        }
        catch
        {
            faulted = true;
            throw;
        }
        finally { preparing = false; }
    }

    private PublishStatus CommitCore(bool emptyVersion)
    {
        if (publishing || preparing)
        {
            return PublishStatus.Reentrant;
        }
        if (faulted || installedVersion)
        {
            return PublishStatus.Conflict;
        }
        if (!emptyVersion && pending.Count == 0)
        {
            return PublishStatus.Unchanged;
        }
        if (PublishedVersion == long.MaxValue || (emptyVersion && pending.Count > 0))
        {
            return PublishStatus.Conflict;
        }
        if (deferNotices) return PublishDirect(emptyVersion);
        bool ownScope = !scopeActive;
        if (ownScope)
        {
            BeginCommitScope();
        }
        PublishStatus status;
        preparing = true;
        try
        {
            status = InstallPending(emptyVersion);
        }
        catch (Exception error)
        {
            preparing = false;
            RecoverFailedApply(error);
            throw;
        }
        finally
        {
            preparing = false;
        }
        if (ownScope)
        {
            CompleteCommitScope();
        }
        return status;
    }

    private PublishStatus InstallPending(bool emptyVersion)
    {
        scopeChanges = emptyVersion ? Array.Empty<CellDelta>() : BuildNetChanges();
        if (!emptyVersion && scopeChanges.Length == 0)
        {
            ClearPending();
            lastPublishedChanges = Array.Empty<CellDelta>();
            return PublishStatus.Unchanged;
        }
        // 在实际写前保证最终成功时历史队列入队无需再扩容。
        if (journalOrder.Count < journalCapacity)
        {
            journalOrder.EnsureCapacity(journalOrder.Count + 1);
        }
        ApplyPending();
        SyncWorking();
        long version = oldVersion + 1;
        AppendJournal(version, scopeChanges);
        if (scopeChanges.Length > 0)
        {
            (committed, working) = (working, committed);
            swapped = true;
        }
        syncOldRead = false;
        PublishedVersion = version;
        lastPublishedChanges = scopeChanges;
        installedVersion = true;
        ClearPending();
        return PublishStatus.Published;
    }

    /// <summary>只读已提交快照中的一个格；容量不足返回所需数量且不写目标，重复读取对应同一版本。</summary>
    public ReadCount ReadCell(CellKey cell, Span<EntityHandle> destination)
    {
        CheckReadable();
        long version = PublishedVersion;
        if (syncOldRead && HasChangedCell(cell))
        {
            return ReadOldCell(cell, destination, version);
        }
        if (committed is MembershipBuckets buckets)
        {
            return buckets.ReadCompleteCell(cell, destination, version);
        }
        int count = committed.Count(cell);
        if (destination.Length < count)
        {
            return new ReadCount(ReadStatus.InsufficientCapacity, count, 0, version);
        }
        int written = committed.CopyMembers(cell, destination);
        return new ReadCount(ReadStatus.Complete, count, written, version);
    }

    /// <summary>只查已提交快照中该实体是否属于该格。</summary>
    public bool Contains(CellKey cell, EntityHandle entity)
    {
        CheckReadable();
        if (syncOldRead && TryReadOldMember(cell, entity, out bool oldMember))
        {
            return oldMember;
        }
        return committed.Contains(cell, entity);
    }

    /// <summary>注册本世界观察者及其独立游标；游标从当前版本起算，重复或异世界身份被拒。</summary>
    public WriteStatus RegisterObserver(ObserverHandle observer, PublicationNotice? notice = null)
    {
        if (!ValidObserver(observer))
        {
            return WriteStatus.InvalidHandle;
        }
        if (preparing)
        {
            return WriteStatus.Conflict;
        }
        if (observers.ContainsKey(observer))
        {
            return WriteStatus.Conflict;
        }
        RememberObserver(observer);
        observers.Add(observer, new ObserverState { handle = observer, cursor = PublishedVersion, notice = notice });
        return WriteStatus.Queued;
    }

    /// <summary>注销观察者；仅移除该观察者的游标与通知，不影响其他观察者或已发布版本。</summary>
    public WriteStatus UnregisterObserver(ObserverHandle observer)
    {
        if (preparing)
        {
            return WriteStatus.Conflict;
        }
        if (!observers.ContainsKey(observer))
        {
            return WriteStatus.InvalidHandle;
        }
        RememberObserver(observer);
        observers.Remove(observer);
        return WriteStatus.Queued;
    }

    /// <summary>按本观察者游标取下一连续版本的净成员变化并仅推进本人游标；断档返回 Gap 且等待局部重建。</summary>
    public ObserverConsumeResult ConsumeObserver(ObserverHandle observer, Span<CellDelta> destination)
    {
        if (!observers.TryGetValue(observer, out ObserverState? state))
        {
            return new ObserverConsumeResult(ObserverConsumeStatus.InvalidObserver, 0, 0, PublishedVersion, 0, 0);
        }
        long cursor = state.cursor;
        long version = PublishedVersion;
        if (cursor == version)
        {
            return new ObserverConsumeResult(ObserverConsumeStatus.UpToDate, cursor, cursor, version, 0, 0);
        }
        long next = cursor + 1;
        if (!journal.TryGetValue(next, out CellDelta[]? changes))
        {
            return new ObserverConsumeResult(ObserverConsumeStatus.Gap, cursor, cursor, version, 0, 0);
        }
        int required = changes.Length;
        if (destination.Length < required)
        {
            return new ObserverConsumeResult(ObserverConsumeStatus.InsufficientCapacity, cursor, cursor, version, required, 0);
        }
        changes.AsSpan().CopyTo(destination);
#if C2_ATOMIC_TEST
        global::WorldSpatial.V1.Contracts.X07StructureDiagnostics.Count("Copy.DeltaRead.A18", changes.Length);
#endif
        RememberCursor(state);
        state.cursor = next;
        return new ObserverConsumeResult(ObserverConsumeStatus.Delivered, cursor, next, version, required, required);
    }

    /// <summary>观察者按当前已提交版本重建自己局部状态后，只把本人游标推进到当前版本。</summary>
    public bool RebuildObserver(ObserverHandle observer)
    {
        if (!observers.TryGetValue(observer, out ObserverState? state))
        {
            return false;
        }
        if (state.cursor != PublishedVersion)
        {
            RememberCursor(state);
            state.cursor = PublishedVersion;
        }
        return true;
    }

    private void CheckReadable()
    {
        if (faulted)
        {
            throw new InvalidOperationException("发布恢复失败，不能读取未经证明的桶。");
        }
    }

    private bool ValidEntity(EntityHandle entity)
    {
        return entity.Owner == owner && entity.Slot >= 0 && entity.Generation > 0;
    }

    private bool ValidObserver(ObserverHandle observer)
    {
        return observer.Owner == owner && observer.Slot >= 0 && observer.Generation > 0;
    }

    private static bool ValidLayer(IndexLayer layer)
    {
        return layer >= IndexLayer.Static && layer <= IndexLayer.Large;
    }

    private void ApplyPending()
    {
        for (int i = 0; i < scopeChanges.Length; i++)
        {
#if C2_ATOMIC_TEST
            global::WorldSpatial.V1.Contracts.X07StructureDiagnostics.Count("New.Visit.Local.SpatialPublication.415", 1);
#endif
            workingAttempts = i + 1;
            ApplyMemberChecked(working, scopeChanges[i]);
        }
    }

    private void SyncWorking()
    {
        // 旧桶同步期间才需要对意外重入读取恢复旧视图。两个桶完整一致后再切换版本。
        syncOldRead = scopeChanges.Length > 0;
        for (int i = 0; i < scopeChanges.Length; i++)
        {
#if C2_ATOMIC_TEST
            global::WorldSpatial.V1.Contracts.X07StructureDiagnostics.Count("New.Visit.Local.SpatialPublication.426", 1);
#endif
            committedAttempts = i + 1;
            ApplyMemberChecked(committed, scopeChanges[i]);
        }
    }

    private static void ApplyMemberChecked(ICellMembershipStore store, in CellDelta change)
    {
#if !C2_ATOMIC_TEST
        // 内置密封存储返回实际节点变更结果。外接存储仍按原接口写入并读回。
        if (store is MembershipBuckets buckets)
        {
            if (buckets.TryChange(change.Cell, change.Entity, change.Added))
            {
                return;
            }
        }
        else
#endif
        if (change.Added)
        {
            store.Add(change.Cell, change.Entity);
        }
        else
        {
            store.Remove(change.Cell, change.Entity);
        }
        if (store.Contains(change.Cell, change.Entity) != change.Added)
        {
            throw new InvalidOperationException("发布成员存储拒绝实际变更。");
        }
    }

    private void RecoverFailedApply(Exception error)
    {
        try
        {
            RestoreScope();
        }
        catch (Exception cleanup)
        {
            throw new AggregateException("发布失败且旧事务恢复失败。", error, cleanup);
        }
    }

    private void RestoreScope()
    {
        preparing = true;
        try
        {
            if (swapped)
            {
                (committed, working) = (working, committed);
            }
            PublishedVersion = oldVersion;
            lastPublishedChanges = oldLastChanges;
            if (appendedJournal)
            {
                journal.Remove(appendedVersion);
            }
            if (evictedJournal)
            {
                journal.Add(evictedVersion, evictedChanges!);
            }
            foreach (KeyValuePair<ObserverHandle, ObserverState?> item in observerUndo)
            {
#if C2_ATOMIC_TEST
                global::WorldSpatial.V1.Contracts.X07StructureDiagnostics.Count("New.Visit.Observer.SpatialPublication.480", 1);
#endif
                if (item.Value is null)
                {
                    observers.Remove(item.Key);
                }
                else
                {
                    observers[item.Key] = item.Value;
                }
            }
            syncOldRead = committedAttempts > 0;
            RestoreMembers(committed, committedAttempts);
            RestoreMembers(working, workingAttempts);
            foreach (KeyValuePair<ObserverState, long> item in cursorUndo)
            {
#if C2_ATOMIC_TEST
                global::WorldSpatial.V1.Contracts.X07StructureDiagnostics.Count("New.Visit.Observer.SpatialPublication.494", 1);
#endif
                item.Key.cursor = item.Value;
            }
        }
        catch
        {
            faulted = true;
            throw;
        }
        finally
        {
            ClearPending();
            ResetScope();
            preparing = false;
        }
    }

    private void RestoreMembers(ICellMembershipStore store, int attempted)
    {
        for (int i = attempted - 1; i >= 0; i--)
        {
#if C2_ATOMIC_TEST
            global::WorldSpatial.V1.Contracts.X07StructureDiagnostics.Count("New.Visit.Local.SpatialPublication.514", 1);
#endif
            CellDelta change = scopeChanges[i];
            // 包括写成功后才抛异常的那一项；真实未写入的尝试不重复写桶。
            bool oldValue = !change.Added;
            if (store.Contains(change.Cell, change.Entity) != oldValue)
            {
                ApplyMemberChecked(store, new CellDelta(change.Entity, change.Cell, oldValue));
            }
        }
    }

    private CellDelta[] BuildNetChanges()
    {
        netScratch.Clear();
        foreach (KeyValuePair<Touched, bool> item in pending)
        {
#if C2_ATOMIC_TEST
            global::WorldSpatial.V1.Contracts.X07StructureDiagnostics.Count("New.Visit.Local.SpatialPublication.529", 1);
#endif
            Touched pair = item.Key;
            bool before = committed.Contains(pair.Cell, pair.Entity);
            if (before != item.Value)
            {
                netScratch.Add(new CellDelta(pair.Entity, pair.Cell, item.Value));
            }
        }
        CellDelta[] changes = netScratch.Count == 0 ? Array.Empty<CellDelta>() : netScratch.ToArray();
#if C2_ATOMIC_TEST
        global::WorldSpatial.V1.Contracts.X07StructureDiagnostics.Count("Legacy.Copy.NetCellDelta", changes.Length);
#endif
        netScratch.Clear();
        return changes;
    }

    private void AppendJournal(long version, CellDelta[] changes)
    {
        journal.Add(version, changes);
        appendedJournal = true;
#if C2_ATOMIC_TEST
        global::WorldSpatial.V1.Contracts.X07StructureDiagnostics.Count("New.Journal.PubAppend", 1);
#endif
        appendedVersion = version;
        if (journalOrder.Count == journalCapacity)
        {
            long oldest = journalOrder.Peek();
            if (!journal.Remove(oldest, out CellDelta[]? previous))
            {
                throw new InvalidOperationException("发布历史与顺序水位不一致。");
            }
            evictedJournal = true;
#if C2_ATOMIC_TEST
            global::WorldSpatial.V1.Contracts.X07StructureDiagnostics.Count("New.Journal.PubEviction", 1);
#endif
            evictedVersion = oldest;
            evictedChanges = previous;
        }
        // 字典此刻已真实逐出；队列仅在成功封口时移除头、加入尾，撤销无需扫描/复制历史。
    }

    private void RememberObserver(ObserverHandle observer)
    {
        if (scopeActive && !observerUndo.ContainsKey(observer))
        {
            observers.TryGetValue(observer, out ObserverState? state);
            observerUndo.Add(observer, state);
#if C2_ATOMIC_TEST
            global::WorldSpatial.V1.Contracts.X07StructureDiagnostics.Count("New.Journal.PubObserver", 1);
#endif
        }
    }

    private void RememberCursor(ObserverState state)
    {
        if (scopeActive)
        {
#if C2_ATOMIC_TEST
            if (cursorUndo.TryAdd(state, state.cursor))
            {
                global::WorldSpatial.V1.Contracts.X07StructureDiagnostics.Count("New.Journal.PubCursor", 1);
            }
#else
            cursorUndo.TryAdd(state, state.cursor);
#endif
        }
    }

    private bool HasChangedCell(CellKey cell)
    {
        for (int i = 0; i < scopeChanges.Length; i++)
        {
#if C2_ATOMIC_TEST
            global::WorldSpatial.V1.Contracts.X07StructureDiagnostics.Count("New.Visit.Local.SpatialPublication.581", 1);
#endif
            if (scopeChanges[i].Cell == cell)
            {
                return true;
            }
        }
        return false;
    }

    private bool TryReadOldMember(CellKey cell, EntityHandle entity, out bool member)
    {
        for (int i = 0; i < scopeChanges.Length; i++)
        {
#if C2_ATOMIC_TEST
            global::WorldSpatial.V1.Contracts.X07StructureDiagnostics.Count("New.Visit.Local.SpatialPublication.593", 1);
#endif
            CellDelta change = scopeChanges[i];
            if (change.Cell == cell && change.Entity == entity)
            {
                member = !change.Added;
                return true;
            }
        }
        member = false;
        return false;
    }

    // 只有自定义存储在写入途中重入读取受影响格时才使用本路径；常规已发布读直接查桶。
    private ReadCount ReadOldCell(CellKey cell, Span<EntityHandle> destination, long version)
    {
        int currentCount = committed.Count(cell);
        int count = currentCount;
        for (int i = 0; i < scopeChanges.Length; i++)
        {
#if C2_ATOMIC_TEST
            global::WorldSpatial.V1.Contracts.X07StructureDiagnostics.Count("New.Visit.Local.SpatialPublication.611", 1);
#endif
            CellDelta change = scopeChanges[i];
            if (change.Cell != cell)
            {
                continue;
            }
            bool current = committed.Contains(cell, change.Entity);
            bool previous = !change.Added;
            if (current != previous)
            {
                count += previous ? 1 : -1;
            }
        }
        if (destination.Length < count)
        {
            return new ReadCount(ReadStatus.InsufficientCapacity, count, 0, version);
        }
        EntityHandle[] rented = ArrayPool<EntityHandle>.Shared.Rent(currentCount);
        int written = 0;
        try
        {
            int actual = committed.CopyMembers(cell, rented.AsSpan(0, currentCount));
            for (int i = 0; i < actual; i++)
            {
#if C2_ATOMIC_TEST
                global::WorldSpatial.V1.Contracts.X07StructureDiagnostics.Count("New.Visit.Local.SpatialPublication.634", 1);
#endif
                EntityHandle entity = rented[i];
                if (!TryReadOldMember(cell, entity, out _))
                {
                    destination[written++] = entity;
                }
            }
            for (int i = 0; i < scopeChanges.Length; i++)
            {
#if C2_ATOMIC_TEST
                global::WorldSpatial.V1.Contracts.X07StructureDiagnostics.Count("New.Visit.Local.SpatialPublication.642", 1);
#endif
                CellDelta change = scopeChanges[i];
                if (change.Cell == cell && !change.Added)
                {
                    destination[written++] = change.Entity;
                }
            }
        }
        finally
        {
            ArrayPool<EntityHandle>.Shared.Return(rented);
        }
        return new ReadCount(ReadStatus.Complete, count, written, version);
    }

    private void ResetScope()
    {
        scopeActive = false;
        syncOldRead = false;
        swapped = false;
        installedVersion = false;
        oldVersion = 0;
        oldLastChanges = Array.Empty<CellDelta>();
        scopeChanges = Array.Empty<CellDelta>();
        cursorUndo.Clear();
        observerUndo.Clear();
        workingAttempts = 0;
        committedAttempts = 0;
        appendedJournal = false;
        appendedVersion = 0;
        evictedJournal = false;
        evictedVersion = 0;
        evictedChanges = null;
    }

    private void Dispatch()
    {
        publishing = true;
        Exception? firstError = null;
        try
        {
            ObserverState[] snapshot = new ObserverState[observers.Count];
            observers.Values.CopyTo(snapshot, 0);
#if C2_ATOMIC_TEST
            global::WorldSpatial.V1.Contracts.X07StructureDiagnostics.Count("Legacy.Copy.Observers.A18", snapshot.Length);
#endif
            for (int i = 0; i < snapshot.Length; i++)
            {
#if C2_ATOMIC_TEST
                global::WorldSpatial.V1.Contracts.X07StructureDiagnostics.Count("Legacy.Scan.ObserverNotice.A18", 1);
#endif
                InvokeNotice(snapshot[i], PublishedVersion, ref firstError);
            }
        }
        finally
        {
            publishing = false;
        }
        if (firstError is not null)
        {
            ExceptionDispatchInfo.Capture(firstError).Throw();
        }
    }

    private static void InvokeNotice(ObserverState state, long version, ref Exception? firstError)
    {
        PublicationNotice? notice = state.notice;
        if (notice is null)
        {
            return;
        }
        try
        {
            notice(state.handle, version);
        }
        catch (Exception error)
        {
            if (firstError is null)
            {
                firstError = error;
            }
        }
    }

    private void ClearPending()
    {
        pending.Clear();
    }
}
