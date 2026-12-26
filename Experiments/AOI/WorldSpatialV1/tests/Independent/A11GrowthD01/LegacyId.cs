using System;
using WorldSpatial.V1.Deadline;

namespace Independent.A11GrowthD01;

/// <summary>旧provider标识外调者，仅编译不执行。</summary>
internal static class LegacyId
{
    private static void Main()
    {
        Console.WriteLine(DeadlineProviders.ReferenceProviderId);
    }
}
