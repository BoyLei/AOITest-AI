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

    internal bool EnableInterest(double width)
    {
        if (interest != null || !(width > 0 && width <= 4) || settings.CellWidth != 8 || settings.SafetyMargin != .25)
        {
            return false;
        }
        interest = new InterestPartition(this, width);
        return true;
    }

    internal bool IsMeasured(EntityHandle h) => interest != null && interest.Contains(h);
    internal bool IsCold(EntityHandle h) => interest != null && interest.IsCold(h);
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
        if (interest.ReadCold(entity, ref point, ref version, out CellKey stored))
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
        private struct Entry
        {
            internal long Generation;
            internal long Unapplied;
            internal bool Cold;
            internal bool Pinned;
            internal bool Pending;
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

        internal InterestPartition(DeadlineAoiHost host, double width)
        {
            this.host = host;
            this.width = width;
            int size = Math.Min(32768, host.options.Capacity);
            entries = new Entry[size];
            codes = new int[size];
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
            if (!entry.Cold || entry.Pending || entry.Generation != h.Generation || !MeasuredGrid.Supports(in point))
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
        [MethodImpl(MethodImplOptions.AggressiveOptimization)]
        internal bool ApplyPending(int start, int length)
        {
            ReadOnlySpan<ColdPosition> batch = staged.AsSpan(start, length);
            foreach (ref readonly ColdPosition sample in batch)
            {
                int slot = sample.Slot;
                ref Entry entry = ref entries[slot];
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

        internal bool ReadCold(EntityHandle h, ref Position p, ref long version, out CellKey center)
        {
            center = default;
            if (!IsCold(h))
            {
                return false;
            }
            int slot = h.Slot;
            p = points[slot];
            version += entries[slot].Unapplied;
            center = new CellKey(host.settings.Layer, MeasuredGrid.X(codes[slot]), MeasuredGrid.Z(codes[slot]));
            return true;
        }

        /// <summary>只读原系统已经准备成功的观察格，无需重调外部分类。相同联合范围不重扫。</summary>
        internal bool Prepare(PreparedObserverBatch batch)
        {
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
        internal bool Start(PublicBatchOperation op)
        {
            int slot = op.Entity.Slot;
            if (slot >= entries.Length)
            {
                int size = Math.Max(checked(slot + 1), checked(entries.Length * 2));
                Array.Resize(ref entries, size);
                Array.Resize(ref codes, size);
                Array.Resize(ref points, size);
            }
            if (entries[slot].Generation != 0)
            {
                throw new InvalidOperationException("Measured generation still live");
            }
            extent = Math.Max(extent, slot + 1);
            ref Entry entry = ref entries[slot];
            entry.Generation = op.Entity.Generation;
            if (host.Authority?.Active(op.Entity) is AuthorityEntry created)
            {
                created.SourceTick = host.NowTick;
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
                codes[h.Slot] = default;
                points[h.Slot] = default;
            }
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
            CellKey[] old = MeasuredGrid.Expand(codes[slot], host.settings.Layer);
            if (!host.backend.RestoreMeasuredCells(h, ToRealPose(h, current), current.Shape, host.dueBook.NowTick, old)
                || !host.SyncRouterFromA08(h, allowReuse: false)
                || !host.PublishMembershipChanges(DiffCells(h, ReadOnlySpan<CellKey>.Empty, old)))
            {
                return false;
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
                || !host.PublishMembershipChanges(DiffCells(h, before, ReadOnlySpan<CellKey>.Empty)))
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
