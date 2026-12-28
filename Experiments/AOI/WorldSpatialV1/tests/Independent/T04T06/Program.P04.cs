using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text.Json;

namespace WorldSpatial.T04T06.Independent
{
    /// <summary>只接原P04独测真实世界子进程，不重写普通重入业务断言。</summary>
    internal static partial class Program
    {
        private static int RunP04(string root)
        {
            VerifyHash(Path.Combine(root, World, "tests/Independent/A11Growth/history/T04-atomic-v1.jsonl"),
                OldHistorySha, "N-P00.HISTORY_SHA");
            VerifyHash(Path.Combine(root, World, "tests/Independent/A11Growth/history/T04-atomic-v2.jsonl"),
                NewHistorySha, "N-P00.HISTORY_SHA");
            string binaryRoot = Path.Combine(root, World, "tests/Independent/T04P04/bin/Release/net10.0");
            string executable = Path.Combine(binaryRoot, "WorldSpatial.T04.P04.Independent.dll");
            Require(File.Exists(executable), "N-P04.CHILD_NOT_BUILT");
            string a24Hash = HashFile(Path.Combine(binaryRoot, "WorldSpatial.A24.dll"));
            string a13Hash = HashFile(Path.Combine(binaryRoot, "WorldSpatial.A13.dll"));
            string a11Hash = HashFile(Path.Combine(binaryRoot, "WorldSpatial.A11.dll"));
            string a12Hash = HashFile(Path.Combine(binaryRoot, "WorldSpatial.A12.dll"));
            Require(a24Hash == HashFile(Path.Combine(root, World, "Integration/PublicFacade/bin/Release/net10.0/WorldSpatial.A24.dll"))
                && a13Hash == HashFile(Path.Combine(root, World, "Observers/Subscriptions/bin/Release/net10.0/WorldSpatial.A13.dll"))
                && a11Hash == HashFile(Path.Combine(root, World, "Deadline/Providers/bin/Release/net10.0/WorldSpatial.A11.dll"))
                && a12Hash == HashFile(Path.Combine(root, World, "Deadline/EntityDue/bin/Release/net10.0/WorldSpatial.A12.dll")),
                "N-P04.PRODUCT_DLL");
            Write(new { kind = "childBinding", caseDllSha = HashFile(executable), actualA24Sha256 = a24Hash,
                actualA13Sha256 = a13Hash, actualA11Sha256 = a11Hash, actualA12Sha256 = a12Hash, argument = "all",
                testSymbol = "C2_ATOMIC_TEST" });

            var options = new ProcessStartInfo("dotnet")
            {
                WorkingDirectory = root,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false
            };
            options.ArgumentList.Add(executable);
            options.ArgumentList.Add("all");
            using Process child = Process.Start(options)!;
            var stdout = child.StandardOutput.ReadToEndAsync();
            var stderr = child.StandardError.ReadToEndAsync();
            child.WaitForExit();
            string[] lines = stdout.GetAwaiter().GetResult().Split('\n', StringSplitOptions.RemoveEmptyEntries);
            string diagnostics = stderr.GetAwaiter().GetResult();
            Write(new { kind = "childExit", exit = child.ExitCode, stderr = diagnostics });
            Require(lines.Length > 1 && child.ExitCode is 0 or 1, "N-P04.CHILD_EXECUTION");

            var labels = new HashSet<string>(StringComparer.Ordinal);
            var successful = new HashSet<string>(StringComparer.Ordinal);
            var failed = new List<string>();
            for (int i = 0; i < lines.Length - 1; i++)
            {
                using JsonDocument document = JsonDocument.Parse(lines[i]);
                JsonElement row = document.RootElement;
                string label = row.GetProperty("label").GetString()!;
                bool passed = row.GetProperty("passed").GetBoolean();
                Require(labels.Add(label), "N-P04.DUPLICATE_ASSERTION");
                assertions++;
                Write(new { kind = "assertion", label, status = passed ? "PASS" : "FAIL",
                    detail = row.GetProperty("detail").GetString()! });
                if (passed)
                {
                    successful.Add(label);
                }
                else
                {
                    failed.Add(label);
                }
            }

            using JsonDocument end = JsonDocument.Parse(lines[^1]);
            JsonElement summary = end.RootElement;
            Require(assertions > 0 && summary.GetProperty("summary").GetBoolean() && summary.GetProperty("executed").GetBoolean()
                && summary.GetProperty("count").GetInt32() == assertions && summary.GetProperty("failures").GetInt32() == failed.Count
                && child.ExitCode == (failed.Count == 0 ? 0 : 1), "N-P04.CHILD_SUMMARY");
            string[] apis = {
                "Create", "RegisterObserver", "Remove", "SetPosition", "SetMotion", "InvalidateMotion", "SetOrientation",
                "SetShape", "UpdateObserver", "RemoveObserver", "ImportStatic", "UnloadStatic", "StageLayerCoverage",
                "StageSetPosition", "StageSetMotion", "StageRemove", "StageObserverUpdate", "UpdateLayerCoverage"
            };
            string[] matrix = apis.SelectMany(api => new[] { "N-P04." + api + ".accept", "N-P04." + api + ".prepare" }).ToArray();
            string[] fixtures = matrix.Concat(new[] { "P-P04.accept-exception", "P-P04.prepare-exception", "P-P04.changed" }).ToArray();
            int providerWitnesses = fixtures.Count(label => successful.Contains(label + ".fixture-fish-ticket"));
            int nativeWitnesses = fixtures.Count(label => successful.Contains(label + ".fixture-fish-ticket")
                && successful.Contains(label + ".fixture-native-receipt"));
            int reentryWitnesses = matrix.Count(label => successful.Contains(label + ".actual-single-external-attempt")
                && successful.Contains(label + ".exact-rejection") && successful.Contains(label + ".old-read-and-no-pending-write")
                && successful.Contains(label + ".legitimate-one-publish") && successful.Contains(label + ".nested-target-still-old")
                && successful.Contains(label + ".no-late-or-ghost-write") && successful.Contains(label + ".package-getters-not-entered"));
            int idleControls = matrix.Count(label => successful.Contains(label + ".idle-input-was-legal")
                && successful.Contains(label + ".idle-real-publish"));
            if (failed.Count == 0)
            {
                Require(assertions == 712 && diagnostics.Length == 0 && providerWitnesses == 39 && nativeWitnesses == 39
                    && reentryWitnesses == 36 && idleControls == 36
                    && successful.Contains("P-P04.accept-exception.real-reject")
                    && successful.Contains("P-P04.prepare-exception.real-reject")
                    && successful.Contains("P-P04.accept-exception.same-time-retry-publish")
                    && successful.Contains("P-P04.prepare-exception.same-time-retry-publish")
                    && successful.Contains("P-P04.changed.ordinary-changed-write")
                    && successful.Contains("P-P04.changed.next-tick-only"), "N-P04.ASSERTION_INVENTORY");
            }

            // provider来自原夹具的真实ProviderKind/ProviderId/有效票断言，native来自该夹具对真实wheel的读。
            Write(new { kind = "summary", status = failed.Count == 0 ? "PASS" : "FAIL", card = "P04", assertions,
                failures = failed.Count, failedLabels = failed, actualProviderIds = providerWitnesses > 0 ? new[] { FishId } : Array.Empty<string>(),
                providerWitnesses, nativeTicketWitnesses = nativeWitnesses, reentryWitnesses, idleControls,
                scope = "P04_ORDINARY_REENTRY_ONLY", historicalT04 = "UNRESOLVED_FAIL",
                worldExecuted = fixtures.Any(label => successful.Contains(label + ".fixture-published")) });
            Console.WriteLine("P04 " + (failed.Count == 0 ? "PASS" : "FAIL") + " assertions=" + assertions + " failures=" + failed.Count
                + " historicalT04=FAIL_UNRESOLVED");
            return child.ExitCode;
        }
    }
}
