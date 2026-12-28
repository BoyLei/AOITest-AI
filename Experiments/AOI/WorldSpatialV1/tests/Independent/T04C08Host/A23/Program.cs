using System;
using System.Collections.Generic;
using System.Linq;
using WorldSpatial.V1.Contracts;
using WorldSpatial.V1.Deadline;
using WorldSpatial.V1.Deadline.EntityDue;
using WorldSpatial.V1.Integration.Deadline;

namespace WorldSpatial.C08.Host.Independent;

/// <summary>真实A23宿主冷注册、领取与退休验收，不引用A24或自研替身。</summary>
internal static class Program
{
    private static long identity = 8100;

    private static DeadlineAoiHost World(int capacity = 2) =>
        new(new WorldSession(++identity, 1), DeadlineProviderKind.FishMMO, Probe.Options(capacity));

    private static int Main(string[] args) => Probe.Run(args, new Dictionary<string, Action>
    {
        { "add-warm", AddWarm }, { "backlog", Backlog }, { "retired", Retired }, { "ring", Ring }, { "ring-guard", RingGuard }
    });

    private static EntityHandle Add(DeadlineAoiHost host, int id, string label)
    {
        EntityHandle h = host.Add(id, Probe.Place(id % 20), Probe.Shape);
        Probe.Need(label, h != default && host.TryGetPublishedEntity(h, out _));
        return h;
    }

    private static EntityAppointment Motion(DeadlineAoiHost host, EntityHandle h, long until, string label)
    {
        Probe.Need(label + ".motion", host.SetMotion(h, Probe.Plan(until)) == WriteStatus.Queued);
        Probe.Need(label + ".ticket", host.TryGetAppointment(h, out EntityAppointment a) && Probe.Live(host, a));
        host.TryGetAppointment(h, out EntityAppointment result);
        return result;
    }

    private static void AddWarm()
    {
        const string Label = "C08.01-A23";
        using DeadlineAoiHost host = World();
        Probe.Need(Label + ".hint2", Probe.Physical(host) == 2 && Probe.WheelCapacity(host) == 2);
        EntityHandle first = Add(host, 1, Label + ".first-add");
        EntityAppointment old = Motion(host, first, 1000, Label + ".first");
        string receipt = Probe.Receipt(host, old);
        object native = Probe.Wheel(host), fish = Probe.Fish(host);
        Probe.Check(Label + ".invalid-registration-does-not-grow", host.Add(1, Probe.Place(1), Probe.Shape) == default
            && Probe.Physical(host) == 2);
        EntityHandle second = Add(host, 2, Label + ".second-add-before-plan");
        Probe.CheckBound(Label + ".second-pre-sign", host, 2);
        Probe.Check(Label + ".original-ticket-before-second-plan", host.TryGetAppointment(first, out EntityAppointment live)
            && live == old && Probe.Receipt(host, old) == receipt && ReferenceEquals(native, Probe.Wheel(host))
            && ReferenceEquals(fish, Probe.Fish(host)));
        Motion(host, second, 1000, Label + ".second");
        for (int i = 3; i <= 8; i++)
        {
            EntityHandle h = Add(host, i, Label + ".add-" + i);
            Probe.CheckBound(Label + ".pre-sign-" + i, host, i);
            Motion(host, h, 1000, Label + ".sign-" + i);
        }
        object[] backing = Probe.Backings(host);
        const string Warm = "C08.04-A23";
        for (int tick = 1; tick <= 4; tick++)
        {
            Probe.Check(Warm + ".ordinary-tick-" + tick, host.Tick(tick).Status == HostTickStatus.Advanced);
            Probe.Check(Warm + ".ordinary-position-" + tick, host.SetPosition(second, Probe.Place(2)) == WriteStatus.Queued);
            Probe.Check(Warm + ".ordinary-plan-" + tick, host.SetMotion(second, Probe.Plan(1000, tick + 1)) == WriteStatus.Queued);
            Probe.Check(Warm + ".same-backings-" + tick, Probe.SameBackings(backing, Probe.Backings(host)));
        }
        Probe.Check(Warm + ".untouched-ticket", host.TryGetAppointment(first, out EntityAppointment still)
            && still == old && Probe.Receipt(host, old) == receipt && host.ProviderId == "fishmmo-timerwheel-1155a0dee2f9");
    }

    private static void Backlog()
    {
        const string Label = "C08.05-A23";
        using DeadlineAoiHost host = World();
        List<EntityAppointment> early = new(), late = new();
        for (int i = 1; i <= 10; i++)
        {
            EntityHandle h = Add(host, i, Label + ".add-" + i);
            EntityAppointment a = Motion(host, h, i <= 5 ? 80 : 160, Label + ".sign-" + i);
            (i <= 5 ? early : late).Add(a);
        }
        long previous = host.ProcessedDueCount;
        long tick = Probe.Backlog(Label, host, early, late);
        HostTickResult result = host.Tick(tick);
        Probe.Check(Label + ".real-host-tick", result.Status == HostTickStatus.Advanced && result.ProcessedDue == 10 && host.NowTick == tick);
        Probe.CheckConsumed(Label, host, previous, 10);
        Probe.Check(Label + ".old-ticket-not-replayed", early.Concat(late).All(a => host.TryGetPublishedEntity(a.Entity, out _)
            && !host.TryGetCertificate(a.Entity, out _)
            && (!host.TryGetAppointment(a.Entity, out EntityAppointment fresh) || fresh != a)));
        Probe.Check(Label + ".same-tick-no-duplicate", host.Tick(tick).ProcessedDue == 0 && host.ProcessedDueCount == previous + 10);
    }

    private static void Retired()
    {
        const string Label = "C08.06-A23";
        using DeadlineAoiHost host = World();
        EntityHandle first = Add(host, 1, Label + ".base");
        EntityAppointment old = Motion(host, first, 1000, Label + ".base-ticket");
        ObserverHandle observer = host.RegisterObserver(Probe.View());
        Probe.Need(Label + ".base-visible", host.TryGetObserverZone(observer, first, out Zone beforeZone) && beforeZone == Zone.Visible);
        long version = host.PublishedVersion, tick = host.NowTick;
        string entity = Probe.Entity(host, first), bucket = Probe.Bucket(host), provider = host.ProviderId;
        int notices = host.PublishedBatches.Count;
        object fish = Probe.Fish(host), native = Probe.Wheel(host);
        int prior = Probe.Physical(host), reached = 0;
        Probe.InstallResourceFault(host, () => reached++);
        bool fault = Probe.Throws<OutOfMemoryException>(() => host.Add(2, Probe.Place(2), Probe.Shape));
        Probe.Check(Label + ".actual-fault", fault && reached == 1 && Probe.WheelCapacity(host) > prior
            && Probe.Physical(host) == prior && Probe.Field<bool>(fish, "faulted"));
        Probe.Check(Label + ".same-and-advanced-tick-refuse", Probe.Throws<InvalidOperationException>(() => host.Tick(tick))
            && Probe.Throws<InvalidOperationException>(() => host.Tick(tick + 1))
            && Probe.Throws<InvalidOperationException>(() => host.Tick(tick - 1)));
        Probe.Check(Label + ".old-published-no-fallback", host.PublishedVersion == version && host.NowTick == tick
            && Probe.Entity(host, first) == entity && Probe.Bucket(host) == bucket
            && host.TryGetObserverZone(observer, first, out Zone still) && still == beforeZone
            && host.PublishedBatches.Count == notices && host.ProviderId == provider
            && ReferenceEquals(fish, Probe.Fish(host)) && ReferenceEquals(native, Probe.Wheel(host))
            && host.TryGetAppointment(first, out EntityAppointment receipt) && receipt == old);
    }

    private static void Ring()
    {
        const string Label = "C08.07-A23";
        using DeadlineAoiHost host = World();
        object pub = Probe.Field<object>(host, "publication");
        for (int i = 1; i <= 70; i++)
        {
            Add(host, i, Label + ".add-" + i);
        }
        Probe.CheckRing(Label, host, pub);
    }

    private static void RingGuard()
    {
        const string Label = "C08.07-A23";
        // 只在审核冻结产品源码确认构造前置拒绝后执行，绝不在旧产品构造巨量容量。
        bool rejected = false;
        try
        {
            using DeadlineAoiHost host = World(int.MaxValue / 4 + 1);
        }
        catch (ArgumentOutOfRangeException ex)
        {
            rejected = ex.ParamName == "options";
        }
        Probe.Check(Label + ".actual-oversize-rejected-before-allocation", rejected);
    }
}
