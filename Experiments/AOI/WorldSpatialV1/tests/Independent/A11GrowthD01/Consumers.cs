using WorldSpatial.V1.Contracts;
using WorldSpatial.V1.Deadline;
using WorldSpatial.V1.Deadline.EntityDue;
using WorldSpatial.V1.Integration.Deadline;
using WorldSpatial.V1.Integration.PublicFacade;

namespace Independent.A11GrowthD01;

/// <summary>验证真实A12/A23/A24公共装配均不默默映射历史或未知枚举。</summary>
internal static class Consumers
{
    private static int Main()
    {
        WorldSession owner = new(24081, 1);
        foreach (int raw in new[] { 0, -1, 2, int.MaxValue })
        {
            DeadlineProviderKind provider = (DeadlineProviderKind)raw;
            Check.RejectProvider("N-D01.A12.create." + raw, () =>
            {
                using EntityDueBook unexpected = new(owner, provider, 8);
            });
            Check.RejectProvider("N-D01.A23.create." + raw, () =>
            {
                using DeadlineAoiHost unexpected = new(owner, provider);
            });
            Check.RejectProvider("N-D01.A24.create." + raw, () =>
            {
                using PublicAoiWorld unexpected = new(owner, provider);
            });
        }
        using EntityDueBook book = new(owner, DeadlineProviderKind.FishMMO, 8);
        using DeadlineAoiHost host = new(owner, DeadlineProviderKind.FishMMO);
        using PublicAoiWorld world = new(owner, DeadlineProviderKind.FishMMO);
        Check.That("P-D01.A12.actualFish", book.ProviderKind == DeadlineProviderKind.FishMMO &&
            book.ProviderId == DeadlineProviders.FishMMOProviderId);
        Check.That("P-D01.A23.actualFish", host.ProviderKind == DeadlineProviderKind.FishMMO &&
            host.ProviderId == DeadlineProviders.FishMMOProviderId);
        Check.That("P-D01.A24.actualFish", world.ProviderKind == DeadlineProviderKind.FishMMO &&
            world.ProviderId == DeadlineProviders.FishMMOProviderId);
        return Check.Finish("Consumers");
    }
}
