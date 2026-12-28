using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using WorldSpatial.V1.Contracts;
using WorldSpatial.V1.Geometry;
using WorldSpatial.V1.Ports;

[assembly: InternalsVisibleTo("WorldSpatial.A23")]
[assembly: InternalsVisibleTo("WorldSpatial.A24")]

namespace WorldSpatial.V1.Precision;

/// <summary>
/// 单写者精裁剪评估器：仅处理本观察者显式给出的局部候选，按完整格域证明给出快路，
/// 证明不足才按需构建/复用 B 做真实几何精判；缓存按观察者与实体隔离，版本或内容变化即失效。
/// 不维护全场 BodyDirty、不扫描世界、不修改粗区带或空间登记。
/// </summary>
public sealed class LocalPrecisionEvaluator
{
    private readonly Dictionary<(ObserverHandle Observer, EntityHandle Entity), CacheEntry> cache = new();
    private readonly Dictionary<int, long> latestObserverGeneration = new();
    private readonly Dictionary<int, long> latestEntityGeneration = new();
    private Dictionary<(ObserverHandle Observer, EntityHandle Entity), CacheEntry?>? readCacheBefore;
    private Dictionary<int, long?>? readObserverGenerationsBefore;
    private Dictionary<int, long?>? readEntityGenerationsBefore;
    private (long Evaluations, long Hits, long Misses, long Invalidations,
        long InsideProofs, long OutsideProofs, long ExactTests) readCountersBefore;
    private bool readingPrecision;
    private Dictionary<(ObserverHandle Observer, EntityHandle Entity), CacheEntry?>? transactionCacheBefore;
    private Dictionary<int, long?>? transactionObserverBefore;
    private Dictionary<int, long?>? transactionEntityBefore;
    private (long Evaluations, long Hits, long Misses, long Invalidations,
        long InsideProofs, long OutsideProofs, long ExactTests) transactionCountersBefore;
    private bool precisionTransactionActive;

    /// <summary>绑定本世界会话与粗格宽；非法标识或格宽抛出 ArgumentOutOfRangeException。</summary>
    public LocalPrecisionEvaluator(WorldSession owner, double cellWidth)
    {
        if (owner.WorldId <= 0 || owner.SessionId <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(owner));
        }
        if (!double.IsFinite(cellWidth) || cellWidth <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(cellWidth));
        }
        Owner = owner;
        CellWidth = cellWidth;
    }

    public WorldSession Owner { get; }
    public double CellWidth { get; }
    /// <summary>本评估器按需使用的 A05 几何提供者；普通证明路径不触碰它，显著路径才按实体修订取得 B。</summary>
    public OnDemandGeometry Geometry { get; } = new OnDemandGeometry();

    /// <summary>显式局部候选评估累计次数（含缓存命中）；未进入评估的无关实体不计数。</summary>
    public long EvaluationCount { get; private set; }
    /// <summary>同观察者、同实体、同视图/几何/覆盖版本复用缓存结果的次数。</summary>
    public long CacheHitCount { get; private set; }
    /// <summary>未命中缓存而重新证明或精判的次数。</summary>
    public long CacheMissCount { get; private set; }
    /// <summary>因版本/内容变化、世代更替或显式注销而淘汰的缓存条目累计数。</summary>
    public long CacheInvalidationCount { get; private set; }
    /// <summary>完整格域证明全内而直接可见的次数（不构建 B）。</summary>
    public long InsideProofCount { get; private set; }
    /// <summary>完整格域证明全外而直接不可见的次数（不构建 B）。</summary>
    public long OutsideProofCount { get; private set; }
    /// <summary>证明不足而调用真实几何精确判定的次数。</summary>
    public long ExactTestCount { get; private set; }
    /// <summary>动态 B 已物化累计次数；完整证明快路与静态几何不会增加。</summary>
    public long BodyBuildCount => Geometry.BodyBuildCount;
    /// <summary>当前保留的观察者×实体精判结果缓存条目数。</summary>
    public int CachedResultCount => cache.Count;
    /// <summary>本模块没有全场 BodyDirty 写入口，恒为 0。</summary>
    public long BodyDirtyWriteCount => 0;

    /// <summary>
    /// 评估动态候选的真实精裁剪：先做完整覆盖格域证明，全内/全外且证明完整则快路不构建 B；
    /// 否则按当前权威位姿与冷形状按需取得 B 并调用视域精确判定。缓存条件为同观察者/实体/视图版本、
    /// 同权威位姿与形状内容及同覆盖版本/内容；非法输入抛异常且不改变缓存与计数。
    /// </summary>
    public PrecisionResult EvaluateDynamic(
        ObserverHandle observer,
        EntityHandle entity,
        IPrecisionView view,
        PrecisionCoverage coverage,
        RealPose pose,
        ShapeConfig shape)
    {
        return EvaluateDynamic(observer, entity, view, coverage, pose, shape, false);
    }

    /// <summary>宿主精判临时读取只恢复本次实际改动的缓存、世代水位、计数与 B，不改变真实返回结论。</summary>
    internal PrecisionResult EvaluateDynamic(ObserverHandle observer, EntityHandle entity, IPrecisionView view,
        PrecisionCoverage coverage, RealPose pose, ShapeConfig shape, bool temporary)
    {
        BeginPrecisionRead();
        bool completed = false;
        try
        {
            PrecisionResult result = EvaluateDynamicCore(observer, entity, view, coverage, pose, shape);
            completed = true;
            return result;
        }
        finally
        {
            EndPrecisionRead(completed && !temporary);
        }
    }

    private PrecisionResult EvaluateDynamicCore(ObserverHandle observer, EntityHandle entity, IPrecisionView view,
        PrecisionCoverage coverage, RealPose pose, ShapeConfig shape)
    {
        if (view is null) throw new ArgumentNullException(nameof(view));
        if (coverage is null) throw new ArgumentNullException(nameof(coverage));
        ValidateObserver(observer);
        ValidateEntity(entity);
        if (!ShapeGeometry.IsValidPose(pose) || pose.Owner != entity)
        {
            throw new ArgumentOutOfRangeException(nameof(pose));
        }
        if (!ShapeGeometry.IsValidShape(shape))
        {
            throw new ArgumentOutOfRangeException(nameof(shape));
        }
        if (view.Version < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(view));
        }
        ObserveGenerations(observer, entity);
        EvaluationCount++;
        (ObserverHandle Observer, EntityHandle Entity) key = (observer, entity);
        if (cache.TryGetValue(key, out CacheEntry? existing))
        {
            if (MatchesDynamic(existing, view, coverage, pose, shape))
            {
                CacheHitCount++;
                return new PrecisionResult(existing.Verdict, existing.Decision, true, false);
            }
            RecordCacheBefore(key);
            cache.Remove(key);
            CacheInvalidationCount++;
        }
        CacheMissCount++;
        PrecisionDecision decision;
        bool isVisible;
        bool bodyBuilt = false;
        PrecisionProof proof = ComputeProof(view, coverage);
        if (proof == PrecisionProof.Inside)
        {
            decision = PrecisionDecision.FullInsideProof;
            isVisible = true;
            InsideProofCount++;
        }
        else if (proof == PrecisionProof.Outside)
        {
            decision = PrecisionDecision.FullOutsideProof;
            isVisible = false;
            OutsideProofCount++;
        }
        else
        {
            decision = PrecisionDecision.ExactGeometry;
            ExactTestCount++;
            long buildsBefore = Geometry.BodyBuildCount;
            BodyGeometry body = Geometry.GetBody(pose, shape);
            bodyBuilt = Geometry.BodyBuildCount > buildsBefore;
            isVisible = view.Intersects(body);
        }
        PrecisionVerdict verdict = isVisible ? PrecisionVerdict.Visible : PrecisionVerdict.Outside;
        RecordCacheBefore(key);
        cache.Add(key, CacheEntry.CreateDynamic(view.Version, coverage, pose, shape, verdict, decision));
        return new PrecisionResult(verdict, decision, false, bodyBuilt);
    }

    /// <summary>
    /// 评估静态候选的真实精裁剪：与动态相同先做完整覆盖格域证明，快路不读取或重构静态原形；
    /// 证明不足时直接在冻结的 StaticGeometry 原形上做精确判定，不物化动态 B。
    /// 同一实体以不同 StaticGeometry 实例表示形状改变时缓存失效；无效参数不改缓存与计数。
    /// </summary>
    public PrecisionResult EvaluateStatic(
        ObserverHandle observer,
        EntityHandle entity,
        IPrecisionView view,
        PrecisionCoverage coverage,
        StaticGeometry geometry)
    {
        BeginPrecisionRead();
        bool completed = false;
        try
        {
            PrecisionResult result = EvaluateStaticCore(observer, entity, view, coverage, geometry);
            completed = true;
            return result;
        }
        finally
        {
            EndPrecisionRead(completed);
        }
    }

    private PrecisionResult EvaluateStaticCore(ObserverHandle observer, EntityHandle entity, IPrecisionView view,
        PrecisionCoverage coverage, StaticGeometry geometry)
    {
        if (view is null) throw new ArgumentNullException(nameof(view));
        if (coverage is null) throw new ArgumentNullException(nameof(coverage));
        if (geometry is null) throw new ArgumentNullException(nameof(geometry));
        ValidateObserver(observer);
        ValidateEntity(entity);
        if (view.Version < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(view));
        }
        ObserveGenerations(observer, entity);
        EvaluationCount++;
        (ObserverHandle Observer, EntityHandle Entity) key = (observer, entity);
        if (cache.TryGetValue(key, out CacheEntry? existing))
        {
            if (MatchesStatic(existing, view, coverage, geometry))
            {
                CacheHitCount++;
                return new PrecisionResult(existing.Verdict, existing.Decision, true, false);
            }
            RecordCacheBefore(key);
            cache.Remove(key);
            CacheInvalidationCount++;
        }
        CacheMissCount++;
        PrecisionDecision decision;
        bool isVisible;
        PrecisionProof proof = ComputeProof(view, coverage);
        if (proof == PrecisionProof.Inside)
        {
            decision = PrecisionDecision.FullInsideProof;
            isVisible = true;
            InsideProofCount++;
        }
        else if (proof == PrecisionProof.Outside)
        {
            decision = PrecisionDecision.FullOutsideProof;
            isVisible = false;
            OutsideProofCount++;
        }
        else
        {
            decision = PrecisionDecision.ExactGeometry;
            ExactTestCount++;
            isVisible = view.Intersects(geometry);
        }
        PrecisionVerdict verdict = isVisible ? PrecisionVerdict.Visible : PrecisionVerdict.Outside;
        RecordCacheBefore(key);
        cache.Add(key, CacheEntry.CreateStatic(view.Version, coverage, geometry, verdict, decision));
        return new PrecisionResult(verdict, decision, false, false);
    }

    /// <summary>注销指定本世界观察者的全部局部精判缓存条目，返回移除条数；非法句柄抛异常。</summary>
    public int InvalidateObserver(ObserverHandle observer)
    {
        ValidateObserver(observer);
        // ObserveGenerations 先清旧代再登记新代，缓存只可能包含两端各槽的已记录世代。
        if (cache.Count == 0 || !latestObserverGeneration.TryGetValue(observer.Slot, out long generation)
            || generation != observer.Generation)
        {
            return 0;
        }
        if (latestEntityGeneration.Count >= cache.Count)
        {
            return RemoveEntries((key, entry) => key.Observer == observer);
        }
        int removed = 0;
        foreach (KeyValuePair<int, long> slot in latestEntityGeneration)
        {
#if C2_ATOMIC_TEST
            global::WorldSpatial.V1.Contracts.X07StructureDiagnostics.Count("New.Scan.PrecisionEntityGenerations.A16", 1);
#endif
            if (TryInvalidatePair((observer, new EntityHandle(Owner, slot.Key, slot.Value))))
            {
                removed++;
            }
        }
        return removed;
    }

    /// <summary>注销指定本世界实体的全部观察者精判缓存条目，返回移除条数；非法句柄抛异常。</summary>
    public int InvalidateEntity(EntityHandle entity)
    {
        ValidateEntity(entity);
        if (cache.Count == 0 || !latestEntityGeneration.TryGetValue(entity.Slot, out long generation)
            || generation != entity.Generation)
        {
            return 0;
        }
        if (latestObserverGeneration.Count >= cache.Count)
        {
            return RemoveEntries((key, entry) => key.Entity == entity);
        }
        int removed = 0;
        foreach (KeyValuePair<int, long> slot in latestObserverGeneration)
        {
#if C2_ATOMIC_TEST
            global::WorldSpatial.V1.Contracts.X07StructureDiagnostics.Count("New.Scan.PrecisionObserverGenerations.A16", 1);
#endif
            if (TryInvalidatePair((new ObserverHandle(Owner, slot.Key, slot.Value), entity)))
            {
                removed++;
            }
        }
        return removed;
    }

    /// <summary>世代记录可能包含已失效的槽。仅对仍在缓存中的完整键记录前像并计一次移除。</summary>
    private bool TryInvalidatePair((ObserverHandle Observer, EntityHandle Entity) key)
    {
        if (!cache.ContainsKey(key))
        {
            return false;
        }
        RecordCacheBefore(key);
        if (!cache.Remove(key))
        {
            return false;
        }
        CacheInvalidationCount++;
        return true;
    }

    private void ValidateObserver(ObserverHandle observer)
    {
        if (observer.Owner != Owner || observer.Slot < 0 || observer.Generation <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(observer));
        }
    }

    private void ValidateEntity(EntityHandle entity)
    {
        if (!ShapeGeometry.IsValidEntityIdentity(entity) || entity.Owner != Owner)
        {
            throw new ArgumentOutOfRangeException(nameof(entity));
        }
    }

    private void ObserveGenerations(ObserverHandle observer, EntityHandle entity)
    {
        if (latestObserverGeneration.TryGetValue(observer.Slot, out long latestObserver))
        {
            if (observer.Generation < latestObserver)
            {
                throw new ArgumentOutOfRangeException(nameof(observer));
            }
            if (observer.Generation > latestObserver)
            {
                RemoveEntries((key, entry) => key.Observer.Slot == observer.Slot && key.Observer.Generation < observer.Generation);
                RecordObserverGenerationBefore(observer.Slot);
                latestObserverGeneration[observer.Slot] = observer.Generation;
            }
        }
        else
        {
            RecordObserverGenerationBefore(observer.Slot);
            latestObserverGeneration.Add(observer.Slot, observer.Generation);
        }
        if (latestEntityGeneration.TryGetValue(entity.Slot, out long latestEntity))
        {
            if (entity.Generation < latestEntity)
            {
                throw new ArgumentOutOfRangeException(nameof(entity));
            }
            if (entity.Generation > latestEntity)
            {
                RemoveEntries((key, entry) => key.Entity.Slot == entity.Slot && key.Entity.Generation < entity.Generation);
                RecordEntityGenerationBefore(entity.Slot);
                latestEntityGeneration[entity.Slot] = entity.Generation;
            }
        }
        else
        {
            RecordEntityGenerationBefore(entity.Slot);
            latestEntityGeneration.Add(entity.Slot, entity.Generation);
        }
    }

    private PrecisionProof ComputeProof(IPrecisionView view, PrecisionCoverage coverage)
    {
        if (!coverage.IsComplete || coverage.CellCount == 0)
        {
            return PrecisionProof.NeedsPrecision;
        }
        bool allInside = true;
        bool allOutside = true;
        ReadOnlySpan<CellKey> cells = coverage.Cells;
        for (int i = 0; i < cells.Length; i++)
        {
#if C2_ATOMIC_TEST
            global::WorldSpatial.V1.Contracts.X07StructureDiagnostics.Count("Legacy.Visit.Cell.LocalPrecisionEvaluator.335", 1);
#endif
            CellKey cell = cells[i];
            if (cell.Layer != coverage.Layer)
            {
                return PrecisionProof.NeedsPrecision;
            }
            RegionCellRelation relation = view.ClassifyCell(cell, CellWidth);
            if (relation == RegionCellRelation.Inside)
            {
                allOutside = false;
            }
            else if (relation == RegionCellRelation.Outside)
            {
                allInside = false;
            }
            else
            {
                return PrecisionProof.NeedsPrecision;
            }
        }
        if (allInside && !allOutside)
        {
            return PrecisionProof.Inside;
        }
        if (allOutside && !allInside)
        {
            return PrecisionProof.Outside;
        }
        return PrecisionProof.NeedsPrecision;
    }

    private bool MatchesDynamic(CacheEntry entry, IPrecisionView view, PrecisionCoverage coverage, RealPose pose, ShapeConfig shape)
    {
        return !entry.IsStatic
            && entry.ViewVersion == view.Version
            && entry.Pose == pose
            && entry.Shape == shape
            && entry.Coverage.Matches(coverage);
    }

    private bool MatchesStatic(CacheEntry entry, IPrecisionView view, PrecisionCoverage coverage, StaticGeometry geometry)
    {
        return entry.IsStatic
            && entry.ViewVersion == view.Version
            && ReferenceEquals(entry.StaticGeometry, geometry)
            && entry.Coverage.Matches(coverage);
    }

    private int RemoveEntries(Func<(ObserverHandle Observer, EntityHandle Entity), CacheEntry, bool> predicate)
    {
        List<(ObserverHandle Observer, EntityHandle Entity)>? removed = null;
        foreach (KeyValuePair<(ObserverHandle Observer, EntityHandle Entity), CacheEntry> pair in cache)
        {
#if C2_ATOMIC_TEST
            global::WorldSpatial.V1.Contracts.X07StructureDiagnostics.Count("Legacy.Scan.PrecisionCache.A16", 1);
#endif
            if (predicate(pair.Key, pair.Value))
            {
                removed ??= new List<(ObserverHandle Observer, EntityHandle Entity)>();
                removed.Add(pair.Key);
            }
        }
        if (removed is null)
        {
            return 0;
        }
        foreach ((ObserverHandle Observer, EntityHandle Entity) key in removed)
        {
#if C2_ATOMIC_TEST
            global::WorldSpatial.V1.Contracts.X07StructureDiagnostics.Count("Legacy.Visit.Observer.LocalPrecisionEvaluator.399", 1);
#endif
            RecordCacheBefore(key);
            if (cache.Remove(key))
            {
                CacheInvalidationCount++;
            }
        }
        return removed.Count;
    }

    private void BeginPrecisionRead()
    {
        if (readingPrecision)
        {
            throw new InvalidOperationException("Precision evaluation is already reading.");
        }
        readCountersBefore = (EvaluationCount, CacheHitCount, CacheMissCount, CacheInvalidationCount,
            InsideProofCount, OutsideProofCount, ExactTestCount);
        Geometry.BeginPrecisionRead();
        readingPrecision = true;
    }

    private void EndPrecisionRead(bool keep)
    {
        readingPrecision = false;
        try
        {
            if (!keep)
            {
                RestorePrecision(readCacheBefore, readObserverGenerationsBefore, readEntityGenerationsBefore, readCountersBefore);
            }
        }
        finally
        {
            readCacheBefore?.Clear();
            readObserverGenerationsBefore?.Clear();
            readEntityGenerationsBefore?.Clear();
            Geometry.EndPrecisionRead(keep);
        }
    }

    /// <summary>开启外层缓存事务，复用原精判读账的首写规则；临时精判仍独立回滚本次工作读写。</summary>
    internal void BeginPrecisionTransaction()
    {
        if (precisionTransactionActive || readingPrecision)
        {
            throw new InvalidOperationException("A precision transaction or read is already active.");
        }

        transactionCountersBefore = (EvaluationCount, CacheHitCount, CacheMissCount, CacheInvalidationCount,
            InsideProofCount, OutsideProofCount, ExactTestCount);
        Geometry.BeginGeometryTransaction();
        precisionTransactionActive = true;
    }

    /// <summary>确认外层缓存写入，保留P06临时读自身的无副作用语义。</summary>
    internal void CompletePrecisionTransaction()
    {
        EndPrecisionTransaction(true);
    }

    /// <summary>只恢复本事务实际触及结果、世代水位和计数，以及自己的几何缓存和四项计数。</summary>
    internal void RollbackPrecisionTransaction()
    {
        EndPrecisionTransaction(false);
    }

    private void EndPrecisionTransaction(bool keep)
    {
        if (!precisionTransactionActive || readingPrecision)
        {
            throw new InvalidOperationException("Precision transaction is not ready to finish.");
        }

        try
        {
            if (!keep)
            {
                RestorePrecision(transactionCacheBefore, transactionObserverBefore, transactionEntityBefore, transactionCountersBefore);
            }
        }
        finally
        {
            transactionCacheBefore?.Clear();
            transactionObserverBefore?.Clear();
            transactionEntityBefore?.Clear();
            precisionTransactionActive = false;
            if (keep)
            {
                Geometry.CompleteGeometryTransaction();
            }
            else
            {
                Geometry.RollbackGeometryTransaction();
            }
        }
    }

    private void RestorePrecision(
        Dictionary<(ObserverHandle Observer, EntityHandle Entity), CacheEntry?>? cacheBefore,
        Dictionary<int, long?>? observerBefore,
        Dictionary<int, long?>? entityBefore,
        (long Evaluations, long Hits, long Misses, long Invalidations, long InsideProofs, long OutsideProofs, long ExactTests) countsBefore)
    {
        if (cacheBefore is not null)
        {
            foreach (KeyValuePair<(ObserverHandle Observer, EntityHandle Entity), CacheEntry?> pair in cacheBefore)
            {
#if C2_ATOMIC_TEST
                global::WorldSpatial.V1.Contracts.X07StructureDiagnostics.Count("New.Visit.Observer.LocalPrecisionEvaluator.506", 1);
#endif
                if (pair.Value is null)
                {
                    cache.Remove(pair.Key);
                }
                else
                {
                    cache[pair.Key] = pair.Value;
                }
            }
        }

        RestoreGenerations(latestObserverGeneration, observerBefore);
        RestoreGenerations(latestEntityGeneration, entityBefore);
        (EvaluationCount, CacheHitCount, CacheMissCount, CacheInvalidationCount,
            InsideProofCount, OutsideProofCount, ExactTestCount) = countsBefore;
    }

    private void RecordCacheBefore((ObserverHandle Observer, EntityHandle Entity) key)
    {
        if (readingPrecision)
        {
            readCacheBefore ??= new Dictionary<(ObserverHandle Observer, EntityHandle Entity), CacheEntry?>();
            RecordCacheEntryBefore(readCacheBefore, key);
        }

        if (precisionTransactionActive)
        {
            transactionCacheBefore ??= new Dictionary<(ObserverHandle Observer, EntityHandle Entity), CacheEntry?>();
            RecordCacheEntryBefore(transactionCacheBefore, key);
        }
    }

    private void RecordCacheEntryBefore(
        Dictionary<(ObserverHandle Observer, EntityHandle Entity), CacheEntry?> before,
        (ObserverHandle Observer, EntityHandle Entity) key)
    {
        if (!before.ContainsKey(key))
        {
            cache.TryGetValue(key, out CacheEntry? existing);
            before.Add(key, existing);
#if C2_ATOMIC_TEST
            global::WorldSpatial.V1.Contracts.X07StructureDiagnostics.Count("New.Journal.PrecisionCache", 1);
#endif
        }
    }

    private void RecordObserverGenerationBefore(int slot)
    {
        if (readingPrecision)
        {
            readObserverGenerationsBefore ??= new Dictionary<int, long?>();
            RecordGenerationBefore(latestObserverGeneration, readObserverGenerationsBefore, slot);
        }

        if (precisionTransactionActive)
        {
            transactionObserverBefore ??= new Dictionary<int, long?>();
            RecordGenerationBefore(latestObserverGeneration, transactionObserverBefore, slot);
        }
    }

    private void RecordEntityGenerationBefore(int slot)
    {
        if (readingPrecision)
        {
            readEntityGenerationsBefore ??= new Dictionary<int, long?>();
            RecordGenerationBefore(latestEntityGeneration, readEntityGenerationsBefore, slot);
        }

        if (precisionTransactionActive)
        {
            transactionEntityBefore ??= new Dictionary<int, long?>();
            RecordGenerationBefore(latestEntityGeneration, transactionEntityBefore, slot);
        }
    }

    private static void RecordGenerationBefore(Dictionary<int, long> current, Dictionary<int, long?> before, int slot)
    {
        if (!before.ContainsKey(slot))
        {
            before.Add(slot, current.TryGetValue(slot, out long generation) ? generation : null);
#if C2_ATOMIC_TEST
            global::WorldSpatial.V1.Contracts.X07StructureDiagnostics.Count("New.Journal.PrecisionGeneration", 1);
#endif
        }
    }

    private static void RestoreGenerations(Dictionary<int, long> current, Dictionary<int, long?>? before)
    {
        if (before is null)
        {
            return;
        }
        foreach (KeyValuePair<int, long?> pair in before)
        {
#if C2_ATOMIC_TEST
            global::WorldSpatial.V1.Contracts.X07StructureDiagnostics.Count("New.Visit.Local.LocalPrecisionEvaluator.595", 1);
#endif
            if (pair.Value.HasValue)
            {
                current[pair.Key] = pair.Value.Value;
            }
            else
            {
                current.Remove(pair.Key);
            }
        }
    }

    private enum PrecisionProof
    {
        NeedsPrecision,
        Inside,
        Outside
    }

    /// <summary>单观察者单实体精判缓存条目：记录视图/几何/覆盖版本与内容及上次结果。</summary>
    private sealed class CacheEntry
    {
        private CacheEntry(
            bool isStatic,
            long viewVersion,
            PrecisionCoverage coverage,
            RealPose pose,
            ShapeConfig shape,
            StaticGeometry? staticGeometry,
            PrecisionVerdict verdict,
            PrecisionDecision decision)
        {
            IsStatic = isStatic;
            ViewVersion = viewVersion;
            Coverage = coverage;
            Pose = pose;
            Shape = shape;
            StaticGeometry = staticGeometry;
            Verdict = verdict;
            Decision = decision;
        }

        public bool IsStatic { get; }
        public long ViewVersion { get; }
        public PrecisionCoverage Coverage { get; }
        public RealPose Pose { get; }
        public ShapeConfig Shape { get; }
        public StaticGeometry? StaticGeometry { get; }
        public PrecisionVerdict Verdict { get; }
        public PrecisionDecision Decision { get; }

        public static CacheEntry CreateDynamic(long viewVersion, PrecisionCoverage coverage, RealPose pose, ShapeConfig shape, PrecisionVerdict verdict, PrecisionDecision decision)
        {
            return new CacheEntry(false, viewVersion, coverage, pose, shape, null, verdict, decision);
        }

        public static CacheEntry CreateStatic(long viewVersion, PrecisionCoverage coverage, StaticGeometry geometry, PrecisionVerdict verdict, PrecisionDecision decision)
        {
            return new CacheEntry(true, viewVersion, coverage, default, default, geometry, verdict, decision);
        }
    }
}
