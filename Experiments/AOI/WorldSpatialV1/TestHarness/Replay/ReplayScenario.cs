using System;
using WorldSpatial.V1.Contracts;

namespace WorldSpatial.V1.TestHarness.Replay;

/// <summary>固定反例与完整种子生成的连续回放夹具工厂；只生成不可变输入，不做空间优化。</summary>
public static class ReplayScenario
{
    public const long DefaultTicksPerSecond = 1000;
    public const double DefaultCellSize = 8.0;
    public const int GeneratedFrameCount = 240;
    public const long GeneratedRenewalTick = 80;
    public const long GeneratedExpiryTick = 160;
    public const long M01Seed = 20261223;
    public const long TeleportSeed = 20261224;
    public const long RespawnSeed = 20261225;

    /// <summary>
    /// M01 固定轨迹：0ms 从 x=1 朝 x=10 以 5m/s 走，200ms 实际 x=2 时改目标 x=20，
    /// 300ms 实际 x=2.5 时反向 -5m/s，400ms 回到 x=2；新指令不得回到出生点或目标点。
    /// </summary>
    public static ReplayScript M01Fixed(WorldSession owner)
    {
        ReplayScriptBuilder builder = new ReplayScriptBuilder(owner, DefaultTicksPerSecond, DefaultCellSize, 401);
        EntityHandle entity = new EntityHandle(owner, 0, 1);
        ShapeConfig shape = new ShapeConfig(ShapeKind.Box, default, new Position(1, 1, 1), 0, 0);
        builder.AddEntity(entity, 1, new Position(1, 0, 0), shape);
        builder.AddObserver(
            new ObserverHandle(owner, 0, 1),
            new ViewSpec(new ViewRect(-1, -1, 4, 4), new ViewRect(-4, -4, 8, 8)));
        builder.AddObserver(
            new ObserverHandle(owner, 1, 1),
            new ViewSpec(new ViewRect(20, 20, 28, 28), new ViewRect(16, 16, 32, 32)));
        builder.AddMotion(0, entity, new Position(10, 0, 0), 5, 1000);
        builder.AddMotion(200, entity, new Position(20, 0, 0), 5, 1000);
        builder.AddMotion(300, entity, new Position(2, 0, 0), 5, 1000);
        return builder.Build(M01Seed);
    }

    /// <summary>显式瞬移固定反例：仅标注的 100ms 瞬移允许跳变，瞬移后从新位置重新续行。</summary>
    public static ReplayScript TeleportFixed(WorldSession owner)
    {
        ReplayScriptBuilder builder = new ReplayScriptBuilder(owner, DefaultTicksPerSecond, DefaultCellSize, 301);
        EntityHandle entity = new EntityHandle(owner, 0, 1);
        ShapeConfig shape = new ShapeConfig(ShapeKind.Box, default, new Position(0.5, 1, 0.5), 0, 0);
        builder.AddEntity(entity, 1, new Position(1, 0, 0), shape);
        builder.AddObserver(
            new ObserverHandle(owner, 0, 1),
            new ViewSpec(new ViewRect(-2, -2, 4, 4), new ViewRect(-4, -4, 8, 8)));
        builder.AddMotion(0, entity, new Position(10, 0, 0), 5, 1000);
        builder.AddTeleport(100, entity, new Position(20, 0, 0));
        builder.AddMotion(150, entity, new Position(30, 0, 0), 10, 1000);
        return builder.Build(TeleportSeed);
    }

    /// <summary>显式死亡与同槽新世代重生固定反例；旧句柄永久失效，新句柄从出生位置开始。</summary>
    public static ReplayScript RespawnFixed(WorldSession owner)
    {
        ReplayScriptBuilder builder = new ReplayScriptBuilder(owner, DefaultTicksPerSecond, DefaultCellSize, 301);
        EntityHandle oldHandle = new EntityHandle(owner, 0, 1);
        EntityHandle newHandle = new EntityHandle(owner, 0, 2);
        ShapeConfig shape = new ShapeConfig(ShapeKind.Box, default, new Position(0.5, 1, 0.5), 0, 0);
        builder.AddEntity(oldHandle, 7, new Position(1, 0, 0), shape);
        builder.AddObserver(
            new ObserverHandle(owner, 0, 1),
            new ViewSpec(new ViewRect(-2, -2, 4, 4), new ViewRect(-4, -4, 8, 8)));
        builder.AddObserver(
            new ObserverHandle(owner, 1, 1),
            new ViewSpec(new ViewRect(16, 16, 32, 32), new ViewRect(12, 12, 36, 36)));
        builder.AddMotion(0, oldHandle, new Position(10, 0, 0), 5, 1000);
        builder.AddDeath(100, oldHandle);
        builder.AddSpawn(120, newHandle, 7, new Position(20, 0, 20), shape);
        builder.AddMotion(160, newHandle, new Position(30, 0, 20), 5, 1000);
        return builder.Build(RespawnSeed);
    }

    /// <summary>
    /// 用完整非负 64 位种子生成同一条可复现轨迹：包含普通帧、首帧、第 80 帧集中续签、
    /// 第 160 帧真实同刻到期、观察者更新及死亡重生；同一完整种子得到相同流和摘要。
    /// </summary>
    public static ReplayScript Generated(long seed, WorldSession owner)
    {
        if (seed < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(seed), "seed must cover the nonnegative 64-bit domain");
        }

        ReplayScriptBuilder builder = new ReplayScriptBuilder(owner, DefaultTicksPerSecond, DefaultCellSize, GeneratedFrameCount);
        SplitMix64ReplayRandom random = new SplitMix64ReplayRandom(seed);
        const int EntityCount = 5;
        EntityHandle[] entities = new EntityHandle[EntityCount];
        for (int index = 0; index < EntityCount; index++)
        {
            entities[index] = new EntityHandle(owner, index, 1);
            Position position = NextPosition(random, -8, 30);
            ShapeConfig shape = NextShape(random, index % 2 == 0);
            builder.AddEntity(entities[index], index + 1, position, shape);
        }

        ObserverHandle firstObserver = new ObserverHandle(owner, 0, 1);
        ObserverHandle secondObserver = new ObserverHandle(owner, 1, 1);
        builder.AddObserver(firstObserver, NextView(random, 0));
        builder.AddObserver(secondObserver, NextView(random, 1));

        for (int index = 0; index < 4; index++)
        {
            builder.AddMotion(0, entities[index], NextPosition(random, -20, 40), NextDouble(random, 2, 8), GeneratedExpiryTick);
        }

        builder.AddMotion(0, entities[4], NextPosition(random, -20, 40), NextDouble(random, 2, 8), 260);

        for (int index = 0; index < 4; index++)
        {
            long earlyTick = 18 + random.NextInt(0, 45);
            builder.AddMotion(
                earlyTick,
                entities[index],
                NextPosition(random, -16, 38),
                NextDouble(random, 2, 8),
                GeneratedExpiryTick);
            long lateTick = 92 + random.NextInt(0, 48);
            builder.AddMotion(
                lateTick,
                entities[index],
                NextPosition(random, -16, 38),
                NextDouble(random, 2, 8),
                GeneratedExpiryTick);
        }

        for (int index = 0; index < 3; index++)
        {
            builder.AddMotion(
                GeneratedRenewalTick,
                entities[index],
                NextPosition(random, -16, 38),
                NextDouble(random, 2, 8),
                GeneratedExpiryTick);
        }

        long deathTick = 24 + random.NextInt(0, 12);
        builder.AddDeath(deathTick, entities[4]);
        long respawnTick = deathTick + 5 + random.NextInt(0, 7);
        EntityHandle respawned = new EntityHandle(owner, 4, 2);
        builder.AddSpawn(respawnTick, respawned, 5, NextPosition(random, -12, 32), NextShape(random, random.NextInt(0, 2) == 0));

        builder.AddObserverUpdate(110, secondObserver, NextView(random, 1));
        builder.AddMotion(185, entities[0], NextPosition(random, -16, 36), NextDouble(random, 2, 8), 230);
        builder.MarkConcentratedRenewal(GeneratedRenewalTick);
        builder.MarkSameTickExpiry(GeneratedExpiryTick);
        return builder.Build(seed);
    }

    /// <summary>使用默认本世界会话的便捷生成入口。</summary>
    public static ReplayScript Generated(long seed)
    {
        return Generated(seed, new WorldSession(1, 1));
    }

    private static Position NextPosition(SplitMix64ReplayRandom random, double min, double max)
    {
        return new Position(NextDouble(random, min, max), 0, NextDouble(random, min, max));
    }

    private static ShapeConfig NextShape(SplitMix64ReplayRandom random, bool isBox)
    {
        if (isBox)
        {
            return new ShapeConfig(
                ShapeKind.Box,
                default,
                new Position(NextDouble(random, 0.6, 1.8), 1, NextDouble(random, 0.6, 1.8)),
                0,
                0);
        }

        return new ShapeConfig(ShapeKind.Sphere, default, default, NextDouble(random, 0.5, 1.4), 0);
    }

    private static ViewSpec NextView(SplitMix64ReplayRandom random, int observerIndex)
    {
        double shift = observerIndex == 0 ? 0.0 : 12.0;
        double minX = NextDouble(random, -12, 6) + shift;
        double minZ = NextDouble(random, -12, 6);
        double width = NextDouble(random, 10, 18);
        double height = NextDouble(random, 10, 18);
        double pad = NextDouble(random, 4, 8);
        ViewRect visible = new ViewRect(minX, minZ, minX + width, minZ + height);
        ViewRect preload = new ViewRect(minX - pad, minZ - pad, minX + width + pad, minZ + height + pad);
        return new ViewSpec(visible, preload);
    }

    private static double NextDouble(SplitMix64ReplayRandom random, double min, double max)
    {
        return min + (max - min) * random.NextDouble();
    }
}

/// <summary>独立 SplitMix64 种子流；完整 64 位状态，不回退到 32 位或共享静态流。</summary>
internal sealed class SplitMix64ReplayRandom
{
    private ulong state;

    public SplitMix64ReplayRandom(long seed)
    {
        state = unchecked((ulong)seed);
    }

    public ulong NextUInt64()
    {
        state += 0x9E3779B97F4A7C15UL;
        ulong value = state;
        value = (value ^ (value >> 30)) * 0xBF58476D1CE4E5B9UL;
        value = (value ^ (value >> 27)) * 0x94D049BB133111EBUL;
        return value ^ (value >> 31);
    }

    public int NextInt(int minInclusive, int maxExclusive)
    {
        if (maxExclusive <= minInclusive)
        {
            throw new ArgumentOutOfRangeException(nameof(maxExclusive));
        }

        ulong range = (ulong)((long)maxExclusive - minInclusive);
        ulong threshold = (0UL - range) % range;
        while (true)
        {
            ulong sample = NextUInt64();
            if (sample >= threshold)
            {
                return (int)(minInclusive + (long)(sample % range));
            }
        }
    }

    public double NextDouble()
    {
        return (NextUInt64() >> 11) * (1.0 / 9007199254740992.0);
    }
}
