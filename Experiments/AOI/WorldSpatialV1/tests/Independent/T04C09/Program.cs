using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using AOITest.Research.Deadlines;
using WorldSpatial.C08.Host.Independent;
using WorldSpatial.V1.Contracts;
using WorldSpatial.V1.Deadline;
using WorldSpatial.V1.Deadline.EntityDue;
using WorldSpatial.V1.Integration.Deadline;
using WorldSpatial.V1.Ports;
using WorldSpatial.V1.Prediction.Safety;
#if C09_A24
using TestWorld = WorldSpatial.V1.Integration.PublicFacade.PublicAoiWorld;
#else
using TestWorld = WorldSpatial.V1.Integration.Deadline.DeadlineAoiHost;
#endif

namespace WorldSpatial.C09.Independent;

/// <summary>以真实A23/A24宿主和连续输入验证容量不损失证书，真实拒绝仍保守处理。</summary>
internal static class Program
{
    private const int EntityCount = 8;
    private static readonly ShapeConfig shape = new(ShapeKind.Box, default, new Position(1, 1, 1), 0, 0);
    private static long nextWorld = 9090;
#if C09_A24
    private const string Arm = "A24";
#else
    private const string Arm = "A23";
#endif

    public static int Main(string[] args)
    {
        return Probe.Run(args, new Dictionary<string, Action>
        {
            { "capacity", Capacity },
            { "trajectory", Trajectory },
            { "exhaustion", Exhaustion },
            { "identity", Identity }
        });
    }

    private static TestWorld World()
    {
        return new TestWorld(new WorldSession(++nextWorld, 2), DeadlineProviderKind.FishMMO, Probe.Options(2));
    }

    private static DeadlineAoiHost Host(TestWorld world)
    {
#if C09_A24
        return Probe.Field<DeadlineAoiHost>(world, "host");
#else
        return world;
#endif
    }

    private static Position At(long tick) => new(7.1 + 0.005 * tick, 1, 4);
    private static MotionPlan Plan(long revision = 1) =>
        new(new Position(5, 0, 0), 1000, revision, MotionTrust.GuaranteedLinear);

    private static EntityHandle Add(TestWorld world, long id, Position position)
    {
#if C09_A24
        return world.Create(id, position, shape);
#else
        return world.Add(id, position, shape);
#endif
    }

    private static void Commit(TestWorld world, long tick)
    {
        world.Tick(tick);
    }

    private static Zone ReadZone(TestWorld world, ObserverHandle observer, EntityHandle handle)
    {
#if C09_A24
        return world.GetState(observer, handle);
#else
        return world.TryGetObserverZone(observer, handle, out Zone zone) ? zone : Zone.NotFound;
#endif
    }

    private static bool Physical(DeadlineAoiHost host, EntityAppointment appointment)
    {
        if (!appointment.HasProviderTicket)
        {
            return false;
        }

        object fish = Probe.Fish(host);
        object wheel = Probe.Wheel(host);
        DeadlineTicket ticket = appointment.Ticket;
        int slot = Probe.Field<int>(ticket, "Slot");
        Array entries = Probe.Field<Array>(fish, "entries");
        if ((uint)slot >= (uint)entries.Length)
        {
            return false;
        }
        object entry = entries.GetValue(slot);
        object[] values = { slot, 0u };
        bool found = (bool)wheel.GetType().GetMethod("TryGetDue").Invoke(wheel, values);
        DeadlineOwner actualOwner = Probe.Field<DeadlineOwner>(entry, "Owner");
        return found && (uint)values[1] == unchecked((uint)appointment.DueTick)
            && actualOwner == new DeadlineOwner(appointment.Entity.Slot, appointment.Entity.Generation)
            && Probe.Field<long>(entry, "Due") == appointment.DueTick
            && Probe.Field<long>(entry, "SlotGeneration") == Probe.Field<long>(ticket, "Generation")
            && Probe.Field<long>(entry, "Revision") == Probe.Field<long>(ticket, "Revision")
            && Probe.Field<long>(fish, "epoch") == Probe.Field<long>(ticket, "Epoch");
    }

    private static void Motion(TestWorld world, EntityHandle handle, long revision, string label)
    {
        Probe.Check(label, world.SetMotion(handle, Plan(revision)) == WriteStatus.Queued);
    }

    /// <summary>实际初始合法八个实体，一次批受理；真票与证书分开检查，负控不短路其他实体。</summary>
    private static EntityHandle[] Initial(TestWorld world, string label)
    {
        EntityHandle[] handles = new EntityHandle[EntityCount];
        for (int i = 0; i < handles.Length; i++)
        {
            handles[i] = Add(world, i + 1, At(0));
            Probe.Need(label + ".create." + i, handles[i] != default);
        }
        for (int i = 0; i < handles.Length; i++)
        {
            Motion(world, handles[i], 1, label + ".motion." + i);
        }
        Commit(world, 0);
        Probe.Check(label + ".published", handles.All(h => world.TryGetPublishedEntity(h, out _)) && world.NowTick == 0);
        return handles;
    }

    private static void Capacity()
    {
        string label = Arm + ".P1";
        using TestWorld world = World();
        DeadlineAoiHost host = Host(world);
        object fish = Probe.Fish(host);
        object wheel = Probe.Wheel(host);
        Probe.Need(label + ".fixed-hint-two", Probe.Physical(host) == 2 && Probe.Book(host).Capacity == 2);
        EntityHandle[] handles = Initial(world, label);
        for (int i = 0; i < handles.Length; i++)
        {
            EntityHandle h = handles[i];
            bool hasCertificate = world.TryGetCertificate(h, out SafetyCertificate cert);
            bool hasTicket = world.TryGetAppointment(h, out EntityAppointment appointment);
            Probe.Check(label + ".certificate." + i, hasCertificate && cert.Entity == h && cert.MotionRevision == 1
                && cert.IssuedTick == 0 && cert.ExpiresTick == 80, hasCertificate ? cert.ExpiresTick.ToString() : "missing");
            Probe.Check(label + ".native-ticket." + i, hasTicket && appointment.Entity == h
                && appointment.MotionRevision == 1 && appointment.DueTick == 80 && Physical(host, appointment),
                hasTicket ? Probe.Receipt(host, appointment) : "missing");
        }
        Probe.Check(label + ".total-certificates", host.CertificateCount == EntityCount);
        Probe.Check(label + ".total-real-appointments", Probe.Book(host).AppointmentCount == EntityCount);
        Probe.Check(label + ".zero-failures", world.AppointmentFailures == 0, world.AppointmentFailures.ToString());
        Probe.Check(label + ".same-real-provider", world.ProviderKind == DeadlineProviderKind.FishMMO
            && world.ProviderId == "fishmmo-timerwheel-1155a0dee2f9" && ReferenceEquals(fish, Probe.Fish(host))
            && ReferenceEquals(wheel, Probe.Wheel(host)));
    }

    private static void Sample(TestWorld world, EntityHandle[] handles, long tick, string label)
    {
#if !C09_A24
        Commit(world, tick);
#endif
        foreach (EntityHandle h in handles)
        {
            Probe.Check(label + ".write." + h.Slot, world.SetPosition(h, At(tick)) == WriteStatus.Queued);
        }
#if C09_A24
        Commit(world, tick);
#endif
        Probe.Check(label + ".clock", world.NowTick == tick);
        Probe.Check(label + ".actual-coordinates", handles.All(h => world.TryGetPublishedEntity(h, out HostEntitySnapshot snapshot)
            && Math.Abs(snapshot.X - At(tick).X) < 1e-9 && snapshot.Z == 4));
    }

    private static void CheckBodyCoverage(TestWorld world, EntityHandle[] handles, long tick, string label)
    {
        // B真实大小固定1，独立计算XZ闭格覆盖；只在非精确边界帧取样避免浮点闭边歧义。
        double x = At(tick).X;
        int minX = (int)Math.Floor((x - 0.5) / 8);
        int maxX = (int)Math.Floor((x + 0.5) / 8);
        for (int cell = minX; cell <= maxX; cell++)
        {
            CellKey key = new(IndexLayer.Coarse, cell, 0);
            EntityHandle[] buffer = new EntityHandle[EntityCount * 2];
            ReadCount read = world.ReadPublishedCell(key, buffer);
            Probe.Check(label + ".body-cell." + cell, read.Status == ReadStatus.Complete
                && read.Written == handles.Length && new HashSet<EntityHandle>(buffer.Take(read.Written)).SetEquals(handles));
        }
    }

    private static void Trajectory()
    {
        string label = Arm + ".P2";
        using TestWorld world = World();
        DeadlineAoiHost host = Host(world);
        object fish = Probe.Fish(host);
        object wheel = Probe.Wheel(host);
        ObserverHandle east = world.RegisterObserver(new ViewSpec(new ViewRect(8, 0, 15.9, 7.9),
            new ViewRect(8, 0, 15.9, 7.9)));
        Probe.Need(label + ".east-observer", east != default);
#if C09_A24
        List<ZoneChange> notices = new();
        world.Changed += (observer, version, changes) =>
        {
            if (observer == east)
            {
                for (int i = 0; i < changes.Length; i++)
                {
                    notices.Add(changes[i]);
                }
            }
        };
#endif
        EntityHandle[] handles = Initial(world, label);
        Dictionary<EntityHandle, EntityAppointment> oldTickets = new();
        Dictionary<EntityHandle, SafetyCertificate> oldCertificates = new();
        foreach (EntityHandle h in handles)
        {
            Probe.Need(label + ".initial-ticket." + h.Slot, world.TryGetAppointment(h, out EntityAppointment old) && Physical(host, old));
            oldTickets.Add(h, old);
            Probe.Need(label + ".initial-certificate." + h.Slot, world.TryGetCertificate(h, out SafetyCertificate cert)
                && cert.ExpiresTick == 80);
            oldCertificates.Add(h, cert);
        }
        Probe.Check(label + ".initial-east-hidden", handles.All(h => ReadZone(world, east, h) == Zone.Hidden));
        long processedBefore = host.ProcessedDueCount;
        foreach (long tick in new long[] { 40, 79 })
        {
            string sample = label + "." + tick;
            Sample(world, handles, tick, sample);
            Probe.Check(sample + ".all-original-tickets", handles.All(h => world.TryGetAppointment(h, out EntityAppointment a)
                && a == oldTickets[h] && Physical(host, a)));
            Probe.Check(sample + ".all-original-certificates", handles.All(h => world.TryGetCertificate(h, out SafetyCertificate c)
                && c == oldCertificates[h]));
            Probe.Check(sample + ".no-early-delivery", host.ProcessedDueCount == processedBefore);
            Probe.Check(sample + ".east-hidden", handles.All(h => ReadZone(world, east, h) == Zone.Hidden));
            CheckBodyCoverage(world, handles, tick, sample);
        }
        // 同刻真实输入可以先处理到期，旧预约不应再执行一次；A23立即式入口与A24延迟批分别验真。
#if C09_A24
        long rechecksBeforeBoundary = host.RecheckSampleCount;
#endif
        foreach (long tick in new long[] { 80, 100, 120, 160, 200, 240, 280, 320 })
        {
            string sample = label + "." + tick;
            Sample(world, handles, tick, sample);
            if (tick == 80)
            {
                Probe.Check(sample + ".all-old-tickets-retired", handles.All(h => !Physical(host, oldTickets[h])));
#if C09_A24
                Probe.Check(sample + ".real-latest-sample-recheck", host.RecheckSampleCount == rechecksBeforeBoundary + EntityCount
                    && host.ProcessedDueCount == processedBefore, $"rechecks={host.RecheckSampleCount - rechecksBeforeBoundary}, processed={host.ProcessedDueCount - processedBefore}");
                Probe.Check(sample + ".all-reissued-native-tickets", handles.All(h =>
                    world.TryGetCertificate(h, out SafetyCertificate c) && c.IssuedTick == tick &&
                    world.TryGetAppointment(h, out EntityAppointment a) && a.AppointmentRevision > oldTickets[h].AppointmentRevision &&
                    a.DueTick > tick && a.DueTick <= c.ExpiresTick && Physical(host, a)));
#else
                Probe.Check(sample + ".true-due-delivery", host.ProcessedDueCount == processedBefore + EntityCount);
#endif
            }
            if (tick != 80)
            {
                CheckBodyCoverage(world, handles, tick, sample);
            }
            foreach (EntityHandle h in handles)
            {
                if (world.TryGetCertificate(h, out SafetyCertificate cert) && cert.ExpiresTick > tick)
                {
                    Probe.Check(sample + ".live-proof-ticket." + h.Slot,
                        world.TryGetAppointment(h, out EntityAppointment a) && a.MotionRevision == cert.MotionRevision
                        && a.DueTick <= cert.ExpiresTick && a.DueTick > tick && Physical(host, a));
                }
            }
            Probe.Check(sample + ".no-capacity-degradation", world.AppointmentFailures == 0);
        }
#if C09_A24
        Probe.Check(label + ".actual-due-treated", host.RecheckSampleCount >= rechecksBeforeBoundary + EntityCount
            && handles.All(h => !Physical(host, oldTickets[h])),
            $"actual-rechecks={host.RecheckSampleCount - rechecksBeforeBoundary}, independent-old-due={host.ProcessedDueCount - processedBefore}");
#else
        Probe.Check(label + ".actual-due-treated", host.ProcessedDueCount >= processedBefore + EntityCount, host.ProcessedDueCount.ToString());
#endif
        Probe.Check(label + ".east-visible", handles.All(h => ReadZone(world, east, h) == Zone.Visible));
#if !C09_A24
        List<ZoneChange> notices = host.PublishedBatches.Where(b => b.Observer == east).SelectMany(b => b.Changes).ToList();
#endif
        foreach (EntityHandle h in handles)
        {
            Probe.Check(label + ".one-real-enter." + h.Slot, notices.Count(c => c.Entity == h && c.Old == Zone.Hidden
                && c.New == Zone.Visible) == 1);
        }
        Probe.Check(label + ".whole-run-same-wheel", ReferenceEquals(fish, Probe.Fish(host))
            && ReferenceEquals(wheel, Probe.Wheel(host)) && world.ProviderKind == DeadlineProviderKind.FishMMO
            && world.AppointmentFailures == 0);
    }

    private static void Exhaustion()
    {
        string label = Arm + ".N2";
        using TestWorld world = World();
        DeadlineAoiHost host = Host(world);
        EntityHandle first = Add(world, 1, At(0));
        EntityHandle second = Add(world, 2, At(0));
        Motion(world, first, 1, label + ".first-motion");
        Commit(world, 0);
        Probe.Need(label + ".old-physical-ticket", world.TryGetAppointment(first, out EntityAppointment old) && Physical(host, old));
        Probe.Need(label + ".second-no-ticket", !world.TryGetAppointment(second, out _) && !world.TryGetCertificate(second, out _));
        long issued = host.IssuedCertificateCount;
        long failed = host.AppointmentFailures;
        object fish = Probe.Fish(host);
        object wheel = Probe.Wheel(host);
        EntityDueBook book = Probe.Book(host);
        // 真实A12的序列耗尽由已有TryGetNextAppointmentRevision检查，不替换provider/Arm结果。
        book.GetType().GetField("appointmentSequence", BindingFlags.NonPublic | BindingFlags.Instance).SetValue(book, long.MaxValue);
        Motion(world, second, 1, label + ".real-motion-candidate");
        Commit(world, 1);
        Probe.Check(label + ".actual-issued-then-revoked", host.IssuedCertificateCount == issued + 1
            && !world.TryGetCertificate(second, out _) && !world.TryGetAppointment(second, out _)
            && world.TryGetPublishedEntity(second, out HostEntitySnapshot snapshot) && snapshot.HasPlan);
        Probe.Check(label + ".one-failure", host.AppointmentFailures == failed + 1);
        Probe.Check(label + ".unaffected-old-receipt", world.TryGetAppointment(first, out EntityAppointment still) && still == old
            && Physical(host, still) && ReferenceEquals(fish, Probe.Fish(host)) && ReferenceEquals(wheel, Probe.Wheel(host)));
        long rechecks = host.RecheckSampleCount;
        Sample(world, new[] { second }, 2, label + ".after-rejection");
        Probe.Check(label + ".conservative-next-sample", host.RecheckSampleCount > rechecks
            && !world.TryGetCertificate(second, out _) && !world.TryGetAppointment(second, out _));
    }

    private static void Identity()
    {
        string label = Arm + ".N3";
        using TestWorld world = World();
        DeadlineAoiHost host = Host(world);
        EntityHandle oldHandle = Add(world, 1, At(0));
        Motion(world, oldHandle, 1, label + ".first-motion");
        Commit(world, 0);
        Probe.Need(label + ".old-ticket", world.TryGetAppointment(oldHandle, out EntityAppointment old) && Physical(host, old));
        object fish = Probe.Fish(host);
        object wheel = Probe.Wheel(host);
        Probe.Check(label + ".remove", world.Remove(oldHandle) == WriteStatus.Queued);
        EntityHandle fresh = Add(world, 1, At(0));
        Probe.Need(label + ".new-generation", fresh != default && fresh.Slot == oldHandle.Slot && fresh.Generation > oldHandle.Generation);
        Motion(world, fresh, 2, label + ".new-motion");
        Commit(world, 1);
        Probe.Need(label + ".fresh-native-ticket", world.TryGetAppointment(fresh, out EntityAppointment next) && Physical(host, next)
            && next.Ticket != old.Ticket);
        Probe.Check(label + ".stale-native-rejected", !((IAoiDeadlineScheduler)fish).TryCancel(old.Ticket)
            && Physical(host, next));
        long version = world.PublishedVersion;
        long failures = world.AppointmentFailures;
        string state = Probe.Entity(host, fresh);
        Probe.Check(label + ".old-handle-rejected", world.SetMotion(oldHandle, Plan(3)) == WriteStatus.InvalidHandle
            && world.SetPosition(oldHandle, At(1)) == WriteStatus.InvalidHandle);
        Probe.Check(label + ".invalid-position-rejected", world.SetPosition(fresh, new Position(double.NaN, 0, 0)) == WriteStatus.InvalidInput);
        ShapeConfig invalid = new(ShapeKind.Box, default, new Position(0, 1, 1), 0, 0);
#if C09_A24
        Probe.Check(label + ".invalid-shape-rejected", world.SetShape(fresh, invalid) == WriteStatus.InvalidInput);
#else
        Probe.Check(label + ".invalid-shape-rejected", world.Add(900, At(0), invalid) == default);
#endif
        Probe.Check(label + ".rejected-unchanged", Probe.Entity(host, fresh) == state && world.PublishedVersion == version
            && world.AppointmentFailures == failures && world.TryGetAppointment(fresh, out EntityAppointment preserved) && preserved == next
            && Physical(host, preserved) && !world.TryGetPublishedEntity(oldHandle, out _));
        Probe.Check(label + ".same-provider", world.ProviderKind == DeadlineProviderKind.FishMMO
            && ReferenceEquals(fish, Probe.Fish(host)) && ReferenceEquals(wheel, Probe.Wheel(host)));
    }
}
