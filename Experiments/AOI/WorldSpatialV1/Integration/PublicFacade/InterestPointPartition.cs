#if AOI_INTEREST_R2 && !C2_ATOMIC_TEST
using System;
using System.Collections.Generic;
using WorldSpatial.V1.Contracts;

namespace WorldSpatial.V1.Integration.Deadline;

public sealed partial class DeadlineAoiHost
{
    private sealed partial class InterestPartition
    {
        // One manager-owned final input array, partitioned only after the admitted tokens are sealed.
        private struct PartitionPoint
        {
            internal EntityHandle Entity;
            internal Position Point;
            internal bool Effective;
        }
        private PartitionPoint[] framePoints = Array.Empty<PartitionPoint>();
        private int framePointCount;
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
            int required = checked(positions.Count + (includeCompact ? count : 0));
            if (framePoints.Length < required)
                Array.Resize(ref framePoints, Math.Max(required, Math.Max(16, framePoints.Length * 2)));
            framePointCount = 0;
            // Populate the single manager-owned final array and validate every identity before mutation.
            // Never reorder the producer's original indexed command/position storage.
            if (includeCompact)
            {
                foreach (ref readonly ColdPosition item in staged.AsSpan(0, count))
                {
                    if (!AppendFinalPoint(Handle(item.Slot), item.Point)) return false;
                    accepted++;
                }
            }
            foreach (PublicPositionWrite item in positions)
            {
                if (!AppendFinalPoint(item.Entity, item.Position)) return false;
                accepted += item.PositionWriteCount;
            }
            int i = 0, end = framePointCount;
            // Right-open boundary: every iteration removes exactly one unclassified row.
            // Hot stays at the front. Cold is moved to the tail; inspect the swapped-in row next.
            while (i < end)
            {
                PartitionPoint item = framePoints[i];
                int slot = item.Entity.Slot;
                item.Effective = points[slot] != item.Point;
                bool hot = item.Effective ? PointTouches(slot, in item.Point, false) : !entries[slot].Cold;
                if (hot)
                {
                    framePoints[i++] = item;
                }
                else
                {
                    --end;
                    if (i != end) framePoints[i] = framePoints[end];
                    framePoints[end] = item;
                }
            }
            lastPartitionHot = end;
            lastPartitionCold = framePointCount - end;
            lastPartitionUsed = true;
            // Cold cleanup/state-only range [end,count); hot full-AOI range [0,end).
            for (int cold = end; cold < framePointCount; cold++)
                if (!ApplyColdFinal(in framePoints[cold], ref changed)) return true;
            for (int hot = 0; hot < end; hot++)
                if (!ApplyHotFinal(in framePoints[hot], ref changed)) return true;
            if (includeCompact) FinishPending();
            success = true;
            return true;
        }

        private bool AppendFinalPoint(EntityHandle entity, Position point)
        {
            if (!Contains(entity)) return false;
            int slot = entity.Slot;
            ref Entry entry = ref entries[slot];
            if (entry.Pinned || partitionMarks[slot] == partitionStamp) return false;
            partitionMarks[slot] = partitionStamp;
            framePoints[framePointCount++] = new PartitionPoint { Entity = entity, Point = point };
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
