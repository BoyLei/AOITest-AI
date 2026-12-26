#if UNITY_EDITOR
using System;
using System.Collections.Generic;

namespace AOITest
{
    /// <summary>生成同一份可重放观察基准输入；坐标和角度先用毫米/千分度保存，实际驱动统一转换。</summary>
    internal sealed class ObserverBenchmarkTrace
    {
        internal const int Side = 133;
        internal const int EntityCount = Side * Side;
        internal const int Warmup = 20;
        internal const int Samples = 120;
        private readonly int[] x = new int[EntityCount], z = new int[EntityCount];
        private readonly long[] generation = new long[EntityCount];
        private readonly bool[] alive = new bool[EntityCount];
        private readonly int[] respawnAt = new int[EntityCount];
        private readonly List<Mutation> mutations = new List<Mutation>(EntityCount);
        private uint random;
        private long nextGeneration = EntityCount;
        private int previousTick = -1;
        private int previousX = 100000, previousZ = 100000, previousYaw;
        private bool previousPreview;
        private readonly int scenario;
        /// <summary>统一输入事件；复活身份严格单调，旧代事件与实际更新显式区分。</summary>
        internal readonly struct Mutation
        {
            internal readonly int Slot, Kind, X, Z, Radius, Height;
            internal readonly long Generation;
            internal Mutation(int slot, int kind, long generation, int x, int z, int radius = 0, int height = 0)
            {
                Slot = slot;
                Kind = kind;
                Generation = generation;
                X = x;
                Z = z;
                Radius = radius;
                Height = height;
            }
        }

        /// <summary>每次 Advance 返回帧内只读快照，输入排布与哈希独立于表现实现。</summary>
        internal readonly struct Frame
        {
            internal readonly int Tick, X, Z, Yaw;
            internal readonly bool CameraChanged, Preview, PreviewChanged;
            internal readonly IReadOnlyList<Mutation> Mutations;
            internal readonly ulong Hash;
            internal Frame(int tick, int x, int z, int yaw, bool cameraChanged, bool preview, bool previewChanged, IReadOnlyList<Mutation> mutations, ulong hash)
            {
                Tick = tick;
                X = x;
                Z = z;
                Yaw = yaw;
                CameraChanged = cameraChanged;
                Preview = preview;
                PreviewChanged = previewChanged;
                Mutations = mutations;
                Hash = hash;
            }
        }

        internal ObserverBenchmarkTrace(int scenario, uint seed)
        {
            if (scenario < 1 || scenario > 8)
            {
                throw new ArgumentOutOfRangeException(nameof(scenario));
            }

            this.scenario = scenario;
            random = seed == 0 ? 1u : seed;
            for (int i = 0; i < EntityCount; i++)
            {
                x[i] = (i % Side) * 1500 + 750;
                z[i] = (i / Side) * 1500 + 750;
                generation[i] = i + 1;
                alive[i] = true;
                respawnAt[i] = -1;
            }
        }

        /// <summary>必须按tick从0连续调用；Mutation列表仅在下一次调用前有效，避免为每实现重生成不同轨迹。</summary>
        internal Frame Advance(int tick)
        {
            if (tick != previousTick + 1)
            {
                throw new InvalidOperationException("trace tick must be sequential");
            }

            previousTick = tick;
            mutations.Clear();
            int step = tick - Warmup;
            int observerX = 100000, observerZ = 100000, yaw = 0;
            bool preview = false;
            if (step >= 0)
            {
                switch (scenario)
                {
                    case 2:
                    case 3:
                        MoveEntities(scenario == 2 ? 10 : 100);
                        break;
                    case 4:
                        CrossBoundary(step);
                        break;
                    case 5:
                        Lifecycle(tick);
                        break;
                    case 6:
                        yaw = (step * 3000) % 360000;
                        break;
                    case 7:
                        observerX += step < 60 ? step * 950 : (119 - step) * 950;
                        observerZ += step < 60 ? step * 300 : (119 - step) * 300;
                        break;
                    case 8:
                        preview = step < 40 || step >= 80;
                        break;
                }
            }

            bool cameraChanged = tick == 0 || observerX != previousX || observerZ != previousZ || yaw != previousYaw;
            bool previewChanged = preview != previousPreview;
            previousX = observerX;
            previousZ = observerZ;
            previousYaw = yaw;
            previousPreview = preview;
            ulong hash = 14695981039346656037UL;
            Accumulate(ref hash, tick);
            Accumulate(ref hash, scenario);
            Accumulate(ref hash, observerX);
            Accumulate(ref hash, observerZ);
            Accumulate(ref hash, yaw);
            Accumulate(ref hash, preview ? 1 : 0);
            foreach (Mutation mutation in mutations)
            {
                Accumulate(ref hash, mutation.Slot);
                Accumulate(ref hash, mutation.Kind);
                Accumulate(ref hash, mutation.Generation);
                Accumulate(ref hash, mutation.X);
                Accumulate(ref hash, mutation.Z);
                Accumulate(ref hash, mutation.Radius);
                Accumulate(ref hash, mutation.Height);
            }

            return new Frame(tick, observerX, observerZ, yaw, cameraChanged, preview, previewChanged, mutations, hash);
        }

        private void MoveEntities(int percent)
        {
            // 固定随机源与输入顺序；实际索引更新由被测路径执行。
            for (int slot = 0; slot < EntityCount; slot++)
            {
                if (percent == 100 || Random() % 100 < percent)
                {
                    Move(slot, Math.Clamp(x[slot] + (int)(Random() % 201) - 100, 0, 199999), Math.Clamp(z[slot] + (int)(Random() % 201) - 100, 0, 199999));
                }
            }
        }

        private void CrossBoundary(int step)
        {
            for (int slot = 0; slot < EntityCount; slot += 37)
            {
                int cellX = ((slot % Side) / 6 + 1) * 8000;
                cellX = Math.Clamp(cellX, 8000, 192000);
                int offset = step % 2 == 0 ? -30 : 30;
                Move(slot, cellX + offset, z[slot]);
                if (slot % 111 == 0)
                {
                    Move(slot, cellX - offset, z[slot]);
                    Move(slot, cellX + offset, z[slot]);
                }

                if (slot % 333 == 0 && step % 15 == 0)
                {
                    int radius = step % 30 == 0 ? 16000 : 300;
                    mutations.Add(new Mutation(slot, 4, generation[slot], x[slot], z[slot], radius, radius * 2));
                }
            }
        }

        private void Lifecycle(int tick)
        {
            for (int slot = 0; slot < EntityCount; slot++)
            {
                if (!alive[slot] && tick >= respawnAt[slot])
                {
                    long prior = generation[slot];
                    generation[slot] = ++nextGeneration;
                    alive[slot] = true;
                    respawnAt[slot] = -1;
                    x[slot] = (slot % Side) * 1500 + 750;
                    z[slot] = (slot / Side) * 1500 + 750;
                    mutations.Add(new Mutation(slot, 3, generation[slot], x[slot], z[slot]));
                    mutations.Add(new Mutation(slot, 1, prior, x[slot] + 10, z[slot])); // 旧代必须拒绝
                }

                if (alive[slot] && Random() % 1000 < 2)
                {
                    alive[slot] = false;
                    respawnAt[slot] = tick + 1 + (int)(Random() % 20);
                    mutations.Add(new Mutation(slot, 2, generation[slot], x[slot], z[slot]));
                }
            }
        }

        private void Move(int slot, int nextX, int nextZ)
        {
            x[slot] = nextX;
            z[slot] = nextZ;
            mutations.Add(new Mutation(slot, 1, generation[slot], nextX, nextZ));
        }

        private uint Random()
        {
            random ^= random << 13;
            random ^= random >> 17;
            random ^= random << 5;
            return random;
        }

        private static void Accumulate(ref ulong hash, long value)
        {
            unchecked
            {
                ulong bits = (ulong)value;
                for (int index = 0; index < 8; index++)
                {
                    hash ^= (byte)(bits >> (index * 8));
                    hash *= 1099511628211UL;
                }
            }
        }
    }
}
#endif
