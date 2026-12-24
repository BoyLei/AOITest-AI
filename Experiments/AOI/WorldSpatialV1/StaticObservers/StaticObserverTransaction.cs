using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using WorldSpatial.V1.Contracts;
using WorldSpatial.V1.Ports;
using WorldSpatial.V1.StaticIndex;

[assembly: InternalsVisibleTo("WorldSpatial.A24")]
#if AOI_STATIC_TEST
[assembly: InternalsVisibleTo("WorldSpatial.T04.Static.Author")]
#endif

namespace WorldSpatial.V1.StaticObservers;

/// <summary>
/// 静态观察者域的局部事务。宿主在外部只读准备阶段提供真实已核准的观察者身份及最终视域；
/// 封闭写阶段消费真实A04准备成员差。统一世界Tick的最终确认、版本、通知及精判缓存不在本类签发。
/// </summary>
internal sealed class StaticObserverTransaction
{
    private readonly StaticAffectedMemberLookup lookup = new();
    private readonly List<ObserverHandle> reverseObservers = new();
    private readonly List<ObserverHandle> retiredObservers = new();
    private readonly List<StaticZoneChange> publishedChanges = new();
    private readonly Dictionary<ObserverHandle, WorkRow> work = new();
    private readonly HashSet<int> preparedSlots = new();
    private readonly List<WorkRow> rows = new();
    private int usedRows;
    private bool active;
    private bool installed;

    internal StaticObserverTransaction(WorldSession owner, double cellWidth)
    {
        Directory = new StaticObserverCellDirectory(owner, cellWidth, true);
        ReadStore = new StaticObserverReadStore(owner);
    }

    internal StaticObserverCellDirectory Directory { get; }
    internal StaticObserverReadStore ReadStore { get; }

    /// <summary>
    /// 实际成功安装的注销身份，仅可在当前封闭事务安装后、确认或撤回前同步借用。
    /// 宿主将此区间与A04的真实准备成员差一起交给A16缓存事务；本域不反向依赖A16。
    /// </summary>
    internal ReadOnlySpan<ObserverHandle> RetiredObservers
    {
        get
        {
            if (!active || !installed)
            {
                throw new InvalidOperationException("The static observer transaction is not installed.");
            }
            return CollectionsMarshal.AsSpan(retiredObservers);
        }
    }

    internal void Begin()
    {
        if (active || publishedChanges.Count != 0)
        {
            throw new InvalidOperationException("The static observer transaction is active or still has borrowed published changes.");
        }

        active = true;
    }

    /// <summary>从宿主真实的预留句柄准备首订；未安装前目录不承认此身份。</summary>
    internal bool PrepareRegister(ObserverHandle observer, ViewSpec view) =>
        Prepare(observer, StaticObserverCellDirectory.HostMutationKind.Register, view);

    /// <summary>只准备最终已校验视域，未改变已发布关注及反向索引。</summary>
    internal bool PrepareUpdate(ObserverHandle observer, ViewSpec view) =>
        Prepare(observer, StaticObserverCellDirectory.HostMutationKind.Update, view);

    /// <summary>准备真实注销；只收此观察者的旧关注记录。</summary>
    internal bool PrepareRemove(ObserverHandle observer) =>
        Prepare(observer, StaticObserverCellDirectory.HostMutationKind.Remove, default);

    private bool Prepare(ObserverHandle observer, StaticObserverCellDirectory.HostMutationKind kind, ViewSpec view)
    {
        EnsurePreparing();
        // Canonical host input represents at most one final mutation per real observer slot.
        // No local generation issuance and no generic external observer registration path.
        if (!preparedSlots.Add(observer.Slot))
        {
            return false;
        }

        WorkRow row = GetWork(observer);
        if (!Directory.TryPrepareHostMutation(observer, kind, view, row.ViewChanges, out row.Mutation))
        {
            preparedSlots.Remove(observer.Slot);
            work.Remove(observer);
            usedRows--;
            row.Clear();
            return false;
        }

        row.HasMutation = true;
        return true;
    }

    /// <summary>
    /// 在统一宿主封闭写阶段调用；A04已进入实际准备态。
    /// 仅在旧/新反向格订阅和实际变动视域中寻找受影响观察者，不扫描所有世界实体或观察者。
    /// 成功等待整体Complete或Rollback；拒绝和异常还原本域，不签发公共版本或回调。
    /// </summary>
    internal bool Install(StaticSpatialIndex index)
    {
        EnsurePreparing();
        ArgumentNullException.ThrowIfNull(index);
        if (index.Owner != Directory.Owner)
        {
            Rollback();
            return false;
        }

        try
        {
            ReadOnlySpan<StaticMembershipDelta> memberChanges = index.PreparedMembershipChanges;
            CollectMemberObservers(memberChanges);
            for (int i = 0; i < usedRows; i++)
            {
#if C2_ATOMIC_TEST
                global::WorldSpatial.V1.Contracts.X07StructureDiagnostics.Count("New.Visit.Local.StaticObserverTransaction.123", 1);
#endif
                WorkRow row = rows[i];
                if (row.HasMutation)
                {
                    row.DirectoryTouched = true;
                    Directory.InstallHostMutation(ref row.Mutation, row.ViewChanges);
                    if (row.Mutation.Kind == StaticObserverCellDirectory.HostMutationKind.Remove)
                    {
                        retiredObservers.Add(row.Observer);
                    }
                }
            }
            CollectMemberObservers(memberChanges);

            for (int i = 0; i < usedRows; i++)
            {
#if C2_ATOMIC_TEST
                global::WorldSpatial.V1.Contracts.X07StructureDiagnostics.Count("New.Visit.Local.StaticObserverTransaction.138", 1);
#endif
                WorkRow row = rows[i];
                if (!InstallRow(index, row))
                {
                    Rollback();
                    return false;
                }
            }

            installed = true;
            return true;
        }
        catch
        {
            Rollback();
            throw;
        }
    }

    private void CollectMemberObservers(ReadOnlySpan<StaticMembershipDelta> changes)
    {
        foreach (StaticMembershipDelta change in changes)
        {
#if C2_ATOMIC_TEST
            global::WorldSpatial.V1.Contracts.X07StructureDiagnostics.Count("New.Visit.Cell.StaticObserverTransaction.160", 1);
#endif
            reverseObservers.Clear();
            Directory.AppendCellObservers(new CellKey(IndexLayer.Static, change.Cell.X, change.Cell.Z), reverseObservers);
            foreach (ObserverHandle observer in reverseObservers)
            {
#if C2_ATOMIC_TEST
                global::WorldSpatial.V1.Contracts.X07StructureDiagnostics.Count("New.Visit.Observer.StaticObserverTransaction.164", 1);
#endif
                WorkRow row = GetWork(observer);
                if (row.MemberSet.Add(change))
                {
                    row.MemberChanges.Add(change);
                    if (change.Added)
                    {
                        row.AddedKeys.Add(change.Key);
                    }
                }
            }
        }
    }

    private bool InstallRow(StaticSpatialIndex index, WorkRow row)
    {
        if (row.HasMutation && row.Mutation.Kind == StaticObserverCellDirectory.HostMutationKind.Remove)
        {
            // Removing a real observer retires only its own sparse read records.
            CaptureRemovedObserver(row);
            row.ReadTouched = true;
            ReadStore.RemoveObserver(row.Observer);
            return true;
        }

        if (!Directory.HasObserver(row.Observer) ||
            !lookup.TryCollectCore(index, Directory, row.Observer, CollectionsMarshal.AsSpan(row.ViewChanges),
                CollectionsMarshal.AsSpan(row.MemberChanges), row.Affected, allowEmptyIndexSkip: true, out _) ||
            !StaticContributionReducer.TryReduceAffected(index, Directory, row.Observer, row.Affected, row.Reduced))
        {
            return false;
        }

        // First write records only current keys actually involved in this local batch.
        foreach (StaticKey key in row.Reduced.Keys)
        {
#if C2_ATOMIC_TEST
            global::WorldSpatial.V1.Contracts.X07StructureDiagnostics.Count("New.Visit.Local.StaticObserverTransaction.199", 1);
#endif
            ReadStore.TryGetCounts(row.Observer, key, out StaticContributionCounts old);
            row.Before.Add(key, old);
#if C2_ATOMIC_TEST
            global::WorldSpatial.V1.Contracts.X07StructureDiagnostics.Count("New.Journal.StaticContribution", 1);
#endif
        }

        row.ReadTouched = true;
        return ReadStore.TryApply(Directory, row.Observer, row.Reduced);
    }

    private void CaptureRemovedObserver(WorkRow row)
    {
        ReadStore.AppendKeys(row.Observer, Zone.Visible, row.Keys);
        ReadStore.AppendKeys(row.Observer, Zone.Preload, row.Keys);
        foreach (StaticKey key in row.Keys)
        {
#if C2_ATOMIC_TEST
            global::WorldSpatial.V1.Contracts.X07StructureDiagnostics.Count("New.Visit.Local.StaticObserverTransaction.213", 1);
#endif
            if (!ReadStore.TryGetCounts(row.Observer, key, out StaticContributionCounts old))
            {
                throw new InvalidOperationException("A static read row lost an indexed contribution.");
            }

            row.Before.Add(key, old);
#if C2_ATOMIC_TEST
            global::WorldSpatial.V1.Contracts.X07StructureDiagnostics.Count("New.Journal.StaticContribution", 1);
#endif
        }
    }

    /// <summary>
    /// 在当前真实安装态提取各已存在观察者的最终静态差量；只访问本次受影响完整键。
    /// 新观察者首订及注销静默，远处新/卸载键不产生资源通知。
    /// </summary>
    internal void CollectNetChanges(StaticSpatialIndex index, List<StaticObserverChangeBatch> destination)
    {
        ArgumentNullException.ThrowIfNull(index);
        ArgumentNullException.ThrowIfNull(destination);
        if (!active || !installed || index.Owner != Directory.Owner)
        {
            throw new InvalidOperationException("Static observer changes require the same installed domain.");
        }

        destination.Clear();
        publishedChanges.Clear();
        for (int i = 0; i < usedRows; i++)
        {
#if C2_ATOMIC_TEST
            global::WorldSpatial.V1.Contracts.X07StructureDiagnostics.Count("New.Visit.Local.StaticObserverTransaction.239", 1);
#endif
            WorkRow row = rows[i];
            if (row.HasMutation && row.Mutation.Kind != StaticObserverCellDirectory.HostMutationKind.Update)
            {
                continue;
            }

            int start = publishedChanges.Count;
            foreach (KeyValuePair<StaticKey, StaticContributionCounts> entry in row.Reduced)
            {
#if C2_ATOMIC_TEST
                global::WorldSpatial.V1.Contracts.X07StructureDiagnostics.Count("New.Visit.Local.StaticObserverTransaction.248", 1);
#endif
                Zone oldState = row.AddedKeys.Contains(entry.Key) ? Zone.NotFound : row.Before[entry.Key].State;
                Zone newState = index.TryGet(entry.Key, out _) ? entry.Value.State : Zone.NotFound;
                if (oldState != newState && (IsRelevant(oldState) || IsRelevant(newState)))
                {
                    publishedChanges.Add(new StaticZoneChange(entry.Key, oldState, newState));
                }
            }
            int count = publishedChanges.Count - start;
            if (count != 0)
            {
                destination.Add(new StaticObserverChangeBatch(row.Observer, publishedChanges, start, count));
            }
        }
    }

    /// <summary>整体发布及两条流的所有回调结束后释放借用段；保留容量供下一批复用。</summary>
    internal void ReleasePublishedChanges()
    {
        if (active)
        {
            throw new InvalidOperationException("Cannot release published static changes during installation.");
        }

        publishedChanges.Clear();
    }

    private static bool IsRelevant(Zone state) => state == Zone.Visible || state == Zone.Preload;

    // The host owns public publication and may call Complete only after every actual domain succeeds.
    internal void Complete()
    {
        if (!active || !installed)
        {
            throw new InvalidOperationException("The static observer transaction is not installed.");
        }

        Directory.FinishHostMutations();
        ClearWork();
    }

    // Can also abort preparation before any true world writes. A late host failure calls this in reverse scope order.
    internal void Rollback()
    {
        if (!active)
        {
            return;
        }

        for (int i = usedRows - 1; i >= 0; i--)
        {
#if C2_ATOMIC_TEST
            global::WorldSpatial.V1.Contracts.X07StructureDiagnostics.Count("New.Visit.Local.StaticObserverTransaction.298", 1);
#endif
            WorkRow row = rows[i];
            if (row.ReadTouched)
            {
                ReadStore.RestoreCounts(row.Observer, row.Before);
            }
            if (row.DirectoryTouched)
            {
                Directory.RestoreHostMutation(ref row.Mutation, row.ViewChanges);
            }
        }

        Directory.FinishHostMutations();
        publishedChanges.Clear();
        ClearWork();
    }

    private void EnsurePreparing()
    {
        if (!active || installed)
        {
            throw new InvalidOperationException("A static observer preparation must be active and not installed.");
        }
    }

    private WorkRow GetWork(ObserverHandle observer)
    {
        if (work.TryGetValue(observer, out WorkRow? existing))
        {
            return existing;
        }

        if (usedRows == rows.Count)
        {
            rows.Add(new WorkRow());
        }

        WorkRow row = rows[usedRows++];
        row.Observer = observer;
        work.Add(observer, row);
        return row;
    }

    private void ClearWork()
    {
        for (int i = 0; i < usedRows; i++)
        {
#if C2_ATOMIC_TEST
            global::WorldSpatial.V1.Contracts.X07StructureDiagnostics.Count("New.Visit.Local.StaticObserverTransaction.344", 1);
#endif
            rows[i].Clear();
        }

        usedRows = 0;
        work.Clear();
        preparedSlots.Clear();
        reverseObservers.Clear();
        retiredObservers.Clear();
        installed = false;
        active = false;
    }

    // Reused only for touched observers. No full-directory or full-entity clone.
    private sealed class WorkRow
    {
        internal ObserverHandle Observer;
        internal bool HasMutation;
        internal bool DirectoryTouched;
        internal bool ReadTouched;
        internal StaticObserverCellDirectory.PreparedHostMutation Mutation;
        internal readonly List<StaticViewCellChange> ViewChanges = new();
        internal readonly HashSet<StaticMembershipDelta> MemberSet = new();
        internal readonly HashSet<StaticKey> AddedKeys = new();
        internal readonly List<StaticMembershipDelta> MemberChanges = new();
        internal readonly HashSet<StaticKey> Affected = new();
        internal readonly Dictionary<StaticKey, StaticContributionCounts> Reduced = new();
        internal readonly Dictionary<StaticKey, StaticContributionCounts> Before = new();
        internal readonly List<StaticKey> Keys = new();

        internal void Clear()
        {
            Observer = default;
            HasMutation = false;
            DirectoryTouched = false;
            ReadTouched = false;
            Mutation = default;
            ViewChanges.Clear();
            MemberSet.Clear();
            AddedKeys.Clear();
            MemberChanges.Clear();
            Affected.Clear();
            Reduced.Clear();
            Before.Clear();
            Keys.Clear();
        }
    }
}

/// <summary>同一实际观察者的非空静态净变化；版本由统一世界在真实成功后提供。</summary>
internal readonly struct StaticObserverChangeBatch
{
    private readonly List<StaticZoneChange> changes;
    private readonly int start;
    private readonly int count;

    internal StaticObserverChangeBatch(ObserverHandle observer, List<StaticZoneChange> changes, int start, int count)
    {
        Observer = observer;
        this.changes = changes;
        this.start = start;
        this.count = count;
    }

    internal ObserverHandle Observer { get; }

    /// <summary>自统一事务完成直到宿主所有已提交回调结束，借用同一平坦净差缓冲。</summary>
    internal ReadOnlySpan<StaticZoneChange> Changes => CollectionsMarshal.AsSpan(changes).Slice(start, count);
}
