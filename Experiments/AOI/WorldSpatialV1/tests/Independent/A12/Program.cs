using System;
using System.Collections.Generic;
using FishMMO.Core;
using WorldSpatial.V1.Contracts;
using WorldSpatial.V1.Deadline;
using WorldSpatial.V1.Deadline.EntityDue;
using WorldSpatial.V1.Prediction.Boundaries;

namespace Independent.A12;

/// <summary>以手算时序和集合真值核对真实 Fish 到期簿，并独立观察物理增长和票据身份。</summary>
internal static class Program
{
    private static readonly WorldSession world = new WorldSession(17, 3);
    private static readonly WorldSession foreignWorld = new WorldSession(29, 4);

    private static int Main(string[] args)
    {
        string fault = args.Length > 0 ? args[0] : "none";
        if (args.Length > 1 || !Subject.IsKnownFault(fault))
        {
            Console.Error.WriteLine("Expected one known A12 fault or none.");
            return 2;
        }

        CheckLog log = new CheckLog(fault);
        RunFish(log, fault);
        for (int i = 0; i < log.Lines.Count; i++)
        {
            Console.WriteLine(log.Lines[i]);
        }
        Console.WriteLine(log.ResultLine());
        return log.Errors == 0 ? 0 : 3;
    }

    private static void RunFish(CheckLog log, string fault)
    {
        RunCase("m06t", log, () => M06TTimeline(log, fault));
        RunCase("sameMotion", log, () => SameMotionNoDelay(log, fault));
        RunCase("cancel", log, () => CancelAndRearm(log, fault));
        RunCase("immediate", log, () => ImmediateDue(log, fault));
        RunCase("crossSession", log, () => CrossSessionWrong(log, fault));
        RunCase("rebirth", log, () => RebirthGenerations(log, fault));
        RunCase("park", log, () => ParkWake(log, fault));
        RunCase("capacityDrain", log, () => CapacityDrain(log, fault));
        RunCase("schedulerCapacity", log, () => SchedulerCapacity(log, fault));
        RunCase("backlog", log, () => BacklogJump(log, fault));
        RunCase("sameTickPeak", log, () => SameTickPeak(log, fault));
        RunCase("growthPending", log, () => GrowthAndPending(log, fault));
        RunCase("rearmAtDue", log, () => RearmAtDue(log, fault));
        RunCase("a09", log, () => A09NextCheckBoundary(log, fault));
    }

    private static void RunCase(string name, CheckLog log, Action action)
    {
        try
        {
            action();
        }
        catch (Exception error)
        {
            log.Check("fish." + name + ".unhandled", "no exception", error.GetType().Name + ":" + error.Message);
        }
    }

    private static void M06TTimeline(CheckLog log, string fault)
    {
        using (Subject book = new Subject(world, 8, 0, fault))
        {
            log.Check("fish.m06t.provider", "FishMMO|fishmmo-timerwheel-1155a0dee2f9",
                book.ProviderKind + "|" + book.ProviderId);
            log.Check("fish.m06t.fishOnly", "1|1",
                Enum.GetValues<DeadlineProviderKind>().Length + "|" + (int)book.ProviderKind);
            EntityHandle a = new EntityHandle(world, 0, 1);
            EntityHandle b = new EntityHandle(world, 1, 1);
            DueUpdateResult armA = book.Arm(a, 1, 80);
            log.Check("fish.m06t.armA", "Scheduled|0/1|m1|d80|ticket", UpdateSummary(armA));
            DueUpdateResult armB = book.Arm(b, 1, 200);
            log.Check("fish.m06t.armB", "Scheduled|1/1|m1|d200|ticket", UpdateSummary(armB));
            long revA1 = armA.Appointment.AppointmentRevision;
            long revB = armB.Appointment.AppointmentRevision;
            var ticketA1 = armA.Appointment.Ticket;
            log.Check("fish.m06t.initialTickets", "true|true|true",
                B(revA1 > 0) + "|" + B(revB > revA1) + "|" + B(ticketA1.IsIssued));
            EntityDue[] buffer = new EntityDue[8];
            book.AdvanceTo(79);
            DueCollectResult at79 = book.DrainDue(buffer);
            log.Check("fish.m06t.t79.none", "Complete|0|0|0|79|0", CollectSummary(at79));
            book.AdvanceTo(80);
            DueCollectResult at80 = book.DrainDue(buffer);
            log.Check("fish.m06t.t80.result", "Complete|1|1|0|80|0", CollectSummary(at80));
            log.Check("fish.m06t.a80.onlyA", "0/1@80/m1", Keys(buffer, at80.Written));
            log.Check("fish.m06t.a80.revision", "true", B(at80.Written == 1 && buffer[0].AppointmentRevision == revA1));
            log.Check("fish.m06t.t80.state", "false|true", B(HasAppointment(book, a)) + "|" + B(HasAppointment(book, b)));
            DueUpdateResult armA2 = book.Arm(a, 2, 200);
            log.Check("fish.m06t.armA2", "Scheduled|0/1|m2|d200|ticket", UpdateSummary(armA2));
            long revA2 = armA2.Appointment.AppointmentRevision;
            log.Check("fish.m06t.a2.newTicket", "true|true",
                B(armA2.Appointment.Ticket.IsIssued && armA2.Appointment.Ticket != ticketA1) + "|" + B(revA2 > revA1));
            book.AdvanceTo(199);
            DueCollectResult at199 = book.DrainDue(buffer);
            log.Check("fish.m06t.t199.none", "Complete|0|0|0|199|0", CollectSummary(at199));
            book.AdvanceTo(200);
            DueCollectResult at200 = book.DrainDue(buffer);
            log.Check("fish.m06t.t200.result", "Complete|2|2|0|200|0", CollectSummary(at200));
            log.Check("fish.m06t.sameTick.bothArrive", "0/1@200/m2,1/1@200/m1", Keys(buffer, at200.Written));
            log.Check("fish.m06t.sameTick.revisions", "true|true",
                B(RevisionMatches(buffer, at200.Written, 0, 1, revA2)) + "|" + B(RevisionMatches(buffer, at200.Written, 1, 1, revB)));
            DueCollectResult repeat = book.DrainDue(buffer);
            log.Check("fish.m06t.t200.repeat", "Complete|0|0|0|200|0", CollectSummary(repeat));
            log.Check("fish.m06t.final.appointments", "0", book.AppointmentCount.ToString());
        }
    }

    private static void SameMotionNoDelay(CheckLog log, string fault)
    {
        using (Subject book = new Subject(world, 8, 100, fault))
        {
            EntityHandle e = new EntityHandle(world, 2, 1);
            DueUpdateResult first = book.Arm(e, 41, 160);
            log.Check("fish.sameMotion.initial", "Scheduled|2/1|m41|d160|ticket", UpdateSummary(first));
            long rev1 = first.Appointment.AppointmentRevision;
            var ticket1 = first.Appointment.Ticket;
            DueUpdateResult later = book.Arm(e, 41, 200);
            log.Check("fish.sameMotion.laterUnchanged", "Unchanged|2/1|m41|d160|ticket", UpdateSummary(later));
            log.Check("fish.sameMotion.laterSame", "true", B(later.Appointment.AppointmentRevision == rev1 && later.Appointment.Ticket == ticket1));
            DueUpdateResult same = book.Arm(e, 41, 160);
            log.Check("fish.sameMotion.equalUnchanged", "Unchanged|2/1|m41|d160|ticket", UpdateSummary(same));
            DueUpdateResult earlier = book.Arm(e, 41, 150);
            log.Check("fish.sameMotion.tighten", "Rescheduled|2/1|m41|d150|ticket", UpdateSummary(earlier));
            long rev4 = earlier.Appointment.AppointmentRevision;
            var ticket4 = earlier.Appointment.Ticket;
            log.Check("fish.sameMotion.tightenNewTicket", "true|true",
                B(ticket4.IsIssued && ticket4 != ticket1) + "|" + B(rev4 > rev1));
            DueUpdateResult afterTight = book.Arm(e, 41, 170);
            log.Check("fish.sameMotion.earlierPreserved", "Unchanged|2/1|m41|d150|ticket", UpdateSummary(afterTight));
            log.Check("fish.sameMotion.earlierTicketKept", "true", B(afterTight.Appointment.AppointmentRevision == rev4 && afterTight.Appointment.Ticket == ticket4));
            DueUpdateResult stale = book.Arm(e, 39, 120);
            log.Check("fish.sameMotion.staleMotionRejected", "StaleMotion|2/1|m41|d150|ticket", UpdateSummary(stale));
            EntityDue[] buffer = new EntityDue[4];
            book.AdvanceTo(149);
            DueCollectResult at149 = book.DrainDue(buffer);
            log.Check("fish.sameMotion.t149.none", "Complete|0|0|0|149|0", CollectSummary(at149));
            book.AdvanceTo(150);
            DueCollectResult at150 = book.DrainDue(buffer);
            log.Check("fish.sameMotion.rescheduledFires", "2/1@150/m41", Keys(buffer, at150.Written));
            log.Check("fish.sameMotion.firesRevision", "true", B(at150.Written == 1 && buffer[0].AppointmentRevision == rev4));
            EntityHandle f = new EntityHandle(world, 3, 1);
            DueUpdateResult f1 = book.Arm(f, 10, 300);
            DueUpdateResult f2 = book.Arm(f, 11, 340);
            log.Check("fish.sameMotion.newRevisionCanDelay", "Rescheduled|3/1|m11|d340|ticket", UpdateSummary(f2));
            log.Check("fish.sameMotion.newRevisionNewTicket", "true",
                B(f2.Appointment.Ticket.IsIssued && f2.Appointment.Ticket != f1.Appointment.Ticket));
            book.AdvanceTo(339);
            DueCollectResult at339 = book.DrainDue(buffer);
            log.Check("fish.sameMotion.t339.none", "Complete|0|0|0|339|0", CollectSummary(at339));
            book.AdvanceTo(340);
            DueCollectResult at340 = book.DrainDue(buffer);
            log.Check("fish.sameMotion.newRevisionFires", "3/1@340/m11", Keys(buffer, at340.Written));
        }
    }

    private static void CancelAndRearm(CheckLog log, string fault)
    {
        using (Subject book = new Subject(world, 8, 0, fault))
        {
            EntityHandle a = new EntityHandle(world, 4, 1);
            DueUpdateResult arm = book.Arm(a, 11, 120);
            log.Check("fish.cancel.initial", "Scheduled|4/1|m11|d120|ticket", UpdateSummary(arm));
            long rev1 = arm.Appointment.AppointmentRevision;
            var oldTicket = arm.Appointment.Ticket;
            DueUpdateResult cancel = book.Cancel(a);
            log.Check("fish.cancel.status", "Canceled|default:true", StatusSummary(cancel));
            log.Check("fish.cancel.removesAppointment", "false|0", B(HasAppointment(book, a)) + "|" + book.AppointmentCount.ToString());
            DueUpdateResult cancelAgain = book.Cancel(a);
            log.Check("fish.cancel.repeatNotFound", "NotFound|default:true", StatusSummary(cancelAgain));
            EntityDue[] buffer = new EntityDue[4];
            book.AdvanceTo(119);
            DueCollectResult at119 = book.DrainDue(buffer);
            log.Check("fish.cancel.t119.none", "Complete|0|0|0|119|0", CollectSummary(at119));
            book.AdvanceTo(120);
            DueCollectResult at120 = book.DrainDue(buffer);
            log.Check("fish.cancel.oldDueSilent", "Complete|0|0|0|120|0", CollectSummary(at120));
            DueUpdateResult rearm = book.Arm(a, 12, 150);
            log.Check("fish.cancel.rearm", "Scheduled|4/1|m12|d150|ticket", UpdateSummary(rearm));
            log.Check("fish.cancel.newTicket", "true|true",
                B(rearm.Appointment.Ticket.IsIssued && rearm.Appointment.Ticket != oldTicket) + "|" + B(rearm.Appointment.AppointmentRevision > rev1));
            book.AdvanceTo(149);
            DueCollectResult at149 = book.DrainDue(buffer);
            log.Check("fish.cancel.rearm.t149", "Complete|0|0|0|149|0", CollectSummary(at149));
            book.AdvanceTo(150);
            DueCollectResult at150 = book.DrainDue(buffer);
            log.Check("fish.cancel.rearm.fires", "4/1@150/m12", Keys(buffer, at150.Written));
        }
    }

    private static void ImmediateDue(CheckLog log, string fault)
    {
        using (Subject book = new Subject(world, 8, 100, fault))
        {
            EntityHandle e = new EntityHandle(world, 5, 1);
            DueUpdateResult armNow = book.Arm(e, 51, 100);
            log.Check("fish.immediate.armSummary", "Scheduled|5/1|m51|d100|none", UpdateSummary(armNow));
            log.Check("fish.immediate.hasNoTicket", "false", B(armNow.Appointment.HasProviderTicket));
            log.Check("fish.immediate.tryGet", "true", B(HasAppointment(book, e)));
            EntityDue[] buffer = new EntityDue[4];
            DueCollectResult drainedNow = book.DrainDue(buffer);
            log.Check("fish.immediate.drainedNow", "5/1@100/m51", Keys(buffer, drainedNow.Written));
            log.Check("fish.immediate.drainedSummary", "Complete|1|1|0|100|0", CollectSummary(drainedNow));
            EntityHandle past = new EntityHandle(world, 6, 1);
            DueUpdateResult armPast = book.Arm(past, 52, 90);
            log.Check("fish.immediate.pastDue", "Scheduled|6/1|m52|d90|none", UpdateSummary(armPast));
            DueCollectResult drainedPast = book.DrainDue(buffer);
            log.Check("fish.immediate.pastDrained", "6/1@90/m52", Keys(buffer, drainedPast.Written));
            log.Check("fish.immediate.pastDuePreserved", "90", drainedPast.Written == 1 ? buffer[0].DueTick.ToString() : "missing");
            DueCollectResult empty = book.DrainDue(buffer);
            log.Check("fish.immediate.emptyAfter", "Complete|0|0|0|100|0", CollectSummary(empty));
        }
    }

    private static void CrossSessionWrong(CheckLog log, string fault)
    {
        using (Subject book = new Subject(world, 8, 0, fault))
        {
            EntityHandle own = new EntityHandle(world, 7, 1);
            DueUpdateResult ownArm = book.Arm(own, 5, 60);
            log.Check("fish.crossSession.ownScheduled", "Scheduled|7/1|m5|d60|ticket", UpdateSummary(ownArm));
            long ownRev = ownArm.Appointment.AppointmentRevision;
            EntityHandle foreign = new EntityHandle(foreignWorld, 7, 1);
            DueUpdateResult foreignArm = book.Arm(foreign, 1, 40);
            DueUpdateResult foreignCancel = book.Cancel(foreign);
            DueUpdateResult foreignPark = book.Park(foreign);
            log.Check("fish.crossSession.rejected", "InvalidHandle|InvalidHandle|InvalidHandle",
                foreignArm.Status + "|" + foreignCancel.Status + "|" + foreignPark.Status);
            log.Check("fish.crossSession.ownIntact", "true|1|true",
                B(HasAppointment(book, own)) + "|" + book.AppointmentCount.ToString() + "|" + B(SameAppointment(book, own, ownRev, 60)));
            EntityDue[] buffer = new EntityDue[4];
            book.AdvanceTo(39);
            log.Check("fish.crossSession.t39.none", "Complete|0|0|0|39|0", CollectSummary(book.DrainDue(buffer)));
            book.AdvanceTo(40);
            log.Check("fish.crossSession.t40.foreignSilent", "Complete|0|0|0|40|0", CollectSummary(book.DrainDue(buffer)));
            book.AdvanceTo(60);
            DueCollectResult ownDue = book.DrainDue(buffer);
            log.Check("fish.crossSession.ownFires", "7/1@60/m5", Keys(buffer, ownDue.Written));
        }
    }

    private static void RebirthGenerations(CheckLog log, string fault)
    {
        using (Subject book = new Subject(world, 1, 0, fault))
        {
            var wheel = book.Wheel;
            EntityHandle old = new EntityHandle(world, 8, 1);
            EntityHandle current = new EntityHandle(world, 8, 2);
            DueUpdateResult oldArm = book.Arm(old, 20, 100);
            log.Check("fish.rebirth.oldScheduled", "Scheduled|8/1|m20|d100|ticket", UpdateSummary(oldArm));
            DueUpdateResult newArm = book.Arm(current, 21, 120);
            log.Check("fish.rebirth.newScheduled", "Scheduled|8/2|m21|d120|ticket", UpdateSummary(newArm));
            log.Check("fish.rebirth.growBeforeRetire", "true|2|1|true",
                B(book.Wheel == wheel) + "|" + wheel.Capacity + "|" + wheel.Count + "|"
                + B(oldArm.Appointment.HasProviderTicket && newArm.Appointment.HasProviderTicket
                    && oldArm.Appointment.Ticket != newArm.Appointment.Ticket
                    && newArm.Appointment.AppointmentRevision > oldArm.Appointment.AppointmentRevision));
            long newRev = newArm.Appointment.AppointmentRevision;
            log.Check("fish.rebirth.oldRetired", "false|true|1", B(HasAppointment(book, old)) + "|" + B(HasAppointment(book, current)) + "|" + book.AppointmentCount.ToString());
            DueUpdateResult staleArm = book.Arm(old, 22, 130);
            DueUpdateResult staleCancel = book.Cancel(old);
            DueUpdateResult stalePark = book.Park(old);
            log.Check("fish.rebirth.oldOperations", "StaleGeneration|StaleGeneration|StaleGeneration",
                staleArm.Status + "|" + staleCancel.Status + "|" + stalePark.Status);
            log.Check("fish.rebirth.oldCancelLeavesNew", "true|8/2|m21|d120|ticket",
                B(HasAppointment(book, current)) + "|" + CurrentCore(book, current));
            EntityDue[] buffer = new EntityDue[4];
            book.AdvanceTo(99);
            log.Check("fish.rebirth.t99.none", "Complete|0|0|0|99|0", CollectSummary(book.DrainDue(buffer)));
            book.AdvanceTo(100);
            log.Check("fish.rebirth.t100.oldSilent", "Complete|0|0|0|100|0", CollectSummary(book.DrainDue(buffer)));
            book.AdvanceTo(119);
            log.Check("fish.rebirth.t119.none", "Complete|0|0|0|119|0", CollectSummary(book.DrainDue(buffer)));
            book.AdvanceTo(120);
            DueCollectResult due = book.DrainDue(buffer);
            log.Check("fish.rebirth.newFires", "8/2@120/m21", Keys(buffer, due.Written));
            log.Check("fish.rebirth.newRevisionKept", "true", B(due.Written == 1 && buffer[0].AppointmentRevision == newRev));
        }
    }

    private static void ParkWake(CheckLog log, string fault)
    {
        using (Subject book = new Subject(world, 8, 200, fault))
        {
            EntityHandle p = new EntityHandle(world, 9, 1);
            DueUpdateResult arm = book.Arm(p, 31, 260);
            log.Check("fish.park.initial", "Scheduled|9/1|m31|d260|ticket", UpdateSummary(arm));
            long oldRev = arm.Appointment.AppointmentRevision;
            var oldTicket = arm.Appointment.Ticket;
            DueUpdateResult park = book.Park(p);
            log.Check("fish.park.status", "Parked|default:true", StatusSummary(park));
            log.Check("fish.park.noAppointment", "false|0", B(HasAppointment(book, p)) + "|" + book.AppointmentCount.ToString());
            EntityDue[] buffer = new EntityDue[4];
            book.AdvanceTo(259);
            log.Check("fish.park.t259.none", "Complete|0|0|0|259|0", CollectSummary(book.DrainDue(buffer)));
            book.AdvanceTo(260);
            log.Check("fish.park.t260.noPeriodicDue", "Complete|0|0|0|260|0", CollectSummary(book.DrainDue(buffer)));
            book.AdvanceTo(500);
            log.Check("fish.park.t500.stillQuiet", "Complete|0|0|0|500|0", CollectSummary(book.DrainDue(buffer)));
            DueUpdateResult wake = book.Arm(p, 32, 560);
            log.Check("fish.park.wake", "Scheduled|9/1|m32|d560|ticket", UpdateSummary(wake));
            log.Check("fish.park.wakeNewTicket", "true|true",
                B(wake.Appointment.Ticket.IsIssued && wake.Appointment.Ticket != oldTicket) + "|" + B(wake.Appointment.AppointmentRevision > oldRev));
            book.AdvanceTo(559);
            log.Check("fish.park.wake.t559", "Complete|0|0|0|559|0", CollectSummary(book.DrainDue(buffer)));
            book.AdvanceTo(560);
            DueCollectResult wakeDue = book.DrainDue(buffer);
            log.Check("fish.park.wake.fires", "9/1@560/m32", Keys(buffer, wakeDue.Written));
        }
    }

    private static void CapacityDrain(CheckLog log, string fault)
    {
        using (Subject book = new Subject(world, 8, 0, fault))
        {
            EntityAppointment[] armed = new EntityAppointment[5];
            for (int i = 0; i < 5; i++)
            {
                EntityHandle handle = new EntityHandle(world, 10 + i, 1);
                DueUpdateResult result = book.Arm(handle, 60 + i, 50);
                log.Check("fish.capacity.arm." + i, "Scheduled|" + (10 + i) + "/1|m" + (60 + i) + "|d50|ticket", UpdateSummary(result));
                armed[i] = result.Appointment;
            }
            EntityDue[] buffer = new EntityDue[8];
            book.AdvanceTo(49);
            log.Check("fish.capacity.t49.none", "Complete|0|0|0|49|0", CollectSummary(book.DrainDue(buffer)));
            book.AdvanceTo(50);
            EntityDue sentinel = new EntityDue(new EntityHandle(world, 99, 1), 9, 9, 9);
            EntityDue[] small = new EntityDue[3];
            small[0] = sentinel;
            small[1] = sentinel;
            small[2] = sentinel;
            DueCollectResult insufficient = book.DrainDue(small);
            log.Check("fish.capacity.insufficientAtomic", "InsufficientCapacity|5|0|5|50|0", CollectSummary(insufficient));
            log.Check("fish.capacity.destinationUntouched", "true", B(small[0] == sentinel && small[1] == sentinel && small[2] == sentinel));
            EntityDue[] exact = new EntityDue[5];
            DueCollectResult complete = book.DrainDue(exact);
            log.Check("fish.capacity.exactComplete", "Complete|5|5|0|50|0", CollectSummary(complete));
            log.Check("fish.capacity.retryAllEntities", "10/1@50/m60,11/1@50/m61,12/1@50/m62,13/1@50/m63,14/1@50/m64", Keys(exact, complete.Written));
            bool revisionsOk = true;
            for (int i = 0; i < 5; i++)
            {
                revisionsOk &= RevisionMatches(exact, complete.Written, 10 + i, 1, armed[i].AppointmentRevision);
            }
            log.Check("fish.capacity.revisionsPreserved", "true", B(revisionsOk));
            DueCollectResult empty = book.DrainDue(buffer);
            log.Check("fish.capacity.noDuplicate", "Complete|0|0|0|50|0", CollectSummary(empty));
        }
    }

    private static void SchedulerCapacity(CheckLog log, string fault)
    {
        using (Subject book = new Subject(world, 2, 0, fault))
        {
            EntityHandle x = new EntityHandle(world, 20, 1);
            EntityHandle y = new EntityHandle(world, 21, 1);
            EntityHandle z = new EntityHandle(world, 22, 1);
            var scheduler = book.Scheduler;
            var wheel = book.Wheel;
            DueUpdateResult ax = book.Arm(x, 1, 80);
            DueUpdateResult ay = book.Arm(y, 2, 90);
            int xSlot = FindSlot(wheel, 80);
            int ySlot = FindSlot(wheel, 90);
            log.Check("fish.schedulerCapacity.full", "2|2|2", book.Capacity + "|" + wheel.Capacity + "|" + wheel.Count);
            DueUpdateResult az = book.Arm(z, 3, 100);
            log.Check("fish.schedulerCapacity.firstTwo", "Scheduled|Scheduled", ax.Status + "|" + ay.Status);
            log.Check("fish.schedulerCapacity.thirdScheduled", "Scheduled|22/1|m3|d100|ticket", UpdateSummary(az));
            log.Check("fish.schedulerCapacity.grown", "2|4|3|3|0|true",
                book.Capacity + "|" + wheel.Capacity + "|" + wheel.Count + "|" + book.AppointmentCount + "|"
                + book.NowTick + "|" + B(book.Scheduler == scheduler && book.Wheel == wheel));
            int zSlot = FindSlot(wheel, 100);
            log.Check("fish.schedulerCapacity.nativeSlots", "true",
                B(xSlot >= 0 && ySlot >= 0 && zSlot >= 0 && xSlot != ySlot && xSlot != zSlot && ySlot != zSlot
                    && FindSlot(wheel, 80) == xSlot && FindSlot(wheel, 90) == ySlot));
            EntityAppointment first = ax.Appointment;
            EntityAppointment second = ay.Appointment;
            EntityAppointment third = az.Appointment;
            log.Check("fish.schedulerCapacity.distinctTickets", "true",
                B(first.HasProviderTicket && second.HasProviderTicket && third.HasProviderTicket
                    && first.Ticket != second.Ticket && first.Ticket != third.Ticket && second.Ticket != third.Ticket
                    && first.AppointmentRevision > 0 && second.AppointmentRevision > first.AppointmentRevision
                    && third.AppointmentRevision > second.AppointmentRevision));
            log.Check("fish.schedulerCapacity.allHeld", "true|true|true",
                B(Holds(book, x, first, 1, 80)) + "|" + B(Holds(book, y, second, 2, 90)) + "|" + B(Holds(book, z, third, 3, 100)));
            DueUpdateResult cancel = book.Cancel(x);
            log.Check("fish.schedulerCapacity.cancelFrees", "Canceled|default:true", StatusSummary(cancel));
            log.Check("fish.schedulerCapacity.onlyXRemoved", "2|2|false|true|true",
                wheel.Count + "|" + book.AppointmentCount + "|" + B(HasAppointment(book, x)) + "|"
                + B(Holds(book, y, second, 2, 90)) + "|" + B(Holds(book, z, third, 3, 100)));
            DueUpdateResult retry = book.Arm(z, 3, 100);
            log.Check("fish.schedulerCapacity.retryUnchanged", "Unchanged|22/1|m3|d100|ticket", UpdateSummary(retry));
            log.Check("fish.schedulerCapacity.retrySameTicket", "true",
                B(retry.Appointment == third && Holds(book, z, third, 3, 100)));
            EntityDue[] buffer = new EntityDue[4];
            book.AdvanceTo(89);
            log.Check("fish.schedulerCapacity.t89.none", "Complete|0|0|0|89|0", CollectSummary(book.DrainDue(buffer)));
            book.AdvanceTo(90);
            DueCollectResult at90 = book.DrainDue(buffer);
            log.Check("fish.schedulerCapacity.yFires", "21/1@90/m2", Keys(buffer, at90.Written));
            log.Check("fish.schedulerCapacity.yReceipt", "Complete|1|1|0|90|0|true",
                CollectSummary(at90) + "|" + B(at90.Written == 1
                    && buffer[0] == new EntityDue(y, 2, second.AppointmentRevision, 90)));
            log.Check("fish.schedulerCapacity.zStillHeld", "1|true",
                book.AppointmentCount + "|" + B(Holds(book, z, third, 3, 100)));
            book.AdvanceTo(99);
            log.Check("fish.schedulerCapacity.t99.none", "Complete|0|0|0|99|0", CollectSummary(book.DrainDue(buffer)));
            book.AdvanceTo(100);
            DueCollectResult at100 = book.DrainDue(buffer);
            log.Check("fish.schedulerCapacity.zFires", "22/1@100/m3", Keys(buffer, at100.Written));
            log.Check("fish.schedulerCapacity.zReceipt", "Complete|1|1|0|100|0|true",
                CollectSummary(at100) + "|" + B(at100.Written == 1
                    && buffer[0] == new EntityDue(z, 3, third.AppointmentRevision, 100)));
            log.Check("fish.schedulerCapacity.empty", "Complete|0|0|0|100|0|0|0|true",
                CollectSummary(book.DrainDue(buffer)) + "|" + book.AppointmentCount + "|" + wheel.Count + "|"
                + B(book.Scheduler == scheduler && book.Wheel == wheel));
        }
    }

    private static void BacklogJump(CheckLog log, string fault)
    {
        using (Subject book = new Subject(world, 8, 0, fault))
        {
            EntityHandle a = new EntityHandle(world, 30, 1);
            EntityHandle b = new EntityHandle(world, 31, 1);
            EntityHandle c = new EntityHandle(world, 32, 1);
            DueUpdateResult aa = book.Arm(a, 1, 30);
            DueUpdateResult ab = book.Arm(b, 2, 70);
            DueUpdateResult ac = book.Arm(c, 3, 110);
            log.Check("fish.backlog.arms", "Scheduled|Scheduled|Scheduled", aa.Status + "|" + ab.Status + "|" + ac.Status);
            EntityDue[] buffer = new EntityDue[8];
            book.AdvanceTo(250);
            DueCollectResult all = book.DrainDue(buffer);
            log.Check("fish.backlog.result", "Complete|3|3|0|250|0", CollectSummary(all));
            log.Check("fish.backlog.originalDuePreserved", "30/1@30/m1,31/1@70/m2,32/1@110/m3", Keys(buffer, all.Written));
            log.Check("fish.backlog.revisionsKept", "true|true|true",
                B(RevisionMatches(buffer, all.Written, 30, 1, aa.Appointment.AppointmentRevision)) + "|"
                + B(RevisionMatches(buffer, all.Written, 31, 1, ab.Appointment.AppointmentRevision)) + "|"
                + B(RevisionMatches(buffer, all.Written, 32, 1, ac.Appointment.AppointmentRevision)));
            log.Check("fish.backlog.repeatEmpty", "Complete|0|0|0|250|0", CollectSummary(book.DrainDue(buffer)));
            EntityHandle d = new EntityHandle(world, 33, 1);
            DueUpdateResult ad = book.Arm(d, 4, 300);
            log.Check("fish.backlog.laterArm", "Scheduled|33/1|m4|d300|ticket", UpdateSummary(ad));
            book.AdvanceTo(299);
            log.Check("fish.backlog.t299.none", "Complete|0|0|0|299|0", CollectSummary(book.DrainDue(buffer)));
            book.AdvanceTo(300);
            log.Check("fish.backlog.laterOnly", "33/1@300/m4", Keys(buffer, book.DrainDue(buffer).Written));
        }
    }

    private static void SameTickPeak(CheckLog log, string fault)
    {
        using (Subject book = new Subject(world, 40, 0, fault))
        {
            EntityAppointment[] armed = new EntityAppointment[36];
            for (int i = 0; i < 36; i++)
            {
                EntityHandle handle = new EntityHandle(world, 40 + i, 1);
                DueUpdateResult result = book.Arm(handle, 200 + i, 50);
                armed[i] = result.Appointment;
                if (result.Status != DueUpdateStatus.Scheduled)
                {
                    log.Check("fish.peak.arm." + i, "Scheduled", result.Status.ToString());
                }
            }
            EntityDue[] buffer = new EntityDue[36];
            book.AdvanceTo(49);
            log.Check("fish.peak.t49.none", "Complete|0|0|0|49|0", CollectSummary(book.DrainDue(buffer)));
            book.AdvanceTo(50);
            DueCollectResult due = book.DrainDue(buffer);
            log.Check("fish.peak.result", "Complete|36|36|0|50|0", CollectSummary(due));
            bool allMatch = due.Written == 36;
            for (int i = 0; i < 36 && allMatch; i++)
            {
                allMatch &= RevisionMatches(buffer, due.Written, 40 + i, 1, armed[i].AppointmentRevision)
                    && MatchTick(buffer, due.Written, 40 + i, 1, 50);
            }
            log.Check("fish.peak.allPreserved", "true", B(allMatch));
            log.Check("fish.peak.repeatEmpty", "Complete|0|0|0|50|0", CollectSummary(book.DrainDue(buffer)));
        }
    }

    private static void GrowthAndPending(CheckLog log, string fault)
    {
        EntityHandle p = new EntityHandle(world, 80, 1);
        EntityHandle q = new EntityHandle(world, 81, 1);
        EntityHandle r = new EntityHandle(world, 82, 1);
        using (Subject book = new Subject(world, 2, 0, fault))
        {
            var scheduler = book.Scheduler;
            var wheel = book.Wheel;
            DueUpdateResult ap = book.Arm(p, 81, 80);
            DueUpdateResult aq = book.Arm(q, 82, 90);
            DueUpdateResult ar = book.Arm(r, 83, 200);
            log.Check("fish.fallback.futureArms", "Scheduled|Scheduled|Scheduled", ap.Status + "|" + aq.Status + "|" + ar.Status);
            long revP = ap.Appointment.AppointmentRevision;
            long revQ = aq.Appointment.AppointmentRevision;
            log.Check("fish.growth.futureTickets", "true|true|true",
                B(Holds(book, p, ap.Appointment, 81, 80)) + "|" + B(Holds(book, q, aq.Appointment, 82, 90))
                + "|" + B(Holds(book, r, ar.Appointment, 83, 200)));
            EntityDue[] one = new EntityDue[1];
            book.AdvanceTo(100);
            DueCollectResult pending = book.DrainDue(one);
            log.Check("fish.fallback.pendingCapacity", "InsufficientCapacity|2|0|2|100|0", CollectSummary(pending));
            DueUpdateResult retry = book.Arm(r, 83, 200);
            log.Check("fish.growth.pendingState", "100|1|4|1|Unchanged",
                book.NowTick + "|" + book.AppointmentCount + "|" + wheel.Capacity + "|" + wheel.Count + "|" + retry.Status);
            log.Check("fish.growth.sameProvider", "true",
                B(book.Scheduler == scheduler && book.Wheel == wheel && book.ProviderKind == DeadlineProviderKind.FishMMO));
            bool hasR = book.TryGetAppointment(r, out EntityAppointment currentR);
            log.Check("fish.growth.originalTicket", "true",
                B(hasR && currentR.HasProviderTicket && currentR == ar.Appointment && retry.Appointment == ar.Appointment));
            log.Check("fish.fallback.futureDueUnchanged", "83|200", currentR.MotionRevision + "|" + currentR.DueTick);
            EntityDue[] buffer = new EntityDue[8];
            book.AdvanceTo(150);
            DueCollectResult retained = book.DrainDue(buffer);
            log.Check("fish.fallback.pendingResult", "Complete|2|2|0|150|0", CollectSummary(retained));
            log.Check("fish.fallback.pendingPreserved", "80/1@80/m81,81/1@90/m82", Keys(buffer, retained.Written));
            log.Check("fish.fallback.pendingRevisions", "true|true",
                B(RevisionMatches(buffer, retained.Written, 80, 1, revP)) + "|" + B(RevisionMatches(buffer, retained.Written, 81, 1, revQ)));
            book.AdvanceTo(199);
            log.Check("fish.fallback.t199.none", "Complete|0|0|0|199|0", CollectSummary(book.DrainDue(buffer)));
            book.AdvanceTo(200);
            DueCollectResult rDue = book.DrainDue(buffer);
            log.Check("fish.fallback.futureFires", "82/1@200/m83", Keys(buffer, rDue.Written));
            log.Check("fish.fallback.futureRevision", "true", B(rDue.Written == 1 && buffer[0].AppointmentRevision == currentR.AppointmentRevision));
            log.Check("fish.fallback.futureRepeat", "Complete|0|0|0|200|0", CollectSummary(book.DrainDue(buffer)));
        }
    }

    private static void RearmAtDue(CheckLog log, string fault)
    {
        using (Subject book = new Subject(world, 2, 0, fault))
        {
            var scheduler = book.Scheduler;
            var wheel = book.Wheel;
            EntityHandle u = new EntityHandle(world, 90, 1);
            EntityHandle v = new EntityHandle(world, 91, 1);
            DueUpdateResult au = book.Arm(u, 91, 150);
            DueUpdateResult av = book.Arm(v, 92, 250);
            log.Check("fish.fallback.overdueArms", "Scheduled|Scheduled", au.Status + "|" + av.Status);
            long revU = au.Appointment.AppointmentRevision;
            long revV = av.Appointment.AppointmentRevision;
            var ticketV = av.Appointment.Ticket;
            book.AdvanceTo(150);
            DueUpdateResult cancel = book.Cancel(v);
            DueUpdateResult rearm = book.Arm(v, 92, 250);
            log.Check("fish.rearm.atDue", "150|2|Canceled|Scheduled|true",
                book.NowTick + "|" + book.AppointmentCount + "|" + cancel.Status + "|" + rearm.Status
                + "|" + B(Holds(book, u, au.Appointment, 91, 150)));
            log.Check("fish.rearm.sameProvider", "true",
                B(book.Scheduler == scheduler && book.Wheel == wheel && book.ProviderKind == DeadlineProviderKind.FishMMO));
            EntityDue[] buffer = new EntityDue[4];
            DueCollectResult immediate = book.DrainDue(buffer);
            bool hasV = book.TryGetAppointment(v, out EntityAppointment currentV);
            log.Check("fish.fallback.overdueFutureIntact", "false|true|92|250",
                B(HasAppointment(book, u)) + "|" + B(hasV) + "|" + currentV.MotionRevision + "|" + currentV.DueTick);
            log.Check("fish.fallback.overdueFutureTicket", "true|true",
                B(hasV && av.Appointment.HasProviderTicket && currentV.HasProviderTicket && currentV.Ticket != ticketV)
                + "|" + B(hasV && currentV == rearm.Appointment && currentV.AppointmentRevision > revV));
            log.Check("fish.fallback.overdueResult", "Complete|1|1|0|150|0", CollectSummary(immediate));
            log.Check("fish.fallback.overdueDeliveredAtNow", "90/1@150/m91", Keys(buffer, immediate.Written));
            log.Check("fish.rearm.originalDueRevision", "150|true",
                (immediate.Written == 1 ? buffer[0].DueTick.ToString() : "missing") + "|" + B(immediate.Written == 1 && buffer[0] == new EntityDue(u, 91, revU, 150) && revU > 0));
            book.AdvanceTo(249);
            log.Check("fish.fallback.overdue.t249.none", "Complete|0|0|0|249|0", CollectSummary(book.DrainDue(buffer)));
            book.AdvanceTo(250);
            DueCollectResult vDue = book.DrainDue(buffer);
            log.Check("fish.fallback.overdue.vFires", "91/1@250/m92", Keys(buffer, vDue.Written));
            log.Check("fish.rearm.vReceipt", "Complete|1|1|0|250|0|true",
                CollectSummary(vDue) + "|" + B(vDue.Written == 1
                    && buffer[0] == new EntityDue(v, 92, rearm.Appointment.AppointmentRevision, 250)));
            log.Check("fish.fallback.overdue.noRepeat", "Complete|0|0|0|250|0", CollectSummary(book.DrainDue(buffer)));
        }
    }

    private static void A09NextCheckBoundary(CheckLog log, string fault)
    {
        BoundaryResult subTick = BoundaryPredictor.Predict(Sub499Request());
        log.Check("fish.a09.sub499", "true|499|499", B(subTick.IsProven) + "|" + subTick.NextCheckTick + "|" + subTick.EffectiveHorizonTicks);
        BoundaryResult hole = BoundaryPredictor.Predict(Hole79Request());
        log.Check("fish.a09.hole79", "true|79|79", B(hole.IsProven) + "|" + hole.NextCheckTick + "|" + hole.EffectiveHorizonTicks);
        using (Subject book = new Subject(world, 8, 0, fault))
        {
            EntityHandle a = new EntityHandle(world, 40, 1);
            EntityHandle b = new EntityHandle(world, 41, 1);
            DueUpdateResult armA = book.Arm(a, 71, subTick);
            DueUpdateResult armB = book.Arm(b, 72, hole);
            log.Check("fish.a09.arm499", "Scheduled|40/1|m71|d499|ticket", UpdateSummary(armA));
            log.Check("fish.a09.arm79", "Scheduled|41/1|m72|d79|ticket", UpdateSummary(armB));
            EntityDue[] buffer = new EntityDue[4];
            book.AdvanceTo(78);
            log.Check("fish.a09.t78.none", "Complete|0|0|0|78|0", CollectSummary(book.DrainDue(buffer)));
            book.AdvanceTo(79);
            DueCollectResult at79 = book.DrainDue(buffer);
            log.Check("fish.a09.t79.fires", "41/1@79/m72", Keys(buffer, at79.Written));
            log.Check("fish.a09.aStillHeld", "true", B(HasAppointment(book, a)));
            book.AdvanceTo(498);
            log.Check("fish.a09.t498.none", "Complete|0|0|0|498|0", CollectSummary(book.DrainDue(buffer)));
            book.AdvanceTo(499);
            DueCollectResult at499 = book.DrainDue(buffer);
            log.Check("fish.a09.t499.fires", "40/1@499/m71", Keys(buffer, at499.Written));
            log.Check("fish.a09.noRepeat", "Complete|0|0|0|499|0", CollectSummary(book.DrainDue(buffer)));
        }
    }

    private static BoundaryRequest Sub499Request()
    {
        double justFaster = 2000000000.0 / 1999999999.0;
        HashSet<BakedCell> cells = new HashSet<BakedCell>();
        cells.Add(new BakedCell(-1, -1));
        cells.Add(new BakedCell(-1, 0));
        cells.Add(new BakedCell(0, -1));
        cells.Add(new BakedCell(0, 0));
        return new BoundaryRequest(
            0,
            1000,
            new Position(0, 0, 0),
            Rotation.Identity,
            new ShapeConfig(ShapeKind.Box, default, new Position(1, 1, 1), 0, 0),
            new MotionPlan(new Position(justFaster, 0, 0), 100000, 1, MotionTrust.GuaranteedLinear),
            1.0,
            cells,
            2000,
            RegionLimits.None);
    }

    private static BoundaryRequest Hole79Request()
    {
        HashSet<BakedCell> cells = new HashSet<BakedCell>();
        cells.Add(new BakedCell(0, -1));
        cells.Add(new BakedCell(0, 0));
        cells.Add(new BakedCell(1, -1));
        return new BoundaryRequest(
            0,
            1000,
            new Position(7.2, 0, 0),
            Rotation.Identity,
            new ShapeConfig(ShapeKind.Box, default, new Position(0.8, 1, 1), 0, 0),
            new MotionPlan(new Position(5, 0, 0), 100000, 1, MotionTrust.GuaranteedLinear),
            8.0,
            cells,
            200,
            RegionLimits.None);
    }

    private static string B(bool value)
    {
        return value ? "true" : "false";
    }

    private static bool HasAppointment(Subject book, EntityHandle entity)
    {
        EntityAppointment ignored;
        return book.TryGetAppointment(entity, out ignored);
    }

    // 只读原轮上的实际期限，独立定位三个实体的物理槽，不假定空闲槽的分配顺序。
    private static int FindSlot(TimerWheel wheel, uint dueTick)
    {
        for (int slot = 0; slot < wheel.Capacity; slot++)
        {
            if (wheel.TryGetDue(slot, out uint due) && due == dueTick)
            {
                return slot;
            }
        }
        return -1;
    }

    private static bool Holds(Subject book, EntityHandle entity, EntityAppointment original, long motion, long due)
    {
        return original.Entity == entity && original.MotionRevision == motion && original.DueTick == due
            && original.HasProviderTicket && book.TryGetAppointment(entity, out EntityAppointment held) && held == original;
    }

    private static bool SameAppointment(Subject book, EntityHandle entity, long revision, long dueTick)
    {
        EntityAppointment appointment;
        return book.TryGetAppointment(entity, out appointment)
            && appointment.AppointmentRevision == revision
            && appointment.DueTick == dueTick;
    }

    private static string CurrentCore(Subject book, EntityHandle entity)
    {
        EntityAppointment appointment;
        if (!book.TryGetAppointment(entity, out appointment))
        {
            return "missing";
        }
        return appointment.Entity.Slot + "/" + appointment.Entity.Generation + "|m" + appointment.MotionRevision
            + "|d" + appointment.DueTick + "|" + (appointment.HasProviderTicket ? "ticket" : "none");
    }

    private static string UpdateSummary(DueUpdateResult result)
    {
        if (result.Appointment == default)
        {
            return result.Status + "|default";
        }
        return result.Status + "|" + result.Appointment.Entity.Slot + "/" + result.Appointment.Entity.Generation
            + "|m" + result.Appointment.MotionRevision + "|d" + result.Appointment.DueTick
            + "|" + (result.Appointment.HasProviderTicket ? "ticket" : "none");
    }

    private static string StatusSummary(DueUpdateResult result)
    {
        return result.Status + "|default:" + B(result.Appointment == default);
    }

    private static string CollectSummary(DueCollectResult result)
    {
        return result.Status + "|" + result.Required + "|" + result.Written + "|" + result.Remaining
            + "|" + result.NowTick + "|" + result.RejectedDue;
    }

    private static string ItemKey(EntityDue item)
    {
        return item.Entity.Slot + "/" + item.Entity.Generation + "@" + item.DueTick + "/m" + item.MotionRevision;
    }

    private static string Keys(EntityDue[] items, int count)
    {
        List<string> keys = new List<string>();
        for (int i = 0; i < count && i < items.Length; i++)
        {
            keys.Add(ItemKey(items[i]));
        }
        keys.Sort(StringComparer.Ordinal);
        return string.Join(",", keys);
    }

    private static bool RevisionMatches(EntityDue[] items, int count, int slot, long generation, long revision)
    {
        for (int i = 0; i < count && i < items.Length; i++)
        {
            if (items[i].Entity.Slot == slot && items[i].Entity.Generation == generation)
            {
                return items[i].AppointmentRevision == revision;
            }
        }
        return false;
    }

    private static bool MatchTick(EntityDue[] items, int count, int slot, long generation, long dueTick)
    {
        for (int i = 0; i < count && i < items.Length; i++)
        {
            if (items[i].Entity.Slot == slot && items[i].Entity.Generation == generation)
            {
                return items[i].DueTick == dueTick;
            }
        }
        return false;
    }
}
