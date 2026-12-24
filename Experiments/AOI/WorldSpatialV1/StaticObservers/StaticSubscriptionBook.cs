using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using WorldSpatial.V1.Contracts;
using WorldSpatial.V1.Ports;
using WorldSpatial.V1.StaticIndex;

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
            if (!TryPrepareView(view, changes, out PreparedView prepared))
            {
                return false;
            }

            InstallPreparedView(prepared);
            return true;
        }

        // Prepare uses only reusable next sets; every public read still sees the old book.
        internal bool TryPrepareView(ViewSpec view, List<StaticViewCellChange> changes, out PreparedView prepared)
        {
            ArgumentNullException.ThrowIfNull(changes);
            changes.Clear();
            prepared = default;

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

            prepared = new PreparedView(true, hasView, currentView, visibleFootprintVersion,
                preloadFootprintVersion, ViewRevision, view, visibleVersion, preloadVersion, revision);
            return true;
        }

        internal void InstallPreparedView(PreparedView prepared)
        {
            if (!prepared.Changed)
            {
                return;
            }

            SwapViewSets();
            currentView = prepared.Next;
            visibleFootprintVersion = prepared.NextVisibleVersion;
            preloadFootprintVersion = prepared.NextPreloadVersion;
            hasView = true;
            ViewRevision = prepared.NextRevision;
        }

        internal void RestorePreparedView(PreparedView prepared)
        {
            if (!prepared.Changed)
            {
                return;
            }

            SwapViewSets();
            currentView = prepared.Previous;
            visibleFootprintVersion = prepared.PreviousVisibleVersion;
            preloadFootprintVersion = prepared.PreviousPreloadVersion;
            hasView = prepared.HadView;
            ViewRevision = prepared.PreviousRevision;
        }

        private void SwapViewSets()
        {
            (visibleCells, nextVisibleCells) = (nextVisibleCells, visibleCells);
            (preloadOnlyCells, nextPreloadOnlyCells) = (nextPreloadOnlyCells, preloadOnlyCells);
        }

        internal readonly record struct PreparedView(bool Changed, bool HadView, ViewSpec Previous,
            long PreviousVisibleVersion, long PreviousPreloadVersion, long PreviousRevision, ViewSpec Next,
            long NextVisibleVersion, long NextPreloadVersion, long NextRevision);

        private void AppendExistingChanges(HashSet<CellKey> oldCells, Zone oldBand, List<StaticViewCellChange> changes)
        {
            foreach (CellKey cell in oldCells)
            {
#if C2_ATOMIC_TEST
                global::WorldSpatial.V1.Contracts.X07StructureDiagnostics.Count("New.Visit.Cell.StaticSubscriptionBook.167", 1);
#endif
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
#if C2_ATOMIC_TEST
                global::WorldSpatial.V1.Contracts.X07StructureDiagnostics.Count("New.Visit.Cell.StaticSubscriptionBook.179", 1);
#endif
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

    /// <summary>
    /// 多观察者静态关注格目录：为每个合法生命周期的观察者持有一个真实 V02 单观察者关注簿，
    /// 并只按实际净关注格差维护「格 → 关注该格的观察者」反向索引。
    /// 只保存局部簿数据，不访问世界、成员桶、实体、通知或调度；调用者负责事务与提交边界。
    /// </summary>
    public sealed class StaticObserverCellDirectory
    {
        private readonly WorldSession owner;
        private readonly double cellWidth;
        private readonly List<ObserverSlot> slots = new();
        private readonly List<int> freeSlots = new();
        private readonly Dictionary<CellKey, HashSet<ObserverHandle>> cellObservers = new();
        private readonly List<StaticViewCellChange> changeBuffer = new();
        private readonly bool hostIdentity;
        private readonly Dictionary<int, ObserverSlot> hostSlots = new();
        private readonly HashSet<CellKey> emptyHostCells = new();
        private readonly Stack<HashSet<ObserverHandle>> freeHostBuckets = new();
        private int observerCount;
        private int reverseCellCount;
        private int reverseEntryCount;

        /// <summary>绑定本世界会话与正有限格宽；无效构造参数立即拒绝。</summary>
        public StaticObserverCellDirectory(WorldSession owner, double cellWidth) : this(owner, cellWidth, false)
        {
        }

        internal StaticObserverCellDirectory(WorldSession owner, double cellWidth, bool hostIdentity)
        {
            if (owner.WorldId <= 0 || owner.SessionId <= 0)
            {
                throw new ArgumentOutOfRangeException(nameof(owner));
            }

            if (!double.IsFinite(cellWidth) || cellWidth <= 0)
            {
                throw new ArgumentOutOfRangeException(nameof(cellWidth));
            }

            this.owner = owner;
            this.cellWidth = cellWidth;
            this.hostIdentity = hostIdentity;
        }

        public WorldSession Owner => owner;
        public double CellWidth => cellWidth;

        /// <summary>当前处于合法生命周期的观察者数。</summary>
        public int ObserverCount => observerCount;

        /// <summary>反向索引中至少被一个观察者关注的格数；某格最后一人离开时只移除该格桶。</summary>
        public int ReverseCellCount => reverseCellCount;

        /// <summary>反向索引中「格 → 观察者」记录总数。</summary>
        public int ReverseEntryCount => reverseEntryCount;

        /// <summary>
        /// 注册一个独立观察者并建立其首订关注格与反向索引。
        /// 视域无效返回默认句柄，不占用槽位、不留正/反向记录；分类器异常原样传播且同样不留记录。
        /// </summary>
        public ObserverHandle RegisterObserver(ViewSpec view)
        {
            return RegisterObserver(view, changeBuffer);
        }

        /// <summary>注册并把该真实首订的净格差写入调用方复用列表。</summary>
        public ObserverHandle RegisterObserver(ViewSpec view, List<StaticViewCellChange> changes)
        {
            if (hostIdentity)
            {
                throw new InvalidOperationException("The host supplies the exact observer identity through its transaction.");
            }
            ArgumentNullException.ThrowIfNull(changes);
            StaticSubscriptionBook book = new(cellWidth);
            if (!book.TryUpdateView(view, changes))
            {
                return default;
            }

            int index;
            long generation;
            bool reuse = false;
            if (freeSlots.Count > 0)
            {
                int lastFree = freeSlots[^1];
                if (slots[lastFree].Generation < long.MaxValue)
                {
                    index = lastFree;
                    generation = slots[lastFree].Generation + 1;
                    reuse = true;
                }
                else
                {
                    freeSlots.RemoveAt(freeSlots.Count - 1);
                    index = slots.Count;
                    generation = 1;
                }
            }
            else
            {
                index = slots.Count;
                generation = 1;
            }

            ObserverHandle handle = new(owner, index, generation);
            ObserverSlot slot = new(handle, generation, book) { Alive = true };
            if (reuse)
            {
                slots[index] = slot;
                freeSlots.RemoveAt(freeSlots.Count - 1);
            }
            else
            {
                slots.Add(slot);
            }

            observerCount++;
            ApplyChanges(slot, changes);
            return handle;
        }

        /// <summary>
        /// 更新一个合法生命周期观察者的视域，并只按本次实际净关注格差调整正/反向记录。
        /// 未知、异世界或旧代句柄返回 InvalidHandle 且不会创建观察者；视域无效返回 InvalidInput；
        /// 分类器异常原样传播；两种失败都保留该观察者原有区带、关注格与反查。
        /// </summary>
        public WriteStatus UpdateObserver(ObserverHandle observer, ViewSpec view)
        {
            return UpdateObserver(observer, view, changeBuffer);
        }

        /// <summary>更新视域并返回同一次真实关注差；无效/无变化时列表不残留旧变化。</summary>
        public WriteStatus UpdateObserver(ObserverHandle observer, ViewSpec view, List<StaticViewCellChange> changes)
        {
            if (hostIdentity)
            {
                throw new InvalidOperationException("Host observer writes require a transaction.");
            }
            ArgumentNullException.ThrowIfNull(changes);
            changes.Clear();
            ObserverSlot? slot = FindAlive(observer);
            if (slot is null || slot.Book is null)
            {
                return WriteStatus.InvalidHandle;
            }

            if (!slot.Book.TryUpdateView(view, changes))
            {
                return WriteStatus.InvalidInput;
            }

            ApplyChanges(slot, changes);
            return WriteStatus.Queued;
        }

        /// <summary>
        /// 注销一个合法生命周期观察者，只移除该观察者自己的正向记录与反向记录；
        /// 某格最后一人离开时只移除该格桶，其他格与其他观察者不受影响，旧句柄此后永久失效。
        /// </summary>
        public WriteStatus UnregisterObserver(ObserverHandle observer)
        {
            if (hostIdentity)
            {
                throw new InvalidOperationException("Host observer writes require a transaction.");
            }
            ObserverSlot? slot = FindAlive(observer);
            if (slot is null)
            {
                return WriteStatus.InvalidHandle;
            }

            foreach (CellKey cell in slot.Cells)
            {
#if C2_ATOMIC_TEST
                global::WorldSpatial.V1.Contracts.X07StructureDiagnostics.Count("New.Visit.Slot.StaticSubscriptionBook.369", 1);
#endif
                DetachReverse(observer, cell);
            }

            slot.Cells.Clear();
            slot.Book = null;
            slot.Alive = false;
            freeSlots.Add(observer.Slot);
            observerCount--;
            return WriteStatus.Queued;
        }

        /// <summary>读取一个合法生命周期观察者在某格的关注区带；未知、异世界或旧代句柄返回 false。</summary>
        public bool TryGetBand(ObserverHandle observer, CellKey cell, out Zone band)
        {
            ObserverSlot? slot = FindAlive(observer);
            if (slot is null || slot.Book is null)
            {
                band = Zone.Hidden;
                return false;
            }

            band = slot.Book.GetBand(cell);
            return true;
        }

        /// <summary>校验完整观察者身份后借读区带，仅供单写者同步归约当前对象，不跨视域安装、回滚或注销。</summary>
        internal bool TryBorrowBands(ObserverHandle observer, out BandReader reader)
        {
            StaticSubscriptionBook? book = FindAlive(observer)?.Book;
            if (book is null)
            {
                reader = default;
                return false;
            }

            reader = new BandReader(book);
            return true;
        }

        /// <summary>只读区带视图，不向归约方暴露可变关注簿或格集合。</summary>
        internal readonly ref struct BandReader
        {
            private readonly StaticSubscriptionBook book;

            internal BandReader(StaticSubscriptionBook book)
            {
                this.book = book;
            }

            internal Zone GetBand(CellKey cell)
            {
                return book.GetBand(cell);
            }
        }

        /// <summary>把当前关注该格的全部观察者句柄追加到 destination，返回追加数；顺序不承诺。</summary>
        public int AppendCellObservers(CellKey cell, List<ObserverHandle> destination)
        {
            ArgumentNullException.ThrowIfNull(destination);
            if (!cellObservers.TryGetValue(cell, out HashSet<ObserverHandle>? observers))
            {
                return 0;
            }

            foreach (ObserverHandle observer in observers)
            {
#if C2_ATOMIC_TEST
                global::WorldSpatial.V1.Contracts.X07StructureDiagnostics.Count("New.Visit.Observer.StaticSubscriptionBook.405", 1);
#endif
                destination.Add(observer);
            }

            return observers.Count;
        }

        internal bool HasObserver(ObserverHandle observer) => FindAlive(observer) is not null;

        // Exactly one final host observer mutation per handle is prepared by the enclosing transaction.
        internal bool TryPrepareHostMutation(ObserverHandle observer, HostMutationKind kind, ViewSpec view,
            List<StaticViewCellChange> changes, out PreparedHostMutation prepared)
        {
            prepared = default;
            changes.Clear();
            if (!hostIdentity || observer.Owner != owner || observer.Slot < 0 || observer.Generation <= 0)
            {
                return false;
            }

            ObserverSlot? slot;
            if (kind == HostMutationKind.Register)
            {
                if (hostSlots.ContainsKey(observer.Slot))
                {
                    return false;
                }

                slot = new ObserverSlot(observer, observer.Generation, new StaticSubscriptionBook(cellWidth));
            }
            else
            {
                slot = FindAlive(observer);
                if (slot is null || slot.Book is null)
                {
                    return false;
                }
            }

            StaticSubscriptionBook.PreparedView book = default;
            if (kind == HostMutationKind.Remove)
            {
                foreach (CellKey cell in slot.Cells)
                {
#if C2_ATOMIC_TEST
                    global::WorldSpatial.V1.Contracts.X07StructureDiagnostics.Count("New.Visit.Slot.StaticSubscriptionBook.448", 1);
#endif
                    changes.Add(new StaticViewCellChange(cell, slot.Book!.GetBand(cell), Zone.Hidden));
                }
            }
            else if (!slot.Book!.TryPrepareView(view, changes, out book))
            {
                return false;
            }

            prepared = new PreparedHostMutation(slot, kind, book);
            return true;
        }

        // No external footprint/getter is invoked after the enclosing host's preparation phase.
        internal void InstallHostMutation(ref PreparedHostMutation prepared, List<StaticViewCellChange> changes)
        {
            ObserverSlot slot = prepared.Slot;
            if (prepared.Kind == HostMutationKind.Register)
            {
                hostSlots.Add(slot.Handle.Slot, slot);
                slot.Alive = true;
                observerCount++;
                prepared.EntryInstalled = true;
            }

            if (prepared.Kind != HostMutationKind.Remove)
            {
                slot.Book!.InstallPreparedView(prepared.Book);
                prepared.BookInstalled = true;
            }

            for (int i = 0; i < changes.Count; i++)
            {
#if C2_ATOMIC_TEST
                global::WorldSpatial.V1.Contracts.X07StructureDiagnostics.Count("New.Visit.Local.StaticSubscriptionBook.480", 1);
#endif
                ApplyHostReverseChange(slot, changes[i].Cell, changes[i].Old, changes[i].New);
                prepared.AppliedChanges++;
            }

            if (prepared.Kind == HostMutationKind.Remove)
            {
                if (!hostSlots.Remove(slot.Handle.Slot))
                {
                    throw new InvalidOperationException("Host observer slot disappeared during install.");
                }

                slot.Alive = false;
                observerCount--;
                prepared.EntryInstalled = true;
            }
        }

        internal void RestoreHostMutation(ref PreparedHostMutation prepared, List<StaticViewCellChange> changes)
        {
            ObserverSlot slot = prepared.Slot;
            if (prepared.Kind == HostMutationKind.Remove && prepared.EntryInstalled)
            {
                hostSlots.Add(slot.Handle.Slot, slot);
                slot.Alive = true;
                observerCount++;
            }

            for (int i = prepared.AppliedChanges - 1; i >= 0; i--)
            {
#if C2_ATOMIC_TEST
                global::WorldSpatial.V1.Contracts.X07StructureDiagnostics.Count("New.Visit.Local.StaticSubscriptionBook.509", 1);
#endif
                ApplyHostReverseChange(slot, changes[i].Cell, changes[i].New, changes[i].Old);
            }

            if (prepared.BookInstalled)
            {
                slot.Book!.RestorePreparedView(prepared.Book);
            }

            if (prepared.Kind == HostMutationKind.Register && prepared.EntryInstalled)
            {
                hostSlots.Remove(slot.Handle.Slot);
                slot.Alive = false;
                observerCount--;
            }

            prepared = default;
        }

        // Empty reverse buckets stay available only until the current transaction seals or rolls back.
        // This allows inverse writes to reuse their exact local bucket without allocating a replacement.
        internal void FinishHostMutations()
        {
            foreach (CellKey cell in emptyHostCells)
            {
#if C2_ATOMIC_TEST
                global::WorldSpatial.V1.Contracts.X07StructureDiagnostics.Count("New.Visit.Cell.StaticSubscriptionBook.533", 1);
#endif
                if (cellObservers.TryGetValue(cell, out HashSet<ObserverHandle>? observers) && observers.Count == 0)
                {
                    cellObservers.Remove(cell);
                    freeHostBuckets.Push(observers);
                }
            }
            emptyHostCells.Clear();
        }

        private void ApplyHostReverseChange(ObserverSlot slot, CellKey cell, Zone before, Zone after)
        {
            bool oldWatched = before != Zone.Hidden;
            bool newWatched = after != Zone.Hidden;
            if (oldWatched == newWatched)
            {
                return;
            }

            if (newWatched)
            {
                if (slot.Cells.Contains(cell))
                {
                    throw new InvalidOperationException("Duplicate host forward membership.");
                }

                bool created = !cellObservers.TryGetValue(cell, out HashSet<ObserverHandle>? observers);
                if (created)
                {
                    ReserveHostBucketReturn();
                    observers = freeHostBuckets.TryPop(out HashSet<ObserverHandle>? reused)
                        ? reused : new HashSet<ObserverHandle>();
                }
                if (observers!.Contains(slot.Handle))
                {
                    throw new InvalidOperationException("Duplicate host reverse membership.");
                }

                bool wasEmpty = observers.Count == 0;
                slot.Cells.Add(cell);
                bool reverseAdded = false;
                try
                {
                    observers.Add(slot.Handle);
                    reverseAdded = true;
                    if (created)
                    {
                        // Prepare cleanup tracking before inserting a new map entry.
                        emptyHostCells.Add(cell);
                        cellObservers.Add(cell, observers);
                    }
                }
                catch
                {
                    slot.Cells.Remove(cell);
                    if (reverseAdded)
                    {
                        observers.Remove(slot.Handle);
                    }
                    if (created)
                    {
                        freeHostBuckets.Push(observers);
                    }
                    throw;
                }

                reverseEntryCount++;
                if (wasEmpty)
                {
                    reverseCellCount++;
                }
                return;
            }

            if (!slot.Cells.Contains(cell) || !cellObservers.TryGetValue(cell, out HashSet<ObserverHandle>? existing) ||
                !existing.Contains(slot.Handle))
            {
                throw new InvalidOperationException("Missing host forward/reverse membership.");
            }

            if (existing.Count == 1)
            {
                ReserveHostBucketReturn();
                emptyHostCells.Add(cell);
                reverseCellCount--;
            }

            existing.Remove(slot.Handle);
            slot.Cells.Remove(cell);
            reverseEntryCount--;
        }

        // 在真实局部写前留出本事务的归还上界，确认阶段只归还，避免迟到的冷增长。
        private void ReserveHostBucketReturn()
        {
            freeHostBuckets.EnsureCapacity(checked(freeHostBuckets.Count + emptyHostCells.Count + 1));
        }

        internal enum HostMutationKind { Register, Update, Remove }

        internal struct PreparedHostMutation
        {
            internal PreparedHostMutation(ObserverSlot slot, HostMutationKind kind, StaticSubscriptionBook.PreparedView book)
            {
                Slot = slot;
                Kind = kind;
                Book = book;
            }

            internal ObserverSlot Slot;
            internal HostMutationKind Kind;
            internal StaticSubscriptionBook.PreparedView Book;
            internal int AppliedChanges;
            internal bool EntryInstalled;
            internal bool BookInstalled;
        }

        private ObserverSlot? FindAlive(ObserverHandle observer)
        {
            if (observer.Owner != owner || observer.Slot < 0 || observer.Generation <= 0)
            {
                return null;
            }

            if (hostIdentity)
            {
                return hostSlots.TryGetValue(observer.Slot, out ObserverSlot? bound) && bound.Alive &&
                    bound.Handle == observer ? bound : null;
            }
            if (observer.Slot >= slots.Count)
            {
                return null;
            }

            ObserverSlot candidate = slots[observer.Slot];
            return candidate.Alive && candidate.Handle == observer ? candidate : null;
        }

        private void ApplyChanges(ObserverSlot slot, List<StaticViewCellChange> changes)
        {
            foreach (StaticViewCellChange change in changes)
            {
#if C2_ATOMIC_TEST
                global::WorldSpatial.V1.Contracts.X07StructureDiagnostics.Count("New.Visit.Cell.StaticSubscriptionBook.674", 1);
#endif
                bool wasWatched = change.Old != Zone.Hidden;
                bool isWatched = change.New != Zone.Hidden;
                if (wasWatched == isWatched)
                {
                    continue;
                }

                if (isWatched)
                {
                    AttachCell(slot, change.Cell);
                }
                else
                {
                    DetachCell(slot, change.Cell);
                }
            }
        }

        private void AttachCell(ObserverSlot slot, CellKey cell)
        {
            if (!slot.Cells.Add(cell))
            {
                throw new InvalidOperationException("观察者已关注该格，正向记录不应重复登记。");
            }

            if (!cellObservers.TryGetValue(cell, out HashSet<ObserverHandle>? observers))
            {
                observers = new HashSet<ObserverHandle>();
                cellObservers.Add(cell, observers);
                reverseCellCount++;
            }

            if (!observers.Add(slot.Handle))
            {
                throw new InvalidOperationException("反向索引已存在该观察者记录。");
            }

            reverseEntryCount++;
        }

        private void DetachCell(ObserverSlot slot, CellKey cell)
        {
            if (!slot.Cells.Remove(cell))
            {
                throw new InvalidOperationException("观察者正向记录缺少该格。");
            }

            DetachReverse(slot.Handle, cell);
        }

        private void DetachReverse(ObserverHandle observer, CellKey cell)
        {
            if (!cellObservers.TryGetValue(cell, out HashSet<ObserverHandle>? observers) || !observers.Remove(observer))
            {
                throw new InvalidOperationException("反向索引缺少该观察者记录。");
            }

            reverseEntryCount--;
            if (observers.Count == 0)
            {
                cellObservers.Remove(cell);
                reverseCellCount--;
            }
        }

        /// <summary>单个观察者槽位：完整句柄、代次、真实 V02 关注簿与本观察者当前关注格正向记录。</summary>
        internal sealed class ObserverSlot
        {
            public ObserverSlot(ObserverHandle handle, long generation, StaticSubscriptionBook book)
            {
                Handle = handle;
                Generation = generation;
                Book = book;
            }

            public ObserverHandle Handle { get; }
            public long Generation { get; }
            public StaticSubscriptionBook? Book { get; set; }
            public bool Alive { get; set; }
            public HashSet<CellKey> Cells { get; } = new();
        }
    }
    /// <summary>本次真实普通桶探查、Large候选扫描和直接相关成员差量计数，三者均非候选数。</summary>
    public readonly record struct StaticCandidateReadStats
    {
        public StaticCandidateReadStats(int ordinaryCellReads, int largeCandidateScans, int relevantMemberChanges)
        {
            OrdinaryCellReads = ordinaryCellReads;
            LargeCandidateScans = largeCandidateScans;
            RelevantMemberChanges = relevantMemberChanges;
        }

        public int OrdinaryCellReads { get; }
        public int LargeCandidateScans { get; }
        public int RelevantMemberChanges { get; }
    }

    /// <summary>只读实际变化关注格的成员；真实成员差直接筛相关完整键，不查未变桶或全世界。</summary>
    public sealed class StaticAffectedMemberLookup
    {
        private readonly HashSet<BakedCell> changedSet = new();
        private readonly List<BakedCell> changedCells = new();
        private readonly HashSet<StaticKey> ordinary = new();
        private readonly HashSet<StaticKey> large = new();

        /// <summary>
        /// 消费指定观察者本次真实视域净差和当前静态事务准备差；失败清输出，无视域变化不读取任何桶。
        /// 候选是需要重算的完整键，包含已卸载旧键；计数和区带归约由后续职责处理。
        /// </summary>
        public bool TryCollect(StaticSpatialIndex index, StaticObserverCellDirectory directory,
            ObserverHandle observer, ReadOnlySpan<StaticViewCellChange> viewChanges,
            ReadOnlySpan<StaticMembershipDelta> memberChanges, HashSet<StaticKey> destination,
            out StaticCandidateReadStats stats)
        {
            return TryCollectCore(index, directory, observer, viewChanges, memberChanges, destination, false, out stats);
        }

        /// <summary>只有不请求探桶统计的宿主可省去空索引查询，视域和事务成员差仍按原契约验证。</summary>
        internal bool TryCollectCore(StaticSpatialIndex index, StaticObserverCellDirectory directory,
            ObserverHandle observer, ReadOnlySpan<StaticViewCellChange> viewChanges,
            ReadOnlySpan<StaticMembershipDelta> memberChanges, HashSet<StaticKey> destination,
            bool allowEmptyIndexSkip, out StaticCandidateReadStats stats)
        {
            ArgumentNullException.ThrowIfNull(index);
            ArgumentNullException.ThrowIfNull(directory);
            ArgumentNullException.ThrowIfNull(destination);
            if (!ReferenceEquals(destination.Comparer, EqualityComparer<StaticKey>.Default))
            {
                throw new ArgumentException("The destination must use the default full static-key comparer.", nameof(destination));
            }
            destination.Clear();
            stats = default;
            changedSet.Clear();
            changedCells.Clear();
            // 本次同步筛选期间目录不变，两个差量循环共用同一观察者的当前关注簿。
            if (index.Owner != directory.Owner || !directory.TryBorrowBands(observer, out StaticObserverCellDirectory.BandReader bands))
            {
                return false;
            }

            foreach (StaticViewCellChange change in viewChanges)
            {
#if C2_ATOMIC_TEST
                global::WorldSpatial.V1.Contracts.X07StructureDiagnostics.Count("New.Visit.Cell.StaticSubscriptionBook.806", 1);
#endif
                if (change.Cell.Layer != IndexLayer.Static || !IsBand(change.Old) || !IsBand(change.New) ||
                    change.Old == change.New || bands.GetBand(change.Cell) != change.New)
                {
                    return false;
                }
                BakedCell cell = new(change.Cell.X, change.Cell.Z);
                if (changedSet.Add(cell))
                {
                    changedCells.Add(cell);
                }
            }

            int relevant = 0;
            foreach (StaticMembershipDelta change in memberChanges)
            {
#if C2_ATOMIC_TEST
                global::WorldSpatial.V1.Contracts.X07StructureDiagnostics.Count("New.Visit.Cell.StaticSubscriptionBook.822", 1);
#endif
                if (change.Key.Owner != index.Owner || change.Key.SceneEpoch <= 0)
                {
                    destination.Clear();
                    return false;
                }
                CellKey cell = new(IndexLayer.Static, change.Cell.X, change.Cell.Z);
                Zone band = bands.GetBand(cell);
                if (changedSet.Contains(change.Cell) || band != Zone.Hidden)
                {
                    relevant++;
                    destination.Add(change.Key);
                }
            }

            int ordinaryReads = 0;
            int largeScans = 0;
            // 卸载末包后索引也可能为空，须同时排除全批及当前观察者的成员差。
            bool skipEmptyIndex = allowEmptyIndexSkip && memberChanges.IsEmpty && index.EntityCount == 0
                && index.BucketCount == 0 && index.LargeCount == 0 && index.PreparedMembershipChanges.IsEmpty;
            if (changedCells.Count != 0 && !skipEmptyIndex)
            {
                ReadOnlySpan<BakedCell> cells = CollectionsMarshal.AsSpan(changedCells);
                ordinaryReads = index.QueryOrdinaryCells(cells, ordinary);
                largeScans = index.QueryLargeCells(cells, changedSet, large);
                foreach (StaticKey key in ordinary)
                {
#if C2_ATOMIC_TEST
                    global::WorldSpatial.V1.Contracts.X07StructureDiagnostics.Count("New.Visit.Local.StaticSubscriptionBook.845", 1);
#endif
                    destination.Add(key);
                }
                foreach (StaticKey key in large)
                {
#if C2_ATOMIC_TEST
                    global::WorldSpatial.V1.Contracts.X07StructureDiagnostics.Count("New.Visit.Local.StaticSubscriptionBook.849", 1);
#endif
                    destination.Add(key);
                }
            }
            stats = new StaticCandidateReadStats(ordinaryReads, largeScans, relevant);
            return true;
        }

        private static bool IsBand(Zone zone) => zone is Zone.Visible or Zone.Preload or Zone.Hidden;
    }
}
