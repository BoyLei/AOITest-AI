using System;
using System.Diagnostics;
using System.Reflection;
using System.Threading;
using WorldSpatial.V1.ScratchBuffers;

namespace WorldSpatial.V1.Independent.A20
{
    /// <summary>线程独立的代表性普通热路径分配测量及故意每帧分配负控。</summary>
    internal sealed class ThreadWorkItem
    {
        private readonly int prewarm;
        private readonly int warmupFrames;
        private readonly int measuredFrames;
        private readonly int appendCount;
        private readonly bool deliberateAllocate;
        private readonly int[] sourceChunk;
        private readonly int[] destination;
        private ScratchBufferPool<int>? pool;

        private long allocatedBytes;
        private long actualSum;
        private long expectedSum;
        private int gc0Before;
        private int gc0After;
        private int gc1Before;
        private int gc1After;
        private int gc2Before;
        private int gc2After;
        private long poolRentCount;
        private long poolReleaseCount;
        private long poolReuseCount;
        private long poolExpansionCount;
        private long poolFallbackCreatedCount;
        private long poolTotalWritten;
        private long poolTotalRead;
        private int poolFreeBufferCount;
        private int poolActiveLeaseCount;

        public ThreadWorkItem(int prewarm, int warmupFrames, int measuredFrames,
            int appendCount, int[] sourceChunk, bool deliberateAllocate = false)
        {
            this.prewarm = prewarm;
            this.warmupFrames = warmupFrames;
            this.measuredFrames = measuredFrames;
            this.appendCount = appendCount;
            this.sourceChunk = sourceChunk;
            this.deliberateAllocate = deliberateAllocate;
            destination = new int[appendCount];
            ComputeExpectedSum();
        }

        public long AllocatedBytes => allocatedBytes;

        public long ActualSum => actualSum;

        public long ExpectedSum => expectedSum;

        public int Gc0Delta => gc0After - gc0Before;

        public int Gc1Delta => gc1After - gc1Before;

        public int Gc2Delta => gc2After - gc2Before;

        public long PoolRentCount => poolRentCount;

        public long PoolReleaseCount => poolReleaseCount;

        public long PoolReuseCount => poolReuseCount;

        public long PoolExpansionCount => poolExpansionCount;

        public long PoolFallbackCreatedCount => poolFallbackCreatedCount;

        public long PoolTotalWritten => poolTotalWritten;

        public long PoolTotalRead => poolTotalRead;

        public int PoolFreeBufferCount => poolFreeBufferCount;

        public int PoolActiveLeaseCount => poolActiveLeaseCount;

        public void Execute()
        {
            var target = new ScratchBufferPool<int>(prewarm, 64);
            pool = target;
            for (int frame = 0; frame < warmupFrames; frame++)
            {
                RunFrame(frame);
            }

            _ = GC.GetAllocatedBytesForCurrentThread();
            gc0Before = GC.CollectionCount(0);
            gc1Before = GC.CollectionCount(1);
            gc2Before = GC.CollectionCount(2);
            long before = GC.GetAllocatedBytesForCurrentThread();
            for (int frame = warmupFrames; frame < warmupFrames + measuredFrames; frame++)
            {
                actualSum += RunFrame(frame);
            }

            allocatedBytes = GC.GetAllocatedBytesForCurrentThread() - before;
            gc0After = GC.CollectionCount(0);
            gc1After = GC.CollectionCount(1);
            gc2After = GC.CollectionCount(2);
            poolRentCount = target.RentCount;
            poolReleaseCount = target.ReleaseCount;
            poolReuseCount = target.ReuseCount;
            poolExpansionCount = target.TotalExpansionCount;
            poolFallbackCreatedCount = target.FallbackCreatedCount;
            poolTotalWritten = target.TotalWritten;
            poolTotalRead = target.TotalRead;
            poolFreeBufferCount = target.FreeBufferCount;
            poolActiveLeaseCount = target.ActiveLeaseCount;
        }

        private long RunFrame(int frame)
        {
            if (deliberateAllocate)
            {
                var garbage = new int[4];
                garbage[0] = frame;
            }

            ScratchBufferPool<int> target = pool!;
            ScratchBufferLease<int> lease = target.Rent();
            int singleCount = appendCount - 2;
            for (int i = 0; i < singleCount; i++)
            {
                lease.Append((frame * 1000) + i);
            }

            lease.Append(sourceChunk.AsSpan(0, 2));
            lease.Seal();
            ReadOnlySpan<int> items = lease.Items;
            long sum = 0;
            for (int i = 0; i < items.Length; i++)
            {
                sum += items[i];
            }

            int copied = lease.CopyTo(destination);
            for (int i = 0; i < copied; i++)
            {
                sum += destination[i];
            }

            lease.Release();
            return sum;
        }

        private void ComputeExpectedSum()
        {
            int singleCount = appendCount - 2;
            for (int frame = warmupFrames; frame < warmupFrames + measuredFrames; frame++)
            {
                long frameSum = sourceChunk[0] + sourceChunk[1];
                for (int i = 0; i < singleCount; i++)
                {
                    frameSum += (frame * 1000) + i;
                }

                expectedSum += frameSum * 2;
            }
        }
    }

    /// <summary>零分配热路径与故意分配负控的入口。</summary>
    internal static class AllocationCases
    {
        public static void SingleThreadHotPath(CheckLog log)
        {
            const string CaseId = "T04a";
            var item = new ThreadWorkItem(4, 32, 240, 12, new[] { 91, 92 });
            item.Execute();
            VerifyWorkItem(log, CaseId, "main", item, 4, 272, 12);
        }

        public static void MultiThreadHotPath(CheckLog log)
        {
            const string CaseId = "T04b";
            int[] chunk = { 71, 72 };
            var first = new ThreadWorkItem(2, 16, 120, 8, chunk);
            var second = new ThreadWorkItem(2, 16, 120, 8, chunk);
            var threadA = new Thread(first.Execute);
            var threadB = new Thread(second.Execute);
            threadA.Start();
            threadB.Start();
            threadA.Join();
            threadB.Join();
            VerifyWorkItem(log, CaseId, "worker-A", first, 2, 136, 8);
            VerifyWorkItem(log, CaseId, "worker-B", second, 2, 136, 8);
        }

        public static void DeliberateAllocationRedControl(CheckLog log)
        {
            const string CaseId = "T07";
            string assemblyPath = Assembly.GetExecutingAssembly().Location;
            var info = new ProcessStartInfo("dotnet");
            info.ArgumentList.Add(assemblyPath);
            info.ArgumentList.Add("--red-control");
            info.UseShellExecute = false;
            info.RedirectStandardOutput = true;
            info.RedirectStandardError = true;
            using Process? process = Process.Start(info);
            if (process is null)
            {
                log.Assert(false, CaseId, "red-control-process", "failed to start self red-control process");
                return;
            }

            string stdout = process.StandardOutput.ReadToEnd();
            string stderr = process.StandardError.ReadToEnd();
            process.WaitForExit();
            log.Note(CaseId, "red-control-exit", process.ExitCode.ToString());
            log.Assert(process.ExitCode == 1 && stdout.Contains("RED_CONTROL_EXPECTED_FAIL", StringComparison.Ordinal),
                CaseId, "deliberate-per-frame-allocation-red",
                "exit=" + process.ExitCode + ";expectedFailMarker=" +
                stdout.Contains("RED_CONTROL_EXPECTED_FAIL", StringComparison.Ordinal) +
                ";stderr=" + stderr.Replace("\n", " "));
        }

        public static int RunRedControl()
        {
            var item = new ThreadWorkItem(4, 16, 120, 12, new[] { 91, 92 }, true);
            item.Execute();
            Console.WriteLine("RED_CONTROL_ALLOC_BYTES=" + item.AllocatedBytes);
            if (item.AllocatedBytes == 0)
            {
                Console.WriteLine("RED_CONTROL_GATE_MISSED");
                return 2;
            }

            Console.WriteLine("RED_CONTROL_EXPECTED_FAIL: deliberate per-frame allocation detected");
            return 1;
        }

        private static void VerifyWorkItem(CheckLog log, string caseId, string threadName,
            ThreadWorkItem item, int prewarm, long totalFrames, int appendCount)
        {
            log.Note(caseId, threadName + "-alloc-bytes", item.AllocatedBytes.ToString());
            log.Assert(item.AllocatedBytes == 0, caseId, threadName + "-zero-alloc",
                "allocatedBytes=" + item.AllocatedBytes);
            log.Assert(item.Gc0Delta == 0 && item.Gc1Delta == 0 && item.Gc2Delta == 0,
                caseId, threadName + "-gc-counts",
                "gc0=" + item.Gc0Delta + ";gc1=" + item.Gc1Delta + ";gc2=" + item.Gc2Delta);
            log.Assert(item.ActualSum == item.ExpectedSum, caseId, threadName + "-oracle-checksum",
                "expected=" + item.ExpectedSum + ";actual=" + item.ActualSum);
            log.Assert(item.PoolRentCount == totalFrames && item.PoolReleaseCount == totalFrames &&
                item.PoolReuseCount == totalFrames - 1 && item.PoolFallbackCreatedCount == 0 &&
                item.PoolExpansionCount == 0 && item.PoolFreeBufferCount == prewarm &&
                item.PoolActiveLeaseCount == 0 && item.PoolTotalWritten == totalFrames * appendCount &&
                item.PoolTotalRead == totalFrames * appendCount * 2,
                caseId, threadName + "-pool-counters",
                "rent=" + item.PoolRentCount + ";release=" + item.PoolReleaseCount +
                ";reuse=" + item.PoolReuseCount + ";fallback=" + item.PoolFallbackCreatedCount +
                ";expansion=" + item.PoolExpansionCount + ";written=" + item.PoolTotalWritten +
                ";read=" + item.PoolTotalRead);
        }
    }
}
