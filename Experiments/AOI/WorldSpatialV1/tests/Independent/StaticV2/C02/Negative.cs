using System;
using WorldSpatial.V1.Contracts;

namespace WorldSpatial.StaticV2.Independent.C02
{
    /// <summary>每次只启用一个独立非法外部消费者，要求精确编译错误，不运行。</summary>
    internal static class Negative
    {
        internal static void Compile(IAoiStaticQueries queries, ObserverHandle observer, EntityHandle dynamicEntity,
            Span<EntityHandle> dynamicDestination, StaticZoneChange change)
        {
#if BAD_FIND_HANDLE
            queries.TryFindStatic(7L, 8L, out EntityHandle entity);
#elif BAD_STATE_HANDLE
            queries.GetStaticState(observer, dynamicEntity);
#elif BAD_VISIBLE_SPAN
            queries.GetStaticVisible(observer, dynamicDestination);
#elif BAD_PRELOAD_SPAN
            queries.GetStaticPreload(observer, dynamicDestination);
#elif BAD_NO_VERSION
            queries.StaticChanged += MissingVersion;
#elif BAD_CHANGE_KEY
            change.Key = default;
#elif BAD_CHANGE_OLD
            change.Old = Zone.Visible;
#elif BAD_CHANGE_NEW
            change.New = Zone.Preload;
#endif
        }

        private static void MissingVersion(ObserverHandle observer, ReadOnlySpan<StaticZoneChange> changes)
        {
        }
    }
}
