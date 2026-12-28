using System;
using UnityEngine;

namespace AOITest
{
    public sealed partial class IncrementalLooseGridCandidate
    {
        // P stores the two world-space faces directly: converting the union to centre/size
        // and back can round an extreme face inwards. This is not the old target Fat.
        private struct GreenPlan
        {
            internal bool Valid, Covered, PendingFormalGrowth;
            internal Vector3 Min, Max, Velocity;
            internal Bounds Source;
            internal PredictionInvalidation LastFlags;
            internal long Seed, Due, Generation, Session, Revision, ProofP, ProofA, LastAuthority, LastTick, SameTickCeiling;
        }

        public struct DualBoundsSnapshot
        {
            public bool Active, IsCoveredByFormal;
            public Bounds Body, FormalFat, SourceBody;
            public Vector3 PredictionMin, PredictionMax, Velocity;
            public long SeedTick, DueTick, PlanVersion, FatRevision, Generation, Session;
        }

        private long dualClock;
        public long TotalDualPlanBuilds { get; private set; }
        public long TotalDualPlanRenewals { get; private set; }
        public long TotalDualPlanExpiries { get; private set; }
        public long TotalDualPlanHits { get; private set; }
        public long TotalDualPlanMisses { get; private set; }
        public long TotalDualAreaChecks { get; private set; }
        public long TotalDualProofSkips { get; private set; }
        public long TotalDualActualFormalChecks { get; private set; }
        public long TotalDualCoverageProofs { get; private set; }
        public long TotalDualR9ActualProofReuses { get; private set; }
        private bool FixedFormal => PredictionMode == PredictionStrategy.FixedFormalR9 || GreenEnabled;
        private bool GrowthEnabled => PredictionMode == PredictionStrategy.DirectionalDualBoundsGrowInPlace || Time200;
        private bool GreenEnabled => PredictionMode == PredictionStrategy.DirectionalDualBounds || GrowthEnabled;
        public long TotalFormalGrowAttempts { get; private set; }
        public long TotalFormalGrowApplied { get; private set; }
        public long TotalFormalGrowRejected { get; private set; }
        public long TotalFormalGrowLargeSkips { get; private set; }
        private bool R9Prefix => PredictionMode == PredictionStrategy.SafeWindow || FixedFormal;

        // Optional real world clock tick (50 ms); one O(1) update, no entity scan or invented Body.
        public void AdvanceDualClock(long serverTick)
        {
            if (serverTick < dualClock) throw new ArgumentOutOfRangeException(nameof(serverTick));
            dualClock = serverTick;
        }

        public bool TryReadDualBounds(int slot, long generation, out DualBoundsSnapshot value)
        {
            value = default;
            if (!entries.TryGetValue(slot, out var e) || !e.Alive || e.Generation != generation) return false;
            ref var p = ref e.Green;
            bool active = GreenEnabled && p.Valid && p.Generation == generation && p.Session == observerSession && dualClock < p.Due;
            value = new DualBoundsSnapshot {
                Active = active, IsCoveredByFormal = active && p.Covered && p.ProofP == p.Revision && p.ProofA == e.FatRevision,
                Body = e.Body, FormalFat = e.Fat, SourceBody = p.Source, PredictionMin = p.Min, PredictionMax = p.Max,
                SeedTick = p.Seed, DueTick = p.Due, PlanVersion = p.Revision, FatRevision = e.FatRevision,
                Velocity = p.Velocity, Generation = p.Generation, Session = p.Session
            };
            return true;
        }

        private static bool ContainsFaces(Vector3 lo, Vector3 hi, Vector3 a, Vector3 b) =>
            lo.x <= a.x && lo.y <= a.y && lo.z <= a.z && hi.x >= b.x && hi.y >= b.y && hi.z >= b.z;

        private void RefreshDualProof(Entry e)
        {
            ref var p = ref e.Green;
            if (!p.Valid || !e.Alive || e.Layer < 0) return;
            if (p.ProofP == p.Revision && p.ProofA == e.FatRevision) return;
            TotalDualCoverageProofs++;
            p.Covered = ContainsFaces(e.Fat.min, e.Fat.max, p.Min, p.Max);
            p.ProofP = p.Revision;
            p.ProofA = e.FatRevision;
            // One opportunity per live (P version, formal revision) pair, never per sample.
            p.PendingFormalGrowth = GrowthEnabled && !p.Covered;
        }

        private static Vector3 FaceMin(Vector3 a, Vector3 b) => new Vector3(Math.Min(a.x,b.x),Math.Min(a.y,b.y),Math.Min(a.z,b.z));
        private static Vector3 FaceMax(Vector3 a, Vector3 b) => new Vector3(Math.Max(a.x,b.x),Math.Max(a.y,b.y),Math.Max(a.z,b.z));

        private void BuildDualPlan(Entry e, long due)
        {
            ref var p = ref e.Green;
            var motion = e.Motion;
            Vector3 v = motion.Velocity;
            if (due <= dualClock || !motion.Trusted || !Finite(v.x) || !Finite(v.y) || !Finite(v.z) ||
                (double)v.x*v.x + (double)v.y*v.y + (double)v.z*v.z > MaxTrustedSpeed*MaxTrustedSpeed) return;
            Bounds start = e.Body, target = start;
            target.center = start.center + v * .2f;
            if (!ValidBounds(start) || !ValidBounds(target)) return;
            // Both operands are the exact, validated faces produced by the same float
            // operations used for actual Bounds. min/max selects an operand, without rounding.
            p.Min = FaceMin(start.min, target.min);
            p.Max = FaceMax(start.max, target.max);
            p.Source = start;
            p.Velocity = v;
            p.Generation = e.Generation;
            p.Session = observerSession;
            p.Seed = motion.Tick;
            p.Due = due;
            if (p.Revision > 0) TotalDualPlanRenewals++;
            p.Revision = checked(p.Revision + 1);
            p.Valid = true;
            p.Covered = false;
            TotalDualPlanBuilds++;
        }

        // Called once per accepted actual publication, immediately before the registered
        // coverage decision. Returning false means "check A", never "move buckets".
        private bool EvaluateDualPlan(Entry e, bool fromAuthority) =>
            EvaluateDualPlan(e, fromAuthority, out _);

        private bool EvaluateDualPlan(Entry e, bool fromAuthority, out bool uncoveredValidHit)
        {
            uncoveredValidHit = false;
            ref var p = ref e.Green;
            var m = e.Motion;
            if (p.Generation != e.Generation || p.Session != observerSession)
            {
                p = default;
            }
            if (!fromAuthority || !m.HasAuthority)
            {
                p.Valid = false;
                return false;
            }
            if (m.Tick > dualClock) dualClock = m.Tick;
            if (p.Valid && dualClock >= p.Due)
            {
                p.Valid = false;
                TotalDualPlanExpiries++;
            }
            const PredictionInvalidation discontinuity = PredictionInvalidation.Teleport | PredictionInvalidation.SizeChanged |
                PredictionInvalidation.Unknown | PredictionInvalidation.OutOfOrder | PredictionInvalidation.AuthorityCorrection |
                PredictionInvalidation.SkillDisplacement | PredictionInvalidation.ServerForcedMove;
            bool sameTickCorrection = p.Revision > 0 && p.LastTick == m.Tick && p.LastAuthority != m.AuthorityVersion;
            var newFlags = p.LastAuthority == m.AuthorityVersion && p.LastTick == m.Tick
                ? m.Reasons & ~p.LastFlags : m.Reasons;
            bool newInvalidatingEvent = (newFlags & discontinuity) != 0;
            if (p.LastTick != m.Tick || p.LastAuthority == 0) p.SameTickCeiling = long.MaxValue;
            if (sameTickCorrection && p.Due > m.Tick) p.SameTickCeiling = Math.Min(p.SameTickCeiling, p.Due);
            p.LastAuthority = m.AuthorityVersion;
            p.LastTick = m.Tick;
            p.LastFlags = m.Reasons;
            // Invalid motion evidence is not a reason to discard a legitimate actual body.
            // It is a reason to stop the old forecast, even within the SAME authority.
            Vector3 v = m.Velocity;
            bool usable = m.Trusted && (m.Reasons & (PredictionInvalidation.Unknown | PredictionInvalidation.OutOfOrder)) == 0 &&
                Finite(v.x) && Finite(v.y) && Finite(v.z) &&
                (SameVector(v,p.Velocity) || (double)v.x*v.x+(double)v.y*v.y+(double)v.z*v.z <= MaxTrustedSpeed*MaxTrustedSpeed);
            if (p.Valid)
            {
                TotalDualAreaChecks++;
                bool hit = ContainsFaces(p.Min, p.Max, e.Body.min, e.Body.max);
                if (hit) TotalDualPlanHits++; else TotalDualPlanMisses++;
                if (hit && usable && !newInvalidatingEvent && !sameTickCorrection && SameVector(e.Body.extents, p.Source.extents))
                {
                    RefreshDualProof(e);
                    bool currentProof = p.ProofP == p.Revision && p.ProofA == e.FatRevision;
                    uncoveredValidHit = currentProof && !p.Covered;
                    return currentProof && p.Covered;
                }
                p.Valid = false;
            }
            if (!usable || m.Tick < 0 || m.Tick > long.MaxValue - 4) return false;
            long due = m.Tick + 4;
            due = Math.Min(p.SameTickCeiling, due);
            BuildDualPlan(e, due);
            RefreshDualProof(e);
            // Miss/expiry/new proof: check the actual Body against A this publication.
            // Proof skips count only subsequent actual P hits with the same formal revision.
            return false;
        }

        private bool InsideFormal(Entry e, bool proved)
        {
            if (proved) { TotalDualProofSkips++; return true; }
            if (FixedFormal) TotalDualActualFormalChecks++;
            return Contains(e.Fat, e.Body);
        }

        // Assemble an outward-representable union using the same float Bounds geometry the
        // production grid actually stores. Preserve unchanged axes exactly (no gradual inflation).
        private static bool GrowAxis(float lo, float hi, float oldLo, float oldHi,
            float oldCenter, float oldSize, out float center, out float size)
        {
            center = oldCenter;
            size = oldSize;
            if (lo == oldLo && hi == oldHi) return true;
            center = (float)(((double)lo + hi) * .5);
            size = (float)(2.0 * Math.Max((double)center - lo, (double)hi - center));
            if (!Finite(size) || size < 0f) return false;
            float half = size * .5f;
            if (center - half > lo || center + half < hi)
            {
                size = BitConverter.Int32BitsToSingle(BitConverter.SingleToInt32Bits(size) + 1);
                if (!Finite(size)) return false;
            }
            return true;
        }

        private bool TryBuildRegisteredUnion(Entry e, out Bounds u)
        {
            u = default;
            ref var p = ref e.Green;
            var a = e.Fat;
            var oldLo = a.min; var oldHi = a.max;
            var lo = FaceMin(oldLo, p.Min); var hi = FaceMax(oldHi, p.Max);
            var c = a.center; var s = a.size;
            if (!GrowAxis(lo.x,hi.x,oldLo.x,oldHi.x,c.x,s.x,out c.x,out s.x) ||
                !GrowAxis(lo.y,hi.y,oldLo.y,oldHi.y,c.y,s.y,out c.y,out s.y) ||
                !GrowAxis(lo.z,hi.z,oldLo.z,oldHi.z,c.z,s.z,out c.z,out s.z)) return false;
            u = new Bounds(c,s);
            if (!ValidBounds(u) || !ContainsFaces(u.min,u.max,lo,hi)) return false;
            // Use the materialized U, not just P's endpoint or the centre's nominal bucket.
            var range = Range(u,e.Layer == FineLayer ? fineCell : coarseCell);
            if (!range.Fits(e.Members.Count)) return false;
            for (long z = range.MinZ; z <= range.MaxZ; z++)
                for (long x = range.MinX; x <= range.MaxX; x++)
                    if (!e.Members.ContainsKey(new CellKey(e.Layer,(int)x,(int)z))) return false;
            return true;
        }

        // Call only after this sample's actual-A and normal spatial decisions. P cannot
        // hide an actual exit nor modify registered bucket members, layers, or observers.
        private bool GrowAfterActual(Entry e)
        {
            ref var p = ref e.Green;
            if (!p.PendingFormalGrowth || !p.Valid || !e.Alive || p.Generation != e.Generation ||
                p.Session != observerSession || dualClock >= p.Due || p.ProofP != p.Revision ||
                p.ProofA != e.FatRevision) return false;
            p.PendingFormalGrowth = false;
            TotalFormalGrowAttempts++;
            if (e.Layer != FineLayer && e.Layer != CoarseLayer)
            {
                if (e.Layer == LargeLayer) TotalFormalGrowLargeSkips++;
                TotalFormalGrowRejected++;
                return false;
            }
            if (e.FatRevision == long.MaxValue || !TryBuildRegisteredUnion(e,out var finalFat))
            {
                TotalFormalGrowRejected++;
                return false;
            }
            long next = checked(e.FatRevision + 1);
            e.Fat = finalFat;
            e.FatRevision = next;
            // Do not relabel an old geometric proof. Only a genuine planner may re-certify.
            e.Segment.SingleR9Sample = e.Segment.Certified = e.Segment.EndpointProven = false;
            e.HasDeferredCandidate = false;
            RefreshDualProof(e);
            TotalFormalGrowApplied++;
            return true;
        }

        private void ResetDual()
        {
            dualClock = 0;
            TotalFormalGrowAttempts = TotalFormalGrowApplied = TotalFormalGrowRejected = TotalFormalGrowLargeSkips = 0;
            TotalDualPlanBuilds = TotalDualPlanRenewals = TotalDualPlanExpiries = 0;
            TotalDualPlanHits = TotalDualPlanMisses = TotalDualAreaChecks = TotalDualProofSkips = 0;
            TotalDualR9ActualProofReuses = TotalDualActualFormalChecks = TotalDualCoverageProofs = 0;
        }
    }
}
