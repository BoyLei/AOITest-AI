using WorldSpatial.V1.Contracts;
using WorldSpatial.V1.Geometry;
using WorldSpatial.V1.Precision;

namespace WorldSpatial.StaticV2.Independent.E01
{
    /// <summary>非法动态身份进入新静态精判入口，必须在实际消费者编译拒绝。</summary>
    internal static class NegativeDynamic
    {
        internal static void Compile(StaticPrecisionEvaluator evaluator, ObserverHandle observer,
            EntityHandle entity, IPrecisionView view, StaticGeometry geometry)
        {
            _ = evaluator.EvaluateStatic(observer, entity, view, geometry);
        }
    }
}
