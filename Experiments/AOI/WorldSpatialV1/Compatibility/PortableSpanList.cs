using System;
using System.Collections;
using System.Collections.Generic;
using System.Runtime.CompilerServices;

namespace WorldSpatial.V1.Compatibility
{
    /// <summary>Single-owner growable contiguous storage. A borrowed span covers live elements only
    /// and is valid until its owner changes count or storage. No per-borrow copies or allocations.</summary>
    internal sealed class PortableSpanList<T> : IList<T>
    {
        private T[] storage = Array.Empty<T>();
        private int count;

        public int Count => count;
        public bool IsReadOnly => false;

        public T this[int index]
        {
            get
            {
                CheckIndex(index);
                return storage[index];
            }
            set
            {
                CheckIndex(index);
                storage[index] = value;
            }
        }

        internal Span<T> AsSpan() => storage.AsSpan(0, count);

        internal void EnsureCapacity(int required)
        {
            int target = PortableCapacity.Target(storage.Length, required);
            if (target != storage.Length)
            {
                Array.Resize(ref storage, target);
            }
        }

        public void Add(T item)
        {
            EnsureCapacity(checked(count + 1));
            storage[count++] = item;
        }

        public void Clear()
        {
            if (RuntimeHelpers.IsReferenceOrContainsReferences<T>())
            {
                Array.Clear(storage, 0, count);
            }
            count = 0;
        }

        public int IndexOf(T item) => Array.IndexOf(storage, item, 0, count);
        public bool Contains(T item) => IndexOf(item) >= 0;
        public void CopyTo(T[] array, int arrayIndex) => Array.Copy(storage, 0, array, arrayIndex, count);

        public void Insert(int index, T item)
        {
            if ((uint)index > (uint)count)
            {
                throw new ArgumentOutOfRangeException(nameof(index));
            }
            EnsureCapacity(checked(count + 1));
            Array.Copy(storage, index, storage, index + 1, count - index);
            storage[index] = item;
            count++;
        }

        public bool Remove(T item)
        {
            int index = IndexOf(item);
            if (index < 0)
            {
                return false;
            }
            RemoveAt(index);
            return true;
        }

        public void RemoveAt(int index)
        {
            CheckIndex(index);
            count--;
            Array.Copy(storage, index + 1, storage, index, count - index);
            if (RuntimeHelpers.IsReferenceOrContainsReferences<T>())
            {
                storage[count] = default!;
            }
        }

        // Only used when an IList consumer explicitly enumerates; the AOI hot paths
        // borrow spans or index valid elements.
        public IEnumerator<T> GetEnumerator()
        {
            for (int i = 0; i < count; i++)
            {
                yield return storage[i];
            }
        }
        IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();

        private void CheckIndex(int index)
        {
            if ((uint)index >= (uint)count)
            {
                throw new ArgumentOutOfRangeException(nameof(index));
            }
        }
    }
}
