using System;
using System.Collections.Generic;
using System.Reflection;
using System.Text.Json;
using AOITest.Research.Deadlines;
using FishMMO.Core;
using WorldSpatial.V1.Deadline;

namespace Independent.A11GrowthC05;

/// <summary>三个独立小用例：实际Fish增长后从Wheel/Far/Ready取消、改签及旧代复用拒绝。</summary>
internal static class Program
{
    private static int checks;
    private static string mode;

    private static void Check(string id, bool ok)
    {
        checks++;
        Console.WriteLine(JsonSerializer.Serialize(new { kind = "assert", id = id + "." + mode, ok }));
        if (!ok)
        {
            throw new InvalidOperationException(id + "." + mode);
        }
    }

    private static object Field(object instance, string name) =>
        instance.GetType().GetField(name, BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance).GetValue(instance);

    private static T Value<T>(object instance, string name) => (T)Field(instance, name);

    private static bool EntryMatches(FishMMODeadlineScheduler fish, DeadlineOwner owner, DeadlineTicket ticket, long due)
    {
        object entry = Value<Array>(fish, "entries").GetValue(ticket.Slot);
        return Value<DeadlineOwner>(entry, "Owner") == owner &&
            Value<long>(entry, "Due") == due &&
            Value<long>(entry, "SlotGeneration") == ticket.Generation &&
            Value<long>(entry, "Revision") == ticket.Revision &&
            Value<long>(fish, "epoch") == ticket.Epoch &&
            Value<Dictionary<DeadlineOwner, int>>(fish, "owners").TryGetValue(owner, out int slot) && slot == ticket.Slot;
    }

    private static string Location(FishMMODeadlineScheduler fish, DeadlineTicket ticket) =>
        Field(Value<Array>(fish, "entries").GetValue(ticket.Slot), "Location").ToString();

    private static DeadlineTicket Schedule(IAoiDeadlineScheduler scheduler, DeadlineOwner owner, long due, string label)
    {
        bool issued = scheduler.TrySchedule(owner, due, out DeadlineTicket ticket);
        Check(label, issued && ticket.IsIssued);
        return ticket;
    }

    private static void RejectStale(IAoiDeadlineScheduler scheduler, DeadlineTicket old, long future, string label)
    {
        Check(label + ".cancel", !scheduler.TryCancel(old));
        Check(label + ".reschedule", !scheduler.TryReschedule(old, future, out DeadlineTicket invalid) && !invalid.IsIssued);
    }

    private static void Deliver(IAoiDeadlineScheduler scheduler, DeadlineOwner owner, DeadlineTicket expected, long due, string label)
    {
        DeadlineDue[] output = new DeadlineDue[1];
        int count = scheduler.DrainDue(output, 0, 1, out bool more);
        Check(label, count == 1 && !more && output[0].Owner == owner && output[0].Ticket == expected &&
            output[0].DueTick == due && scheduler.NowTick == due);
    }

    private static void Execute()
    {
        using IAoiDeadlineScheduler scheduler = DeadlineProviders.CreateFishMMO(2, 7, 16);
        FishMMODeadlineScheduler fish = (FishMMODeadlineScheduler)scheduler;
        TimerWheel originalWheel = Value<TimerWheel>(fish, "wheel");
        int growthCalls = 0;
        int oldCapAtGrowth = 0;
        int newNativeCap = 0;
        fish.AfterNativeCapacityGrowth = () =>
        {
            growthCalls++;
            oldCapAtGrowth = fish.ReservedCapacity;
            newNativeCap = originalWheel.Capacity;
        };
        long firstDue = mode == "far" ? (long)int.MaxValue + 100 : 20;
        long replacementDue = firstDue + 10;
        long reusedDue = firstDue + 5;
        DeadlineOwner a = new(90, 1);
        DeadlineOwner b = new(91, 1);
        DeadlineOwner c = new(92, 1);
        DeadlineOwner reused = new(90, 2);
        DeadlineTicket oldA = Schedule(scheduler, a, firstDue, "P-C05.originalA");
        DeadlineTicket oldB = Schedule(scheduler, b, firstDue, "P-C05.originalB");
        DeadlineTicket oldC = Schedule(scheduler, c, firstDue, "P-C05.originalC");
        Check("P-C05.actualGrowth", fish.ReservedCapacity == 4 && originalWheel.Capacity == 4 &&
            growthCalls == 1 && oldCapAtGrowth == 2 && newNativeCap == 4 && ReferenceEquals(originalWheel, Field(fish, "wheel")));
        if (mode == "ready")
        {
            scheduler.AdvanceTo(firstDue);
        }
        string desiredLocation = mode == "wheel" ? "Wheel" : mode == "far" ? "Far" : "Ready";
        Check("P-C05.actualOldLocation", Location(fish, oldA) == desiredLocation &&
            Location(fish, oldB) == desiredLocation && Location(fish, oldC) == desiredLocation);
        Check("P-C05.originalAIdentity", EntryMatches(fish, a, oldA, firstDue));
        Check("P-C05.originalBIdentity", EntryMatches(fish, b, oldB, firstDue));
        Check("P-C05.originalCIdentity", EntryMatches(fish, c, oldC, firstDue));

        Check("P-C05.cancelUnchangedOriginalReceipt", scheduler.TryCancel(oldA));
        RejectStale(scheduler, oldA, replacementDue, "N-C05.canceledOld");
        bool changed = scheduler.TryReschedule(oldB, replacementDue, out DeadlineTicket replacementB);
        Check("P-C05.rescheduleOriginalReceipt", changed && replacementB.IsIssued && replacementB != oldB &&
            replacementB.Slot == oldB.Slot && replacementB.Epoch == oldB.Epoch &&
            replacementB.Generation == oldB.Generation && replacementB.Revision > oldB.Revision);
        RejectStale(scheduler, oldB, replacementDue + 1, "N-C05.replacedOld");

        DeadlineTicket newA = Schedule(scheduler, reused, reusedDue, "P-C05.reuseOwnerNewGeneration");
        Check("P-C05.actualSlotReuse", newA.Slot == oldA.Slot && newA.Generation > oldA.Generation &&
            newA.Epoch == oldA.Epoch && newA != oldA && ReferenceEquals(newA.Identity, oldA.Identity));
        RejectStale(scheduler, oldA, replacementDue + 1, "N-C05.oldPhysicalGenerationAfterReuse");
        RejectStale(scheduler, oldB, replacementDue + 1, "N-C05.oldRevisionAfterReuse");
        Check("P-C05.actualCurrentReused", EntryMatches(fish, reused, newA, reusedDue));
        Check("P-C05.actualCurrentRescheduled", EntryMatches(fish, b, replacementB, replacementDue));
        Check("P-C05.unrelatedOriginalUntouched", EntryMatches(fish, c, oldC, firstDue));
        Dictionary<DeadlineOwner, int> map = Value<Dictionary<DeadlineOwner, int>>(fish, "owners");
        Check("P-C05.noFalseReregistration", map.Count == 3 && !map.ContainsKey(a) &&
            fish.ReservedCapacity == 4 && growthCalls == 1 && ReferenceEquals(originalWheel, Field(fish, "wheel")));

        scheduler.AdvanceTo(firstDue);
        Deliver(scheduler, c, oldC, firstDue, "P-C05.originalUnrelatedDelivery");
        scheduler.AdvanceTo(reusedDue);
        Deliver(scheduler, reused, newA, reusedDue, "P-C05.reusedNewGenerationDelivery");
        scheduler.AdvanceTo(replacementDue);
        Deliver(scheduler, b, replacementB, replacementDue, "P-C05.rescheduledNewReceiptDelivery");
        Check("P-C05.noDuplicateOrOldDelivery", scheduler.DrainDue(new DeadlineDue[1], 0, 1, out bool remains) == 0 &&
            !remains && map.Count == 0 && Value<int>(fish, "freeCount") == 4 &&
            originalWheel.Count == 0 && fish.ReservedCapacity == 4 && growthCalls == 1);
    }

    private static int Main(string[] args)
    {
        mode = args.Length == 1 ? args[0] : string.Empty;
        if (mode != "wheel" && mode != "far" && mode != "ready")
        {
            return 2;
        }
        try
        {
            Execute();
            Console.WriteLine(JsonSerializer.Serialize(new { kind = "result", card = "C05", mode, checks, passed = true,
                performanceExecuted = false, scaleExecuted = false }));
            return 0;
        }
        catch (InvalidOperationException error)
        {
            Console.WriteLine(JsonSerializer.Serialize(new { kind = "result", card = "C05", mode, checks,
                passed = false, failure = error.Message, performanceExecuted = false, scaleExecuted = false }));
            return 1;
        }
    }
}
