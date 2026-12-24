using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Text.Json;
using AOITest.Research.Deadlines;
using FishMMO.Core;
using WorldSpatial.V1.Deadline;

namespace Independent.A11GrowthC03;

/// <summary>真实标准 public TrySchedule 满槽增长及先合法性门禁；不执行规模/性能。</summary>
internal static class Program
{
    private static int checks;
    private static int failures;
    private static readonly string[] arrayNames = { "entries", "farHeap", "readyHeap", "free" };

    private static bool That(string id, bool ok)
    {
        checks++;
        if (!ok)
        {
            failures++;
        }
        Console.WriteLine(JsonSerializer.Serialize(new { kind = "assert", id, ok }));
        return ok;
    }

    private static FieldInfo FieldInfoFor(object instance, string name) =>
        instance.GetType().GetField(name, BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance);

    private static object Field(object instance, string name) => FieldInfoFor(instance, name).GetValue(instance);

    private static T Value<T>(object instance, string name) => (T)Field(instance, name);

    private static bool InvalidAtFull(IAoiDeadlineScheduler standard, FishMMODeadlineScheduler fish, DeadlineOwner owner,
        long due, List<(int Before, int Native)> growth, string id)
    {
        object[] arrays = arrayNames.Select(name => Field(fish, name)).ToArray();
        Array entries = (Array)((Array)arrays[0]).Clone();
        Dictionary<DeadlineOwner, int> owners = new(Value<Dictionary<DeadlineOwner, int>>(fish, "owners"));
        int capacity = fish.ReservedCapacity;
        long time = standard.NowTick;
        long sequence = Value<long>(fish, "sequence");
        long epoch = Value<long>(fish, "epoch");
        int growthBefore = growth.Count;
        TimerWheel wheel = Value<TimerWheel>(fish, "wheel");
        int beforeCount = wheel.Count;
        uint beforeTick = wheel.CurrentTick;
        bool rejected = !standard.TrySchedule(owner, due, out DeadlineTicket result) && !result.IsIssued;
        return That(id, rejected && growth.Count == growthBefore && fish.ReservedCapacity == capacity &&
            Value<int>(fish, "freeCount") == 0 && standard.NowTick == time && Value<long>(fish, "sequence") == sequence &&
            Value<long>(fish, "epoch") == epoch && ReferenceEquals(wheel, Field(fish, "wheel")) &&
            wheel.Capacity == capacity && wheel.Count == beforeCount && wheel.CurrentTick == beforeTick &&
            arrayNames.Select(name => Field(fish, name)).Zip(arrays).All(pair => ReferenceEquals(pair.First, pair.Second)) &&
            Value<Array>(fish, "entries").Cast<object>().SequenceEqual(entries.Cast<object>()) &&
            Value<Dictionary<DeadlineOwner, int>>(fish, "owners").Count == owners.Count &&
            owners.All(pair => Value<Dictionary<DeadlineOwner, int>>(fish, "owners").TryGetValue(pair.Key, out int slot) && slot == pair.Value));
    }

    private static bool NewTicket(IAoiDeadlineScheduler standard, FishMMODeadlineScheduler fish, DeadlineOwner owner, long due,
        int expectedCapacity, int expectedGrowth, List<(int Before, int Native)> growth, string id, out DeadlineTicket ticket)
    {
        TimerWheel wheel = Value<TimerWheel>(fish, "wheel");
        long time = standard.NowTick;
        long epoch = Value<long>(fish, "epoch");
        bool issued = standard.TrySchedule(owner, due, out ticket);
        return That(id, issued && ticket.IsIssued && ticket.Epoch == epoch && standard.NowTick == time &&
            fish.ReservedCapacity == expectedCapacity && ReferenceEquals(wheel, Field(fish, "wheel")) &&
            wheel.Capacity == expectedCapacity && growth.Count == expectedGrowth);
    }

    private static bool SameTicketEntry(FishMMODeadlineScheduler fish, DeadlineTicket ticket, DeadlineOwner owner, long due,
        string id)
    {
        object entry = Value<Array>(fish, "entries").GetValue(ticket.Slot);
        return That(id, Value<DeadlineOwner>(entry, "Owner") == owner && Value<long>(entry, "Due") == due &&
            Value<long>(entry, "SlotGeneration") == ticket.Generation && Value<long>(entry, "Revision") == ticket.Revision &&
            Value<long>(fish, "epoch") == ticket.Epoch &&
            Value<Dictionary<DeadlineOwner, int>>(fish, "owners").TryGetValue(owner, out int slot) && slot == ticket.Slot);
    }

    private static bool Deliver(IAoiDeadlineScheduler standard, DeadlineOwner owner, DeadlineTicket expected, long due, bool moreExpected,
        string id)
    {
        DeadlineDue[] item = new DeadlineDue[1];
        int count = standard.DrainDue(item, 0, 1, out bool more);
        return That(id, count == 1 && more == moreExpected && item[0].Owner == owner &&
            item[0].Ticket == expected && item[0].DueTick == due);
    }

    private static void Normal()
    {
        using IAoiDeadlineScheduler standard = DeadlineProviders.CreateFishMMO(2, 7, 16);
        FishMMODeadlineScheduler fish = (FishMMODeadlineScheduler)standard;
        TimerWheel originalWheel = Value<TimerWheel>(fish, "wheel");
        List<(int Before, int Native)> growth = new();
        fish.AfterNativeCapacityGrowth = () =>
            growth.Add((fish.ReservedCapacity, originalWheel.Capacity));
        DeadlineOwner a = new(1, 1);
        DeadlineOwner b = new(2, 1);
        DeadlineOwner c = new(3, 1);
        DeadlineOwner d = new(4, 1);
        DeadlineOwner e = new(5, 1);
        if (!NewTicket(standard, fish, a, 10, 2, 0, growth, "P-C03.first", out DeadlineTicket first) ||
            !NewTicket(standard, fish, b, 20, 2, 0, growth, "P-C03.second", out DeadlineTicket second))
        {
            return;
        }
        bool full = That("P-C03.full2", Value<int>(fish, "freeCount") == 0 && growth.Count == 0);
        full &= InvalidAtFull(standard, fish, new DeadlineOwner(-1, 1), 30, growth, "N-C03.invalid.full2.negativeSlot");
        full &= InvalidAtFull(standard, fish, new DeadlineOwner(3, 0), 30, growth, "N-C03.invalid.full2.zeroGeneration");
        full &= InvalidAtFull(standard, fish, new DeadlineOwner(3, -1), 30, growth, "N-C03.invalid.full2.negativeGeneration");
        full &= InvalidAtFull(standard, fish, default, 30, growth, "N-C03.invalid.full2.defaultOwner");
        full &= InvalidAtFull(standard, fish, c, 6, growth, "N-C03.invalid.full2.past");
        full &= InvalidAtFull(standard, fish, c, 7, growth, "N-C03.invalid.full2.sameTick");
        full &= InvalidAtFull(standard, fish, a, 30, growth, "N-C03.invalid.full2.duplicate");
        if (!full || !NewTicket(standard, fish, c, 15, 4, 1, growth, "P-C03.third", out DeadlineTicket third))
        {
            return;
        }
        That("P-C03.firstPreservedAfterThird", SameTicketEntry(fish, first, a, 10, "P-C03.firstEntry") &&
            SameTicketEntry(fish, second, b, 20, "P-C03.secondEntry"));
        if (!NewTicket(standard, fish, d, 20, 4, 1, growth, "P-C03.fourth", out DeadlineTicket fourth))
        {
            return;
        }
        bool full4 = That("P-C03.full4", Value<int>(fish, "freeCount") == 0 && growth.Count == 1);
        full4 &= InvalidAtFull(standard, fish, d, 31, growth, "N-C03.invalid.full4.duplicate");
        full4 &= InvalidAtFull(standard, fish, e, 7, growth, "N-C03.invalid.full4.sameTick");
        if (!full4 || !NewTicket(standard, fish, e, 30, 8, 2, growth, "P-C03.fifth", out DeadlineTicket fifth))
        {
            return;
        }
        That("P-C03.actualGrowthEdges", growth.SequenceEqual(new[] { (2, 4), (4, 8) }));
        That("P-C03.sameNativeWheel", ReferenceEquals(originalWheel, Field(fish, "wheel")));
        SameTicketEntry(fish, first, a, 10, "P-C03.firstEntryAfterFifth");
        SameTicketEntry(fish, second, b, 20, "P-C03.secondEntryAfterFifth");
        SameTicketEntry(fish, third, c, 15, "P-C03.thirdEntryAfterFifth");
        SameTicketEntry(fish, fourth, d, 20, "P-C03.fourthEntryAfterFifth");
        SameTicketEntry(fish, fifth, e, 30, "P-C03.fifthEntry");
        That("P-C03.singleTicketIdentity", new[] { second, third, fourth, fifth }.All(ticket =>
            ReferenceEquals(first.Identity, ticket.Identity) && ticket.Epoch == first.Epoch));
        standard.AdvanceTo(10);
        Deliver(standard, a, first, 10, false, "P-C03.delivery1");
        standard.AdvanceTo(15);
        Deliver(standard, c, third, 15, false, "P-C03.delivery3");
        standard.AdvanceTo(20);
        Deliver(standard, b, second, 20, true, "P-C03.delivery2");
        Deliver(standard, d, fourth, 20, false, "P-C03.delivery4");
        standard.AdvanceTo(30);
        Deliver(standard, e, fifth, 30, false, "P-C03.delivery5");
        That("P-C03.finalEmpty", standard.DrainDue(new DeadlineDue[1], 0, 1, out bool more) == 0 && !more &&
            Value<Dictionary<DeadlineOwner, int>>(fish, "owners").Count == 0 && Value<int>(fish, "freeCount") == 8 &&
            standard.NowTick == 30 && originalWheel.Count == 0);
    }

    private static void RevisionBoundary()
    {
        using IAoiDeadlineScheduler standard = DeadlineProviders.CreateFishMMO(1, 7);
        FishMMODeadlineScheduler fish = (FishMMODeadlineScheduler)standard;
        TimerWheel wheel = Value<TimerWheel>(fish, "wheel");
        int calls = 0;
        fish.AfterNativeCapacityGrowth = () => calls++;
        DeadlineOwner a = new(50, 1);
        if (!That("P-C03.revision.initialTicket", standard.TrySchedule(a, 20, out DeadlineTicket original) && original.IsIssued))
        {
            return;
        }
        // Controlled unreachable-scale sequence boundary; not a capacity allocation or provider substitute.
        FieldInfoFor(fish, "sequence").SetValue(fish, long.MaxValue);
        That("N-C03.revision.beforeGrowth", !standard.TrySchedule(new DeadlineOwner(51, 1), 30, out DeadlineTicket rejected) &&
            !rejected.IsIssued && calls == 0 && fish.ReservedCapacity == 1 && standard.NowTick == 7 &&
            wheel.Capacity == 1 && wheel.Count == 1 && Value<long>(fish, "sequence") == long.MaxValue);
        SameTicketEntry(fish, original, a, 20, "P-C03.revision.oldEntry");
        standard.AdvanceTo(20);
        Deliver(standard, a, original, 20, false, "P-C03.revision.oldDelivery");
    }

    private static void Fault()
    {
        using IAoiDeadlineScheduler standard = DeadlineProviders.CreateFishMMO(2, 7);
        FishMMODeadlineScheduler fish = (FishMMODeadlineScheduler)standard;
        TimerWheel wheel = Value<TimerWheel>(fish, "wheel");
        int hits = 0;
        bool mid = false;
        That("P-C03.resource.initial1", standard.TrySchedule(new DeadlineOwner(60, 1), 20, out DeadlineTicket a) && a.IsIssued);
        That("P-C03.resource.initial2", standard.TrySchedule(new DeadlineOwner(61, 1), 21, out DeadlineTicket b) && b.IsIssued);
        fish.AfterNativeCapacityGrowth = () =>
        {
            hits++;
            mid = wheel.Capacity == 4 && fish.ReservedCapacity == 2 && wheel.IsScheduled(a.Slot) && wheel.IsScheduled(b.Slot);
            throw new OutOfMemoryException("C03 controlled auto-reserve resource fault");
        };
        bool propagated = false;
        DeadlineTicket pending = default;
        try
        {
            _ = standard.TrySchedule(new DeadlineOwner(62, 1), 23, out pending);
        }
        catch (OutOfMemoryException error)
        {
            propagated = error.Message == "C03 controlled auto-reserve resource fault";
        }
        That("N-C03.resource.autoGrowthPropagation", propagated && !pending.IsIssued && hits == 1 && mid &&
            standard.NowTick == 7 && fish.ReservedCapacity == 2 && wheel.Capacity == 4 &&
            Value<Dictionary<DeadlineOwner, int>>(fish, "owners").Count == 2);
        bool blocked = false;
        try
        {
            _ = standard.TrySchedule(new DeadlineOwner(63, 1), 24, out _);
        }
        catch (InvalidOperationException error)
        {
            blocked = error.Message == "Deadline scheduler retired after capacity growth failure.";
        }
        That("N-C03.resource.retired", blocked && hits == 1 && standard.NowTick == 7);
    }

    private static int Main(string[] args)
    {
        string mode = args.Length == 0 ? "all" : args.Length == 1 ? args[0] : string.Empty;
        if (mode != "all" && mode != "normal" && mode != "revision" && mode != "fault")
        {
            return 2;
        }
        if (mode == "all" || mode == "normal")
        {
            Normal();
        }
        if (mode == "all" || mode == "revision")
        {
            RevisionBoundary();
        }
        if (mode == "all" || mode == "fault")
        {
            Fault();
        }
        bool passed = checks > 0 && failures == 0;
        Console.WriteLine(JsonSerializer.Serialize(new { kind = "result", card = "C03", mode, checks, failures, passed,
            realOomAttempted = false, scaleExecuted = false }));
        return passed ? 0 : 1;
    }
}
