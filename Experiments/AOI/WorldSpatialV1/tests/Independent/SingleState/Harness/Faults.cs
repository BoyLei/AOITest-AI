using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text.Json;
using WorldSpatial.V1.Contracts;
using WorldSpatial.V1.Deadline;
using WorldSpatial.V1.Integration.Deadline;
using WorldSpatial.V1.Integration.PublicFacade;
using WorldSpatial.V1.Membership.LayerRouter;
using WorldSpatial.V1.MovementInput;
using WorldSpatial.V1.Ports;
using WorldSpatial.V1.Publication;
using WorldSpatial.V1.StaticIndex;

namespace Independent.SingleState
{
    /// <summary>逐个独立世界核对公开受理、生命周期、真实通知与故障停用，保留首差和实际观测。</summary>
    internal static partial class Checks
    {
        private static void RunFaults()
        {
#if CANDIDATE
            if (single || arm == "inputs")
            {
                Scenario("D06-disposed", "normal disposal before API walk", "exact ObjectDisposedException", () =>
                {
                    PublicAoiWorld w = Ready(out _);
                    var cached = w.Diagnostics;
                    w.Dispose();
                    WalkClosedWorld(w, cached, typeof(ObjectDisposedException));
                });
            }
#endif
#if SINGLE_PROBE
            RunProbes();
#endif
        }

        private static void ResetInjections()
        {
#if SINGLE_PROBE
            FaultProbe.OnHit = null;
            FaultProbe.Mutation = null;
#endif
        }

#if CANDIDATE
        /// <summary>逐成员执行公开类型、两份公开接口和先前取得的诊断接口。跨度参数逐个静态调用。</summary>
        private static void WalkClosedWorld(PublicAoiWorld world, PublicFacadeDiagnostics cached, Type expected)
        {
            IAoiWorld ordinary = world;
            IAoiStaticQueries statics = world;
            var special = new Dictionary<(Type, string), Action>
            {
                [(typeof(PublicAoiWorld), "AdvancePositions")] = () => world.AdvancePositions(-1, [], []),
                [(typeof(PublicAoiWorld), "QueryStaticCells")] = () => world.QueryStaticCells([], new()),
                [(typeof(PublicAoiWorld), "StageLayerCoverage")] = () => world.StageLayerCoverage(default, []),
                [(typeof(PublicAoiWorld), "UpdateLayerCoverage")] = () => world.UpdateLayerCoverage(default, []),
                [(typeof(PublicAoiWorld), "ReadPublishedCell")] = () => world.ReadPublishedCell(default, []),
                [(typeof(PublicAoiWorld), "GetVisible")] = () => world.GetVisible(default, []),
                [(typeof(PublicAoiWorld), "GetPreload")] = () => world.GetPreload(default, []),
                [(typeof(PublicAoiWorld), "GetStaticVisible")] = () => world.GetStaticVisible(default, []),
                [(typeof(PublicAoiWorld), "GetStaticPreload")] = () => world.GetStaticPreload(default, []),
                [(typeof(IAoiWorld), "GetVisible")] = () => ordinary.GetVisible(default, []),
                [(typeof(IAoiWorld), "GetPreload")] = () => ordinary.GetPreload(default, []),
                [(typeof(IAoiStaticQueries), "GetStaticVisible")] = () => statics.GetStaticVisible(default, []),
                [(typeof(IAoiStaticQueries), "GetStaticPreload")] = () => statics.GetStaticPreload(default, [])
            };
            const BindingFlags flags = BindingFlags.Instance | BindingFlags.Public | BindingFlags.DeclaredOnly;
            int called = 0;
            var mismatch = new List<string>();
            foreach (Type surface in new[] { typeof(PublicAoiWorld), typeof(IAoiWorld), typeof(IAoiStaticQueries), cached.GetType() })
            {
                object target = surface == cached.GetType() ? cached : world;
                foreach (MethodInfo method in surface.GetMethods(flags).OrderBy(m => m.MetadataToken))
                {
                    if (method.Name == nameof(IDisposable.Dispose))
                    {
                        continue;
                    }
                    Action call;
                    if (!special.Remove((surface, method.Name), out call))
                    {
                        object[] args = method.GetParameters().Select(x => DefaultArgument(x.ParameterType)).ToArray();
                        call = () => method.Invoke(target, args);
                    }
                    Exception error = Failure(call);
                    bool ok = error?.GetType() == expected;
                    string api = surface.Name + "." + method;
                    Facts.Add(new { api, ok, exception = error?.GetType().FullName, ordinal = ++called });
                    if (!ok)
                    {
                        mismatch.Add(api);
                    }
                }
            }
            Verify(called == 119 && special.Count == 0, "all published methods, signatures and event accessors visited");
            Verify(mismatch.Count == 0, string.Join(", ", mismatch));
            world.Dispose();
            world.Dispose();
        }
#endif
    }
}
