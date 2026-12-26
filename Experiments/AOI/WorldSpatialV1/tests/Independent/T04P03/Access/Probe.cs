using WorldSpatial.V1.Contracts;
using WorldSpatial.V1.ObserverSubscriptions;

namespace WorldSpatial.T04.P03.Access;

/// <summary>对实际A13程序集相同调用，仅改变可信程序集名称或既有公共重载选择。</summary>
public static class Probe
{
#if INTERNAL_CALLS
    public static (SubscriptionUpdateResult, WriteStatus) Call(ObserverSubscriptionRegistry registry,
        ObserverHandle alive, ObserverHandle reserved, SubscriptionCellSet cells)
    {
        SubscriptionUpdateResult first = registry.UpdateObserver(alive, cells);
        WriteStatus second = registry.CommitReservedObserver(reserved, cells);
        return (first, second);
    }
#else
    public static (SubscriptionUpdateResult, WriteStatus) Call(ObserverSubscriptionRegistry registry,
        ObserverHandle alive, ObserverHandle reserved, ViewSpec view)
    {
        SubscriptionUpdateResult first = registry.UpdateObserver(alive, view);
        WriteStatus second = registry.CommitReservedObserver(reserved, view);
        return (first, second);
    }
#endif
}
