using System;
using System.Collections.Generic;

namespace WorldSpatial.V1.Compatibility
{
    /// <summary>Array growth and list reserve compatible with the original .NET array limit.</summary>
    internal static class PortableCapacity
    {
        // This is the original CLR Array.MaxLength upper bound, not a promised attainable allocation.
        internal const int MaxArrayLength = 0x7FFFFFC7;

        internal static int Target(int current, int required)
        {
            if (required < 0)
            {
                throw new ArgumentOutOfRangeException(nameof(required));
            }
            if (required <= current)
            {
                return current;
            }
            if (required > MaxArrayLength)
            {
                throw new OutOfMemoryException("The required array length exceeds the supported upper bound.");
            }
            long geometric = current == 0 ? 4L : 2L * current;
            return (int)Math.Max(required, Math.Min(MaxArrayLength, geometric));
        }

        internal static int EnsureCapacity<T>(this List<T> list, int capacity)
        {
            if (capacity < 0)
            {
                throw new ArgumentOutOfRangeException(nameof(capacity));
            }
            if (capacity > list.Capacity)
            {
                list.Capacity = Target(list.Capacity, capacity);
            }
            return list.Capacity;
        }
    }
}
