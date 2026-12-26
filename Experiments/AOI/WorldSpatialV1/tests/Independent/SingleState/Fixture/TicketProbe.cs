using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using WorldSpatial.V1.Contracts;
using WorldSpatial.V1.Deadline.EntityDue;
using WorldSpatial.V1.Integration.Deadline;
using WorldSpatial.V1.Integration.PublicFacade;
using static WorldSpatial.V1.Tests.SingleState.Fixture.Program;

namespace WorldSpatial.V1.Tests.SingleState.Fixture
{
    /// <summary>只读核对 A12 逻辑票与同世界真实 Fish 轮。旧票失活、无输入时重核一次和实际消费总量三者都必须成立。</summary>
    internal sealed class TicketProbe
    {
        private delegate bool ReadWheel(int slot, out uint due);

        private const BindingFlags PrivateInstance = BindingFlags.Instance | BindingFlags.NonPublic;
        private readonly EntityDueBook book;
        private readonly object wheel;
        private readonly ReadWheel readWheel;
        private readonly Func<EntityAppointment, bool> current;
        private readonly Dictionary<int, EntityDue> pending;
        private readonly List<int> fired;
        private readonly EntityAppointment[] previous = new EntityAppointment[FrozenInputs.Total];
        private readonly long[] revisions = new long[FrozenInputs.Total];
        private readonly long[] poses = new long[FrozenInputs.Total];
        private readonly HashSet<long> consumed = new();
        private readonly StreamWriter log;
        private readonly PublicAoiWorld world;
        private int witnessed;

        internal TicketProbe(PublicAoiWorld world, StreamWriter log)
        {
            this.world = world;
            this.log = log;
            book = Read<EntityDueBook>(Read<DeadlineAoiHost>(world, "host"), "dueBook");
            wheel = Read<object>(book, "wheel");
            pending = Read<Dictionary<int, EntityDue>>(book, "pendingDue");
            fired = Read<List<int>>(book, "fired");
            readWheel = wheel.GetType().GetMethod("TryGetDue")!.CreateDelegate<ReadWheel>(wheel);
            current = typeof(EntityDueBook).GetMethod("HasCurrentProviderTicket", PrivateInstance)!
                .CreateDelegate<Func<EntityAppointment, bool>>(book);
            log.WriteLine("tick\tindex\tslot\tgeneration\toldMotion\toldRevision\toldDue\toldStillLive\tmotion\trevision\tdue\tissued\twheelDue\tphysicalEpoch\tphysicalSlot\tphysicalGen\tphysicalRev\tidentityMatches\toldA08\tnewA08\tinput\tconsumed");
        }

        private static T Read<T>(object owner, string name)
        {
            object? value = owner.GetType().GetField(name, PrivateInstance)?.GetValue(owner);
            return value is T typed ? typed : throw new MissingFieldException(owner.GetType().Name, name);
        }

        internal void Before(long tick)
        {
            witnessed = 0;
            int count = 0;
            foreach (EntityAppointment item in previous)
            {
                if (!item.HasProviderTicket)
                {
                    continue;
                }
                if (!current(item) || !readWheel(item.Entity.Slot, out uint due) || due != item.DueTick
                    || item.DueTick <= world.NowTick)
                {
                    throw new InvalidDataException($"T{tick} lost physical ticket before input: {item}");
                }
                count++;
            }
            Require(count == book.AppointmentCount && pending.Count == 0 && fired.Count == 0,
                $"T{tick} pre-state appointments={count}/{book.AppointmentCount}, pending={pending.Count}, fired={fired.Count}");
        }

        internal bool Observe(long tick, int i, ExpectedEntity expected, EntityHandle handle,
            HostEntitySnapshot? snapshot, bool input)
        {
            EntityAppointment old = previous[i];
            bool oldLive = old.HasProviderTicket && current(old);
            bool exists = world.TryGetAppointment(handle, out EntityAppointment now);
            bool scheduled = readWheel(handle.Slot, out uint due);
            bool live = exists && current(now);
            long epoch = 0;
            int slot = -1;
            long generation = 0;
            long revision = 0;
            bool sameWheel = false;
            if (exists)
            {
                object receipt = now.Ticket;
                epoch = Read<long>(receipt, "Epoch");
                slot = Read<int>(receipt, "Slot");
                generation = Read<long>(receipt, "Generation");
                revision = Read<long>(receipt, "Revision");
                sameWheel = ReferenceEquals(wheel, Read<object>(receipt, "Identity"));
            }

            // 对这些脚本，静默到期后不会重签。采样、删除、换计划造成的失活不能计为消费。
            bool consumedOnce = old.HasProviderTicket && !oldLive && !input && old.DueTick <= tick
                && snapshot != null && !exists && !scheduled && snapshot.ReservationRevision == revisions[i] + 1
                && snapshot.ReservationDueTick == tick && snapshot.PoseVersion == poses[i]
                && snapshot.HasPlan && snapshot.Plan.Revision == old.MotionRevision && !pending.ContainsKey(handle.Slot);
            if (exists || old.HasProviderTicket || scheduled)
            {
                log.WriteLine($"{tick}\t{i}\t{handle.Slot}\t{handle.Generation}\t{old.MotionRevision}\t{old.AppointmentRevision}\t{old.DueTick}\t{oldLive}\t{now.MotionRevision}\t{now.AppointmentRevision}\t{now.DueTick}\t{now.HasProviderTicket}\t{(scheduled ? (long)due : -1)}\t{epoch}\t{slot}\t{generation}\t{revision}\t{sameWheel}\t{revisions[i]}\t{snapshot?.ReservationRevision}\t{input}\t{consumedOnce}");
            }
            if (consumedOnce)
            {
                Require(consumed.Add(old.AppointmentRevision), $"T{tick} duplicate consumption {old}");
                witnessed++;
            }
            if (exists != expected.Active || scheduled != exists || live != exists ||
                (exists && (now.Entity != handle || now.MotionRevision != expected.Plan.Revision
                    || now.AppointmentRevision != expected.TicketRevision || now.DueTick != expected.Due
                    || due != now.DueTick || !sameWheel || epoch != 1 || slot != handle.Slot
                    || generation != handle.Generation || revision != now.AppointmentRevision))
                || (old.HasProviderTicket && oldLive != (now == old))
                || (!input && old.HasProviderTicket && !oldLive && !consumedOnce))
            {
                throw new InvalidDataException($"T{tick} ticket i={i} expected active={expected.Active} rev={expected.TicketRevision} due={expected.Due}, actual {old} -> {now}, physical={scheduled}/{due}, consumed={consumedOnce}");
            }
            previous[i] = now;
            revisions[i] = snapshot?.ReservationRevision ?? 0;
            poses[i] = snapshot?.PoseVersion ?? 0;
            return consumedOnce;
        }

        internal int Finish(long tick, ExpectedWorld truth, long delta)
        {
            Require(witnessed == delta && witnessed == truth.Due.Count && consumed.Count == world.ProcessedDueCount
                && book.AppointmentCount == truth.ActiveTickets && pending.Count == 0 && fired.Count == 0,
                $"T{tick} expected due {truth.Due.Count} actual delta {delta} witnessed {witnessed} active {book.AppointmentCount}/{truth.ActiveTickets} pending {pending.Count} fired {fired.Count}");
            return witnessed;
        }
    }
}
