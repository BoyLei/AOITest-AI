using System;
using System.Collections.Generic;
using AOITest.Research.Deadlines;
using WorldSpatial.V1.Contracts;
using WorldSpatial.V1.Deadline;
using WorldSpatial.V1.Deadline.EntityDue;
using WorldSpatial.V1.Prediction.Boundaries;

/// <summary>作者的逐实体到期、撤签重签、静止唤醒与参考回退正反自测；不替代独立测试，失败退出非零。</summary>
internal static class Program
{
    private static readonly WorldSession world = new WorldSession(11, 7);
    private static int checks;

    private static void Expect(bool condition, string label)
    {
        if (!condition)
        {
            throw new InvalidOperationException("FAIL " + label);
        }

        checks++;
    }

    private static void ExpectThrows<TException>(Action action, string label)
        where TException : Exception
    {
        try
        {
            action();
        }
        catch (TException)
        {
            checks++;
            return;
        }

        throw new InvalidOperationException("FAIL expected " + typeof(TException).Name + " " + label);
    }

    private static EntityHandle Handle(int slot, long generation)
    {
        return new EntityHandle(world, slot, generation);
    }

    private static List<EntityDue> Drain(EntityDueBook book, string label, int capacity = 32)
    {
        EntityDue[] buffer = new EntityDue[capacity];
        EntityDue sentinel = new EntityDue(new EntityHandle(new WorldSession(-1, -1), -1, 0), -1, -1, -1);
        Array.Fill(buffer, sentinel);
        DueCollectResult result = book.DrainDue(buffer);
        Expect(result.Status == DueCollectStatus.Complete, label + " complete");
        Expect(result.Written == result.Required && result.Remaining == 0, label + " counts");
        Expect(result.NowTick == book.NowTick, label + " now");
        List<EntityDue> items = new List<EntityDue>();
        for (int i = 0; i < result.Written; i++)
        {
            items.Add(buffer[i]);
        }

        for (int i = result.Written; i < buffer.Length; i++)
        {
            Expect(buffer[i] == sentinel, label + " tail untouched");
        }

        return items;
    }

    private static void ExpectOnly(List<EntityDue> items, string label, EntityHandle expected, long dueTick, long motionRevision, long appointmentRevision)
    {
        Expect(items.Count == 1, label + " count");
        Expect(items[0].Entity == expected && items[0].DueTick == dueTick &&
            items[0].MotionRevision == motionRevision && items[0].AppointmentRevision == appointmentRevision,
            label + " fields");
    }

    private static void ExpectHandleSet(List<EntityDue> items, string label, params EntityHandle[] expected)
    {
        HashSet<EntityHandle> actual = new HashSet<EntityHandle>();
        for (int i = 0; i < items.Count; i++)
        {
            Expect(actual.Add(items[i].Entity), label + " duplicate");
        }

        Expect(actual.Count == items.Count && actual.SetEquals(new HashSet<EntityHandle>(expected)), label + " set");
    }

    private static void M06TSingle(DeadlineProviderKind provider)
    {
        string label = provider.ToString();
        using (EntityDueBook book = new EntityDueBook(world, provider, 16, 0))
        {
            Expect(book.Owner == world && book.ProviderKind == provider && book.Capacity == 16 && book.NowTick == 0, label + " init");
            Expect(book.ProviderId == DeadlineProviders.GetProviderId(provider), label + " provider id");
            EntityHandle a = Handle(0, 1);
            EntityHandle b = Handle(1, 1);

            DueUpdateResult armA = book.Arm(a, 1, 80);
            Expect(armA.Status == DueUpdateStatus.Scheduled && armA.Appointment.DueTick == 80 && armA.Appointment.MotionRevision == 1, label + " arm a");
            Expect(armA.Appointment.HasProviderTicket && book.TryGetAppointment(a, out EntityAppointment a1) && a1 == armA.Appointment, label + " a stored");
            DueUpdateResult armB = book.Arm(b, 1, 200);
            Expect(armB.Status == DueUpdateStatus.Scheduled && armB.Appointment.DueTick == 200, label + " arm b");
            Expect(book.AppointmentCount == 2, label + " two appointments");

            book.AdvanceTo(80);
            List<EntityDue> at80 = Drain(book, label + " t80");
            ExpectOnly(at80, label + " only a at 80", a, 80, 1, armA.Appointment.AppointmentRevision);
            Expect(!book.TryGetAppointment(a, out _) && book.TryGetAppointment(b, out _), label + " a consumed b live");
            Expect(book.RejectedDue == 0, label + " no rejects at 80");

            DueUpdateResult rearmA = book.Arm(a, 2, 260);
            Expect(rearmA.Status == DueUpdateStatus.Scheduled && rearmA.Appointment.AppointmentRevision > armA.Appointment.AppointmentRevision, label + " rearm a 260");
            book.AdvanceTo(100);
            Expect(Drain(book, label + " t100").Count == 0, label + " t100 empty");
            book.AdvanceTo(200);
            List<EntityDue> at200 = Drain(book, label + " t200");
            ExpectOnly(at200, label + " only b at 200", b, 200, 1, armB.Appointment.AppointmentRevision);
            book.AdvanceTo(260);
            List<EntityDue> at260 = Drain(book, label + " t260");
            ExpectOnly(at260, label + " a new at 260", a, 260, 2, rearmA.Appointment.AppointmentRevision);

            DueUpdateResult peakA = book.Arm(a, 3, 300);
            DueUpdateResult peakB = book.Arm(b, 2, 300);
            book.AdvanceTo(300);
            List<EntityDue> at300 = Drain(book, label + " t300");
            ExpectHandleSet(at300, label + " same tick peak", a, b);
            foreach (EntityDue item in at300)
            {
                if (item.Entity == a)
                {
                    Expect(item.MotionRevision == 3 && item.AppointmentRevision == peakA.Appointment.AppointmentRevision, label + " peak a fields");
                }
                else
                {
                    Expect(item.Entity == b && item.MotionRevision == 2 && item.AppointmentRevision == peakB.Appointment.AppointmentRevision, label + " peak b fields");
                }
            }

            Expect(Drain(book, label + " t300 second").Count == 0, label + " drained once");
        }
    }

    private static void SameTickCapacityAndImmediate()
    {
        using (EntityDueBook book = new EntityDueBook(world, DeadlineProviderKind.Reference, 16, 0))
        {
            EntityHandle[] handles = new EntityHandle[5];
            for (int i = 0; i < handles.Length; i++)
            {
                handles[i] = Handle(i, 1);
                Expect(book.Arm(handles[i], 1, 100).Status == DueUpdateStatus.Scheduled, "peak arm " + i);
            }

            book.AdvanceTo(100);
            EntityDue sentinel = new EntityDue(new EntityHandle(new WorldSession(-1, -1), -1, 0), -1, -1, -1);
            EntityDue[] small = new EntityDue[2];
            Array.Fill(small, sentinel);
            DueCollectResult shortResult = book.DrainDue(small);
            Expect(shortResult.Status == DueCollectStatus.InsufficientCapacity, "insufficient status");
            Expect(shortResult.Required == 5 && shortResult.Written == 0 && shortResult.Remaining == 5, "insufficient counts");
            Expect(small[0] == sentinel && small[1] == sentinel, "insufficient buffer untouched");
            Expect(book.AppointmentCount == 0 && book.RejectedDue == 0, "pending due retained without live ticket");

            EntityDue[] three = new EntityDue[3];
            Array.Fill(three, sentinel);
            DueCollectResult stillShort = book.DrainDue(three);
            Expect(stillShort.Status == DueCollectStatus.InsufficientCapacity && stillShort.Required == 5 && stillShort.Written == 0, "still short");
            EntityDue[] exact = new EntityDue[5];
            DueCollectResult full = book.DrainDue(exact);
            Expect(full.Status == DueCollectStatus.Complete && full.Required == 5 && full.Written == 5 && full.Remaining == 0, "peak full");
            ExpectHandleSet(new List<EntityDue>(exact), "peak all five", handles);
            Expect(Drain(book, "peak after complete").Count == 0, "peak no duplicate");

            EntityHandle immediate = Handle(10, 1);
            DueUpdateResult sameTickArm = book.Arm(immediate, 1, 100);
            Expect(sameTickArm.Status == DueUpdateStatus.Scheduled && !sameTickArm.Appointment.HasProviderTicket, "arm due now immediate");
            List<EntityDue> immediateDue = Drain(book, "immediate due now");
            ExpectOnly(immediateDue, "immediate item", immediate, 100, 1, sameTickArm.Appointment.AppointmentRevision);

            EntityHandle overdue = Handle(11, 1);
            DueUpdateResult overdueArm = book.Arm(overdue, 1, 50);
            Expect(overdueArm.Status == DueUpdateStatus.Scheduled && !overdueArm.Appointment.HasProviderTicket, "arm overdue immediate");
            List<EntityDue> overdueDue = Drain(book, "overdue due");
            ExpectOnly(overdueDue, "overdue item keeps tick", overdue, 50, 1, overdueArm.Appointment.AppointmentRevision);
        }
    }

    private static void CancelResignAndMotionRevisions()
    {
        using (EntityDueBook book = new EntityDueBook(world, DeadlineProviderKind.Reference, 16, 0))
        {
            EntityHandle a = Handle(0, 1);
            DueUpdateResult first = book.Arm(a, 2, 80);
            Expect(first.Status == DueUpdateStatus.Scheduled, "rev setup");
            DueUpdateResult staleMotion = book.Arm(a, 1, 50);
            Expect(staleMotion.Status == DueUpdateStatus.StaleMotion && staleMotion.Appointment == first.Appointment, "stale motion rejected");
            DueUpdateResult unchangedLater = book.Arm(a, 2, 100);
            Expect(unchangedLater.Status == DueUpdateStatus.Unchanged && unchangedLater.Appointment == first.Appointment, "same motion cannot extend");
            Expect(book.TryGetAppointment(a, out EntityAppointment beforeTighten) && beforeTighten == first.Appointment, "unchanged keeps ticket");
            DueUpdateResult tightened = book.Arm(a, 2, 60);
            Expect(tightened.Status == DueUpdateStatus.Rescheduled && tightened.Appointment.DueTick == 60, "same motion can tighten");
            Expect(tightened.Appointment.AppointmentRevision > first.Appointment.AppointmentRevision, "tighten new appt revision");
            Expect(tightened.Appointment.Ticket != first.Appointment.Ticket && tightened.Appointment.HasProviderTicket, "tighten new ticket");

            book.AdvanceTo(60);
            List<EntityDue> at60 = Drain(book, "tightened at 60");
            ExpectOnly(at60, "tightened item", a, 60, 2, tightened.Appointment.AppointmentRevision);
            book.AdvanceTo(80);
            Expect(Drain(book, "old 80 invalid").Count == 0, "old ticket not fired at 80");

            DueUpdateResult rearm = book.Arm(a, 3, 120);
            Expect(rearm.Status == DueUpdateStatus.Scheduled && rearm.Appointment.DueTick == 120, "fresh arm after consume");
            DueUpdateResult sameRevLater = book.Arm(a, 3, 200);
            Expect(sameRevLater.Status == DueUpdateStatus.Unchanged && sameRevLater.Appointment.DueTick == 120, "same motion keep earlier due");
            DueUpdateResult newMotionLater = book.Arm(a, 4, 150);
            Expect(newMotionLater.Status == DueUpdateStatus.Rescheduled && newMotionLater.Appointment.DueTick == 150, "new motion may resign later");
            Expect(newMotionLater.Appointment.Ticket != rearm.Appointment.Ticket, "new motion new ticket");
            book.AdvanceTo(120);
            Expect(Drain(book, "old 120 invalid").Count == 0, "resign old 120 not fired");
            book.AdvanceTo(150);
            List<EntityDue> at150 = Drain(book, "new 150");
            ExpectOnly(at150, "new motion item", a, 150, 4, newMotionLater.Appointment.AppointmentRevision);

            EntityHandle b = Handle(1, 1);
            DueUpdateResult armed = book.Arm(b, 1, 200);
            DueUpdateResult canceled = book.Cancel(b);
            Expect(canceled.Status == DueUpdateStatus.Canceled && !book.TryGetAppointment(b, out _), "cancel clears");
            Expect(book.Cancel(b).Status == DueUpdateStatus.NotFound, "cancel twice not found");
            Expect(book.AppointmentCount == 0, "cancel count");
            book.AdvanceTo(200);
            Expect(Drain(book, "canceled ticket not fired").Count == 0, "canceled ticket silent");
            DueUpdateResult rebornAfterCancel = book.Arm(b, 2, 210);
            Expect(rebornAfterCancel.Status == DueUpdateStatus.Scheduled && rebornAfterCancel.Appointment.AppointmentRevision > armed.Appointment.AppointmentRevision, "rearm after cancel new revision");
            book.AdvanceTo(210);
            ExpectOnly(Drain(book, "rearm after cancel"), "rearm after cancel item", b, 210, 2, rebornAfterCancel.Appointment.AppointmentRevision);

            EntityHandle c = Handle(2, 1);
            DueUpdateResult cFirst = book.Arm(c, 1, 260);
            Expect(book.Cancel(c).Status == DueUpdateStatus.Canceled, "cancel c before due");
            DueUpdateResult cRetry = book.Arm(c, 1, 240);
            Expect(cRetry.Status == DueUpdateStatus.Scheduled && cRetry.Appointment.AppointmentRevision > cFirst.Appointment.AppointmentRevision, "rearm same motion after cancel");
            book.AdvanceTo(240);
            ExpectOnly(Drain(book, "c rearm at 240"), "c rearm item", c, 240, 1, cRetry.Appointment.AppointmentRevision);
            book.AdvanceTo(260);
            Expect(Drain(book, "c old 260 invalid").Count == 0, "c old ticket silent");
        }
    }

    private static void CrossSessionRebirthAndParking()
    {
        using (EntityDueBook book = new EntityDueBook(world, DeadlineProviderKind.Reference, 16, 0))
        {
            EntityHandle foreign = new EntityHandle(new WorldSession(99, 7), 0, 1);
            Expect(book.Arm(foreign, 1, 20).Status == DueUpdateStatus.InvalidHandle, "foreign arm rejected");
            Expect(book.Cancel(foreign).Status == DueUpdateStatus.InvalidHandle, "foreign cancel rejected");
            Expect(book.Park(foreign).Status == DueUpdateStatus.InvalidHandle, "foreign park rejected");
            Expect(book.AppointmentCount == 0, "foreign no state");

            EntityHandle gen1 = Handle(0, 1);
            DueUpdateResult first = book.Arm(gen1, 1, 80);
            Expect(first.Status == DueUpdateStatus.Scheduled, "gen1 armed");
            Expect(book.Cancel(foreign).Status == DueUpdateStatus.InvalidHandle, "foreign cannot cancel same slot");

            EntityHandle gen2 = Handle(0, 2);
            DueUpdateResult second = book.Arm(gen2, 1, 100);
            Expect(second.Status == DueUpdateStatus.Scheduled && second.Appointment.DueTick == 100, "gen2 rebirth scheduled");
            Expect(book.AppointmentCount == 1 && !book.TryGetAppointment(gen1, out _), "gen1 retired");
            Expect(book.TryGetAppointment(gen2, out EntityAppointment gen2Before) && gen2Before == second.Appointment, "gen2 live");
            Expect(book.Cancel(gen1).Status == DueUpdateStatus.StaleGeneration, "stale cancel rejected");
            Expect(book.Arm(gen1, 9, 50).Status == DueUpdateStatus.StaleGeneration, "stale arm rejected");
            Expect(book.Park(gen1).Status == DueUpdateStatus.StaleGeneration, "stale park rejected");
            Expect(book.TryGetAppointment(gen2, out EntityAppointment gen2After) && gen2After == gen2Before, "gen2 untouched by stale");

            book.AdvanceTo(80);
            Expect(Drain(book, "gen1 old due silent").Count == 0, "gen1 old 80 silent");
            book.AdvanceTo(100);
            ExpectOnly(Drain(book, "gen2 due at 100"), "gen2 rebirth item", gen2, 100, 1, second.Appointment.AppointmentRevision);

            EntityHandle slot1Gen1 = Handle(1, 1);
            Expect(book.Arm(slot1Gen1, 1, 110).Status == DueUpdateStatus.Scheduled, "slot1 gen1");
            Expect(book.Cancel(slot1Gen1).Status == DueUpdateStatus.Canceled, "slot1 gen1 canceled");
            EntityHandle slot1Gen2 = Handle(1, 2);
            DueUpdateResult slot1New = book.Arm(slot1Gen2, 1, 160);
            Expect(slot1New.Status == DueUpdateStatus.Scheduled, "slot1 gen2");
            Expect(book.Cancel(slot1Gen1).Status == DueUpdateStatus.StaleGeneration, "old cancel after new gen rejected");
            Expect(book.TryGetAppointment(slot1Gen2, out _), "new gen survives old cancel");
            book.AdvanceTo(160);
            ExpectOnly(Drain(book, "slot1 gen2 due"), "slot1 gen2 item", slot1Gen2, 160, 1, slot1New.Appointment.AppointmentRevision);

            EntityHandle parked = Handle(2, 1);
            DueUpdateResult armPark = book.Arm(parked, 1, 200);
            Expect(armPark.Status == DueUpdateStatus.Scheduled, "park setup");
            Expect(book.Park(parked).Status == DueUpdateStatus.Parked && !book.TryGetAppointment(parked, out _), "park clears ticket");
            Expect(book.AppointmentCount == 0, "parked no appointment");
            book.AdvanceTo(200);
            Expect(Drain(book, "parked no periodic due").Count == 0, "parked silent at 200");
            book.AdvanceTo(300);
            Expect(Drain(book, "parked no periodic due 300").Count == 0, "parked silent at 300");
            Expect(book.Park(parked).Status == DueUpdateStatus.Parked, "park idempotent");
            Expect(book.Cancel(parked).Status == DueUpdateStatus.NotFound, "parked cancel not found");
            DueUpdateResult wake = book.Arm(parked, 2, 360);
            Expect(wake.Status == DueUpdateStatus.Scheduled && wake.Appointment.HasProviderTicket, "parked reliable wake");
            book.AdvanceTo(360);
            ExpectOnly(Drain(book, "woken parked due"), "woken parked item", parked, 360, 2, wake.Appointment.AppointmentRevision);

            EntityHandle slot3Gen2 = Handle(3, 2);
            DueUpdateResult activeGen2 = book.Arm(slot3Gen2, 1, 400);
            Expect(book.Park(Handle(3, 1)).Status == DueUpdateStatus.StaleGeneration, "old generation park rejected");
            Expect(book.TryGetAppointment(slot3Gen2, out EntityAppointment still) && still == activeGen2.Appointment, "park stale keeps gen2");
            book.AdvanceTo(400);
            ExpectOnly(Drain(book, "gen2 after stale park"), "gen2 after stale park item", slot3Gen2, 400, 1, activeGen2.Appointment.AppointmentRevision);
        }
    }

    private static void FallbackReference()
    {
        using (EntityDueBook fish = new EntityDueBook(world, DeadlineProviderKind.FishMMO, 8, 0))
        {
            EntityHandle a = Handle(0, 1);
            EntityHandle b = Handle(1, 1);
            DueUpdateResult armA = fish.Arm(a, 1, 80);
            DueUpdateResult armB = fish.Arm(b, 1, 200);
            fish.AdvanceTo(50);
            DueFallbackResult fallback = fish.FallbackToReference();
            Expect(fallback.Status == FallbackStatus.Rebuilt, "fish fallback rebuilt");
            Expect(fallback.ProviderId == DeadlineProviders.ReferenceProviderId && fish.ProviderKind == DeadlineProviderKind.Reference, "fish fallback provider");
            Expect(fallback.ProviderId == fish.ProviderId, "fish fallback id match");
            Expect(fallback.AppointmentCount == 2 && fallback.TicketCount == 2 && fallback.ImmediateCount == 0 && fallback.NowTick == 50, "fish fallback counts");
            bool foundA = fish.TryGetAppointment(a, out EntityAppointment newA);
            bool foundB = fish.TryGetAppointment(b, out EntityAppointment newB);
            Expect(foundA && foundB, "fish fallback appointments");
            Expect(newA.DueTick == 80 && newB.DueTick == 200, "fallback keeps original due");
            Expect(newA.Ticket != armA.Appointment.Ticket && newB.Ticket != armB.Appointment.Ticket, "fallback issues new tickets");
            Expect(newA.AppointmentRevision > armA.Appointment.AppointmentRevision && newB.AppointmentRevision > armB.Appointment.AppointmentRevision, "fallback revises appointments");
            fish.AdvanceTo(80);
            List<EntityDue> at80 = Drain(fish, "fallback 80");
            ExpectOnly(at80, "fallback a at 80", a, 80, 1, newA.AppointmentRevision);
            fish.AdvanceTo(200);
            List<EntityDue> at200 = Drain(fish, "fallback 200");
            ExpectOnly(at200, "fallback b at 200", b, 200, 1, newB.AppointmentRevision);
        }

        using (EntityDueBook overdue = new EntityDueBook(world, DeadlineProviderKind.FishMMO, 8, 0))
        {
            EntityHandle c = Handle(0, 1);
            DueUpdateResult armC = overdue.Arm(c, 1, 80);
            overdue.AdvanceTo(80);
            DueFallbackResult fallback = overdue.FallbackToReference();
            Expect(fallback.Status == FallbackStatus.Rebuilt && fallback.AppointmentCount == 1 && fallback.TicketCount == 0 && fallback.ImmediateCount == 1, "overdue fallback counts");
            Expect(fallback.NowTick == 80 && !overdue.TryGetAppointment(c, out _), "overdue moved to immediate");
            List<EntityDue> due = Drain(overdue, "overdue fallback drain");
            Expect(due.Count == 1 && due[0].Entity == c && due[0].DueTick == 80 && due[0].MotionRevision == 1 &&
                due[0].AppointmentRevision > armC.Appointment.AppointmentRevision, "overdue fallback item fields");
            Expect(overdue.NowTick == 80, "overdue fallback not delayed tick");
        }

        using (EntityDueBook pending = new EntityDueBook(world, DeadlineProviderKind.FishMMO, 8, 0))
        {
            EntityHandle d = Handle(0, 1);
            DueUpdateResult armD = pending.Arm(d, 1, 60);
            pending.AdvanceTo(60);
            EntityDue[] tiny = Array.Empty<EntityDue>();
            DueCollectResult shortResult = pending.DrainDue(tiny);
            Expect(shortResult.Status == DueCollectStatus.InsufficientCapacity && shortResult.Required == 1 && shortResult.Remaining == 1, "pre-fallback pending retained");
            DueFallbackResult fallback = pending.FallbackToReference();
            Expect(fallback.Status == FallbackStatus.Rebuilt && fallback.AppointmentCount == 0 && fallback.TicketCount == 0 && fallback.ImmediateCount == 0, "pending fallback no double");
            List<EntityDue> after = Drain(pending, "pending preserved after fallback");
            ExpectOnly(after, "pending preserved item", d, 60, 1, armD.Appointment.AppointmentRevision);
        }

        using (EntityDueBook reference = new EntityDueBook(world, DeadlineProviderKind.Reference, 4, 0))
        {
            EntityHandle e = Handle(0, 1);
            DueUpdateResult armE = reference.Arm(e, 1, 100);
            DueFallbackResult fallback = reference.FallbackToReference();
            Expect(fallback.Status == FallbackStatus.Rebuilt && fallback.AppointmentCount == 1 && fallback.TicketCount == 1, "reference rebuild counts");
            Expect(reference.TryGetAppointment(e, out EntityAppointment rebuilt), "reference rebuild appointment");
            Expect(rebuilt.Ticket != armE.Appointment.Ticket && rebuilt.DueTick == 100 && rebuilt.AppointmentRevision > armE.Appointment.AppointmentRevision, "reference rebuild new ticket same due");
            reference.AdvanceTo(100);
            ExpectOnly(Drain(reference, "reference rebuild due"), "reference rebuild item", e, 100, 1, rebuilt.AppointmentRevision);
        }
    }

    private static void A09OverloadAndInvalidInputs()
    {
        using (EntityDueBook book = new EntityDueBook(world, DeadlineProviderKind.Reference, 4, 0))
        {
            EntityHandle a = Handle(0, 1);
            BoundaryResult proven = new BoundaryResult(
                BoundaryOutcome.Proven,
                BoundaryFailure.None,
                new SweepBounds(-1, -1, -1, 1, 1, 1),
                0,
                80,
                80);
            DueUpdateResult arm = book.Arm(a, 7, proven);
            Expect(arm.Status == DueUpdateStatus.Scheduled && arm.Appointment.DueTick == 80 && arm.Appointment.MotionRevision == 7, "A09 overload schedules next check");
            book.AdvanceTo(100);
            BoundaryResult unprovable = new BoundaryResult(
                BoundaryOutcome.Unprovable,
                BoundaryFailure.UntrustedMotion,
                default,
                100,
                100,
                0);
            EntityHandle b = Handle(1, 1);
            DueUpdateResult immediate = book.Arm(b, 1, unprovable);
            Expect(immediate.Status == DueUpdateStatus.Scheduled && !immediate.Appointment.HasProviderTicket && immediate.Appointment.DueTick == 100, "A09 unprovable immediate");
            List<EntityDue> dueNow = Drain(book, "A09 immediate");
            ExpectHandleSet(dueNow, "A09 immediate batch", a, b);
            EntityHandle badSlot = new EntityHandle(world, -1, 1);
            EntityHandle badGen = new EntityHandle(world, 0, 0);
            EntityHandle foreign = new EntityHandle(new WorldSession(99, 7), 0, 1);
            Expect(book.Arm(badSlot, 1, 10).Status == DueUpdateStatus.InvalidHandle, "bad slot");
            Expect(book.Arm(badGen, 1, 10).Status == DueUpdateStatus.InvalidHandle, "bad gen");
            Expect(book.Arm(foreign, 1, 10).Status == DueUpdateStatus.InvalidHandle, "foreign");
            Expect(book.Arm(Handle(2, 1), -1, 10).Status == DueUpdateStatus.InvalidInput, "negative motion");
            Expect(book.Arm(Handle(2, 1), 1, -1).Status == DueUpdateStatus.InvalidInput, "negative due");
            ExpectThrows<ArgumentOutOfRangeException>(() => new EntityDueBook(default, DeadlineProviderKind.Reference, 1), "bad owner");
            ExpectThrows<ArgumentOutOfRangeException>(() => new EntityDueBook(world, DeadlineProviderKind.Reference, 0), "bad capacity");
            ExpectThrows<ArgumentOutOfRangeException>(() => new EntityDueBook(world, (DeadlineProviderKind)99, 1), "bad provider");

            EntityAppointment snapshot = arm.Appointment;
            EntityAppointment changed = snapshot with { DueTick = 99 };
            Expect(changed.DueTick == 99 && snapshot.DueTick == 80 && changed != snapshot, "appointment with and equality");
            var (entity, motion, appointmentRevision, dueTickOut, ticket) = snapshot;
            Expect(entity == a && motion == 7 && appointmentRevision == snapshot.AppointmentRevision && dueTickOut == 80 && ticket == snapshot.Ticket, "appointment deconstruct");
            var (updateStatus, updateAppointment) = arm;
            Expect(updateStatus == DueUpdateStatus.Scheduled && updateAppointment == snapshot, "update result deconstruct");
            var (dueEntity, dueMotion, dueAppointment, dueTick) = dueNow[0];
            Expect(dueNow.Count == 2 && (dueEntity == a || dueEntity == b) && dueMotion >= 1 && dueAppointment >= 1 && dueTick >= 80, "due deconstruct");
            EntityDue[] two = new EntityDue[2];
            DueCollectResult collectResult = book.DrainDue(two);
            var (collectStatus, required, written, remaining, nowTick, rejected) = collectResult;
            Expect(collectStatus == DueCollectStatus.Complete && required == 0 && written == 0 && remaining == 0 && nowTick == 100 && rejected == 0, "collect deconstruct");
        }

        using (EntityDueBook tight = new EntityDueBook(world, DeadlineProviderKind.Reference, 1, 0))
        {
            EntityHandle first = Handle(0, 1);
            EntityHandle second = Handle(1, 1);
            DueUpdateResult ok = tight.Arm(first, 1, 80);
            Expect(ok.Status == DueUpdateStatus.Scheduled, "capacity first");
            DueUpdateResult rejected = tight.Arm(second, 1, 90);
            Expect(rejected.Status == DueUpdateStatus.Conflict && tight.AppointmentCount == 1 && !tight.TryGetAppointment(second, out _), "capacity second rejected");
            Expect(tight.TryGetAppointment(first, out EntityAppointment kept) && kept == ok.Appointment, "capacity keeps first");
            tight.AdvanceTo(80);
            ExpectOnly(Drain(tight, "capacity first due"), "capacity first due item", first, 80, 1, ok.Appointment.AppointmentRevision);
            tight.AdvanceTo(90);
            DueUpdateResult secondNow = tight.Arm(second, 1, 100);
            Expect(secondNow.Status == DueUpdateStatus.Scheduled, "capacity frees after drain");
            tight.AdvanceTo(100);
            ExpectOnly(Drain(tight, "capacity second due"), "capacity second due item", second, 100, 1, secondNow.Appointment.AppointmentRevision);
        }
    }

    private static int Main()
    {
        try
        {
            M06TSingle(DeadlineProviderKind.Reference);
            M06TSingle(DeadlineProviderKind.FishMMO);
            SameTickCapacityAndImmediate();
            CancelResignAndMotionRevisions();
            CrossSessionRebirthAndParking();
            FallbackReference();
            A09OverloadAndInvalidInputs();
            Console.WriteLine("A12 author self-test PASS checks=" + checks);
            return 0;
        }
        catch (Exception exception)
        {
            Console.Error.WriteLine(exception.Message);
            return 1;
        }
    }
}
