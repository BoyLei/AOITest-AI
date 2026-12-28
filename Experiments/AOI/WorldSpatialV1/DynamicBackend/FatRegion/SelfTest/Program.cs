using System;
using System.Collections.Generic;
using WorldSpatial.V1.Contracts;
using WorldSpatial.V1.DynamicBackend.FatRegion;
using WorldSpatial.V1.Geometry;
using WorldSpatial.V1.Membership.Delta;
using WorldSpatial.V1.Ports;

/// <summary>作者的 A08 FatRegion 正反自测：覆盖 M02/M04/M05、全格有洞、转向扩展、真实跳格、预约失效与世代清理；不替代独立测试。</summary>
internal static class Program
{
    private static readonly WorldSession world = new(8, 1);
    private static readonly ShapeConfig smallBox = new(ShapeKind.Box, new Position(0, 0, 0), new Position(0.5, 0.5, 0.5), 0, 0);
    private static readonly Rotation turned = new(0, 0.7071067811865476, 0, 0.7071067811865476);
    private static int checks;

    private static void Main()
    {
        try
        {
            RegisterBasicsAndValidation();
            WholeBoxHoleProof();
            M02WithinFatBoundsAndTwelveFrames();
            M02BLeftFatBoundsSameCoverage();
            M02TurnAndBoundedExpansion();
            M03EarliestBoundaryAndNegativeAxis();
            M04RealCrossingStopAndForcedDisplacement();
            M04ShapeAndOrientationInvalidation();
            M05PredictedSecondActualThird();
            M05DiagonalZeroAxisAndMultiCrossReset();
            RemovalAndGenerationReuse();
            RejectionsAndInputValidation();
            Console.WriteLine("PASS checks=" + checks);
        }
        catch (Exception error)
        {
            Console.Error.WriteLine("FAIL " + error.Message);
            Console.Error.WriteLine(error.StackTrace);
            Environment.ExitCode = 1;
        }
    }

    private static A08Context NewContext(double margin = 0.25)
    {
        var membership = new CellMembershipIndex(world);
        var geometry = new OnDemandGeometry();
        var settings = new FatRegionSettings(IndexLayer.Coarse, 8.0, margin, 1000, 200);
        var backend = new FatRegionBackend(world, membership, geometry, settings);
        return new A08Context(membership, geometry, backend);
    }

    private static EntityHandle Entity(int slot, long generation = 1)
    {
        return new EntityHandle(world, slot, generation);
    }

    private static RealPose Pose(EntityHandle entity, double x, double z, long poseVersion = 1, long shapeVersion = 1, Rotation? orientation = null)
    {
        return new RealPose(entity, new Position(x, 0, z), orientation ?? Rotation.Identity, poseVersion, shapeVersion);
    }

    private static MotionPlan Guaranteed(double vx, double vz, long validUntilTick, long revision)
    {
        return new MotionPlan(new Position(vx, 0, vz), validUntilTick, revision, MotionTrust.GuaranteedLinear);
    }

    private static CellKey Coarse(int x, int z)
    {
        return new CellKey(IndexLayer.Coarse, x, z);
    }

    private static void Ok(bool condition, string label)
    {
        if (!condition)
        {
            throw new InvalidOperationException(label);
        }
        checks++;
    }

    private static void Near(double actual, double expected, string label)
    {
        if (Math.Abs(actual - expected) > 1e-9)
        {
            throw new InvalidOperationException(label + ": expected=" + expected + " actual=" + actual);
        }
        checks++;
    }

    private static void Throws<TException>(Action action, string label)
        where TException : Exception
    {
        try
        {
            action();
        }
        catch (TException)
        {
            checks++;
            return;
        }
        throw new InvalidOperationException(label + ": expected " + typeof(TException).Name);
    }

    private static int CountCell(CellMembershipIndex membership, CellKey cell)
    {
        Span<EntityHandle> buffer = stackalloc EntityHandle[8];
        CellReadResult result = membership.ReadCell(cell, buffer);
        return result.Written;
    }

    private static bool SnapshotHasCell(FatRegionSnapshot snapshot, CellKey cell)
    {
        for (int i = 0; i < snapshot.RegisteredCells.Count; i++)
        {
            if (snapshot.RegisteredCells[i] == cell)
            {
                return true;
            }
        }
        return false;
    }

    private static void RegisterBasicsAndValidation()
    {
        A08Context context = NewContext();
        EntityHandle entity = Entity(0);
        RealPose pose = Pose(entity, 3, 4);
        FatRegionResult registered = context.Backend.Register(entity, pose, smallBox, null, 0);
        Ok(registered.Outcome == FatRegionOutcome.Registered, "register outcome");
        Ok(registered.AddedCells == 1 && registered.RemovedCells == 0, "register adds one cell");
        Ok(context.Membership.Version == 1 && context.Membership.BucketAdds == 1 && context.Membership.BucketRemoves == 0, "register writes membership once");
        Ok(CountCell(context.Membership, Coarse(0, 0)) == 1, "register bucket has entity");
        Ok(context.Geometry.BodyBuildCount == 0 && context.Backend.BodyBuildCount == 0, "register does not build exact B");
        Ok(context.Geometry.RegistrationScalarCount == 1, "register computes scalar once");
        Ok(context.Backend.TryGetSnapshot(entity, out FatRegionSnapshot snapshot), "registered snapshot exists");
        Ok(snapshot.RegisteredCells.Count == 1 && snapshot.RegisteredCells[0] == Coarse(0, 0), "initial G is cell 0,0");
        Near(snapshot.FatBounds.MinX, 2.5, "initial A minX");
        Near(snapshot.FatBounds.MaxX, 3.5, "initial A maxX");
        Near(snapshot.FatBounds.MinZ, 3.5, "initial A minZ");
        Near(snapshot.FatBounds.MaxZ, 4.5, "initial A maxZ");
        Ok(snapshot.Reservation.Revision == 1 && snapshot.Reservation.DueTick == 0, "no plan has immediate reservation");
        Ok(context.Backend.IsReservationCurrent(snapshot.Reservation), "current reservation accepted");
        Ok(context.Backend.TryGetReservation(entity, out FatReservation current) && current == snapshot.Reservation, "TryGetReservation returns current");
        Ok(context.Backend.RegistrationCount == 1 && context.Backend.TrackedEntityCount == 1, "registration counters");

        FatRegionResult duplicate = context.Backend.Register(entity, pose, smallBox, null, 0);
        Ok(duplicate.Outcome == FatRegionOutcome.AlreadyRegistered, "duplicate register rejected");
        Ok(context.Membership.Version == 1 && context.Backend.RegistrationCount == 1, "duplicate leaves state");

        Ok(context.Backend.Register(new EntityHandle(world, -1, 1), pose, smallBox, null, 0).Outcome == FatRegionOutcome.InvalidHandle, "negative slot invalid handle");
        Ok(context.Backend.Register(new EntityHandle(world, 2, 0), pose, smallBox, null, 0).Outcome == FatRegionOutcome.InvalidHandle, "zero generation invalid handle");
        Ok(context.Backend.Register(new EntityHandle(new WorldSession(9, 1), 2, 1), pose, smallBox, null, 0).Outcome == FatRegionOutcome.InvalidHandle, "wrong world invalid handle");
        EntityHandle fresh = Entity(3);
        Ok(context.Backend.Register(fresh, Pose(fresh, 3, 4, -1), smallBox, null, 0).Outcome == FatRegionOutcome.InvalidInput, "negative pose version invalid");
        ShapeConfig badShape = new(ShapeKind.Box, new Position(0, 0, 0), new Position(-1, 1, 1), 0, 0);
        Ok(context.Backend.Register(fresh, Pose(fresh, 3, 4), badShape, null, 0).Outcome == FatRegionOutcome.InvalidInput, "bad shape invalid");
        MotionPlan badPlan = new(new Position(double.NaN, 0, 0), 100, 1, MotionTrust.GuaranteedLinear);
        Ok(context.Backend.Register(fresh, Pose(fresh, 3, 4), smallBox, badPlan, 0).Outcome == FatRegionOutcome.InvalidInput, "nan velocity invalid");
        MotionPlan badTrust = new(new Position(1, 0, 0), 100, 1, (MotionTrust)99);
        Ok(context.Backend.Register(fresh, Pose(fresh, 3, 4), smallBox, badTrust, 0).Outcome == FatRegionOutcome.InvalidInput, "bad trust invalid");
        Ok(context.Backend.Register(fresh, Pose(fresh, 3, 4), smallBox, null, -1).Outcome == FatRegionOutcome.InvalidInput, "negative tick invalid");
        Ok(context.Membership.Version == 1 && context.Backend.TrackedEntityCount == 1, "rejected registers leave membership unchanged");
    }

    private static void WholeBoxHoleProof()
    {
        List<CellKey> full = new();
        for (int x = 0; x <= 2; x++)
        {
            for (int z = 0; z <= 2; z++)
            {
                full.Add(Coarse(x, z));
            }
        }
        WorldBounds box = new(0.5, 0, 0.5, 20.5, 1, 20.5);
        Ok(FatCoverageRules.IsBoxCovered(full.ToArray(), box, IndexLayer.Coarse, 8.0), "complete 3x3 proves box");
        full.Add(Coarse(0, 0));
        Ok(FatCoverageRules.IsBoxCovered(full.ToArray(), box, IndexLayer.Coarse, 8.0), "duplicate cell tolerated");
        List<CellKey> holed = new();
        for (int x = 0; x <= 2; x++)
        {
            for (int z = 0; z <= 2; z++)
            {
                if (x != 1 || z != 1)
                {
                    holed.Add(Coarse(x, z));
                }
            }
        }
        Ok(!FatCoverageRules.IsBoxCovered(holed.ToArray(), box, IndexLayer.Coarse, 8.0), "hole cell rejects outer rectangle");
        CellKey[] boundaryCells = FatCoverageRules.CellsForBox(new WorldBounds(0.5, 0, 0.5, 8.0, 1, 1.5), IndexLayer.Coarse, 8.0);
        Ok(boundaryCells.Length == 2 && boundaryCells[0] == Coarse(0, 0) && boundaryCells[1] == Coarse(1, 0), "closed max on grid line includes next cell");
        Ok(FatCoverageRules.IsBoxCovered(boundaryCells, new WorldBounds(0.5, 0, 0.5, 8.0, 1, 1.5), IndexLayer.Coarse, 8.0), "closed boundary cells cover");
        Ok(!FatCoverageRules.IsBoxCovered([Coarse(0, 0)], new WorldBounds(0.5, 0, 0.5, 8.0, 1, 1.5), IndexLayer.Coarse, 8.0), "missing boundary column fails");
        CellKey wrongLayer = new(IndexLayer.Fine, 1, 0);
        Ok(!FatCoverageRules.IsBoxCovered([Coarse(0, 0), wrongLayer], new WorldBounds(0.5, 0, 0.5, 8.0, 1, 1.5), IndexLayer.Coarse, 8.0), "other layer does not cover");
        Ok(!FatCoverageRules.IsBoxCovered(full.ToArray(), box, IndexLayer.Static, 8.0), "static layer cannot prove dynamic box");
        Ok(!FatCoverageRules.IsBoxCovered(full.ToArray(), box, IndexLayer.Coarse, 0), "zero width cannot prove");
        Ok(!FatCoverageRules.IsBoxCovered(full.ToArray(), new WorldBounds(double.NaN, 0, 0, 1, 1, 1), IndexLayer.Coarse, 8.0), "invalid bounds cannot prove");
        Ok(!FatCoverageRules.IsBoxCovered(ReadOnlySpan<CellKey>.Empty, box, IndexLayer.Coarse, 8.0), "empty set cannot prove");
        Throws<ArgumentOutOfRangeException>(() => FatCoverageRules.CellsForBox(box, IndexLayer.Static, 8.0), "CellsForBox rejects static layer");
        Throws<ArgumentOutOfRangeException>(() => FatCoverageRules.CellsForBox(new WorldBounds(1, 0, 0, 0, 1, 1), IndexLayer.Coarse, 8.0), "CellsForBox rejects inverted bounds");
        Throws<ArgumentOutOfRangeException>(() => new FatReservation(Entity(1), -1, 0), "reservation rejects negative revision");
        Throws<ArgumentOutOfRangeException>(() => new FatReservation(Entity(1), 1, -1), "reservation rejects negative tick");
    }

    private static void M02WithinFatBoundsAndTwelveFrames()
    {
        A08Context context = NewContext();
        EntityHandle entity = Entity(0);
        FatRegionResult registered = context.Backend.Register(entity, Pose(entity, 4, 4), smallBox, null, 0);
        Ok(registered.Outcome == FatRegionOutcome.Registered, "M02 register");
        FatReservation initialReservation = registered.Reservation;
        MotionPlan plan = Guaranteed(0.5, 0, 500, 1);
        FatRegionResult motion = context.Backend.ApplyMotion(entity, plan, 0);
        Ok(motion.Outcome == FatRegionOutcome.Contained, "M02 P inside A keeps A");
        Ok(!motion.FatBoundsChanged && motion.AddedCells == 0 && motion.RemovedCells == 0, "M02 contained changes no bounds or buckets");
        Ok(motion.ReservationInvalidated, "M02 new plan invalidates old reservation");
        Ok(!context.Backend.IsReservationCurrent(initialReservation), "M02 old reservation stale");
        Ok(context.Backend.IsReservationCurrent(motion.Reservation), "M02 new reservation current");
        Ok(motion.Reservation.DueTick == 200, "M02 contained due is horizon");
        Ok(context.Backend.TryGetSnapshot(entity, out FatRegionSnapshot start), "M02 snapshot start");
        WorldBounds initialFat = start.FatBounds;
        FatReservation frameReservation = motion.Reservation;
        for (int frame = 1; frame <= 12; frame++)
        {
            long tick = frame * 16;
            double x = 4.0 + 0.5 * (tick / 1000.0);
            FatRegionResult frameResult = context.Backend.ApplyActual(entity, Pose(entity, x, 4, frame + 1), smallBox, tick);
            Ok(frameResult.Outcome == FatRegionOutcome.Retained, "M02 frame stays in A");
            Ok(!frameResult.FatBoundsChanged && frameResult.AddedCells == 0 && frameResult.RemovedCells == 0, "M02 frame no spatial writes");
        }
        Ok(context.Backend.RecheckCount == 0, "M02 twelve frames perform no recheck");
        Ok(context.Backend.ExpansionCount == 0, "M02 twelve frames do not expand A");
        Ok(context.Membership.Version == 1 && context.Membership.BucketAdds == 1 && context.Membership.BucketRemoves == 0, "M02 twelve frames write no buckets");
        Ok(context.Backend.BodyBuildCount == 0, "M02 never builds B");
        Ok(context.Backend.TryGetSnapshot(entity, out FatRegionSnapshot afterFrames), "M02 snapshot frames");
        Ok(afterFrames.FatBounds == initialFat, "M02 A geometry unchanged");
        Near(afterFrames.Pose.Position.X, 4.0 + 0.5 * 0.192, "M02 actual position updated each frame");
        Ok(afterFrames.Reservation == frameReservation && context.Backend.IsReservationCurrent(frameReservation), "M02 ordinary frames keep same reservation");
        FatRegionResult samePlan = context.Backend.ApplyMotion(entity, plan, 192);
        Ok(samePlan.Outcome == FatRegionOutcome.Unchanged, "M02 identical plan is idempotent");
        Ok(!samePlan.ReservationInvalidated && !samePlan.FatBoundsChanged, "M02 identical plan does not re-predict");
        Ok(samePlan.Reservation == frameReservation, "M02 identical plan keeps reservation revision");
    }

    private static void M02BLeftFatBoundsSameCoverage()
    {
        A08Context context = NewContext();
        EntityHandle entity = Entity(1);
        Ok(context.Backend.Register(entity, Pose(entity, 4, 4), smallBox, null, 0).Outcome == FatRegionOutcome.Registered, "same G register");
        Ok(context.Backend.ApplyMotion(entity, Guaranteed(0.5, 0, 500, 1), 0).Outcome == FatRegionOutcome.Contained, "same G contained plan");
        FatReservation firstReservation = default;
        context.Backend.TryGetReservation(entity, out firstReservation);
        FatRegionResult movedOut = context.Backend.ApplyActual(entity, Pose(entity, 4.4, 4, 2), smallBox, 193);
        Ok(movedOut.Outcome == FatRegionOutcome.Rechecked, "B leaves old A but G still covers");
        Ok(movedOut.FatBoundsChanged, "B leaves old A updates A metadata");
        Ok(movedOut.AddedCells == 0 && movedOut.RemovedCells == 0, "B leaves old A but no bucket diff");
        Ok(context.Membership.Version == 1 && context.Membership.BucketAdds == 1 && context.Membership.BucketRemoves == 0, "same G preserves buckets");
        Ok(context.Backend.RecheckCount == 1, "same G counted real recheck");
        Ok(!context.Backend.IsReservationCurrent(firstReservation), "same G recheck renews reservation");
        Ok(context.Backend.TryGetSnapshot(entity, out FatRegionSnapshot snapshot), "same G snapshot");
        Ok(snapshot.RegisteredCells.Count == 1 && snapshot.RegisteredCells[0] == Coarse(0, 0), "same G still only original cell");
        Ok(snapshot.FatBounds.Contains(new WorldBounds(4.15, -0.25, 3.75, 4.65, 0.25, 4.25)), "new A covers current tight B");
        Ok(context.Backend.BodyBuildCount == 0, "same G path no B build");
    }

    private static void M02TurnAndBoundedExpansion()
    {
        A08Context context = NewContext();
        EntityHandle entity = Entity(2);
        FatRegionResult registered = context.Backend.Register(entity, Pose(entity, 7.25, 4), smallBox, null, 0);
        Ok(registered.Outcome == FatRegionOutcome.Registered, "turn register");
        FatReservation initialReservation = registered.Reservation;
        FatRegionResult right = context.Backend.ApplyMotion(entity, Guaranteed(5, 0, 500, 1), 0);
        Ok(right.Outcome == FatRegionOutcome.Truncated, "right expansion truncated at covered boundary");
        Ok(right.FatBoundsChanged && right.ReservationInvalidated, "right truncation changes A and reservation");
        Ok(right.AddedCells == 0 && right.RemovedCells == 0, "prediction extension writes no buckets");
        Ok(context.Membership.Version == 1 && context.Membership.BucketAdds == 1, "prediction extension membership unchanged");
        Ok(context.Backend.TruncationCount == 1 && context.Backend.ExpansionCount == 0, "truncation counter");
        Ok(!context.Backend.IsReservationCurrent(initialReservation), "right plan invalidates initial reservation");
        Ok(right.Reservation.DueTick == 100, "right front boundary check at 100 ticks");
        context.Backend.TryGetSnapshot(entity, out FatRegionSnapshot rightSnapshot);
        double rightMax = rightSnapshot.FatBounds.MaxX;
        Ok(rightMax < 8.0 && rightMax > 7.99, "right A stops just inside old cell boundary");
        Ok(WorldConventions.PointCell(rightMax, 8.0) == 0, "right truncated coordinate stays in cell 0");
        Ok(rightSnapshot.RegisteredCells.Count == 1 && rightSnapshot.RegisteredCells[0] == Coarse(0, 0), "right prediction did not register cell 1");
        FatRegionResult left = context.Backend.ApplyMotion(entity, Guaranteed(-5, 0, 500, 2), 0);
        Ok(left.Outcome == FatRegionOutcome.Expanded, "after right block, left turn can expand");
        Ok(left.FatBoundsChanged && left.ReservationInvalidated, "left turn changes bounds and reservation");
        Ok(left.AddedCells == 0 && left.RemovedCells == 0 && context.Membership.Version == 1, "left turn writes no buckets");
        context.Backend.TryGetSnapshot(entity, out FatRegionSnapshot leftSnapshot);
        Near(leftSnapshot.FatBounds.MinX, 6.0, "left expansion moves minX");
        Near(leftSnapshot.FatBounds.MaxX, rightMax, "left turn preserves right expanded side");
        Ok(leftSnapshot.FatBounds.MaxX < 8.0, "left turn keeps A inside proved cell boundary");
        Ok(context.Backend.ExpansionCount == 1 && context.Backend.TruncationCount == 1, "turn counters");
        Ok(left.Reservation.DueTick == 200, "left within cell only horizon due");
    }

    private static void M03EarliestBoundaryAndNegativeAxis()
    {
        A08Context context = NewContext();
        EntityHandle entity = Entity(3);
        Ok(context.Backend.Register(entity, Pose(entity, 7.25, 4), smallBox, null, 0).Outcome == FatRegionOutcome.Registered, "boundary register");
        FatRegionResult truncated = context.Backend.ApplyMotion(entity, Guaranteed(5, 0, 500, 1), 0);
        Ok(truncated.Outcome == FatRegionOutcome.Truncated, "boundary front truncates");
        Ok(truncated.Reservation.DueTick == 100, "front edge check at 100 ticks not center");
        Ok(context.Backend.TryGetSnapshot(entity, out FatRegionSnapshot snapshot), "boundary snapshot");
        Ok(snapshot.TightBounds.MaxX.Equals(7.5), "front edge 7.5 unchanged by prediction");
        Ok(snapshot.FatBounds.MaxX < 8.0 && snapshot.FatBounds.MaxX > 7.99, "A truncates at old G boundary");
        Ok(snapshot.RegisteredCells.Count == 1 && snapshot.RegisteredCells[0] == Coarse(0, 0), "boundary G unchanged");

        EntityHandle shortEntity = Entity(4);
        Ok(context.Backend.Register(shortEntity, Pose(shortEntity, 7.25, 4), smallBox, null, 0).Outcome == FatRegionOutcome.Registered, "short plan register");
        FatRegionResult shortPlan = context.Backend.ApplyMotion(shortEntity, Guaranteed(5, 0, 45, 1), 0);
        Ok(shortPlan.Outcome == FatRegionOutcome.Contained, "short plan stays inside A");
        Ok(shortPlan.Reservation.DueTick <= 45 && shortPlan.Reservation.DueTick == 45, "short plan due not later than 45");

        EntityHandle negativeEntity = Entity(5);
        FatRegionResult negativeRegister = context.Backend.Register(negativeEntity, Pose(negativeEntity, -0.75, 4), smallBox, null, 0);
        Ok(negativeRegister.Outcome == FatRegionOutcome.Registered, "negative coordinate register");
        context.Backend.TryGetSnapshot(negativeEntity, out FatRegionSnapshot negativeStart);
        Ok(negativeStart.RegisteredCells.Count == 1 && negativeStart.RegisteredCells[0] == Coarse(-1, 0), "negative coordinate maps cell -1");
        long negativeVersion = context.Membership.Version;
        FatRegionResult negativeMove = context.Backend.ApplyMotion(negativeEntity, Guaranteed(5, 0, 500, 1), 0);
        Ok(negativeMove.Outcome == FatRegionOutcome.Truncated, "negative side crossing truncates");
        Ok(negativeMove.Reservation.DueTick == 100, "negative path front hits 0 boundary at 100 ticks");
        Ok(negativeMove.FatBoundsChanged && negativeMove.FatBounds.MaxX < 0, "negative truncated A max stays below 0");
        Ok(WorldConventions.PointCell(negativeMove.FatBounds.MaxX, 8.0) == -1, "negative truncated coordinate stays cell -1");
        Ok(context.Membership.Version == negativeVersion, "negative path prediction writes no buckets");
    }

    private static void M04RealCrossingStopAndForcedDisplacement()
    {
        A08Context crossing = NewContext();
        EntityHandle crossingEntity = Entity(0);
        Ok(crossing.Backend.Register(crossingEntity, Pose(crossingEntity, 7.25, 4), smallBox, Guaranteed(5, 0, 500, 1), 0).Outcome == FatRegionOutcome.Registered, "crossing register with plan");
        Ok(crossing.Membership.Version == 1 && CountCell(crossing.Membership, Coarse(0, 0)) == 1, "crossing starts in cell 0");
        FatRegionResult realCross = crossing.Backend.ApplyActual(crossingEntity, Pose(crossingEntity, 9.0, 4, 2), smallBox, 100);
        Ok(realCross.Outcome == FatRegionOutcome.Rebuilt, "real crossing rebuilds from actual input");
        Ok(realCross.AddedCells == 1 && realCross.RemovedCells == 1, "real crossing writes only actual old/new cell diff");
        Ok(crossing.Membership.Version == 2 && crossing.Membership.BucketAdds == 2 && crossing.Membership.BucketRemoves == 1, "real crossing membership counters");
        Ok(CountCell(crossing.Membership, Coarse(0, 0)) == 0, "real crossing removes old cell 0");
        Ok(CountCell(crossing.Membership, Coarse(1, 0)) == 1, "real crossing adds actual cell 1");
        Ok(CountCell(crossing.Membership, Coarse(2, 0)) == 0, "real crossing does not register predicted/far cell 2");
        Ok(crossing.Backend.TryGetSnapshot(crossingEntity, out FatRegionSnapshot crossSnapshot), "crossing snapshot");
        Ok(crossSnapshot.RegisteredCells.Count == 1 && crossSnapshot.RegisteredCells[0] == Coarse(1, 0), "real crossing final G only actual cell 1");
        Ok(crossSnapshot.FatBounds.MinX >= 8.4 && crossSnapshot.FatBounds.MaxX <= 10.3, "real crossing resets local A not union history");
        Ok(realCross.ReservationInvalidated && crossing.Backend.RecheckCount == 1, "real crossing renews reservation");
        Ok(crossing.Backend.BodyBuildCount == 0, "real crossing no B build");

        A08Context stopContext = NewContext();
        EntityHandle stopEntity = Entity(1);
        FatRegionResult stopRegister = stopContext.Backend.Register(stopEntity, Pose(stopEntity, 7.25, 4), smallBox, Guaranteed(5, 0, 500, 1), 0);
        Ok(stopRegister.Outcome == FatRegionOutcome.Registered, "stop register");
        Ok(stopRegister.Reservation.DueTick == 100, "stop initial reservation 100");
        FatRegionResult moved45 = stopContext.Backend.ApplyActual(stopEntity, Pose(stopEntity, 7.475, 4, 2), smallBox, 45);
        Ok(moved45.Outcome == FatRegionOutcome.Retained, "45ms ordinary move stays in A");
        Ok(stopContext.Membership.Version == 1, "45ms move no bucket write");
        FatRegionResult stoppedAtDue = stopContext.Backend.ApplyActual(stopEntity, Pose(stopEntity, 7.475, 4, 3), smallBox, 100);
        Ok(stoppedAtDue.Outcome == FatRegionOutcome.Rechecked, "stopped entity due recheck keeps G");
        Ok(stoppedAtDue.AddedCells == 0 && stoppedAtDue.RemovedCells == 0, "stopped entity no bucket diff");
        Ok(stopContext.Membership.Version == 1 && stopContext.Membership.BucketAdds == 1 && stopContext.Membership.BucketRemoves == 0, "old reservation does not auto migrate bucket");
        Ok(CountCell(stopContext.Membership, Coarse(0, 0)) == 1 && CountCell(stopContext.Membership, Coarse(1, 0)) == 0, "stop keeps old G membership");

        A08Context forced = NewContext();
        EntityHandle forcedEntity = Entity(2);
        FatRegionResult forcedRegister = forced.Backend.Register(forcedEntity, Pose(forcedEntity, 3, 4), smallBox, Guaranteed(5, 0, 500, 1), 0);
        Ok(forcedRegister.Outcome == FatRegionOutcome.Registered, "forced register");
        FatReservation forcedOld = forcedRegister.Reservation;
        FatRegionResult invalidated = forced.Backend.InvalidateMotion(forcedEntity, 20);
        Ok(invalidated.Outcome == FatRegionOutcome.MotionInvalidated, "invalid motion outcome");
        Ok(invalidated.ReservationInvalidated && !forced.Backend.IsReservationCurrent(forcedOld), "invalidate makes old reservation stale");
        Ok(invalidated.Reservation.DueTick == 20, "invalidate demands immediate check");
        FatRegionResult forcedMove = forced.Backend.ApplyActual(forcedEntity, Pose(forcedEntity, 20.25, 4, 2), smallBox, 20);
        Ok(forcedMove.Outcome == FatRegionOutcome.Rebuilt, "forced displacement rebuilds actual target");
        Ok(forcedMove.AddedCells == 1 && forcedMove.RemovedCells == 1, "forced jump writes actual diff only");
        Ok(CountCell(forced.Membership, Coarse(0, 0)) == 0 && CountCell(forced.Membership, Coarse(1, 0)) == 0 && CountCell(forced.Membership, Coarse(2, 0)) == 1, "forced jump registers only target cell 2");
        Ok(forced.Backend.TryGetSnapshot(forcedEntity, out FatRegionSnapshot forcedSnapshot), "forced snapshot");
        Ok(forcedSnapshot.Plan is null, "forced invalidation cleared motion plan");
        Ok(forcedSnapshot.RegisteredCells.Count == 1 && forcedSnapshot.RegisteredCells[0] == Coarse(2, 0), "forced final G only target");
        Near(forcedSnapshot.FatBounds.MinX, 19.75, "forced local A minX");
        Near(forcedSnapshot.FatBounds.MaxX, 20.75, "forced local A maxX");
    }

    private static void M04ShapeAndOrientationInvalidation()
    {
        A08Context shapeContext = NewContext();
        EntityHandle shapeEntity = Entity(3);
        FatRegionResult shapeRegister = shapeContext.Backend.Register(shapeEntity, Pose(shapeEntity, 4, 4), smallBox, Guaranteed(0, 0, 500, 1), 0);
        Ok(shapeRegister.Outcome == FatRegionOutcome.Registered, "shape register");
        FatReservation shapeOld = shapeRegister.Reservation;
        ShapeConfig largeShape = new(ShapeKind.Box, new Position(0, 0, 0), new Position(8, 0.5, 0.5), 0, 0);
        FatRegionResult shapeMoved = shapeContext.Backend.ApplyActual(shapeEntity, Pose(shapeEntity, 4, 4, 2, 2), largeShape, 10);
        Ok(shapeMoved.Outcome == FatRegionOutcome.Rebuilt, "shape growth rebuilds G");
        Ok(shapeMoved.AddedCells == 2 && shapeMoved.RemovedCells == 0, "shape growth adds actual new cells only");
        Ok(!shapeContext.Backend.IsReservationCurrent(shapeOld), "shape growth invalidates old reservation");
        Ok(shapeContext.Backend.InvalidationCount == 1, "shape growth invalidates motion evidence");
        Ok(CountCell(shapeContext.Membership, Coarse(-1, 0)) == 1 && CountCell(shapeContext.Membership, Coarse(0, 0)) == 1 && CountCell(shapeContext.Membership, Coarse(1, 0)) == 1, "shape growth target cells present");
        Ok(CountCell(shapeContext.Membership, Coarse(2, 0)) == 0, "shape growth leaves unrelated cells empty");
        shapeContext.Backend.TryGetSnapshot(shapeEntity, out FatRegionSnapshot shapeSnapshot);
        Near(shapeSnapshot.FatBounds.MinX, -0.25, "shape growth A minX");
        Near(shapeSnapshot.FatBounds.MaxX, 8.25, "shape growth A maxX");
        Ok(shapeSnapshot.Plan is null, "shape growth clears plan");

        A08Context orientationContext = NewContext();
        EntityHandle orientationEntity = Entity(4);
        FatRegionResult orientationRegister = orientationContext.Backend.Register(orientationEntity, Pose(orientationEntity, 4, 4), smallBox, Guaranteed(0, 0, 500, 1), 0);
        Ok(orientationRegister.Outcome == FatRegionOutcome.Registered, "orientation register");
        FatReservation orientationOld = orientationRegister.Reservation;
        FatRegionResult orientationResult = orientationContext.Backend.ApplyActual(orientationEntity, Pose(orientationEntity, 4, 4, 2, 1, turned), smallBox, 10);
        Ok(orientationResult.Outcome == FatRegionOutcome.Rechecked, "orientation change rechecks within old G");
        Ok(orientationResult.AddedCells == 0 && orientationResult.RemovedCells == 0, "orientation change no bucket diff");
        Ok(orientationContext.Membership.Version == 1, "orientation change keeps membership version");
        Ok(!orientationContext.Backend.IsReservationCurrent(orientationOld), "orientation change invalidates old reservation");
        Ok(orientationContext.Backend.InvalidationCount == 1, "orientation change invalidates evidence");
        orientationContext.Backend.TryGetSnapshot(orientationEntity, out FatRegionSnapshot orientationSnapshot);
        Ok(orientationSnapshot.Plan is null, "orientation change clears plan");
        Ok(orientationContext.Backend.BodyBuildCount == 0, "orientation change does not build B");
    }

    private static void M05PredictedSecondActualThird()
    {
        A08Context context = NewContext();
        EntityHandle entity = Entity(5);
        Ok(context.Backend.Register(entity, Pose(entity, 7.25, 4), smallBox, null, 0).Outcome == FatRegionOutcome.Registered, "jump register");
        FatRegionResult prediction = context.Backend.ApplyMotion(entity, Guaranteed(10, 0, 500, 1), 0);
        Ok(prediction.Outcome == FatRegionOutcome.Truncated, "prediction to second cell is truncated not registered");
        Ok(prediction.Reservation.DueTick == 50, "prediction boundary due 50 ticks");
        Ok(context.Membership.Version == 1 && CountCell(context.Membership, Coarse(1, 0)) == 0, "predicted cell 1 never written");
        Ok(context.Backend.ApplyMotion(entity, Guaranteed(10, 0, 500, 1), 10).Outcome == FatRegionOutcome.Unchanged, "same prediction plan unchanged");
        Ok(context.Backend.InvalidateMotion(entity, 20).Outcome == FatRegionOutcome.MotionInvalidated, "jump invalidates old plan");
        FatRegionResult jump = context.Backend.ApplyActual(entity, Pose(entity, 20.25, 4, 2), smallBox, 20);
        Ok(jump.Outcome == FatRegionOutcome.Rebuilt, "jump actual rebuild");
        Ok(jump.AddedCells == 1 && jump.RemovedCells == 1, "jump diff adds target removes origin");
        Ok(jump.FatBoundsChanged && jump.ReservationInvalidated, "jump updates A and reservation");
        Ok(CountCell(context.Membership, Coarse(0, 0)) == 0, "jump removes old cell 0");
        Ok(CountCell(context.Membership, Coarse(1, 0)) == 0, "jump never registers predicted cell 1");
        Ok(CountCell(context.Membership, Coarse(2, 0)) == 1, "jump registers actual third cell 2");
        Ok(context.Membership.BucketAdds == 2 && context.Membership.BucketRemoves == 1 && context.Membership.Version == 2, "jump bucket counters");
        context.Backend.TryGetSnapshot(entity, out FatRegionSnapshot snapshot);
        Ok(snapshot.RegisteredCells.Count == 1 && snapshot.RegisteredCells[0] == Coarse(2, 0), "jump final G only actual cell 2");
    }

    private static void M05DiagonalZeroAxisAndMultiCrossReset()
    {
        A08Context diagonalContext = NewContext();
        EntityHandle diagonalEntity = Entity(0);
        Ok(diagonalContext.Backend.Register(diagonalEntity, Pose(diagonalEntity, 7.25, 7.25), smallBox, null, 0).Outcome == FatRegionOutcome.Registered, "diagonal register");
        FatRegionResult diagonal = diagonalContext.Backend.ApplyMotion(diagonalEntity, Guaranteed(5, 3, 500, 1), 0);
        Ok(diagonal.Outcome == FatRegionOutcome.Truncated, "diagonal prediction truncates both axes");
        Ok(diagonal.Reservation.DueTick == 100, "diagonal earliest boundary is x axis 100 ticks");
        Ok(WorldConventions.PointCell(diagonal.FatBounds.MaxX, 8.0) == 0, "diagonal maxX stays cell 0");
        Ok(WorldConventions.PointCell(diagonal.FatBounds.MaxZ, 8.0) == 0, "diagonal maxZ stays cell 0");
        Ok(diagonalContext.Membership.Version == 1 && CountCell(diagonalContext.Membership, Coarse(1, 0)) == 0 && CountCell(diagonalContext.Membership, Coarse(0, 1)) == 0, "diagonal writes no predicted cells");

        A08Context zeroContext = NewContext();
        EntityHandle zeroEntity = Entity(1);
        Ok(zeroContext.Backend.Register(zeroEntity, Pose(zeroEntity, 3, 7.25), smallBox, null, 0).Outcome == FatRegionOutcome.Registered, "zero axis register");
        FatRegionResult zeroMove = zeroContext.Backend.ApplyMotion(zeroEntity, Guaranteed(0, 5, 500, 1), 0);
        Ok(zeroMove.Outcome == FatRegionOutcome.Truncated, "zero x velocity prediction works");
        Ok(zeroMove.Reservation.DueTick == 100, "zero x velocity uses z boundary time");
        Ok(zeroMove.FatBounds.MaxZ < 8.0 && zeroMove.FatBounds.MaxZ > 7.99, "zero x velocity truncates z only");
        FatRegionResult still = zeroContext.Backend.ApplyMotion(zeroEntity, Guaranteed(0, 0, 500, 2), 0);
        Ok(still.Outcome == FatRegionOutcome.Contained, "zero velocity contained");
        Ok(still.Reservation.DueTick == 200, "zero velocity due horizon");

        A08Context crossContext = NewContext();
        EntityHandle crossEntity = Entity(2);
        Ok(crossContext.Backend.Register(crossEntity, Pose(crossEntity, 3, 4), smallBox, null, 0).Outcome == FatRegionOutcome.Registered, "multi cross register");
        double[] xs = [10.0, 18.0, 3.0];
        int[] cells = [1, 2, 0];
        for (int i = 0; i < xs.Length; i++)
        {
            FatRegionResult step = crossContext.Backend.ApplyActual(crossEntity, Pose(crossEntity, xs[i], 4, i + 2), smallBox, i + 1);
            Ok(step.Outcome == FatRegionOutcome.Rebuilt, "multi cross rebuild");
            Ok(step.AddedCells == 1 && step.RemovedCells == 1, "multi cross writes one remove and one add");
            crossContext.Backend.TryGetSnapshot(crossEntity, out FatRegionSnapshot snapshot);
            Ok(snapshot.RegisteredCells.Count == 1 && snapshot.RegisteredCells[0] == Coarse(cells[i], 0), "multi cross only current cell");
            Near(snapshot.FatBounds.MaxX - snapshot.FatBounds.MinX, 1.0, "multi cross A resets to local width");
            Near(snapshot.FatBounds.MinX, xs[i] - 0.5, "multi cross local A min");
            Near(snapshot.FatBounds.MaxX, xs[i] + 0.5, "multi cross local A max");
        }
        Ok(crossContext.Membership.Version == 4 && crossContext.Membership.BucketAdds == 4 && crossContext.Membership.BucketRemoves == 3, "multi cross counters");
        Ok(crossContext.Backend.RebuildCount == 3 && crossContext.Backend.BodyBuildCount == 0, "multi cross rebuild count and zero B build");
    }

    private static void RemovalAndGenerationReuse()
    {
        A08Context context = NewContext();
        EntityHandle first = Entity(0, 1);
        Ok(context.Backend.Register(first, Pose(first, 3, 4), smallBox, null, 0).Outcome == FatRegionOutcome.Registered, "remove register gen1");
        FatReservation firstReservation = default;
        context.Backend.TryGetReservation(first, out firstReservation);
        EntityHandle second = Entity(0, 2);
        FatRegionResult conflict = context.Backend.Register(second, Pose(second, 3, 4), smallBox, null, 0);
        Ok(conflict.Outcome == FatRegionOutcome.MembershipRejected, "same slot new generation conflicts while old active");
        Ok(context.Backend.TrackedEntityCount == 1 && CountCell(context.Membership, Coarse(0, 0)) == 1, "conflict leaves old generation intact");
        FatRegionResult removed = context.Backend.Remove(first);
        Ok(removed.Outcome == FatRegionOutcome.Removed, "remove outcome");
        Ok(removed.RemovedCells == 1 && !context.Backend.TryGetSnapshot(first, out _), "remove clears record and membership");
        Ok(!context.Backend.IsReservationCurrent(firstReservation), "remove invalidates reservation");
        Ok(CountCell(context.Membership, Coarse(0, 0)) == 0 && context.Membership.EntityCount == 0, "remove empties bucket");
        Ok(context.Backend.Remove(first).Outcome == FatRegionOutcome.NotRegistered, "double remove rejected");
        FatRegionResult reused = context.Backend.Register(second, Pose(second, 4, 4), smallBox, null, 5);
        Ok(reused.Outcome == FatRegionOutcome.Registered, "same slot new generation registers after remove");
        Ok(CountCell(context.Membership, Coarse(0, 0)) == 1 && CountCell(context.Membership, Coarse(1, 0)) == 0, "new generation occupies own cell");
        Ok(context.Backend.TrackedEntityCount == 1 && context.Backend.RemovedCount == 1, "reuse tracked counts");
        Ok(context.Backend.ApplyActual(first, Pose(first, 4, 5, 9), smallBox, 6).Outcome == FatRegionOutcome.NotRegistered, "old generation cannot update new generation");
        Ok(context.Backend.InvalidateMotion(first, 6).Outcome == FatRegionOutcome.NotRegistered, "old generation cannot invalidate new generation");
        Ok(context.Backend.TryGetSnapshot(second, out FatRegionSnapshot reuseSnapshot) && reuseSnapshot.Entity == second, "new generation snapshot intact");
        Ok(CountCell(context.Membership, Coarse(0, 0)) == 1, "old generation cannot disturb new membership");
    }

    private static void RejectionsAndInputValidation()
    {
        Throws<ArgumentOutOfRangeException>(() => new FatRegionSettings(IndexLayer.Static, 8, 0.25, 1000, 200), "settings rejects static layer");
        Throws<ArgumentOutOfRangeException>(() => new FatRegionSettings(IndexLayer.Coarse, 0, 0.25, 1000, 200), "settings rejects zero width");
        Throws<ArgumentOutOfRangeException>(() => new FatRegionSettings(IndexLayer.Coarse, 8, -0.1, 1000, 200), "settings rejects negative margin");
        Throws<ArgumentOutOfRangeException>(() => new FatRegionSettings(IndexLayer.Coarse, 8, 0.25, 0, 200), "settings rejects zero tick rate");
        Throws<ArgumentOutOfRangeException>(() => new FatRegionSettings(IndexLayer.Coarse, 8, 0.25, 1000, 0), "settings rejects zero horizon");
        FatRegionSettings settings = new(IndexLayer.Coarse, 8, 0.25, 1000, 200);
        Throws<ArgumentException>(() => new FatRegionBackend(world, new CellMembershipIndex(new WorldSession(9, 1)), new OnDemandGeometry(), settings), "backend rejects foreign membership");
        A08Context context = NewContext();
        EntityHandle entity = Entity(6);
        Ok(context.Backend.ApplyMotion(entity, Guaranteed(1, 0, 100, 1), 0).Outcome == FatRegionOutcome.NotRegistered, "unregistered motion rejected");
        Ok(context.Backend.ApplyActual(entity, Pose(entity, 1, 1), smallBox, 0).Outcome == FatRegionOutcome.NotRegistered, "unregistered actual rejected");
        Ok(context.Backend.InvalidateMotion(entity, 0).Outcome == FatRegionOutcome.NotRegistered, "unregistered invalidate rejected");
        Ok(context.Backend.Remove(entity).Outcome == FatRegionOutcome.NotRegistered, "unregistered remove rejected");
        Ok(context.Backend.Register(entity, Pose(entity, 3, 4), smallBox, null, 0).Outcome == FatRegionOutcome.Registered, "validation entity registered");
        Ok(context.Backend.ApplyMotion(entity, new MotionPlan(new Position(1, 0, 0), -1, 1, MotionTrust.GuaranteedLinear), 0).Outcome == FatRegionOutcome.InvalidInput, "negative plan expiry rejected");
        Ok(context.Backend.ApplyMotion(entity, new MotionPlan(new Position(1, 0, 0), 100, -1, MotionTrust.GuaranteedLinear), 0).Outcome == FatRegionOutcome.InvalidInput, "negative revision rejected");
        Ok(context.Backend.ApplyMotion(entity, Guaranteed(1, 0, 100, 1), -1).Outcome == FatRegionOutcome.InvalidInput, "negative tick rejected");
        Rotation zero = new(0, 0, 0, 0);
        Ok(context.Backend.ApplyActual(entity, Pose(entity, 3, 4, 1, 1, zero), smallBox, 1).Outcome == FatRegionOutcome.InvalidInput, "zero orientation rejected");
        Ok(context.Backend.InvalidateMotion(new EntityHandle(world, -1, 1), 1).Outcome == FatRegionOutcome.InvalidHandle, "invalid handle invalidate");
        Ok(context.Backend.Remove(new EntityHandle(new WorldSession(9, 1), 6, 1)).Outcome == FatRegionOutcome.InvalidHandle, "wrong world remove");
        Ok(!context.Backend.TryGetSnapshot(new EntityHandle(world, -1, 1), out _), "invalid snapshot returns false");
        Ok(!context.Backend.TryGetReservation(Entity(9), out _), "unregistered reservation returns false");
        Ok(!context.Backend.IsReservationCurrent(default), "default reservation never current");
        MotionPlan instant = new(new Position(1, 0, 0), 500, 1, MotionTrust.InstantaneousOnly);
        FatRegionResult unproven = context.Backend.ApplyMotion(entity, instant, 0);
        Ok(unproven.Outcome == FatRegionOutcome.NoGuaranteedMotion, "instantaneous motion does not predict");
        Ok(unproven.Reservation.DueTick == 0 && !unproven.FatBoundsChanged && unproven.AddedCells == 0 && unproven.RemovedCells == 0, "unproven motion immediate check no expansion");
        FatRegionResult expired = context.Backend.ApplyMotion(entity, Guaranteed(5, 0, 0, 2), 5);
        Ok(expired.Outcome == FatRegionOutcome.NoGuaranteedMotion && expired.Reservation.DueTick == 5, "expired guaranteed plan no prediction");
    }

    /// <summary>自测用的轻量上下文，持有 A06 索引、A05 几何与共享 A08 后端。</summary>
    private sealed class A08Context
    {
        public A08Context(CellMembershipIndex membership, OnDemandGeometry geometry, FatRegionBackend backend)
        {
            Membership = membership;
            Geometry = geometry;
            Backend = backend;
        }

        public CellMembershipIndex Membership { get; }
        public OnDemandGeometry Geometry { get; }
        public FatRegionBackend Backend { get; }
    }
}
