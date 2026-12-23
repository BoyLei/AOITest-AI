using System;
using System.Collections.Generic;
using AOITest.Research.Deadlines;
using WorldSpatial.V1.Contracts;
using WorldSpatial.V1.Prediction.Boundaries;

namespace WorldSpatial.V1.Deadline.EntityDue;

/// <summary>
/// 单世界会话的逐实体预约与到期批协调器：以实体句柄、运动版本和逻辑预约版本管理真实 A11 调度票据，
/// 处理撤签重签、同槽重生、跨会话旧句柄、静止停放与可靠唤醒；支持同刻峰值完整取走、
/// 容量不足不截断以及用全新参考后端按原到期集合无损重建且不延后安全边界。
/// 不发布观察者事件、不执行空间更新，也不自启时钟或线程。
/// </summary>
public sealed class EntityDueBook : IDisposable
{
    private readonly WorldSession owner;
    private readonly int capacity;
    private readonly Dictionary<int, long> generationWatermarks = new();
    private readonly Dictionary<int, SlotAppointment> appointments = new();
    private readonly List<EntityDue> readyDue = new();
    private readonly List<int> scratchSlots = new();
    private readonly DeadlineDue[] deliveryScratch = new DeadlineDue[32];
    private IAoiDeadlineScheduler scheduler;
    private DeadlineProviderKind providerKind;
    private long appointmentSequence;
    private long rejectedDue;
    private bool disposed;

    /// <summary>
    /// 创建指定世界会话的逐实体到期簿；容量必须为正，后端为 A11 的真实参考或 FishMMO 提供方。
    /// startTick 为初始非负绝对时刻，Fish spokes 具体校验委托给 A11。
    /// </summary>
    public EntityDueBook(
        WorldSession owner,
        DeadlineProviderKind provider,
        int capacity,
        long startTick = 0,
        int fishSpokes = 256)
    {
        if (owner.WorldId <= 0 || owner.SessionId <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(owner));
        }

        if (capacity <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(capacity));
        }

        if (provider != DeadlineProviderKind.Reference && provider != DeadlineProviderKind.FishMMO)
        {
            throw new ArgumentOutOfRangeException(nameof(provider));
        }

        this.owner = owner;
        this.capacity = capacity;
        providerKind = provider;
        scheduler = DeadlineProviders.Create(provider, capacity, startTick, fishSpokes);
    }

    /// <summary>本到期簿校验实体句柄所属的世界会话。</summary>
    public WorldSession Owner => owner;

    /// <summary>当前使用的调度后端种类；参考回退后固定为 Reference。</summary>
    public DeadlineProviderKind ProviderKind => providerKind;

    /// <summary>当前调度后端的稳定标识。</summary>
    public string ProviderId => DeadlineProviders.GetProviderId(providerKind);

    /// <summary>调度器当前绝对 tick。</summary>
    public long NowTick => scheduler.NowTick;

    /// <summary>构造时配置的并发未完成预约上限。</summary>
    public int Capacity => capacity;

    /// <summary>当前持有有效预约（含立即到期未取）的实体数量。</summary>
    public int AppointmentCount => appointments.Count;

    /// <summary>累计被拒绝的无效、过期或不属于当前有效预约的后端投递数量。</summary>
    public long RejectedDue => rejectedDue;

    /// <summary>
    /// 为实体按运动版本与绝对到期时刻建立或重签预约。
    /// 更低运动版本拒绝；同运动版本只允许提前到期而不允许放宽；新运动版本可重签；
    /// 到期不晚于当前时刻时进入立即到期集而不向后推；同槽更高世代自动撤旧并签发新世代，低世代拒绝。
    /// </summary>
    public DueUpdateResult Arm(EntityHandle entity, long motionRevision, long dueTick)
    {
        ThrowIfDisposed();
        if (!IsOwned(entity))
        {
            return new DueUpdateResult(DueUpdateStatus.InvalidHandle, default);
        }

        if (motionRevision < 0 || dueTick < 0)
        {
            return new DueUpdateResult(DueUpdateStatus.InvalidInput, default);
        }

        long watermark = Watermark(entity.Slot);
        if (entity.Generation < watermark)
        {
            return new DueUpdateResult(DueUpdateStatus.StaleGeneration, default);
        }

        if (!appointments.TryGetValue(entity.Slot, out SlotAppointment existing))
        {
            generationWatermarks[entity.Slot] = entity.Generation;
            return ScheduleNew(entity, motionRevision, dueTick, false, default);
        }

        if (existing.Entity != entity)
        {
            return RetireAndScheduleNew(entity, existing, motionRevision, dueTick);
        }

        if (motionRevision < existing.MotionRevision)
        {
            return new DueUpdateResult(DueUpdateStatus.StaleMotion, Snapshot(existing));
        }

        if (motionRevision == existing.MotionRevision)
        {
            if (dueTick >= existing.DueTick)
            {
                return new DueUpdateResult(DueUpdateStatus.Unchanged, Snapshot(existing));
            }

            return RescheduleExisting(existing, motionRevision, dueTick);
        }

        long targetDue = dueTick;
        if (!existing.HasProviderTicket && existing.DueTick <= NowTick && dueTick > NowTick)
        {
            targetDue = existing.DueTick;
        }

        return RescheduleExisting(existing, motionRevision, targetDue);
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
        ThrowIfDisposed();
        if (!IsOwned(entity))
        {
            return new DueUpdateResult(DueUpdateStatus.InvalidHandle, default);
        }

        long watermark = Watermark(entity.Slot);
        if (entity.Generation < watermark)
        {
            return new DueUpdateResult(DueUpdateStatus.StaleGeneration, default);
        }

        if (entity.Generation > watermark)
        {
            if (!appointments.TryGetValue(entity.Slot, out SlotAppointment retired) ||
                retired.Entity.Generation >= entity.Generation)
            {
                generationWatermarks[entity.Slot] = entity.Generation;
                return new DueUpdateResult(DueUpdateStatus.NotFound, default);
            }

            if (!RemoveAppointmentForCancel(retired))
            {
                return new DueUpdateResult(DueUpdateStatus.Conflict, Snapshot(retired));
            }

            generationWatermarks[entity.Slot] = entity.Generation;
            return new DueUpdateResult(DueUpdateStatus.Canceled, default);
        }

        if (!appointments.TryGetValue(entity.Slot, out SlotAppointment existing) || existing.Entity != entity)
        {
            return new DueUpdateResult(DueUpdateStatus.NotFound, default);
        }

        if (!RemoveAppointmentForCancel(existing))
        {
            return new DueUpdateResult(DueUpdateStatus.Conflict, Snapshot(existing));
        }

        return new DueUpdateResult(DueUpdateStatus.Canceled, default);
    }

    /// <summary>
    /// 将实体置为静止停放：撤销并停止其周期性预约且不持票，后续从静止唤醒仍可再次 Arm 签发新票；
    /// 旧世代停放不会影响同槽更高世代，跨会话/非法句柄不修改任何状态。
    /// </summary>
    public DueUpdateResult Park(EntityHandle entity)
    {
        ThrowIfDisposed();
        if (!IsOwned(entity))
        {
            return new DueUpdateResult(DueUpdateStatus.InvalidHandle, default);
        }

        long watermark = Watermark(entity.Slot);
        if (entity.Generation < watermark)
        {
            return new DueUpdateResult(DueUpdateStatus.StaleGeneration, default);
        }

        if (!appointments.TryGetValue(entity.Slot, out SlotAppointment existing))
        {
            generationWatermarks[entity.Slot] = entity.Generation;
            return new DueUpdateResult(DueUpdateStatus.Parked, default);
        }

        if (existing.Entity.Generation > entity.Generation)
        {
            return new DueUpdateResult(DueUpdateStatus.StaleGeneration, default);
        }

        if (!RemoveAppointmentForCancel(existing))
        {
            return new DueUpdateResult(DueUpdateStatus.Conflict, Snapshot(existing));
        }

        generationWatermarks[entity.Slot] = entity.Generation;
        return new DueUpdateResult(DueUpdateStatus.Parked, default);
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

    /// <summary>把显式假时钟推进到指定非负绝对 tick；必须遵循 A11 契约先取走到期项再越过其时刻。</summary>
    public void AdvanceTo(long nowTick)
    {
        ThrowIfDisposed();
        scheduler.AdvanceTo(nowTick);
    }

    /// <summary>
    /// 取出当前所有已到期实体批：立即到期预约、后端到期投递与上次容量不足保留项均合并去重到稳定实体项；
    /// 同一时刻全部到期项完整保留不抹峰；目标缓冲不足时 Required/Remaining 报告总数且不写入任何项、不丢失保留项。
    /// 无效、过期、错会话或旧票投递被拒绝并累计 RejectedDue，不会产出到期实体。
    /// </summary>
    public DueCollectResult DrainDue(Span<EntityDue> destination)
    {
        ThrowIfDisposed();
        long nowTick = scheduler.NowTick;
        scratchSlots.Clear();
        foreach (KeyValuePair<int, SlotAppointment> pair in appointments)
        {
            if (!pair.Value.HasProviderTicket && pair.Value.DueTick <= nowTick)
            {
                scratchSlots.Add(pair.Key);
            }
        }

        for (int i = 0; i < scratchSlots.Count; i++)
        {
            int slot = scratchSlots[i];
            if (!appointments.TryGetValue(slot, out SlotAppointment due))
            {
                continue;
            }

            appointments.Remove(slot);
            readyDue.Add(new EntityDue(
                due.Entity,
                due.MotionRevision,
                due.AppointmentRevision,
                due.DueTick));
        }

        while (true)
        {
            int drained = scheduler.DrainDue(deliveryScratch, 0, deliveryScratch.Length, out bool moreDue);
            for (int i = 0; i < drained; i++)
            {
                AcceptDelivery(deliveryScratch[i]);
            }

            if (!moreDue)
            {
                break;
            }
        }

        int required = readyDue.Count;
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
            destination[i] = readyDue[i];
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

    /// <summary>
    /// 以全新参考后端按当前有效预约的原到期集合重建票据并停止旧调度器；不延后任何到期时刻，
    /// 已到期未取项转入立即到期批并由本次或后续 DrainDue 取走，原有容量不足保留项也不丢失。
    /// 新后端构建失败时原子保留旧调度器、预约和待取项；成功后 ProviderKind 固定为 Reference。
    /// </summary>
    public DueFallbackResult FallbackToReference()
    {
        ThrowIfDisposed();
        long nowTick = scheduler.NowTick;
        string oldProviderId = DeadlineProviders.GetProviderId(providerKind);
        IAoiDeadlineScheduler replacement = DeadlineProviders.CreateReference(capacity, nowTick);
        List<SlotAppointment> scheduled = new List<SlotAppointment>();
        List<SlotAppointment> immediate = new List<SlotAppointment>();
        bool failed = false;
        foreach (KeyValuePair<int, SlotAppointment> pair in appointments)
        {
            SlotAppointment old = pair.Value;
            long revision = appointmentSequence + 1;
            if (appointmentSequence == long.MaxValue)
            {
                failed = true;
                break;
            }

            appointmentSequence = revision;
            if (old.DueTick <= nowTick)
            {
                immediate.Add(new SlotAppointment(
                    old.Entity,
                    old.MotionRevision,
                    revision,
                    old.DueTick,
                    default));
                continue;
            }

            DeadlineOwner deadlineOwner = new DeadlineOwner(old.Entity.Slot, old.Entity.Generation);
            if (!replacement.TrySchedule(deadlineOwner, old.DueTick, out DeadlineTicket ticket) || !ticket.IsIssued)
            {
                failed = true;
                break;
            }

            scheduled.Add(new SlotAppointment(
                old.Entity,
                old.MotionRevision,
                revision,
                old.DueTick,
                ticket));
        }

        if (failed)
        {
            replacement.Dispose();
            return new DueFallbackResult(
                FallbackStatus.Failed,
                oldProviderId,
                appointments.Count,
                0,
                0,
                nowTick);
        }

        IAoiDeadlineScheduler oldScheduler = scheduler;
        scheduler = replacement;
        providerKind = DeadlineProviderKind.Reference;
        oldScheduler.Dispose();
        for (int i = 0; i < scheduled.Count; i++)
        {
            SlotAppointment item = scheduled[i];
            appointments[item.Entity.Slot] = item;
        }

        for (int i = 0; i < immediate.Count; i++)
        {
            SlotAppointment item = immediate[i];
            appointments.Remove(item.Entity.Slot);
            readyDue.Add(new EntityDue(
                item.Entity,
                item.MotionRevision,
                item.AppointmentRevision,
                item.DueTick));
        }

        return new DueFallbackResult(
            FallbackStatus.Rebuilt,
            DeadlineProviders.GetProviderId(providerKind),
            scheduled.Count + immediate.Count,
            scheduled.Count,
            immediate.Count,
            nowTick);
    }

    /// <summary>释放底层调度器并清空本地簿状态；重复释放安全。</summary>
    public void Dispose()
    {
        if (disposed)
        {
            return;
        }

        disposed = true;
        scheduler.Dispose();
        appointments.Clear();
        readyDue.Clear();
        generationWatermarks.Clear();
    }

    private DueUpdateResult RetireAndScheduleNew(
        EntityHandle entity,
        SlotAppointment existing,
        long motionRevision,
        long dueTick)
    {
        int slot = entity.Slot;
        if (dueTick > NowTick)
        {
            DeadlineOwner newOwner = new DeadlineOwner(entity.Slot, entity.Generation);
            bool newScheduled = scheduler.TrySchedule(newOwner, dueTick, out DeadlineTicket newTicket) &&
                newTicket.IsIssued;
            if (newScheduled)
            {
                if (existing.HasProviderTicket && !scheduler.TryCancel(existing.Ticket))
                {
                    scheduler.TryCancel(newTicket);
                    return new DueUpdateResult(DueUpdateStatus.Conflict, Snapshot(existing));
                }

                if (!NextAppointmentRevision(out long revision))
                {
                    scheduler.TryCancel(newTicket);
                    return new DueUpdateResult(DueUpdateStatus.Conflict, Snapshot(existing));
                }

                generationWatermarks[slot] = entity.Generation;
                SlotAppointment created = new SlotAppointment(
                    entity,
                    motionRevision,
                    revision,
                    dueTick,
                    newTicket);
                appointments[slot] = created;
                return new DueUpdateResult(DueUpdateStatus.Scheduled, Snapshot(created));
            }
        }

        if (existing.HasProviderTicket && !scheduler.TryCancel(existing.Ticket))
        {
            return new DueUpdateResult(DueUpdateStatus.Conflict, Snapshot(existing));
        }

        appointments.Remove(slot);
        generationWatermarks[slot] = entity.Generation;
        DueUpdateResult result = ScheduleNew(entity, motionRevision, dueTick, false, existing);
        if (result.Status == DueUpdateStatus.Scheduled || result.Status == DueUpdateStatus.Rescheduled)
        {
            return result;
        }

        if (existing.HasProviderTicket && existing.DueTick > NowTick)
        {
            DeadlineOwner oldOwner = new DeadlineOwner(existing.Entity.Slot, existing.Entity.Generation);
            if (scheduler.TrySchedule(oldOwner, existing.DueTick, out DeadlineTicket restored) && restored.IsIssued)
            {
                appointments[slot] = new SlotAppointment(
                    existing.Entity,
                    existing.MotionRevision,
                    existing.AppointmentRevision,
                    existing.DueTick,
                    restored);
                generationWatermarks[slot] = existing.Entity.Generation;
            }
        }
        else if (!existing.HasProviderTicket)
        {
            appointments[slot] = existing;
            generationWatermarks[slot] = existing.Entity.Generation;
        }

        return result;
    }

    private DueUpdateResult RescheduleExisting(SlotAppointment existing, long motionRevision, long dueTick)
    {
        int slot = existing.Entity.Slot;
        long dueToUse = dueTick;
        if (!existing.HasProviderTicket && existing.DueTick <= NowTick)
        {
            dueToUse = Math.Min(existing.DueTick, dueTick);
        }

        if (!NextAppointmentRevision(out long revision))
        {
            return new DueUpdateResult(DueUpdateStatus.Conflict, Snapshot(existing));
        }

        if (dueToUse <= NowTick)
        {
            if (existing.HasProviderTicket && !scheduler.TryCancel(existing.Ticket))
            {
                return new DueUpdateResult(DueUpdateStatus.Conflict, Snapshot(existing));
            }

            SlotAppointment immediate = new SlotAppointment(
                existing.Entity,
                motionRevision,
                revision,
                dueToUse,
                default);
            appointments[slot] = immediate;
            return new DueUpdateResult(DueUpdateStatus.Rescheduled, Snapshot(immediate));
        }

        if (existing.HasProviderTicket)
        {
            if (!scheduler.TryReschedule(existing.Ticket, dueToUse, out DeadlineTicket replacement) ||
                !replacement.IsIssued)
            {
                return new DueUpdateResult(DueUpdateStatus.Conflict, Snapshot(existing));
            }

            SlotAppointment updated = new SlotAppointment(
                existing.Entity,
                motionRevision,
                revision,
                dueToUse,
                replacement);
            appointments[slot] = updated;
            return new DueUpdateResult(DueUpdateStatus.Rescheduled, Snapshot(updated));
        }

        DeadlineOwner deadlineOwner = new DeadlineOwner(existing.Entity.Slot, existing.Entity.Generation);
        if (!scheduler.TrySchedule(deadlineOwner, dueToUse, out DeadlineTicket scheduled) || !scheduled.IsIssued)
        {
            return new DueUpdateResult(DueUpdateStatus.Conflict, Snapshot(existing));
        }

        SlotAppointment created = new SlotAppointment(
            existing.Entity,
            motionRevision,
            revision,
            dueToUse,
            scheduled);
        appointments[slot] = created;
        return new DueUpdateResult(DueUpdateStatus.Rescheduled, Snapshot(created));
    }

    private DueUpdateResult ScheduleNew(
        EntityHandle entity,
        long motionRevision,
        long dueTick,
        bool replacing,
        SlotAppointment previous)
    {
        if (!NextAppointmentRevision(out long revision))
        {
            return new DueUpdateResult(DueUpdateStatus.Conflict, Snapshot(previous));
        }

        if (dueTick <= NowTick)
        {
            SlotAppointment immediate = new SlotAppointment(
                entity,
                motionRevision,
                revision,
                dueTick,
                default);
            appointments[entity.Slot] = immediate;
            return new DueUpdateResult(
                replacing ? DueUpdateStatus.Rescheduled : DueUpdateStatus.Scheduled,
                Snapshot(immediate));
        }

        DeadlineOwner deadlineOwner = new DeadlineOwner(entity.Slot, entity.Generation);
        if (!scheduler.TrySchedule(deadlineOwner, dueTick, out DeadlineTicket ticket) || !ticket.IsIssued)
        {
            return new DueUpdateResult(DueUpdateStatus.Conflict, Snapshot(previous));
        }

        SlotAppointment created = new SlotAppointment(
            entity,
            motionRevision,
            revision,
            dueTick,
            ticket);
        appointments[entity.Slot] = created;
        return new DueUpdateResult(
            replacing ? DueUpdateStatus.Rescheduled : DueUpdateStatus.Scheduled,
            Snapshot(created));
    }

    private bool RemoveAppointmentForCancel(SlotAppointment existing)
    {
        if (existing.HasProviderTicket && !scheduler.TryCancel(existing.Ticket))
        {
            return false;
        }

        appointments.Remove(existing.Entity.Slot);
        return true;
    }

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

        appointments.Remove(due.Owner.Slot);
        readyDue.Add(new EntityDue(
            appointment.Entity,
            appointment.MotionRevision,
            appointment.AppointmentRevision,
            appointment.DueTick));
    }

    private bool NextAppointmentRevision(out long revision)
    {
        if (appointmentSequence == long.MaxValue)
        {
            revision = 0;
            return false;
        }

        appointmentSequence++;
        revision = appointmentSequence;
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
