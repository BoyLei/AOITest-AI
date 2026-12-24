using System;
using System.Collections.Generic;
using System.IO;
using WorldSpatial.V1.Storage.Handles;

namespace WorldSpatial.T04T06.Independent
{
    /// <summary>只连接I02真实A01安装和写后恢复独测，不调用宿主事务。</summary>
    internal static partial class Program
    {
        private static int RunI02(string root)
        {
            VerifyHash(Path.Combine(root, World, "tests/Independent/A11Growth/history/T04-atomic-v1.jsonl"),
                OldHistorySha, "N-P00.HISTORY_SHA");
            VerifyHash(Path.Combine(root, World, "tests/Independent/A11Growth/history/T04-atomic-v2.jsonl"),
                NewHistorySha, "N-P00.HISTORY_SHA");
            string actualDll = typeof(EntityHandleStore).Assembly.Location;
            string builtDll = Path.Combine(root, World, "Storage/Handles/bin/Release/net10.0/WorldSpatial.Handles.dll");
            string actualHash = HashFile(actualDll);
            Require(actualHash == HashFile(builtDll), "N-I02.HANDLES_DLL");
            Write(new { kind = "identity", actualProvider = "N/A", actualProviderIds = Array.Empty<string>(),
                actualHandlesType = typeof(EntityHandleStore).FullName, actualHandlesDllSha = actualHash, worldExecuted = false });
            var labels = new HashSet<string>(StringComparer.Ordinal);
            var faults = new HashSet<string>(StringComparer.Ordinal);
            try
            {
                I02Case.Run((label, condition, detail) =>
                {
                    Require(labels.Add(label), "N-I02.DUPLICATE_ASSERTION");
                    assertions++;
                    Write(new { kind = "assertion", label, status = condition ? "PASS" : "FAIL", detail });
                    if (!condition)
                    {
                        throw new I02AssertionFailure(label);
                    }
                    if (label.EndsWith("_ACTUAL_FAULT_HIT", StringComparison.Ordinal) && detail.Length > 0)
                    {
                        faults.Add(label);
                    }
                });
            }
            catch (I02AssertionFailure error)
            {
                Write(new { kind = "summary", status = "FAIL", card = "I02", label = error.Message, assertions,
                    actualProviderIds = Array.Empty<string>(), faultWitnesses = faults.Count,
                    scope = "I02_HANDLE_INSTALL_ONLY", historicalT04 = "UNRESOLVED_FAIL", worldExecuted = false });
                Console.Error.WriteLine("I02 FAIL " + error.Message);
                return 1;
            }

            Require(assertions == 82 && labels.Count == 82
                && labels.Contains("P-I02.REAL_TEST_COMPILE_HOOK")
                && faults.SetEquals(new[] { "P-I02.MAP_REMOVE_ACTUAL_FAULT_HIT", "P-I02.MAP_ADD_ACTUAL_FAULT_HIT",
                    "P-I02.SLOT_INSTALL_ACTUAL_FAULT_HIT", "P-I02.CONFLICT_ACTUAL_FAULT_HIT" }), "N-I02.ASSERTION_INVENTORY");
            Write(new { kind = "summary", status = "PASS", card = "I02", assertions,
                actualProviderIds = Array.Empty<string>(), faultWitnesses = faults.Count,
                scope = "I02_HANDLE_INSTALL_ONLY", historicalT04 = "UNRESOLVED_FAIL", worldExecuted = false });
            Console.WriteLine("I02 PASS assertions=" + assertions + " actualProvider=N/A historicalT04=FAIL_UNRESOLVED");
            return 0;
        }

        /// <summary>实际I02断言红；独立于工具门禁拒绝。</summary>
        private sealed class I02AssertionFailure : Exception
        {
            internal I02AssertionFailure(string label) : base(label)
            {
            }
        }
    }
}
