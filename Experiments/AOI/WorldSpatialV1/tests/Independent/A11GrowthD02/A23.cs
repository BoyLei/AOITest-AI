using System;
using AOITest.Research.Deadlines;
using WorldSpatial.V1.Contracts;
using WorldSpatial.V1.Deadline;
using WorldSpatial.V1.Deadline.EntityDue;
using WorldSpatial.V1.Integration.Deadline;

namespace Independent.A11GrowthD02;

/// <summary>真实A23装配、A12到期簿与A11标准合同的普通路径。</summary>
internal static class A23
{
    private static void Scheduler()
    {
        using IAoiDeadlineScheduler scheduler = DeadlineProviders.CreateFishMMO(8, 0);
        DeadlineOwner a = new(1, 1);
        DeadlineOwner b = new(2, 1);
        Check.That("P-D02.A11.actualFish", scheduler is FishMMODeadlineScheduler && scheduler.NowTick == 0);
        Check.That("P-D02.A11.scheduleA", scheduler.TrySchedule(a, 30, out DeadlineTicket old) && old.IsIssued);
        Check.That("P-D02.A11.scheduleB", scheduler.TrySchedule(b, 40, out DeadlineTicket removed) && removed.IsIssued);
        Check.That("P-D02.A11.reschedule", scheduler.TryReschedule(old, 55, out DeadlineTicket replacement) &&
            replacement.IsIssued && replacement != old);
        Check.That("P-D02.A11.cancelOldRejected", !scheduler.TryCancel(old));
        Check.That("P-D02.A11.cancel", scheduler.TryCancel(removed));
        Check.That("P-D02.A11.cancelAgainRejected", !scheduler.TryCancel(removed));
        DeadlineDue[] output = new DeadlineDue[2];
        scheduler.AdvanceTo(30);
        Check.That("P-D02.A11.oldDueAbsent", scheduler.NowTick == 30 && scheduler.DrainDue(output, 0, 2, out bool more) == 0 && !more);
        scheduler.AdvanceTo(40);
        Check.That("P-D02.A11.canceledDueAbsent", scheduler.NowTick == 40 && scheduler.DrainDue(output, 0, 2, out more) == 0 && !more);
        scheduler.AdvanceTo(55);
        Check.That("P-D02.A11.actualDelivery", scheduler.NowTick == 55 && scheduler.DrainDue(output, 0, 2, out more) == 1 &&
            !more && output[0].Owner == a && output[0].Ticket == replacement && output[0].DueTick == 55);
        Check.That("P-D02.A11.noDuplicate", scheduler.DrainDue(output, 0, 2, out more) == 0 && !more);
    }

    private static void Book()
    {
        WorldSession owner = new(24071, 1);
        EntityHandle a = new(owner, 1, 1);
        EntityHandle b = new(owner, 2, 1);
        using EntityDueBook book = new(owner, DeadlineProviderKind.FishMMO, 8, 0);
        Check.BookProvider(book, "P-D02.A12.initial");
        DueUpdateResult first = book.Arm(a, 1, 30);
        DueUpdateResult second = book.Arm(b, 1, 40);
        Check.That("P-D02.A12.schedule", first.Status == DueUpdateStatus.Scheduled &&
            second.Status == DueUpdateStatus.Scheduled && first.Appointment.HasProviderTicket && second.Appointment.HasProviderTicket &&
            book.AppointmentCount == 2);
        DueUpdateResult update = book.Arm(a, 2, 55);
        Check.That("P-D02.A12.reschedule", update.Status == DueUpdateStatus.Rescheduled && update.Appointment.HasProviderTicket &&
            update.Appointment.Ticket != first.Appointment.Ticket && update.Appointment.MotionRevision == 2 &&
            update.Appointment.DueTick == 55);
        Check.That("P-D02.A12.cancel", book.Cancel(b).Status == DueUpdateStatus.Canceled && book.AppointmentCount == 1);
        Check.That("P-D02.A12.cancelAgain", book.Cancel(b).Status == DueUpdateStatus.NotFound);
        EntityDue[] output = new EntityDue[2];
        book.AdvanceTo(30);
        Check.That("P-D02.A12.oldDueAbsent", book.DrainDue(output).Written == 0 && book.NowTick == 30);
        book.AdvanceTo(40);
        Check.That("P-D02.A12.canceledDueAbsent", book.DrainDue(output).Written == 0 && book.NowTick == 40);
        book.AdvanceTo(55);
        DueCollectResult due = book.DrainDue(output);
        Check.That("P-D02.A12.actualDelivery", due.Status == DueCollectStatus.Complete && due.Required == 1 && due.Written == 1 &&
            due.NowTick == 55 && output[0].Entity == a && output[0].MotionRevision == 2 &&
            output[0].AppointmentRevision == update.Appointment.AppointmentRevision && output[0].DueTick == 55);
        Check.That("P-D02.A12.noDuplicate", book.AppointmentCount == 0 && book.DrainDue(output).Written == 0);
        Check.BookProvider(book, "P-D02.A12.after");
    }

    private static void Host()
    {
        using DeadlineAoiHost host = new(new WorldSession(24072, 1), DeadlineProviderKind.FishMMO, Check.Options);
        EntityHandle a = host.Add(91, new Position(3.5, 0, 3.5), Check.Shape);
        EntityHandle b = host.Add(92, new Position(3.5, 0, 4.5), Check.Shape);
        Check.That("P-D02.A23.create", a != default && b != default);
        Check.That("P-D02.A23.motionA", host.SetMotion(a, Check.Plan(2, 1)) == WriteStatus.Queued);
        Check.That("P-D02.A23.motionB", host.SetMotion(b, Check.Plan(2, 1)) == WriteStatus.Queued);
        Check.That("P-D02.A23.bothAppointments", host.TryGetAppointment(a, out EntityAppointment first) &&
            host.TryGetAppointment(b, out EntityAppointment other) && first.HasProviderTicket && other.HasProviderTicket &&
            first.DueTick == 200 && other.DueTick == 200);
        Check.That("P-D02.A23.advance50", host.Tick(50).ProcessedDue == 0 && host.NowTick == 50);
        Check.That("P-D02.A23.sample", host.SetPosition(a, new Position(3.6, 0, 3.5)) == WriteStatus.Queued);
        Check.That("P-D02.A23.rescheduleInput", host.SetMotion(a, Check.Plan(1.5, 2)) == WriteStatus.Queued);
        Check.That("P-D02.A23.rescheduledTicket", host.TryGetAppointment(a, out EntityAppointment updated) &&
            updated.HasProviderTicket && updated.Ticket != first.Ticket && updated.MotionRevision == 2 && updated.DueTick == 250);
        Check.That("P-D02.A23.cancelRemove", host.Remove(b) == WriteStatus.Queued && !host.TryGetAppointment(b, out _));
        Check.That("P-D02.A23.oldAndCanceledDueAbsent", host.Tick(200).ProcessedDue == 0 && host.ProcessedDueCount == 0);
        Check.That("P-D02.A23.actualNewDue", host.Tick(250).ProcessedDue == 1 && host.ProcessedDueCount == 1 && host.NowTick == 250);
        Check.That("P-D02.A23.sameTickNoDuplicate", host.Tick(250).ProcessedDue == 0 && host.ProcessedDueCount == 1);
        Check.That("P-D02.A23.stillFish", host.ProviderKind == DeadlineProviderKind.FishMMO &&
            host.ProviderId == DeadlineProviders.FishMMOProviderId);
    }

    private static int Main()
    {
        Check.AssemblyAudit(typeof(EntityDueBook).Assembly, "P-D02.A12.surface");
        Check.AssemblyAudit(typeof(DeadlineAoiHost).Assembly, "P-D02.A23.surface");
        Scheduler();
        Book();
        Host();
        return Check.Finish("A23");
    }
}
