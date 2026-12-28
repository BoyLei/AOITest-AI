using System;

namespace WorldSpatial.V1.ScratchBuffers
{
    /// <summary>单写者可复用的临时连续容器；按逻辑长度暴露有效项，容量不足安全扩容且不静默截断。</summary>
    public sealed class ScratchBuffer<T>
    {
        private T[] storage;
        private int used;
        private int expansionCount;
        private long totalWritten;
        private long totalRead;
        private long batchCount;
        private int peakUsed;
        private long activeLeaseToken;
        private ScratchBufferState state;

        internal ScratchBuffer(int initialCapacity)
        {
            if (initialCapacity < 0 || initialCapacity > PortableCapacity.MaxArrayLength)
            {
                throw new ArgumentOutOfRangeException(nameof(initialCapacity));
            }
            storage = initialCapacity == 0 ? Array.Empty<T>() : new T[initialCapacity];
            state = ScratchBufferState.Free;
        }

        /// <summary>当前存储可容纳的上限；仅供诊断，可见内容长度始终为 Used。</summary>
        public int Capacity => storage.Length;

        /// <summary>本批已写入的逻辑长度；读取方只能访问 [0, Used)。</summary>
        public int Used => used;

        /// <summary>当前批生命周期阶段。</summary>
        public ScratchBufferState State => state;

        /// <summary>累计因容量不足而扩容的次数；初始化分配不计入。</summary>
        public int ExpansionCount => expansionCount;

        /// <summary>累计追加写入的元素数，含已释放的历史批次。</summary>
        public long TotalWritten => totalWritten;

        /// <summary>累计向读取方暴露的元素数；每次取得 Items 或 CopyTo 按当前 Used 计入。</summary>
        public long TotalRead => totalRead;

        /// <summary>已开始的批次数。</summary>
        public long BatchCount => batchCount;

        /// <summary>历史单批最大有效长度。</summary>
        public int PeakUsed => peakUsed;

        internal long ActiveLeaseToken => activeLeaseToken;

        internal void BeginLease(long token)
        {
            if (state != ScratchBufferState.Free)
            {
                throw new InvalidOperationException("The scratch buffer is still in use.");
            }
            if (token <= 0)
            {
                throw new ArgumentOutOfRangeException(nameof(token));
            }
            ClearUsed();
            activeLeaseToken = token;
            state = ScratchBufferState.Writing;
            batchCount++;
        }

        internal void Append(long token, T item)
        {
            RequireWriting(token);
            if (used == PortableCapacity.MaxArrayLength)
            {
                throw new InvalidOperationException("The scratch buffer has reached the maximum array length.");
            }
            EnsureCapacity(used + 1);
            storage[used] = item;
            used++;
            totalWritten++;
            if (used > peakUsed)
            {
                peakUsed = used;
            }
        }

        internal void Append(long token, ReadOnlySpan<T> items)
        {
            RequireWriting(token);
            if (items.IsEmpty)
            {
                return;
            }
            if (items.Length > PortableCapacity.MaxArrayLength - used)
            {
                throw new InvalidOperationException("The scratch buffer has reached the maximum array length.");
            }
            int required = used + items.Length;
            EnsureCapacity(required);
            items.CopyTo(storage.AsSpan(used, items.Length));
            used = required;
            totalWritten += items.Length;
            if (used > peakUsed)
            {
                peakUsed = used;
            }
        }

        internal void Seal(long token)
        {
            RequireWriting(token);
            state = ScratchBufferState.Published;
        }

        internal ReadOnlySpan<T> Expose(long token)
        {
            RequireLeased(token);
            totalRead += used;
            return storage.AsSpan(0, used);
        }

        internal int CopyTo(long token, Span<T> destination)
        {
            RequireLeased(token);
            if (destination.Length < used)
            {
                throw new ArgumentException("Destination capacity is smaller than the used length; no items were copied.", nameof(destination));
            }
            storage.AsSpan(0, used).CopyTo(destination);
            totalRead += used;
            return used;
        }

        internal bool ReleaseLease(long token)
        {
            if (state == ScratchBufferState.Free || activeLeaseToken != token)
            {
                return false;
            }
            ClearUsed();
            activeLeaseToken = 0;
            state = ScratchBufferState.Free;
            return true;
        }

        private void RequireWriting(long token)
        {
            if (state != ScratchBufferState.Writing || activeLeaseToken != token)
            {
                throw new InvalidOperationException("The scratch buffer lease is not active for writing.");
            }
        }

        private void RequireLeased(long token)
        {
            if (state == ScratchBufferState.Free || activeLeaseToken != token)
            {
                throw new InvalidOperationException("The scratch buffer lease is not active.");
            }
        }

        private void ClearUsed()
        {
            if (used == 0)
            {
                return;
            }
            Array.Clear(storage, 0, used);
            used = 0;
        }

        private void EnsureCapacity(int required)
        {
            if (required <= storage.Length)
            {
                return;
            }
            int newCapacity;
            if (storage.Length == 0)
            {
                newCapacity = Math.Min(PortableCapacity.MaxArrayLength, Math.Max(4, required));
            }
            else if (storage.Length > PortableCapacity.MaxArrayLength / 2)
            {
                newCapacity = PortableCapacity.MaxArrayLength;
            }
            else
            {
                newCapacity = Math.Min(PortableCapacity.MaxArrayLength, Math.Max(required, storage.Length * 2));
            }
            if (newCapacity < required)
            {
                throw new InvalidOperationException("The requested scratch capacity exceeds PortableCapacity.MaxArrayLength.");
            }
            T[] next = new T[newCapacity];
            Array.Copy(storage, next, used);
            storage = next;
            expansionCount++;
        }
    }
}
