using System;
using WorldSpatial.V1.Deadline;

namespace Independent.A11GrowthD01;

/// <summary>旧枚举成员外调者，仅编译不执行。</summary>
internal static class LegacyEnum
{
    private static void Main()
    {
        Console.WriteLine(DeadlineProviderKind.Reference);
    }
}
