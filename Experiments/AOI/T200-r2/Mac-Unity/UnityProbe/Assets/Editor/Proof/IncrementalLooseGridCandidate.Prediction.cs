using System;
using UnityEngine;

namespace AOITest
{
    [Flags]
    public enum PredictionInvalidation : ushort
    {
        None = 0,
        SkillDisplacement = 1 << 0,
        ServerForcedMove = 1 << 1,
        Teleport = 1 << 2,
        DirectionOrSpeedChanged = 1 << 3,
        SizeChanged = 1 << 4,
        AuthorityCorrection = 1 << 5,
        OutOfOrder = 1 << 6,
        Unknown = 1 << 7
    }

    public enum PredictionStrategy
    {
        Disabled,
        Swept,
        Early,
        Deferred,
        SafeWindow,
        FixedFormalR9,
        DirectionalDualBounds,
        DirectionalDualBoundsGrowInPlace,
        DirectionalDualBoundsCommittedTime200
    }

    /// <summary>仅普通权威移动使用预测登记；真实Body、网格、观察者及生命代次契约不变。</summary>
    public sealed partial class IncrementalLooseGridCandidate
    {
        private const double ServerTickSeconds = .05;
        private const float MaxTrustedSpeed = 100;
        private const double CorrectionTolerance = .15;
        private const PredictionInvalidation UnsafeReasons = PredictionInvalidation.SkillDisplacement | PredictionInvalidation.ServerForcedMove | PredictionInvalidation.Teleport | PredictionInvalidation.AuthorityCorrection | PredictionInvalidation.OutOfOrder | PredictionInvalidation.Unknown;

        private readonly struct PredictionMotion
        {
            public readonly bool HasAuthority, Trusted;
            public readonly long Tick, Version, SampleTick, AuthorityVersion;
            public readonly Vector3 Velocity;
            public readonly PredictionInvalidation Reasons;
            public PredictionMotion(long tick, long version, Vector3 velocity, PredictionInvalidation reasons, bool trusted, long sampleTick, long authorityVersion)
            {
                HasAuthority = true;
                Tick = tick;
                Version = version;
                SampleTick = sampleTick;
                AuthorityVersion = authorityVersion;
                Velocity = velocity;
                Reasons = reasons;
                Trusted = trusted;
            }
        }

        private float predictionSeconds;
        public PredictionStrategy PredictionMode { get; private set; }
        public int PredictionWindowMs { get; private set; }
        public int LastPredictionEvents { get; private set; }
        public int LastPredictionFallbacks { get; private set; }
        public int LastEarlyReindexes { get; private set; }
        public int LastSweptReindexes { get; private set; }
        /// <summary>真正执行一次完整速度乘预测时长的次数，普通安全坐标同步不增加。</summary>
        public long TotalFullPredictionCalculations { get; private set; }
        public PredictionInvalidation LastPredictionReasons { get; private set; }
        /// <summary>当前观察事务已成功完成的实际处理原因；Seal后保持到下一事务或重置。</summary>
        public PredictionInvalidation TransactionPredictionReasons { get; private set; }

        private void ConfigurePrediction(int windowMs, PredictionStrategy strategy)
        {
            if (windowMs < 0 || windowMs > 1000 || strategy < PredictionStrategy.Disabled || strategy > PredictionStrategy.DirectionalDualBoundsCommittedTime200 || strategy >= PredictionStrategy.DirectionalDualBounds && windowMs != 200)
            {
                throw new ArgumentOutOfRangeException(nameof(windowMs));
            }
            PredictionWindowMs = windowMs;
            predictionSeconds = windowMs / 1000f;
            PredictionMode = strategy;
        }

        /// <summary>
        /// 20Hz权威移动事件；调用方只传已知可信运动状态。版本同一生命内严格递增，tick不得倒退。
        /// 非法速度/原因保留最新真实Body但不预测；旧事件不改权威Body，取消旧预测计划。
        /// </summary>
        public bool QueueMotionUpsert(int slot, long generation, Bounds bounds, Vector3 velocity, long serverTick, long motionVersion, PredictionInvalidation reasons = PredictionInvalidation.None, long sampleTick = -1, long authorityVersion = 0)
        {
            return QueueMotionUpsertInternal(slot, generation, bounds, velocity, serverTick, motionVersion, reasons, sampleTick, authorityVersion, false);
        }

        private bool QueueMotionUpsertInternal(int slot, long generation, Bounds bounds, Vector3 velocity, long serverTick, long motionVersion, PredictionInvalidation reasons, long sampleTick, long authorityVersion, bool preserveSegment, bool boundsValidated = false)
        {
            sampleTick = sampleTick < 0 ? checked(serverTick * 3) : sampleTick;
            authorityVersion = authorityVersion == 0 ? motionVersion : authorityVersion;
            if ((!boundsValidated && !ValidBounds(bounds)) || serverTick < 0 || motionVersion <= 0 || authorityVersion <= 0 || sampleTick < 0 || slot < 0 || generation <= 0)
            {
                throw new ArgumentException("Invalid authoritative motion input.");
            }

            // Reject before touching accepted pending work. Old R9's rejection path
            // enqueues the previous Body to flag diagnostics, which can republish it.
            if (FixedFormal && !preserveSegment && entries.TryGetValue(slot, out var observed))
            {
                PredictionMotion fence = observed.Motion;
                if (pending.TryGetValue(slot, out var q) && q.Generation == generation && q.Motion.HasAuthority)
                    fence = q.Motion;
                if (observed.Pres!=null && observed.Pres.Queued && observed.Generation==generation &&
                    (!fence.HasAuthority || observed.Pres.Last+1>=fence.Version))
                {
                    long pf=observed.Pres.Last;
                    fence=new PredictionMotion(pf/3,pf+1,observed.Pres.V,PredictionInvalidation.None,true,pf,pf/3+1);
                }
                if (observed.BodyPending && observed.Segment.Generation == generation &&
                    (!fence.HasAuthority || observed.Segment.LastMotion >= fence.Version))
                    fence = SampleMotion(ref observed.Segment);
                if (observed.Generation == generation && fence.HasAuthority &&
                    (serverTick < fence.Tick || sampleTick < fence.SampleTick || authorityVersion < fence.AuthorityVersion || motionVersion <= fence.Version))
                {
                    RejectedEvents++;
                    return false;
                }
            }
            if (entries.TryGetValue(slot, out var fastEntry) && generation >= fastEntry.Generation)
            {
                if(!presentationInternal && fastEntry.Pres!=null && (fastEntry.Pres.Active||fastEntry.Pres.Queued)) RetirePresentation(fastEntry);
                PromoteBodyPending(fastEntry);
            }

            bool queued = pending.TryGetValue(slot, out var priorPending);
            PredictionMotion prior = default;
            Bounds priorBody = default;
            bool sameAlive = false;
            if (queued && priorPending.Alive && priorPending.Generation == generation)
            {
                prior = priorPending.Motion;
                priorBody = priorPending.Body;
                sameAlive = true;
                // 非预测的合法中间事件仍保留上一已发布运动版本栅栏。
                if (!prior.HasAuthority && entries.TryGetValue(slot, out var current) && current.Alive && current.Generation == generation)
                {
                    prior = current.Motion;
                }
            }
            else if (!queued && entries.TryGetValue(slot, out var entry) && entry.Alive && entry.Generation == generation)
            {
                prior = entry.Motion;
                priorBody = entry.Body;
                sameAlive = true;
            }

            if (sameAlive && prior.HasAuthority && (serverTick < prior.Tick || sampleTick < prior.SampleTick || authorityVersion < prior.AuthorityVersion || motionVersion <= prior.Version))
            {
                RejectedEvents++;
                var invalidated = new PredictionMotion(prior.Tick, prior.Version, default, (queued ? prior.Reasons : PredictionInvalidation.None) | PredictionInvalidation.OutOfOrder, false, prior.SampleTick, prior.AuthorityVersion);
                Queue(slot, generation, true, priorBody, invalidated);
                return false;
            }

            const PredictionInvalidation Known = UnsafeReasons | PredictionInvalidation.DirectionOrSpeedChanged | PredictionInvalidation.SizeChanged;
            if ((reasons & ~Known) != 0)
            {
                reasons |= PredictionInvalidation.Unknown;
            }

            // 尺寸变化是实际空间失效，不取决于历史速度是否可信。
            if (sameAlive && !SameVector(priorBody.size, bounds.size))
            {
                reasons |= PredictionInvalidation.SizeChanged;
            }

            bool trusted;
            if (preserveSegment)
            {
                // 真实插值段入口已经保存路径/来源及标签；不要每个fallback重新计算速度平方、
                // 速度×经过时间或从普通标签推出空间失效。最新速度的数值资格只在完整计划建立时验证。
                trusted = fastEntry != null && fastEntry.Generation == generation &&
                    fastEntry.Segment.Generation == generation && fastEntry.Segment.Session == observerSession &&
                    fastEntry.Segment.Authority == authorityVersion && fastEntry.Segment.Tick == serverTick &&
                    fastEntry.Segment.VelocityTrusted &&
                    (reasons & (PredictionInvalidation.Unknown | PredictionInvalidation.OutOfOrder)) == 0;
            }
            else
            {
                // 保留旧的直接真实权威Body输入验证及诊断；这里的普通标签不自动重建计划。
                bool finiteVelocity = Finite(velocity.x) && Finite(velocity.y) && Finite(velocity.z);
                double speedSquared = (double)velocity.x * velocity.x + (double)velocity.y * velocity.y + (double)velocity.z * velocity.z;
                if (!finiteVelocity || speedSquared > MaxTrustedSpeed * MaxTrustedSpeed)
                {
                    reasons |= PredictionInvalidation.Unknown;
                }

                if (sameAlive && prior.HasAuthority && prior.Trusted)
                {
                    if (!SameVector(prior.Velocity, velocity))
                    {
                        reasons |= PredictionInvalidation.DirectionOrSpeedChanged;
                    }
                    long elapsed = sampleTick - prior.SampleTick;
                    if (elapsed > Math.Max(3, PredictionWindowMs * 3 / 50))
                    {
                        reasons |= PredictionInvalidation.Unknown;
                    }
                    else if ((reasons & (UnsafeReasons | PredictionInvalidation.DirectionOrSpeedChanged)) == 0)
                    {
                        double duration = elapsed * (ServerTickSeconds / 3);
                        Vector3 from = priorBody.center, to = bounds.center, v = prior.Velocity;
                        if (Math.Abs(to.x - ((double)from.x + v.x * duration)) > CorrectionTolerance ||
                            Math.Abs(to.y - ((double)from.y + v.y * duration)) > CorrectionTolerance ||
                            Math.Abs(to.z - ((double)from.z + v.z * duration)) > CorrectionTolerance)
                        {
                            reasons |= PredictionInvalidation.AuthorityCorrection;
                        }
                    }
                }

                trusted = (reasons & UnsafeReasons) == 0 && finiteVelocity;
            }

            return Queue(slot, generation, true, bounds, new PredictionMotion(serverTick, motionVersion, velocity, reasons, trusted, sampleTick, authorityVersion), preserveSegment, true);
        }

        private static PredictionMotion MergePendingMotion(PredictionMotion previous, PredictionMotion next)
        {
            if (!next.HasAuthority)
            {
                // 普通数据事件不携带可信运动；保留已有版本栅栏但取消预测。
                return previous.HasAuthority ? new PredictionMotion(previous.Tick, previous.Version, default, previous.Reasons | PredictionInvalidation.Unknown, false, previous.SampleTick, previous.AuthorityVersion) : next;
            }
            PredictionInvalidation combined = previous.Reasons | next.Reasons;
            return new PredictionMotion(next.Tick, next.Version, next.Velocity, combined, next.Trusted && (combined & UnsafeReasons) == 0, next.SampleTick, next.AuthorityVersion);
        }

        private void ResetPredictionCounters()
        {
            LastPredictionEvents = LastPredictionFallbacks = LastEarlyReindexes = LastSweptReindexes = 0;
            LastPredictionReasons = PredictionInvalidation.None;
        }

        private bool ApplyPredictionMotion(Entry entry, Pending change, bool replaced)
        {
            PredictionMotion previous = entry.Motion;
            PredictionMotion motion = change.Motion;
            if (!motion.HasAuthority && !replaced && previous.HasAuthority)
            {
                // 旧权威版本栅栏需保留；普通Body更新并不继承旧权威来源。
                motion = new PredictionMotion(previous.Tick, previous.Version, default,
                    PredictionInvalidation.Unknown, false, previous.SampleTick, previous.AuthorityVersion);
            }

            entry.Motion = motion;
            if (PredictionMode == PredictionStrategy.Disabled || PredictionWindowMs == 0)
            {
                return false;
            }

            LastPredictionReasons |= motion.Reasons;
            bool sizeChanged = entry.Alive && !replaced && !SameVector(entry.Body.size, change.Body.size);
            const PredictionInvalidation HardLabels = PredictionInvalidation.Teleport | PredictionInvalidation.SizeChanged |
                PredictionInvalidation.Unknown | PredictionInvalidation.OutOfOrder;
            // 同一权威段后续样本可能保留硬失效标签；不得重复失效本段已经重新建立的计划。
            bool newHardLabel = (motion.Reasons & HardLabels) != 0 &&
                (entry.PredictionSeedTick != motion.Tick || !previous.HasAuthority || previous.AuthorityVersion != motion.AuthorityVersion);
            if (replaced || sizeChanged || !motion.HasAuthority || !change.BodyFromAuthority || newHardLabel)
            {
                InvalidateFixedPlan(entry);
                if (motion.HasAuthority || !change.BodyFromAuthority)
                {
                    LastPredictionFallbacks++;
                }
            }
            else
            {
                LastPredictionEvents++;
            }

            // 计划续期、完整构造和是否重登记由实际Body写入后的固定窗口处理统一决定。
            // 普通标签只用于诊断，不能在这里隐式重登记或刷新预测截止tick。
            return false;
        }

        /// <summary>
        /// 只在实际权威Body成功写入后完整计算预测目标，并按真实Body与实际线性段两端
        /// 验证空间包络。已经登记的Fat能覆盖全部需要时保留该Fat，不为额外留白而重登记。
        /// </summary>
        private bool TryBuildFixedPredictionFat(Entry entry, out Bounds proposedFat, out bool existingCovers, out bool segmentProven, bool forceNewGeometry = false)
        {
            proposedFat = default;
            existingCovers = false;
            segmentProven = false;
            PredictionMotion motion = entry.Motion;
            if (PredictionMode == PredictionStrategy.Disabled || PredictionWindowMs == 0 ||
                !entry.LastBodyWasAuthority || !motion.HasAuthority ||
                (motion.Reasons & (PredictionInvalidation.Unknown | PredictionInvalidation.OutOfOrder)) != 0)
            {
                return false;
            }

            Vector3 velocity = motion.Velocity;
            if (!Finite(velocity.x) || !Finite(velocity.y) || !Finite(velocity.z) ||
                (double)velocity.x * velocity.x + (double)velocity.y * velocity.y + (double)velocity.z * velocity.z > MaxTrustedSpeed * MaxTrustedSpeed ||
                !ValidBounds(entry.Body))
            {
                LastPredictionFallbacks++;
                LastPredictionReasons |= PredictionInvalidation.Unknown;
                return false;
            }

            ref MotionSegment segment = ref entry.Segment;
            bool hasLinearSegment = segment.Generation == entry.Generation && segment.Session == observerSession &&
                segment.Authority == motion.AuthorityVersion && segment.Tick == motion.Tick &&
                segment.LinearPathGuaranteed && SameVector(segment.Current.size, entry.Body.size);
            Bounds start = default, end = default, authorityOrigin = default;
            bool distinctAuthorityOrigin = false;
            Bounds target = entry.Body;
            if (hasLinearSegment)
            {
                // 真实浮点插值可能使t=1与原始权威端点有舍入差异；必须核验实际表达式。
                start = SegmentBody(ref segment, 0f);
                end = SegmentBody(ref segment, 1f);
                target = segment.Current;
                authorityOrigin = target;
                distinctAuthorityOrigin = !SameVector(authorityOrigin.center, end.center);
                if (!ValidBounds(start) || !ValidBounds(end) || !ValidBounds(target))
                {
                    LastPredictionFallbacks++;
                    LastPredictionReasons |= PredictionInvalidation.Unknown;
                    return false;
                }
            }

            TotalFullPredictionCalculations++;
            Vector3 displacement = velocity * predictionSeconds;
            target.center = target.center + displacement;
            if (!ValidBounds(target))
            {
                LastPredictionFallbacks++;
                LastPredictionReasons |= PredictionInvalidation.Unknown;
                return false;
            }

            if (PredictionMode == PredictionStrategy.Deferred || R9Prefix)
            {
                // 仅保存未来目标对应的候选；它不是已经登记的 Fat，也不是插值安全证明。
                proposedFat = MakeFat(target);
                entry.CandidateCenter = target.center;
                return true;
            }

            // 不要求旧Fat具有新计划外额外的松散余量；只要求实际所需范围都在当前有效登记内。
            if (!forceNewGeometry && entry.Layer >= 0 && CoversFixedPlan(entry.Fat, entry.Body, target, hasLinearSegment, start, end, distinctAuthorityOrigin, authorityOrigin))
            {
                proposedFat = entry.Fat;
                existingCovers = true;
                segmentProven = hasLinearSegment;
                return true;
            }

            Vector3 min = entry.Body.min, max = entry.Body.max;
            IncludePlanBounds(ref min, ref max, target);
            if (hasLinearSegment)
            {
                IncludePlanBounds(ref min, ref max, start);
                IncludePlanBounds(ref min, ref max, end);
                if (distinctAuthorityOrigin)
                {
                    IncludePlanBounds(ref min, ref max, authorityOrigin);
                }
            }

            // 中点、跨度用double中间量防止有限单精度端点相加或相减提前溢出。
            // 构造回float后仍需要真实Bounds.Contains比较；不依赖数学区间的理想舍入。
            Vector3 center = new Vector3(
                (float)(((double)min.x + max.x) * .5),
                (float)(((double)min.y + max.y) * .5),
                (float)(((double)min.z + max.z) * .5));
            Vector3 size = new Vector3(
                (float)((double)max.x - min.x),
                (float)((double)max.y - min.y),
                (float)((double)max.z - min.z));
            Bounds swept = new Bounds(center, size);
            if (!ValidBounds(swept))
            {
                LastPredictionFallbacks++;
                LastPredictionReasons |= PredictionInvalidation.Unknown;
                return false;
            }

            Bounds fat = MakeFat(swept);
            if (!ValidBounds(fat) || !CoversFixedPlan(fat, entry.Body, target, hasLinearSegment, start, end, distinctAuthorityOrigin, authorityOrigin))
            {
                LastPredictionFallbacks++;
                LastPredictionReasons |= PredictionInvalidation.Unknown;
                return false;
            }

            proposedFat = fat;
            segmentProven = hasLinearSegment;
            return true;
        }

        private bool CoversFixedPlan(Bounds fat, Bounds body, Bounds target, bool hasLinearSegment, Bounds start, Bounds end,
            bool distinctAuthorityOrigin, Bounds authorityOrigin)
        {
            return Contains(fat, body) && Contains(fat, target) &&
                (!hasLinearSegment || Contains(fat, start) && Contains(fat, end)) &&
                (!distinctAuthorityOrigin || Contains(fat, authorityOrigin));
        }

        private static void IncludePlanBounds(ref Vector3 min, ref Vector3 max, Bounds bounds)
        {
            Vector3 nextMin = bounds.min, nextMax = bounds.max;
            min = new Vector3(Math.Min(min.x, nextMin.x), Math.Min(min.y, nextMin.y), Math.Min(min.z, nextMin.z));
            max = new Vector3(Math.Max(max.x, nextMax.x), Math.Max(max.y, nextMax.y), Math.Max(max.z, nextMax.z));
        }

        private static bool SameVector(Vector3 a, Vector3 b) => a.x == b.x && a.y == b.y && a.z == b.z;

        public bool TryReadPrediction(int slot, long generation, out Bounds body, out Bounds fat, out long dueTick, out PredictionInvalidation reasons, out bool predicted)
        {
            if (entries.TryGetValue(slot, out var entry) && entry.Alive && entry.Generation == generation)
            {
                body = entry.Body;
                fat = entry.Fat;
                predicted = entry.PredictedFat && entry.PredictionPlanSession == observerSession;
                dueTick = predicted ? entry.PredictionDueTick : long.MaxValue;
                reasons = entry.Motion.Reasons;
                return true;
            }
            body = fat = default;
            dueTick = long.MaxValue;
            reasons = PredictionInvalidation.None;
            predicted = false;
            return false;
        }
    }
}
