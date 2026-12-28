using System;
using WorldSpatial.V1.Contracts;
using WorldSpatial.V1.Deadline;
using WorldSpatial.V1.Deadline.EntityDue;
using WorldSpatial.V1.Integration.Deadline;
using WorldSpatial.V1.Integration.PublicFacade;

namespace Independent.A24;

/// <summary>独立的失败原子性和同刻输入见证，利用公开入口；不改产品、不反射、不依赖计时。</summary>
internal static partial class PublicFacadeSuite
{
    /// <summary>不可变几何分类器；故障开关模拟外部分类依赖暂不可用，不读取或修改世界。</summary>
    private sealed class FaultableFootprint : IViewFootprint
    {
        public long Version => 1;
        public bool Fail { get; set; }
        public int FaultCallCount { get; private set; }
        public RegionCellRelation ClassifyCell(ViewRect cell)
        {
            if (Fail)
            {
                FaultCallCount++;
                throw new InvalidOperationException("a24.inject.classifierUnavailable");
            }
            return RegionCellRelation.Inside;
        }
    }

    private static void TestBatchFailureAtomicity(DeadlineProviderKind provider, string prefix, CheckLog log)
    {
        using PublicAoiWorld world = A24TestSupport.NewWorld(provider);
        EntityHandle entity = world.Create(9501, new Position(7.1, 0, 4), A24TestSupport.UnitBox);
        world.SetMotion(entity, A24TestSupport.LinearPlan(5, 0, 1000, 1));
        ObserverHandle existing = world.RegisterObserver(A24TestSupport.ViewAt(0, 0, 6, 0));
        world.Tick(0);
        long version = world.PublishedVersion;
        bool initial = world.TryGetAppointment(entity, out EntityAppointment ticket) && ticket.DueTick == 80;
        log.Expect(initial, prefix + ".a24.atomic.initialDue80");
        int batches = 0;
        world.Changed += (observer, v, changes) =>
        {
            batches++;
        };
        EntityHandle reserved = world.Create(9502, new Position(4, 0, 4), A24TestSupport.UnitBox);
        log.Expect(world.SetPosition(reserved, new Position(12, 0, 4)) == WriteStatus.Queued, prefix + ".a24.atomic.reservedWritable");
        world.AbortPending();
        log.Expect(world.SetPosition(reserved, default) == WriteStatus.InvalidHandle && !world.TryFindById(9502, out _), prefix + ".a24.atomic.abortRetiresReserved");
        log.Expect(world.SetPosition(entity, new Position(double.NaN, 0, 4)) == WriteStatus.InvalidInput &&
            world.TryGetPublishedEntity(entity, out HostEntitySnapshot old) && old.X == 7.1 &&
            world.TryGetAppointment(entity, out EntityAppointment unchanged) && unchanged.Equals(ticket),
            prefix + ".a24.atomic.invalidLeavesPrevious");
        world.SetPosition(entity, new Position(7.5, 0, 4));
        world.SetMotion(entity, A24TestSupport.LinearPlan(-1, 0, 1000, 2));
        log.Expect(world.Tick(0) == TickStatus.Unchanged && world.Tick(-1) == TickStatus.Backwards &&
            world.PublishedVersion == version && world.TryGetPublishedEntity(entity, out HostEntitySnapshot oldAgain) && oldAgain.X == 7.1,
            prefix + ".a24.atomic.repeatAndBackwardNonConsuming");
        long due = world.ProcessedDueCount;
        world.Tick(80);
        log.Expect(world.PublishedVersion == version + 1 && world.ProcessedDueCount == due &&
            world.TryGetPublishedEntity(entity, out HostEntitySnapshot next) && next.X == 7.5 &&
            world.TryGetAppointment(entity, out EntityAppointment nextTicket) && nextTicket.MotionRevision == 2 && nextTicket.DueTick > 80,
            prefix + ".a24.atomic.newInputSuppressesStaleDue");
        long beforeFailure = world.PublishedVersion;
        long beforeClock = world.NowTick;
        int previousCallbacks = batches;
        world.TryGetAppointment(entity, out EntityAppointment originalTicket);
        FaultableFootprint dependency = new();
        ViewSpec view = A24TestSupport.ViewAt(1, 0, 6, 0) with { VisibleFootprint = dependency };
        ObserverHandle reservedView = world.RegisterObserver(view);
        WriteStatus enqueued = world.SetPosition(entity, new Position(40, 0, 4));
        log.Expect(reservedView != default && enqueued == WriteStatus.Queued, prefix + ".a24.atomic.dependencyAccepted");
        dependency.Fail = true;
        bool threw = false;
        TickStatus status = TickStatus.Unchanged;
        try
        {
            status = world.Tick(81);
        }
        catch (InvalidOperationException error) when (error.Message == "a24.inject.classifierUnavailable")
        {
            threw = true;
        }
        // A failed commit may surface an error or rejection, but it cannot expose partial state.
        log.Expect(dependency.FaultCallCount > 0, prefix + ".a24.atomic.classifierFaultWasReached");
        log.Expect(threw || status == TickStatus.Unchanged, prefix + ".a24.atomic.commitRejected");
        world.TryGetPublishedEntity(entity, out HostEntitySnapshot leaked);
        bool stillArmed = world.TryGetAppointment(entity, out EntityAppointment seenTicket);
        Console.WriteLine(System.Text.Json.JsonSerializer.Serialize(new
        {
            kind = "atomicWitness", provider = provider.ToString(), classifierFaultCalls = dependency.FaultCallCount, threw, returnedStatus = threw ? null : status.ToString(),
            beforeVersion = beforeFailure, afterVersion = world.PublishedVersion,
            beforeClock, afterClock = world.NowTick, beforeX = 7.5, afterX = leaked.X,
            beforeDue = originalTicket.DueTick, beforeRevision = originalTicket.MotionRevision,
            afterDue = stillArmed ? (long?)seenTicket.DueTick : null, afterRevision = stillArmed ? (long?)seenTicket.MotionRevision : null,
            previousCallbacks, afterCallbacks = batches, beforeZone = Zone.Visible.ToString(),
            afterZone = world.GetState(existing, entity).ToString(), reservedObserverState = world.GetState(reservedView, entity).ToString()
        }));
        log.Expect(world.PublishedVersion == beforeFailure, prefix + ".a24.atomic.failedVersionStable");
        log.Expect(world.NowTick == beforeClock, prefix + ".a24.atomic.failedClockStable");
        log.Expect(world.TryGetPublishedEntity(entity, out HostEntitySnapshot snapshot) && snapshot.X == 7.5,
            prefix + ".a24.atomic.failedPoseStable");
        log.Expect(world.TryGetAppointment(entity, out EntityAppointment afterFailure) && afterFailure.Equals(originalTicket),
            prefix + ".a24.atomic.failedTicketStable");
        log.Expect(batches == previousCallbacks, prefix + ".a24.atomic.failedCallbackSilent");
        log.Expect(world.GetState(reservedView, entity) == Zone.NotFound &&
            world.GetState(existing, entity) == Zone.Visible, prefix + ".a24.atomic.failedReadStable");
    }
}
