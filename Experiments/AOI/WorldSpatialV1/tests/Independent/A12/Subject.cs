using System;
using System.Reflection;
using FishMMO.Core;
using WorldSpatial.V1.Contracts;
using WorldSpatial.V1.Deadline;
using WorldSpatial.V1.Deadline.EntityDue;
using WorldSpatial.V1.Prediction.Boundaries;

namespace Independent.A12;

/// <summary>独立测试的可撤故障注入外壳：正常路径完全直通真实 EntityDueBook，故障只模拟测试侧错误，不改产品实现。</summary>
internal sealed class Subject : IDisposable
{
    private const string DropDueFault = "drop-due";
    private const string DropSameTick200Fault = "drop-same-tick-200";
    private const string IgnoreCancelFault = "ignore-cancel";
    private const string DelaySameMotionFault = "delay-same-motion";
    private const string DropImmediateFault = "drop-immediate";
    private const string AcceptForeignFault = "accept-foreign";
    private const string RebirthIgnoresGenerationFault = "rebirth-ignores-generation";
    private const string ParkKeepsDueFault = "park-keeps-due";
    private const string DrainTruncatesFault = "drain-truncates";
    private const string DelayFutureFault = "growth-delays-due";
    private const string DropOutstandingFault = "rearm-drops-overdue";
    private const string ReissueFault = "growth-reissues-ticket";

    private readonly EntityDueBook book;
    private readonly string fault;
    private int motion41Calls;

    public Subject(WorldSession owner, int capacity, long startTick, string fault)
    {
        this.fault = fault;
        book = new EntityDueBook(owner, DeadlineProviderKind.FishMMO, capacity, startTick);
    }

    public static bool IsKnownFault(string name)
    {
        return name is "none" or DropDueFault or DropSameTick200Fault or IgnoreCancelFault
            or DelaySameMotionFault or DropImmediateFault or AcceptForeignFault
            or RebirthIgnoresGenerationFault or ParkKeepsDueFault or DrainTruncatesFault
            or DelayFutureFault or DropOutstandingFault or ReissueFault;
    }

    // 仅在测试侧读取实际对象，不能用不变的枚举值或容量提示代替实例与物理槽证据。
    public FishMMODeadlineScheduler Scheduler =>
        (FishMMODeadlineScheduler)typeof(EntityDueBook)
            .GetField("scheduler", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(book)!;

    public TimerWheel Wheel =>
        (TimerWheel)typeof(FishMMODeadlineScheduler)
            .GetField("wheel", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(Scheduler)!;

    public DeadlineProviderKind ProviderKind => book.ProviderKind;

    public string ProviderId => book.ProviderId;

    public long NowTick => book.NowTick;

    public int Capacity => book.Capacity;

    public int AppointmentCount => book.AppointmentCount;

    public DueUpdateResult Arm(EntityHandle entity, long motionRevision, long dueTick)
    {
        // 仅干扰待取批仍在时的第二次 Arm。错签、弃领也走实际 Fish 调用。
        if (motionRevision == 83 && book.NowTick == 100)
        {
            if (fault == DelayFutureFault)
            {
                return book.Arm(entity, motionRevision + 1, dueTick + 50);
            }
            if (fault == ReissueFault)
            {
                book.Cancel(entity);
            }
        }
        if (fault == DropOutstandingFault
            && ((motionRevision == 83 && book.NowTick == 100) || (motionRevision == 92 && book.NowTick == 150)))
        {
            book.DrainDue(new EntityDue[2]);
        }
        if (fault == AcceptForeignFault && entity.Owner != book.Owner && entity != default)
        {
            EntityHandle mapped = new EntityHandle(book.Owner, entity.Slot, entity.Generation);
            return book.Arm(mapped, motionRevision, dueTick);
        }
        if (fault == DelaySameMotionFault && motionRevision == 41)
        {
            motion41Calls++;
            if (motion41Calls == 2)
            {
                return book.Arm(entity, motionRevision + 1, dueTick);
            }
        }
        if (fault == DropImmediateFault && motionRevision == 51)
        {
            return book.Arm(entity, motionRevision, dueTick + 1);
        }
        return book.Arm(entity, motionRevision, dueTick);
    }

    public DueUpdateResult Arm(EntityHandle entity, long motionRevision, BoundaryResult prediction)
    {
        return book.Arm(entity, motionRevision, prediction);
    }

    public DueUpdateResult Cancel(EntityHandle entity)
    {
        if (fault == IgnoreCancelFault)
        {
            return new DueUpdateResult(DueUpdateStatus.Canceled, default);
        }
        if (fault == RebirthIgnoresGenerationFault && entity.Generation == 1)
        {
            EntityHandle newer = new EntityHandle(entity.Owner, entity.Slot, 2);
            return book.Cancel(newer);
        }
        return book.Cancel(entity);
    }

    public DueUpdateResult Park(EntityHandle entity)
    {
        if (fault == ParkKeepsDueFault)
        {
            return new DueUpdateResult(DueUpdateStatus.Parked, default);
        }
        return book.Park(entity);
    }

    public bool TryGetAppointment(EntityHandle entity, out EntityAppointment appointment)
    {
        return book.TryGetAppointment(entity, out appointment);
    }

    public void AdvanceTo(long nowTick)
    {
        book.AdvanceTo(nowTick);
    }

    public DueCollectResult DrainDue(Span<EntityDue> destination)
    {
        if (fault == DrainTruncatesFault)
        {
            DueCollectResult first = book.DrainDue(destination);
            if (first.Status == DueCollectStatus.InsufficientCapacity)
            {
                EntityDue[] full = new EntityDue[first.Required];
                DueCollectResult all = book.DrainDue(full);
                int take = Math.Min(destination.Length, all.Written);
                for (int i = 0; i < take; i++)
                {
                    destination[i] = full[i];
                }
                return new DueCollectResult(
                    DueCollectStatus.Complete,
                    first.Required,
                    take,
                    0,
                    first.NowTick,
                    first.RejectedDue);
            }
            return first;
        }
        DueCollectResult result = book.DrainDue(destination);
        if (fault == DropDueFault && result.Written > 0)
        {
            destination[0] = default;
            return new DueCollectResult(
                DueCollectStatus.Complete,
                result.Required,
                result.Written - 1,
                0,
                result.NowTick,
                result.RejectedDue);
        }
        if (fault == DropSameTick200Fault && result.Written > 0)
        {
            bool dropped = false;
            for (int i = 0; i < result.Written; i++)
            {
                if (destination[i].DueTick == 200)
                {
                    destination[i] = default;
                    dropped = true;
                }
            }
            if (dropped)
            {
                return new DueCollectResult(
                    DueCollectStatus.Complete,
                    result.Required,
                    result.Written - 1,
                    0,
                    result.NowTick,
                    result.RejectedDue);
            }
        }
        return result;
    }

    public void Dispose()
    {
        book.Dispose();
    }
}
