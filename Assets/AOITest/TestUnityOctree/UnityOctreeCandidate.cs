using System;
using System.Collections.Generic;
using UnityEngine;

namespace AOITest
{
    /// <summary>
    /// 将 UnityOctree 空间索引封装成统一的候选查询接口。
    /// </summary>
    public sealed class UnityOctreeCandidate : IActiveAoiCandidate
    {
        private const float IndexLimit = 1_000_000f;
        private readonly List<int> coarse = new List<int>(128);
        private Bounds[] bodies = Array.Empty<Bounds>();
        private global::PointOctree<int> tree;
        private float biggestBodyRadius;
        private bool[] active;
        public string Name => "UnityOctree";

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.BeforeSceneLoad)]
        private static void Register() => AoiRegistry.Register(() => new UnityOctreeCandidate());
        public void Build(Bounds[] input) => Build(input, null);
        public void Build(Bounds[] input, bool[] active)
        {
            this.active = active;
            if (input == null)
            {
                throw new ArgumentNullException(nameof(input));
            }

            bodies = (Bounds[])input.Clone();
            tree = null;
            biggestBodyRadius = 0f;
            int activeCount = 0;
            for (int i = 0; i < bodies.Length; i++)
            {
                if (active != null && !active[i])
                {
                    continue;
                }

                activeCount++;
                if (!IsIndexable(bodies[i]))
                {
                    return;
                }

                biggestBodyRadius = Mathf.Max(biggestBodyRadius, bodies[i].extents.magnitude);
            }

            var newTree = new global::PointOctree<int>(64f, Vector3.zero, 4f);
            for (int i = 0; i < bodies.Length; i++)
            {
                if (active != null && !active[i])
                {
                    continue;
                }

                Vector3 center = bodies[i].center;
                newTree.Add(i, center);
            }

            if (newTree.Count == activeCount)
            {
                tree = newTree;
            }

            if (coarse.Capacity < bodies.Length)
            {
                coarse.Capacity = bodies.Length;
            }
        }

        /// <summary>
        /// 根据最新 Bounds 更新点索引；原坐标由适配器快照维护，调用者不必保留旧数组。
        /// 仅中心真实变动的实体执行原生 Remove 和 Add，尺寸变动只刷新查询扩张范围。
        /// </summary>
        public void Update(Bounds[] updated) => Update(updated, null);
        public void Update(Bounds[] updated, bool[] active)
        {
            if (updated == null)
            {
                throw new ArgumentNullException(nameof(updated));
            }

            if (updated.Length != bodies.Length)
            {
                throw new ArgumentException("Dynamic update must keep the built entity count.", nameof(updated));
            }

            if (tree == null)
            {
                Build(updated, active);
                return;
            }

            bool sizeChanged = false;
            int activeCount = 0;
            for (int i = 0; i < updated.Length; i++)
            {
                bool wasAlive = this.active == null || this.active[i];
                bool isAlive = active == null || active[i];
                if (!wasAlive && !isAlive)
                {
                    continue;
                }

                if (isAlive)
                {
                    activeCount++;
                }

                Bounds body = updated[i];
                if (isAlive && !IsIndexable(body))
                {
                    // Build 保留既有线性回退契约，避免查询部分更新的树。
                    Build(updated, active);
                    return;
                }

                Bounds previous = bodies[i];
                if (wasAlive != isAlive || !previous.extents.Equals(body.extents))
                {
                    sizeChanged = true;
                }

                Vector3 previousCenter = previous.center;
                Vector3 center = body.center;
                if (wasAlive && isAlive && previousCenter.Equals(center))
                {
                    continue;
                }

                if (wasAlive && !tree.Remove(i, previousCenter))
                {
                    Debug.LogWarning("UnityOctree dynamic removal failed; rebuilding the index.");
                    Build(updated, active);
                    return;
                }

                if (isAlive)
                {
                    tree.Add(i, center);
                }
            }

            if (tree.Count != activeCount)
            {
                Debug.LogWarning("UnityOctree dynamic insertion count mismatch; rebuilding the index.");
                Build(updated, active);
                return;
            }

            if (sizeChanged)
            {
                biggestBodyRadius = 0f;
                for (int i = 0; i < updated.Length; i++)
                {
                    if (active == null || active[i])
                    {
                        biggestBodyRadius = Mathf.Max(biggestBodyRadius, updated[i].extents.magnitude);
                    }
                }
            }

            this.active = active;
            // 复用内部快照，避免每 tick Clone 或引用下一轮会被覆盖的输入缓冲区。
            Array.Copy(updated, bodies, updated.Length);
        }

        public void Query(Bounds volume, List<int> results)
        {
            if (results == null)
            {
                throw new ArgumentNullException(nameof(results));
            }

            results.Clear();
            if (tree == null || !IsIndexable(volume))
            {
                for (int i = 0; i < bodies.Length; i++)
                {
                    if ((active == null || active[i]) && bodies[i].Intersects(volume))
                    {
                        results.Add(i);
                    }
                }

                return;
            }

            // If the AABBs touch, some common point is within a half-diagonal of both centers.
            // Expand by the biggest indexed body; an unexpanded radius would miss large bounds.
            Vector3 center = volume.center;
            float radius = volume.extents.magnitude + biggestBodyRadius;
            // Conservative floating-point slack; final bounds intersection removes false positives.
            radius += 0.001f + 0.000002f * (IndexLimit + radius);
            coarse.Clear();
            tree.GetNearbyNonAlloc(center, radius, coarse);
            for (int i = 0; i < coarse.Count; i++)
            {
                int id = coarse[i];
                if (bodies[id].Intersects(volume))
                {
                    results.Add(id);
                }
            }
        }

        private static bool IsIndexable(Bounds bounds)
        {
            var c = bounds.center;
            var e = bounds.extents;
            return Mathf.Abs(c.x) <= IndexLimit && Mathf.Abs(c.y) <= IndexLimit && Mathf.Abs(c.z) <= IndexLimit && e.x >= 0f && e.x <= IndexLimit && e.y >= 0f && e.y <= IndexLimit && e.z >= 0f && e.z <= IndexLimit;
        }
    }
}
