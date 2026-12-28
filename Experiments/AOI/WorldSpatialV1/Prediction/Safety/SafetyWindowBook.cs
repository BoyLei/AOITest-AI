using System;
using System.Collections.Generic;
using WorldSpatial.V1.Contracts;
using WorldSpatial.V1.DynamicBackend.FatRegion;
using WorldSpatial.V1.Geometry;
using WorldSpatial.V1.MovementInput;
using WorldSpatial.V1.Ports;
using WorldSpatial.V1.Prediction.Boundaries;

[assembly: System.Runtime.CompilerServices.InternalsVisibleTo("WorldSpatial.A23")]
[assembly: System.Runtime.CompilerServices.InternalsVisibleTo("WorldSpatial.A24")]

namespace WorldSpatial.V1.Prediction.Safety;

/// <summary>
/// 单世界单写者的可信安全时段协调器：用 A03 权威快照、A08 当前登记预约与 A09 保守预测签发证书；
/// 已证窗口内沿计划且真实闭盒仍在签发区域内的普通样本只写 A03 姿态并发布坐标，普通属性同步保持证书。
/// 转向、变形、强制位移、失效、到期边界和旧代先撤销证书并以 A08 实际几何保守重核后才发布，不能证明即无窗口。
/// </summary>
public sealed class SafetyWindowBook
{
    private const double PositionTolerance = 1e-6;
    private const double RotationNormTolerance = 1e-6;

    private readonly WorldSession owner;
    private readonly MovementInputStore movement;
    private readonly FatRegionBackend backend;
    private readonly RegionLimits regions;
    private readonly FatRegionSettings settings;
    private readonly HashSet<BakedCell> predictionCells = new();
    private readonly Dictionary<int, CertificateEntry> certificates = new();
    private readonly Dictionary<int, CertificateBefore> certificateBefore = new();
    internal bool DirectHost { get; set; }
    private bool certificateTransactionActive;
    private int previousCertificateCount;
    private (long Issued, long Revoked, long PoseOnly, long Recheck, long Rejected, long Prediction) previousCounts;

    /// <summary>每个槽仅保一个完整世代证书；保存签发时被真实 G 覆盖的 A，用于普通样本的闭盒检查。</summary>
    private readonly struct CertificateEntry
    {
        public CertificateEntry(SafetyCertificate certificate, WorldBounds coveredFatBounds, double cellWidth, bool checkActual = false)
        {
            Certificate = certificate;
            CoveredFatBounds = coveredFatBounds;
            CheckActual = checkActual;
            DirectShape = SelectDirectShape(in certificate, in coveredFatBounds, cellWidth);
        }

        // 原转向快路径只改运动而不改体型、实际朝向或被 G 证明的 A。
        public CertificateEntry(SafetyCertificate certificate, in CertificateEntry previous)
        {
            Certificate = certificate;
            CoveredFatBounds = previous.CoveredFatBounds;
            CheckActual = true;
            DirectShape = previous.DirectShape;
        }

        public readonly SafetyCertificate Certificate;
        public readonly WorldBounds CoveredFatBounds;
        public bool CheckActual { get; }
        public byte DirectShape { get; }
    }

    /// <summary>槽首次写入时的完整旧世代证书与覆盖前像；无证书记不存在。</summary>
    private readonly struct CertificateBefore
    {
        public CertificateBefore(bool hadValue, CertificateEntry value)
        {
            HadValue = hadValue;
            Value = value;
        }

        public bool HadValue { get; }

        public CertificateEntry Value { get; }
    }

#if C2_ATOMIC_TEST
    /// <summary>仅测试构建：已经写入真证书字典或撤销并累计计数后允许注入故障。</summary>
    internal Action<string>? AfterCertificateWrite { get; set; }
#endif

    /// <summary>绑定本世界会话、A03 权威输入存储、A08 动态登记后端与区域期限候选；所有依赖须属同世界。</summary>
    public SafetyWindowBook(
        WorldSession owner,
        MovementInputStore movement,
        FatRegionBackend backend,
        RegionLimits regions)
    {
        if (owner.WorldId <= 0 || owner.SessionId <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(owner));
        }

        if (movement is null)
        {
            throw new ArgumentNullException(nameof(movement));
        }

        if (backend is null)
        {
            throw new ArgumentNullException(nameof(backend));
        }

        if (backend.Owner != owner)
        {
            throw new ArgumentException("Dynamic backend belongs to another world session.", nameof(backend));
        }

        if (regions.VisibleTicks < 0 || regions.PreloadTicks < 0 || regions.ExternalTicks < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(regions));
        }

        this.owner = owner;
        this.movement = movement;
        this.backend = backend;
        this.regions = regions;
        settings = backend.Settings;
    }

    /// <summary>开启A10局部证书事务；只保存定长计数，证书记在首次实际变更前。</summary>
    internal void BeginCertificateTransaction()
    {
#if C2_ATOMIC_TEST
        backend.ActiveWatch?.Invalidate();
#endif
        if (certificateTransactionActive)
        {
            throw new InvalidOperationException("A safety certificate transaction is already active.");
        }

        previousCertificateCount = certificates.Count;
        previousCounts = (IssuedCertificateCount, RevokedCertificateCount, PoseOnlySampleCount, RecheckSampleCount, RejectedSampleCount, BoundaryPredictionCount);
        certificateTransactionActive = true;
    }

    /// <summary>外层成功时丢弃证书前像、公开当前证书；其他域由调用方统一完成。</summary>
    internal void CompleteCertificateTransaction()
    {
#if C2_ATOMIC_TEST
        backend.ActiveWatch?.Invalidate();
#endif
        RequireCertificateTransaction();
        certificateBefore.Clear();
        certificateTransactionActive = false;
    }

    /// <summary>仅还原实际触及证书及本地计数。真实位姿和后端区域预约由A03/A08各自事务恢复。</summary>
    internal void RollbackCertificateTransaction()
    {
#if C2_ATOMIC_TEST
        backend.ActiveWatch?.Invalidate();
#endif
        RequireCertificateTransaction();
        foreach (KeyValuePair<int, CertificateBefore> item in certificateBefore)
        {
#if C2_ATOMIC_TEST
            global::WorldSpatial.V1.Contracts.X07StructureDiagnostics.Count("New.Visit.Entity.SafetyWindowBook.119", 1);
#endif
            if (item.Value.HadValue)
            {
                certificates[item.Key] = item.Value.Value;
            }
            else
            {
                certificates.Remove(item.Key);
            }
        }

        (IssuedCertificateCount, RevokedCertificateCount, PoseOnlySampleCount, RecheckSampleCount, RejectedSampleCount, BoundaryPredictionCount) = previousCounts;
        certificateBefore.Clear();
        certificateTransactionActive = false;
    }

    private void RequireCertificateTransaction()
    {
        if (!certificateTransactionActive)
        {
            throw new InvalidOperationException("No active safety certificate transaction.");
        }
    }

    private void RememberCertificate(int slot)
    {
        if (certificateTransactionActive && !certificateBefore.ContainsKey(slot))
        {
            bool hadValue = certificates.TryGetValue(slot, out CertificateEntry previous);
            AddCertificateBefore(slot, hadValue, previous);
        }
    }

    private void AddCertificateBefore(int slot, bool hadValue, in CertificateEntry previous)
    {
        certificateBefore.Add(slot, new CertificateBefore(hadValue, previous));
#if C2_ATOMIC_TEST
        global::WorldSpatial.V1.Contracts.X07StructureDiagnostics.Count("Spatial.Journal.Certificate", 1);
#endif
    }

    /// <summary>事务中维护读取已局部提交的工作快照；公开查询仍走真实已发布快照。</summary>
    private bool TryGetActualForMaintenance(EntityHandle entity, out EntitySnapshot snapshot)
    {
        return DirectHost
            ? movement.TryGetLatest(entity, out snapshot)
            : movement.TryGetPublished(entity, out snapshot);
    }

    /// <summary>本协调器绑定的世界会话。</summary>
    public WorldSession Owner => owner;

    /// <summary>当前公开的有效或待重核证书数量。外层尚未完成时保持进入事务前的数量。</summary>
    public int CertificateCount => certificateTransactionActive ? previousCertificateCount : certificates.Count;

    /// <summary>成功签发（含重签）证书的累计次数。</summary>
    public long IssuedCertificateCount { get; private set; }

    /// <summary>撤销（含替换、失效、到期）证书的累计次数。</summary>
    public long RevokedCertificateCount { get; private set; }

    /// <summary>窗口内仅写姿态的普通样本累计次数。</summary>
    public long PoseOnlySampleCount { get; private set; }

    /// <summary>触发 A08 保守重核的样本/位移累计次数。</summary>
    public long RecheckSampleCount { get; private set; }

    /// <summary>重核被后端拒绝且未发布姿态的累计次数。</summary>
    public long RejectedSampleCount { get; private set; }

    /// <summary>调用 A09 BoundaryPredictor 的累计次数；普通窗口内样本不增加该计数。</summary>
    public long BoundaryPredictionCount { get; private set; }

    /// <summary>
    /// 仅在可验证输入齐备时签发证书：权威已提交（事务内为局部提交）快照与 A08 快照、预约版本一致且无待提交修改，
    /// 经 A09 按实际登记覆盖、形状、可信直线计划与期限得到严格向前的保守截至时刻；失败不保留旧证书。
    /// </summary>
    public SafetyIssueResult IssueCertificate(EntityHandle entity, long nowTick)
    {
        if (!IsOwned(entity))
        {
            return new SafetyIssueResult(SafetyIssueStatus.InvalidHandle, default);
        }

        if (nowTick < 0)
        {
            return new SafetyIssueResult(SafetyIssueStatus.InvalidInput, default);
        }

        if (!TryGetActualForMaintenance(entity, out EntitySnapshot snapshot))
        {
            RemoveCertificate(entity);
            return new SafetyIssueResult(SafetyIssueStatus.NotRegistered, default);
        }

        RemoveCertificate(entity);
        RemoveCertificatesForSlot(entity.Slot, entity);
        if (movement.TryGetPending(entity, out _))
        {
            return new SafetyIssueResult(SafetyIssueStatus.Conflict, default);
        }

        if (!backend.TryBorrowForPrediction(entity, out FatRegionBackend.PredictionRegion region))
        {
            return new SafetyIssueResult(SafetyIssueStatus.NotRegistered, default);
        }

        if (!ProofGeometryMatches(snapshot, in region))
        {
            return new SafetyIssueResult(SafetyIssueStatus.Conflict, default);
        }

        if (!snapshot.HasMotionPlan)
        {
            return new SafetyIssueResult(SafetyIssueStatus.Unproven, default);
        }

        // 单写者仅在撤证钩子结束后借用格集，A09 同步读取，签证前归还。
        HashSet<BakedCell> cells = predictionCells;
        cells.Clear();
        BoundaryResult prediction;
        try
        {
            bool planExpired = snapshot.MotionPlan.ValidUntilTick <= nowTick;
            bool hasLayerCell = false;
            for (int i = 0; i < region.RegisteredCells.Length; i++)
            {
#if C2_ATOMIC_TEST
                global::WorldSpatial.V1.Contracts.X07StructureDiagnostics.Count("Legacy.Visit.Cell.SafetyWindowBook.234", 1);
#endif
                CellKey cell = region.RegisteredCells[i];
                if (cell.Layer == settings.Layer)
                {
                    hasLayerCell = true;
                    // 过期计划在 A09 读取格集前即被拒绝。仍核同层非空并交由真实预测器裁决。
                    if (planExpired)
                    {
                        break;
                    }
                    cells.Add(new BakedCell(cell.X, cell.Z));
                }
            }

            if (!hasLayerCell)
            {
                return new SafetyIssueResult(SafetyIssueStatus.Unproven, default);
            }

            BoundaryRequest request = new BoundaryRequest(
                nowTick,
                settings.TicksPerSecond,
                snapshot.Position,
                snapshot.Orientation,
                snapshot.Shape,
                snapshot.MotionPlan,
                settings.CellWidth,
                cells,
                settings.PredictionLimitTicks,
                regions,
                region.Reservation.DueTick);
            BoundaryPredictionCount++;
            prediction = BoundaryPredictor.Predict(request);
        }
        finally
        {
            cells.Clear();
        }
        return AcceptPrediction(entity, snapshot, in region, prediction, nowTick);
    }

    /// <summary>
    /// 接入调用方已计算的 A09 预测结果：预测基准 NowTick 必须等于权威当前 nowTick，且可证明、严格向前，
    /// 并满足本卡世界/区域/计划/既有预约上界；错时返回 ClockMismatch、不可证明返回 Unproven，均不授窗口，
    /// 后续普通样本仍按缺证书路径立即保守重核；成功后普通样本不再逐帧预测。
    /// </summary>
    public SafetyIssueResult IssueCertificate(EntityHandle entity, BoundaryResult prediction, long nowTick)
    {
        if (!IsOwned(entity))
        {
            return new SafetyIssueResult(SafetyIssueStatus.InvalidHandle, default);
        }

        if (nowTick < 0)
        {
            return new SafetyIssueResult(SafetyIssueStatus.InvalidInput, default);
        }

        if (!TryGetActualForMaintenance(entity, out EntitySnapshot snapshot))
        {
            RemoveCertificate(entity);
            return new SafetyIssueResult(SafetyIssueStatus.NotRegistered, default);
        }

        RemoveCertificate(entity);
        RemoveCertificatesForSlot(entity.Slot, entity);
        if (prediction.NowTick != nowTick)
        {
            return new SafetyIssueResult(SafetyIssueStatus.ClockMismatch, default);
        }

        if (movement.TryGetPending(entity, out _))
        {
            return new SafetyIssueResult(SafetyIssueStatus.Conflict, default);
        }

        if (!backend.TryBorrowForPrediction(entity, out FatRegionBackend.PredictionRegion region))
        {
            return new SafetyIssueResult(SafetyIssueStatus.NotRegistered, default);
        }

        if (!ProofGeometryMatches(snapshot, in region))
        {
            return new SafetyIssueResult(SafetyIssueStatus.Conflict, default);
        }

        if (!snapshot.HasMotionPlan)
        {
            return new SafetyIssueResult(SafetyIssueStatus.Unproven, default);
        }

        bool hasLayerCell = false;
        for (int i = 0; i < region.RegisteredCells.Length; i++)
        {
#if C2_ATOMIC_TEST
            global::WorldSpatial.V1.Contracts.X07StructureDiagnostics.Count("Legacy.Visit.Cell.SafetyWindowBook.316", 1);
#endif
            if (region.RegisteredCells[i].Layer == settings.Layer)
            {
                hasLayerCell = true;
                break;
            }
        }

        if (!hasLayerCell)
        {
            return new SafetyIssueResult(SafetyIssueStatus.Unproven, default);
        }

        return AcceptPrediction(entity, snapshot, in region, prediction, nowTick);
    }

    private SafetyIssueResult AcceptPrediction(
        EntityHandle entity,
        EntitySnapshot snapshot,
        in FatRegionBackend.PredictionRegion region,
        BoundaryResult prediction,
        long nowTick)
    {
        if (prediction.NowTick != nowTick)
        {
            return new SafetyIssueResult(SafetyIssueStatus.ClockMismatch, default);
        }

        if (prediction.Outcome != BoundaryOutcome.Proven || prediction.Failure != BoundaryFailure.None ||
            !prediction.IsProven || !prediction.HasForwardSafety)
        {
            return new SafetyIssueResult(SafetyIssueStatus.Unproven, default);
        }

        if (prediction.EffectiveHorizonTicks != prediction.NextCheckTick - nowTick)
        {
            return new SafetyIssueResult(SafetyIssueStatus.Unproven, default);
        }

        long planRemaining = snapshot.MotionPlan.ValidUntilTick - nowTick;
        long strictestDuration = Math.Min(settings.PredictionLimitTicks, regions.StrictestTicks);
        if (planRemaining <= 0 || strictestDuration <= 0 ||
            prediction.NextCheckTick > nowTick + planRemaining ||
            prediction.NextCheckTick > nowTick + strictestDuration ||
            prediction.NextCheckTick > region.Reservation.DueTick)
        {
            return new SafetyIssueResult(SafetyIssueStatus.Unproven, default);
        }

        SafetyCertificate certificate = new SafetyCertificate(
            entity,
            nowTick,
            prediction.NextCheckTick,
            prediction.EffectiveHorizonTicks,
            snapshot.MotionPlan,
            snapshot.PoseVersion,
            snapshot.ShapeVersion,
            region.Reservation.Revision,
            snapshot.Position,
            snapshot.Orientation,
            snapshot.Shape,
            prediction.Sweep);
        certificates[entity.Slot] = new CertificateEntry(certificate, region.FatBounds, settings.CellWidth);
        IssuedCertificateCount++;
#if C2_ATOMIC_TEST
        if (certificateTransactionActive)
        {
            AfterCertificateWrite?.Invoke("issue");
        }
#endif
        return new SafetyIssueResult(SafetyIssueStatus.Issued, certificate);
    }

    /// <summary>查询公开已提交证书。事务中的撤销、签发或替换在外层完成前不泄漏。</summary>
    public bool TryGetCertificate(EntityHandle entity, out SafetyCertificate certificate)
    {
        certificate = default;
        if (!IsOwned(entity) || !movement.TryGetPublished(entity, out _))
        {
            return false;
        }

        if (certificateTransactionActive && certificateBefore.TryGetValue(entity.Slot, out CertificateBefore previous))
        {
            if (!previous.HadValue || previous.Value.Certificate.Entity != entity)
            {
                return false;
            }
            certificate = previous.Value.Certificate;
            return true;
        }

        if (!TryGetCurrentEntry(entity, out CertificateEntry entry))
        {
            return false;
        }
        certificate = entry.Certificate;
        return true;
    }

    /// <summary>供可信维护调用方读取真实工作证书；事务中可看到本批局部提交的姿态/重签结果。</summary>
    internal bool TryGetWorkingCertificate(EntityHandle entity, out SafetyCertificate certificate)
    {
        certificate = default;
        if (!IsOwned(entity) || !TryGetActualForMaintenance(entity, out _) || !TryGetCurrentEntry(entity, out CertificateEntry entry))
        {
            return false;
        }
        certificate = entry.Certificate;
        return true;
    }

    /// <summary>主动撤销指定实体当前证书；无证书或无效句柄返回 false。</summary>
    public bool RevokeCertificate(EntityHandle entity)
    {
        if (!IsOwned(entity))
        {
            return false;
        }

        return RemoveCertificate(entity);
    }

    /// <summary>
    /// 处理普通移动样本：证书有效、时刻严格早于截至时刻、快照和预约版本一致、位置沿已证明直线路径且真实闭盒仍在签发区域内时，
    /// 只经 A03 写入姿态并提交发布，不重核 A08 或调用 A09。
    /// 否则先撤销证书并用 A08 实际几何在发布前重核，成功才写入坐标，偏离路径同时清除旧运动证据。
    /// </summary>
    public SafetySampleResult ApplyOrdinarySample(EntityHandle entity, Position position, long nowTick)
    {
        return ApplyOrdinarySample(entity, position, nowTick, 1);
    }

#if AOI_INTEREST_R2
    /// <summary>仅无证无计划的真实点流可用。返回 false 表示尚未更改任何状态，已写后失败绝不重走普通链。</summary>
    internal bool TryMoveCoveredPoint(EntityHandle entity, Position position, long nowTick, int count, int closedIndex,
        in EntitySnapshot.StateRow state, out WriteStatus result)
    {
        result = WriteStatus.Conflict;
        if (!DirectHost || state.HasMotionPlan || !IsOwned(entity) || count <= 0 || nowTick < 0 ||
            !IsFinite(position) || certificates.ContainsKey(entity.Slot) || movement.TryGetPending(entity, out _))
        {
            return false;
        }
        RealPose pose = new RealPose(entity, position, state.Orientation, state.PoseVersion + count, state.ShapeVersion);
        if (!backend.TryMoveCoveredUnit(entity, in pose, in state.Shape, nowTick))
        {
            return false;
        }
#if !C2_ATOMIC_TEST
        if (movement.WriteAndCommitCoveredSample(entity, closedIndex, position, count) == WriteStatus.Queued)
#else
        if (movement.WriteAndCommitSample(entity, position, count, keepMotion: false, hasWorkingSnapshot: true) == WriteStatus.Queued)
#endif
        {
            RecheckSampleCount++;
            result = WriteStatus.Queued;
        }
        else
        {
            RejectedSampleCount++;
        }
        return true;
    }
#endif

    /// <summary>普通坐标段仅实际维护末值一次，保留原逻辑姿态版本增量。</summary>
    internal SafetySampleResult ApplyOrdinarySample(EntityHandle entity, Position position, long nowTick, int acceptedWriteCount)
    {
        return ApplyOrdinarySampleCore(entity, position, nowTick, acceptedWriteCount, false, default, false, out _);
    }

    /// <summary>封闭事务内复用宿主按完整柄读取的工作态。仅在请求且进入重核时同步借出本次写前的登记格。</summary>
    internal SafetySampleResult ApplyOrdinarySampleFromSnapshot(EntityHandle entity, Position position, long nowTick,
#if NET7_0_OR_GREATER && !UNITY_5_3_OR_NEWER
        int acceptedWriteCount, scoped in EntitySnapshot snapshot, bool captureRegisteredCells,
        out ReadOnlySpan<CellKey> registeredBefore)
#else
        int acceptedWriteCount, in EntitySnapshot snapshot, bool captureRegisteredCells,
        out ReadOnlyMemory<CellKey> registeredBefore)
#endif
    {
        return ApplyOrdinarySampleCore(entity, position, nowTick, acceptedWriteCount, DirectHost,
            in snapshot, captureRegisteredCells, out registeredBefore);
    }

    private SafetySampleResult ApplyOrdinarySampleCore(EntityHandle entity, Position position, long nowTick,
#if NET7_0_OR_GREATER && !UNITY_5_3_OR_NEWER
        int acceptedWriteCount, bool hasSnapshot, scoped in EntitySnapshot snapshot, bool captureRegisteredCells,
        out ReadOnlySpan<CellKey> registeredBefore)
#else
        int acceptedWriteCount, bool hasSnapshot, in EntitySnapshot snapshot, bool captureRegisteredCells,
        out ReadOnlyMemory<CellKey> registeredBefore)
#endif
    {
        registeredBefore = default;
        if (!IsOwned(entity))
        {
            return SampleResult(SafetySampleStatus.InvalidHandle);
        }

        if (acceptedWriteCount <= 0 || nowTick < 0 || !IsFinite(position))
        {
            return SampleResult(SafetySampleStatus.InvalidInput);
        }

        bool keepMotion = false;
        bool hasCurrentCertificate = false;
        if (certificates.Count != 0 && TryGetCurrentEntry(entity, out CertificateEntry entry))
        {
            hasCurrentCertificate = true;
            SafetyCertificate certificate = entry.Certificate;
            if (nowTick < certificate.IssuedTick)
            {
                return SampleResult(SafetySampleStatus.InvalidInput);
            }

            bool geometryMatches = hasSnapshot
                ? MatchesCertificateGeometry(in snapshot, in certificate)
                : TryReadForMaintenance(entity, in certificate, out _);
            // 刚从当前记录取得预约，直接核对证书引用的修订即可。
            bool reservationMatches = backend.TryGetReservation(entity, out FatReservation reservation) &&
                reservation.Revision == certificate.ReservationRevision;
            bool onPath = IsOnPath(in certificate, position, nowTick, out _);
            if (nowTick < certificate.ExpiresTick && geometryMatches && reservationMatches && onPath &&
                IsApproximationCovered(in entry, position))
            {
                if (movement.TryGetPending(entity, out _))
                {
                    RemoveCertificate(entity);
                    return SampleResult(SafetySampleStatus.Conflict);
                }

                WriteStatus write = movement.WriteAndCommitSample(entity, position, acceptedWriteCount,
                    keepMotion: true, hasWorkingSnapshot: hasSnapshot);
                if (write == WriteStatus.Queued)
                {
                    PoseOnlySampleCount++;
                    return new SafetySampleResult(
                        SafetySampleStatus.PoseOnly,
                        certificate,
                        position,
                        true);
                }

                RemoveCertificate(entity);
                return SampleResult(write == WriteStatus.InvalidHandle
                    ? SafetySampleStatus.InvalidHandle
                    : SafetySampleStatus.RecheckRejected);
            }

            keepMotion = nowTick < certificate.Plan.ValidUntilTick && geometryMatches && onPath;
        }

        // PoseOnly 不消费登记格。重核前必须先借读，再撤证和写入可能替换格数组的 A08。
        if (captureRegisteredCells)
        {
#if NET7_0_OR_GREATER && !UNITY_5_3_OR_NEWER
            registeredBefore = backend.ReadRegisteredCells(entity);
#else
            // 登记格只整组替换，兼容路径在相同时点借读同一数组，不复制或延长持有。
            registeredBefore = backend.BorrowRegisteredCells(entity);
#endif
        }
        // 封闭事务首查无本代证书时，到正常撤证点之间只有只读查询，期间没有回调。
        return RecheckAndPublish(entity, position, nowTick, keepMotion, acceptedWriteCount, hasSnapshot, in snapshot,
            certificateKnownAbsent: hasSnapshot && !hasCurrentCertificate);
    }

    /// <summary>
    /// 强制位移：无论样本是否碰巧落在原直线路径上，都先撤销证书、清除旧运动证据并以 A08 实际几何重核，
    /// 后端接受后才发布新坐标；成功也无向前安全窗口，需后续新运动计划重新签发。
    /// </summary>
    public SafetySampleResult ApplyForcedDisplacement(EntityHandle entity, Position position, long nowTick)
    {
        if (!IsOwned(entity))
        {
            return SampleResult(SafetySampleStatus.InvalidHandle);
        }

        if (nowTick < 0 || !IsFinite(position))
        {
            return SampleResult(SafetySampleStatus.InvalidInput);
        }

        return RecheckAndPublish(entity, position, nowTick, false, 1, false, default, certificateKnownAbsent: false);
    }

    /// <summary>
    /// 普通服务器属性同步通知：不改变表现轨迹、体型、朝向或运动计划时，窗口内保持原证书且不触发任何检查；
    /// 到达或超过截至时刻则撤销证书并要求立即重核。
    /// </summary>
    public SafetySyncResult NotifyOrdinaryAttributeSync(EntityHandle entity, long nowTick)
    {
        if (!IsOwned(entity))
        {
            return new SafetySyncResult(SafetySyncStatus.InvalidHandle, default);
        }

        if (nowTick < 0)
        {
            return new SafetySyncResult(SafetySyncStatus.InvalidInput, default);
        }

        if (!TryGetCurrentEntry(entity, out CertificateEntry entry))
        {
            return new SafetySyncResult(SafetySyncStatus.NoCertificate, default);
        }

        SafetyCertificate certificate = entry.Certificate;
        if (nowTick < certificate.IssuedTick)
        {
            return new SafetySyncResult(SafetySyncStatus.InvalidInput, certificate);
        }

        if (nowTick >= certificate.ExpiresTick)
        {
            RemoveCertificate(entity);
            return new SafetySyncResult(SafetySyncStatus.RecheckRequired, default);
        }

        return new SafetySyncResult(SafetySyncStatus.Retained, certificate);
    }

    /// <summary>
    /// 新运动计划事件：撤销旧证书，经 A08 重建预测/预约并发布到 A03；新计划可证明时立即重签证书，
    /// 否则保守落入无窗口状态等待实际检查或后续新计划。
    /// </summary>
    public SafetyOperationResult ApplyMotionChange(EntityHandle entity, MotionPlan plan, long nowTick)
    {
        if (!IsOwned(entity))
        {
            return new SafetyOperationResult(SafetyOperationStatus.InvalidHandle, default);
        }

        if (nowTick < 0 || !IsValidMotion(plan))
        {
            return new SafetyOperationResult(SafetyOperationStatus.InvalidInput, default);
        }

        if (movement.TryGetPending(entity, out _))
        {
            return new SafetyOperationResult(SafetyOperationStatus.Conflict, default);
        }

        if (!TryGetActualForMaintenance(entity, out EntitySnapshot snapshot))
        {
            return new SafetyOperationResult(SafetyOperationStatus.NotRegistered, default);
        }

        if (!backend.TryGetReservation(entity, out _))
        {
            return new SafetyOperationResult(SafetyOperationStatus.NotRegistered, default);
        }

        RemoveCertificate(entity);
        RemoveCertificatesForSlot(entity.Slot, entity);
        FatRegionResult invalidated = backend.InvalidateMotion(entity, nowTick);
        if (IsBackendFailure(invalidated.Outcome))
        {
            return new SafetyOperationResult(SafetyOperationStatus.Rejected, default);
        }

        RealPose current = new RealPose(
            entity,
            snapshot.Position,
            snapshot.Orientation,
            snapshot.PoseVersion,
            snapshot.ShapeVersion);
        FatRegionResult currentChecked = backend.ApplyActual(entity, current, snapshot.Shape, nowTick);
        if (IsBackendFailure(currentChecked.Outcome))
        {
            return new SafetyOperationResult(SafetyOperationStatus.Rejected, default);
        }

        FatRegionResult applied = backend.ApplyMotion(entity, plan, nowTick);
        if (IsBackendFailure(applied.Outcome))
        {
            return new SafetyOperationResult(SafetyOperationStatus.Rejected, default);
        }

        WriteStatus write = movement.SetMotion(entity, plan);
        if (write != WriteStatus.Queued)
        {
            return new SafetyOperationResult(SafetyOperationStatus.Rejected, default);
        }

        movement.Commit();
        SafetyIssueResult issued = IssueCertificate(entity, nowTick);
        if (issued.Status == SafetyIssueStatus.Issued)
        {
            return new SafetyOperationResult(SafetyOperationStatus.Reissued, issued.Certificate);
        }

        return new SafetyOperationResult(SafetyOperationStatus.AppliedNoWindow, default);
    }

    /// <summary>
    /// 朝向/转向变化：撤销证书，先把新朝向交 A08 以实际几何判定/重建后再发布到 A03；
    /// 旧运动证据按 A08 规则失效，当前无向前窗口，成功返回 AppliedNoWindow。
    /// </summary>
    public SafetyOperationResult ApplyOrientationChange(EntityHandle entity, Rotation orientation, long nowTick)
        => ApplyFrameOrientation(entity, orientation, nowTick, null, 1);

    // Frame-final position + rotation: geometry is evaluated once, logical accepted pose versions remain intact.
    internal SafetyOperationResult ApplyFrameOrientation(EntityHandle entity, Rotation orientation, long nowTick,
        Position? finalPosition, int poseWrites)
    {
        if (!IsOwned(entity))
        {
            return new SafetyOperationResult(SafetyOperationStatus.InvalidHandle, default);
        }

        if (nowTick < 0 || poseWrites <= 0 || !IsValidRotation(orientation))
        {
            return new SafetyOperationResult(SafetyOperationStatus.InvalidInput, default);
        }

        if (!TryPrepareChange(entity, out EntitySnapshot snapshot, out FatRegionSnapshot region))
        {
            return ChangeFailure(entity, snapshot, region);
        }

        RemoveCertificate(entity);
        RemoveCertificatesForSlot(entity.Slot, entity);
        FatRegionResult invalidated = backend.InvalidateMotion(entity, nowTick);
        if (IsBackendFailure(invalidated.Outcome))
        {
            return new SafetyOperationResult(SafetyOperationStatus.Rejected, default);
        }

        RealPose proposed = new RealPose(
            entity,
            finalPosition ?? snapshot.Position,
            orientation,
            snapshot.PoseVersion + poseWrites,
            snapshot.ShapeVersion);
        FatRegionResult result = backend.ApplyActual(entity, proposed, snapshot.Shape, nowTick);
        if (IsBackendFailure(result.Outcome))
        {
            return new SafetyOperationResult(SafetyOperationStatus.Rejected, default);
        }

        if (poseWrites > 1 && movement.SetPosition(entity, proposed.Position, poseWrites - 1) != WriteStatus.Queued)
        {
            return new SafetyOperationResult(SafetyOperationStatus.Rejected, default);
        }
        WriteStatus write = movement.SetOrientation(entity, orientation);
        if (write != WriteStatus.Queued || movement.InvalidateMotion(entity) != WriteStatus.Queued)
        {
            return new SafetyOperationResult(SafetyOperationStatus.Rejected, default);
        }

        movement.Commit();
        return new SafetyOperationResult(SafetyOperationStatus.AppliedNoWindow, default);
    }

    // One effective final pose/shape geometry maintenance. Unchanged final state never enters this path.
    internal SafetyOperationResult ApplyEffectiveTransform(EntityHandle entity, Position position, Rotation orientation,
        ShapeConfig shape, long nowTick)
    {
        if (!IsOwned(entity)) return new SafetyOperationResult(SafetyOperationStatus.InvalidHandle, default);
        if (nowTick < 0 || !IsFinite(position) || !IsValidRotation(orientation) || !IsValidShape(shape))
            return new SafetyOperationResult(SafetyOperationStatus.InvalidInput, default);
        if (!TryPrepareChange(entity, out EntitySnapshot snapshot, out FatRegionSnapshot region))
            return ChangeFailure(entity, snapshot, region);
        bool poseChanged = snapshot.Position != position || snapshot.Orientation != orientation;
        bool shapeChanged = snapshot.Shape != shape;
        RemoveCertificate(entity);
        RemoveCertificatesForSlot(entity.Slot, entity);
        FatRegionResult invalidated = backend.InvalidateMotion(entity, nowTick);
        if (IsBackendFailure(invalidated.Outcome)) return new SafetyOperationResult(SafetyOperationStatus.Rejected, default);
        RealPose proposed = new RealPose(entity, position, orientation,
            snapshot.PoseVersion + (poseChanged ? 1 : 0), snapshot.ShapeVersion + (shapeChanged ? 1 : 0));
        if (IsBackendFailure(backend.ApplyActual(entity, proposed, shape, nowTick).Outcome))
            return new SafetyOperationResult(SafetyOperationStatus.Rejected, default);
        if (movement.ApplyEffectiveTransform(entity, position, orientation, shape, clearMotion: true) != WriteStatus.Queued)
            return new SafetyOperationResult(SafetyOperationStatus.Rejected, default);
        movement.Commit();
        return new SafetyOperationResult(SafetyOperationStatus.AppliedNoWindow, default);
    }

    /// <summary>
    /// 体型/变形变化：撤销证书，先把新体型交 A08 完整覆盖判断并必要时重建 G 后再发布到 A03；
    /// 旧运动证据失效且无向前窗口，成功返回 AppliedNoWindow。
    /// </summary>
    public SafetyOperationResult ApplyShapeChange(EntityHandle entity, ShapeConfig shape, long nowTick)
    {
        if (!IsOwned(entity))
        {
            return new SafetyOperationResult(SafetyOperationStatus.InvalidHandle, default);
        }

        if (nowTick < 0 || !IsValidShape(shape))
        {
            return new SafetyOperationResult(SafetyOperationStatus.InvalidInput, default);
        }

        if (!TryPrepareChange(entity, out EntitySnapshot snapshot, out FatRegionSnapshot region))
        {
            return ChangeFailure(entity, snapshot, region);
        }

        RemoveCertificate(entity);
        RemoveCertificatesForSlot(entity.Slot, entity);
        FatRegionResult invalidated = backend.InvalidateMotion(entity, nowTick);
        if (IsBackendFailure(invalidated.Outcome))
        {
            return new SafetyOperationResult(SafetyOperationStatus.Rejected, default);
        }

        RealPose proposed = new RealPose(
            entity,
            snapshot.Position,
            snapshot.Orientation,
            snapshot.PoseVersion,
            snapshot.ShapeVersion + 1);
        FatRegionResult result = backend.ApplyActual(entity, proposed, shape, nowTick);
        if (IsBackendFailure(result.Outcome))
        {
            return new SafetyOperationResult(SafetyOperationStatus.Rejected, default);
        }

        WriteStatus write = movement.SetShape(entity, shape);
        if (write != WriteStatus.Queued || movement.InvalidateMotion(entity) != WriteStatus.Queued)
        {
            return new SafetyOperationResult(SafetyOperationStatus.Rejected, default);
        }

        movement.Commit();
        return new SafetyOperationResult(SafetyOperationStatus.AppliedNoWindow, default);
    }

    /// <summary>
    /// 失效事件：立即撤销证书，经 A08 作废旧运动证据与预约并对当前实际值做一次保守几何重核；
    /// 无向前窗口，返回 AppliedNoWindow；无效或未登记实体返回对应失败类别。
    /// </summary>
    public SafetyOperationResult NotifyInvalidation(EntityHandle entity, long nowTick)
    {
        if (!IsOwned(entity))
        {
            return new SafetyOperationResult(SafetyOperationStatus.InvalidHandle, default);
        }

        if (nowTick < 0)
        {
            return new SafetyOperationResult(SafetyOperationStatus.InvalidInput, default);
        }

        if (movement.TryGetPending(entity, out _))
        {
            return new SafetyOperationResult(SafetyOperationStatus.Conflict, default);
        }

        if (!TryGetActualForMaintenance(entity, out EntitySnapshot snapshot) ||
            !backend.TryGetSnapshot(entity, out FatRegionSnapshot region))
        {
            RemoveCertificate(entity);
            return new SafetyOperationResult(SafetyOperationStatus.NotRegistered, default);
        }

        RemoveCertificate(entity);
        RemoveCertificatesForSlot(entity.Slot, entity);
        FatRegionResult invalidated = backend.InvalidateMotion(entity, nowTick);
        if (IsBackendFailure(invalidated.Outcome))
        {
            return new SafetyOperationResult(SafetyOperationStatus.Rejected, default);
        }

        RealPose current = new RealPose(
            entity,
            snapshot.Position,
            snapshot.Orientation,
            snapshot.PoseVersion,
            snapshot.ShapeVersion);
        FatRegionResult checkedActual = backend.ApplyActual(entity, current, snapshot.Shape, nowTick);
        if (IsBackendFailure(checkedActual.Outcome))
        {
            return new SafetyOperationResult(SafetyOperationStatus.Rejected, default);
        }

        if (movement.InvalidateMotion(entity) != WriteStatus.Queued)
        {
            return new SafetyOperationResult(SafetyOperationStatus.Rejected, default);
        }

        movement.Commit();
        return new SafetyOperationResult(SafetyOperationStatus.AppliedNoWindow, default);
    }

    /// <summary>只为原精确捷径漏掉的真实越界样本借用旧期。无证明时保持一般重核。</summary>
    private FatRegionBackend.OrdinaryLimit CaptureOrdinaryLimit(EntityHandle entity, Position position,
        long nowTick, in EntitySnapshot snapshot)
    {
        if (!TryGetCurrentEntry(entity, out CertificateEntry entry) || entry.CheckActual ||
            !entry.CoveredFatBounds.IsValid || !SameAuthority(entity, in snapshot))
        {
            return default;
        }
        SafetyCertificate cert = entry.Certificate;
        if (nowTick < cert.IssuedTick || nowTick >= cert.ExpiresTick || nowTick >= cert.Plan.ValidUntilTick ||
            cert.Plan.Trust != MotionTrust.GuaranteedLinear || !MatchesCertificateGeometry(in snapshot, in cert) ||
            !IsOnPath(in cert, position, nowTick, out bool exact) || !exact ||
            !backend.TryGetReservation(entity, out FatReservation ticket) || ticket.Revision != cert.ReservationRevision ||
            ticket.DueTick < cert.ExpiresTick)
        {
            return default;
        }
        WorldBounds actual;
        try
        {
            actual = ShapeGeometry.ComputeBounds(cert.Shape, position, cert.Orientation);
        }
        catch (ArgumentException)
        {
            return default;
        }
        return new FatRegionBackend.OrdinaryLimit(backend, ticket, nowTick, cert.Shape, cert.ShapeVersion,
            cert.Orientation, cert.Plan, entry.CoveredFatBounds, actual);
    }

    private bool SameAuthority(EntityHandle entity, in EntitySnapshot snapshot)
    {
        return movement.Handles.TryResolveWritable(entity, out _) && !movement.TryGetPending(entity, out _) &&
            movement.TryGetLatest(entity, out EntitySnapshot current) && current == snapshot &&
            TryGetActualForMaintenance(entity, out EntitySnapshot authoritative) && authoritative == snapshot;
    }

#if C2_ATOMIC_TEST
    // 仅用于测试写钩，正式构建不会为重核分配委托或安装监视。
    private FatRegionBackend.LimitWatch WatchRevocation(EntityHandle entity, EntitySnapshot snapshot)
    {
        long issued = IssuedCertificateCount;
        long revoked = RevokedCertificateCount;
        bool transaction = certificateTransactionActive;
        return new FatRegionBackend.LimitWatch(backend, () => certificateTransactionActive == transaction &&
            IssuedCertificateCount == issued && RevokedCertificateCount == revoked + 1 &&
            !certificates.ContainsKey(entity.Slot) && SameAuthority(entity, in snapshot));
    }
#endif

    private SafetySampleResult RecheckAndPublish(
        EntityHandle entity,
        Position position,
        long nowTick,
        bool keepMotion,
        int acceptedWriteCount,
        bool hasSnapshot,
        in EntitySnapshot workingSnapshot,
        bool certificateKnownAbsent)
    {
        if (movement.TryGetPending(entity, out _))
        {
            RemoveCertificate(entity);
            return SampleResult(SafetySampleStatus.Conflict);
        }

        EntitySnapshot snapshot;
        if (hasSnapshot)
        {
            snapshot = workingSnapshot;
        }
        else if (!TryGetActualForMaintenance(entity, out snapshot))
        {
            RemoveCertificate(entity);
            return SampleResult(SafetySampleStatus.InvalidHandle);
        }

        FatRegionBackend.OrdinaryLimit limit = keepMotion && !certificateKnownAbsent
            ? CaptureOrdinaryLimit(entity, position, nowTick, in snapshot)
            : default;
        FatRegionResult checkedActual;
#if C2_ATOMIC_TEST
        using (limit.Captured ? WatchRevocation(entity, snapshot) : null)
#endif
        {
            if (!certificateKnownAbsent)
            {
                bool removed = RemoveCertificate(entity);
                if (limit.Captured && (!removed || certificates.ContainsKey(entity.Slot) ||
                    !SameAuthority(entity, in snapshot) || !limit.BeforeWrite(backend, entity, nowTick)
#if C2_ATOMIC_TEST
                    || backend.ActiveWatch?.Valid != true
#endif
                    ))
                {
                    limit = default;
                }
            }
#if !C2_ATOMIC_TEST
            if (!keepMotion && hasSnapshot && certificateKnownAbsent)
            {
                checkedActual = backend.InvalidateAndApplySample(entity, nowTick, position, snapshot.Orientation,
                    snapshot.PoseVersion, acceptedWriteCount, snapshot.ShapeVersion, snapshot.Shape, in limit);
            }
            else
#endif
            {
                if (!keepMotion)
                {
                    FatRegionResult invalidated = backend.InvalidateMotion(entity, nowTick);
                    if (IsBackendFailure(invalidated.Outcome))
                    {
                        RejectedSampleCount++;
                        return SampleResult(SafetySampleStatus.RecheckRejected);
                    }
                }

                RealPose proposed = new RealPose(
                    entity,
                    position,
                    snapshot.Orientation,
                    snapshot.PoseVersion + acceptedWriteCount,
                    snapshot.ShapeVersion);
                checkedActual = limit.Captured
                    ? backend.ApplyOrdinaryActual(entity, proposed, snapshot.Shape, nowTick, in limit)
                    : backend.ApplyActual(entity, proposed, snapshot.Shape, nowTick);
            }
        }
        if (IsBackendFailure(checkedActual.Outcome))
        {
            RejectedSampleCount++;
            return SampleResult(SafetySampleStatus.RecheckRejected);
        }

        WriteStatus write = movement.WriteAndCommitSample(entity, position, acceptedWriteCount, keepMotion, hasSnapshot);
        if (write != WriteStatus.Queued)
        {
            RejectedSampleCount++;
            return SampleResult(SafetySampleStatus.RecheckRejected);
        }

        RecheckSampleCount++;
        if (keepMotion)
        {
            SafetyIssueResult issued = IssueCertificate(entity, nowTick);
            if (issued.Status == SafetyIssueStatus.Issued)
            {
                return new SafetySampleResult(
                    SafetySampleStatus.RecheckedAndReissued,
                    issued.Certificate,
                    position,
                    true);
            }
        }

        return new SafetySampleResult(
            SafetySampleStatus.RecheckedPoseWritten,
            default,
            position,
            true);
    }

    private bool TryPrepareChange(EntityHandle entity, out EntitySnapshot snapshot, out FatRegionSnapshot region)
    {
        snapshot = default;
        region = null!;
        if (movement.TryGetPending(entity, out _))
        {
            return false;
        }

        return TryGetActualForMaintenance(entity, out snapshot) && backend.TryGetSnapshot(entity, out region);
    }

    private SafetyOperationResult ChangeFailure(
        EntityHandle entity,
        EntitySnapshot snapshot,
        FatRegionSnapshot region)
    {
        if (movement.TryGetPending(entity, out _))
        {
            return new SafetyOperationResult(SafetyOperationStatus.Conflict, default);
        }

        if (snapshot == default || region is null)
        {
            RemoveCertificate(entity);
            return new SafetyOperationResult(SafetyOperationStatus.NotRegistered, default);
        }

        RemoveCertificate(entity);
        return new SafetyOperationResult(SafetyOperationStatus.Conflict, default);
    }

    private bool TryReadForMaintenance(EntityHandle entity, in SafetyCertificate certificate, out EntitySnapshot snapshot)
    {
        if (!TryGetActualForMaintenance(entity, out snapshot))
        {
            return false;
        }

        return MatchesCertificateGeometry(in snapshot, in certificate);
    }

    private static bool MatchesCertificateGeometry(in EntitySnapshot snapshot, in SafetyCertificate certificate)
    {
        return snapshot.Orientation == certificate.Orientation &&
            snapshot.Shape == certificate.Shape &&
            snapshot.ShapeVersion == certificate.ShapeVersion &&
            snapshot.HasMotionPlan &&
            snapshot.MotionPlan == certificate.Plan &&
            snapshot.PoseVersion >= certificate.PoseVersion;
    }

    private static bool ProofGeometryMatches(EntitySnapshot snapshot, in FatRegionBackend.PredictionRegion region)
    {
        if (snapshot.Orientation != region.Pose.Orientation ||
            snapshot.ShapeVersion != region.Pose.ShapeVersion ||
            snapshot.Shape != region.Shape)
        {
            return false;
        }

        if (snapshot.HasMotionPlan != region.Plan.HasValue)
        {
            return false;
        }

        return !snapshot.HasMotionPlan || snapshot.MotionPlan == region.Plan!.Value;
    }

    private bool IsOnPath(in SafetyCertificate certificate, Position position, long nowTick, out bool exactPath)
    {
        exactPath = false;
        if (nowTick < certificate.IssuedTick)
        {
            return false;
        }

        double seconds = (nowTick - certificate.IssuedTick) / (double)settings.TicksPerSecond;
        Position start = certificate.StartPosition;
        Position velocity = certificate.VelocityPerSecond;
        double expectedX = start.X + velocity.X * seconds;
        double expectedY = start.Y + velocity.Y * seconds;
        double expectedZ = start.Z + velocity.Z * seconds;
        if (!double.IsFinite(expectedX) || !double.IsFinite(expectedY) || !double.IsFinite(expectedZ))
        {
            return false;
        }

        exactPath = position.X == expectedX && position.Y == expectedY && position.Z == expectedZ;
        return exactPath || (Math.Abs(position.X - expectedX) <= PositionTolerance &&
            Math.Abs(position.Y - expectedY) <= PositionTolerance &&
            Math.Abs(position.Z - expectedZ) <= PositionTolerance);
    }

    // 普通形体的零中心单位朝向在签证时证明；只存一个类型码，不扩张热证书盒字段。
    private const byte DirectPoint = 1, DirectBox = 2, DirectSphere = 3, DirectCapsule = 4;
    private static byte SelectDirectShape(in SafetyCertificate certificate, in WorldBounds covered, double cellWidth)
    {
        ShapeConfig shape = certificate.Shape;
        Rotation rotation = certificate.Orientation;
        if (!covered.IsValid || !ShapeGeometry.IsValidShape(shape)
            || shape.LocalCenter.X != 0 || shape.LocalCenter.Y != 0 || shape.LocalCenter.Z != 0
            || rotation.X != 0 || rotation.Y != 0 || rotation.Z != 0 || rotation.W != 1)
            return 0;

        // 大体型及特殊几何保留原证明，不在每样本重新核体型有效性。
        double halfCell = cellWidth * 0.5;
        switch (shape.Kind)
        {
            case ShapeKind.Box:
                if (shape.Size.X > cellWidth || shape.Size.Y > cellWidth || shape.Size.Z > cellWidth) return 0;
                return shape.Size.X == 0 && shape.Size.Y == 0 && shape.Size.Z == 0 ? DirectPoint : DirectBox;
            case ShapeKind.Sphere:
                if (shape.Radius > halfCell) return 0;
                return shape.Radius == 0 ? DirectPoint : DirectSphere;
            case ShapeKind.Capsule:
                if (shape.Radius > halfCell || shape.Height > cellWidth) return 0;
                return shape.Radius == 0 && shape.Height == 0 ? DirectPoint : DirectCapsule;
            default:
                return 0;
        }
    }

    // 使用原 ShapeGeometry 的精确运算次序：盒/球 p±extent，胶囊 Y (p±segment)±radius；
    // 没有近似扣减范围，也不物化 B。返回false时调用者按原路径完整证明。
    private static bool DirectShapeCovered(in CertificateEntry entry, in Position p)
    {
        ref readonly WorldBounds a = ref entry.CoveredFatBounds;
        if (entry.DirectShape == DirectPoint)
            return p.X >= a.MinX && p.X <= a.MaxX && p.Y >= a.MinY && p.Y <= a.MaxY
                && p.Z >= a.MinZ && p.Z <= a.MaxZ;

        ShapeConfig shape = entry.Certificate.Shape;
        double x, y, z;
        if (entry.DirectShape == DirectBox)
        {
            x = shape.Size.X * 0.5; y = shape.Size.Y * 0.5; z = shape.Size.Z * 0.5;
        }
        else
        {
            x = y = z = shape.Radius;
        }

        if (!(p.X - x >= a.MinX && p.X + x <= a.MaxX
            && p.Z - z >= a.MinZ && p.Z + z <= a.MaxZ)) return false;
        if (entry.DirectShape == DirectCapsule)
        {
            double segment = Math.Max(0, shape.Height * 0.5 - shape.Radius);
            return (p.Y - segment) - y >= a.MinY && (p.Y + segment) + y <= a.MaxY;
        }
        return p.Y - y >= a.MinY && p.Y + y <= a.MaxY;
    }

    /// <summary>即使路径坐标精确命中，舍入后的实际闭盒 B 也须包含在签发时由真实 G 覆盖的 A 内。</summary>
    private static bool IsApproximationCovered(in CertificateEntry entry, Position position)
    {
        if (entry.DirectShape != 0 && DirectShapeCovered(in entry, in position))
            return true;

        if (!entry.CoveredFatBounds.IsValid)
        {
            return false;
        }

        try
        {
            ref readonly SafetyCertificate certificate = ref entry.Certificate;
            WorldBounds bounds = ShapeGeometry.ComputeBounds(certificate.Shape, position, certificate.Orientation);
            return bounds.IsValid && entry.CoveredFatBounds.Contains(bounds);
        }
        catch (ArgumentException)
        {
            return false;
        }
    }

    /// <summary>直接按槽取候选后必须核对其完整世代，旧柄不能读或撤新代证书。</summary>
    // 只允许剩余可信扫掠仍在旧有效盒内的运动计划变更。将原窗口重锚至当前真实位置，之后每次采样都要核真实盒。
    internal bool TryTurnWithinWindow(EntityHandle entity, in EntitySnapshot state, MotionPlan plan, long now)
    {
        if (!DirectHost || !IsOwned(entity) || !IsValidMotion(plan)
            || !TryGetCurrentEntry(entity, out var entry)
            || movement.TryGetPending(entity, out _)) return false;
        var prior = entry.Certificate;
        if (now <= prior.IssuedTick || now >= prior.ExpiresTick || prior.ExpiresTick != plan.ValidUntilTick
            || prior.Plan.ValidUntilTick != prior.ExpiresTick || plan.Trust != MotionTrust.GuaranteedLinear
            || prior.Plan.Trust != MotionTrust.GuaranteedLinear || !MatchesCertificateGeometry(in state, in prior)
            || state.PoseVersion <= prior.PoseVersion || !IsOnPath(in prior, state.Position, now, out bool exact) || !exact)
            return false;
        WorldBounds tight = ShapeGeometry.ComputeBounds(state.Shape, state.Position, state.Orientation);
        if (!backend.TryTurnInside(entity, new RealPose(entity,state.Position,state.Orientation,state.PoseVersion,state.ShapeVersion),
                state.Shape,prior.Plan,plan,now,prior.ReservationRevision,entry.CoveredFatBounds,state.Orientation,in tight,out var sweep))
            return false;
        var updated = prior with { Plan = plan, IssuedTick = now, EffectiveHorizonTicks = prior.ExpiresTick-now,
            StartPosition = state.Position, PoseVersion = state.PoseVersion,
            Sweep = new SweepBounds(sweep.MinX,sweep.MinY,sweep.MinZ,sweep.MaxX,sweep.MaxY,sweep.MaxZ) };
        certificates[entity.Slot] = new CertificateEntry(updated, in entry);
        return true;
    }

    // A visual orientation update retains the original motion and physical ticket
    // only if both actual geometries and the remaining guaranteed sweep fit A.
    internal bool TryOrientWithinWindow(EntityHandle entity, in EntitySnapshot state, Rotation orientation, long now, Position? finalPosition=null)
    {
        if (!DirectHost || !IsOwned(entity) || !IsValidRotation(orientation)
            || !TryGetCurrentEntry(entity, out var entry) || movement.TryGetPending(entity, out _))
            return false;
        var prior = entry.Certificate;
        Position position=finalPosition ?? state.Position;
        if (now < prior.IssuedTick || now >= prior.ExpiresTick || prior.Plan.ValidUntilTick != prior.ExpiresTick
            || prior.Plan.Trust != MotionTrust.GuaranteedLinear || !MatchesCertificateGeometry(in state, in prior)
            || !IsOnPath(in prior, position, now, out bool exact) || !exact)
            return false;
        WorldBounds oldTight = ShapeGeometry.ComputeBounds(state.Shape, position, state.Orientation);
        if (!entry.CoveredFatBounds.Contains(oldTight)) return false;
        WorldBounds tight = orientation == state.Orientation ? oldTight
            : ShapeGeometry.ComputeBounds(state.Shape, position, orientation);
        long version = state.PoseVersion + 1;
        if (!backend.TryTurnInside(entity, new RealPose(entity,position,orientation,version,state.ShapeVersion),
                state.Shape,prior.Plan,prior.Plan,now,prior.ReservationRevision,entry.CoveredFatBounds,state.Orientation,in tight,out var sweep))
            return false;
        var updated = prior with { IssuedTick = now, EffectiveHorizonTicks = prior.ExpiresTick-now,
            StartPosition = position, PoseVersion = version, Orientation = orientation,
            Sweep = new SweepBounds(sweep.MinX,sweep.MinY,sweep.MinZ,sweep.MaxX,sweep.MaxY,sweep.MaxZ) };
        certificates[entity.Slot] = new CertificateEntry(updated, entry.CoveredFatBounds, settings.CellWidth, checkActual: true);
        return true;
    }

    private bool TryGetCurrentEntry(EntityHandle entity, out CertificateEntry entry)
    {
        if (certificates.TryGetValue(entity.Slot, out entry) && entry.Certificate.Entity == entity)
        {
            return true;
        }
        entry = default;
        return false;
    }

    private bool RemoveCertificate(EntityHandle entity)
    {
#if C2_ATOMIC_TEST
        backend.ActiveWatch?.Removing();
#endif
        if (!TryGetCurrentEntry(entity, out CertificateEntry previous))
        {
            return false;
        }

        if (certificates.Remove(entity.Slot))
        {
            RevokedCertificateCount++;
#if C2_ATOMIC_TEST
            if (certificateTransactionActive)
            {
                AfterCertificateWrite?.Invoke("revoke");
            }
#endif
            return true;
        }

        return false;
    }

    private void RemoveCertificatesForSlot(int slot, EntityHandle keep)
    {
#if C2_ATOMIC_TEST
        global::WorldSpatial.V1.Contracts.X07StructureDiagnostics.Count("New.Visit.Entity.SafetyWindowBook.SlotLookup", 1);
#endif
        if (certificates.TryGetValue(slot, out CertificateEntry entry) && entry.Certificate.Entity != keep)
        {
            RemoveCertificate(entry.Certificate.Entity);
        }
    }

    private bool IsOwned(EntityHandle entity)
    {
        return entity.Owner == owner && entity.Slot >= 0 && entity.Generation > 0;
    }

    private static bool IsFinite(Position value)
    {
        return double.IsFinite(value.X) && double.IsFinite(value.Y) && double.IsFinite(value.Z);
    }

    private static bool IsValidMotion(MotionPlan plan)
    {
        return IsFinite(plan.VelocityPerSecond) &&
            plan.ValidUntilTick >= 0 &&
            (plan.Trust == MotionTrust.InstantaneousOnly || plan.Trust == MotionTrust.GuaranteedLinear);
    }

    private static bool IsValidRotation(Rotation rotation)
    {
        if (!double.IsFinite(rotation.X) || !double.IsFinite(rotation.Y) ||
            !double.IsFinite(rotation.Z) || !double.IsFinite(rotation.W))
        {
            return false;
        }

        double normSquared = rotation.X * rotation.X + rotation.Y * rotation.Y +
            rotation.Z * rotation.Z + rotation.W * rotation.W;
        return double.IsFinite(normSquared) && Math.Abs(normSquared - 1.0) <= RotationNormTolerance;
    }

    private static bool IsValidShape(ShapeConfig shape)
    {
        if (!IsFinite(shape.LocalCenter) || !IsFinite(shape.Size) ||
            !double.IsFinite(shape.Radius) || !double.IsFinite(shape.Height))
        {
            return false;
        }

        switch (shape.Kind)
        {
            case ShapeKind.Box:
            {
                return shape.Size.X > 0 && shape.Size.Y > 0 && shape.Size.Z > 0;
            }
            case ShapeKind.Sphere:
            {
                return shape.Radius > 0;
            }
            case ShapeKind.Capsule:
            {
                return shape.Radius > 0 && shape.Height > 0;
            }
            default:
            {
                return false;
            }
        }
    }

    private static bool IsBackendFailure(FatRegionOutcome outcome)
    {
        return outcome == FatRegionOutcome.InvalidHandle ||
            outcome == FatRegionOutcome.InvalidInput ||
            outcome == FatRegionOutcome.NotRegistered ||
            outcome == FatRegionOutcome.AlreadyRegistered ||
            outcome == FatRegionOutcome.MembershipRejected;
    }

    private static SafetySampleResult SampleResult(SafetySampleStatus status)
    {
        return new SafetySampleResult(status, default, default, false);
    }
}
