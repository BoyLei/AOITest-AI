using System;
using System.Collections.Generic;
using UnityEngine;

namespace AOITest
{
    // Original Grid2D stays untouched; this wrapper adapts its fixed 3x3 query to a rectangular XZ volume.
    /// <summary>
    /// 将 Mirror 网格结构封装成统一的候选查询接口。
    /// </summary>
    public sealed class MirrorGridCandidate : IActiveAoiCandidate
    {
        private const float CellSize = 32f;
        private Mirror.Grid2D<int> grid;
        private readonly HashSet<int> neighbours = new HashSet<int>();
        private Bounds[] bodies;
        private Vector2Int minOccupied, maxOccupied;
        private float extentX, extentZ;
        private bool[] active;
        public string Name => "Mirror Grid2D (rectangular adapter)";

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.BeforeSceneLoad)]
        private static void Register() => AoiRegistry.Register(() => new MirrorGridCandidate());
        private static Vector2Int Cell(float x, float z) => new Vector2Int(Mathf.FloorToInt(x / CellSize), Mathf.FloorToInt(z / CellSize));
        public void Build(Bounds[] input) => Build(input, null);
        public void Build(Bounds[] input, bool[] active)
        {
            this.active = active;
            bodies = input;
            grid = new Mirror.Grid2D<int>(Mathf.Max(1, Mathf.Min(4096, bodies.Length)));
            Populate();
        }

        private void Populate()
        {
            extentX = extentZ = 0;
            minOccupied = new Vector2Int(int.MaxValue, int.MaxValue);
            maxOccupied = new Vector2Int(int.MinValue, int.MinValue);
            for (var i = 0; i < bodies.Length; i++)
            {
                if (active != null && !active[i])
                {
                    continue;
                }

                Bounds body = bodies[i];
                var cell = Cell(body.center.x, body.center.z);
                grid.Add(cell, i);
                minOccupied = Vector2Int.Min(minOccupied, cell);
                maxOccupied = Vector2Int.Max(maxOccupied, cell);
                extentX = Mathf.Max(extentX, body.extents.x);
                extentZ = Mathf.Max(extentZ, body.extents.z);
            }
        }

        /// <summary>
        /// 原版 Grid2D 没有逐对象 Remove。实体跨格时清空集合并批量重填；
        /// 没有跨格时仅切换最新包围盒快照，保证格内移动查询准确。
        /// </summary>
        public void Update(Bounds[] updated) => Update(updated, null);
        public void Update(Bounds[] updated, bool[] active)
        {
            if (updated == null || bodies == null || updated.Length != bodies.Length)
            {
                throw new ArgumentException("Moving snapshot must match the built entity count.", nameof(updated));
            }

            bool crossedCell = false;
            float maxExtentX = 0f, maxExtentZ = 0f;
            for (int id = 0; id < bodies.Length; id++)
            {
                bool wasAlive = this.active == null || this.active[id];
                bool isAlive = active == null || active[id];
                if (wasAlive != isAlive)
                {
                    crossedCell = true;
                    break;
                }

                if (!isAlive)
                {
                    continue;
                }

                Vector3 previous = bodies[id].center;
                Vector3 current = updated[id].center;
                if (Cell(previous.x, previous.z) != Cell(current.x, current.z))
                {
                    crossedCell = true;
                    break;
                }

                maxExtentX = Mathf.Max(maxExtentX, updated[id].extents.x);
                maxExtentZ = Mathf.Max(maxExtentZ, updated[id].extents.z);
            }

            this.active = active;
            bodies = updated;
            if (crossedCell)
            {
                grid.ClearNonAlloc();
                Populate();
            }
            else
            {
                extentX = maxExtentX;
                extentZ = maxExtentZ;
            }
        }

        public void Query(Bounds volume, List<int> results)
        {
            results.Clear();
            if (bodies == null || bodies.Length == 0)
            {
                return;
            }

            var min = Vector2Int.Max(minOccupied, Cell(volume.min.x - extentX, volume.min.z - extentZ));
            var max = Vector2Int.Min(maxOccupied, Cell(volume.max.x + extentX, volume.max.z + extentZ));
            if (min.x > max.x || min.y > max.y)
            {
                return;
            }

            // A patch centered on [start+1] spans [start..start+2]. Patches are disjoint and excess
            // cells in the last patch are harmless after Bounds filtering. Long counters avoid int wrap.
            long patchesX = ((long)max.x - min.x + 3) / 3;
            long patchesY = ((long)max.y - min.y + 3) / 3;
            if (patchesX > bodies.Length / 9L / patchesY || max.x >= int.MaxValue - 3 || max.y >= int.MaxValue - 3 || min.x <= int.MinValue + 3 || min.y <= int.MinValue + 3)
            {
                for (var i = 0; i < bodies.Length; i++)
                {
                    if ((active == null || active[i]) && volume.Intersects(bodies[i]))
                    {
                        results.Add(i);
                    }
                }

                return;
            }

            for (long x = min.x; x <= max.x; x += 3)
            {
                for (long z = min.y; z <= max.y; z += 3)
                {
                    grid.GetWithNeighbours(new Vector2Int((int)(x + 1), (int)(z + 1)), neighbours);
                    foreach (int i in neighbours)
                    {
                        if ((active == null || active[i]) && volume.Intersects(bodies[i]))
                        {
                            results.Add(i);
                        }
                    }
                }
            }
        }
    }
}
