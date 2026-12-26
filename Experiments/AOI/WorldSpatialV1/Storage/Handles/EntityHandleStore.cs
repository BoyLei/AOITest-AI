using System;
using System.Collections.Generic;
using WorldSpatial.V1.Contracts;

namespace WorldSpatial.V1.Storage.Handles;

/// <summary>单写者、单世界的实体身份槽表；读已提交版本，写校验包含本批变化与暂存生命周期。</summary>
public sealed class EntityHandleStore
{
    /// <summary>一个已提交或候选身份的槽映射、业务标识、世代与短期行绑定。</summary>
    private struct Binding
    {
        public long Key;
        public long Generation;
        public int Row;
    }

    /// <summary>本批工作层中某槽的当前逻辑绑定；Handle 为默认表示该槽本批已移除。</summary>
    private struct WorkingBinding
    {
        public long Key;
        public EntityHandle Handle;
        public int Row;
    }

    /// <summary>单槽已提交版本与单调递增的发号水位；水位不随事务撤销回拨。</summary>
    private struct Slot
    {
        public Binding Committed;
        public long LastIssued;
    }

    /// <summary>单个实际触碰槽的已提交旧绑定及本批终态，不含不可回拨的发号水位。</summary>
    private struct CommitBindingChange
    {
        public int Slot;
        public Binding Previous;
        public Binding Next;
    }

    /// <summary>单个实际触碰业务键的旧/新归属；-1 表示不存在映射。</summary>
    private struct CommitMappingChange
    {
        public int PreviousSlot;
        public int NextSlot;
    }

    private readonly List<CommitBindingChange> commitBindings = new();
    private readonly Dictionary<long, CommitMappingChange> commitMappings = new();

#if C2_ATOMIC_TEST
    /// <summary>仅供测试在真实映射或槽已经写入后注入中段失败；生产构建没有此入口。</summary>
    internal Action<string>? AfterCommitWrite { get; set; }
#endif

    private readonly WorldSession owner;
    private readonly long generationLimit;
    private readonly Dictionary<long, int> committedById;
    private readonly Dictionary<long, int> workingById;
    private readonly Dictionary<int, WorkingBinding> working;
    private readonly Dictionary<EntityHandle, int> recordedRows;
    private readonly HashSet<int> touchedSlots;
    private Slot[] slots;
    private int allocated;
    // 仅已分配且可再次发号的空槽置位；未分配的预留容量均为零。
    private int freeCount;
    private ulong[][] free = Array.Empty<ulong[]>();
    /// <summary>创建世界私有的槽表；代次上限是包含边界，耗尽后退休不回绕。</summary>
    public EntityHandleStore(WorldSession owner, int initialCapacity = 16, long generationLimit = long.MaxValue)
    {
        if (owner.WorldId <= 0 || owner.SessionId <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(owner));
        }
        if (initialCapacity < 0 || generationLimit <= 0)
        {
            throw new ArgumentOutOfRangeException(initialCapacity < 0 ? nameof(initialCapacity) : nameof(generationLimit));
        }
        this.owner = owner;
        this.generationLimit = generationLimit;
        slots = new Slot[initialCapacity];
        ResizeFree(initialCapacity);
        committedById = new Dictionary<long, int>(initialCapacity);
        workingById = new Dictionary<long, int>(initialCapacity);
        working = new Dictionary<int, WorkingBinding>();
        recordedRows = new Dictionary<EntityHandle, int>();
        touchedSlots = new HashSet<int>();
    }

    /// <summary>本槽表所属的世界会话。</summary>
    public WorldSession Owner => owner;

    /// <summary>已提交的活体数；待提交创建和销毁不影响此数。</summary>
    public int Count => committedById.Count;

    /// <summary>为一次待提交创建锁定永不重复的本槽代次；重复活体业务标识或非法行返回无效柄。</summary>
    public EntityHandle StageCreate(long entityId, int row)
    {
        if (row < 0)
        {
            return default;
        }
        if (workingById.TryGetValue(entityId, out int liveSlot) && CurrentHandle(liveSlot) != default)
        {
            return default;
        }
        if (committedById.TryGetValue(entityId, out int committedSlot))
        {
            EntityHandle committedHandle = CommittedHandle(committedSlot);
            if (committedHandle != default && CurrentHandle(committedSlot) == committedHandle)
            {
                return default;
            }
        }
        int slot = SelectCreateSlot(entityId);
        if (slot < 0)
        {
            return default;
        }
        ref Slot target = ref slots[slot];
        if (target.LastIssued >= generationLimit || target.LastIssued == long.MaxValue)
        {
            return default;
        }
        long generation = ++target.LastIssued;
        EntityHandle handle = new EntityHandle(owner, slot, generation);
        working[slot] = new WorkingBinding { Key = entityId, Handle = handle, Row = row };
        touchedSlots.Add(slot);
        workingById[entityId] = slot;
        recordedRows[handle] = row;
        if (freeCount != 0)
        {
            Mark(slot, false);
        }
        return handle;
    }

    /// <summary>只移除本世界本世代；提交前，读侧仍能定位旧实体，旧候选柄不再可写。</summary>
    public bool StageRemove(EntityHandle handle)
    {
        if (!TryResolveWritable(handle, out int row))
        {
            return false;
        }
        int slot = handle.Slot;
        recordedRows[handle] = row;
        if (slots[slot].LastIssued < generationLimit)
        {
            Mark(slot, true);
        }
        if (working.TryGetValue(slot, out WorkingBinding current))
        {
            if (workingById.TryGetValue(current.Key, out int indexedSlot) && indexedSlot == slot &&
                current.Handle == handle)
            {
                workingById.Remove(current.Key);
            }
            working[slot] = default;
            touchedSlots.Add(slot);
            return true;
        }
        long committedKey = slots[slot].Committed.Key;
        if (workingById.TryGetValue(committedKey, out int committedIndex) && committedIndex == slot)
        {
            workingById.Remove(committedKey);
        }
        working[slot] = default;
        touchedSlots.Add(slot);
        return true;
    }

    /// <summary>密集行移动仅修改定位结果，不改变外部身份；同批内已登记的旧/新句柄均可记录行号。</summary>
    public bool StageRemap(EntityHandle handle, int newRow)
    {
        if (newRow < 0 || !IsWellFormed(handle) || (uint)handle.Slot >= (uint)allocated)
        {
            return false;
        }
        ref Slot slot = ref slots[handle.Slot];
        if (working.TryGetValue(handle.Slot, out WorkingBinding current))
        {
            if (current.Handle == handle)
            {
                current.Row = newRow;
                working[handle.Slot] = current;
                recordedRows[handle] = newRow;
                touchedSlots.Add(handle.Slot);
                return true;
            }
            if (recordedRows.ContainsKey(handle))
            {
                recordedRows[handle] = newRow;
                return true;
            }
            return false;
        }
        if (slot.Committed.Generation != 0 && BindingMatches(slot.Committed, handle))
        {
            working[handle.Slot] = new WorkingBinding
            {
                Key = slot.Committed.Key,
                Handle = handle,
                Row = newRow
            };
            recordedRows[handle] = newRow;
            touchedSlots.Add(handle.Slot);
            return true;
        }
        return false;
    }

    /// <summary>按业务 ID 在本世界已提交的映射查当前身份，未命中为 default；不泄漏待提交创建。</summary>
    public bool TryFindById(long entityId, out EntityHandle handle)
    {
        if (committedById.TryGetValue(entityId, out int slot))
        {
            EntityHandle found = CommittedHandle(slot);
            if (found != default)
            {
                handle = found;
                return true;
            }
        }
        handle = default;
        return false;
    }

    /// <summary>取已提交版本中的行号；失败时输出 -1，不读取待提交工作层。</summary>
    public bool TryResolveCommitted(EntityHandle handle, out int row)
    {
        if (IsWellFormed(handle) && (uint)handle.Slot < (uint)allocated)
        {
            Binding binding = slots[handle.Slot].Committed;
            if (binding.Generation != 0 && BindingMatches(binding, handle))
            {
                row = binding.Row;
                return true;
            }
        }
        row = -1;
        return false;
    }

    /// <summary>供本批写入或迟到指令校验逻辑当前活体；含工作层创建/移除与行重映射。</summary>
    public bool TryResolveWritable(EntityHandle handle, out int row)
    {
        if (!IsWellFormed(handle) || (uint)handle.Slot >= (uint)allocated)
        {
            row = -1;
            return false;
        }
        if (working.Count != 0 && working.TryGetValue(handle.Slot, out WorkingBinding current))
        {
            if (current.Handle != default && current.Handle == handle)
            {
                row = current.Row;
                return true;
            }
            row = -1;
            return false;
        }
        Binding committed = slots[handle.Slot].Committed;
        if (committed.Generation != 0 && BindingMatches(committed, handle))
        {
            row = committed.Row;
            return true;
        }
        row = -1;
        return false;
    }

    /// <summary>读取本批已记录或已提交槽的行绑定，覆盖刚被移除以供密集尾换定位的旧句柄。</summary>
    public bool TryResolveRecordedRow(EntityHandle handle, out int row)
    {
        if (recordedRows.TryGetValue(handle, out row))
        {
            return true;
        }
        return TryResolveCommitted(handle, out row);
    }

    /// <summary>单写者安装已受理的本批身份映射；中段失败恢复旧槽与业务映射并丢弃本批，不回拨发号水位。</summary>
    public void Commit()
    {
        if (touchedSlots.Count == 0)
        {
            ClearWorking();
            return;
        }
        bool installing = false;
        try
        {
            PrepareCommit();
            installing = true;
            InstallCommit();
        }
        catch
        {
            if (installing)
            {
                RestoreCommit();
            }
            RepairFree();
            throw;
        }
        finally
        {
            ClearWorking();
            commitBindings.Clear();
            commitMappings.Clear();
        }
    }

    private void PrepareCommit()
    {
        commitBindings.EnsureCapacity(touchedSlots.Count);
        foreach (int slot in touchedSlots)
        {
#if C2_ATOMIC_TEST
            global::WorldSpatial.V1.Contracts.X07StructureDiagnostics.Count("New.Visit.Slot.EntityHandleStore.305", 1);
#endif
            if ((uint)slot >= (uint)allocated || !working.TryGetValue(slot, out WorkingBinding current))
            {
                throw new InvalidOperationException("Missing working identity binding.");
            }
            Binding previous = slots[slot].Committed;
            if (previous.Generation != 0)
            {
                if (!committedById.TryGetValue(previous.Key, out int mapped) || mapped != slot)
                {
                    throw new InvalidOperationException("Committed business identity does not match its slot.");
                }
                CaptureMapping(previous.Key);
            }
            Binding next = default;
            if (current.Handle != default)
            {
                if (!IsWellFormed(current.Handle) || current.Handle.Slot != slot ||
                    current.Handle.Generation > slots[slot].LastIssued || current.Row < 0)
                {
                    throw new InvalidOperationException("Invalid working identity binding.");
                }
                next = new Binding { Key = current.Key, Generation = current.Handle.Generation, Row = current.Row };
                CaptureMapping(next.Key);
            }
            commitBindings.Add(new CommitBindingChange { Slot = slot, Previous = previous, Next = next });
#if C2_ATOMIC_TEST
            global::WorldSpatial.V1.Contracts.X07StructureDiagnostics.Count("New.Journal.HandleBinding", 1);
#endif
        }
        foreach (CommitBindingChange binding in commitBindings)
        {
#if C2_ATOMIC_TEST
            global::WorldSpatial.V1.Contracts.X07StructureDiagnostics.Count("New.Visit.Local.EntityHandleStore.333", 1);
#endif
            if (binding.Next.Generation == 0)
            {
                continue;
            }
            CommitMappingChange mapping = commitMappings[binding.Next.Key];
            if (mapping.NextSlot >= 0 ||
                (mapping.PreviousSlot >= 0 && !touchedSlots.Contains(mapping.PreviousSlot)))
            {
                throw new InvalidOperationException("Conflicting final business identity mapping.");
            }
            mapping.NextSlot = binding.Slot;
            commitMappings[binding.Next.Key] = mapping;
        }

        int removals = 0;
        int additions = 0;
        foreach (KeyValuePair<long, CommitMappingChange> entry in commitMappings)
        {
#if C2_ATOMIC_TEST
            global::WorldSpatial.V1.Contracts.X07StructureDiagnostics.Count("New.Visit.Local.EntityHandleStore.351", 1);
#endif
            CommitMappingChange mapping = entry.Value;
            if (mapping.PreviousSlot == mapping.NextSlot)
            {
                continue;
            }
            if (mapping.PreviousSlot >= 0)
            {
                removals++;
            }
            if (mapping.NextSlot >= 0)
            {
                additions++;
            }
        }
        // 先移除全部真正变化的旧映射，再添加新映射；只预留最终必要数量。
        // 原字典的容量足以恢复旧映射，不必复制整个世界。
        if (additions > 0)
        {
            committedById.EnsureCapacity(checked(committedById.Count - removals + additions));
        }
    }

    private void CaptureMapping(long key)
    {
        if (commitMappings.ContainsKey(key))
        {
            return;
        }
        int previousSlot = -1;
        if (committedById.TryGetValue(key, out int mapped))
        {
            if ((uint)mapped >= (uint)allocated ||
                slots[mapped].Committed.Generation == 0 || slots[mapped].Committed.Key != key)
            {
                throw new InvalidOperationException("Invalid committed business identity mapping.");
            }
            previousSlot = mapped;
        }
        commitMappings.Add(key, new CommitMappingChange { PreviousSlot = previousSlot, NextSlot = -1 });
#if C2_ATOMIC_TEST
        global::WorldSpatial.V1.Contracts.X07StructureDiagnostics.Count("New.Journal.HandleMapping", 1);
#endif
    }

    private void InstallCommit()
    {
        foreach (KeyValuePair<long, CommitMappingChange> entry in commitMappings)
        {
#if C2_ATOMIC_TEST
            global::WorldSpatial.V1.Contracts.X07StructureDiagnostics.Count("New.Visit.Local.EntityHandleStore.396", 1);
#endif
            CommitMappingChange mapping = entry.Value;
            if (mapping.PreviousSlot >= 0 && mapping.PreviousSlot != mapping.NextSlot)
            {
                if (!committedById.Remove(entry.Key, out int removed) || removed != mapping.PreviousSlot)
                {
                    throw new InvalidOperationException("Committed business identity removal conflict.");
                }
#if C2_ATOMIC_TEST
                AfterCommitWrite?.Invoke("mapping-remove");
#endif
            }
        }
        foreach (KeyValuePair<long, CommitMappingChange> entry in commitMappings)
        {
#if C2_ATOMIC_TEST
            global::WorldSpatial.V1.Contracts.X07StructureDiagnostics.Count("New.Visit.Local.EntityHandleStore.410", 1);
#endif
            CommitMappingChange mapping = entry.Value;
            if (mapping.NextSlot >= 0 && mapping.PreviousSlot != mapping.NextSlot)
            {
                if (!committedById.TryAdd(entry.Key, mapping.NextSlot))
                {
                    throw new InvalidOperationException("Committed business identity insertion conflict.");
                }
#if C2_ATOMIC_TEST
                global::WorldSpatial.V1.Contracts.X07StructureDiagnostics.Count("Affected.HandleMapping", 1);
#endif
#if C2_ATOMIC_TEST
                AfterCommitWrite?.Invoke("mapping-add");
#endif
            }
        }
        foreach (CommitBindingChange binding in commitBindings)
        {
#if C2_ATOMIC_TEST
            global::WorldSpatial.V1.Contracts.X07StructureDiagnostics.Count("New.Visit.Local.EntityHandleStore.424", 1);
#endif
            slots[binding.Slot].Committed = binding.Next;
#if C2_ATOMIC_TEST
            global::WorldSpatial.V1.Contracts.X07StructureDiagnostics.Count("Affected.HandleSlot", 1);
#endif
#if C2_ATOMIC_TEST
            AfterCommitWrite?.Invoke("slot-install");
#endif
        }
    }

    private void RestoreCommit()
    {
        // 已触碰的键先全部移除，再按原存在位和原槽恢复，避免跨槽同ID互相覆盖。
        // 只恢复 Committed，不覆盖 Slot.LastIssued：已发出的失败候选永久作废。
        foreach (KeyValuePair<long, CommitMappingChange> entry in commitMappings)
        {
#if C2_ATOMIC_TEST
            global::WorldSpatial.V1.Contracts.X07StructureDiagnostics.Count("New.Visit.Local.EntityHandleStore.437", 1);
#endif
            committedById.Remove(entry.Key);
        }
        foreach (KeyValuePair<long, CommitMappingChange> entry in commitMappings)
        {
#if C2_ATOMIC_TEST
            global::WorldSpatial.V1.Contracts.X07StructureDiagnostics.Count("New.Visit.Local.EntityHandleStore.441", 1);
#endif
            if (entry.Value.PreviousSlot >= 0)
            {
                committedById.Add(entry.Key, entry.Value.PreviousSlot);
            }
        }
        foreach (CommitBindingChange binding in commitBindings)
        {
#if C2_ATOMIC_TEST
            global::WorldSpatial.V1.Contracts.X07StructureDiagnostics.Count("New.Visit.Local.EntityHandleStore.448", 1);
#endif
            slots[binding.Slot].Committed = binding.Previous;
        }
    }

    /// <summary>丢弃本批工作层改动；已对调用方发出的待提交世代永不回绕复用。</summary>
    public void AbortPending()
    {
        RepairFree();
        ClearWorking();
    }

    private void ClearWorking()
    {
        working.Clear();
        workingById.Clear();
        recordedRows.Clear();
        touchedSlots.Clear();
    }

    // 提交失败时映射已恢复，撤销不回拨代次水位。包括本批新增又撤销的槽。
    private void RepairFree()
    {
        foreach (int slot in touchedSlots)
        {
            Mark(slot, slots[slot].Committed.Generation == 0 && slots[slot].LastIssued < generationLimit);
        }
    }

    private void ResizeFree(int length)
    {
        if (length == 0) return;
        int levels = 1;
        int words = (int)((length + 63L) >> 6);
        for (int size = words; size > 1; size = (size + 63) >> 6) levels++;
        var next = new ulong[levels][];
        next[0] = new ulong[words];
        if (free.Length > 0) free[0].CopyTo(next[0], 0);
        for (int i = 1; i < levels; i++)
        {
            ulong[] lower = next[i - 1];
            next[i] = new ulong[(lower.Length + 63) >> 6];
            for (int j = 0; j < lower.Length; j++)
                if (lower[j] != 0) next[i][j >> 6] |= 1UL << (j & 63);
        }
        free = next;
    }

    private void Mark(int slot, bool available)
    {
        int index = slot;
        for (int level = 0; level < free.Length; level++)
        {
            ref ulong bits = ref free[level][index >> 6];
            ulong mask = 1UL << (index & 63);
            if (((bits & mask) != 0) == available) return;
            if (level == 0) freeCount += available ? 1 : -1;
            bool empty = bits == 0;
            bits ^= mask;
            if (empty == (bits == 0)) return;
            index >>= 6;
        }
    }

    private int FirstFree()
    {
        int index = 0;
        for (int level = free.Length - 1; level >= 0; level--)
            index = (index << 6) + System.Numerics.BitOperations.TrailingZeroCount(free[level][index]);
        return index;
    }

    private int SelectCreateSlot(long entityId)
    {
        if (committedById.TryGetValue(entityId, out int oldSlot) &&
            CurrentHandle(oldSlot) == default &&
            (!working.ContainsKey(oldSlot) || working[oldSlot].Handle == default) &&
            slots[oldSlot].LastIssued < generationLimit && slots[oldSlot].LastIssued < long.MaxValue)
        {
            return oldSlot;
        }
        if (freeCount != 0)
        {
            return FirstFree();
        }
        int next = checked(allocated + 1);
        if (next > slots.Length)
        {
            int length = (int)Math.Min(Array.MaxLength, Math.Max(next, Math.Max(4L, 2L * slots.Length)));
            if (next > length)
            {
                throw new InvalidOperationException("The identity slot table is full.");
            }
            ResizeFree(length);
            Array.Resize(ref slots, length);
            committedById.EnsureCapacity(length);
            workingById.EnsureCapacity(length);
        }
        int slot = allocated++;
        slots[slot].Committed = default;
        slots[slot].LastIssued = 0;
        return slot;
    }

    private EntityHandle CurrentHandle(int slot)
    {
        if ((uint)slot >= (uint)allocated)
        {
            return default;
        }
        if (working.TryGetValue(slot, out WorkingBinding current))
        {
            return current.Handle;
        }
        return CommittedHandle(slot);
    }

    private EntityHandle CommittedHandle(int slot)
    {
        Binding binding = slots[slot].Committed;
        return binding.Generation == 0
            ? default
            : new EntityHandle(owner, slot, binding.Generation);
    }

    private static bool BindingMatches(Binding binding, EntityHandle handle)
    {
        return binding.Generation == handle.Generation;
    }

    private bool IsWellFormed(EntityHandle handle)
    {
        return handle.Owner == owner && handle.Slot >= 0 && handle.Generation > 0;
    }
}
