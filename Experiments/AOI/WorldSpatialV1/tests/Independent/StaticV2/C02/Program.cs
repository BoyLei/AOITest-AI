using System;
using WorldSpatial.V1.Contracts;
using WorldSpatial.V1.StaticIndex;

namespace WorldSpatial.StaticV2.Independent.C02
{
    /// <summary>真实合同-only 编译签名与纯值、委托型别检查，不实现或创建世界。</summary>
    internal static class Program
    {
        private static int assertions;

        private static void CompileStaticSurface(IAoiStaticQueries queries, ObserverHandle observer, StaticKey key,
            Span<StaticKey> destination, StaticZoneBatch callback)
        {
            bool found = queries.TryFindStatic(7L, 8L, out StaticKey actual);
            Zone state = queries.GetStaticState(observer, key);
            ReadCount visible = queries.GetStaticVisible(observer, destination);
            ReadCount preload = queries.GetStaticPreload(observer, destination);
            queries.StaticChanged += callback;
            queries.StaticChanged -= callback;
            _ = (found, actual, state, visible, preload);
        }

        public static int Main()
        {
            var owner = new WorldSession(11, 23);
            var observer = new ObserverHandle(owner, 3, 9);
            var first = new StaticKey(owner, 7, 8, 1);
            var second = new StaticKey(owner, 7, 9, 1);
            var change = new StaticZoneChange(first, Zone.Hidden, Zone.Preload);
            var next = new StaticZoneChange(second, Zone.Preload, Zone.Visible);
            Check(change.Key == first, "P-C02.key");
            Check(change.Old == Zone.Hidden, "P-C02.old");
            Check(change.New == Zone.Preload, "P-C02.new");
            Check(next.Key == second && next.Old == Zone.Preload && next.New == Zone.Visible, "P-C02.second-change");

            int calls = 0;
            StaticZoneBatch callback = (ObserverHandle actual, long version, ReadOnlySpan<StaticZoneChange> changes) =>
            {
                calls++;
                Check(actual == observer, "P-C02.callback-observer");
                Check(version == 91L, "P-C02.callback-version");
                Check(changes.Length == 2, "P-C02.callback-span-count");
                Check(changes[0].Key == first && changes[0].Old == Zone.Hidden && changes[0].New == Zone.Preload,
                    "P-C02.callback-first-change");
                Check(changes[1].Key == second && changes[1].Old == Zone.Preload && changes[1].New == Zone.Visible,
                    "P-C02.callback-second-change");
            };
            StaticZoneChange[] batch = { change, next };
            callback(observer, 91L, batch);
            Check(calls == 1, "P-C02.callback-typed-call");
            Check(!typeof(IAoiStaticQueries).IsAssignableFrom(typeof(IAoiWorld)), "P-C02.independent-from-legacy");
            Check(typeof(IAoiStaticQueries).Assembly == typeof(IAoiWorld).Assembly, "P-C02.real-contract-assembly");
            Console.WriteLine("ST-C02 CONTRACT PASS assertions=" + assertions + "; worldInstances=0; providers=N/A");
            return 0;
        }

        private static void Check(bool condition, string label)
        {
            if (!condition)
            {
                throw new InvalidOperationException(label);
            }

            assertions++;
            Console.WriteLine("ASSERT " + label);
        }
    }
}
