using System;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using System.Runtime.CompilerServices;
using System.Runtime.ExceptionServices;
using WorldSpatial.V1.Contracts;
using WorldSpatial.V1.Ports;

// 仅允许真实A23/A24宿主消费内部提交账及已物化订阅格。
[assembly: InternalsVisibleTo("WorldSpatial.A23")]
[assembly: InternalsVisibleTo("WorldSpatial.A24")]

namespace WorldSpatial.V1.ObserverSubscriptions;

/// <summary>单世界单写者的观察者独立订阅登记；维护每观察者互斥 V/U、成员关系与区带，不存全局可见位。</summary>
public sealed class ObserverSubscriptionRegistry
{
    private readonly WorldSession owner;
    private readonly double cellWidth;
    private readonly IndexLayer layer;
    private readonly ICellMemberSource memberSource;
    private readonly Func<EntityHandle, bool> isLiveEntity;
    private readonly List<ObserverSlot> slots = new();
    private readonly List<int> freeSlots = new();
    private readonly List<EntityHandle> readBuffer = new();
    private readonly Dictionary<int, long> generationWatermarks = new();
    private readonly Dictionary<int, ObserverSlot> slotUndo = new();
    private readonly List<(int Index, bool Added)> freeUndo = new();
    private readonly Dictionary<ObserverSlot, long> slotVersionUndo = new();
    private readonly Dictionary<(ObserverSlot Slot, CellKey Cell), CellUndo> cellUndo = new();
    private readonly Dictionary<(HashSet<EntityHandle> Members, EntityHandle Entity), bool> memberUndo = new();
    private readonly Dictionary<(ObserverSlot Slot, EntityHandle Entity), RecordUndo> recordUndo = new();
    private readonly List<PendingNotice> pendingNotices = new();
    private int observerCount;
    private bool scopeActive;
    private bool completing;
    private int oldSlotCount;
    private int oldObserverCount;
    private long oldVersion;
    private long oldCellMemberReads;
    private long oldFullRebuilds;
    private long oldBatchCount;

    /// <summary>绑定本世界会话、粗格宽/层、格成员只读源及实体存活判定；无效构造参数立即拒绝。</summary>
    public ObserverSubscriptionRegistry(WorldSession owner, double cellWidth, ICellMemberSource memberSource,
        Func<EntityHandle, bool> isLiveEntity, IndexLayer layer = IndexLayer.Coarse)
    {
        if (owner.WorldId <= 0 || owner.SessionId <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(owner));
        }
        if (!double.IsFinite(cellWidth) || cellWidth <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(cellWidth));
        }
        this.memberSource = memberSource ?? throw new ArgumentNullException(nameof(memberSource));
        this.isLiveEntity = isLiveEntity ?? throw new ArgumentNullException(nameof(isLiveEntity));
        this.owner = owner;
        this.cellWidth = cellWidth;
        this.layer = layer;
    }

    public WorldSession Owner => owner;
    public double CellWidth => cellWidth;
    public IndexLayer Layer => layer;
    public int ObserverCount => observerCount;
    /// <summary>模块已提交状态版本；任何实际改变 V/U、成员计数或观察者集合的成功操作递增。</summary>
    public long Version { get; private set; }
    /// <summary>向成员源读取单格的累计次数，用于证明静止视域无格读。</summary>
    public long CellMemberReads { get; private set; }
    /// <summary>本观察者局部全量重建的累计次数。</summary>
    public long FullRebuilds { get; private set; }
    /// <summary>已产生净区带批次的累计次数。</summary>
    public long BatchCount { get; private set; }

    public event ObserverZoneBatchHandler? BatchCommitted;

    /// <summary>在宿主联合写事务中只记录真实首写，不复制未触及的槽、桶或实体。</summary>
    internal void BeginCommitScope()
    {
        if (scopeActive || completing)
        {
            throw new InvalidOperationException("观察者订阅事务当前不可开始。");
        }
        scopeActive = true;
        oldSlotCount = slots.Count;
        oldObserverCount = observerCount;
        oldVersion = Version;
        oldCellMemberReads = CellMemberReads;
        oldFullRebuilds = FullRebuilds;
        oldBatchCount = BatchCount;
    }

    /// <summary>宿主整体成功后释放撤销账；任何观察者事件均发生在已提交之后。</summary>
    private bool deferNotices;
    internal void OpenNotices()
    {
        if (deferNotices || scopeActive || completing) throw new InvalidOperationException("Invalid notification boundary.");
        deferNotices = true;
    }

    internal void FlushNotices()
    {
        if (!deferNotices)
        {
            throw new InvalidOperationException("没有待完成的观察者订阅事务。");
        }
        deferNotices = false;
        completing = true;
        Exception? firstError = null;
        try
        {
            foreach (PendingNotice notice in pendingNotices)
            {
#if C2_ATOMIC_TEST
                global::WorldSpatial.V1.Contracts.X07StructureDiagnostics.Count("New.Visit.Local.ObserverSubscriptionRegistry.106", 1);
#endif
                if (!TryResolveAlive(notice.Observer, out _))
                {
                    continue;
                }
                try
                {
                    Notify(notice.Observer, notice.Version, notice.Changes);
                }
                catch (Exception error)
                {
                    firstError ??= error;
                }
            }
        }
        finally
        {
            pendingNotices.Clear();
            completing = false;
        }
        if (firstError is not null)
        {
            ExceptionDispatchInfo.Capture(firstError).Throw();
        }
    }

    internal void CompleteCommitScope()
    {
        if (!scopeActive)
        {
            throw new InvalidOperationException("没有待完成的观察者订阅事务。");
        }
        ResetUndo();
        completing = true;
        Exception? firstError = null;
        try
        {
            foreach (PendingNotice notice in pendingNotices)
            {
#if C2_ATOMIC_TEST
                global::WorldSpatial.V1.Contracts.X07StructureDiagnostics.Count("New.Visit.Local.ObserverSubscriptionRegistry.106", 1);
#endif
                if (!TryResolveAlive(notice.Observer, out _))
                {
                    continue;
                }
                try
                {
                    Notify(notice.Observer, notice.Version, notice.Changes);
                }
                catch (Exception error)
                {
                    firstError ??= error;
                }
            }
        }
        finally
        {
            pendingNotices.Clear();
            completing = false;
        }
        if (firstError is not null)
        {
            ExceptionDispatchInfo.Capture(firstError).Throw();
        }
    }

    /// <summary>恢复实际变动的槽引用、关注格、成员、命中数和计数；已发代次水位不回拨。</summary>
    internal void RollbackCommitScope()
    {
        if (!scopeActive)
        {
            return;
        }
        foreach (KeyValuePair<(HashSet<EntityHandle> Members, EntityHandle Entity), bool> item in memberUndo)
        {
#if C2_ATOMIC_TEST
            global::WorldSpatial.V1.Contracts.X07StructureDiagnostics.Count("New.Visit.Entity.ObserverSubscriptionRegistry.140", 1);
#endif
            if (item.Value)
            {
                item.Key.Members.Add(item.Key.Entity);
            }
            else
            {
                item.Key.Members.Remove(item.Key.Entity);
            }
        }
        foreach (KeyValuePair<(ObserverSlot Slot, EntityHandle Entity), RecordUndo> item in recordUndo)
        {
#if C2_ATOMIC_TEST
            global::WorldSpatial.V1.Contracts.X07StructureDiagnostics.Count("New.Visit.Observer.ObserverSubscriptionRegistry.151", 1);
#endif
            if (item.Value.Exists)
            {
                item.Key.Slot.Records[item.Key.Entity] = item.Value.Hits;
            }
            else
            {
                item.Key.Slot.Records.Remove(item.Key.Entity);
            }
        }
        foreach (KeyValuePair<(ObserverSlot Slot, CellKey Cell), CellUndo> item in cellUndo)
        {
#if C2_ATOMIC_TEST
            global::WorldSpatial.V1.Contracts.X07StructureDiagnostics.Count("New.Visit.Observer.ObserverSubscriptionRegistry.162", 1);
#endif
            ObserverSlot slot = item.Key.Slot;
            CellKey cell = item.Key.Cell;
            if (item.Value.Members is null)
            {
                slot.CellMembers.Remove(cell);
            }
            else
            {
                slot.CellMembers[cell] = item.Value.Members;
            }
            RestoreCellFlag(slot.VisibleCells, cell, item.Value.Visible);
            RestoreCellFlag(slot.PreloadOnlyCells, cell, item.Value.Preload);
        }
        foreach (KeyValuePair<ObserverSlot, long> item in slotVersionUndo)
        {
#if C2_ATOMIC_TEST
            global::WorldSpatial.V1.Contracts.X07StructureDiagnostics.Count("New.Visit.Observer.ObserverSubscriptionRegistry.177", 1);
#endif
            item.Key.SubscriptionVersion = item.Value;
        }
        foreach (KeyValuePair<int, ObserverSlot> item in slotUndo)
        {
#if C2_ATOMIC_TEST
            global::WorldSpatial.V1.Contracts.X07StructureDiagnostics.Count("New.Visit.Observer.ObserverSubscriptionRegistry.181", 1);
#endif
            slots[item.Key] = item.Value;
        }
        if (slots.Count > oldSlotCount)
        {
            slots.RemoveRange(oldSlotCount, slots.Count - oldSlotCount);
        }
        for (int i = freeUndo.Count - 1; i >= 0; i--)
        {
#if C2_ATOMIC_TEST
            global::WorldSpatial.V1.Contracts.X07StructureDiagnostics.Count("New.Visit.Local.ObserverSubscriptionRegistry.189", 1);
#endif
            (int index, bool added) = freeUndo[i];
            if (added)
            {
                if (freeSlots.Count == 0 || freeSlots[^1] != index)
                {
                    throw new InvalidOperationException("观察者空槽撤销顺序不一致。");
                }
                freeSlots.RemoveAt(freeSlots.Count - 1);
            }
            else
            {
                freeSlots.Add(index);
            }
        }
        observerCount = oldObserverCount;
        Version = oldVersion;
        CellMemberReads = oldCellMemberReads;
        FullRebuilds = oldFullRebuilds;
        BatchCount = oldBatchCount;
        pendingNotices.Clear();
        ResetUndo();
    }

    private static void RestoreCellFlag(HashSet<CellKey> cells, CellKey cell, bool oldValue)
    {
        if (oldValue)
        {
            cells.Add(cell);
        }
        else
        {
            cells.Remove(cell);
        }
    }

    private void ResetUndo()
    {
        scopeActive = false;
        slotUndo.Clear();
        freeUndo.Clear();
        slotVersionUndo.Clear();
        cellUndo.Clear();
        memberUndo.Clear();
        recordUndo.Clear();
    }

    private void StoreSlot(int index, ObserverSlot slot)
    {
        if (index < slots.Count)
        {
            if (scopeActive && index < oldSlotCount)
            {
#if C2_ATOMIC_TEST
                if (slotUndo.TryAdd(index, slots[index]))
                {
                    global::WorldSpatial.V1.Contracts.X07StructureDiagnostics.Count("New.Journal.ObserverSlot", 1);
                }
#else
                slotUndo.TryAdd(index, slots[index]);
#endif
            }
            slots[index] = slot;
        }
        else
        {
            slots.Add(slot);
        }
    }

    private int TakeFreeSlot()
    {
        int index = freeSlots[^1];
        if (scopeActive)
        {
            freeUndo.Add((index, false));
#if C2_ATOMIC_TEST
            global::WorldSpatial.V1.Contracts.X07StructureDiagnostics.Count("New.Journal.ObserverFree", 1);
#endif
        }
        freeSlots.RemoveAt(freeSlots.Count - 1);
        return index;
    }

    private void ReturnFreeSlot(int index)
    {
        freeSlots.EnsureCapacity(freeSlots.Count + 1);
        if (scopeActive)
        {
            freeUndo.Add((index, true));
#if C2_ATOMIC_TEST
            global::WorldSpatial.V1.Contracts.X07StructureDiagnostics.Count("New.Journal.ObserverFree", 1);
#endif
        }
        freeSlots.Add(index);
    }

    private void RememberCell(ObserverSlot slot, CellKey cell)
    {
        if (scopeActive && !cellUndo.ContainsKey((slot, cell)))
        {
            slot.CellMembers.TryGetValue(cell, out HashSet<EntityHandle>? members);
            cellUndo.Add((slot, cell), new CellUndo(members, slot.VisibleCells.Contains(cell), slot.PreloadOnlyCells.Contains(cell)));
#if C2_ATOMIC_TEST
            global::WorldSpatial.V1.Contracts.X07StructureDiagnostics.Count("New.Journal.ObserverCell", 1);
#endif
        }
    }

    private void RememberMember(HashSet<EntityHandle> members, EntityHandle entity, bool oldValue)
    {
        if (scopeActive)
        {
#if C2_ATOMIC_TEST
            if (memberUndo.TryAdd((members, entity), oldValue))
            {
                global::WorldSpatial.V1.Contracts.X07StructureDiagnostics.Count("New.Journal.ObserverMember", 1);
            }
#else
            memberUndo.TryAdd((members, entity), oldValue);
#endif
        }
    }

    private void RememberRecord(ObserverSlot slot, EntityHandle entity)
    {
        if (scopeActive && !recordUndo.ContainsKey((slot, entity)))
        {
            bool exists = slot.Records.TryGetValue(entity, out EntityHits hits);
            recordUndo.Add((slot, entity), new RecordUndo(exists, hits));
#if C2_ATOMIC_TEST
            global::WorldSpatial.V1.Contracts.X07StructureDiagnostics.Count("New.Journal.ObserverRecord", 1);
#endif
        }
    }

    private void AdvanceSubscriptionVersion(ObserverSlot slot)
    {
        if (scopeActive)
        {
#if C2_ATOMIC_TEST
            if (slotVersionUndo.TryAdd(slot, slot.SubscriptionVersion))
            {
                global::WorldSpatial.V1.Contracts.X07StructureDiagnostics.Count("New.Journal.ObserverVersion", 1);
            }
#else
            slotVersionUndo.TryAdd(slot, slot.SubscriptionVersion);
#endif
        }
        slot.SubscriptionVersion++;
    }

    /// <summary>按视域注册独立观察者并建立首订快照；输入非法返回默认柄，建立快照不发净变化批次。</summary>
    public ObserverHandle RegisterObserver(ViewSpec view)
    {
        if (!SubscriptionCellResolver.TryResolveView(view, cellWidth, layer, out SubscriptionCellSet? cells) || cells is null)
        {
            return default;
        }
        return RegisterCells(cells);
    }

    /// <summary>按已知可见/预载格集合注册观察者；V 优先，首订快照建立不发净变化批次。</summary>
    public ObserverHandle RegisterObserver(ReadOnlySpan<CellKey> visibleCells, ReadOnlySpan<CellKey> preloadCells)
    {
        return RegisterCells(SubscriptionCellResolver.ResolveKnownSets(visibleCells, preloadCells));
    }

    /// <summary>更新观察者视域；相同格集合不读格不升版本，变化按格差处理并发出至多一条净区带批次。</summary>
    public SubscriptionUpdateResult UpdateObserver(ObserverHandle observer, ViewSpec view)
    {
        if (!TryResolveAlive(observer, out ObserverSlot? slot))
        {
            return new SubscriptionUpdateResult(WriteStatus.InvalidHandle, SubscriptionDiff.Empty);
        }
        if (!SubscriptionCellResolver.TryResolveView(view, cellWidth, layer, out SubscriptionCellSet? cells) || cells is null)
        {
            return new SubscriptionUpdateResult(WriteStatus.InvalidInput, SubscriptionDiff.Empty);
        }
        return ApplyCells(slot, cells);
    }

    /// <summary>用已知格集合更新观察者 V/U；成功返回本次新旧订阅差，失败不改变观察者状态。</summary>
    public SubscriptionUpdateResult UpdateObserver(ObserverHandle observer, ReadOnlySpan<CellKey> visibleCells, ReadOnlySpan<CellKey> preloadCells)
    {
        if (!TryResolveAlive(observer, out ObserverSlot? slot))
        {
            return new SubscriptionUpdateResult(WriteStatus.InvalidHandle, SubscriptionDiff.Empty);
        }
        return ApplyCells(slot, SubscriptionCellResolver.ResolveKnownSets(visibleCells, preloadCells));
    }

    /// <summary>A24 apply只消费prepare的互斥格，保持原已发布观察者身份校验和增量订阅逻辑。</summary>
    internal SubscriptionUpdateResult UpdateObserver(ObserverHandle observer, SubscriptionCellSet cells)
    {
        if (!TryResolveAlive(observer, out ObserverSlot? slot))
        {
            return new SubscriptionUpdateResult(WriteStatus.InvalidHandle, SubscriptionDiff.Empty);
        }
        return ApplyCells(slot, cells);
    }

    /// <summary>从当前成员源仅全量重建本观察者的局部订阅与计数，不扫描其他格/观察者；产生净区带批次。</summary>
    public WriteStatus RebuildObserver(ObserverHandle observer)
    {
        if (!TryResolveAlive(observer, out ObserverSlot? slot))
        {
            return WriteStatus.InvalidHandle;
        }
        Dictionary<CellKey, HashSet<EntityHandle>> fresh = new();
        foreach (CellKey cell in slot.VisibleCells)
        {
#if C2_ATOMIC_TEST
            global::WorldSpatial.V1.Contracts.X07StructureDiagnostics.Count("Legacy.Visit.Slot.ObserverSubscriptionRegistry.367", 1);
#endif
            fresh.Add(cell, ReadCellMembers(cell));
        }
        foreach (CellKey cell in slot.PreloadOnlyCells)
        {
#if C2_ATOMIC_TEST
            global::WorldSpatial.V1.Contracts.X07StructureDiagnostics.Count("Legacy.Visit.Slot.ObserverSubscriptionRegistry.371", 1);
#endif
            fresh.Add(cell, ReadCellMembers(cell));
        }
        Dictionary<EntityHandle, EntityHits> rebuilt = new();
        foreach (CellKey cell in slot.VisibleCells)
        {
#if C2_ATOMIC_TEST
            global::WorldSpatial.V1.Contracts.X07StructureDiagnostics.Count("Legacy.Visit.Slot.ObserverSubscriptionRegistry.376", 1);
#endif
            foreach (EntityHandle entity in fresh[cell])
            {
#if C2_ATOMIC_TEST
                global::WorldSpatial.V1.Contracts.X07StructureDiagnostics.Count("Legacy.Visit.Entity.ObserverSubscriptionRegistry.378", 1);
#endif
                rebuilt.TryGetValue(entity, out EntityHits hits);
                hits.VisibleHits++;
                rebuilt[entity] = hits;
            }
        }
        foreach (CellKey cell in slot.PreloadOnlyCells)
        {
#if C2_ATOMIC_TEST
            global::WorldSpatial.V1.Contracts.X07StructureDiagnostics.Count("Legacy.Visit.Slot.ObserverSubscriptionRegistry.385", 1);
#endif
            foreach (EntityHandle entity in fresh[cell])
            {
#if C2_ATOMIC_TEST
                global::WorldSpatial.V1.Contracts.X07StructureDiagnostics.Count("Legacy.Visit.Entity.ObserverSubscriptionRegistry.387", 1);
#endif
                rebuilt.TryGetValue(entity, out EntityHits hits);
                hits.PreloadHits++;
                rebuilt[entity] = hits;
            }
        }
        Dictionary<EntityHandle, Zone> before = new();
        foreach (EntityHandle entity in slot.Records.Keys)
        {
#if C2_ATOMIC_TEST
            global::WorldSpatial.V1.Contracts.X07StructureDiagnostics.Count("Legacy.Visit.Slot.ObserverSubscriptionRegistry.395", 1);
#endif
            before[entity] = ZoneOfSlot(slot, entity);
        }
        foreach (EntityHandle entity in rebuilt.Keys)
        {
#if C2_ATOMIC_TEST
            global::WorldSpatial.V1.Contracts.X07StructureDiagnostics.Count("Legacy.Visit.Entity.ObserverSubscriptionRegistry.399", 1);
#endif
            if (!before.ContainsKey(entity))
            {
                before[entity] = Zone.Hidden;
            }
        }
        ObserverSlot replacement = new(slot.Handle, slot.Generation)
        {
            Alive = true,
            SubscriptionVersion = slot.SubscriptionVersion + 1
        };
        replacement.VisibleCells.UnionWith(slot.VisibleCells);
        replacement.PreloadOnlyCells.UnionWith(slot.PreloadOnlyCells);
        replacement.CellMembers = fresh;
        replacement.Records = rebuilt;
        StoreSlot(slot.Handle.Slot, replacement);
        Version++;
        FullRebuilds++;
        ZoneChange[] changes = BuildNetChanges(replacement, before);
        Notify(replacement.Handle, replacement.SubscriptionVersion, changes);
        return WriteStatus.Queued;
    }

    /// <summary>应用一批格成员关系增删；仅影响订阅对应格的观察者，每个有净变化观察者最多收到一条批次。</summary>
    public WriteStatus ApplyMemberChanges(ReadOnlySpan<CellMembershipChange> changes)
    {
        return ApplyMemberChangesCore<object?>(changes, null, null, null, out _);
    }

    /// <summary>全量校验并更新成员。仅宿主的逐行对应副本可在核对两端订阅后按原序压缩。</summary>
    internal WriteStatus ApplyMemberChangesCore<TSource>(ReadOnlySpan<CellMembershipChange> changes, List<CellDelta>? dispatchRows,
        TSource source, Func<TSource, ObserverHandle, (IReadOnlyList<CellKey> Visible, IReadOnlyList<CellKey> Preload)?>? readPrevious,
        out int kept)
    {
        kept = changes.Length;
        if (changes.IsEmpty)
        {
            return WriteStatus.Queued;
        }
        for (int i = 0; i < changes.Length; i++)
        {
#if C2_ATOMIC_TEST
            global::WorldSpatial.V1.Contracts.X07StructureDiagnostics.Count("Legacy.Visit.Local.ObserverSubscriptionRegistry.430", 1);
#endif
            if (!IsOwnedWellFormed(changes[i].Entity))
            {
                return WriteStatus.InvalidHandle;
            }
        }
        // 首次遇到订阅外的行才核对。任何缺柄、落版或同数异键都保留完整副本。
        bool SubscriptionsMatch(int rowCount)
        {
            if (readPrevious == null)
            {
                return false;
            }
            // 读取局部快照也会复制并排序成员。格键和常驻关系比输入行还多时保留全量路径。
            long remaining = rowCount;
            foreach (ObserverSlot slot in slots)
            {
                if (!slot.Alive)
                {
                    continue;
                }
                remaining -= slot.VisibleCells.Count;
                remaining -= slot.PreloadOnlyCells.Count;
                if (remaining < slot.Records.Count)
                {
                    return false;
                }
                foreach (KeyValuePair<CellKey, HashSet<EntityHandle>> cell in slot.CellMembers)
                {
                    remaining -= cell.Value.Count;
                    if (remaining < 0)
                    {
                        return false;
                    }
                }
            }
            int checkedCount = 0;
            for (int index = 0; index < slots.Count; index++)
            {
                ObserverSlot slot = slots[index];
                if (!slot.Alive)
                {
                    continue;
                }
                if (slot.Handle.Slot != index || !TryResolveAlive(slot.Handle, out _))
                {
                    return false;
                }
                var previous = readPrevious(source, slot.Handle);
                if (!previous.HasValue || !slot.VisibleCells.SetEquals(previous.Value.Visible)
                    || !slot.PreloadOnlyCells.SetEquals(previous.Value.Preload))
                {
                    return false;
                }
                checkedCount++;
            }
            return checkedCount == observerCount;
        }

        Dictionary<int, Dictionary<EntityHandle, Zone>> beforeBySlot = new();
        bool anyChanged = false;
        for (int i = 0; i < changes.Length; i++)
        {
#if C2_ATOMIC_TEST
            global::WorldSpatial.V1.Contracts.X07StructureDiagnostics.Count("Legacy.Visit.Local.ObserverSubscriptionRegistry.439", 1);
#endif
            CellMembershipChange change = changes[i];
            bool subscribed = false;
            for (int slotIndex = 0; slotIndex < slots.Count; slotIndex++)
            {
#if C2_ATOMIC_TEST
                global::WorldSpatial.V1.Contracts.X07StructureDiagnostics.Count("Legacy.Scan.ObserverSlots.A13", 1);
#endif
                ObserverSlot slot = slots[slotIndex];
                if (!slot.Alive || (!slot.VisibleCells.Contains(change.Cell) && !slot.PreloadOnlyCells.Contains(change.Cell)))
                {
                    continue;
                }
                subscribed = true;
                if (!beforeBySlot.TryGetValue(slotIndex, out Dictionary<EntityHandle, Zone>? before))
                {
                    before = new Dictionary<EntityHandle, Zone>();
                    beforeBySlot.Add(slotIndex, before);
                }
                if (ApplyMemberChange(slot, change, before))
                {
                    anyChanged = true;
                }
                else if (before.Count == 0)
                {
                    beforeBySlot.Remove(slotIndex);
                }
            }
            if (dispatchRows != null)
            {
                if (kept == changes.Length && !subscribed)
                {
                    if (SubscriptionsMatch(changes.Length))
                    {
                        kept = i;
                    }
                    else
                    {
                        dispatchRows = null;
                    }
                }
                else if (subscribed && kept < i)
                {
                    dispatchRows[kept++] = dispatchRows[i];
                }
            }
        }
        if (!anyChanged)
        {
            return WriteStatus.Queued;
        }
        Version++;
        int[] indices = new int[beforeBySlot.Count];
        beforeBySlot.Keys.CopyTo(indices, 0);
#if C2_ATOMIC_TEST
        global::WorldSpatial.V1.Contracts.X07StructureDiagnostics.Count("Legacy.Copy.A13AffectedSlots", indices.Length);
#endif
        Array.Sort(indices);
        foreach (int slotIndex in indices)
        {
#if C2_ATOMIC_TEST
            global::WorldSpatial.V1.Contracts.X07StructureDiagnostics.Count("Legacy.Visit.Observer.ObserverSubscriptionRegistry.472", 1);
#endif
            ObserverSlot slot = slots[slotIndex];
            ZoneChange[] changesOut = BuildNetChanges(slot, beforeBySlot[slotIndex]);
            Notify(slot.Handle, slot.SubscriptionVersion, changesOut);
        }
        return WriteStatus.Queued;
    }

    /// <summary>销毁观察者并清除其 V/U 与本地成员记录；不影响其他观察者或成员源，旧柄永久失效。</summary>
    public WriteStatus RemoveObserver(ObserverHandle observer)
    {
        if (!TryResolveAlive(observer, out ObserverSlot? slot))
        {
            return WriteStatus.InvalidHandle;
        }
        int index = observer.Slot;
        StoreSlot(index, new ObserverSlot(slot.Handle, slot.Generation));
        ReturnFreeSlot(index);
        observerCount--;
        Version++;
        return WriteStatus.Queued;
    }

    /// <summary>为待提交观察者登记预留不与现有活体冲突的稳定句柄；提交前对查询保持无效。</summary>
    public ObserverHandle ReserveObserverHandle()
    {
        int index = slots.Count;
        while (freeSlots.Count > 0)
        {
#if C2_ATOMIC_TEST
            global::WorldSpatial.V1.Contracts.X07StructureDiagnostics.Count("New.Visit.Slot.ObserverSubscriptionRegistry.500", 1);
#endif
            int candidate = TakeFreeSlot();
            if (GetGenerationWatermark(candidate) < long.MaxValue)
            {
                index = candidate;
                break;
            }
        }
        // 已烧尽且从回滚中释放的尾槽永久保留空占位，不能重新发出旧代。
        while (GetGenerationWatermark(index) == long.MaxValue)
        {
#if C2_ATOMIC_TEST
            global::WorldSpatial.V1.Contracts.X07StructureDiagnostics.Count("New.Visit.Local.ObserverSubscriptionRegistry.510", 1);
#endif
            ObserverHandle exhausted = new(owner, index, long.MaxValue);
            StoreSlot(index, new ObserverSlot(exhausted, long.MaxValue));
            index = slots.Count;
        }
        long generation = GetGenerationWatermark(index) + 1;
        generationWatermarks[index] = generation;
        ObserverHandle handle = new(owner, index, generation);
        StoreSlot(index, new ObserverSlot(handle, generation) { Reserved = true });
        return handle;
    }

    private long GetGenerationWatermark(int index)
    {
        if (generationWatermarks.TryGetValue(index, out long generation))
        {
            return generation;
        }
        return index < slots.Count ? slots[index].Generation : 0;
    }

    /// <summary>以当前已提交成员快照完成预留观察者的首订登记；无效或已释放的预留句柄返回 InvalidHandle。</summary>
    public WriteStatus CommitReservedObserver(ObserverHandle handle, ViewSpec view)
    {
        if (!TryResolveReserved(handle, out ObserverSlot? slot) || slot is null)
        {
            return WriteStatus.InvalidHandle;
        }
        if (!SubscriptionCellResolver.TryResolveView(view, cellWidth, layer, out SubscriptionCellSet? cells) || cells is null)
        {
            return WriteStatus.InvalidInput;
        }
        return InstallReservedCells(slot, cells);
    }

    /// <summary>A24 apply用prepare已物化的互斥格完成原预留登记，不再次调用外部视域分类器。</summary>
    internal WriteStatus CommitReservedObserver(ObserverHandle handle, SubscriptionCellSet cells)
    {
        if (!TryResolveReserved(handle, out ObserverSlot? slot) || slot is null)
        {
            return WriteStatus.InvalidHandle;
        }
        return InstallReservedCells(slot, cells);
    }

    private WriteStatus InstallReservedCells(ObserverSlot slot, SubscriptionCellSet cells)
    {
        Dictionary<CellKey, HashSet<EntityHandle>> cellMembers = new();
        Dictionary<EntityHandle, EntityHits> records = new();
        foreach (CellKey cell in cells.VisibleSet)
        {
#if C2_ATOMIC_TEST
            global::WorldSpatial.V1.Contracts.X07StructureDiagnostics.Count("Legacy.Visit.Cell.ObserverSubscriptionRegistry.560", 1);
#endif
            HashSet<EntityHandle> members = ReadCellMembers(cell);
            cellMembers.Add(cell, members);
            foreach (EntityHandle entity in members)
            {
#if C2_ATOMIC_TEST
                global::WorldSpatial.V1.Contracts.X07StructureDiagnostics.Count("Legacy.Visit.Entity.ObserverSubscriptionRegistry.564", 1);
#endif
                records.TryGetValue(entity, out EntityHits hits);
                hits.VisibleHits++;
                records[entity] = hits;
            }
        }
        foreach (CellKey cell in cells.PreloadOnlySet)
        {
#if C2_ATOMIC_TEST
            global::WorldSpatial.V1.Contracts.X07StructureDiagnostics.Count("Legacy.Visit.Cell.ObserverSubscriptionRegistry.571", 1);
#endif
            HashSet<EntityHandle> members = ReadCellMembers(cell);
            cellMembers.Add(cell, members);
            foreach (EntityHandle entity in members)
            {
#if C2_ATOMIC_TEST
                global::WorldSpatial.V1.Contracts.X07StructureDiagnostics.Count("Legacy.Visit.Entity.ObserverSubscriptionRegistry.575", 1);
#endif
                records.TryGetValue(entity, out EntityHits hits);
                hits.PreloadHits++;
                records[entity] = hits;
            }
        }
        ObserverSlot replacement = new(slot.Handle, slot.Generation)
        {
            Alive = true,
            SubscriptionVersion = 1,
            CellMembers = cellMembers,
            Records = records
        };
        replacement.VisibleCells.UnionWith(cells.VisibleSet);
        replacement.PreloadOnlyCells.UnionWith(cells.PreloadOnlySet);
        StoreSlot(slot.Handle.Slot, replacement);
        observerCount++;
        Version++;
        return WriteStatus.Queued;
    }

    /// <summary>释放尚未提交的预留句柄；已发世代保留耗尽，不回收给旧柄。</summary>
    public void ReleaseReservedObserver(ObserverHandle handle)
    {
        if (!TryResolveReserved(handle, out ObserverSlot? slot) || slot is null)
        {
            return;
        }
        int index = handle.Slot;
        StoreSlot(index, new ObserverSlot(slot.Handle, slot.Generation));
        ReturnFreeSlot(index);
    }

    private bool TryResolveReserved(ObserverHandle observer, [NotNullWhen(true)] out ObserverSlot? slot)
    {
        if (observer.Owner == owner && observer.Slot >= 0 && observer.Slot < slots.Count && observer.Generation > 0)
        {
            ObserverSlot candidate = slots[observer.Slot];
            if (!candidate.Alive && candidate.Reserved && candidate.Handle == observer)
            {
                slot = candidate;
                return true;
            }
        }
        slot = null;
        return false;
    }

    /// <summary>宿主精判仅校验观察者身份，不生成订阅格快照。</summary>
    internal bool IsAlive(ObserverHandle observer)
    {
        return TryResolveAlive(observer, out _);
    }

    /// <summary>读取缺陷观察者当前互斥 V/U 快照副本；失效或非本世界观察者返回 false。</summary>
    public bool TryGetSubscription(ObserverHandle observer, [NotNullWhen(true)] out SubscriptionSnapshot? snapshot)
    {
        if (!TryResolveAlive(observer, out ObserverSlot? slot))
        {
            snapshot = null;
            return false;
        }
        HashSet<CellKey> visible = new(slot.VisibleCells);
#if C2_ATOMIC_TEST
        global::WorldSpatial.V1.Contracts.X07StructureDiagnostics.Count("Legacy.Copy.A13VisibleCells", visible.Count);
#endif
        HashSet<CellKey> preload = new(slot.PreloadOnlyCells);
#if C2_ATOMIC_TEST
        global::WorldSpatial.V1.Contracts.X07StructureDiagnostics.Count("Legacy.Copy.A13PreloadCells", preload.Count);
#endif
        snapshot = new SubscriptionSnapshot(slot.SubscriptionVersion, new SubscriptionCellSet(visible, preload));
        return true;
    }

    /// <summary>只读该观察者本方的粗区带：失效/异世界/死体 NotFound，有效无记录 Hidden，否则本方 V/U 命中结果。</summary>
    public Zone GetState(ObserverHandle observer, EntityHandle entity)
    {
        if (!TryResolveAlive(observer, out ObserverSlot? slot))
        {
            return Zone.NotFound;
        }
        if (!IsOwnedWellFormed(entity) || !isLiveEntity(entity))
        {
            return Zone.NotFound;
        }
        return ZoneOfSlot(slot, entity);
    }

    /// <summary>读取本观察者 Visible 实体；容量不足返回 Required 且不改目标，不扫描世界或其他观察者。</summary>
    public ReadCount GetVisible(ObserverHandle observer, Span<EntityHandle> destination)
    {
        return ReadZone(observer, destination, Zone.Visible);
    }

    /// <summary>读取本观察者仅 Preload 实体（排除 Visible）；容量不足返回 Required 且不改目标。</summary>
    public ReadCount GetPreload(ObserverHandle observer, Span<EntityHandle> destination)
    {
        return ReadZone(observer, destination, Zone.Preload);
    }

    private ObserverHandle RegisterCells(SubscriptionCellSet cells)
    {
        ObserverHandle handle = ReserveObserverHandle();
        try
        {
            if (CommitReservedObserver(handle, cells) == WriteStatus.Queued)
            {
                return handle;
            }
            ReleaseReservedObserver(handle);
            return default;
        }
        catch
        {
            ReleaseReservedObserver(handle);
            throw;
        }
    }

    private SubscriptionUpdateResult ApplyCells(ObserverSlot slot, SubscriptionCellSet next)
    {
        List<SubscriptionCellDelta> diff = BuildDiff(slot, next);
        if (diff.Count == 0)
        {
            return new SubscriptionUpdateResult(WriteStatus.Queued, SubscriptionDiff.Empty);
        }
        Dictionary<CellKey, HashSet<EntityHandle>> incoming = new();
        foreach (SubscriptionCellDelta delta in diff)
        {
#if C2_ATOMIC_TEST
            global::WorldSpatial.V1.Contracts.X07StructureDiagnostics.Count("Legacy.Visit.Cell.ObserverSubscriptionRegistry.691", 1);
#endif
            if (delta.Change == SubscriptionCellChange.EnterVisible || delta.Change == SubscriptionCellChange.EnterPreload)
            {
                incoming.Add(delta.Cell, ReadCellMembers(delta.Cell));
            }
        }
        Dictionary<EntityHandle, Zone> before = new();
        foreach (SubscriptionCellDelta delta in diff)
        {
#if C2_ATOMIC_TEST
            global::WorldSpatial.V1.Contracts.X07StructureDiagnostics.Count("Legacy.Visit.Cell.ObserverSubscriptionRegistry.699", 1);
#endif
            switch (delta.Change)
            {
                case SubscriptionCellChange.EnterVisible:
                    AttachCell(slot, delta.Cell, incoming[delta.Cell], true, before);
                    break;
                case SubscriptionCellChange.LeaveVisible:
                    DetachCell(slot, delta.Cell, true, before);
                    break;
                case SubscriptionCellChange.EnterPreload:
                    AttachCell(slot, delta.Cell, incoming[delta.Cell], false, before);
                    break;
                case SubscriptionCellChange.LeavePreload:
                    DetachCell(slot, delta.Cell, false, before);
                    break;
                case SubscriptionCellChange.VisibleToPreload:
                    ConvertCell(slot, delta.Cell, true, before);
                    break;
                case SubscriptionCellChange.PreloadToVisible:
                    ConvertCell(slot, delta.Cell, false, before);
                    break;
                default:
                    throw new InvalidOperationException("Unknown subscription cell change.");
            }
        }
        AdvanceSubscriptionVersion(slot);
        Version++;
        ZoneChange[] changes = BuildNetChanges(slot, before);
        Notify(slot.Handle, slot.SubscriptionVersion, changes);
        return new SubscriptionUpdateResult(WriteStatus.Queued, new SubscriptionDiff(diff.ToArray()));
    }

    private static List<SubscriptionCellDelta> BuildDiff(ObserverSlot slot, SubscriptionCellSet next)
    {
        List<SubscriptionCellDelta> diff = new();
        foreach (CellKey cell in slot.VisibleCells)
        {
#if C2_ATOMIC_TEST
            global::WorldSpatial.V1.Contracts.X07StructureDiagnostics.Count("Legacy.Visit.Slot.ObserverSubscriptionRegistry.735", 1);
#endif
            if (next.ContainsVisible(cell))
            {
                continue;
            }
            SubscriptionCellChange change = next.ContainsPreloadOnly(cell)
                ? SubscriptionCellChange.VisibleToPreload
                : SubscriptionCellChange.LeaveVisible;
            diff.Add(new SubscriptionCellDelta(cell, change));
        }
        foreach (CellKey cell in slot.PreloadOnlyCells)
        {
#if C2_ATOMIC_TEST
            global::WorldSpatial.V1.Contracts.X07StructureDiagnostics.Count("Legacy.Visit.Slot.ObserverSubscriptionRegistry.746", 1);
#endif
            if (next.ContainsPreloadOnly(cell))
            {
                continue;
            }
            SubscriptionCellChange change = next.ContainsVisible(cell)
                ? SubscriptionCellChange.PreloadToVisible
                : SubscriptionCellChange.LeavePreload;
            diff.Add(new SubscriptionCellDelta(cell, change));
        }
        foreach (CellKey cell in next.VisibleSet)
        {
#if C2_ATOMIC_TEST
            global::WorldSpatial.V1.Contracts.X07StructureDiagnostics.Count("Legacy.Visit.Cell.ObserverSubscriptionRegistry.757", 1);
#endif
            if (!slot.VisibleCells.Contains(cell) && !slot.PreloadOnlyCells.Contains(cell))
            {
                diff.Add(new SubscriptionCellDelta(cell, SubscriptionCellChange.EnterVisible));
            }
        }
        foreach (CellKey cell in next.PreloadOnlySet)
        {
#if C2_ATOMIC_TEST
            global::WorldSpatial.V1.Contracts.X07StructureDiagnostics.Count("Legacy.Visit.Cell.ObserverSubscriptionRegistry.764", 1);
#endif
            if (!slot.VisibleCells.Contains(cell) && !slot.PreloadOnlyCells.Contains(cell))
            {
                diff.Add(new SubscriptionCellDelta(cell, SubscriptionCellChange.EnterPreload));
            }
        }
        diff.Sort(CompareCellDeltas);
        return diff;
    }

    private static int CompareCellDeltas(SubscriptionCellDelta left, SubscriptionCellDelta right)
    {
        return SubscriptionCellSet.CompareCells(left.Cell, right.Cell);
    }

    private void AttachCell(ObserverSlot slot, CellKey cell, HashSet<EntityHandle> members, bool visible, Dictionary<EntityHandle, Zone> before)
    {
        RememberCell(slot, cell);
        slot.CellMembers.Add(cell, members);
        if (visible)
        {
            slot.VisibleCells.Add(cell);
        }
        else
        {
            slot.PreloadOnlyCells.Add(cell);
        }
        foreach (EntityHandle entity in members)
        {
#if C2_ATOMIC_TEST
            global::WorldSpatial.V1.Contracts.X07StructureDiagnostics.Count("Legacy.Visit.Entity.ObserverSubscriptionRegistry.792", 1);
#endif
            if (visible)
            {
                AdjustVisible(slot, entity, 1, before);
            }
            else
            {
                AdjustPreload(slot, entity, 1, before);
            }
        }
    }

    private void DetachCell(ObserverSlot slot, CellKey cell, bool visible, Dictionary<EntityHandle, Zone> before)
    {
        RememberCell(slot, cell);
        HashSet<EntityHandle> members = slot.CellMembers[cell];
        slot.CellMembers.Remove(cell);
        if (visible)
        {
            slot.VisibleCells.Remove(cell);
        }
        else
        {
            slot.PreloadOnlyCells.Remove(cell);
        }
        foreach (EntityHandle entity in members)
        {
#if C2_ATOMIC_TEST
            global::WorldSpatial.V1.Contracts.X07StructureDiagnostics.Count("Legacy.Visit.Entity.ObserverSubscriptionRegistry.818", 1);
#endif
            if (visible)
            {
                AdjustVisible(slot, entity, -1, before);
            }
            else
            {
                AdjustPreload(slot, entity, -1, before);
            }
        }
    }

    private void ConvertCell(ObserverSlot slot, CellKey cell, bool toPreload, Dictionary<EntityHandle, Zone> before)
    {
        RememberCell(slot, cell);
        HashSet<EntityHandle> members = slot.CellMembers[cell];
        if (toPreload)
        {
            slot.VisibleCells.Remove(cell);
            slot.PreloadOnlyCells.Add(cell);
        }
        else
        {
            slot.PreloadOnlyCells.Remove(cell);
            slot.VisibleCells.Add(cell);
        }
        foreach (EntityHandle entity in members)
        {
#if C2_ATOMIC_TEST
            global::WorldSpatial.V1.Contracts.X07StructureDiagnostics.Count("Legacy.Visit.Entity.ObserverSubscriptionRegistry.845", 1);
#endif
            if (toPreload)
            {
                AdjustVisible(slot, entity, -1, before);
                AdjustPreload(slot, entity, 1, before);
            }
            else
            {
                AdjustPreload(slot, entity, -1, before);
                AdjustVisible(slot, entity, 1, before);
            }
        }
    }

    private bool ApplyMemberChange(ObserverSlot slot, CellMembershipChange change, Dictionary<EntityHandle, Zone> before)
    {
        bool visible = slot.VisibleCells.Contains(change.Cell);
        bool preload = !visible && slot.PreloadOnlyCells.Contains(change.Cell);
        if (!visible && !preload)
        {
            return false;
        }
        if (!slot.CellMembers.TryGetValue(change.Cell, out HashSet<EntityHandle>? members))
        {
            throw new InvalidOperationException("订阅格缺少对应真实成员桶。");
        }
        if (change.Added)
        {
            if (members.Contains(change.Entity))
            {
                return false;
            }
            RememberMember(members, change.Entity, false);
            if (!members.Add(change.Entity))
            {
                throw new InvalidOperationException("订阅成员新增失败。");
            }
            if (visible)
            {
                AdjustVisible(slot, change.Entity, 1, before);
            }
            else
            {
                AdjustPreload(slot, change.Entity, 1, before);
            }
            return true;
        }
        if (!members.Contains(change.Entity))
        {
            return false;
        }
        RememberMember(members, change.Entity, true);
        if (!members.Remove(change.Entity))
        {
            throw new InvalidOperationException("订阅成员删除失败。");
        }
        if (visible)
        {
            AdjustVisible(slot, change.Entity, -1, before);
        }
        else
        {
            AdjustPreload(slot, change.Entity, -1, before);
        }
        return true;
    }

    private void AdjustVisible(ObserverSlot slot, EntityHandle entity, int delta, Dictionary<EntityHandle, Zone> before)
    {
        CaptureBefore(slot, entity, before);
        RememberRecord(slot, entity);
        slot.Records.TryGetValue(entity, out EntityHits hits);
        int next = checked(hits.VisibleHits + delta);
        if (next < 0)
        {
            throw new InvalidOperationException("观察者命中数不能为负。");
        }
        hits.VisibleHits = next;
        slot.Records[entity] = hits;
    }

    private void AdjustPreload(ObserverSlot slot, EntityHandle entity, int delta, Dictionary<EntityHandle, Zone> before)
    {
        CaptureBefore(slot, entity, before);
        RememberRecord(slot, entity);
        slot.Records.TryGetValue(entity, out EntityHits hits);
        int next = checked(hits.PreloadHits + delta);
        if (next < 0)
        {
            throw new InvalidOperationException("观察者命中数不能为负。");
        }
        hits.PreloadHits = next;
        slot.Records[entity] = hits;
    }

    private static void CaptureBefore(ObserverSlot slot, EntityHandle entity, Dictionary<EntityHandle, Zone> before)
    {
        if (!before.ContainsKey(entity))
        {
            before.Add(entity, ZoneOfSlot(slot, entity));
        }
    }

    private static Zone ZoneOfSlot(ObserverSlot slot, EntityHandle entity)
    {
        if (slot.Records.TryGetValue(entity, out EntityHits hits))
        {
            if (hits.VisibleHits > 0)
            {
                return Zone.Visible;
            }
            if (hits.PreloadHits > 0)
            {
                return Zone.Preload;
            }
        }
        return Zone.Hidden;
    }

    private static Zone ZoneOfHits(EntityHits hits)
    {
        if (hits.VisibleHits > 0)
        {
            return Zone.Visible;
        }
        return hits.PreloadHits > 0 ? Zone.Preload : Zone.Hidden;
    }

    private ZoneChange[] BuildNetChanges(ObserverSlot slot, Dictionary<EntityHandle, Zone> before)
    {
        List<ZoneChange> changes = new();
        foreach (KeyValuePair<EntityHandle, Zone> pair in before)
        {
#if C2_ATOMIC_TEST
            global::WorldSpatial.V1.Contracts.X07StructureDiagnostics.Count("Legacy.Visit.Entity.ObserverSubscriptionRegistry.977", 1);
#endif
            EntityHandle entity = pair.Key;
            slot.Records.TryGetValue(entity, out EntityHits hits);
            Zone now;
            if (hits.VisibleHits > 0)
            {
                now = Zone.Visible;
            }
            else if (hits.PreloadHits > 0)
            {
                now = Zone.Preload;
            }
            else
            {
                RememberRecord(slot, entity);
                slot.Records.Remove(entity);
                now = IsOwnedLive(entity) ? Zone.Hidden : Zone.NotFound;
            }
            if (pair.Value != now)
            {
                changes.Add(new ZoneChange(entity, pair.Value, now));
            }
        }
        changes.Sort(CompareZoneChanges);
#if C2_ATOMIC_TEST
        var x07Copied = changes.ToArray();
        global::WorldSpatial.V1.Contracts.X07StructureDiagnostics.Count("Legacy.Copy.Return.ObserverSubscriptionRegistry.1002", x07Copied.Length);
        return x07Copied;
#else
        return changes.ToArray();
#endif
    }

    private static int CompareZoneChanges(ZoneChange left, ZoneChange right)
    {
        int bySlot = left.Entity.Slot.CompareTo(right.Entity.Slot);
        return bySlot != 0 ? bySlot : left.Entity.Generation.CompareTo(right.Entity.Generation);
    }

    private void Notify(ObserverHandle observer, long subscriptionVersion, ZoneChange[] changes)
    {
        if (changes.Length == 0)
        {
            return;
        }
        if (scopeActive || deferNotices)
        {
            pendingNotices.Add(new PendingNotice(observer, subscriptionVersion, changes));
#if C2_ATOMIC_TEST
            global::WorldSpatial.V1.Contracts.X07StructureDiagnostics.Count("New.Journal.ObserverNotice", 1);
#endif
            return;
        }
        BatchCount++;
        BatchCommitted?.Invoke(observer, subscriptionVersion, changes);
    }

    /// <summary>仅当宿主提供稳定且不抛异常的判活，并且目标可容纳全部记录时，跳过预先计数。</summary>
    internal ReadCount ReadZone(ObserverHandle observer, Span<EntityHandle> destination, Zone target, bool stableLiveness = false)
    {
        if (!TryResolveAlive(observer, out ObserverSlot? slot))
        {
            return new ReadCount(ReadStatus.InvalidObserver, 0, 0, Version);
        }
        bool singlePass = stableLiveness && destination.Length >= slot.Records.Count;
        int required = 0;
        if (!singlePass)
        {
            foreach (KeyValuePair<EntityHandle, EntityHits> pair in slot.Records)
            {
#if C2_ATOMIC_TEST
                global::WorldSpatial.V1.Contracts.X07StructureDiagnostics.Count("Legacy.Visit.Slot.ObserverSubscriptionRegistry.1033", 1);
#endif
                if (ZoneOfHits(pair.Value) == target && IsOwnedLive(pair.Key))
                {
                    required++;
                }
            }
            if (required > destination.Length)
            {
                return new ReadCount(ReadStatus.InsufficientCapacity, required, 0, Version);
            }
        }
        int written = 0;
        foreach (KeyValuePair<EntityHandle, EntityHits> pair in slot.Records)
        {
#if C2_ATOMIC_TEST
            global::WorldSpatial.V1.Contracts.X07StructureDiagnostics.Count("Legacy.Visit.Slot.ObserverSubscriptionRegistry.1045", 1);
#endif
            if (ZoneOfHits(pair.Value) == target && IsOwnedLive(pair.Key))
            {
                destination[written] = pair.Key;
                written++;
            }
        }
        return new ReadCount(ReadStatus.Complete, singlePass ? written : required, written, Version);
    }

    private bool TryResolveAlive(ObserverHandle observer, [NotNullWhen(true)] out ObserverSlot? slot)
    {
        if (observer.Owner == owner && observer.Slot >= 0 && observer.Slot < slots.Count && observer.Generation > 0)
        {
            ObserverSlot candidate = slots[observer.Slot];
            if (candidate.Alive && candidate.Generation == observer.Generation)
            {
                slot = candidate;
                return true;
            }
        }
        slot = null;
        return false;
    }

    private bool IsOwnedWellFormed(EntityHandle entity)
    {
        return entity.Owner == owner && entity.Slot >= 0 && entity.Generation > 0;
    }

    private bool IsOwnedLive(EntityHandle entity)
    {
        return IsOwnedWellFormed(entity) && isLiveEntity(entity);
    }

    private HashSet<EntityHandle> ReadCellMembers(CellKey cell)
    {
        readBuffer.Clear();
        memberSource.ReadCell(cell, readBuffer);
        CellMemberReads++;
        HashSet<EntityHandle> members = new();
        foreach (EntityHandle entity in readBuffer)
        {
#if C2_ATOMIC_TEST
            global::WorldSpatial.V1.Contracts.X07StructureDiagnostics.Count("Legacy.Visit.Entity.ObserverSubscriptionRegistry.1087", 1);
#endif
            if (IsOwnedWellFormed(entity))
            {
                members.Add(entity);
            }
        }
        return members;
    }

    /// <summary>单观察者槽位与本地 V/U、格成员缓存、实体命中记录。</summary>
    private sealed class ObserverSlot
    {
        public ObserverSlot(ObserverHandle handle, long generation)
        {
            Handle = handle;
            Generation = generation;
        }

        public ObserverHandle Handle { get; }
        public long Generation { get; }
        public bool Alive;
        public bool Reserved;
        public long SubscriptionVersion;
        public readonly HashSet<CellKey> VisibleCells = new();
        public readonly HashSet<CellKey> PreloadOnlyCells = new();
        public Dictionary<CellKey, HashSet<EntityHandle>> CellMembers = new();
        public Dictionary<EntityHandle, EntityHits> Records = new();
    }

    /// <summary>真实关注格首写的旧成员桶引用及互斥带。</summary>
    private readonly record struct CellUndo(HashSet<EntityHandle>? Members, bool Visible, bool Preload);

    /// <summary>真实观察者实体命中记录的首写旧值。</summary>
    private readonly record struct RecordUndo(bool Exists, EntityHits Hits);

    /// <summary>已完成的本地净区带批次，仅在联合提交完成后通知。</summary>
    private readonly record struct PendingNotice(ObserverHandle Observer, long Version, ZoneChange[] Changes);

    /// <summary>单实体的可见/预载格命中数，决定 Visible/Preload/Hidden。</summary>
    private struct EntityHits
    {
        public int VisibleHits;
        public int PreloadHits;
    }
}
