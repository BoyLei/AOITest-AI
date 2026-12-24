using WorldSpatial.V1.Contracts;
using WorldSpatial.V1.Deadline.EntityDue;
using WorldSpatial.V1.Integration.Deadline;

namespace WorldSpatial.V1.Independent.A21Motion;

/// <summary>M06 补充场景：取消/重签旧票，旧到期不回放，只按新预约执行。</summary>
internal static class M06OldTicketCheck
{
    public static void Run()
    {
        string tag = "M06.OLDTICKET.";
        using ProbeWorld probe = new ProbeWorld(
            new WorldSession(931, 1), "Reference", SupplementalSupport.Options(200, 200, 300, 500));
        EntityHandle entity = probe.Create(1, SupplementalSupport.Pos(4, 0, 4), SupplementalSupport.Box(1));
        probe.World.SetMotion(entity, SupplementalSupport.Plan(1, 0, 0, 1000, 1));
        probe.Step(0);
        Suite.Equal(200L, probe.Appointment(entity).DueTick, tag + "OLD.200", "old ticket due 200");
        long oldRevision = probe.Appointment(entity).AppointmentRevision;
        Suite.Equal(WriteStatus.Queued, probe.World.SetPosition(entity, SupplementalSupport.Pos(4.04, 0, 4)),
            tag + "SAMPLE40", "on-path sample at 40");
        Suite.Equal(WriteStatus.Queued, probe.World.SetMotion(entity, SupplementalSupport.Plan(1, 0, 0, 1000, 2)),
            tag + "REARM", "replace plan with new ticket");
        probe.Step(40);
        Suite.Equal(1L, probe.World.PoseOnlySampleCount, tag + "SAMPLE40.COUNT", "sample 40 pose-only");
        HostEntitySnapshot rearmed = probe.Snapshot(entity);
        Suite.Equal(40L, rearmed.Certificate.IssuedTick, tag + "REARM.ISSUED", "reissued at 40");
        Suite.Equal(240L, rearmed.Certificate.ExpiresTick, tag + "REARM.EXP", "new ticket expires 240");
        Suite.Equal(240L, probe.Appointment(entity).DueTick, tag + "REARM.DUE", "new due 240");
        Suite.True(probe.Appointment(entity).AppointmentRevision > oldRevision, tag + "REARM.REV", "new appointment revision");
        probe.Step(200);
        Suite.Equal(0L, probe.World.ProcessedDueCount, tag + "OLD.NOTFIRED", "old due 200 does not fire");
        Suite.Equal(40L, probe.Snapshot(entity).Certificate.IssuedTick, tag + "OLD.CERTKEPT", "rearmed certificate untouched at old due");
        Suite.Equal(240L, probe.Snapshot(entity).Certificate.ExpiresTick, tag + "OLD.CERTEXP", "rearmed expiry unchanged");
        probe.Step(240);
        Suite.Equal(1L, probe.World.ProcessedDueCount, tag + "NEW.FIRED", "new due 240 fires once");
        Suite.Equal(240L, probe.Snapshot(entity).Certificate.IssuedTick, tag + "NEW.ISSUED", "reissued at 240");
        Suite.Equal(440L, probe.Snapshot(entity).Certificate.ExpiresTick, tag + "NEW.EXP", "reissued to 440");
        Suite.Equal(440L, probe.Appointment(entity).DueTick, tag + "NEW.DUE", "next ticket 440");
    }

    /// <summary>到期与改签、注销同拍：旧票不能越过最终世代/预约修订；未改签的邻居仍按时唤醒。</summary>
    public static void CheckSameTickReplacement()
    {
        foreach (string provider in new[] { "Reference", "FishMMO" })
        {
            string tag = "M06.SAME_TICK." + provider + ".";
            using ProbeWorld probe = new ProbeWorld(new WorldSession(944, 1), provider, SupplementalSupport.Options(200, 200, 300, 500));
            EntityHandle replaced = probe.Create(101, SupplementalSupport.Pos(4, 0, 4), SupplementalSupport.Box(1));
            EntityHandle reusedRevision = probe.Create(102, SupplementalSupport.Pos(4, 0, 12), SupplementalSupport.Box(1));
            EntityHandle removed = probe.Create(103, SupplementalSupport.Pos(4, 0, 20), SupplementalSupport.Box(1));
            EntityHandle unaffected = probe.Create(104, SupplementalSupport.Pos(4, 0, 28), SupplementalSupport.Box(1));
            MotionPlan oldPlan = SupplementalSupport.Plan(1, 0, 0, 1000, 1);
            foreach (EntityHandle entity in new[] { replaced, reusedRevision, removed, unaffected })
            {
                Suite.Equal(WriteStatus.Queued, probe.World.SetMotion(entity, oldPlan), tag + "QUEUE.INIT", "initial plan");
            }
            Suite.Equal(TickStatus.Published, probe.Step(0), tag + "BASELINE", "initial batch committed once");
            EntityHandle[] owners = { replaced, reusedRevision, removed, unaffected };
            EntityAppointment[] initial = new EntityAppointment[owners.Length];
            for (int index = 0; index < owners.Length; index++)
            {
                string label = tag + "INITIAL." + index + ".";
                Suite.True(probe.World.TryGetAppointment(owners[index], out initial[index]), label + "PRESENT", "old appointment exists for every owner");
                Suite.Equal(owners[index], initial[index].Entity, label + "OWNER", "full world/session/slot/generation identity");
                Suite.Equal(1L, initial[index].MotionRevision, label + "MOTION", "original motion revision");
                Suite.Equal(200L, initial[index].DueTick, label + "DUE", "all four old appointments have the same due time");
                Suite.True(initial[index].AppointmentRevision > 0 && initial[index].HasProviderTicket, label + "TICKET", "real issued provider ticket and logical revision");
                for (int earlier = 0; earlier < index; earlier++)
                {
                    Suite.True(initial[index].Ticket != initial[earlier].Ticket, label + "DISTINCT." + earlier, "different owners cannot share an issued ticket");
                }
            }
            Suite.Equal(TickStatus.Unchanged, probe.Step(199), tag + "EMPTY", "empty tick prior to deadline");
            long before = probe.World.PublishedVersion;
            Suite.Equal(WriteStatus.Queued, probe.World.SetMotion(replaced, SupplementalSupport.Plan(-1, 0, 0, 280, 2)),
                tag + "QUEUE.REV", "different motion revision accepted");
            Suite.Equal(WriteStatus.Queued, probe.World.SetMotion(reusedRevision, SupplementalSupport.Plan(-1, 0, 0, 280, 1)),
                tag + "QUEUE.TICKET", "accepted replacements need not increment caller's motion revision");
            Suite.Equal(WriteStatus.Queued, probe.World.Remove(removed), tag + "QUEUE.REMOVE", "removal accepted before due");
            EntityHandle reborn = probe.Create(103, SupplementalSupport.Pos(4, 0, 20), SupplementalSupport.Box(1));
            Suite.True(reborn.Generation != removed.Generation, tag + "GEN", "new lifetime differs");
            Suite.Equal(TickStatus.Unchanged, probe.Step(199), tag + "DUPLICATE", "same tick cannot consume these writes");
            Suite.Equal(TickStatus.Backwards, probe.Step(198), tag + "BACKWARDS", "backwards tick cannot consume these writes");
            Suite.Equal(before, probe.World.PublishedVersion, tag + "OLD.VERSION", "old commit still visible");
            Suite.Equal(1L, probe.Snapshot(replaced).Plan.Revision, tag + "OLD.PLAN", "old revision until advance");
            Suite.True(probe.World.TryGetPublishedEntity(removed, out _) && !probe.World.TryGetPublishedEntity(reborn, out _),
                tag + "OLD.LIFETIME", "reads stay on prior generation");
            for (int index = 0; index < owners.Length; index++)
            {
                string label = tag + "BEFORE_DUE." + index + ".";
                Suite.True(probe.World.TryGetAppointment(owners[index], out EntityAppointment pendingOld), label + "PRESENT", "queued writes cannot erase the old published appointment");
                Suite.Equal(initial[index], pendingOld, label + "SAME", "old owner, due, motion and opaque ticket remain exact until Tick");
            }
            Suite.Equal(TickStatus.Published, probe.Step(200), tag + "PUBLISHED", "fresh tick commits exactly once");
            Suite.Equal(before + 1, probe.World.PublishedVersion, tag + "ONCE", "no intermediate version");
            Suite.Equal(1L, probe.World.ProcessedDueCount, tag + "EXACTLY_ONE_DUE", "only the unaffected old ticket is eligible");
            Suite.Equal(2L, probe.Snapshot(replaced).Plan.Revision, tag + "NEW.REV", "final plan wins");
            EntityAppointment firstNew = probe.Appointment(replaced);
            EntityAppointment reusedNew = probe.Appointment(reusedRevision);
            Suite.Equal(280L, firstNew.DueTick, tag + "NEW.DUE", "new plan is bounded by its validUntil");
            Suite.True(firstNew.AppointmentRevision > initial[0].AppointmentRevision && firstNew.HasProviderTicket &&
                firstNew.Ticket != initial[0].Ticket && firstNew.Entity == replaced && firstNew.MotionRevision == 2,
                tag + "NEW.TICKET.REVISION", "new motion revision has a new exact appointment");
            Suite.True(reusedNew.AppointmentRevision > initial[1].AppointmentRevision && reusedNew.HasProviderTicket &&
                reusedNew.Ticket != initial[1].Ticket && reusedNew.Entity == reusedRevision && reusedNew.MotionRevision == 1,
                tag + "NEW.TICKET", "ticket identity changes even if motion revision is reused");
            Suite.Equal(280L, reusedNew.DueTick, tag + "REUSED.DUE", "old ticket cannot overwrite new due");
            Suite.True(!probe.World.TryGetPublishedEntity(removed, out _) && !probe.HasAppointment(removed) && !probe.HasAppointment(reborn),
                tag + "NO.STALE", "dead generation cannot wake new owner");
            EntityAppointment neighbor = probe.Appointment(unaffected);
            Suite.Equal(400L, neighbor.DueTick, tag + "UNCHANGED.NEXT", "unaffected entity rearmed at 200");
            Suite.True(neighbor.AppointmentRevision > initial[3].AppointmentRevision && neighbor.HasProviderTicket &&
                neighbor.Ticket != initial[3].Ticket && neighbor.Entity == unaffected && neighbor.MotionRevision == 1,
                tag + "UNCHANGED.TICKET", "legitimate old due was replaced by next logical and physical ticket");
        }
    }
}
