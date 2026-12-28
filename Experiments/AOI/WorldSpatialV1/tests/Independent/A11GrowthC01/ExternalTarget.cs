using System;
using WorldSpatial.V1.Deadline;

namespace Independent.A11GrowthC01;

/// <summary>非批准外部程序集不能调用实际纯目标内部函数。</summary>
internal static class ExternalTarget
{
    private static void Main()
    {
        Console.WriteLine(DeadlineProviders.GetCapacityTarget(1, 1));
    }
}
