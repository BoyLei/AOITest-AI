using System;
using System.Collections.Generic;
using AOITest.Research.Deadlines;
using FishMMO.Core;

namespace WorldSpatial.V1.Deadline
{
    /// <summary>
    /// 通过 FishMMO 时间轮实现 M1 通用 Deadline 合同：按绝对到期时刻与受理次序交付带票到期序列，单写者使用，不自启线程、时钟或回调。
    /// </summary>
    public sealed class FishMMODeadlineScheduler : DeadlineSchedulerBase, IDeadlineCapacityReservation
    {
        private enum EntryLocation
        {
            Free,
            Wheel,
            Far,
            Ready
        }

        private struct Entry
        {
            internal DeadlineOwner Owner;
            internal long Due;
            internal long SlotGeneration;
            internal long Revision;
            internal int HeapIndex;
            internal EntryLocation Location;
        }

        private const int MaxSpokes = 65536;
        private Entry[] entries;
        private readonly TimerWheel wheel;
        private readonly List<int> fired;
        private int[] farHeap;
        private int[] readyHeap;
        private int[] free;
        private readonly Dictionary<DeadlineOwner, int> owners;
        private int farCount;
        private int readyCount;
        private int freeCount;
        private long now;
        private long epoch = 1;
        private long sequence;
        private bool disposed;
        private bool exhausted;
        private bool faulted;

#if AOI_GROWTH_TEST
        /// <summary>独立测试在原轮增长后、适配数组安装前模拟资源失败；正常生产不编译此入口。</summary>
        internal Action AfterNativeCapacityGrowth { get; set; }
#endif

        /// <summary>当前已安装的实际预约槽容量，用于内部诊断。</summary>
        internal int ReservedCapacity => entries.Length;

        int IDeadlineCapacityReservation.ReservedCapacity
        {
            get
            {
                CheckOpen();
                return ReservedCapacity;
            }
        }

        /// <summary>当前调度器时钟的绝对刻度。</summary>
        public override long NowTick
        {
            get
            {
                return now;
            }
        }

        /// <summary>
        /// 创建可显式预留容量的 FishMMO 时间轮调度器；超出时间轮 32 位半程窗口的预约保存在远端索引中，进入窗口后由时间轮到期投递。
        /// </summary>
        /// <param name="capacity">初始预约槽预留量，必须大于零。</param>
        /// <param name="startTick">初始非负绝对刻度。</param>
        /// <param name="spokes">时间轮槽数，必须为 1 到 65536，向上取整为 2 的幂。</param>
        public FishMMODeadlineScheduler(int capacity, long startTick = 0, int spokes = 256)
        {
            if (capacity <= 0 || capacity > DeadlineProviders.MaximumSafeCapacity)
            {
                throw new ArgumentOutOfRangeException(nameof(capacity));
            }
            if (startTick < 0)
            {
                throw new ArgumentOutOfRangeException(nameof(startTick));
            }
            if (spokes < 1 || spokes > MaxSpokes)
            {
                throw new ArgumentOutOfRangeException(nameof(spokes));
            }
            entries = new Entry[capacity];
            farHeap = new int[capacity];
            readyHeap = new int[capacity];
            free = new int[capacity];
            fired = new List<int>(capacity);
            owners = new Dictionary<DeadlineOwner, int>(capacity);
            wheel = new TimerWheel(spokes, capacity, unchecked((uint)startTick));
            ClearEntries(startTick);
        }

        private void CheckOpen()
        {
            if (disposed)
            {
                throw new ObjectDisposedException(nameof(FishMMODeadlineScheduler));
            }
            CheckResourceAvailable();
        }

        private void CheckResourceAvailable()
        {
            if (faulted)
            {
                throw new InvalidOperationException("Deadline scheduler retired after capacity growth failure.");
            }
        }

        void IDeadlineCapacityReservation.ReserveCapacity(int requiredCapacity)
        {
            CheckOpen();
            int previousCapacity = ReservedCapacity;
            int target = DeadlineProviders.GetCapacityTarget(previousCapacity, requiredCapacity);
            if (target == previousCapacity)
            {
                return;
            }

            // 新预约槽必须和原轮使用同一份下标。先准备适配数组和辅助容器，
            // 再增长原轮，最后一次性安装数组；有效票据/时钟/已有索引无需重签。
            try
            {
                Entry[] expandedEntries = new Entry[target];
                int[] expandedFarHeap = new int[target];
                int[] expandedReadyHeap = new int[target];
                int[] expandedFree = new int[target];
                Array.Copy(entries, expandedEntries, previousCapacity);
                Array.Copy(farHeap, expandedFarHeap, farCount);
                Array.Copy(readyHeap, expandedReadyHeap, readyCount);
                Array.Copy(free, expandedFree, freeCount);
                int expandedFreeCount = freeCount + target - previousCapacity;
                for (int i = 0; i < target - previousCapacity; i++)
                {
                    expandedFree[freeCount + i] = target - 1 - i;
                    expandedEntries[previousCapacity + i].HeapIndex = -1;
                }

                owners.EnsureCapacity(target);
                fired.EnsureCapacity(target);
                wheel.EnsureCapacity(target);
#if AOI_GROWTH_TEST
                AfterNativeCapacityGrowth?.Invoke();
#endif
                if (wheel.Capacity < target)
                {
                    throw new InvalidOperationException("The original FishMMO wheel did not reserve the requested capacity.");
                }

                entries = expandedEntries;
                farHeap = expandedFarHeap;
                readyHeap = expandedReadyHeap;
                free = expandedFree;
                freeCount = expandedFreeCount;
            }
            catch
            {
                // 上游 EnsureCapacity 会逐个增长原数组；真正资源失败后无法保证其内部一致。
                // 退休本实例，禁止继续预约/推进/清理原轮。既不重建轮也不假称 OOM 可恢复。
                faulted = true;
                throw;
            }
        }

        private void ClearEntries(long tick)
        {
            owners.Clear();
            Array.Clear(entries, 0, entries.Length);
            for (int i = 0; i < free.Length; i++)
            {
                free[i] = free.Length - 1 - i;
            }
            freeCount = free.Length;
            farCount = 0;
            readyCount = 0;
            fired.Clear();
            wheel.Clear(unchecked((uint)tick));
            sequence = 0;
            now = tick;
        }

        private bool CanIssue(long due)
        {
            if (disposed || exhausted || due <= now)
            {
                return false;
            }
            if (sequence != long.MaxValue)
            {
                return true;
            }
            exhausted = true;
            return false;
        }

        private bool Matches(DeadlineTicket ticket, out int slot)
        {
            long ticketEpoch;
            long generation;
            long revision;
            if (!TryUnpack(ticket, out ticketEpoch, out slot, out generation, out revision) || disposed || ticketEpoch != epoch || (uint)slot >= (uint)entries.Length)
            {
                return false;
            }
            return entries[slot].Location != EntryLocation.Free
                && entries[slot].SlotGeneration == generation
                && entries[slot].Revision == revision;
        }

        private DeadlineTicket Receipt(int slot)
        {
            return Issue(epoch, slot, entries[slot].SlotGeneration, entries[slot].Revision);
        }

        /// <summary>预约严格未来时刻；失败返回默认票且不改变任何已有预约或时钟。</summary>
        public override bool TrySchedule(DeadlineOwner owner, long dueTick, out DeadlineTicket ticket)
        {
            CheckResourceAvailable();
            ticket = default(DeadlineTicket);
            if (!owner.IsValid || !CanIssue(dueTick) || owners.ContainsKey(owner))
            {
                return false;
            }
            if (freeCount == 0)
            {
                if (ReservedCapacity == DeadlineProviders.MaximumSafeCapacity)
                {
                    return false;
                }
                // 仅合法新预约在实际槽位用尽时增长；仍使用同一原轮与 C02 预留动作。
                ((IDeadlineCapacityReservation)this).ReserveCapacity(checked(ReservedCapacity + 1));
            }
            int slot = free[freeCount - 1];
            if (entries[slot].SlotGeneration == long.MaxValue)
            {
                exhausted = true;
                return false;
            }
            --freeCount;
            ref Entry entry = ref entries[slot];
            entry.SlotGeneration++;
            entry.Owner = owner;
            entry.Due = dueTick;
            entry.Revision = ++sequence;
            entry.HeapIndex = -1;
            owners.Add(owner, slot);
            Arm(slot);
            ticket = Receipt(slot);
            return true;
        }

        /// <summary>改签旧票到新的严格未来时刻；成功后旧票失效并获得新受理次序，失败时旧票仍有效。</summary>
        public override bool TryReschedule(DeadlineTicket old, long dueTick, out DeadlineTicket replacement)
        {
            CheckResourceAvailable();
            replacement = default(DeadlineTicket);
            int slot;
            if (!Matches(old, out slot) || !CanIssue(dueTick))
            {
                return false;
            }
            RemoveFromLocation(slot);
            entries[slot].Due = dueTick;
            entries[slot].Revision = ++sequence;
            Arm(slot);
            replacement = Receipt(slot);
            return true;
        }

        /// <summary>撤销指定有效票；已消费、过期、跨后端或跨世代票不被接受。</summary>
        public override bool TryCancel(DeadlineTicket ticket)
        {
            CheckResourceAvailable();
            int slot;
            if (!Matches(ticket, out slot))
            {
                return false;
            }
            RemoveEntry(slot);
            return true;
        }

        /// <summary>推进时钟而不投递；有未取完的当前到期项时拒绝推进，同刻重复推进无副作用。</summary>
        public override void AdvanceTo(long nowTick)
        {
            CheckOpen();
            if (nowTick < now)
            {
                throw new ArgumentOutOfRangeException(nameof(nowTick));
            }
            if (nowTick == now)
            {
                return;
            }
            if (readyCount > 0)
            {
                throw new InvalidOperationException("Drain or retire outstanding due items in this tick before advancing.");
            }
            if (nowTick - now > int.MaxValue)
            {
                AdvanceWheel(now + int.MaxValue);
                wheel.Clear(unchecked((uint)nowTick));
            }
            else
            {
                AdvanceWheel(nowTick);
            }
            now = nowTick;
            while (farCount > 0 && entries[farHeap[0]].Due <= now)
            {
                int slot = PopHeap(farHeap, ref farCount);
                entries[slot].Location = EntryLocation.Ready;
                PushHeap(readyHeap, ref readyCount, slot);
            }
        }

        /// <summary>按 (到期时刻, 受理次序) 顺序取至多 length 个到期项；未取完时 moreDue 为真。</summary>
        public override int DrainDue(DeadlineDue[] output, int offset, int length, out bool moreDue)
        {
            CheckOpen();
            if (output == null)
            {
                throw new ArgumentNullException(nameof(output));
            }
            if (offset < 0 || length < 1 || offset > output.Length - length)
            {
                throw new ArgumentOutOfRangeException();
            }
            int n = 0;
            while (n < length && readyCount > 0)
            {
                int slot = PopHeap(readyHeap, ref readyCount);
                Entry entry = entries[slot];
                DeadlineDue due = Delivery(entry.Owner, Receipt(slot), entry.Due);
                output[offset + n++] = due;
                RemoveDrained(slot);
            }
            moreDue = readyCount > 0;
            return n;
        }

        /// <summary>以新的 epoch 和指定非负刻度重启；旧票全部失效，epoch 无法递增时退休实例并抛 OverflowException。</summary>
        public override void Reset(long startTick)
        {
            CheckOpen();
            if (startTick < 0)
            {
                throw new ArgumentOutOfRangeException(nameof(startTick));
            }
            if (epoch == long.MaxValue || exhausted)
            {
                Dispose();
                throw new OverflowException("Instance retired; create a new identity.");
            }
            ++epoch;
            ClearEntries(startTick);
        }

        /// <summary>幂等释放并清空所有未完成预约。</summary>
        public override void Dispose()
        {
            if (disposed)
            {
                return;
            }
            disposed = true;
            if (!faulted)
            {
                ClearEntries(0);
            }
        }

        private void Arm(int slot)
        {
            long delay = entries[slot].Due - now;
            if (delay <= int.MaxValue)
            {
                wheel.Schedule(slot, unchecked((uint)entries[slot].Due));
                entries[slot].Location = EntryLocation.Wheel;
            }
            else
            {
                entries[slot].Location = EntryLocation.Far;
                PushHeap(farHeap, ref farCount, slot);
            }
        }

        private void AdvanceWheel(long tick)
        {
            fired.Clear();
            wheel.Advance(unchecked((uint)tick), fired);
            for (int i = 0; i < fired.Count; i++)
            {
                int slot = fired[i];
                if (entries[slot].Location != EntryLocation.Wheel)
                {
                    continue;
                }
                entries[slot].Location = EntryLocation.Ready;
                entries[slot].HeapIndex = -1;
                PushHeap(readyHeap, ref readyCount, slot);
            }
        }

        private void RemoveFromLocation(int slot)
        {
            EntryLocation location = entries[slot].Location;
            if (location == EntryLocation.Wheel)
            {
                wheel.Cancel(slot);
            }
            else if (location == EntryLocation.Far)
            {
                RemoveHeapAt(farHeap, ref farCount, entries[slot].HeapIndex);
            }
            else if (location == EntryLocation.Ready)
            {
                RemoveHeapAt(readyHeap, ref readyCount, entries[slot].HeapIndex);
            }
            entries[slot].Location = EntryLocation.Free;
            entries[slot].HeapIndex = -1;
        }

        private void RemoveEntry(int slot)
        {
            DeadlineOwner owner = entries[slot].Owner;
            RemoveFromLocation(slot);
            owners.Remove(owner);
            entries[slot].Owner = default(DeadlineOwner);
            entries[slot].Due = 0;
            entries[slot].Revision = 0;
            free[freeCount++] = slot;
        }

        private void RemoveDrained(int slot)
        {
            DeadlineOwner owner = entries[slot].Owner;
            owners.Remove(owner);
            entries[slot].Owner = default(DeadlineOwner);
            entries[slot].Due = 0;
            entries[slot].Revision = 0;
            entries[slot].Location = EntryLocation.Free;
            entries[slot].HeapIndex = -1;
            free[freeCount++] = slot;
        }

        private bool Less(int left, int right)
        {
            return entries[left].Due < entries[right].Due
                || (entries[left].Due == entries[right].Due && entries[left].Revision < entries[right].Revision);
        }

        private void SwapHeap(int[] heap, int left, int right)
        {
            int a = heap[left];
            int b = heap[right];
            heap[left] = b;
            heap[right] = a;
            entries[b].HeapIndex = left;
            entries[a].HeapIndex = right;
        }

        private void PushHeap(int[] heap, ref int count, int slot)
        {
            int index = count++;
            heap[index] = slot;
            entries[slot].HeapIndex = index;
            while (index > 0)
            {
                int parent = (index - 1) / 2;
                if (!Less(heap[index], heap[parent]))
                {
                    break;
                }
                SwapHeap(heap, index, parent);
                index = parent;
            }
        }

        private int PopHeap(int[] heap, ref int count)
        {
            int min = heap[0];
            --count;
            if (count > 0)
            {
                heap[0] = heap[count];
                entries[heap[0]].HeapIndex = 0;
                DownHeap(heap, count, 0);
            }
            entries[min].HeapIndex = -1;
            return min;
        }

        private void DownHeap(int[] heap, int count, int index)
        {
            int slot = heap[index];
            while (true)
            {
                int left = index * 2 + 1;
                if (left >= count)
                {
                    break;
                }
                int best = left;
                if (left + 1 < count && Less(heap[left + 1], heap[left]))
                {
                    best = left + 1;
                }
                if (!Less(heap[best], slot))
                {
                    break;
                }
                heap[index] = heap[best];
                entries[heap[index]].HeapIndex = index;
                index = best;
            }
            heap[index] = slot;
            entries[slot].HeapIndex = index;
        }

        private void RemoveHeapAt(int[] heap, ref int count, int index)
        {
            int last = heap[--count];
            if (index == count)
            {
                return;
            }
            heap[index] = last;
            entries[last].HeapIndex = index;
            if (index > 0 && Less(heap[index], heap[(index - 1) / 2]))
            {
                while (index > 0)
                {
                    int parent = (index - 1) / 2;
                    if (!Less(heap[index], heap[parent]))
                    {
                        break;
                    }
                    SwapHeap(heap, index, parent);
                    index = parent;
                }
            }
            else
            {
                DownHeap(heap, count, index);
            }
        }
    }
}
