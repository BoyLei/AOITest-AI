using WorldSpatial.V1.Contracts;
using WorldSpatial.V1.Geometry;
using WorldSpatial.V1.Ports;
using WorldSpatial.V1.Precision;

namespace WorldSpatial.StaticV2.Independent.E01
{
    /// <summary>原动态及历史静态精判 API 的独立外部仅编译消费者，不执行历史路径。</summary>
    internal static class Legacy
    {
        internal static void Compile(LocalPrecisionEvaluator evaluator, ObserverHandle observer,
            EntityHandle entity, IPrecisionView view, PrecisionCoverage coverage, RealPose pose,
            ShapeConfig shape, StaticGeometry geometry)
        {
            PrecisionResult dynamicResult = evaluator.EvaluateDynamic(observer, entity, view, coverage, pose, shape);
            PrecisionResult staticResult = evaluator.EvaluateStatic(observer, entity, view, coverage, geometry);
            _ = (dynamicResult, staticResult);
        }
    }
}
