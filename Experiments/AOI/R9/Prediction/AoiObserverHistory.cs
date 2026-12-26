using System;
using System.Collections.Generic;

namespace AOITest
{
    /// <summary>固定世界坐标格键，细层和粗层独立命名空间。</summary>
    public readonly struct ObserverCellKey : IEquatable<ObserverCellKey>
    {
        public readonly int Layer, X, Z;
        public ObserverCellKey(int layer, int x, int z)
        {
            if (layer < 0 || layer > 1)
            {
                throw new ArgumentOutOfRangeException(nameof(layer));
            }

            Layer = layer;
            X = x;
            Z = z;
        }

        public bool Equals(ObserverCellKey other) => Layer == other.Layer && X == other.X && Z == other.Z;
        public override bool Equals(object obj) => obj is ObserverCellKey other && Equals(other);
        public override int GetHashCode() => unchecked((Layer * 397 ^ X) * 397 ^ Z);
    }

    /// <summary>生命周期身份，目录槽可复用但新旧代次必须独立。</summary>
    public readonly struct ObserverEntityKey : IEquatable<ObserverEntityKey>
    {
        public readonly int Slot;
        public readonly long Generation;
        public ObserverEntityKey(int slot, long generation)
        {
            if (slot < 0 || generation <= 0)
            {
                throw new ArgumentOutOfRangeException(nameof(generation));
            }

            Slot = slot;
            Generation = generation;
        }

        public bool Equals(ObserverEntityKey other) => Slot == other.Slot && Generation == other.Generation;
        public override bool Equals(object obj) => obj is ObserverEntityKey other && Equals(other);
        public override int GetHashCode() => unchecked(Slot * 397 ^ Generation.GetHashCode());
    }

    /// <summary>同一帧内一个身份的最终AOI区域变化。</summary>
    public readonly struct AoiZoneChange
    {
        public readonly ObserverEntityKey Entity;
        public readonly int Before, After;
        public AoiZoneChange(ObserverEntityKey entity, int before, int after)
        {
            Entity = entity;
            Before = before;
            After = after;
        }
    }

    /// <summary>同一帧内一个身份的最终表现资格变化；不代表资源已加载。</summary>
    public readonly struct AoiVisibilityChange
    {
        public readonly ObserverEntityKey Entity;
        public readonly bool Before, After;
        public AoiVisibilityChange(ObserverEntityKey entity, bool before, bool after)
        {
            Entity = entity;
            Before = before;
            After = after;
        }
    }

    /// <summary>索引独占可复用的帧缓冲；只有结束所有旧快照读取后才能复用。</summary>
    internal sealed class AoiMembershipStorage
    {
        private const int MaxPooledCells = 2048;
        private const int MaxRetainedMembers = 1024;
        internal readonly Dictionary<ObserverCellKey, Dictionary<ObserverEntityKey, int>> Changes = new Dictionary<ObserverCellKey, Dictionary<ObserverEntityKey, int>>();
        internal readonly HashSet<ObserverEntityKey> BodyDirty = new HashSet<ObserverEntityKey>();
        internal readonly HashSet<ObserverEntityKey> LargeDirty = new HashSet<ObserverEntityKey>();
        private readonly Stack<Dictionary<ObserverEntityKey, int>> free = new Stack<Dictionary<ObserverEntityKey, int>>();
        private long publication;
        private bool published;

        internal long Publish()
        {
            publication = checked(publication + 1);
            published = true;
            return publication;
        }

        internal bool IsPublished(long token) => published && publication == token;
        internal void Invalidate() => published = false;

        internal Dictionary<ObserverEntityKey, int> Rent()
        {
            return free.Count == 0 ? new Dictionary<ObserverEntityKey, int>() : free.Pop();
        }

        internal void Return(Dictionary<ObserverEntityKey, int> members)
        {
            if (free.Count < MaxPooledCells && members.EnsureCapacity(0) <= MaxRetainedMembers)
            {
                members.Clear();
                free.Push(members);
            }
        }

        internal void Reset()
        {
            Invalidate();
            foreach (var members in Changes.Values)
            {
                Return(members);
            }

            Changes.Clear();
            BodyDirty.Clear();
            LargeDirty.Clear();
        }
    }

    /// <summary>收集已经发生的世界索引成员变化，抵消同帧反向操作，封存后不再写入。</summary>
    public sealed class AoiMembershipJournal
    {
        private long previousVersion;
        private readonly AoiMembershipStorage storage;
        private bool captureBodyDirty;
        private Dictionary<ObserverCellKey, Dictionary<ObserverEntityKey, int>> Changes => storage.Changes;

        private bool sealedFrame;
        public AoiMembershipJournal(long previousVersion) : this(previousVersion, new AoiMembershipStorage(), true)
        {
        }

        internal AoiMembershipJournal(long previousVersion, AoiMembershipStorage storage, bool captureBodyDirty)
        {
            if (previousVersion < 0)
            {
                throw new ArgumentOutOfRangeException(nameof(previousVersion));
            }

            this.storage = storage;
            Restart(previousVersion, captureBodyDirty);
        }

        // 仅索引内部持有的日志可重启；公开独立构造日志的Seal依旧不可重复。
        internal void Restart(long previousVersion, bool captureBodyDirty)
        {
            this.previousVersion = previousVersion;
            this.captureBodyDirty = captureBodyDirty;
            sealedFrame = false;
        }

        public void Add(ObserverCellKey cell, ObserverEntityKey entity) => Record(cell, entity, 1);
        public void Remove(ObserverCellKey cell, ObserverEntityKey entity) => Record(cell, entity, -1);
        private void Record(ObserverCellKey cell, ObserverEntityKey entity, int direction)
        {
            RequireOpen(entity);
            if (!Changes.TryGetValue(cell, out var members))
            {
                members = storage.Rent();
                Changes.Add(cell, members);
            }

            if (members.TryGetValue(entity, out int existing) && existing != direction)
            {
                members.Remove(entity);
                if (members.Count == 0)
                {
                    Changes.Remove(cell);
                    storage.Return(members);
                }
            }
            else
            {
                members[entity] = direction;
            }
        }

        private void RequireOpen(ObserverEntityKey entity)
        {
            if (sealedFrame)
            {
                throw new InvalidOperationException("Frame is already sealed.");
            }

            if (entity.Generation <= 0)
            {
                throw new ArgumentException("Invalid entity identity.", nameof(entity));
            }
        }

        /// <summary>记录真实Body已变化或生死换代；即使松散区成员不变也应记录。</summary>
        public void MarkBodyDirty(ObserverEntityKey entity)
        {
            RequireOpen(entity);
            if (captureBodyDirty)
            {
                storage.BodyDirty.Add(entity);
            }
        }

        /// <summary>记录Large层登记范围或身份变化；不包括Fat内未变的普通Body移动。</summary>
        public void MarkLargeDirty(ObserverEntityKey entity)
        {
            RequireOpen(entity);
            storage.LargeDirty.Add(entity);
        }

        /// <summary>封存后所有观察者只读本帧；后续世界变化必须使用新日志。</summary>
        public AoiMembershipFrame Seal(long version)
        {
            if (sealedFrame || version != checked(previousVersion + 1))
            {
                throw new InvalidOperationException("Frame must be sealed exactly once with the next version.");
            }

            sealedFrame = true;
            return new AoiMembershipFrame(previousVersion, version, storage, true, captureBodyDirty);
        }
    }

    /// <summary>世界成员已从PreviousVersion变为Version的净差分；实际桶快照由索引提供。</summary>
    public readonly struct AoiMembershipFrame
    {
        public long PreviousVersion { get; }
        public long Version { get; }

        private readonly AoiMembershipStorage storage;
        private readonly long publication;
        internal bool IsValid => storage != null && storage.IsPublished(publication);
        internal bool Matches(AoiMembershipFrame other) => IsValid && ReferenceEquals(storage, other.storage) && publication == other.publication;
        public bool HasCompleteDeltas { get; }
        public bool HasCompleteBodyDirty { get; }
        internal int ChangedCellCount => storage.Changes.Count;
        internal int BodyDirtyCount => storage.BodyDirty.Count;
        internal Dictionary<ObserverCellKey, Dictionary<ObserverEntityKey, int>>.KeyCollection ChangedCells => storage.Changes.Keys;
        internal HashSet<ObserverEntityKey> BodyDirty => storage.BodyDirty;
        internal HashSet<ObserverEntityKey> LargeDirty => storage.LargeDirty;

        internal AoiMembershipFrame(long previousVersion, long version, AoiMembershipStorage storage, bool hasCompleteDeltas, bool hasCompleteBodyDirty)
        {
            PreviousVersion = previousVersion;
            Version = version;
            this.storage = storage;
            publication = storage.Publish();
            HasCompleteDeltas = hasCompleteDeltas;
            HasCompleteBodyDirty = hasCompleteBodyDirty;
        }


        internal bool IsBodyDirty(ObserverEntityKey entity) => storage.BodyDirty.Contains(entity);
        internal Dictionary<ObserverEntityKey, int> CellDelta(ObserverCellKey cell) => storage.Changes.TryGetValue(cell, out var result) ? result : null;
    }

    /// <summary>
    /// 每个观察者持有独立的格历史和命中计数，一次事务聚合两个band。
    /// 不持有GO、资源租约或实体数据。仅在索引的同一已发布快照上同步主线程调用。
    /// </summary>
    public sealed class AoiObserverHistory
    {
        /// <summary>同一身份在两个粗查询区域中的命中计数。</summary>
        private readonly struct Counts
        {
            public readonly int Inside, Outer;
            public Counts(int inside, int outer)
            {
                Inside = inside;
                Outer = outer;
            }

            public int Zone => Inside > 0 ? 2 : Outer > 0 ? 1 : 0;
        }

        private HashSet<ObserverCellKey> insideCells = new HashSet<ObserverCellKey>();
        private HashSet<ObserverCellKey> outerCells = new HashSet<ObserverCellKey>();
        private HashSet<ObserverCellKey> nextInsideCells = new HashSet<ObserverCellKey>();
        private HashSet<ObserverCellKey> nextOuterCells = new HashSet<ObserverCellKey>();
        private HashSet<ObserverEntityKey> largeInside = new HashSet<ObserverEntityKey>();
        private HashSet<ObserverEntityKey> largeOuter = new HashSet<ObserverEntityKey>();
        private HashSet<ObserverEntityKey> nextLargeInside = new HashSet<ObserverEntityKey>();
        private HashSet<ObserverEntityKey> nextLargeOuter = new HashSet<ObserverEntityKey>();
        private readonly Dictionary<ObserverEntityKey, Counts> counts = new Dictionary<ObserverEntityKey, Counts>();
        private readonly Dictionary<ObserverEntityKey, Counts> deltas = new Dictionary<ObserverEntityKey, Counts>();
        private readonly HashSet<ObserverEntityKey> insideEntities = new HashSet<ObserverEntityKey>();
        private readonly HashSet<ObserverEntityKey> visible = new HashSet<ObserverEntityKey>();
        private readonly HashSet<ObserverEntityKey> exactCandidates = new HashSet<ObserverEntityKey>();
        private List<AoiZoneChange> zoneChanges = new List<AoiZoneChange>();
        private List<AoiZoneChange> stagedZones = new List<AoiZoneChange>();
        private List<AoiVisibilityChange> visibilityChanges = new List<AoiVisibilityChange>();
        private List<AoiVisibilityChange> stagedVisibility = new List<AoiVisibilityChange>();
        private bool previousPrecise;
        public long Version { get; private set; } = -1;
        // 结果和Inside集合由本对象持有，调用方在下一次Advance前同步消费。
        public IReadOnlyList<AoiZoneChange> ZoneChanges => zoneChanges;
        public IReadOnlyCollection<ObserverEntityKey> InsideEntities => insideEntities;
        public IReadOnlyList<AoiVisibilityChange> VisibilityChanges => visibilityChanges;
        public int BucketScans { get; private set; }
        public int BucketMemberVisits { get; private set; }
        public int RetainedDeltaVisits { get; private set; }
        public int EnteredCells { get; private set; }
        public int ExitedCells { get; private set; }
        public int RetainedCells { get; private set; }
        public int ExactTests { get; private set; }
        public int TouchedEntities { get; private set; }
        public bool Rebuilt { get; private set; }

        public int GetZone(ObserverEntityKey entity) => Current(entity).Zone;
        public int InsideCount(ObserverEntityKey entity) => Current(entity).Inside;
        public int OuterCount(ObserverEntityKey entity) => Current(entity).Outer;
        public bool IsVisible(ObserverEntityKey entity) => visible.Contains(entity);
        /// <summary>
        /// outer包含inside，currentBucket读取frame.Version的已发布唯一成员快照。
        /// 未连续消费旧版本则全量重建；精确模式只判定当前Inside身份。
        /// 不发布中间状态；输入或精判失败时保留上一次已发布状态。
        /// </summary>
        public void Advance(AoiMembershipFrame frame, IEnumerable<ObserverCellKey> insideCells, IEnumerable<ObserverCellKey> outerCells, Func<ObserverCellKey, IReadOnlyList<ObserverEntityKey>> currentBucket, IEnumerable<ObserverEntityKey> largeInside, IEnumerable<ObserverEntityKey> largeOuter, bool precise, bool cameraChanged, Func<ObserverEntityKey, bool> intersectsFrustum)
        {
            AdvanceWithKnownView(frame, insideCells, outerCells, currentBucket, largeInside, largeOuter, precise, cameraChanged, intersectsFrustum, false);
        }

        /// <summary>真实索引适配器已验证同量化格范围时可重用历史格集合，不暴露给一般调用方。</summary>
        internal void AdvanceWithKnownView(AoiMembershipFrame frame, IEnumerable<ObserverCellKey> insideCells, IEnumerable<ObserverCellKey> outerCells, Func<ObserverCellKey, IReadOnlyList<ObserverEntityKey>> currentBucket, IEnumerable<ObserverEntityKey> largeInside, IEnumerable<ObserverEntityKey> largeOuter, bool precise, bool cameraChanged, Func<ObserverEntityKey, bool> intersectsFrustum, bool sameCells)
        {
            if (currentBucket == null || precise && intersectsFrustum == null)
            {
                throw new ArgumentNullException(nameof(frame));
            }

            if (!frame.IsValid || frame.Version <= Version)
            {
                throw new InvalidOperationException("Cannot consume an old or duplicate frame.");
            }

            sameCells = sameCells && frame.HasCompleteDeltas && Version == frame.PreviousVersion;
            if (!sameCells)
            {
                PrepareSet(nextInsideCells, insideCells);
                PrepareSet(nextOuterCells, outerCells);
            }

            PrepareSet(nextLargeInside, largeInside);
            PrepareSet(nextLargeOuter, largeOuter);
            if ((!sameCells && !nextInsideCells.IsSubsetOf(nextOuterCells)) || !nextLargeInside.IsSubsetOf(nextLargeOuter))
            {
                throw new ArgumentException("Outer must contain Inside.");
            }

            BucketScans = BucketMemberVisits = RetainedDeltaVisits = EnteredCells = ExitedCells = RetainedCells = ExactTests = TouchedEntities = 0;
            Rebuilt = !frame.HasCompleteDeltas || Version != frame.PreviousVersion;
            deltas.Clear();
            stagedZones.Clear();
            stagedVisibility.Clear();
            exactCandidates.Clear();
            if (Rebuilt)
            {
                // 版本不连续时旧日志不足；以当前完整快照重新建立计数，仍与上一已发布状态比较。
                foreach (var pair in counts)
                {
                    Accumulate(pair.Key, -pair.Value.Inside, -pair.Value.Outer);
                }

                RebuildBand(nextInsideCells, nextLargeInside, true, currentBucket);
                RebuildBand(nextOuterCells, nextLargeOuter, false, currentBucket);
            }
            else
            {
                UpdateBand(frame, this.insideCells, sameCells ? this.insideCells : nextInsideCells, this.largeInside, nextLargeInside, true, currentBucket);
                UpdateBand(frame, this.outerCells, sameCells ? this.outerCells : nextOuterCells, this.largeOuter, nextLargeOuter, false, currentBucket);
            }

            // 所有差分已汇总；先验证再改写，避免A→B同帧造成中间退出/进入。
            foreach (var pair in deltas)
            {
                Counts before = Current(pair.Key);
                Counts after = Next(pair.Key);
                if (after.Inside < 0 || after.Outer < after.Inside)
                {
                    throw new InvalidOperationException("Membership snapshot/delta mismatch.");
                }

                if (before.Zone != after.Zone)
                {
                    stagedZones.Add(new AoiZoneChange(pair.Key, before.Zone, after.Zone));
                    if (after.Inside > 0)
                    {
                        exactCandidates.Add(pair.Key);
                    }
                    else if (visible.Contains(pair.Key))
                    {
                        stagedVisibility.Add(new AoiVisibilityChange(pair.Key, true, false));
                    }
                }
            }

            if (Rebuilt || previousPrecise != precise || precise && (cameraChanged || !frame.HasCompleteBodyDirty))
            {
                // 已有Inside与刚进入Inside互不重合，完整精判直接遍历，避免把全部当前Inside再写入HashSet。
                foreach (ObserverEntityKey entity in insideEntities)
                {
                    if (!deltas.ContainsKey(entity) || Next(entity).Inside > 0)
                    {
                        StageVisibility(entity, precise, intersectsFrustum);
                    }
                }
            }
            else if (precise)
            {
                // 大量远处BodyDirty时，按当前Inside集合探测HashSet，避免扫描全部远处实体。
                if (frame.BodyDirtyCount > insideEntities.Count)
                {
                    foreach (ObserverEntityKey entity in insideEntities)
                    {
                        if (frame.IsBodyDirty(entity) && Next(entity).Inside > 0)
                        {
                            exactCandidates.Add(entity);
                        }
                    }
                }
                else
                {
                    foreach (ObserverEntityKey entity in frame.BodyDirty)
                    {
                        if (Next(entity).Inside > 0)
                        {
                            exactCandidates.Add(entity);
                        }
                    }
                }
            }

            foreach (ObserverEntityKey entity in exactCandidates)
            {
                StageVisibility(entity, precise, intersectsFrustum);
            }

            Publish(frame.Version, precise, sameCells);
        }

        private void StageVisibility(ObserverEntityKey entity, bool precise, Func<ObserverEntityKey, bool> intersectsFrustum)
        {
            bool after = true;
            if (precise)
            {
                ExactTests++;
                after = intersectsFrustum(entity);
            }

            bool before = visible.Contains(entity);
            if (before != after)
            {
                stagedVisibility.Add(new AoiVisibilityChange(entity, before, after));
            }
        }

        private static void PrepareSet<T>(HashSet<T> target, IEnumerable<T> source)
        {
            target.Clear();
            if (source != null)
            {
                target.UnionWith(source);
            }
        }

        private void Accumulate(ObserverEntityKey entity, int inside, int outer)
        {
            deltas.TryGetValue(entity, out var delta);
            deltas[entity] = new Counts(checked(delta.Inside + inside), checked(delta.Outer + outer));
        }

        private void AddBand(ObserverEntityKey entity, bool inner, int amount)
        {
            Accumulate(entity, inner ? amount : 0, inner ? 0 : amount);
        }

        private void ScanBucket(ObserverCellKey cell, bool inner, int direction, Func<ObserverCellKey, IReadOnlyList<ObserverEntityKey>> currentBucket)
        {
            BucketScans++;
            IReadOnlyList<ObserverEntityKey> members = currentBucket(cell);
            if (members == null)
            {
                return;
            }

            BucketMemberVisits += members.Count;
            for (int i = 0; i < members.Count; i++)
            {
                AddBand(members[i], inner, direction);
            }
        }

        private void ApplyDelta(AoiMembershipFrame frame, ObserverCellKey cell, bool inner, bool retained)
        {
            var changed = frame.CellDelta(cell);
            if (changed == null)
            {
                return;
            }

            if (retained)
            {
                RetainedDeltaVisits += changed.Count;
            }

            foreach (var pair in changed)
            {
                AddBand(pair.Key, inner, pair.Value);
            }
        }

        private void RebuildBand(HashSet<ObserverCellKey> next, HashSet<ObserverEntityKey> nextLarge, bool inner, Func<ObserverCellKey, IReadOnlyList<ObserverEntityKey>> currentBucket)
        {
            EnteredCells += next.Count;
            foreach (ObserverCellKey cell in next)
            {
                ScanBucket(cell, inner, 1, currentBucket);
            }

            foreach (ObserverEntityKey entity in nextLarge)
            {
                AddBand(entity, inner, 1);
            }
        }

        private void UpdateBand(AoiMembershipFrame frame, HashSet<ObserverCellKey> prior, HashSet<ObserverCellKey> next, HashSet<ObserverEntityKey> priorLarge, HashSet<ObserverEntityKey> nextLarge, bool inner, Func<ObserverCellKey, IReadOnlyList<ObserverEntityKey>> currentBucket)
        {
            // 在视域格数与全部脏格数中选择较少的一侧，远处大批变化不拖累静止观察者。
            bool filterByView = frame.ChangedCellCount > next.Count;
            if (ReferenceEquals(prior, next))
            {
                RetainedCells += prior.Count;
                if (filterByView)
                {
                    foreach (ObserverCellKey cell in prior)
                    {
                        ApplyDelta(frame, cell, inner, true);
                    }
                }
                else
                {
                    foreach (ObserverCellKey cell in frame.ChangedCells)
                    {
                        if (prior.Contains(cell))
                        {
                            ApplyDelta(frame, cell, inner, true);
                        }
                    }
                }
            }
            else
            {
                foreach (ObserverCellKey cell in next)
                {
                    if (prior.Contains(cell))
                    {
                        RetainedCells++;
                        if (filterByView)
                        {
                            ApplyDelta(frame, cell, inner, true);
                        }
                    }
                    else
                    {
                        EnteredCells++;
                        ScanBucket(cell, inner, 1, currentBucket);
                    }
                }

                foreach (ObserverCellKey cell in prior)
                {
                    if (!next.Contains(cell))
                    {
                        ExitedCells++;
                        // 当前快照是new；旧成员的负贡献等于-new+净差分。
                        ScanBucket(cell, inner, -1, currentBucket);
                        ApplyDelta(frame, cell, inner, false);
                    }
                }

                if (!filterByView)
                {
                    foreach (ObserverCellKey cell in frame.ChangedCells)
                    {
                        if (prior.Contains(cell) && next.Contains(cell))
                        {
                            // 保留格只消费本帧增删，绝不重新枚举整个桶。
                            ApplyDelta(frame, cell, inner, true);
                        }
                    }
                }
            }

            foreach (ObserverEntityKey entity in priorLarge)
            {
                if (!nextLarge.Contains(entity))
                {
                    AddBand(entity, inner, -1);
                }
            }

            foreach (ObserverEntityKey entity in nextLarge)
            {
                if (!priorLarge.Contains(entity))
                {
                    AddBand(entity, inner, 1);
                }
            }
        }

        private Counts Current(ObserverEntityKey entity) => counts.TryGetValue(entity, out var result) ? result : default;
        private Counts Next(ObserverEntityKey entity)
        {
            Counts current = Current(entity);
            deltas.TryGetValue(entity, out var change);
            return new Counts(checked(current.Inside + change.Inside), checked(current.Outer + change.Outer));
        }

        private void Publish(long version, bool precise, bool sameCells)
        {
            TouchedEntities = deltas.Count;
            foreach (var pair in deltas)
            {
                if (pair.Value.Inside == 0 && pair.Value.Outer == 0)
                {
                    continue;
                }

                Counts next = Next(pair.Key);
                if (next.Zone == 0)
                {
                    counts.Remove(pair.Key);
                    insideEntities.Remove(pair.Key);
                }
                else
                {
                    counts[pair.Key] = next;
                    if (next.Inside > 0)
                    {
                        insideEntities.Add(pair.Key);
                    }
                    else
                    {
                        insideEntities.Remove(pair.Key);
                    }
                }
            }

            foreach (AoiVisibilityChange change in stagedVisibility)
            {
                if (change.After)
                {
                    visible.Add(change.Entity);
                }
                else
                {
                    visible.Remove(change.Entity);
                }
            }

            Swap(ref zoneChanges, ref stagedZones);
            Swap(ref visibilityChanges, ref stagedVisibility);
            if (!sameCells)
            {
                Swap(ref insideCells, ref nextInsideCells);
                Swap(ref outerCells, ref nextOuterCells);
            }

            Swap(ref largeInside, ref nextLargeInside);
            Swap(ref largeOuter, ref nextLargeOuter);
            Version = version;
            previousPrecise = precise;
        }

        private static void Swap<T>(ref T left, ref T right)
        {
            T temp = left;
            left = right;
            right = temp;
        }
    }
}
