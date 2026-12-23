using System;
using System.Collections.Generic;
using WorldSpatial.V1.Contracts;

namespace WorldSpatial.V1.Storage.Handles;

/// <summary>单写者、单世界的实体身份槽表；读已提交版本，写校验包含本批变化。</summary>
public sealed class EntityHandleStore
{
    // Generation==0 表示空；Key/Row 仅在相应版本有效时有意义。
    /// <summary>一个读取或写入版本的业务标识、世代及短期行绑定。</summary>
    private struct Binding
    {
        public long Key;
        public long Generation;
        public int Row;
    }

    /// <summary>单槽读写版本及不随事务回滚的世代水位。</summary>
    private struct Slot
    {
        public Binding Committed;
        public Binding Pending;
        public long LastIssued;
        public int NextFree;
        public bool Dirty;
    }

    private readonly WorldSession owner;
    private readonly long generationLimit;
    private readonly Dictionary<long, int> committedById;
    private readonly Dictionary<long, int> stagedById;
    private readonly List<int> dirty;
    private Slot[] slots;
    private int allocated;
    private int firstFree = -1;

    /// <summary>创建世界私有的槽表；代次上限是包含边界，耗尽后退休。</summary>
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
        stagedById = new Dictionary<long, int>(initialCapacity);
        dirty = new List<int>(initialCapacity);
    }

    /// <summary>已提交的活体数；待提交创建和销毁不影响此数。</summary>
    public int Count => committedById.Count;

    /// <summary>为一次待提交创建锁定永不重复的本槽代次；失败时返回无效柄。</summary>
    public EntityHandle StageCreate(long entityId, int row)
    {
        if (row < 0 || stagedById.ContainsKey(entityId))
        {
            return default;
        }
        int slot = -1;
        if (committedById.TryGetValue(entityId, out int old))
        {
            ref Slot prior = ref slots[old];
            if (!prior.Dirty || prior.Pending.Generation != 0)
            {
                return default;
            }
            // 先删后建可复用本槽，但已发代次即使事务撤销也绝不倒拨。
            if (prior.LastIssued < generationLimit)
            {
                slot = old;
            }
        }
        if (slot < 0)
        {
            slot = AcquireSlot();
        }
        MarkDirty(slot);
        ref Slot s = ref slots[slot];
        long gen = ++s.LastIssued;
        s.Pending = new Binding { Key = entityId, Row = row, Generation = gen };
        stagedById.Add(entityId, slot);
        return new EntityHandle(owner, slot, gen);
    }

    /// <summary>只移除本世界本世代；提交前，读侧仍能定位旧实体。</summary>
    public bool StageRemove(EntityHandle handle)
    {
        if (!TryResolveWritable(handle, out _))
        {
            return false;
        }
        int i = handle.Slot;
        MarkDirty(i);
        stagedById.Remove(slots[i].Pending.Key);
        slots[i].Pending = default;
        return true;
    }

    /// <summary>密集行移动仅修改定位结果，不改变外部身份。</summary>
    public bool StageRemap(EntityHandle handle, int newRow)
    {
        if (newRow < 0 || !TryResolveWritable(handle, out int oldRow))
        {
            return false;
        }
        if (oldRow != newRow)
        {
            MarkDirty(handle.Slot);
            slots[handle.Slot].Pending.Row = newRow;
        }
        return true;
    }

    /// <summary>按业务 ID 在本世界已提交的映射查当前身份，未命中为 default。</summary>
    public bool TryFindById(long entityId, out EntityHandle handle)
    {
        if (committedById.TryGetValue(entityId, out int slot))
        {
            handle = new EntityHandle(owner, slot, slots[slot].Committed.Generation);
            return true;
        }
        handle = default;
        return false;
    }

    /// <summary>取已提交版本中的行号；失败时输出 −1。</summary>
    public bool TryResolveCommitted(EntityHandle handle, out int row)
    {
        return TryResolve(handle, false, out row);
    }

    /// <summary>供本批写入或迟到指令校验；不能作为已发布视图。</summary>
    public bool TryResolveWritable(EntityHandle handle, out int row)
    {
        return TryResolve(handle, true, out row);
    }

    /// <summary>单写者提交：先释放所有旧 ID，再发布新绑定；过程中不发回调。</summary>
    public void Commit()
    {
        for (int j = 0; j < dirty.Count; j++)
        {
            ref Slot s = ref slots[dirty[j]];
            if (s.Committed.Generation != 0 &&
                (s.Pending.Generation == 0 || s.Committed.Key != s.Pending.Key))
            {
                committedById.Remove(s.Committed.Key);
            }
        }
        for (int j = 0; j < dirty.Count; j++)
        {
            int i = dirty[j];
            ref Slot s = ref slots[i];
            if (s.Pending.Generation != 0 &&
                (s.Committed.Generation == 0 || s.Committed.Key != s.Pending.Key))
            {
                committedById[s.Pending.Key] = i;
            }
            s.Committed = s.Pending;
            EndSlot(i);
        }
        EndBatch();
    }

    /// <summary>丢弃本批改动，已对调用方发出的待提交世代永不再发。</summary>
    public void AbortPending()
    {
        for (int j = 0; j < dirty.Count; j++)
        {
            EndSlot(dirty[j]);
        }
        EndBatch();
    }

    private bool TryResolve(EntityHandle h, bool writable, out int row)
    {
        if (h.Owner == owner && (uint)h.Slot < (uint)allocated && h.Generation > 0)
        {
            ref Slot s = ref slots[h.Slot];
            ref Binding target = ref (writable && s.Dirty ? ref s.Pending : ref s.Committed);
            if (target.Generation == h.Generation)
            {
                row = target.Row;
                return true;
            }
        }
        row = -1;
        return false;
    }

    private int AcquireSlot()
    {
        if (firstFree >= 0)
        {
            int i = firstFree;
            firstFree = slots[i].NextFree;
            return i;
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
        }
        return allocated++;
    }

    private void MarkDirty(int i)
    {
        ref Slot s = ref slots[i];
        if (!s.Dirty)
        {
            dirty.Add(i);
            s.Pending = s.Committed;
            s.Dirty = true;
        }
    }

    private void EndSlot(int i)
    {
        ref Slot s = ref slots[i];
        s.Dirty = false;
        s.Pending = default;
        if (s.Committed.Generation == 0 && s.LastIssued < generationLimit)
        {
            s.NextFree = firstFree;
            firstFree = i;
        }
    }

    private void EndBatch()
    {
        stagedById.Clear();
        dirty.Clear();
    }
}
