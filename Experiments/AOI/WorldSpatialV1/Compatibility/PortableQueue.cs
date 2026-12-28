using System;
using System.Runtime.CompilerServices;

namespace WorldSpatial.V1.Compatibility
{
    /// <summary>FIFO ring with real capacity reservation before committed writes. Grows only
    /// when needed, preserves old order, and clears consumed references.</summary>
    internal sealed class PortableQueue<T>
    {
        private T[] storage = Array.Empty<T>();
        private int head;
        private int count;

        internal int Count => count;

        internal void EnsureCapacity(int required)
        {
            int target = PortableCapacity.Target(storage.Length, required);
            if (target == storage.Length)
            {
                return;
            }
            T[] next = new T[target];
            int first = Math.Min(count, storage.Length - head);
            Array.Copy(storage, head, next, 0, first);
            if (first < count)
            {
                Array.Copy(storage, 0, next, first, count - first);
            }
            storage = next;
            head = 0;
        }

        internal void Enqueue(T item)
        {
            EnsureCapacity(checked(count + 1));
            int suffix = storage.Length - head;
            int tail = count < suffix ? head + count : count - suffix;
            storage[tail] = item;
            count++;
        }

        internal T Peek()
        {
            if (count == 0)
            {
                throw new InvalidOperationException("Queue is empty.");
            }
            return storage[head];
        }

        internal T Dequeue()
        {
            T item = Peek();
            if (RuntimeHelpers.IsReferenceOrContainsReferences<T>())
            {
                storage[head] = default!;
            }
            head++;
            if (head == storage.Length)
            {
                head = 0;
            }
            count--;
            if (count == 0)
            {
                head = 0;
            }
            return item;
        }
    }
}
