using System;
using WorldSpatial.V1.Contracts;
using WorldSpatial.V1.Geometry;
using WorldSpatial.V1.Ports;
using WorldSpatial.V1.StaticIndex;

[assembly: System.Runtime.CompilerServices.InternalsVisibleTo("WorldSpatial.A24")]

#if AOI_STATIC_TEST
[assembly: System.Runtime.CompilerServices.InternalsVisibleTo("WorldSpatial.T04.Static.Author")]
#endif

namespace WorldSpatial.V1.Precision
{
    /// <summary>
    /// 对局部候选静态实体执行独立的真实原形精裁剪。
    /// 静态身份与动态句柄分离，不构建动态 B，不读取动态缓存或改写粗区带。
    /// 调用方负责确认观察者存活和局部候选资格。带几何源的入口还会核实静态键是否仍在 A04。
    /// </summary>
    public sealed class StaticPrecisionEvaluator
    {
        private readonly StaticPrecisionCache cache = new();
        private bool readingPrecision;

        public StaticPrecisionEvaluator(WorldSession owner)
        {
            if (owner.WorldId <= 0 || owner.SessionId <= 0)
            {
                throw new ArgumentOutOfRangeException(nameof(owner));
            }

            Owner = owner;
        }

        public WorldSession Owner { get; }

        internal StaticPrecisionDiagnostics Diagnostics => cache.Diagnostics;

        /// <summary>
        /// 在 A04 本批成员实际写入后，传入 PreparedMembershipChanges 和本批退役的完整旧观察者句柄。
        /// 仅观察者变化时传空成员差。与 A04 一起确认或回滚，安装期间禁止调用外部视域。
        /// </summary>
        internal void InvalidateRemoved(ReadOnlySpan<StaticMembershipDelta> changes,
            ReadOnlySpan<ObserverHandle> retiredObservers)
        {
            if (readingPrecision)
            {
                throw new InvalidOperationException("Cannot install static cache changes during a precision read.");
            }
            cache.Invalidate(changes, retiredObservers);
        }



        /// <summary>
        /// 对当前静态候选先核对 A04 身份和原形，再按视域修订复用结论或执行格证明及精判。
        /// 无效身份、不可用原形或无效视域版本返回 false 和默认结果，调用者须保留原粗态。
        /// </summary>
        public bool TryEvaluateStatic(ObserverHandle observer, StaticKey key, IPrecisionView view,
            StaticGeometrySource source, out PrecisionResult result)
        {
            return TryEvaluateStatic(observer, key, view, source, false, out result);
        }

        /// <summary>准备阶段的临时读取可复用原缓存，但不发布原形、结果或统计。递归和安装阶段直接拒绝。</summary>
        internal bool TryEvaluateStatic(ObserverHandle observer, StaticKey key, IPrecisionView view,
            StaticGeometrySource source, bool temporary, out PrecisionResult result)
        {
            if (view is null) throw new ArgumentNullException(nameof(view));
            if (source is null) throw new ArgumentNullException(nameof(source));
            result = default;
            if (readingPrecision || observer.Owner != Owner || observer.Slot < 0 ||
                observer.Generation <= 0 || key.Owner != Owner)
            {
                return false;
            }

            readingPrecision = true;
            try
            {
                if (!source.TryPrepare(key, out StaticPrecisionGeometry? input, out StaticObjectView? pending))
                {
                    return false;
                }
                long viewVersion = view.Version;
                if (viewVersion < 0)
                {
                    return false;
                }
                if (!cache.TryGet(observer, input, viewVersion, out result))
                {
                    result = Classify(view, input) switch
                    {
                        RegionCellRelation.Inside => new PrecisionResult(PrecisionVerdict.Visible,
                            PrecisionDecision.FullInsideProof, false, false),
                        RegionCellRelation.Outside => new PrecisionResult(PrecisionVerdict.Outside,
                            PrecisionDecision.FullOutsideProof, false, false),
                        _ => EvaluateExact(view, input.Geometry)
                    };
                }
                if (!temporary)
                {
                    source.Retain(pending, input);
                    cache.Record(observer, input, viewVersion, result);
                }
                return true;
            }
            finally
            {
                readingPrecision = false;
            }
        }

        // 单格分类的 Inside/Outside 必须对整个 Y 轴成立。混合、边界和未知结果一律回退原形。
        private static RegionCellRelation Classify(IPrecisionView view, StaticPrecisionGeometry input)
        {
            if (!input.IsComplete)
            {
                return RegionCellRelation.Boundary;
            }

            RegionCellRelation? common = null;
            foreach (BakedCell cell in input.Geometry.OccupiedCells)
            {
                CellKey key = new(IndexLayer.Static, cell.X, cell.Z);
                RegionCellRelation relation = view.ClassifyCell(key, input.CellWidth);
                if (relation is not (RegionCellRelation.Inside or RegionCellRelation.Outside) ||
                    (common.HasValue && common.Value != relation))
                {
                    return RegionCellRelation.Boundary;
                }
                common = relation;
            }
            return common ?? RegionCellRelation.Boundary;
        }

        /// <summary>
        /// 使用真实静态原形调用视域精判，不经过动态句柄/缓存/格证明。
        /// 无效身份、错误会话、原形局部 ID 不匹配或负视域版本抛异常。
        /// 调用者负责确认场景生命周期和观察者存活，本入口不推断活性。
        /// </summary>
        public PrecisionResult EvaluateStatic(ObserverHandle observer, StaticKey key,
            IPrecisionView view, StaticGeometry geometry)
        {
            if (view is null) throw new ArgumentNullException(nameof(view));
            if (geometry is null) throw new ArgumentNullException(nameof(geometry));
            if (observer.Owner != Owner || observer.Slot < 0 || observer.Generation <= 0)
            {
                throw new ArgumentOutOfRangeException(nameof(observer));
            }

            if (key.Owner != Owner || key.SceneEpoch <= 0 || key.LocalId != geometry.Entity.LocalId)
            {
                throw new ArgumentOutOfRangeException(nameof(key));
            }

            if (readingPrecision)
            {
                throw new InvalidOperationException("A static precision read or commit is already active.");
            }

            readingPrecision = true;
            try
            {
                if (view.Version < 0)
                {
                    throw new ArgumentOutOfRangeException(nameof(view));
                }
                return EvaluateExact(view, geometry);
            }
            finally
            {
                readingPrecision = false;
            }
        }

        private static PrecisionResult EvaluateExact(IPrecisionView view, StaticGeometry geometry)
        {
            PrecisionVerdict verdict = view.Intersects(geometry) ? PrecisionVerdict.Visible : PrecisionVerdict.Outside;
            return new PrecisionResult(verdict, PrecisionDecision.ExactGeometry, false, false);
        }
    }
}
