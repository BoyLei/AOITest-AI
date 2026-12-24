using System;
using WorldSpatial.V1.Contracts;
using WorldSpatial.V1.Geometry;
using WorldSpatial.V1.Integration.PublicFacade;
using WorldSpatial.V1.Precision;
using WorldSpatial.V1.StaticIndex;

namespace WorldSpatial.V1.Integration.World;
/// <summary>一次真实静态精判探针的结论、公共粗态及已安装缓存诊断；供 A21 消费者验收读取。</summary>
public readonly record struct StaticObserverPrecisionReadout(bool Evaluated, PrecisionResult Result, Zone CoarseState, long PublishedVersion, int CachedResultCount, long CacheHits, long CacheMisses, long CacheInvalidations, long DynamicBodyBuildCount, long DynamicPrecisionBodyBuildCount);
/// <summary>
/// A21 的静态 typed 精裁剪只读探针；以实际 A24 世界及其 A04 原形、当前观察者局部资格和
/// A16 缓存作为唯一事实来源。不创建另一世界、不替换真实几何、不修改粗区带或运动。
/// </summary>
public static class StaticObserverCampaign
{
    /// <summary>将真实世界盒视域的版本与三维边界交给既有受信 E08 入口，返回实际结论与诊断。</summary>
    public static StaticObserverPrecisionReadout Probe(PublicAoiWorld world, ObserverHandle observer, StaticKey key, long viewVersion, WorldBounds bounds, bool heightUnbounded = false)
    {
        ArgumentNullException.ThrowIfNull(world);
        var view = new BoxPrecisionView(viewVersion, bounds, heightUnbounded);
        bool evaluated = world.TryEvaluateStaticPrecision(observer, key, view, out PrecisionResult result);
        return new StaticObserverPrecisionReadout(evaluated, result, world.GetStaticState(observer, key), world.PublishedVersion, world.StaticCachedResultCount, world.StaticPrecisionHitCount, world.StaticPrecisionMissCount, world.StaticPrecisionInvalidationCount, world.BodyBuildCount, world.PrecisionBodyBuildCount);
    }
}
