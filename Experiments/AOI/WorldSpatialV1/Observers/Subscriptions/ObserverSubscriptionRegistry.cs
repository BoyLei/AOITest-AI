using System;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using System.Runtime.CompilerServices;
using WorldSpatial.V1.Contracts;
using WorldSpatial.V1.Ports;

// 仅允许正式A24消费准备阶段已物化的内部订阅格，不扩大外部API。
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
    private int observerCount;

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
            fresh.Add(cell, ReadCellMembers(cell));
        }
        foreach (CellKey cell in slot.PreloadOnlyCells)
        {
            fresh.Add(cell, ReadCellMembers(cell));
        }
        Dictionary<EntityHandle, EntityHits> rebuilt = new();
        foreach (CellKey cell in slot.VisibleCells)
        {
            foreach (EntityHandle entity in fresh[cell])
            {
                rebuilt.TryGetValue(entity, out EntityHits hits);
                hits.VisibleHits++;
                rebuilt[entity] = hits;
            }
        }
        foreach (CellKey cell in slot.PreloadOnlyCells)
        {
            foreach (EntityHandle entity in fresh[cell])
            {
                rebuilt.TryGetValue(entity, out EntityHits hits);
                hits.PreloadHits++;
                rebuilt[entity] = hits;
            }
        }
        Dictionary<EntityHandle, Zone> before = new();
        foreach (EntityHandle entity in slot.Records.Keys)
        {
            before[entity] = ZoneOfSlot(slot, entity);
        }
        foreach (EntityHandle entity in rebuilt.Keys)
        {
            if (!before.ContainsKey(entity))
            {
                before[entity] = Zone.Hidden;
            }
        }
        slot.CellMembers.Clear();
        foreach (KeyValuePair<CellKey, HashSet<EntityHandle>> pair in fresh)
        {
            slot.CellMembers.Add(pair.Key, pair.Value);
        }
        slot.Records.Clear();
        foreach (KeyValuePair<EntityHandle, EntityHits> pair in rebuilt)
        {
            slot.Records.Add(pair.Key, pair.Value);
        }
        slot.SubscriptionVersion++;
        Version++;
        FullRebuilds++;
        ZoneChange[] changes = BuildNetChanges(slot, before);
        Notify(slot.Handle, slot.SubscriptionVersion, changes);
        return WriteStatus.Queued;
    }

    /// <summary>应用一批格成员关系增删；仅影响订阅对应格的观察者，每个有净变化观察者最多收到一条批次。</summary>
    public WriteStatus ApplyMemberChanges(ReadOnlySpan<CellMembershipChange> changes)
    {
        if (changes.IsEmpty)
        {
            return WriteStatus.Queued;
        }
        for (int i = 0; i < changes.Length; i++)
        {
            if (!IsOwnedWellFormed(changes[i].Entity))
            {
                return WriteStatus.InvalidHandle;
            }
        }
        Dictionary<int, Dictionary<EntityHandle, Zone>> beforeBySlot = new();
        bool anyChanged = false;
        for (int i = 0; i < changes.Length; i++)
        {
            CellMembershipChange change = changes[i];
            for (int slotIndex = 0; slotIndex < slots.Count; slotIndex++)
            {
                ObserverSlot slot = slots[slotIndex];
                if (!slot.Alive)
                {
                    continue;
                }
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
        }
        if (!anyChanged)
        {
            return WriteStatus.Queued;
        }
        Version++;
        int[] indices = new int[beforeBySlot.Count];
        beforeBySlot.Keys.CopyTo(indices, 0);
        Array.Sort(indices);
        foreach (int slotIndex in indices)
        {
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
        slot.Alive = false;
        slot.VisibleCells.Clear();
        slot.PreloadOnlyCells.Clear();
        slot.CellMembers.Clear();
        slot.Records.Clear();
        slot.SubscriptionVersion = 0;
        freeSlots.Add(index);
        observerCount--;
        Version++;
        return WriteStatus.Queued;
    }

    /// <summary>为待提交观察者登记预留不与现有活体冲突的稳定句柄；提交前对查询保持无效。</summary>
    public ObserverHandle ReserveObserverHandle()
    {
        int index;
        if (freeSlots.Count > 0)
        {
            int lastFree = freeSlots[^1];
            if (slots[lastFree].Generation < long.MaxValue)
            {
                index = lastFree;
                freeSlots.RemoveAt(freeSlots.Count - 1);
            }
            else
            {
                freeSlots.RemoveAt(freeSlots.Count - 1);
                index = slots.Count;
            }
        }
        else
        {
            index = slots.Count;
        }
        long generation = index < slots.Count && slots[index].Generation > 0
            ? slots[index].Generation + 1
            : 1;
        ObserverHandle handle = new ObserverHandle(owner, index, generation);
        ObserverSlot placeholder = new ObserverSlot(handle, generation) { Alive = false };
        if (index < slots.Count)
        {
            slots[index] = placeholder;
        }
        else
        {
            slots.Add(placeholder);
        }
        return handle;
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
            HashSet<EntityHandle> members = ReadCellMembers(cell);
            cellMembers.Add(cell, members);
            foreach (EntityHandle entity in members)
            {
                records.TryGetValue(entity, out EntityHits hits);
                hits.VisibleHits++;
                records[entity] = hits;
            }
        }
        foreach (CellKey cell in cells.PreloadOnlySet)
        {
            HashSet<EntityHandle> members = ReadCellMembers(cell);
            cellMembers.Add(cell, members);
            foreach (EntityHandle entity in members)
            {
                records.TryGetValue(entity, out EntityHits hits);
                hits.PreloadHits++;
                records[entity] = hits;
            }
        }
        slot.Alive = true;
        slot.SubscriptionVersion = 1;
        slot.VisibleCells.UnionWith(cells.VisibleSet);
        slot.PreloadOnlyCells.UnionWith(cells.PreloadOnlySet);
        foreach (KeyValuePair<CellKey, HashSet<EntityHandle>> pair in cellMembers)
        {
            slot.CellMembers.Add(pair.Key, pair.Value);
        }
        foreach (KeyValuePair<EntityHandle, EntityHits> pair in records)
        {
            slot.Records.Add(pair.Key, pair.Value);
        }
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
        slot.VisibleCells.Clear();
        slot.PreloadOnlyCells.Clear();
        slot.CellMembers.Clear();
        slot.Records.Clear();
        slot.SubscriptionVersion = 0;
        slot.Alive = false;
        freeSlots.Add(index);
    }

    private bool TryResolveReserved(ObserverHandle observer, [NotNullWhen(true)] out ObserverSlot? slot)
    {
        if (observer.Owner == owner && observer.Slot >= 0 && observer.Slot < slots.Count && observer.Generation > 0)
        {
            ObserverSlot candidate = slots[observer.Slot];
            if (!candidate.Alive && candidate.Handle == observer)
            {
                slot = candidate;
                return true;
            }
        }
        slot = null;
        return false;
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
        HashSet<CellKey> preload = new(slot.PreloadOnlyCells);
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
        int index;
        bool reused;
        if (freeSlots.Count > 0)
        {
            int lastFree = freeSlots[^1];
            if (slots[lastFree].Generation < long.MaxValue)
            {
                index = lastFree;
                reused = true;
            }
            else
            {
                freeSlots.RemoveAt(freeSlots.Count - 1);
                index = slots.Count;
                reused = false;
            }
        }
        else
        {
            index = slots.Count;
            reused = false;
        }
        long generation = reused ? slots[index].Generation + 1 : 1;
        Dictionary<CellKey, HashSet<EntityHandle>> cellMembers = new();
        Dictionary<EntityHandle, EntityHits> records = new();
        foreach (CellKey cell in cells.VisibleSet)
        {
            HashSet<EntityHandle> members = ReadCellMembers(cell);
            cellMembers.Add(cell, members);
            foreach (EntityHandle entity in members)
            {
                records.TryGetValue(entity, out EntityHits hits);
                hits.VisibleHits++;
                records[entity] = hits;
            }
        }
        foreach (CellKey cell in cells.PreloadOnlySet)
        {
            HashSet<EntityHandle> members = ReadCellMembers(cell);
            cellMembers.Add(cell, members);
            foreach (EntityHandle entity in members)
            {
                records.TryGetValue(entity, out EntityHits hits);
                hits.PreloadHits++;
                records[entity] = hits;
            }
        }
        ObserverSlot slot = new ObserverSlot(new ObserverHandle(owner, index, generation), generation);
        slot.Alive = true;
        slot.SubscriptionVersion = 1;
        slot.VisibleCells.UnionWith(cells.VisibleSet);
        slot.PreloadOnlyCells.UnionWith(cells.PreloadOnlySet);
        foreach (KeyValuePair<CellKey, HashSet<EntityHandle>> pair in cellMembers)
        {
            slot.CellMembers.Add(pair.Key, pair.Value);
        }
        foreach (KeyValuePair<EntityHandle, EntityHits> pair in records)
        {
            slot.Records.Add(pair.Key, pair.Value);
        }
        if (reused)
        {
            slots[index] = slot;
            freeSlots.RemoveAt(freeSlots.Count - 1);
        }
        else
        {
            slots.Add(slot);
        }
        observerCount++;
        Version++;
        return slot.Handle;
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
            if (delta.Change == SubscriptionCellChange.EnterVisible || delta.Change == SubscriptionCellChange.EnterPreload)
            {
                incoming.Add(delta.Cell, ReadCellMembers(delta.Cell));
            }
        }
        Dictionary<EntityHandle, Zone> before = new();
        foreach (SubscriptionCellDelta delta in diff)
        {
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
        slot.VisibleCells.Clear();
        slot.VisibleCells.UnionWith(next.VisibleSet);
        slot.PreloadOnlyCells.Clear();
        slot.PreloadOnlyCells.UnionWith(next.PreloadOnlySet);
        slot.SubscriptionVersion++;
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
            if (!slot.VisibleCells.Contains(cell) && !slot.PreloadOnlyCells.Contains(cell))
            {
                diff.Add(new SubscriptionCellDelta(cell, SubscriptionCellChange.EnterVisible));
            }
        }
        foreach (CellKey cell in next.PreloadOnlySet)
        {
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

    private static void AttachCell(ObserverSlot slot, CellKey cell, HashSet<EntityHandle> members, bool visible, Dictionary<EntityHandle, Zone> before)
    {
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

    private static void DetachCell(ObserverSlot slot, CellKey cell, bool visible, Dictionary<EntityHandle, Zone> before)
    {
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

    private static void ConvertCell(ObserverSlot slot, CellKey cell, bool toPreload, Dictionary<EntityHandle, Zone> before)
    {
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

    private static bool ApplyMemberChange(ObserverSlot slot, CellMembershipChange change, Dictionary<EntityHandle, Zone> before)
    {
        bool visible = slot.VisibleCells.Contains(change.Cell);
        bool preload = !visible && slot.PreloadOnlyCells.Contains(change.Cell);
        if (!visible && !preload)
        {
            return false;
        }
        if (!slot.CellMembers.TryGetValue(change.Cell, out HashSet<EntityHandle>? members))
        {
            return false;
        }
        if (change.Added)
        {
            if (!members.Add(change.Entity))
            {
                return false;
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
        if (!members.Remove(change.Entity))
        {
            return false;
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

    private static void AdjustVisible(ObserverSlot slot, EntityHandle entity, int delta, Dictionary<EntityHandle, Zone> before)
    {
        CaptureBefore(slot, entity, before);
        slot.Records.TryGetValue(entity, out EntityHits hits);
        hits.VisibleHits += delta;
        slot.Records[entity] = hits;
    }

    private static void AdjustPreload(ObserverSlot slot, EntityHandle entity, int delta, Dictionary<EntityHandle, Zone> before)
    {
        CaptureBefore(slot, entity, before);
        slot.Records.TryGetValue(entity, out EntityHits hits);
        hits.PreloadHits += delta;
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
                slot.Records.Remove(entity);
                now = IsOwnedLive(entity) ? Zone.Hidden : Zone.NotFound;
            }
            if (pair.Value != now)
            {
                changes.Add(new ZoneChange(entity, pair.Value, now));
            }
        }
        changes.Sort(CompareZoneChanges);
        return changes.ToArray();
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
        BatchCount++;
        BatchCommitted?.Invoke(observer, subscriptionVersion, changes);
    }

    private ReadCount ReadZone(ObserverHandle observer, Span<EntityHandle> destination, Zone target)
    {
        if (!TryResolveAlive(observer, out ObserverSlot? slot))
        {
            return new ReadCount(ReadStatus.InvalidObserver, 0, 0, Version);
        }
        int required = 0;
        foreach (KeyValuePair<EntityHandle, EntityHits> pair in slot.Records)
        {
            if (ZoneOfHits(pair.Value) == target && IsOwnedLive(pair.Key))
            {
                required++;
            }
        }
        if (required > destination.Length)
        {
            return new ReadCount(ReadStatus.InsufficientCapacity, required, 0, Version);
        }
        int written = 0;
        foreach (KeyValuePair<EntityHandle, EntityHits> pair in slot.Records)
        {
            if (ZoneOfHits(pair.Value) == target && IsOwnedLive(pair.Key))
            {
                destination[written] = pair.Key;
                written++;
            }
        }
        return new ReadCount(ReadStatus.Complete, required, written, Version);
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
        public long SubscriptionVersion;
        public readonly HashSet<CellKey> VisibleCells = new();
        public readonly HashSet<CellKey> PreloadOnlyCells = new();
        public readonly Dictionary<CellKey, HashSet<EntityHandle>> CellMembers = new();
        public readonly Dictionary<EntityHandle, EntityHits> Records = new();
    }

    /// <summary>单实体的可见/预载格命中数，决定 Visible/Preload/Hidden。</summary>
    private struct EntityHits
    {
        public int VisibleHits;
        public int PreloadHits;
    }
}
