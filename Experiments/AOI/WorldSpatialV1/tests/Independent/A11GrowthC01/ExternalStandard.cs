using System;
using AOITest.Research.Deadlines;
using WorldSpatial.V1.Deadline;

namespace Independent.A11GrowthC01;

/// <summary>无友元普通外部消费的标准M1正编译。</summary>
internal static class ExternalStandard
{
    private static void Main()
    {
        using IAoiDeadlineScheduler scheduler = DeadlineProviders.CreateFishMMO(2);
        DeadlineOwner owner = new(0, 1);
        if (!scheduler.TrySchedule(owner, 20, out DeadlineTicket ticket) || !scheduler.TryCancel(ticket))
        {
            throw new InvalidOperationException("Standard contract");
        }
    }
}
