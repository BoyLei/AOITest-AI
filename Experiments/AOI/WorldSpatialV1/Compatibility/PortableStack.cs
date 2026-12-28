using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;

namespace WorldSpatial.V1.Compatibility
{
    /// <summary>Reusable LIFO pool; capacity is reserved before altering a committed transaction.</summary>
    internal sealed class PortableStack<T>
    {
        private readonly List<T> storage = new();
        internal int Count => storage.Count;

        internal void EnsureCapacity(int required) => storage.EnsureCapacity(required);

        internal void Push(T item) => storage.Add(item);

        internal bool TryPop([MaybeNullWhen(false)] out T item)
        {
            int index = storage.Count - 1;
            if (index < 0)
            {
                item = default!;
                return false;
            }
            item = storage[index];
            storage.RemoveAt(index);
            return true;
        }
    }
}
