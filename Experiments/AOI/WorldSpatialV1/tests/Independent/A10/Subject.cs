using System;
using WorldSpatial.V1.Contracts;
using WorldSpatial.V1.DynamicBackend.FatRegion;
using WorldSpatial.V1.MovementInput;
using WorldSpatial.V1.Ports;
using WorldSpatial.V1.Prediction.Boundaries;
using WorldSpatial.V1.Prediction.Safety;

namespace Independent.A10;

/// <summary>A10 独立测试的可撤故障外壳：正常路径直通真实 SafetyWindowBook，故障只在测试层模拟错误顺序或错误结果。</summary>
internal sealed class Subject
{
    private const string WindowBackendMutatesFault = "window-backend-mutates";
    private const string WindowDropPublishFault = "window-drop-publish";
    private const string BoundaryPoseOnlyFault = "boundary-pose-only";
    private const string AttributeSyncBreaksFault = "attribute-sync-breaks";
    private const string ActualBeforeInvalidateFault = "actual-before-invalidate";
    private const string StaleA08PoseUsedFault = "stale-a08-pose-used";
    private const string RejectButPublishFault = "reject-but-publish";
    private const string OldGenWritesNewFault = "old-gen-writes-new";
    private const string ExtendCertExpiryFault = "extend-cert-expiry";
    private const string AllowUnprovenFault = "allow-unproven";
    private const string AcceptClockMismatchFault = "accept-clock-mismatch";
    private const string AcceptUnprovenFutureFault = "accept-unproven-future";
    private const string KeepOldCertOnMismatchFault = "keep-old-cert-on-mismatch";

    private readonly WorldSession owner;
    private readonly MovementInputStore movement;
    private readonly FatRegionBackend backend;
    private readonly SafetyWindowBook book;
    private readonly string fault;

    public Subject(Context context, string fault)
    {
        owner = context.Owner;
        movement = context.Movement;
        backend = context.Backend;
        this.fault = fault;
        book = new SafetyWindowBook(context.Owner, context.Movement, context.Backend, context.Regions);
    }

    public WorldSession Owner => book.Owner;

    public int CertificateCount => book.CertificateCount;

    public long IssuedCertificateCount => book.IssuedCertificateCount;

    public long RevokedCertificateCount => book.RevokedCertificateCount;

    public long PoseOnlySampleCount => book.PoseOnlySampleCount;

    public long RecheckSampleCount => book.RecheckSampleCount;

    public long RejectedSampleCount => book.RejectedSampleCount;

    public long BoundaryPredictionCount => book.BoundaryPredictionCount;

    public SafetyIssueResult IssueCertificate(EntityHandle entity, long nowTick)
    {
        SafetyIssueResult result = book.IssueCertificate(entity, nowTick);
        if (fault == ExtendCertExpiryFault && result.Status == SafetyIssueStatus.Issued)
        {
            return new SafetyIssueResult(
                result.Status,
                result.Certificate with { ExpiresTick = result.Certificate.ExpiresTick + 100 });
        }
        if (fault == AllowUnprovenFault && result.Status == SafetyIssueStatus.Unproven)
        {
            EntitySnapshot snapshot;
            movement.TryGetPublished(entity, out snapshot);
            FatReservation reservation;
            backend.TryGetReservation(entity, out reservation);
            SafetyCertificate fake = new SafetyCertificate(
                entity,
                nowTick,
                nowTick + 100,
                100,
                snapshot.MotionPlan,
                snapshot.PoseVersion,
                snapshot.ShapeVersion,
                reservation.Revision,
                snapshot.Position,
                snapshot.Orientation,
                snapshot.Shape,
                default);
            return new SafetyIssueResult(SafetyIssueStatus.Issued, fake);
        }
        return result;
    }

    public SafetyIssueResult IssueCertificate(EntityHandle entity, BoundaryResult prediction, long nowTick)
    {
        if (fault == AcceptClockMismatchFault && prediction.NowTick != nowTick)
        {
            return book.IssueCertificate(entity, nowTick);
        }
        if (fault == AcceptUnprovenFutureFault && prediction.NowTick == nowTick &&
            prediction.Outcome != BoundaryOutcome.Proven)
        {
            return book.IssueCertificate(entity, nowTick);
        }
        if (fault == KeepOldCertOnMismatchFault && prediction.NowTick != nowTick)
        {
            return new SafetyIssueResult(SafetyIssueStatus.ClockMismatch, default);
        }
        return book.IssueCertificate(entity, prediction, nowTick);
    }

    public bool TryGetCertificate(EntityHandle entity, out SafetyCertificate certificate)
    {
        return book.TryGetCertificate(entity, out certificate);
    }

    public bool RevokeCertificate(EntityHandle entity)
    {
        return book.RevokeCertificate(entity);
    }

    public SafetySampleResult ApplyOrdinarySample(EntityHandle entity, Position position, long nowTick)
    {
        if (fault == WindowDropPublishFault)
        {
            SafetyCertificate existing;
            book.TryGetCertificate(entity, out existing);
            return new SafetySampleResult(SafetySampleStatus.PoseOnly, existing, position, true);
        }
        if (fault == BoundaryPoseOnlyFault)
        {
            SafetyCertificate existing;
            if (book.TryGetCertificate(entity, out existing) && nowTick >= existing.ExpiresTick)
            {
                movement.SetPosition(entity, position);
                movement.Commit();
                return new SafetySampleResult(SafetySampleStatus.PoseOnly, existing, position, true);
            }
        }
        if (fault == OldGenWritesNewFault && entity.Generation == 1)
        {
            EntityHandle newer = new EntityHandle(owner, entity.Slot, 2);
            return book.ApplyOrdinarySample(newer, position, nowTick);
        }
        SafetySampleResult result = book.ApplyOrdinarySample(entity, position, nowTick);
        if (fault == WindowBackendMutatesFault && result.Status == SafetySampleStatus.PoseOnly)
        {
            backend.InvalidateMotion(entity, nowTick);
        }
        return result;
    }

    public SafetySampleResult ApplyForcedDisplacement(EntityHandle entity, Position position, long nowTick)
    {
        if (fault == ActualBeforeInvalidateFault && nowTick >= 0)
        {
            EntitySnapshot snapshot;
            if (movement.TryGetPublished(entity, out snapshot))
            {
                RealPose proposed = new RealPose(
                    entity,
                    position,
                    snapshot.Orientation,
                    snapshot.PoseVersion + 1,
                    snapshot.ShapeVersion);
                backend.ApplyActual(entity, proposed, snapshot.Shape, nowTick);
            }
        }
        SafetySampleResult result = book.ApplyForcedDisplacement(entity, position, nowTick);
        if (fault == RejectButPublishFault && result.Status == SafetySampleStatus.RecheckRejected)
        {
            movement.SetPosition(entity, position);
            movement.Commit();
            return new SafetySampleResult(result.Status, result.Certificate, position, true);
        }
        return result;
    }

    public SafetySyncResult NotifyOrdinaryAttributeSync(EntityHandle entity, long nowTick)
    {
        SafetySyncResult result = book.NotifyOrdinaryAttributeSync(entity, nowTick);
        if (fault == AttributeSyncBreaksFault && result.Status == SafetySyncStatus.Retained)
        {
            return new SafetySyncResult(SafetySyncStatus.RecheckRequired, default);
        }
        return result;
    }

    public SafetyOperationResult ApplyMotionChange(EntityHandle entity, MotionPlan plan, long nowTick)
    {
        return book.ApplyMotionChange(entity, plan, nowTick);
    }

    public SafetyOperationResult ApplyOrientationChange(EntityHandle entity, Rotation orientation, long nowTick)
    {
        if (fault == StaleA08PoseUsedFault)
        {
            FatRegionSnapshot before;
            bool hadSnapshot = backend.TryGetSnapshot(entity, out before);
            SafetyOperationResult result = book.ApplyOrientationChange(entity, orientation, nowTick);
            FatRegionSnapshot ignored;
            if (hadSnapshot && backend.TryGetSnapshot(entity, out ignored))
            {
                backend.ApplyActual(entity, before.Pose, before.Shape, nowTick);
            }
            return result;
        }
        return book.ApplyOrientationChange(entity, orientation, nowTick);
    }

    public SafetyOperationResult ApplyShapeChange(EntityHandle entity, ShapeConfig shape, long nowTick)
    {
        return book.ApplyShapeChange(entity, shape, nowTick);
    }

    public SafetyOperationResult NotifyInvalidation(EntityHandle entity, long nowTick)
    {
        return book.NotifyInvalidation(entity, nowTick);
    }
}
