using System;
using System.Collections.Generic;
using WorldSpatial.V1.Contracts;
using WorldSpatial.V1.Ports;

namespace WorldSpatial.V1.StaticObservers
{
    /// <summary>
    /// 单个关注格的净区带变化。Hidden 表示未关注；可见与独占预载之间的转换只产生一条变化。
    /// </summary>
    public readonly record struct StaticViewCellChange
    {
        public StaticViewCellChange(CellKey cell, Zone oldBand, Zone newBand)
        {
            Cell = cell;
            Old = oldBand;
            New = newBand;
        }

        public CellKey Cell { get; }
        public Zone Old { get; }
        public Zone New { get; }
    }

    /// <summary>
    /// 单观察者局部关注簿：保存实际视域修订、互斥 V/U 和净格差。
    /// 调用者负责观察者生命周期及提交边界；本类不访问成员桶、实体或反向订阅。
    /// </summary>
    public sealed class StaticSubscriptionBook
    {
        private readonly double cellWidth;
        private HashSet<CellKey> visibleCells = new();
        private HashSet<CellKey> preloadOnlyCells = new();
        private HashSet<CellKey> nextVisibleCells = new();
        private HashSet<CellKey> nextPreloadOnlyCells = new();
        private bool hasView;
        private ViewSpec currentView;
        private long visibleFootprintVersion;
        private long preloadFootprintVersion;

        public StaticSubscriptionBook(double cellWidth)
        {
            if (!double.IsFinite(cellWidth) || cellWidth <= 0)
            {
                throw new ArgumentOutOfRangeException(nameof(cellWidth));
            }

            this.cellWidth = cellWidth;
        }

        /// <summary>实际受理的视域修订；初次受理及输入真实变化递增，即使净格差为空。</summary>
        public long ViewRevision { get; private set; }
        public int VisibleCount => visibleCells.Count;
        public int PreloadOnlyCount => preloadOnlyCells.Count;

        /// <summary>读取一个已受理关注格的互斥区带；未关注返回 Hidden。</summary>
        public Zone GetBand(CellKey cell)
        {
            return GetBand(cell, visibleCells, preloadOnlyCells);
        }

        /// <summary>
        /// 对真实视域更新生成每格唯一的净变化，变化顺序不承诺。
        /// caller 完全未变时不重新分类、不遍历关注格；实际视域变化但格集合相同时仍更新修订。
        /// changes 由调用方独占且可复用；失败或分类器异常时清空 changes，旧状态及修订保持不变。
        /// footprint 在一次读取及分类期间必须保持只读稳定。
        /// </summary>
        public bool TryUpdateView(ViewSpec view, List<StaticViewCellChange> changes)
        {
            ArgumentNullException.ThrowIfNull(changes);
            changes.Clear();

            long visibleVersion = view.VisibleFootprint?.Version ?? 0;
            long preloadVersion = view.PreloadFootprint?.Version ?? 0;
            if (hasView &&
                currentView.Visible == view.Visible &&
                currentView.Preload == view.Preload &&
                ReferenceEquals(currentView.VisibleFootprint, view.VisibleFootprint) &&
                ReferenceEquals(currentView.PreloadFootprint, view.PreloadFootprint) &&
                visibleFootprintVersion == visibleVersion &&
                preloadFootprintVersion == preloadVersion)
            {
                return true;
            }

            long revision = checked(ViewRevision + 1);
            if (!StaticCellResolver.TryResolveView(view, cellWidth, nextVisibleCells, nextPreloadOnlyCells))
            {
                return false;
            }

            try
            {
                AppendExistingChanges(visibleCells, Zone.Visible, changes);
                AppendExistingChanges(preloadOnlyCells, Zone.Preload, changes);
                AppendNewChanges(nextVisibleCells, Zone.Visible, changes);
                AppendNewChanges(nextPreloadOnlyCells, Zone.Preload, changes);
            }
            catch
            {
                changes.Clear();
                throw;
            }

            (visibleCells, nextVisibleCells) = (nextVisibleCells, visibleCells);
            (preloadOnlyCells, nextPreloadOnlyCells) = (nextPreloadOnlyCells, preloadOnlyCells);
            currentView = view;
            visibleFootprintVersion = visibleVersion;
            preloadFootprintVersion = preloadVersion;
            hasView = true;
            ViewRevision = revision;
            return true;
        }

        private void AppendExistingChanges(HashSet<CellKey> oldCells, Zone oldBand, List<StaticViewCellChange> changes)
        {
            foreach (CellKey cell in oldCells)
            {
                Zone newBand = GetBand(cell, nextVisibleCells, nextPreloadOnlyCells);
                if (newBand != oldBand)
                {
                    changes.Add(new StaticViewCellChange(cell, oldBand, newBand));
                }
            }
        }

        private void AppendNewChanges(HashSet<CellKey> newCells, Zone newBand, List<StaticViewCellChange> changes)
        {
            foreach (CellKey cell in newCells)
            {
                if (GetBand(cell, visibleCells, preloadOnlyCells) == Zone.Hidden)
                {
                    changes.Add(new StaticViewCellChange(cell, Zone.Hidden, newBand));
                }
            }
        }

        private static Zone GetBand(CellKey cell, HashSet<CellKey> visible, HashSet<CellKey> preload)
        {
            if (visible.Contains(cell))
            {
                return Zone.Visible;
            }

            return preload.Contains(cell) ? Zone.Preload : Zone.Hidden;
        }
    }
}
