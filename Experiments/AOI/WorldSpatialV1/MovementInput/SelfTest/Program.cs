using System;
using WorldSpatial.V1.Contracts;
using WorldSpatial.V1.MovementInput;

/// <summary>A03 开发侧自测；验证显式写入、批内合并、原因优先、世代隔离与事务边界，不是独立验收。</summary>
internal static class Program
{
    private static int checks;

    private static void Main()
    {
        try
        {
            ThreeWritesAndIdle();
            PositionAndMotionDistinct();
            ReasonPriorityAndLifecycle();
            GenerationIsolation();
            RoundTripCrossBoundaryAndAbort();
            ValidationAndCopyPending();
            Console.WriteLine($"A03 developer self-test PASS: {checks} assertions");
        }
        catch (Exception exception)
        {
            Console.Error.WriteLine($"A03 developer self-test FAIL after {checks} assertions: {exception}");
            Environment.ExitCode = 1;
        }
    }

    private static void Check(bool condition, string message)
    {
        checks++;
        if (!condition)
        {
            throw new InvalidOperationException(message);
        }
    }

    private static ShapeConfig Box()
    {
        return new ShapeConfig(ShapeKind.Box, default, new Position(1, 1, 1), 0, 0);
    }

    private static Rotation QuarterTurnY()
    {
        double half = Math.Sqrt(0.5);
        return new Rotation(0, half, 0, half);
    }

    private static void ThreeWritesAndIdle()
    {
        MovementInputStore store = new(new WorldSession(101, 7), 4, 8);
        Check(store.PendingCount == 0, "fresh store has no pending work");
        ShapeConfig box = Box();
        EntityHandle moved = store.Create(1, new Position(0, 0, 0), box);
        EntityHandle idle = store.Create(2, new Position(9, 0, 9), box);
        Check(moved != default && idle != default && moved != idle, "create returns distinct handles");
        Check(store.PendingCount == 2, "each create is one pending identity");
        Check(store.TryGetPending(moved, out PendingMaintenance created) &&
            created.Reason == MaintenanceReason.Created && created.Alive &&
            created.State.Position == new Position(0, 0, 0), "create reason and initial value");
        store.Commit();
        Check(store.PendingCount == 0, "commit consumes the create batch");
        Check(store.TryGetPublished(moved, out EntitySnapshot published) &&
            published.Position == new Position(0, 0, 0) && published.PoseVersion == 1, "published initial value");
        Check(store.SetPosition(moved, new Position(1, 0, 0)) == WriteStatus.Queued, "first write queued");
        Check(store.SetPosition(moved, new Position(2, 0, 0)) == WriteStatus.Queued, "second write queued");
        Check(store.SetPosition(moved, new Position(3, 0, 0)) == WriteStatus.Queued, "third write queued");
        Check(store.PendingCount == 1, "three writes merge to one pending identity");
        Check(store.TryGetPending(moved, out PendingMaintenance pending) &&
            pending.Reason == MaintenanceReason.Position && pending.Alive &&
            pending.State.Position == new Position(3, 0, 0) &&
            pending.State.PoseVersion == 4, "pending holds latest value and version");
        Check(!store.TryGetPending(idle, out _), "static identity produces zero pending writes");
        Check(store.TryGetPublished(moved, out published) &&
            published.Position == new Position(0, 0, 0) && published.PoseVersion == 1,
            "published state remains previous version before commit");
        Check(store.TryGetLatest(moved, out EntitySnapshot latest) &&
            latest.Position == new Position(3, 0, 0) && latest.PoseVersion == 4,
            "working state exposes latest value");
        store.Commit();
        Check(store.TryGetPublished(moved, out published) &&
            published.Position == new Position(3, 0, 0) && published.PoseVersion == 4,
            "commit publishes final value once");
        Check(!store.TryGetPending(idle, out _), "idle still has no pending entry");
    }

    private static void PositionAndMotionDistinct()
    {
        MovementInputStore store = new(new WorldSession(102, 3));
        EntityHandle entity = store.Create(5, new Position(1, 0, 1), Box());
        store.Commit();
        MotionPlan first = new MotionPlan(
            new Position(5, 0, -2), 80, 11, MotionTrust.GuaranteedLinear);
        Check(store.SetMotion(entity, first) == WriteStatus.Queued, "SetMotion queued");
        Check(store.TryGetPending(entity, out PendingMaintenance pending) &&
            pending.Reason == MaintenanceReason.Motion &&
            pending.State.Position == new Position(1, 0, 1) &&
            pending.State.HasMotionPlan && pending.State.MotionPlan == first &&
            pending.State.PoseVersion == 1 && pending.State.ShapeVersion == 1,
            "SetMotion changes plan only");
        Check(store.SetPosition(entity, new Position(4, 0, 1)) == WriteStatus.Queued, "position write queued");
        Check(store.PendingCount == 1 &&
            store.TryGetPending(entity, out pending) &&
            pending.Reason == MaintenanceReason.Motion &&
            pending.State.Position == new Position(4, 0, 1) &&
            pending.State.MotionPlan == first && pending.State.PoseVersion == 2 &&
            pending.State.ShapeVersion == 1,
            "SetPosition updates position without replacing plan");
        store.Commit();
        Check(store.SetPosition(entity, new Position(6, 0, 1)) == WriteStatus.Queued, "plain move queued");
        Check(store.TryGetPending(entity, out pending) &&
            pending.Reason == MaintenanceReason.Position &&
            pending.State.Position == new Position(6, 0, 1) &&
            pending.State.PoseVersion == 3 &&
            pending.State.HasMotionPlan && pending.State.MotionPlan == first,
            "plain SetPosition keeps existing plan and reason");
        store.Commit();
        MotionPlan second = new MotionPlan(
            new Position(-3, 0, 4), 120, 12, MotionTrust.InstantaneousOnly);
        Check(store.SetMotion(entity, second) == WriteStatus.Queued, "replacement plan queued");
        Check(store.TryGetPending(entity, out pending) &&
            pending.Reason == MaintenanceReason.Motion &&
            pending.State.Position == new Position(6, 0, 1) &&
            pending.State.PoseVersion == 3 &&
            pending.State.MotionPlan == second && pending.State.HasMotionPlan,
            "SetMotion replaces plan but not pose");
        store.Commit();
        Check(store.InvalidateMotion(entity) == WriteStatus.Queued, "invalidation queued");
        Check(store.TryGetPending(entity, out pending) &&
            pending.Reason == MaintenanceReason.ForcedChange &&
            !pending.State.HasMotionPlan && pending.State.MotionPlan == default &&
            pending.State.Position == new Position(6, 0, 1) &&
            pending.State.PoseVersion == 3,
            "InvalidateMotion clears plan and keeps pose");
        Check(store.SetPosition(entity, new Position(7, 0, 1)) == WriteStatus.Queued, "move after invalidation");
        Check(store.TryGetPending(entity, out pending) &&
            pending.Reason == MaintenanceReason.ForcedChange &&
            !pending.State.HasMotionPlan &&
            pending.State.Position == new Position(7, 0, 1) && pending.State.PoseVersion == 4,
            "move does not restore or downgrade invalidated plan");
        store.Commit();
        Check(store.SetPosition(entity, new Position(8, 0, 1)) == WriteStatus.Queued, "move without plan");
        Check(store.TryGetPending(entity, out pending) &&
            pending.Reason == MaintenanceReason.Position && !pending.State.HasMotionPlan,
            "position write never invents a motion plan");
        store.Commit();
        Rotation turn = QuarterTurnY();
        Check(store.SetOrientation(entity, turn) == WriteStatus.Queued, "orientation queued");
        Check(store.TryGetPending(entity, out pending) &&
            pending.Reason == MaintenanceReason.Orientation &&
            pending.State.Orientation == turn &&
            pending.State.Position == new Position(8, 0, 1) &&
            pending.State.PoseVersion == 6 && pending.State.ShapeVersion == 1,
            "orientation advances pose version at fixed position");
        store.Commit();
        Check(store.SetMotion(entity, second) == WriteStatus.Queued, "new plan after invalidation");
        Check(store.SetOrientation(entity, Rotation.Identity) == WriteStatus.Queued, "orientation after plan");
        Check(store.TryGetPending(entity, out pending) &&
            pending.Reason == MaintenanceReason.Orientation &&
            pending.State.HasMotionPlan && pending.State.MotionPlan == second &&
            pending.State.PoseVersion == 7,
            "orientation keeps motion plan and pose increments");
        store.Commit();
    }

    private static void ReasonPriorityAndLifecycle()
    {
        MovementInputStore store = new(new WorldSession(103, 9));
        EntityHandle entity = store.Create(10, new Position(1, 0, 1), Box());
        store.Commit();
        ShapeConfig bigger = new ShapeConfig(
            ShapeKind.Box, default, new Position(4, 2, 4), 0, 0);
        Check(store.SetShape(entity, bigger) == WriteStatus.Queued, "shape write queued");
        Check(store.SetPosition(entity, new Position(2, 0, 1)) == WriteStatus.Queued, "shape then move");
        Check(store.PendingCount == 1 &&
            store.TryGetPending(entity, out PendingMaintenance pending) &&
            pending.Reason == MaintenanceReason.Shape &&
            pending.State.Position == new Position(2, 0, 1) &&
            pending.State.Shape == bigger && pending.State.ShapeVersion == 2 &&
            pending.State.PoseVersion == 2,
            "shape reason survives later position write");
        store.Commit();
        Check(store.SetOrientation(entity, QuarterTurnY()) == WriteStatus.Queued, "orientation first");
        Check(store.SetPosition(entity, new Position(3, 0, 1)) == WriteStatus.Queued, "orientation then move");
        Check(store.TryGetPending(entity, out pending) &&
            pending.Reason == MaintenanceReason.Orientation &&
            pending.State.Position == new Position(3, 0, 1) &&
            pending.State.Orientation == QuarterTurnY(),
            "orientation reason survives later position write");
        store.Commit();
        Check(store.InvalidateMotion(entity) == WriteStatus.Queued, "forced change first");
        Check(store.SetShape(entity, Box()) == WriteStatus.Queued, "forced change then shape");
        Check(store.TryGetPending(entity, out pending) &&
            pending.Reason == MaintenanceReason.ForcedChange &&
            pending.State.Shape == Box() && pending.State.ShapeVersion == 3,
            "forced invalidation outranks shape change");
        store.Commit();
        EntityHandle spawned = store.Create(11, new Position(4, 0, 4), Box());
        Check(store.SetPosition(spawned, new Position(5, 0, 4)) == WriteStatus.Queued, "created then move");
        Check(store.TryGetPending(spawned, out pending) &&
            pending.Reason == MaintenanceReason.Created && pending.Alive &&
            pending.State.Position == new Position(5, 0, 4),
            "created reason survives move and holds latest value");
        store.Commit();
        Check(store.Remove(spawned) == WriteStatus.Queued, "remove queued");
        Check(store.TryGetPending(spawned, out pending) && pending.Reason == MaintenanceReason.Removed &&
            !pending.Alive && pending.State.Position == new Position(5, 0, 4),
            "removed pending keeps dead flag and latest value");
        store.Commit();
        Check(store.PendingCount == 0, "commit clears removal pending");
        Check(!store.TryFindById(11, out _) && !store.TryGetPublished(spawned, out _) &&
            !store.TryGetLatest(spawned, out _), "removed identity is absent after commit");
    }

    private static void GenerationIsolation()
    {
        MovementInputStore store = new(new WorldSession(104, 2));
        EntityHandle first = store.Create(77, new Position(1, 0, 0), Box());
        store.Commit();
        Check(store.SetPosition(first, new Position(2, 0, 0)) == WriteStatus.Queued, "old generation move");
        store.Commit();
        Check(store.Remove(first) == WriteStatus.Queued, "old generation remove");
        EntityHandle second = store.Create(77, new Position(8, 0, 0), Box());
        Check(second != default && second != first && second.Slot == first.Slot &&
            second.Generation > first.Generation, "same slot new generation");
        Check(store.PendingCount == 2, "two generations are separate pending identities");
        Check(store.TryGetPending(first, out PendingMaintenance oldPending) &&
            oldPending.Reason == MaintenanceReason.Removed && !oldPending.Alive &&
            oldPending.State.Position == new Position(2, 0, 0), "old pending stays removed");
        Check(store.TryGetPending(second, out PendingMaintenance newPending) &&
            newPending.Reason == MaintenanceReason.Created && newPending.Alive &&
            newPending.State.Position == new Position(8, 0, 0), "new pending is created");
        Check(store.SetPosition(second, new Position(9, 0, 0)) == WriteStatus.Queued,
            "new generation write accepted");
        Check(store.PendingCount == 2 &&
            store.TryGetPending(second, out newPending) &&
            newPending.Reason == MaintenanceReason.Created &&
            newPending.State.Position == new Position(9, 0, 0) &&
            store.TryGetPending(first, out oldPending) &&
            oldPending.State.Position == new Position(2, 0, 0),
            "two generations do not merge or overwrite each other");
        Check(store.SetPosition(first, new Position(5, 0, 0)) == WriteStatus.InvalidHandle &&
            store.SetOrientation(first, Rotation.Identity) == WriteStatus.InvalidHandle &&
            store.SetShape(first, Box()) == WriteStatus.InvalidHandle &&
            store.SetMotion(first, new MotionPlan(default, 1, 1)) == WriteStatus.InvalidHandle &&
            store.InvalidateMotion(first) == WriteStatus.InvalidHandle &&
            store.Remove(first) == WriteStatus.InvalidHandle,
            "old generation writes rejected without merging");
        Check(store.PendingCount == 2 &&
            store.TryGetPending(first, out oldPending) &&
            oldPending.Reason == MaintenanceReason.Removed &&
            oldPending.State.Position == new Position(2, 0, 0),
            "rejected old generation writes leave pending untouched");
        Check(store.TryFindById(77, out EntityHandle found) && found == first,
            "lookup still sees committed old generation before commit");
        Check(store.TryGetPublished(first, out EntitySnapshot published) &&
            published.Position == new Position(2, 0, 0) &&
            !store.TryGetPublished(second, out _), "published view isolated before commit");
        Check(store.TryGetLatest(second, out EntitySnapshot latest) &&
            latest.Position == new Position(9, 0, 0) &&
            !store.TryGetLatest(first, out _), "working view exposes only live generation");
        store.Commit();
        Check(store.PendingCount == 0, "commit clears both generations");
        Check(store.TryFindById(77, out found) && found == second, "lookup switches to new generation");
        Check(!store.TryGetPublished(first, out _) && !store.TryGetLatest(first, out _) &&
            !store.TryGetPending(first, out _), "old generation fully gone after commit");
        Check(store.TryGetPublished(second, out published) &&
            published.Position == new Position(9, 0, 0), "new generation published value");
        Check(store.SetPosition(first, new Position(11, 0, 0)) == WriteStatus.InvalidHandle,
            "stale handle rejected after publication");
        Check(store.SetPosition(second, new Position(10, 0, 0)) == WriteStatus.Queued &&
            store.PendingCount == 1, "new generation remains writable");
        store.Commit();
        MovementInputStore foreignWorld = new(new WorldSession(205, 2));
        EntityHandle foreign = foreignWorld.Create(77, default, Box());
        foreignWorld.Commit();
        MovementInputStore foreignSession = new(new WorldSession(104, 3));
        EntityHandle otherSession = foreignSession.Create(77, default, Box());
        foreignSession.Commit();
        Check(store.SetPosition(foreign, new Position(1, 0, 0)) == WriteStatus.InvalidHandle &&
            store.SetPosition(otherSession, new Position(1, 0, 0)) == WriteStatus.InvalidHandle &&
            store.Remove(foreign) == WriteStatus.InvalidHandle &&
            store.SetPosition(default, default) == WriteStatus.InvalidHandle &&
            store.SetPosition(first with { Generation = first.Generation + 500 }, default) ==
            WriteStatus.InvalidHandle, "foreign, session, default and forged handles rejected");
    }

    private static void RoundTripCrossBoundaryAndAbort()
    {
        MovementInputStore store = new(new WorldSession(105, 4));
        ShapeConfig box = Box();
        EntityHandle entity = store.Create(20, new Position(1, 0, 0), box);
        store.Commit();
        Check(store.SetPosition(entity, new Position(2, 0, 0)) == WriteStatus.Queued &&
            store.SetPosition(entity, new Position(1, 0, 0)) == WriteStatus.Queued,
            "round trip accepted");
        Check(store.PendingCount == 1 &&
            store.TryGetPending(entity, out PendingMaintenance pending) &&
            pending.Reason == MaintenanceReason.Position &&
            pending.State.Position == new Position(1, 0, 0) &&
            pending.State.PoseVersion == 3, "round trip keeps one pending with final value");
        Check(store.TryGetPublished(entity, out EntitySnapshot published) &&
            published.Position == new Position(1, 0, 0) &&
            published.PoseVersion == 1, "round trip unpublished before commit");
        store.Commit();
        Check(store.PendingCount == 0 &&
            store.TryGetPublished(entity, out published) && published.PoseVersion == 3,
            "round trip publishes final value and clears batch");
        Check(store.SetPosition(entity, new Position(1, 0, 0)) == WriteStatus.Queued,
            "same-value write after boundary accepted");
        Check(store.PendingCount == 1 &&
            store.TryGetPending(entity, out pending) &&
            pending.Reason == MaintenanceReason.Position &&
            pending.State.Position == new Position(1, 0, 0) &&
            pending.State.PoseVersion == 4, "new boundary does not swallow write");
        store.Commit();
        Check(store.SetPosition(entity, new Position(5, 0, 0)) == WriteStatus.Queued,
            "next batch write accepted");
        store.Commit();
        Check(store.SetPosition(entity, new Position(9, 0, 0)) == WriteStatus.Queued &&
            store.SetShape(entity, new ShapeConfig(ShapeKind.Box, default, new Position(3, 3, 3), 0, 0)) ==
            WriteStatus.Queued &&
            store.SetMotion(entity, new MotionPlan(new Position(2, 0, 0), 200, 4)) == WriteStatus.Queued,
            "batch mutations staged before abort");
        Check(store.TryGetLatest(entity, out EntitySnapshot latest) &&
            latest.Position == new Position(9, 0, 0), "latest sees staged mutation");
        store.AbortPending();
        Check(store.PendingCount == 0 && !store.TryGetPending(entity, out _),
            "abort clears pending batch");
        Check(store.TryGetLatest(entity, out latest) &&
            latest.Position == new Position(5, 0, 0) &&
            latest.Shape == box && !latest.HasMotionPlan &&
            latest.PoseVersion == 5 && latest.ShapeVersion == 1,
            "abort restores working values");
        Check(store.TryGetPublished(entity, out published) &&
            published.Position == new Position(5, 0, 0), "abort preserves published values");
        Check(store.SetPosition(entity, new Position(6, 0, 0)) == WriteStatus.Queued,
            "write after abort accepted");
        store.Commit();
        Check(store.TryGetPublished(entity, out published) &&
            published.Position == new Position(6, 0, 0), "post-abort commit publishes");
        EntityHandle transient = store.Create(88, new Position(0, 0, 0), box);
        Check(transient != default &&
            store.TryGetPending(transient, out pending) &&
            pending.Reason == MaintenanceReason.Created &&
            !store.TryFindById(88, out _) && store.TryGetLatest(transient, out _),
            "staged create is pending but not published");
        store.AbortPending();
        Check(store.PendingCount == 0 && !store.TryGetLatest(transient, out _) &&
            !store.TryGetPublished(transient, out _) &&
            store.SetPosition(transient, default) == WriteStatus.InvalidHandle &&
            !store.TryFindById(88, out _), "aborted create handle stays dead");
        EntityHandle respawn = store.Create(88, new Position(1, 0, 1), box);
        Check(respawn != default && respawn != transient &&
            respawn.Generation > transient.Generation, "aborted generation never reissued");
        store.Commit();
        Check(store.TryFindById(88, out EntityHandle found) && found == respawn &&
            store.SetPosition(transient, default) == WriteStatus.InvalidHandle,
            "respawn succeeds while aborted handle remains invalid");
    }

    private static void ValidationAndCopyPending()
    {
        MovementInputStore store = new(new WorldSession(106, 6));
        ShapeConfig box = Box();
        EntityHandle first = store.Create(30, new Position(1, 0, 1), box);
        EntityHandle second = store.Create(31, new Position(2, 0, 2), box);
        store.Commit();
        Check(store.SetPosition(first, new Position(double.NaN, 0, 0)) == WriteStatus.InvalidInput &&
            store.SetPosition(first, new Position(0, double.PositiveInfinity, 0)) == WriteStatus.InvalidInput &&
            store.SetPosition(first, new Position(0, 0, double.NegativeInfinity)) == WriteStatus.InvalidInput,
            "non-finite positions rejected");
        Check(store.SetOrientation(first, default) == WriteStatus.InvalidInput &&
            store.SetOrientation(first, new Rotation(0, 0, 0, 2)) == WriteStatus.InvalidInput &&
            store.SetOrientation(first, new Rotation(double.NaN, 0, 0, 1)) == WriteStatus.InvalidInput,
            "invalid orientations rejected");
        Check(store.SetShape(first, new ShapeConfig((ShapeKind)99, default, new Position(1, 1, 1), 0, 0)) ==
            WriteStatus.InvalidInput &&
            store.SetShape(first, new ShapeConfig(ShapeKind.Box, default, new Position(0, 1, 1), 0, 0)) ==
            WriteStatus.InvalidInput &&
            store.SetShape(first, new ShapeConfig(ShapeKind.Sphere, default, default, 0, 0)) ==
            WriteStatus.InvalidInput &&
            store.SetShape(first, new ShapeConfig(ShapeKind.Capsule, default, default, 1, 0)) ==
            WriteStatus.InvalidInput &&
            store.SetShape(first, new ShapeConfig(ShapeKind.Box, new Position(double.NaN, 0, 0), new Position(1, 1, 1), 0, 0)) ==
            WriteStatus.InvalidInput, "invalid shapes rejected");
        Check(store.SetMotion(first, new MotionPlan(new Position(double.NaN, 0, 0), 10, 1)) ==
            WriteStatus.InvalidInput &&
            store.SetMotion(first, new MotionPlan(default, -1, 1)) == WriteStatus.InvalidInput &&
            store.SetMotion(first, new MotionPlan(default, 10, 1, (MotionTrust)9)) == WriteStatus.InvalidInput,
            "invalid motion plans rejected");
        Check(store.SetPosition(new EntityHandle(new WorldSession(106, 6), -1, 1), default) ==
            WriteStatus.InvalidHandle &&
            store.SetMotion(first with { Generation = first.Generation + 99 }, new MotionPlan(default, 10, 1)) ==
            WriteStatus.InvalidHandle &&
            store.Remove(default) == WriteStatus.InvalidHandle,
            "invalid handles rejected before input validation");
        Check(store.Create(32, new Position(double.NaN, 0, 0), box) == default &&
            store.Create(32, default, new ShapeConfig(ShapeKind.Sphere, default, default, 0, 0)) == default &&
            store.Create(32, default, box, -1) == default &&
            !store.TryFindById(32, out _), "invalid create leaves no identity");
        Check(store.PendingCount == 0 &&
            store.TryGetLatest(first, out EntitySnapshot unchanged) &&
            unchanged.Position == new Position(1, 0, 1) &&
            unchanged.PoseVersion == 1 && unchanged.ShapeVersion == 1 &&
            !unchanged.HasMotionPlan, "rejected writes do not mutate state or pending");
        Check(store.SetPosition(first, new Position(3, 0, 1)) == WriteStatus.Queued &&
            store.SetOrientation(first, QuarterTurnY()) == WriteStatus.Queued &&
            store.SetPosition(first, new Position(4, 0, 1)) == WriteStatus.Queued &&
            store.SetShape(second, new ShapeConfig(ShapeKind.Box, default, new Position(2, 2, 2), 0, 0)) ==
            WriteStatus.Queued, "ordered batch writes staged");
        Check(store.PendingCount == 2, "two distinct identities pending");
        PendingMaintenance[] tooSmall = new PendingMaintenance[1];
        Check(!store.TryCopyPending(tooSmall, out int required) && required == 2 &&
            tooSmall[0] == default, "insufficient destination untouched and required reported");
        PendingMaintenance[] exact = new PendingMaintenance[2];
        Check(store.TryCopyPending(exact, out required) && required == 2 &&
            exact[0].Entity == first && exact[1].Entity == second &&
            exact[0].Reason == MaintenanceReason.Orientation &&
            exact[1].Reason == MaintenanceReason.Shape &&
            exact[0] == store.GetPending(0) && exact[1] == store.GetPending(1),
            "copy exposes first-touch order and merged reason");
        bool threw = false;
        try
        {
            store.GetPending(2);
        }
        catch (ArgumentOutOfRangeException)
        {
            threw = true;
        }
        Check(threw, "pending index out of range rejected");
        store.Commit();
        Check(store.PendingCount == 0 &&
            store.TryGetPublished(first, out EntitySnapshot published) &&
            published.Position == new Position(4, 0, 1) &&
            published.Orientation == QuarterTurnY() && published.PoseVersion == 4 &&
            published.ShapeVersion == 1, "merged batch publishes final values");
    }
}
