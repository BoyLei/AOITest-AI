using System;
using System.Collections.Generic;
using UnityEngine;

namespace AOITest
{
    // IDs index immutable bodies. Query clears results and returns a conservative superset.
    /// <summary>
    /// 定义只返回保守候选 ID 的可替换空间查询接口。
    /// </summary>
    public interface IAoiCandidate
    {
        string Name { get; }

        void Build(Bounds[] bodies);
        void Query(Bounds volume, List<int> results);
    }

    /// <summary>
    /// 登记并创建可选 AOI 算法适配器。
    /// </summary>
    public static class AoiRegistry
    {
        private static readonly Dictionary<Type, Func<IAoiCandidate>> factories = new Dictionary<Type, Func<IAoiCandidate>>();
        public static void Register(Func<IAoiCandidate> factory)
        {
            if (factory == null)
            {
                throw new ArgumentNullException(nameof(factory));
            }

            factories[factory().GetType()] = factory;
        }

        public static List<IAoiCandidate> Create()
        {
            var a = new List<IAoiCandidate>
            {
                new LinearCandidate(),
                new GridCandidate()
            };
            foreach (var factory in factories.Values)
            {
                a.Add(factory());
            }

            if (a.Count > 2)
            {
                a.Sort(2, a.Count - 2, Comparer<IAoiCandidate>.Create((x, y) => string.CompareOrdinal(x.Name, y.Name)));
            }

            return a;
        }
    }

    /// <summary>
    /// 以全量线性扫描提供候选查询基准。
    /// </summary>
    public sealed class LinearCandidate : IAoiMovingCandidate
    {
        private Bounds[] items;
        public string Name => "Linear baseline";

        public void Build(Bounds[] bodies)
        {
            items = bodies;
        }

        /// <summary>
        /// 切换为当前帧的稳定坐标快照；线性扫描不需要重建索引。
        /// </summary>
        public void Update(Bounds[] updated)
        {
            if (updated == null || items == null || updated.Length != items.Length)
            {
                throw new ArgumentException("Moving snapshot must match the built entity count.", nameof(updated));
            }

            items = updated;
        }

        public void Query(Bounds volume, List<int> results)
        {
            results.Clear();
            for (int i = 0; i < items.Length; i++)
            {
                if (items[i].Intersects(volume))
                {
                    results.Add(i);
                }
            }
        }
    }

    /// <summary>
    /// 基于 XZ 固定网格索引高效查询候选实体。
    /// </summary>
    public sealed class GridCandidate : IAoiMovingCandidate
    {
        private const float Cell = 8;
        private Dictionary<long, List<int>> grid = new Dictionary<long, List<int>>();
        private Bounds[] items;
        private int[] seen;
        private int epoch;
        private static int Bucket(float v) => Mathf.FloorToInt(v / Cell);
        private static long Key(int x, int z) => ((long)x << 32) | (uint)z;
        public string Name => "XZ fixed-grid";

        public void Build(Bounds[] bodies)
        {
            grid.Clear();
            items = bodies;
            seen = new int[bodies.Length];
            epoch = 0;
            for (int i = 0; i < bodies.Length; i++)
            {
                var a = bodies[i].min;
                var b = bodies[i].max;
                for (int z = Bucket(a.z); z <= Bucket(b.z); z++)
                {
                    for (int x = Bucket(a.x); x <= Bucket(b.x); x++)
                    {
                        Add(Key(x, z), i);
                    }
                }
            }
        }

        private void Add(long key, int id)
        {
            if (!grid.TryGetValue(key, out var bucket))
            {
                bucket = new List<int>();
                grid.Add(key, bucket);
            }

            bucket.Add(id);
        }

        /// <summary>
        /// 保留相交网格中的登记，仅更新实体离开的和进入的格子。
        /// </summary>
        public void Update(Bounds[] updated)
        {
            if (updated == null || items == null || updated.Length != items.Length)
            {
                throw new ArgumentException("Moving snapshot must match the built entity count.", nameof(updated));
            }

            for (int id = 0; id < items.Length; id++)
            {
                var oldMin = items[id].min;
                var oldMax = items[id].max;
                var newMin = updated[id].min;
                var newMax = updated[id].max;
                int oldLeft = Bucket(oldMin.x), oldRight = Bucket(oldMax.x);
                int oldBottom = Bucket(oldMin.z), oldTop = Bucket(oldMax.z);
                int newLeft = Bucket(newMin.x), newRight = Bucket(newMax.x);
                int newBottom = Bucket(newMin.z), newTop = Bucket(newMax.z);
                if (oldLeft == newLeft && oldRight == newRight && oldBottom == newBottom && oldTop == newTop)
                {
                    continue;
                }

                for (int z = oldBottom; z <= oldTop; z++)
                {
                    for (int x = oldLeft; x <= oldRight; x++)
                    {
                        if (x < newLeft || x > newRight || z < newBottom || z > newTop)
                        {
                            grid[Key(x, z)].Remove(id);
                        }
                    }
                }

                for (int z = newBottom; z <= newTop; z++)
                {
                    for (int x = newLeft; x <= newRight; x++)
                    {
                        if (x < oldLeft || x > oldRight || z < oldBottom || z > oldTop)
                        {
                            Add(Key(x, z), id);
                        }
                    }
                }
            }

            items = updated;
        }

        public void Query(Bounds volume, List<int> results)
        {
            results.Clear();
            if (epoch == int.MaxValue)
            {
                Array.Clear(seen, 0, seen.Length);
                epoch = 0;
            }

            epoch++;
            var a = volume.min;
            var b = volume.max;
            for (int z = Bucket(a.z); z <= Bucket(b.z); z++)
            {
                for (int x = Bucket(a.x); x <= Bucket(b.x); x++)
                {
                    if (!grid.TryGetValue(Key(x, z), out var bucket))
                    {
                        continue;
                    }

                    foreach (int i in bucket)
                    {
                        if (seen[i] == epoch)
                        {
                            continue;
                        }

                        seen[i] = epoch;
                        if (items[i].Intersects(volume))
                        {
                            results.Add(i);
                        }
                    }
                }
            }
        }
    }
}
