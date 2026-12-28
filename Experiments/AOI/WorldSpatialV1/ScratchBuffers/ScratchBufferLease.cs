using System;

namespace WorldSpatial.V1.ScratchBuffers
{
    /// <summary>单批临时缓冲区的值类型借据；持有期间独占缓冲，释放后原副本拒绝写入且不影响后续新借据。</summary>
    public readonly struct ScratchBufferLease<T>
    {
        private readonly ScratchBufferPool<T>? pool;
        private readonly ScratchBuffer<T>? buffer;
        private readonly long token;

        internal ScratchBufferLease(ScratchBufferPool<T> owner, ScratchBuffer<T> target, long leaseToken)
        {
            pool = owner;
            buffer = target;
            token = leaseToken;
        }

        /// <summary>借据是否仍对应当前未释放的缓冲；默认值或已释放借据为 false。</summary>
        public bool IsActive => pool is not null && buffer is not null && pool.IsLeaseActive(buffer, token);

        /// <summary>当前独占的只读诊断容器；持有期间读写统计可见，写入只能经本借据进行。</summary>
        public ScratchBuffer<T> Buffer => RequireActive();

        /// <summary>本批逻辑有效长度；不含容量空尾。</summary>
        public int Used => RequireActive().Used;

        /// <summary>底层存储当前容量；仅作扩容诊断，可读长度始终为 Used。</summary>
        public int Capacity => RequireActive().Capacity;

        /// <summary>本容器累计扩容次数。</summary>
        public int ExpansionCount => RequireActive().ExpansionCount;

        /// <summary>本批只读视图，严格截到 [0, Used)；仅在本借据释放前有效，不是异步保留契约。</summary>
        public ReadOnlySpan<T> Items
        {
            get
            {
                ScratchBuffer<T> current = RequireActive();
                return current.Expose(token);
            }
        }

        /// <summary>追加单个元素；仅 Writing 阶段可调用，容量不足安全扩容，不产生托管分配于容量足够路径。</summary>
        public void Append(T item)
        {
            ScratchBuffer<T> current = RequireActive();
            current.Append(token, item);
        }

        /// <summary>追加一段元素；仅 Writing 阶段可调用，容量不足安全扩容并保持顺序，不截断尾部。</summary>
        public void Append(ReadOnlySpan<T> items)
        {
            ScratchBuffer<T> current = RequireActive();
            current.Append(token, items);
        }

        /// <summary>结束本批写入并冻结为只读；之后再次追加会被拒绝，直到释放。</summary>
        public void Seal()
        {
            ScratchBuffer<T> current = RequireActive();
            current.Seal(token);
        }

        /// <summary>复制本批 [0, Used) 到调用方目标；目标容量不足时抛异常且不截断，成功返回实际复制数。</summary>
        public int CopyTo(Span<T> destination)
        {
            ScratchBuffer<T> current = RequireActive();
            return current.CopyTo(token, destination);
        }

        /// <summary>结束借用并清空本批有效项，使缓冲可被后续批次复用；过期或默认借据返回 false。</summary>
        public bool Release()
        {
            if (pool is null || buffer is null)
            {
                return false;
            }
            return pool.ReleaseLease(buffer, token);
        }

        private ScratchBuffer<T> RequireActive()
        {
            if (pool is null || buffer is null || !pool.IsLeaseActive(buffer, token))
            {
                throw new InvalidOperationException("The scratch buffer lease is not active.");
            }
            return buffer;
        }
    }
}
