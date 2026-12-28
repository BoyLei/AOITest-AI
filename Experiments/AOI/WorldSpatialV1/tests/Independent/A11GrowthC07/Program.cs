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

namespace WorldSpatial.A11Growth.C07.Independent;

/// <summary>对真实A12预约簿容器预留、固定批和短缓冲累计领取建立独立功能见证。</summary>
internal static class Program
{
    private static readonly WorldSession session = new(60001, 3);
    private static readonly EntityDue sentinel = new(new EntityHandle(new WorldSession(99990, 9), 77, 8), 123, 456, 789);
    private static int count;
    private static int failures;

    private static int Main(string[] args)
    {
        Dictionary<string, Action> cases = new() { { "cold", Cold }, { "sparse", Sparse }, { "backlog", Backlog } };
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
        return count > 0 && failures == 0 ? 0 : 1;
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

    private static object Read(object instance, string name)
    {
        FieldInfo field = instance.GetType().GetField(name, BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public)
            ?? throw new MissingFieldException(instance.GetType().FullName, name);
        return field.GetValue(instance);
    }

    private static int DictionaryCapacity(IDictionary dictionary)
    {
        return (int)dictionary.GetType().GetMethod("EnsureCapacity").Invoke(dictionary, new object[] { 0 });
    }

    private static int ListCapacity(IList list)
    {
        return (int)list.GetType().GetProperty("Capacity").GetValue(list);
    }

    private static IDictionary Watermarks(EntityDueBook book) => (IDictionary)Read(book, "generationWatermarks");
    private static IDictionary Appointments(EntityDueBook book) => (IDictionary)Read(book, "appointments");
    private static IList Ready(EntityDueBook book) => (IList)Read(book, "readyDue");
    private static IList Scratch(EntityDueBook book) => (IList)Read(book, "scratchSlots");
    private static FishMMODeadlineScheduler Provider(EntityDueBook book) => (FishMMODeadlineScheduler)Read(book, "scheduler");
    private static object Wheel(FishMMODeadlineScheduler fish) => Read(fish, "wheel");
    private static IDictionary Owners(FishMMODeadlineScheduler fish) => (IDictionary)Read(fish, "owners");
    private static DeadlineDue[] DeliveryScratch(EntityDueBook book) => (DeadlineDue[])Read(book, "deliveryScratch");
    private static EntityHandle Handle(int slot, long generation) => new(session, slot, generation);

    /// <summary>真实容器容量状态，仅结构见证，不是分配或性能测量。</summary>
    private readonly record struct CapacityState
    {
        public CapacityState(int appointments, int watermarks, int ready, int scratch, int physical, int delivery)
        {
            Appointments = appointments;
            Watermarks = watermarks;
            Ready = ready;
            Scratch = scratch;
            Physical = physical;
            Delivery = delivery;
        }

        public int Appointments { get; }
        public int Watermarks { get; }
        public int Ready { get; }
        public int Scratch { get; }
        public int Physical { get; }
        public int Delivery { get; }
    }

    private static CapacityState Capacity(EntityDueBook book)
    {
        return new CapacityState(DictionaryCapacity(Appointments(book)), DictionaryCapacity(Watermarks(book)),
            ListCapacity(Ready(book)), ListCapacity(Scratch(book)), ((Array)Read(Provider(book), "entries")).Length,
            DeliveryScratch(book).Length);
    }

    private static string CapacityEvidence(EntityDueBook book)
    {
        return JsonSerializer.Serialize(new { capacity = Capacity(book), book.Capacity, book.AppointmentCount, book.NowTick,
            watermarkCount = Watermarks(book).Count, readyCount = Ready(book).Count, owners = Owners(Provider(book)).Count });
    }

    private static EntityAppointment Arm(EntityDueBook book, EntityHandle handle, long motion, long due, bool physical, string label)
    {
        DueUpdateResult result = book.Arm(handle, motion, due);
        bool found = book.TryGetAppointment(handle, out EntityAppointment appointment);
        Need(label, result.Status == DueUpdateStatus.Scheduled && result.Appointment == appointment &&
            found && appointment.Entity == handle && appointment.DueTick == due &&
            appointment.MotionRevision == motion && appointment.HasProviderTicket == physical);
        return appointment;
    }

    private static EntityDue Due(EntityAppointment appointment) =>
        new(appointment.Entity, appointment.MotionRevision, appointment.AppointmentRevision, appointment.DueTick);

    private static EntityDue[] Sentinels(int size) => Enumerable.Repeat(sentinel, size).ToArray();

    private static void Short(EntityDueBook book, int slots, int required, string label)
    {
        EntityDue[] buffer = Sentinels(slots);
        DueCollectResult result = book.DrainDue(buffer);
        Check(label + ".status-required", result.Status == DueCollectStatus.InsufficientCapacity && result.Required == required &&
            result.Remaining == required && result.Written == 0 && result.NowTick == book.NowTick,
            JsonSerializer.Serialize(result));
        Check(label + ".no-partial-write", buffer.All(item => item == sentinel));
        Check(label + ".retained-exact-count", Ready(book).Count == required, CapacityEvidence(book));
    }

    private static void Full(EntityDueBook book, IEnumerable<EntityAppointment> expected, string label)
    {
        EntityDue[] expectedValues = expected.Select(Due).ToArray();
        EntityDue[] buffer = Sentinels(expectedValues.Length + 3);
        DueCollectResult result = book.DrainDue(buffer);
        Check(label + ".status-complete", result.Status == DueCollectStatus.Complete && result.Written == expectedValues.Length &&
            result.Required == expectedValues.Length && result.Remaining == 0 && result.NowTick == book.NowTick);
        EntityDue[] written = buffer.Take(result.Written).ToArray();
        Check(label + ".exact-set-and-no-duplicates", written.ToHashSet().SetEquals(expectedValues) &&
            written.Length == expectedValues.Length && written.ToHashSet().Count == written.Length);
        Check(label + ".tail-unwritten", buffer.Skip(expectedValues.Length).All(item => item == sentinel));
        Check(label + ".list-cleared", Ready(book).Count == 0);
        foreach (EntityDue item in expectedValues)
        {
            Check(label + ".one-slot-" + item.Entity.Slot + "-gen-" + item.Entity.Generation, written.Contains(item));
        }
        EntityDue[] second = Sentinels(4);
        DueCollectResult again = book.DrainDue(second);
        Check(label + ".repeat-empty", again.Written == 0 && again.Required == 0 && again.Status == DueCollectStatus.Complete &&
            second.All(item => item == sentinel));
    }

    private static void Cold()
    {
        const string Label = "P-C07.cold";
        using EntityDueBook book = new(session, DeadlineProviderKind.FishMMO, 64, 5, 64);
        FishMMODeadlineScheduler fish = Provider(book);
        object wheel = Wheel(fish);
        DeadlineDue[] delivery = DeliveryScratch(book);
        CapacityState initial = Capacity(book);
        Check(Label + ".cold-real-capacities", initial.Appointments >= 64 && initial.Watermarks >= 64 &&
            initial.Ready >= 64 && initial.Scratch >= 64 && initial.Physical == 64 && initial.Delivery == 32,
            CapacityEvidence(book));
        Check(Label + ".cold-empty", book.AppointmentCount == 0 && Watermarks(book).Count == 0 &&
            Ready(book).Count == 0 && Owners(fish).Count == 0 && book.Capacity == 64);
        for (int cycle = 0; cycle < 2; cycle++)
        {
            List<EntityAppointment> immediate = new();
            List<EntityAppointment> future = new();
            for (int i = 0; i < 50; i++)
            {
                bool pendingPhysical = i >= 10;
                EntityAppointment appointment = Arm(book, Handle(1007 + i * 197, cycle + 1), 250 + cycle,
                    pendingPhysical ? book.NowTick + 20 : book.NowTick, pendingPhysical, Label + ".arm-" + cycle + "-" + i);
                (pendingPhysical ? future : immediate).Add(appointment);
            }
            Check(Label + ".actual-count-" + cycle, book.AppointmentCount == 50 && Owners(fish).Count == 40 &&
                Watermarks(book).Count == 50 && book.Capacity == 64);
            Check(Label + ".stable-after-arming-" + cycle, Capacity(book) == initial, CapacityEvidence(book));
            Full(book, immediate, Label + ".immediate-" + cycle);
            Check(Label + ".remaining-physical-" + cycle, Owners(fish).Count == 40 && book.AppointmentCount == 40);
            book.AdvanceTo(future[0].DueTick);
            Full(book, future, Label + ".physical-" + cycle);
            Check(Label + ".stable-after-drain-" + cycle, Capacity(book) == initial && Owners(fish).Count == 0 &&
                book.AppointmentCount == 0 && Watermarks(book).Count == 50 &&
                ReferenceEquals(delivery, DeliveryScratch(book)) && ReferenceEquals(wheel, Wheel(fish)) &&
                ReferenceEquals(fish, Provider(book)), CapacityEvidence(book));
        }
    }

    private static void Sparse()
    {
        const string Label = "P-C07.sparse";
        using EntityDueBook book = new(session, DeadlineProviderKind.FishMMO, 2, 5, 32);
        FishMMODeadlineScheduler fish = Provider(book);
        object wheel = Wheel(fish);
        int sparseOrigin = int.MaxValue - 60001;
        HashSet<int> distinct = new();
        for (int i = 0; i < 31; i++)
        {
            int slot = sparseOrigin + i * 1301;
            EntityHandle h = Handle(slot, 1);
            if (i % 3 == 0)
            {
                Check(Label + ".cancel-unknown-" + i, book.Cancel(h).Status == DueUpdateStatus.NotFound);
            }
            else if (i % 3 == 1)
            {
                Check(Label + ".park-unknown-" + i, book.Park(h).Status == DueUpdateStatus.Parked);
            }
            else
            {
                Arm(book, h, 1, 20, true, Label + ".arm-" + i);
                Check(Label + ".cancel-known-" + i, book.Cancel(h).Status == DueUpdateStatus.Canceled);
            }
            distinct.Add(slot);
            Check(Label + ".actual-distinct-" + i, Watermarks(book).Count == distinct.Count &&
                Watermarks(book).Contains(slot) && (long)Watermarks(book)[slot] == 1 &&
                DictionaryCapacity(Watermarks(book)) >= distinct.Count && DictionaryCapacity(Watermarks(book)) < 200 &&
                book.AppointmentCount == 0 && Owners(fish).Count == 0);
        }
        CapacityState beforeReuse = Capacity(book);
        EntityHandle repeated = Handle(sparseOrigin, 9);
        EntityAppointment reused = Arm(book, repeated, 1, 20, true, Label + ".reuse");
        Check(Label + ".same-slot-high-gen-no-distinct", Watermarks(book).Count == distinct.Count &&
            (long)Watermarks(book)[repeated.Slot] == repeated.Generation &&
            DictionaryCapacity(Watermarks(book)) == beforeReuse.Watermarks);
        Check(Label + ".stale-generation-rejected", book.Arm(Handle(repeated.Slot, 1), 2, 35).Status == DueUpdateStatus.StaleGeneration &&
            book.TryGetAppointment(repeated, out EntityAppointment found) && found == reused);
        Check(Label + ".foreign-not-added", book.Park(new EntityHandle(new WorldSession(100, 8), 342, 5)).Status == DueUpdateStatus.InvalidHandle &&
            Watermarks(book).Count == distinct.Count);
        Check(Label + ".reuse-cancel", book.Cancel(repeated).Status == DueUpdateStatus.Canceled);
        List<EntityAppointment> immediate = new();
        for (int i = 0; i < 19; i++)
        {
            int slot = i * 39991;
            immediate.Add(Arm(book, Handle(slot, 1), 2, 5, false, Label + ".immediate-" + i));
            distinct.Add(slot);
        }
        Check(Label + ".hint-not-cap", book.Capacity == 2 && book.AppointmentCount == 19 &&
            Capacity(book).Appointments >= 19 && Owners(fish).Count == 0 && Capacity(book).Physical == 2);
        Check(Label + ".distinct-not-max-or-live", Watermarks(book).Count == distinct.Count && distinct.Count == 50 &&
            DictionaryCapacity(Watermarks(book)) >= distinct.Count && DictionaryCapacity(Watermarks(book)) < 200 &&
            distinct.SetEquals(Watermarks(book).Keys.Cast<int>()));
        Full(book, immediate, Label + ".all-immediate");
        Check(Label + ".after-drain-watermarks-retained", book.AppointmentCount == 0 &&
            Watermarks(book).Count == distinct.Count && Owners(fish).Count == 0 &&
            ReferenceEquals(fish, Provider(book)) && ReferenceEquals(wheel, Wheel(fish)));
    }

    private static void Backlog()
    {
        const string Label = "N-C07.backlog";
        using EntityDueBook book = new(session, DeadlineProviderKind.FishMMO, 3, 5, 64);
        FishMMODeadlineScheduler fish = Provider(book);
        object wheel = Wheel(fish);
        DeadlineDue[] delivery = DeliveryScratch(book);
        List<EntityAppointment> old = new();
        for (int i = 0; i < 38; i++)
        {
            old.Add(Arm(book, Handle(1500 + i * 17, 1), 8, i < 5 ? 5 : 20, i >= 5, Label + ".old-" + i));
        }
        Need(Label + ".33-old-physical", book.AppointmentCount == 38 && Owners(fish).Count == 33);
        book.AdvanceTo(20);
        Short(book, 3, 38, Label + ".first-short");
        Check(Label + ".old-native-drained-fixed32", book.AppointmentCount == 0 && Owners(fish).Count == 0 &&
            DeliveryScratch(book).Length == 32 && ReferenceEquals(delivery, DeliveryScratch(book)));
        List<EntityAppointment> newer = new();
        for (int i = 0; i < 89; i++)
        {
            newer.Add(Arm(book, Handle(20001 + i * 31, 1), 10, 40, true, Label + ".new-" + i));
        }
        Need(Label + ".new-not-due", book.NowTick == 20 && book.AppointmentCount == 89 && Owners(fish).Count == 89 &&
            Ready(book).Count == 38 && newer.All(a => a.DueTick > book.NowTick));
        CapacityState beforeCold = Capacity(book);
        string oldOnly = JsonSerializer.Serialize(Ready(book).Cast<EntityDue>().ToArray());
        // 此次不可能新增到期项；如果仅靠 List.Add 自增长，实际容量不会达到 oldReady+newAppointments。
        Short(book, 7, 38, Label + ".no-new-delivery-still-short");
        CapacityState reserved = Capacity(book);
        Check(Label + ".cold-before-any-new-add", reserved.Ready >= 127 && reserved.Scratch >= 89,
            $"before={beforeCold};after={reserved};oldReady={Ready(book).Count};newAppointments={book.AppointmentCount}");
        Check(Label + ".old-ready-exact-byte-no-new-items", Ready(book).Count == 38 &&
            JsonSerializer.Serialize(Ready(book).Cast<EntityDue>().ToArray()) == oldOnly &&
            Owners(fish).Count == 89 && book.AppointmentCount == 89);
        Check(Label + ".native-unaffected-by-logical-reserve", reserved.Physical == beforeCold.Physical &&
            ReferenceEquals(wheel, Wheel(fish)) && ReferenceEquals(fish, Provider(book)) &&
            ReferenceEquals(delivery, DeliveryScratch(book)) && DeliveryScratch(book).Length == 32);
        for (int i = 0; i < 6; i++)
        {
            DueUpdateResult changed = book.Arm(newer[i].Entity, 11, 20);
            Need(Label + ".change-immediate-" + i, changed.Status == DueUpdateStatus.Rescheduled &&
                !changed.Appointment.HasProviderTicket && changed.Appointment.DueTick == 20 &&
                !fish.TryCancel(newer[i].Ticket));
            newer[i] = changed.Appointment;
        }
        Short(book, 4, 44, Label + ".second-short");
        Check(Label + ".six-immediate-no-growth", Capacity(book) == reserved && Owners(fish).Count == 83 &&
            book.AppointmentCount == 83, CapacityEvidence(book));
        book.AdvanceTo(40);
        Short(book, 9, 127, Label + ".third-short");
        Check(Label + ".multi-physical-batches-retained", book.AppointmentCount == 0 &&
            Owners(fish).Count == 0 && Ready(book).Count == 127 && ReferenceEquals(delivery, DeliveryScratch(book)) &&
            DeliveryScratch(book).Length == 32);
        Check(Label + ".no-later-capacity-change", Capacity(book) == reserved, CapacityEvidence(book));
        Full(book, old.Concat(newer), Label + ".take-old-plus-new");
        Check(Label + ".final-cold-capacity-reuse", Capacity(book) == reserved && Owners(fish).Count == 0 &&
            book.AppointmentCount == 0 && Ready(book).Count == 0 && Watermarks(book).Count == 127 &&
            ReferenceEquals(fish, Provider(book)) && ReferenceEquals(wheel, Wheel(fish)) &&
            book.Capacity == 3 && book.RejectedDue == 0, CapacityEvidence(book));
    }
}
