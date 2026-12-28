using System;

namespace WorldSpatial.V1.ScratchBuffers
{
    /// <summary>固定预热容量的临时缓冲区池；逐批借出与释放，满池时创建独立回退缓冲而不复用仍被读取的缓冲。</summary>
    public sealed class ScratchBufferPool<T>
    {
        private readonly int prewarmCount;
        private readonly int initialCapacity;
        private ScratchBuffer<T>[] buffers;
        private int bufferCount;
        private int activeLeaseCount;
        private int fallbackCreatedCount;
        private long nextLeaseToken;
        private long rentCount;
        private long releaseCount;
        private long reuseCount;

        public ScratchBufferPool(int prewarmBufferCount, int initialCapacity = 16)
        {
            if (prewarmBufferCount < 0)
            {
                throw new ArgumentOutOfRangeException(nameof(prewarmBufferCount));
            }
            if (initialCapacity < 0 || initialCapacity > PortableCapacity.MaxArrayLength)
            {
                throw new ArgumentOutOfRangeException(nameof(initialCapacity));
            }
            prewarmCount = prewarmBufferCount;
            this.initialCapacity = initialCapacity;
            buffers = prewarmBufferCount == 0 ? Array.Empty<ScratchBuffer<T>>() : new ScratchBuffer<T>[prewarmBufferCount];
            for (int i = 0; i < prewarmBufferCount; i++)
            {
                buffers[i] = new ScratchBuffer<T>(initialCapacity);
            }
            this.bufferCount = prewarmBufferCount;
        }

        /// <summary>构造时已预热的缓冲数量；初始化分配单列。</summary>
        public int PrewarmCount => prewarmCount;

        /// <summary>当前池内缓冲总数，等于预热数加满池回退新增数；稳定态不随帧增长。</summary>
        public int BufferCount => bufferCount;

        /// <summary>当前处于空闲阶段、可立即借出的缓冲数量。</summary>
        public int FreeBufferCount
        {
            get
            {
                int free = 0;
                for (int i = 0; i < bufferCount; i++)
                {
                    if (buffers[i].State == ScratchBufferState.Free)
                    {
                        free++;
                    }
                }
                return free;
            }
        }

        /// <summary>当前尚未释放的借据数。</summary>
        public int ActiveLeaseCount => activeLeaseCount;

        /// <summary>因所有预热缓冲均在用而新增的独立回退缓冲数；不用于覆盖已发布帧。</summary>
        public int FallbackCreatedCount => fallbackCreatedCount;

        /// <summary>累计借出批次数。</summary>
        public long RentCount => rentCount;

        /// <summary>累计释放批次数。</summary>
        public long ReleaseCount => releaseCount;

        /// <summary>累计借用已有批次历史的缓冲次数。</summary>
        public long ReuseCount => reuseCount;

        /// <summary>池内所有缓冲累计扩容次数。</summary>
        public int TotalExpansionCount
        {
            get
            {
                int total = 0;
                for (int i = 0; i < bufferCount; i++)
                {
                    total += buffers[i].ExpansionCount;
                }
                return total;
            }
        }

        /// <summary>池内所有缓冲累计写入元素数。</summary>
        public long TotalWritten
        {
            get
            {
                long total = 0;
                for (int i = 0; i < bufferCount; i++)
                {
                    total += buffers[i].TotalWritten;
                }
                return total;
            }
        }

        /// <summary>池内所有缓冲累计暴露给读取方的元素数。</summary>
        public long TotalRead
        {
            get
            {
                long total = 0;
                for (int i = 0; i < bufferCount; i++)
                {
                    total += buffers[i].TotalRead;
                }
                return total;
            }
        }

        /// <summary>借出一个空闲缓冲并重置本批 used=0；无空闲缓冲时新建独立回退缓冲，不抢占已发布或未释放的缓冲。</summary>
        public ScratchBufferLease<T> Rent()
        {
            ScratchBuffer<T>? chosen = null;
            for (int i = 0; i < bufferCount; i++)
            {
                if (buffers[i].State == ScratchBufferState.Free)
                {
                    chosen = buffers[i];
                    break;
                }
            }
            if (chosen is null)
            {
                chosen = CreateFallback();
            }
            long token = ++nextLeaseToken;
            if (token <= 0)
            {
                throw new InvalidOperationException("The scratch buffer lease token space is exhausted.");
            }
            bool reused = chosen.BatchCount > 0;
            chosen.BeginLease(token);
            rentCount++;
            activeLeaseCount++;
            if (reused)
            {
                reuseCount++;
            }
            return new ScratchBufferLease<T>(this, chosen, token);
        }

        internal bool IsLeaseActive(ScratchBuffer<T>? buffer, long token)
        {
            if (buffer is null || token <= 0 || buffer.State == ScratchBufferState.Free)
            {
                return false;
            }
            return buffer.ActiveLeaseToken == token;
        }

        internal bool ReleaseLease(ScratchBuffer<T>? buffer, long token)
        {
            if (buffer is null)
            {
                return false;
            }
            if (!buffer.ReleaseLease(token))
            {
                return false;
            }
            activeLeaseCount--;
            releaseCount++;
            return true;
        }

        private ScratchBuffer<T> CreateFallback()
        {
            var buffer = new ScratchBuffer<T>(initialCapacity);
            if (bufferCount == buffers.Length)
            {
                int nextLength = buffers.Length == 0 ? 4 : buffers.Length * 2;
                Array.Resize(ref buffers, nextLength);
            }
            buffers[bufferCount] = buffer;
            bufferCount++;
            fallbackCreatedCount++;
            return buffer;
        }
    }
}
