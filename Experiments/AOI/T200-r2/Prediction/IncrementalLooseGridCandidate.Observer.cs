using System;
using System.Collections.Generic;
using UnityEngine;

namespace AOITest
{
    /// <summary>双层网格的可选观察事务与固定世界格快照访问；旧比较路径默认不开启。</summary>
    public sealed partial class IncrementalLooseGridCandidate
    {
        private AoiMembershipJournal observerJournal;
        private AoiMembershipJournal reusableObserverJournal;
        private AoiMembershipStorage observerStorage;
        private bool observerFrameOpen;
        private bool observerCaptureBodyDirty;
        private AoiMembershipFrame publishedObserverFrame;
        private long observerVersion;
        private long observerSession;
        internal long ObserverSession => observerSession;

        /// <summary>在所有本帧FlushDirty前开启日志；一帧允许多次Flush，末尾一次Seal。</summary>
        public void BeginObserverFrame(bool captureDeltas = true, bool captureBodyDirty = true)
        {
            if (observerFrameOpen)
            {
                throw new InvalidOperationException("Previous observer frame is still open.");
            }

            // 下一事务开始时旧Frame失效，确保没有任何观察者读取已复用缓冲。
            observerStorage?.Invalidate();
            if (observerStorage == null)
            {
                observerStorage = new AoiMembershipStorage();
            }
            else
            {
                observerStorage.Reset();
            }

            publishedObserverFrame = default;
            observerFrameOpen = true;
            TransactionPredictionReasons = PredictionInvalidation.None;
            BeginBodyPublication();
            observerCaptureBodyDirty = captureDeltas && captureBodyDirty;
            if (captureDeltas)
            {
                if (reusableObserverJournal == null)
                {
                    reusableObserverJournal = new AoiMembershipJournal(observerVersion, observerStorage, captureBodyDirty);
                }
                else
                {
                    reusableObserverJournal.Restart(observerVersion, captureBodyDirty);
                }

                observerJournal = reusableObserverJournal;
            }
        }

        /// <summary>所有已队列变更发布完后封存同一桶快照；多个观察者可依次读取。</summary>
        public AoiMembershipFrame SealObserverFrame()
        {
            if (!observerFrameOpen || PendingCount != 0)
            {
                throw new InvalidOperationException("Open observer transaction and flush pending index changes first.");
            }

            long version = checked(observerVersion + 1);
            publishedObserverFrame = observerJournal != null ? observerJournal.Seal(version) : new AoiMembershipFrame(observerVersion, version, observerStorage, false, false);
            observerJournal = null;
            observerFrameOpen = false;
            observerCaptureBodyDirty = false;
            observerVersion = version;
            CommitBodyPublication();
            return publishedObserverFrame;
        }

        /// <summary>结束观察跟踪；已有历史不可继续使用，下一次需创建新的观察器。</summary>
        public void StopObserverTracking()
        {
            if (observerFrameOpen)
            {
                throw new InvalidOperationException("Seal the open observer frame before stopping.");
            }

            ResetObserverTracking();
        }

        /// <summary>策略或世界被替换时废弃尚未发布的观察事务，不删除逻辑索引和待处理事件。</summary>
        internal void AbortObserverTracking()
        {
            ResetObserverTracking();
        }

        private void ResetObserverTracking()
        {
            observerJournal = null;
            observerFrameOpen = false;
            observerCaptureBodyDirty = false;
            observerStorage?.Invalidate();
            publishedObserverFrame = default;
            observerStorage?.Reset();
            observerVersion = 0;
            observerSession = checked(observerSession + 1);
            dualClock = 0;
            presentationClock=-1;
            lastRegisteredEntry = null;
            TransactionPredictionReasons = PredictionInvalidation.None;
        }

        private void RequireObserverWrite()
        {
            if (!observerFrameOpen && publishedObserverFrame.IsValid)
            {
                throw new InvalidOperationException("Begin the next observer frame before changing the published bucket snapshot.");
            }
        }

        internal void RequireObserverSnapshot(AoiMembershipFrame frame)
        {
            if (!frame.Matches(publishedObserverFrame))
            {
                throw new InvalidOperationException("Observer frame no longer matches the index snapshot.");
            }
        }

        private static ObserverEntityKey ObserverKey(Entry entry) => new ObserverEntityKey(entry.Slot, entry.Generation);
        private static ObserverCellKey ObserverKey(CellKey key) => new ObserverCellKey(key.Layer, key.X, key.Z);
        /// <summary>量化为原查询的细粗格覆盖；超预算时调用原安全查询，不枚举巨型坐标范围。</summary>
        internal bool TryCollectObserverCells(AoiMembershipFrame frame, Bounds volume, HashSet<ObserverCellKey> destination, ref ObserverViewRegion cached)
        {
            RequireObserverSnapshot(frame);
            if (!ValidBounds(volume))
            {
                throw new ArgumentException("Invalid observer volume.", nameof(volume));
            }

            CellRange fine = Range(volume, fineCell);
            CellRange coarse = Range(volume, coarseCell);
            var region = new ObserverViewRegion(fine.Valid && coarse.Valid, new ObserverCellKey(FineLayer, fine.MinX, fine.MinZ), new ObserverCellKey(FineLayer, fine.MaxX, fine.MaxZ), new ObserverCellKey(CoarseLayer, coarse.MinX, coarse.MinZ), new ObserverCellKey(CoarseLayer, coarse.MaxX, coarse.MaxZ));
            long visitLimit = Math.Max(64L, 2L * buckets.Count);
            if (!fine.Fits(visitLimit) || !coarse.Fits(visitLimit))
            {
                cached = default;
                destination.Clear();
                return false;
            }

            if (cached.Equals(region))
            {
                return true;
            }

            destination.Clear();
            AddObserverCells(FineLayer, fine, destination);
            AddObserverCells(CoarseLayer, coarse, destination);
            cached = region;
            return true;
        }

        private static void AddObserverCells(int layer, CellRange range, HashSet<ObserverCellKey> destination)
        {
            for (long z = range.MinZ; z <= range.MaxZ; z++)
            {
                for (long x = range.MinX; x <= range.MaxX; x++)
                {
                    destination.Add(new ObserverCellKey(layer, (int)x, (int)z));
                }
            }
        }

        internal void CopyObserverBucket(AoiMembershipFrame frame, ObserverCellKey key, List<ObserverEntityKey> destination)
        {
            RequireObserverSnapshot(frame);
            destination.Clear();
            if (buckets.TryGetValue(new CellKey(key.Layer, key.X, key.Z), out var bucket))
            {
                foreach (Entry entry in bucket)
                {
                    destination.Add(ObserverKey(entry));
                }
            }
        }

        internal bool TryReadObserverBody(AoiMembershipFrame frame, ObserverEntityKey entity, out Bounds body)
        {
            RequireObserverSnapshot(frame);
            if (entries.TryGetValue(entity.Slot, out var entry) && entry.Alive && entry.Generation == entity.Generation)
            {
                body = entry.Body;
                return true;
            }

            body = default;
            return false;
        }

        internal ObserverCoarseRange ObserverLargeRange(Bounds volume)
        {
            Vector3 min = volume.min, max = volume.max;
            return new ObserverCoarseRange(Math.Floor((double)min.x / coarseCell), Math.Floor((double)max.x / coarseCell), Math.Floor((double)min.z / coarseCell), Math.Floor((double)max.z / coarseCell));
        }

        internal int CollectObserverLarge(AoiMembershipFrame frame, ObserverCoarseRange range, HashSet<ObserverEntityKey> destination)
        {
            RequireObserverSnapshot(frame);
            destination.Clear();
            foreach (Entry entry in large)
            {
                if (range.Overlaps(ObserverLargeRange(entry.Fat)))
                {
                    destination.Add(ObserverKey(entry));
                }
            }

            return large.Count;
        }

        internal bool ObserverLargeMatches(AoiMembershipFrame frame, ObserverEntityKey entity, ObserverCoarseRange range)
        {
            RequireObserverSnapshot(frame);
            return entries.TryGetValue(entity.Slot, out var entry) && entry.Alive && entry.Generation == entity.Generation && entry.Layer == LargeLayer && range.Overlaps(ObserverLargeRange(entry.Fat));
        }

        internal void CollectObserverFallback(AoiMembershipFrame frame, Bounds volume, List<int> slots, HashSet<ObserverEntityKey> destination)
        {
            RequireObserverSnapshot(frame);
            destination.Clear();
            QueryBucketMembers(volume, slots);
            foreach (int slot in slots)
            {
                destination.Add(ObserverKey(entries[slot]));
            }
        }
    }
}
