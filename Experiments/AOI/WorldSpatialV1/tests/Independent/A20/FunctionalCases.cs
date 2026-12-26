using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using WorldSpatial.V1.ScratchBuffers;

namespace WorldSpatial.V1.Independent.A20
{
    /// <summary>独立功能用例：容量边界、满容量回退、清空残留、扩容单列与生命周期负控。</summary>
    internal static class FunctionalCases
    {
        public static void CapacityBoundaries(CheckLog log)
        {
            const string CaseId = "T01";
            var pool = new ScratchBufferPool<int>(2, 8);
            log.Assert(pool.PrewarmCount == 2 && pool.BufferCount == 2 && pool.FreeBufferCount == 2 &&
                pool.ActiveLeaseCount == 0 && pool.FallbackCreatedCount == 0 && pool.TotalExpansionCount == 0 &&
                pool.TotalWritten == 0 && pool.TotalRead == 0, CaseId, "fixed-prewarm",
                "prewarm=2;capacity=8;all counters zero");
            long expectedRead = 0;
            long expectedWritten = 0;

            int[] expectedA = MakeSequence(100, 7);
            ScratchBufferLease<int> leaseA = pool.Rent();
            ScratchBuffer<int> rawA = leaseA.Buffer;
            log.Assert(leaseA.IsActive && rawA.State == ScratchBufferState.Writing &&
                leaseA.Used == 0 && leaseA.Capacity == 8 && leaseA.ExpansionCount == 0,
                CaseId, "batch-A-begin", "state=Writing;used=0;capacity=8;expansion=0");
            AppendAll(leaseA, expectedA);
            leaseA.Seal();
            expectedWritten += expectedA.Length;
            log.Assert(rawA.State == ScratchBufferState.Published && leaseA.Used == 7 &&
                leaseA.Capacity == 8 && leaseA.ExpansionCount == 0,
                CaseId, "capacity-minus-one", "used=7;capacity=8;expansion=0");
            log.ExpectSequence(leaseA.Items, expectedA, CaseId, "batch-A-items");
            expectedRead += expectedA.Length;
            log.Assert(leaseA.Buffer.TotalRead == expectedRead && leaseA.Buffer.TotalWritten == expectedWritten,
                CaseId, "batch-A-read-accounting", "totalRead=" + expectedRead + ";totalWritten=" + expectedWritten);

            int[] wide = MakeSentinel(32, -999);
            int copiedA = leaseA.CopyTo(wide);
            expectedRead += expectedA.Length;
            log.Assert(copiedA == 7 && MatchesPrefix(wide, expectedA) && AllEqual(wide, 7, wide.Length, -999),
                CaseId, "batch-A-copy-no-tail", "copied=7;capacity tail unchanged sentinel=-999");
            log.Assert(leaseA.Buffer.TotalRead == expectedRead, CaseId, "batch-A-copy-accounting",
                "totalRead=" + expectedRead);

            int[] shortDestination = MakeSentinel(6, -777);
            log.AssertThrows<ArgumentException>(() => leaseA.CopyTo(shortDestination), CaseId, "short-destination-throws");
            log.Assert(AllEqual(shortDestination, 0, shortDestination.Length, -777) &&
                leaseA.Buffer.TotalRead == expectedRead, CaseId, "short-destination-no-truncation",
                "destination untouched;totalRead unchanged=" + expectedRead);
            leaseA.Release();
            log.Assert(!leaseA.IsActive && !leaseA.Release() && rawA.Used == 0 &&
                rawA.State == ScratchBufferState.Free, CaseId, "batch-A-release",
                "used=0;state=Free;expired release=false");

            int[] expectedB = MakeSequence(200, 8);
            ScratchBufferLease<int> leaseB = pool.Rent();
            AppendAll(leaseB, expectedB);
            leaseB.Seal();
            expectedWritten += expectedB.Length;
            log.Assert(leaseB.Used == 8 && leaseB.Capacity == 8 && leaseB.ExpansionCount == 0,
                CaseId, "exact-full", "used=8;capacity=8;expansion=0");
            log.ExpectSequence(leaseB.Items, expectedB, CaseId, "batch-B-no-stale-tail");
            expectedRead += expectedB.Length;
            leaseB.Release();

            int[] expectedC = MakeSequence(300, 9);
            ScratchBufferLease<int> leaseC = pool.Rent();
            AppendAll(leaseC, expectedC);
            leaseC.Seal();
            expectedWritten += expectedC.Length;
            log.Assert(leaseC.Used == 9 && leaseC.Capacity >= 9 && leaseC.ExpansionCount == 1 &&
                leaseC.Buffer.PeakUsed == 9, CaseId, "over-capacity-expands",
                "used=9;capacity=" + leaseC.Capacity + ";expansion=1;peakUsed=9");
            log.ExpectSequence(leaseC.Items, expectedC, CaseId, "batch-C-no-truncation");
            expectedRead += expectedC.Length;
            leaseC.Release();

            int[] expectedD = MakeSequence(400, 3);
            ScratchBufferLease<int> leaseD = pool.Rent();
            AppendAll(leaseD, expectedD);
            leaseD.Seal();
            expectedWritten += expectedD.Length;
            log.Assert(leaseD.Used == 3 && leaseD.Items.Length == 3 && leaseD.ExpansionCount == 1,
                CaseId, "next-batch-after-expansion", "used=3;itemsLength=3;expansion still 1");
            expectedRead += expectedD.Length;
            log.ExpectSequence(leaseD.Items, expectedD, CaseId, "batch-D-no-old-world");
            expectedRead += expectedD.Length;
            leaseD.Release();

            log.Assert(pool.RentCount == 4 && pool.ReleaseCount == 4 && pool.ReuseCount == 3 &&
                pool.FallbackCreatedCount == 0 && pool.BufferCount == 2 && pool.FreeBufferCount == 2 &&
                pool.ActiveLeaseCount == 0 && pool.TotalExpansionCount == 1 &&
                pool.TotalWritten == expectedWritten && pool.TotalRead == expectedRead,
                CaseId, "pool-accounting", "rent=" + pool.RentCount + ";release=" + pool.ReleaseCount +
                ";reuse=" + pool.ReuseCount + ";fallback=" + pool.FallbackCreatedCount +
                ";bufferCount=" + pool.BufferCount + ";free=" + pool.FreeBufferCount +
                ";active=" + pool.ActiveLeaseCount + ";expansion=" + pool.TotalExpansionCount +
                ";written=" + pool.TotalWritten + ";read=" + pool.TotalRead);
        }

        public static void FullCapacityFallback(CheckLog log)
        {
            const string CaseId = "T02";
            var pool = new ScratchBufferPool<int>(2, 8);
            int[] expected1 = MakeSequence(1000, 8);
            int[] expected2 = MakeSequence(2000, 5);
            int[] expected3 = MakeSequence(3000, 8);
            int[] expected4 = MakeSequence(4000, 2);

            ScratchBufferLease<int> lease1 = pool.Rent();
            ScratchBuffer<int> raw1 = lease1.Buffer;
            AppendAll(lease1, expected1);
            lease1.Seal();
            ScratchBufferLease<int> lease2 = pool.Rent();
            ScratchBuffer<int> raw2 = lease2.Buffer;
            AppendAll(lease2, expected2);
            lease2.Seal();
            log.Assert(!ReferenceEquals(raw1, raw2) && pool.FreeBufferCount == 0 &&
                pool.ActiveLeaseCount == 2 && pool.FallbackCreatedCount == 0,
                CaseId, "two-published-frames", "distinct buffers;free=0;active=2;fallback=0");
            log.Assert(raw1.State == ScratchBufferState.Published && raw2.State == ScratchBufferState.Published,
                CaseId, "published-not-free", "both published and must not be selected by Rent");

            ScratchBufferLease<int> lease3 = pool.Rent();
            ScratchBuffer<int> raw3 = lease3.Buffer;
            log.Assert(pool.FallbackCreatedCount == 1 && pool.BufferCount == 3 &&
                pool.FreeBufferCount == 0 && pool.ActiveLeaseCount == 3 &&
                !ReferenceEquals(raw3, raw1) && !ReferenceEquals(raw3, raw2),
                CaseId, "fallback-is-independent", "fallback=1;bufferCount=3;distinct from published frames");
            AppendAll(lease3, expected3);
            lease3.Seal();

            log.ExpectSequence(lease1.Items, expected1, CaseId, "published-frame-1-intact");
            log.ExpectSequence(lease2.Items, expected2, CaseId, "published-frame-2-intact");
            log.ExpectSequence(lease3.Items, expected3, CaseId, "fallback-frame-intact");
            log.AssertThrows<InvalidOperationException>(() => lease1.Append(42), CaseId, "append-after-seal-rejected");
            log.AssertThrows<InvalidOperationException>(() => lease1.Seal(), CaseId, "double-seal-rejected");

            log.Assert(lease1.Release(), CaseId, "release-published-frame", "Release=true");
            log.Assert(raw1.Used == 0 && raw1.State == ScratchBufferState.Free,
                CaseId, "released-buffer-cleared", "used=0;state=Free");
            ScratchBufferLease<int> lease4 = pool.Rent();
            ScratchBuffer<int> raw4 = lease4.Buffer;
            log.Assert(ReferenceEquals(raw1, raw4) && pool.FallbackCreatedCount == 1 &&
                pool.BufferCount == 3 && pool.ActiveLeaseCount == 3,
                CaseId, "reuse-released-only", "reused raw1;fallback stays 1;no new buffer");
            log.Assert(!lease1.IsActive && !lease1.Release(), CaseId, "expired-lease-inactive",
                "old lease IsActive=false;Release=false");
            log.AssertThrows<InvalidOperationException>(() => lease1.Append(99), CaseId, "expired-append-rejected");
            log.AssertThrows<InvalidOperationException>(() => TouchItems(lease1), CaseId, "expired-items-rejected");

            AppendAll(lease4, expected4);
            lease4.Seal();
            log.ExpectSequence(lease4.Items, expected4, CaseId, "reused-frame-fresh");
            log.ExpectSequence(lease2.Items, expected2, CaseId, "published-frame-2-still-intact");
            log.ExpectSequence(lease3.Items, expected3, CaseId, "published-frame-3-still-intact");
            lease4.Release();
            lease2.Release();
            lease3.Release();
            log.Assert(pool.ActiveLeaseCount == 0 && pool.FreeBufferCount == 3 &&
                pool.RentCount == 4 && pool.ReleaseCount == 4 && pool.FallbackCreatedCount == 1,
                CaseId, "pool-final-state", "free=3;active=0;rent=4;release=4;fallback=1");
        }

        public static void ClearNoOldWorld(CheckLog log)
        {
            const string CaseId = "T03";
            var pool = new ScratchBufferPool<string>(1, 16);
            List<WeakReference<string>> oldWorldRefs = SeedOldWorld(pool, log, CaseId);
            log.Assert(pool.FreeBufferCount == 1 && pool.ActiveLeaseCount == 0,
                CaseId, "old-world-released", "free=1;active=0");

            bool allCollected = false;
            for (int attempt = 0; attempt < 3 && !allCollected; attempt++)
            {
                GC.Collect();
                GC.WaitForPendingFinalizers();
                GC.Collect();
                allCollected = true;
                for (int i = 0; i < oldWorldRefs.Count; i++)
                {
                    if (oldWorldRefs[i].TryGetTarget(out _))
                    {
                        allCollected = false;
                    }
                }
            }

            log.Assert(allCollected, CaseId, "old-references-cleared",
                "old world weak references collected=" + allCollected + ";refs=" + oldWorldRefs.Count);

            string[] newWorld = { "fresh-alpha", "fresh-beta", "fresh-gamma" };
            ScratchBufferLease<string> lease = pool.Rent();
            AppendAll(lease, newWorld);
            lease.Seal();
            log.Assert(lease.Used == 3 && lease.Items.Length == 3, CaseId, "new-world-used-only",
                "used=3;itemsLength=3;capacity=" + lease.Capacity);
            log.ExpectSequence(lease.Items, newWorld, CaseId, "new-world-values");
            for (int i = 0; i < oldWorldRefs.Count; i++)
            {
                if (oldWorldRefs[i].TryGetTarget(out string? oldValue))
                {
                    bool present = false;
                    ReadOnlySpan<string> items = lease.Items;
                    for (int j = 0; j < items.Length; j++)
                    {
                        if (string.Equals(items[j], oldValue, StringComparison.Ordinal))
                        {
                            present = true;
                        }
                    }

                    log.Assert(!present, CaseId, "no-old-value-leak", "old value still exposed=" + oldValue);
                    break;
                }
            }

            lease.Release();
        }

        public static void ExpansionAccounting(CheckLog log)
        {
            const string CaseId = "T05";
            long beforeInit = GC.GetAllocatedBytesForCurrentThread();
            var pool = new ScratchBufferPool<int>(1, 0);
            long initBytes = GC.GetAllocatedBytesForCurrentThread() - beforeInit;
            log.Note(CaseId, "init-alloc-bytes", initBytes.ToString());
            log.Assert(pool.PrewarmCount == 1 && pool.BufferCount == 1 && pool.FreeBufferCount == 1,
                CaseId, "empty-initial-capacity", "prewarm=1;initialCapacity=0;free=1");

            ScratchBufferLease<int> lease = pool.Rent();
            log.Assert(lease.Capacity == 0 && lease.ExpansionCount == 0, CaseId, "first-begin-zero-capacity",
                "capacity=0;expansion=0");
            long beforeExpansion = GC.GetAllocatedBytesForCurrentThread();
            int[] five = MakeSequence(500, 5);
            AppendAll(lease, five);
            long expansionBytes = GC.GetAllocatedBytesForCurrentThread() - beforeExpansion;
            log.Note(CaseId, "expansion-alloc-bytes", expansionBytes.ToString());
            lease.Seal();
            log.Assert(lease.Used == 5 && lease.Capacity >= 5 && lease.ExpansionCount == 2 &&
                pool.FallbackCreatedCount == 0 && pool.BufferCount == 1,
                CaseId, "expansion-single-column", "used=5;capacity=" + lease.Capacity +
                ";expansion=2;fallback=0;bufferCount=1");
            log.ExpectSequence(lease.Items, five, CaseId, "expansion-order-preserved");
            lease.Release();

            long beforeSteady = GC.GetAllocatedBytesForCurrentThread();
            ScratchBufferLease<int> next = pool.Rent();
            AppendAll(next, five);
            next.Seal();
            long steadyBytes = GC.GetAllocatedBytesForCurrentThread() - beforeSteady;
            log.ExpectSequence(next.Items, five, CaseId, "post-expansion-batch-order");
            int expansionAfterSteady = next.ExpansionCount;
            next.Release();
            log.Note(CaseId, "post-expansion-steady-alloc-bytes", steadyBytes.ToString());
            log.Assert(steadyBytes == 0 && expansionAfterSteady == 2, CaseId, "post-expansion-steady-zero-alloc",
                "steadyBytes=" + steadyBytes + ";expansion still " + expansionAfterSteady);
        }

        public static void LifecycleNegativeControls(CheckLog log)
        {
            const string CaseId = "T06";
            log.AssertThrows<ArgumentOutOfRangeException>(() => _ = new ScratchBufferPool<int>(-1, 8),
                CaseId, "negative-prewarm-rejected");
            log.AssertThrows<ArgumentOutOfRangeException>(() => _ = new ScratchBufferPool<int>(1, -1),
                CaseId, "negative-capacity-rejected");

            ScratchBufferLease<int> defaultLease = default;
            log.Assert(!defaultLease.IsActive, CaseId, "default-lease-inactive", "IsActive=false");
            log.Assert(!defaultLease.Release(), CaseId, "default-lease-release-false", "Release=false");
            log.AssertThrows<InvalidOperationException>(() => _ = defaultLease.Buffer, CaseId, "default-buffer-throws");
            log.AssertThrows<InvalidOperationException>(() => _ = defaultLease.Used, CaseId, "default-used-throws");
            log.AssertThrows<InvalidOperationException>(() => defaultLease.Append(1), CaseId, "default-append-throws");
            log.AssertThrows<InvalidOperationException>(() => defaultLease.Seal(), CaseId, "default-seal-throws");
            log.AssertThrows<InvalidOperationException>(() => defaultLease.CopyTo(new int[1]),
                CaseId, "default-copyto-throws");

            var pool = new ScratchBufferPool<int>(1, 4);
            ScratchBufferLease<int> lease = pool.Rent();
            lease.Append(7);
            lease.Append(8);
            log.AssertThrows<ArgumentException>(() => lease.CopyTo(new int[1]),
                CaseId, "insufficient-destination-throws");
            log.Assert(lease.Used == 2 && lease.Buffer.TotalRead == 0, CaseId, "failed-copy-no-side-effect",
                "used=2;totalRead=0");
            lease.Release();
            log.Assert(!lease.IsActive && !lease.Release(), CaseId, "double-release-false", "Release=false");
            log.AssertThrows<InvalidOperationException>(() => lease.Append(3), CaseId, "released-append-throws");
            log.AssertThrows<InvalidOperationException>(() => lease.Seal(), CaseId, "released-seal-throws");
            log.AssertThrows<InvalidOperationException>(() => lease.CopyTo(new int[4]),
                CaseId, "released-copyto-throws");
            log.Assert(pool.ActiveLeaseCount == 0 && pool.FreeBufferCount == 1 &&
                pool.RentCount == 1 && pool.ReleaseCount == 1, CaseId, "lifecycle-accounting",
                "active=0;free=1;rent=1;release=1");
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static List<WeakReference<string>> SeedOldWorld(ScratchBufferPool<string> pool, CheckLog log, string caseId)
        {
            var weakRefs = new List<WeakReference<string>>();
            ScratchBufferLease<string> lease = pool.Rent();
            ScratchBuffer<string> raw = lease.Buffer;
            var strings = new string[8];
            for (int i = 0; i < strings.Length; i++)
            {
                strings[i] = new string('o', 24) + i.ToString();
                weakRefs.Add(new WeakReference<string>(strings[i]));
                lease.Append(strings[i]);
            }

            lease.Seal();
            var destination = new string[strings.Length];
            log.Assert(lease.CopyTo(destination) == strings.Length, caseId, "old-world-copy", "copied=8");
            lease.Release();
            log.Assert(raw.Used == 0 && raw.State == ScratchBufferState.Free, caseId, "old-world-used-cleared",
                "used=0;state=Free");
            return weakRefs;
        }

        private static void TouchItems(ScratchBufferLease<int> lease)
        {
            _ = lease.Items;
        }

        private static void AppendAll<T>(ScratchBufferLease<T> lease, T[] values)
        {
            for (int i = 0; i < values.Length; i++)
            {
                lease.Append(values[i]);
            }
        }

        private static int[] MakeSequence(int baseValue, int count)
        {
            var result = new int[count];
            for (int i = 0; i < count; i++)
            {
                result[i] = baseValue + i;
            }

            return result;
        }

        private static int[] MakeSentinel(int length, int value)
        {
            var result = new int[length];
            for (int i = 0; i < length; i++)
            {
                result[i] = value;
            }

            return result;
        }

        private static bool MatchesPrefix(int[] actual, int[] expected)
        {
            for (int i = 0; i < expected.Length; i++)
            {
                if (actual[i] != expected[i])
                {
                    return false;
                }
            }

            return true;
        }

        private static bool AllEqual(int[] values, int start, int end, int sentinel)
        {
            for (int i = start; i < end; i++)
            {
                if (values[i] != sentinel)
                {
                    return false;
                }
            }

            return true;
        }
    }
}
