#if C2_ATOMIC_TEST
using System;
using System.Collections.Generic;

namespace WorldSpatial.V1.Contracts
{
    /// <summary>Test-only structural counts at actual loop/copy/first-write sites. Not a timer or production metric.</summary>
    public static class X07StructureDiagnostics
    {
        private static readonly Dictionary<string, long> Counts = new(StringComparer.Ordinal);
        private static bool active;

        public static void Begin()
        {
            Counts.Clear();
            active = true;
        }

        public static void Count(string site, long items)
        {
            if (active)
            {
                Counts.TryGetValue(site, out long old);
                Counts[site] = checked(old + items);
            }
        }

        public static Dictionary<string, long> End()
        {
            active = false;
            return new Dictionary<string, long>(Counts, StringComparer.Ordinal);
        }
    }
}
#endif
