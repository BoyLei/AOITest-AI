using System;
using System.Collections.Generic;
using O2.Horizon;
using UnityEngine;

namespace AOITest
{
    // Adapter only. Horizon's streaming and lease state stay outside this benchmark.
    /// <summary>
    /// 将 Horizon 网格结构封装成统一的候选查询接口。
    /// </summary>
    public sealed class HorizonGridCandidate : IActiveAoiCandidate
    {
        private const float CellSize = 8f;
        private const float IndexLimit = 1_000_000f;
        private const float MaxQueryRadius = 256f;
        private const int MaxCellsPerBody = 1024;
        private readonly WorldGrid world = new WorldGrid(Vector3.zero, CellSize);
        private readonly Dictionary<CellCoord, List<int>> buckets = new Dictionary<CellCoord, List<int>>();
        private readonly HashSet<CellCoord> candidates = new HashSet<CellCoord>();
        private readonly List<int> unindexed = new List<int>();
        private Bounds[] bodies = Array.Empty<Bounds>();
        private int[] seen = Array.Empty<int>();
        private int stamp;
        private bool[] active;
        public string Name => "Horizon WorldGrid (adapter only)";

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.BeforeSceneLoad)]
        private static void Register() => AoiRegistry.Register(() => new HorizonGridCandidate());
        public void Build(Bounds[] input) => Build(input, null);
        public void Build(Bounds[] input, bool[] active)
        {
            this.active = active;
            if (input == null)
            {
                throw new ArgumentNullException(nameof(input));
            }

            bodies = (Bounds[])input.Clone();
            buckets.Clear();
            unindexed.Clear();
            seen = new int[bodies.Length];
            stamp = 0;
            for (int i = 0; i < bodies.Length; i++)
            {
                if (active != null && !active[i])
                {
                    continue;
                }

                if (TryGetRange(bodies[i], out var min, out var max))
                {
                    ChangeCells(i, min, max, false, default, default, true);
                }
                else
                {
                    unindexed.Add(i);
                }
            }
        }

        private bool TryGetRange(Bounds body, out CellCoord min, out CellCoord max)
        {
            min = max = default;
            if (!IsIndexable(body))
            {
                return false;
            }

            min = world.CoordAt(body.min);
            max = world.CoordAt(body.max);
            return (long)(max.X - min.X + 1) * (max.Z - min.Z + 1) <= MaxCellsPerBody;
        }

        private void ChangeCells(int id, CellCoord min, CellCoord max, bool hasExcludedRange, CellCoord excludedMin, CellCoord excludedMax, bool add)
        {
            for (int z = min.Z; z <= max.Z; z++)
            {
                for (int x = min.X; x <= max.X; x++)
                {
                    if (hasExcludedRange && x >= excludedMin.X && x <= excludedMax.X && z >= excludedMin.Z && z <= excludedMax.Z)
                    {
                        continue;
                    }

                    var cell = new CellCoord(x, z);
                    if (add)
                    {
                        if (!buckets.TryGetValue(cell, out var ids))
                        {
                            ids = new List<int>();
                            buckets.Add(cell, ids);
                        }

                        ids.Add(id);
                    }
                    else
                    {
                        buckets[cell].Remove(id);
                    }
                }
            }
        }

        /// <summary>
        /// 根据新旧占格范围更新成员关系；超出索引约束的实体仍走精确线性补查。
        /// </summary>
        public void Update(Bounds[] updated) => Update(updated, null);
        public void Update(Bounds[] updated, bool[] active)
        {
            if (updated == null || updated.Length != bodies.Length)
            {
                throw new ArgumentException("Moving snapshot must match the built entity count.", nameof(updated));
            }

            for (int id = 0; id < bodies.Length; id++)
            {
                bool wasAlive = this.active == null || this.active[id];
                bool isAlive = active == null || active[id];
                if (!wasAlive && !isAlive)
                {
                    continue;
                }

                bool wasIndexed = TryGetRange(bodies[id], out var oldMin, out var oldMax) && wasAlive;
                bool isIndexed = TryGetRange(updated[id], out var newMin, out var newMax) && isAlive;
                if (wasIndexed && isIndexed && oldMin == newMin && oldMax == newMax)
                {
                    continue;
                }

                if (wasIndexed)
                {
                    ChangeCells(id, oldMin, oldMax, isIndexed, newMin, newMax, false);
                }
                else if (wasAlive && (!isAlive || isIndexed))
                {
                    unindexed.Remove(id);
                }

                if (isIndexed)
                {
                    ChangeCells(id, newMin, newMax, wasIndexed, oldMin, oldMax, true);
                }
                else if (isAlive && (!wasAlive || wasIndexed))
                {
                    unindexed.Add(id);
                }
            }

            this.active = active;
            bodies = updated;
        }

        public void Query(Bounds volume, List<int> results)
        {
            if (results == null)
            {
                throw new ArgumentNullException(nameof(results));
            }

            results.Clear();
            // The circle encloses the XZ rectangle; add a rounding margin for large coordinates.
            Vector3 e = volume.extents;
            float radius = Mathf.Sqrt(e.x * e.x + e.z * e.z) + CellSize * 0.25f;
            if (!IsIndexable(volume) || radius > MaxQueryRadius)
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

            if (stamp == int.MaxValue)
            {
                Array.Clear(seen, 0, seen.Length);
                stamp = 0;
            }

            stamp++;
            candidates.Clear();
            world.CellsInCircle(volume.center, radius, candidates);
            foreach (CellCoord cell in candidates)
            {
                if (!buckets.TryGetValue(cell, out var ids))
                {
                    continue;
                }

                foreach (int id in ids)
                {
                    if (seen[id] == stamp)
                    {
                        continue;
                    }

                    seen[id] = stamp;
                    if (bodies[id].Intersects(volume))
                    {
                        results.Add(id);
                    }
                }
            }

            foreach (int id in unindexed)
            {
                if (bodies[id].Intersects(volume))
                {
                    results.Add(id);
                }
            }
        }

        private static bool IsIndexable(Bounds b)
        {
            Vector3 c = b.center, e = b.extents;
            return Mathf.Abs(c.x) <= IndexLimit && Mathf.Abs(c.y) <= IndexLimit && Mathf.Abs(c.z) <= IndexLimit && e.x >= 0f && e.x <= IndexLimit && e.y >= 0f && e.y <= IndexLimit && e.z >= 0f && e.z <= IndexLimit;
        }
    }
}
