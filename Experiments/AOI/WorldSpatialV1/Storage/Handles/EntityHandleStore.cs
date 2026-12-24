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

    private readonly WorldSession owner;
    private readonly long generationLimit;
    private readonly Dictionary<long, int> committedById;
    private readonly Dictionary<long, int> workingById;
    private readonly Dictionary<int, WorkingBinding> working;
    private readonly Dictionary<EntityHandle, int> recordedRows;
    private readonly HashSet<int> touchedSlots;
    private Slot[] slots;
    private int allocated;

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
        if (working.TryGetValue(handle.Slot, out WorkingBinding current))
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

    /// <summary>单写者提交：把所有工作层生命周期变更一次发布到已提交映射，不发回调。</summary>
    public void Commit()
    {
        foreach (int slot in touchedSlots)
        {
            Binding previous = slots[slot].Committed;
            working.TryGetValue(slot, out WorkingBinding current);
            Binding next = current.Handle == default
                ? default
                : new Binding { Key = current.Key, Generation = current.Handle.Generation, Row = current.Row };
            if (previous.Generation != 0 &&
                (next.Generation == 0 || previous.Key != next.Key || previous.Generation != next.Generation))
            {
                if (committedById.TryGetValue(previous.Key, out int mapped) && mapped == slot)
                {
                    committedById.Remove(previous.Key);
                }
            }
            if (next.Generation != 0)
            {
                committedById[next.Key] = slot;
            }
            slots[slot].Committed = next;
        }
        ClearWorking();
    }

    /// <summary>丢弃本批工作层改动；已对调用方发出的待提交世代永不回绕复用。</summary>
    public void AbortPending()
    {
        ClearWorking();
    }

    private void ClearWorking()
    {
        working.Clear();
        workingById.Clear();
        recordedRows.Clear();
        touchedSlots.Clear();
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
        for (int i = 0; i < allocated; i++)
        {
            if (CurrentHandle(i) == default && slots[i].LastIssued < generationLimit &&
                slots[i].LastIssued < long.MaxValue)
            {
                return i;
            }
        }
        int next = checked(allocated + 1);
        if (next > slots.Length)
        {
            int length = (int)Math.Min(Array.MaxLength, Math.Max(next, Math.Max(4L, 2L * slots.Length)));
            if (next > length)
            {
                throw new InvalidOperationException("The identity slot table is full.");
            }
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
