using System;
using System.Collections.Generic;
using UnityEngine;

namespace AOITest
{
    // 候选 ID 是 Bounds 数组槽号；Query 清空调用方结果后填入候选。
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
        // 按适配器类型替换工厂，避免同类重复登记；每次 Create 调用工厂创建候选；工厂需返回独立实例。
        private static readonly Dictionary<Type, Func<IAoiCandidate>> factories = new Dictionary<Type, Func<IAoiCandidate>>();
        public static void Register(Func<IAoiCandidate> factory)
        {
            if (factory == null)
            {
                throw new ArgumentNullException(nameof(factory));
            }

            factories[factory().GetType()] = factory;
        }

        public static List<IAoiCandidate> Create() => CreateInternal(false, 8);
        public static List<IAoiCandidate> Create(float incrementalFineCell) => CreateInternal(true, incrementalFineCell);
        private static List<IAoiCandidate> CreateInternal(bool includeIncremental, float incrementalFineCell)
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

            // 保留原六种算法的下拉索引，新实验网格追加在末尾。
            if (includeIncremental)
            {
                a.Add(new IncrementalLooseGridCandidate(incrementalFineCell));
            }

            return a;
        }
    }

    /// <summary>
    /// 以全量线性扫描提供候选查询基准。
    /// </summary>
    public sealed class LinearCandidate : IActiveAoiCandidate
    {
        private Bounds[] items;
        private bool[] active;
        public string Name => "Linear baseline";

        // 密集的活动槽列表；查询只扫描存活实体，注销通过反向索引交换尾元素。
        private readonly List<int> activeSlots = new List<int>();
        // 目录槽号→activeSlots 内位置，-1 表示死亡。交换尾元素后需同步反向位置。
        private int[] activeIndices;
        public void Build(Bounds[] bodies) => Build(bodies, null);
        public void Build(Bounds[] bodies, bool[] active)
        {
            items = bodies;
            this.active = active;
            activeSlots.Clear();
            if (active != null)
            {
                activeIndices = new int[bodies.Length];
                for (int slot = 0; slot < bodies.Length; slot++)
                {
                    activeIndices[slot] = -1;
                    if (active[slot])
                    {
                        activeIndices[slot] = activeSlots.Count;
                        activeSlots.Add(slot);
                    }
                }
            }
        }

        /// <summary>
        /// 切换为当前帧的稳定坐标快照；线性扫描不需要重建索引。
        /// </summary>
        public void Update(Bounds[] updated) => Update(updated, null);
        public void Update(Bounds[] updated, bool[] active)
        {
            if (updated == null || items == null || updated.Length != items.Length)
            {
                throw new ArgumentException("Moving snapshot must match the built entity count.", nameof(updated));
            }

            if ((this.active == null) != (active == null))
            {
                Build(updated, active);
                return;
            }

            // 完整掩码模式仍须逐槽比较死亡/重生，不是事件增量更新。
            if (active != null)
            {
                for (int slot = 0; slot < active.Length; slot++)
                {
                    if (this.active[slot] == active[slot])
                    {
                        continue;
                    }

                    if (active[slot])
                    {
                        activeIndices[slot] = activeSlots.Count;
                        activeSlots.Add(slot);
                    }
                    else
                    {
                        int index = activeIndices[slot];
                        int last = activeSlots[activeSlots.Count - 1];
                        activeSlots[index] = last;
                        activeIndices[last] = index;
                        activeSlots.RemoveAt(activeSlots.Count - 1);
                        activeIndices[slot] = -1;
                    }
                }
            }

            this.active = active;
            items = updated;
        }

        public void Query(Bounds volume, List<int> results)
        {
            results.Clear();
            if (active != null)
            {
                foreach (int slot in activeSlots)
                {
                    if (items[slot].Intersects(volume))
                    {
                        results.Add(slot);
                    }
                }

                return;
            }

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
    public sealed class GridCandidate : IActiveAoiCandidate
    {
        // 固定世界原点的 8m XZ 网格；与上层九宫格观察区域尺寸无关。
        private const float Cell = 8;
        // 一个实体 Bounds 可覆盖多个格，每格仅保存槽号。
        private Dictionary<long, List<int>> grid = new Dictionary<long, List<int>>();
        private Bounds[] items;
        private bool[] active;
        // 同一实体可能从多个桶命中；查询代号实现跨桶 O(1) 去重。
        private int[] seen;
        private int epoch;
        // 用 floor 而不是强转整数，保证负坐标落入正确的世界格。
        private static int Bucket(float v) => Mathf.FloorToInt(v / Cell);
        // 将两个有符号格坐标的位模式打包为唯一 64 位键，避免负 Z 符号扩展破坏 X。
        private static long Key(int x, int z) => ((long)x << 32) | (uint)z;
        public string Name => "XZ fixed-grid";

        public void Build(Bounds[] bodies) => Build(bodies, null);
        public void Build(Bounds[] bodies, bool[] active)
        {
            this.active = active;
            grid.Clear();
            items = bodies;
            seen = new int[bodies.Length];
            epoch = 0;
            for (int i = 0; i < bodies.Length; i++)
            {
                if (active != null && !active[i])
                {
                    continue;
                }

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
        public void Update(Bounds[] updated) => Update(updated, null);
        public void Update(Bounds[] updated, bool[] active)
        {
            if (updated == null || items == null || updated.Length != items.Length)
            {
                throw new ArgumentException("Moving snapshot must match the built entity count.", nameof(updated));
            }

            for (int id = 0; id < items.Length; id++)
            {
                bool wasAlive = this.active == null || this.active[id];
                bool isAlive = active == null || active[id];
                if (!wasAlive && !isAlive)
                {
                    continue;
                }

                var oldMin = items[id].min;
                var oldMax = items[id].max;
                var newMin = updated[id].min;
                var newMax = updated[id].max;
                // 闭区间覆盖允许边缘保守纳入相邻格，实际 Bounds 相交在查询阶段验证。
                int oldLeft = Bucket(oldMin.x), oldRight = Bucket(oldMax.x);
                int oldBottom = Bucket(oldMin.z), oldTop = Bucket(oldMax.z);
                int newLeft = Bucket(newMin.x), newRight = Bucket(newMax.x);
                int newBottom = Bucket(newMin.z), newTop = Bucket(newMax.z);
                if (wasAlive && isAlive && oldLeft == newLeft && oldRight == newRight && oldBottom == newBottom && oldTop == newTop)
                {
                    continue;
                }

                for (int z = oldBottom; wasAlive && z <= oldTop; z++)
                {
                    for (int x = oldLeft; x <= oldRight; x++)
                    {
                        if (!isAlive || x < newLeft || x > newRight || z < newBottom || z > newTop)
                        {
                            // 旧基准使用 List.Remove 线性查找，非新松散网格的反向槽 O(1) 删除。
                            grid[Key(x, z)].Remove(id);
                        }
                    }
                }

                for (int z = newBottom; isAlive && z <= newTop; z++)
                {
                    for (int x = newLeft; x <= newRight; x++)
                    {
                        if (!wasAlive || x < oldLeft || x > oldRight || z < oldBottom || z > oldTop)
                        {
                            Add(Key(x, z), id);
                        }
                    }
                }
            }

            this.active = active;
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
