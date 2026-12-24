using System;
using WorldSpatial.V1.Contracts;
using WorldSpatial.V1.Geometry;
using WorldSpatial.V1.StaticIndex;

namespace WorldSpatial.V1.Precision
{
    /// <summary>
    /// 对局部候选静态实体执行独立的真实原形精裁剪。
    /// 静态身份与动态句柄分离，不构建动态 B，不读取动态缓存或改写粗区带。
    /// 调用方负责提供当前已提交的完整身份与对应原形；此处只验证形式身份，不判断索引存活。
    /// </summary>
    public sealed class StaticPrecisionEvaluator
    {
        public StaticPrecisionEvaluator(WorldSession owner)
        {
            if (owner.WorldId <= 0 || owner.SessionId <= 0)
            {
                throw new ArgumentOutOfRangeException(nameof(owner));
            }

            Owner = owner;
        }

        public WorldSession Owner { get; }

        /// <summary>
        /// 使用真实静态原形调用视域精判，不经过动态句柄/缓存/格证明。
        /// 无效身份、错误会话、原形局部 ID 不匹配或负视域版本抛异常。
        /// 调用者负责确认场景生命周期和观察者存活，本入口不推断活性。
        /// </summary>
        public PrecisionResult EvaluateStatic(ObserverHandle observer, StaticKey key,
            IPrecisionView view, StaticGeometry geometry)
        {
            ArgumentNullException.ThrowIfNull(view);
            ArgumentNullException.ThrowIfNull(geometry);
            if (observer.Owner != Owner || observer.Slot < 0 || observer.Generation <= 0)
            {
                throw new ArgumentOutOfRangeException(nameof(observer));
            }

            if (key.Owner != Owner || key.SceneEpoch <= 0 || key.LocalId != geometry.Entity.LocalId)
            {
                throw new ArgumentOutOfRangeException(nameof(key));
            }

            if (view.Version < 0)
            {
                throw new ArgumentOutOfRangeException(nameof(view));
            }

            PrecisionVerdict verdict = view.Intersects(geometry) ? PrecisionVerdict.Visible : PrecisionVerdict.Outside;
            return new PrecisionResult(verdict, PrecisionDecision.ExactGeometry, false, false);
        }
    }
}
