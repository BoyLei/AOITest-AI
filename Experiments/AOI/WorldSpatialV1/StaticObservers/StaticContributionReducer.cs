using System;
using System.Collections.Generic;
using WorldSpatial.V1.Contracts;
using WorldSpatial.V1.Ports;
using WorldSpatial.V1.StaticIndex;

namespace WorldSpatial.V1.StaticObservers
{
    /// <summary>指定观察者与静态当前键的真实互斥关注格交数，不代表通知或全场缓存。</summary>
    public readonly record struct StaticContributionCounts
    {
        public StaticContributionCounts(int visible, int preload)
        {
            if (visible < 0 || preload < 0)
            {
                throw new ArgumentOutOfRangeException(visible < 0 ? nameof(visible) : nameof(preload));
            }

            Visible = visible;
            Preload = preload;
        }

        public int Visible { get; }
        public int Preload { get; }

        /// <summary>多格仅输出一种粗状态：任何可见贡献优先，其次独占预载，否则隐藏。</summary>
        public Zone State => Visible > 0 ? Zone.Visible : Preload > 0 ? Zone.Preload : Zone.Hidden;
    }

    /// <summary>对一个当前真实静态键按实际冻结S和观察者V/U求交数，不读取无关实体。</summary>
    public static class StaticContributionReducer
    {
        /// <summary>真实有效但未关注返回0/0；过期键、跨世界及无效观察者返回false/default。</summary>
        public static bool TryCount(StaticSpatialIndex index, StaticObserverCellDirectory directory,
            ObserverHandle observer, StaticKey key, out StaticContributionCounts result)
        {
            if (index is null) throw new ArgumentNullException(nameof(index));
            if (directory is null) throw new ArgumentNullException(nameof(directory));
            result = default;
            if (index.Owner != directory.Owner || !index.TryGet(key, out StaticObjectView? item) ||
                !directory.TryGetBand(observer, new CellKey(IndexLayer.Static, 0, 0), out _))
            {
                return false;
            }

            return TryCountCells(directory, observer, item, out result);
        }

        private static bool TryCountCells(StaticObserverCellDirectory directory, ObserverHandle observer,
            StaticObjectView item, out StaticContributionCounts result)
        {
            result = default;
            if (!directory.TryBorrowBands(observer, out StaticObserverCellDirectory.BandReader bands))
            {
                return false;
            }

            int visible = 0;
            int preload = 0;
            foreach (BakedCell cell in item.Cells)
            {
#if C2_ATOMIC_TEST
                global::WorldSpatial.V1.Contracts.X07StructureDiagnostics.Count("New.Visit.Cell.StaticContributionReducer.55", 1);
#endif
                Zone band = bands.GetBand(new CellKey(IndexLayer.Static, cell.X, cell.Z));
                if (band == Zone.Visible)
                {
                    visible++;
                }
                else if (band == Zone.Preload)
                {
                    preload++;
                }
            }
            result = new StaticContributionCounts(visible, preload);
            return true;
        }

        /// <summary>
        /// 归约 L01/V04 已去重的真实完整受影响键；只读一次每键的末态 S 与 V/U。
        /// 同世界合法旧代已经卸载则输出零，保留其完整身份给后续稀疏清理。
        /// 无效观察者、异世界键或非法场景代次拒绝整次归约，清空输出；不影响其他观察者。
        /// </summary>
        public static bool TryReduceAffected(StaticSpatialIndex index, StaticObserverCellDirectory directory,
            ObserverHandle observer, HashSet<StaticKey> affected,
            Dictionary<StaticKey, StaticContributionCounts> destination)
        {
            if (index is null) throw new ArgumentNullException(nameof(index));
            if (directory is null) throw new ArgumentNullException(nameof(directory));
            if (affected is null) throw new ArgumentNullException(nameof(affected));
            if (destination is null) throw new ArgumentNullException(nameof(destination));
            if (!ReferenceEquals(affected.Comparer, EqualityComparer<StaticKey>.Default) ||
                !ReferenceEquals(destination.Comparer, EqualityComparer<StaticKey>.Default))
            {
                throw new ArgumentException("Affected keys and counts require complete static identity equality.");
            }

            destination.Clear();
            if (index.Owner != directory.Owner ||
                !directory.TryGetBand(observer, new CellKey(IndexLayer.Static, 0, 0), out _))
            {
                return false;
            }

            foreach (StaticKey key in affected)
            {
#if C2_ATOMIC_TEST
                global::WorldSpatial.V1.Contracts.X07StructureDiagnostics.Count("New.Visit.Local.StaticContributionReducer.100", 1);
#endif
                if (key.Owner != index.Owner || key.SceneEpoch <= 0)
                {
                    destination.Clear();
                    return false;
                }

                if (!index.TryGet(key, out StaticObjectView? item))
                {
                    destination.Add(key, default);
                    continue;
                }

                if (!TryCountCells(directory, observer, item, out StaticContributionCounts counts))
                {
                    destination.Clear();
                    return false;
                }

                destination.Add(key, counts);
            }

            return true;
        }
    }
}
