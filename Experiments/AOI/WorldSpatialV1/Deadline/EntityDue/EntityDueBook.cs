using System;
using System.Collections.Generic;
using AOITest.Research.Deadlines;
using WorldSpatial.V1.Contracts;
using WorldSpatial.V1.Prediction.Boundaries;

namespace WorldSpatial.V1.Deadline.EntityDue;

/// <summary>单次真实预约的内部拒绝原因；公开预约状态仍由原契约提供。</summary>
internal enum DueFailureReason
{
    None,
    Capacity,
    SequenceOrGenerationExhausted,
    TokenMismatch,
    OwnerMismatch,
    InvalidInput,
    CancelConflict,
    InconsistentState
}

/// <summary>
/// 单世界会话的逐实体预约与到期批协调器：以实体句柄、运动版本和逻辑预约版本管理真实 A11 调度票据，
/// 处理撤签重签、同槽重生、跨会话旧句柄、静止停放与可靠唤醒；支持同刻峰值完整取走、
/// 容量不足时完整保留待取到期项；调度后端随世界会话构造固定，不在运行中切换。
/// 不发布观察者事件、不执行空间更新，也不自启时钟或线程。
/// </summary>
public sealed class EntityDueBook : IDisposable
{
    /// <summary>本次实际触及slot的首次前像；缺失与存在分开保存，恢复不需要扫描正式集合。</summary>
    private sealed class SlotJournal<T> where T : struct
    {
        private readonly struct Previous
        {
            internal readonly bool Exists;
            internal readonly T Value;

            public Previous(bool exists, T value)
            {
                Exists = exists;
                Value = value;
            }
        }

        private readonly Dictionary<int, Previous> before = new();
        private readonly List<int> touched = new();

        public IReadOnlyList<int> TouchedSlots => touched;

        internal void EnsureCapacity(int count)
        {
            before.EnsureCapacity(count);
            touched.EnsureCapacity(count);
        }

        public void Record(int slot, Dictionary<int, T> source)
        {
            bool exists = source.TryGetValue(slot, out T value);
            RecordBefore(slot, exists, value);
        }

        /// <summary>调用方已核实同槽当前值，删除前仍只保留本事务首次写入的前像。</summary>
        internal void RecordExisting(int slot, in T value)
        {
            RecordBefore(slot, true, value);
        }

        private void RecordBefore(int slot, bool exists, in T value)
        {
            if (!before.TryAdd(slot, new Previous(exists, value)))
            {
                return;
            }
            try
            {
                touched.Add(slot);
#if C2_ATOMIC_TEST
                global::WorldSpatial.V1.Contracts.X07StructureDiagnostics.Count("New.Journal.DueFirstTouch", 1);
#endif
            }
            catch
            {
                before.Remove(slot);
                throw;
            }
        }

        public void Restore(Dictionary<int, T> source)
        {
            // 先还回本批新增，再写回旧键，正式容器原容量足够，不为恢复临时扩容。
            for (int i = 0; i < touched.Count; i++)
            {
#if C2_ATOMIC_TEST
                global::WorldSpatial.V1.Contracts.X07StructureDiagnostics.Count("New.Visit.Local.EntityDueBook.69", 1);
#endif
                int slot = touched[i];
                if (!before[slot].Exists)
                {
                    source.Remove(slot);
                }
            }
            for (int i = 0; i < touched.Count; i++)
            {
#if C2_ATOMIC_TEST
                global::WorldSpatial.V1.Contracts.X07StructureDiagnostics.Count("New.Visit.Local.EntityDueBook.77", 1);
#endif
                int slot = touched[i];
                Previous item = before[slot];
                if (item.Exists)
                {
                    source[slot] = item.Value;
                }
            }
        }

        public void Clear()
        {
            for (int i = 0; i < touched.Count; i++)
            {
#if C2_ATOMIC_TEST
                global::WorldSpatial.V1.Contracts.X07StructureDiagnostics.Count("New.Visit.Local.EntityDueBook.90", 1);
#endif
                before.Remove(touched[i]);
            }
            touched.Clear();
        }
    }

    private readonly WorldSession owner;
    private readonly int capacity;
    private readonly Dictionary<int, long> generationWatermarks;
    private readonly Dictionary<int, SlotAppointment> appointments;
    // Current logical appointments without an A11 ticket. Iterate the dense list, never the reverse map's historical holes.
    private readonly List<int> immediateSlots;
    private readonly Dictionary<int, int> immediateIndex;
    private readonly List<EntityDue> readyDue;
    // 仅实际已到期、尚未由受信宿主裁决的真实逻辑票，不记录每次移动或正式未来预约。
    private readonly Dictionary<int, EntityDue> pendingDue;
    private readonly List<int> scratchSlots;
    private readonly DeadlineDue[] deliveryScratch = new DeadlineDue[32];
    // Standalone transactional hosts retain the original scheduler.
    private readonly IAoiDeadlineScheduler scheduler = null!;
    private readonly IDeadlineWheel? wheel;
    private readonly List<int> fired = new();
    private long clock;
    private long firedThrough;
    private readonly DeadlineProviderKind providerKind;
    private long appointmentSequence;
    private long rejectedDue;
    private bool disposed;
    private bool transactionActive;
    private long transactionSequence;
    private long transactionRejected;
    private int transactionReadyCount;
    private bool readyWasCleared;
    private readonly SlotJournal<SlotAppointment> appointmentJournal = new();
    private readonly SlotJournal<long> watermarkJournal = new();
    private readonly SlotJournal<EntityDue> pendingDueJournal = new();
    private readonly List<EntityDue> consumedOldReady = new();

    /// <summary>
    /// 创建指定世界会话的逐实体到期簿；容量必须为正，当前后端为 A11 的真实 FishMMO。
    /// startTick 为初始非负绝对时刻，Fish spokes 具体校验委托给 A11。
    /// </summary>
    public EntityDueBook(
        WorldSession owner,
        DeadlineProviderKind provider,
        int capacity,
        long startTick = 0,
        int fishSpokes = 256)
        : this(owner, provider, capacity, startTick, fishSpokes, false) { }

    internal EntityDueBook(WorldSession owner, DeadlineProviderKind provider, int capacity,
        long startTick, int fishSpokes, bool publicWheel)
    {
        if (owner.WorldId <= 0 || owner.SessionId <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(owner));
        }

        if (capacity <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(capacity));
        }

        if (provider != DeadlineProviderKind.FishMMO)
        {
            throw new ArgumentOutOfRangeException(nameof(provider));
        }

        this.owner = owner;
        this.capacity = capacity;
        providerKind = provider;
        if (publicWheel)
        {
            if (startTick < 0) throw new ArgumentOutOfRangeException(nameof(startTick));
            if (fishSpokes is < 1 or > 65536) throw new ArgumentOutOfRangeException(nameof(fishSpokes));
            if (capacity > DeadlineProviders.MaximumSafeCapacity) throw new ArgumentOutOfRangeException(nameof(capacity));
            clock = startTick;
            wheel = new FishDeadlineWheel(fishSpokes, capacity, unchecked((uint)clock));
        }
        else
        {
            scheduler = DeadlineProviders.Create(provider, capacity, startTick, fishSpokes);
        }
        generationWatermarks = new Dictionary<int, long>(capacity);
        appointments = new Dictionary<int, SlotAppointment>(capacity);
        immediateSlots = new List<int>(capacity);
        immediateIndex = new Dictionary<int, int>(capacity);
        readyDue = new List<EntityDue>(capacity);
        pendingDue = new Dictionary<int, EntityDue>(capacity);
        scratchSlots = new List<int>(capacity);
    }

    /// <summary>本到期簿校验实体句柄所属的世界会话。</summary>
    public WorldSession Owner => owner;

    /// <summary>本世界会话构造时确定的调度后端种类。</summary>
    public DeadlineProviderKind ProviderKind => providerKind;

    /// <summary>当前调度后端的稳定标识。</summary>
    public string ProviderId => DeadlineProviders.GetProviderId(providerKind);

    /// <summary>调度器当前绝对 tick。</summary>
    public long NowTick => wheel == null ? scheduler.NowTick : clock;

    /// <summary>构造时的初始预约预留提示，不限制实际有效预约数量。</summary>
    public int Capacity => capacity;

    /// <summary>当前持有有效预约（含立即到期未取）的实体数量。</summary>
    public int AppointmentCount => appointments.Count;

    /// <summary>累计被拒绝的无效、过期或不属于当前有效预约的后端投递数量。</summary>
    public long RejectedDue => rejectedDue;

    /// <summary>只开启已有真实Fish物理事务及本簿局部账；候选期取出的到期项尚未对外确认。</summary>
    internal void BeginTransaction()
    {
        ThrowIfDisposed();
        if (transactionActive)
        {
            throw new InvalidOperationException("An entity deadline transaction is already active.");
        }
        ((FishMMODeadlineScheduler)scheduler).BeginTransaction();
        transactionSequence = appointmentSequence;
        transactionRejected = rejectedDue;
        transactionReadyCount = readyDue.Count;
        readyWasCleared = false;
        transactionActive = true;
    }

    /// <summary>真实物理事务确认后归还本簿局部触及日志。</summary>
    internal void CompleteTransaction()
    {
        CheckTransaction();
        ((FishMMODeadlineScheduler)scheduler).CompleteTransaction();
        ClearTransaction();
    }

    /// <summary>先恢复同一真实物理轮，再恢复预约、旧待领取项、水位和计数；不重签原票。</summary>
    internal void RollbackTransaction()
    {
        CheckTransaction();
        ((FishMMODeadlineScheduler)scheduler).RollbackTransaction();
        appointmentJournal.Restore(appointments);
        RestoreImmediateSlots();
        watermarkJournal.Restore(generationWatermarks);
        pendingDueJournal.Restore(pendingDue);
        if (readyWasCleared)
        {
            readyDue.Clear();
            readyDue.AddRange(consumedOldReady);
        }
        else if (readyDue.Count > transactionReadyCount)
        {
            readyDue.RemoveRange(transactionReadyCount, readyDue.Count - transactionReadyCount);
        }
        appointmentSequence = transactionSequence;
        rejectedDue = transactionRejected;
        scratchSlots.Clear();
        Array.Clear(deliveryScratch, 0, deliveryScratch.Length);
        ClearTransaction();
    }

    private void CheckTransaction()
    {
        ThrowIfDisposed();
        if (!transactionActive)
        {
            throw new InvalidOperationException("No entity deadline transaction is active.");
        }
    }

    private void ClearTransaction()
    {
        appointmentJournal.Clear();
        watermarkJournal.Clear();
        pendingDueJournal.Clear();
        consumedOldReady.Clear();
        readyWasCleared = false;
        transactionActive = false;
    }

    // Resolve the complete current handle and physical provider ticket once.
    // No scheduler write or callback occurs between this and the prepared retag.
    internal bool TryPrepareFutureRetag(EntityHandle entity, long currentRevision,
        long expectedDue, long revision, out EntityAppointment prepared)
    {
        ThrowIfDisposed();
        prepared = default;
        if (!IsOwned(entity) || !appointments.TryGetValue(entity.Slot, out SlotAppointment existing)
            || existing.Entity != entity || existing.MotionRevision != currentRevision
            || existing.DueTick != expectedDue || expectedDue <= NowTick
            || revision < currentRevision || existing.AppointmentRevision <= 0
            || !existing.HasProviderTicket || pendingDue.ContainsKey(entity.Slot)) return false;
        EntityAppointment candidate = Snapshot(existing);
        if (!MatchesProviderTicket(candidate)) return false;
        prepared = candidate;
        return true;
    }

    // SafetyGate calls this only after TryPrepareFutureRetag in the same closed
    // single-writer operation, with no scheduler or user callback between.
    internal void RetagPreparedFuture(EntityAppointment expected, long revision)
    {
        if (revision != expected.MotionRevision)
            SetAppointment(expected.Entity.Slot, new SlotAppointment(expected.Entity, revision,
                expected.AppointmentRevision, expected.DueTick, expected.Ticket));
    }

    private void SetAppointment(int slot, SlotAppointment value)
    {
        appointments[slot] = value;
        if (value.HasProviderTicket)
        {
            RemoveImmediateSlot(slot);
        }
        else
        {
            AddImmediateSlot(slot);
        }
        // 只在新正式预约真正受理后撤掉同槽原到期候选；否决/过期输入不触碰它。
        InvalidatePendingDue(slot);
    }

    private void RemoveAppointment(int slot, in SlotAppointment current)
    {
        appointments.Remove(slot);
        RemoveImmediateSlot(slot);
    }

    /// <summary>Only reserve a newly required immediate member before the physical ticket is changed.</summary>
    private void ReserveImmediateSlot(int slot, bool immediate)
    {
        if (immediate && !immediateIndex.ContainsKey(slot))
        {
            int required = checked(immediateSlots.Count + 1);
            immediateSlots.EnsureCapacity(required);
            immediateIndex.EnsureCapacity(required);
        }
    }

    private void RequireImmediateRow(int slot, int row)
    {
        if ((uint)row >= (uint)immediateSlots.Count || immediateSlots[row] != slot)
        {
            throw new InvalidOperationException("The immediate deadline reverse index is inconsistent.");
        }
    }

    private void AddImmediateSlot(int slot)
    {
        if (immediateIndex.TryGetValue(slot, out int row))
        {
            RequireImmediateRow(slot, row);
            return;
        }

        immediateIndex.Add(slot, immediateSlots.Count);
        immediateSlots.Add(slot);
    }

    private void RemoveImmediateSlot(int slot)
    {
        if (immediateIndex.Count == 0 || !immediateIndex.TryGetValue(slot, out int row))
        {
            return;
        }

        RequireImmediateRow(slot, row);
        int last = immediateSlots.Count - 1;
        if (row != last)
        {
            int tail = immediateSlots[last];
            if (!immediateIndex.TryGetValue(tail, out int tailRow) || tailRow != last)
            {
                throw new InvalidOperationException("The immediate deadline tail index is inconsistent.");
            }

            immediateSlots[row] = tail;
            immediateIndex[tail] = row;
#if C2_ATOMIC_TEST
            global::WorldSpatial.V1.Contracts.X07StructureDiagnostics.Count("New.Copy.ImmediateSlotSwap", 1);
#endif
        }

        immediateSlots.RemoveAt(last);
        immediateIndex.Remove(slot);
    }

    /// <summary>Restore the derived dense index only for original appointment-journal touches, removing new members before restoring old ones.</summary>
    private void RestoreImmediateSlots()
    {
        IReadOnlyList<int> touched = appointmentJournal.TouchedSlots;
        for (int i = 0; i < touched.Count; i++)
        {
#if C2_ATOMIC_TEST
            global::WorldSpatial.V1.Contracts.X07StructureDiagnostics.Count("New.Visit.Local.EntityDueBook.RestoreImmediateRemove", 1);
#endif
            int slot = touched[i];
            if (!appointments.TryGetValue(slot, out SlotAppointment old) || old.HasProviderTicket)
            {
                RemoveImmediateSlot(slot);
            }
        }

        for (int i = 0; i < touched.Count; i++)
        {
#if C2_ATOMIC_TEST
            global::WorldSpatial.V1.Contracts.X07StructureDiagnostics.Count("New.Visit.Local.EntityDueBook.RestoreImmediateAdd", 1);
#endif
            int slot = touched[i];
            if (appointments.TryGetValue(slot, out SlotAppointment old) && !old.HasProviderTicket)
            {
                AddImmediateSlot(slot);
            }
        }
    }

    private void SetWatermark(int slot, long generation)
    {
        generationWatermarks[slot] = generation;
    }

    private void RecordPendingDue(SlotAppointment appointment)
    {
        int slot = appointment.Entity.Slot;
        EntityDue due = new(appointment.Entity, appointment.MotionRevision, appointment.AppointmentRevision, appointment.DueTick);
        pendingDue[slot] = due;
        readyDue.Add(due);
    }

    private void InvalidatePendingDue(int slot)
    {
        if (!pendingDue.TryGetValue(slot, out EntityDue current))
        {
            return;
        }
        RemoveKnownPendingDue(slot, current);
    }

    private void RemoveKnownPendingDue(int slot, in EntityDue current)
    {
        pendingDue.Remove(slot);
    }

    /// <summary>仅真实已领取的完整实体、运动、逻辑预约修订及到期值可被裁决一次；旧消息不得撤销当前票。</summary>
    internal bool TryConsumePendingDue(EntityDue due)
    {
        ThrowIfDisposed();
        if (!IsCurrentPendingDue(due, NowTick))
        {
            return false;
        }
        RemoveKnownPendingDue(due.Entity.Slot, due);
        return true;
    }

    private bool IsCurrentPendingDue(EntityDue due, long nowTick)
    {
        int slot = due.Entity.Slot;
        return IsOwned(due.Entity) && due.DueTick <= nowTick
            && pendingDue.TryGetValue(slot, out EntityDue current) && current == due
            && Watermark(slot) == due.Entity.Generation && !appointments.ContainsKey(slot);
    }

    /// <summary>只在首次修改旧ready前记录其原前缀，包括失效项压缩；单纯追加与有效短Span无需复制。</summary>
    private void RememberConsumedReady()
    {
        if (!transactionActive || readyWasCleared)
        {
            return;
        }
        consumedOldReady.EnsureCapacity(transactionReadyCount);
        for (int i = 0; i < transactionReadyCount; i++)
        {
#if C2_ATOMIC_TEST
            global::WorldSpatial.V1.Contracts.X07StructureDiagnostics.Count("New.Visit.Local.EntityDueBook.323", 1);
#endif
            consumedOldReady.Add(readyDue[i]);
        }
        readyWasCleared = true;
    }

    /// <summary>Stable, in-place removal of logically invalidated ready tokens; transferred Decision tokens remain in pendingDue only.</summary>
    private int CompactReadyDue(long nowTick)
    {
        int originalCount = readyDue.Count;
        int write = 0;
        for (int read = 0; read < originalCount; read++)
        {
#if C2_ATOMIC_TEST
            global::WorldSpatial.V1.Contracts.X07StructureDiagnostics.Count("New.Visit.Local.EntityDueBook.ReadyCurrent", 1);
#endif
            EntityDue due = readyDue[read];
            if (!IsCurrentPendingDue(due, nowTick))
            {
                if (write == read)
                {
                }

                continue;
            }

            if (write != read)
            {
                readyDue[write] = due;
#if C2_ATOMIC_TEST
                global::WorldSpatial.V1.Contracts.X07StructureDiagnostics.Count("New.Copy.DueReadyCompaction", 1);
#endif
            }

            write++;
        }

        if (write != originalCount)
        {
            readyDue.RemoveRange(write, originalCount - write);
        }

        return write;
    }

    /// <summary>
    /// 仅供真实宿主在批前按预约记录上界预留原有容器及物理槽；0 只检查调度器资源健康。
    /// 正数请求为活跃逻辑记录上界，额外一格物理槽用于同槽新旧世代短暂共存。
    /// </summary>
    internal void ReserveForHost(int recordUpperBound)
    {
        ThrowIfDisposed();
        if (wheel == null) DeadlineProviders.TryReserveCapacity(scheduler, 0);
        if (recordUpperBound < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(recordUpperBound));
        }
        if (recordUpperBound == 0)
        {
            return;
        }

        int requiredPhysical = checked(recordUpperBound + 1);
        if (requiredPhysical > DeadlineProviders.MaximumSafeCapacity)
        {
            throw new ArgumentOutOfRangeException(nameof(recordUpperBound));
        }
        int requiredReady = checked(readyDue.Count + recordUpperBound);
        if (requiredReady > PortableCapacity.MaxArrayLength)
        {
            throw new ArgumentOutOfRangeException(nameof(recordUpperBound));
        }

        appointments.EnsureCapacity(recordUpperBound);
        immediateSlots.EnsureCapacity(recordUpperBound);
        immediateIndex.EnsureCapacity(recordUpperBound);
        scratchSlots.EnsureCapacity(recordUpperBound);
        readyDue.EnsureCapacity(requiredReady);
        pendingDue.EnsureCapacity(checked(pendingDue.Count + recordUpperBound));
        // 水位仍由每个真实新槽按累计不同槽数预留；不按预期活体或最大ID增长。
        if (wheel == null) DeadlineProviders.TryReserveCapacity(scheduler, requiredPhysical);
        else wheel.EnsureCapacity(recordUpperBound);
    }

    /// <summary>
    /// 为实体按运动版本与绝对到期时刻建立或重签预约。
    /// 更低运动版本拒绝；同运动版本只允许提前到期而不允许放宽；新运动版本可重签；
    /// 到期不晚于当前时刻时进入立即到期集而不向后推；同槽更高世代先签新再撤旧，低世代拒绝。
    /// </summary>
    public DueUpdateResult Arm(EntityHandle entity, long motionRevision, long dueTick)
    {
        return Arm(entity, motionRevision, dueTick, out _);
    }

    /// <summary>原因只属于本次调用，不修改公开状态和旧预约保留规则。</summary>
    internal DueUpdateResult Arm(EntityHandle entity, long motionRevision, long dueTick, out DueFailureReason reason)
    {
        ThrowIfDisposed();
        reason = DueFailureReason.None;
        if (!IsOwned(entity))
        {
            reason = DueFailureReason.OwnerMismatch;
            return new DueUpdateResult(DueUpdateStatus.InvalidHandle, default);
        }

        if (motionRevision < 0 || dueTick < 0)
        {
            reason = DueFailureReason.InvalidInput;
            return new DueUpdateResult(DueUpdateStatus.InvalidInput, default);
        }

        long watermark = Watermark(entity.Slot);
        if (entity.Generation < watermark)
        {
            reason = DueFailureReason.TokenMismatch;
            return new DueUpdateResult(DueUpdateStatus.StaleGeneration, default);
        }

        if (!appointments.TryGetValue(entity.Slot, out SlotAppointment existing))
        {
            if (pendingDue.TryGetValue(entity.Slot, out EntityDue pending) && pending.Entity == entity
                && motionRevision < pending.MotionRevision)
            {
                reason = DueFailureReason.TokenMismatch;
                return new DueUpdateResult(DueUpdateStatus.StaleMotion, default);
            }
            return ScheduleNew(entity, motionRevision, dueTick, watermark, out reason);
        }

        if (existing.Entity != entity)
        {
            return RetireAndScheduleNew(entity, existing, motionRevision, dueTick, out reason);
        }

        if (motionRevision < existing.MotionRevision)
        {
            reason = DueFailureReason.TokenMismatch;
            return new DueUpdateResult(DueUpdateStatus.StaleMotion, Snapshot(existing));
        }

        if (motionRevision == existing.MotionRevision)
        {
            if (dueTick >= existing.DueTick)
            {
                return new DueUpdateResult(DueUpdateStatus.Unchanged, Snapshot(existing));
            }

            return RescheduleExisting(existing, motionRevision, dueTick, out reason);
        }

        long targetDue = dueTick;
        if (!existing.HasProviderTicket && existing.DueTick <= NowTick && dueTick > NowTick)
        {
            targetDue = existing.DueTick;
        }

        return RescheduleExisting(existing, motionRevision, targetDue, out reason);
    }

    /// <summary>按 A09 预测结果的 NextCheckTick 建立或重签预约；不可证明时按立即复查时刻保守进入到期批。</summary>
    public DueUpdateResult Arm(EntityHandle entity, long motionRevision, BoundaryResult prediction)
    {
        return Arm(entity, motionRevision, prediction.NextCheckTick);
    }

    /// <summary>
    /// 撤销当前实体的有效预约并使其旧票失效；同世界同代无预约返回 NotFound，已撤销后再撤返回 NotFound；
    /// 低世代返回 StaleGeneration 且不触碰更高世代有效预约，跨会话/非法句柄返回 InvalidHandle。
    /// </summary>
    public DueUpdateResult Cancel(EntityHandle entity)
    {
        return Cancel(entity, out _);
    }

    /// <summary>提供本次撤销中真实旧票冲突的内部原因。</summary>
    internal DueUpdateResult Cancel(EntityHandle entity, out DueFailureReason reason)
    {
        ThrowIfDisposed();
        reason = DueFailureReason.None;
        if (!IsOwned(entity))
        {
            reason = DueFailureReason.OwnerMismatch;
            return new DueUpdateResult(DueUpdateStatus.InvalidHandle, default);
        }

        long watermark = Watermark(entity.Slot);
        if (entity.Generation < watermark)
        {
            reason = DueFailureReason.TokenMismatch;
            return new DueUpdateResult(DueUpdateStatus.StaleGeneration, default);
        }

        if (entity.Generation > watermark)
        {
            if (!appointments.TryGetValue(entity.Slot, out SlotAppointment retired) ||
                retired.Entity.Generation >= entity.Generation)
            {
                if (watermark == 0)
                {
                    generationWatermarks.EnsureCapacity(checked(generationWatermarks.Count + 1));
                }

                SetWatermark(entity.Slot, entity.Generation);
                InvalidatePendingDue(entity.Slot);
                return new DueUpdateResult(DueUpdateStatus.NotFound, default);
            }

            if (!RemoveAppointmentForCancel(retired, out reason))
            {
                return new DueUpdateResult(DueUpdateStatus.Conflict, Snapshot(retired));
            }

            SetWatermark(entity.Slot, entity.Generation);
            InvalidatePendingDue(entity.Slot);
            return new DueUpdateResult(DueUpdateStatus.Canceled, default);
        }

        if (!appointments.TryGetValue(entity.Slot, out SlotAppointment existing) || existing.Entity != entity)
        {
            InvalidatePendingDue(entity.Slot);
            return new DueUpdateResult(DueUpdateStatus.NotFound, default);
        }

        if (!RemoveAppointmentForCancel(existing, out reason))
        {
            return new DueUpdateResult(DueUpdateStatus.Conflict, Snapshot(existing));
        }

        InvalidatePendingDue(entity.Slot);
        return new DueUpdateResult(DueUpdateStatus.Canceled, default);
    }

    /// <summary>
    /// 将实体置为静止停放：撤销并停止其周期性预约且不持票，后续从静止唤醒仍可再次 Arm 签发新票；
    /// 旧世代停放不会影响同槽更高世代，跨会话/非法句柄不修改任何状态。
    /// </summary>
    public DueUpdateResult Park(EntityHandle entity)
    {
        return Park(entity, out _);
    }

    /// <summary>提供本次静止停放的内部拒绝原因。</summary>
    internal DueUpdateResult Park(EntityHandle entity, out DueFailureReason reason)
    {
        ThrowIfDisposed();
        reason = DueFailureReason.None;
        if (!IsOwned(entity))
        {
            reason = DueFailureReason.OwnerMismatch;
            return new DueUpdateResult(DueUpdateStatus.InvalidHandle, default);
        }

        long watermark = Watermark(entity.Slot);
        if (entity.Generation < watermark)
        {
            reason = DueFailureReason.TokenMismatch;
            return new DueUpdateResult(DueUpdateStatus.StaleGeneration, default);
        }

        if (!appointments.TryGetValue(entity.Slot, out SlotAppointment existing))
        {
            if (watermark == 0)
            {
                generationWatermarks.EnsureCapacity(checked(generationWatermarks.Count + 1));
            }

            SetWatermark(entity.Slot, entity.Generation);
            InvalidatePendingDue(entity.Slot);
            return new DueUpdateResult(DueUpdateStatus.Parked, default);
        }

        if (existing.Entity.Generation > entity.Generation)
        {
            reason = DueFailureReason.TokenMismatch;
            return new DueUpdateResult(DueUpdateStatus.StaleGeneration, default);
        }

        if (!RemoveAppointmentForCancel(existing, out reason))
        {
            return new DueUpdateResult(DueUpdateStatus.Conflict, Snapshot(existing));
        }

        SetWatermark(entity.Slot, entity.Generation);
        InvalidatePendingDue(entity.Slot);
        return new DueUpdateResult(DueUpdateStatus.Parked, default);
    }

#if AOI_INTEREST_R2
    /// <summary>仅供原子批稳定点尝试覆盖。首次和同代都必须无票且无待决。</summary>
    internal bool CanTryCoveredPoint(EntityHandle entity, out bool first)
    {
        ThrowIfDisposed();
        first = false;
        if (!IsOwned(entity))
        {
            return false;
        }

        long watermark = Watermark(entity.Slot);
        first = watermark == 0;
        return (first || watermark == entity.Generation)
            && !appointments.ContainsKey(entity.Slot) && !pendingDue.ContainsKey(entity.Slot);
    }

    /// <summary>仅限上述首次判定后同一事务内覆盖写入成功，期间无票据变动。</summary>
    internal void RecordFirstCoveredPoint(EntityHandle entity)
    {
        generationWatermarks.EnsureCapacity(checked(generationWatermarks.Count + 1));
        SetWatermark(entity.Slot, entity.Generation);
    }
#endif

    /// <summary>核对当前世代的槽是否已无预约和待裁决票，供到期重核结束时判断撤票是否无操作。</summary>
    internal bool IsCurrentSlotIdle(EntityHandle entity)
    {
        ThrowIfDisposed();
        return IsOwned(entity) && Watermark(entity.Slot) == entity.Generation
            && !appointments.ContainsKey(entity.Slot) && !pendingDue.ContainsKey(entity.Slot);
    }

    /// <summary>只读查询实体当前有效预约快照；非当前有效句柄或已消费/撤销/停放返回 false 与默认值。</summary>
    public bool TryGetAppointment(EntityHandle entity, out EntityAppointment appointment)
    {
        ThrowIfDisposed();
        appointment = default;
        if (!IsOwned(entity))
        {
            return false;
        }

        if (!appointments.TryGetValue(entity.Slot, out SlotAppointment existing) || existing.Entity != entity)
        {
            return false;
        }

        appointment = Snapshot(existing);
        return true;
    }

    /// <summary>受信宿主核对正式逻辑快照所持的真实物理票；单次只读校验不重签或扫描。</summary>
    internal bool HasCurrentProviderTicket(EntityAppointment appointment)
    {
        ThrowIfDisposed();
        EntityHandle entity = appointment.Entity;
        return IsOwned(entity) && appointment.HasProviderTicket && appointment.AppointmentRevision > 0
            && appointments.TryGetValue(entity.Slot, out SlotAppointment existing) && Snapshot(existing) == appointment
            && MatchesProviderTicket(appointment);
    }

    private bool MatchesProviderTicket(EntityAppointment appointment)
    {
        EntityHandle entity = appointment.Entity;
        return wheel != null
            ? (appointment.DueTick <= clock || (wheel.TryGetDue(entity.Slot, out uint at)
                && at == unchecked((uint)appointment.DueTick)))
            : ((FishMMODeadlineScheduler)scheduler).MatchesAppointment(appointment.Ticket,
                new DeadlineOwner(entity.Slot, entity.Generation), appointment.DueTick);
    }

    /// <summary>把显式假时钟推进到指定非负绝对 tick；必须遵循 A11 契约先取走到期项再越过其时刻。</summary>
    public void AdvanceTo(long nowTick)
    {
        ThrowIfDisposed();
        if (wheel == null)
        {
            scheduler.AdvanceTo(nowTick);
            return;
        }
        if (nowTick < clock) throw new ArgumentOutOfRangeException(nameof(nowTick));
        if (nowTick == clock) return;
        if (fired.Count != 0) throw new InvalidOperationException("Uncollected wheel batch.");
        firedThrough = appointmentSequence;
        // All admitted timers lie within one signed half range. A larger jump exhausts them.
        if (nowTick - clock > int.MaxValue)
        {
            wheel.Advance(unchecked((uint)(clock + int.MaxValue)), fired);
            wheel.Clear(unchecked((uint)nowTick));
        }
        else wheel.Advance(unchecked((uint)nowTick), fired);
        clock = nowTick;
    }

    /// <summary>
    /// 取出当前所有已到期实体批：立即到期预约、后端到期投递与上次容量不足保留项均合并去重到稳定实体项；
    /// 同一时刻全部到期项完整保留不抹峰；目标缓冲不足时 Required/Remaining 报告总数且不写入任何项、不丢失保留项。
    /// 无效、过期、错会话或旧票投递被拒绝并累计 RejectedDue，不会产出到期实体。
    /// </summary>
    public DueCollectResult DrainDue(Span<EntityDue> destination)
    {
        return DrainDue(destination, retainForDecision: false);
    }

    /// <summary>受信A24先领取真实到期票，最终输入处理后再按完整token裁决；不足时不交付或消费。</summary>
    internal DueCollectResult DrainDueForDecision(Span<EntityDue> destination)
    {
        return DrainDue(destination, retainForDecision: true);
    }

    private DueCollectResult DrainDue(Span<EntityDue> destination, bool retainForDecision)
    {
        ThrowIfDisposed();
        long nowTick = NowTick;
        int appointmentCount = appointments.Count;
        // 前次短缓冲留下的已领取到期项仍在本地；先预留本次可能新增的完整上界，再移除任何有效票。
        int requiredReady = checked(readyDue.Count + appointmentCount);
        scratchSlots.EnsureCapacity(immediateSlots.Count);
        readyDue.EnsureCapacity(requiredReady);
        pendingDue.EnsureCapacity(checked(pendingDue.Count + appointmentCount));
        scratchSlots.Clear();
        if (immediateIndex.Count != immediateSlots.Count)
        {
            throw new InvalidOperationException("The immediate deadline index has inconsistent counts.");
        }

        for (int i = 0; i < immediateSlots.Count; i++)
        {
#if C2_ATOMIC_TEST
            global::WorldSpatial.V1.Contracts.X07StructureDiagnostics.Count("New.Visit.Slot.EntityDueBook.Immediate", 1);
#endif
            int slot = immediateSlots[i];
            if (!immediateIndex.TryGetValue(slot, out int row) || row != i ||
                !appointments.TryGetValue(slot, out SlotAppointment current) ||
                current.HasProviderTicket || current.DueTick > nowTick)
            {
                throw new InvalidOperationException("The immediate deadline slot has no current due appointment.");
            }

            scratchSlots.Add(slot);
        }


        for (int i = 0; i < scratchSlots.Count; i++)
        {
#if C2_ATOMIC_TEST
            global::WorldSpatial.V1.Contracts.X07StructureDiagnostics.Count("Legacy.Visit.Slot.EntityDueBook.641", 1);
#endif
            int slot = scratchSlots[i];
            if (!appointments.TryGetValue(slot, out SlotAppointment due) || due.HasProviderTicket || due.DueTick > nowTick)
            {
                throw new InvalidOperationException("An immediate deadline appointment changed during collection.");
            }

            RemoveAppointment(slot, due);
            RecordPendingDue(due);
        }

        if (wheel != null) CollectFired(readyDue);
        while (wheel == null)
        {
#if C2_ATOMIC_TEST
            global::WorldSpatial.V1.Contracts.X07StructureDiagnostics.Count("Legacy.Visit.Local.EntityDueBook.653", 1);
#endif
            int drained = scheduler.DrainDue(deliveryScratch, 0, deliveryScratch.Length, out bool moreDue);
            for (int i = 0; i < drained; i++)
            {
#if C2_ATOMIC_TEST
                global::WorldSpatial.V1.Contracts.X07StructureDiagnostics.Count("Legacy.Visit.Local.EntityDueBook.656", 1);
#endif
                AcceptDelivery(deliveryScratch[i]);
            }

            if (!moreDue)
            {
                break;
            }
        }

        int required = CompactReadyDue(nowTick);
        if (destination.Length < required)
        {
            return new DueCollectResult(
                DueCollectStatus.InsufficientCapacity,
                required,
                0,
                required,
                nowTick,
                rejectedDue);
        }

        for (int i = 0; i < required; i++)
        {
#if C2_ATOMIC_TEST
            global::WorldSpatial.V1.Contracts.X07StructureDiagnostics.Count("Legacy.Visit.Local.EntityDueBook.680", 1);
#endif
            EntityDue due = readyDue[i];
            destination[i] = due;
            if (!retainForDecision)
            {
                // 保留原公开直接领取语义，不使A23的已交付票进入宿主二次裁决。
                TryConsumePendingDue(due);
            }
        }

        readyDue.Clear();
        return new DueCollectResult(
            DueCollectStatus.Complete,
            required,
            required,
            0,
            nowTick,
            rejectedDue);
    }

    /// <summary>释放底层调度器并清空本地簿状态；重复释放安全。</summary>
    public void Dispose()
    {
        if (disposed)
        {
            return;
        }

        // 健康活动事务由真实物理层拒绝释放；不能在拒绝前先标记本簿已释放。
        if (wheel == null) scheduler.Dispose();
        else wheel.Clear(unchecked((uint)clock));
        disposed = true;
        ClearTransaction();
        appointments.Clear();
        immediateSlots.Clear();
        immediateIndex.Clear();
        readyDue.Clear();
        pendingDue.Clear();
        generationWatermarks.Clear();
    }

    private DueUpdateResult RetireAndScheduleNew(
        EntityHandle entity,
        SlotAppointment existing,
        long motionRevision,
        long dueTick,
        out DueFailureReason reason)
    {
        reason = DueFailureReason.None;
        if (!TryGetNextAppointmentRevision(out long revision))
        {
            reason = DueFailureReason.SequenceOrGenerationExhausted;
            return new DueUpdateResult(DueUpdateStatus.Conflict, Snapshot(existing));
        }

        if (wheel != null)
            return ArmWheel(entity, motionRevision, dueTick, revision, false, out reason);
        ReserveImmediateSlot(entity.Slot, dueTick <= NowTick);
        // 保留原有效票，直接使用同一后端的新预约路径；真实物理槽用尽时由后端预留增长。
        DeadlineTicket newTicket = default;
        if (dueTick > NowTick)
        {
            DeadlineOwner newOwner = new DeadlineOwner(entity.Slot, entity.Generation);
            if (!((FishMMODeadlineScheduler)scheduler).TrySchedule(newOwner, dueTick, out newTicket, out DeadlineFailureReason providerReason))
            {
                reason = MapFailure(providerReason);
                return new DueUpdateResult(DueUpdateStatus.Conflict, Snapshot(existing));
            }
            if (!newTicket.IsIssued)
            {
                reason = DueFailureReason.InconsistentState;
                return new DueUpdateResult(DueUpdateStatus.Conflict, Snapshot(existing));
            }
        }

        if (existing.HasProviderTicket && !TryCancelExpected(existing.Ticket, out reason))
        {
            if (newTicket.IsIssued && !scheduler.TryCancel(newTicket))
            {
                throw new InvalidOperationException("Unable to retire the uncommitted replacement deadline.");
            }

            return new DueUpdateResult(DueUpdateStatus.Conflict, Snapshot(existing));
        }

        SlotAppointment created = new SlotAppointment(entity, motionRevision, revision, dueTick, newTicket);
        SetAppointment(entity.Slot, created);
        SetWatermark(entity.Slot, entity.Generation);
        appointmentSequence = revision;
        return new DueUpdateResult(DueUpdateStatus.Scheduled, Snapshot(created));
    }

    private DueUpdateResult RescheduleExisting(
        SlotAppointment existing,
        long motionRevision,
        long dueTick,
        out DueFailureReason reason)
    {
        reason = DueFailureReason.None;
        long dueToUse = dueTick;
        if (!existing.HasProviderTicket && existing.DueTick <= NowTick)
        {
            dueToUse = Math.Min(existing.DueTick, dueTick);
        }

        if (!TryGetNextAppointmentRevision(out long revision))
        {
            reason = DueFailureReason.SequenceOrGenerationExhausted;
            return new DueUpdateResult(DueUpdateStatus.Conflict, Snapshot(existing));
        }

        if (wheel != null)
            return ArmWheel(existing.Entity, motionRevision, dueToUse, revision, true, out reason);
        ReserveImmediateSlot(existing.Entity.Slot, dueToUse <= NowTick);
        DeadlineTicket replacement = default;
        if (dueToUse <= NowTick)
        {
            if (existing.HasProviderTicket && !TryCancelExpected(existing.Ticket, out reason))
            {
                return new DueUpdateResult(DueUpdateStatus.Conflict, Snapshot(existing));
            }
        }
        else if (existing.HasProviderTicket)
        {
            if (!((FishMMODeadlineScheduler)scheduler).TryReschedule(existing.Ticket, dueToUse, out replacement, out DeadlineFailureReason providerReason))
            {
                reason = MapFailure(providerReason);
                return new DueUpdateResult(DueUpdateStatus.Conflict, Snapshot(existing));
            }
            if (!replacement.IsIssued)
            {
                reason = DueFailureReason.InconsistentState;
                return new DueUpdateResult(DueUpdateStatus.Conflict, Snapshot(existing));
            }
        }
        else
        {
            DeadlineOwner deadlineOwner = new DeadlineOwner(existing.Entity.Slot, existing.Entity.Generation);
            if (!((FishMMODeadlineScheduler)scheduler).TrySchedule(deadlineOwner, dueToUse, out replacement, out DeadlineFailureReason providerReason))
            {
                reason = MapFailure(providerReason);
                return new DueUpdateResult(DueUpdateStatus.Conflict, Snapshot(existing));
            }
            if (!replacement.IsIssued)
            {
                reason = DueFailureReason.InconsistentState;
                return new DueUpdateResult(DueUpdateStatus.Conflict, Snapshot(existing));
            }
        }

        SlotAppointment updated = new SlotAppointment(
            existing.Entity,
            motionRevision,
            revision,
            dueToUse,
            replacement);
        SetAppointment(existing.Entity.Slot, updated);
        appointmentSequence = revision;
        return new DueUpdateResult(DueUpdateStatus.Rescheduled, Snapshot(updated));
    }

    private DueUpdateResult ScheduleNew(
        EntityHandle entity,
        long motionRevision,
        long dueTick,
        long watermark,
        out DueFailureReason reason)
    {
        reason = DueFailureReason.None;
        if (!TryGetNextAppointmentRevision(out long revision))
        {
            reason = DueFailureReason.SequenceOrGenerationExhausted;
            return new DueUpdateResult(DueUpdateStatus.Conflict, default);
        }

        // 逻辑记录按真实新增数量预留，水位按累计曾见的不同槽位增长；不按最大槽ID分配。
        appointments.EnsureCapacity(checked(appointments.Count + 1));
        if (watermark == 0)
        {
            generationWatermarks.EnsureCapacity(checked(generationWatermarks.Count + 1));
        }

        if (wheel != null)
            return ArmWheel(entity, motionRevision, dueTick, revision, false, out reason);
        ReserveImmediateSlot(entity.Slot, dueTick <= NowTick);
        DeadlineTicket ticket = default;
        if (dueTick > NowTick)
        {
            DeadlineOwner deadlineOwner = new DeadlineOwner(entity.Slot, entity.Generation);
            if (!((FishMMODeadlineScheduler)scheduler).TrySchedule(deadlineOwner, dueTick, out ticket, out DeadlineFailureReason providerReason))
            {
                reason = MapFailure(providerReason);
                return new DueUpdateResult(DueUpdateStatus.Conflict, default);
            }
            if (!ticket.IsIssued)
            {
                reason = DueFailureReason.InconsistentState;
                return new DueUpdateResult(DueUpdateStatus.Conflict, default);
            }
        }

        SlotAppointment created = new SlotAppointment(entity, motionRevision, revision, dueTick, ticket);
        SetAppointment(entity.Slot, created);
        if (watermark != entity.Generation)
        {
            SetWatermark(entity.Slot, entity.Generation);
        }
        appointmentSequence = revision;
        return new DueUpdateResult(DueUpdateStatus.Scheduled, Snapshot(created));
    }

    private static DueFailureReason MapFailure(DeadlineFailureReason reason)
    {
        return reason switch
        {
            DeadlineFailureReason.Capacity => DueFailureReason.Capacity,
            DeadlineFailureReason.SequenceOrGenerationExhausted => DueFailureReason.SequenceOrGenerationExhausted,
            DeadlineFailureReason.TokenMismatch => DueFailureReason.TokenMismatch,
            DeadlineFailureReason.OwnerMismatch => DueFailureReason.OwnerMismatch,
            DeadlineFailureReason.InvalidInput => DueFailureReason.InvalidInput,
            DeadlineFailureReason.CancelConflict => DueFailureReason.CancelConflict,
            _ => DueFailureReason.InconsistentState
        };
    }

    private bool TryCancelExpected(DeadlineTicket ticket, out DueFailureReason reason)
    {
        if (((FishMMODeadlineScheduler)scheduler).TryCancel(ticket, out DeadlineFailureReason providerReason))
        {
            reason = DueFailureReason.None;
            return true;
        }
        // 这里必须是逻辑账上仍有效的旧票：真实取消失配是冲突，其他异常原因也不得降级为可用性不足。
        reason = providerReason is DeadlineFailureReason.TokenMismatch or DeadlineFailureReason.CancelConflict
            ? DueFailureReason.CancelConflict
            : DueFailureReason.InconsistentState;
        return false;
    }

    private bool RemoveAppointmentForCancel(SlotAppointment existing, out DueFailureReason reason)
    {
        reason = DueFailureReason.None;
        if (wheel != null)
        {
            if (existing.HasProviderTicket && existing.DueTick > clock && !wheel.Cancel(existing.Entity.Slot))
            {
                reason = DueFailureReason.CancelConflict;
                return false;
            }
        }
        else if (existing.HasProviderTicket && !TryCancelExpected(existing.Ticket, out reason))
        {
            return false;
        }

        RemoveAppointment(existing.Entity.Slot, existing);
        return true;
    }

    // Public-world slots are dense and world-local. Only future appointments enter the wheel.
    private DueUpdateResult ArmWheel(EntityHandle entity, long motion, long due, long revision,
        bool replacing, out DueFailureReason reason)
    {
        int slot = entity.Slot;
        reason = DueFailureReason.None;
        DeadlineTicket ticket = default;
        if (due > clock)
        {
            if (due - clock > int.MaxValue || slot >= DeadlineProviders.MaximumSafeCapacity)
            {
                reason = due - clock > int.MaxValue ? DueFailureReason.InvalidInput : DueFailureReason.Capacity;
                return new DueUpdateResult(DueUpdateStatus.Conflict, default);
            }
            wheel!.EnsureCapacity(slot + 1);
            if (!wheel.Schedule(slot, unchecked((uint)due)))
                throw new InvalidOperationException("Reserved wheel slot was rejected.");
            ticket = new DeadlineTicket(wheel, 1, slot, entity.Generation, revision);
        }
        else
        {
            ReserveImmediateSlot(slot, true);
            wheel!.Cancel(slot);
        }
        SlotAppointment updated = new(entity, motion, revision, due, ticket);
        SetAppointment(slot, updated);
        if (!replacing) SetWatermark(slot, entity.Generation);
        appointmentSequence = revision;
        return new DueUpdateResult(replacing ? DueUpdateStatus.Rescheduled : DueUpdateStatus.Scheduled,
            Snapshot(updated));
    }

    // No short-buffer boundary on the public batch. Explicit immediate or retained items
    // still go through the original capacity-checked drain.
    internal bool TryCollectPublicBatch(List<EntityDue> destination)
    {
        ThrowIfDisposed();
        if (wheel == null || immediateSlots.Count != 0 || readyDue.Count != 0) return false;
        CollectFired(destination);
        return true;
    }

    private static int CompareDue(EntityDue left, EntityDue right)
    {
        int time = left.DueTick.CompareTo(right.DueTick);
        return time != 0 ? time : left.AppointmentRevision.CompareTo(right.AppointmentRevision);
    }

    private void CollectFired(List<EntityDue> destination)
    {
        if (fired.Count == 0) return;
        int start = destination.Count;
        destination.EnsureCapacity(checked(start + fired.Count));
        pendingDue.EnsureCapacity(checked(pendingDue.Count + fired.Count));
        // A slot replaced during input has a strictly newer revision, even after respawn.
        // Reverse head insertion for one deadline. Mixed deadlines need the original total order.
        bool ordered = true;
        for (int i = fired.Count - 1; i >= 0; i--)
        {
            int slot = fired[i];
            if (!appointments.TryGetValue(slot, out SlotAppointment current)
                || current.AppointmentRevision > firedThrough) continue;
            if (!current.HasProviderTicket || current.DueTick > clock || current.Entity.Slot != slot
                || !IsOwned(current.Entity) || current.Entity.Generation != Watermark(slot))
                throw new InvalidOperationException("Wheel and live appointment disagree.");

            appointments.Remove(slot);
            EntityDue due = new(current.Entity, current.MotionRevision, current.AppointmentRevision, current.DueTick);
            pendingDue[slot] = due;
            if (ordered && destination.Count > start && CompareDue(destination[^1], due) > 0)
                ordered = false;
            destination.Add(due);
        }
        fired.Clear();
        if (!ordered) destination.Sort(start, destination.Count - start, DueOrder);
    }

    private static readonly IComparer<EntityDue> DueOrder = Comparer<EntityDue>.Create(CompareDue);

    private void AcceptDelivery(DeadlineDue due)
    {
        if (!due.Owner.IsValid || !appointments.TryGetValue(due.Owner.Slot, out SlotAppointment appointment))
        {
            rejectedDue++;
            return;
        }

        if (appointment.Entity.Owner != owner ||
            appointment.Entity.Slot != due.Owner.Slot ||
            appointment.Entity.Generation != due.Owner.Generation ||
            !appointment.HasProviderTicket ||
            appointment.Ticket != due.Ticket ||
            appointment.DueTick != due.DueTick)
        {
            rejectedDue++;
            return;
        }

        RemoveAppointment(due.Owner.Slot, appointment);
        RecordPendingDue(appointment);
    }

    private bool TryGetNextAppointmentRevision(out long revision)
    {
        if (appointmentSequence == long.MaxValue)
        {
            revision = 0;
            return false;
        }

        revision = appointmentSequence + 1;
        return true;
    }

    private long Watermark(int slot)
    {
        return generationWatermarks.TryGetValue(slot, out long watermark) ? watermark : 0;
    }

    private bool IsOwned(EntityHandle entity)
    {
        return entity.Owner == owner && entity.Slot >= 0 && entity.Generation > 0;
    }

    private static EntityAppointment Snapshot(SlotAppointment appointment)
    {
        return new EntityAppointment(
            appointment.Entity,
            appointment.MotionRevision,
            appointment.AppointmentRevision,
            appointment.DueTick,
            appointment.Ticket);
    }

    private void ThrowIfDisposed()
    {
        if (disposed)
        {
            throw new ObjectDisposedException(nameof(EntityDueBook));
        }
    }

    private readonly struct SlotAppointment
    {
        public SlotAppointment(
            EntityHandle entity,
            long motionRevision,
            long appointmentRevision,
            long dueTick,
            DeadlineTicket ticket)
        {
            Entity = entity;
            MotionRevision = motionRevision;
            AppointmentRevision = appointmentRevision;
            DueTick = dueTick;
            Ticket = ticket;
        }

        public EntityHandle Entity { get; }

        public long MotionRevision { get; }

        public long AppointmentRevision { get; }

        public long DueTick { get; }

        public DeadlineTicket Ticket { get; }

        public bool HasProviderTicket => Ticket.IsIssued;
    }
}
