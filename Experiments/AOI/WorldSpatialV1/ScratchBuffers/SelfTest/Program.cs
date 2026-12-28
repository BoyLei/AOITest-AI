using System;
using System.Runtime.CompilerServices;
using System.Threading;
using WorldSpatial.V1.Contracts;
using WorldSpatial.V1.Ports;
using WorldSpatial.V1.ScratchBuffers;

/// <summary>A20 开发侧自测：容量边界、已发布借用隔离、引用清理与热路径分配正反控；不替代独立验收。</summary>
internal static class Program
{
    private static int checks;

    private static void Main()
    {
        CapacityBoundaries();
        PublishedLifetime();
        ReferenceClearing();
        AllocationEvidence();
        Console.WriteLine($"A20 author self-test PASS ({checks} assertions): capacity boundaries, published lease isolation, reference clearing, per-thread zero-allocation hot paths and deliberate-allocation red control.");
    }

    private static void Expect(bool condition, string label)
    {
        checks++;
        if (!condition)
        {
            throw new InvalidOperationException(label);
        }
    }

    private static void CapacityBoundaries()
    {
        var pool = new ScratchBufferPool<int>(1, 4);
        Expect(pool.PrewarmCount == 1 && pool.BufferCount == 1 && pool.FreeBufferCount == 1 && pool.ActiveLeaseCount == 0 && pool.FallbackCreatedCount == 0, "fixed prewarm capacity");
        ScratchBufferLease<int> lease = pool.Rent();
        ScratchBuffer<int> buffer = lease.Buffer;
        Expect(lease.IsActive && lease.Used == 0 && lease.Capacity == 4 && lease.ExpansionCount == 0 && buffer.State == ScratchBufferState.Writing && lease.Items.IsEmpty, "fresh batch starts at used=0");

        Span<int> below = stackalloc int[3];
        below[0] = 10;
        below[1] = 11;
        below[2] = 12;
        lease.Append(below[0]);
        lease.Append(below.Slice(1));
        ReadOnlySpan<int> belowItems = lease.Items;
        Expect(lease.Used == 3 && lease.Capacity == 4 && lease.ExpansionCount == 0 && belowItems.Length == 3 && belowItems[0] == 10 && belowItems[1] == 11 && belowItems[2] == 12, "capacity-1 visible by used");
        Span<int> belowCopy = stackalloc int[3];
        int belowCopied = lease.CopyTo(belowCopy);
        Expect(buffer.TotalWritten == 3 && buffer.TotalRead > 0 && belowCopied == 3 && belowCopy[0] == 10 && belowCopy[2] == 12, "verifiable write/read counts at capacity-1");

        bool shortCopyRejected = false;
        Span<int> tooSmall = stackalloc int[2];
        try
        {
            lease.CopyTo(tooSmall);
        }
        catch (ArgumentException)
        {
            shortCopyRejected = true;
        }
        Expect(shortCopyRejected && lease.Used == 3, "small destination rejected without truncation");

        lease.Seal();
        bool appendRejected = false;
        try
        {
            lease.Append(13);
        }
        catch (InvalidOperationException)
        {
            appendRejected = true;
        }
        Expect(appendRejected && buffer.State == ScratchBufferState.Published && lease.Used == 3 && lease.Items.Length == 3, "published batch read-only and used-only exposed");
        Expect(lease.Release() && !lease.Release(), "release once");
        Expect(buffer.State == ScratchBufferState.Free && buffer.Used == 0 && lease.IsActive == false && pool.FreeBufferCount == 1 && pool.ActiveLeaseCount == 0 && pool.ReleaseCount == 1, "release clears used and returns to pool");
        bool staleAppendRejected = false;
        try
        {
            lease.Append(99);
        }
        catch (InvalidOperationException)
        {
            staleAppendRejected = true;
        }
        Expect(staleAppendRejected, "stale lease cannot write");

        ScratchBuffer<int> reusable = buffer;
        lease = pool.Rent();
        buffer = lease.Buffer;
        Expect(ReferenceEquals(buffer, reusable) && lease.Used == 0 && lease.Capacity == 4 && lease.ExpansionCount == 0 && lease.Items.IsEmpty, "pool reuses released container");
        Span<int> exact = stackalloc int[4];
        exact[0] = 20;
        exact[1] = 21;
        exact[2] = 22;
        exact[3] = 23;
        lease.Append(exact);
        Expect(lease.Used == 4 && lease.Capacity == 4 && lease.ExpansionCount == 0 && lease.Items.Length == 4 && lease.Items[3] == 23, "exact full stays within capacity");
        lease.Seal();
        lease.Release();

        lease = pool.Rent();
        Span<int> over = stackalloc int[5];
        for (int i = 0; i < over.Length; i++)
        {
            over[i] = 30 + i;
        }
        lease.Append(over);
        Expect(lease.Used == 5 && lease.Capacity > 5 && lease.ExpansionCount == 1 && pool.TotalExpansionCount == 1 && lease.Items.Length == 5 && lease.Items[4] == 34, "capacity+1 grows without truncation");
        int expandedCapacity = lease.Capacity;
        lease.Seal();
        lease.Release();

        lease = pool.Rent();
        buffer = lease.Buffer;
        Expect(lease.Used == 0 && lease.Capacity == expandedCapacity && lease.ExpansionCount == 1 && lease.Items.IsEmpty, "next batch after expansion resets used");
        Span<int> next = stackalloc int[2];
        next[0] = 70;
        next[1] = 71;
        lease.Append(next);
        ReadOnlySpan<int> nextItems = lease.Items;
        Expect(lease.Used == 2 && nextItems.Length == 2 && nextItems[0] == 70 && nextItems[1] == 71 && lease.ExpansionCount == 1 && lease.Capacity == expandedCapacity, "next batch has no stale tail");
        lease.Seal();
        lease.Release();
        Expect(pool.ActiveLeaseCount == 0 && pool.FreeBufferCount == 1, "pool idle after boundaries");

        var zeroPool = new ScratchBufferPool<int>(1, 0);
        ScratchBufferLease<int> zeroLease = zeroPool.Rent();
        Expect(zeroLease.Used == 0 && zeroLease.Capacity == 0 && zeroLease.Items.IsEmpty, "zero initial capacity starts empty");
        zeroLease.Append(5);
        ReadOnlySpan<int> zeroItems = zeroLease.Items;
        Expect(zeroLease.Used == 1 && zeroLease.ExpansionCount == 1 && zeroItems.Length == 1 && zeroItems[0] == 5, "grow from zero without truncation");
        zeroLease.Seal();
        zeroLease.Release();

        Console.WriteLine($"A20 capacity evidence: capacity-1 used=3 capacity=4; exact full used=4 capacity=4; +1 used=5 capacity={expandedCapacity}; next-after-expansion used=2 capacity={expandedCapacity} expansionCount=1; zero-init expansion=1.");
    }

    private static void PublishedLifetime()
    {
        var pool = new ScratchBufferPool<int>(1, 4);
        ScratchBufferLease<int> frame1 = pool.Rent();
        ScratchBuffer<int> buffer1 = frame1.Buffer;
        frame1.Append(1);
        frame1.Append(2);
        frame1.Seal();
        Expect(frame1.IsActive && buffer1.State == ScratchBufferState.Published, "frame1 published");

        ScratchBufferLease<int> frame2 = pool.Rent();
        ScratchBuffer<int> buffer2 = frame2.Buffer;
        Expect(!ReferenceEquals(buffer1, buffer2) && pool.BufferCount == 2 && pool.FallbackCreatedCount == 1 && pool.ActiveLeaseCount == 2, "full pool falls back to distinct buffer");
        frame2.Append(7);
        frame2.Append(8);
        frame2.Seal();
        ReadOnlySpan<int> first = frame1.Items;
        ReadOnlySpan<int> second = frame2.Items;
        Expect(first.Length == 2 && first[0] == 1 && first[1] == 2 && second.Length == 2 && second[0] == 7 && second[1] == 8, "published frame not overwritten");

        Expect(frame1.Release() && buffer1.State == ScratchBufferState.Free && buffer1.Used == 0 && frame2.IsActive && frame2.Used == 2, "release one leaves other published");
        ScratchBufferLease<int> frame3 = pool.Rent();
        Expect(ReferenceEquals(frame3.Buffer, buffer1) && frame3.Used == 0 && buffer1.Capacity == 4 && pool.BufferCount == 2 && pool.FallbackCreatedCount == 1 && pool.ReuseCount >= 1, "released buffer reused without growing pool");
        frame3.Append(9);
        frame3.Seal();
        ReadOnlySpan<int> stillSecond = frame2.Items;
        Expect(frame1.IsActive == false && stillSecond.Length == 2 && stillSecond[0] == 7 && stillSecond[1] == 8 && frame3.Used == 1 && frame3.Items[0] == 9, "reuse does not touch other published frame");

        bool staleAppendRejected = false;
        try
        {
            frame1.Append(99);
        }
        catch (InvalidOperationException)
        {
            staleAppendRejected = true;
        }
        Expect(staleAppendRejected && frame3.Used == 1 && frame3.Items[0] == 9, "stale lease cannot mutate reused buffer");
        Expect(frame1.Release() == false, "double release rejected");
        frame2.Release();
        frame3.Release();
        Expect(pool.ActiveLeaseCount == 0 && pool.FreeBufferCount == 2 && buffer1.Used == 0 && buffer2.Used == 0 && buffer1.State == ScratchBufferState.Free && buffer2.State == ScratchBufferState.Free, "all frames released clean");
    }

    private static void ReferenceClearing()
    {
        var pool = new ScratchBufferPool<WorldToken>(1, 8);
        var worldA = new WorldSession(11, 1);
        var worldB = new WorldSession(22, 2);
        WeakReference[] firstWorld = FillAndReleaseWorld(pool, worldA, 4);
        ForceGarbageCollection();
        for (int i = 0; i < firstWorld.Length; i++)
        {
            Expect(!firstWorld[i].IsAlive, "released batch clears old world references");
        }

        ScratchBufferLease<WorldToken> lease = pool.Rent();
        ScratchBuffer<WorldToken> buffer = lease.Buffer;
        Expect(buffer.State == ScratchBufferState.Writing && lease.Used == 0 && lease.Capacity == 8 && lease.ExpansionCount == 0 && lease.Items.IsEmpty, "next world batch starts clean");
        WeakReference[] secondWorld = FillHeldWorld(lease, worldB, 2);
        ReadOnlySpan<WorldToken> items = lease.Items;
        Expect(items.Length == 2 && items[0].Handle.Owner == worldB && items[0].Handle.Slot == 0 && items[1].Handle.Owner == worldB && items[1].Handle.Slot == 1, "only new world visible");
        Expect(lease.Used == 2 && buffer.TotalWritten == 6 && lease.Release() && buffer.Used == 0 && buffer.State == ScratchBufferState.Free, "used rather than capacity controls visible old-world cutoff");
        ForceGarbageCollection();
        for (int i = 0; i < secondWorld.Length; i++)
        {
            Expect(!secondWorld[i].IsAlive, "second released batch clears references");
        }
        Expect(buffer.Capacity == 8 && buffer.ExpansionCount == 0, "capacity retained across worlds");
    }

    private static void ForceGarbageCollection()
    {
        GC.Collect();
        GC.WaitForPendingFinalizers();
        GC.Collect();
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static WeakReference[] FillAndReleaseWorld(ScratchBufferPool<WorldToken> pool, WorldSession world, int count)
    {
        var weak = new WeakReference[count];
        ScratchBufferLease<WorldToken> lease = pool.Rent();
        for (int i = 0; i < count; i++)
        {
            var token = new WorldToken(new EntityHandle(world, i, 1));
            weak[i] = new WeakReference(token);
            lease.Append(token);
        }
        lease.Seal();
        ReadOnlySpan<WorldToken> items = lease.Items;
        Expect(items.Length == count, "filled world visible before release");
        Expect(lease.Release(), "filled world released");
        return weak;
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static WeakReference[] FillHeldWorld(ScratchBufferLease<WorldToken> lease, WorldSession world, int count)
    {
        var weak = new WeakReference[count];
        for (int i = 0; i < count; i++)
        {
            var token = new WorldToken(new EntityHandle(world, i, 1));
            weak[i] = new WeakReference(token);
            lease.Append(token);
        }
        lease.Seal();
        return weak;
    }

    private static void AllocationEvidence()
    {
        Span<int> four = stackalloc int[4];
        four[0] = 1;
        four[1] = 2;
        four[2] = 3;
        four[3] = 4;
        Span<int> nine = stackalloc int[9];
        for (int i = 0; i < nine.Length; i++)
        {
            nine[i] = i + 1;
        }
        Span<int> two = stackalloc int[2];
        two[0] = 70;
        two[1] = 71;
        Span<int> nextDestination = stackalloc int[4];

        long beforeInit = GC.GetAllocatedBytesForCurrentThread();
        var mainPool = new ScratchBufferPool<CellDelta>(2, 32);
        long initBytes = GC.GetAllocatedBytesForCurrentThread() - beforeInit;
        Expect(initBytes > 0, "initialization allocation measured separately");
        Expect(mainPool.PrewarmCount == 2 && mainPool.BufferCount == 2 && mainPool.FreeBufferCount == 2 && mainPool.ActiveLeaseCount == 0, "fixed prewarmed containers ready before hot path");

        long warmChecksum = RunDeltaFrames(mainPool, 8);
        Expect(warmChecksum > 0 && mainPool.ActiveLeaseCount == 0 && mainPool.BufferCount == 2 && mainPool.TotalExpansionCount == 0, "warmup completes without expansion");

        long beforeControl = GC.GetAllocatedBytesForCurrentThread();
        long controlSum = AllocatePerFrame(50);
        long controlBytes = GC.GetAllocatedBytesForCurrentThread() - beforeControl;
        Expect(controlBytes > 0 && controlSum > 0, "deliberate per-frame allocation turns probe red");

        long beforeHot = GC.GetAllocatedBytesForCurrentThread();
        long hotChecksum = RunDeltaFrames(mainPool, 300);
        long hotBytes = GC.GetAllocatedBytesForCurrentThread() - beforeHot;
        Expect(hotBytes == 0 && hotChecksum > 0, "main thread hot path zero allocation");
        Expect(mainPool.BufferCount == 2 && mainPool.FallbackCreatedCount == 0 && mainPool.TotalExpansionCount == 0 && mainPool.ActiveLeaseCount == 0 && mainPool.FreeBufferCount == 2, "steady pool shape unchanged");
        Expect(mainPool.RentCount == 616 && mainPool.ReleaseCount == 616 && mainPool.ReuseCount > 0 && mainPool.TotalWritten > 0 && mainPool.TotalRead > 0, "verifiable rent/release/read/write counts");

        long beforeExpansionInit = GC.GetAllocatedBytesForCurrentThread();
        var expansionPool = new ScratchBufferPool<int>(1, 4);
        long expansionInitBytes = GC.GetAllocatedBytesForCurrentThread() - beforeExpansionInit;
        ScratchBufferLease<int> initial = expansionPool.Rent();
        initial.Append(four);
        initial.Seal();
        initial.Release();

        long beforeExpansion = GC.GetAllocatedBytesForCurrentThread();
        ScratchBufferLease<int> growing = expansionPool.Rent();
        growing.Append(nine);
        int grownUsed = growing.Used;
        int grownCapacity = growing.Capacity;
        int grownExpansion = growing.ExpansionCount;
        growing.Seal();
        growing.Release();
        long expansionBytes = GC.GetAllocatedBytesForCurrentThread() - beforeExpansion;
        Expect(expansionInitBytes > 0 && expansionBytes > 0 && grownUsed == 9 && grownCapacity >= 9 && grownExpansion == 1 && expansionPool.TotalExpansionCount == 1, "expansion allocation measured separately");

        long beforeNext = GC.GetAllocatedBytesForCurrentThread();
        ScratchBufferLease<int> next = expansionPool.Rent();
        next.Append(two);
        next.Seal();
        ReadOnlySpan<int> nextItems = next.Items;
        int nextUsed = next.Used;
        int nextCapacity = next.Capacity;
        int nextExpansion = next.ExpansionCount;
        int nextLength = nextItems.Length;
        int nextFirst = nextItems[0];
        int nextSecond = nextItems[1];
        int nextCopied = next.CopyTo(nextDestination);
        next.Release();
        long nextBytes = GC.GetAllocatedBytesForCurrentThread() - beforeNext;
        Expect(nextBytes == 0 && nextUsed == 2 && nextLength == 2 && nextFirst == 70 && nextSecond == 71 && nextCopied == 2 && nextCapacity == grownCapacity && nextExpansion == 1, "next batch after expansion zero allocation and no stale tail");

        var zoneWorker = new ZoneHotWorker();
        var dueWorker = new DueHotWorker();
        var zoneThread = new Thread(zoneWorker.Run);
        var dueThread = new Thread(dueWorker.Run);
        zoneThread.Start();
        dueThread.Start();
        zoneThread.Join();
        dueThread.Join();

        Expect(zoneWorker.AllocatedBytes == 0 && zoneWorker.ControlBytes > 0 && zoneWorker.Checksum > 0, "zone worker thread independent zero allocation with observable red control");
        Expect(zoneWorker.BufferCount == 2 && zoneWorker.FallbackCreatedCount == 0 && zoneWorker.TotalExpansionCount == 0 && zoneWorker.ActiveLeaseCount == 0 && zoneWorker.RentCount == 816 && zoneWorker.ReleaseCount == 816 && zoneWorker.ReuseCount > 0 && zoneWorker.TotalWritten > 0 && zoneWorker.TotalRead > 0, "zone worker steady fixed containers and verifiable counts");
        Expect(dueWorker.AllocatedBytes == 0 && dueWorker.ControlBytes > 0 && dueWorker.Checksum > 0, "due worker thread independent zero allocation with observable red control");
        Expect(dueWorker.BufferCount == 2 && dueWorker.FallbackCreatedCount == 0 && dueWorker.TotalExpansionCount == 0 && dueWorker.ActiveLeaseCount == 0 && dueWorker.RentCount == 816 && dueWorker.ReleaseCount == 816 && dueWorker.ReuseCount > 0 && dueWorker.TotalWritten > 0 && dueWorker.TotalRead > 0, "due worker steady fixed containers and verifiable counts");

        Console.WriteLine($"A20 allocation evidence: init={initBytes}B expansionInit={expansionInitBytes}B expansion={expansionBytes}B nextAfterExpansion={nextBytes}B mainHot={hotBytes}B mainControl={controlBytes}B zoneHot={zoneWorker.AllocatedBytes}B zoneControl={zoneWorker.ControlBytes}B dueHot={dueWorker.AllocatedBytes}B dueControl={dueWorker.ControlBytes}B.");
        Console.WriteLine($"A20 count evidence: main rent/release={mainPool.RentCount}/{mainPool.ReleaseCount} reuse={mainPool.ReuseCount} written/read={mainPool.TotalWritten}/{mainPool.TotalRead}; zone rent/release={zoneWorker.RentCount}/{zoneWorker.ReleaseCount}; due rent/release={dueWorker.RentCount}/{dueWorker.ReleaseCount}.");
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static long AllocatePerFrame(int frames)
    {
        long sum = 0;
        object? last = null;
        for (int i = 0; i < frames; i++)
        {
            byte[] block = new byte[64];
            block[0] = (byte)i;
            sum += block[0];
            last = block;
        }
        GC.KeepAlive(last);
        return sum;
    }

    private static long RunDeltaFrames(ScratchBufferPool<CellDelta> pool, int frames)
    {
        Span<CellDelta> extra = stackalloc CellDelta[6];
        Span<CellDelta> destination = stackalloc CellDelta[16];
        long checksum = 0;
        for (int frame = 0; frame < frames; frame++)
        {
            ScratchBufferLease<CellDelta> first = pool.Rent();
            int count = 4 + (frame & 3);
            for (int i = 0; i < count; i++)
            {
                first.Append(new CellDelta(new EntityHandle(new WorldSession(1, 1), i + frame, 1), new CellKey(IndexLayer.Fine, frame + i, -i), true));
            }
            for (int i = 0; i < extra.Length; i++)
            {
                extra[i] = new CellDelta(new EntityHandle(new WorldSession(1, 1), i + 8, 1), new CellKey(IndexLayer.Fine, frame, i - frame), false);
            }
            first.Append(extra);
            first.Seal();
            ReadOnlySpan<CellDelta> firstItems = first.Items;
            int firstUsed = first.Used;
            int copied = first.CopyTo(destination);
            if (copied != firstUsed)
            {
                return -1;
            }
            for (int i = 0; i < copied; i++)
            {
                checksum += firstItems[i].Entity.Slot + destination[i].Cell.X + (firstItems[i].Added ? 1 : 0);
            }
            ScratchBufferLease<CellDelta> second = pool.Rent();
            second.Append(new CellDelta(new EntityHandle(new WorldSession(2, 2), frame, 2), new CellKey(IndexLayer.Coarse, frame, -frame), true));
            second.Append(new CellDelta(new EntityHandle(new WorldSession(2, 2), frame + 1, 2), new CellKey(IndexLayer.Coarse, frame + 1, frame), false));
            second.Seal();
            ReadOnlySpan<CellDelta> secondItems = second.Items;
            for (int i = 0; i < secondItems.Length; i++)
            {
                checksum += secondItems[i].Entity.Slot + secondItems[i].Entity.Generation;
            }
            first.Release();
            second.Release();
        }
        return checksum;
    }

    private static long RunZoneFrames(ScratchBufferPool<ZoneChange> pool, int frames)
    {
        Span<ZoneChange> extra = stackalloc ZoneChange[5];
        Span<ZoneChange> destination = stackalloc ZoneChange[16];
        long checksum = 0;
        for (int frame = 0; frame < frames; frame++)
        {
            ScratchBufferLease<ZoneChange> first = pool.Rent();
            int count = 3 + (frame & 3);
            for (int i = 0; i < count; i++)
            {
                first.Append(new ZoneChange(new EntityHandle(new WorldSession(3, 1), frame + i, 1), Zone.Hidden, Zone.Visible));
            }
            for (int i = 0; i < extra.Length; i++)
            {
                extra[i] = new ZoneChange(new EntityHandle(new WorldSession(3, 1), i + 8, 1), Zone.Preload, Zone.Hidden);
            }
            first.Append(extra);
            first.Seal();
            ReadOnlySpan<ZoneChange> firstItems = first.Items;
            int firstUsed = first.Used;
            int copied = first.CopyTo(destination);
            if (copied != firstUsed)
            {
                return -1;
            }
            for (int i = 0; i < copied; i++)
            {
                checksum += firstItems[i].Entity.Slot + destination[i].Entity.Slot + (int)firstItems[i].New + 1;
            }
            ScratchBufferLease<ZoneChange> second = pool.Rent();
            second.Append(new ZoneChange(new EntityHandle(new WorldSession(4, 2), frame, 1), Zone.NotFound, Zone.Preload));
            second.Append(new ZoneChange(new EntityHandle(new WorldSession(4, 2), frame + 1, 1), Zone.Visible, Zone.Hidden));
            second.Seal();
            ReadOnlySpan<ZoneChange> secondItems = second.Items;
            for (int i = 0; i < secondItems.Length; i++)
            {
                checksum += secondItems[i].Entity.Slot + (int)secondItems[i].New + 1;
            }
            first.Release();
            second.Release();
        }
        return checksum;
    }

    private static long RunDueFrames(ScratchBufferPool<DeliveryStamp> pool, int frames)
    {
        Span<DeliveryStamp> extra = stackalloc DeliveryStamp[5];
        Span<DeliveryStamp> destination = stackalloc DeliveryStamp[16];
        long checksum = 0;
        for (int frame = 0; frame < frames; frame++)
        {
            ScratchBufferLease<DeliveryStamp> first = pool.Rent();
            int count = 3 + (frame & 3);
            for (int i = 0; i < count; i++)
            {
                first.Append(new DeliveryStamp(new EntityHandle(new WorldSession(5, 1), frame + i, 1), frame + i, frame * 10L + i));
            }
            for (int i = 0; i < extra.Length; i++)
            {
                extra[i] = new DeliveryStamp(new EntityHandle(new WorldSession(5, 1), i + 8, 1), i, (long)i + 100);
            }
            first.Append(extra);
            first.Seal();
            ReadOnlySpan<DeliveryStamp> firstItems = first.Items;
            int firstUsed = first.Used;
            int copied = first.CopyTo(destination);
            if (copied != firstUsed)
            {
                return -1;
            }
            for (int i = 0; i < copied; i++)
            {
                checksum += firstItems[i].Owner.Slot + destination[i].Revision + firstItems[i].DueTick;
            }
            ScratchBufferLease<DeliveryStamp> second = pool.Rent();
            second.Append(new DeliveryStamp(new EntityHandle(new WorldSession(6, 2), frame, 1), frame, frame * 2L));
            second.Append(new DeliveryStamp(new EntityHandle(new WorldSession(6, 2), frame + 1, 1), frame + 1, frame * 2L + 1));
            second.Seal();
            ReadOnlySpan<DeliveryStamp> secondItems = second.Items;
            for (int i = 0; i < secondItems.Length; i++)
            {
                checksum += secondItems[i].Owner.Slot + secondItems[i].Revision + secondItems[i].DueTick;
            }
            first.Release();
            second.Release();
        }
        return checksum;
    }

    /// <summary>用于核对释放后不保活旧世界对象的引用载体。</summary>
    private sealed class WorldToken
    {
        internal WorldToken(EntityHandle handle)
        {
            Handle = handle;
        }

        internal EntityHandle Handle { get; }
    }

    /// <summary>在独立线程上测量 ZoneChange 热路径分配与稳定缓冲复用。</summary>
    private sealed class ZoneHotWorker
    {
        internal long AllocatedBytes { get; private set; }
        internal long ControlBytes { get; private set; }
        internal long Checksum { get; private set; }
        internal long RentCount { get; private set; }
        internal long ReleaseCount { get; private set; }
        internal long ReuseCount { get; private set; }
        internal int BufferCount { get; private set; }
        internal int FallbackCreatedCount { get; private set; }
        internal int TotalExpansionCount { get; private set; }
        internal long TotalWritten { get; private set; }
        internal long TotalRead { get; private set; }
        internal int ActiveLeaseCount { get; private set; }

        internal void Run()
        {
            var pool = new ScratchBufferPool<ZoneChange>(2, 32);
            RunZoneFrames(pool, 8);
            long beforeControl = GC.GetAllocatedBytesForCurrentThread();
            long controlSum = AllocatePerFrame(50);
            ControlBytes = GC.GetAllocatedBytesForCurrentThread() - beforeControl;
            if (controlSum < 0)
            {
                ControlBytes = -1;
            }
            long beforeHot = GC.GetAllocatedBytesForCurrentThread();
            Checksum = RunZoneFrames(pool, 400);
            AllocatedBytes = GC.GetAllocatedBytesForCurrentThread() - beforeHot;
            RentCount = pool.RentCount;
            ReleaseCount = pool.ReleaseCount;
            ReuseCount = pool.ReuseCount;
            BufferCount = pool.BufferCount;
            FallbackCreatedCount = pool.FallbackCreatedCount;
            TotalExpansionCount = pool.TotalExpansionCount;
            TotalWritten = pool.TotalWritten;
            TotalRead = pool.TotalRead;
            ActiveLeaseCount = pool.ActiveLeaseCount;
        }
    }

    /// <summary>在独立线程上测量 DeliveryStamp 热路径分配与稳定缓冲复用。</summary>
    private sealed class DueHotWorker
    {
        internal long AllocatedBytes { get; private set; }
        internal long ControlBytes { get; private set; }
        internal long Checksum { get; private set; }
        internal long RentCount { get; private set; }
        internal long ReleaseCount { get; private set; }
        internal long ReuseCount { get; private set; }
        internal int BufferCount { get; private set; }
        internal int FallbackCreatedCount { get; private set; }
        internal int TotalExpansionCount { get; private set; }
        internal long TotalWritten { get; private set; }
        internal long TotalRead { get; private set; }
        internal int ActiveLeaseCount { get; private set; }

        internal void Run()
        {
            var pool = new ScratchBufferPool<DeliveryStamp>(2, 32);
            RunDueFrames(pool, 8);
            long beforeControl = GC.GetAllocatedBytesForCurrentThread();
            long controlSum = AllocatePerFrame(50);
            ControlBytes = GC.GetAllocatedBytesForCurrentThread() - beforeControl;
            if (controlSum < 0)
            {
                ControlBytes = -1;
            }
            long beforeHot = GC.GetAllocatedBytesForCurrentThread();
            Checksum = RunDueFrames(pool, 400);
            AllocatedBytes = GC.GetAllocatedBytesForCurrentThread() - beforeHot;
            RentCount = pool.RentCount;
            ReleaseCount = pool.ReleaseCount;
            ReuseCount = pool.ReuseCount;
            BufferCount = pool.BufferCount;
            FallbackCreatedCount = pool.FallbackCreatedCount;
            TotalExpansionCount = pool.TotalExpansionCount;
            TotalWritten = pool.TotalWritten;
            TotalRead = pool.TotalRead;
            ActiveLeaseCount = pool.ActiveLeaseCount;
        }
    }
}
