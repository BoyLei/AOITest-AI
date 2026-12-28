using AOITest.Research.Deadlines;
using WorldSpatial.V1.Deadline;

namespace Independent.A11GrowthD01;

/// <summary>旧工厂真实外调者，仅编译不执行。</summary>
internal static class LegacyFactory
{
    private static void Main()
    {
        using IAoiDeadlineScheduler scheduler = DeadlineProviders.CreateReference(2);
    }
}
