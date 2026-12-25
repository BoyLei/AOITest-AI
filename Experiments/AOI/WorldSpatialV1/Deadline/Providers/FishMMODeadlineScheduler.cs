using System;
using System.Collections.Generic;
using AOITest.Research.Deadlines;
using FishMMO.Core;

namespace WorldSpatial.V1.Deadline
{
    /// <summary>Deadline 调度器实际拒绝一次物理操作的原因分类；仅描述本次操作结果，不携带或改变调度器状态。</summary>
    internal enum DeadlineFailureReason
    {
        /// <summary>操作实际成功。</summary>
        None,
        /// <summary>合法预约在容量安全上界处没有可用槽位。</summary>
        Capacity,
        /// <summary>受理顺序或槽位世代已达可表示上界。</summary>
        SequenceOrGenerationExhausted,
        /// <summary>票据不匹配当前实例、代次、槽位或有效预约。</summary>
        TokenMismatch,
        /// <summary>同一所有者已持有有效预约。</summary>
        OwnerMismatch,
        /// <summary>所有者或到期时刻不满足输入条件。</summary>
        InvalidInput,
        /// <summary>由上层逻辑撤票冲突映射使用；物理调度器不产生此原因。</summary>
        CancelConflict,
        /// <summary>调度器已释放，不能继续物理操作。</summary>
        InconsistentState
    }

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

        /// <summary>首次写前像与本次实际触及键；结束只移除这些键，不清历史高水位整张哈希表。</summary>
        private sealed class FirstTouchJournal<TKey, TValue> where TKey : notnull
        {
            private readonly Dictionary<TKey, TValue> before = new();
            private readonly List<TKey> touched = new();

            public void Record(TKey key, TValue value)
            {
                if (!before.TryAdd(key, value))
                {
                    return;
                }
                try
                {
                    touched.Add(key);
#if C2_ATOMIC_TEST
                    global::WorldSpatial.V1.Contracts.X07StructureDiagnostics.Count("New.Journal.FishFirstTouch", 1);
#endif
                }
                catch
                {
                    // 日志登记失败时真实写尚未发生；不留无法按本次键归还的日志项。
                    before.Remove(key);
                    throw;
                }
            }

            public void Restore(Action<TKey, TValue> restore)
            {
                for (int i = 0; i < touched.Count; i++)
                {
#if C2_ATOMIC_TEST
                    global::WorldSpatial.V1.Contracts.X07StructureDiagnostics.Count("New.Visit.Local.FishMMODeadlineScheduler.78", 1);
#endif
                    TKey key = touched[i];
                    restore(key, before[key]);
                }
            }

            public void Clear()
            {
                for (int i = 0; i < touched.Count; i++)
                {
#if C2_ATOMIC_TEST
                    global::WorldSpatial.V1.Contracts.X07StructureDiagnostics.Count("New.Visit.Local.FishMMODeadlineScheduler.87", 1);
#endif
                    before.Remove(touched[i]);
                }
                touched.Clear();
            }
        }

        /// <summary>真实物理事务开始时的标量账，不复制实体或原时间轮。</summary>
        private struct TransactionStart
        {
            internal int Capacity;
            internal int FarCount;
            internal int ReadyCount;
            internal int FreeCount;
            internal long Now;
            internal long Epoch;
            internal long Sequence;
            internal bool Exhausted;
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
        private bool transactionActive;
        private TransactionStart transactionStart;
        private readonly FirstTouchJournal<int, Entry> entryJournal = new();
        private readonly FirstTouchJournal<int, int> farJournal = new();
        private readonly FirstTouchJournal<int, int> readyJournal = new();
        private readonly FirstTouchJournal<int, int> freeJournal = new();
        private readonly FirstTouchJournal<DeadlineOwner, int> ownerJournal = new();

#if AOI_GROWTH_TEST
        /// <summary>独立测试在原轮增长后、适配数组安装前模拟资源失败；正常生产不编译此入口。</summary>
        internal Action AfterNativeCapacityGrowth { get; set; }
#endif

        /// <summary>当前已安装的实际预约槽容量，用于内部诊断。</summary>
        internal int ReservedCapacity => entries.Length;

        /// <summary>当前就绪堆内的物理票数，仅供预约簿预留日志容量，实际交付仍逐票校验。</summary>
        internal int ReadyTicketCount => readyCount;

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

        /// <summary>由受信内部逻辑层开启真实物理事务；不公开临时票据，不在普通帧复制轮。</summary>
        internal void BeginTransaction()
        {
            CheckOpen();
            if (transactionActive)
            {
                throw new InvalidOperationException("A deadline transaction is already active.");
            }
            transactionStart = new TransactionStart
            {
                Capacity = ReservedCapacity,
                FarCount = farCount,
                ReadyCount = readyCount,
                FreeCount = freeCount,
                Now = now,
                Epoch = epoch,
                Sequence = sequence,
                Exhausted = exhausted
            };
            transactionActive = true;
        }

        /// <summary>确认内部物理事务，仅归还本次真实触及的日志。</summary>
        internal void CompleteTransaction()
        {
            CheckTransaction();
            ClearTransaction();
        }

        /// <summary>恢复旧实体槽、旧堆、旧时钟和原票；只在失败时重新挂载同一个真实原轮。</summary>
        internal void RollbackTransaction()
        {
            CheckTransaction();
            try
            {
                entryJournal.Restore((slot, previous) => entries[slot] = previous);
                farJournal.Restore((index, previous) => farHeap[index] = previous);
                readyJournal.Restore((index, previous) => readyHeap[index] = previous);
                freeJournal.Restore((index, previous) => free[index] = previous);
                ownerJournal.Restore((owner, previous) =>
                {
                    if (previous < 0)
                    {
                        owners.Remove(owner);
                    }
                    else
                    {
                        owners[owner] = previous;
                    }
                });

                farCount = transactionStart.FarCount;
                readyCount = transactionStart.ReadyCount;
                freeCount = transactionStart.FreeCount;
                now = transactionStart.Now;
                epoch = transactionStart.Epoch;
                sequence = transactionStart.Sequence;
                exhausted = transactionStart.Exhausted;

                // 成功扩出的储备可保留，但事务内新增槽不带旧票；原free栈顶顺序不变。
                int addedCapacity = ReservedCapacity - transactionStart.Capacity;
                if (addedCapacity > 0)
                {
                    Array.Clear(entries, transactionStart.Capacity, addedCapacity);
                    for (int i = transactionStart.Capacity; i < entries.Length; i++)
                    {
#if C2_ATOMIC_TEST
                        global::WorldSpatial.V1.Contracts.X07StructureDiagnostics.Count("Failure.Visit.FishAddedSlots", 1);
#endif
                        entries[i].HeapIndex = -1;
                    }
                    Array.Copy(free, 0, free, addedCapacity, freeCount);
#if C2_ATOMIC_TEST
                    global::WorldSpatial.V1.Contracts.X07StructureDiagnostics.Count("Failure.Copy.FishFree", freeCount);
#endif
                    for (int i = 0; i < addedCapacity; i++)
                    {
#if C2_ATOMIC_TEST
                        global::WorldSpatial.V1.Contracts.X07StructureDiagnostics.Count("Failure.Visit.FishAddedSlots", 1);
#endif
                        free[i] = entries.Length - 1 - i;
                    }
                    freeCount += addedCapacity;
                }

                // 真正的旧Ready/Far只存在旧堆，绝不能误挂原轮导致重复投递。
                fired.Clear();
                wheel.Clear(unchecked((uint)now));
                for (int slot = 0; slot < entries.Length; slot++)
                {
#if C2_ATOMIC_TEST
                    global::WorldSpatial.V1.Contracts.X07StructureDiagnostics.Count("Failure.Scan.FishCapacity", 1);
#endif
                    if (entries[slot].Location == EntryLocation.Wheel &&
                        !wheel.Schedule(slot, unchecked((uint)entries[slot].Due)))
                    {
                        throw new InvalidOperationException("Unable to restore the original FishMMO wheel entry.");
                    }
#if C2_ATOMIC_TEST
                    if (entries[slot].Location == EntryLocation.Wheel)
                    {
                        global::WorldSpatial.V1.Contracts.X07StructureDiagnostics.Count("Failure.FishReplay", 1);
                    }
#endif
                }
                ClearTransaction();
            }
            catch
            {
                // 真恢复失败不能再对外宣布该真实实例可用；尤其资源错误不得换轮假恢复。
                faulted = true;
                throw;
            }
        }

        private void CheckTransaction()
        {
            CheckOpen();
            if (!transactionActive)
            {
                throw new InvalidOperationException("No deadline transaction is active.");
            }
        }

        private void ClearTransaction()
        {
            entryJournal.Clear();
            farJournal.Clear();
            readyJournal.Clear();
            freeJournal.Clear();
            ownerJournal.Clear();
            transactionActive = false;
        }

        private void RememberEntry(int slot)
        {
            if (transactionActive && slot < transactionStart.Capacity)
            {
                // 事务起点无就绪票时，当前 Ready 槽必已在 Wheel 或 Far 转入前留过前像。
                // 若起点有旧票，仍由首写日志判重，不能跳过旧票首次移堆、撤销或改签。
                if (transactionStart.ReadyCount == 0 && entries[slot].Location == EntryLocation.Ready)
                {
                    return;
                }
                entryJournal.Record(slot, entries[slot]);
            }
        }

        private void RememberHeap(int[] heap, int index)
        {
            if (!transactionActive)
            {
                return;
            }
            if (ReferenceEquals(heap, farHeap))
            {
                if (index < transactionStart.FarCount)
                {
                    farJournal.Record(index, heap[index]);
                }
            }
            else if (index < transactionStart.ReadyCount)
            {
                readyJournal.Record(index, heap[index]);
            }
        }

        private void RememberFree(int index)
        {
            if (transactionActive && index < transactionStart.FreeCount)
            {
                freeJournal.Record(index, free[index]);
            }
        }

        private void RememberOwner(DeadlineOwner owner)
        {
            if (transactionActive)
            {
                ownerJournal.Record(owner, owners.TryGetValue(owner, out int oldSlot) ? oldSlot : -1);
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
#if C2_ATOMIC_TEST
                global::WorldSpatial.V1.Contracts.X07StructureDiagnostics.Count("Cold.Copy.FishEntries", previousCapacity);
#endif
                Array.Copy(farHeap, expandedFarHeap, farCount);
#if C2_ATOMIC_TEST
                global::WorldSpatial.V1.Contracts.X07StructureDiagnostics.Count("Cold.Copy.FishFar", farCount);
#endif
                Array.Copy(readyHeap, expandedReadyHeap, readyCount);
#if C2_ATOMIC_TEST
                global::WorldSpatial.V1.Contracts.X07StructureDiagnostics.Count("Cold.Copy.FishReady", readyCount);
#endif
                Array.Copy(free, expandedFree, freeCount);
#if C2_ATOMIC_TEST
                global::WorldSpatial.V1.Contracts.X07StructureDiagnostics.Count("Cold.Copy.FishFree", freeCount);
#endif
                int expandedFreeCount = freeCount + target - previousCapacity;
                for (int i = 0; i < target - previousCapacity; i++)
                {
#if C2_ATOMIC_TEST
                    global::WorldSpatial.V1.Contracts.X07StructureDiagnostics.Count("New.Visit.Local.FishMMODeadlineScheduler.388", 1);
#endif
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
#if C2_ATOMIC_TEST
                global::WorldSpatial.V1.Contracts.X07StructureDiagnostics.Count("Legacy.Visit.Local.FishMMODeadlineScheduler.424", 1);
#endif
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

        /// <summary>受信预约簿复用真实票校验；同时核实际所有者和绝对期限，不改票、时钟或受理顺序。</summary>
        internal bool MatchesAppointment(DeadlineTicket ticket, DeadlineOwner owner, long dueTick)
        {
            CheckResourceAvailable();
            return Matches(ticket, out int slot) && entries[slot].Owner == owner && entries[slot].Due == dueTick;
        }

        private DeadlineTicket Receipt(int slot)
        {
            return Issue(epoch, slot, entries[slot].SlotGeneration, entries[slot].Revision);
        }

        /// <summary>预约严格未来时刻并返回本次失败原因；失败返回默认票且不改变任何已有预约或时钟。</summary>
        internal bool TrySchedule(DeadlineOwner owner, long dueTick, out DeadlineTicket ticket, out DeadlineFailureReason reason)
        {
            CheckResourceAvailable();
            ticket = default(DeadlineTicket);
            reason = DeadlineFailureReason.None;
            if (!owner.IsValid || dueTick <= now)
            {
                reason = DeadlineFailureReason.InvalidInput;
                return false;
            }
            bool canIssue = CanIssue(dueTick);
            if (disposed)
            {
                reason = DeadlineFailureReason.InconsistentState;
                return false;
            }
            if (owners.ContainsKey(owner))
            {
                reason = DeadlineFailureReason.OwnerMismatch;
                return false;
            }
            if (!canIssue)
            {
                reason = DeadlineFailureReason.SequenceOrGenerationExhausted;
                return false;
            }
            if (freeCount == 0)
            {
                if (ReservedCapacity == DeadlineProviders.MaximumSafeCapacity)
                {
                    reason = DeadlineFailureReason.Capacity;
                    return false;
                }
                // 仅合法新预约在实际槽位用尽时增长；仍使用同一原轮与 C02 预留动作。
                ((IDeadlineCapacityReservation)this).ReserveCapacity(checked(ReservedCapacity + 1));
            }
            int slot = free[freeCount - 1];
            if (entries[slot].SlotGeneration == long.MaxValue)
            {
                exhausted = true;
                reason = DeadlineFailureReason.SequenceOrGenerationExhausted;
                return false;
            }
            // pop也保留原值：若本批扩容，旧free活跃前缀以外的元素不会被Copy。
            RememberFree(freeCount - 1);
            RememberEntry(slot);
            RememberOwner(owner);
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

        /// <summary>预约严格未来时刻；失败返回默认票且不改变任何已有预约或时钟。</summary>
        public override bool TrySchedule(DeadlineOwner owner, long dueTick, out DeadlineTicket ticket)
        {
            return TrySchedule(owner, dueTick, out ticket, out _);
        }

        /// <summary>改签旧票到新的严格未来时刻并返回本次失败原因；成功后旧票失效并获得新受理次序，失败时旧票仍有效。</summary>
        internal bool TryReschedule(DeadlineTicket old, long dueTick, out DeadlineTicket replacement, out DeadlineFailureReason reason)
        {
            CheckResourceAvailable();
            replacement = default(DeadlineTicket);
            reason = DeadlineFailureReason.None;
            if (disposed)
            {
                reason = DeadlineFailureReason.InconsistentState;
                return false;
            }
            int slot;
            if (!Matches(old, out slot))
            {
                reason = DeadlineFailureReason.TokenMismatch;
                return false;
            }
            if (!CanIssue(dueTick))
            {
                if (dueTick <= now)
                {
                    reason = DeadlineFailureReason.InvalidInput;
                }
                else
                {
                    reason = DeadlineFailureReason.SequenceOrGenerationExhausted;
                }
                return false;
            }
            RemoveFromLocation(slot);
            entries[slot].Due = dueTick;
            entries[slot].Revision = ++sequence;
            Arm(slot);
            replacement = Receipt(slot);
            return true;
        }

        /// <summary>改签旧票到新的严格未来时刻；成功后旧票失效并获得新受理次序，失败时旧票仍有效。</summary>
        public override bool TryReschedule(DeadlineTicket old, long dueTick, out DeadlineTicket replacement)
        {
            return TryReschedule(old, dueTick, out replacement, out _);
        }

        /// <summary>撤销指定有效票并返回本次失败原因；已消费、过期、跨后端或跨世代票不被接受。</summary>
        internal bool TryCancel(DeadlineTicket ticket, out DeadlineFailureReason reason)
        {
            CheckResourceAvailable();
            reason = DeadlineFailureReason.None;
            if (disposed)
            {
                reason = DeadlineFailureReason.InconsistentState;
                return false;
            }
            int slot;
            if (!Matches(ticket, out slot))
            {
                reason = DeadlineFailureReason.TokenMismatch;
                return false;
            }
            RemoveEntry(slot);
            return true;
        }

        /// <summary>撤销指定有效票；已消费、过期、跨后端或跨世代票不被接受。</summary>
        public override bool TryCancel(DeadlineTicket ticket)
        {
            return TryCancel(ticket, out _);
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
#if C2_ATOMIC_TEST
                global::WorldSpatial.V1.Contracts.X07StructureDiagnostics.Count("Legacy.Visit.Slot.FishMMODeadlineScheduler.639", 1);
#endif
                int slot = PopHeap(farHeap, ref farCount);
                RememberEntry(slot);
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
#if C2_ATOMIC_TEST
                global::WorldSpatial.V1.Contracts.X07StructureDiagnostics.Count("Legacy.Visit.Local.FishMMODeadlineScheduler.661", 1);
#endif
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
            if (transactionActive)
            {
                throw new InvalidOperationException("Cannot reset during a deadline transaction.");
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
            if (transactionActive && !faulted)
            {
                throw new InvalidOperationException("Cannot dispose during a deadline transaction.");
            }
            disposed = true;
            ClearTransaction();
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
#if C2_ATOMIC_TEST
                global::WorldSpatial.V1.Contracts.X07StructureDiagnostics.Count("Legacy.Visit.Local.FishMMODeadlineScheduler.732", 1);
#endif
                int slot = fired[i];
                if (entries[slot].Location != EntryLocation.Wheel)
                {
                    continue;
                }
                RememberEntry(slot);
                RememberHeap(readyHeap, readyCount);
                entries[slot].Location = EntryLocation.Ready;
                entries[slot].HeapIndex = readyCount;
                readyHeap[readyCount++] = slot;
            }

            // AdvanceTo 已保证就绪堆为空。按原比较规则自底向上建堆，避免同刻逆序票逐个上浮。
            for (int index = readyCount / 2 - 1; index >= 0; index--)
            {
#if C2_ATOMIC_TEST
                global::WorldSpatial.V1.Contracts.X07StructureDiagnostics.Count("New.Visit.Local.FishMMODeadlineScheduler.Heapify", 1);
#endif
                DownHeap(readyHeap, readyCount, index);
            }
        }

        private void RemoveFromLocation(int slot)
        {
            RememberEntry(slot);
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
            RememberOwner(owner);
            RememberFree(freeCount);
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
            RememberEntry(slot);
            if (transactionActive)
            {
                // 出堆只移动堆索引，所有者在删除前仍指向刚弹出的物理槽。
                ownerJournal.Record(owner, slot);
            }
            RememberFree(freeCount);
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
            RememberHeap(heap, left);
            RememberHeap(heap, right);
            RememberEntry(a);
            RememberEntry(b);
            heap[left] = b;
            heap[right] = a;
            entries[b].HeapIndex = left;
            entries[a].HeapIndex = right;
        }

        private void PushHeap(int[] heap, ref int count, int slot)
        {
            RememberHeap(heap, count);
            RememberEntry(slot);
            int index = count++;
            heap[index] = slot;
            entries[slot].HeapIndex = index;
            while (index > 0)
            {
#if C2_ATOMIC_TEST
                global::WorldSpatial.V1.Contracts.X07StructureDiagnostics.Count("Legacy.Visit.Local.FishMMODeadlineScheduler.821", 1);
#endif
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
            RememberHeap(heap, count - 1);
            RememberEntry(min);
            --count;
            if (count > 0)
            {
                RememberHeap(heap, 0);
                int last = heap[count];
                RememberEntry(last);
                SiftDown(heap, count, 0, last);
            }
            entries[min].HeapIndex = -1;
            return min;
        }

        private void DownHeap(int[] heap, int count, int index)
        {
            SiftDown(heap, count, index, heap[index]);
        }

        /// <summary>从空位向下筛选子节点，只在最终位置写入待落槽及其反向索引。</summary>
        private void SiftDown(int[] heap, int count, int index, int slot)
        {
            // 事务起点就绪堆为空时没有旧堆位，槽前像已在转入 Ready 前记录。
            bool needsJournal = transactionActive &&
                (transactionStart.ReadyCount != 0 || !ReferenceEquals(heap, readyHeap));
            // 下沉过程中只改堆位及反向索引，待落槽的比较键不变。
            long due = entries[slot].Due;
            long revision = entries[slot].Revision;
            while (true)
            {
#if C2_ATOMIC_TEST
                global::WorldSpatial.V1.Contracts.X07StructureDiagnostics.Count("Legacy.Visit.Local.FishMMODeadlineScheduler.854", 1);
#endif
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
                int child = heap[best];
                ref readonly Entry entry = ref entries[child];
                if (entry.Due > due || (entry.Due == due && entry.Revision >= revision))
                {
                    break;
                }
                if (needsJournal)
                {
                    RememberHeap(heap, index);
                    RememberEntry(child);
                }
                heap[index] = child;
                entries[child].HeapIndex = index;
                index = best;
            }
            if (needsJournal)
            {
                RememberHeap(heap, index);
                RememberEntry(slot);
            }
            heap[index] = slot;
            entries[slot].HeapIndex = index;
        }

        private void RemoveHeapAt(int[] heap, ref int count, int index)
        {
            RememberHeap(heap, count - 1);
            int last = heap[--count];
            if (index == count)
            {
                return;
            }
            RememberHeap(heap, index);
            RememberEntry(last);
            heap[index] = last;
            entries[last].HeapIndex = index;
            if (index > 0 && Less(heap[index], heap[(index - 1) / 2]))
            {
                while (index > 0)
                {
#if C2_ATOMIC_TEST
                    global::WorldSpatial.V1.Contracts.X07StructureDiagnostics.Count("Legacy.Visit.Local.FishMMODeadlineScheduler.896", 1);
#endif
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
