using System;
using WorldSpatial.V1.Deadline;

namespace Independent.A11GrowthC01;

/// <summary>非批准外部程序集不能引用真实内部可选容量能力。</summary>
internal static class ExternalCapability
{
    private static void Main()
    {
        Console.WriteLine(typeof(IDeadlineCapacityReservation));
    }
}
