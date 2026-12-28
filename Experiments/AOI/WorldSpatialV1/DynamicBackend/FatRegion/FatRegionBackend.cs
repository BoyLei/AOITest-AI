using System;
using System.Collections.Generic;
using WorldSpatial.V1.Contracts;
using WorldSpatial.V1.Geometry;
using WorldSpatial.V1.Membership.Delta;
using WorldSpatial.V1.Ports;

[assembly: System.Runtime.CompilerServices.InternalsVisibleTo("WorldSpatial.A10")]
[assembly: System.Runtime.CompilerServices.InternalsVisibleTo("WorldSpatial.A23")]
[assembly: System.Runtime.CompilerServices.InternalsVisibleTo("WorldSpatial.A24")]

namespace WorldSpatial.V1.DynamicBackend.FatRegion;

/// <summary>
/// 单世界单写者的动态抗抖区带后端：为每个稳定实体维护正式 A、真实紧致 B 标量、完整登记 G 与单实体复查预约。
/// 使用 A05 直接计算保守 A（不物化 B）、使用 A06 原子写入正式成员差量；预测只在已证明 G 内扩 A，
/// 不提前登记预测格，实际跨界只按真实目标重建局部 A/G，转向保留已安全扩过的边，失效运动使旧预约修订作废。
/// </summary>
public sealed class FatRegionBackend
{
    private enum ExpansionKind
    {
        None,
        Contained,
        Expanded,
        Truncated,
        Blocked
    }

    /// <summary>单个实体的正式抗抖外盒、紧致形状标量、已登记格集合与当前预约/计划。</summary>
    private sealed class EntityRegion
    {
        /// <summary>以初建结果创建记录；后续 A/G 与预约由后端单写者维护。</summary>
        public EntityRegion(WorldBounds fatBounds, WorldBounds tightBounds, CellKey[] cells, RealPose pose, ShapeConfig shape, MotionPlan? plan)
        {
            FatBounds = fatBounds;
            TightBounds = tightBounds;
            OrderedCells = cells;
            Cells = new HashSet<CellKey>(cells);
            LastPose = pose;
            Shape = shape;
            Plan = plan;
        }

        /// <summary>当前已发布正式抗抖外盒 A。</summary>
        public WorldBounds FatBounds { get; set; }

        /// <summary>当前真实形状的紧致外接标量 B，用于包含与预约判断。</summary>
        public WorldBounds TightBounds { get; set; }

        /// <summary>当前正式登记在 A06 的完整格集合 G；始终完整覆盖 A 与真实 B。</summary>
        public HashSet<CellKey> Cells { get; set; }

        // 保留初建或重建时已排序的数组，只替换不原地写入，供位姿采样借读变更前的覆盖。
        public CellKey[] OrderedCells { get; set; }

        /// <summary>最近一次权威实际位姿。</summary>
        public RealPose LastPose;

        /// <summary>最近一次权威冷形状配置。</summary>
        public ShapeConfig Shape { get; set; }

        /// <summary>当前有效运动计划；null 表示没有可信运动依据。</summary>
        public MotionPlan? Plan;

        /// <summary>单调预约修订号；每次重签或作废递增。</summary>
        public long ReservationRevision { get; set; }

        /// <summary>下一次必须读取权威实际值复查的绝对 tick。</summary>
        public long NextCheckTick { get; set; }
    }

    /// <summary>仅在精确普通样本逃出签发区域时借用原预约。仅本次同步复查有效，不保存格跨度。</summary>
    internal readonly ref struct OrdinaryLimit
    {
        private readonly EntityRegion? original;
        private readonly FatReservation ticket;
        private readonly long tick;
        private readonly RealPose previous;
        private readonly ShapeConfig shape;
        private readonly MotionPlan plan;
        private readonly WorldBounds priorTight;
        private readonly WorldBounds priorFat;
        private readonly WorldBounds actual;
        private readonly HashSet<CellKey>? cells;
        private readonly CellKey[]? ordered;

        internal OrdinaryLimit(FatRegionBackend backend, FatReservation reservation, long now,
            ShapeConfig expectedShape, long shapeVersion, Rotation orientation, MotionPlan expectedPlan,
            WorldBounds covered, WorldBounds bounds)
        {
            this = default;
            if (!backend.IsOwned(reservation.Entity) || now >= reservation.DueTick || now >= expectedPlan.ValidUntilTick ||
                !bounds.IsValid || !covered.IsValid || covered.Contains(bounds) ||
                !backend.regions.TryGetValue(reservation.Entity, out EntityRegion? region) ||
                region.LastPose.Owner != reservation.Entity || region.LastPose.ShapeVersion != shapeVersion ||
                region.LastPose.Orientation != orientation || region.Shape != expectedShape || region.Plan != expectedPlan ||
                region.ReservationRevision != reservation.Revision || region.NextCheckTick != reservation.DueTick ||
                region.FatBounds != covered)
            {
                return;
            }
            original = region;
            ticket = reservation;
            tick = now;
            previous = region.LastPose;
            shape = expectedShape;
            plan = expectedPlan;
            priorTight = region.TightBounds;
            priorFat = covered;
            actual = bounds;
            cells = region.Cells;
            ordered = region.OrderedCells;
        }

        internal bool Captured => original != null;

        private bool Matches(FatRegionBackend backend, EntityHandle entity, long now, object current)
        {
            return original != null && ticket.Entity == entity && now == tick && now < ticket.DueTick &&
                ReferenceEquals(original, current) && backend.regions.TryGetValue(entity, out EntityRegion? mapped) &&
                ReferenceEquals(original, mapped) && original.ReservationRevision == ticket.Revision &&
                original.NextCheckTick == ticket.DueTick && original.Plan == plan && original.Shape == shape &&
                original.LastPose.Orientation == previous.Orientation && original.LastPose.ShapeVersion == previous.ShapeVersion;
        }

        internal bool BeforeWrite(FatRegionBackend backend, EntityHandle entity, long now)
        {
            return original != null && Matches(backend, entity, now, original) &&
                original.LastPose == previous && original.TightBounds == priorTight && original.FatBounds == priorFat &&
                ReferenceEquals(original.Cells, cells) && ReferenceEquals(original.OrderedCells, ordered);
        }

        // 两个分支都在真实写钩返回后再查。保格支沿用旧集合，重建支只接受本次刚安装的集合。
        internal long AfterWrite(FatRegionBackend backend, object current, EntityHandle entity, long now,
            in RealPose pose, in WorldBounds tight, in WorldBounds fat,
            HashSet<CellKey>? replaced = null, CellKey[]? installed = null)
        {
#if C2_ATOMIC_TEST
            if (backend.ActiveWatch?.Valid != true)
            {
                return long.MaxValue;
            }
#endif
            return original != null && Matches(backend, entity, now, current) &&
                original.LastPose == pose && pose.Owner == entity && original.TightBounds == tight && tight == actual &&
                original.FatBounds == fat && ReferenceEquals(original.Cells, replaced ?? cells) &&
                ReferenceEquals(original.OrderedCells, installed ?? ordered) ? ticket.DueTick : long.MaxValue;
        }
    }

    /// <summary>签证时同一次查表取得的区域值和登记格。只读跨度仅供同步核验，不进入证书或事务日志。</summary>
    internal readonly ref struct PredictionRegion
    {
        internal PredictionRegion(RealPose pose, ShapeConfig shape, MotionPlan? plan, FatReservation reservation,
            WorldBounds fatBounds, ReadOnlySpan<CellKey> registeredCells)
        {
            Pose = pose;
            Shape = shape;
            Plan = plan;
            Reservation = reservation;
            FatBounds = fatBounds;
            RegisteredCells = registeredCells;
        }

        internal RealPose Pose { get; }
        internal ShapeConfig Shape { get; }
        internal MotionPlan? Plan { get; }
        internal FatReservation Reservation { get; }
        internal WorldBounds FatBounds { get; }
        internal ReadOnlySpan<CellKey> RegisteredCells { get; }
    }

    /// <summary>同一完整实体的首写前像。格数组与集合仅替换，不原地修改，因此保留旧引用即可精确恢复。</summary>
    private readonly struct RegionBefore
    {
        private readonly EntityRegion? region;
        private readonly WorldBounds fatBounds;
        private readonly WorldBounds tightBounds;
        private readonly HashSet<CellKey>? cells;
        private readonly CellKey[]? orderedCells;
        private readonly RealPose pose;
        private readonly ShapeConfig shape;
        private readonly MotionPlan? plan;
        private readonly long reservationRevision;
        private readonly long nextCheckTick;

        public RegionBefore(EntityRegion? original)
        {
            region = original;
            fatBounds = original?.FatBounds ?? default;
            tightBounds = original?.TightBounds ?? default;
            cells = original?.Cells;
            orderedCells = original?.OrderedCells;
            pose = original?.LastPose ?? default;
            shape = original?.Shape ?? default;
            plan = original?.Plan;
            reservationRevision = original?.ReservationRevision ?? 0;
            nextCheckTick = original?.NextCheckTick ?? 0;
        }

        public bool HadRegion => region is not null;

        public EntityRegion Restore()
        {
            EntityRegion previous = region ?? throw new InvalidOperationException("No original region to restore.");
            previous.FatBounds = fatBounds;
            previous.TightBounds = tightBounds;
            previous.Cells = cells!;
            previous.OrderedCells = orderedCells!;
            previous.LastPose = pose;
            previous.Shape = shape;
            previous.Plan = plan;
            previous.ReservationRevision = reservationRevision;
            previous.NextCheckTick = nextCheckTick;
            return previous;
        }
    }

    private readonly WorldSession owner;
    private readonly CellMembershipIndex membership;
    private readonly OnDemandGeometry geometry;
    private readonly FatRegionSettings settings;
    // 每个后端只存一份内缩保护距离，不增加实体/预约结构体。
    private readonly double singleCellInteriorGuard;
    private readonly Dictionary<EntityHandle, EntityRegion> regions = new();
    private readonly Dictionary<EntityHandle, RegionBefore> regionBefore = new();
    private bool regionTransactionActive;
    private bool spatialTransactionActive;
    private (long Registration, long Recheck, long Rebuild, long Expansion, long Truncation, long Invalidation, long Removed) previousCounts;

#if C2_ATOMIC_TEST
    /// <summary>仅测试构建：在已记前像的真实区域写入后注入故障，普通Release不含此入口。</summary>
    internal Action<string>? AfterRegionWrite { get; set; }

    // 仅测试宏跟踪外层撤证到写钩返回间的嵌套调用，正式构建无此状态及委托。
    internal LimitWatch? ActiveWatch { get; private set; }

    /// <summary>只允许指定外层撤证一次，内层调用或事务更换使原证明永久失效。</summary>
    internal sealed class LimitWatch : IDisposable
    {
        private readonly FatRegionBackend backend;
        private readonly LimitWatch? previous;
        private readonly Func<bool> authority;
        private int removals;
        private bool lost;

        internal LimitWatch(FatRegionBackend backend, Func<bool> authority)
        {
            this.backend = backend;
            this.authority = authority;
            previous = backend.ActiveWatch;
            previous?.Invalidate();
            backend.ActiveWatch = this;
        }

        internal bool Valid => !lost && removals == 1 && authority();

        internal void Removing()
        {
            if (++removals != 1)
            {
                Invalidate();
            }
        }

        internal void Invalidate()
        {
            lost = true;
        }

        public void Dispose()
        {
            backend.ActiveWatch = previous;
        }
    }
#endif

    /// <summary>创建绑定到世界会话、A06 成员索引与 A05 几何入口的 FatRegion 后端；所有引用须属同世界，不启动线程。</summary>
    public FatRegionBackend(WorldSession owner, CellMembershipIndex membership, OnDemandGeometry geometry, FatRegionSettings settings)
    {
        if (owner.WorldId <= 0 || owner.SessionId <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(owner));
        }
        if (membership is null)
        {
            throw new ArgumentNullException(nameof(membership));
        }
        if (geometry is null)
        {
            throw new ArgumentNullException(nameof(geometry));
        }
        if (settings is null)
        {
            throw new ArgumentNullException(nameof(settings));
        }
        if (membership.Owner != owner)
        {
            throw new ArgumentException("Membership index belongs to another world session.", nameof(membership));
        }
        this.owner = owner;
        this.membership = membership;
        this.geometry = geometry;
        this.settings = settings;
        // 有限正常宽域中，int32 格边乘法/加法/除法舍入误差均远小于 width*2^-17。
        // 极端格宽保留 PointCell 原规则（含负值除法下溢到 -0）。
        double width = settings.CellWidth;
        singleCellInteriorGuard = width >= 1e-100 && width <= 1e100
            ? width / 131072.0 : 0.0;
    }

    /// <summary>同时打开真实A08和其A06成员索引的空间事务；几何统计由调用方另行开启对应几何事务。</summary>
    internal void BeginSpatialTransaction()
    {
        if (spatialTransactionActive || regionTransactionActive)
        {
            throw new InvalidOperationException("A spatial transaction is already active.");
        }

        membership.BeginMembershipTransaction();
        BeginRegionTransaction();
        spatialTransactionActive = true;
    }

    /// <summary>局部A/G及真实双向成员确认成功后，一次释放两域撤销账。</summary>
    internal void CompleteSpatialTransaction()
    {
        RequireSpatialTransaction();
        membership.CompleteMembershipTransaction();
        CompleteRegionTransaction();
        spatialTransactionActive = false;
    }

    /// <summary>真实成员拒绝或后续失败时还原A06及区域前像，避免A/G与双向桶分属不同版本。</summary>
    internal void RollbackSpatialTransaction()
    {
        RequireSpatialTransaction();
        try
        {
            membership.RollbackMembershipTransaction();
        }
        finally
        {
            RollbackRegionTransaction();
            spatialTransactionActive = false;
        }
    }

    private void RequireSpatialTransaction()
    {
        if (!spatialTransactionActive)
        {
            throw new InvalidOperationException("No active spatial transaction.");
        }
    }

    /// <summary>开启局部A08事务，保存七项本地计数；实体前像仅在首次实际写入时记录。</summary>
    internal void BeginRegionTransaction()
    {
#if C2_ATOMIC_TEST
        ActiveWatch?.Invalidate();
#endif
        if (regionTransactionActive)
        {
            throw new InvalidOperationException("A fat region transaction is already active.");
        }

        previousCounts = (RegistrationCount, RecheckCount, RebuildCount, ExpansionCount, TruncationCount, InvalidationCount, RemovedCount);
        regionTransactionActive = true;
    }

    /// <summary>当调用方确认外部写入成功时，仅丢弃本地首写账，不提交其他域。</summary>
    internal void CompleteRegionTransaction()
    {
#if C2_ATOMIC_TEST
        ActiveWatch?.Invalidate();
#endif
        RequireRegionTransaction();
        regionBefore.Clear();
        regionTransactionActive = false;
    }

    /// <summary>恢复触及完整柄的区域前像及本地计数。调用方另行撤销A06正式桶及共享几何统计。</summary>
    internal void RollbackRegionTransaction()
    {
#if C2_ATOMIC_TEST
        ActiveWatch?.Invalidate();
#endif
        RequireRegionTransaction();
        // 先移除本批新纪录，随后恢复既有纪录，避免恢复期间额外扩大正式字典。
        foreach (KeyValuePair<EntityHandle, RegionBefore> item in regionBefore)
        {
#if C2_ATOMIC_TEST
            global::WorldSpatial.V1.Contracts.X07StructureDiagnostics.Count("New.Visit.Entity.FatRegionBackend.232", 1);
#endif
            if (!item.Value.HadRegion)
            {
                regions.Remove(item.Key);
            }
        }

        foreach (KeyValuePair<EntityHandle, RegionBefore> item in regionBefore)
        {
#if C2_ATOMIC_TEST
            global::WorldSpatial.V1.Contracts.X07StructureDiagnostics.Count("New.Visit.Entity.FatRegionBackend.240", 1);
#endif
            if (item.Value.HadRegion)
            {
                regions[item.Key] = item.Value.Restore();
            }
        }

        (RegistrationCount, RecheckCount, RebuildCount, ExpansionCount, TruncationCount, InvalidationCount, RemovedCount) = previousCounts;
        regionBefore.Clear();
        regionTransactionActive = false;
    }

    private void RequireRegionTransaction()
    {
        if (!regionTransactionActive)
        {
            throw new InvalidOperationException("No active fat region transaction.");
        }
    }

    private void RememberRegion(EntityHandle entity, EntityRegion? region)
    {
        if (regionTransactionActive && !regionBefore.ContainsKey(entity))
        {
            regionBefore.Add(entity, new RegionBefore(region));
#if C2_ATOMIC_TEST
            global::WorldSpatial.V1.Contracts.X07StructureDiagnostics.Count("Spatial.Journal.Region", 1);
#endif
        }
    }

    /// <summary>本后端唯一接受的世界会话归属。</summary>
    public WorldSession Owner => owner;

    /// <summary>本后端使用的格层、格宽、余量、时基与预测上限配置。</summary>
    public FatRegionSettings Settings => settings;

    /// <summary>成功初次登记的次数。</summary>
    public long RegistrationCount { get; private set; }

    /// <summary>实际到期或触发复核的次数（不含普通 A 内快速路径）。</summary>
    public long RecheckCount { get; private set; }

    /// <summary>按实际输入重建正式 G 的次数。</summary>
    public long RebuildCount { get; private set; }

    /// <summary>P 出 A 且整盒全格已在 G 内、只扩 A 的次数。</summary>
    public long ExpansionCount { get; private set; }

    /// <summary>P 出 A 且只能截断扩到 G 已覆盖边界的次数。</summary>
    public long TruncationCount { get; private set; }

    /// <summary>运动证据或形状/朝向变化使预约失效的次数。</summary>
    public long InvalidationCount { get; private set; }

    /// <summary>注销并清理正式成员记录的次数。</summary>
    public long RemovedCount { get; private set; }

    /// <summary>当前仍在管理的实体记录数。</summary>
    public int TrackedEntityCount => regions.Count;

    /// <summary>共享几何入口累计物化精确 BodyGeometry 的次数；FatRegion 正常登记路径应为 0。</summary>
    public long BodyBuildCount => geometry.BodyBuildCount;

    /// <summary>共享几何入口累计直接计算保守登记标量的次数。</summary>
    public long RegistrationScalarCount => geometry.RegistrationScalarCount;

#if AOI_INTEREST_R2
    // 仅证实完整相邻双格或 2x2。正证失败仍走原集合，保留越界异常与非矩形语义。
    private static bool CoversSmallGrid(CellKey[] keys, IndexLayer layer, in WorldBounds box)
    {
        if (keys.Length != 2 && keys.Length != 4) return false;
        CellKey a = keys[0], b = keys[keys.Length - 1];
        if (a.Layer != layer || b.Layer != layer) return false;
        long dx = (long)b.X - a.X, dz = (long)b.Z - a.Z;
        if (keys.Length == 2)
        {
            if (!((dx == 1 && dz == 0) || (dx == 0 && dz == 1))) return false;
        }
        else if (dx != 1 || dz != 1 ||
            keys[1].Layer != layer || keys[1].X != a.X || keys[1].Z != b.Z ||
            keys[2].Layer != layer || keys[2].X != b.X || keys[2].Z != a.Z) return false;
        return box.IsValid && box.MinX >= a.X * 8d && box.MaxX < (b.X + 1d) * 8d &&
            box.MinZ >= a.Z * 8d && box.MaxZ < (b.Z + 1d) * 8d;
    }

    /// <summary>无计划单位盒在旧外盒内时，原格逐体不变。仍按本拍更新两盒、姿态和两次预约修订。</summary>
    internal bool TryMoveCoveredUnit(EntityHandle entity, in RealPose pose, in ShapeConfig shape, long nowTick)
    {
        // 保留记录类型的字段比较顺序及 Double.Equals 对 NaN、正负零的语义。
        static bool SameRotation(in Rotation a, in Rotation b) =>
            a.X.Equals(b.X) && a.Y.Equals(b.Y) && a.Z.Equals(b.Z) && a.W.Equals(b.W);

        static bool SamePoint(in Position a, in Position b) =>
            a.X.Equals(b.X) && a.Y.Equals(b.Y) && a.Z.Equals(b.Z);

        static bool SameShape(in ShapeConfig a, in ShapeConfig b) =>
            a.Kind == b.Kind && SamePoint(a.LocalCenter, b.LocalCenter) && SamePoint(a.Size, b.Size) &&
            a.Radius.Equals(b.Radius) && a.Height.Equals(b.Height);

        // 仅与固定的 0、1 比较。变量之间仍须保留 Double.Equals 的双 NaN 语义。
        static bool IsIdentity(in Rotation value) =>
            value.X == 0d && value.Y == 0d && value.Z == 0d && value.W == 1d;

        static bool IsOrigin(in Position value) =>
            value.X == 0d && value.Y == 0d && value.Z == 0d;

        static bool IsUnitSize(in Position value) =>
            value.X == 1d && value.Y == 1d && value.Z == 1d;

        if (settings.CellWidth != 8 || settings.SafetyMargin != .25 || !IsIdentity(pose.Orientation) ||
            pose.PoseVersion < 0 || pose.ShapeVersion < 0 || shape.Kind != ShapeKind.Box ||
            !IsOrigin(shape.LocalCenter) || !IsUnitSize(shape.Size) ||
            !regions.TryGetValue(entity, out EntityRegion? region) || region.Plan.HasValue ||
            !SameRotation(region.LastPose.Orientation, pose.Orientation) || region.LastPose.ShapeVersion != pose.ShapeVersion ||
            !SameShape(region.Shape, in shape) || region.Cells.Count == 0)
        {
            return false;
        }
        Position point = pose.Position;
        WorldBounds tight = new WorldBounds(point.X - .5, point.Y - .5, point.Z - .5,
            point.X + .5, point.Y + .5, point.Z + .5);
        if (!region.FatBounds.Contains(tight))
        {
            return false;
        }

        // 对齐失效、重核的现有回调及计数。旧预约立即作废，外盒未必仍能按原余量平移。
        region.ReservationRevision++;
        region.NextCheckTick = nowTick;
        InvalidationCount++;
#if C2_ATOMIC_TEST
        if (regionTransactionActive)
        {
            AfterRegionWrite?.Invoke("invalidate");
        }
#endif
        RecheckCount++;
        // Contains 已验证同一紧盒，入口已确认固定余量，此处不需要姿态版本键。
        WorldBounds candidate = geometry.FinishCoveredRegistration(in tight, settings.SafetyMargin);
        bool covered;
        if (region.Cells.Count == 1)
        {
            // 已有点流限定八米格。二的整数次幂乘格号精确，上边界是下一格，闭盒贴边也不能通过。
            CellKey key = region.OrderedCells[0];
            double x = key.X * settings.CellWidth;
            double z = key.Z * settings.CellWidth;
            covered = key.Layer == settings.Layer && candidate.MinX >= x && candidate.MaxX < x + settings.CellWidth &&
                candidate.MinZ >= z && candidate.MaxZ < z + settings.CellWidth;
        }
        else
        {
            covered = (region.OrderedCells.Length == region.Cells.Count &&
                CoversSmallGrid(region.OrderedCells, settings.Layer, in candidate)) ||
                FatCoverageRules.AreCellsCovered(region.Cells, candidate, settings.Layer, settings.CellWidth);
        }
        region.LastPose = pose;
        region.Shape = shape;
        region.TightBounds = tight;
        if (covered)
        {
            region.FatBounds = candidate;
        }
#if C2_ATOMIC_TEST
        if (regionTransactionActive)
        {
            AfterRegionWrite?.Invoke("actual-fat");
        }
#endif
        region.ReservationRevision++;
        return true;
    }

    /// <summary>重新接入实测单位体的历史登记格。只在转入热区时执行，不创建运动证据。</summary>
    internal bool RestoreMeasuredCells(EntityHandle entity, RealPose pose, ShapeConfig shape, long nowTick, CellKey[] cells)
    {
        if (!IsOwned(entity) || regions.ContainsKey(entity) || nowTick < 0 || !IsValidActualInput(entity, pose, shape)
            || cells.Length < 1 || cells.Length > 4)
        {
            return false;
        }
        WorldBounds tight = ShapeGeometry.ComputeBounds(shape, pose.Position, pose.Orientation);
        if (!FatCoverageRules.IsBoxCovered(cells, tight, settings.Layer, settings.CellWidth))
        {
            return false;
        }
        WorldBounds full = geometry.FinishRegistrationExtent(pose, tight, settings.SafetyMargin).Bounds;
        WorldBounds fat = FatCoverageRules.IsBoxCovered(cells, full, settings.Layer, settings.CellWidth) ? full : tight;
        MembershipUpdate update = membership.SetMembership(entity, cells);
        if (!IsMembershipAccepted(update.Status))
        {
            return false;
        }
        var region = new EntityRegion(fat, tight, cells, pose, shape, null);
        regions.Add(entity, region);
        RegistrationCount++;
        Reschedule(region, nowTick, out _, out _);
        return true;
    }
#endif

    /// <summary>
    /// 初次登记：按真实位姿与冷形状计算 A、完整 G 并原子写入 A06；若有可信计划则按同规则建立初始预约与格内扩展。
    /// 无效句柄/输入或成员索引拒绝时不留下记录或桶成员。
    /// </summary>
    public FatRegionResult Register(EntityHandle entity, RealPose pose, ShapeConfig shape, MotionPlan? plan, long nowTick)
    {
        if (!IsOwned(entity))
        {
            return Failure(entity, FatRegionOutcome.InvalidHandle);
        }
        if (regions.ContainsKey(entity))
        {
            return Failure(entity, FatRegionOutcome.AlreadyRegistered);
        }
        if (nowTick < 0 || !IsValidActualInput(entity, pose, shape) || (plan.HasValue && !IsValidPlan(plan.Value)))
        {
            return Failure(entity, FatRegionOutcome.InvalidInput);
        }
        WorldBounds tightBounds = ShapeGeometry.ComputeBounds(shape, pose.Position, pose.Orientation);
        RegistrationExtent extent = geometry.FinishRegistrationExtent(pose, tightBounds, settings.SafetyMargin);
        WorldBounds fatBounds = extent.Bounds;
        CellKey[] targetCells = FatCoverageRules.CellsForBox(fatBounds, settings.Layer, settings.CellWidth);
        MembershipUpdate update = membership.SetMembership(entity, targetCells);
        if (!IsMembershipAccepted(update.Status))
        {
            return Failure(entity, MapMembershipFailure(update.Status));
        }
        var region = new EntityRegion(fatBounds, tightBounds, targetCells, pose, shape, plan);
        regions.Add(entity, region);
        RegistrationCount++;
        Reschedule(region, nowTick, out ExpansionKind expansion, out long dueTick);
#if C2_ATOMIC_TEST
        if (regionTransactionActive)
        {
            AfterRegionWrite?.Invoke("register");
        }
#endif
        return new FatRegionResult(
            entity,
            FatRegionOutcome.Registered,
            region.FatBounds,
            MakeReservation(entity, region),
            false,
            region.FatBounds != fatBounds,
            update.AddedCount,
            update.RemovedCount);
    }

    /// <summary>
    /// 按有效运动计划和期限生成扫掠 P。仅预测越出格域时，保留计划和实际覆盖，复查预约立即到期。
    /// P 全在 A 内保留 A/G；合并整盒全格都在 G 内才扩 A；
    /// 否则只截断扩到可证 G 边界并预约最早边界复查。整个过程绝不写正式桶。相同计划重复提交为无变化幂等。
    /// </summary>
    public FatRegionResult ApplyMotion(EntityHandle entity, MotionPlan plan, long nowTick)
    {
        if (!IsOwned(entity))
        {
            return Failure(entity, FatRegionOutcome.InvalidHandle);
        }
        if (nowTick < 0 || !IsValidPlan(plan))
        {
            return Failure(entity, FatRegionOutcome.InvalidInput);
        }
        if (!regions.TryGetValue(entity, out EntityRegion? region))
        {
            return Failure(entity, FatRegionOutcome.NotRegistered);
        }
        if (region.Plan.HasValue && region.Plan.Value == plan)
        {
            return CurrentResult(region, entity, FatRegionOutcome.Unchanged, false, false, 0, 0);
        }
        long priorRevision = region.ReservationRevision;
        WorldBounds priorFat = region.FatBounds;
        region.Plan = plan;
        bool hasGuarantee = Reschedule(region, nowTick, out ExpansionKind expansion, out long dueTick);
#if C2_ATOMIC_TEST
        if (regionTransactionActive)
        {
            AfterRegionWrite?.Invoke("motion");
        }
#endif
        FatRegionOutcome outcome;
        if (!hasGuarantee)
        {
            outcome = FatRegionOutcome.NoGuaranteedMotion;
        }
        else
        {
            outcome = expansion switch
            {
                ExpansionKind.Contained => FatRegionOutcome.Contained,
                ExpansionKind.Expanded => FatRegionOutcome.Expanded,
                ExpansionKind.Truncated => FatRegionOutcome.Truncated,
                ExpansionKind.Blocked => FatRegionOutcome.Blocked,
                _ => FatRegionOutcome.Contained
            };
        }
        return new FatRegionResult(
            entity,
            outcome,
            region.FatBounds,
            MakeReservation(entity, region),
            region.ReservationRevision != priorRevision,
            region.FatBounds != priorFat,
            0,
            0);
    }

    /// <summary>
    /// 施加权威实际位姿与冷形状。普通 A 内且未到期的移动只更新已见实际值；到期或离开 A 时读取真实输入复核：
    /// 真实 B 仍被旧 G 覆盖则保留 G、只在可证范围内更新/裁剪 A；否则按当前真实输入重建局部 A/G 并只写真实集合差量。
    /// 形状版本、形状或朝向变化会先作废旧运动证据与预约，不把旧预测格写入登记。
    /// </summary>
    public FatRegionResult ApplyActual(EntityHandle entity, RealPose pose, ShapeConfig shape, long nowTick)
    {
#if C2_ATOMIC_TEST
        ActiveWatch?.Invalidate();
#endif
        return ApplyOrdinaryActual(entity, pose, shape, nowTick, default);
    }

    /// <summary>原公开入口不附上限。仅 A10 可为本次真实普通样本带入已核过的旧预约。</summary>
    internal FatRegionResult ApplyOrdinaryActual(EntityHandle entity, RealPose pose, ShapeConfig shape, long nowTick,
        in OrdinaryLimit limit)
        => ApplyActualCore(entity, pose, shape, nowTick, in limit, null);

    private FatRegionResult ApplyActualCore(EntityHandle entity, RealPose pose, ShapeConfig shape, long nowTick,
        in OrdinaryLimit limit, EntityRegion? region)
    {
        if (!IsOwned(entity))
        {
            return Failure(entity, FatRegionOutcome.InvalidHandle);
        }
        if (nowTick < 0 || !IsValidActualInput(entity, pose, shape))
        {
            return Failure(entity, FatRegionOutcome.InvalidInput);
        }
        if (region is null && !regions.TryGetValue(entity, out region))
        {
            return Failure(entity, FatRegionOutcome.NotRegistered);
        }
        WorldBounds tightBounds = ShapeGeometry.ComputeBounds(shape, pose.Position, pose.Orientation);
        bool geometryChanged = pose.Orientation != region.LastPose.Orientation
            || pose.ShapeVersion != region.LastPose.ShapeVersion
            || shape != region.Shape;
        bool isDue = nowTick >= region.NextCheckTick;
        bool eligible = !geometryChanged && !isDue && limit.BeforeWrite(this, entity, nowTick);
        if (!geometryChanged && !isDue && region.FatBounds.Contains(tightBounds))
        {
            region.LastPose = pose;
            region.Shape = shape;
            region.TightBounds = tightBounds;
#if C2_ATOMIC_TEST
            if (regionTransactionActive)
            {
                AfterRegionWrite?.Invoke("actual-sample");
            }
#endif
            return CurrentResult(region, entity, FatRegionOutcome.Retained, false, false, 0, 0);
        }
        RecheckCount++;
        long priorRevision = region.ReservationRevision;
        WorldBounds priorFat = region.FatBounds;
        if (TrySelectFatBoundsWithinCoverage(region, pose, tightBounds, out WorldBounds selected))
        {
            if (geometryChanged)
            {
                region.Plan = null;
                InvalidationCount++;
            }
            region.LastPose = pose;
            region.Shape = shape;
            region.TightBounds = tightBounds;
            region.FatBounds = selected;
#if C2_ATOMIC_TEST
            if (regionTransactionActive)
            {
                AfterRegionWrite?.Invoke("actual-fat");
            }
#endif
            Reschedule(region, nowTick, out ExpansionKind expansion, out long dueTick,
                eligible ? limit.AfterWrite(this, region, entity, nowTick, in pose, in tightBounds, in selected) : long.MaxValue);
            return new FatRegionResult(
                entity,
                FatRegionOutcome.Rechecked,
                region.FatBounds,
                MakeReservation(entity, region),
                region.ReservationRevision != priorRevision,
                region.FatBounds != priorFat,
                0,
                0);
        }
        RegistrationExtent rebuiltExtent = geometry.FinishRegistrationExtent(pose, tightBounds, settings.SafetyMargin);
        WorldBounds rebuiltBounds = rebuiltExtent.Bounds;
        CellKey[] targetCells = FatCoverageRules.CellsForBox(rebuiltBounds, settings.Layer, settings.CellWidth);
        MembershipUpdate update = membership.SetMembership(entity, targetCells);
        if (!IsMembershipAccepted(update.Status))
        {
            return Failure(entity, MapMembershipFailure(update.Status));
        }
        if (geometryChanged)
        {
            region.Plan = null;
            InvalidationCount++;
        }
        region.LastPose = pose;
        region.Shape = shape;
        region.TightBounds = tightBounds;
        region.FatBounds = rebuiltBounds;
        var rebuiltCells = new HashSet<CellKey>(targetCells);
        region.Cells = rebuiltCells;
        region.OrderedCells = targetCells;
        RebuildCount++;
#if C2_ATOMIC_TEST
        if (regionTransactionActive)
        {
            AfterRegionWrite?.Invoke("actual-rebuild");
        }
#endif
        Reschedule(region, nowTick, out ExpansionKind rebuiltExpansion, out long rebuiltDue,
            eligible ? limit.AfterWrite(this, region, entity, nowTick, in pose, in tightBounds, in rebuiltBounds,
                rebuiltCells, targetCells) : long.MaxValue);
        return new FatRegionResult(
            entity,
            FatRegionOutcome.Rebuilt,
            region.FatBounds,
            MakeReservation(entity, region),
            region.ReservationRevision != priorRevision,
            region.FatBounds != priorFat,
            update.AddedCount,
            update.RemovedCount);
    }

    /// <summary>主动作废当前运动证据与预约修订；A/G 不变，旧票据立即失效且要求立即以实际值复查。</summary>
    public FatRegionResult InvalidateMotion(EntityHandle entity, long nowTick)
        => InvalidateMotionCore(entity, nowTick, out _);

#if !C2_ATOMIC_TEST
    // Single writer, no callback between invalidation and recheck. Never retain a row across calls.
    internal FatRegionResult InvalidateAndApplySample(EntityHandle entity, long nowTick, Position position,
        Rotation orientation, long poseVersion, int acceptedWriteCount, long shapeVersion, ShapeConfig shape, in OrdinaryLimit limit)
    {
        FatRegionResult invalidated = InvalidateMotionCore(entity, nowTick, out EntityRegion? region);
        if (invalidated.Outcome != FatRegionOutcome.MotionInvalidated)
        {
            return invalidated;
        }
        RealPose proposed = new RealPose(entity, position, orientation, poseVersion + acceptedWriteCount, shapeVersion);
        return ApplyActualCore(entity, proposed, shape, nowTick, in limit, region);
    }
#endif

    private FatRegionResult InvalidateMotionCore(EntityHandle entity, long nowTick, out EntityRegion? region)
    {
        region = null;
        if (!IsOwned(entity))
        {
            return Failure(entity, FatRegionOutcome.InvalidHandle);
        }
        if (nowTick < 0)
        {
            return Failure(entity, FatRegionOutcome.InvalidInput);
        }
        if (!regions.TryGetValue(entity, out region))
        {
            return Failure(entity, FatRegionOutcome.NotRegistered);
        }
        region.Plan = null;
        region.ReservationRevision++;
        region.NextCheckTick = nowTick;
        InvalidationCount++;
#if C2_ATOMIC_TEST
        if (regionTransactionActive)
        {
            AfterRegionWrite?.Invoke("invalidate");
        }
#endif
        return new FatRegionResult(
            entity,
            FatRegionOutcome.MotionInvalidated,
            region.FatBounds,
            MakeReservation(entity, region),
            true,
            false,
            0,
            0);
    }

    /// <summary>注销实体：清空该句柄在 A06 的全部正式成员并删除本地记录，不影响其他世代或其他实体。</summary>
    public FatRegionResult Remove(EntityHandle entity)
    {
        if (!IsOwned(entity))
        {
            return Failure(entity, FatRegionOutcome.InvalidHandle);
        }
        if (!regions.TryGetValue(entity, out EntityRegion? region))
        {
            return Failure(entity, FatRegionOutcome.NotRegistered);
        }
        MembershipUpdate update = membership.ClearMembership(entity);
        if (!IsMembershipAccepted(update.Status))
        {
            return Failure(entity, MapMembershipFailure(update.Status));
        }
        regions.Remove(entity);
        RemovedCount++;
#if C2_ATOMIC_TEST
        if (regionTransactionActive)
        {
            AfterRegionWrite?.Invoke("remove");
        }
#endif
        return new FatRegionResult(
            entity,
            FatRegionOutcome.Removed,
            default,
            default,
            true,
            false,
            0,
            update.RemovedCount);
    }

    /// <summary>借读当前正式覆盖；重建只替换数组，先前取得的跨度仍表示原版本。</summary>
    public ReadOnlySpan<CellKey> ReadRegisteredCells(EntityHandle entity)
    {
        return regions.TryGetValue(entity, out EntityRegion? region) ? region.OrderedCells : ReadOnlySpan<CellKey>.Empty;
    }

    /// <summary>仅供批内保存首触时的登记格。重建和回滚都只替换数组引用，不会改写已借出的格。</summary>
    internal ReadOnlyMemory<CellKey> BorrowRegisteredCells(EntityHandle entity)
    {
        return regions.TryGetValue(entity, out EntityRegion? region) ? region.OrderedCells : ReadOnlyMemory<CellKey>.Empty;
    }

    /// <summary>同一完整句柄的登记格按层、X、Z 有序且仅整体替换。公开快照仍单独复制。</summary>
    internal bool TryBorrowForPrediction(EntityHandle entity, out PredictionRegion proof)
    {
        if (!IsOwned(entity) || !regions.TryGetValue(entity, out EntityRegion? region))
        {
            proof = default;
            return false;
        }
        proof = new PredictionRegion(region.LastPose, region.Shape, region.Plan, MakeReservation(entity, region),
            region.FatBounds, region.OrderedCells);
        return true;
    }

    /// <summary>读取指定实体的只读快照；句柄不属于本世界或未登记返回 false。</summary>
    public bool TryGetSnapshot(EntityHandle entity, out FatRegionSnapshot snapshot)
    {
        if (!IsOwned(entity) || !regions.TryGetValue(entity, out EntityRegion? region))
        {
            snapshot = null!;
            return false;
        }
        CellKey[] cells = new CellKey[region.Cells.Count];
        region.Cells.CopyTo(cells);
#if C2_ATOMIC_TEST
        global::WorldSpatial.V1.Contracts.X07StructureDiagnostics.Count("Legacy.Copy.RegionCell", region.Cells.Count);
#endif
        Array.Sort(cells, CompareCell);
        snapshot = new FatRegionSnapshot(
            entity,
            region.FatBounds,
            region.TightBounds,
            Array.AsReadOnly(cells),
            region.LastPose,
            region.Shape,
            region.Plan,
            MakeReservation(entity, region));
        return true;
    }

    /// <summary>读取当前预约票据；未登记或无效句柄返回 false。</summary>
    public bool TryGetReservation(EntityHandle entity, out FatReservation reservation)
    {
        if (!IsOwned(entity) || !regions.TryGetValue(entity, out EntityRegion? region))
        {
            reservation = default;
            return false;
        }
        reservation = MakeReservation(entity, region);
        return true;
    }

    /// <summary>核对票据是否是当前记录的有效预约；旧修订、错到期或已注销/新世代均返回 false。</summary>
    public bool IsReservationCurrent(FatReservation reservation)
    {
        if (!IsOwned(reservation.Entity) || !regions.TryGetValue(reservation.Entity, out EntityRegion? region))
        {
            return false;
        }
        return reservation.Revision == region.ReservationRevision
            && reservation.DueTick == region.NextCheckTick;
    }

    // 多格须证明同层登记完整覆盖原抗抖盒及按当前位姿重选的外盒。
    internal bool TryTurnInside(EntityHandle entity, RealPose pose, ShapeConfig shape, MotionPlan old,
        MotionPlan plan, long tick, long revision, WorldBounds fat, Rotation expectedOrientation, in WorldBounds tight, out WorldBounds sweep)
    {
#if C2_ATOMIC_TEST
        ActiveWatch?.Invalidate();
#endif
        sweep = default;
        if (!IsOwned(entity) || !regions.TryGetValue(entity, out var region)
            || region.OrderedCells.Length == 0 || region.OrderedCells[0].Layer != settings.Layer
            || region.Plan != old || region.Shape != shape || region.LastPose.ShapeVersion != pose.ShapeVersion
            || region.LastPose.Orientation != expectedOrientation || region.ReservationRevision != revision
            || region.NextCheckTick != plan.ValidUntilTick || region.FatBounds != fat
            || !TryGetHorizonSeconds(plan, tick, out long ticks, out double seconds)
            || ticks != region.NextCheckTick - tick) return false;
        sweep = SweepBounds(tight, plan.VelocityPerSecond, seconds);
        if (!tight.IsValid || !sweep.IsValid || !fat.Contains(tight) || !fat.Contains(sweep)) return false;
        double width = settings.CellWidth;
        double margin = settings.SafetyMargin;
        if (region.OrderedCells.Length == 1)
        {
            var cell = region.OrderedCells[0];
            if (!(tight.MinX-margin > cell.X*width && tight.MaxX+margin < (cell.X+1.0)*width &&
                  tight.MinZ-margin > cell.Z*width && tight.MaxZ+margin < (cell.Z+1.0)*width)) return false;
        }
        else if (!fat.Contains(margin > 0 ? tight.Expand(margin) : tight))
        {
            // 两种登记表示须一致。按层逐格验证，不能从格数或首尾格推断中间无洞。
            var cells = region.OrderedCells;
            if (cells.Length != region.Cells.Count) return false;
            for (int i = 0; i < cells.Length; i++)
            {
                var key = cells[i];
                if (key.Layer != settings.Layer || !region.Cells.Contains(key)) return false;
                if (i > 0 && (key.X < cells[i-1].X ||
                    (key.X == cells[i-1].X && key.Z <= cells[i-1].Z))) return false;
            }
            // 已核 tight、sweep 均被 fat 包含。原路径若会触及未登记格，交还完整重核。
            var rebuilt = margin > 0 ? tight.Expand(margin) : tight;
            if (!FatCoverageRules.AreCellsCovered(region.Cells, fat, settings.Layer, width) ||
                !FatCoverageRules.AreCellsCovered(region.Cells, rebuilt, settings.Layer, width)) return false;
        }
        region.LastPose = pose;
        region.TightBounds = tight;
        region.Plan = plan;
        return true;
    }

    private bool Reschedule(EntityRegion region, long nowTick, out ExpansionKind expansion, out long dueTick,
        long limit = long.MaxValue)
    {
        expansion = ExpansionKind.None;
        region.ReservationRevision++;
        if (region.Plan is not MotionPlan plan || !TryGetHorizonSeconds(plan, nowTick, out long horizonTicks, out double horizonSeconds))
        {
            region.NextCheckTick = nowTick;
            dueTick = nowTick;
            return false;
        }
        WorldBounds sweep = SweepBounds(region.TightBounds, plan.VelocityPerSecond, horizonSeconds);
        if (!sweep.IsValid ||
            !IsPointCellRepresentable(sweep.MinX) || !IsPointCellRepresentable(sweep.MaxX) ||
            !IsPointCellRepresentable(sweep.MinZ) || !IsPointCellRepresentable(sweep.MaxZ))
        {
            region.NextCheckTick = nowTick;
            dueTick = nowTick;
            return false;
        }
        bool symmetric = TrySelectSymmetricReservation(region, sweep, plan.VelocityPerSecond, horizonSeconds, out WorldBounds square);
        if (symmetric)
        {
            bool changed = region.FatBounds != square;
            region.FatBounds = square;
            expansion = square.Contains(sweep) ? (changed ? ExpansionKind.Expanded : ExpansionKind.Contained)
                : ExpansionKind.Truncated;
            if (changed && expansion == ExpansionKind.Expanded) ExpansionCount++;
            if (changed && expansion == ExpansionKind.Truncated) TruncationCount++;
        }
        else if (region.FatBounds.Contains(sweep))
        {
            expansion = ExpansionKind.Contained;
        }
        else
        {
            WorldBounds desired = UnionBounds(region.FatBounds, sweep);
            if (FatCoverageRules.AreCellsCovered(region.Cells, desired, settings.Layer, settings.CellWidth))
            {
                region.FatBounds = desired;
                expansion = ExpansionKind.Expanded;
                ExpansionCount++;
            }
            else
            {
                WorldBounds truncated = TruncateToCovered(region.FatBounds, desired, region.Cells);
                if (truncated != region.FatBounds)
                {
                    region.FatBounds = truncated;
                    expansion = ExpansionKind.Truncated;
                    TruncationCount++;
                }
                else
                {
                    expansion = ExpansionKind.Blocked;
                }
            }
        }
        // 原抗抖盒的闭格已全部登记，扩展时也已逐格验证并集。仅这两种情况能证明整个扫掠盒无缺格。
        double edgeSeconds = expansion is ExpansionKind.Contained or ExpansionKind.Expanded
            ? double.PositiveInfinity
            : symmetric
                ? EarliestSquareExitSeconds(region.TightBounds, square, plan.VelocityPerSecond)
                : EarliestUncoveredSeconds(region.TightBounds, plan.VelocityPerSecond, region.Cells, horizonSeconds);
        long due = nowTick + horizonTicks;
        if (edgeSeconds < horizonSeconds)
        {
            long edgeTicks = 0;
            if (edgeSeconds > 0)
            {
                double raw = Math.Floor(edgeSeconds * settings.TicksPerSecond);
                edgeTicks = raw <= 0 ? 0 : raw >= horizonTicks ? horizonTicks : (long)raw;
            }
            long edgeDue = nowTick + edgeTicks;
            if (edgeDue < due)
            {
                due = edgeDue;
            }
        }
        if (due < nowTick)
        {
            due = nowTick;
        }
        due = Math.Min(due, limit);
        region.NextCheckTick = due;
        dueTick = due;
        return true;
    }

    private static double EarliestSquareExitSeconds(WorldBounds body, WorldBounds square, Position velocity)
    {
        double x = velocity.X > 0 ? (square.MaxX - body.MaxX) / velocity.X
            : velocity.X < 0 ? (square.MinX - body.MinX) / velocity.X : double.PositiveInfinity;
        double z = velocity.Z > 0 ? (square.MaxZ - body.MaxZ) / velocity.Z
            : velocity.Z < 0 ? (square.MinZ - body.MinZ) / velocity.Z : double.PositiveInfinity;
        return Math.Max(0, Math.Min(x,z));
    }

    // The horizontal reservation is centered on the actual authoritative pose. The
    // existing closed grid coverage is the ceiling, never a request to register cells.
    // If the real (possibly off-center) body cannot fit a symmetric box, retain the
    // original conservative path rather than inventing space outside the old G.
    private bool TrySelectSymmetricReservation(EntityRegion region, WorldBounds sweep, Position velocity,
        double seconds, out WorldBounds square)
    {
        square = default;
        var cells = region.OrderedCells;
        if (cells.Length == 0 || cells[0].Layer != settings.Layer) return false;
        Position center = region.LastPose.Position;
        WorldBounds body = region.TightBounds;
        double bodyRadius = Math.Max(Math.Max(center.X - body.MinX, body.MaxX - center.X),
            Math.Max(center.Z - body.MinZ, body.MaxZ - center.Z));
        double speed = Math.Sqrt(velocity.X * velocity.X + velocity.Z * velocity.Z);
        double radius = bodyRadius + speed * seconds;
        if (!double.IsFinite(radius)) return false;
        // Register/Rebuild/Restore provide an ordered rectangular set; the final
        // coverage check also protects the fallback from any nonrectangular G.
        CellKey first = cells[0];
        CellKey last = cells[cells.Length - 1];
        double width = settings.CellWidth;
        radius = Math.Min(radius, Math.Min(
            Math.Min(center.X - SafeLowerCoordinate(first.X, width), SafeUpperCoordinate(last.X, width) - center.X),
            Math.Min(center.Z - SafeLowerCoordinate(first.Z, width), SafeUpperCoordinate(last.Z, width) - center.Z)));
        if (radius < bodyRadius || radius < 0 || !double.IsFinite(radius)) return false;
        square = new WorldBounds(center.X - radius, sweep.MinY, center.Z - radius,
            center.X + radius, sweep.MaxY, center.Z + radius);
        return square.IsValid && square.Contains(body) &&
            (region.FatBounds.Contains(square) || FatCoverageRules.AreCellsCovered(region.Cells, square, settings.Layer, width));
    }

    // 与 WorldConventions.PointCell 保持相同的向下取整和负数下溢规则，转型前检查范围。
    private bool IsPointCellRepresentable(double value)
    {
        double quotient = value / settings.CellWidth;
        double cell = quotient == 0 && value < 0 ? -1 : Math.Floor(quotient);
        return cell >= int.MinValue && cell <= int.MaxValue;
    }

    private bool TryGetHorizonSeconds(MotionPlan plan, long nowTick, out long horizonTicks, out double horizonSeconds)
    {
        horizonTicks = 0;
        horizonSeconds = 0;
        if (plan.Trust != MotionTrust.GuaranteedLinear || plan.ValidUntilTick <= nowTick)
        {
            return false;
        }
        long remaining = plan.ValidUntilTick - nowTick;
        horizonTicks = Math.Min(settings.PredictionLimitTicks, remaining);
        if (horizonTicks <= 0)
        {
            return false;
        }
        horizonSeconds = horizonTicks / (double)settings.TicksPerSecond;
        return horizonSeconds > 0 && double.IsFinite(horizonSeconds);
    }

    /// <summary>单格内沿用已覆盖外盒的包含证明；其余紧盒逐格核实，未覆盖时交给重建路径。</summary>
    private bool TrySelectFatBoundsWithinCoverage(EntityRegion region, RealPose pose, WorldBounds tightBounds,
        out WorldBounds selected)
    {
        selected = default;
        if (!tightBounds.IsValid || region.Cells.Count == 0)
        {
            return false;
        }
        int minX;
        int maxX;
        int minZ;
        int maxZ;
        bool knownSingleCell = region.Cells.Count == 1 && region.OrderedCells[0].Layer == settings.Layer
            && region.FatBounds.Contains(tightBounds);
        if (knownSingleCell)
        {
            // 已登记的唯一闭格覆盖原外盒，包含在其中的有效紧盒也只能落在该格。
            CellKey cell = region.OrderedCells[0];
            minX = maxX = cell.X;
            minZ = maxZ = cell.Z;
        }
        else
        {
            FatCoverageRules.GetCellRange(tightBounds, settings.Layer, settings.CellWidth,
                out minX, out maxX, out minZ, out maxZ);
            if (!FatCoverageRules.IsCellRangeCovered(region.Cells, settings.Layer, minX, maxX, minZ, maxZ))
            {
                return false;
            }
        }

        WorldBounds candidate = geometry.FinishRegistrationExtent(pose, tightBounds, settings.SafetyMargin).Bounds;
        // 仅原已证明紧盒所在唯一登记格：四至远离格线时直接以世界坐标证明新 A。
        // 边缘/不确定仍走原 PointCell 精确路径；多格、登记集合、候选外盒均不变。
        if (knownSingleCell && singleCellInteriorGuard > 0 && candidate.IsValid
            && IsStrictCellInterior(candidate.MinX, candidate.MaxX, minX, settings.CellWidth, singleCellInteriorGuard)
            && IsStrictCellInterior(candidate.MinZ, candidate.MaxZ, minZ, settings.CellWidth, singleCellInteriorGuard))
        {
            selected = candidate;
            return true;
        }
        FatCoverageRules.GetCellRange(candidate, settings.Layer, settings.CellWidth,
            out int fatMinX, out int fatMaxX, out int fatMinZ, out int fatMaxZ);
        bool sameRange = minX == fatMinX && maxX == fatMaxX && minZ == fatMinZ && maxZ == fatMaxZ;
        if (sameRange || FatCoverageRules.IsCellRangeCovered(region.Cells, settings.Layer, fatMinX, fatMaxX, fatMinZ, fatMaxZ))
        {
            selected = candidate;
        }
        else
        {
            selected = region.FatBounds.Contains(tightBounds) ? region.FatBounds : tightBounds;
        }
        return true;
    }

    // 前提：width 和 guard 来自构造时已校验的正常宽域，min/max 为合法闭盒分量。
    // |cell|、|cell+1| <= 2^31；二进制64位的乘/加舍入各 < width*2^-21，
    // 除回格号的误差 < 2^-21。guard=width*2^-17 再内缩，仍严格落在真实 PointCell 区间。
    private static bool IsStrictCellInterior(double min, double max, int cell, double width, double guard)
    {
        double lower = (double)cell * width + guard;
        double upper = ((double)cell + 1.0) * width - guard;
        return min >= lower && max <= upper;
    }

    private WorldBounds TruncateToCovered(WorldBounds current, WorldBounds desired, HashSet<CellKey> covered)
    {
        WorldBounds result = current;
        result = ExpandMinX(result, desired.MinX, covered);
        result = ExpandMaxX(result, desired.MaxX, covered);
        result = ExpandMinZ(result, desired.MinZ, covered);
        result = ExpandMaxZ(result, desired.MaxZ, covered);
        return result;
    }

    private WorldBounds ExpandMinX(WorldBounds box, double desiredMinX, HashSet<CellKey> covered)
    {
        if (desiredMinX >= box.MinX)
        {
            return box;
        }
        WorldBounds full = new WorldBounds(desiredMinX, box.MinY, box.MinZ, box.MaxX, box.MaxY, box.MaxZ);
        if (FatCoverageRules.AreCellsCovered(covered, full, settings.Layer, settings.CellWidth))
        {
            return full;
        }
        FatCoverageRules.GetCellRange(box, settings.Layer, settings.CellWidth, out int minX, out int maxX, out int minZ, out int maxZ);
        int targetMin = WorldConventions.PointCell(desiredMinX, settings.CellWidth);
        if (targetMin >= minX)
        {
            return box;
        }
        int low = targetMin;
        int high = minX;
        while (low < high)
        {
#if C2_ATOMIC_TEST
            global::WorldSpatial.V1.Contracts.X07StructureDiagnostics.Count("Legacy.Visit.Local.FatRegionBackend.780", 1);
#endif
            int mid = low + (int)(((long)high - low) / 2);
            if (FatCoverageRules.IsCellRangeCovered(covered, settings.Layer, mid, maxX, minZ, maxZ))
            {
                high = mid;
            }
            else
            {
                low = mid + 1;
            }
        }
        double safeMin = SafeLowerCoordinate(low, settings.CellWidth);
        if (safeMin < desiredMinX)
        {
            safeMin = desiredMinX;
        }
        if (safeMin >= box.MinX)
        {
            return box;
        }
        WorldBounds candidate = new WorldBounds(safeMin, box.MinY, box.MinZ, box.MaxX, box.MaxY, box.MaxZ);
        return FatCoverageRules.AreCellsCovered(covered, candidate, settings.Layer, settings.CellWidth) ? candidate : box;
    }

    private WorldBounds ExpandMaxX(WorldBounds box, double desiredMaxX, HashSet<CellKey> covered)
    {
        if (desiredMaxX <= box.MaxX)
        {
            return box;
        }
        WorldBounds full = new WorldBounds(box.MinX, box.MinY, box.MinZ, desiredMaxX, box.MaxY, box.MaxZ);
        if (FatCoverageRules.AreCellsCovered(covered, full, settings.Layer, settings.CellWidth))
        {
            return full;
        }
        FatCoverageRules.GetCellRange(box, settings.Layer, settings.CellWidth, out int minX, out int maxX, out int minZ, out int maxZ);
        int targetMax = WorldConventions.PointCell(desiredMaxX, settings.CellWidth);
        if (targetMax <= maxX)
        {
            return box;
        }
        int low = maxX;
        int high = targetMax;
        while (low < high)
        {
#if C2_ATOMIC_TEST
            global::WorldSpatial.V1.Contracts.X07StructureDiagnostics.Count("Legacy.Visit.Local.FatRegionBackend.824", 1);
#endif
            int mid = low + (int)(((long)high - low + 1) / 2);
            if (FatCoverageRules.IsCellRangeCovered(covered, settings.Layer, minX, mid, minZ, maxZ))
            {
                low = mid;
            }
            else
            {
                high = mid - 1;
            }
        }
        double safeMax = SafeUpperCoordinate(low, settings.CellWidth);
        if (safeMax > desiredMaxX)
        {
            safeMax = desiredMaxX;
        }
        if (safeMax <= box.MaxX)
        {
            return box;
        }
        WorldBounds candidate = new WorldBounds(box.MinX, box.MinY, box.MinZ, safeMax, box.MaxY, box.MaxZ);
        return FatCoverageRules.AreCellsCovered(covered, candidate, settings.Layer, settings.CellWidth) ? candidate : box;
    }

    private WorldBounds ExpandMinZ(WorldBounds box, double desiredMinZ, HashSet<CellKey> covered)
    {
        if (desiredMinZ >= box.MinZ)
        {
            return box;
        }
        WorldBounds full = new WorldBounds(box.MinX, box.MinY, desiredMinZ, box.MaxX, box.MaxY, box.MaxZ);
        if (FatCoverageRules.AreCellsCovered(covered, full, settings.Layer, settings.CellWidth))
        {
            return full;
        }
        FatCoverageRules.GetCellRange(box, settings.Layer, settings.CellWidth, out int minX, out int maxX, out int minZ, out int maxZ);
        int targetMin = WorldConventions.PointCell(desiredMinZ, settings.CellWidth);
        if (targetMin >= minZ)
        {
            return box;
        }
        int low = targetMin;
        int high = minZ;
        while (low < high)
        {
#if C2_ATOMIC_TEST
            global::WorldSpatial.V1.Contracts.X07StructureDiagnostics.Count("Legacy.Visit.Local.FatRegionBackend.868", 1);
#endif
            int mid = low + (int)(((long)high - low) / 2);
            if (FatCoverageRules.IsCellRangeCovered(covered, settings.Layer, minX, maxX, mid, maxZ))
            {
                high = mid;
            }
            else
            {
                low = mid + 1;
            }
        }
        double safeMin = SafeLowerCoordinate(low, settings.CellWidth);
        if (safeMin < desiredMinZ)
        {
            safeMin = desiredMinZ;
        }
        if (safeMin >= box.MinZ)
        {
            return box;
        }
        WorldBounds candidate = new WorldBounds(box.MinX, box.MinY, safeMin, box.MaxX, box.MaxY, box.MaxZ);
        return FatCoverageRules.AreCellsCovered(covered, candidate, settings.Layer, settings.CellWidth) ? candidate : box;
    }

    private WorldBounds ExpandMaxZ(WorldBounds box, double desiredMaxZ, HashSet<CellKey> covered)
    {
        if (desiredMaxZ <= box.MaxZ)
        {
            return box;
        }
        WorldBounds full = new WorldBounds(box.MinX, box.MinY, box.MinZ, box.MaxX, box.MaxY, desiredMaxZ);
        if (FatCoverageRules.AreCellsCovered(covered, full, settings.Layer, settings.CellWidth))
        {
            return full;
        }
        FatCoverageRules.GetCellRange(box, settings.Layer, settings.CellWidth, out int minX, out int maxX, out int minZ, out int maxZ);
        int targetMax = WorldConventions.PointCell(desiredMaxZ, settings.CellWidth);
        if (targetMax <= maxZ)
        {
            return box;
        }
        int low = maxZ;
        int high = targetMax;
        while (low < high)
        {
#if C2_ATOMIC_TEST
            global::WorldSpatial.V1.Contracts.X07StructureDiagnostics.Count("Legacy.Visit.Local.FatRegionBackend.912", 1);
#endif
            int mid = low + (int)(((long)high - low + 1) / 2);
            if (FatCoverageRules.IsCellRangeCovered(covered, settings.Layer, minX, maxX, minZ, mid))
            {
                low = mid;
            }
            else
            {
                high = mid - 1;
            }
        }
        double safeMax = SafeUpperCoordinate(low, settings.CellWidth);
        if (safeMax > desiredMaxZ)
        {
            safeMax = desiredMaxZ;
        }
        if (safeMax <= box.MaxZ)
        {
            return box;
        }
        WorldBounds candidate = new WorldBounds(box.MinX, box.MinY, box.MinZ, box.MaxX, box.MaxY, safeMax);
        return FatCoverageRules.AreCellsCovered(covered, candidate, settings.Layer, settings.CellWidth) ? candidate : box;
    }

    private double EarliestUncoveredSeconds(WorldBounds tightBounds, Position velocity, HashSet<CellKey> covered, double horizonSeconds)
    {
        if (velocity.X == 0 && velocity.Z == 0)
        {
            return double.PositiveInfinity;
        }
        WorldBounds sweep = SweepBounds(tightBounds, velocity, horizonSeconds);
        if (!sweep.IsValid)
        {
            return 0;
        }
        FatCoverageRules.GetCellRange(sweep, settings.Layer, settings.CellWidth, out int minX, out int maxX, out int minZ, out int maxZ);
        double best = double.PositiveInfinity;
        double tolerance = 1e-12 * Math.Max(1.0, horizonSeconds);
        // 先扫起始盒所在列，再向运动方向推进。反向长盒也能在首个缺格前省去整列的求交。
        bool reverseX = velocity.X < 0;
        long stepX = reverseX ? -1L : 1L;
        long stopX = reverseX ? (long)minX - 1 : (long)maxX + 1;
        for (long x = reverseX ? maxX : minX; x != stopX; x += stepX)
        {
#if C2_ATOMIC_TEST
            global::WorldSpatial.V1.Contracts.X07StructureDiagnostics.Count("Legacy.Visit.Local.FatRegionBackend.951", 1);
#endif
            // 已有最早时刻时可用 X 下界剪枝；否则等本列首次缺格才求交，跳过长盒的全覆盖列。
            double lowX = 0;
            double highX = horizonSeconds;
            bool hasX = double.IsFinite(best);
            if (hasX && (!ConstrainAxis(tightBounds.MinX, tightBounds.MaxX, velocity.X, x, settings.CellWidth, ref lowX, ref highX)
                || lowX >= best))
            {
                continue;
            }
            for (long z = minZ; z <= maxZ; z++)
            {
#if C2_ATOMIC_TEST
                global::WorldSpatial.V1.Contracts.X07StructureDiagnostics.Count("Legacy.Visit.Local.FatRegionBackend.953", 1);
#endif
                CellKey cell = new CellKey(settings.Layer, (int)x, (int)z);
                if (covered.Contains(cell))
                {
                    continue;
                }
                if (!hasX)
                {
                    if (!ConstrainAxis(tightBounds.MinX, tightBounds.MaxX, velocity.X, x, settings.CellWidth, ref lowX, ref highX))
                    {
                        break;
                    }
                    hasX = true;
                }
                double low = lowX;
                double high = highX;
                if (!ConstrainAxis(tightBounds.MinZ, tightBounds.MaxZ, velocity.Z, z, settings.CellWidth, ref low, ref high))
                {
                    continue;
                }
                if (low <= high + tolerance && low <= horizonSeconds)
                {
                    double candidate = low > 0 ? low : 0;
                    if (candidate < best)
                    {
                        best = candidate;
                        if (best <= 0)
                        {
                            return 0;
                        }
                    }
                }
            }
        }
        return best;
    }

    private static bool ConstrainAxis(
        double minimumStart,
        double maximumStart,
        double velocity,
        long cellIndex,
        double cellWidth,
        ref double low,
        ref double high)
    {
        double lowerBoundary = cellIndex * cellWidth;
        double upperBoundary = (cellIndex + 1.0) * cellWidth;
        if (velocity > 0)
        {
            double enterMax = (lowerBoundary - maximumStart) / velocity;
            if (enterMax > low)
            {
                low = enterMax;
            }
            double leaveMin = (upperBoundary - minimumStart) / velocity;
            if (leaveMin < high)
            {
                high = leaveMin;
            }
        }
        else if (velocity < 0)
        {
            double leaveMax = (maximumStart - lowerBoundary) / (-velocity);
            if (leaveMax < high)
            {
                high = leaveMax;
            }
            double enterMin = (minimumStart - upperBoundary) / (-velocity);
            if (enterMin > low)
            {
                low = enterMin;
            }
        }
        else
        {
            if (maximumStart < lowerBoundary || !(minimumStart < upperBoundary))
            {
                return false;
            }
        }
        return low <= high + 1e-12 * Math.Max(1.0, Math.Abs(high));
    }

    private static WorldBounds SweepBounds(WorldBounds bounds, Position velocity, double seconds)
    {
        double dx = velocity.X * seconds;
        double dy = velocity.Y * seconds;
        double dz = velocity.Z * seconds;
        return new WorldBounds(
            bounds.MinX + Math.Min(0, dx),
            bounds.MinY + Math.Min(0, dy),
            bounds.MinZ + Math.Min(0, dz),
            bounds.MaxX + Math.Max(0, dx),
            bounds.MaxY + Math.Max(0, dy),
            bounds.MaxZ + Math.Max(0, dz));
    }

    private static WorldBounds UnionBounds(WorldBounds left, WorldBounds right)
    {
        return new WorldBounds(
            Math.Min(left.MinX, right.MinX),
            Math.Min(left.MinY, right.MinY),
            Math.Min(left.MinZ, right.MinZ),
            Math.Max(left.MaxX, right.MaxX),
            Math.Max(left.MaxY, right.MaxY),
            Math.Max(left.MaxZ, right.MaxZ));
    }

    private static double SafeLowerCoordinate(int cellIndex, double cellWidth)
    {
        double value = cellIndex * cellWidth;
        while (WorldConventions.PointCell(value, cellWidth) < cellIndex)
        {
#if C2_ATOMIC_TEST
            global::WorldSpatial.V1.Contracts.X07StructureDiagnostics.Count("Legacy.Visit.Cell.FatRegionBackend.1062", 1);
#endif
            value = PortableMath.BitIncrement(value);
        }
        while (WorldConventions.PointCell(value, cellWidth) > cellIndex)
        {
#if C2_ATOMIC_TEST
            global::WorldSpatial.V1.Contracts.X07StructureDiagnostics.Count("Legacy.Visit.Cell.FatRegionBackend.1066", 1);
#endif
            value = PortableMath.BitDecrement(value);
        }
        return value;
    }

    private static double SafeUpperCoordinate(int cellIndex, double cellWidth)
    {
        double value = PortableMath.BitDecrement((cellIndex + 1.0) * cellWidth);
        while (WorldConventions.PointCell(value, cellWidth) > cellIndex)
        {
#if C2_ATOMIC_TEST
            global::WorldSpatial.V1.Contracts.X07StructureDiagnostics.Count("Legacy.Visit.Cell.FatRegionBackend.1076", 1);
#endif
            value = PortableMath.BitDecrement(value);
        }
        while (WorldConventions.PointCell(value, cellWidth) < cellIndex)
        {
#if C2_ATOMIC_TEST
            global::WorldSpatial.V1.Contracts.X07StructureDiagnostics.Count("Legacy.Visit.Cell.FatRegionBackend.1080", 1);
#endif
            value = PortableMath.BitIncrement(value);
        }
        return value;
    }

    private bool IsValidActualInput(EntityHandle entity, RealPose pose, ShapeConfig shape)
    {
        return ShapeGeometry.IsValidPose(pose) && pose.Owner == entity && ShapeGeometry.IsValidShape(shape);
    }

    private static bool IsValidPlan(MotionPlan plan)
    {
        if (plan.Trust != MotionTrust.InstantaneousOnly && plan.Trust != MotionTrust.GuaranteedLinear)
        {
            return false;
        }
        if (!double.IsFinite(plan.VelocityPerSecond.X)
            || !double.IsFinite(plan.VelocityPerSecond.Y)
            || !double.IsFinite(plan.VelocityPerSecond.Z))
        {
            return false;
        }
        return plan.ValidUntilTick >= 0 && plan.Revision >= 0;
    }

    private bool IsOwned(EntityHandle entity)
    {
        return entity.Owner == owner && entity.Slot >= 0 && entity.Generation > 0;
    }

    private static bool IsMembershipAccepted(MembershipChangeStatus status)
    {
        return status == MembershipChangeStatus.Applied || status == MembershipChangeStatus.Unchanged;
    }

    private static FatRegionOutcome MapMembershipFailure(MembershipChangeStatus status)
    {
        switch (status)
        {
            case MembershipChangeStatus.InvalidHandle:
            case MembershipChangeStatus.StaleGeneration:
                return FatRegionOutcome.InvalidHandle;
            case MembershipChangeStatus.InvalidInput:
                return FatRegionOutcome.InvalidInput;
            default:
                return FatRegionOutcome.MembershipRejected;
        }
    }

    private static FatRegionResult Failure(EntityHandle entity, FatRegionOutcome outcome)
    {
        return new FatRegionResult(entity, outcome, default, default, false, false, 0, 0);
    }

    private static FatRegionResult CurrentResult(
        EntityRegion region,
        EntityHandle entity,
        FatRegionOutcome outcome,
        bool reservationInvalidated,
        bool fatBoundsChanged,
        int addedCells,
        int removedCells)
    {
        return new FatRegionResult(
            entity,
            outcome,
            region.FatBounds,
            MakeReservation(entity, region),
            reservationInvalidated,
            fatBoundsChanged,
            addedCells,
            removedCells);
    }

    private static FatReservation MakeReservation(EntityHandle entity, EntityRegion region)
    {
        return new FatReservation(entity, region.ReservationRevision, region.NextCheckTick);
    }

    private static int CompareCell(CellKey left, CellKey right)
    {
        int order = ((byte)left.Layer).CompareTo((byte)right.Layer);
        if (order != 0)
        {
            return order;
        }
        order = left.X.CompareTo(right.X);
        return order != 0 ? order : left.Z.CompareTo(right.Z);
    }
}
