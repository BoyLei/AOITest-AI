using System;
using UnityEngine;

namespace AOITest
{
    /// <summary>
    /// 使用独立种子推进逻辑实体的随机死亡及延迟重生，不持有表现对象。
    /// </summary>
    internal sealed class EntityLifecycle
    {
        private readonly EntityCatalog entities;
        private readonly System.Random random;
        private readonly double[] respawnAt;
        private double time;
        public long DeathCount { get; private set; }
        public long RespawnCount { get; private set; }

        public EntityLifecycle(EntityCatalog entities, int seed)
        {
            this.entities = entities;
            random = new System.Random(seed);
            respawnAt = new double[entities.Count];
        }

        /// <summary>
        /// 死亡率为每存活实体每秒的危险率；禁用死亡时传 0，已有死亡仍按期恢复。
        /// 固定种子、参数与 dt 序列得到可复现的事件。
        /// </summary>
        public bool Advance(float deltaTime, float deathsPerSecond, float minDelay, float maxDelay)
        {
            if (deltaTime <= 0 || float.IsNaN(deltaTime) || float.IsInfinity(deltaTime))
            {
                return false;
            }

            time += deltaTime;
            double probability = 1 - Math.Exp(-Math.Max(0, deathsPerSecond) * deltaTime);
            minDelay = AoiConfig.FiniteClamp(minDelay, .05f, 120, 1);
            maxDelay = AoiConfig.FiniteClamp(maxDelay, minDelay, 120, 5);
            bool changed = false;
            for (int slot = 0; slot < entities.Count; slot++)
            {
                if (!entities.IsAlive(slot))
                {
                    if (time >= respawnAt[slot] && entities.TryRespawn(slot))
                    {
                        RespawnCount++;
                        changed = true;
                    }

                    continue;
                }

                if (probability > 0 && random.NextDouble() < probability && entities.TryDespawn(slot, entities[slot].EntityId))
                {
                    respawnAt[slot] = time + minDelay + random.NextDouble() * (maxDelay - minDelay);
                    DeathCount++;
                    changed = true;
                }
            }

            return changed;
        }
    }
}
