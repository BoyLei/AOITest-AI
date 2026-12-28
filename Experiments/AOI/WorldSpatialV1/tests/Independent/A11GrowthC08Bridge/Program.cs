using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text.Json;
using AOITest.Research.Deadlines;
using WorldSpatial.V1.Contracts;
using WorldSpatial.V1.Deadline;
using WorldSpatial.V1.Deadline.EntityDue;

namespace WorldSpatial.A11Growth.C08Bridge.Independent;

/// <summary>真实内部宿主预约桥的窄功能见证；不是宿主接线验收。</summary>
internal static class Program
{
    private static readonly WorldSession session = new(661, 9);
    private static readonly EntityDue sentinel = new(new EntityHandle(session, 999, 13), 111, 222, 333);
    private static int count;
    private static int failures;

    private static int Main(string[] args)
    {
        Dictionary<string, Action> cases = new()
        {
            { "spare", Spare }, { "backlog", Backlog }, { "bounds", Bounds },
            { "retirement", Retirement }, { "access", Access }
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

    private static void Need(string label, bool passed)
    {
        Check(label, passed);
        if (!passed)
        {
            throw new InvalidOperationException("Fixture precondition " + label);
        }
    }

    private static object Read(object instance, string name)
    {
        FieldInfo field = instance.GetType().GetField(name, BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)
            ?? throw new MissingFieldException(instance.GetType().FullName, name);
        return field.GetValue(instance);
    }

    private static EntityDueBook Book(int capacity) => new(session, DeadlineProviderKind.FishMMO, capacity, 5, 64);
    private static EntityHandle Handle(int slot, long generation = 1) => new(session, slot, generation);
    private static IAoiDeadlineScheduler Provider(EntityDueBook book) => (IAoiDeadlineScheduler)Read(book, "scheduler");
    private static object Wheel(IAoiDeadlineScheduler p) => Read(p, "wheel");
    private static int PhysicalCapacity(IAoiDeadlineScheduler p) => ((Array)Read(p, "entries")).Length;
    private static int NativeCapacity(IAoiDeadlineScheduler p) => (int)Wheel(p).GetType().GetProperty("Capacity").GetValue(Wheel(p));
    private static IDictionary Watermarks(EntityDueBook book) => (IDictionary)Read(book, "generationWatermarks");
    private static IDictionary Appointments(EntityDueBook book) => (IDictionary)Read(book, "appointments");
    private static IList Ready(EntityDueBook book) => (IList)Read(book, "readyDue");
    private static IList Scratch(EntityDueBook book) => (IList)Read(book, "scratchSlots");
    private static long Sequence(EntityDueBook book) => (long)Read(book, "appointmentSequence");
    private static int DictCapacity(IDictionary dictionary) => (int)dictionary.GetType().GetMethod("EnsureCapacity").Invoke(dictionary, new object[] { 0 });
    private static int ListCapacity(IList list) => (int)list.GetType().GetProperty("Capacity").GetValue(list);

    /// <summary>真实容器与原物理轮的当前容量及逻辑水位记录数量。</summary>
    private readonly record struct Sizes
    {
        public Sizes(int appointments, int ready, int scratch, int watermarks, int physical, int native, int delivery)
        {
            Appointments = appointments;
            Ready = ready;
            Scratch = scratch;
            Watermarks = watermarks;
            Physical = physical;
            Native = native;
            Delivery = delivery;
        }

        public int Appointments { get; }
        public int Ready { get; }
        public int Scratch { get; }
        public int Watermarks { get; }
        public int Physical { get; }
        public int Native { get; }
        public int Delivery { get; }
    }

    private static Sizes Capacity(EntityDueBook book)
    {
        IAoiDeadlineScheduler p = Provider(book);
        return new Sizes(DictCapacity(Appointments(book)), ListCapacity(Ready(book)),
            ListCapacity(Scratch(book)), DictCapacity(Watermarks(book)), PhysicalCapacity(p), NativeCapacity(p),
            ((Array)Read(book, "deliveryScratch")).Length);
    }

    private static object[] References(EntityDueBook book)
    {
        IAoiDeadlineScheduler p = Provider(book);
        return new[] { p, Wheel(p), Read(p, "entries"), Read(p, "free"), Read(p, "farHeap"), Read(p, "readyHeap"),
            Appointments(book), Watermarks(book), Ready(book), Scratch(book), Read(book, "deliveryScratch") };
    }

    private static bool SameReferences(object[] a, object[] b) =>
        a.Length == b.Length && a.Zip(b).All(pair => ReferenceEquals(pair.First, pair.Second));

    private static string WatermarkSnapshot(EntityDueBook book) => JsonSerializer.Serialize(
        Watermarks(book).Keys.Cast<int>().OrderBy(x => x).Select(x => new { slot = x, generation = Watermarks(book)[x] }));

    private static EntityAppointment Arm(EntityDueBook book, EntityHandle handle, long due, string label)
    {
        DueUpdateResult result = book.Arm(handle, 3, due);
        Need(label, result.Status == DueUpdateStatus.Scheduled && result.Appointment.HasProviderTicket &&
            book.TryGetAppointment(handle, out EntityAppointment actual) && actual == result.Appointment);
        return result.Appointment;
    }

    private static bool NativeLive(EntityDueBook book, EntityAppointment a)
    {
        IAoiDeadlineScheduler p = Provider(book);
        int slot = (int)Read(a.Ticket, "Slot");
        object entry = ((Array)Read(p, "entries")).GetValue(slot);
        object native = Wheel(p);
        object[] args = { slot, 0u };
        bool found = (bool)native.GetType().GetMethod("TryGetDue").Invoke(native, args);
        DeadlineOwner owner = new(a.Entity.Slot, a.Entity.Generation);
        IDictionary owners = (IDictionary)Read(p, "owners");
        return found && (uint)args[1] == (uint)a.DueTick && owners.Contains(owner) &&
            (int)owners[owner] == slot && (DeadlineOwner)Read(entry, "Owner") == owner &&
            (long)Read(entry, "Due") == a.DueTick &&
            (long)Read(entry, "SlotGeneration") == (long)Read(a.Ticket, "Generation") &&
            (long)Read(entry, "Revision") == (long)Read(a.Ticket, "Revision") &&
            (long)Read(p, "epoch") == (long)Read(a.Ticket, "Epoch");
    }

    private static bool Original(EntityDueBook book, EntityAppointment a)
    {
        return book.TryGetAppointment(a.Entity, out EntityAppointment current) && current == a &&
            NativeLive(book, a);
    }

    private static void Hook(EntityDueBook book, Action action)
    {
        object p = Provider(book);
        PropertyInfo property = p.GetType().GetProperty("AfterNativeCapacityGrowth", BindingFlags.Instance | BindingFlags.NonPublic)
            ?? throw new InvalidOperationException("Missing actual C02 test-only hook");
        property.SetValue(p, action);
    }

    private static EntityDue Due(EntityAppointment a) => new(a.Entity, a.MotionRevision, a.AppointmentRevision, a.DueTick);

    private static void Drain(EntityDueBook book, long tick, IReadOnlyList<EntityAppointment> expected, string label)
    {
        book.AdvanceTo(tick);
        EntityDue[] output = Enumerable.Repeat(sentinel, expected.Count + 2).ToArray();
        DueCollectResult result = book.DrainDue(output);
        EntityDue[] actual = output.Take(result.Written).ToArray();
        Check(label + ".count", result.Status == DueCollectStatus.Complete && result.Required == expected.Count &&
            result.Written == expected.Count && result.Remaining == 0 && result.NowTick == tick);
        Check(label + ".exact-once", actual.ToHashSet().SetEquals(expected.Select(Due)) &&
            actual.ToHashSet().Count == actual.Length);
        Check(label + ".tail", output.Skip(expected.Count).All(x => x == sentinel));
        Check(label + ".repeat-empty", book.DrainDue(output).Written == 0);
    }

    private static void Spare()
    {
        const string Label = "P-C08.bridge.spare";
        using EntityDueBook book = Book(1);
        IAoiDeadlineScheduler p = Provider(book);
        EntityAppointment old = Arm(book, Handle(700, 9), 40, Label + ".old");
        Need(Label + ".full-real", Capacity(book).Physical == 1 && NativeLive(book, old) && book.AppointmentCount == 1);
        object wheel = Wheel(p);
        long revision = Sequence(book);
        string watermarks = WatermarkSnapshot(book);
        Sizes before = Capacity(book);
        object[] originalRefs = References(book);
        book.ReserveForHost(0);
        Check(Label + ".healthy-zero-no-resize", before == Capacity(book) && SameReferences(originalRefs, References(book)) &&
            Original(book, old) && WatermarkSnapshot(book) == watermarks && Sequence(book) == revision);
        int hits = 0;
        bool markerOld = false;
        Hook(book, () =>
        {
            hits++;
            markerOld = ReferenceEquals(p, Provider(book)) && ReferenceEquals(wheel, Wheel(p)) &&
                PhysicalCapacity(p) == 1 && NativeCapacity(p) == 2 && Original(book, old) &&
                Sequence(book) == revision && WatermarkSnapshot(book) == watermarks && book.NowTick == 5;
            Console.WriteLine(JsonSerializer.Serialize(new { marker = Label + ".real-native-growth", markerOld, capacities = Capacity(book),
                book.NowTick, slot = Read(old.Ticket, "Slot"), generation = Read(old.Ticket, "Generation"),
                ticketRevision = Read(old.Ticket, "Revision"), epoch = Read(old.Ticket, "Epoch") }));
        });
        book.ReserveForHost(1);
        Check(Label + ".physical-extra-one", PhysicalCapacity(p) >= 2 && NativeCapacity(p) >= 2, Capacity(book).ToString());
        Check(Label + ".true-growth-retains-old", hits == 1 && markerOld);
        Check(Label + ".same-old-receipt", Original(book, old) && Sequence(book) == revision &&
            WatermarkSnapshot(book) == watermarks && book.NowTick == 5 && book.Capacity == 1);
        Check(Label + ".same-provider-wheel", ReferenceEquals(p, Provider(book)) && ReferenceEquals(wheel, Wheel(p)));
        Sizes ready = Capacity(book);
        object[] warmed = References(book);
        book.ReserveForHost(1);
        book.ReserveForHost(0);
        Check(Label + ".repeat-no-grow", hits == 1 && Capacity(book) == ready && SameReferences(warmed, References(book)));
        Check(Label + ".repeat-old-original", Original(book, old) && Sequence(book) == revision &&
            WatermarkSnapshot(book) == watermarks && book.NowTick == 5);
        Drain(book, 40, new[] { old }, Label + ".real-delivery");
    }

    private static void Backlog()
    {
        const string Label = "P-C08.bridge.backlog";
        using EntityDueBook book = Book(1);
        IAoiDeadlineScheduler p = Provider(book);
        object wheel = Wheel(p);
        List<EntityAppointment> early = new();
        for (int i = 0; i < 3; i++)
        {
            early.Add(Arm(book, Handle(2000000 + i * 5003), 20, Label + ".early-" + i));
        }
        book.AdvanceTo(20);
        EntityDue[] shortBuffer = { sentinel };
        DueCollectResult shortRead = book.DrainDue(shortBuffer);
        Need(Label + ".actual-old-retained", shortRead.Status == DueCollectStatus.InsufficientCapacity &&
            shortRead.Required == 3 && shortRead.Written == 0 && shortBuffer[0] == sentinel &&
            Ready(book).Count == 3 && book.AppointmentCount == 0);
        EntityDue[] oldReady = Ready(book).Cast<EntityDue>().ToArray();
        List<EntityAppointment> late = new();
        for (int i = 0; i < 4; i++)
        {
            late.Add(Arm(book, Handle(100000000 + i * 31009), 40, Label + ".late-" + i));
        }
        Need(Label + ".no-new-due", book.NowTick == 20 && book.AppointmentCount == 4 && Ready(book).Count == 3 &&
            late.All(a => a.DueTick > 20 && NativeLive(book, a)));
        long revision = Sequence(book);
        string watermarks = WatermarkSnapshot(book);
        Sizes previous = Capacity(book);
        book.ReserveForHost(4);
        Sizes grown = Capacity(book);
        Check(Label + ".cold-old-plus-future", grown.Ready >= 7 && grown.Scratch >= 4 &&
            grown.Appointments >= 4, $"before={previous};after={grown};oldReady={Ready(book).Count}");
        Check(Label + ".cold-spare-physical", grown.Physical >= 5 && grown.Native >= 5);
        Check(Label + ".no-add-or-watermark-fiction", Ready(book).Cast<EntityDue>().SequenceEqual(oldReady) &&
            book.AppointmentCount == 4 && WatermarkSnapshot(book) == watermarks && grown.Watermarks == previous.Watermarks &&
            Sequence(book) == revision && book.NowTick == 20);
        Check(Label + ".all-new-old-receipts", late.All(a => Original(book, a)));
        Check(Label + ".same-original-provider", ReferenceEquals(p, Provider(book)) && ReferenceEquals(wheel, Wheel(p)));
        object[] afterReserve = References(book);
        book.ReserveForHost(0);
        book.ReserveForHost(4);
        Check(Label + ".repeat-stable", Capacity(book) == grown && SameReferences(afterReserve, References(book)) &&
            Ready(book).Cast<EntityDue>().SequenceEqual(oldReady) && late.All(a => Original(book, a)));
        Drain(book, 40, early.Concat(late).ToArray(), Label + ".actual-seven");
        Check(Label + ".capacity-stays-reserved-after-drain", Capacity(book) == grown && book.AppointmentCount == 0 &&
            Ready(book).Count == 0 && SameReferences(afterReserve, References(book)));
    }

    private static bool Throws<T>(Action action, Func<T, bool> reason) where T : Exception
    {
        try
        {
            action();
            return false;
        }
        catch (T ex)
        {
            return reason(ex);
        }
    }

    private static void Bounds()
    {
        const string Label = "N-C08.bridge.bounds";
        using EntityDueBook book = Book(2);
        EntityAppointment old = Arm(book, Handle(18, 2), 40, Label + ".old");
        Sizes original = Capacity(book);
        object[] refs = References(book);
        long version = Sequence(book);
        string watermarks = WatermarkSnapshot(book);
        Check(Label + ".minus-one-exact", Throws<ArgumentOutOfRangeException>(() => book.ReserveForHost(-1),
            ex => ex.ParamName == "recordUpperBound"));
        Check(Label + ".checked-int-overflow", Throws<OverflowException>(() => book.ReserveForHost(int.MaxValue), ex => ex != null));
        Check(Label + ".physical-safe-bound-reject", Throws<ArgumentOutOfRangeException>(() => book.ReserveForHost(int.MaxValue / 2 + 1),
            ex => ex.ParamName == "recordUpperBound"));
        Check(Label + ".no-allocation-or-old-write", Capacity(book) == original && SameReferences(refs, References(book)) &&
            Original(book, old) && WatermarkSnapshot(book) == watermarks && Sequence(book) == version && book.NowTick == 5);
        Drain(book, 40, new[] { old }, Label + ".actual-old-delivery");
    }

    private static void Retirement()
    {
        const string Label = "N-C08.bridge.retirement";
        using EntityDueBook book = Book(1);
        IAoiDeadlineScheduler p = Provider(book);
        object wheel = Wheel(p);
        EntityAppointment old = Arm(book, Handle(321), 40, Label + ".old");
        long revision = Sequence(book);
        string watermarks = WatermarkSnapshot(book);
        int hits = 0;
        bool actualMiddle = false;
        Hook(book, () =>
        {
            hits++;
            actualMiddle = NativeCapacity(p) == 2 && PhysicalCapacity(p) == 1 &&
                Original(book, old) && book.NowTick == 5 && ReferenceEquals(wheel, Wheel(p));
            Console.WriteLine(JsonSerializer.Serialize(new { marker = Label + ".real-post-native", actualMiddle, sizes = Capacity(book) }));
            throw new OutOfMemoryException("C08-independent-resource-boundary");
        });
        Check(Label + ".true-resource-fault", Throws<OutOfMemoryException>(() => book.ReserveForHost(1),
            ex => ex.Message == "C08-independent-resource-boundary"));
        Check(Label + ".retired-actual-mixed-capacity", hits == 1 && actualMiddle && (bool)Read(p, "faulted") &&
            NativeCapacity(p) == 2 && PhysicalCapacity(p) == 1);
        Check(Label + ".zero-health-reject", Throws<InvalidOperationException>(() => book.ReserveForHost(0),
            ex => ex.Message == "Deadline scheduler retired after capacity growth failure."));
        Check(Label + ".positive-health-reject", Throws<InvalidOperationException>(() => book.ReserveForHost(1),
            ex => ex.Message == "Deadline scheduler retired after capacity growth failure."));
        Check(Label + ".retired-diagnostics-only", book.TryGetAppointment(old.Entity, out EntityAppointment logical) &&
            logical == old && Sequence(book) == revision && WatermarkSnapshot(book) == watermarks && book.NowTick == 5 &&
            ReferenceEquals(p, Provider(book)) && ReferenceEquals(wheel, Wheel(p)) && hits == 1);
    }

    private static void Access()
    {
        const string Label = "P-C08.bridge.access";
        Type type = typeof(EntityDueBook);
        MethodInfo method = type.GetMethod("ReserveForHost", BindingFlags.NonPublic | BindingFlags.Instance, null,
            new[] { typeof(int) }, null);
        Check(Label + ".actual-internal-not-public", method != null && method.IsAssembly &&
            method.ReturnType == typeof(void) && type.GetMethod("ReserveForHost") == null);
        Check(Label + ".only-two-trusted-friends", type.Assembly.GetCustomAttributes<InternalsVisibleToAttribute>()
            .Select(a => a.AssemblyName).ToHashSet().SetEquals(new[] { "WorldSpatial.A23", "WorldSpatial.A24" }));
        Check(Label + ".actual-public-arm-remains", type.GetMethod("Arm", new[] { typeof(EntityHandle), typeof(long), typeof(long) }) != null);
    }
}
