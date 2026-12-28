using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Text.Json;
using AOITest.Research.Deadlines;
using WorldSpatial.V1.Contracts;
using WorldSpatial.V1.Deadline;
using WorldSpatial.V1.Deadline.EntityDue;

namespace WorldSpatial.A11Growth.C06.Independent;

/// <summary>真实逐实体预约簿与原生鱼轮的逻辑水位、同槽新代和失败先验独立见证。</summary>
internal static class Program
{
    private static readonly WorldSession session = new(55001, 7);
    private static int count;
    private static int failures;

    private static int Main(string[] args)
    {
        Dictionary<string, Action> cases = new()
        {
            { "cap1", () => FullReplace(1) }, { "cap2", () => FullReplace(2) },
            { "logical-exhaustion", LogicalExhaustion }, { "provider-exhaustion", ProviderExhaustion },
            { "duplicate-owner", DuplicateOwner }, { "cancel-mismatch", CancelMismatch },
            { "park-cancel", ParkCancel }
        };
        if (args.Length != 1 || (args[0] != "all" && !cases.ContainsKey(args[0])))
        {
            return 2;
        }
        foreach (var item in cases.Where(item => args[0] == "all" || args[0] == item.Key))
        {
            try
            {
                item.Value();
            }
            catch (Exception ex)
            {
                Check(item.Key + ".unexpected", false, ex.ToString());
            }
        }
        Console.WriteLine(JsonSerializer.Serialize(new { summary = true, count, failures }));
        return failures == 0 && count > 0 ? 0 : 1;
    }

    private static void Check(string label, bool passed, string detail = "")
    {
        count++;
        if (!passed)
        {
            failures++;
        }
        Console.WriteLine(JsonSerializer.Serialize(new { label, passed, detail }));
    }

    private static void Need(string label, bool passed, string detail = "")
    {
        Check(label, passed, detail);
        if (!passed)
        {
            throw new InvalidOperationException("Invalid fixture " + label);
        }
    }

    private static FieldInfo Field(object instance, string name)
    {
        return instance.GetType().GetField(name, BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance)
            ?? throw new MissingFieldException(instance.GetType().FullName, name);
    }

    private static object Read(object instance, string name) => Field(instance, name).GetValue(instance);
    private static FishMMODeadlineScheduler Provider(EntityDueBook book) => (FishMMODeadlineScheduler)Read(book, "scheduler");
    private static long Sequence(EntityDueBook book) => (long)Read(book, "appointmentSequence");
    private static int PhysicalCapacity(FishMMODeadlineScheduler fish) => ((Array)Read(fish, "entries")).Length;
    private static IDictionary Owners(FishMMODeadlineScheduler fish) => (IDictionary)Read(fish, "owners");
    private static object Wheel(FishMMODeadlineScheduler fish) => Read(fish, "wheel");

    private static long Watermark(EntityDueBook book, int slot)
    {
        IDictionary watermarks = (IDictionary)Read(book, "generationWatermarks");
        return watermarks.Contains(slot) ? (long)watermarks[slot] : 0;
    }

    private static int PhysicalSlot(DeadlineTicket ticket) => (int)Read(ticket, "Slot");

    private static bool NativeLive(FishMMODeadlineScheduler fish, EntityAppointment appointment)
    {
        if (!appointment.HasProviderTicket)
        {
            return false;
        }
        int slot = PhysicalSlot(appointment.Ticket);
        object entry = ((Array)Read(fish, "entries")).GetValue(slot);
        object native = Wheel(fish);
        object[] args = { slot, 0u };
        bool live = (bool)native.GetType().GetMethod("TryGetDue").Invoke(native, args);
        DeadlineOwner owner = new(appointment.Entity.Slot, appointment.Entity.Generation);
        IDictionary owners = Owners(fish);
        return live && (uint)args[1] == (uint)appointment.DueTick && owners.Contains(owner) &&
            (int)owners[owner] == slot && (DeadlineOwner)Read(entry, "Owner") == owner &&
            (long)Read(entry, "Due") == appointment.DueTick &&
            (long)Read(entry, "Revision") == (long)Read(appointment.Ticket, "Revision") &&
            (long)Read(entry, "SlotGeneration") == (long)Read(appointment.Ticket, "Generation") &&
            (long)Read(fish, "epoch") == (long)Read(appointment.Ticket, "Epoch");
    }

    private static string TicketEvidence(FishMMODeadlineScheduler fish, EntityAppointment a)
    {
        object wheel = Wheel(fish);
        return JsonSerializer.Serialize(new { live = NativeLive(fish, a), a.Entity, a.DueTick,
            a.MotionRevision, a.AppointmentRevision, slot = PhysicalSlot(a.Ticket),
            ticketGen = Read(a.Ticket, "Generation"), rev = Read(a.Ticket, "Revision"), epoch = Read(a.Ticket, "Epoch"),
            wheelTime = wheel.GetType().GetProperty("CurrentTick").GetValue(wheel), fish.NowTick,
            capacity = PhysicalCapacity(fish), owners = Owners(fish).Count });
    }

    private static void Hook(FishMMODeadlineScheduler fish, Action action)
    {
        PropertyInfo property = fish.GetType().GetProperty("AfterNativeCapacityGrowth", BindingFlags.NonPublic | BindingFlags.Instance)
            ?? throw new InvalidOperationException("Missing approved C02 test-only hook");
        property.SetValue(fish, action);
    }

    private static EntityDueBook Book(int capacity) => new(session, DeadlineProviderKind.FishMMO, capacity, 5, 64);
    private static EntityHandle Handle(int slot, long gen) => new(session, slot, gen);

    private static EntityAppointment Arm(EntityDueBook book, EntityHandle handle, long motion, long tick, string label)
    {
        DueUpdateResult result = book.Arm(handle, motion, tick);
        Need(label, result.Status == DueUpdateStatus.Scheduled && result.Appointment.HasProviderTicket &&
            book.TryGetAppointment(handle, out EntityAppointment a) && a == result.Appointment &&
            NativeLive(Provider(book), a), result.Status.ToString());
        return result.Appointment;
    }

    private static bool OldExact(EntityDueBook book, EntityAppointment a)
    {
        return book.TryGetAppointment(a.Entity, out EntityAppointment current) && current == a &&
            NativeLive(Provider(book), a);
    }

    private static bool DrainAt(EntityDueBook book, long tick, params EntityAppointment[] expected)
    {
        book.AdvanceTo(tick);
        EntityDue[] destination = new EntityDue[8];
        DueCollectResult result = book.DrainDue(destination);
        HashSet<EntityDue> target = expected.Select(a => new EntityDue(a.Entity, a.MotionRevision,
            a.AppointmentRevision, a.DueTick)).ToHashSet();
        return result.Status == DueCollectStatus.Complete && result.Written == expected.Length &&
            result.Required == expected.Length && result.Remaining == 0 &&
            target.SetEquals(destination.Take(result.Written)) && book.DrainDue(destination).Written == 0;
    }

    private static void FullReplace(int capacity)
    {
        string label = "P-C06.cap" + capacity;
        using EntityDueBook book = Book(capacity);
        FishMMODeadlineScheduler fish = Provider(book);
        EntityHandle oldHandle = Handle(501, 6);
        EntityHandle replacementHandle = Handle(oldHandle.Slot, 8);
        EntityAppointment old = Arm(book, oldHandle, 4, 40, label + ".old");
        EntityAppointment other = default;
        if (capacity == 2)
        {
            other = Arm(book, Handle(700, 1), 2, 45, label + ".other");
        }
        Need(label + ".really-full", PhysicalCapacity(fish) == capacity && Owners(fish).Count == capacity &&
            (int)Read(fish, "freeCount") == 0);
        long previousSeq = Sequence(book);
        object wheel = Wheel(fish);
        int calls = 0;
        bool retainsOld = false;
        bool retainsOther = capacity == 1;
        Hook(fish, () =>
        {
            calls++;
            retainsOld = OldExact(book, old) && Watermark(book, oldHandle.Slot) == oldHandle.Generation &&
                Sequence(book) == previousSeq && ReferenceEquals(Wheel(fish), wheel) &&
                PhysicalCapacity(fish) == capacity && fish.NowTick == 5;
            if (capacity == 2)
            {
                retainsOther = OldExact(book, other);
            }
            Console.WriteLine(JsonSerializer.Serialize(new { marker = label + ".after-native-growth", old = TicketEvidence(fish, old),
                native = Wheel(fish).GetType().GetProperty("Capacity").GetValue(wheel), retainedOld = retainsOld, retainsOther }));
        });
        DueUpdateResult replacement = book.Arm(replacementHandle, 1, 60);
        Check(label + ".growth-retains-old", calls == 1 && retainsOld && retainsOther);
        Need(label + ".new-signed", replacement.Status == DueUpdateStatus.Scheduled && replacement.Appointment.HasProviderTicket &&
            NativeLive(fish, replacement.Appointment));
        EntityAppointment next = replacement.Appointment;
        Check(label + ".not-replaced-provider", ReferenceEquals(Provider(book), fish) && ReferenceEquals(Wheel(fish), wheel) &&
            PhysicalCapacity(fish) == capacity * 2 && Provider(book).NowTick == 5 && book.ProviderKind == DeadlineProviderKind.FishMMO);
        Check(label + ".new-distinct-ticket", PhysicalSlot(next.Ticket) != PhysicalSlot(old.Ticket) &&
            !NativeLive(fish, old) && !fish.TryCancel(old.Ticket) && next.AppointmentRevision == previousSeq + 1);
        Check(label + ".logical-generation-revision", Watermark(book, oldHandle.Slot) == replacementHandle.Generation &&
            Sequence(book) == previousSeq + 1 && !book.TryGetAppointment(oldHandle, out _) &&
            book.TryGetAppointment(replacementHandle, out EntityAppointment current) && current == next);
        Check(label + ".original-other", capacity == 1 || OldExact(book, other));
        Check(label + ".old-gen-arm-refused", book.Arm(oldHandle, 9, 70).Status == DueUpdateStatus.StaleGeneration);
        Check(label + ".old-gen-cancel-refused", book.Cancel(oldHandle).Status == DueUpdateStatus.StaleGeneration);
        Check(label + ".old-gen-park-refused", book.Park(oldHandle).Status == DueUpdateStatus.StaleGeneration);
        Check(label + ".still-new", OldExact(book, next));
        Check(label + ".old-time-no-delivery", DrainAt(book, 40));
        if (capacity == 2)
        {
            Check(label + ".other-once", DrainAt(book, 45, other));
        }
        Check(label + ".new-once", DrainAt(book, 60, next));
        Check(label + ".fully-released", book.AppointmentCount == 0 && Owners(fish).Count == 0 && calls == 1);
    }

    private static void LogicalExhaustion()
    {
        const string Label = "N-C06.logical-exhaustion";
        using EntityDueBook book = Book(1);
        FishMMODeadlineScheduler fish = Provider(book);
        Field(book, "appointmentSequence").SetValue(book, long.MaxValue - 1);
        EntityHandle handle = Handle(111, 2);
        EntityAppointment old = Arm(book, handle, 1, 40, Label + ".last-issue");
        Need(Label + ".marker", old.AppointmentRevision == long.MaxValue && Sequence(book) == long.MaxValue);
        int calls = 0;
        Hook(fish, () => calls++);
        string oldEvidence = TicketEvidence(fish, old);
        Check(Label + ".same-gen-reschedule-reject", book.Arm(handle, 2, 30).Status == DueUpdateStatus.Conflict);
        Check(Label + ".higher-gen-schedule-reject", book.Arm(Handle(handle.Slot, 9), 2, 60).Status == DueUpdateStatus.Conflict);
        Check(Label + ".higher-gen-immediate-reject", book.Arm(Handle(handle.Slot, 10), 2, 5).Status == DueUpdateStatus.Conflict);
        Check(Label + ".new-slot-reject", book.Arm(Handle(112, 9), 3, 60).Status == DueUpdateStatus.Conflict);
        Check(Label + ".new-immediate-reject", book.Arm(Handle(113, 11), 3, 5).Status == DueUpdateStatus.Conflict);
        Check(Label + ".no-provider-growth-or-receipt-change", calls == 0 && PhysicalCapacity(fish) == 1 &&
            OldExact(book, old) && TicketEvidence(fish, old) == oldEvidence);
        Check(Label + ".no-watermark-change", Watermark(book, handle.Slot) == handle.Generation &&
            Watermark(book, 112) == 0 && Watermark(book, 113) == 0);
        Check(Label + ".no-sequence-change", Sequence(book) == long.MaxValue && book.AppointmentCount == 1 && book.NowTick == 5);
        Check(Label + ".actual-original-once", DrainAt(book, 40, old));
    }

    private static void ProviderExhaustion()
    {
        const string Label = "N-C06.provider-exhaustion";
        using EntityDueBook book = Book(1);
        FishMMODeadlineScheduler fish = Provider(book);
        EntityHandle handle = Handle(222, 4);
        EntityAppointment old = Arm(book, handle, 7, 40, Label + ".old");
        long seq = Sequence(book);
        Field(fish, "sequence").SetValue(fish, long.MaxValue);
        int calls = 0;
        Hook(fish, () => calls++);
        Check(Label + ".same-gen-reschedule-reject", book.Arm(handle, 8, 30).Status == DueUpdateStatus.Conflict);
        Check(Label + ".actual-provider-exhausted-marker", (bool)Read(fish, "exhausted") && (long)Read(fish, "sequence") == long.MaxValue);
        Check(Label + ".higher-gen-reject", book.Arm(Handle(handle.Slot, 8), 1, 60).Status == DueUpdateStatus.Conflict);
        Check(Label + ".new-slot-reject", book.Arm(Handle(223, 6), 1, 70).Status == DueUpdateStatus.Conflict);
        Check(Label + ".same-original-public-native", OldExact(book, old), TicketEvidence(fish, old));
        Check(Label + ".no-watermark-advance", Watermark(book, handle.Slot) == handle.Generation && Watermark(book, 223) == 0);
        Check(Label + ".no-logical-sequence", Sequence(book) == seq);
        Check(Label + ".no-provider-growth", calls == 0 && PhysicalCapacity(fish) == 1 && book.NowTick == 5);
        Check(Label + ".original-delivers-once", DrainAt(book, 40, old));
    }

    private static void DuplicateOwner()
    {
        const string Label = "N-C06.duplicate-owner";
        using EntityDueBook book = Book(3);
        FishMMODeadlineScheduler fish = Provider(book);
        EntityHandle oldHandle = Handle(330, 2);
        EntityAppointment old = Arm(book, oldHandle, 1, 40, Label + ".old");
        DeadlineOwner orphan = new(oldHandle.Slot, 9);
        Need(Label + ".actual-provider-orphan", fish.TrySchedule(orphan, 60, out DeadlineTicket orphanTicket) && orphanTicket.IsIssued);
        long seq = Sequence(book);
        long providerSeq = (long)Read(fish, "sequence");
        Check(Label + ".replacement-refused", book.Arm(Handle(oldHandle.Slot, 9), 2, 80).Status == DueUpdateStatus.Conflict);
        Check(Label + ".old-exact", OldExact(book, old));
        Check(Label + ".no-fake-replacement", Sequence(book) == seq && Watermark(book, oldHandle.Slot) == oldHandle.Generation &&
            (long)Read(fish, "sequence") == providerSeq && Owners(fish).Count == 2 && book.AppointmentCount == 1);
        Check(Label + ".orphan-unmodified-cancel", fish.TryCancel(orphanTicket));
        DeadlineOwner orphanNewSlot = new(331, 12);
        Need(Label + ".actual-new-slot-orphan", fish.TrySchedule(orphanNewSlot, 61, out DeadlineTicket orphanNew) && orphanNew.IsIssued);
        Check(Label + ".new-slot-refused", book.Arm(Handle(331, 12), 1, 81).Status == DueUpdateStatus.Conflict);
        Check(Label + ".new-slot-no-watermark", Watermark(book, 331) == 0 && Sequence(book) == seq &&
            !book.TryGetAppointment(Handle(331, 12), out _));
        Check(Label + ".orphan-new-still-exact", fish.TryCancel(orphanNew));
        DueUpdateResult accepted = book.Arm(Handle(331, 3), 1, 70);
        Check(Label + ".lower-valid-gen-not-poisoned", accepted.Status == DueUpdateStatus.Scheduled &&
            NativeLive(fish, accepted.Appointment) && Watermark(book, 331) == 3);
        Check(Label + ".old-delivers", DrainAt(book, 40, old));
        if (accepted.Status == DueUpdateStatus.Scheduled)
        {
            Check(Label + ".new-delivers", DrainAt(book, 70, accepted.Appointment));
        }
    }

    private static void CancelMismatch()
    {
        const string Label = "N-C06.cancel-mismatch";
        using EntityDueBook book = Book(2);
        FishMMODeadlineScheduler fish = Provider(book);
        EntityHandle oldHandle = Handle(442, 2);
        EntityAppointment old = Arm(book, oldHandle, 1, 40, Label + ".old");
        EntityAppointment other = Arm(book, Handle(443, 1), 5, 45, Label + ".other");
        long seq = Sequence(book);
        Need(Label + ".actual-old-native-cancel-injection", fish.TryCancel(old.Ticket) && !NativeLive(fish, old) &&
            book.TryGetAppointment(oldHandle, out EntityAppointment stillLogical) && stillLogical == old);
        long nativeSequence = (long)Read(fish, "sequence");
        DueUpdateResult result = book.Arm(Handle(oldHandle.Slot, 5), 2, 60);
        Check(Label + ".explicit-conflict", result.Status == DueUpdateStatus.Conflict && result.Appointment == old);
        Check(Label + ".real-new-signed-then-revoked", (long)Read(fish, "sequence") == nativeSequence + 1 &&
            Owners(fish).Count == 1 && !Owners(fish).Contains(new DeadlineOwner(oldHandle.Slot, 5)));
        Check(Label + ".unrepaired-old-physical-not-claimed", !NativeLive(fish, old) && !fish.TryCancel(old.Ticket) &&
            book.TryGetAppointment(oldHandle, out EntityAppointment stillFaulted) && stillFaulted == old &&
            !book.TryGetAppointment(Handle(oldHandle.Slot, 5), out _));
        Check(Label + ".old-watermark-seq", Watermark(book, oldHandle.Slot) == oldHandle.Generation && Sequence(book) == seq);
        Check(Label + ".unrelated-old-intact", OldExact(book, other) && book.NowTick == 5 && PhysicalCapacity(fish) == 2);
        Check(Label + ".normal-reschedule-faulted-old-reject", book.Arm(oldHandle, 2, 30).Status == DueUpdateStatus.Conflict &&
            Sequence(book) == seq);
        Check(Label + ".cancel-faulted-old-reject", book.Cancel(oldHandle).Status == DueUpdateStatus.Conflict &&
            Watermark(book, oldHandle.Slot) == oldHandle.Generation);
        Check(Label + ".park-higher-gen-faulted-old-reject", book.Park(Handle(oldHandle.Slot, 6)).Status == DueUpdateStatus.Conflict &&
            Watermark(book, oldHandle.Slot) == oldHandle.Generation);
        Check(Label + ".old-absent-not-restored", DrainAt(book, 40));
        Check(Label + ".unrelated-actual-once", DrainAt(book, 45, other));
        Check(Label + ".revoked-new-never-delivers", DrainAt(book, 60) && Owners(fish).Count == 0);
    }

    private static void ParkCancel()
    {
        const string Label = "P-C06.park-cancel";
        using EntityDueBook book = Book(2);
        FishMMODeadlineScheduler fish = Provider(book);
        object wheel = Wheel(fish);
        int calls = 0;
        Hook(fish, () => calls++);
        EntityHandle a = Handle(16, 1);
        EntityHandle b = Handle(17, 1);
        EntityAppointment aa = Arm(book, a, 1, 35, Label + ".a");
        EntityAppointment bb = Arm(book, b, 1, 45, Label + ".b");
        DueUpdateResult revised = book.Arm(a, 2, 30);
        Need(Label + ".reschedule-real", revised.Status == DueUpdateStatus.Rescheduled &&
            NativeLive(fish, revised.Appointment) && !fish.TryCancel(aa.Ticket) &&
            PhysicalSlot(aa.Ticket) == PhysicalSlot(revised.Appointment.Ticket));
        Check(Label + ".park-a", book.Park(a).Status == DueUpdateStatus.Parked && !fish.TryCancel(revised.Appointment.Ticket) &&
            !book.TryGetAppointment(a, out _) && Owners(fish).Count == 1 && OldExact(book, bb));
        Check(Label + ".cancel-b", book.Cancel(b).Status == DueUpdateStatus.Canceled && !fish.TryCancel(bb.Ticket) &&
            !book.TryGetAppointment(b, out _) && Owners(fish).Count == 0);
        EntityAppointment reawaken = Arm(book, a, 3, 50, Label + ".wake");
        Check(Label + ".same-provider-no-growth", ReferenceEquals(fish, Provider(book)) && ReferenceEquals(wheel, Wheel(fish)) &&
            calls == 0 && PhysicalCapacity(fish) == 2);
        Check(Label + ".canceled-old-no-delivery", DrainAt(book, 45));
        Check(Label + ".woken-once", DrainAt(book, 50, reawaken));
    }
}
