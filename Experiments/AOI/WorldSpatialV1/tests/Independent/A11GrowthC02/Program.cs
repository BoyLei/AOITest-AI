using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Text.Json;
using AOITest.Research.Deadlines;
using FishMMO.Core;
using WorldSpatial.V1.Deadline;

namespace Independent.A11GrowthC02;

/// <summary>真实原位扩容和中段资源故障独立验证；不执行自动满槽增长、性能或真实OOM。</summary>
internal static class Program
{
    private static int checks;
    private static int failures;
    private static readonly string[] arrayNames = { "entries", "farHeap", "readyHeap", "free" };
    private static readonly string[] wheelArrayNames = { "heads", "next", "previous", "slotOf", "dueTicks" };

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

    private static object Field(object instance, string name) =>
        instance.GetType().GetField(name, BindingFlags.NonPublic | BindingFlags.Public | BindingFlags.Instance).GetValue(instance);

    private static T Value<T>(object instance, string name) => (T)Field(instance, name);

    private static Array ArrayField(object instance, string name) => Value<Array>(instance, name);

    private static bool EqualPrefix(Array actual, Array expected) =>
        actual.Cast<object>().Take(expected.Length).SequenceEqual(expected.Cast<object>());

    private static long OrderValue(Array entries, int slot, string name) =>
        Value<long>(entries.GetValue(slot), name);

    private static bool HeapOrdered(int[] slots, Array entries, string location)
    {
        for (int i = 0; i < slots.Length; i++)
        {
            int slot = slots[i];
            if (slot < 0 || slot >= entries.Length)
            {
                return false;
            }
            object item = entries.GetValue(slot);
            if (Value<int>(item, "HeapIndex") != i || Field(item, "Location").ToString() != location)
            {
                return false;
            }
            if (i > 0)
            {
                int parent = slots[(i - 1) / 2];
                long due = OrderValue(entries, slot, "Due");
                long parentDue = OrderValue(entries, parent, "Due");
                if (due < parentDue || (due == parentDue &&
                    OrderValue(entries, slot, "Revision") < OrderValue(entries, parent, "Revision")))
                {
                    return false;
                }
            }
        }
        return true;
    }

    private static bool Partition(FishMMODeadlineScheduler fish, string label)
    {
        Array entries = ArrayField(fish, "entries");
        TimerWheel wheel = Value<TimerWheel>(fish, "wheel");
        Dictionary<DeadlineOwner, int> owners = Value<Dictionary<DeadlineOwner, int>>(fish, "owners");
        int[] free = Value<int[]>(fish, "free").Take(Value<int>(fish, "freeCount")).ToArray();
        int[] far = Value<int[]>(fish, "farHeap").Take(Value<int>(fish, "farCount")).ToArray();
        int[] ready = Value<int[]>(fish, "readyHeap").Take(Value<int>(fish, "readyCount")).ToArray();
        HashSet<int> freeSet = new(free);
        HashSet<int> farSet = new(far);
        HashSet<int> readySet = new(ready);
        bool valid = free.Length == freeSet.Count && far.Length == farSet.Count && ready.Length == readySet.Count &&
            free.Concat(far).Concat(ready).All(slot => slot >= 0 && slot < entries.Length);
        bool physical = true;
        int wheelCount = 0;
        int liveCount = 0;
        for (int i = 0; i < entries.Length; i++)
        {
            object entry = entries.GetValue(i);
            string location = Field(entry, "Location").ToString();
            DeadlineOwner owner = Value<DeadlineOwner>(entry, "Owner");
            bool scheduled = wheel.TryGetDue(i, out uint due);
            if (location == "Free")
            {
                valid &= freeSet.Contains(i) && !farSet.Contains(i) && !readySet.Contains(i) && !owner.IsValid;
                physical &= !scheduled;
            }
            else
            {
                liveCount++;
                valid &= !freeSet.Contains(i) && owners.TryGetValue(owner, out int slot) && slot == i;
                if (location == "Wheel")
                {
                    wheelCount++;
                    valid &= !farSet.Contains(i) && !readySet.Contains(i);
                    physical &= scheduled && due == unchecked((uint)Value<long>(entry, "Due"));
                }
                else if (location == "Far")
                {
                    valid &= farSet.Contains(i) && !readySet.Contains(i);
                    physical &= !scheduled;
                }
                else if (location == "Ready")
                {
                    valid &= readySet.Contains(i) && !farSet.Contains(i);
                    physical &= !scheduled;
                }
                else
                {
                    valid = false;
                }
            }
        }
        bool passed = That(label + ".partition", valid && liveCount == owners.Count &&
            entries.Length == owners.Count + free.Length &&
            owners.Values.Distinct().Count() == owners.Count);
        passed &= That(label + ".nativeScheduleMap", physical && wheelCount == wheel.Count);
        passed &= That(label + ".farReadyOrdering", HeapOrdered(far, entries, "Far") && HeapOrdered(ready, entries, "Ready"));
        return passed;
    }

    private static bool Grow(FishMMODeadlineScheduler fish, int need, int target, string label)
    {
        int oldCapacity = fish.ReservedCapacity;
        object[] oldArrays = arrayNames.Select(name => Field(fish, name)).ToArray();
        Array oldEntries = (Array)((Array)oldArrays[0]).Clone();
        int freeCount = Value<int>(fish, "freeCount");
        int[] oldFree = ((int[])oldArrays[3]).Take(freeCount).ToArray();
        int[] oldFar = ((int[])oldArrays[1]).Take(Value<int>(fish, "farCount")).ToArray();
        int[] oldReady = ((int[])oldArrays[2]).Take(Value<int>(fish, "readyCount")).ToArray();
        Dictionary<DeadlineOwner, int> oldOwnerMap = Value<Dictionary<DeadlineOwner, int>>(fish, "owners");
        Dictionary<DeadlineOwner, int> oldOwners = new(oldOwnerMap);
        List<int> fired = Value<List<int>>(fish, "fired");
        int[] oldFired = fired.ToArray();
        TimerWheel wheel = Value<TimerWheel>(fish, "wheel");
        Array[] oldWheelArrays = wheelArrayNames.Select(name => (Array)ArrayField(wheel, name).Clone()).ToArray();
        object oldHeads = Field(wheel, "heads");
        int oldWheelCount = wheel.Count;
        int oldSlots = wheel.Slots;
        uint oldWheelTick = wheel.CurrentTick;
        long oldTick = fish.NowTick;
        long oldEpoch = Value<long>(fish, "epoch");
        long oldSequence = Value<long>(fish, "sequence");
        bool reserved;
        try
        {
            reserved = DeadlineProviders.TryReserveCapacity(fish, need);
        }
        catch (Exception error)
        {
            Console.WriteLine(JsonSerializer.Serialize(new { kind = "reserve-error", label, type = error.GetType().Name, error.Message }));
            return That(label + ".reserve", false);
        }
        bool passed = That(label + ".reserve", reserved && fish.ReservedCapacity == target);
        Array entries = ArrayField(fish, "entries");
        passed &= That(label + ".adapterArrays", arrayNames.All(name =>
            ArrayField(fish, name).Length == target));
        passed &= That(label + ".oldEntries", EqualPrefix(entries, oldEntries));
        int[] newFar = Value<int[]>(fish, "farHeap");
        int[] newReady = Value<int[]>(fish, "readyHeap");
        passed &= That(label + ".farPrefix", Value<int>(fish, "farCount") == oldFar.Length &&
            newFar.Take(oldFar.Length).SequenceEqual(oldFar));
        passed &= That(label + ".readyPrefix", Value<int>(fish, "readyCount") == oldReady.Length &&
            newReady.Take(oldReady.Length).SequenceEqual(oldReady));
        int[] newFree = Value<int[]>(fish, "free").Take(Value<int>(fish, "freeCount")).ToArray();
        passed &= That(label + ".freePrefix", newFree.Take(freeCount).SequenceEqual(oldFree));
        passed &= That(label + ".newFreeSlots", newFree.Length == freeCount + target - oldCapacity &&
            newFree.Skip(freeCount).OrderBy(i => i).SequenceEqual(Enumerable.Range(oldCapacity, target - oldCapacity)));
        bool initial = entries.Length == target;
        for (int i = oldCapacity; i < entries.Length; i++)
        {
            object item = entries.GetValue(i);
            initial &= Field(item, "Location").ToString() == "Free" &&
                Value<long>(item, "SlotGeneration") == 0 && Value<long>(item, "Revision") == 0 &&
                Value<long>(item, "Due") == 0 && !Value<DeadlineOwner>(item, "Owner").IsValid;
        }
        passed &= That(label + ".newEntriesInitial", initial);
        Dictionary<DeadlineOwner, int> currentOwners = Value<Dictionary<DeadlineOwner, int>>(fish, "owners");
        passed &= That(label + ".ownerMap", currentOwners.Count == oldOwners.Count &&
            oldOwners.All(pair => currentOwners.TryGetValue(pair.Key, out int slot) && slot == pair.Value) &&
            currentOwners.EnsureCapacity(0) >= target);
        List<int> currentFired = Value<List<int>>(fish, "fired");
        passed &= That(label + ".firedReserve", currentFired.SequenceEqual(oldFired) && currentFired.Capacity >= target);
        TimerWheel currentWheel = Value<TimerWheel>(fish, "wheel");
        passed &= That(label + ".nativeCapacity", ReferenceEquals(wheel, currentWheel) && wheel.Capacity >= target &&
            wheel.Capacity > oldCapacity && wheel.Slots == oldSlots);
        passed &= That(label + ".nativeHeads", ReferenceEquals(oldHeads, Field(wheel, "heads")) &&
            EqualPrefix(ArrayField(wheel, "heads"), oldWheelArrays[0]));
        bool wheelPrefixes = true;
        for (int i = 1; i < wheelArrayNames.Length; i++)
        {
            wheelPrefixes &= EqualPrefix(ArrayField(wheel, wheelArrayNames[i]), oldWheelArrays[i]);
        }
        passed &= That(label + ".nativeOldLinks", wheelPrefixes &&
            Value<int[]>(wheel, "slotOf").Skip(oldWheelArrays[3].Length).All(slot => slot == -1));
        passed &= That(label + ".sameClockEpochSequence", fish.NowTick == oldTick && wheel.CurrentTick == oldWheelTick &&
            wheel.Count == oldWheelCount && Value<long>(fish, "epoch") == oldEpoch &&
            Value<long>(fish, "sequence") == oldSequence);
        Console.WriteLine(JsonSerializer.Serialize(new { kind = "growth", label, oldCapacity, target, nativeCapacity = wheel.Capacity,
            ready = oldReady.Length, far = oldFar.Length, wheel = oldWheelCount, oldFree = freeCount }));
        if (!passed)
        {
            return false;
        }
        return Partition(fish, label);
    }

    private static bool Schedule(FishMMODeadlineScheduler fish, int ownerSlot, long due, string label, out DeadlineTicket ticket) =>
        That(label, fish.TrySchedule(new DeadlineOwner(ownerSlot, 1), due, out ticket) && ticket.IsIssued);

    private static bool Receive(FishMMODeadlineScheduler fish, int ownerSlot, long due, DeadlineTicket ticket, bool expectedMore, string label)
    {
        DeadlineDue[] box = new DeadlineDue[1];
        int count = fish.DrainDue(box, 0, 1, out bool more);
        return That(label, count == 1 && more == expectedMore && box[0].Owner == new DeadlineOwner(ownerSlot, 1) &&
            box[0].DueTick == due && box[0].Ticket == ticket);
    }

    private static void Mixed()
    {
        const long FarDue1 = (long)int.MaxValue + 100;
        const long FarDue2 = (long)int.MaxValue + 150;
        using FishMMODeadlineScheduler fish = new(8, 0, 16);
        That("P-C02.mixed.actualCapability", fish is IDeadlineCapacityReservation &&
            ((IDeadlineCapacityReservation)fish).ReservedCapacity == 8);
        bool fixture = Schedule(fish, 10, 10, "P-C02.mixed.ready1", out DeadlineTicket r1);
        fixture &= Schedule(fish, 11, 10, "P-C02.mixed.ready2", out DeadlineTicket r2);
        fixture &= Schedule(fish, 12, 40, "P-C02.mixed.wheel1", out DeadlineTicket w1);
        fixture &= Schedule(fish, 13, 40, "P-C02.mixed.wheel2", out DeadlineTicket w2);
        fixture &= Schedule(fish, 14, FarDue1, "P-C02.mixed.far1", out DeadlineTicket f1);
        fixture &= Schedule(fish, 15, FarDue2, "P-C02.mixed.far2", out DeadlineTicket f2);
        fixture &= Schedule(fish, 16, 60, "P-C02.mixed.cancellable", out DeadlineTicket canceled);
        fixture &= That("P-C02.mixed.freeOldGeneration", fish.TryCancel(canceled) &&
            Value<long>(ArrayField(fish, "entries").GetValue(canceled.Slot), "SlotGeneration") == canceled.Generation);
        if (!fixture)
        {
            return;
        }
        fish.AdvanceTo(10);
        bool mixed = That("P-C02.mixed.fixtureLocations", Value<int>(fish, "readyCount") == 2 &&
            Value<int>(fish, "farCount") == 2 && Value<TimerWheel>(fish, "wheel").Count == 2 &&
            Value<int>(fish, "freeCount") == 2);
        mixed &= Partition(fish, "P-C02.mixed.before");
        if (!mixed || !Grow(fish, 9, 16, "P-C02.grow1") ||
            !Grow(fish, 20, 32, "P-C02.grow2") ||
            !Grow(fish, 75, 75, "P-C02.grow3"))
        {
            return;
        }
        object[] currentArrays = arrayNames.Select(name => Field(fish, name)).ToArray();
        That("P-C02.noOp", DeadlineProviders.TryReserveCapacity(fish, 75) &&
            DeadlineProviders.TryReserveCapacity(fish, 2) &&
            arrayNames.Select(name => Field(fish, name)).Zip(currentArrays).All(pair => ReferenceEquals(pair.First, pair.Second)) &&
            fish.ReservedCapacity == 75);
        That("P-C02.staleCanceledRejected", !fish.TryCancel(canceled));
        bool newOk = Schedule(fish, 20, 50, "P-C02.newSlot", out DeadlineTicket newTicket);
        newOk &= That("P-C02.newSlotPhysical", newTicket.Slot >= 8 && Value<TimerWheel>(fish, "wheel").IsScheduled(newTicket.Slot));
        if (!newOk || !Partition(fish, "P-C02.afterNewSlot"))
        {
            return;
        }
        Receive(fish, 10, 10, r1, true, "P-C02.oldReady1");
        Receive(fish, 11, 10, r2, false, "P-C02.oldReady2");
        fish.AdvanceTo(40);
        Receive(fish, 12, 40, w1, true, "P-C02.oldWheel1");
        Receive(fish, 13, 40, w2, false, "P-C02.oldWheel2");
        fish.AdvanceTo(50);
        Receive(fish, 20, 50, newTicket, false, "P-C02.newDelivery");
        fish.AdvanceTo(60);
        DeadlineDue[] output = new DeadlineDue[1];
        That("P-C02.noCanceledDue", fish.DrainDue(output, 0, 1, out bool more) == 0 && !more);
        fish.AdvanceTo(FarDue1);
        Receive(fish, 14, FarDue1, f1, false, "P-C02.oldFar1");
        fish.AdvanceTo(FarDue2);
        Receive(fish, 15, FarDue2, f2, false, "P-C02.oldFar2");
        That("P-C02.finalEmpty", fish.DrainDue(output, 0, 1, out more) == 0 && !more &&
            Value<Dictionary<DeadlineOwner, int>>(fish, "owners").Count == 0 && fish.ReservedCapacity == 75 &&
            Value<int>(fish, "freeCount") == 75 && Value<TimerWheel>(fish, "wheel").Count == 0 &&
            fish.NowTick == FarDue2);
        Partition(fish, "P-C02.final");
    }

    private static void RejectRange(string id, string parameter, Action action)
    {
        bool rejected = false;
        try
        {
            action();
        }
        catch (ArgumentOutOfRangeException error)
        {
            rejected = error.ParamName == parameter;
        }
        That(id, rejected);
    }

    private static void RejectFault(string id, Action action)
    {
        bool rejected = false;
        try
        {
            action();
        }
        catch (InvalidOperationException error)
        {
            rejected = error.Message == "Deadline scheduler retired after capacity growth failure.";
        }
        That(id, rejected);
    }

    private static void Resource()
    {
        using FishMMODeadlineScheduler fish = new(2, 7, 8);
        IDeadlineCapacityReservation capability = fish;
        TimerWheel wheel = Value<TimerWheel>(fish, "wheel");
        Array oldEntries = ArrayField(fish, "entries");
        bool issued = Schedule(fish, 30, 20, "P-C02.resource.oldTicket", out DeadlineTicket ticket);
        if (!issued)
        {
            return;
        }
        int hits = 0;
        bool mid = false;
        fish.AfterNativeCapacityGrowth = () =>
        {
            hits++;
            mid = ReferenceEquals(wheel, Field(fish, "wheel")) && wheel.Capacity >= 4 &&
                ReferenceEquals(oldEntries, Field(fish, "entries")) && oldEntries.Length == 2 && wheel.IsScheduled(ticket.Slot);
            throw new OutOfMemoryException("C02 controlled post-native resource boundary");
        };
        RejectRange("N-C02.resource.invalidNegative", "requiredCapacity", () => capability.ReserveCapacity(-1));
        RejectRange("N-C02.resource.invalidAboveSafe", "requiredCapacity", () => capability.ReserveCapacity(int.MaxValue));
        That("P-C02.resource.invalidNotFaulted", hits == 0 && capability.ReservedCapacity == 2 && wheel.Capacity == 2);
        bool thrown = false;
        try
        {
            _ = DeadlineProviders.TryReserveCapacity(fish, 3);
        }
        catch (OutOfMemoryException error)
        {
            thrown = error.Message == "C02 controlled post-native resource boundary";
        }
        That("N-C02.resource.exactInjection", thrown && hits == 1 && mid);
        That("N-C02.resource.actualMixedStorage", ReferenceEquals(wheel, Field(fish, "wheel")) &&
            wheel.Capacity >= 4 && ReferenceEquals(oldEntries, Field(fish, "entries")) && oldEntries.Length == 2 &&
            fish.NowTick == 7 && wheel.IsScheduled(ticket.Slot));
        RejectFault("N-C02.resource.scheduleBlocked", () => fish.TrySchedule(new DeadlineOwner(31, 1), 21, out _));
        RejectFault("N-C02.resource.rescheduleBlocked", () => fish.TryReschedule(ticket, 22, out _));
        RejectFault("N-C02.resource.cancelBlocked", () => fish.TryCancel(ticket));
        RejectFault("N-C02.resource.advanceBlocked", () => fish.AdvanceTo(20));
        RejectFault("N-C02.resource.drainBlocked", () => fish.DrainDue(new DeadlineDue[1], 0, 1, out _));
        RejectFault("N-C02.resource.resetBlocked", () => fish.Reset(0));
        RejectFault("N-C02.resource.reserveDirectBlocked", () => capability.ReserveCapacity(2));
        RejectFault("N-C02.resource.reserveNoOpBlocked", () => DeadlineProviders.TryReserveCapacity(fish, 1));
        RejectFault("N-C02.resource.capabilityReadBlocked", () => _ = capability.ReservedCapacity);
        That("N-C02.resource.noSecondAttempt", hits == 1 && fish.NowTick == 7);
        int count = wheel.Count;
        uint oldTick = wheel.CurrentTick;
        fish.Dispose();
        fish.Dispose();
        That("N-C02.resource.disposeNoNativeUse", wheel.Count == count && wheel.CurrentTick == oldTick);
    }

    private static int Main(string[] args)
    {
        string mode = args.Length == 0 ? "all" : args.Length == 1 ? args[0] : string.Empty;
        if (mode != "all" && mode != "mixed" && mode != "resource")
        {
            return 2;
        }
        if (mode == "all" || mode == "mixed")
        {
            Mixed();
        }
        if (mode == "all" || mode == "resource")
        {
            Resource();
        }
        bool passed = checks > 0 && failures == 0;
        Console.WriteLine(JsonSerializer.Serialize(new { kind = "result", card = "C02", mode, checks, failures, passed,
            automaticGrowthExecuted = false, realOomAttempted = false }));
        return passed ? 0 : 1;
    }
}
