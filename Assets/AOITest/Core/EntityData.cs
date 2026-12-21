using System;
using UnityEngine;

namespace AOITest
{
    /// <summary>
    /// 保存经过边界保护的 AOI 测试配置及派生容量。
    /// </summary>
    internal readonly struct AoiConfig : IEquatable<AoiConfig>
    {
        public readonly float Size, Spacing, Height, MinRadius, MaxRadius, Inner, Buffer, Activation;
        public readonly int Side, Count, Capacity;
        public float Cell => Inner * 2f / 3f;
        public float TextureExtent => Side * Spacing;

        internal static float FiniteClamp(float value, float min, float max, float fallback)
        {
            return Mathf.Clamp(float.IsNaN(value) || float.IsInfinity(value) ? fallback : value, min, max);
        }

        public AoiConfig(float size, float spacing, float height, float minRadius, float maxRadius, float inner, float buffer, float activation)
        {
            Size = FiniteClamp(size, 20, 400, 200);
            Spacing = FiniteClamp(spacing, Mathf.Max(.5f, Size / 400f), 10, 1.5f);
            Height = FiniteClamp(height, .2f, 5, 1.2f);
            MinRadius = FiniteClamp(minRadius, .05f, Height * .5f, .2f);
            MaxRadius = FiniteClamp(maxRadius, MinRadius, Height * .5f, .5f);
            Side = Mathf.Max(1, Mathf.FloorToInt(Size / Spacing));
            Count = Side * Side;
            // Guard against accidentally recreating tens of thousands of native objects.
            // Prioritize the requested AOI bands. Both round and grid adapters need
            // complete coverage; the worst case is a grid corner plus a cell offset.
            float maxActivation = Mathf.Min(Size, Spacing * 30);
            float diagonal = Mathf.Sqrt(2f), gridFactor = 4f / 3f;
            Inner = FiniteClamp(inner, .1f, maxActivation / (diagonal * gridFactor), 10);
            Buffer = FiniteClamp(buffer, 0, Mathf.Max(0, maxActivation / diagonal - Inner * gridFactor), 2);
            float required = diagonal * (Inner * gridFactor + Buffer);
            Activation = Mathf.Max(required, FiniteClamp(activation, Mathf.Min(Spacing, Size), maxActivation, 30));
            Activation = Mathf.Min(maxActivation, Activation);
            int diameter = Mathf.CeilToInt(2 * Activation / Spacing) + 2;
            int bound = Mathf.Min(Count, diameter * diameter);
            Capacity = Mathf.Max(256, Mathf.CeilToInt(bound / 256f) * 256);
        }

        public float Radius(int bin) => Mathf.Lerp(MinRadius, MaxRadius, bin / (float)(AoiDemo.Bins - 1));
        public bool Equals(AoiConfig o) => Size == o.Size && Spacing == o.Spacing && Height == o.Height && MinRadius == o.MinRadius && MaxRadius == o.MaxRadius && Inner == o.Inner && Buffer == o.Buffer && Activation == o.Activation;
        public static AoiConfig Default => new AoiConfig(200, 1.5f, 1.2f, .2f, .5f, 10, 2, 30);
    }

    // 目录槽是密集数组索引，可复用；EntityId 标识本次实体生命，重生时分配新 ID。
    // Position 是地面根坐标；Center/Bounds 为胶囊的真实包围盒。
    /// <summary>
    /// 表示测试实体的独立逻辑数据以及胶囊包围盒。
    /// </summary>
    internal readonly struct EntityData
    {
        public long EntityId { get; }
        public Vector3 Position { get; }
        public float Radius { get; }
        public float Height { get; }
        public Vector3 Center => Position + Vector3.up * (Height * .5f);
        public Bounds Bounds => new Bounds(Center, new Vector3(2 * Radius, Height, 2 * Radius));

        public EntityData(long id, Vector3 position, float radius, float height)
        {
            EntityId = id;
            Position = position;
            Radius = radius;
            Height = height;
        }
    }

    /// <summary>
    /// 保存主观察者的逻辑身份和世界坐标。
    /// </summary>
    internal sealed class ObserverData
    {
        public long EntityId { get; }
        public Vector3 Position { get; private set; }

        public ObserverData(long id, Vector3 position)
        {
            EntityId = id;
            Position = position;
        }

        public void Move(Vector3 position) => Position = position;
    }

    /// <summary>
    /// 建立可重复生成的实体目录和空间索引输入。
    /// </summary>
    internal sealed class EntityCatalog
    {
        // 唯一权威实体数据表；空间索引只镜像 Bounds，不拥有实体生命周期。
        private readonly EntityData[] data;
        private readonly bool[] active;
        // 世界内单调递增身份，避免复用槽接收上一生命的迟到动作。
        private long nextEntityId;
        public int AliveCount { get; private set; }
        // 成功修改权威目录后递增，用于上层判断目录是否发生过实际变更。
        public long Revision { get; private set; }

        /// <summary>同步通知槽号、当前生命 ID、真实 Bounds 与存活状态；状态先提交再通知。</summary>
        public event Action<int, long, Bounds, bool> Changed;
        public int Count => data.Length;

        public EntityData this[int index] => data[index];
        public AoiConfig Config { get; }

        public EntityCatalog(AoiConfig config)
        {
            Config = config;
            data = new EntityData[config.Count];
            active = new bool[config.Count];
            Array.Fill(active, true);
            AliveCount = config.Count;
            nextEntityId = config.Count;
            uint seed = 0x69dce876u;
            for (int z = 0; z < config.Side; z++)
            {
                for (int x = 0; x < config.Side; x++)
                {
                    int i = z * config.Side + x;
                    seed ^= seed << 13;
                    seed ^= seed >> 17;
                    seed ^= seed << 5;
                    data[i] = new EntityData(i + 1L, new Vector3((x + .5f) * config.Spacing, 0, (z + .5f) * config.Spacing), config.Radius((int)(seed & (AoiDemo.Bins - 1))), config.Height);
                }
            }
        }

        public bool IsAlive(int slot) => active[slot];
        public bool[] BuildActiveMask() => (bool[])active.Clone();
        public void CopyActiveMask(bool[] destination) => Array.Copy(active, destination, active.Length);
        public bool TryDespawn(int slot, long expectedEntityId)
        {
            if ((uint)slot >= (uint)data.Length || !active[slot] || data[slot].EntityId != expectedEntityId)
            {
                return false;
            }

            active[slot] = false;
            AliveCount--;
            Revision++;
            Changed?.Invoke(slot, data[slot].EntityId, data[slot].Bounds, false);
            return true;
        }

        public bool TryRespawn(int slot)
        {
            if ((uint)slot >= (uint)data.Length || active[slot])
            {
                return false;
            }

            var old = data[slot];
            var origin = new Vector3((slot % Config.Side + .5f) * Config.Spacing, 0, (slot / Config.Side + .5f) * Config.Spacing);
            long nextId = checked(nextEntityId + 1);
            var replacement = new EntityData(nextId, origin, old.Radius, old.Height);
            if (!IsFiniteBounds(replacement.Bounds))
            {
                return false;
            }

            nextEntityId = nextId;
            data[slot] = replacement;
            active[slot] = true;
            AliveCount++;
            Revision++;
            Changed?.Invoke(slot, data[slot].EntityId, data[slot].Bounds, true);
            return true;
        }

        public void SetPosition(int index, Vector3 position) => TrySetPosition(index, data[index].EntityId, position);
        /// <summary>以权威身份修改位置，拒绝槽复用后的旧代事件。</summary>
        public bool TrySetPosition(int slot, long expectedEntityId, Vector3 position)
        {
            if ((uint)slot >= (uint)data.Length || !active[slot] || data[slot].EntityId != expectedEntityId || float.IsNaN(position.x) || float.IsInfinity(position.x) || float.IsNaN(position.y) || float.IsInfinity(position.y) || float.IsNaN(position.z) || float.IsInfinity(position.z))
            {
                return false;
            }

            var entity = data[slot];
            if (entity.Position.Equals(position))
            {
                return true;
            }

            var replacement = new EntityData(entity.EntityId, position, entity.Radius, entity.Height);
            Bounds bounds = replacement.Bounds;
            if (!IsFiniteBounds(bounds))
            {
                return false;
            }

            data[slot] = replacement;
            Revision++;
            Changed?.Invoke(slot, expectedEntityId, bounds, true);
            return true;
        }

        /// <summary>修改活实体的权威胶囊尺寸，拒绝旧代请求。</summary>
        public bool TrySetSize(int slot, long expectedEntityId, float radius, float height)
        {
            if ((uint)slot >= (uint)data.Length || !active[slot] || data[slot].EntityId != expectedEntityId || float.IsNaN(radius) || float.IsInfinity(radius) || float.IsNaN(height) || float.IsInfinity(height) || radius <= 0 || height < radius * 2f)
            {
                return false;
            }

            var entity = data[slot];
            if (entity.Radius == radius && entity.Height == height)
            {
                return true;
            }

            var replacement = new EntityData(entity.EntityId, entity.Position, radius, height);
            Bounds bounds = replacement.Bounds;
            if (!IsFiniteBounds(bounds))
            {
                return false;
            }

            data[slot] = replacement;
            Revision++;
            Changed?.Invoke(slot, expectedEntityId, bounds, true);
            return true;
        }

        private static bool IsFiniteBounds(Bounds bounds)
        {
            Vector3 extents = bounds.extents;
            Vector3 min = bounds.min, max = bounds.max;
            return IsFinite(extents.x) && IsFinite(extents.y) && IsFinite(extents.z) && extents.x >= 0 && extents.y >= 0 && extents.z >= 0 && IsFinite(min.x) && IsFinite(min.y) && IsFinite(min.z) && IsFinite(max.x) && IsFinite(max.y) && IsFinite(max.z);
        }

        private static bool IsFinite(float value) => !float.IsNaN(value) && !float.IsInfinity(value);
        // Candidate APIs accept dense Bounds arrays. This cache has no logical identity/setter.
        public Bounds[] BuildIndexBounds()
        {
            var bounds = new Bounds[Count];
            for (int i = 0; i < Count; i++)
            {
                bounds[i] = data[i].Bounds;
            }

            return bounds;
        }
    }
}
