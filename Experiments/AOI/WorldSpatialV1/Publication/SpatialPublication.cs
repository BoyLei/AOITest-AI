using System;
using System.Collections.Generic;
using System.Runtime.ExceptionServices;
using WorldSpatial.V1.Contracts;
using WorldSpatial.V1.Ports;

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
    private readonly List<CellDelta> pending = new();
    private readonly HashSet<Touched> touched = new();
    private readonly Dictionary<ObserverHandle, ObserverState> observers = new();
    private ICellMembershipStore committed;
    private ICellMembershipStore working;
    private bool publishing;
    private bool faulted;
    private CellDelta[] lastPublishedChanges = Array.Empty<CellDelta>();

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
        if (faulted)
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
        pending.Add(change);
        touched.Add(new Touched(change.Cell, change.Entity));
        return WriteStatus.Queued;
    }

    /// <summary>丢弃未提交事务；回调中调用只丢弃回调登记的下一批写入，不回拨已发布版本。</summary>
    public void AbortPending()
    {
        ClearPending();
    }

    /// <summary>把候选批应用到工作副本，一次发布完整新版本并逐观察者通知；回调期间重入提交被拒且新写入留待下一事务。</summary>
    public PublishStatus Commit()
    {
        if (publishing)
        {
            return PublishStatus.Reentrant;
        }
        if (faulted)
        {
            return PublishStatus.Conflict;
        }
        if (pending.Count == 0)
        {
            return PublishStatus.Unchanged;
        }
        if (PublishedVersion == long.MaxValue)
        {
            return PublishStatus.Conflict;
        }
        try
        {
            ApplyPending();
        }
        catch (Exception error)
        {
            RecoverFailedApply(error);
            throw;
        }
        CellDelta[] changes = BuildNetChanges();
        if (changes.Length == 0)
        {
            ClearPending();
            LastEmptyPublish();
            return PublishStatus.Unchanged;
        }
        ICellMembershipStore previous = committed;
        committed = working;
        working = previous;
        PublishedVersion++;
        lastPublishedChanges = changes;
        AppendJournal(PublishedVersion, changes);
        ClearPending();
        try
        {
            SyncWorking(changes);
        }
        catch (Exception error)
        {
            faulted = true;
            throw new InvalidOperationException("Published snapshot is readable, but the next working copy could not be synchronized.", error);
        }
        Dispatch();
        return PublishStatus.Published;
    }

    /// <summary>在状态有更新但无净成员差量时只推进一次已发布版本；不修改任何桶成员。</summary>
    public PublishStatus CommitEmptyVersion()
    {
        if (publishing)
        {
            return PublishStatus.Reentrant;
        }
        if (faulted)
        {
            return PublishStatus.Conflict;
        }
        if (PublishedVersion == long.MaxValue)
        {
            return PublishStatus.Conflict;
        }
        if (pending.Count > 0)
        {
            return PublishStatus.Conflict;
        }
        PublishedVersion++;
        lastPublishedChanges = Array.Empty<CellDelta>();
        AppendJournal(PublishedVersion, lastPublishedChanges);
        return PublishStatus.Published;
    }

    /// <summary>只读已提交快照中的一个格；容量不足返回所需数量且不写目标，重复读取对应同一版本。</summary>
    public ReadCount ReadCell(CellKey cell, Span<EntityHandle> destination)
    {
        long version = PublishedVersion;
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
        return committed.Contains(cell, entity);
    }

    /// <summary>注册本世界观察者及其独立游标；游标从当前版本起算，重复或异世界身份被拒。</summary>
    public WriteStatus RegisterObserver(ObserverHandle observer, PublicationNotice? notice = null)
    {
        if (!ValidObserver(observer))
        {
            return WriteStatus.InvalidHandle;
        }
        if (observers.ContainsKey(observer))
        {
            return WriteStatus.Conflict;
        }
        observers.Add(observer, new ObserverState { handle = observer, cursor = PublishedVersion, notice = notice });
        return WriteStatus.Queued;
    }

    /// <summary>注销观察者；仅移除该观察者的游标与通知，不影响其他观察者或已发布版本。</summary>
    public WriteStatus UnregisterObserver(ObserverHandle observer)
    {
        if (!observers.Remove(observer))
        {
            return WriteStatus.InvalidHandle;
        }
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
        state.cursor = PublishedVersion;
        return true;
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
        for (int i = 0; i < pending.Count; i++)
        {
            CellDelta change = pending[i];
            if (change.Added)
            {
                working.Add(change.Cell, change.Entity);
            }
            else
            {
                working.Remove(change.Cell, change.Entity);
            }
        }
    }

    private void RecoverFailedApply(Exception error)
    {
        try
        {
            RestoreWorking();
        }
        catch (Exception cleanup)
        {
            faulted = true;
            ClearPending();
            throw new AggregateException("Commit failed and the working snapshot could not be restored.", error, cleanup);
        }
        ClearPending();
    }

    private void RestoreWorking()
    {
        foreach (Touched item in touched)
        {
            bool current = working.Contains(item.Cell, item.Entity);
            bool expected = committed.Contains(item.Cell, item.Entity);
            if (current == expected)
            {
                continue;
            }
            if (expected)
            {
                working.Add(item.Cell, item.Entity);
            }
            else
            {
                working.Remove(item.Cell, item.Entity);
            }
        }
    }

    private CellDelta[] BuildNetChanges()
    {
        List<CellDelta> changes = new();
        foreach (Touched item in touched)
        {
            bool before = committed.Contains(item.Cell, item.Entity);
            bool after = working.Contains(item.Cell, item.Entity);
            if (before != after)
            {
                changes.Add(new CellDelta(item.Entity, item.Cell, after));
            }
        }
        return changes.ToArray();
    }

    private void AppendJournal(long version, CellDelta[] changes)
    {
        journal.Add(version, changes);
        journalOrder.Enqueue(version);
        while (journalOrder.Count > journalCapacity)
        {
            journal.Remove(journalOrder.Dequeue());
        }
    }

    private void SyncWorking(CellDelta[] changes)
    {
        for (int i = 0; i < changes.Length; i++)
        {
            CellDelta change = changes[i];
            if (change.Added)
            {
                working.Add(change.Cell, change.Entity);
            }
            else
            {
                working.Remove(change.Cell, change.Entity);
            }
        }
    }

    private void Dispatch()
    {
        publishing = true;
        Exception? firstError = null;
        try
        {
            ObserverState[] snapshot = new ObserverState[observers.Count];
            observers.Values.CopyTo(snapshot, 0);
            for (int i = 0; i < snapshot.Length; i++)
            {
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

    private void LastEmptyPublish()
    {
        lastPublishedChanges = Array.Empty<CellDelta>();
    }

    private void ClearPending()
    {
        pending.Clear();
        touched.Clear();
    }
}
