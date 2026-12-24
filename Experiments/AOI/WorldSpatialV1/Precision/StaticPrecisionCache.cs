using System;
using System.Collections.Generic;
using WorldSpatial.V1.Contracts;
using WorldSpatial.V1.StaticIndex;

namespace WorldSpatial.V1.Precision
{
    /// <summary>当前缓存条数及已确认的顶层精判计数。临时读、失败读及回滚不计入累计值。</summary>
    internal readonly record struct StaticPrecisionDiagnostics(int CachedResultCount, long CacheHitCount,
        long CacheMissCount, long CacheInvalidationCount, long InsideProofCount, long OutsideProofCount,
        long ExactTestCount)
    {
        public long EvaluationCount => CacheHitCount + CacheMissCount;
    }

    /// <summary>按完整观察者和静态身份隔离，每对仅保留最近一次成功的静态精判。</summary>
    internal sealed class StaticPrecisionCache
    {
        /// <summary>场景世代与观察者世代都参与键比较。</summary>
        private readonly record struct Pair(ObserverHandle Observer, StaticKey Key);

        /// <summary>快照身份同时绑定不可变的原形、全部实际占格、格宽、证明修订和完整性。</summary>
        private readonly record struct Entry(StaticPrecisionGeometry Input, long ViewVersion, PrecisionResult Result);

        private readonly Dictionary<Pair, Entry> entries = new();
        private readonly Dictionary<StaticKey, HashSet<ObserverHandle>> byKey = new();
        private readonly Dictionary<ObserverHandle, HashSet<StaticKey>> byObserver = new();
        private readonly List<KeyValuePair<Pair, Entry>> removed = new();
        private long hits;
        private long misses;
        private long invalidations;
        private long insideProofs;
        private long outsideProofs;
        private long exactTests;

        internal bool IsCommitting { get; private set; }
        internal int PendingUndoCount => removed.Count;
        internal StaticPrecisionDiagnostics Diagnostics => new(entries.Count, hits, misses, invalidations,
            insideProofs, outsideProofs, exactTests);

        internal bool TryGet(ObserverHandle observer, StaticPrecisionGeometry input, long viewVersion,
            out PrecisionResult result)
        {
            if (entries.TryGetValue(new Pair(observer, input.Key), out Entry entry) &&
                entry.ViewVersion == viewVersion && ReferenceEquals(entry.Input, input))
            {
                result = new PrecisionResult(entry.Result.Verdict, entry.Result.Decision, true, false);
                return true;
            }

            result = default;
            return false;
        }

        /// <summary>仅在正常顶层读取的全部外部调用成功返回后，发布一次结论和相应的诊断。</summary>
        internal void Record(ObserverHandle observer, StaticPrecisionGeometry input, long viewVersion,
            PrecisionResult result)
        {
            if (result.FromCache)
            {
                hits++;
                return;
            }

            Pair pair = new(observer, input.Key);
            Entry entry = new(input, viewVersion, result);
            if (entries.TryAdd(pair, entry))
            {
                Link(byKey, pair.Key, pair.Observer);
                Link(byObserver, pair.Observer, pair.Key);
            }
            else
            {
                entries[pair] = entry;
                invalidations++;
            }

            misses++;
            switch (result.Decision)
            {
                case PrecisionDecision.FullInsideProof:
                    insideProofs++;
                    break;
                case PrecisionDecision.FullOutsideProof:
                    outsideProofs++;
                    break;
                case PrecisionDecision.ExactGeometry:
                    exactTests++;
                    break;
            }
        }

        /// <summary>只读取本次真实移除的完整身份。安装期禁止外部精判，反查保留原状直到确认。</summary>
        internal void BeginCommit(ReadOnlySpan<StaticMembershipDelta> changes,
            ReadOnlySpan<ObserverHandle> retiredObservers)
        {
            if (IsCommitting)
            {
                throw new InvalidOperationException("Static precision commit already active.");
            }

            IsCommitting = true;
            try
            {
                // A04 每个实际格一条差量。仅对有缓存的移除键展开一次观察者集合。
                HashSet<StaticKey>? visited = null;
                foreach (StaticMembershipDelta change in changes)
                {
#if C2_ATOMIC_TEST
                    global::WorldSpatial.V1.Contracts.X07StructureDiagnostics.Count("New.Visit.Cell.StaticPrecisionCache.107", 1);
#endif
                    if (change.Added || !byKey.TryGetValue(change.Key, out var observers))
                    {
                        continue;
                    }
                    visited ??= new HashSet<StaticKey>();
                    if (!visited.Add(change.Key))
                    {
                        continue;
                    }

                    foreach (ObserverHandle observer in observers)
                    {
#if C2_ATOMIC_TEST
                        global::WorldSpatial.V1.Contracts.X07StructureDiagnostics.Count("New.Visit.Observer.StaticPrecisionCache.119", 1);
#endif
                        Remove(new Pair(observer, change.Key));
                    }
                }

                foreach (ObserverHandle observer in retiredObservers)
                {
#if C2_ATOMIC_TEST
                    global::WorldSpatial.V1.Contracts.X07StructureDiagnostics.Count("New.Visit.Observer.StaticPrecisionCache.125", 1);
#endif
                    if (byObserver.TryGetValue(observer, out var keys))
                    {
                        foreach (StaticKey key in keys)
                        {
#if C2_ATOMIC_TEST
                            global::WorldSpatial.V1.Contracts.X07StructureDiagnostics.Count("New.Visit.Local.StaticPrecisionCache.129", 1);
#endif
                            Remove(new Pair(observer, key));
                        }
                    }
                }
            }
            catch
            {
                RollbackCommit();
                throw;
            }
        }

        private void Remove(Pair pair)
        {
            // 同时退役观察者和场景时，第二次命中同一对已无条目，首写原值不会被覆盖。
            if (entries.TryGetValue(pair, out Entry entry))
            {
                removed.Add(new KeyValuePair<Pair, Entry>(pair, entry));
                entries.Remove(pair);
            }
        }

        internal void CompleteCommit()
        {
            foreach (var old in removed)
            {
#if C2_ATOMIC_TEST
                global::WorldSpatial.V1.Contracts.X07StructureDiagnostics.Count("New.Visit.Local.StaticPrecisionCache.155", 1);
#endif
                Pair pair = old.Key;
                Unlink(byKey, pair.Key, pair.Observer);
                Unlink(byObserver, pair.Observer, pair.Key);
            }
            invalidations += removed.Count;
            removed.Clear();
            IsCommitting = false;
        }

        internal void RollbackCommit()
        {
            // 安装期只有删除，原字典容量足够，反查不需要重建。
            foreach (var old in removed)
            {
#if C2_ATOMIC_TEST
                global::WorldSpatial.V1.Contracts.X07StructureDiagnostics.Count("New.Visit.Local.StaticPrecisionCache.169", 1);
#endif
                entries.Add(old.Key, old.Value);
            }
            removed.Clear();
            IsCommitting = false;
        }

        private static void Link<TKey, TValue>(Dictionary<TKey, HashSet<TValue>> index, TKey key, TValue value)
            where TKey : notnull
        {
            if (!index.TryGetValue(key, out var values))
            {
                values = new HashSet<TValue>();
                index.Add(key, values);
            }
            values.Add(value);
        }

        private static void Unlink<TKey, TValue>(Dictionary<TKey, HashSet<TValue>> index, TKey key, TValue value)
            where TKey : notnull
        {
            HashSet<TValue> values = index[key];
            values.Remove(value);
            if (values.Count == 0)
            {
                index.Remove(key);
            }
        }
    }
}
