using System;
using System.Linq;
using System.Reflection;
using System.Text.Json;
using AOITest.Research.Deadlines;
using WorldSpatial.V1.Deadline;

namespace Independent.A11GrowthD01;

/// <summary>实际A11标准消费者，不链接任何自研备用调度实现。</summary>
internal static class A11
{
    private static void AssemblySurface()
    {
        Assembly assembly = typeof(DeadlineProviders).Assembly;
        Type[] types = assembly.GetTypes();
        Check.That("P-D01.actualAssemblyName", assembly.GetName().Name == "WorldSpatial.A11");
        Check.That("P-D01.noReferenceType", types.All(type =>
            type.FullName == null || !type.FullName.Contains("ReferenceDeadlineScheduler", StringComparison.Ordinal)));
        Type realWheel = assembly.GetType("FishMMO.Core.TimerWheel");
        Check.That("P-D01.actualFishWheel", realWheel != null && realWheel.Assembly == assembly &&
            typeof(FishMMODeadlineScheduler).Assembly == assembly);
        MemberInfo[] members = typeof(DeadlineProviders).GetMembers(BindingFlags.Public | BindingFlags.NonPublic |
            BindingFlags.Static | BindingFlags.Instance | BindingFlags.DeclaredOnly);
        Check.That("P-D01.noReferenceFactoryOrId", members.All(member =>
            member.Name != "CreateReference" && member.Name != "ReferenceProviderId"));
        Check.That("P-D01.fishEnumRemainsOne", (int)DeadlineProviderKind.FishMMO == 1 &&
            Enum.GetValues<DeadlineProviderKind>().SequenceEqual(new[] { DeadlineProviderKind.FishMMO }));
        Check.That("N-D01.referenceStringRejected", !Enum.TryParse("Reference", out DeadlineProviderKind _) &&
            !Enum.TryParse("reference", true, out DeadlineProviderKind _));
        Check.That("N-D01.oldNumericNotDefined", !Enum.IsDefined((DeadlineProviderKind)0));
        Check.That("N-D01.unknownNotDefined", !Enum.IsDefined((DeadlineProviderKind)2) &&
            !Enum.IsDefined((DeadlineProviderKind)(-1)));
        foreach (int raw in new[] { 0, -1, 2, int.MaxValue })
        {
            DeadlineProviderKind provider = (DeadlineProviderKind)raw;
            Check.RejectProvider("N-D01.getId." + raw, () => _ = DeadlineProviders.GetProviderId(provider));
            Check.RejectProvider("N-D01.create." + raw, () =>
            {
                using IAoiDeadlineScheduler unexpected = DeadlineProviders.Create(provider, 8, 10);
            });
        }
        Check.That("P-D01.fishProviderId", DeadlineProviders.GetProviderId(DeadlineProviderKind.FishMMO) ==
            "fishmmo-timerwheel-1155a0dee2f9");
        Console.WriteLine(JsonSerializer.Serialize(new { kind = "assembly", name = assembly.GetName().Name,
            path = assembly.Location, types = types.Select(type => type.FullName).OrderBy(name => name).ToArray() }));
    }

    private static void ActualFish(string label, IAoiDeadlineScheduler scheduler)
    {
        using (scheduler)
        {
            Check.That(label + ".actualFish", scheduler is FishMMODeadlineScheduler && scheduler.NowTick == 10);
            DeadlineOwner oldOwner = new(3, 1);
            DeadlineOwner canceledOwner = new(5, 1);
            DeadlineOwner untouchedOwner = new(7, 2);
            Check.That(label + ".schedule1", scheduler.TrySchedule(oldOwner, 20, out DeadlineTicket old) && old.IsIssued);
            Check.That(label + ".schedule2", scheduler.TrySchedule(canceledOwner, 21, out DeadlineTicket canceled) && canceled.IsIssued);
            Check.That(label + ".schedule3", scheduler.TrySchedule(untouchedOwner, 22, out DeadlineTicket untouched) && untouched.IsIssued);
            Check.That(label + ".reschedule", scheduler.TryReschedule(old, 25, out DeadlineTicket replacement) &&
                replacement.IsIssued && replacement != old);
            Check.That(label + ".rejectOldTicket", !scheduler.TryCancel(old));
            Check.That(label + ".cancel", scheduler.TryCancel(canceled));
            Check.That(label + ".cancelAgain", !scheduler.TryCancel(canceled));
            DeadlineDue[] output = new DeadlineDue[2];
            scheduler.AdvanceTo(20);
            Check.That(label + ".oldDueAbsent", scheduler.NowTick == 20 && scheduler.DrainDue(output, 0, 2, out bool more) == 0 && !more);
            scheduler.AdvanceTo(21);
            Check.That(label + ".canceledAbsent", scheduler.NowTick == 21 && scheduler.DrainDue(output, 0, 2, out more) == 0 && !more);
            scheduler.AdvanceTo(22);
            Check.That(label + ".untouchedDue", scheduler.NowTick == 22 && scheduler.DrainDue(output, 0, 2, out more) == 1 &&
                !more && output[0].Owner == untouchedOwner && output[0].Ticket == untouched && output[0].DueTick == 22);
            scheduler.AdvanceTo(25);
            Check.That(label + ".replacementDue", scheduler.NowTick == 25 && scheduler.DrainDue(output, 0, 2, out more) == 1 &&
                !more && output[0].Owner == oldOwner && output[0].Ticket == replacement && output[0].DueTick == 25);
            Check.That(label + ".noDuplicate", scheduler.DrainDue(output, 0, 2, out more) == 0 && !more);
        }
    }

    private static int Main()
    {
        AssemblySurface();
        ActualFish("P-D01.selected", DeadlineProviders.Create(DeadlineProviderKind.FishMMO, 8, 10));
        ActualFish("P-D01.direct", DeadlineProviders.CreateFishMMO(8, 10));
        return Check.Finish("A11");
    }
}
