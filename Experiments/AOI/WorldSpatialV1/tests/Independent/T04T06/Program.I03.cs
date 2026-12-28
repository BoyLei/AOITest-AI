using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using WorldSpatial.V1.Storage.Handles;
using WorldSpatial.V1.Storage.Rows;

namespace WorldSpatial.T04T06.Independent
{
    /// <summary>只接I03原有A02密集行真实恢复独测，不启动宿主事务。</summary>
    internal static partial class Program
    {
        private static int RunI03(string root)
        {
            VerifyHash(Path.Combine(root, World, "tests/Independent/A11Growth/history/T04-atomic-v1.jsonl"),
                OldHistorySha, "N-P00.HISTORY_SHA");
            VerifyHash(Path.Combine(root, World, "tests/Independent/A11Growth/history/T04-atomic-v2.jsonl"),
                NewHistorySha, "N-P00.HISTORY_SHA");
            string handlesHash = HashFile(typeof(EntityHandleStore).Assembly.Location);
            string rowsHash = HashFile(typeof(DynamicRowStore).Assembly.Location);
            Require(handlesHash == HashFile(Path.Combine(root, World, "Storage/Handles/bin/Release/net10.0/WorldSpatial.Handles.dll"))
                && rowsHash == HashFile(Path.Combine(root, World, "Storage/Rows/bin/Release/net10.0/WorldSpatial.A02.dll")), "N-I03.PRODUCT_DLL");
            Write(new { kind = "identity", actualProvider = "N/A", actualProviderIds = Array.Empty<string>(),
                actualHandlesType = typeof(EntityHandleStore).FullName, actualHandlesDllSha = handlesHash,
                actualRowsType = typeof(DynamicRowStore).FullName, actualRowsDllSha = rowsHash, worldExecuted = false });
            var labels = new HashSet<string>(StringComparer.Ordinal);
            string[] required = {
                "P-I03.CONDITIONAL_INTERNAL_HOOKS", "P-I03.SUCCESS_REAL_PHASES", "P-I03.ACTUAL_FIRST_SWAP",
                "P-I03.ACTUAL_SECOND_SWAP", "P-I03.SECOND_SWAP_FAULT", "P-I03.DIRECT_ACTUAL_ROW_AND_MAPPING_WRITE",
                "P-I03.DIRECT_REMOVE_PROPAGATES", "P-I03.DIRECT_APPEND_WRITE", "P-I03.DIRECT_APPEND_FAULT",
                "P-I03.NO_COLD_GHOST", "P-I03.APPEND_RETRY"
            };
            var witnesses = new HashSet<string>(StringComparer.Ordinal);
            try
            {
                I03Case.Run((label, condition, detail) =>
                {
                    Require(labels.Add(label), "N-I03.DUPLICATE_ASSERTION");
                    assertions++;
                    Write(new { kind = "assertion", label, status = condition ? "PASS" : "FAIL", detail });
                    if (!condition)
                    {
                        throw new I03AssertionFailure(label);
                    }

                    if (required.Contains(label, StringComparer.Ordinal) && detail.Length > 0)
                    {
                        witnesses.Add(label);
                    }
                });
            }
            catch (I03AssertionFailure error)
            {
                Write(new { kind = "summary", status = "FAIL", card = "I03", label = error.Message, assertions,
                    actualProviderIds = Array.Empty<string>(), rowWitnesses = witnesses.Count,
                    scope = "I03_DENSE_ROWS_ONLY", historicalT04 = "UNRESOLVED_FAIL", worldExecuted = false });
                Console.Error.WriteLine("I03 FAIL " + error.Message);
                return 1;
            }

            Require(assertions == 134 && labels.Count == 134 && witnesses.SetEquals(required), "N-I03.ASSERTION_INVENTORY");
            Write(new { kind = "summary", status = "PASS", card = "I03", assertions,
                actualProviderIds = Array.Empty<string>(), rowWitnesses = witnesses.Count,
                scope = "I03_DENSE_ROWS_ONLY", historicalT04 = "UNRESOLVED_FAIL", worldExecuted = false });
            Console.WriteLine("I03 PASS assertions=" + assertions + " actualProvider=N/A historicalT04=FAIL_UNRESOLVED");
            return 0;
        }

        /// <summary>真实I03断言红，区别于工具门禁拒绝。</summary>
        private sealed class I03AssertionFailure : Exception
        {
            internal I03AssertionFailure(string label) : base(label)
            {
            }
        }
    }
}
