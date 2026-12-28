using System;
using WorldSpatial.V1.Contracts;
using WorldSpatial.V1.Deadline;
using WorldSpatial.V1.Integration.Deadline;
using WorldSpatial.V1.Integration.PublicFacade;

/// <summary>小规模跨越旧池上限，只读当前线程受理位置写的分配计数，不计时、不包含 Tick。</summary>
internal static class AllocationCase
{
    private const int Count = 4353;

    public static void Run()
    {
        using var world = new PublicAoiWorld(new WorldSession(817, 1), DeadlineProviderKind.FishMMO,
            new DeadlineHostOptions { Capacity = Count + 4, CellWidth = 8 });
        var handles = new EntityHandle[Count];
        var sphere = new ShapeConfig(ShapeKind.Sphere, default, default, 0.35, 0);
        for (int i = 0; i < Count; i++)
        {
            handles[i] = world.Create(i + 1L, new Position(8 * i + 3, 0, 3), sphere);
        }
        if (world.Tick(0) != TickStatus.Published)
        {
            throw new InvalidOperationException("seed");
        }
        long first = Round(world, handles, 1, 4);
        long second = Round(world, handles, 2, 6);
        Console.WriteLine($"POSITION_BUFFER count={Count} firstBytes={first} warmBytes={second} verifiedEach={Count}");
    }

    private static long Round(PublicAoiWorld world, EntityHandle[] handles, int tick, int offset)
    {
        long bytes = Admit(world, handles, offset);
        // 首批真实扩容和次批复用都合并首尾两个位置段，再逐项核身份、坐标与逻辑次数。
        if (world.StageSetPosition(handles[0], new Position(offset + 1, 0, 3)) != WriteStatus.Queued ||
            world.SetPosition(handles[Count - 1], new Position(8 * (Count - 1) + offset + 1, 0, 3)) != WriteStatus.Queued ||
            world.PendingStagedCount != Count + 2 || world.Tick(tick) != TickStatus.Published ||
            world.PendingStagedCount != 0)
        {
            throw new InvalidOperationException("commit");
        }
        for (int i = 0; i < Count; i++)
        {
            bool merged = i == 0 || i == Count - 1;
            if (!world.TryGetPublishedEntity(handles[i], out HostEntitySnapshot state) ||
                state.Entity != handles[i] || state.X != 8 * i + offset + (merged ? 1 : 0) ||
                state.Y != 0 || state.Z != 3 || state.PoseVersion != 1 + tick * (merged ? 2 : 1))
            {
                throw new InvalidOperationException("position slot " + i);
            }
        }
        return bytes;
    }

    private static long Admit(PublicAoiWorld world, EntityHandle[] handles, int offset)
    {
        long before = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < handles.Length; i++)
        {
            if (world.SetPosition(handles[i], new Position(8 * i + offset, 0, 3)) != WriteStatus.Queued)
            {
                throw new InvalidOperationException("admit " + i);
            }
        }
        return GC.GetAllocatedBytesForCurrentThread() - before;
    }
}
