using System;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text.Json;
using AOITest.Research.Deadlines;
using FishMMO.Core;
using WorldSpatial.V1.Deadline;

namespace Independent.A11GrowthC01;

/// <summary>批准友元真实消费。C01只算目标与能力门槛，不运行物理增长。</summary>
internal static class Trusted
{
    private static int checks;
    private static int failures;

    private static void That(string id, bool ok)
    {
        checks++;
        if (!ok)
        {
            failures++;
        }
        Console.WriteLine(JsonSerializer.Serialize(new { kind = "assert", id, ok }));
    }

    private static void Reject(string id, string parameter, Action action)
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

    private static void Target(int current, int required, int expected, string label)
    {
        That("P-C01.target." + label, DeadlineProviders.GetCapacityTarget(current, required) == expected);
    }

    private static void PureArithmetic()
    {
        Target(1, 0, 1, "one.zero");
        Target(1, 1, 1, "one.equal");
        Target(2, 0, 2, "two.zero");
        Target(2, 1, 2, "two.less");
        Target(2, 2, 2, "two.equal");
        Target(1, 2, 2, "one.double");
        Target(2, 3, 4, "two.double");
        Target(2, 4, 4, "two.exact");
        Target(2, 5, 5, "two.requiredBigger");
        Target(3, 4, 6, "odd.double");
        Target(5, 11, 11, "odd.requiredBigger");
        int limit = Math.Min(Array.MaxLength, int.MaxValue / 2 + 1);
        That("P-C01.target.independentMaximum", DeadlineProviders.MaximumSafeCapacity == limit);
        Target(limit, limit, limit, "max.equal");
        Target(limit, 0, limit, "max.noOp");
        Target(limit / 2, limit / 2 + 1, limit, "edge.exactDouble");
        Target(limit / 2 + 1, limit / 2 + 2, limit, "edge.saturateValidDemand");
        Target(1, limit, limit, "max.required");
        Reject("N-C01.target.currentZero", "currentCapacity", () => _ = DeadlineProviders.GetCapacityTarget(0, 0));
        Reject("N-C01.target.currentNegative", "currentCapacity", () => _ = DeadlineProviders.GetCapacityTarget(-1, 0));
        Reject("N-C01.target.currentBeyondSafe", "currentCapacity", () => _ = DeadlineProviders.GetCapacityTarget(limit + 1, 0));
        Reject("N-C01.target.requiredNegative", "requiredCapacity", () => _ = DeadlineProviders.GetCapacityTarget(1, -1));
        Reject("N-C01.target.requiredBeyondSafe", "requiredCapacity", () => _ = DeadlineProviders.GetCapacityTarget(1, limit + 1));
        Reject("N-C01.target.requiredIntMax", "requiredCapacity", () => _ = DeadlineProviders.GetCapacityTarget(limit, int.MaxValue));
        Reject("N-C01.constructor.capacityZero", "capacity", () =>
        {
            using FishMMODeadlineScheduler unexpected = new(0);
        });
        Reject("N-C01.constructor.capacityBeyondSafe", "capacity", () =>
        {
            using FishMMODeadlineScheduler unexpected = new(limit + 1);
        });
        bool nullRejected = false;
        try
        {
            _ = DeadlineProviders.TryReserveCapacity(null, 1);
        }
        catch (ArgumentNullException error)
        {
            nullRejected = error.ParamName == "scheduler";
        }
        That("N-C01.reserve.nullScheduler", nullRejected);
        Console.WriteLine(JsonSerializer.Serialize(new { kind = "pure-bound", limit, physicalGrowthExecuted = false }));
    }

    private static void Contract()
    {
        Type capability = typeof(IDeadlineCapacityReservation);
        PropertyInfo available = capability.GetProperty("ReservedCapacity");
        MethodInfo reserve = capability.GetMethod("ReserveCapacity");
        That("P-C01.capability.internal", capability.IsInterface && capability.IsNotPublic);
        That("P-C01.capability.contract", available != null && available.PropertyType == typeof(int) &&
            reserve != null && reserve.ReturnType == typeof(void) && reserve.GetParameters().Length == 1 &&
            reserve.GetParameters()[0].ParameterType == typeof(int));
        Type factory = typeof(DeadlineProviders);
        That("P-C01.factory.internalTarget", factory.GetMethod("GetCapacityTarget", BindingFlags.Public | BindingFlags.Static) == null &&
            factory.GetMethod("GetCapacityTarget", BindingFlags.NonPublic | BindingFlags.Static) != null);
        That("P-C01.factory.internalReserve", factory.GetMethod("TryReserveCapacity", BindingFlags.Public | BindingFlags.Static) == null &&
            factory.GetMethod("TryReserveCapacity", BindingFlags.NonPublic | BindingFlags.Static) != null);
        That("P-C01.standard.publicUnchanged", typeof(IAoiDeadlineScheduler).GetMembers().All(member =>
            !member.Name.Contains("Reserve", StringComparison.Ordinal) && !member.Name.Contains("Capacity", StringComparison.Ordinal)));
        string[] friends = factory.Assembly.GetCustomAttributes<InternalsVisibleToAttribute>()
            .Select(attribute => attribute.AssemblyName).OrderBy(name => name).ToArray();
        That("P-C01.friend.realA12", friends.Contains("WorldSpatial.A12"));
        That("P-C01.friend.approvedProbe", friends.Contains("WorldSpatial.A11Growth.C01.Independent"));
        That("P-C01.friend.noWildcard", !friends.Any(name => name.Contains("External", StringComparison.Ordinal) ||
            name.Contains("*", StringComparison.Ordinal)));
        Console.WriteLine(JsonSerializer.Serialize(new { kind = "assembly", name = factory.Assembly.GetName().Name,
            path = factory.Assembly.Location, friends }));
    }

    private static object Field(FishMMODeadlineScheduler fish, string name) =>
        typeof(FishMMODeadlineScheduler).GetField(name, BindingFlags.NonPublic | BindingFlags.Instance).GetValue(fish);

    private static void ActualNoGrowth(int initial)
    {
        string label = "P-C01.fish." + initial;
        using FishMMODeadlineScheduler fish = new(initial, 7);
        IAoiDeadlineScheduler standard = fish;
        string[] names = { "entries", "farHeap", "readyHeap", "free", "owners", "fired", "wheel" };
        object[] before = names.Select(name => Field(fish, name)).ToArray();
        TimerWheel wheel = (TimerWheel)before[6];
        That(label + ".realInitialCapacity", fish.ReservedCapacity == initial && wheel.Capacity == initial &&
            ((Array)before[0]).Length == initial && ((Array)before[1]).Length == initial &&
            ((Array)before[2]).Length == initial && ((Array)before[3]).Length == initial);
        That(label + ".noCapabilityUntilC02", !(standard is IDeadlineCapacityReservation));
        DeadlineTicket[] tickets = new DeadlineTicket[initial];
        for (int i = 0; i < initial; i++)
        {
            That(label + ".oldTicket." + i, standard.TrySchedule(new DeadlineOwner(i, 1), 20, out tickets[i]) && tickets[i].IsIssued);
        }
        That(label + ".targetNoGrowth", DeadlineProviders.GetCapacityTarget(fish.ReservedCapacity, 0) == initial &&
            DeadlineProviders.GetCapacityTarget(fish.ReservedCapacity, initial) == initial);
        That(label + ".reserveNoCapability", !DeadlineProviders.TryReserveCapacity(standard, 0) &&
            !DeadlineProviders.TryReserveCapacity(standard, initial) &&
            !DeadlineProviders.TryReserveCapacity(standard, initial + 1));
        Reject("N-C01.fish." + initial + ".reserveNegative", "requiredCapacity",
            () => _ = DeadlineProviders.TryReserveCapacity(standard, -1));
        That(label + ".genericNeedNotFishCapped",
            !DeadlineProviders.TryReserveCapacity(standard, int.MaxValue));
        That(label + ".unchangedStorage", names.Select(name => Field(fish, name)).Zip(before)
            .All(pair => ReferenceEquals(pair.First, pair.Second)) && fish.ReservedCapacity == initial &&
            wheel.Capacity == initial && standard.NowTick == 7 && wheel.Count == initial);
        standard.AdvanceTo(20);
        DeadlineDue[] output = new DeadlineDue[initial];
        int count = standard.DrainDue(output, 0, output.Length, out bool more);
        That(label + ".completeDelivery", count == initial && !more && standard.NowTick == 20);
        for (int i = 0; i < initial; i++)
        {
            That(label + ".oldReceiptPreserved." + i, output[i].Owner == new DeadlineOwner(i, 1) &&
                output[i].DueTick == 20 && output[i].Ticket == tickets[i]);
        }
        That(label + ".noDuplicate", standard.DrainDue(output, 0, output.Length, out more) == 0 && !more);
    }

    private static int Main()
    {
        Contract();
        PureArithmetic();
        ActualNoGrowth(1);
        ActualNoGrowth(2);
        bool passed = checks > 0 && failures == 0;
        Console.WriteLine(JsonSerializer.Serialize(new { kind = "result", card = "C01", checks, failures, passed,
            physicalGrowthExecuted = false, nextCard = "C02" }));
        return passed ? 0 : 1;
    }
}
