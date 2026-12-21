using UnityEngine;

namespace AOITest
{
    /// <summary>
    /// 用固定种子的速度和方向，在各自出生格内驱动逻辑实体往复移动。
    /// 保留格内身份对应关系，以便三个表现后端共用原有状态纹理。
    /// </summary>
    internal sealed class EntityMotion
    {
        private readonly EntityCatalog entities;
        private readonly Vector3[] origins;
        private readonly Vector3[] directions;
        private readonly float[] speeds;
        private readonly float[] phases;
        private readonly float amplitude;
        private readonly bool[] moving;
        private readonly int[] movers;
        public int MoverCount { get; private set; }

        private float time;
        public int BoundaryProbes { get; private set; }

        public EntityMotion(EntityCatalog entities, Vector2 observer, int seed, int percent = 100)
        {
            this.entities = entities;
            var config = entities.Config;
            amplitude = config.Spacing * .45f;
            origins = new Vector3[entities.Count];
            directions = new Vector3[entities.Count];
            speeds = new float[entities.Count];
            phases = new float[entities.Count];
            moving = new bool[entities.Count];
            movers = new int[entities.Count];
            var probes = new bool[entities.Count];
            var order = new int[entities.Count];
            var random = new System.Random(seed);
            for (int id = 0; id < entities.Count; id++)
            {
                var origin = entities[id].Position;
                origins[id] = origin;
                order[id] = id;
                float angle = (float)random.NextDouble() * Mathf.PI * 2f;
                directions[id] = new Vector3(Mathf.Cos(angle), 0, Mathf.Sin(angle));
                speeds[id] = Mathf.Lerp(.25f, 1.1f, (float)random.NextDouble());
                phases[id] = (float)random.NextDouble() * amplitude * 4f;
                // 靠近边界的实体优先沿法线往复；圆形和方形边界均有探针。
                var offset = new Vector2(origin.x - observer.x, origin.z - observer.y);
                float distance = offset.magnitude;
                var gridOffset = new Vector2(origin.x, origin.z) - SelectedAoi.GridCenter(observer, config);
                float square = Mathf.Max(Mathf.Abs(gridOffset.x), Mathf.Abs(gridOffset.y));
                bool radial = NearBand(distance, config.Inner) || NearBand(distance, config.Inner + config.Buffer) || NearBand(distance, config.Activation);
                bool axial = NearBand(square, config.Inner) || NearBand(square, config.Inner + config.Buffer);
                if (radial && distance > .001f)
                {
                    directions[id] = new Vector3(offset.x, 0, offset.y) / distance;
                    probes[id] = true;
                }
                else if (axial)
                {
                    directions[id] = Mathf.Abs(gridOffset.x) >= Mathf.Abs(gridOffset.y) ? Vector3.right : Vector3.forward;
                    probes[id] = true;
                }
            }

            // 相同随机种子下优先保留边界探针，再无放回挑选剩余移动实体。
            for (int i = order.Length - 1; i > 0; i--)
            {
                int j = random.Next(i + 1);
                int temp = order[i];
                order[i] = order[j];
                order[j] = temp;
            }

            int target = Mathf.RoundToInt(entities.Count * Mathf.Clamp(percent, 0, 100) / 100f);
            foreach (int id in order)
            {
                if (MoverCount >= target)
                {
                    break;
                }

                if (probes[id])
                {
                    moving[id] = true;
                    movers[MoverCount] = id;
                    BoundaryProbes++;
                    MoverCount++;
                }
            }

            foreach (int id in order)
            {
                if (MoverCount >= target)
                {
                    break;
                }

                if (!moving[id])
                {
                    moving[id] = true;
                    movers[MoverCount] = id;
                    MoverCount++;
                }
            }
        }

        private bool NearBand(float value, float radius)
        {
            return Mathf.Abs(value - radius) < amplitude * .9f;
        }

        private void AdvanceSlot(int id)
        {
            float distance = Mathf.PingPong(phases[id] + time * speeds[id], amplitude * 2f) - amplitude;
            entities.SetPosition(id, origins[id] + directions[id] * distance);
        }

        /// <summary>只推进已选中的移动实体，权威数据变更同步发事件。</summary>
        public void AdvanceIncremental(float deltaTime)
        {
            time += deltaTime;
            for (int i = 0; i < MoverCount; i++)
            {
                int id = movers[i];
                if (entities.IsAlive(id))
                {
                    AdvanceSlot(id);
                }
            }
        }

        public void Advance(float deltaTime, Bounds[] destination)
        {
            time += deltaTime;
            for (int id = 0; id < origins.Length; id++)
            {
                if (moving[id])
                {
                    AdvanceSlot(id);
                }

                destination[id] = entities[id].Bounds;
            }
        }
    }
}
