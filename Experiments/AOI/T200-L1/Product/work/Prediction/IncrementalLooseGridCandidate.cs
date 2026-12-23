using System;
using System.Collections.Generic;
using UnityEngine;

namespace AOITest
{
    /// <summary>
    /// 以变更事件驱动的双层松散网格。每个活动槽持有唯一实际包围盒，
    /// 多格成员只持引用；查询按真实包围盒精判。
    /// </summary>
    public sealed partial class IncrementalLooseGridCandidate : IActiveAoiCandidate
    {
        /// <summary>在指定层标识一个有符号XZ格。</summary>
        private readonly struct CellKey : IEquatable<CellKey>
        {
            public readonly int Layer, X, Z;
            public CellKey(int layer, int x, int z)
            {
                Layer = layer;
                X = x;
                Z = z;
            }

            public bool Equals(CellKey other) => Layer == other.Layer && X == other.X && Z == other.Z;
            public override bool Equals(object obj) => obj is CellKey other && Equals(other);
            public override int GetHashCode() => unchecked((Layer * 397 ^ X) * 397 ^ Z);
        }

        /// <summary>描述已量化的闭区间覆盖格，不展开巨大格区间。</summary>
        private readonly struct CellRange
        {
            public readonly int MinX, MaxX, MinZ, MaxZ;
            public readonly bool Valid;
            public CellRange(int minX, int maxX, int minZ, int maxZ)
            {
                MinX = minX;
                MaxX = maxX;
                MinZ = minZ;
                MaxZ = maxZ;
                Valid = true;
            }

            public bool Fits(long cellLimit)
            {
                long width = (long)MaxX - MinX + 1;
                long depth = (long)MaxZ - MinZ + 1;
                return Valid && width > 0 && depth > 0 && width <= cellLimit / depth;
            }

            public bool Contains(CellKey key) => Valid && key.X >= MinX && key.X <= MaxX && key.Z >= MinZ && key.Z <= MaxZ;
        }

        /// <summary>保存一个逻辑槽的索引镜像、代次与反向成员槽。</summary>
        private sealed class Entry
        {
            public readonly int Slot;
            // 本槽最高已接受的身份代次；死亡也保留墓碑，拒绝同代重登记及更旧事件。
            public long Generation;
            public bool Alive;
            // Body 是精确查询的真实镜像；Fat 是用于登记的膨胀区域，Body 留在 Fat 内通常无需移动桶，换代或缩小触发降层除外。
            public Bounds Body, Fat;
            public GreenPlan Green;
            public PresentationState Pres;
            public long MotionSourceEpoch;
            // 任意活动槽只属于细层、粗层或大对象层之一；-1 表示尚未登记。
            public int Layer = -1;
            // 反向位置：大对象列表和活动列表各自密集，通过交换尾部元素删除。
            public int LargeSlot = -1;
            public int ActiveSlot = -1;
            // 查询批次去重标记，与实体身份 Generation 无关。
            public int Stamp;
            // 当前覆盖格→桶内位置；删除或交换桶成员必须同时维护此反向映射。
            public readonly Dictionary<CellKey, int> Members = new Dictionary<CellKey, int>();
            public PredictionMotion Motion;
            public MotionSegment Segment;
            public long FatRevision, PublicationToken;
            public long ClockGeneration, ClockSession, ClockTick, ClockAuthority, ClockEnd;
            public long InvalidationGeneration, InvalidationVersion, InvalidationAuthority;
            public PredictionInvalidation UnconsumedInvalidations;
            public bool SpatialQueued, BodyPending;
            public bool LastBodyWasAuthority;
            public bool PredictedFat, PlanEverEstablished;
            public bool HasDeferredCandidate;
            public Bounds DeferredCandidate;
            public Vector3 CandidateCenter;
            public long CandidateDueTick, CandidateFatRevision;
            public long PredictionSeedTick = long.MinValue;
            public long PredictionPlanSession;
            public long PredictionDueTick = long.MaxValue;
            public long LastPlanAttemptTick = -1, LastPlanAttemptAuthority;
            public Entry(int slot)
            {
                Slot = slot;
            }
        }

        /// <summary>同槽待处理的最终合法动作。</summary>
        private readonly struct Pending
        {
            public readonly long Generation;
            public readonly bool Alive, BodyFromAuthority;
            public readonly Bounds Body;
            public readonly PredictionMotion Motion;
            public readonly long InvalidationVersion, PublicationSession;
            public Pending(long generation, bool alive, Bounds body, PredictionMotion motion, long invalidationVersion, bool bodyFromAuthority, long publicationSession)
            {
                Generation = generation;
                Alive = alive;
                BodyFromAuthority = bodyFromAuthority;
                Body = body;
                Motion = motion;
                InvalidationVersion = invalidationVersion;
                PublicationSession = publicationSession;
            }
        }

        private const int FineLayer = 0, CoarseLayer = 1, LargeLayer = 2;
        // 两层共享固定世界原点，粗格为细格四倍。fatMargin 是索引松散余量，不是 AOI 显影缓冲。
        private readonly float fineCell, coarseCell, fatMargin;
        // 升层允许的覆盖格数大于降层阈值，避免大小在阈值附近反复变化导致重登记。
        private readonly int finePromoteCells, fineDemoteCells, coarsePromoteCells, coarseDemoteCells;
        // 包含死槽墓碑；活动实体单独存放在 activeEntries，巨范围 fallback 不扫描历史死槽。
        private readonly Dictionary<int, Entry> entries = new Dictionary<int, Entry>();
        private readonly List<Entry> activeEntries = new List<Entry>();
        // pending 覆盖为同槽最终合法事件；dirty 仅记录第一次入队的槽号，Flush 每槽处理一次。
        private readonly Dictionary<int, Pending> pending = new Dictionary<int, Pending>();
        private readonly List<int> dirty = new List<int>();
        // 桶仅引用同一 Entry，不复制实体 Bounds；空桶退回池，降低跨格移动的分配。
        private readonly Dictionary<CellKey, List<Entry>> buckets = new Dictionary<CellKey, List<Entry>>();
        private readonly Stack<List<Entry>> freeBuckets = new Stack<List<Entry>>();
        // 超过粗格展开预算的大对象独立登记一次，查询按实际或虚拟格范围验证。
        private readonly List<Entry> large = new List<Entry>();
        // 删除时先收集键，避免遍历 Members 的同时修改字典。
        private readonly List<CellKey> removedCells = new List<CellKey>();
        private int epoch;
        // -1 为直接事件模式；旧快照入口必须先 Build，且快照槽数固定。
        private int snapshotLength = -1;
        public string Name => "Incremental Loose XZ Grid (fine/coarse)";
        public int ActiveCount => activeEntries.Count;
        public int PendingCount => dirty.Count + bodyPending + presentationPending;
        public int LastDirtyCount { get; private set; }
        public int LastReindexedCount { get; private set; }
        public int LastBucketAdds { get; private set; }
        public int LastBucketRemoves { get; private set; }
        public int LastSnapshotScanned { get; private set; }
        public int FineCount { get; private set; }
        public int CoarseCount { get; private set; }
        public int LargeCount => large.Count;
        public int BucketCount => buckets.Count;
        public long RejectedEvents { get; private set; }

        public IncrementalLooseGridCandidate(float fineCell = 8, float coarseCell = 0, float fatMargin = 1, int finePromoteCells = 16, int fineDemoteCells = 8, int coarsePromoteCells = 64, int coarseDemoteCells = 32, int predictionWindowMs = 200, PredictionStrategy predictionStrategy = PredictionStrategy.Early)
        {
            if (coarseCell == 0)
            {
                coarseCell = fineCell * 4f;
            }

            if (!Finite(fineCell) || !Finite(coarseCell) || !Finite(fatMargin) || fineCell <= 0 || coarseCell != fineCell * 4f || fatMargin < 0 || fineDemoteCells < 1 || finePromoteCells <= fineDemoteCells || coarseDemoteCells < 1 || coarsePromoteCells <= coarseDemoteCells)
            {
                throw new ArgumentOutOfRangeException(nameof(fineCell), "Invalid loose-grid configuration.");
            }

            this.fineCell = fineCell;
            this.coarseCell = coarseCell;
            this.fatMargin = fatMargin;
            this.finePromoteCells = finePromoteCells;
            this.fineDemoteCells = fineDemoteCells;
            this.coarsePromoteCells = coarsePromoteCells;
            this.coarseDemoteCells = coarseDemoteCells;
            ConfigurePrediction(predictionWindowMs, predictionStrategy);
        }

        public int GetLayer(int slot) => entries.TryGetValue(slot, out var entry) && entry.Alive ? entry.Layer : -1;
        /// <summary>
        /// 记录最新权威包围盒；同代死亡墓碑和旧代事件均不可重新登记。
        /// 调用方在同一主线程按事件发生顺序提交同代动作。
        /// </summary>
        public bool QueueUpsert(int slot, long generation, Bounds bounds)
        {
            if (!ValidBounds(bounds))
            {
                throw new ArgumentException("Entity Bounds must be finite and nonnegative.", nameof(bounds));
            }

            return Queue(slot, generation, true, bounds);
        }

        /// <summary>撤销该代实体，较新代的迟到死亡也会建立墓碑。</summary>
        public bool QueueRemove(int slot, long generation) => Queue(slot, generation, false, default);
        private bool Queue(int slot, long generation, bool alive, Bounds body, PredictionMotion motion = default, bool preserveSegment = false, bool bodyFromAuthority = false)
        {
            if (slot < 0 || generation <= 0)
            {
                throw new ArgumentOutOfRangeException(nameof(slot), "Slot must be nonnegative and generation positive.");
            }

            entries.TryGetValue(slot, out var currentEntry);
            long previousGeneration = 0;
            bool previousAlive = false;
            bool alreadyPending = pending.TryGetValue(slot, out var previous);
            if (alreadyPending)
            {
                previousGeneration = previous.Generation;
                previousAlive = previous.Alive;
            }
            else if (entries.TryGetValue(slot, out var entry))
            {
                previousGeneration = entry.Generation;
                previousAlive = entry.Alive;
            }

            // 先比较未发布动作，再比较已发布墓碑；杜绝同帧死亡后旧事件使实体复活。
            if (generation < previousGeneration || generation == previousGeneration && !previousAlive)
            {
                RejectedEvents++;
                return false;
            }

            if (!presentationInternal && currentEntry!=null && currentEntry.Pres!=null &&
                (currentEntry.Pres.Active||currentEntry.Pres.Queued))
            {
                RetirePresentation(currentEntry);
                alreadyPending=pending.TryGetValue(slot,out previous);
            }
            if (!preserveSegment && currentEntry != null)
            {
                PromoteBodyPending(currentEntry);
                currentEntry.Segment.Certified = false;
                currentEntry.Segment.Session = -1;
                if (lastRegisteredEntry == currentEntry)
                {
                    lastRegisteredEntry = null;
                }

                alreadyPending = pending.TryGetValue(slot, out previous);
            }

            if (!alreadyPending)
            {
                dirty.Add(slot);
                TotalSpatialEnqueues++;
            }

            if (alreadyPending && generation == previousGeneration && alive && previousAlive)
            {
                motion = MergePendingMotion(previous.Motion, motion);
            }

            long consumedVersion = 0;
            if (alive && motion.HasAuthority && currentEntry != null && currentEntry.InvalidationGeneration == generation &&
                currentEntry.UnconsumedInvalidations != PredictionInvalidation.None)
            {
                PredictionInvalidation combined = motion.Reasons | currentEntry.UnconsumedInvalidations;
                motion = new PredictionMotion(motion.Tick, motion.Version, motion.Velocity, combined,
                    motion.Trusted && (combined & UnsafeReasons) == 0, motion.SampleTick, motion.AuthorityVersion);
                if (bodyFromAuthority && motion.AuthorityVersion >= currentEntry.InvalidationAuthority)
                {
                    consumedVersion = currentEntry.InvalidationVersion;
                }
            }

            // 来源只随最终真实Body动作，不继承合并后运动历史的HasAuthority。
            pending[slot] = new Pending(generation, alive, body, motion, consumedVersion, alive && bodyFromAuthority, preserveSegment && currentEntry != null ? currentEntry.Segment.Session : observerSession);
            if (currentEntry != null)
            {
                currentEntry.SpatialQueued = true;
            }
            return true;
        }

        /// <summary>处理去重后的变更；无事件时不遍历活动实体或桶。</summary>
        public void FlushDirty()
        {
            // 事务封存后禁止修改已发布桶；未开启观察日志的旧路径不受影响。
            RequireObserverWrite();
            LastSnapshotScanned = 0;
            LastDirtyCount = dirty.Count;
            LastReindexedCount = LastBucketAdds = LastBucketRemoves = 0;
            ResetPredictionCounters();
            if (!observerFrameOpen)
            {
                BeginBodyPublication();
            }

            PredictionInvalidation processedReasons = PredictionInvalidation.None;
            FlushBodyPending();
            if(presentationPending!=0 || presentationDirty.Count!=0) FlushPresentation();
            foreach (int slot in dirty)
            {
                Pending change = pending[slot];
                TotalSpatialProcessed++;
                if (!entries.TryGetValue(slot, out var entry))
                {
                    entry = new Entry(slot);
                    entries.Add(slot, entry);
                }

                if (change.Alive && entry.FatRevision == long.MaxValue)
                {
                    throw new OverflowException("Fat revision exhausted; reset the index before further spatial writes.");
                }

                entry.SpatialQueued = false;
                if (!change.Alive)
                {
                    CancelBodyPublication(entry);
                    InvalidateIdentityCache(entry, change.Generation);
                    ResetFixedPlanIdentity(entry);
                    entry.Segment = default;
                    if (entry.Alive)
                    {
                        RemoveIndex(entry);
                        RemoveActive(entry);
                        LastReindexedCount++;
                    }

                    entry.Generation = change.Generation;
                    entry.Alive = false;
                    entry.LastBodyWasAuthority = false;
                    entry.Motion = default;
                    entry.PredictedFat = false;
                    entry.PredictionDueTick = long.MaxValue;
                    continue;
                }

                bool replaced = entry.Generation != change.Generation;
                if (replaced)
                {
                    InvalidateIdentityCache(entry, entry.Generation);
                    ResetFixedPlanIdentity(entry);
                }

                if (entry.Alive && replaced)
                {
                    RemoveIndex(entry);
                }

                bool shrank = Shrunk(entry.Body, change.Body);
                ApplyPredictionMotion(entry, change, replaced);
                entry.Generation = change.Generation;
                entry.Body = change.Body;
                entry.LastBodyWasAuthority = change.BodyFromAuthority;
                RecordBodyWrite(entry);
                if (observerCaptureBodyDirty)
                {
                    observerJournal.MarkBodyDirty(ObserverKey(entry));
                }

                bool registered = entry.Alive && !replaced && entry.Layer >= 0;
                bool dualProof = GreenEnabled && EvaluateDualPlan(entry, change.BodyFromAuthority && change.PublicationSession == observerSession);
                bool bodyInside = registered && (FixedFormal ? InsideFormal(entry, dualProof) : Contains(entry.Fat, entry.Body));
                bool forceGeometry = registered && bodyInside && shrank && CanDemote(entry);
                bool deferred = PredictionMode == PredictionStrategy.Deferred || R9Prefix;
                Bounds candidateFat = default;
                bool useCandidate = deferred && !FixedFormal && registered && !bodyInside &&
                    TryReuseDeferredCandidate(entry, change, out candidateFat);
                bool planBuilt = TryPrepareFixedPlan(entry, change, registered, bodyInside, forceGeometry,
                    out Bounds plannedFat, out bool existingCovers, out bool segmentProven);

                if (!entry.Alive)
                {
                    entry.Alive = true;
                    // 死槽可能跨越 epoch 回绕，复活时不能继承历史查询标记。
                    entry.Stamp = 0;
                    entry.ActiveSlot = activeEntries.Count;
                    activeEntries.Add(entry);
                }

                bool needsRegistration = !registered || !bodyInside || forceGeometry || !deferred && planBuilt && !existingCovers;
                if (needsRegistration)
                {
                    Reindex(entry, deferred
                        ? (useCandidate ? candidateFat : MakeFat(entry.Body))
                        : (planBuilt ? plannedFat : MakeFat(entry.Body)));
                    if (GreenEnabled) RefreshDualProof(entry);
                    if (useCandidate)
                    {
                        TotalDeferredCandidateCommits++;
                    }
                }

                // 完整计划已经用当前实际端点与最终Fat完成安全证明，避免在同一次提交重复计算。
                if (deferred && planBuilt)
                {
                    entry.DeferredCandidate = plannedFat;
                    entry.HasDeferredCandidate = true;
                    entry.CandidateDueTick = entry.PredictionDueTick;
                    entry.CandidateFatRevision = entry.FatRevision;
                }

                if (planBuilt && segmentProven)
                {
                    entry.Segment.EndpointProven = true;
                    entry.Segment.FatRevision = entry.FatRevision;
                }

                if (GrowthEnabled) GrowAfterActual(entry);
                processedReasons |= entry.Motion.Reasons;
                ConsumeInvalidation(entry, change);
                if (entry.Segment.Generation == entry.Generation)
                {
                    CertifySegment(entry);
                }
                else
                {
                    entry.Segment = default;
                }
            }

            pending.Clear();
            dirty.Clear();
            if (!observerFrameOpen)
            {
                CommitBodyPublication();
            }
            else
            {
                // 成功完成本次全部空间/Body处理后才累计；LastPredictionReasons保持最后一次Flush口径。
                TransactionPredictionReasons |= processedReasons | LastPredictionReasons;
            }
        }

        private static bool Finite(float value) => !float.IsNaN(value) && !float.IsInfinity(value);
        private static bool ValidBounds(Bounds bounds)
        {
            Vector3 min = bounds.min, max = bounds.max, extents = bounds.extents;
            return Finite(extents.x) && Finite(extents.y) && Finite(extents.z) && extents.x >= 0 && extents.y >= 0 && extents.z >= 0 && Finite(min.x) && Finite(min.y) && Finite(min.z) && Finite(max.x) && Finite(max.y) && Finite(max.z) && min.x <= max.x && min.y <= max.y && min.z <= max.z;
        }

        private bool Contains(Bounds outer, Bounds inner)
        {
            TotalFullContainsChecks++;
            Vector3 a = outer.min, b = outer.max, c = inner.min, d = inner.max;
            return a.x <= c.x && a.y <= c.y && a.z <= c.z && b.x >= d.x && b.y >= d.y && b.z >= d.z;
        }

        private static CellRange Range(Bounds bounds, float width)
        {
            if (!ValidBounds(bounds))
            {
                return default;
            }

            Vector3 min = bounds.min, max = bounds.max;
            double minX = Math.Floor((double)min.x / width);
            double maxX = Math.Floor((double)max.x / width);
            double minZ = Math.Floor((double)min.z / width);
            double maxZ = Math.Floor((double)max.z / width);
            if (minX < int.MinValue || maxX > int.MaxValue || minZ < int.MinValue || maxZ > int.MaxValue)
            {
                return default;
            }

            return new CellRange((int)minX, (int)maxX, (int)minZ, (int)maxZ);
        }

        private static bool Shrunk(Bounds previous, Bounds current)
        {
            Vector3 a = previous.extents, b = current.extents;
            return b.x < a.x || b.z < a.z;
        }

        private Bounds MakeFat(Bounds body)
        {
            Bounds fat = body;
            fat.Expand(2f * fatMargin);
            return ValidBounds(fat) && Contains(fat, body) ? fat : body;
        }

        /// <summary>只有真实缩小且新松散覆盖跨过降级阈值才在旧fat内重打包。</summary>
        private bool CanDemote(Entry entry)
        {
            if (entry.Layer <= FineLayer)
            {
                return false;
            }

            Bounds fat = MakeFat(entry.Body);
            return Range(fat, fineCell).Fits(fineDemoteCells) || entry.Layer == LargeLayer && Range(fat, coarseCell).Fits(coarseDemoteCells);
        }

        /// <summary>根据新松散区域选择唯一层；原层不变时仅增删覆盖格差集。</summary>
        private void Reindex(Entry entry, Bounds fat)
        {
            // 先验证版本可前进；溢出不能允许几何缓存复活或在修改Fat/桶后才拒绝。
            long nextFatRevision = checked(entry.FatRevision + 1);
            LastReindexedCount++;
            TotalSpatialReindexes++;
            CellRange fine = Range(fat, fineCell);
            CellRange coarse = Range(fat, coarseCell);
            int oldLayer = entry.Layer;
            // 已升层的对象必须达到更低覆盖格数才能降层；未升层对象允许较高阈值。
            int fineLimit = oldLayer == CoarseLayer || oldLayer == LargeLayer ? fineDemoteCells : finePromoteCells;
            int coarseLimit = oldLayer == LargeLayer ? coarseDemoteCells : coarsePromoteCells;
            int layer = fine.Fits(fineLimit) ? FineLayer : coarse.Fits(coarseLimit) ? CoarseLayer : LargeLayer;
            CellRange range = layer == FineLayer ? fine : coarse;
            if (oldLayer != layer)
            {
                RemoveIndex(entry);
                entry.Layer = layer;
                if (layer == FineLayer)
                {
                    FineCount++;
                }
                else if (layer == CoarseLayer)
                {
                    CoarseCount++;
                }
                else
                {
                    entry.LargeSlot = large.Count;
                    large.Add(entry);
                }
            }

            if (layer != LargeLayer)
            {
                removedCells.Clear();
                foreach (CellKey key in entry.Members.Keys)
                {
                    if (!range.Contains(key))
                    {
                        removedCells.Add(key);
                    }
                }

                foreach (CellKey key in removedCells)
                {
                    RemoveCell(entry, key);
                }

                for (long z = range.MinZ; z <= range.MaxZ; z++)
                {
                    for (long x = range.MinX; x <= range.MaxX; x++)
                    {
                        var key = new CellKey(layer, (int)x, (int)z);
                        if (!entry.Members.ContainsKey(key))
                        {
                            AddCell(entry, key);
                        }
                    }
                }
            }

            entry.Fat = fat;
            entry.FatRevision = nextFatRevision;
            if (entry.Layer == LargeLayer)
            {
                observerJournal?.MarkLargeDirty(ObserverKey(entry));
            }
        }

        private void AddCell(Entry entry, CellKey key)
        {
            if (!buckets.TryGetValue(key, out var bucket))
            {
                bucket = freeBuckets.Count > 0 ? freeBuckets.Pop() : new List<Entry>();
                buckets.Add(key, bucket);
            }

            entry.Members.Add(key, bucket.Count);
            bucket.Add(entry);
            observerJournal?.Add(ObserverKey(key), ObserverKey(entry));
            LastBucketAdds++;
        }

        private void RemoveCell(Entry entry, CellKey key)
        {
            List<Entry> bucket = buckets[key];
            int index = entry.Members[key];
            int lastIndex = bucket.Count - 1;
            // 交换尾元素 O(1) 删除，别忘了更新被移动成员的反向位置（包括自己恰在尾部）。
            Entry moved = bucket[lastIndex];
            bucket[index] = moved;
            moved.Members[key] = index;
            bucket.RemoveAt(lastIndex);
            entry.Members.Remove(key);
            observerJournal?.Remove(ObserverKey(key), ObserverKey(entry));
            LastBucketRemoves++;
            if (bucket.Count == 0)
            {
                buckets.Remove(key);
                freeBuckets.Push(bucket);
            }
        }

        private void RemoveIndex(Entry entry)
        {
            if (entry.Layer == LargeLayer)
            {
                observerJournal?.MarkLargeDirty(ObserverKey(entry));
                int lastIndex = large.Count - 1;
                Entry moved = large[lastIndex];
                large[entry.LargeSlot] = moved;
                moved.LargeSlot = entry.LargeSlot;
                large.RemoveAt(lastIndex);
                entry.LargeSlot = -1;
            }
            else if (entry.Layer >= 0)
            {
                if (entry.Layer == FineLayer)
                {
                    FineCount--;
                }
                else
                {
                    CoarseCount--;
                }

                removedCells.Clear();
                foreach (CellKey key in entry.Members.Keys)
                {
                    removedCells.Add(key);
                }

                foreach (CellKey key in removedCells)
                {
                    RemoveCell(entry, key);
                }
            }

            entry.Layer = -1;
        }

        private void RemoveActive(Entry entry)
        {
            int lastIndex = activeEntries.Count - 1;
            Entry moved = activeEntries[lastIndex];
            activeEntries[entry.ActiveSlot] = moved;
            moved.ActiveSlot = entry.ActiveSlot;
            activeEntries.RemoveAt(lastIndex);
            entry.ActiveSlot = -1;
        }

        /// <summary>查询已经发布的索引。活动槽的真实XYZ边界与查询相交才返回。</summary>
        public void Query(Bounds volume, List<int> results)
        {
            if (results == null)
            {
                throw new ArgumentNullException(nameof(results));
            }

            if (!ValidBounds(volume))
            {
                throw new ArgumentException("Query Bounds must be finite and nonnegative.", nameof(volume));
            }

            results.Clear();
            if (epoch == int.MaxValue)
            {
                foreach (Entry entry in activeEntries)
                {
                    entry.Stamp = 0;
                }

                epoch = 0;
            }

            epoch++;
            CellRange fine = Range(volume, fineCell);
            CellRange coarse = Range(volume, coarseCell);
            long visitLimit = Math.Max(64L, 2L * buckets.Count);
            if (!fine.Fits(visitLimit) || !coarse.Fits(visitLimit))
            {
                foreach (Entry entry in activeEntries)
                {
                    Visit(entry, volume, results);
                }

                return;
            }

            Search(FineLayer, fine, volume, results);
            Search(CoarseLayer, coarse, volume, results);
            foreach (Entry entry in large)
            {
                Visit(entry, volume, results);
            }
        }

        private void Search(int layer, CellRange range, Bounds volume, List<int> results)
        {
            for (long z = range.MinZ; z <= range.MaxZ; z++)
            {
                for (long x = range.MinX; x <= range.MaxX; x++)
                {
                    if (buckets.TryGetValue(new CellKey(layer, (int)x, (int)z), out var bucket))
                    {
                        foreach (Entry entry in bucket)
                        {
                            Visit(entry, volume, results);
                        }
                    }
                }
            }
        }

        // 每个实体最多精判一次；格子/Fat 只是索引保守粗筛，不能代替实际三维 Bounds。
        private void Visit(Entry entry, Bounds volume, List<int> results)
        {
            if (entry.Stamp == epoch)
            {
                return;
            }

            entry.Stamp = epoch;
            if (entry.Body.Intersects(volume))
            {
                results.Add(entry.Slot);
            }
        }

        /// <summary>
        /// 粗略展示用：查询XZ覆盖登记格内的所有成员，不做真实Body相交判定。
        /// 大实体用相同粗格量化范围做虚拟成员相交；此API不改变精确Query契约。
        /// </summary>
        public void QueryBucketMembers(Bounds volume, List<int> results)
        {
            if (results == null)
            {
                throw new ArgumentNullException(nameof(results));
            }

            if (!ValidBounds(volume))
            {
                throw new ArgumentException("Query Bounds must be finite and nonnegative.", nameof(volume));
            }

            results.Clear();
            if (epoch == int.MaxValue)
            {
                foreach (Entry entry in activeEntries)
                {
                    entry.Stamp = 0;
                }

                epoch = 0;
            }

            epoch++;
            CellRange fine = Range(volume, fineCell);
            CellRange coarse = Range(volume, coarseCell);
            long visitLimit = Math.Max(64L, 2L * buckets.Count);
            if (!fine.Fits(visitLimit) || !coarse.Fits(visitLimit))
            {
                // 不枚举巨大区间，仍比较量化登记范围，而非实际Body或无条件全体。
                foreach (Entry entry in activeEntries)
                {
                    float width = entry.Layer == FineLayer ? fineCell : coarseCell;
                    if (BucketRangesOverlap(entry.Fat, volume, width))
                    {
                        VisitBucket(entry, results);
                    }
                }

                return;
            }

            SearchBuckets(FineLayer, fine, results);
            SearchBuckets(CoarseLayer, coarse, results);
            foreach (Entry entry in large)
            {
                if (BucketRangesOverlap(entry.Fat, volume, coarseCell))
                {
                    VisitBucket(entry, results);
                }
            }
        }

        private static bool BucketRangesOverlap(Bounds first, Bounds second, float width)
        {
            Vector3 a = first.min, b = first.max, c = second.min, d = second.max;
            // 使用double量化以处理超出int格索引的有限大对象。
            return Math.Floor((double)a.x / width) <= Math.Floor((double)d.x / width) && Math.Floor((double)b.x / width) >= Math.Floor((double)c.x / width) && Math.Floor((double)a.z / width) <= Math.Floor((double)d.z / width) && Math.Floor((double)b.z / width) >= Math.Floor((double)c.z / width);
        }

        private void SearchBuckets(int layer, CellRange range, List<int> results)
        {
            for (long z = range.MinZ; z <= range.MaxZ; z++)
            {
                for (long x = range.MinX; x <= range.MaxX; x++)
                {
                    if (buckets.TryGetValue(new CellKey(layer, (int)x, (int)z), out var bucket))
                    {
                        foreach (Entry entry in bucket)
                        {
                            VisitBucket(entry, results);
                        }
                    }
                }
            }
        }

        private void VisitBucket(Entry entry, List<int> results)
        {
            if (entry.Stamp == epoch)
            {
                return;
            }

            entry.Stamp = epoch;
            results.Add(entry.Slot);
        }

        public void Build(Bounds[] bodies) => Build(bodies, null);
        public void Update(Bounds[] updated) => Update(updated, null);
        /// <summary>兼容旧快照 API：重置索引并扫描全部槽，不属于直接增量性能路径。</summary>
        public void Build(Bounds[] bodies, bool[] active)
        {
            ValidateSnapshot(bodies, active);
            ResetEvents();
            snapshotLength = bodies.Length;
            Update(bodies, active);
        }

        /// <summary>清空本世界索引、墓碑及统计；随后可按权威代次登记初始存活槽。</summary>
        public void ResetEvents()
        {
            ResetObserverTracking();
            ResetCertifiedCounters();
            ResetPresentation();
            ResetDual();
            ResetFixedPlanCounters();
            entries.Clear();
            pending.Clear();
            dirty.Clear();
            activeEntries.Clear();
            buckets.Clear();
            freeBuckets.Clear();
            large.Clear();
            FineCount = CoarseCount = epoch = 0;
            RejectedEvents = 0;
            snapshotLength = -1;
            LastDirtyCount = LastReindexedCount = LastBucketAdds = LastBucketRemoves = LastSnapshotScanned = 0;
        }

        /// <summary>兼容旧快照 API：发现差分后仍走相同事件管道，但发现过程为O(N)。</summary>
        public void Update(Bounds[] updated, bool[] active)
        {
            ValidateSnapshot(updated, active);
            if (snapshotLength != updated.Length)
            {
                throw new ArgumentException("Snapshot size differs from Build.", nameof(updated));
            }

            if (PendingCount != 0)
            {
                throw new InvalidOperationException("Flush direct events before applying a snapshot.");
            }

            for (int slot = 0; slot < updated.Length; slot++)
            {
                bool alive = active == null || active[slot];
                if (!entries.TryGetValue(slot, out var entry))
                {
                    if (alive)
                    {
                        QueueUpsert(slot, 1, updated[slot]);
                    }

                    continue;
                }

                if (alive && !entry.Alive)
                {
                    QueueUpsert(slot, checked(entry.Generation + 1), updated[slot]);
                }
                else if (!alive && entry.Alive)
                {
                    QueueRemove(slot, entry.Generation);
                }
                else if (alive && !entry.Body.Equals(updated[slot]))
                {
                    QueueUpsert(slot, entry.Generation, updated[slot]);
                }
            }

            FlushDirty();
            LastSnapshotScanned = updated.Length;
        }

        private static void ValidateSnapshot(Bounds[] bodies, bool[] active)
        {
            if (bodies == null || active != null && active.Length != bodies.Length)
            {
                throw new ArgumentException("Bounds and activity snapshots must have the same length.");
            }

            for (int slot = 0; slot < bodies.Length; slot++)
            {
                if ((active == null || active[slot]) && !ValidBounds(bodies[slot]))
                {
                    throw new ArgumentException("Active snapshot Bounds must be finite and nonnegative.", nameof(bodies));
                }
            }
        }
    }
}
