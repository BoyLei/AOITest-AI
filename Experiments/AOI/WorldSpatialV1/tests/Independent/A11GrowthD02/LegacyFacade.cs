using WorldSpatial.V1.Contracts;
using WorldSpatial.V1.Deadline;
using WorldSpatial.V1.Integration.PublicFacade;

namespace Independent.A11GrowthD02;

/// <summary>旧A24外调者，预期真实删除API后只因该成员缺失编译失败。</summary>
internal static class LegacyFacade
{
    private static void Main()
    {
        using PublicAoiWorld world = new(new WorldSession(2, 1), DeadlineProviderKind.FishMMO);
        _ = world.FallbackToReference();
    }
}
