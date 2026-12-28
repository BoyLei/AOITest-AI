using UnityEngine;

namespace AOITest
{
    public sealed partial class IncrementalLooseGridCandidate
    {
        internal bool Narrow;
        public long TotalSampleBoxes { get; private set; }
        public long TotalCenterWrites { get; private set; }
        public long TotalKeys { get; private set; }
        public long TotalFull { get; private set; }
        public long TotalOut { get; private set; }
        public long TotalRectCalls { get; private set; }
        // TotalKeys counts actual individual key reads in this classifier. The O(1) proof visits none.
        public long TotalObserverNominalCoveredMembers { get; private set; }
        public long TotalObserverRectangleProofPasses { get; private set; }
        // Historical API alias only. For decisions resolved, read ClassifiedTests, not this value.
        public long TotalObserverCacheHits => TotalObserverRectangleProofPasses;

        // Called only from AoiGridObserver.TestBody while Advance holds the validated frame.
        internal bool TryClassify(AoiMembershipFrame frame, ObserverEntityKey key, Bounds view, out bool visible)
        {
            visible = false;
            TotalRectCalls++;
            if (!entries.TryGetValue(key.Slot, out var e) || !e.Alive || e.Generation != key.Generation ||
                e.SpatialQueued || e.BodyPending || (e.Layer != FineLayer && e.Layer != CoarseLayer) ||
                e.Members.Count == 0) return false;
            float width = e.Layer == FineLayer ? fineCell : coarseCell;
            var r = Range(e.Fat, width);
            if (!r.Fits(e.Members.Count) || ((long)r.MaxX - r.MinX + 1) * ((long)r.MaxZ - r.MinZ + 1) != e.Members.Count)
                return false;
            // Reindex 总是重建完整矩形，后续 Fat 只单调增大；面积相等即可确认成员集合等于 r。
            TotalObserverRectangleProofPasses++;
            var lo = view.min;
            var hi = view.max;
            double left = (double)r.MinX * width, right = ((double)r.MaxX + 1) * width;
            double near = (double)r.MinZ * width, far = ((double)r.MaxZ + 1) * width;
            TotalObserverNominalCoveredMembers += e.Members.Count;
            bool allIn = left >= lo.x && right <= hi.x && near >= lo.z && far <= hi.z;
            bool allOut = right < lo.x || left > hi.x || far < lo.z || near > hi.z;
            if (!allIn && !allOut) return false;
            if (allOut) { TotalOut++; return true; }
            TotalFull++;
            float y = e.Body.center.y, half = e.Body.extents.y;
            visible = y + half >= lo.y && y - half <= hi.y;
            return true;
        }
    }
}
