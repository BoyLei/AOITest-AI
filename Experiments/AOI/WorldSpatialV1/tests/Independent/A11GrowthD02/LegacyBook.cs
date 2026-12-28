using WorldSpatial.V1.Contracts;
using WorldSpatial.V1.Deadline;
using WorldSpatial.V1.Deadline.EntityDue;

namespace Independent.A11GrowthD02;

/// <summary>旧A12外调者，预期真实删除API后只因该成员缺失编译失败。</summary>
internal static class LegacyBook
{
    private static void Main()
    {
        using EntityDueBook book = new(new WorldSession(2, 1), DeadlineProviderKind.FishMMO, 2);
        _ = book.FallbackToReference();
    }
}
