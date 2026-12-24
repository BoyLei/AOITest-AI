using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text.Json;

namespace WorldSpatial.T04T06.Independent
{
    /// <summary>只接原P05独测真实世界子进程，不重写特殊控制重入业务断言。</summary>
    internal static partial class Program
    {
        private static int RunP05(string root)
        {
            VerifyHash(Path.Combine(root, World, "tests/Independent/A11Growth/history/T04-atomic-v1.jsonl"),
                OldHistorySha, "N-P00.HISTORY_SHA");
            VerifyHash(Path.Combine(root, World, "tests/Independent/A11Growth/history/T04-atomic-v2.jsonl"),
                NewHistorySha, "N-P00.HISTORY_SHA");
            string binaryRoot = Path.Combine(root, World, "tests/Independent/T04P05/bin/Release/net10.0");
            string executable = Path.Combine(binaryRoot, "WorldSpatial.T04.P05.Independent.dll");
            Require(File.Exists(executable), "N-P05.CHILD_NOT_BUILT");
            string a24Hash = HashFile(Path.Combine(binaryRoot, "WorldSpatial.A24.dll"));
            string a13Hash = HashFile(Path.Combine(binaryRoot, "WorldSpatial.A13.dll"));
            string a11Hash = HashFile(Path.Combine(binaryRoot, "WorldSpatial.A11.dll"));
            string a12Hash = HashFile(Path.Combine(binaryRoot, "WorldSpatial.A12.dll"));
            Require(a24Hash == HashFile(Path.Combine(root, World, "Integration/PublicFacade/bin/Release/net10.0/WorldSpatial.A24.dll"))
                && a13Hash == HashFile(Path.Combine(root, World, "Observers/Subscriptions/bin/Release/net10.0/WorldSpatial.A13.dll"))
                && a11Hash == HashFile(Path.Combine(root, World, "Deadline/Providers/bin/Release/net10.0/WorldSpatial.A11.dll"))
                && a12Hash == HashFile(Path.Combine(root, World, "Deadline/EntityDue/bin/Release/net10.0/WorldSpatial.A12.dll")),
                "N-P05.PRODUCT_DLL");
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
            Require(lines.Length > 1 && child.ExitCode is 0 or 1, "N-P05.CHILD_EXECUTION");

            var labels = new HashSet<string>(StringComparer.Ordinal);
            var successful = new HashSet<string>(StringComparer.Ordinal);
            var failed = new List<string>();
            for (int i = 0; i < lines.Length - 1; i++)
            {
                using JsonDocument document = JsonDocument.Parse(lines[i]);
                JsonElement row = document.RootElement;
                string label = row.GetProperty("label").GetString()!;
                bool passed = row.GetProperty("passed").GetBoolean();
                Require(labels.Add(label), "N-P05.DUPLICATE_ASSERTION");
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
            Require(assertions > 0 && summary.GetProperty("summary").GetBoolean() && summary.GetProperty("any").GetBoolean()
                && summary.GetProperty("assertions").GetInt32() == assertions && summary.GetProperty("failures").GetInt32() == failed.Count
                && child.ExitCode == (failed.Count == 0 ? 0 : 1), "N-P05.CHILD_SUMMARY");
            string[] controls = { "Tick", "CommitPending", "AbortPending", "Dispose", "ChangedAdd", "ChangedRemove" };
            string[] throwingControls = controls.Skip(2).ToArray();
            string[] matrix = controls.SelectMany(control => new[] { "N-P05." + control + ".accept", "N-P05." + control + ".prepare" }).ToArray();
            string[] uncaught = throwingControls.SelectMany(control => new[] { "N-P05.uncaught." + control + ".accept", "N-P05.uncaught." + control + ".prepare" }).ToArray();
            string[] overlap = throwingControls.Select(control => "N-P05.overlap." + control).ToArray();
            string[] normal = { "P-P05.idle", "P-P05.changed-control", "P-P05.changed-listeners", "P-P05.changed-dispose" };
            string[] fixtures = matrix.Concat(uncaught).Concat(overlap).Concat(normal).ToArray();
            int providerWitnesses = fixtures.Count(label => successful.Contains(label + ".actual-ticket"));
            int nativeWitnesses = fixtures.Count(label => successful.Contains(label + ".actual-ticket")
                && successful.Contains(label + ".actual-wheel") && successful.Contains(label + ".base-published"));
            int matrixWitnesses = matrix.Count(label => successful.Contains(label + ".actual-classifier-once")
                && successful.Contains(label + ".exact-control-result") && successful.Contains(label + ".old-read-and-pending")
                && successful.Contains(label + ".legitimate-one-publish") && successful.Contains(label + ".no-late-batch")
                && successful.Contains(label + ".listener-set-and-real-notices"));
            int uncaughtWitnesses = uncaught.Count(label => successful.Contains(label + ".actual-uncaught-guard")
                && successful.Contains(label + ".old-published-intact") && successful.Contains(label + ".legal-reaccepted")
                && successful.Contains(label + ".same-target-tick-retry")
                && (label.EndsWith(".accept", StringComparison.Ordinal) ? successful.Contains(label + ".reject-only-outer")
                    : successful.Contains(label + ".reject-entire-batch") && successful.Contains(label + ".reserved-handle-never-revived")));
            int overlapWitnesses = overlap.Count(label => successful.Contains(label + ".actual-overlap-guard")
                && successful.Contains(label + ".normal-changed-after-release"));
            int normalWitnesses = 0;
            if (successful.Contains("P-P05.idle.commit") && successful.Contains("P-P05.idle.time-guards")
                && successful.Contains("P-P05.idle.aborts-only-unpublished") && successful.Contains("P-P05.idle.old-reservation-dead")
                && successful.Contains("P-P05.idle.idle-real-publish") && successful.Contains("P-P05.idle.fallback-not-public")
                && successful.Contains("P-P05.idle.idle-disposed"))
            {
                normalWitnesses++;
            }

            if (successful.Contains("P-P05.changed-control.completed-version") && successful.Contains("P-P05.changed-control.nested-tick-guard")
                && successful.Contains("P-P05.changed-control.commit") && successful.Contains("P-P05.changed-control.abort-next-only")
                && successful.Contains("P-P05.changed-control.normal-next-write") && successful.Contains("P-P05.changed-control.normal-next-write-after-abort")
                && successful.Contains("P-P05.changed-control.first-commit") && successful.Contains("P-P05.changed-control.next-tick"))
            {
                normalWitnesses++;
            }

            if (successful.Contains("P-P05.changed-listeners.current-invocation-list-unchanged")
                && successful.Contains("P-P05.changed-listeners.next-list"))
            {
                normalWitnesses++;
            }

            if (successful.Contains("P-P05.changed-dispose.both-observers-and-subscribers-complete")
                && successful.Contains("P-P05.changed-dispose.next-noncallback-read-disposes"))
            {
                normalWitnesses++;
            }

            if (failed.Count == 0)
            {
                Require(assertions == 321 && diagnostics.Length == 0 && providerWitnesses == 28 && nativeWitnesses == 28
                    && matrixWitnesses == 12 && uncaughtWitnesses == 8 && overlapWitnesses == 4 && normalWitnesses == 4,
                    "N-P05.ASSERTION_INVENTORY");
            }

            // provider及物理票来自原夹具真实公开类型、已发布状态和原生wheel读取断言。
            Write(new { kind = "summary", status = failed.Count == 0 ? "PASS" : "FAIL", card = "P05", assertions,
                failures = failed.Count, failedLabels = failed, actualProviderIds = providerWitnesses > 0 ? new[] { FishId } : Array.Empty<string>(),
                providerWitnesses, nativeTicketWitnesses = nativeWitnesses, matrixWitnesses, uncaughtWitnesses, overlapWitnesses, normalWitnesses,
                scope = "P05_SPECIAL_CONTROL_ONLY", historicalT04 = "UNRESOLVED_FAIL",
                worldExecuted = fixtures.Any(label => successful.Contains(label + ".base-published")) });
            Console.WriteLine("P05 " + (failed.Count == 0 ? "PASS" : "FAIL") + " assertions=" + assertions + " failures=" + failed.Count
                + " historicalT04=FAIL_UNRESOLVED");
            return child.ExitCode;
        }
    }
}
