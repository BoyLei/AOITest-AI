using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Text.Json;
using WorldSpatial.V1.Contracts;
using WorldSpatial.V1.Deadline;
using WorldSpatial.V1.Deadline.EntityDue;
using WorldSpatial.V1.Integration.Deadline;
using WorldSpatial.V1.Ports;
using WorldSpatial.V1.Publication;

namespace WorldSpatial.C08.Host.Independent;

/// <summary>本地独立夹具的只读诊断、真实短缓冲和既有真实资源故障注入。</summary>
internal static class Probe
{
    private static int count;
    private static int failures;
    internal static readonly ShapeConfig Shape = new(ShapeKind.Sphere, default, default, 0.3, 0);
    internal static Position Place(int i) => new(4 + i * 0.02, 1, 4);
    internal static MotionPlan Plan(long until, long revision = 1) =>
        new(new Position(0.25, 0, 0), until, revision, MotionTrust.GuaranteedLinear);
    internal static ViewSpec View() => new(new ViewRect(0, 0, 7.9, 7.9), new ViewRect(0, 0, 15.9, 7.9));
    internal static DeadlineHostOptions Options(int capacity = 2) => new()
    {
        Capacity = capacity,
        CellWidth = 8,
        SafetyMargin = 0.25,
        Layer = IndexLayer.Coarse,
        FishSpokes = 256,
        PredictionLimitTicks = 200,
        VisibleTicks = 200,
        PreloadTicks = 220,
        ExternalTicks = 240
    };

    internal static T Field<T>(object owner, string name)
    {
        FieldInfo info = owner.GetType().GetField(name, BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)
            ?? throw new MissingFieldException(owner.GetType().Name, name);
        return (T)info.GetValue(owner);
    }

    internal static EntityDueBook Book(DeadlineAoiHost host) => Field<EntityDueBook>(host, "dueBook");
    internal static object Fish(DeadlineAoiHost host) => Field<object>(Book(host), "scheduler");
    internal static object Wheel(DeadlineAoiHost host) => Field<object>(Fish(host), "wheel");
    internal static int Physical(DeadlineAoiHost host) => Field<Array>(Fish(host), "entries").Length;
    internal static int WheelCapacity(DeadlineAoiHost host) => (int)Wheel(host).GetType().GetProperty("Capacity").GetValue(Wheel(host));
    internal static int ReadyCount(DeadlineAoiHost host) => Field<int>(Fish(host), "readyCount");
    internal static EntityDue[] DueScratch(DeadlineAoiHost host) => Field<EntityDue[]>(host, "dueScratch");
    internal static List<EntityDue> OldReady(DeadlineAoiHost host) => Field<List<EntityDue>>(Book(host), "readyDue");

    internal static void Check(string label, bool passed, string detail = "")
    {
        count++;
        if (!passed)
        {
            failures++;
        }
        Console.WriteLine(JsonSerializer.Serialize(new { label, passed, detail }));
    }

    internal static void Need(string label, bool passed, string detail = "")
    {
        Check(label, passed, detail);
        if (!passed)
        {
            throw new InvalidOperationException("Fixture precondition " + label);
        }
    }

    internal static int Run(string[] args, Dictionary<string, Action> groups)
    {
        if (args.Length != 1 || (args[0] != "all-safe" && !groups.ContainsKey(args[0])))
        {
            return 2;
        }
        foreach (var group in groups)
        {
            if (args[0] != group.Key && (args[0] != "all-safe" || group.Key == "ring-guard"))
            {
                continue;
            }
            try
            {
                group.Value();
            }
            catch (Exception error)
            {
                Check(group.Key + ".unexpected", false, error.ToString());
            }
        }
        Console.WriteLine(JsonSerializer.Serialize(new { summary = true, count, failures }));
        return count > 0 && failures == 0 ? 0 : 1;
    }

    internal static string Receipt(DeadlineAoiHost host, EntityAppointment a)
    {
        object fish = Fish(host);
        object wheel = Wheel(host);
        int slot = Field<int>(a.Ticket, "Slot");
        object[] values = { slot, 0u };
        bool found = (bool)wheel.GetType().GetMethod("TryGetDue").Invoke(wheel, values);
        object entry = Field<Array>(fish, "entries").GetValue(slot);
        return JsonSerializer.Serialize(new { found, slot, due = values[1], generation = Field<long>(entry, "SlotGeneration"),
            revision = Field<long>(entry, "Revision"), location = Field<object>(entry, "Location").ToString(),
            epoch = Field<long>(fish, "epoch") });
    }

    internal static bool Live(DeadlineAoiHost host, EntityAppointment a)
    {
        return a.HasProviderTicket && Receipt(host, a).Contains("\"found\":true");
    }

    internal static string Entity(DeadlineAoiHost host, EntityHandle h)
    {
        if (!host.TryGetPublishedEntity(h, out HostEntitySnapshot s))
        {
            return "absent";
        }
        return JsonSerializer.Serialize(new { s.Entity, s.X, s.Y, s.Z, s.Shape, s.Orientation, s.PoseVersion,
            s.ShapeVersion, s.HasPlan, s.Plan, s.HasCertificate, s.Certificate, s.FatBounds, s.TightBounds,
            cells = s.RegisteredCells.OrderBy(c => c.Layer).ThenBy(c => c.X).ThenBy(c => c.Z) });
    }

    internal static string Bucket(DeadlineAoiHost host, int capacity = 128)
    {
        EntityHandle[] buffer = new EntityHandle[capacity];
        ReadCount read = host.ReadPublishedCell(new CellKey(IndexLayer.Coarse, 0, 0), buffer);
        return JsonSerializer.Serialize(new { read.Required, read.Written, read.Status, read.Version,
            members = buffer.Take(read.Written).OrderBy(x => x.Slot).ToArray() });
    }

    internal static object[] Backings(DeadlineAoiHost host)
    {
        object fish = Fish(host);
        object book = Book(host);
        object rows = Field<object>(Field<object>(host, "denseRows"), "rows");
        object appointments = Field<object>(book, "appointments");
        return new[] { fish, Wheel(host), Field<object>(fish, "entries"), Field<object>(fish, "free"),
            Field<object>(fish, "farHeap"), Field<object>(fish, "readyHeap"), DueScratch(host),
            Field<object>(rows, "_items"), Field<object>(appointments, "_entries"),
            Field<object>(Field<object>(book, "scratchSlots"), "_items"), Field<object>(OldReady(host), "_items") };
    }

    internal static bool SameBackings(object[] old, object[] current)
    {
        return old.Length == current.Length && old.Zip(current).All(pair => ReferenceEquals(pair.First, pair.Second));
    }

    internal static void CheckBound(string label, DeadlineAoiHost host, int records)
    {
        object book = Book(host);
        object appointments = Field<object>(book, "appointments");
        int appointmentCapacity = Field<Array>(appointments, "_entries")?.Length ?? 0;
        int scratch = Field<List<int>>(book, "scratchSlots").Capacity;
        int ready = OldReady(host).Capacity;
        Check(label + ".physical-plus-one", Physical(host) >= records + 1 && WheelCapacity(host) == Physical(host),
            "physical=" + Physical(host) + " records=" + records);
        Check(label + ".cold-container-bound", appointmentCapacity >= records && scratch >= records && ready >= records
            && DueScratch(host).Length >= records,
            JsonSerializer.Serialize(new { appointmentCapacity, scratch, ready, dueScratch = DueScratch(host).Length }));
        Check(label + ".dense-capacity", Field<List<EntityHandle>>(Field<object>(host, "denseRows"), "rows").Capacity >= records);
    }

    internal static long Backlog(string label, DeadlineAoiHost host, IReadOnlyList<EntityAppointment> early, IReadOnlyList<EntityAppointment> late)
    {
        EntityDueBook book = Book(host);
        Need(label + ".real-tickets", early.Count == 5 && late.Count == 5 && early.Concat(late).All(a => Live(host, a) && host.TryGetCertificate(a.Entity, out _))
            && early.Select(a => a.DueTick).Distinct().Count() == 1 && late.Select(a => a.DueTick).Distinct().Count() == 1
            && early[0].DueTick < late[0].DueTick);
        book.AdvanceTo(early[0].DueTick);
        EntityDue sentinel = new(default, -1, -1, -1);
        EntityDue[] shortSpan = { sentinel };
        DueCollectResult shortRead = book.DrainDue(shortSpan);
        EntityDue[] expected = early.Select(a => new EntityDue(a.Entity, a.MotionRevision, a.AppointmentRevision, a.DueTick)).ToArray();
        Need(label + ".actual-old-ready-not-written", shortRead.Status == DueCollectStatus.InsufficientCapacity
            && shortRead.Required == early.Count && shortRead.Written == 0 && shortSpan[0] == sentinel
            && OldReady(host).ToHashSet().SetEquals(expected));
        book.AdvanceTo(late[0].DueTick);
        Need(label + ".actual-late-provider-ready", ReadyCount(host) == late.Count && OldReady(host).ToHashSet().SetEquals(expected),
            "old=" + OldReady(host).Count + " ready=" + ReadyCount(host));
        // 仅在隔离夹具人为缩窄真实宿主接收Span；不将此入口冒充正常游戏时序。
        FieldInfo field = host.GetType().GetField("dueScratch", BindingFlags.Instance | BindingFlags.NonPublic);
        field.SetValue(host, new EntityDue[2]);
        Need(label + ".controlled-short-host-buffer", DueScratch(host).Length == 2);
        return late[0].DueTick + 1;
    }

    internal static void CheckConsumed(string label, DeadlineAoiHost host, long oldProcessed, int total)
    {
        Check(label + ".one-real-batch", host.ProcessedDueCount == oldProcessed + total
            && OldReady(host).Count == 0 && ReadyCount(host) == 0 && DueScratch(host).Length >= total,
            "processed=" + host.ProcessedDueCount + " scratch=" + DueScratch(host).Length);
    }

    internal static void InstallResourceFault(DeadlineAoiHost host, Action reached)
    {
        PropertyInfo hook = Fish(host).GetType().GetProperty("AfterNativeCapacityGrowth", BindingFlags.Instance | BindingFlags.NonPublic)
            ?? throw new MissingMemberException("AOI_GROWTH_TEST missing actual Fish hook");
        hook.SetValue(Fish(host), (Action)(() =>
        {
            reached();
            throw new OutOfMemoryException("controlled actual post-native-growth");
        }));
    }

    internal static bool Throws<T>(Action body) where T : Exception
    {
        try
        {
            body();
        }
        catch (T)
        {
            return true;
        }
        return false;
    }

    internal static void CheckRing(string label, DeadlineAoiHost host, object initial)
    {
        SpatialPublication pub = Field<SpatialPublication>(host, "publication");
        int capacity = Field<int>(pub, "journalCapacity");
        Queue<long> order = Field<Queue<long>>(pub, "journalOrder");
        Dictionary<long, CellDelta[]> journal = Field<Dictionary<long, CellDelta[]>>(pub, "journal");
        Check(label + ".unchanged-ring-strategy", ReferenceEquals(pub, initial) && capacity == 64 && Physical(host) >= 71);
        Check(label + ".actual-ring-retention", order.Count == capacity && journal.Count == capacity
            && order.SequenceEqual(Enumerable.Range(0, capacity).Select(x => pub.PublishedVersion - capacity + 1 + x))
            && order.All(journal.ContainsKey));
    }
}
