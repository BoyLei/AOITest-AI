using System;
using UnityEngine;

namespace AOITest
{
    public sealed partial class IncrementalLooseGridCandidate
    {
        public long TotalPlanStarts { get; private set; }
        public long TotalPlanRenewals { get; private set; }
        public long TotalPlanInvalidations { get; private set; }
        public long TotalSpatialReindexes { get; private set; }
        public long TotalDeferredCandidateCommits { get; private set; }

        private bool TryReuseDeferredCandidate(Entry entry, Pending change, out Bounds candidate)
        {
            candidate = default;
            if (!entry.HasDeferredCandidate || entry.PredictionPlanSession != observerSession ||
                entry.CandidateFatRevision != entry.FatRevision || !change.BodyFromAuthority ||
                !change.Motion.HasAuthority || change.Motion.Tick < entry.PredictionSeedTick ||
                change.Motion.Tick > entry.CandidateDueTick ||
                (change.Motion.Reasons & (UnsafeReasons | PredictionInvalidation.SizeChanged)) != 0 ||
                entry.InvalidationGeneration == entry.Generation && entry.UnconsumedInvalidations != PredictionInvalidation.None ||
                !Contains(entry.DeferredCandidate, entry.Body))
            {
                return false;
            }

            Vector3 actual = entry.Body.center, predicted = entry.CandidateCenter;
            if (Math.Floor(actual.x / (double)fineCell) != Math.Floor(predicted.x / (double)fineCell) ||
                Math.Floor(actual.z / (double)fineCell) != Math.Floor(predicted.z / (double)fineCell))
            {
                return false;
            }

            candidate = entry.DeferredCandidate;
            return true;
        }

        private void InvalidateFixedPlan(Entry entry, bool expired = false)
        {
            if (entry.PredictedFat && !expired)
            {
                TotalPlanInvalidations++;
            }

            if (!expired)
            {
                entry.HasDeferredCandidate = false;
            }
            entry.PredictedFat = false;
            entry.PredictionDueTick = long.MaxValue;
            entry.Segment.Certified = false;
            entry.Segment.EndpointProven = false;
        }

        // 观察事务换session不扫描全实体；旧计划首次触及即按真实世界时钟失效。
        private void EnsureFixedPlanSession(Entry entry)
        {
            if (entry.PredictionPlanSession == observerSession)
            {
                return;
            }

            InvalidateFixedPlan(entry);
            entry.PredictionPlanSession = observerSession;
            entry.PredictionSeedTick = long.MinValue;
            entry.LastPlanAttemptTick = -1;
            entry.LastPlanAttemptAuthority = 0;
        }

        private void ResetFixedPlanIdentity(Entry entry)
        {
            InvalidateFixedPlan(entry);
            entry.PredictionSeedTick = long.MinValue;
            entry.PlanEverEstablished = false;
            entry.PredictionPlanSession = observerSession;
            entry.LastPlanAttemptTick = -1;
            entry.LastPlanAttemptAuthority = 0;
        }

        /// <summary>只在已接受的真实Body需要建立、续期或失效之后尝试完整计划。</summary>
        private bool TryPrepareFixedPlan(Entry entry, Pending change, bool registered, bool bodyInside, bool forceGeometry,
            out Bounds proposedFat, out bool existingCovers, out bool segmentProven)
        {
            proposedFat = default;
            existingCovers = segmentProven = false;
            EnsureFixedPlanSession(entry);

            if (!bodyInside || forceGeometry || !change.BodyFromAuthority)
            {
                InvalidateFixedPlan(entry);
            }

            PredictionMotion motion = entry.Motion;
            int ticks = PredictionWindowMs / 50;
            if (PredictionMode == PredictionStrategy.Disabled || ticks <= 0 || !motion.HasAuthority || !change.BodyFromAuthority)
            {
                InvalidateFixedPlan(entry);
                return false;
            }

            if (entry.PredictedFat && motion.Tick >= entry.PredictionDueTick)
            {
                InvalidateFixedPlan(entry, true);
            }
            else if (entry.PredictedFat && motion.Tick < entry.PredictionSeedTick)
            {
                InvalidateFixedPlan(entry);
            }

            if (entry.PredictedFat)
            {
                return false;
            }

            // 已接收更晚的硬失效或权威段，但当前Flush仍是较早真实样本：可发布旧实际Body，不能用它建立新计划。
            if (entry.InvalidationGeneration == entry.Generation && entry.UnconsumedInvalidations != PredictionInvalidation.None &&
                change.InvalidationVersion != entry.InvalidationVersion ||
                entry.Segment.Generation == entry.Generation && entry.Segment.Session == observerSession &&
                entry.Segment.Authority > motion.AuthorityVersion)
            {
                return false;
            }

            if (motion.Tick < 0 || motion.Tick > long.MaxValue - ticks ||
                entry.LastPlanAttemptTick == motion.Tick && entry.LastPlanAttemptAuthority == motion.AuthorityVersion && registered && bodyInside)
            {
                return false;
            }

            // 到期后无论能不能建立新候选，旧候选都不得继续使用。
            entry.HasDeferredCandidate = false;
            entry.LastPlanAttemptTick = motion.Tick;
            entry.LastPlanAttemptAuthority = motion.AuthorityVersion;
            if (!TryBuildFixedPredictionFat(entry, out proposedFat, out existingCovers, out segmentProven, forceGeometry))
            {
                return false;
            }

            entry.PredictionSeedTick = motion.Tick;
            entry.PredictionDueTick = motion.Tick + ticks;
            entry.PredictedFat = true;
            if (entry.PlanEverEstablished)
            {
                TotalPlanRenewals++;
            }
            else
            {
                TotalPlanStarts++;
                entry.PlanEverEstablished = true;
            }

            return true;
        }

        private void ResetFixedPlanCounters()
        {
            TotalPlanStarts = TotalPlanRenewals = TotalPlanInvalidations = TotalSpatialReindexes = TotalDeferredCandidateCommits = 0;
            TotalFullPredictionCalculations = TotalCheapEndpointChecks = TotalPreviousEndpointReuses = 0;
        }
    }
}
