using System;
using System.Collections.Generic;
using UnityEngine;

namespace AOITest
{
    /// <summary>将跨帧观察者的最终身份级变化接入既有相机区域、预取及租约契约。</summary>
    internal sealed partial class CameraBucketInterest
    {
        private AoiObserverHistory incrementalHistory;
        private HashSet<int> historyInsideSlots, historyPreviewSlots, historyChangedSlots;
        private float historyMinY, historyMaxY, historyMargin;
        private Bounds historyInner, historyOuter;
        private bool historyHasView, historyPlanesReady;
        private int historyCapacity;
        private long historyRevision;
        private Func<Bounds, bool> historyFrustumTest;
        /// <summary>
        /// 消费一份已封存的世界版本，仅以最终身份和区带更新既有集合。
        /// 精判在此路径内完成；上层仍使用原Desired/Prewarm/MoveInterest，不改资源归属。
        /// </summary>
        public void EvaluateIncremental(Camera camera, SelectedAoi aoi, float previewMargin, int capacity, AoiGridObserver observer, AoiMembershipFrame frame, bool precise)
        {
            AoiObserverHistory history = observer.History;
            bool first = !ReferenceEquals(incrementalHistory, history);
            bool cameraChanged = CameraChanged(camera);
            if (first || cameraChanged || historyMinY != aoi.MinEventY || historyMaxY != aoi.MaxEventY || historyMargin != previewMargin)
            {
                historyHasView = TryViewVolume(camera, aoi.MinEventY, aoi.MaxEventY, out historyInner);
                historyOuter = historyInner;
                if (historyHasView)
                {
                    historyOuter.Expand(new Vector3(previewMargin * 2, 0, previewMargin * 2));
                }

                historyMinY = aoi.MinEventY;
                historyMaxY = aoi.MaxEventY;
                historyMargin = previewMargin;
            }

            if (precise && (first || cameraChanged || !historyPlanesReady))
            {
                GeometryUtility.CalculateFrustumPlanes(camera, planes);
            }

            historyPlanesReady = precise;
            if (historyFrustumTest == null)
            {
                historyFrustumTest = TestHistoryFrustum;
            }

            observer.Advance(frame, historyInner, historyOuter, historyHasView, precise, cameraChanged || first, historyFrustumTest);
            if (historyInsideSlots == null)
            {
                historyInsideSlots = new HashSet<int>();
                historyPreviewSlots = new HashSet<int>();
                historyChangedSlots = new HashSet<int>();
            }

            changedIds.Clear();
            historyChangedSlots.Clear();
            if (first)
            {
                // 新观察策略不清空已有表现状态：以旧发布区带为基线，并合并新历史首帧变化。
                historyInsideSlots.Clear();
                historyInsideSlots.UnionWith(insideIds);
                historyPreviewSlots.Clear();
                historyPreviewSlots.UnionWith(previewIds);
                historyChangedSlots.UnionWith(priorIds);
            }

            foreach (AoiZoneChange change in history.ZoneChanges)
            {
                historyChangedSlots.Add(change.Entity.Slot);
            }

            bool membershipChanged = first;
            foreach (int slot in historyChangedSlots)
            {
                // 旧代离开、新代进入可能在同一slot且排序不保证；只读取权威当前代次的最终区带。
                int next = entities.IsAlive(slot) ? history.GetZone(new ObserverEntityKey(slot, entities[slot].EntityId)) : 0;
                if (zones[slot] == next)
                {
                    continue;
                }

                membershipChanged = true;
                historyInsideSlots.Remove(slot);
                historyPreviewSlots.Remove(slot);
                if (next == 2)
                {
                    historyInsideSlots.Add(slot);
                }
                else if (next == 1)
                {
                    historyPreviewSlots.Add(slot);
                }

                ChangeZone(slot, next);
            }

            if (membershipChanged)
            {
                insideIds.Clear();
                previewIds.Clear();
                priorIds.Clear();
                insideIds.AddRange(historyInsideSlots);
                previewIds.AddRange(historyPreviewSlots);
                priorIds.AddRange(insideIds);
                priorIds.AddRange(previewIds);
            }

            if (membershipChanged || historyCapacity != capacity || insideIds.Count > capacity && (cameraChanged || historyRevision != entities.Revision))
            {
                // 保留既有超容量距离+slot选择，不让精确显示资格改变Desired租约候选。
                if (insideIds.Count > capacity)
                {
                    foreach (int slot in insideIds)
                    {
                        priorityDistance[slot] = entities[slot].Bounds.SqrDistance(camera.transform.position);
                    }

                    insideIds.Sort(priority);
                }

                if (epoch == int.MaxValue)
                {
                    Array.Clear(innerMarks, 0, innerMarks.Length);
                    Array.Clear(outerMarks, 0, outerMarks.Length);
                    Array.Clear(exactMarks, 0, exactMarks.Length);
                    Array.Clear(desiredMarks, 0, desiredMarks.Length);
                    epoch = 0;
                }

                epoch++;
                desiredIds.Clear();
                for (int i = 0; i < Mathf.Min(capacity, insideIds.Count); i++)
                {
                    int slot = insideIds[i];
                    desiredIds.Add(slot);
                    desiredMarks[slot] = epoch;
                }
            }

            incrementalHistory = history;
            historyCapacity = capacity;
            historyRevision = entities.Revision;
            previousView = camera.worldToCameraMatrix;
            previousProjection = camera.projectionMatrix;
            hasCamera = true;
            ExactReady = precise;
            LastPlaneTests = history.ExactTests;
        }

        /// <summary>释放观察历史引用，保留既有区域和租约基线；下次由所选策略刷新精确资格。</summary>
        public void EndIncrementalEvaluation()
        {
            incrementalHistory = null;
            historyPlanesReady = false;
            ExactReady = false;
        }

        private bool TestHistoryFrustum(Bounds body) => GeometryUtility.TestPlanesAABB(planes, body);
    }
}
