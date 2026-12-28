#if AOI_INTEREST_R2 && !C2_ATOMIC_TEST
using System;
using System.Collections.Generic;
using WorldSpatial.V1.Contracts;

namespace WorldSpatial.V1.Integration.Deadline;

public sealed partial class DeadlineAoiHost
{
    private sealed partial class InterestPartition
    {
        // One final sample per complete measured handle, in two reusable contiguous buffers.
        private struct PartitionPoint
        {
            internal EntityHandle Entity;
            internal Position Point;
            internal bool Effective;
        }
        private readonly List<PartitionPoint> hotPoints = new();
        private readonly List<PartitionPoint> coldPoints = new();
        private int[] partitionMarks = Array.Empty<int>();
        private int partitionStamp;
        private int lastPartitionHot, lastPartitionCold;
        private bool lastPartitionUsed;
        internal bool LastPartitionUsed => lastPartitionUsed;
        internal int LastPartitionHot => lastPartitionHot;
        internal int LastPartitionCold => lastPartitionCold;

        // Manager has already prepared and frozen actual observer union/bands before invoking this lane.
        // Any uncertain ordering, region return, observer switch, authority, pinned or generic entity falls
        // back before mutation. False is ineligible; true+failure is a closed-write failure, not replayable.
        internal bool TryApplyPartitionedPoints(List<PublicPositionWrite> positions, bool includeCompact,
            out bool success, out int accepted, out bool changed)
        {
            success = false; accepted = 0; changed = false;
            if (!PointFirst || !stableObserver || pointSweep || Locked || host.Authority != null) return false;
            if (positions.Count == 0 && (!includeCompact || count == 0)) return false;
            if (partitionMarks.Length < entries.Length)
                Array.Resize(ref partitionMarks, entries.Length);
            if (partitionStamp == int.MaxValue) { Array.Clear(partitionMarks, 0, partitionMarks.Length); partitionStamp = 0; }
            partitionStamp++;
            hotPoints.Clear(); coldPoints.Clear();
            // Build both lanes without touching coordinates, pending flags, membership or tickets.
            if (includeCompact)
            {
                foreach (ref readonly ColdPosition item in staged.AsSpan(0, count))
                {
                    if (!ClassifyFinalPoint(Handle(item.Slot), item.Point)) return false;
                    accepted++;
                }
            }
            foreach (PublicPositionWrite item in positions)
            {
                if (!ClassifyFinalPoint(item.Entity, item.Position)) return false;
                accepted += item.PositionWriteCount;
            }
            lastPartitionHot = hotPoints.Count;
            lastPartitionCold = coldPoints.Count;
            lastPartitionUsed = true;
            // Only actual hot->cold transitions clean an old registration. Ordinary cold rows never enter
            // safety, reservation, geometry or membership logic; keep authoritative point for future wake.
            foreach (PartitionPoint item in coldPoints)
                if (!ApplyColdFinal(in item, ref changed)) return true;
            // Only this continuous hot list executes full AOI movement or actual cold->hot wake.
            foreach (PartitionPoint item in hotPoints)
                if (!ApplyHotFinal(in item, ref changed)) return true;
            if (includeCompact) FinishPending();
            success = true;
            return true;
        }

        private bool ClassifyFinalPoint(EntityHandle entity, Position point)
        {
            if (!Contains(entity)) return false;
            int slot = entity.Slot;
            ref Entry entry = ref entries[slot];
            if (entry.Pinned || partitionMarks[slot] == partitionStamp) return false;
            partitionMarks[slot] = partitionStamp;
            bool effective = points[slot] != point;
            bool hot = effective ? PointTouches(slot, in point, false) : !entry.Cold;
            var item = new PartitionPoint { Entity = entity, Point = point, Effective = effective };
            if (hot) hotPoints.Add(item);
            else coldPoints.Add(item);
            return true;
        }

        private bool ApplyColdFinal(in PartitionPoint item, ref bool changed)
        {
            EntityHandle h = item.Entity;
            int slot = h.Slot;
            ref Entry entry = ref entries[slot];
            if (item.Effective)
            {
                points[slot] = item.Point;
                if (entry.Cold)
                {
                    entry.Unapplied = checked(entry.Unapplied + 1);
                    CachePointCell(slot, in item.Point);
                }
                else
                {
                    if (!DropPoint(h, ref entry, 1)) return false;
                    entry.Unapplied = Held(h) ? 0 : 1;
                }
                changed = true;
            }
            entry.Pending = false;
            return true;
        }

        private bool ApplyHotFinal(in PartitionPoint item, ref bool changed)
        {
            EntityHandle h = item.Entity;
            int slot = h.Slot;
            ref Entry entry = ref entries[slot];
            if (item.Effective)
            {
                if (entry.Cold)
                {
                    points[slot] = item.Point;
                    entry.Unapplied = checked(entry.Unapplied + 1);
                    if (!Wake(h, ref entry)) return false;
                }
                else
                {
                    if (host.SetPositionCore(h, item.Point, 1, stableObserver) != WriteStatus.Queued) return false;
                    points[slot] = item.Point;
                }
                changed = true;
            }
            entry.Pending = false;
            return true;
        }
    }
}
#endif
