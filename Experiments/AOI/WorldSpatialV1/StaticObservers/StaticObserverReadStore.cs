using System;
using System.Collections.Generic;
using WorldSpatial.V1.Contracts;
using WorldSpatial.V1.Ports;
using WorldSpatial.V1.StaticIndex;

namespace WorldSpatial.V1.StaticObservers
{
    /// <summary>
    /// 观察者级静态稀疏结果：只持有正贡献完整键及其互斥可见/预载集合。
    /// 调用者负责整体提交、回滚及有效静态身份查询；本类不扫描世界、不发布通知。
    /// </summary>
    public sealed class StaticObserverReadStore
    {
        private readonly WorldSession owner;
        private readonly Dictionary<ObserverHandle, ObserverRow> rows = new();
        private readonly Stack<ObserverRow> freeRows = new();

        public StaticObserverReadStore(WorldSession owner)
        {
            if (owner.WorldId <= 0 || owner.SessionId <= 0)
            {
                throw new ArgumentOutOfRangeException(nameof(owner));
            }

            this.owner = owner;
        }

        public WorldSession Owner => owner;

        /// <summary>具有至少一条真实正贡献的观察者数量。</summary>
        public int ObserverCount => rows.Count;

        /// <summary>
        /// 安装指定观察者经过真实归约的一批末态贡献。
        /// 无效观察者、异世界/非法静态键在任何写入前拒绝；零贡献只清对应键。
        /// 调用者须在同一有效事务内保持目录及归约输入稳定。
        /// </summary>
        public bool TryApply(StaticObserverCellDirectory directory, ObserverHandle observer,
            Dictionary<StaticKey, StaticContributionCounts> reduced)
        {
            ArgumentNullException.ThrowIfNull(directory);
            ArgumentNullException.ThrowIfNull(reduced);
            if (!ReferenceEquals(reduced.Comparer, EqualityComparer<StaticKey>.Default))
            {
                throw new ArgumentException("Reduced keys require complete static identity equality.", nameof(reduced));
            }

            if (directory.Owner != owner ||
                !directory.TryGetBand(observer, new CellKey(IndexLayer.Static, 0, 0), out _))
            {
                return false;
            }

            foreach (StaticKey key in reduced.Keys)
            {
#if C2_ATOMIC_TEST
                global::WorldSpatial.V1.Contracts.X07StructureDiagnostics.Count("New.Visit.Local.StaticObserverReadStore.55", 1);
#endif
                if (key.Owner != owner || key.SceneEpoch <= 0)
                {
                    return false;
                }
            }

            ApplyCounts(observer, reduced);
            return true;
        }

        /// <summary>
        /// 仅同程序集事务回滚：按完整受影响键还原首次写前的真实计数；零值意味着原来无记录。
        /// 不要求目录当前观察者仍活着（可能已注销，目录稍后还原），也不清其他观察者。
        /// </summary>
        internal void RestoreCounts(ObserverHandle observer, Dictionary<StaticKey, StaticContributionCounts> before)
        {
            ArgumentNullException.ThrowIfNull(before);
            if (observer.Owner != owner || observer.Slot < 0 || observer.Generation <= 0 ||
                !ReferenceEquals(before.Comparer, EqualityComparer<StaticKey>.Default))
            {
                throw new ArgumentException("Invalid rollback observer or static identity comparer.");
            }

            foreach (StaticKey key in before.Keys)
            {
#if C2_ATOMIC_TEST
                global::WorldSpatial.V1.Contracts.X07StructureDiagnostics.Count("New.Visit.Local.StaticObserverReadStore.80", 1);
#endif
                if (key.Owner != owner || key.SceneEpoch <= 0)
                {
                    throw new ArgumentException("Invalid rollback static identity.", nameof(before));
                }
            }

            ApplyCounts(observer, before);
        }

        private void ApplyCounts(ObserverHandle observer, Dictionary<StaticKey, StaticContributionCounts> reduced)
        {
            rows.TryGetValue(observer, out ObserverRow? row);
            foreach (KeyValuePair<StaticKey, StaticContributionCounts> entry in reduced)
            {
#if C2_ATOMIC_TEST
                global::WorldSpatial.V1.Contracts.X07StructureDiagnostics.Count("New.Visit.Local.StaticObserverReadStore.94", 1);
#endif
                Zone state = entry.Value.State;
                if (state == Zone.Hidden)
                {
                    row?.Remove(entry.Key);
                    continue;
                }

                if (row is null)
                {
                    row = freeRows.TryPop(out ObserverRow? reused) ? reused : new ObserverRow();
                    rows.Add(observer, row);
                }

                row.Set(entry.Key, entry.Value);
            }

            if (row is not null && row.Counts.Count == 0)
            {
                freeRows.EnsureCapacity(checked(freeRows.Count + 1));
                rows.Remove(observer);
                freeRows.Push(row);
            }
        }

        /// <summary>读取实际存储的正贡献；不存在返回 false/default，不替代有效身份检查。</summary>
        public bool TryGetCounts(ObserverHandle observer, StaticKey key, out StaticContributionCounts counts)
        {
            counts = default;
            return observer.Owner == owner && key.Owner == owner &&
                rows.TryGetValue(observer, out ObserverRow? row) &&
                row.Counts.TryGetValue(key, out counts);
        }

        /// <summary>向调用者复用列表追加指定互斥状态的完整键；顺序不承诺，不暴露内部集合。</summary>
        public int AppendKeys(ObserverHandle observer, Zone state, List<StaticKey> destination)
        {
            ArgumentNullException.ThrowIfNull(destination);
            if (state != Zone.Visible && state != Zone.Preload)
            {
                throw new ArgumentOutOfRangeException(nameof(state));
            }

            if (observer.Owner != owner || !rows.TryGetValue(observer, out ObserverRow? row))
            {
                return 0;
            }

            HashSet<StaticKey> keys = state == Zone.Visible ? row.Visible : row.Preload;
            destination.AddRange(keys);
#if C2_STATIC_TEST && C2_ATOMIC_TEST
            global::WorldSpatial.V1.Contracts.X07StructureDiagnostics.Count("L02.Copy.StaticReadKeys", keys.Count);
#endif
            return keys.Count;
        }

        /// <summary>注销一个完整观察者生命周期；不清理其他观察者或复用槽位的新代。</summary>
        public bool RemoveObserver(ObserverHandle observer)
        {
            if (observer.Owner != owner || !rows.TryGetValue(observer, out ObserverRow? row))
            {
                return false;
            }

            freeRows.EnsureCapacity(checked(freeRows.Count + 1));
            rows.Remove(observer);
            row.Counts.Clear();
            row.Visible.Clear();
            row.Preload.Clear();
            freeRows.Push(row);
            return true;
        }

        /// <summary>一个观察者的独立稀疏贡献和互斥结果集合。</summary>
        private sealed class ObserverRow
        {
            internal Dictionary<StaticKey, StaticContributionCounts> Counts { get; } = new();
            internal HashSet<StaticKey> Visible { get; } = new();
            internal HashSet<StaticKey> Preload { get; } = new();

            public void Set(StaticKey key, StaticContributionCounts counts)
            {
                Counts[key] = counts;
                if (counts.State == Zone.Visible)
                {
                    Preload.Remove(key);
                    Visible.Add(key);
                }
                else
                {
                    Visible.Remove(key);
                    Preload.Add(key);
                }
            }

            public void Remove(StaticKey key)
            {
                if (Counts.Remove(key))
                {
                    Visible.Remove(key);
                    Preload.Remove(key);
                }
            }
        }
    }
}
