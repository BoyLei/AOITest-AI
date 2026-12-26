using System;
using AOITest.Research.Deadlines;

namespace Independent.A11GrowthD01;

/// <summary>旧已链接自研类型外调者，仅编译不执行。</summary>
internal static class LegacyType
{
    private static void Main()
    {
        Console.WriteLine(typeof(ReferenceDeadlineScheduler));
    }
}
