using System;
using System.Collections.Generic;
using UnityEngine;

namespace AOITest
{
    /// <summary>
    /// 将有限相机视锥投影到实体高度带，通过粗格候选划分Inside和Preview。
    /// 负责逻辑观察集合及模拟预取元数据，不创建任何表现对象。
    /// </summary>
    internal sealed partial class CameraBucketInterest
    {
        private static readonly int[] edgeEnds =
        {
            0,
            1,
            1,
            2,
            2,
            3,
            3,
            0,
            4,
            5,
            5,
            6,
            6,
            7,
            7,
            4,
            0,
            4,
            1,
            5,
            2,
            6,
            3,
            7
        };
        private readonly EntityCatalog entities;
        private readonly Vector3[] corners = new Vector3[8];
        private readonly Plane[] planes = new Plane[6];
        private readonly int[] zones, innerMarks, outerMarks, exactMarks, desiredMarks;
        private readonly float[] priorityDistance;
        private readonly List<int> insideIds = new List<int>();
        private readonly List<int> previewIds = new List<int>();
        private readonly List<int> priorIds = new List<int>();
        private readonly List<int> desiredIds = new List<int>();
        private readonly List<int> changedIds = new List<int>();
        private readonly Dictionary<int, long> prefetched = new Dictionary<int, long>();
        private readonly List<int> prune = new List<int>();
        private readonly Comparison<int> priority;
        private Matrix4x4 previousView, previousProjection;
        private bool hasCamera;
        public bool ExactReady { get; private set; }
        public int LastPlaneTests { get; private set; }

        private int epoch;
        public IReadOnlyList<int> Inside => insideIds;
        public IReadOnlyList<int> Preview => previewIds;
        public IReadOnlyList<int> Desired => desiredIds;
        public IReadOnlyList<int> Changed => changedIds;
        public int PrefetchedCount => prefetched.Count;
        public int WaitingPreviewCount => Mathf.Max(0, previewIds.Count - prefetched.Count);
        public int CapacityDenied => insideIds.Count - desiredIds.Count;

        public CameraBucketInterest(EntityCatalog entities)
        {
            this.entities = entities;
            int count = entities.Count;
            zones = new int[count];
            innerMarks = new int[count];
            outerMarks = new int[count];
            exactMarks = new int[count];
            desiredMarks = new int[count];
            priorityDistance = new float[count];
            priority = ComparePriority;
        }

        public int Zone(int slot) => zones[slot];
        public bool IsDesired(int slot) => epoch != 0 && desiredMarks[slot] == epoch;
        public bool IntersectsFrustum(int slot)
        {
            if (!ExactReady)
            {
                return false;
            }

            if (incrementalHistory != null)
            {
                return entities.IsAlive(slot) && incrementalHistory.IsVisible(new ObserverEntityKey(slot, entities[slot].EntityId));
            }

            return epoch != 0 && exactMarks[slot] == epoch;
        }

        public bool IsVisible(int slot, bool precise) => zones[slot] == 2 && (!precise || IntersectsFrustum(slot));
        public bool CameraChanged(Camera camera) => !hasCamera || previousView != camera.worldToCameraMatrix || previousProjection != camera.projectionMatrix;
        /// <summary>保守投影视锥与权威实体高度带的交集；不会按主角色圆裁掉远端。</summary>
        public bool TryViewVolume(Camera camera, float minY, float maxY, out Bounds volume)
        {
            volume = default;
            if (minY > maxY || float.IsInfinity(minY) || float.IsInfinity(maxY))
            {
                return false;
            }

            // 本次 Unity 2022.3.62f3c1 实测中，正交相机的 CalculateFrustumCorners 返回了透视式角点；
            // 直接按相机视口的近远深度取世界坐标，保留正交与透视各自的投影几何。
            for (int face = 0; face < 2; face++)
            {
                float depth = face == 0 ? camera.nearClipPlane : camera.farClipPlane;
                for (int i = 0; i < 4; i++)
                {
                    float x = i == 2 || i == 3 ? 1 : 0;
                    float y = i == 1 || i == 2 ? 1 : 0;
                    corners[face * 4 + i] = camera.ViewportToWorldPoint(new Vector3(x, y, depth));
                }
            }

            bool any = false;
            for (int i = 0; i < corners.Length; i++)
            {
                if (corners[i].y >= minY && corners[i].y <= maxY)
                {
                    Include(corners[i], ref any, ref volume);
                }
            }

            for (int i = 0; i < edgeEnds.Length; i += 2)
            {
                Vector3 a = corners[edgeEnds[i]], b = corners[edgeEnds[i + 1]];
                AddIntersection(a, b, minY, ref any, ref volume);
                AddIntersection(a, b, maxY, ref any, ref volume);
            }

            if (any)
            {
                // 用很小的XZ保守余量覆盖角点浮点误差，Y在粗查询中不参与判定。
                volume.Expand(new Vector3(.02f, 0, .02f));
            }

            return any;
        }

        private static void AddIntersection(Vector3 a, Vector3 b, float y, ref bool any, ref Bounds volume)
        {
            if (a.y == b.y || y < Mathf.Min(a.y, b.y) || y > Mathf.Max(a.y, b.y))
            {
                return;
            }

            float t = (y - a.y) / (b.y - a.y);
            Include(Vector3.LerpUnclamped(a, b, t), ref any, ref volume);
        }

        private static void Include(Vector3 point, ref bool any, ref Bounds volume)
        {
            if (!any)
            {
                volume = new Bounds(point, Vector3.zero);
                any = true;
            }
            else
            {
                volume.Encapsulate(point);
            }
        }

        /// <summary>
        /// 更新粗Inside/Preview及共同的预算排序，不进行精确平面判定。
        /// 超容量按真实Bounds到相机距离、再按稳定槽位排序。
        /// </summary>
        public void Evaluate(Camera camera, SelectedAoi aoi, float previewMargin, int capacity)
        {
            incrementalHistory = null;
            if (epoch == int.MaxValue)
            {
                Array.Clear(innerMarks, 0, innerMarks.Length);
                Array.Clear(outerMarks, 0, outerMarks.Length);
                Array.Clear(exactMarks, 0, exactMarks.Length);
                Array.Clear(desiredMarks, 0, desiredMarks.Length);
                epoch = 0;
            }

            epoch++;
            ExactReady = false;
            LastPlaneTests = 0;
            insideIds.Clear();
            previewIds.Clear();
            desiredIds.Clear();
            changedIds.Clear();
            previousView = camera.worldToCameraMatrix;
            previousProjection = camera.projectionMatrix;
            hasCamera = true;
            if (TryViewVolume(camera, aoi.MinEventY, aoi.MaxEventY, out var volume))
            {
                aoi.QueryBucketMembers(volume, insideIds);
                volume.Expand(new Vector3(previewMargin * 2, 0, previewMargin * 2));
                aoi.QueryBucketMembers(volume, previewIds);
            }

            foreach (int slot in insideIds)
            {
                innerMarks[slot] = epoch;
                if (insideIds.Count > capacity)
                {
                    priorityDistance[slot] = entities[slot].Bounds.SqrDistance(camera.transform.position);
                }
            }

            for (int i = previewIds.Count - 1; i >= 0; i--)
            {
                int slot = previewIds[i];
                if (innerMarks[slot] == epoch)
                {
                    previewIds[i] = previewIds[previewIds.Count - 1];
                    previewIds.RemoveAt(previewIds.Count - 1);
                }
                else
                {
                    outerMarks[slot] = epoch;
                }
            }

            foreach (int slot in priorIds)
            {
                if (innerMarks[slot] != epoch && outerMarks[slot] != epoch)
                {
                    ChangeZone(slot, 0);
                }
            }

            priorIds.Clear();
            foreach (int slot in insideIds)
            {
                ChangeZone(slot, 2);
                priorIds.Add(slot);
            }

            foreach (int slot in previewIds)
            {
                ChangeZone(slot, 1);
                priorIds.Add(slot);
            }

            if (insideIds.Count > capacity)
            {
                insideIds.Sort(priority);
            }

            int count = Mathf.Min(capacity, insideIds.Count);
            for (int i = 0; i < count; i++)
            {
                int slot = insideIds[i];
                desiredIds.Add(slot);
                desiredMarks[slot] = epoch;
            }
        }

        /// <summary>仅精确显示模式调用，不改变粗候选、预算顺序或租约。</summary>
        public void RefreshExact(Camera camera)
        {
            GeometryUtility.CalculateFrustumPlanes(camera, planes);
            LastPlaneTests = 0;
            foreach (int slot in insideIds)
            {
                exactMarks[slot] = GeometryUtility.TestPlanesAABB(planes, entities[slot].Bounds) ? epoch : 0;
                LastPlaneTests++;
            }

            ExactReady = true;
        }

        private int ComparePriority(int left, int right)
        {
            int cmp = priorityDistance[left].CompareTo(priorityDistance[right]);
            return cmp != 0 ? cmp : left.CompareTo(right);
        }

        private void ChangeZone(int slot, int value)
        {
            if (zones[slot] != value)
            {
                zones[slot] = value;
                changedIds.Add(slot);
            }
        }

        /// <summary>模拟预取，限制每帧新增标记与总缓存条目；不实例化任何对象。</summary>
        public int Prewarm(int perFrameBudget, int cacheLimit)
        {
            prune.Clear();
            foreach (var pair in prefetched)
            {
                if (zones[pair.Key] != 1 || !entities.IsAlive(pair.Key) || entities[pair.Key].EntityId != pair.Value)
                {
                    prune.Add(pair.Key);
                }
            }

            foreach (int slot in prune)
            {
                prefetched.Remove(slot);
            }

            prune.Clear();
            if (prefetched.Count > cacheLimit)
            {
                foreach (int slot in prefetched.Keys)
                {
                    if (prefetched.Count - prune.Count <= cacheLimit)
                    {
                        break;
                    }

                    prune.Add(slot);
                }

                foreach (int slot in prune)
                {
                    prefetched.Remove(slot);
                }
            }

            int added = 0;
            foreach (int slot in previewIds)
            {
                if (perFrameBudget <= 0 || prefetched.Count >= cacheLimit)
                {
                    break;
                }

                if (!prefetched.ContainsKey(slot))
                {
                    prefetched.Add(slot, entities[slot].EntityId);
                    perFrameBudget--;
                    added++;
                }
            }

            return added;
        }
    }
}
