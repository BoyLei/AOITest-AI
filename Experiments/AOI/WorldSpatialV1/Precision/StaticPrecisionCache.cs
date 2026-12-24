using System.Collections.Generic;
using WorldSpatial.V1.Contracts;
using WorldSpatial.V1.StaticIndex;

namespace WorldSpatial.V1.Precision
{
    /// <summary>按完整观察者和静态身份隔离，每对仅保留最近一次成功的静态精判。</summary>
    internal sealed class StaticPrecisionCache
    {
        /// <summary>快照身份同时绑定不可变的原形、全部实际占格、格宽、证明修订和完整性。</summary>
        private readonly record struct Entry(StaticPrecisionGeometry Input, long ViewVersion, PrecisionResult Result);

        private readonly Dictionary<(ObserverHandle Observer, StaticKey Key), Entry> entries = new();

        internal bool TryGet(ObserverHandle observer, StaticPrecisionGeometry input, long viewVersion,
            out PrecisionResult result)
        {
            if (entries.TryGetValue((observer, input.Key), out Entry entry) &&
                entry.ViewVersion == viewVersion && ReferenceEquals(entry.Input, input))
            {
                result = new PrecisionResult(entry.Result.Verdict, entry.Result.Decision, true, false);
                return true;
            }

            result = default;
            return false;
        }

        internal void Store(ObserverHandle observer, StaticPrecisionGeometry input, long viewVersion,
            PrecisionResult result)
        {
            entries[(observer, input.Key)] = new Entry(input, viewVersion, result);
        }
    }
}
