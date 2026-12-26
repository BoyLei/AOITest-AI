using System;
using System.Collections.Generic;
using WorldSpatial.V1.Contracts;
using WorldSpatial.V1.TestHarness.Replay;

namespace WorldSpatial.V1.TestHarness.Replay.SelfTest;

/// <summary>A19 作者正反自测控制台；任一断言失败输出首个错误并非零退出。</summary>
internal static class Program
{
    private static int checks;

    public static int Main()
    {
        try
        {
            RunM01Fixed();
            RunGeneratedReplay();
            RunTeleportAndRespawn();
            RunGeometryAndFineClip();
            RunIdentityAndSeedDomain();
            RunBadInputs();
            RunDigestControls();
            RunFootprintDigestBindings();
            RunFrameLocalFootprintDigestBindings();
            ReplayScript generated = ReplayScenario.Generated(1, new WorldSession(11, 22));
            ReplayTruth generatedTruth = new ReplayTruth(generated);
            ReplayScript m01 = ReplayScenario.M01Fixed(new WorldSession(1, 1));
            Console.WriteLine("PASS " + checks + " checks; M01 digest=" + m01.Digest +
                "; generated(1) digest=" + generated.Digest + "; truth(1)@160=" + generatedTruth.FrameDigest(160));
            return 0;
        }
        catch (Exception exception)
        {
            Console.WriteLine("FAIL: " + exception.Message);
            Console.WriteLine(exception.StackTrace);
            return 1;
        }
    }

    private static void Ok(bool condition, string label)
    {
        checks++;
        if (!condition)
        {
            throw new InvalidOperationException("check " + checks + " failed: " + label);
        }

        Console.WriteLine("OK " + checks.ToString("D3") + " " + label);
    }

    private static void Equal(double expected, double actual, string label)
    {
        Ok(Math.Abs(expected - actual) <= 1e-9, label + " expected=" + expected.ToString("R") + " actual=" + actual.ToString("R"));
    }

    private static void Throws<TException>(Action action, string label)
        where TException : Exception
    {
        checks++;
        try
        {
            action();
        }
        catch (TException)
        {
            Console.WriteLine("OK " + checks.ToString("D3") + " " + label);
            return;
        }
        catch (Exception exception)
        {
            throw new InvalidOperationException(
                "check " + checks + " failed: " + label + " expected " + typeof(TException).Name + " got " + exception.GetType().Name,
                exception);
        }

        throw new InvalidOperationException("check " + checks + " failed: " + label + " expected " + typeof(TException).Name + " but no exception");
    }

    private static ShapeConfig BoxShape(double size)
    {
        return new ShapeConfig(ShapeKind.Box, default, new Position(size, 1, size), 0, 0);
    }

    private static ReplayScriptBuilder NewBuilder(WorldSession owner, out EntityHandle entity, out ObserverHandle observer)
    {
        ReplayScriptBuilder builder = new ReplayScriptBuilder(owner, 1000, 8, 20);
        entity = new EntityHandle(owner, 0, 1);
        observer = new ObserverHandle(owner, 0, 1);
        builder.AddEntity(entity, 5, new Position(1, 0, 1), BoxShape(1));
        builder.AddObserver(observer, new ViewSpec(new ViewRect(-2, -2, 4, 4), new ViewRect(-4, -4, 8, 8)));
        return builder;
    }

    private static Position TruthPositionOrZero(ReplayTruth truth, EntityHandle handle, long tick)
    {
        TruthFrame frame = truth.FrameAt(tick);
        return frame.TryGetEntity(handle, out TruthEntityFrame sample) ? sample.Position : default;
    }

    private static TruthObserverFrame FindObserverFrame(TruthFrame frame, ObserverHandle observer)
    {
        ReadOnlySpan<TruthObserverFrame> frames = frame.Observers;
        for (int index = 0; index < frames.Length; index++)
        {
            if (frames[index].Observer == observer)
            {
                return frames[index];
            }
        }

        throw new InvalidOperationException("observer frame not found");
    }

    private static bool ContainsChange(ReadOnlyMemory<ZoneChange> changes, EntityHandle entity, Zone oldZone, Zone newZone)
    {
        ReadOnlySpan<ZoneChange> span = changes.Span;
        for (int index = 0; index < span.Length; index++)
        {
            if (span[index].Entity == entity && span[index].Old == oldZone && span[index].New == newZone)
            {
                return true;
            }
        }

        return false;
    }

    private static ReplayCell[] CellsOf(TruthEntityFrame sample)
    {
        return sample.Cells.Span.ToArray();
    }

    private static ReplayTruth SingleFrameTruth(Position position, ShapeConfig shape, ViewSpec view, out ObserverHandle observer)
    {
        WorldSession owner = new WorldSession(9, 10);
        ReplayScriptBuilder builder = new ReplayScriptBuilder(owner, 1000, 8, 1);
        EntityHandle entity = new EntityHandle(owner, 0, 1);
        observer = new ObserverHandle(owner, 0, 1);
        builder.AddEntity(entity, 1, position, shape);
        builder.AddObserver(observer, view);
        ReplayScript script = builder.Build(0);
        return new ReplayTruth(script);
    }

    private static void RunM01Fixed()
    {
        WorldSession owner = new WorldSession(1, 1);
        ReplayScript script = ReplayScenario.M01Fixed(owner);
        ReplayTruth truth = new ReplayTruth(script);
        EntityHandle entity = new EntityHandle(owner, 0, 1);
        ObserverHandle observerA = new ObserverHandle(owner, 0, 1);
        ObserverHandle observerB = new ObserverHandle(owner, 1, 1);
        Ok(script.Owner == owner && script.Seed == ReplayScenario.M01Seed && script.TicksPerSecond == 1000 &&
            script.CellSize == 8.0 && script.FrameCount == 401, "M01 script header frozen");
        Ok(script.InitialEntities.Length == 1 && script.InitialEntities.Span[0].Handle == entity &&
            ReplayIdentity.IsValidEntityHandle(entity) && entity.Slot == 0, "M01 identity legal domain and slot 0");
        Ok(script.FrameKind(0) == ReplayFrameKind.First && script.FrameKind(1) == ReplayFrameKind.Normal &&
            script.FrameKind(400) == ReplayFrameKind.Normal, "M01 first and normal frame kinds");
        Equal(1.0, truth.PositionAt(0, entity).X, "M01 t0 x=1");
        Equal(1.5, truth.PositionAt(100, entity).X, "M01 t100 x=1.5");
        Equal(2.0, truth.PositionAt(200, entity).X, "M01 t200 x=2");
        Equal(2.25, truth.PositionAt(250, entity).X, "M01 t250 x=2.25");
        Equal(2.5, truth.PositionAt(300, entity).X, "M01 t300 x=2.5");
        Equal(2.25, truth.PositionAt(350, entity).X, "M01 t350 x=2.25");
        Equal(2.0, truth.PositionAt(400, entity).X, "M01 t400 x=2");
        double x200 = truth.PositionAt(200, entity).X;
        double x300 = truth.PositionAt(300, entity).X;
        Ok(Math.Abs(x200 - 1.0) > 0.5 && Math.Abs(x200 - 10.0) > 0.5 && Math.Abs(x200 - 20.0) > 0.5,
            "M01 t200 command start is current truth not birth or targets");
        Ok(Math.Abs(x300 - 1.0) > 0.5 && Math.Abs(x300 - 10.0) > 0.5 && Math.Abs(x300 - 20.0) > 0.5,
            "M01 t300 turn start is current truth not birth or targets");
        ReadOnlySpan<ReplayEvent> events = script.Events.Span;
        Ok(events.Length == 3 && script.EventsAt(0).Length == 1 && script.EventsAt(0)[0].Target.X == 10 &&
            script.EventsAt(200)[0].Target.X == 20 && script.EventsAt(300)[0].Target.X == 2 &&
            script.EventsAt(200)[0].Kind == ReplayEventKind.Motion, "M01 timestamped motion inputs");
        string? continuous = ContinuityOracle.FindFirstDiscontinuity(script, entity, tick => TruthPositionOrZero(truth, entity, tick));
        Ok(continuous == null, "M01 continuous trajectory passes audit");
        string? resetBirth = ContinuityOracle.FindFirstDiscontinuity(
            script,
            entity,
            tick => tick >= 200 ? new Position(1, 0, 0) : TruthPositionOrZero(truth, entity, tick));
        Ok(resetBirth != null && resetBirth.StartsWith("tick 200", StringComparison.Ordinal),
            "M01 negative control reset to birth point rejected");
        string? resetTarget = ContinuityOracle.FindFirstDiscontinuity(
            script,
            entity,
            tick => tick >= 200 ? new Position(10, 0, 0) : TruthPositionOrZero(truth, entity, tick));
        Ok(resetTarget != null && resetTarget.StartsWith("tick 200", StringComparison.Ordinal),
            "M01 negative control snap to old target rejected");
        bool alwaysVisible = true;
        bool alwaysHidden = true;
        int changesA = 0;
        int changesB = 0;
        for (int tick = 0; tick < script.FrameCount; tick++)
        {
            TruthFrame frame = truth.FrameAt(tick);
            if (frame.ZoneOf(observerA, entity) != Zone.Visible)
            {
                alwaysVisible = false;
            }

            if (frame.ZoneOf(observerB, entity) != Zone.Hidden)
            {
                alwaysHidden = false;
            }

            changesA += frame.ChangesOf(observerA).Length;
            changesB += frame.ChangesOf(observerB).Length;
        }

        Ok(alwaysVisible && alwaysHidden, "M01 multi-observer coarse zones");
        Ok(changesA == 1 && changesB == 1, "M01 exactly one net event per observer");
        ReadOnlyMemory<ZoneChange> firstA = truth.FrameAt(0).ChangesOf(observerA);
        Ok(firstA.Length == 1 && firstA.Span[0].Entity == entity && firstA.Span[0].Old == Zone.NotFound &&
            firstA.Span[0].New == Zone.Visible, "M01 first-frame net change NotFound to Visible");
        CheckTruthInvariants(script, truth, "M01");
        ReplayScript rebuilt = ReplayScenario.M01Fixed(owner);
        Ok(rebuilt.Digest == script.Digest && new ReplayTruth(rebuilt).FrameDigest(200) == truth.FrameDigest(200),
            "M01 same fixed fixture rebuild keeps digest");
        Ok(truth.FrameDigest(0) != truth.FrameDigest(200), "M01 truth frame digest captures trajectory change");
    }

    private static void RunGeneratedReplay()
    {
        WorldSession owner = new WorldSession(11, 22);
        long[] seeds = { 0, 1, 4294967296L, 4294967297L, long.MaxValue };
        for (int index = 0; index < seeds.Length; index++)
        {
            long seed = seeds[index];
            ReplayScript generatedScript = ReplayScenario.Generated(seed, owner);
            ReplayScript again = ReplayScenario.Generated(seed, owner);
            Ok(generatedScript.Seed == seed && generatedScript.Owner == owner && generatedScript.Digest.Length == 64 &&
                generatedScript.Digest == again.Digest && generatedScript.Events.Length == again.Events.Length,
                "full seed " + seed + " replay stream identical");
        }

        ReplayScript seedOne = ReplayScenario.Generated(1, owner);
        ReplayScript seedHigh = ReplayScenario.Generated(4294967297L, owner);
        Ok(seedOne.Digest != seedHigh.Digest && seedOne.InitialEntities.Span[0].Position != seedHigh.InitialEntities.Span[0].Position,
            "full 64-bit seed not truncated to 32 bits");
        Ok(new ReplayTruth(seedOne).FrameDigest(0) != new ReplayTruth(seedHigh).FrameDigest(0),
            "full seed changes independent truth");
        Throws<ArgumentOutOfRangeException>(() => ReplayScenario.Generated(-1, owner), "negative seed -1 rejected");
        Throws<ArgumentOutOfRangeException>(() => ReplayScenario.Generated(long.MinValue, owner), "negative seed long.MinValue rejected");
        ReplayScript rebuilt = ReplayScenario.Generated(1, owner);
        bool sameFrameDigests = true;
        for (int tick = 0; tick < seedOne.FrameCount; tick++)
        {
            if (seedOne.FrameDigest(tick) != rebuilt.FrameDigest(tick))
            {
                sameFrameDigests = false;
            }
        }

        Ok(sameFrameDigests, "same seed every per-frame input digest identical");
        ReplayScript script = seedOne;
        ReplayTruth truth = new ReplayTruth(script);
        Ok(script.FrameCount == ReplayScenario.GeneratedFrameCount && script.TicksPerSecond == 1000 && script.CellSize == 8,
            "generated header constants");
        int firstCount = 0;
        int normalCount = 0;
        int renewalCount = 0;
        int expiryCount = 0;
        for (int tick = 0; tick < script.FrameCount; tick++)
        {
            switch (script.FrameKind(tick))
            {
                case ReplayFrameKind.First:
                    firstCount++;
                    break;
                case ReplayFrameKind.Normal:
                    normalCount++;
                    break;
                case ReplayFrameKind.ConcentratedRenewal:
                    renewalCount++;
                    break;
                case ReplayFrameKind.SameTickExpiry:
                    expiryCount++;
                    break;
                default:
                    throw new InvalidOperationException("unknown frame kind");
            }
        }

        Ok(firstCount == 1 && renewalCount == 1 && expiryCount == 1 && normalCount == 237 &&
            script.FrameKind(ReplayScenario.GeneratedRenewalTick) == ReplayFrameKind.ConcentratedRenewal &&
            script.FrameKind(ReplayScenario.GeneratedExpiryTick) == ReplayFrameKind.SameTickExpiry,
            "generated first normal concentrated-renewal expiry frame split");
        ReadOnlySpan<ReplayEvent> renewalEvents = script.EventsAt(ReplayScenario.GeneratedRenewalTick);
        int renewalMotions = 0;
        for (int index = 0; index < renewalEvents.Length; index++)
        {
            if (renewalEvents[index].Kind == ReplayEventKind.Motion)
            {
                renewalMotions++;
            }
        }

        Ok(renewalMotions >= 2, "concentrated renewal has multiple real motion commands");
        int expiringEntities = 0;
        for (int index = 0; index < 4; index++)
        {
            EntityHandle handle = new EntityHandle(owner, index, 1);
            ReplayEvent? lastMotion = null;
            ReadOnlySpan<ReplayEvent> allEvents = script.Events.Span;
            for (int eventIndex = 0; eventIndex < allEvents.Length; eventIndex++)
            {
                ReplayEvent value = allEvents[eventIndex];
                if (value.Kind == ReplayEventKind.Motion && value.Entity == handle)
                {
                    lastMotion = value;
                }
            }

            if (lastMotion.HasValue && lastMotion.Value.ValidUntilTick == ReplayScenario.GeneratedExpiryTick)
            {
                expiringEntities++;
            }
        }

        Ok(expiringEntities >= 2 && script.EventsAt(ReplayScenario.GeneratedExpiryTick).Length == 0,
            "same-tick expiry has at least two real due plans and no renewal");
        bool frozenAfterExpiry = true;
        for (int tick = 161; tick < 185; tick++)
        {
            for (int index = 0; index < 4; index++)
            {
                EntityHandle handle = new EntityHandle(owner, index, 1);
                if (truth.PositionAt(tick, handle) != truth.PositionAt(160, handle))
                {
                    frozenAfterExpiry = false;
                }
            }
        }

        Ok(frozenAfterExpiry, "real same-tick expiry freezes positions without teleport");
        EntityHandle oldFourth = new EntityHandle(owner, 4, 1);
        EntityHandle newFourth = new EntityHandle(owner, 4, 2);
        long deathTick = -1;
        long spawnTick = -1;
        long observerUpdateTick = -1;
        ReadOnlySpan<ReplayEvent> scriptEvents = script.Events.Span;
        for (int index = 0; index < scriptEvents.Length; index++)
        {
            ReplayEvent value = scriptEvents[index];
            if (value.Kind == ReplayEventKind.Death && value.Entity == oldFourth)
            {
                deathTick = value.Tick;
            }

            if (value.Kind == ReplayEventKind.Spawn && value.Entity == newFourth)
            {
                spawnTick = value.Tick;
            }

            if (value.Kind == ReplayEventKind.ObserverUpdate)
            {
                observerUpdateTick = value.Tick;
            }
        }

        Ok(deathTick > 0 && spawnTick > deathTick && spawnTick < script.FrameCount,
            "generated death then same-slot respawn timestamps");
        Ok(!ReplayIdentity.IsSameLifetime(oldFourth, newFourth) && oldFourth.Slot == newFourth.Slot &&
            oldFourth.Generation != newFourth.Generation, "respawn new generation not treated as same lifetime");
        ObserverHandle observerFirst = new ObserverHandle(owner, 0, 1);
        ObserverHandle observerSecond = new ObserverHandle(owner, 1, 1);
        bool oldDeadZones = true;
        for (long tick = deathTick; tick < script.FrameCount; tick++)
        {
            if (truth.ZoneAt(tick, observerFirst, oldFourth) != Zone.NotFound ||
                truth.ZoneAt(tick, observerSecond, oldFourth) != Zone.NotFound)
            {
                oldDeadZones = false;
            }
        }

        Ok(oldDeadZones, "old generation stays NotFound after death for both observers");
        bool newAbsent = true;
        for (long tick = 0; tick < spawnTick; tick++)
        {
            if (truth.FrameAt(tick).TryGetEntity(newFourth, out _))
            {
                newAbsent = false;
            }
        }

        Ok(newAbsent, "respawn handle absent before spawn tick");
        Ok(truth.FrameAt(spawnTick).TryGetEntity(newFourth, out TruthEntityFrame spawnedSample) && spawnedSample.Alive,
            "respawn handle alive at spawn tick");
        TruthObserverFrame secondBefore = FindObserverFrame(truth.FrameAt(observerUpdateTick - 1), observerSecond);
        TruthObserverFrame secondAfter = FindObserverFrame(truth.FrameAt(observerUpdateTick), observerSecond);
        TruthObserverFrame firstBefore = FindObserverFrame(truth.FrameAt(observerUpdateTick - 1), observerFirst);
        TruthObserverFrame firstAfter = FindObserverFrame(truth.FrameAt(observerUpdateTick), observerFirst);
        Ok(observerUpdateTick > 0 && secondBefore.View != secondAfter.View && firstBefore.View == firstAfter.View,
            "observer update changes only its own view");
        CheckTruthInvariants(script, truth, "generated(1)");
        List<EntityHandle> handles = new List<EntityHandle>();
        ReadOnlySpan<ReplayEntitySeed> initialEntities = script.InitialEntities.Span;
        for (int index = 0; index < initialEntities.Length; index++)
        {
            handles.Add(initialEntities[index].Handle);
        }

        for (int index = 0; index < scriptEvents.Length; index++)
        {
            if (scriptEvents[index].Kind == ReplayEventKind.Spawn)
            {
                handles.Add(scriptEvents[index].Entity);
            }
        }

        for (int index = 0; index < handles.Count; index++)
        {
            EntityHandle handle = handles[index];
            string? violation = ContinuityOracle.FindFirstDiscontinuity(script, handle, tick => TruthPositionOrZero(truth, handle, tick));
            Ok(violation == null, "generated continuous lifetime slot " + handle.Slot + " gen " + handle.Generation);
        }

        EntityHandle secondEntity = new EntityHandle(owner, 1, 1);
        string? jump = ContinuityOracle.FindFirstDiscontinuity(
            script,
            secondEntity,
            tick => tick >= 50 ? new Position(100, 0, 100) : TruthPositionOrZero(truth, secondEntity, tick));
        Ok(jump != null && jump.StartsWith("tick 50", StringComparison.Ordinal), "generated mutation jump rejected at tick 50");
        ReplayScript defaultOwner = ReplayScenario.Generated(1);
        Ok(defaultOwner.Owner == new WorldSession(1, 1), "default owner overload uses validated session");
    }

    private static void RunTeleportAndRespawn()
    {
        WorldSession owner = new WorldSession(1, 1);
        ReplayScript teleport = ReplayScenario.TeleportFixed(owner);
        ReplayTruth teleportTruth = new ReplayTruth(teleport);
        EntityHandle entity = new EntityHandle(owner, 0, 1);
        ObserverHandle observer = new ObserverHandle(owner, 0, 1);
        Equal(1.495, teleportTruth.PositionAt(99, entity).X, "teleport t99 continuous position before explicit jump");
        Equal(20.0, teleportTruth.PositionAt(100, entity).X, "teleport explicit jump at t100");
        Equal(20.0, teleportTruth.PositionAt(149, entity).X, "teleport holds new position until next motion");
        Equal(20.0, teleportTruth.PositionAt(150, entity).X, "teleport next motion starts from teleported position");
        Equal(20.1, teleportTruth.PositionAt(160, entity).X, "teleport continues after new motion");
        Equal(21.0, teleportTruth.PositionAt(250, entity).X, "teleport constant speed position");
        Equal(21.5, teleportTruth.PositionAt(300, entity).X, "teleport continued motion position");
        Ok(ContinuityOracle.IsExplicitJump(teleport, entity, 100) && !ContinuityOracle.IsExplicitJump(teleport, entity, 150),
            "only marked teleport tick is explicit jump");
        Ok(ContinuityOracle.FindFirstDiscontinuity(teleport, entity, tick => TruthPositionOrZero(teleportTruth, entity, tick)) == null,
            "teleport fixture continuous outside explicit tick");
        string? reset = ContinuityOracle.FindFirstDiscontinuity(
            teleport,
            entity,
            tick => tick >= 150 ? new Position(0, 0, 0) : TruthPositionOrZero(teleportTruth, entity, tick));
        Ok(reset != null && reset.StartsWith("tick 150", StringComparison.Ordinal),
            "unmarked origin reset rejected even in teleport fixture");
        Ok(teleportTruth.ZoneAt(99, observer, entity) == Zone.Visible &&
            teleportTruth.ZoneAt(100, observer, entity) == Zone.Hidden, "coarse zone reacts to explicit teleport");
        CheckTruthInvariants(teleport, teleportTruth, "teleport");

        ReplayScript respawn = ReplayScenario.RespawnFixed(owner);
        ReplayTruth respawnTruth = new ReplayTruth(respawn);
        EntityHandle oldHandle = new EntityHandle(owner, 0, 1);
        EntityHandle newHandle = new EntityHandle(owner, 0, 2);
        ObserverHandle observerA = new ObserverHandle(owner, 0, 1);
        ObserverHandle observerB = new ObserverHandle(owner, 1, 1);
        Equal(1.495, respawnTruth.PositionAt(99, oldHandle).X, "respawn t99 old gen position");
        Ok(respawnTruth.FrameAt(100).TryGetEntity(oldHandle, out TruthEntityFrame deadSample) && !deadSample.Alive,
            "death marks old handle not alive");
        Ok(respawnTruth.ZoneAt(99, observerA, oldHandle) == Zone.Visible &&
            respawnTruth.ZoneAt(99, observerB, oldHandle) == Zone.Hidden, "pre-death observers independent");
        Ok(respawnTruth.ZoneAt(100, observerA, oldHandle) == Zone.NotFound &&
            respawnTruth.ZoneAt(100, observerB, oldHandle) == Zone.NotFound, "death yields NotFound for both observers");
        Ok(ContainsChange(respawnTruth.FrameAt(100).ChangesOf(observerA), oldHandle, Zone.Visible, Zone.NotFound) &&
            ContainsChange(respawnTruth.FrameAt(100).ChangesOf(observerB), oldHandle, Zone.Hidden, Zone.NotFound),
            "death net changes delivered per observer");
        Ok(!respawnTruth.FrameAt(119).TryGetEntity(newHandle, out _), "respawn handle absent before spawn");
        Ok(respawnTruth.FrameAt(120).TryGetEntity(newHandle, out TruthEntityFrame newSample) && newSample.Alive,
            "respawn handle alive at spawn tick");
        Ok(respawnTruth.ZoneAt(120, observerA, newHandle) == Zone.Hidden &&
            respawnTruth.ZoneAt(120, observerB, newHandle) == Zone.Visible, "respawn zones computed from actual position");
        Ok(ContainsChange(respawnTruth.FrameAt(120).ChangesOf(observerA), newHandle, Zone.NotFound, Zone.Hidden) &&
            ContainsChange(respawnTruth.FrameAt(120).ChangesOf(observerB), newHandle, Zone.NotFound, Zone.Visible),
            "respawn net changes delivered per observer");
        Ok(respawnTruth.ZoneAt(119, observerA, oldHandle) == Zone.NotFound &&
            respawnTruth.ZoneAt(120, observerA, oldHandle) == Zone.NotFound &&
            !ReplayIdentity.IsSameLifetime(oldHandle, newHandle), "old handle stays NotFound after same-slot respawn");
        Equal(20.0, respawnTruth.PositionAt(120, newHandle).X, "respawn starts at explicit position");
        Equal(20.5, respawnTruth.PositionAt(260, newHandle).X, "respawn continuous motion from spawn position");
        CheckTruthInvariants(respawn, respawnTruth, "respawn");
        string? oldViolation = ContinuityOracle.FindFirstDiscontinuity(respawn, oldHandle, tick => TruthPositionOrZero(respawnTruth, oldHandle, tick));
        string? newViolation = ContinuityOracle.FindFirstDiscontinuity(respawn, newHandle, tick => TruthPositionOrZero(respawnTruth, newHandle, tick));
        Ok(oldViolation == null && newViolation == null, "respawn old and new lifetimes continuous within alive intervals");
    }

    private static void RunGeometryAndFineClip()
    {
        ViewRect full = new ViewRect(-100, -100, 100, 100);
        ViewSpec fullView = new ViewSpec(full, full);
        ShapeConfig sphereFive = new ShapeConfig(ShapeKind.Sphere, default, default, 5, 0);
        ReplayTruth sphereTruth = SingleFrameTruth(new Position(12, 0, 12), sphereFive, fullView, out _);
        TruthEntityFrame sphereSample = sphereTruth.FrameAt(0).Entities[0];
        ReplayCell[] sphereCells = CellsOf(sphereSample);
        HashSet<ReplayCell> sphereSet = new HashSet<ReplayCell>(sphereCells);
        HashSet<ReplayCell> expectedSphere = new HashSet<ReplayCell>
        {
            new ReplayCell(0, 1),
            new ReplayCell(1, 0),
            new ReplayCell(1, 1),
            new ReplayCell(1, 2),
            new ReplayCell(2, 1)
        };
        Ok(sphereCells.Length == 5 && sphereSet.SetEquals(expectedSphere), "sphere exact five occupied cells");
        Ok(!sphereSet.Contains(new ReplayCell(0, 0)) && !sphereSet.Contains(new ReplayCell(0, 2)) &&
            !sphereSet.Contains(new ReplayCell(2, 0)) && !sphereSet.Contains(new ReplayCell(2, 2)),
            "sphere corner cells excluded not enclosing rectangle");
        ShapeConfig largeBox = new ShapeConfig(ShapeKind.Box, default, new Position(16, 1, 16), 0, 0);
        ReplayTruth boxTruth = SingleFrameTruth(new Position(12, 0, 12), largeBox, fullView, out _);
        ReplayCell[] boxCells = CellsOf(boxTruth.FrameAt(0).Entities[0]);
        HashSet<ReplayCell> expectedBox = new HashSet<ReplayCell>();
        for (int x = 0; x <= 2; x++)
        {
            for (int z = 0; z <= 2; z++)
            {
                expectedBox.Add(new ReplayCell(x, z));
            }
        }

        Ok(boxCells.Length == 9 && new HashSet<ReplayCell>(boxCells).SetEquals(expectedBox), "box spans exact nine cells");
        ShapeConfig unitBox = BoxShape(1);
        ReplayTruth boundaryTruth = SingleFrameTruth(new Position(8, 0, 8), unitBox, fullView, out _);
        ReplayCell[] boundaryCells = CellsOf(boundaryTruth.FrameAt(0).Entities[0]);
        Ok(boundaryCells.Length == 4 && new HashSet<ReplayCell>(boundaryCells).SetEquals(new[]
        {
            new ReplayCell(0, 0), new ReplayCell(0, 1), new ReplayCell(1, 0), new ReplayCell(1, 1)
        }), "positive grid boundary includes positive-side cell");
        ReplayTruth negativeTruth = SingleFrameTruth(new Position(-16, 0, -16), unitBox, fullView, out _);
        ReplayCell[] negativeCells = CellsOf(negativeTruth.FrameAt(0).Entities[0]);
        HashSet<ReplayCell> negativeSet = new HashSet<ReplayCell>(negativeCells);
        Ok(negativeCells.Length == 4 && negativeSet.Contains(new ReplayCell(-3, -3)) &&
            negativeSet.Contains(new ReplayCell(-2, -2)) && !negativeSet.Contains(new ReplayCell(-1, -1)),
            "negative coordinates floor to negative cells");
        ShapeConfig offsetBox = new ShapeConfig(ShapeKind.Box, new Position(2, 0, 2), new Position(1, 1, 1), 0, 0);
        ReplayTruth offsetTruth = SingleFrameTruth(new Position(7, 0, 7), offsetBox, fullView, out _);
        ReplayCell[] offsetCells = CellsOf(offsetTruth.FrameAt(0).Entities[0]);
        Ok(offsetCells.Length == 1 && offsetCells[0] == new ReplayCell(1, 1), "local center offset changes occupied cell");

        ViewRect visible = new ViewRect(0, 0, 7.5, 7.5);
        ViewSpec visibleView = new ViewSpec(visible, new ViewRect(-8, -8, 15.5, 15.5));
        ShapeConfig radiusThree = new ShapeConfig(ShapeKind.Sphere, default, default, 3, 0);
        ReplayTruth fineTruth = SingleFrameTruth(new Position(10.7, 0, 5), radiusThree, visibleView, out ObserverHandle fineObserver);
        EntityHandle fineEntity = fineTruth.FrameAt(0).Entities[0].Handle;
        bool coarseVisible = fineTruth.ZoneAt(0, fineObserver, fineEntity) == Zone.Visible;
        bool fineOutside = FineClipOracle.IntersectsVisible(new Position(10.7, 0, 5), radiusThree, visible);
        Ok(coarseVisible && !fineOutside, "fine oracle outside while coarse zone stays Visible");
        ShapeConfig radiusOneAndHalf = new ShapeConfig(ShapeKind.Sphere, default, default, 1.5, 0);
        Ok(FineClipOracle.IntersectsVisible(new Position(7, 0, 5), radiusOneAndHalf, visible), "fine sphere inside visible rect");
        ShapeConfig boxTwo = BoxShape(2);
        Ok(!FineClipOracle.IntersectsVisible(new Position(10, 0, 5), boxTwo, visible) &&
            FineClipOracle.IntersectsVisible(new Position(6.6, 0, 5), boxTwo, visible), "fine box analytic overlap");
        ViewRect negativeVisible = new ViewRect(-8, -8, 0, 0);
        ShapeConfig radiusOne = new ShapeConfig(ShapeKind.Sphere, default, default, 1, 0);
        Ok(FineClipOracle.IntersectsVisible(new Position(0.5, 0, 0.5), radiusOne, negativeVisible) &&
            !FineClipOracle.IntersectsVisible(new Position(2, 0, 2), radiusOne, negativeVisible),
            "fine sphere negative closed rect corner distance");
        Ok(!FineClipOracle.IntersectsVisible(new Position(12, 0, 12), sphereFive, new ViewRect(0, 0, 8, 8)),
            "fine oracle excludes sphere from corner cell rect");
    }

    private static void RunIdentityAndSeedDomain()
    {
        WorldSession owner = new WorldSession(1, 1);
        Ok(ReplayIdentity.IsValidOwner(owner) && ReplayIdentity.IsValidOwner(new WorldSession(long.MaxValue, long.MaxValue)),
            "owner valid positive boundaries");
        Ok(!ReplayIdentity.IsValidOwner(default) && !ReplayIdentity.IsValidOwner(new WorldSession(0, 1)) &&
            !ReplayIdentity.IsValidOwner(new WorldSession(1, 0)) && !ReplayIdentity.IsValidOwner(new WorldSession(-1, 1)) &&
            !ReplayIdentity.IsValidOwner(new WorldSession(1, -1)), "owner rejects zero negative default");
        EntityHandle entity = new EntityHandle(owner, 0, 1);
        Ok(ReplayIdentity.IsValidEntityHandle(entity) && ReplayIdentity.IsValidEntityHandle(new EntityHandle(owner, int.MaxValue, long.MaxValue)),
            "entity handle valid slot zero and max");
        Ok(!ReplayIdentity.IsValidEntityHandle(new EntityHandle(owner, -1, 1)) &&
            !ReplayIdentity.IsValidEntityHandle(new EntityHandle(owner, 0, 0)) &&
            !ReplayIdentity.IsValidEntityHandle(new EntityHandle(owner, 0, -1)) &&
            !ReplayIdentity.IsValidEntityHandle(new EntityHandle(new WorldSession(0, 1), 0, 1)) &&
            !ReplayIdentity.IsValidEntityHandle(default), "entity handle rejects negative slot, nonpositive generation and bad owner");
        Ok(ReplayIdentity.BelongsTo(owner, entity) && !ReplayIdentity.BelongsTo(new WorldSession(2, 2), entity),
            "entity handle checked against world session owner");
        ObserverHandle observer = new ObserverHandle(owner, 0, 1);
        Ok(ReplayIdentity.IsValidObserverHandle(observer) && !ReplayIdentity.IsValidObserverHandle(new ObserverHandle(owner, -1, 1)) &&
            !ReplayIdentity.IsValidObserverHandle(new ObserverHandle(owner, 0, 0)) &&
            !ReplayIdentity.IsValidObserverHandle(default) && ReplayIdentity.BelongsTo(owner, observer),
            "observer handle legal domain and owner check");
        Ok(ReplayIdentity.IsSameLifetime(entity, new EntityHandle(owner, 0, 1)) &&
            !ReplayIdentity.IsSameLifetime(entity, new EntityHandle(owner, 0, 2)) &&
            !ReplayIdentity.IsSameLifetime(entity, new EntityHandle(owner, 1, 1)) &&
            !ReplayIdentity.IsSameLifetime(entity, new EntityHandle(new WorldSession(1, 2), 0, 1)),
            "same lifetime requires complete identity equality");
        Ok(ReplayIdentity.IsSameLifetime(observer, new ObserverHandle(owner, 0, 1)) &&
            !ReplayIdentity.IsSameLifetime(observer, new ObserverHandle(owner, 0, 2)), "observer same lifetime equality");
    }

    private static void RunBadInputs()
    {
        WorldSession owner = new WorldSession(7, 8);
        Throws<ArgumentOutOfRangeException>(() => new ReplayScriptBuilder(new WorldSession(0, 1), 1000, 8, 10),
            "builder rejects zero world id");
        Throws<ArgumentOutOfRangeException>(() => new ReplayScriptBuilder(new WorldSession(1, 0), 1000, 8, 10),
            "builder rejects zero session id");
        Throws<ArgumentOutOfRangeException>(() => new ReplayScriptBuilder(owner, 0, 8, 10), "builder rejects zero ticks per second");
        Throws<ArgumentOutOfRangeException>(() => new ReplayScriptBuilder(owner, 1000, 0, 10), "builder rejects zero cell size");
        Throws<ArgumentOutOfRangeException>(() => new ReplayScriptBuilder(owner, 1000, double.NaN, 10), "builder rejects NaN cell size");
        Throws<ArgumentOutOfRangeException>(() => new ReplayScriptBuilder(owner, 1000, 8, 0), "builder rejects zero frame count");
        Throws<ArgumentOutOfRangeException>(() => ReplayScenario.M01Fixed(new WorldSession(0, 1)), "fixed scenario rejects invalid owner");

        Throws<ArgumentOutOfRangeException>(() =>
        {
            ReplayScriptBuilder builder = NewBuilder(owner, out _, out _);
            builder.AddEntity(new EntityHandle(owner, -1, 1), 6, new Position(0, 0, 0), BoxShape(1));
        }, "add entity rejects negative slot");
        Throws<ArgumentOutOfRangeException>(() =>
        {
            ReplayScriptBuilder builder = NewBuilder(owner, out _, out _);
            builder.AddEntity(new EntityHandle(owner, 1, 0), 6, new Position(0, 0, 0), BoxShape(1));
        }, "add entity rejects zero generation");
        Throws<ArgumentOutOfRangeException>(() =>
        {
            ReplayScriptBuilder builder = NewBuilder(owner, out _, out _);
            builder.AddEntity(new EntityHandle(new WorldSession(99, 99), 1, 1), 6, new Position(0, 0, 0), BoxShape(1));
        }, "add entity rejects foreign owner");
        Throws<ArgumentOutOfRangeException>(() =>
        {
            ReplayScriptBuilder builder = NewBuilder(owner, out _, out _);
            builder.AddEntity(new EntityHandle(owner, 1, 1), 0, new Position(0, 0, 0), BoxShape(1));
        }, "add entity rejects zero business id");
        Throws<ArgumentOutOfRangeException>(() =>
        {
            ReplayScriptBuilder builder = NewBuilder(owner, out _, out _);
            builder.AddEntity(new EntityHandle(owner, 1, 1), 6, new Position(double.NaN, 0, 0), BoxShape(1));
        }, "add entity rejects NaN position");
        Throws<ArgumentOutOfRangeException>(() =>
        {
            ReplayScriptBuilder builder = NewBuilder(owner, out _, out _);
            builder.AddEntity(new EntityHandle(owner, 1, 1), 6, new Position(0, 0, 0),
                new ShapeConfig(ShapeKind.Box, default, new Position(0, 1, 1), 0, 0));
        }, "add entity rejects zero box size");
        Throws<ArgumentOutOfRangeException>(() =>
        {
            ReplayScriptBuilder builder = NewBuilder(owner, out _, out _);
            builder.AddEntity(new EntityHandle(owner, 1, 1), 6, new Position(0, 0, 0),
                new ShapeConfig(ShapeKind.Sphere, default, default, 0, 0));
        }, "add entity rejects zero sphere radius");
        Throws<ArgumentOutOfRangeException>(() =>
        {
            ReplayScriptBuilder builder = NewBuilder(owner, out _, out _);
            builder.AddEntity(new EntityHandle(owner, 1, 1), 6, new Position(0, 0, 0),
                new ShapeConfig(ShapeKind.Capsule, default, default, 1, 1));
        }, "add entity rejects capsule shorter than two radii");
        Throws<ArgumentOutOfRangeException>(() =>
        {
            ReplayScriptBuilder builder = NewBuilder(owner, out _, out _);
            builder.AddEntity(new EntityHandle(owner, 1, 1), 6, new Position(0, 0, 0),
                new ShapeConfig((ShapeKind)99, default, new Position(1, 1, 1), 0, 0));
        }, "add entity rejects unknown shape kind");
        Throws<ArgumentException>(() =>
        {
            ReplayScriptBuilder builder = NewBuilder(owner, out EntityHandle entity, out _);
            builder.AddEntity(entity, 6, new Position(0, 0, 0), BoxShape(1));
        }, "add entity rejects duplicate handle");
        Throws<ArgumentException>(() =>
        {
            ReplayScriptBuilder builder = NewBuilder(owner, out _, out _);
            builder.AddEntity(new EntityHandle(owner, 1, 1), 5, new Position(0, 0, 0), BoxShape(1));
        }, "add entity rejects duplicate business id");
        Throws<ArgumentOutOfRangeException>(() =>
        {
            ReplayScriptBuilder builder = NewBuilder(owner, out _, out _);
            builder.AddObserver(new ObserverHandle(owner, -1, 1), new ViewSpec(new ViewRect(-1, -1, 1, 1), new ViewRect(-2, -2, 2, 2)));
        }, "add observer rejects negative slot");
        Throws<ArgumentOutOfRangeException>(() =>
        {
            ReplayScriptBuilder builder = NewBuilder(owner, out _, out _);
            builder.AddObserver(new ObserverHandle(owner, 1, 1), new ViewSpec(new ViewRect(0, 0, 10, 10), new ViewRect(0, 0, 5, 5)));
        }, "add observer rejects preload not containing visible");
        Throws<ArgumentOutOfRangeException>(() =>
        {
            ReplayScriptBuilder builder = NewBuilder(owner, out _, out _);
            builder.AddObserver(new ObserverHandle(owner, 1, 1), new ViewSpec(new ViewRect(0, 0, double.NaN, 5), new ViewRect(-1, -1, 5, 5)));
        }, "add observer rejects NaN rect");
        Throws<ArgumentOutOfRangeException>(() =>
        {
            ReplayScriptBuilder builder = NewBuilder(owner, out _, out _);
            builder.AddObserver(new ObserverHandle(owner, 1, 1), new ViewSpec(new ViewRect(5, 0, 1, 5), new ViewRect(-1, -1, 6, 6)));
        }, "add observer rejects reversed rect");
        Throws<ArgumentException>(() =>
        {
            ReplayScriptBuilder builder = NewBuilder(owner, out _, out ObserverHandle observer);
            builder.AddObserver(observer, new ViewSpec(new ViewRect(-1, -1, 1, 1), new ViewRect(-2, -2, 2, 2)));
        }, "add observer rejects duplicate handle");

        Throws<ArgumentOutOfRangeException>(() =>
        {
            ReplayScriptBuilder builder = NewBuilder(owner, out EntityHandle entity, out _);
            builder.AddMotion(-1, entity, new Position(2, 0, 0), 1, 10);
        }, "add motion rejects negative tick");
        Throws<ArgumentOutOfRangeException>(() =>
        {
            ReplayScriptBuilder builder = NewBuilder(owner, out EntityHandle entity, out _);
            builder.AddMotion(20, entity, new Position(2, 0, 0), 1, 30);
        }, "add motion rejects tick outside frame range");
        Throws<ArgumentOutOfRangeException>(() =>
        {
            ReplayScriptBuilder builder = NewBuilder(owner, out EntityHandle entity, out _);
            builder.AddMotion(1, entity, new Position(double.PositiveInfinity, 0, 0), 1, 10);
        }, "add motion rejects infinite target");
        Throws<ArgumentOutOfRangeException>(() =>
        {
            ReplayScriptBuilder builder = NewBuilder(owner, out EntityHandle entity, out _);
            builder.AddMotion(1, entity, new Position(2, 0, 0), -1, 10);
        }, "add motion rejects negative speed");
        Throws<ArgumentOutOfRangeException>(() =>
        {
            ReplayScriptBuilder builder = NewBuilder(owner, out EntityHandle entity, out _);
            builder.AddMotion(1, entity, new Position(2, 0, 0), double.NaN, 10);
        }, "add motion rejects NaN speed");
        Throws<ArgumentOutOfRangeException>(() =>
        {
            ReplayScriptBuilder builder = NewBuilder(owner, out EntityHandle entity, out _);
            builder.AddMotion(1, entity, new Position(2, 0, 0), 1, 1);
        }, "add motion rejects validity not after accepting tick");
        Throws<ArgumentOutOfRangeException>(() =>
        {
            ReplayScriptBuilder builder = NewBuilder(owner, out EntityHandle entity, out _);
            builder.AddTeleport(1, entity, new Position(double.NaN, 0, 0));
        }, "add teleport rejects nonfinite position");
        Throws<ArgumentOutOfRangeException>(() =>
        {
            ReplayScriptBuilder builder = NewBuilder(owner, out EntityHandle entity, out _);
            builder.AddDeath(20, entity);
        }, "add death rejects tick outside frame range");
        Throws<ArgumentOutOfRangeException>(() =>
        {
            ReplayScriptBuilder builder = NewBuilder(owner, out _, out _);
            builder.AddSpawn(1, new EntityHandle(owner, 1, 1), 0, new Position(0, 0, 0), BoxShape(1));
        }, "add spawn rejects zero business id");
        Throws<ArgumentOutOfRangeException>(() =>
        {
            ReplayScriptBuilder builder = NewBuilder(owner, out _, out _);
            builder.AddObserverUpdate(1, new ObserverHandle(owner, -1, 1), new ViewSpec(new ViewRect(0, 0, 1, 1), new ViewRect(-1, -1, 2, 2)));
        }, "add observer update rejects negative slot");
        Throws<ArgumentOutOfRangeException>(() =>
        {
            ReplayScriptBuilder builder = NewBuilder(owner, out EntityHandle entity, out _);
            builder.MarkConcentratedRenewal(0);
        }, "renewal mark rejects first frame");
        Throws<ArgumentOutOfRangeException>(() =>
        {
            ReplayScriptBuilder builder = NewBuilder(owner, out EntityHandle entity, out _);
            builder.MarkSameTickExpiry(0);
        }, "expiry mark rejects first frame");
        Throws<ArgumentOutOfRangeException>(() =>
        {
            ReplayScriptBuilder builder = NewBuilder(owner, out EntityHandle entity, out _);
            builder.MarkConcentratedRenewal(20);
        }, "renewal mark rejects tick outside frame range");
        Throws<ArgumentException>(() =>
        {
            ReplayScriptBuilder builder = NewBuilder(owner, out _, out _);
            builder.MarkConcentratedRenewal(5);
            builder.MarkConcentratedRenewal(6);
        }, "duplicate renewal mark rejected");
        Throws<ArgumentException>(() =>
        {
            ReplayScriptBuilder builder = NewBuilder(owner, out _, out _);
            builder.MarkConcentratedRenewal(5);
            builder.MarkSameTickExpiry(5);
        }, "conflicting marks rejected");

        Throws<ArgumentException>(() =>
        {
            ReplayScriptBuilder builder = NewBuilder(owner, out _, out _);
            builder.AddMotion(5, new EntityHandle(owner, 9, 1), new Position(2, 0, 0), 1, 10);
            builder.Build(1);
        }, "build rejects motion on unknown entity");
        Throws<ArgumentException>(() =>
        {
            ReplayScriptBuilder builder = NewBuilder(owner, out EntityHandle entity, out _);
            builder.AddDeath(5, entity);
            builder.AddMotion(6, entity, new Position(2, 0, 0), 1, 10);
            builder.Build(1);
        }, "build rejects motion on dead entity");
        Throws<ArgumentException>(() =>
        {
            ReplayScriptBuilder builder = NewBuilder(owner, out EntityHandle entity, out _);
            builder.AddDeath(5, entity);
            builder.AddDeath(6, entity);
            builder.Build(1);
        }, "build rejects duplicate death");
        Throws<ArgumentException>(() =>
        {
            ReplayScriptBuilder builder = NewBuilder(owner, out _, out _);
            builder.AddSpawn(5, new EntityHandle(owner, 1, 1), 5, new Position(0, 0, 0), BoxShape(1));
            builder.Build(1);
        }, "build rejects spawn with live business id");
        Throws<ArgumentException>(() =>
        {
            ReplayScriptBuilder builder = NewBuilder(owner, out EntityHandle entity, out _);
            builder.AddDeath(5, entity);
            builder.AddSpawn(6, entity, 5, new Position(0, 0, 0), BoxShape(1));
            builder.Build(1);
        }, "build rejects reuse of dead handle");
        Throws<ArgumentException>(() =>
        {
            ReplayScriptBuilder builder = NewBuilder(owner, out EntityHandle entity, out _);
            builder.AddSpawn(5, entity, 6, new Position(0, 0, 0), BoxShape(1));
            builder.Build(1);
        }, "build rejects spawn over live handle");
        Throws<ArgumentException>(() =>
        {
            ReplayScriptBuilder builder = NewBuilder(owner, out _, out _);
            builder.AddObserverUpdate(5, new ObserverHandle(owner, 3, 1), new ViewSpec(new ViewRect(0, 0, 1, 1), new ViewRect(-1, -1, 2, 2)));
            builder.Build(1);
        }, "build rejects observer update for unknown observer");
        Throws<InvalidOperationException>(() =>
        {
            ReplayScriptBuilder builder = NewBuilder(owner, out _, out _);
            builder.MarkConcentratedRenewal(5);
            builder.Build(1);
        }, "build rejects concentrated renewal without multiple motions");
        Throws<InvalidOperationException>(() =>
        {
            ReplayScriptBuilder builder = NewBuilder(owner, out EntityHandle entity, out _);
            builder.AddMotion(0, entity, new Position(2, 0, 0), 1, 5);
            builder.MarkSameTickExpiry(5);
            builder.Build(1);
        }, "build rejects expiry mark with single real expiry");
        Throws<ArgumentOutOfRangeException>(() =>
        {
            ReplayScriptBuilder builder = NewBuilder(owner, out _, out _);
            builder.Build(-1);
        }, "build rejects negative seed");
        ReplayScriptBuilder deadThenSpawn = NewBuilder(owner, out EntityHandle oldEntity, out _);
        deadThenSpawn.AddDeath(5, oldEntity);
        deadThenSpawn.AddSpawn(6, new EntityHandle(owner, 0, 2), 5, new Position(0, 0, 0), BoxShape(1));
        ReplayScript validRespawn = deadThenSpawn.Build(3);
        Ok(validRespawn.FrameCount == 20 && validRespawn.Events.Length == 2, "dead then fresh generation build accepted");
        ReplayScriptBuilder expiringPair = NewBuilder(owner, out EntityHandle first, out _);
        EntityHandle second = new EntityHandle(owner, 1, 1);
        expiringPair.AddEntity(second, 6, new Position(3, 0, 3), BoxShape(1));
        expiringPair.AddMotion(0, first, new Position(10, 0, 0), 1, 5);
        expiringPair.AddMotion(0, second, new Position(10, 0, 3), 1, 5);
        expiringPair.MarkSameTickExpiry(5);
        ReplayScript validExpiry = expiringPair.Build(4);
        Ok(validExpiry.FrameKind(5) == ReplayFrameKind.SameTickExpiry, "two real same-tick expiries build accepted");
    }

    private static ReplayScript BuildDigestVariant(bool extraObserverUpdate, long seed)
    {
        WorldSession owner = new WorldSession(5, 6);
        ReplayScriptBuilder builder = new ReplayScriptBuilder(owner, 1000, 8, 20);
        EntityHandle entity = new EntityHandle(owner, 0, 1);
        ObserverHandle observer = new ObserverHandle(owner, 0, 1);
        builder.AddEntity(entity, 1, new Position(1, 0, 1), BoxShape(1));
        builder.AddObserver(observer, new ViewSpec(new ViewRect(-2, -2, 4, 4), new ViewRect(-4, -4, 8, 8)));
        builder.AddMotion(0, entity, new Position(10, 0, 1), 1, 100);
        if (extraObserverUpdate)
        {
            builder.AddObserverUpdate(5, observer, new ViewSpec(new ViewRect(20, 20, 24, 24), new ViewRect(16, 16, 28, 28)));
        }

        return builder.Build(seed);
    }

    private static void RunDigestControls()
    {
        ReplayScript baseline = BuildDigestVariant(false, 7);
        ReplayScript extra = BuildDigestVariant(true, 7);
        ReplayScript sameSeedDifferentStructure = BuildDigestVariant(false, 8);
        Ok(baseline.Digest != extra.Digest, "extra random draw event changes stream digest");
        bool prefixesEqual = true;
        for (int tick = 0; tick < 5; tick++)
        {
            if (baseline.FrameDigest(tick) != extra.FrameDigest(tick))
            {
                prefixesEqual = false;
            }
        }

        Ok(prefixesEqual, "frames before divergent event keep same input digest");
        Ok(baseline.FrameDigest(5) != extra.FrameDigest(5), "divergent frame input digest differs");
        Ok(baseline.FrameDigest(0) != sameSeedDifferentStructure.FrameDigest(0),
            "seed is bound into every frame input digest");
        Ok(baseline.FrameDigest(0) != baseline.FrameDigest(1), "distinct ticks have distinct frame input digest");
        Ok(baseline.Digest == BuildDigestVariant(false, 7).Digest, "same input stream rebuild keeps digest");
        ReplayTruth baselineTruth = new ReplayTruth(baseline);
        ReplayTruth extraTruth = new ReplayTruth(extra);
        Ok(baselineTruth.FrameDigest(5) != extraTruth.FrameDigest(5),
            "truth digest reacts to observer update at divergent tick");
        Ok(baselineTruth.FrameDigest(4) == baselineTruth.FrameDigest(4), "truth digest deterministic");
    }

    private static void RunFootprintDigestBindings()
    {
        WorldSession owner = new WorldSession(5, 6);
        EntityHandle entity = new EntityHandle(owner, 0, 1);
        ObserverHandle observer = new ObserverHandle(owner, 0, 1);
        ViewRect visibleRect = new ViewRect(0, 0, 4, 4);
        ViewRect preloadRect = new ViewRect(-4, -4, 8, 8);
        FixedCellFootprint visibleA = new FixedCellFootprint(7, 8, new ReplayCell(0, 0));
        FixedCellFootprint visibleB = new FixedCellFootprint(7, 8, new ReplayCell(5, 5));
        FixedCellFootprint visibleEquivalent = new FixedCellFootprint(7, 8, new ReplayCell(0, 0));
        FixedCellFootprint visibleOtherCell = new FixedCellFootprint(7, 8, new ReplayCell(0, 0), new ReplayCell(5, 5));
        FixedCellFootprint visibleVersion8 = new FixedCellFootprint(8, 8, new ReplayCell(0, 0));
        ViewSpec viewA = new ViewSpec(visibleRect, preloadRect, visibleA, null);
        ViewSpec viewB = new ViewSpec(visibleRect, preloadRect, visibleB, null);
        ViewSpec viewEquivalent = new ViewSpec(visibleRect, preloadRect, visibleEquivalent, null);
        ViewSpec viewOtherCell = new ViewSpec(visibleRect, preloadRect, visibleOtherCell, null);
        ViewSpec viewVersion8 = new ViewSpec(visibleRect, preloadRect, visibleVersion8, null);
        ReplayScript scriptA = BuildFootprintScript(owner, new Position(1, 0, 1), viewA, null);
        ReplayScript scriptB = BuildFootprintScript(owner, new Position(1, 0, 1), viewB, null);
        ReplayScript scriptEquivalent = BuildFootprintScript(owner, new Position(1, 0, 1), viewEquivalent, null);
        ReplayScript scriptOtherCell = BuildFootprintScript(owner, new Position(1, 0, 1), viewOtherCell, null);
        ReplayScript scriptVersion8 = BuildFootprintScript(owner, new Position(1, 0, 1), viewVersion8, null);
        Ok(scriptA.Digest != scriptB.Digest, "footprint classification content bound into script digest");
        Ok(scriptA.FrameDigest(0) != scriptB.FrameDigest(0), "footprint classification content bound into frame input digest");
        ReplayTruth truthA = new ReplayTruth(scriptA);
        ReplayTruth truthB = new ReplayTruth(scriptB);
        Ok(truthA.ZoneAt(0, observer, entity) == Zone.Visible && truthB.ZoneAt(0, observer, entity) == Zone.Preload,
            "footprint classification difference yields different coarse truth zones");
        Ok(truthA.FrameDigest(0) != truthB.FrameDigest(0), "footprint classification difference changes truth frame digest");
        Ok(scriptA.Digest == scriptEquivalent.Digest && scriptA.FrameDigest(0) == scriptEquivalent.FrameDigest(0),
            "equivalent footprint instance keeps digest");
        Ok(scriptA.Digest != scriptVersion8.Digest && scriptA.FrameDigest(0) != scriptVersion8.FrameDigest(0),
            "footprint version bound into digest");
        Ok(new ReplayTruth(scriptVersion8).ZoneAt(0, observer, entity) == Zone.Visible,
            "footprint version change alone preserves truth zone");
        Ok(scriptA.Digest == scriptOtherCell.Digest && scriptA.FrameDigest(0) == scriptOtherCell.FrameDigest(0),
            "unoccupied cell classification difference does not alter digest");

        FixedCellFootprint preloadA = new FixedCellFootprint(7, 8, new ReplayCell(1, 1));
        FixedCellFootprint preloadB = new FixedCellFootprint(7, 8, new ReplayCell(5, 5));
        ViewRect narrowVisible = new ViewRect(0, 0, 4, 4);
        ViewRect widePreload = new ViewRect(-4, -4, 16, 16);
        ViewSpec preloadViewA = new ViewSpec(narrowVisible, widePreload, null, preloadA);
        ViewSpec preloadViewB = new ViewSpec(narrowVisible, widePreload, null, preloadB);
        ReplayScript preloadScriptA = BuildFootprintScript(owner, new Position(10, 0, 10), preloadViewA, null);
        ReplayScript preloadScriptB = BuildFootprintScript(owner, new Position(10, 0, 10), preloadViewB, null);
        Ok(preloadScriptA.Digest != preloadScriptB.Digest && preloadScriptA.FrameDigest(0) != preloadScriptB.FrameDigest(0),
            "preload footprint content bound into digest");
        Ok(new ReplayTruth(preloadScriptA).ZoneAt(0, observer, entity) == Zone.Preload &&
            new ReplayTruth(preloadScriptB).ZoneAt(0, observer, entity) == Zone.Hidden,
            "preload footprint difference yields different truth zones");

        FixedCellFootprint updateA = new FixedCellFootprint(7, 8, new ReplayCell(0, 0));
        FixedCellFootprint updateB = new FixedCellFootprint(7, 8, new ReplayCell(5, 5));
        ViewSpec initialView = new ViewSpec(visibleRect, preloadRect);
        ViewSpec updateViewA = new ViewSpec(visibleRect, preloadRect, updateA, null);
        ViewSpec updateViewB = new ViewSpec(visibleRect, preloadRect, updateB, null);
        ReplayScript updateScriptA = BuildFootprintScript(owner, new Position(1, 0, 1), initialView, updateViewA);
        ReplayScript updateScriptB = BuildFootprintScript(owner, new Position(1, 0, 1), initialView, updateViewB);
        Ok(updateScriptA.Digest != updateScriptB.Digest, "observer update footprint content bound into script digest");
        Ok(updateScriptA.FrameDigest(0) == updateScriptB.FrameDigest(0) &&
            updateScriptA.FrameDigest(1) == updateScriptB.FrameDigest(1) &&
            updateScriptA.FrameDigest(2) != updateScriptB.FrameDigest(2),
            "observer update footprint difference localized to event frame digest");
        ReplayTruth updateTruthA = new ReplayTruth(updateScriptA);
        ReplayTruth updateTruthB = new ReplayTruth(updateScriptB);
        Ok(updateTruthA.ZoneAt(1, observer, entity) == updateTruthB.ZoneAt(1, observer, entity) &&
            updateTruthA.ZoneAt(2, observer, entity) == Zone.Visible &&
            updateTruthB.ZoneAt(2, observer, entity) == Zone.Preload,
            "observer update footprint change reflected at update tick");
    }

    private static void RunFrameLocalFootprintDigestBindings()
    {
        WorldSession owner = new WorldSession(1, 1);
        EntityHandle entity = new EntityHandle(owner, 0, 1);
        ViewRect visibleRect = new ViewRect(0, 0, 4, 4);
        ViewRect preloadRect = new ViewRect(-8, -8, 16, 16);
        FixedCellFootprint inside = new FixedCellFootprint(7, 8, new ReplayCell(0, 0));
        FixedCellFootprint outside = new FixedCellFootprint(7, 8, new ReplayCell(5, 5));
        ViewSpec footprintView = new ViewSpec(visibleRect, preloadRect, inside, null);
        ViewSpec noFootprintView = new ViewSpec(visibleRect, preloadRect);
        ViewSpec updateView = new ViewSpec(visibleRect, preloadRect, outside, null);

        ReplayScript prefix = BuildFutureFootprintScript(owner, footprintView, false, null);
        ReplayScript future = BuildFutureFootprintScript(owner, footprintView, true, null);
        ReplayTruth prefixTruth = new ReplayTruth(prefix);
        ReplayTruth futureTruth = new ReplayTruth(future);
        Ok(prefix.Digest != future.Digest, "FP05 whole script digest binds future teleport");
        bool samePrefixCoordinates = true;
        for (int tick = 0; tick < 4; tick++)
        {
            Ok(prefix.FrameDigest(tick) == future.FrameDigest(tick), "FP05 prefix input digest tick " + tick);
            Ok(prefixTruth.FrameDigest(tick) == futureTruth.FrameDigest(tick), "FP05 prefix truth digest tick " + tick);
            if (prefixTruth.FrameAt(tick).TryGetEntity(entity, out TruthEntityFrame prefixSample) &&
                futureTruth.FrameAt(tick).TryGetEntity(entity, out TruthEntityFrame futureSample))
            {
                if (prefixSample.Position != futureSample.Position ||
                    !prefixSample.Cells.Span.SequenceEqual(futureSample.Cells.Span))
                {
                    samePrefixCoordinates = false;
                }
            }
            else
            {
                samePrefixCoordinates = false;
            }
        }

        Ok(samePrefixCoordinates, "FP05 prefix positions and cells identical");
        Ok(prefix.FrameDigest(4) != future.FrameDigest(4), "FP05 divergent input digest tick4");
        Ok(prefixTruth.FrameDigest(4) != futureTruth.FrameDigest(4), "FP05 divergent truth digest tick4");

        ReplayScript noFootprintPrefix = BuildFutureFootprintScript(owner, noFootprintView, false, null);
        ReplayScript firstFootprint = BuildFutureFootprintScript(owner, noFootprintView, false, updateView);
        ReplayTruth noFootprintTruth = new ReplayTruth(noFootprintPrefix);
        ReplayTruth firstFootprintTruth = new ReplayTruth(firstFootprint);
        Ok(noFootprintPrefix.Digest != firstFootprint.Digest, "FP06 whole script digest binds future first footprint");
        for (int tick = 0; tick < 4; tick++)
        {
            Ok(noFootprintPrefix.FrameDigest(tick) == firstFootprint.FrameDigest(tick), "FP06 prefix input digest tick " + tick);
            Ok(noFootprintTruth.FrameDigest(tick) == firstFootprintTruth.FrameDigest(tick), "FP06 prefix truth digest tick " + tick);
        }

        Ok(noFootprintPrefix.FrameDigest(4) != firstFootprint.FrameDigest(4), "FP06 divergent input digest tick4");
        Ok(noFootprintTruth.FrameDigest(4) != firstFootprintTruth.FrameDigest(4), "FP06 divergent truth digest tick4");

        ReplayScript updatePrefix = BuildFutureFootprintScript(owner, footprintView, false, null);
        ReplayScript futureUpdate = BuildFutureFootprintScript(owner, footprintView, false, updateView);
        ReplayTruth updatePrefixTruth = new ReplayTruth(updatePrefix);
        ReplayTruth futureUpdateTruth = new ReplayTruth(futureUpdate);
        Ok(updatePrefix.Digest != futureUpdate.Digest, "FP07 whole script digest binds future update");
        for (int tick = 0; tick < 4; tick++)
        {
            Ok(updatePrefix.FrameDigest(tick) == futureUpdate.FrameDigest(tick), "FP07 prefix input digest tick " + tick);
            Ok(updatePrefixTruth.FrameDigest(tick) == futureUpdateTruth.FrameDigest(tick), "FP07 prefix truth digest tick " + tick);
        }

        Ok(updatePrefix.FrameDigest(4) != futureUpdate.FrameDigest(4), "FP07 divergent input digest tick4");
        Ok(updatePrefixTruth.FrameDigest(4) != futureUpdateTruth.FrameDigest(4), "FP07 divergent truth digest tick4");

        ReplayScript combinedUpdate = BuildFutureFootprintScript(owner, footprintView, true, updateView);
        ReplayTruth combinedTruth = new ReplayTruth(combinedUpdate);
        Ok(updatePrefix.Digest != combinedUpdate.Digest, "FP08 whole script digest binds combined future update and teleport");
        for (int tick = 0; tick < 4; tick++)
        {
            Ok(updatePrefix.FrameDigest(tick) == combinedUpdate.FrameDigest(tick), "FP08 prefix input digest tick " + tick);
            Ok(updatePrefixTruth.FrameDigest(tick) == combinedTruth.FrameDigest(tick), "FP08 prefix truth digest tick " + tick);
        }

        Ok(updatePrefix.FrameDigest(4) != combinedUpdate.FrameDigest(4), "FP08 divergent input digest tick4");
        Ok(updatePrefixTruth.FrameDigest(4) != combinedTruth.FrameDigest(4), "FP08 divergent truth digest tick4");

        ReplayScript m01 = ReplayScenario.M01Fixed(owner);
        ReplayScript generated = ReplayScenario.Generated(1, new WorldSession(11, 22));
        ReplayTruth generatedTruth = new ReplayTruth(generated);
        Ok(m01.Digest == "a02d233a3741d2d6681902095ad43d662f2673955aa2fee3187596c480b08769",
            "FP09 no-footprint M01 script digest compatibility");
        Ok(generated.Digest == "94f136343a783bf23db49bd42fa669c3fdd8804064b7cf4a319cc88322324730",
            "FP09 no-footprint generated script digest compatibility");
        ReplayScript plainPrefix = BuildFutureFootprintScript(owner, noFootprintView, false, null);
        ReplayScript plainFuture = BuildFutureFootprintScript(owner, noFootprintView, true, null);
        ReplayTruth plainPrefixTruth = new ReplayTruth(plainPrefix);
        ReplayTruth plainFutureTruth = new ReplayTruth(plainFuture);
        Ok(plainPrefix.Digest != plainFuture.Digest, "FP09 no-footprint whole script digest binds future teleport");
        for (int tick = 0; tick < 4; tick++)
        {
            Ok(plainPrefix.FrameDigest(tick) == plainFuture.FrameDigest(tick), "FP09 no-footprint prefix input digest tick " + tick);
            Ok(plainPrefixTruth.FrameDigest(tick) == plainFutureTruth.FrameDigest(tick), "FP09 no-footprint prefix truth digest tick " + tick);
        }

        Ok(plainPrefix.FrameDigest(4) != plainFuture.FrameDigest(4), "FP09 no-footprint divergent input digest tick4");
        Ok(plainPrefixTruth.FrameDigest(4) != plainFutureTruth.FrameDigest(4), "FP09 no-footprint divergent truth digest tick4");
        Ok(new ReplayTruth(m01).FrameDigest(200) == new ReplayTruth(ReplayScenario.M01Fixed(owner)).FrameDigest(200),
            "FP09 M01 truth digest deterministic");
        Ok(generatedTruth.FrameDigest(160) == new ReplayTruth(ReplayScenario.Generated(1, new WorldSession(11, 22))).FrameDigest(160),
            "FP09 generated truth digest deterministic");
    }

    private static ReplayScript BuildFutureFootprintScript(
        WorldSession owner,
        ViewSpec initialView,
        bool teleportAtTick4,
        ViewSpec? updateAtTick4)
    {
        ReplayScriptBuilder builder = new ReplayScriptBuilder(owner, 1000, 8, 8);
        EntityHandle entity = new EntityHandle(owner, 0, 1);
        ObserverHandle observer = new ObserverHandle(owner, 0, 1);
        builder.AddEntity(entity, 1, new Position(1, 0, 1), BoxShape(1));
        builder.AddObserver(observer, initialView);
        if (updateAtTick4.HasValue)
        {
            builder.AddObserverUpdate(4, observer, updateAtTick4.Value);
        }

        if (teleportAtTick4)
        {
            builder.AddTeleport(4, entity, new Position(41, 0, 41));
        }

        return builder.Build(11);
    }

    private static ReplayScript BuildFootprintScript(
        WorldSession owner,
        Position position,
        ViewSpec initialView,
        ViewSpec? updatedView)
    {
        ReplayScriptBuilder builder = new ReplayScriptBuilder(owner, 1000, 8, 8);
        EntityHandle entity = new EntityHandle(owner, 0, 1);
        ObserverHandle observer = new ObserverHandle(owner, 0, 1);
        builder.AddEntity(entity, 1, position, BoxShape(1));
        builder.AddObserver(observer, initialView);
        if (updatedView.HasValue)
        {
            builder.AddObserverUpdate(2, observer, updatedView.Value);
        }

        return builder.Build(11);
    }

    private static void CheckTruthInvariants(ReplayScript script, ReplayTruth truth, string label)
    {
        int metaMismatch = 0;
        int zoneMismatch = 0;
        int changeMismatch = 0;
        int invalidChange = 0;
        int cellMismatch = 0;
        TruthFrame? previous = null;
        for (int tick = 0; tick < script.FrameCount; tick++)
        {
            TruthFrame frame = truth.FrameAt(tick);
            if (frame.Tick != tick || frame.Kind != script.FrameKind(tick))
            {
                metaMismatch++;
            }

            ReadOnlySpan<TruthObserverFrame> observerFrames = frame.Observers;
            for (int observerIndex = 0; observerIndex < observerFrames.Length; observerIndex++)
            {
                TruthObserverFrame observerFrame = observerFrames[observerIndex];
                Dictionary<EntityHandle, ZoneChange> actualChanges = new Dictionary<EntityHandle, ZoneChange>();
                ReadOnlySpan<ZoneChange> changes = observerFrame.Changes.Span;
                for (int changeIndex = 0; changeIndex < changes.Length; changeIndex++)
                {
                    ZoneChange change = changes[changeIndex];
                    if (change.Old == change.New || actualChanges.ContainsKey(change.Entity))
                    {
                        invalidChange++;
                    }

                    actualChanges[change.Entity] = change;
                }

                ReadOnlySpan<TruthEntityFrame> entities = frame.Entities;
                for (int entityIndex = 0; entityIndex < entities.Length; entityIndex++)
                {
                    TruthEntityFrame entityFrame = entities[entityIndex];
                    Zone zone = entityFrame.Alive
                        ? IndependentZone(entityFrame.Cells.Span, observerFrame.View, script.CellSize)
                        : Zone.NotFound;
                    if (zone != frame.ZoneOf(observerFrame.Observer, entityFrame.Handle))
                    {
                        zoneMismatch++;
                    }

                    Zone previousZone = previous == null ? Zone.NotFound : previous.ZoneOf(observerFrame.Observer, entityFrame.Handle);
                    bool expectedChange = previousZone != zone;
                    bool actualChangeExists = actualChanges.TryGetValue(entityFrame.Handle, out ZoneChange actualChange);
                    if (expectedChange != actualChangeExists)
                    {
                        changeMismatch++;
                    }
                    else if (expectedChange && (actualChange.Old != previousZone || actualChange.New != zone))
                    {
                        changeMismatch++;
                    }

                    if (actualChangeExists)
                    {
                        actualChanges.Remove(entityFrame.Handle);
                    }
                }

                changeMismatch += actualChanges.Count;
            }

            ReadOnlySpan<TruthEntityFrame> frameEntities = frame.Entities;
            for (int entityIndex = 0; entityIndex < frameEntities.Length; entityIndex++)
            {
                TruthEntityFrame entityFrame = frameEntities[entityIndex];
                ReadOnlySpan<ReplayCell> cells = entityFrame.Cells.Span;
                if (entityFrame.Alive != (cells.Length > 0))
                {
                    cellMismatch++;
                }

                for (int cellIndex = 1; cellIndex < cells.Length; cellIndex++)
                {
                    ReplayCell prior = cells[cellIndex - 1];
                    ReplayCell current = cells[cellIndex];
                    if (current.X < prior.X || (current.X == prior.X && current.Z <= prior.Z))
                    {
                        cellMismatch++;
                    }
                }
            }

            previous = frame;
        }

        Ok(zoneMismatch == 0, label + " independent zone recomputation matches truth");
        Ok(changeMismatch == 0 && invalidChange == 0, label + " net change set matches frame-to-frame zone diff");
        Ok(metaMismatch == 0 && cellMismatch == 0, label + " frame metadata and sorted unique cell memberships");
    }

    private static Zone IndependentZone(ReadOnlySpan<ReplayCell> cells, ViewSpec view, double cellSize)
    {
        bool inPreload = false;
        for (int index = 0; index < cells.Length; index++)
        {
            ReplayCell cell = cells[index];
            if (CellInRect(cell, view.Visible, cellSize))
            {
                return Zone.Visible;
            }

            if (CellInRect(cell, view.Preload, cellSize))
            {
                inPreload = true;
            }
        }

        return inPreload ? Zone.Preload : Zone.Hidden;
    }

    private static bool CellInRect(ReplayCell cell, ViewRect rect, double cellSize)
    {
        int minX = (int)Math.Floor(rect.MinX / cellSize);
        int maxX = (int)Math.Floor(rect.MaxX / cellSize);
        int minZ = (int)Math.Floor(rect.MinZ / cellSize);
        int maxZ = (int)Math.Floor(rect.MaxZ / cellSize);
        return cell.X >= minX && cell.X <= maxX && cell.Z >= minZ && cell.Z <= maxZ;
    }

    /// <summary>固定版本与固定粗格集合的测试视域 footprint，用于校验摘要内容绑定。</summary>
    private sealed class FixedCellFootprint : IViewFootprint
    {
        private readonly long version;
        private readonly double cellSize;
        private readonly ReplayCell[] insideCells;

        public FixedCellFootprint(long version, double cellSize, params ReplayCell[] insideCells)
        {
            this.version = version;
            this.cellSize = cellSize;
            this.insideCells = insideCells;
        }

        public long Version => version;

        public RegionCellRelation ClassifyCell(ViewRect cell)
        {
            for (int index = 0; index < insideCells.Length; index++)
            {
                ReplayCell probe = insideCells[index];
                if (cell.MinX == probe.X * cellSize && cell.MinZ == probe.Z * cellSize &&
                    cell.MaxX == (probe.X + 1) * cellSize && cell.MaxZ == (probe.Z + 1) * cellSize)
                {
                    return RegionCellRelation.Inside;
                }
            }

            return RegionCellRelation.Outside;
        }
    }
}
