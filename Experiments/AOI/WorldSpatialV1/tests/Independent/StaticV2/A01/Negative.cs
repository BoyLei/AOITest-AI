using WorldSpatial.V1.Contracts;
using WorldSpatial.V1.Presentation;
using WorldSpatial.V1.StaticIndex;

namespace WorldSpatial.StaticV2.Independent.A01
{
    /// <summary>公开编译边界的真实消费负控。</summary>
    internal static class Negative
    {
        internal static void Probe(StaticZonePresentationBoundary boundary, ObserverHandle observer, StaticKey key,
            EntityHandle handle, StaticZoneTransition value)
        {
#if BAD_KEY
            _ = new StaticZoneTransition(observer, handle, Zone.Hidden, Zone.Visible, 12); // N-A01.DYNAMIC_KEY
#elif BAD_BATCH
            boundary.OnZoneBatch(observer, 12, new[] { new ZoneChange(handle, Zone.Hidden, Zone.Visible) }); // N-A01.DYNAMIC_BATCH
#elif BAD_MISSING
            _ = new StaticZoneTransition(observer, key, Zone.Hidden, Zone.Visible); // N-A01.MISSING_VERSION
#elif BAD_ASSIGN
            value.Key = key; // N-A01.READONLY
#else
            _ = new StaticZoneTransition(observer, key, Zone.Hidden, Zone.Visible, 12);
#endif
        }
    }
}
