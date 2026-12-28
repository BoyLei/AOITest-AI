using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using WorldSpatial.V1.MovementInput;
using WorldSpatial.V1.Storage.Handles;

namespace WorldSpatial.T04T06.Independent
{
    /// <summary>只接原I04动作快照真A03独测，不启动世界或宿主事务。</summary>
    internal static partial class Program
    {
        private static int RunI04(string root)
        {
            VerifyHash(Path.Combine(root, World, "tests/Independent/A11Growth/history/T04-atomic-v1.jsonl"),
                OldHistorySha, "N-P00.HISTORY_SHA");
            VerifyHash(Path.Combine(root, World, "tests/Independent/A11Growth/history/T04-atomic-v2.jsonl"),
                NewHistorySha, "N-P00.HISTORY_SHA");
            string handlesHash = HashFile(typeof(EntityHandleStore).Assembly.Location);
            string movementHash = HashFile(typeof(MovementInputStore).Assembly.Location);
            Require(handlesHash == HashFile(Path.Combine(root, World, "Storage/Handles/bin/Release/net10.0/WorldSpatial.Handles.dll"))
                && movementHash == HashFile(Path.Combine(root, World, "MovementInput/bin/Release/net10.0/WorldSpatial.A03.dll")),
                "N-I04.PRODUCT_DLL");
            Write(new { kind = "identity", actualProvider = "N/A", actualProviderIds = Array.Empty<string>(),
                actualHandlesType = typeof(EntityHandleStore).FullName, actualHandlesDllSha = handlesHash,
                actualMovementType = typeof(MovementInputStore).FullName, actualMovementDllSha = movementHash, worldExecuted = false });
            var labels = new HashSet<string>(StringComparer.Ordinal);
            string[] required = {
                "P-I04.CONDITIONAL_INTERNAL_HOOK", "P-I04.SUCCESS.ACTUAL_WRITE_1", "P-I04.SUCCESS.ACTUAL_WRITE_2",
                "P-I04.SUCCESS.INSTALLED_NOT_PUBLIC", "N-I04.PRE_INSTALL_ABORT.EXACT_ROLLBACK",
                "N-I04.INSTALL_FAULT_1.WITNESS_1", "N-I04.INSTALL_FAULT_1.REAL_FAULT", "N-I04.INSTALL_FAULT_1.EXACT_PREFIX",
                "N-I04.INSTALL_FAULT_1.EXACT_OLD", "N-I04.INSTALL_FAULT_2.WITNESS_1", "N-I04.INSTALL_FAULT_2.WITNESS_2",
                "N-I04.INSTALL_FAULT_2.REAL_FAULT", "N-I04.INSTALL_FAULT_2.EXACT_PREFIX", "N-I04.INSTALL_FAULT_2.EXACT_OLD",
                "N-I04.FULL_INSTALL_ROLLBACK.INSTALLED_DELETE", "N-I04.FULL_INSTALL_ROLLBACK.EXACT_OLD",
                "N-I04.NEW_KEY_WRITTEN.REAL_NEW_AND_OLD", "N-I04.NEW_KEY_WRITTEN.NO_GHOST", "P-I04.LEGACY.OLD_TRANSACTION_LOCAL_PUBLISH"
            };
            var witnesses = new HashSet<string>(StringComparer.Ordinal);
            try
            {
                I04Case.Run((label, condition, detail) =>
                {
                    Require(labels.Add(label), "N-I04.DUPLICATE_ASSERTION");
                    assertions++;
                    Write(new { kind = "assertion", label, status = condition ? "PASS" : "FAIL", detail });
                    if (!condition)
                    {
                        throw new I04AssertionFailure(label);
                    }

                    if (required.Contains(label, StringComparer.Ordinal) && detail.Length > 0)
                    {
                        witnesses.Add(label);
                    }
                });
            }
            catch (I04AssertionFailure error)
            {
                Write(new { kind = "summary", status = "FAIL", card = "I04", label = error.Message, assertions,
                    actualProviderIds = Array.Empty<string>(), snapshotWitnesses = witnesses.Count,
                    scope = "I04_MOVEMENT_SNAPSHOT_ONLY", historicalT04 = "UNRESOLVED_FAIL", worldExecuted = false });
                Console.Error.WriteLine("I04 FAIL " + error.Message);
                return 1;
            }

            Require(assertions == 125 && labels.Count == 125 && witnesses.SetEquals(required), "N-I04.ASSERTION_INVENTORY");
            Write(new { kind = "summary", status = "PASS", card = "I04", assertions,
                actualProviderIds = Array.Empty<string>(), snapshotWitnesses = witnesses.Count,
                scope = "I04_MOVEMENT_SNAPSHOT_ONLY", historicalT04 = "UNRESOLVED_FAIL", worldExecuted = false });
            Console.WriteLine("I04 PASS assertions=" + assertions + " actualProvider=N/A historicalT04=FAIL_UNRESOLVED");
            return 0;
        }

        /// <summary>真实I04动作快照独测失败，区别工具门禁拒绝。</summary>
        private sealed class I04AssertionFailure : Exception
        {
            internal I04AssertionFailure(string label) : base(label)
            {
            }
        }
    }
}
