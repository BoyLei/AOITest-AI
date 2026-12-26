using System;
using System.Collections.Generic;
using UnityEngine;

namespace AOITest
{
    /// <summary>两个实际量化格矩形的值签名，同视域不重建格集合。</summary>
    internal readonly struct ObserverViewRegion : IEquatable<ObserverViewRegion>
    {
        public readonly bool Valid;
        private readonly ObserverCellKey fineMin, fineMax, coarseMin, coarseMax;
        public ObserverViewRegion(bool valid, ObserverCellKey fineMin, ObserverCellKey fineMax, ObserverCellKey coarseMin, ObserverCellKey coarseMax)
        {
            Valid = valid;
            this.fineMin = fineMin;
            this.fineMax = fineMax;
            this.coarseMin = coarseMin;
            this.coarseMax = coarseMax;
        }

        public bool Equals(ObserverViewRegion other) => Valid && other.Valid && fineMin.Equals(other.fineMin) && fineMax.Equals(other.fineMax) && coarseMin.Equals(other.coarseMin) && coarseMax.Equals(other.coarseMax);
    }

    /// <summary>双精度粗格闭区间；允许超出int的Large虚拟覆盖，不实际展开。</summary>
    internal readonly struct ObserverCoarseRange : IEquatable<ObserverCoarseRange>
    {
        private readonly double minX, maxX, minZ, maxZ;
        public ObserverCoarseRange(double minX, double maxX, double minZ, double maxZ)
        {
            this.minX = minX;
            this.maxX = maxX;
            this.minZ = minZ;
            this.maxZ = maxZ;
        }

        public bool Overlaps(ObserverCoarseRange other) => minX <= other.maxX && maxX >= other.minX && minZ <= other.maxZ && maxZ >= other.minZ;
        public bool Equals(ObserverCoarseRange other) => minX == other.minX && maxX == other.maxX && minZ == other.minZ && maxZ == other.maxZ;
    }

    /// <summary>
    /// 单个真实双层网格的观察状态适配器；将格快照与历史核心连接。
    /// Large仅量化范围变化时全查，静止时按LargeDirty检验；巨大查询安全回退。
    /// </summary>
    public sealed class AoiGridObserver
    {
        private readonly IncrementalLooseGridCandidate index;
        private readonly long session;
        private readonly AoiObserverHistory history = new AoiObserverHistory();
        private readonly HashSet<ObserverCellKey> innerCells = new HashSet<ObserverCellKey>();
        private readonly HashSet<ObserverCellKey> outerCells = new HashSet<ObserverCellKey>();
        private readonly HashSet<ObserverEntityKey> innerLarge = new HashSet<ObserverEntityKey>();
        private readonly HashSet<ObserverEntityKey> outerLarge = new HashSet<ObserverEntityKey>();
        private readonly List<ObserverEntityKey> bucket = new List<ObserverEntityKey>();
        private readonly List<int> fallbackSlots = new List<int>();
        private readonly Func<ObserverCellKey, IReadOnlyList<ObserverEntityKey>> readBucket;
        private readonly Func<ObserverEntityKey, bool> testBody;
        private AoiMembershipFrame frame;
        private Func<Bounds, bool> intersects;
        private ObserverCoarseRange priorInner, priorOuter;
        private ObserverViewRegion innerRegion, outerRegion;
        private bool hasPriorRange, priorFallback;
        public AoiObserverHistory History => history;
        public int LargeScans { get; private set; }
        public int LargeDirtyTests { get; private set; }
        public bool UsedFallback { get; private set; }

        public AoiGridObserver(IncrementalLooseGridCandidate index)
        {
            this.index = index ?? throw new ArgumentNullException(nameof(index));
            session = index.ObserverSession;
            readBucket = ReadBucket;
            testBody = TestBody;
        }

        /// <summary>同一已封存frame下更新观察者；无视域时清区域，精判需传真实Body谓词。</summary>
        public void Advance(AoiMembershipFrame frame, Bounds inner, Bounds outer, bool hasView, bool precise, bool cameraChanged, Func<Bounds, bool> intersectsFrustum)
        {
            if (session != index.ObserverSession)
            {
                throw new InvalidOperationException("Observer belongs to an earlier index session.");
            }

            index.RequireObserverSnapshot(frame);
            if (frame.Version <= history.Version || precise && intersectsFrustum == null)
            {
                throw new InvalidOperationException("Observer frame or precise predicate is invalid.");
            }

            this.frame = frame;
            intersects = intersectsFrustum;
            try
            {
                LargeScans = LargeDirtyTests = 0;
                UsedFallback = false;
                bool resetLarge = !frame.HasCompleteDeltas || !hasPriorRange || priorFallback || frame.PreviousVersion != history.Version;
                ObserverCoarseRange nextInner = default, nextOuter = default;
                ObserverViewRegion previousInnerRegion = innerRegion, previousOuterRegion = outerRegion;
                if (!hasView)
                {
                    innerCells.Clear();
                    outerCells.Clear();
                    innerRegion = outerRegion = default;
                    innerLarge.Clear();
                    outerLarge.Clear();
                }
                else
                {
                    bool fineInner = index.TryCollectObserverCells(frame, inner, innerCells, ref innerRegion);
                    bool fineOuter = index.TryCollectObserverCells(frame, outer, outerCells, ref outerRegion);
                    if (!fineInner || !fineOuter)
                    {
                        // 巨范围不展开真实格；全量原粗候选被视为单个虚拟命中，区带语义不变。
                        innerCells.Clear();
                        outerCells.Clear();
                        innerRegion = outerRegion = default;
                        index.CollectObserverFallback(frame, inner, fallbackSlots, innerLarge);
                        index.CollectObserverFallback(frame, outer, fallbackSlots, outerLarge);
                        UsedFallback = true;
                    }
                    else
                    {
                        nextInner = index.ObserverLargeRange(inner);
                        nextOuter = index.ObserverLargeRange(outer);
                        RefreshLarge(frame, nextInner, resetLarge || !priorInner.Equals(nextInner), innerLarge);
                        RefreshLarge(frame, nextOuter, resetLarge || !priorOuter.Equals(nextOuter), outerLarge);
                    }
                }

                bool sameCells = hasPriorRange && !UsedFallback && previousInnerRegion.Equals(innerRegion) && previousOuterRegion.Equals(outerRegion);
                history.AdvanceWithKnownView(frame, innerCells, outerCells, readBucket, innerLarge, outerLarge, precise, cameraChanged, testBody, sameCells);
                priorInner = nextInner;
                priorOuter = nextOuter;
                hasPriorRange = hasView && !UsedFallback;
                priorFallback = UsedFallback;
            }
            catch
            {
                // 核心状态仍在上次合法版本；缓存下次强制由实际Large快照恢复。
                hasPriorRange = false;
                innerRegion = outerRegion = default;
                throw;
            }
            finally
            {
                this.frame = default;
                intersects = null;
            }
        }

        private void RefreshLarge(AoiMembershipFrame frame, ObserverCoarseRange range, bool rescan, HashSet<ObserverEntityKey> destination)
        {
            if (rescan)
            {
                LargeScans += index.CollectObserverLarge(frame, range, destination);
                return;
            }

            foreach (ObserverEntityKey entity in frame.LargeDirty)
            {
                LargeDirtyTests++;
                if (index.ObserverLargeMatches(frame, entity, range))
                {
                    destination.Add(entity);
                }
                else
                {
                    destination.Remove(entity);
                }
            }
        }

        private IReadOnlyList<ObserverEntityKey> ReadBucket(ObserverCellKey cell)
        {
            index.CopyObserverBucket(frame, cell, bucket);
            return bucket;
        }

        private bool TestBody(ObserverEntityKey entity)
        {
            return index.TryReadObserverBody(frame, entity, out Bounds body) && intersects(body);
        }
    }
}
