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

    internal bool PointFirst => interest != null && interest.PointFirst;
    internal bool ColdGridRegistration => interest != null && interest.ColdGridRegistration;

    internal bool EnableInterest(double width, bool pointFirst, bool coldGridRegistration)
    {
        if (interest != null || !(width > 0 && width <= 4) || settings.CellWidth != 8 || settings.SafetyMargin != .25)
        {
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
            center = stored;
            return true;
        }
        try
        {
            center = new CellKey(settings.Layer, WorldConventions.PointCell(point.X, settings.CellWidth),
                WorldConventions.PointCell(point.Z, settings.CellWidth));
        }
        catch (ArgumentOutOfRangeException)
        {
            // 偏心热体的真实形状可登记，但原点可以超出格号域。
            center = null;
        }
        return true;
    }

    /// <summary>槽号仅作寻址，所有查询和写入还必须匹配会话与代。数组只用于已声明点流。</summary>
    private sealed partial class InterestPartition
    {
        /// <summary>纯点模式不声明逐源接管。冷体只保存权威点、身份与待合并写次数。</summary>
        internal readonly bool PointFirst;
        internal readonly bool ColdGridRegistration;

        private readonly record struct Footprint(double OffsetX, double OffsetZ, double Radius);
        private Dictionary<int, Footprint> footprints;
        private Dictionary<int, CellKey> wideCodes;
        private readonly record struct PointBand(double L, double R, double B, double T, int X0, int X1, int Z0, int Z1)
        {
            internal readonly double UnitL=L-.5, UnitR=R+.5, UnitB=B-.5, UnitT=T+.5;
        }
        private readonly PortableSpanList<PointBand> bands;
        // 仅改可见范围时预载并集仍可能不变，不能以未扫带代替本拍未操作视野。
        private bool stableObserver;
        private bool pointSweep;

        private readonly Dictionary<ObserverHandle, (ViewRect Visible, ViewRect Preload)> rectangles;
        private HashSet<PointBand> activeBands;
        private HashSet<PointBand> proposedBands;

        /// <summary>用已通过外部校验的真实矩形判热。格表只用于公开订阅或自定义非矩形视域的保守覆盖。</summary>
        private bool PreparePointBands(PreparedObserverBatch batch,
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
            proposedBands.Clear();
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
                    AddBand(new ViewRect(cell.X * 8d, cell.Z * 8d, cell.X * 8d + 8, cell.Z * 8d + 8));
                }
            }
        }

        /// <summary>只在视域更新时按可配置距离扩边，原缓冲余量仍由真实热登记独立处理。</summary>
        private void AddBand(ViewRect r)
        {
            static int Cell(double axis) => (int)Math.Clamp(Math.Floor(axis / 8), int.MinValue, int.MaxValue);
            proposedBands.Add(new PointBand(r.MinX - width, r.MaxX + width, r.MinZ - width, r.MaxZ + width,
                Cell(r.MinX), Cell(r.MaxX), Cell(r.MinZ), Cell(r.MaxZ)));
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

        /// <summary>只读本拍最后实点。不读 A03/几何或票。移镜时可用旧逻辑中心格保守排除远格。</summary>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private bool PointTouches(int slot, in Position p, bool cached)
        {
            return WithinBands(slot, in p, cached, bands.AsSpan());
        }

        private bool WithinBands(int slot, in Position p, bool cached, ReadOnlySpan<PointBand> ranges)
        {
            if (!entries[slot].Different)
            {
                int code = cached && ColdGridRegistration && entries[slot].Cold ? codes[slot] : -1;
                foreach (ref readonly PointBand a in ranges)
                {
                    if (code >= 0 && ((long)MeasuredGrid.X(code) < (long)a.X0 - 1 || (long)MeasuredGrid.X(code) > (long)a.X1 + 1
                        || (long)MeasuredGrid.Z(code) < (long)a.Z0 - 1 || (long)MeasuredGrid.Z(code) > (long)a.Z1 + 1))
                    {
                        continue;
                    }
                    if (p.X >= a.UnitL && p.X <= a.UnitR && p.Z >= a.UnitB && p.Z <= a.UnitT)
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

        /// <summary>可选逻辑索引只保存中心格。超出可编码域时保留最新实点，移镜仍精确判定。</summary>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private void CachePointCell(int slot, in Position p)
        {
            if (!ColdGridRegistration)
            {
                return;
            }
            if (Math.Abs(p.X) >= 16384 || Math.Abs(p.Z) >= 16384)
            {
                codes[slot] = -1;
                wideCodes ??= new Dictionary<int, CellKey>();
                try
                {
                    wideCodes[slot] = new CellKey(host.settings.Layer, WorldConventions.PointCell(p.X, 8), WorldConventions.PointCell(p.Z, 8));
                }
                catch (ArgumentOutOfRangeException)
                {
                    wideCodes.Remove(slot);
                }
                return;
            }
            if (codes[slot] < 0)
            {
                wideCodes?.Remove(slot);
            }
            int x = (int)Math.Floor(p.X * .125);
            int z = (int)Math.Floor(p.Z * .125);
            if (x == 0 && p.X < 0)
            {
                x = -1;
            }
            if (z == 0 && p.Z < 0)
            {
                z = -1;
            }
            codes[slot] = (x + 2048) | ((z + 2048) << 12);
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
                points[slot] = sample.Point;
                entry.Unapplied = checked(entry.Unapplied + 1);
                if (pointSweep)
                {
                    entry.PointChanged = true;
                    entry.Classified = false;
                }
                else if (Locked && Held(Handle(slot)))
                {
                    if (!MoveHeld(Handle(slot), ref entry, PointTouches(slot, in sample.Point, false)))
                    {
                        return false;
                    }
                }
                else if (PointTouches(slot, in sample.Point, false))
                {
                    if (!Wake(Handle(slot), ref entry))
                    {
                        return false;
                    }
                }
                else
                {
                    CachePointCell(slot, in sample.Point);
                }
                entry.Pending = false;
            }
            return true;
        }

        /// <summary>热退只撤一次原热成员。远端落点不能先登记为新的热格。</summary>
        private bool DropPoint(EntityHandle h, ref Entry entry, long writes = 0)
        {
            if (AtOrigin(h.Slot) && host.movement.TryGetLatest(h, out EntitySnapshot originState) &&
                !originState.HasMotionPlan && !host.dueBook.TryGetAppointment(h, out _) &&
                !host.safety.TryGetCertificate(h, out _))
            {
                if (writes != 0 && host.SetPositionCore(h, points[h.Slot], checked((int)writes)) != WriteStatus.Queued)
                {
                    return false;
                }
                return Hide(h, ref entry);
            }
            if (!host.movement.TryGetLatest(h, out EntitySnapshot state) ||
                (state.HasMotionPlan && host.PublicInvalidateMotion(h) != WriteStatus.Queued) ||
                !Park(h, ref entry))
            {
                return false;
            }
            CachePointCell(h.Slot, in points[h.Slot]);
            return true;
        }

        /// <summary>普通位置槽用合并末点判带。当前点入带直接首次登记，不恢复旧远场格。</summary>
        private WriteStatus MovePoint(in PublicPositionWrite sample, ref Entry entry)
        {
            EntityHandle h = sample.Entity;
            int slot = h.Slot;
            Position p = sample.Position;
            if (pointSweep)
            {
                points[slot] = p;
                entry.Unapplied = checked(entry.Unapplied + sample.PositionWriteCount);
                entry.PointChanged = true;
                entry.Classified = false;
                return WriteStatus.Queued;
            }
            bool hot = PointTouches(slot, in p, false);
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
                CachePointCell(slot, in p);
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
            bool hot = PointTouches(slot, in points[slot], !moved);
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
                if (moved)
                {
                    CachePointCell(slot, in points[slot]);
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
            if (!pointSweep || entries[slot].Classified)
            {
                return true;
            }
            if (!ReconcilePoint(slot))
            {
                return false;
            }
            entries[slot].Classified = true;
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
            internal bool Classified;
        }

        private readonly DeadlineAoiHost host;
        private readonly double width;
        private readonly Dictionary<ObserverHandle, SubscriptionCellSet> observers = new();
        private HashSet<CellKey> union = new();
        private HashSet<CellKey> next = new();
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
                bands = new PortableSpanList<PointBand>();
                rectangles = new Dictionary<ObserverHandle, (ViewRect Visible, ViewRect Preload)>();
                activeBands = new HashSet<PointBand>();
                proposedBands = new HashSet<PointBand>();
            }
            codes = !pointFirst || coldGridRegistration ? new int[size] : Array.Empty<int>();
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

        internal bool Includes(CellKey cell) => union.Contains(cell);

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
            if (!PointFirst || (ColdGridRegistration && codes[slot] >= 0))
            {
                center = new CellKey(host.settings.Layer, MeasuredGrid.X(codes[slot]), MeasuredGrid.Z(codes[slot]));
            }
            else if (ColdGridRegistration && wideCodes != null && wideCodes.TryGetValue(slot, out CellKey wide))
            {
                center = wide;
            }
            return true;
        }

        /// <summary>只读原系统已经准备成功的观察格，无需重调外部分类。相同联合范围不重扫。</summary>
        internal bool Prepare(PreparedObserverBatch batch,
            IReadOnlyDictionary<ObserverHandle, ObserverRectangleCache> accepted)
        {
            stableObserver = batch == null;
            pointSweep = false;
#if !C2_ATOMIC_TEST
            lastPartitionUsed = false;
            lastPartitionHot = lastPartitionCold = 0;
#endif
            if (batch == null)
            {
                return false;
            }
            foreach (ObserverHandle h in batch.Removals)
            {
                observers.Remove(h);
            }
            foreach (var pair in batch.Cells)
            {
                observers[pair.Key] = pair.Value;
            }
            next.Clear();
            foreach (SubscriptionCellSet cells in observers.Values)
            {
                next.UnionWith(cells.VisibleCells);
                next.UnionWith(cells.PreloadOnlyCells);
            }
            if (PointFirst)
            {
                if (!next.SetEquals(union))
                {
                    (union, next) = (next, union);
                }
                pointSweep = PreparePointBands(batch, accepted);
                return pointSweep;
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
        internal bool Start(PublicBatchOperation op, bool? classifiedHot = null)
        {
            int slot = op.Entity.Slot;
            if (slot >= entries.Length)
            {
                int size = Math.Max(checked(slot + 1), checked(entries.Length * 2));
                Array.Resize(ref entries, size);
                if (!PointFirst || ColdGridRegistration)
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
                points[slot] = op.Position;
                if (pointSweep && !classifiedHot.HasValue)
                {
                    entry.PointChanged = true;
                    entry.Cold = true;
                    return true;
                }
                entry.Cold = classifiedHot.HasValue ? !classifiedHot.Value : !PointTouches(slot, op.Position, false);
                if (entry.Cold)
                {
                    CachePointCell(slot, op.Position);
                }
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
                entries[h.Slot] = default;
                if (!PointFirst || ColdGridRegistration)
                {
                    codes[h.Slot] = default;
                }
                footprints?.Remove(h.Slot);
                wideCodes?.Remove(h.Slot);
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

        /// <summary>并集实际变更时才扫描，坐标写入完成后也包括没有发包的静止成员。</summary>
        internal bool Reconcile()
        {
            if (PointFirst)
            {
                for (int slot = 0; slot < extent; slot++)
                {
                    ref Entry current = ref entries[slot];
                    if (current.Generation != 0 && !current.Classified && !ReconcilePoint(slot))
                    {
                        return false;
                    }
                    current.Classified = false;
                }
                pointSweep = false;
                return true;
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

        /// <summary>恢复上一个已提交真实姿态及登记。当前落点由原热路径另行处理一次。</summary>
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
