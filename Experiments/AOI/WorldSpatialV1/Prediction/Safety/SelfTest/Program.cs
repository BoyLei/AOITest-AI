using System;
using System.Collections.Generic;
using WorldSpatial.V1.Contracts;
using WorldSpatial.V1.DynamicBackend.FatRegion;
using WorldSpatial.V1.Geometry;
using WorldSpatial.V1.Membership.Delta;
using WorldSpatial.V1.MovementInput;
using WorldSpatial.V1.Ports;
using WorldSpatial.V1.Prediction.Boundaries;
using WorldSpatial.V1.Prediction.Safety;

/// <summary>作者的 A10 可信安全时段正反自测：覆盖 M02/M04 窗口内零判断、失效重核、保守截至时刻与旧代隔离；不替代独立测试。</summary>
internal static class Program
{
    private static readonly WorldSession world = new WorldSession(11, 7);
    private static readonly ShapeConfig unitBox = new ShapeConfig(ShapeKind.Box, default, new Position(1, 1, 1), 0, 0);
    private static int checks;

    /// <summary>单个自测夹具上下文：真实 A03 输入存储、A06 成员索引、A05 几何、A08 动态后端与 A10 协调器。</summary>
    private sealed class Context
    {
        public Context(
            WorldSession owner,
            double cellWidth,
            double margin,
            long ticksPerSecond,
            long predictionLimit,
            IndexLayer layer,
            RegionLimits? regions = null)
        {
            Membership = new CellMembershipIndex(owner);
            Geometry = new OnDemandGeometry();
            Settings = new FatRegionSettings(layer, cellWidth, margin, ticksPerSecond, predictionLimit);
            Backend = new FatRegionBackend(owner, Membership, Geometry, Settings);
            Movement = new MovementInputStore(owner, 32);
            Book = new SafetyWindowBook(owner, Movement, Backend, regions ?? RegionLimits.None);
        }

        public CellMembershipIndex Membership { get; }

        public OnDemandGeometry Geometry { get; }

        public FatRegionSettings Settings { get; }

        public FatRegionBackend Backend { get; }

        public MovementInputStore Movement { get; }

        public SafetyWindowBook Book { get; }
    }

    private static void Expect(bool condition, string label)
    {
        if (!condition)
        {
            throw new InvalidOperationException("FAIL " + label);
        }

        checks++;
    }

    private static void ExpectThrows<TException>(Action action, string label)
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

        throw new InvalidOperationException("FAIL expected " + typeof(TException).Name + " " + label);
    }

    private static MotionPlan Plan(Position velocity, long revision, long validUntil = 10000)
    {
        return new MotionPlan(velocity, validUntil, revision, MotionTrust.GuaranteedLinear);
    }

    private static EntityHandle CreateRegistered(
        Context context,
        long entityId,
        Position position,
        ShapeConfig shape,
        MotionPlan? plan,
        Rotation? orientation = null)
    {
        EntityHandle handle = context.Movement.Create(entityId, position, shape);
        Expect(handle != default, "create entity " + entityId);
        if (plan.HasValue)
        {
            Expect(context.Movement.SetMotion(handle, plan.Value) == WriteStatus.Queued, "set motion " + entityId);
        }

        context.Movement.Commit();
        RealPose pose = new RealPose(handle, position, orientation ?? Rotation.Identity, 1, 1);
        FatRegionResult registered = context.Backend.Register(handle, pose, shape, plan, 0);
        Expect(registered.Outcome == FatRegionOutcome.Registered, "register entity " + entityId);
        return handle;
    }

    private static void ValidateInputsAndUnregistered()
    {
        Context context = new Context(world, 8.0, 0, 1000, 1000, IndexLayer.Coarse);
        Context other = new Context(new WorldSession(99, 7), 8.0, 0, 1000, 1000, IndexLayer.Coarse);
        ExpectThrows<ArgumentOutOfRangeException>(() => new SafetyWindowBook(default, context.Movement, context.Backend, RegionLimits.None), "zero owner");
        ExpectThrows<ArgumentNullException>(() => new SafetyWindowBook(world, null!, context.Backend, RegionLimits.None), "null movement");
        ExpectThrows<ArgumentNullException>(() => new SafetyWindowBook(world, context.Movement, null!, RegionLimits.None), "null backend");
        ExpectThrows<ArgumentException>(() => new SafetyWindowBook(world, context.Movement, other.Backend, RegionLimits.None), "foreign backend");
        ExpectThrows<ArgumentOutOfRangeException>(() => new SafetyWindowBook(world, context.Movement, context.Backend, new RegionLimits(-1, 2, 3)), "negative region");
        SafetyWindowBook book = context.Book;
        Expect(book.Owner == world && book.CertificateCount == 0 && book.BoundaryPredictionCount == 0, "book init");

        EntityHandle foreign = new EntityHandle(new WorldSession(99, 7), 0, 1);
        Expect(book.IssueCertificate(foreign, 0).Status == SafetyIssueStatus.InvalidHandle, "issue foreign handle");
        Expect(book.ApplyOrdinarySample(foreign, new Position(1, 1, 1), 0).Status == SafetySampleStatus.InvalidHandle, "sample foreign handle");
        Expect(book.RevokeCertificate(foreign) == false, "revoke foreign");
        Expect(book.NotifyInvalidation(foreign, 0).Status == SafetyOperationStatus.InvalidHandle, "invalidate foreign");

        EntityHandle unregistered = context.Movement.Create(1, new Position(4, 0, 4), unitBox);
        context.Movement.Commit();
        Expect(book.IssueCertificate(unregistered, 0).Status == SafetyIssueStatus.NotRegistered, "issue unregistered");
        Expect(book.IssueCertificate(unregistered, -1).Status == SafetyIssueStatus.InvalidInput, "issue negative now");
        SafetySampleResult rejected = book.ApplyOrdinarySample(unregistered, new Position(5, 0, 4), 10);
        Expect(rejected.Status == SafetySampleStatus.RecheckRejected && !rejected.PosePublished, "unregistered sample rejected");
        Expect(context.Movement.TryGetPublished(unregistered, out EntitySnapshot still) && still.Position == new Position(4, 0, 4), "rejected sample not published");
        Expect(book.RejectedSampleCount == 1, "rejected counter");

        Expect(book.ApplyOrdinarySample(unregistered, new Position(double.NaN, 0, 0), 0).Status == SafetySampleStatus.InvalidInput, "nan sample");
        Expect(book.ApplyOrdinarySample(unregistered, new Position(1, 0, 0), -1).Status == SafetySampleStatus.InvalidInput, "negative sample tick");

        EntityHandle noPlan = CreateRegistered(context, 2, new Position(4, 0, 4), unitBox, null);
        Expect(book.IssueCertificate(noPlan, 0).Status == SafetyIssueStatus.Unproven, "no plan unproven");
        SafetySampleResult conservative = book.ApplyOrdinarySample(noPlan, new Position(4.02, 0, 4), 20);
        Expect(conservative.Status == SafetySampleStatus.RecheckedPoseWritten && conservative.PosePublished, "no plan conservative sample");
        Expect(conservative.Certificate == default, "no plan no certificate");
        Expect(context.Movement.TryGetPublished(noPlan, out EntitySnapshot moved) && moved.Position == new Position(4.02, 0, 4) && !moved.HasMotionPlan, "no plan published cleared");

        EntityHandle pending = CreateRegistered(context, 3, new Position(4, 0, 4), unitBox, Plan(new Position(2, 0, 0), 1));
        Expect(context.Movement.SetPosition(pending, new Position(4.01, 0, 4)) == WriteStatus.Queued, "stage pending sample");
        Expect(book.IssueCertificate(pending, 0).Status == SafetyIssueStatus.Conflict, "pending changes conflict");
        context.Movement.AbortPending();
        Expect(!context.Movement.TryGetPending(pending, out _), "pending cleared by abort");
        Expect(context.Movement.TryGetPublished(pending, out EntitySnapshot pendingPublished) && pendingPublished.Position == new Position(4, 0, 4), "published restored after abort");
        Expect(context.Backend.TryGetSnapshot(pending, out FatRegionSnapshot pendingRegion), "pending region exists");
        if (context.Backend.TryGetSnapshot(pending, out FatRegionSnapshot pendingRegion2) && context.Movement.TryGetPublished(pending, out EntitySnapshot pendingPublished2))
        {
            Expect(pendingRegion2.Pose.Position == pendingPublished2.Position && pendingRegion2.Pose.PoseVersion == pendingPublished2.PoseVersion &&
                pendingRegion2.Pose.ShapeVersion == pendingPublished2.ShapeVersion && pendingRegion2.Shape == pendingPublished2.Shape && pendingRegion2.Plan.HasValue,
                "abort snapshots match debug " + pendingRegion2.Pose.PoseVersion + "/" + pendingPublished2.PoseVersion + " plan=" + pendingRegion2.Plan.HasValue);
        }
        SafetyIssueResult issued = book.IssueCertificate(pending, 0);
        Expect(issued.Status == SafetyIssueStatus.Issued && issued.Certificate.Entity == pending, "issue after abort status=" + issued.Status);
        Expect(book.RevokeCertificate(pending) && book.CertificateCount == 0, "revoke explicit");
        Expect(book.RevokeCertificate(pending) == false, "revoke second false");
    }

    private static void WindowZeroChecksAndAttributeSync()
    {
        Context context = new Context(world, 8.0, 0, 1000, 1000, IndexLayer.Coarse);
        MotionPlan plan = Plan(new Position(2, 0, 0), 1);
        EntityHandle handle = CreateRegistered(context, 10, new Position(4, 0, 4), unitBox, plan);
        SafetyIssueResult issued = context.Book.IssueCertificate(handle, 0);
        Expect(issued.Status == SafetyIssueStatus.Issued, "window issue");
        SafetyCertificate certificate = issued.Certificate;
        Expect(certificate.Entity == handle && certificate.IssuedTick == 0 && certificate.ExpiresTick == 1000 && certificate.EffectiveHorizonTicks == 1000, "window expiry world limit");
        Expect(certificate.Plan == plan && certificate.MotionRevision == 1 && certificate.VelocityPerSecond == new Position(2, 0, 0), "certificate plan copy");
        Expect(certificate.StartPosition == new Position(4, 0, 4) && certificate.Orientation == Rotation.Identity && certificate.Shape == unitBox, "certificate pose copy");
        Expect(Math.Abs(certificate.Sweep.MinX - 3.5) < 1e-9 && Math.Abs(certificate.Sweep.MaxX - 6.5) < 1e-9, "certificate A09 sweep");
        Expect(context.Book.BoundaryPredictionCount == 1, "one boundary prediction on issue");

        long rechecks = context.Backend.RecheckCount;
        long rebuilds = context.Backend.RebuildCount;
        long expansions = context.Backend.ExpansionCount;
        long truncations = context.Backend.TruncationCount;
        long invalidations = context.Backend.InvalidationCount;
        long bodyBuilds = context.Backend.BodyBuildCount;
        long registrationScalars = context.Backend.RegistrationScalarCount;
        long membershipVersion = context.Membership.Version;
        long bucketAdds = context.Membership.BucketAdds;
        long bucketRemoves = context.Membership.BucketRemoves;
        long bucketVisits = context.Membership.BucketVisits;

        int[] ticks = [16, 33, 50, 75, 100, 150, 200, 250, 300];
        for (int i = 0; i < ticks.Length; i++)
        {
            long tick = ticks[i];
            Position position = new Position(4 + 2.0 * tick / 1000.0, 0, 4);
            SafetySampleResult sample = context.Book.ApplyOrdinarySample(handle, position, tick);
            Expect(sample.Status == SafetySampleStatus.PoseOnly && sample.PosePublished, "pose only sample " + tick);
            Expect(sample.Certificate == certificate && sample.PublishedPosition == position, "pose only keeps certificate " + tick);
            Expect(context.Movement.TryGetPublished(handle, out EntitySnapshot snapshot), "published after sample " + tick);
            Expect(snapshot.Position == position && snapshot.PoseVersion == 2 + i, "authoritative coordinate updated " + tick);
            Expect(context.Book.PoseOnlySampleCount == i + 1, "pose only counter " + tick);
            Expect(context.Book.BoundaryPredictionCount == 1, "no prediction in window " + tick);
            Expect(context.Book.CertificateCount == 1, "certificate count in window " + tick);
            Expect(context.Backend.RecheckCount == rechecks && context.Backend.RebuildCount == rebuilds, "no A08 recheck/rebuild " + tick);
            Expect(context.Backend.ExpansionCount == expansions && context.Backend.TruncationCount == truncations, "no A08 expansion/truncation " + tick);
            Expect(context.Backend.InvalidationCount == invalidations && context.Backend.BodyBuildCount == bodyBuilds, "no invalidation or B build " + tick);
            Expect(context.Backend.RegistrationScalarCount == registrationScalars, "no registration geometry recompute " + tick);
            Expect(context.Membership.Version == membershipVersion && context.Membership.BucketAdds == bucketAdds &&
                context.Membership.BucketRemoves == bucketRemoves && context.Membership.BucketVisits == bucketVisits, "no G check or bucket write " + tick);
        }

        SafetySyncResult sync = context.Book.NotifyOrdinaryAttributeSync(handle, 150);
        Expect(sync.Status == SafetySyncStatus.Retained && sync.Certificate == certificate, "attribute sync retains certificate");
        Expect(context.Book.PoseOnlySampleCount == ticks.Length && context.Book.BoundaryPredictionCount == 1, "attribute sync no counters");
        Expect(context.Backend.RecheckCount == 0 && context.Backend.BodyBuildCount == 0 && context.Membership.BucketVisits == bucketVisits, "attribute sync zero checks");

        SafetySyncResult expiredSync = context.Book.NotifyOrdinaryAttributeSync(handle, 1000);
        Expect(expiredSync.Status == SafetySyncStatus.RecheckRequired && context.Book.CertificateCount == 0, "attribute sync at expiry revokes");
        Expect(!context.Book.TryGetCertificate(handle, out _) && context.Book.BoundaryPredictionCount == 1, "expiry sync no prediction");
        Expect(context.Book.NotifyOrdinaryAttributeSync(handle, 1000).Status == SafetySyncStatus.NoCertificate, "sync no certificate");
        Expect(context.Book.NotifyOrdinaryAttributeSync(handle, -1).Status == SafetySyncStatus.InvalidInput, "sync negative");
    }

    private static void ConservativeBoundary499And79()
    {
        Context c499 = new Context(world, 1.0, 0, 1000, 2000, IndexLayer.Fine, new RegionLimits(500, long.MaxValue, long.MaxValue));
        double justFaster = 2000000000.0 / 1999999999.0;
        MotionPlan plan499 = Plan(new Position(justFaster, 0, 0), 1, 100000);
        EntityHandle h499 = CreateRegistered(c499, 20, new Position(0, 0, 0), unitBox, plan499);
        SafetyIssueResult issue499 = c499.Book.IssueCertificate(h499, 0);
        Expect(issue499.Status == SafetyIssueStatus.Issued && issue499.Certificate.ExpiresTick == 499 && issue499.Certificate.EffectiveHorizonTicks == 499,
            "A09 conservative 499 expiry");
        Expect(issue499.Certificate.Sweep.MaxX < 1.0, "499 sweep stays inside registered edge");
        long rechecksBefore = 0;
        SafetySampleResult tick498 = c499.Book.ApplyOrdinarySample(h499, new Position(justFaster * 0.498, 0, 0), 498);
        Expect(tick498.Status == SafetySampleStatus.PoseOnly && tick498.PosePublished, "499 tick 498 still pose only");
        Expect(c499.Backend.RecheckCount == rechecksBefore && c499.Book.BoundaryPredictionCount == 1, "499 tick 498 zero checks");
        SafetySampleResult tick499 = c499.Book.ApplyOrdinarySample(h499, new Position(justFaster * 0.499, 0, 0), 499);
        Expect(tick499.Status == SafetySampleStatus.RecheckedPoseWritten && tick499.PosePublished, "499 expiry tick rechecked");
        Expect(tick499.Certificate == default && !c499.Book.TryGetCertificate(h499, out _), "499 no extended certificate at boundary");
        Expect(c499.Backend.RecheckCount > rechecksBefore, "499 boundary triggers A08 recheck");
        Expect(c499.Movement.TryGetPublished(h499, out EntitySnapshot snap499) && Math.Abs(snap499.Position.X - justFaster * 0.499) < 1e-12, "499 boundary published after recheck");
        long rebuildsBefore = c499.Backend.RebuildCount;
        SafetySampleResult tick500 = c499.Book.ApplyOrdinarySample(h499, new Position(justFaster * 0.5, 0, 0), 500);
        Expect(tick500.Status == SafetySampleStatus.RecheckedPoseWritten && tick500.PosePublished, "499 next tick conservative");
        Expect(c499.Backend.RebuildCount > rebuildsBefore, "499 next tick rebuilds actual coverage");
        Expect(c499.Movement.TryGetPublished(h499, out EntitySnapshot snap500) && !snap500.HasMotionPlan, "499 old plan cleared after deviation boundary");

        Context c79 = new Context(world, 8.0, 0, 1000, 200, IndexLayer.Coarse, new RegionLimits(100, long.MaxValue, long.MaxValue));
        ShapeConfig narrowBox = new ShapeConfig(ShapeKind.Box, default, new Position(0.8, 1, 1), 0, 0);
        MotionPlan plan79 = Plan(new Position(5, 0, 0), 1, 100000);
        EntityHandle h79 = CreateRegistered(c79, 21, new Position(7.2, 0, 0), narrowBox, plan79);
        SafetyIssueResult issue79 = c79.Book.IssueCertificate(h79, 0);
        Expect(issue79.Status == SafetyIssueStatus.Issued && issue79.Certificate.ExpiresTick == 79 && issue79.Certificate.EffectiveHorizonTicks == 79,
            "A09 conservative 79 expiry");
        Expect(issue79.Certificate.Sweep.MaxX < 8.0, "79 sweep stays inside registered edge");
        SafetySampleResult tick78 = c79.Book.ApplyOrdinarySample(h79, new Position(7.2 + 5.0 * 0.078, 0, 0), 78);
        Expect(tick78.Status == SafetySampleStatus.PoseOnly && tick78.PosePublished, "79 tick 78 pose only");
        long recheck79 = c79.Backend.RecheckCount;
        SafetySampleResult tick79 = c79.Book.ApplyOrdinarySample(h79, new Position(7.2 + 5.0 * 0.079, 0, 0), 79);
        Expect(tick79.Status != SafetySampleStatus.PoseOnly && tick79.PosePublished, "79 expiry tick rechecked before publish");
        Expect(c79.Backend.RecheckCount > recheck79, "79 boundary A08 recheck");
        Expect(c79.Movement.TryGetPublished(h79, out EntitySnapshot snap79) && Math.Abs(snap79.Position.X - (7.2 + 5.0 * 0.079)) < 1e-12, "79 boundary published");
        if (tick79.Status == SafetySampleStatus.RecheckedAndReissued)
        {
            Expect(tick79.Certificate.ExpiresTick > 79, "79 reissued expiry moves forward");
        }
    }

    private static void TurnShapeForcedAndInvalidation()
    {
        Context context = new Context(world, 8.0, 0, 1000, 1000, IndexLayer.Coarse);
        EntityHandle turned = CreateRegistered(context, 30, new Position(4, 0, 4), unitBox, Plan(new Position(2, 0, 0), 1));
        SafetyIssueResult oldTurnCert = context.Book.IssueCertificate(turned, 0);
        Expect(oldTurnCert.Status == SafetyIssueStatus.Issued, "turn setup");
        SafetySyncResult sync = context.Book.NotifyOrdinaryAttributeSync(turned, 50);
        Expect(sync.Status == SafetySyncStatus.Retained && sync.Certificate == oldTurnCert.Certificate, "attribute sync before turn");
        double quarter = Math.Sqrt(0.5);
        Rotation turnedOrientation = new Rotation(0, quarter, 0, quarter);
        long invalidationsBefore = context.Backend.InvalidationCount;
        SafetyOperationResult turn = context.Book.ApplyOrientationChange(turned, turnedOrientation, 100);
        Expect(turn.Status == SafetyOperationStatus.AppliedNoWindow && turn.Certificate == default, "turn applied no window");
        Expect(!context.Book.TryGetCertificate(turned, out _) && context.Book.CertificateCount == 0, "turn revokes certificate");
        Expect(context.Backend.InvalidationCount > invalidationsBefore, "turn invalidates A08 motion evidence");
        Expect(context.Movement.TryGetPublished(turned, out EntitySnapshot turnSnap) &&
            turnSnap.Orientation == turnedOrientation && !turnSnap.HasMotionPlan && turnSnap.Position == new Position(4, 0, 4), "turn published without old plan");
        Expect(context.Backend.TryGetSnapshot(turned, out FatRegionSnapshot turnRegion) && turnRegion.Plan is null, "turn backend plan cleared");
        Expect(context.Book.IssueCertificate(turned, 100).Status == SafetyIssueStatus.Unproven, "turn cannot reuse old proof");
        MotionPlan newPlan = Plan(new Position(2, 0, 0), 2);
        SafetyOperationResult reissued = context.Book.ApplyMotionChange(turned, newPlan, 110);
        Expect(reissued.Status == SafetyOperationStatus.Reissued && reissued.Certificate.Plan == newPlan, "new plan reissues certificate");
        Expect(reissued.Certificate.ExpiresTick > 110 && reissued.Certificate.StartPosition == new Position(4, 0, 4), "new certificate bound to new start");
        SafetySampleResult newMotionSample = context.Book.ApplyOrdinarySample(turned, new Position(4 + 2.0 * 10 / 1000.0, 0, 4), 120);
        Expect(newMotionSample.Status == SafetySampleStatus.PoseOnly && newMotionSample.Certificate == reissued.Certificate, "new proof supports pose only");

        EntityHandle shaped = CreateRegistered(context, 31, new Position(4, 0, 4), unitBox, Plan(new Position(2, 0, 0), 1));
        Expect(context.Book.IssueCertificate(shaped, 0).Status == SafetyIssueStatus.Issued, "shape setup");
        ShapeConfig grown = new ShapeConfig(ShapeKind.Box, default, new Position(3, 1, 1), 0, 0);
        long shapeInvalidations = context.Backend.InvalidationCount;
        long shapeRechecks = context.Backend.RecheckCount;
        SafetyOperationResult shapeResult = context.Book.ApplyShapeChange(shaped, grown, 100);
        Expect(shapeResult.Status == SafetyOperationStatus.AppliedNoWindow && !context.Book.TryGetCertificate(shaped, out _), "shape change revokes certificate");
        Expect(context.Backend.InvalidationCount > shapeInvalidations && context.Backend.RecheckCount > shapeRechecks, "shape change rechecks and invalidates");
        Expect(context.Movement.TryGetPublished(shaped, out EntitySnapshot shapeSnap) &&
            shapeSnap.Shape == grown && shapeSnap.ShapeVersion == 2 && !shapeSnap.HasMotionPlan, "shape published after recheck");
        Expect(context.Backend.TryGetSnapshot(shaped, out FatRegionSnapshot shapeRegion) &&
            shapeRegion.Shape == grown && shapeRegion.Pose.ShapeVersion == 2 && shapeRegion.Plan is null, "shape backend agrees");
        Expect(context.Book.IssueCertificate(shaped, 100).Status == SafetyIssueStatus.Unproven, "shape cannot reuse old proof");

        EntityHandle forced = CreateRegistered(context, 32, new Position(4, 0, 4), unitBox, Plan(new Position(2, 0, 0), 1));
        Expect(context.Book.IssueCertificate(forced, 0).Status == SafetyIssueStatus.Issued, "forced setup");
        long rebuildsBefore = context.Backend.RebuildCount;
        long expansionsBefore = context.Backend.ExpansionCount;
        long invalidationsBeforeForced = context.Backend.InvalidationCount;
        SafetySampleResult forceResult = context.Book.ApplyForcedDisplacement(forced, new Position(8.5, 0, 4), 100);
        Expect(forceResult.Status == SafetySampleStatus.RecheckedPoseWritten && forceResult.PosePublished, "forced displacement rechecked and published");
        Expect(forceResult.PublishedPosition == new Position(8.5, 0, 4) && forceResult.Certificate == default, "forced result fields");
        Expect(context.Backend.RebuildCount > rebuildsBefore, "forced displacement rebuilds coverage before publish");
        Expect(context.Movement.TryGetPublished(forced, out EntitySnapshot forceSnap) &&
            forceSnap.Position == new Position(8.5, 0, 4) && !forceSnap.HasMotionPlan, "forced position published without old plan");
        Expect(!context.Book.TryGetCertificate(forced, out _), "forced revokes certificate");
        Expect(context.Backend.InvalidationCount > invalidationsBeforeForced, "forced invalidates old plan before reschedule");
        Expect(context.Backend.TryGetSnapshot(forced, out FatRegionSnapshot forceRegion) &&
            forceRegion.RegisteredCells.Count > 0 && forceRegion.Plan is null, "forced backend updated");
        Expect(Math.Abs(forceRegion.FatBounds.MaxX - 9.0) < 1e-9 && context.Backend.ExpansionCount == expansionsBefore &&
            forceRegion.Reservation.DueTick == 100, "forced old plan never reschedules or expands A");

        EntityHandle liveOnly = context.Movement.Create(33, new Position(4, 0, 4), unitBox);
        context.Movement.Commit();
        SafetySampleResult rejectedForce = context.Book.ApplyForcedDisplacement(liveOnly, new Position(5, 0, 4), 100);
        Expect(rejectedForce.Status == SafetySampleStatus.RecheckRejected && !rejectedForce.PosePublished, "forced unregistered rejected");
        Expect(context.Movement.TryGetPublished(liveOnly, out EntitySnapshot unchanged) && unchanged.Position == new Position(4, 0, 4), "rejected forced not published");

        EntityHandle revokedBackend = CreateRegistered(context, 37, new Position(4, 0, 4), unitBox, Plan(new Position(2, 0, 0), 1));
        Expect(context.Book.IssueCertificate(revokedBackend, 0).Status == SafetyIssueStatus.Issued, "failure setup certificate");
        Expect(context.Backend.Remove(revokedBackend).Outcome == FatRegionOutcome.Removed, "external backend removal");
        SafetySampleResult rejectedWithCertificate = context.Book.ApplyForcedDisplacement(revokedBackend, new Position(5, 0, 4), 100);
        Expect(rejectedWithCertificate.Status == SafetySampleStatus.RecheckRejected && !rejectedWithCertificate.PosePublished, "certificate failure does not publish");
        Expect(context.Movement.TryGetPublished(revokedBackend, out EntitySnapshot stillRevoked) && stillRevoked.Position == new Position(4, 0, 4), "failed recheck keeps published position");
        Expect(!context.Book.TryGetCertificate(revokedBackend, out _), "failed recheck revokes certificate");

        EntityHandle earlyStop = CreateRegistered(context, 38, new Position(4, 0, 4), unitBox, Plan(new Position(2, 0, 0), 1));
        Expect(context.Book.IssueCertificate(earlyStop, 0).Status == SafetyIssueStatus.Issued, "early stop setup certificate");
        long stopExpansions = context.Backend.ExpansionCount;
        long stopRechecks = context.Backend.RecheckCount;
        long stopInvalidations = context.Backend.InvalidationCount;
        SafetySampleResult stopResult = context.Book.ApplyOrdinarySample(earlyStop, new Position(4, 0, 4), 1000);
        Expect(stopResult.Status == SafetySampleStatus.RecheckedPoseWritten && stopResult.PosePublished, "early stop rechecked at boundary");
        Expect(context.Backend.InvalidationCount > stopInvalidations && context.Backend.RecheckCount > stopRechecks, "early stop invalidates then rechecks");
        Expect(context.Backend.TryGetSnapshot(earlyStop, out FatRegionSnapshot stopRegion) &&
            stopRegion.Plan is null && Math.Abs(stopRegion.FatBounds.MaxX - 4.5) < 1e-9 &&
            context.Backend.ExpansionCount == stopExpansions && stopRegion.Reservation.DueTick == 1000,
            "early stop old plan did not expand A or reschedule future");

        EntityHandle invalidated = CreateRegistered(context, 34, new Position(4, 0, 4), unitBox, Plan(new Position(2, 0, 0), 1));
        Expect(context.Book.IssueCertificate(invalidated, 0).Status == SafetyIssueStatus.Issued, "invalidate setup");
        long invBefore = context.Backend.InvalidationCount;
        long recheckBefore = context.Backend.RecheckCount;
        SafetyOperationResult invalidation = context.Book.NotifyInvalidation(invalidated, 100);
        Expect(invalidation.Status == SafetyOperationStatus.AppliedNoWindow && invalidation.Certificate == default, "invalidation applied no window");
        Expect(!context.Book.TryGetCertificate(invalidated, out _), "invalidation revokes certificate");
        Expect(context.Backend.InvalidationCount > invBefore && context.Backend.RecheckCount > recheckBefore, "invalidation rechecks actual geometry");
        Expect(context.Movement.TryGetPublished(invalidated, out EntitySnapshot invSnap) && !invSnap.HasMotionPlan, "invalidation clears store plan");
        Expect(context.Backend.TryGetSnapshot(invalidated, out FatRegionSnapshot invRegion) && invRegion.Plan is null, "invalidation clears backend plan");
        SafetySampleResult afterInv = context.Book.ApplyOrdinarySample(invalidated, new Position(4.1, 0, 4), 110);
        Expect(afterInv.Status == SafetySampleStatus.RecheckedPoseWritten && afterInv.PosePublished && afterInv.Certificate == default, "after invalidation conservative");
    }

    private static void GenerationReuseAndPlanFallback()
    {
        Context context = new Context(world, 8.0, 0, 1000, 1000, IndexLayer.Coarse);
        EntityHandle gen1 = CreateRegistered(context, 40, new Position(4, 0, 4), unitBox, Plan(new Position(2, 0, 0), 1));
        SafetyIssueResult cert1 = context.Book.IssueCertificate(gen1, 0);
        Expect(cert1.Status == SafetyIssueStatus.Issued, "gen1 certificate");
        Expect(context.Movement.Remove(gen1) == WriteStatus.Queued, "stage remove gen1 store");
        context.Movement.Commit();
        Expect(context.Backend.Remove(gen1).Outcome == FatRegionOutcome.Removed, "remove gen1 backend");
        Expect(!context.Book.TryGetCertificate(gen1, out _), "gen1 certificate not visible after remove");
        SafetySampleResult oldSample = context.Book.ApplyOrdinarySample(gen1, new Position(4.02, 0, 4), 10);
        Expect(oldSample.Status == SafetySampleStatus.InvalidHandle && !oldSample.PosePublished, "old gen sample invalid");
        Expect(context.Book.CertificateCount == 0, "old cert removed on invalid sample");

        EntityHandle gen2 = context.Movement.Create(41, new Position(4, 0, 4), unitBox);
        Expect(gen2 != default && gen2.Slot == gen1.Slot && gen2.Generation > gen1.Generation, "gen2 same slot new generation");
        MotionPlan gen2Plan = Plan(new Position(2, 0, 0), 1);
        Expect(context.Movement.SetMotion(gen2, gen2Plan) == WriteStatus.Queued, "gen2 set motion");
        context.Movement.Commit();
        RealPose pose2 = new RealPose(gen2, new Position(4, 0, 4), Rotation.Identity, 1, 1);
        Expect(context.Backend.Register(gen2, pose2, unitBox, gen2Plan, 0).Outcome == FatRegionOutcome.Registered, "gen2 register");
        SafetyIssueResult cert2 = context.Book.IssueCertificate(gen2, 0);
        Expect(cert2.Status == SafetyIssueStatus.Issued && cert2.Certificate != cert1.Certificate && cert2.Certificate.Entity == gen2, "gen2 own certificate");
        Expect(context.Book.CertificateCount == 1 && !context.Book.TryGetCertificate(gen1, out _) && context.Book.TryGetCertificate(gen2, out _), "only gen2 valid");
        Expect(context.Book.IssueCertificate(gen1, 0).Status == SafetyIssueStatus.NotRegistered, "stale issue rejected");
        Expect(context.Book.CertificateCount == 1 && context.Book.TryGetCertificate(gen2, out _), "stale issue does not revoke gen2 cert");
        SafetySampleResult gen2Sample = context.Book.ApplyOrdinarySample(gen2, new Position(4.02, 0, 4), 10);
        Expect(gen2Sample.Status == SafetySampleStatus.PoseOnly && gen2Sample.Certificate == cert2.Certificate, "gen2 pose only");
        EntitySnapshot gen2BeforeBadOld = default;
        Expect(context.Movement.TryGetPublished(gen2, out gen2BeforeBadOld), "gen2 published snapshot");
        SafetySampleResult staleOldSample = context.Book.ApplyOrdinarySample(gen1, new Position(9, 0, 9), 20);
        Expect(staleOldSample.Status == SafetySampleStatus.InvalidHandle, "old gen stale sample invalid");
        Expect(context.Movement.TryGetPublished(gen2, out EntitySnapshot gen2AfterBadOld) && gen2AfterBadOld.Position == gen2BeforeBadOld.Position, "old gen does not alter new gen");

        Context untrustedContext = new Context(world, 8.0, 0, 1000, 1000, IndexLayer.Coarse);
        MotionPlan instantaneous = new MotionPlan(new Position(2, 0, 0), 10000, 1, MotionTrust.InstantaneousOnly);
        EntityHandle untrusted = CreateRegistered(untrustedContext, 50, new Position(4, 0, 4), unitBox, instantaneous);
        Expect(untrustedContext.Book.IssueCertificate(untrusted, 0).Status == SafetyIssueStatus.Unproven, "untrusted plan unproven");
        SafetySampleResult fallback = untrustedContext.Book.ApplyOrdinarySample(untrusted, new Position(4.02, 0, 4), 10);
        Expect(fallback.Status == SafetySampleStatus.RecheckedPoseWritten && fallback.PosePublished && fallback.Certificate == default, "untrusted falls back to conservative");
        Expect(untrustedContext.Backend.RecheckCount >= 1 && untrustedContext.Backend.InvalidationCount >= 1, "untrusted fallback uses A08 recheck and clears evidence");
        Expect(untrustedContext.Movement.TryGetPublished(untrusted, out EntitySnapshot untrustedSnap) && !untrustedSnap.HasMotionPlan, "untrusted published conservatively");

        Context expiredContext = new Context(world, 8.0, 0, 1000, 1000, IndexLayer.Coarse);
        EntityHandle shortPlan = CreateRegistered(expiredContext, 51, new Position(4, 0, 4), unitBox, Plan(new Position(2, 0, 0), 1, 50));
        SafetyIssueResult shortIssue = expiredContext.Book.IssueCertificate(shortPlan, 0);
        Expect(shortIssue.Status == SafetyIssueStatus.Issued && shortIssue.Certificate.ExpiresTick == 50, "short plan expiry 50");
        Expect(expiredContext.Backend.TryGetReservation(shortPlan, out FatReservation shortReservation) &&
            shortIssue.Certificate.ExpiresTick <= shortReservation.DueTick, "short plan certificate within existing reservation");
        SafetySampleResult expiredSample = expiredContext.Book.ApplyOrdinarySample(shortPlan, new Position(4 + 2.0 * 0.05, 0, 4), 50);
        Expect(expiredSample.Status == SafetySampleStatus.RecheckedPoseWritten && expiredSample.PosePublished && expiredSample.Certificate == default, "expired plan rechecked no window");
        Expect(expiredContext.Movement.TryGetPublished(shortPlan, out EntitySnapshot expiredSnap) && !expiredSnap.HasMotionPlan, "expired plan cleared");

        Context regionContext = new Context(world, 8.0, 0, 1000, 1000, IndexLayer.Coarse, new RegionLimits(100, 200, 300));
        EntityHandle regionEntity = CreateRegistered(regionContext, 52, new Position(4, 0, 4), unitBox, Plan(new Position(2, 0, 0), 1));
        SafetyIssueResult regionIssue = regionContext.Book.IssueCertificate(regionEntity, 0);
        Expect(regionIssue.Status == SafetyIssueStatus.Issued && regionIssue.Certificate.ExpiresTick == 100 && regionIssue.Certificate.EffectiveHorizonTicks == 100, "strictest region cap 100");
        Expect(regionContext.Backend.TryGetReservation(regionEntity, out FatReservation initialNow) && initialNow.DueTick > 100, "A08 internal reservation later than external limit");
        Expect(regionIssue.Certificate.ExpiresTick <= initialNow.DueTick, "certificate capped below A08 internal reservation");
        SafetySampleResult regionBoundary = regionContext.Book.ApplyOrdinarySample(regionEntity, new Position(4 + 2.0 * 0.1, 0, 4), 100);
        Expect(regionBoundary.Status == SafetySampleStatus.RecheckedAndReissued && regionBoundary.PosePublished, "region boundary rechecked and reissued");
        Expect(regionBoundary.Certificate.ExpiresTick == 200 && regionBoundary.Certificate.ExpiresTick <= 100 + 100, "reissued window still capped by stricter region");
        Expect(regionContext.Backend.TryGetReservation(regionEntity, out FatReservation afterNow) &&
            regionBoundary.Certificate.ExpiresTick <= afterNow.DueTick, "reissued certificate not beyond existing reservation");
    }

    private static void PredictionClockConsistencyAndImmediateRecheck()
    {
        Context context = new Context(world, 8.0, 0, 1000, 1000, IndexLayer.Coarse);
        MotionPlan plan = Plan(new Position(2, 0, 0), 1);
        EntityHandle externalEntity = CreateRegistered(context, 70, new Position(4, 0, 4), unitBox, plan);
        bool foundPublished = context.Movement.TryGetPublished(externalEntity, out EntitySnapshot snapshot);
        bool foundRegion = context.Backend.TryGetSnapshot(externalEntity, out FatRegionSnapshot region);
        Expect(foundPublished && foundRegion, "clock fixture state");
        HashSet<BakedCell> cells = new HashSet<BakedCell>();
        for (int i = 0; i < region.RegisteredCells.Count; i++)
        {
            if (region.RegisteredCells[i].Layer == IndexLayer.Coarse)
            {
                cells.Add(new BakedCell(region.RegisteredCells[i].X, region.RegisteredCells[i].Z));
            }
        }

        BoundaryRequest request0 = new BoundaryRequest(
            0,
            1000,
            snapshot.Position,
            snapshot.Orientation,
            snapshot.Shape,
            snapshot.MotionPlan,
            8.0,
            cells,
            1000,
            RegionLimits.None,
            region.Reservation.DueTick);
        BoundaryResult valid = BoundaryPredictor.Predict(request0);
        Expect(valid.IsProven && valid.NextCheckTick == 1000 && valid.NowTick == 0, "external A09 prediction at tick 0");
        SafetyIssueResult accepted = context.Book.IssueCertificate(externalEntity, valid, 0);
        Expect(accepted.Status == SafetyIssueStatus.Issued && accepted.Certificate.ExpiresTick == 1000, "external prediction same tick accepted");
        Expect(context.Book.BoundaryPredictionCount == 0, "external prediction not re-predicted by A10");
        SafetySampleResult ordinary = context.Book.ApplyOrdinarySample(externalEntity, new Position(4.02, 0, 4), 10);
        Expect(ordinary.Status == SafetySampleStatus.PoseOnly && ordinary.Certificate == accepted.Certificate, "external cert window sample pose only");
        Expect(context.Book.BoundaryPredictionCount == 0, "ordinary sample after external cert no re-prediction");

        EntityHandle wrongTick = CreateRegistered(context, 71, new Position(4, 0, 4), unitBox, plan);
        BoundaryRequest request5 = new BoundaryRequest(
            5,
            1000,
            snapshot.Position,
            snapshot.Orientation,
            snapshot.Shape,
            snapshot.MotionPlan,
            8.0,
            cells,
            1000,
            RegionLimits.None,
            region.Reservation.DueTick);
        BoundaryResult futureBasis = BoundaryPredictor.Predict(request5);
        Expect(futureBasis.IsProven && futureBasis.NowTick == 5 && futureBasis.NextCheckTick == 1000, "future basis prediction");
        SafetyIssueResult mismatch = context.Book.IssueCertificate(wrongTick, futureBasis, 0);
        Expect(mismatch.Status == SafetyIssueStatus.ClockMismatch && !context.Book.TryGetCertificate(wrongTick, out _), "prediction basis tick mismatch rejected");
        Expect(context.Book.BoundaryPredictionCount == 0, "mismatch does not trigger hidden prediction");
        long mismatchRechecks = context.Backend.RecheckCount;
        SafetySampleResult mismatchSample = context.Book.ApplyOrdinarySample(wrongTick, new Position(4, 0, 4), 0);
        Expect(mismatchSample.Status == SafetySampleStatus.RecheckedPoseWritten && mismatchSample.PosePublished && mismatchSample.Certificate == default, "missing window forces immediate recheck");
        Expect(context.Backend.RecheckCount > mismatchRechecks, "mismatch sample performs actual geometry recheck now");
        Expect(context.Movement.TryGetPublished(wrongTick, out EntitySnapshot mismatchSnap) &&
            mismatchSnap.Position == new Position(4, 0, 4) && !mismatchSnap.HasMotionPlan, "mismatch fallback published conservatively");
        Expect(context.Backend.TryGetReservation(wrongTick, out FatReservation mismatchReservation) &&
            mismatchReservation.DueTick == 0, "no delayed reservation after mismatch fallback");

        EntityHandle unprovenEntity = CreateRegistered(context, 72, new Position(4, 0, 4), unitBox, plan);
        BoundaryResult unprovenFuture = new BoundaryResult(
            BoundaryOutcome.Unprovable,
            BoundaryFailure.UntrustedMotion,
            default,
            0,
            500,
            500);
        SafetyIssueResult rejectedUnproven = context.Book.IssueCertificate(unprovenEntity, unprovenFuture, 0);
        Expect(rejectedUnproven.Status == SafetyIssueStatus.Unproven && !context.Book.TryGetCertificate(unprovenEntity, out _), "unproven result with future next check rejected");
        long unprovenRechecks = context.Backend.RecheckCount;
        SafetySampleResult unprovenSample = context.Book.ApplyOrdinarySample(unprovenEntity, new Position(4.02, 0, 4), 10);
        Expect(unprovenSample.Status == SafetySampleStatus.RecheckedPoseWritten && unprovenSample.PosePublished && unprovenSample.Certificate == default, "unproven result cannot delay immediate recheck");
        Expect(context.Backend.RecheckCount > unprovenRechecks && context.Movement.TryGetPublished(unprovenEntity, out EntitySnapshot unprovenSnap) && unprovenSnap.Position == new Position(4.02, 0, 4), "unproven fallback rechecks now and publishes");

        // 在起始刻直接登记，避免夹具默认从零计时的预约早已到期。
        const long StartTick = long.MaxValue - 90;
        RegionLimits limits = new RegionLimits(200, 300, 500);
        Context bounded = new Context(world, 8.0, 0, 1000, 1000, IndexLayer.Coarse, limits);
        MotionPlan finalPlan = Plan(new Position(1, 0, 0), 1, long.MaxValue);
        EntityHandle finalEntity = bounded.Movement.Create(73, snapshot.Position, unitBox);
        Expect(bounded.Movement.SetMotion(finalEntity, finalPlan) == WriteStatus.Queued, "final window motion");
        bounded.Movement.Commit();
        RealPose finalPose = new RealPose(finalEntity, snapshot.Position, Rotation.Identity, 1, 1);
        FatRegionResult registered = bounded.Backend.Register(finalEntity, finalPose, unitBox, finalPlan, StartTick);
        Expect(registered.Outcome == FatRegionOutcome.Registered && registered.Reservation.DueTick == long.MaxValue,
            "final window reservation reaches maximum tick");
        SafetyIssueResult internalIssue = bounded.Book.IssueCertificate(finalEntity, StartTick);
        Expect(internalIssue.Status == SafetyIssueStatus.Issued && internalIssue.Certificate.ExpiresTick == long.MaxValue &&
            internalIssue.Certificate.EffectiveHorizonTicks == 90, "internal prediction accepts final 90 ticks");
        BoundaryResult finalProof = BoundaryPredictor.Predict(request0 with
        {
            NowTick = StartTick,
            Plan = finalPlan,
            Regions = limits,
            ExistingNextCheckTick = registered.Reservation.DueTick
        });
        SafetyIssueResult externalIssue = bounded.Book.IssueCertificate(finalEntity, finalProof, StartTick);
        Expect(externalIssue.Status == SafetyIssueStatus.Issued && externalIssue.Certificate == internalIssue.Certificate &&
            bounded.Book.BoundaryPredictionCount == 1, "external prediction accepts identical final window without recomputing");
        BoundaryResult inconsistent = finalProof with { EffectiveHorizonTicks = 89 };
        Expect(bounded.Book.IssueCertificate(finalEntity, inconsistent, StartTick).Status == SafetyIssueStatus.Unproven &&
            !bounded.Book.TryGetCertificate(finalEntity, out _), "inconsistent final duration rejected");

        EntityHandle capped = CreateRegistered(bounded, 74, snapshot.Position, unitBox, plan);
        BoundaryResult atLimit = BoundaryPredictor.Predict(request0 with { Regions = limits });
        Expect(atLimit.EffectiveHorizonTicks == 200 && bounded.Book.IssueCertificate(capped, atLimit, 0).Status == SafetyIssueStatus.Issued,
            "strict duration equality accepted");
        BoundaryResult overLimit = atLimit with { NextCheckTick = 201, EffectiveHorizonTicks = 201 };
        Expect(bounded.Book.IssueCertificate(capped, overLimit, 0).Status == SafetyIssueStatus.Unproven &&
            !bounded.Book.TryGetCertificate(capped, out _), "strict duration plus one rejected");
        BoundaryResult pastReservation = atLimit with { NowTick = 801, NextCheckTick = 1001 };
        Expect(bounded.Book.IssueCertificate(capped, pastReservation, 801).Status == SafetyIssueStatus.Unproven,
            "valid duration past reservation rejected");
        EntityHandle shortPlan = CreateRegistered(bounded, 75, snapshot.Position, unitBox, Plan(plan.VelocityPerSecond, 1, 199));
        Expect(bounded.Book.IssueCertificate(shortPlan, atLimit, 0).Status == SafetyIssueStatus.Unproven,
            "strict duration past plan end rejected");
    }

    private static void RecordCompatibility()
    {
        Context context = new Context(world, 8.0, 0, 1000, 1000, IndexLayer.Coarse);
        EntityHandle handle = CreateRegistered(context, 60, new Position(4, 0, 4), unitBox, Plan(new Position(2, 0, 0), 7));
        SafetyIssueResult issue = context.Book.IssueCertificate(handle, 0);
        var (status, certificate) = issue;
        Expect(status == SafetyIssueStatus.Issued && certificate.Entity == handle, "issue deconstruct");
        var (entity, issuedTick, expiresTick, horizon, planCopy, poseVersion, shapeVersion, reservationRevision, startPosition, orientation, shapeCopy, sweep) = certificate;
        Expect(entity == handle && issuedTick == 0 && expiresTick == 1000 && horizon == 1000, "certificate deconstruct core");
        Expect(planCopy.Revision == 7 && poseVersion == 1 && shapeVersion == 1 && reservationRevision >= 0, "certificate deconstruct versions");
        Expect(startPosition == new Position(4, 0, 4) && orientation == Rotation.Identity && shapeCopy == unitBox && sweep.IsValid, "certificate deconstruct geometry");
        SafetyCertificate altered = certificate with { ExpiresTick = 321 };
        Expect(altered.ExpiresTick == 321 && certificate.ExpiresTick == 1000 && altered != certificate, "certificate with and equality");
        SafetySampleResult sample = context.Book.ApplyOrdinarySample(handle, new Position(4.02, 0, 4), 10);
        var (sampleStatus, sampleCert, samplePosition, samplePublished) = sample;
        Expect(sampleStatus == SafetySampleStatus.PoseOnly && sampleCert == certificate && samplePublished && samplePosition == new Position(4.02, 0, 4), "sample deconstruct");
        SafetySyncResult sync = context.Book.NotifyOrdinaryAttributeSync(handle, 20);
        var (syncStatus, syncCert) = sync;
        Expect(syncStatus == SafetySyncStatus.Retained && syncCert == certificate, "sync deconstruct");
        SafetyOperationResult op = context.Book.NotifyInvalidation(handle, 30);
        var (opStatus, opCert) = op;
        Expect(opStatus == SafetyOperationStatus.AppliedNoWindow && opCert == default, "operation deconstruct");
    }

    private static int Main()
    {
        try
        {
            ValidateInputsAndUnregistered();
            WindowZeroChecksAndAttributeSync();
            ConservativeBoundary499And79();
            TurnShapeForcedAndInvalidation();
            GenerationReuseAndPlanFallback();
            PredictionClockConsistencyAndImmediateRecheck();
            RecordCompatibility();
            Console.WriteLine("A10 author self-test PASS checks=" + checks);
            return 0;
        }
        catch (Exception exception)
        {
            Console.Error.WriteLine(exception.Message);
            return 1;
        }
    }
}
