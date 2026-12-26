using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using WorldSpatial.V1.Contracts;
using WorldSpatial.V1.Ports;

[assembly: InternalsVisibleTo("WorldSpatial.A23")]
[assembly: InternalsVisibleTo("WorldSpatial.A24")]

namespace WorldSpatial.V1.Observers.Reducer;

/// <summary>每世界单写者的观察者粗区带归约器；按观察者×稳定身份独立维护多格命中并只发布批末净变化。</summary>
public sealed class ObserverZoneReducer
{
    /// <summary>一个观察者×实体的局部有效关系及批初已发布区带。</summary>
    private sealed class EntityRecord
    {
        private CellHit? first;
        private CellHit? second;
        private Dictionary<CellKey, ZoneHitKind>? overflow;

        /// <summary>完整格键区分层和坐标，静态原点也是有效格。</summary>
        public bool TryGetHit(CellKey cell, out ZoneHitKind kind)
        {
            if (overflow != null)
            {
                return overflow.TryGetValue(cell, out kind);
            }
            if (first is CellHit a && a.Cell == cell)
            {
                kind = a.Kind;
                return true;
            }
            if (second is CellHit b && b.Cell == cell)
            {
                kind = b.Kind;
                return true;
            }
            kind = default;
            return false;
        }

        /// <summary>同格覆盖或撤销复用原槽。第三个不同格才转入字典，空值只删除匹配格。</summary>
        public void SetHit(CellKey cell, ZoneHitKind? kind)
        {
            if (overflow == null)
            {
                CellHit? next = kind.HasValue ? new CellHit(cell, kind.Value) : null;
                if (first is CellHit a && a.Cell == cell)
                {
                    first = next;
                    return;
                }
                if (second is CellHit b && b.Cell == cell)
                {
                    second = next;
                    return;
                }
                if (!kind.HasValue)
                {
                    return;
                }
                if (!first.HasValue)
                {
                    first = next;
                    return;
                }
                if (!second.HasValue)
                {
                    second = next;
                    return;
                }
                overflow = new Dictionary<CellKey, ZoneHitKind>
                {
                    [first.Value.Cell] = first.Value.Kind,
                    [second.Value.Cell] = second.Value.Kind
                };
                first = null;
                second = null;
            }
            if (kind.HasValue)
            {
                overflow[cell] = kind.Value;
            }
            else
            {
                overflow.Remove(cell);
            }
        }

        /// <summary>可见格有效命中数，按有效格增删同步。</summary>
        public int VisibleHits { get; set; }

        /// <summary>仅预加载格有效命中数，按有效格增删同步。</summary>
        public int PreloadHits { get; set; }

        /// <summary>上次一致发布或本次批初基线确定的区带，用来计算本批净变化。</summary>
        public Zone PublishedBand { get; set; }
    }

    /// <summary>归约主键：独立观察者与稳定实体的完整身份组合。</summary>
    private readonly record struct ObserverEntityKey
    {
        /// <summary>以显式参数构造主键，保留属性与值相等语义。</summary>
        public ObserverEntityKey(ObserverHandle observer, EntityHandle entity)
        {
            Observer = observer;
            Entity = entity;
        }

        /// <summary>独立观察者身份。</summary>
        public ObserverHandle Observer { get; init; }

        /// <summary>稳定实体身份。</summary>
        public EntityHandle Entity { get; init; }

        /// <summary>按观察者、实体顺序解构，保持既有位置解构行为。</summary>
        public void Deconstruct(out ObserverHandle observer, out EntityHandle entity)
        {
            observer = Observer;
            entity = Entity;
        }
    }

    /// <summary>同一观察者与实体关系的批初记录引用、计数、发布区带和未结算标记；不复制整份格命中表。</summary>
    private readonly struct PairUndo
    {
        public PairUndo(EntityRecord? record, bool wasTouched)
        {
            Record = record;
            VisibleHits = record?.VisibleHits ?? 0;
            PreloadHits = record?.PreloadHits ?? 0;
            PublishedBand = record?.PublishedBand ?? Zone.Hidden;
            WasTouched = wasTouched;
        }

        public EntityRecord? Record { get; }
        public int VisibleHits { get; }
        public int PreloadHits { get; }
        public Zone PublishedBand { get; }
        public bool WasTouched { get; }
    }

    /// <summary>已存在关系上发生修改的格首写键；只有事务前原记录的格变更需要撤销。</summary>
    private readonly record struct HitUndoKey
    {
        public HitUndoKey(ObserverEntityKey pair, CellKey cell)
        {
            Pair = pair;
            Cell = cell;
        }

        public ObserverEntityKey Pair { get; }
        public CellKey Cell { get; }
    }

    private readonly Dictionary<ObserverHandle, Dictionary<EntityHandle, EntityRecord>> observers = new();
    private readonly HashSet<ObserverEntityKey> touched = new();
    private readonly Dictionary<ObserverHandle, Dictionary<EntityHandle, EntityRecord>?> undoObservers = new();
    private readonly Dictionary<ObserverEntityKey, PairUndo> undoPairs = new();
    private readonly Dictionary<HitUndoKey, ZoneHitKind?> undoHits = new();
    private bool scopeActive;

    /// <summary>创建绑定到指定世界/会话的归约器；不启动线程、Tick 或表现订阅。</summary>
    public ObserverZoneReducer(WorldSession owner)
    {
        if (owner.WorldId <= 0 || owner.SessionId <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(owner));
        }
        Owner = owner;
    }

    /// <summary>本归约器唯一接受的世界与会话归属。</summary>
    public WorldSession Owner { get; }

    /// <summary>宿主联合事务只开启局部首写账；正常无事务调用保持原归约行为。</summary>
    internal void BeginCommitScope()
    {
        if (scopeActive)
        {
            throw new InvalidOperationException("观察者归约事务已经开始。");
        }
        scopeActive = true;
    }

    /// <summary>联合提交成功，释放旧态引用并复用写账容量；本归约器不直接发通知。</summary>
    internal void CompleteCommitScope()
    {
        if (!scopeActive)
        {
            throw new InvalidOperationException("观察者归约事务尚未开始。");
        }
        ResetScope();
    }

    /// <summary>只撤销本事务实际触及的格、关系及观察者映射，恢复批初计数、区带和未结算集合。</summary>
    internal void RollbackCommitScope()
    {
        if (!scopeActive)
        {
            return;
        }

        // 移除本次新增的格，再恢复原格，避免撤回阶段因恢复顺序而不必要地扩容。
        foreach (KeyValuePair<HitUndoKey, ZoneHitKind?> change in undoHits)
        {
#if C2_ATOMIC_TEST
            global::WorldSpatial.V1.Contracts.X07StructureDiagnostics.Count("New.Visit.Local.ObserverZoneReducer.136", 1);
#endif
            if (!change.Value.HasValue)
            {
                undoPairs[change.Key.Pair].Record!.SetHit(change.Key.Cell, null);
            }
        }
        foreach (KeyValuePair<HitUndoKey, ZoneHitKind?> change in undoHits)
        {
#if C2_ATOMIC_TEST
            global::WorldSpatial.V1.Contracts.X07StructureDiagnostics.Count("New.Visit.Local.ObserverZoneReducer.143", 1);
#endif
            if (change.Value.HasValue)
            {
                undoPairs[change.Key.Pair].Record!.SetHit(change.Key.Cell, change.Value.Value);
            }
        }

        // 恢复原观察者局部表内容及记录引用；本事务新建的记录没有旧值。
        foreach (KeyValuePair<ObserverEntityKey, PairUndo> pair in undoPairs)
        {
#if C2_ATOMIC_TEST
            global::WorldSpatial.V1.Contracts.X07StructureDiagnostics.Count("New.Visit.Observer.ObserverZoneReducer.152", 1);
#endif
            if (pair.Value.Record == null)
            {
                undoObservers[pair.Key.Observer]?.Remove(pair.Key.Entity);
            }
            if (!pair.Value.WasTouched)
            {
                touched.Remove(pair.Key);
            }
        }
        foreach (KeyValuePair<ObserverEntityKey, PairUndo> pair in undoPairs)
        {
#if C2_ATOMIC_TEST
            global::WorldSpatial.V1.Contracts.X07StructureDiagnostics.Count("New.Visit.Observer.ObserverZoneReducer.163", 1);
#endif
            PairUndo previous = pair.Value;
            EntityRecord? record = previous.Record;
            if (record != null)
            {
                record.VisibleHits = previous.VisibleHits;
                record.PreloadHits = previous.PreloadHits;
                record.PublishedBand = previous.PublishedBand;
                undoObservers[pair.Key.Observer]![pair.Key.Entity] = record;
            }
            if (previous.WasTouched)
            {
                touched.Add(pair.Key);
            }
        }

        // 观察者可能在同批清除后又建立，原局部表引用必须回到主映射。
        foreach (KeyValuePair<ObserverHandle, Dictionary<EntityHandle, EntityRecord>?> previous in undoObservers)
        {
#if C2_ATOMIC_TEST
            global::WorldSpatial.V1.Contracts.X07StructureDiagnostics.Count("New.Visit.Observer.ObserverZoneReducer.181", 1);
#endif
            if (previous.Value == null)
            {
                observers.Remove(previous.Key);
            }
        }
        foreach (KeyValuePair<ObserverHandle, Dictionary<EntityHandle, EntityRecord>?> previous in undoObservers)
        {
#if C2_ATOMIC_TEST
            global::WorldSpatial.V1.Contracts.X07StructureDiagnostics.Count("New.Visit.Observer.ObserverZoneReducer.188", 1);
#endif
            if (previous.Value != null)
            {
                observers[previous.Key] = previous.Value;
            }
        }
        ResetScope();
    }

    private void ResetScope()
    {
        undoHits.Clear();
        undoPairs.Clear();
        undoObservers.Clear();
        scopeActive = false;
    }

    private void RememberObserver(ObserverHandle observer)
    {
        if (!undoObservers.ContainsKey(observer))
        {
            observers.TryGetValue(observer, out Dictionary<EntityHandle, EntityRecord>? previous);
            undoObservers.Add(observer, previous);
#if C2_ATOMIC_TEST
            global::WorldSpatial.V1.Contracts.X07StructureDiagnostics.Count("New.Journal.ReducerObserver", 1);
#endif
        }
    }

    private PairUndo RememberPair(ObserverEntityKey key)
    {
        if (undoPairs.TryGetValue(key, out PairUndo previous))
        {
            return previous;
        }
        RememberObserver(key.Observer);
        EntityRecord? record = null;
        if (observers.TryGetValue(key.Observer, out Dictionary<EntityHandle, EntityRecord>? records))
        {
            records.TryGetValue(key.Entity, out record);
        }
        previous = new PairUndo(record, touched.Contains(key));
        undoPairs.Add(key, previous);
#if C2_ATOMIC_TEST
        global::WorldSpatial.V1.Contracts.X07StructureDiagnostics.Count("New.Journal.ReducerPair", 1);
#endif
        return previous;
    }

    private void RememberHit(ObserverEntityKey key, EntityRecord entry, CellKey cell, ZoneHitKind? kind)
    {
        PairUndo previous = RememberPair(key);
        if (ReferenceEquals(previous.Record, entry))
        {
#if C2_ATOMIC_TEST
            if (undoHits.TryAdd(new HitUndoKey(key, cell), kind))
            {
                global::WorldSpatial.V1.Contracts.X07StructureDiagnostics.Count("New.Journal.ReducerHit", 1);
            }
#else
            undoHits.TryAdd(new HitUndoKey(key, cell), kind);
#endif
        }
    }

    /// <summary>按已发布局部格结果装载某观察者×实体的批初基线；不产生通知，用于首次建立或版本断裂重建。</summary>
    public ZoneHitApplyStatus Establish(ObserverHandle observer, EntityHandle entity, ReadOnlySpan<CellHit> hits)
    {
        if (!IsValidObserver(observer) || !IsValidEntity(entity))
        {
            return ZoneHitApplyStatus.InvalidHandle;
        }
        var unique = new Dictionary<CellKey, ZoneHitKind>(hits.Length);
        for (int i = 0; i < hits.Length; i++)
        {
#if C2_ATOMIC_TEST
            global::WorldSpatial.V1.Contracts.X07StructureDiagnostics.Count("Legacy.Visit.Local.ObserverZoneReducer.249", 1);
#endif
            CellHit hit = hits[i];
            if (!IsValidCell(hit.Cell) || !IsValidKind(hit.Kind))
            {
                return ZoneHitApplyStatus.InvalidInput;
            }
            if (unique.TryGetValue(hit.Cell, out ZoneHitKind prior))
            {
                if (prior != hit.Kind)
                {
                    return ZoneHitApplyStatus.InvalidInput;
                }
                continue;
            }
            unique.Add(hit.Cell, hit.Kind);
        }
        ObserverEntityKey key = new ObserverEntityKey(observer, entity);
        if (scopeActive)
        {
            RememberPair(key);
        }
        touched.Remove(key);
        if (unique.Count == 0)
        {
            if (observers.TryGetValue(observer, out Dictionary<EntityHandle, EntityRecord>? existing))
            {
                existing.Remove(entity);
                if (existing.Count == 0)
                {
                    observers.Remove(observer);
                }
            }
            return ZoneHitApplyStatus.Applied;
        }
        if (!observers.TryGetValue(observer, out Dictionary<EntityHandle, EntityRecord>? records))
        {
            records = new Dictionary<EntityHandle, EntityRecord>();
            observers.Add(observer, records);
        }
        var entry = new EntityRecord();
        foreach (KeyValuePair<CellKey, ZoneHitKind> pair in unique)
        {
#if C2_ATOMIC_TEST
            global::WorldSpatial.V1.Contracts.X07StructureDiagnostics.Count("Legacy.Visit.Cell.ObserverZoneReducer.290", 1);
#endif
            entry.SetHit(pair.Key, pair.Value);
            Increment(entry, pair.Value);
        }
        entry.PublishedBand = CurrentBand(entry);
        records[entity] = entry;
        return ZoneHitApplyStatus.Applied;
    }

    /// <summary>向当前批加入一条观察者×实体关系增删；重复或缺失关系幂等且计数不减为负，批末统一比较区带。</summary>
    public ZoneHitApplyStatus Apply(ZoneHitDelta delta)
    {
        if (!IsValidObserver(delta.Observer) || !IsValidEntity(delta.Entity))
        {
            return ZoneHitApplyStatus.InvalidHandle;
        }
        if (!IsValidCell(delta.Cell) || !IsValidKind(delta.Kind))
        {
            return ZoneHitApplyStatus.InvalidInput;
        }
        ObserverEntityKey key = new ObserverEntityKey(delta.Observer, delta.Entity);
        if (!observers.TryGetValue(delta.Observer, out Dictionary<EntityHandle, EntityRecord>? records))
        {
            if (!delta.Added)
            {
                return ZoneHitApplyStatus.Unchanged;
            }
            if (scopeActive)
            {
                RememberPair(key);
            }
            records = new Dictionary<EntityHandle, EntityRecord>();
            observers.Add(delta.Observer, records);
        }
        if (!records.TryGetValue(delta.Entity, out EntityRecord? entry))
        {
            if (!delta.Added)
            {
                if (records.Count == 0)
                {
                    if (scopeActive)
                    {
                        RememberObserver(delta.Observer);
                    }
                    observers.Remove(delta.Observer);
                }
                return ZoneHitApplyStatus.Unchanged;
            }
            if (scopeActive)
            {
                RememberPair(key);
            }
            entry = new EntityRecord { PublishedBand = Zone.Hidden };
            records.Add(delta.Entity, entry);
        }
        if (delta.Added)
        {
            if (entry.TryGetHit(delta.Cell, out ZoneHitKind prior))
            {
                if (prior == delta.Kind)
                {
                    return ZoneHitApplyStatus.Unchanged;
                }
                if (scopeActive)
                {
                    RememberHit(key, entry, delta.Cell, prior);
                }
                Decrement(entry, prior);
                Increment(entry, delta.Kind);
                entry.SetHit(delta.Cell, delta.Kind);
            }
            else
            {
                if (scopeActive)
                {
                    RememberHit(key, entry, delta.Cell, null);
                }
                entry.SetHit(delta.Cell, delta.Kind);
                Increment(entry, delta.Kind);
            }
        }
        else
        {
            if (!entry.TryGetHit(delta.Cell, out ZoneHitKind prior) || prior != delta.Kind)
            {
                return ZoneHitApplyStatus.Unchanged;
            }
            if (scopeActive)
            {
                RememberHit(key, entry, delta.Cell, prior);
            }
            entry.SetHit(delta.Cell, null);
            Decrement(entry, prior);
        }
        touched.Add(key);
        return ZoneHitApplyStatus.Applied;
    }

    /// <summary>丢弃指定观察者的全部局部记录与未发布变化；其他观察者及世界状态不受影响。</summary>
    public bool ClearObserver(ObserverHandle observer)
    {
        if (!IsValidObserver(observer))
        {
            return false;
        }
        if (scopeActive && observers.TryGetValue(observer, out Dictionary<EntityHandle, EntityRecord>? records))
        {
            RememberObserver(observer);
            foreach (EntityHandle entity in records.Keys)
            {
#if C2_ATOMIC_TEST
                global::WorldSpatial.V1.Contracts.X07StructureDiagnostics.Count("New.Visit.Entity.ObserverZoneReducer.399", 1);
#endif
                RememberPair(new ObserverEntityKey(observer, entity));
            }
        }
        return observers.Remove(observer);
    }

    /// <summary>读取指定观察者×实体当前局部计数与区带；无记录返回 false，按合同等价于 Hidden。</summary>
    public bool TryGetState(ObserverHandle observer, EntityHandle entity, out ObserverZoneState state)
    {
        if (!IsValidObserver(observer) || !IsValidEntity(entity))
        {
            state = default;
            return false;
        }
        if (observers.TryGetValue(observer, out Dictionary<EntityHandle, EntityRecord>? records) &&
            records.TryGetValue(entity, out EntityRecord? entry))
        {
            state = new ObserverZoneState(observer, entity, entry.VisibleHits, entry.PreloadHits);
            return true;
        }
        state = default;
        return false;
    }

    /// <summary>结算当前批：以批初已发布区带对比批末区带，每个被触及观察者×实体至多输出一条净变化并清理隐藏记录。</summary>
    public ZoneBatchResult PublishBatch()
    {
        return PublishBatchCore(true);
    }

    /// <summary>宿主只消费按观察者和实体排序的净变化，仍执行同一套命中校验、结算与清理。</summary>
    internal ReadOnlySpan<ObserverZoneChange> PublishChanges()
    {
        return PublishBatchCore(false).Changes;
    }

    private ZoneBatchResult PublishBatchCore(bool includeStates)
    {
        if (touched.Count == 0)
        {
            return ZoneBatchResult.Empty;
        }
        var states = includeStates ? new List<ObserverZoneState>(touched.Count) : null;
        var changes = new List<ObserverZoneChange>(touched.Count);
        foreach (ObserverEntityKey key in touched)
        {
#if C2_ATOMIC_TEST
            global::WorldSpatial.V1.Contracts.X07StructureDiagnostics.Count("Legacy.Visit.Observer.ObserverZoneReducer.434", 1);
#endif
            if (scopeActive)
            {
                // 结算消耗所有本次 touched，即使当前关系已被 ClearObserver 清除。
                RememberPair(key);
            }
            if (!observers.TryGetValue(key.Observer, out Dictionary<EntityHandle, EntityRecord>? records) ||
                !records.TryGetValue(key.Entity, out EntityRecord? entry))
            {
                continue;
            }
            Zone band = CurrentBand(entry);
            Zone prior = entry.PublishedBand;
            // 即使宿主不保留状态快照，仍由值类型构造器校验两种命中数。
            var state = new ObserverZoneState(key.Observer, key.Entity, entry.VisibleHits, entry.PreloadHits);
            states?.Add(state);
            if (band != prior)
            {
                changes.Add(new ObserverZoneChange(key.Observer, new ZoneChange(key.Entity, prior, band)));
                entry.PublishedBand = band;
            }
            if (band == Zone.Hidden)
            {
                records.Remove(key.Entity);
                if (records.Count == 0)
                {
                    observers.Remove(key.Observer);
                }
            }
        }
        touched.Clear();
        ObserverZoneState[] orderedStates = states?.ToArray() ?? Array.Empty<ObserverZoneState>();
#if C2_ATOMIC_TEST
        global::WorldSpatial.V1.Contracts.X07StructureDiagnostics.Count("Copy.ReducerStates", orderedStates.Length);
#endif
        ObserverZoneChange[] orderedChanges = changes.ToArray();
#if C2_ATOMIC_TEST
        global::WorldSpatial.V1.Contracts.X07StructureDiagnostics.Count("Copy.ReducerChanges", orderedChanges.Length);
#endif
        if (includeStates)
        {
            Array.Sort(orderedStates, CompareState);
        }
        OrderChanges(changes, orderedChanges);
        return new ZoneBatchResult(orderedStates, orderedChanges);
    }

    private bool IsValidObserver(ObserverHandle observer)
    {
        return observer.Owner == Owner && observer.Slot >= 0 && observer.Generation > 0;
    }

    private bool IsValidEntity(EntityHandle entity)
    {
        return entity.Owner == Owner && entity.Slot >= 0 && entity.Generation > 0;
    }

    private static bool IsValidCell(CellKey cell)
    {
        return cell.Layer is IndexLayer.Static or IndexLayer.Fine or IndexLayer.Coarse or IndexLayer.Large;
    }

    private static bool IsValidKind(ZoneHitKind kind)
    {
        return kind is ZoneHitKind.Visible or ZoneHitKind.Preload;
    }

    private static void Increment(EntityRecord entry, ZoneHitKind kind)
    {
        if (kind == ZoneHitKind.Visible)
        {
            entry.VisibleHits++;
        }
        else
        {
            entry.PreloadHits++;
        }
    }

    private static void Decrement(EntityRecord entry, ZoneHitKind kind)
    {
        if (kind == ZoneHitKind.Visible)
        {
            entry.VisibleHits--;
        }
        else
        {
            entry.PreloadHits--;
        }
    }

    private static Zone CurrentBand(EntityRecord entry)
    {
        if (entry.VisibleHits > 0)
        {
            return Zone.Visible;
        }
        return entry.PreloadHits > 0 ? Zone.Preload : Zone.Hidden;
    }

    private static int CompareState(ObserverZoneState left, ObserverZoneState right)
    {
        int order = CompareObserver(left.Observer, right.Observer);
        return order != 0 ? order : CompareEntity(left.Entity, right.Entity);
    }

    /// <summary>在已有输出数组中直接整理小批变化。并列时先还原输入，保留原排序的等键顺序。</summary>
    private static void OrderChanges(List<ObserverZoneChange> changes, ObserverZoneChange[] orderedChanges)
    {
        const int insertionLimit = 32;
        if (orderedChanges.Length <= insertionLimit)
        {
            if (TryOrderSmallChanges(orderedChanges))
            {
                return;
            }

            changes.CopyTo(orderedChanges);
        }

        Array.Sort(orderedChanges, CompareChange);
    }

    /// <summary>保持已插入的前缀严格递增，遇到与前缀相等的键即交回原排序。</summary>
    private static bool TryOrderSmallChanges(ObserverZoneChange[] changes)
    {
        for (int i = 1; i < changes.Length; i++)
        {
            ObserverZoneChange item = changes[i];
            int j = i;
            while (j > 0)
            {
                int order = CompareChange(changes[j - 1], item);
                if (order == 0)
                {
                    return false;
                }

                if (order < 0)
                {
                    break;
                }

                changes[j] = changes[j - 1];
                j--;
            }

            if (j != i)
            {
                changes[j] = item;
            }
        }

        return true;
    }

    private static int CompareChange(ObserverZoneChange left, ObserverZoneChange right)
    {
        int order = CompareObserver(left.Observer, right.Observer);
        return order != 0 ? order : CompareEntity(left.Change.Entity, right.Change.Entity);
    }

    private static int CompareObserver(ObserverHandle left, ObserverHandle right)
    {
        int order = CompareSession(left.Owner, right.Owner);
        if (order != 0)
        {
            return order;
        }
        order = left.Slot.CompareTo(right.Slot);
        return order != 0 ? order : left.Generation.CompareTo(right.Generation);
    }

    private static int CompareEntity(EntityHandle left, EntityHandle right)
    {
        int order = CompareSession(left.Owner, right.Owner);
        if (order != 0)
        {
            return order;
        }
        order = left.Slot.CompareTo(right.Slot);
        return order != 0 ? order : left.Generation.CompareTo(right.Generation);
    }

    private static int CompareSession(WorldSession left, WorldSession right)
    {
        int order = left.WorldId.CompareTo(right.WorldId);
        return order != 0 ? order : left.SessionId.CompareTo(right.SessionId);
    }
}
