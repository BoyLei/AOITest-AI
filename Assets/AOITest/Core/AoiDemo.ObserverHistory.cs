using UnityEngine;

namespace AOITest
{
    /// <summary>第七算法的可选观察历史帧调度；仅在LateUpdate统一评估和资源发布。</summary>
    public sealed partial class AoiDemo
    {
        [SerializeField, Tooltip("第七算法可选004.2观察者跨帧增量。关闭时走已实测的003完整相机粗格查询；不改变资源池。")]
        private bool useObserverHistory;
        private AoiGridObserver observerHistory;
        private bool observerHistoryOpen, observerHistoryAborted;
        private int observerLastCommittedFrame = -1;
        private bool ObserverHistoryRequested => CameraBucketMode && useObserverHistory;
        public bool ObserverHistoryActive => observerHistory != null;

        private void PrepareObserverHistory()
        {
            if (!ObserverHistoryRequested)
            {
                StopObserverHistory();
                return;
            }

            if (observerHistory == null)
            {
                observerHistory = aoi.CreateObserverHistory();
                observerLastCommittedFrame = -1;
                dirty = true;
            }

            if (!observerHistoryOpen)
            {
                // 粗模式不需要全域BodyDirty；若精确开关在本帧中变化，不完整日志会强制全Inside精判。
                aoi.BeginObserverHistory(preciseFrustum);
                observerHistoryOpen = true;
            }

            observerHistoryAborted = false;
        }

        private void CommitObserverHistory()
        {
            if (observerLastCommittedFrame == Time.frameCount)
            {
                return;
            }

            if (!observerHistoryOpen)
            {
                // 通常由Update开启；此入口仅为当前已启用策略的同帧提交。
                aoi.BeginObserverHistory(preciseFrustum);
                observerHistoryOpen = true;
            }

            if (aoi.HasPendingEvents)
            {
                committedEventChanges |= aoi.FlushEvents();
                lastIndexedRevision = entities.Revision;
            }

            AoiMembershipFrame frame = aoi.SealObserverHistory();
            observerHistoryOpen = false;
            EvaluateCameraBucketsCore(frame);
            observerLastCommittedFrame = Time.frameCount;
        }

        private void OnDisable()
        {
            // 禁用演示对象可能跳过本帧LateUpdate；废弃未发布观察事务，下次重新建立历史。
            StopObserverHistory();
        }

        private void StopObserverHistory()
        {
            if (observerHistory == null)
            {
                return;
            }

            observerHistoryAborted = observerHistoryOpen;
            aoi.AbortObserverHistory();
            cameraInterest?.EndIncrementalEvaluation();
            observerHistory = null;
            observerHistoryOpen = false;
            observerLastCommittedFrame = -1;
            // 不丢弃 CameraBucketInterest/租约；切回003时以旧已发布区带对照新完整候选。
            cameraInterestRevision = -1;
            dirty = true;
        }
    }
}
