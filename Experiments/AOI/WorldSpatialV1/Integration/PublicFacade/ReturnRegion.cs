using System;
using System.Collections.Generic;
using WorldSpatial.V1.Contracts;
using WorldSpatial.V1.Ports;
using WorldSpatial.V1.Publication;

namespace WorldSpatial.V1.Integration.Deadline;

/// <summary>单原区点流实验。格仍由已登记的后端持有，只有活动投影对观察者可见。</summary>
public sealed partial class DeadlineAoiHost
{
#if AOI_INTEREST_R2
    internal int RegionRequest;
    internal bool HasRegion => interest != null && interest.Locked;
    private EntityHandle[] regionScratch = Array.Empty<EntityHandle>();

    /// <summary>先筛当前版本的有效成员，再检查外部容量。冷记录只允许内部维护读取。</summary>
    private ReadCount ReadActiveCell(CellKey key, Span<EntityHandle> output)
    {
        if (interest == null || interest.HiddenCount == 0)
        {
            return publication.ReadCell(key, output);
        }
        ReadCount read = publication.ReadCell(key, regionScratch);
        if (read.Status == ReadStatus.InsufficientCapacity)
        {
            regionScratch = new EntityHandle[read.Required];
            read = publication.ReadCell(key, regionScratch);
        }
        if (read.Status != ReadStatus.Complete)
        {
            return read;
        }
        int n = 0;
        for (int i = 0; i < read.Written; i++)
        {
            EntityHandle h = regionScratch[i];
            if (!interest.Held(h))
            {
                regionScratch[n++] = h;
            }
        }
        if (output.Length < n)
        {
            return new ReadCount(ReadStatus.InsufficientCapacity, n, 0, read.Version);
        }
        regionScratch.AsSpan(0, n).CopyTo(output);
        return new ReadCount(ReadStatus.Complete, n, n, read.Version);
    }

    /// <summary>不新增观察者。仅保留原范围离开活动带的实际完整登记。</summary>
    private sealed partial class InterestPartition
    {
        private PointBand[] origin;
        private readonly HashSet<EntityHandle> held = new();
        private readonly Dictionary<(CellKey Cell, EntityHandle Entity), int> qualification = new();
        internal bool Locked => origin != null;
        internal int HiddenCount => held.Count;
        internal bool Held(EntityHandle h) => held.Contains(h);
        internal bool HasQualification => qualification.Count != 0;

        internal void BeginRegion()
        {
            qualification.Clear();
            if (host.RegionRequest == 1)
            {
                // 原区只锁定相机视野，独立的玩家九宫格随玩家移动。
                ReadOnlySpan<PointBand> current = bands.AsSpan();
                origin = new PointBand[current.Length - (playerCell.HasValue ? 1 : 0)];
                int index = 0;
                foreach (ref readonly PointBand band in current)
                {
                    if (!band.Player)
                    {
                        origin[index++] = band;
                    }
                }
            }
        }

        private bool AtOrigin(int slot)
        {
            return origin != null && WithinBands(slot, in points[slot], origin);
        }

        private void Adjust(EntityHandle h, int amount)
        {
            foreach (CellKey cell in host.backend.ReadRegisteredCells(h))
            {
                var key = (cell, h);
                qualification.TryGetValue(key, out int before);
                qualification[key] = before + amount;
            }
        }

        internal bool Unhide(EntityHandle h)
        {
            if (!held.Remove(h))
            {
                return false;
            }
            Adjust(h, 1);
            return true;
        }

        private bool Hide(EntityHandle h, ref Entry entry)
        {
            if (!held.Add(h))
            {
                return false;
            }
            Adjust(h, -1);
            host.precision.InvalidateEntity(h);
            host.precision.Geometry.Invalidate(h);
            entry.Cold = true;
            entry.Unapplied = 0;
            return true;
        }

        /// <summary>有新实点才结算已接受的写入。仅资格改变不重建区域、路由或成员。</summary>
        private bool MoveHeld(EntityHandle h, ref Entry entry, bool hot)
        {
            Unhide(h);
            entry.Cold = false;
            if (!hot && !AtOrigin(h.Slot))
            {
                long writes = entry.Unapplied;
                if (!Park(h, ref entry))
                {
                    return false;
                }
                entry.Unapplied = writes;
                return true;
            }
            if (entry.Unapplied != 0 && host.SetPositionCore(h, points[h.Slot], checked((int)entry.Unapplied)) != WriteStatus.Queued)
            {
                return false;
            }
            entry.Unapplied = 0;
            return hot || Hide(h, ref entry);
        }

        internal bool FinishRegion()
        {
            if (host.RegionRequest == 2)
            {
                origin = null;
                foreach (EntityHandle h in held)
                {
                    if (!Contains(h))
                    {
                        return false;
                    }
                    Adjust(h, 1);
                    if (!Park(h, ref entries[h.Slot]))
                    {
                        return false;
                    }
                }
                held.Clear();
            }
            host.RegionRequest = 0;
            return true;
        }

        /// <summary>活动净差等于物理净差减去隐藏关系的净差。同键只产生一次终态。</summary>
        internal CellDelta[] ActiveChanges(CellDelta[] physical)
        {
            if (qualification.Count == 0)
            {
                return physical;
            }
            foreach (CellDelta d in physical)
            {
                var key = (d.Cell, d.Entity);
                qualification.TryGetValue(key, out int previous);
                qualification[key] = previous + (d.Added ? 1 : -1);
            }
            var changes = new List<CellDelta>(qualification.Count);
            foreach (var kv in qualification)
            {
                if (kv.Value < -1 || kv.Value > 1)
                {
                    throw new InvalidOperationException("Invalid active member count.");
                }
                if (kv.Value != 0)
                {
                    changes.Add(new CellDelta(kv.Key.Entity, kv.Key.Cell, kv.Value > 0));
                }
            }
            qualification.Clear();
            return changes.ToArray();
        }
    }
#else
    private bool IsCold(EntityHandle entity) => false;
    private ReadCount ReadActiveCell(CellKey key, Span<EntityHandle> output) => publication.ReadCell(key, output);
#endif
}
