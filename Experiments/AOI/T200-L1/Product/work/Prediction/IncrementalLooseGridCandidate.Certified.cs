using System;
using System.Collections.Generic;
using UnityEngine;

namespace AOITest
{
    public sealed partial class IncrementalLooseGridCandidate
    {
        // 权威插值段与其当前Fat登记版本绑定；不存任何未来虚构Body。
        private struct MotionSegment
        {
            public long Generation, Authority, Tick, Session, FatRevision;
            public long LastSample, LastMotion, EndSample;
            public float LastT;
            // 只在 Certified 有效时读取。部分覆盖不能充当下一段的端点证明。
            public float SafeThrough;
            public bool HasSample, HasTimeWindow;
            // Per pending publication only. A coalesced batch is not a one-to-one witness.
            public bool SingleR9Sample, R9SampleInFrame;
            public long R9Publication;
            public Bounds Current;
            public Vector3 PreviousCenter, Delta, Velocity;
            public PredictionInvalidation Flags;
            public bool Certified, LinearPathGuaranteed, VelocityTrusted;
            // 当前段实际线性表达式的两个端点均已证，绑定FatRevision；不是预测终点。
            public bool EndpointProven;
        }

        private readonly List<Entry> bodyDirty = new List<Entry>();
        private int bodyPending;
        private Entry lastRegisteredEntry;
        private long publicationToken, publicationCount;
        public long TotalPublishedFinalBodyCount { get; private set; }
        public long TotalActualBodyWrites { get; private set; }
        public long TotalSpatialEnqueues { get; private set; }
        public long TotalFullContainsChecks { get; private set; }
        public long TotalPrefixSkips { get; private set; }
        public long TotalCertifiedSkips { get; private set; }
        public long TotalSpatialProcessed { get; private set; }
        public long TotalSkipFullContains { get; private set; }
        public long TotalSegmentBoundsValidations { get; private set; }
        public long TotalSegmentVelocityValidations { get; private set; }
        public long TotalSampleBoundsValidations { get; private set; }


        public long TotalMotionEntryLookups { get; private set; }
        public long TotalMotionBindLookups { get; private set; }
        public long TotalMotionBindings { get; private set; }
        public long TotalMotionHandleRejects { get; private set; }
        public long TotalEnvelopeChecks { get; private set; }
        public long TotalEnvelopeCacheHits { get; private set; }
        public long TotalCheapEndpointChecks { get; private set; }
        public long TotalPreviousEndpointReuses { get; private set; }

        private const PredictionInvalidation SegmentHardReasons = PredictionInvalidation.Teleport |
            PredictionInvalidation.SizeChanged | PredictionInvalidation.Unknown | PredictionInvalidation.OutOfOrder;

        public bool TryReadMotionFatRevision(int slot, long generation, out long revision)
        {
            if (entries.TryGetValue(slot, out var entry) && entry.Alive && entry.Generation == generation)
            {
                revision = entry.FatRevision;
                return true;
            }

            revision = 0;
            return false;
        }

        /// <summary>生命句柄只是一份已绑定索引引用，不代替权威段认证。仅索引能签发，外部无法取得可变Entry。</summary>
        public readonly struct MotionSourceHandle
        {
            private readonly IncrementalLooseGridCandidate owner;
            private readonly Entry entry;
            private readonly long generation, session, sourceEpoch;

            private MotionSourceHandle(IncrementalLooseGridCandidate owner, Entry entry, long generation, long session)
            {
                this.owner = owner;
                this.entry = entry;
                this.generation = generation;
                this.session = session;
                sourceEpoch = entry.MotionSourceEpoch;
            }

            internal static bool TryBind(IncrementalLooseGridCandidate index, int slot, long generation, out MotionSourceHandle handle)
            {
                index.TotalMotionBindLookups++;
                if (!index.entries.TryGetValue(slot, out var target) || !target.Alive || target.Generation != generation ||
                    target.SpatialQueued && index.pending.TryGetValue(slot, out var queued) &&
                    (queued.Generation > generation || queued.Generation == generation && !queued.Alive))
                {
                    handle = default;
                    return false;
                }

                handle = new MotionSourceHandle(index, target, generation, index.observerSession);
                index.TotalMotionBindings++;
                return true;
            }

            private bool IsCurrent(IncrementalLooseGridCandidate index)
            {
                // 同一session内slot的Entry不会被替换。墓碑及换代保留原Entry，仅Reset清表同时推进session。
                if (!ReferenceEquals(owner, index) || entry == null || session != index.observerSession ||
                    !entry.Alive || entry.Generation != generation || sourceEpoch!=entry.MotionSourceEpoch)
                {
                    index.TotalMotionHandleRejects++;
                    index.RejectedEvents++;
                    return false;
                }

                return true;
            }

            internal bool Register(IncrementalLooseGridCandidate index, Bounds previousBounds, Bounds currentBounds, Vector3 velocity,
                long serverTick, long authorityVersion, PredictionInvalidation flags, bool linearPathGuaranteed)
            {
                if (!IsCurrent(index))
                {
                    return false;
                }

                return index.RegisterSegment(entry.Slot, generation, entry, previousBounds, currentBounds, velocity,
                    serverTick, authorityVersion, flags, true, linearPathGuaranteed);
            }

            internal bool Sample(IncrementalLooseGridCandidate index, long authorityVersion, long sampleTick, long motionVersion, float t)
            {
                if (!IsCurrent(index))
                {
                    return false;
                }

                return index.QueueSample(entry.Slot, generation, entry, authorityVersion, sampleTick, motionVersion, t, true);
            }
        }

        public bool TryBindMotionSource(int slot, long generation, out MotionSourceHandle handle)
            => MotionSourceHandle.TryBind(this, slot, generation, out handle);

        public bool RegisterMotionSegment(in MotionSourceHandle handle, Bounds previousBounds, Bounds currentBounds, Vector3 velocity,
            long serverTick, long authorityVersion, PredictionInvalidation flags = PredictionInvalidation.None, bool linearPathGuaranteed = true)
            => handle.Register(this, previousBounds, currentBounds, velocity, serverTick, authorityVersion, flags, linearPathGuaranteed);

        public bool QueueCertifiedSample(in MotionSourceHandle handle, long authorityVersion, long sampleTick, long motionVersion, float t)
            => handle.Sample(this, authorityVersion, sampleTick, motionVersion, t);

        public bool RegisterMotionSegment(int slot, long generation, Bounds previousBounds, Bounds currentBounds, Vector3 velocity, long serverTick, long authorityVersion, PredictionInvalidation flags = PredictionInvalidation.None, bool linearPathGuaranteed = true)
        {
            TotalMotionEntryLookups++;
            entries.TryGetValue(slot, out var entry);
            return RegisterSegment(slot, generation, entry, previousBounds, currentBounds, velocity, serverTick, authorityVersion, flags, false, linearPathGuaranteed);
        }

        private bool RegisterSegment(int slot, long generation, Entry entry, Bounds previousBounds, Bounds currentBounds, Vector3 velocity,
            long serverTick, long authorityVersion, PredictionInvalidation flags, bool fromHandle, bool linearPathGuaranteed)
        {
            RequireObserverWrite();
            if (slot < 0 || generation <= 0 || serverTick < 0 || authorityVersion <= 0)
            {
                throw new ArgumentException("Invalid authoritative segment.");
            }

            TotalSegmentBoundsValidations++;
            if (!ValidBounds(currentBounds))
            {
                throw new ArgumentException("Invalid authoritative segment.");
            }

            Vector3 previousCenter = previousBounds.center, currentCenter = currentBounds.center;
            Vector3 previousExtents = previousBounds.extents;
            Vector3 previousSize = previousBounds.size, currentSize = currentBounds.size;
            Vector3 delta = currentCenter - previousCenter;
            if (!Finite(delta.x) || !Finite(delta.y) || !Finite(delta.z))
            {
                throw new ArgumentException("Invalid interpolation delta.");
            }

            bool hasEntry = entry != null;
            bool samePriorSegment = hasEntry && entry.Segment.Generation == generation && entry.Segment.Session == observerSession;
            bool samePriorCenter = samePriorSegment && SameVector(entry.Segment.Current.center, previousCenter);
            bool knownPrevious = samePriorCenter && SameVector(entry.Segment.Current.extents, previousExtents);
            if (!knownPrevious)
            {
                TotalSegmentBoundsValidations++;
                if (!ValidBounds(previousBounds))
                {
                    throw new ArgumentException("Invalid previous authoritative bounds.");
                }
            }

            Pending queued = default;
            bool hasQueued = (!hasEntry || entry.SpatialQueued) && pending.TryGetValue(slot, out queued);
            if (!hasEntry)
            {
                if (hasQueued && (queued.Generation > generation || queued.Generation == generation && !queued.Alive))
                {
                    RejectedEvents++;
                    return false;
                }

                entry = new Entry(slot) { SpatialQueued = hasQueued };
                entries.Add(slot, entry);
            }

            if (!fromHandle && (entry.Generation > generation || entry.Generation == generation && !entry.Alive) ||
                hasQueued && (queued.Generation > generation || queued.Generation == generation && !queued.Alive))
            {
                if (fromHandle)
                {
                    TotalMotionHandleRejects++;
                }

                RejectedEvents++;
                return false;
            }

            ref MotionSegment prior = ref entry.Segment;
            if (entry.Pres!=null && entry.Pres.Queued && entry.Generation==generation &&
                (serverTick<entry.Pres.Last/3 || authorityVersion<entry.Pres.Last/3+1) ||
                hasQueued && queued.Generation == generation && queued.Motion.HasAuthority &&
                (authorityVersion < queued.Motion.AuthorityVersion || serverTick < queued.Motion.Tick) ||
                prior.Generation == generation && (authorityVersion <= prior.Authority || serverTick < prior.Tick) ||
                entry.Generation == generation && entry.Motion.HasAuthority && (authorityVersion < entry.Motion.AuthorityVersion || serverTick < entry.Motion.Tick))
            {
                AccumulateInvalidation(entry, generation, authorityVersion, PredictionInvalidation.OutOfOrder);
                if (entry.Generation == generation)
                {
                    InvalidateFixedPlan(entry);
                }

                RejectedEvents++;
                return false;
            }

            if(entry.Pres!=null && (entry.Pres.Active||entry.Pres.Queued)) RetirePresentation(entry);
            EnsureFixedPlanSession(entry);
            PromoteBodyPending(entry);
            if (prior.Generation == generation && serverTick == prior.Tick)
            {
                // 同tick更高权限允许真实纠正，不允许重置固定窗口。
                flags |= PredictionInvalidation.AuthorityCorrection;
            }

            if (entry.SpatialQueued && pending.TryGetValue(slot, out queued) &&
                queued.Generation == generation && queued.Motion.HasAuthority)
            {
                flags |= queued.Motion.Reasons;
            }

            const PredictionInvalidation Known = PredictionInvalidation.SkillDisplacement | PredictionInvalidation.ServerForcedMove |
                PredictionInvalidation.DirectionOrSpeedChanged | PredictionInvalidation.AuthorityCorrection | SegmentHardReasons;
            if ((flags & ~Known) != 0 || !linearPathGuaranteed)
            {
                flags |= PredictionInvalidation.Unknown;
            }

            if (!SameVector(previousSize, currentSize) || entry.Alive && entry.Generation == generation && !SameVector(entry.Body.size, currentSize))
            {
                flags |= PredictionInvalidation.SizeChanged;
            }

            // 最新速度原样保存供到期完整计划验证。普通50ms坐标不计算速度平方或速度×时间。
            bool velocityTrusted = linearPathGuaranteed && (flags & (PredictionInvalidation.Unknown | PredictionInvalidation.OutOfOrder)) == 0;
            if (entry.Generation == generation && entry.Motion.HasAuthority && !SameVector(entry.Motion.Velocity, velocity))
            {
                flags |= PredictionInvalidation.DirectionOrSpeedChanged;
            }

            // 普通方向/速度/技能/纠偏只保留诊断和最新运动属性；绝不在每次权威段重算速度×时间。
            if (samePriorSegment && !samePriorCenter)
            {
                flags |= PredictionInvalidation.AuthorityCorrection;
            }

            PredictionInvalidation hard = flags & SegmentHardReasons;
            AccumulateInvalidation(entry, generation, authorityVersion, hard);
            if (entry.Generation == generation)
            {
                if (hard != PredictionInvalidation.None || !linearPathGuaranteed)
                {
                    InvalidateFixedPlan(entry);
                }
                else if (entry.PredictedFat && serverTick >= entry.PredictionDueTick)
                {
                    InvalidateFixedPlan(entry, true);
                }
            }

            // 上一段实际t=1（不是输入声称的current.center）已证且与本段实际t=0精确相等才可复用。
            // 失效先清证据；复用只针对相同Fat版本及相同实际extent。
            bool reusePreviousEndpoint = entry.PredictedFat && prior.EndpointProven &&
                samePriorSegment && prior.FatRevision == entry.FatRevision &&
                SameVector(prior.Current.extents, currentBounds.extents) &&
                SameVector(SegmentBody(ref prior, 1f).center, previousCenter + delta * 0f);

            // 直接更新现有段存储，避免大结构体在每个服务器包上的临时复制。
            prior.Generation = generation;
            prior.Authority = authorityVersion;
            prior.Tick = serverTick;
            prior.Session = observerSession;
            prior.Current = currentBounds;
            prior.PreviousCenter = previousCenter;
            prior.Delta = delta;
            prior.Velocity = velocity;
            prior.Flags = flags;
            prior.LastSample = entry.Generation == generation && entry.Motion.HasAuthority ? entry.Motion.SampleTick : -1;
            prior.LastMotion = entry.Generation == generation && entry.Motion.HasAuthority ? entry.Motion.Version : 0;
            prior.HasSample = false;
            prior.LastT = 0;
            // 新段不得直接继承上一段认证；唯一可复用的是实际匹配的已证前端点。
            prior.Certified = false;
            prior.EndpointProven = false;
            prior.LinearPathGuaranteed = linearPathGuaranteed;
            prior.VelocityTrusted = velocityTrusted;
            prior.HasTimeWindow = TryClockWindow(entry, generation, serverTick, out prior.EndSample);
            // 已接受但尚未Flush的权威事件也必须提供单调栅栏。
            if (entry.SpatialQueued && pending.TryGetValue(slot, out queued) && queued.Generation == generation && queued.Motion.HasAuthority)
            {
                entry.Segment.LastSample = Math.Max(entry.Segment.LastSample, queued.Motion.SampleTick);
                entry.Segment.LastMotion = Math.Max(entry.Segment.LastMotion, queued.Motion.Version);
            }

            CertifySegment(entry, reusePreviousEndpoint);
            lastRegisteredEntry = entry;
            return true;
        }

        /// <summary>仅受信时钟生产者在真实Body成功Flush后、Seal前明确提交时钟映射；绝不根据Body或t猜测相位。</summary>
        public bool RegisterTrustedClockAnchor(int slot, long generation, long serverTick, long authorityVersion, long endSampleTick)
        {
            RequireObserverWrite();
            if (!observerFrameOpen || !entries.TryGetValue(slot, out var entry) || !entry.Alive ||
                entry.Generation != generation || entry.PublicationToken != publicationToken || entry.SpatialQueued || entry.BodyPending ||
                PresentationOwns(entry) || !entry.LastBodyWasAuthority || !entry.Motion.HasAuthority || entry.Motion.Tick != serverTick || entry.Motion.AuthorityVersion != authorityVersion ||
                endSampleTick < entry.Motion.SampleTick || endSampleTick - entry.Motion.SampleTick > 2)
            {
                RejectedEvents++;
                return false;
            }

            if (entry.ClockGeneration == generation && entry.ClockSession == observerSession)
            {
                // 同一服务器tick只允许完全相同的幂等映射，不得移窗。
                if (serverTick <= entry.ClockTick)
                {
                    bool identical = serverTick == entry.ClockTick && authorityVersion == entry.ClockAuthority && endSampleTick == entry.ClockEnd;
                    if (!identical)
                    {
                        RejectedEvents++;
                    }

                    return identical;
                }

                if (authorityVersion <= entry.ClockAuthority || endSampleTick <= entry.ClockEnd)
                {
                    RejectedEvents++;
                    return false;
                }
            }

            entry.ClockGeneration = generation;
            entry.ClockSession = observerSession;
            entry.ClockTick = serverTick;
            entry.ClockAuthority = authorityVersion;
            entry.ClockEnd = endSampleTick;
            // 映射仅用于严格更新的权威段。本段不会因首次实际样本后注册而追溯获得认证。
            entry.Segment.HasTimeWindow = false;
            entry.Segment.Certified = false;
            return true;
        }

        private bool TryClockWindow(Entry entry, long generation, long serverTick, out long endSample)
        {
            endSample = 0;
            if (entry.ClockGeneration != generation || entry.ClockSession != observerSession || serverTick <= entry.ClockTick)
            {
                return false;
            }

            long elapsedTicks = serverTick - entry.ClockTick;
            if (entry.ClockEnd < 0 || elapsedTicks > (long.MaxValue - entry.ClockEnd) / 3)
            {
                return false;
            }

            endSample = entry.ClockEnd + elapsedTicks * 3;
            return true;
        }

        private static void AccumulateInvalidation(Entry entry, long generation, long authorityVersion, PredictionInvalidation flags)
        {
            if (flags == PredictionInvalidation.None || generation < entry.InvalidationGeneration)
            {
                return;
            }

            long nextVersion = checked(entry.InvalidationVersion + 1);
            if (entry.InvalidationGeneration != generation)
            {
                entry.InvalidationGeneration = generation;
                entry.UnconsumedInvalidations = PredictionInvalidation.None;
                entry.InvalidationAuthority = 0;
            }

            entry.InvalidationVersion = nextVersion;
            entry.InvalidationAuthority = Math.Max(entry.InvalidationAuthority, authorityVersion);
            entry.UnconsumedInvalidations |= flags;
            if (entry.Segment.Generation == generation)
            {
                entry.Segment.Certified = false;
            }
        }

        private void ConsumeInvalidation(Entry entry, Pending change)
        {
            if (change.InvalidationVersion != 0 && change.Generation == entry.InvalidationGeneration &&
                change.InvalidationVersion == entry.InvalidationVersion)
            {
                // 相同version才证明本次成功处理覆盖所有收到的失效；后到相同bit也不能被旧动作清除。
                entry.UnconsumedInvalidations = PredictionInvalidation.None;
            }
        }

        private void InvalidateIdentityCache(Entry entry, long throughGeneration)
        {
            if (lastRegisteredEntry == entry)
            {
                lastRegisteredEntry = null;
            }

            if (entry.ClockGeneration <= throughGeneration)
            {
                entry.ClockGeneration = 0;
                entry.ClockSession = -1;
            }

            if (entry.InvalidationGeneration <= throughGeneration)
            {
                entry.InvalidationGeneration = 0;
                entry.InvalidationAuthority = 0;
                entry.UnconsumedInvalidations = PredictionInvalidation.None;
            }
        }

        private static Bounds SegmentBody(ref MotionSegment segment, float t)
        {
            Bounds body = segment.Current;
            body.center = segment.PreviousCenter + segment.Delta * t;
            return body;
        }

        private void CertifySegment(Entry entry, bool reusePreviousEndpoint = false)
        {
            ref MotionSegment segment = ref entry.Segment;
            segment.Certified = false;
            segment.SafeThrough = 1f;
            if (PredictionWindowMs == 0 || PredictionMode == PredictionStrategy.Disabled || !entry.Alive || entry.Generation != segment.Generation ||
                entry.SpatialQueued || segment.Session != observerSession || !segment.HasTimeWindow || !segment.LinearPathGuaranteed ||
                entry.InvalidationGeneration == segment.Generation && entry.UnconsumedInvalidations != PredictionInvalidation.None ||
                !entry.PredictedFat || entry.PredictionPlanSession != observerSession || segment.Tick < entry.PredictionSeedTick || segment.Tick >= entry.PredictionDueTick ||
                !SameVector(entry.Body.size, segment.Current.size))
            {
                return;
            }

            if (segment.EndpointProven && segment.FatRevision == entry.FatRevision)
            {
                // 同一真实段已被本Fat完整证实（例如刚完成完整计划建立），无需重验。
                TotalEnvelopeCacheHits++;
                segment.Certified = true;
                return;
            }

            TotalEnvelopeChecks++;
            Vector3 start = segment.PreviousCenter + segment.Delta * 0f;
            Vector3 end = segment.PreviousCenter + segment.Delta * 1f;
            Vector3 extent = segment.Current.extents;
            Vector3 min = entry.Fat.min, max = entry.Fat.max;
            bool startProven = reusePreviousEndpoint;
            if (reusePreviousEndpoint)
            {
                TotalPreviousEndpointReuses++;
            }
            else
            {
                startProven = ContainsActualEndpoint(min, max, start, extent);
            }

            // 真实端点使用实际浮点插值表达式，逐轴比较Bounds边界，单调性覆盖合法t。
            // 即使前点失败也核验新实际端点，确保计数反映真正执行的廉价比较。
            bool endProven = ContainsActualEndpoint(min, max, end, extent);
            // 原始权威端点在极端float舍入下可能不等于实际插值t=1；两者都必须安全。
            bool authorityEndpointProven = SameVector(end, segment.Current.center) ||
                ContainsActualEndpoint(min, max, segment.Current.center, extent);
            segment.EndpointProven = startProven && endProven && authorityEndpointProven;
            segment.FatRevision = entry.FatRevision;
            segment.Certified = segment.EndpointProven;
            if (!segment.EndpointProven && R9Prefix)
            {
                // 20 Hz 线性段内只有三个正常采样点。直接求最后一个安全采样点，
                // 避免用浮点除法估算触边时间后向上舍入。非标准 t 也必须落在证明范围。
                if (startProven && !endProven && (segment.Flags & (UnsafeReasons | PredictionInvalidation.SizeChanged)) == 0)
                {
                    for (int sample = 2; sample >= 1; sample--)
                    {
                        float limit = sample / 3f;
                        if (segment.HasSample && segment.LastT >= limit)
                        {
                            break;
                        }
                        Vector3 center = segment.PreviousCenter + segment.Delta * limit;
                        if (ContainsActualEndpoint(min, max, center, extent))
                        {
                            segment.SafeThrough = limit;
                            segment.Certified = true;
                            break;
                        }
                    }
                }
                return;
            }
            if (!segment.EndpointProven && PredictionMode != PredictionStrategy.Deferred)
            {
                InvalidateFixedPlan(entry);
            }
            // Deferred: 本段不能走已证明的快路，但候选仍可保存到窗口结束；
            // 真实样本回退后按正式登记盒校验，绝不能把候选当作已登记覆盖。
        }

        private bool ContainsActualEndpoint(Vector3 min, Vector3 max, Vector3 center, Vector3 extent)
        {
            TotalCheapEndpointChecks++;
            TotalFullContainsChecks++;
            return min.x <= center.x - extent.x && min.y <= center.y - extent.y && min.z <= center.z - extent.z &&
                max.x >= center.x + extent.x && max.y >= center.y + extent.y && max.z >= center.z + extent.z;
        }

        public bool QueueCertifiedSample(int slot, long generation, long authorityVersion, long sampleTick, long motionVersion, float t)
        {
            Entry entry = lastRegisteredEntry;
            if (entry == null || entry.Slot != slot)
            {
                TotalMotionEntryLookups++;
                entries.TryGetValue(slot, out entry);
            }

            return QueueSample(slot, generation, entry, authorityVersion, sampleTick, motionVersion, t, false);
        }

        private bool QueueSample(int slot, long generation, Entry entry, long authorityVersion, long sampleTick, long motionVersion, float t, bool fromHandle)
        {
            RequireObserverWrite();
            if (!Finite(t) || t < 0 || t > 1 || sampleTick < 0 || motionVersion <= 0 || entry == null)
            {
                RejectedEvents++;
                return false;
            }

            // Rejected former-source samples must NOT invalidate a pending sample from
            // the current owner. Only a successful new RegisterSegment reacquires ownership.
            if (PresentationOwns(entry)) { RejectedEvents++; return false; }
            ref MotionSegment segment = ref entry.Segment;
            bool staleIdentity = !fromHandle && (entry.Generation > generation || entry.Generation == generation && !entry.Alive) ||
                entry.SpatialQueued && pending.TryGetValue(slot, out var queued) &&
                (queued.Generation > generation || queued.Generation == generation && !queued.Alive);
            if (staleIdentity || segment.Generation != generation || segment.Authority != authorityVersion || segment.Session != observerSession ||
                sampleTick <= segment.LastSample || motionVersion <= segment.LastMotion || segment.HasSample && t < segment.LastT)
            {
                if (fromHandle && staleIdentity)
                {
                    TotalMotionHandleRejects++;
                }

                if (segment.Generation == generation && segment.Session == observerSession &&
                    (authorityVersion < segment.Authority || sampleTick <= segment.LastSample ||
                    motionVersion <= segment.LastMotion || segment.HasSample && t < segment.LastT))
                {
                    AccumulateInvalidation(entry, generation, authorityVersion, PredictionInvalidation.OutOfOrder);
                    if (entry.Generation == generation)
                    {
                        InvalidateFixedPlan(entry);
                    }

                    segment.Flags |= PredictionInvalidation.OutOfOrder;
                }

                RejectedEvents++;
                return false;
            }

            // 非线性/未知真实路径的入口必须由生产者提交实际Body，绝不能虚构线性样本。
            if (!segment.LinearPathGuaranteed)
            {
                RejectedEvents++;
                return false;
            }

            // 可信时钟锚已在注册时导出固定窗；没有锚永不认证，迟到的首样本不能自行开窗。
            if (segment.HasTimeWindow && (sampleTick > segment.EndSample || sampleTick < segment.EndSample - 2))
            {
                if (FixedFormal)
                {
                    RejectedEvents++;
                    return false;
                }
                segment.HasTimeWindow = false;
                segment.Flags |= PredictionInvalidation.Unknown;
                AccumulateInvalidation(entry, generation, authorityVersion, PredictionInvalidation.Unknown);
                if (entry.Generation == generation)
                {
                    InvalidateFixedPlan(entry);
                }
            }

            if (segment.Certified && t <= segment.SafeThrough && segment.FatRevision == entry.FatRevision &&
                (fromHandle || entry.Generation == generation) && !entry.SpatialQueued)
            {
                if (GreenEnabled)
                {
                    segment.SingleR9Sample = !entry.BodyPending;
                    segment.R9Publication = publicationToken;
                    segment.R9SampleInFrame = observerFrameOpen;
                }
                if (!entry.BodyPending)
                {
                    entry.BodyPending = true;
                    bodyDirty.Add(entry);
                    bodyPending++;
                }

                if (!segment.EndpointProven)
                {
                    TotalPrefixSkips++;
                }
                TotalCertifiedSkips++;
                TotalSkipFullContains++;
            }
            else
            {
                Bounds body = SegmentBody(ref segment, t);
                TotalSampleBoundsValidations++;
                PredictionInvalidation reasons = segment.Flags | (entry.InvalidationGeneration == generation ? entry.UnconsumedInvalidations : PredictionInvalidation.None);
                if (!ValidBounds(body) || !QueueMotionUpsertInternal(slot, generation, body, segment.Velocity, segment.Tick, motionVersion, reasons, sampleTick, authorityVersion, true, true))
                {
                    return false;
                }
            }

            segment.HasSample = true;
            segment.LastT = t;
            segment.LastSample = sampleTick;
            segment.LastMotion = motionVersion;
            return true;
        }

        private static PredictionMotion SampleMotion(ref MotionSegment segment)
            => new PredictionMotion(segment.Tick, segment.LastMotion, segment.Velocity, segment.Flags,
                segment.VelocityTrusted && (segment.Flags & (PredictionInvalidation.Unknown | PredictionInvalidation.OutOfOrder)) == 0,
                segment.LastSample, segment.Authority);

        private void PromoteBodyPending(Entry entry)
        {
            if (!entry.BodyPending)
            {
                return;
            }

            entry.BodyPending = false;
            bodyPending--;
            ref MotionSegment segment = ref entry.Segment;
            Queue(entry.Slot, entry.Generation, true, SegmentBody(ref segment, segment.LastT),
                SampleMotion(ref segment), true, true);
        }

        // QueueSample accepted these exact segment/t/size fields for one real publication.
        // A new segment, a spatial upsert or a removal promotes the old sample out of this path.
        // A second fast sample disqualifies the whole batch; a rejection invalidating the certificate
        // clears Certified. SegmentBody at publication uses the expression covered by CertifySegment.
        private bool MayReuseR9ForThisActual(Entry e, ref MotionSegment s)
        {
            return s.SingleR9Sample && s.R9SampleInFrame == observerFrameOpen &&
                s.R9Publication == (observerFrameOpen ? publicationToken : publicationToken - 1) &&
                e.Alive && e.Layer >= 0 && !e.SpatialQueued && e.Generation == s.Generation &&
                s.Session == observerSession && e.PredictionPlanSession == observerSession &&
                s.Certified && s.HasSample && s.HasTimeWindow && s.FatRevision == e.FatRevision &&
                e.PredictedFat && dualClock == s.Tick && s.Tick >= e.PredictionSeedTick &&
                s.Tick < e.PredictionDueTick && s.LastT <= s.SafeThrough &&
                s.LastSample >= s.EndSample - 2 && s.LastSample <= s.EndSample &&
                (s.Flags & (UnsafeReasons | PredictionInvalidation.SizeChanged)) == 0 &&
                (e.InvalidationGeneration != e.Generation || e.UnconsumedInvalidations == PredictionInvalidation.None);
        }

        private void FlushBodyPending()
        {
            foreach (Entry entry in bodyDirty)
            {
                if (!entry.BodyPending)
                {
                    continue;
                }

                entry.BodyPending = false;
                ref MotionSegment segment = ref entry.Segment;
                entry.Body = SegmentBody(ref segment, segment.LastT);
                entry.Motion = SampleMotion(ref segment);
                if (GreenEnabled)
                {
                    bool proved = EvaluateDualPlan(entry, segment.Session == observerSession, out bool uncoveredHit);
                    if (uncoveredHit && MayReuseR9ForThisActual(entry, ref segment))
                    {
                        TotalDualR9ActualProofReuses++;
                    }
                    else if (!InsideFormal(entry, proved))
                    {
                        Reindex(entry, MakeFat(entry.Body));
                        RefreshDualProof(entry);
                        entry.Segment.Certified = entry.Segment.EndpointProven = false;
                    }
                    if (GrowthEnabled && GrowAfterActual(entry)) CertifySegment(entry);
                }
                LastPredictionEvents++;
                LastPredictionReasons |= entry.Motion.Reasons;
                RecordBodyWrite(entry);
                if (observerCaptureBodyDirty)
                {
                    observerJournal.MarkBodyDirty(ObserverKey(entry));
                }

                entry.LastBodyWasAuthority = true;
            }

            bodyDirty.Clear();
            bodyPending = 0;
        }

        private void RecordBodyWrite(Entry entry)
        {
            TotalActualBodyWrites++;
            if (entry.PublicationToken != publicationToken)
            {
                entry.PublicationToken = publicationToken;
                publicationCount++;
            }
        }

        private void CancelBodyPublication(Entry entry)
        {
            if (entry.PublicationToken == publicationToken)
            {
                entry.PublicationToken = 0;
                publicationCount--;
            }
        }

        private void BeginBodyPublication()
        {
            publicationToken = checked(publicationToken + 1);
            publicationCount = 0;
        }

        private void CommitBodyPublication()
        {
            TotalPublishedFinalBodyCount += publicationCount;
            publicationCount = 0;
        }

        private void ResetCertifiedCounters()
        {
            bodyDirty.Clear();
            lastRegisteredEntry = null;
            bodyPending = 0;
            publicationToken = publicationCount = 0;
            TotalPublishedFinalBodyCount = TotalActualBodyWrites = TotalSpatialEnqueues = TotalFullContainsChecks =
                TotalPrefixSkips = TotalCertifiedSkips = TotalSpatialProcessed = TotalSkipFullContains = 0;
            TotalMotionEntryLookups = TotalMotionBindLookups = TotalMotionBindings = TotalMotionHandleRejects = 0;
            TotalSegmentBoundsValidations = TotalSegmentVelocityValidations = TotalSampleBoundsValidations = 0;
            TotalEnvelopeChecks = TotalEnvelopeCacheHits = 0;
            TotalCheapEndpointChecks = TotalPreviousEndpointReuses = 0;
        }
    }
}
