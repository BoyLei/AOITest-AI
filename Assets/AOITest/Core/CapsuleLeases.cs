using System;
using System.Collections.Generic;
using UnityEngine;

namespace AOITest
{
    // Pure lease book: exact disk over lattice. Per-row intervals produce only entering/exiting IDs.
    /// <summary>
    /// 按创建半径维护胶囊表现租约和可回收槽位。
    /// </summary>
    internal sealed class CapsuleLeases
    {
        private readonly AoiConfig config;
        public int Capacity { get; }

        private float[] outsideSince;
        public int PendingInside { get; private set; }
        public int RetainedOutside { get; private set; }

        private readonly int[] slots, denseIndex;
        private readonly long[] leasedEntityIds;
        private readonly Stack<int> free;
        private readonly List<int> active;
        private int[] low, high, nextLow, nextHigh;
        private Vector2 center = new Vector2(float.NaN, float.NaN);
        public IReadOnlyList<int> Active => active;

        public readonly List<int> ReleasedSlots, ReleasedIds, AcquiredIds;
        public int Slot(int id) => slots[id];
        public int Moves { get; private set; }
        public int ReusedLastMove { get; private set; }

        public CapsuleLeases(AoiConfig config) : this(config, config.Capacity)
        {
        }

        public CapsuleLeases(AoiConfig config, int capacity)
        {
            this.config = config;
            Capacity = capacity;
            slots = new int[config.Count];
            leasedEntityIds = new long[config.Count];
            denseIndex = new int[config.Count];
            low = new int[config.Side];
            high = new int[config.Side];
            nextLow = new int[config.Side];
            nextHigh = new int[config.Side];
            free = new Stack<int>(Capacity);
            active = new List<int>(Capacity);
            ReleasedSlots = new List<int>(Capacity);
            ReleasedIds = new List<int>(Capacity);
            AcquiredIds = new List<int>(Capacity);
            Array.Fill(slots, -1);
            Array.Fill(high, -1);
            Array.Fill(denseIndex, -1);
            for (int i = Capacity - 1; i >= 0; i--)
            {
                free.Push(i);
            }
        }

        private bool Within(int x, float dz, Vector2 c)
        {
            float dx = (x + .5f) * config.Spacing - c.x;
            return dx * dx + dz * dz <= config.Activation * config.Activation;
        }

        private void Interval(int z, Vector2 c, out int lo, out int hi)
        {
            int side = config.Side;
            float r = config.Activation;
            float dz = (z + .5f) * config.Spacing - c.y, remainder = r * r - dz * dz;
            lo = 0;
            hi = -1;
            if (remainder < 0)
            {
                return;
            }

            float h = Mathf.Sqrt(remainder);
            lo = Mathf.Clamp(Mathf.CeilToInt((c.x - h) / config.Spacing - .5f), 0, side);
            hi = Mathf.Clamp(Mathf.FloorToInt((c.x + h) / config.Spacing - .5f), -1, side - 1);
            while (lo > 0 && Within(lo - 1, dz, c))
            {
                lo--;
            }

            while (hi + 1 < side && Within(hi + 1, dz, c))
            {
                hi++;
            }

            while (lo <= hi && !Within(lo, dz, c))
            {
                lo++;
            }

            while (hi >= lo && !Within(hi, dz, c))
            {
                hi--;
            }

            if (lo > hi)
            {
                lo = 0;
                hi = -1;
            }
        }

        private void Release(int id)
        {
            int i = denseIndex[id], last = active[active.Count - 1], slot = slots[id];
            active[i] = last;
            denseIndex[last] = i;
            active.RemoveAt(active.Count - 1);
            slots[id] = -1;
            leasedEntityIds[id] = 0;
            denseIndex[id] = -1;
            free.Push(slot);
            ReleasedSlots.Add(slot);
            ReleasedIds.Add(id);
        }

        private void Acquire(int id)
        {
            if (free.Count == 0)
            {
                throw new InvalidOperationException("Capsule slot capacity exceeded");
            }

            slots[id] = free.Pop();
            denseIndex[id] = active.Count;
            active.Add(id);
            AcquiredIds.Add(id);
        }

        private void Delta(int z, int a, int b, int c, int d, bool acquire)
        {
            if (c > d)
            {
                for (int x = a; x <= b; x++)
                {
                    Apply(z * config.Side + x, acquire);
                }

                return;
            }

            for (int x = a; x <= Math.Min(b, c - 1); x++)
            {
                Apply(z * config.Side + x, acquire);
            }

            for (int x = Math.Max(a, d + 1); x <= b; x++)
            {
                Apply(z * config.Side + x, acquire);
            }
        }

        private void Apply(int id, bool acquire)
        {
            if (acquire)
            {
                Acquire(id);
            }
            else
            {
                Release(id);
            }
        }

        public int Reset()
        {
            int count = active.Count;
            ReleasedSlots.Clear();
            ReleasedIds.Clear();
            AcquiredIds.Clear();
            while (active.Count != 0)
            {
                Release(active[active.Count - 1]);
            }

            ReleasedSlots.Clear();
            ReleasedIds.Clear();
            AcquiredIds.Clear();
            ReusedLastMove = 0;
            Array.Fill(low, 0);
            Array.Fill(high, -1);
            center = new Vector2(float.NaN, float.NaN);
            return count;
        }

        /// <summary>
        /// 动态实体的租约以真实位置为准；只处理增减，不重建已有表现。
        /// </summary>
        public bool MoveDynamic(Vector2 target, EntityCatalog entities)
        {
            ReleasedSlots.Clear();
            ReleasedIds.Clear();
            AcquiredIds.Clear();
            Moves++;
            float radiusSquared = config.Activation * config.Activation;
            for (int i = active.Count - 1; i >= 0; i--)
            {
                int id = active[i];
                var position = entities[id].Position;
                float dx = position.x - target.x;
                float dz = position.z - target.y;
                if (!entities.IsAlive(id) || (leasedEntityIds[id] != 0 && leasedEntityIds[id] != entities[id].EntityId) || dx * dx + dz * dz > radiusSquared)
                {
                    Release(id);
                }
                else
                {
                    leasedEntityIds[id] = entities[id].EntityId;
                }
            }

            for (int id = 0; id < entities.Count; id++)
            {
                if (!entities.IsAlive(id))
                {
                    continue;
                }

                if (slots[id] >= 0)
                {
                    continue;
                }

                var position = entities[id].Position;
                float dx = position.x - target.x;
                float dz = position.z - target.y;
                if (dx * dx + dz * dz <= radiusSquared)
                {
                    Acquire(id);
                    leasedEntityIds[id] = entities[id].EntityId;
                }
            }

            ReusedLastMove = Math.Min(ReleasedSlots.Count, AcquiredIds.Count);
            return ReleasedSlots.Count + AcquiredIds.Count > 0;
        }

        /// <summary>
        /// 新相机策略：Inside已选集合优先，离开立即不授权显示但保留短暂租约，
        /// 超时或容量压力回收。Preview/Outside不新建视图。
        /// </summary>
        public bool MoveInterest(CameraBucketInterest interest, EntityCatalog entities, float now, float hold, int createBudget)
        {
            if (outsideSince == null)
            {
                outsideSince = new float[config.Count];
                Array.Fill(outsideSince, -1f);
            }

            ReleasedSlots.Clear();
            ReleasedIds.Clear();
            AcquiredIds.Clear();
            Moves++;
            for (int i = active.Count - 1; i >= 0; i--)
            {
                int id = active[i];
                if (!entities.IsAlive(id) || leasedEntityIds[id] != entities[id].EntityId)
                {
                    Release(id);
                    continue;
                }

                if (interest.IsDesired(id))
                {
                    outsideSince[id] = -1;
                    continue;
                }

                if (interest.Zone(id) == 2)
                {
                    // 当前Inside超出容量，优先让给已选择的候选。
                    Release(id);
                    continue;
                }

                if (outsideSince[id] < 0)
                {
                    outsideSince[id] = now;
                }

                if (now - outsideSince[id] >= hold)
                {
                    Release(id);
                }
            }

            int missing = 0;
            foreach (int id in interest.Desired)
            {
                if (slots[id] < 0)
                {
                    missing++;
                }
            }

            int need = Mathf.Min(missing, createBudget);
            for (int i = active.Count - 1; i >= 0 && free.Count < need; i--)
            {
                int id = active[i];
                if (!interest.IsDesired(id))
                {
                    Release(id);
                }
            }

            foreach (int id in interest.Desired)
            {
                if (createBudget <= 0 || free.Count == 0)
                {
                    break;
                }

                if (slots[id] < 0)
                {
                    Acquire(id);
                    leasedEntityIds[id] = entities[id].EntityId;
                    outsideSince[id] = -1f;
                    createBudget--;
                }
            }

            PendingInside = missing - AcquiredIds.Count;
            RetainedOutside = 0;
            foreach (int id in active)
            {
                if (!interest.IsDesired(id))
                {
                    RetainedOutside++;
                }
            }

            ReusedLastMove = Math.Min(ReleasedSlots.Count, AcquiredIds.Count);
            return ReleasedSlots.Count + AcquiredIds.Count > 0;
        }

        public bool Move(Vector2 p)
        {
            ReleasedSlots.Clear();
            ReleasedIds.Clear();
            AcquiredIds.Clear();
            ReusedLastMove = 0;
            if (center.Equals(p))
            {
                return false;
            }

            center = p;
            Moves++;
            for (int z = 0; z < config.Side; z++)
            {
                Interval(z, p, out nextLow[z], out nextHigh[z]);
                Delta(z, low[z], high[z], nextLow[z], nextHigh[z], false);
            }

            for (int z = 0; z < config.Side; z++)
            {
                Delta(z, nextLow[z], nextHigh[z], low[z], high[z], true);
            }

            ReusedLastMove = Math.Min(ReleasedSlots.Count, AcquiredIds.Count);
            var swap = low;
            low = nextLow;
            nextLow = swap;
            swap = high;
            high = nextHigh;
            nextHigh = swap;
            return ReleasedSlots.Count + AcquiredIds.Count > 0;
        }
    }
}
