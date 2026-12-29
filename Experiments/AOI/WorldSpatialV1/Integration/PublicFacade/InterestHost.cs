#if AOI_INTEREST_R2
using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using WorldSpatial.V1.Contracts;
using WorldSpatial.V1.DynamicBackend.FatRegion;
using WorldSpatial.V1.Geometry;
using WorldSpatial.V1.Integration.PublicFacade;
using WorldSpatial.V1.Membership.LayerRouter;
using WorldSpatial.V1.MovementInput;
using WorldSpatial.V1.ObserverSubscriptions;
using WorldSpatial.V1.Ports;

namespace WorldSpatial.V1.Integration.Deadline;

/// <summary>显式权威位置流。继续由原公共批处理推进时钟、身份、发布和观察者回调。</summary>
public sealed partial class DeadlineAoiHost
{
    private InterestPartition interest;

    /// <summary>紧凑冷点。任何身份变更前都按已发布代还原完整命令。</summary>
    internal struct ColdPosition
    {
        internal Position Point;
        internal int Slot;
    }

    /// <summary>普通物理槽前的一段冷写。首条普通命令之前的前缀不写入此表。</summary>
    internal struct ColdRun
    {
        internal int BeforeRegularCount;
        internal int Start;
        internal int Count;
    }

    internal ReadOnlySpan<ColdRun> PendingColdRuns => interest == null ? default : interest.PendingRuns;
    internal int PendingColdCount => interest?.Count ?? 0;
    internal ReadOnlySpan<ColdPosition> PendingColdPositions => interest == null ? default : interest.PendingPositions;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal bool TryStageCold(in EntityHandle entity, in Position position, int regularCount)
    {
        return interest != null && interest.TryStage(in entity, in position, regularCount);
    }

    /// <summary>只检查段边界。显式段覆盖紧凑数组除隐式前缀以外的连续后缀。</summary>
    internal bool ValidColdRuns(int regularCount)
    {
        ReadOnlySpan<ColdRun> segments = PendingColdRuns;
        if (segments.IsEmpty)
        {
            return true;
        }
        int total = PendingColdCount;
        int next = segments[0].Start;
        int previous = 0;
        foreach (ref readonly ColdRun run in segments)
        {
            if (run.BeforeRegularCount <= previous || run.BeforeRegularCount > regularCount
                || run.Start != next || next < 0 || run.Count <= 0 || run.Count > total - next)
            {
                return false;
            }
            previous = run.BeforeRegularCount;
            next += run.Count;
        }
        return next == total;
    }

    internal EntityHandle ColdHandle(int slot) => interest.Handle(slot);
    internal void ClearColdBatch() => interest?.ClearPending();

    /// <summary>点流仅单格闭写直接暂存，其他情况保留原发布顺序。</summary>
    private bool PublishTransition(EntityHandle h, ReadOnlySpan<CellKey> cells, bool added)
    {
        if (PointFirst && transactionStaging && cells.Length == 1)
        {
            CellDelta delta = new CellDelta(h, cells[0], added);
            return publication.Stage(delta) == WriteStatus.Queued;
        }
        List<CellDelta> changes = added ? DiffCells(h, ReadOnlySpan<CellKey>.Empty, cells) : DiffCells(h, cells, ReadOnlySpan<CellKey>.Empty);
        return PublishMembershipChanges(changes);
    }

    internal double PointCellWidth => settings.CellWidth;
    internal bool PointFirst => interest != null && interest.PointFirst;
    internal bool ColdGridRegistration => interest != null && interest.ColdGridRegistration;

    internal bool EnableInterest(double width, bool pointFirst, bool coldGridRegistration)
    {
        if (interest != null || !(width > 0 && width <= 4))
        {
            return false;
        }
        if (pointFirst)
        {
            // 点流只复用实点坐标域校验。偏心和半尺寸各至多 512 米，含余量后每侧至多 2^14 格。
            // 格宽因此至少为 1/16 米，域内中心格绝对值至多 2^18，闭盒格数乘积也在 int 内。
            // 玩家位于末格时还要能表示右侧第二条格线。
            if (1024 + settings.SafetyMargin > settings.CellWidth * (1 << 14) ||
                !double.IsFinite((int.MaxValue + 2d) * settings.CellWidth))
            {
                return false;
            }
        }
        else if (settings.CellWidth != 8 || settings.SafetyMargin != .25)
        {
            // 只有旧实测模式使用 12 位中心格码和固定查边公式。
            return false;
        }
        interest = new InterestPartition(this, width, pointFirst, coldGridRegistration);
        if (pointFirst)
        {
            movement.UseClosedPointState();
        }
        return true;
    }

    internal bool IsMeasured(EntityHandle h) => interest != null && interest.IsMeasuredEntry(h);
    internal bool IsCold(EntityHandle h) => interest != null && interest.IsCold(h);
    internal bool TryCheckMeasuredSeed(EntityHandle h,out bool measured)
    {
        if (interest!=null) return interest.TryCheckMeasuredSeed(h,out measured);
        measured=false;return false;
    }
    internal bool TryReadMeasuredSeed(EntityHandle h,bool skipPoint,out Position point,out ShapeConfig shape,out bool measured)
    {
        if (interest!=null) return interest.TryReadMeasuredSeed(h,skipPoint,out point,out shape,out measured);
        point=default; shape=default; measured=false; return false;
    }
    internal bool AllowsCell(CellKey cell) => interest == null || interest.Includes(cell);

    /// <summary>热实体取原 A03，冷实体只读已提交的权威数组，绝不读未发布的坐标段。</summary>
    internal bool ReadAuthority(EntityHandle entity, out Position point, out long version, out CellKey? center, out bool cold)
    {
        point = default;
        version = 0;
        center = null;
        cold = false;
        if (interest == null || !movement.TryGetPublished(entity, out EntitySnapshot state))
        {
            return false;
        }
        point = state.Position;
        version = state.PoseVersion;
        if (interest.ReadCold(entity, ref point, ref version, out CellKey? stored))
        {
            cold = true;
            if (stored.HasValue || !ColdGridRegistration)
            {
                center = stored;
                return true;
            }
        }
        try
        {
            center = new CellKey(settings.Layer, WorldConventions.PointCell(point.X, settings.CellWidth),
                WorldConventions.PointCell(point.Z, settings.CellWidth));
        }
        catch (ArgumentOutOfRangeException)
        {
            // 偏心体的真实形状可登记，但原点可以超出格号域。
            center = null;
        }
        return true;
    }

    /// <summary>槽号仅作寻址，所有查询和写入还必须匹配会话与代。数组只用于已声明点流。</summary>
    private sealed partial class InterestPartition
    {
        /// <summary>点流不声明逐源接管。冷体保留中心索引、权威点、身份与待合并写次数。</summary>
        internal readonly bool PointFirst;
        internal readonly bool ColdGridRegistration;

        private readonly record struct Footprint(double OffsetX, double OffsetZ, double Radius);
        private Dictionary<int, Footprint> footprints;

        /// <summary>相机按原固定投影扩边，玩家九宫格按单位点中心所在的半开格判定。</summary>
        private readonly record struct PointBand(double L, double R, double B, double T, bool Player = false)
        {
            internal ViewRect Bounds => new ViewRect(L, B, R, T);
            internal readonly ViewRect Unit = Player ? new ViewRect(L, B, R, T) : new ViewRect(L - .5, B - .5, R + .5, T + .5);
        }
        private readonly PortableSpanList<PointBand> bands;
        // 仅改可见范围时预载并集仍可能不变，不能以未扫带代替本拍未操作视野。
        private bool stableObserver;
        private bool pointSweep;

        private readonly Dictionary<ObserverHandle, (ViewRect Visible, ViewRect Preload)> rectangles;
        private HashSet<PointBand> activeBands;
        private HashSet<PointBand> proposedBands;

        /// <summary>用已通过外部校验的真实矩形判热。格表只用于公开订阅或自定义非矩形视域的保守覆盖。</summary>
        private void UpdateRectangles(PreparedObserverBatch batch,
            IReadOnlyDictionary<ObserverHandle, ObserverRectangleCache> accepted)
        {
            foreach (var h in batch.Removals)
            {
                rectangles.Remove(h);
            }
            foreach (var update in batch.Cells)
            {
                if (accepted != null && accepted.TryGetValue(update.Key, out var view)
                    && ReferenceEquals(view.Cells, update.Value))
                {
                    rectangles[update.Key] = (view.View.Visible, view.View.Preload);
                }
                else
                {
                    rectangles.Remove(update.Key);
                }
            }
        }

        private bool PreparePointBands()
        {
            proposedBands.Clear();
            if (playerCell.HasValue)
            {
                var player = playerCell.Value;
                proposedBands.Add(new PointBand(unitGrid.Start(player.X - 1L), PortableMath.BitDecrement(unitGrid.Start(player.X + 2L)),
                    unitGrid.Start(player.Z - 1L), PortableMath.BitDecrement(unitGrid.Start(player.Z + 2L)), Player: true));
            }
            foreach (var observer in observers)
            {
                if (rectangles.TryGetValue(observer.Key, out var view))
                {
                    AddBand(view.Preload);
                    ViewRect v = view.Visible;
                    ViewRect u = view.Preload;
                    if (v.MinX < u.MinX || v.MaxX > u.MaxX || v.MinZ < u.MinZ || v.MaxZ > u.MaxZ)
                    {
                        AddBand(v);
                    }
                }
                else
                {
                    AddCells(observer.Value.VisibleCells);
                    AddCells(observer.Value.PreloadOnlyCells);
                }
            }
            if (proposedBands.SetEquals(activeBands))
            {
                return false;
            }
            sweepId = checked(sweepId + 1);
            (activeBands, proposedBands) = (proposedBands, activeBands);
            bands.Clear();
            foreach (PointBand range in activeBands)
            {
                bands.Add(range);
            }
            return true;
        }

        /// <summary>外部自定义视域只取同层实际订阅格。空隙不能合成大矩形。</summary>
        private void AddCells(IReadOnlyList<CellKey> keys)
        {
            for (int i = 0; i < keys.Count; i++)
            {
                CellKey cell = keys[i];
                if (cell.Layer == host.settings.Layer)
                {
                    // 与 SubscriptionCellResolver 交给外部分类器的完整闭矩形一致。
                    double size = unitGrid.Size;
                    AddBand(new ViewRect(cell.X * size, cell.Z * size, (cell.X + 1L) * size, (cell.Z + 1L) * size));
                }
            }
        }

        /// <summary>只在视域更新时按可配置距离扩边，原缓冲余量仍由真实热登记独立处理。</summary>
        private void AddBand(ViewRect r)
        {
            proposedBands.Add(new PointBand(r.MinX - width, r.MaxX + width, r.MinZ - width, r.MaxZ + width));
        }

        /// <summary>固定身份朝向，非单位盒、球和竖直胶囊仅在创建时登记其投影元数据。</summary>
        private void BindFootprint(int slot, in ShapeConfig shape)
        {
            if (shape.Kind != ShapeKind.Box || shape.Size.X != 1 || shape.Size.Z != 1 ||
                shape.LocalCenter.X != 0 || shape.LocalCenter.Z != 0)
            {
                // 盒用水平对角半径，球和直立胶囊用原半径。之后只比较连续实点。
                double radius = shape.Radius;
                if (shape.Kind == ShapeKind.Box)
                {
                    double x = shape.Size.X * .5;
                    double z = shape.Size.Z * .5;
                    radius = Math.Max(Math.Max(x, z), PortableMath.BitIncrement(Math.Sqrt(x * x + z * z)));
                }
                footprints ??= new Dictionary<int, Footprint>();
                footprints.Add(slot, new Footprint(shape.LocalCenter.X, shape.LocalCenter.Z, radius));
                entries[slot].Different = true;
            }
        }

        /// <summary>只读最终实点。索引筛选只决定候选，触边仍按连续坐标判定。</summary>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private bool PointTouches(int slot, in Position p)
        {
            return WithinBands(slot, in p, bands.AsSpan());
        }

        private bool WithinBands(int slot, in Position p, ReadOnlySpan<PointBand> ranges)
        {
            if (!entries[slot].Different)
            {
                foreach (ref readonly PointBand a in ranges)
                {
                    if (p.X >= a.Unit.MinX && p.X <= a.Unit.MaxX && p.Z >= a.Unit.MinZ && p.Z <= a.Unit.MaxZ)
                    {
                        return true;
                    }
                }
                return false;
            }
            Footprint f = footprints[slot];
            double x = p.X + f.OffsetX;
            double z = p.Z + f.OffsetZ;
            foreach (ref readonly PointBand a in ranges)
            {
                if (x >= a.L - f.Radius && x <= a.R + f.Radius && z >= a.B - f.Radius && z <= a.T + f.Radius)
                {
                    return true;
                }
            }
            return false;
        }

        /// <summary>消费本批紧凑段。仍冷只更新实点和写次数，不计算胖格或执行预测链。</summary>
#if NET6_0_OR_GREATER && !UNITY_5_3_OR_NEWER
        [MethodImpl(MethodImplOptions.AggressiveOptimization)]
#endif
        private bool ApplyPointSpan(ReadOnlySpan<ColdPosition> batch, bool effectivePoints, out bool changed)
        {
            changed = false;
            foreach (ref readonly ColdPosition sample in batch)
            {
                int slot = sample.Slot;
                ref Entry entry = ref entries[slot];
#if !C2_ATOMIC_TEST
                if (effectivePoints && points[slot] == sample.Point) { entry.Pending = false; continue; }
#endif
                changed = true;
                IndexCenter(slot, in sample.Point, entry.Grid);
                points[slot] = sample.Point;
                entry.Unapplied = checked(entry.Unapplied + 1);
                if (pointSweep)
                {
                    DeferPoint(slot);
                }
                else if (Locked && Held(Handle(slot)))
                {
                    if (!MoveHeld(Handle(slot), ref entry, PointTouches(slot, in sample.Point)))
                    {
                        return false;
                    }
                }
                else if (PointTouches(slot, in sample.Point))
                {
                    if (!Wake(Handle(slot), ref entry))
                    {
                        return false;
                    }
                }
                entry.Pending = false;
            }
            return true;
        }

        /// <summary>热退只撤一次原热成员。远端落点不能先登记为新的热格。</summary>
        private bool DropPoint(EntityHandle h, ref Entry entry, long writes = 0)
        {
            if (!host.movement.TryGetLatest(h, out EntitySnapshot state))
            {
                return false;
            }
            if (AtOrigin(h.Slot) && !state.HasMotionPlan && !host.dueBook.TryGetAppointment(h, out _) &&
                !host.safety.TryGetCertificate(h, out _))
            {
                if (writes != 0 && host.SetPositionCore(h, points[h.Slot], checked((int)writes)) != WriteStatus.Queued)
                {
                    return false;
                }
                return Hide(h, ref entry);
            }
            // 不再保留热登记，无需先按旧位置重核覆盖。撤票、清证和计划后直接撤原成员。
            if (state.HasMotionPlan)
            {
                if (!host.CancelCurrentAppointment(h) || host.movement.InvalidateMotion(h) != WriteStatus.Queued)
                {
                    return false;
                }
                host.safety.RevokeCertificate(h);
                host.movement.Commit();
            }
            return Park(h, ref entry);
        }

        /// <summary>普通位置槽用合并末点判带。当前点入带直接首次登记，不恢复旧远场格。</summary>
        private WriteStatus MovePoint(in PublicPositionWrite sample, ref Entry entry)
        {
            EntityHandle h = sample.Entity;
            int slot = h.Slot;
            Position p = sample.Position;
            IndexCenter(slot, in p, entry.Grid);
            if (pointSweep)
            {
                points[slot] = p;
                entry.Unapplied = checked(entry.Unapplied + sample.PositionWriteCount);
                DeferPoint(slot);
                return WriteStatus.Queued;
            }
            bool hot = PointTouches(slot, in p);
            if (entry.Cold)
            {
                points[slot] = p;
                entry.Unapplied = checked(entry.Unapplied + sample.PositionWriteCount);
                if (Locked && Held(h))
                {
                    return MoveHeld(h, ref entry, hot) ? WriteStatus.Queued : WriteStatus.Conflict;
                }
                if (hot)
                {
                    return Wake(h, ref entry) ? WriteStatus.Queued : WriteStatus.Conflict;
                }
                return WriteStatus.Queued;
            }
            if (!hot)
            {
                points[slot] = p;
                if (!DropPoint(h, ref entry, sample.PositionWriteCount))
                {
                    return WriteStatus.Conflict;
                }
                entry.Unapplied = Held(h) ? 0 : sample.PositionWriteCount;
                return WriteStatus.Queued;
            }
            WriteStatus result = host.SetPositionCore(h, p, sample.PositionWriteCount, stableObserver);
            if (result == WriteStatus.Queued)
            {
                points[slot] = p;
            }
            return result;
        }

        /// <summary>观察变动覆盖静止实体。只有真正进入或退出才进入原热维护。</summary>
        private bool ReconcilePoint(int slot)
        {
            ref Entry entry = ref entries[slot];
#if !C2_ATOMIC_TEST
            if (entry.Generic) return ReconcileGeneric(slot, ref entry);
#endif
            bool moved = entry.PointChanged;
            entry.PointChanged = false;
            bool hot = PointTouches(slot, in points[slot]);
            if (entry.Cold)
            {
                if ((hot || moved) && Locked && Held(Handle(slot)))
                {
                    return MoveHeld(Handle(slot), ref entry, hot);
                }
                if (hot)
                {
                    return Wake(Handle(slot), ref entry);
                }
                return true;
            }
            long writes = entry.Unapplied;
            if (!hot)
            {
                if (!DropPoint(Handle(slot), ref entry, writes))
                {
                    return false;
                }
                entry.Unapplied = Held(Handle(slot)) ? 0 : writes;
                return true;
            }
            if (moved)
            {
                if (host.SetPositionCore(Handle(slot), points[slot], checked((int)writes)) != WriteStatus.Queued)
                {
                    return false;
                }
                entry.Unapplied = 0;
            }
            return true;
        }

        /// <summary>外部计划是原有受理顺序屏障，已判过且没有后续新写的槽无需再判。</summary>
        private bool ResolvePointBarrier(int slot)
        {
            if (!pointSweep || entries[slot].ClassifiedAt == sweepId)
            {
                return true;
            }
            if (!ReconcilePoint(slot))
            {
                return false;
            }
            entries[slot].ClassifiedAt = sweepId;
            return true;
        }

        /// <summary>显式热计划按实际受理序消费。冷体不持有计划，入带需由上层重新提供。</summary>
        internal WriteStatus OfferMotion(EntityHandle h, MotionPlan plan)
        {
            if (PointFirst && Contains(h))
            {
                if (!ResolvePointBarrier(h.Slot))
                {
                    return WriteStatus.Conflict;
                }
                if (entries[h.Slot].Cold)
                {
                    return WriteStatus.Queued;
                }
            }
            return host.PublicSetMotion(h, plan);
        }

        /// <summary>当前代的点流权威状态及格内双向链接，前后槽号 -1 表示链端。</summary>
        private struct Entry
        {
            internal long Generation;
            internal long Unapplied;
            internal bool Cold;
            internal bool Pinned;
            internal bool Pending;
            internal bool Different;
            internal bool Generic;
            internal ShapeConfig FixedShape;
            internal double GenericRadius;
            internal bool PointChanged;
            internal long ClassifiedAt;
            internal PointGrid Grid;
            internal (int X, int Z) Cell;
            internal int Previous;
            internal int Next;
        }

        private readonly DeadlineAoiHost host;
        private readonly double width;
        private readonly Dictionary<ObserverHandle, SubscriptionCellSet> observers = new();
        private HashSet<CellKey> union;
        private HashSet<CellKey> next;
        private long left = long.MaxValue;
        private long right = long.MinValue;
        private long bottom = long.MaxValue;
        private long top = long.MinValue;
        private Entry[] entries;
        private int[] codes;
        private Position[] points;
        private int extent;
        private readonly ColdPosition[] staged;
        private int count;
        private ColdRun[] runs = Array.Empty<ColdRun>();
        private int runCount;

        internal ReadOnlySpan<ColdRun> PendingRuns => runs.AsSpan(0, runCount);

        internal int Count => count;
        internal ReadOnlySpan<ColdPosition> PendingPositions => staged.AsSpan(0, count);

        internal InterestPartition(DeadlineAoiHost host, double width, bool pointFirst, bool coldGridRegistration)
        {
            this.host = host;
            this.width = width;
            int size = Math.Min(32768, host.options.Capacity);
            entries = new Entry[size];
            PointFirst = pointFirst;
            ColdGridRegistration = coldGridRegistration;
            if (pointFirst)
            {
                unitGrid = new PointGrid(host.settings.CellWidth);
                deferredPoints = new List<EntityHandle>();
                pieces = new List<ViewRect>();
                visitedHeads = new HashSet<int>();
                bands = new PortableSpanList<PointBand>();
                rectangles = new Dictionary<ObserverHandle, (ViewRect Visible, ViewRect Preload)>();
                activeBands = new HashSet<PointBand>();
                proposedBands = new HashSet<PointBand>();
            }
            else
            {
                union = new HashSet<CellKey>();
                next = new HashSet<CellKey>();
                codes = new int[size];
            }
            points = new Position[size];
            // 仅预留初始容量。后续增长的槽仍可命中，超出本批容量则转回原命令队列。
            staged = new ColdPosition[size];
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        internal bool Contains(EntityHandle h)
        {
            return (uint)h.Slot < (uint)extent && h.Generation > 0 && entries[h.Slot].Generation == h.Generation
                && h.Owner == host.owner;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        internal bool IsCold(EntityHandle h) => Contains(h) && entries[h.Slot].Cold;
        internal bool IsMeasuredEntry(EntityHandle h) => Contains(h) && !entries[h.Slot].Generic;
        internal bool TryCheckMeasuredSeed(EntityHandle h,out bool measured)
        {
            measured=IsMeasuredEntry(h);
            return measured && !entries[h.Slot].Pinned;
        }
        internal bool TryReadMeasuredSeed(EntityHandle h,bool skipPoint,out Position point,out ShapeConfig shape,out bool measured)
        {
            measured=IsMeasuredEntry(h);
            if(measured && !entries[h.Slot].Pinned)
            { point=skipPoint?default:points[h.Slot]; shape=entries[h.Slot].FixedShape; return true; }
            point=default;shape=default;return false;
        }

        /// <summary>只受理已发布冷实体的有效首写。若已存在普通槽，先保证段表容量。</summary>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        internal bool TryStage(in EntityHandle h, in Position point, int regularCount)
        {
            int slot = h.Slot;
            if ((uint)slot >= (uint)extent || h.Generation <= 0 || h.Owner != host.owner || count == staged.Length)
            {
                return false;
            }
            ref Entry entry = ref entries[slot];
            if (entry.Generic || !entry.Cold || entry.Pending || entry.Generation != h.Generation || !MeasuredGrid.Supports(in point))
            {
                return false;
            }
            if (regularCount != 0)
            {
                if (runCount != 0 && runs[runCount - 1].BeforeRegularCount == regularCount)
                {
                    runs[runCount - 1].Count++;
                }
                else
                {
                    StartRun(regularCount);
                }
            }
            ref ColdPosition sample = ref staged[count];
            sample.Point = point;
            sample.Slot = slot;
            entry.Pending = true;
            count++;
            return true;
        }

        private void StartRun(int regularCount)
        {
            if (runCount == runs.Length)
            {
                Array.Resize(ref runs, Math.Max(4, runCount * 2));
            }
            runs[runCount] = new ColdRun { BeforeRegularCount = regularCount, Start = count, Count = 1 };
            runCount++;
        }

        internal EntityHandle Handle(int slot) => new(host.owner, slot, entries[slot].Generation);

        /// <summary>撤销或回退只访问实际受理的槽。纯段成功时已在提交循环内清标记。</summary>
        internal void ClearPending()
        {
            for (int i = 0; i < count; i++)
            {
                entries[staged[i].Slot].Pending = false;
            }
            FinishPending();
        }

        internal void FinishPending()
        {
            count = 0;
            runCount = 0;
        }

        /// <summary>封闭写内按受理顺序应用。入带前保留旧点、登记码和待补版本，交给原 Move 恢复。</summary>
#if NET6_0_OR_GREATER && !UNITY_5_3_OR_NEWER
        [MethodImpl(MethodImplOptions.AggressiveOptimization)]
#endif
        internal bool ApplyPending(int start, int length, bool effectivePoints, out bool changed)
        {
            changed = false;
            ReadOnlySpan<ColdPosition> batch = staged.AsSpan(start, length);
            if (PointFirst)
            {
                return ApplyPointSpan(batch, effectivePoints, out changed);
            }
            foreach (ref readonly ColdPosition sample in batch)
            {
                int slot = sample.Slot;
                ref Entry entry = ref entries[slot];
#if !C2_ATOMIC_TEST
                if (effectivePoints && points[slot] == sample.Point) { entry.Pending = false; continue; }
#endif
                changed = true;
#if W1_SCOPE
                if (host.Authority != null) host.Authority.Scope.ColdRows++;
#endif
                int code = MeasuredGrid.Next(codes[slot], in sample.Point);
                if (Near(code, in sample.Point))
                {
                    var write = new PublicPositionWrite(Handle(slot), sample.Point, 1);
                    if (Move(in write) != WriteStatus.Queued)
                    {
                        return false;
                    }
                }
                else
                {
                    entry.Unapplied = checked(entry.Unapplied + 1);
                    host.Authority?.Active(Handle(slot))?.CheckSample(sample.Point, host.NowTick, host.options.TicksPerSecond);
                    points[slot] = sample.Point;
                    codes[slot] = code;
                }
                entry.Pending = false;
            }
            return true;
        }

        internal bool Includes(CellKey cell)
        {
            if (!PointFirst)
            {
                return union.Contains(cell);
            }
            // 公开读格只认原订阅，直接复用已有集合，不随镜头移动重建一份格并集。
            foreach (SubscriptionCellSet cells in observers.Values)
            {
                if (cells.ContainsVisible(cell) || cells.ContainsPreloadOnly(cell))
                {
                    return true;
                }
            }
            return false;
        }

        internal bool ReadCold(EntityHandle h, ref Position p, ref long version, out CellKey? center)
        {
            center = default;
            if (!IsCold(h))
            {
                return false;
            }
            int slot = h.Slot;
            p = points[slot];
            version += entries[slot].Unapplied;
            if (!PointFirst)
            {
                center = new CellKey(host.settings.Layer, MeasuredGrid.X(codes[slot]), MeasuredGrid.Z(codes[slot]));
            }
            else if (ColdGridRegistration && entries[slot].Grid == unitGrid)
            {
                var cell = entries[slot].Cell;
                center = new CellKey(host.settings.Layer, cell.X, cell.Z);
            }
            return true;
        }

        /// <summary>只读原系统已经准备成功的观察格，无需重调外部分类。相同联合范围不重扫。</summary>
        internal bool Prepare(PreparedObserverBatch batch,
            IReadOnlyDictionary<ObserverHandle, ObserverRectangleCache> accepted, bool playerChanged)
        {
            stableObserver = batch == null && !playerChanged;
            pointSweep = false;
#if !C2_ATOMIC_TEST
            lastPartitionUsed = false;
            lastPartitionHot = lastPartitionCold = 0;
#endif
            if (stableObserver)
            {
                return false;
            }
            if (batch != null)
            {
                foreach (ObserverHandle h in batch.Removals)
                {
                    observers.Remove(h);
                }
                foreach (var pair in batch.Cells)
                {
                    observers[pair.Key] = pair.Value;
                }
                if (PointFirst)
                {
                    UpdateRectangles(batch, accepted);
                }
            }
            if (PointFirst)
            {
                pointSweep = PreparePointBands();
                return pointSweep;
            }
            next.Clear();
            foreach (SubscriptionCellSet cells in observers.Values)
            {
                next.UnionWith(cells.VisibleCells);
                next.UnionWith(cells.PreloadOnlyCells);
            }
            if (next.SetEquals(union))
            {
                return false;
            }
            (union, next) = (next, union);
            left = bottom = long.MaxValue;
            right = top = long.MinValue;
            foreach (CellKey cell in union)
            {
                left = Math.Min(left, cell.X - 1L);
                right = Math.Max(right, cell.X + 1L);
                bottom = Math.Min(bottom, cell.Z - 1L);
                top = Math.Max(top, cell.Z + 1L);
            }
            return true;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private bool Near(int code, in Position p)
        {
#if W1_SCOPE
            if (host.Authority != null) host.Authority.Scope.NearChecks++;
#endif
            int x = MeasuredGrid.X(code);
            int z = MeasuredGrid.Z(code);
            return x >= left && x <= right && z >= bottom && z <= top && Touches(code, p, x, z);
        }

        private bool Touches(int code, in Position p, int x, int z)
        {
            for (int cx = x - 1; cx <= x + 1; cx++)
            {
                for (int cz = z - 1; cz <= z + 1; cz++)
                {
                    if (!union.Contains(new CellKey(host.settings.Layer, cx, cz)))
                    {
                        continue;
                    }
                    if (cx >= MeasuredGrid.Left(code) && cx <= MeasuredGrid.Right(code)
                        && cz >= MeasuredGrid.Bottom(code) && cz <= MeasuredGrid.Top(code))
                    {
                        return true;
                    }
                    double x0 = cx * 8d;
                    double z0 = cz * 8d;
                    if ((p.X + .5) + .25 >= x0 - width && (p.X - .5) - .25 <= x0 + 8 + width
                        && (p.Z + .5) + .25 >= z0 - width && (p.Z - .5) - .25 <= z0 + 8 + width)
                    {
                        return true;
                    }
                }
            }
            return false;
        }

        /// <summary>创建已通过原整批验证。仅远端纯实测流绕过真实成员注册。</summary>
        internal bool Start(PublicBatchOperation op, bool finalState)
        {
            int slot = op.Entity.Slot;
            if (slot >= entries.Length)
            {
                int size = Math.Max(checked(slot + 1), checked(entries.Length * 2));
                Array.Resize(ref entries, size);
                if (!PointFirst)
                {
                    Array.Resize(ref codes, size);
                }
                Array.Resize(ref points, size);
            }
            if (entries[slot].Generation != 0)
            {
                throw new InvalidOperationException("Measured generation still live");
            }
            extent = Math.Max(extent, slot + 1);
            ref Entry entry = ref entries[slot];
            entry.Generation = op.Entity.Generation;
            entry.FixedShape = op.Shape;
            if (host.Authority?.Active(op.Entity) is AuthorityEntry created)
            {
                created.SourceTick = host.NowTick;
            }
            if (PointFirst)
            {
                BindFootprint(slot, op.Shape);
                PointGrid grid = unitGrid;
                if (entry.Different)
                {
                    Footprint footprint = footprints[slot];
                    grid = ShapeGrid(footprint.Radius + Math.Max(Math.Abs(footprint.OffsetX), Math.Abs(footprint.OffsetZ)));
                }
                IndexCenter(slot, op.Position, grid);
                points[slot] = op.Position;
                if (pointSweep && !finalState)
                {
                    DeferPoint(slot);
                    entry.Cold = true;
                    return true;
                }
                entry.Cold = !PointTouches(slot, op.Position);
                entry.ClassifiedAt = sweepId;
                return entry.Cold;
            }
            if (!MeasuredGrid.Supports(op.Position))
            {
                entry.Pinned = true;
                return false;
            }
            int code = MeasuredGrid.Next(-1, op.Position);
            codes[slot] = code;
            points[slot] = op.Position;
            entry.Cold = !Near(code, op.Position);
            return entry.Cold;
        }

        internal void Forget(EntityHandle h)
        {
            if (Contains(h))
            {
                if (entries[h.Slot].Grid != null)
                {
                    UnlinkCenter(ref entries[h.Slot]);
                }
                entries[h.Slot] = default;
                if (!PointFirst)
                {
                    codes[h.Slot] = default;
                }
                footprints?.Remove(h.Slot);
                points[h.Slot] = default;
            }
        }

        // 已封闭且预检证明为顺序纯位置数组，整个数组只做一次类型分派。
        internal bool ApplyOrderedPositions(List<PublicPositionWrite> positions, ref int applied, bool effectivePoints, out bool changed)
        {
            changed = false;
            foreach (PublicPositionWrite sample in positions)
            {
                EntityHandle h = sample.Entity;
#if !C2_ATOMIC_TEST
                if (!LeaveGenericForLegacy(h)) return false;
#endif
                WriteStatus status;
                if (effectivePoints && TryMoveFinalMeasured(in sample, out status, out bool effective))
                {
                    changed |= effective;
                }
                else if (effectivePoints && !host.PublicHasExplicitCoverage(h) && host.TryGetMaintenanceEntity(h, out EntitySnapshot before))
                {
                    bool effectivePoint = sample.Position != before.Position;
                    changed |= effectivePoint;
                    status = effectivePoint ? host.SetPositionCore(h, sample.Position, 1) : WriteStatus.Queued;
                }
                else
                {
                    // Frozen explicit coverage compatibility retains its original complete write semantics.
                    status = !Contains(h) || entries[h.Slot].Pinned
                        ? host.SetPositionCore(h, sample.Position, sample.PositionWriteCount)
                        : MovePoint(in sample, ref entries[h.Slot]);
                    changed = true;
                }
                if (status != WriteStatus.Queued) return false;
                applied += sample.PositionWriteCount;
            }
            return true;
        }

        // Measured ordinary points are already final-coordinate segments. User contract: no extra
        // maintenance for a final point equal to the authoritative point, one effective version otherwise.
        internal bool TryMoveFinalMeasured(in PublicPositionWrite sample, out WriteStatus result, out bool changed)
        {
            result = WriteStatus.Conflict;
            changed = false;
            EntityHandle h = sample.Entity;
            if (!PointFirst || host.Authority != null || host.PublicHasExplicitCoverage(h) || !IsMeasuredEntry(h)) return false;
            ref Entry entry = ref entries[h.Slot];
            if (entry.Pinned)
            {
                if (!host.TryGetMaintenanceEntity(h, out EntitySnapshot actual)) return false;
                changed = actual.Position != sample.Position;
                result = changed ? host.SetPositionCore(h, sample.Position, 1) : WriteStatus.Queued;
                return true;
            }
            changed = points[h.Slot] != sample.Position;
            if (!changed) { result = WriteStatus.Queued; return true; }
            var final = new PublicPositionWrite(h, sample.Position, 1);
            result = MovePoint(in final, ref entry);
            return true;
        }

        /// <summary>沿用原已合并的位置段。冷端不读实体字典、不枚举登记格、不调用 A08 或预约系统。</summary>
        internal WriteStatus Move(in PublicPositionWrite sample)
        {
            EntityHandle h = sample.Entity;
            int slot = h.Slot;
            if (!Contains(h) || entries[slot].Pinned)
            {
                host.Authority?.Active(h)?.CheckSample(sample.Position, host.NowTick, host.options.TicksPerSecond);
                return host.SetPositionCore(h, sample.Position, sample.PositionWriteCount);
            }
            ref Entry entry = ref entries[slot];
            if (PointFirst)
            {
                return MovePoint(in sample, ref entry);
            }
            Position p = sample.Position;
            bool waking = entry.Cold;
            host.Authority?.Active(h)?.CheckSample(in p, host.NowTick, host.options.TicksPerSecond);
            if (!MeasuredGrid.Supports(in p))
            {
                if (entry.Cold && !Wake(h, ref entry))
                {
                    return WriteStatus.Conflict;
                }
                entry.Pinned = true;
                WriteStatus result = host.SetPositionCore(h, p, sample.PositionWriteCount);
                return result == WriteStatus.Queued && waking && !RestorePlan(h) ? WriteStatus.Conflict : result;
            }
            int code = MeasuredGrid.Next(codes[slot], in p);
            bool hot = Near(code, in p);
            if (entry.Cold && !hot)
            {
                points[slot] = p;
                codes[slot] = code;
                entry.Unapplied = checked(entry.Unapplied + sample.PositionWriteCount);
                return WriteStatus.Queued;
            }
            if (entry.Cold && !Wake(h, ref entry))
            {
                return WriteStatus.Conflict;
            }
            WriteStatus written = host.SetPositionCore(h, p, sample.PositionWriteCount);
            if (written != WriteStatus.Queued)
            {
                return written;
            }
            points[slot] = p;
            codes[slot] = code;
            if (waking && !RestorePlan(h))
            {
                return WriteStatus.Conflict;
            }
            return hot || Park(h, ref entry) ? WriteStatus.Queued : WriteStatus.Conflict;
        }

        /// <summary>点流按差集及有序写结算，原实测接管模式保留原有判定。</summary>
        internal bool Reconcile()
        {
            if (PointFirst)
            {
                bool success = ReconcileIndex();
                pointSweep = false;
                return success;
            }
            for (int i = 0; i < extent; i++)
            {
                ref Entry entry = ref entries[i];
#if W1_SCOPE
                if (host.Authority != null) host.Authority.Scope.ReconcileVisits++;
#endif
                if (entry.Generation == 0 || entry.Pinned || entry.Cold != Near(codes[i], in points[i]))
                {
                    continue;
                }
                EntityHandle h = new(host.owner, i, entry.Generation);
                if (!(entry.Cold ? Wake(h, ref entry) && RestorePlan(h) : Park(h, ref entry)))
                {
                    return false;
                }
            }
            return true;
        }

        /// <summary>补齐未写姿态版本。点流按末点首次注册，原实测接管模式恢复旧有效格。</summary>
        private bool Wake(EntityHandle h, ref Entry entry)
        {
            int slot = h.Slot;
            long count = entry.Unapplied;
            while (count > 0)
            {
                int part = (int)Math.Min(count, int.MaxValue);
                if (host.movement.WriteAndCommitSample(h, points[slot], part, keepMotion: false,
                        hasWorkingSnapshot: true) != WriteStatus.Queued)
                {
                    return false;
                }
                count -= part;
            }
            if (!host.movement.TryGetLatest(h, out EntitySnapshot current) || current.HasMotionPlan
                || current.Position != points[slot])
            {
                return false;
            }
            if (PointFirst)
            {
                if (host.backend.Register(h, ToRealPose(h, current), current.Shape, null, host.dueBook.NowTick).Outcome != FatRegionOutcome.Registered)
                {
                    return false;
                }
                // 显式层跳过路由。路由和暂存共用本次登记格，发布前由暂存路径复制。
                bool explicitLayer = host.layerStates.ContainsKey(h);
                ReadOnlySpan<CellKey> cells = host.backend.ReadRegisteredCells(h);
                if ((!explicitLayer && !host.SyncRouterCells(h, cells, allowReuse: false))
                    || !host.PublishTransition(h, cells, true))
                {
                    return false;
                }
            }
            else
            {
                CellKey[] old = MeasuredGrid.Expand(codes[slot], host.settings.Layer);
                if (!host.backend.RestoreMeasuredCells(h, ToRealPose(h, current), current.Shape, host.dueBook.NowTick, old)
                    || !host.SyncRouterFromA08(h, allowReuse: false)
                    || !host.PublishMembershipChanges(DiffCells(h, ReadOnlySpan<CellKey>.Empty, old)))
                {
                    return false;
                }
            }
            entry.Cold = false;
            entry.Unapplied = 0;
#if W1_SCOPE
            host.Authority?.Scope.Woke.Add(h);
#endif
            return true;
        }

        /// <summary>降为冷态时只撤热成员，不注销身份、不撤销其他实体的计划。</summary>
        private bool Park(EntityHandle h, ref Entry entry)
        {
            if (host.Authority?.Active(h) != null)
            {
                if (!BeforePark(h, ref entry))
                {
                    return false;
                }
                if (entry.Pinned)
                {
                    return true;
                }
            }
            ReadOnlySpan<CellKey> before = host.backend.ReadRegisteredCells(h);
            if (before.IsEmpty || host.dueBook.TryGetAppointment(h, out _) || host.safety.TryGetCertificate(h, out _)
                || host.backend.Remove(h).Outcome != FatRegionOutcome.Removed
                || host.layerRouter.Remove(h).Status != LayerRouteStatus.Applied
                || !host.PublishTransition(h, before, false))
            {
                return false;
            }
            host.precision.InvalidateEntity(h);
            host.precision.Geometry.Invalidate(h);
            entry.Cold = true;
            entry.Unapplied = 0;
#if W1_SCOPE
            host.Authority?.Scope.Parked.Add(h);
#endif
            return true;
        }
    }
}
#endif
