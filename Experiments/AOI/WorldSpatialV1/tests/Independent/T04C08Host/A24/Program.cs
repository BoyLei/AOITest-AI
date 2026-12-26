using System;
using System.Collections.Generic;
using System.Linq;
using WorldSpatial.V1.Contracts;
using WorldSpatial.V1.Deadline;
using WorldSpatial.V1.Deadline.EntityDue;
using WorldSpatial.V1.Integration.Deadline;
using WorldSpatial.V1.Integration.PublicFacade;

namespace WorldSpatial.C08.Host.Independent;

/// <summary>真实A24外观宿主冷批聚合、净取消和真实到期，不引用另一A23程序集。</summary>
internal static class Program
{
    private static long identity = 8200;

    private static PublicAoiWorld World(int capacity = 2) =>
        new(new WorldSession(++identity, 1), DeadlineProviderKind.FishMMO, Probe.Options(capacity));
    private static DeadlineAoiHost Host(PublicAoiWorld world) => Probe.Field<DeadlineAoiHost>(world, "host");

    private static int Main(string[] args) => Probe.Run(args, new Dictionary<string, Action>
    {
        { "aggregate-warm", AggregateWarm }, { "replacement", Replacement }, { "backlog", Backlog },
        { "retired", Retired }, { "ring", Ring }, { "ring-guard", RingGuard }
    });

    private static EntityHandle Create(PublicAoiWorld world, int id, string label)
    {
        EntityHandle h = world.Create(id, Probe.Place(id % 20), Probe.Shape);
        Probe.Need(label, h != default && !world.TryGetPublishedEntity(h, out _));
        return h;
    }

    private static EntityAppointment Receipt(PublicAoiWorld world, EntityHandle h, string label)
    {
        Probe.Need(label, world.TryGetAppointment(h, out EntityAppointment a) && Probe.Live(Host(world), a));
        world.TryGetAppointment(h, out EntityAppointment result);
        return result;
    }

    private static void AggregateWarm()
    {
        const string Label = "C08.02-A24";
        using PublicAoiWorld world = World();
        DeadlineAoiHost host = Host(world);
        Probe.Need(Label + ".real-hint", Probe.Physical(host) == 2 && Probe.WheelCapacity(host) == 2);
        EntityHandle first = Create(world, 1, Label + ".old");
        ObserverHandle observer = world.RegisterObserver(Probe.View());
        Probe.Need(Label + ".old-input", observer != default && world.SetMotion(first, Probe.Plan(1000)) == WriteStatus.Queued);
        Probe.Need(Label + ".old-commit", world.Tick(0) == TickStatus.Published && world.GetState(observer, first) == Zone.Visible);
        EntityAppointment old = Receipt(world, first, Label + ".old-ticket");
        string oldReceipt = Probe.Receipt(host, old), oldEntity = Probe.Entity(host, first), oldBucket = Probe.Bucket(host);
        object native = Probe.Wheel(host), fish = Probe.Fish(host);
        long version = world.PublishedVersion;
        Probe.Check(Label + ".invalid-duplicate-not-accepted", world.Create(1, Probe.Place(1), Probe.Shape) == default
            && world.PendingStagedCount == 0);
        List<EntityHandle> batch = new();
        for (int i = 2; i <= 8; i++)
        {
            batch.Add(Create(world, i, Label + ".new-" + i));
        }
        foreach (EntityHandle h in batch)
        {
            Probe.Need(Label + ".stage-plan-" + h.Slot, world.SetMotion(h, Probe.Plan(1000)) == WriteStatus.Queued);
        }
        Probe.Check(Label + ".old-before-commit", world.PublishedVersion == version && world.NowTick == 0
            && Probe.Entity(host, first) == oldEntity && Probe.Bucket(host) == oldBucket && Probe.Receipt(host, old) == oldReceipt
            && world.GetState(observer, first) == Zone.Visible && batch.All(h => world.GetState(observer, h) == Zone.NotFound));
        Probe.Check(Label + ".one-published", world.Tick(1) == TickStatus.Published && world.PublishedVersion == version + 1
            && world.Diagnostics.DenseRowCount == 8 && batch.All(h => world.TryGetPublishedEntity(h, out _) && world.GetState(observer, h) == Zone.Visible));
        Probe.CheckBound(Label + ".aggregate-records-8", host, 8);
        Probe.Check(Label + ".unchanged-first-receipt", world.TryGetAppointment(first, out EntityAppointment still) && still == old
            && Probe.Receipt(host, old) == oldReceipt && ReferenceEquals(native, Probe.Wheel(host)) && ReferenceEquals(fish, Probe.Fish(host)));
        foreach (EntityHandle h in batch)
        {
            Receipt(world, h, Label + ".new-real-ticket-" + h.Slot);
        }
        const string Warm = "C08.04-A24";
        object[] backing = Probe.Backings(host);
        for (int i = 2; i <= 5; i++)
        {
            Probe.Check(Warm + ".ordinary-input-" + i, world.SetPosition(batch[0], Probe.Place(2)) == WriteStatus.Queued
                && world.SetMotion(batch[0], Probe.Plan(1000, i)) == WriteStatus.Queued);
            Probe.Check(Warm + ".ordinary-tick-" + i, world.Tick(i) == TickStatus.Published);
            Probe.Check(Warm + ".same-backings-" + i, Probe.SameBackings(backing, Probe.Backings(host)));
        }
        Probe.Check(Warm + ".empty-tick-unchanged", world.Tick(6) == TickStatus.Unchanged && Probe.SameBackings(backing, Probe.Backings(host)));
        Probe.Check(Warm + ".untouched-receipt", world.TryGetAppointment(first, out EntityAppointment final) && final == old
            && Probe.Receipt(host, old) == oldReceipt);
    }

    private static void Replacement()
    {
        const string Label = "C08.03-A24";
        using PublicAoiWorld world = World();
        DeadlineAoiHost host = Host(world);
        EntityHandle[] old = new EntityHandle[4];
        for (int i = 0; i < old.Length; i++)
        {
            old[i] = Create(world, i + 1, Label + ".base-" + i);
        }
        foreach (EntityHandle h in old)
        {
            Probe.Need(Label + ".base-motion-" + h.Slot, world.SetMotion(h, Probe.Plan(1000)) == WriteStatus.Queued);
        }
        ObserverHandle observer = world.RegisterObserver(Probe.View());
        Probe.Need(Label + ".base-published", observer != default && world.Tick(0) == TickStatus.Published);
        EntityAppointment[] receipts = old.Select(h => Receipt(world, h, Label + ".old-ticket-" + h.Slot)).ToArray();
        string[] physical = receipts.Select(a => Probe.Receipt(host, a)).ToArray();
        long version = world.PublishedVersion;
        string bucket = Probe.Bucket(host);
        Probe.Need(Label + ".two-real-removes", world.Remove(old[0]) == WriteStatus.Queued && world.Remove(old[1]) == WriteStatus.Queued);
        EntityHandle fresh1 = Create(world, 1, Label + ".same-id1");
        EntityHandle fresh2 = Create(world, 2, Label + ".same-id2");
        EntityHandle extra = Create(world, 5, Label + ".extra");
        EntityHandle canceled = Create(world, 6, Label + ".net-cancel");
        Probe.Need(Label + ".different-identity", fresh1.Slot == old[0].Slot && fresh1.Generation > old[0].Generation
            && fresh2.Slot == old[1].Slot && fresh2.Generation > old[1].Generation && world.Remove(canceled) == WriteStatus.Queued);
        foreach (EntityHandle h in new[] { fresh1, fresh2, extra })
        {
            Probe.Need(Label + ".new-motion-" + h.Slot, world.SetMotion(h, Probe.Plan(1000, 2)) == WriteStatus.Queued);
        }
        Probe.Check(Label + ".old-published-identity", world.PublishedVersion == version && Probe.Bucket(host) == bucket
            && world.TryFindById(1, out EntityHandle oldOne) && oldOne == old[0]
            && world.TryFindById(2, out EntityHandle oldTwo) && oldTwo == old[1]
            && receipts.Select((a, i) => world.TryGetAppointment(a.Entity, out EntityAppointment r) && r == a
                && Probe.Receipt(host, a) == physical[i]).All(x => x));
        TickStatus status = world.Tick(1);
        Probe.CheckBound(Label + ".upper-old4-created4-not-net5", host, 8);
        Probe.Check(Label + ".net-actual-commit", status == TickStatus.Published && world.PublishedVersion == version + 1
            && world.Diagnostics.DenseRowCount == 5 && world.TryFindById(1, out EntityHandle newer1) && newer1 == fresh1
            && world.TryFindById(2, out EntityHandle newer2) && newer2 == fresh2 && world.TryFindById(5, out EntityHandle new5) && new5 == extra
            && !world.TryFindById(6, out _) && !world.TryGetPublishedEntity(canceled, out _)
            && !world.TryGetPublishedEntity(old[0], out _) && !world.TryGetPublishedEntity(old[1], out _));
        Probe.Check(Label + ".new-and-unrelated-real-receipts", new[] { fresh1, fresh2, extra }.All(h =>
            world.TryGetAppointment(h, out EntityAppointment n) && n.MotionRevision == 2 && Probe.Live(host, n))
            && world.TryGetAppointment(old[2], out EntityAppointment unaffected) && unaffected == receipts[2]
            && Probe.Receipt(host, unaffected) == physical[2] && !world.TryGetAppointment(old[0], out _) && !world.TryGetAppointment(old[1], out _));
    }

    private static void Backlog()
    {
        const string Label = "C08.05-A24";
        using PublicAoiWorld world = World();
        DeadlineAoiHost host = Host(world);
        EntityHandle[] handles = new EntityHandle[10];
        for (int i = 0; i < handles.Length; i++)
        {
            handles[i] = Create(world, i + 1, Label + ".create-" + i);
        }
        for (int i = 0; i < handles.Length; i++)
        {
            Probe.Need(Label + ".motion-" + i, world.SetMotion(handles[i], Probe.Plan(i < 5 ? 80 : 160)) == WriteStatus.Queued);
        }
        Probe.Need(Label + ".publish-real", world.Tick(0) == TickStatus.Published);
        EntityAppointment[] all = handles.Select((h, i) => Receipt(world, h, Label + ".true-ticket-" + i)).ToArray();
        long previous = world.ProcessedDueCount;
        long tick = Probe.Backlog(Label, host, all.Take(5).ToArray(), all.Skip(5).ToArray());
        Probe.Check(Label + ".actual-host-tick", world.Tick(tick) == TickStatus.Published && world.NowTick == tick);
        Probe.CheckConsumed(Label, host, previous, 10);
        Probe.Check(Label + ".old-ticket-not-replayed", all.All(a => world.TryGetPublishedEntity(a.Entity, out _)
            && !world.TryGetCertificate(a.Entity, out _)
            && (!world.TryGetAppointment(a.Entity, out EntityAppointment fresh) || fresh != a)));
        Probe.Check(Label + ".same-tick-no-duplicate", world.Tick(tick) == TickStatus.Unchanged && world.ProcessedDueCount == previous + 10);
    }

    private static void Retired()
    {
        const string Label = "C08.06-A24";
        using PublicAoiWorld world = World();
        DeadlineAoiHost host = Host(world);
        EntityHandle first = Create(world, 1, Label + ".first");
        ObserverHandle observer = world.RegisterObserver(Probe.View());
        Probe.Need(Label + ".base-input", observer != default && world.SetMotion(first, Probe.Plan(1000)) == WriteStatus.Queued);
        Probe.Need(Label + ".base-published", world.Tick(0) == TickStatus.Published && world.GetState(observer, first) == Zone.Visible);
        EntityAppointment old = Receipt(world, first, Label + ".old-ticket");
        long version = world.PublishedVersion, tick = world.NowTick;
        string entity = Probe.Entity(host, first), bucket = Probe.Bucket(host), provider = world.ProviderId;
        object fish = Probe.Fish(host), native = Probe.Wheel(host);
        int prior = Probe.Physical(host), reached = 0, notices = 0;
        world.Changed += (o, v, c) => notices++;
        EntityHandle second = Create(world, 2, Label + ".second-accepted");
        Probe.InstallResourceFault(host, () => reached++);
        bool failed = Probe.Throws<OutOfMemoryException>(() => world.Tick(1));
        Probe.Check(Label + ".actual-growth-fault", failed && reached == 1 && Probe.WheelCapacity(host) > prior
            && Probe.Physical(host) == prior && Probe.Field<bool>(fish, "faulted"));
        Probe.Check(Label + ".same-and-advanced-tick-refuse", Probe.Throws<InvalidOperationException>(() => world.Tick(tick))
            && Probe.Throws<InvalidOperationException>(() => world.Tick(1))
            && Probe.Throws<InvalidOperationException>(() => world.Tick(tick - 1)));
        Probe.Check(Label + ".old-published-no-fallback", world.PublishedVersion == version && world.NowTick == tick
            && Probe.Entity(host, first) == entity && Probe.Bucket(host) == bucket && world.GetState(observer, first) == Zone.Visible
            && world.GetState(observer, second) == Zone.NotFound && !world.TryGetPublishedEntity(second, out _)
            && notices == 0 && world.ProviderId == provider && ReferenceEquals(fish, Probe.Fish(host))
            && ReferenceEquals(native, Probe.Wheel(host)) && world.TryGetAppointment(first, out EntityAppointment receipt) && receipt == old);
    }

    private static void Ring()
    {
        const string Label = "C08.07-A24";
        using PublicAoiWorld world = World();
        DeadlineAoiHost host = Host(world);
        object pub = Probe.Field<object>(host, "publication");
        for (int i = 0; i < 70; i++)
        {
            EntityHandle h = Create(world, i + 1, Label + ".create-" + i);
            Probe.Need(Label + ".commit-" + i, world.Tick(i) == TickStatus.Published && world.TryGetPublishedEntity(h, out _));
        }
        Probe.CheckRing(Label, host, pub);
    }

    private static void RingGuard()
    {
        const string Label = "C08.07-A24";
        // 仅冻结源已经证实构造前置拒绝时，再运行此精确参数检查。
        bool rejected = false;
        try
        {
            using PublicAoiWorld world = World(int.MaxValue / 4 + 1);
        }
        catch (ArgumentOutOfRangeException ex)
        {
            rejected = ex.ParamName == "options";
        }
        Probe.Check(Label + ".actual-oversize-rejected-before-allocation", rejected);
    }
}
