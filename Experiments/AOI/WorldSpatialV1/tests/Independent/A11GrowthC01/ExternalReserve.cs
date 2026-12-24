using System;
using AOITest.Research.Deadlines;
using WorldSpatial.V1.Deadline;

namespace Independent.A11GrowthC01;

/// <summary>非批准外部程序集不能调用实际内部可选预留函数。</summary>
internal static class ExternalReserve
{
    private static void Main()
    {
        using IAoiDeadlineScheduler scheduler = DeadlineProviders.CreateFishMMO(2);
        Console.WriteLine(DeadlineProviders.TryReserveCapacity(scheduler, 2));
    }
}
