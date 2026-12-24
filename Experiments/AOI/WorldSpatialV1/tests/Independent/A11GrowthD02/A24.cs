using WorldSpatial.V1.Contracts;
using WorldSpatial.V1.Deadline;
using WorldSpatial.V1.Deadline.EntityDue;
using WorldSpatial.V1.Integration.Deadline;
using WorldSpatial.V1.Integration.PublicFacade;

namespace Independent.A11GrowthD02;

/// <summary>引用真实A24工件，验证公开暂存、取消、重签、到期；没有业务生命周期替身。</summary>
internal static class A24
{
    private static int Main()
    {
        Check.AssemblyAudit(typeof(PublicAoiWorld).Assembly, "P-D02.A24.surface");
        Check.That("P-D02.A24.linkedActualHost", typeof(DeadlineAoiHost).Assembly == typeof(PublicAoiWorld).Assembly);
        using PublicAoiWorld world = new(new WorldSession(24073, 1), DeadlineProviderKind.FishMMO, Check.Options);
        EntityHandle a = world.Create(93, new Position(3.5, 0, 3.5), Check.Shape);
        EntityHandle b = world.Create(94, new Position(3.5, 0, 4.5), Check.Shape);
        Check.That("P-D02.A24.create", a != default && b != default);
        Check.That("P-D02.A24.motionA", world.SetMotion(a, Check.Plan(2, 1)) == WriteStatus.Queued);
        Check.That("P-D02.A24.motionB", world.SetMotion(b, Check.Plan(2, 1)) == WriteStatus.Queued);
        Check.That("P-D02.A24.commit0", world.Tick(0) == TickStatus.Published && world.NowTick == 0);
        Check.That("P-D02.A24.bothAppointments", world.TryGetAppointment(a, out EntityAppointment first) &&
            world.TryGetAppointment(b, out EntityAppointment other) && first.HasProviderTicket && other.HasProviderTicket &&
            first.DueTick == 200 && other.DueTick == 200);
        Check.That("P-D02.A24.tick49", world.Tick(49) == TickStatus.Unchanged && world.NowTick == 49 && world.ProcessedDueCount == 0);
        Check.That("P-D02.A24.sample", world.SetPosition(a, new Position(3.6, 0, 3.5)) == WriteStatus.Queued);
        Check.That("P-D02.A24.rescheduleInput", world.SetMotion(a, Check.Plan(1.5, 2)) == WriteStatus.Queued);
        Check.That("P-D02.A24.cancelInput", world.Remove(b) == WriteStatus.Queued);
        Check.That("P-D02.A24.pendingRetainsOld", world.TryGetAppointment(a, out EntityAppointment pending) && pending.Ticket == first.Ticket &&
            world.TryGetAppointment(b, out _));
        TickStatus commit = world.Tick(50);
        Check.That("P-D02.A24.commit50", commit != TickStatus.Reentrant && commit != TickStatus.Backwards && world.NowTick == 50);
        Check.That("P-D02.A24.rescheduledTicket", world.TryGetAppointment(a, out EntityAppointment updated) &&
            updated.HasProviderTicket && updated.Ticket != first.Ticket && updated.MotionRevision == 2 && updated.DueTick == 250);
        Check.That("P-D02.A24.cancelRemoved", !world.TryGetAppointment(b, out _) && !world.TryFindById(94, out _));
        world.Tick(200);
        Check.That("P-D02.A24.oldAndCanceledDueAbsent", world.NowTick == 200 && world.ProcessedDueCount == 0);
        world.Tick(250);
        Check.That("P-D02.A24.actualNewDue", world.NowTick == 250 && world.ProcessedDueCount == 1);
        Check.That("P-D02.A24.sameTickNoDuplicate", world.Tick(250) == TickStatus.Unchanged && world.ProcessedDueCount == 1);
        Check.That("P-D02.A24.stillFish", world.ProviderKind == DeadlineProviderKind.FishMMO &&
            world.ProviderId == DeadlineProviders.FishMMOProviderId);
        return Check.Finish("A24");
    }
}
