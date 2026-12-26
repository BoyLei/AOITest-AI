using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text.Json;

namespace WorldSpatial.T04T06.Independent
{
    /// <summary>仅连接P03原独立程序，保留真实分类、故障注入与子进程断言。</summary>
    internal static partial class Program
    {
        private static int RunP03(string root)
        {
            VerifyHash(Path.Combine(root, World, "tests/Independent/A11Growth/history/T04-atomic-v1.jsonl"),
                OldHistorySha, "N-P00.HISTORY_SHA");
            VerifyHash(Path.Combine(root, World, "tests/Independent/A11Growth/history/T04-atomic-v2.jsonl"),
                NewHistorySha, "N-P00.HISTORY_SHA");
            string binaryRoot = Path.Combine(root, World, "tests/Independent/T04P03/bin/Release/net10.0");
            string executable = Path.Combine(binaryRoot, "WorldSpatial.T04.P03.Independent.dll");
            Require(File.Exists(executable), "N-P03.CHILD_NOT_BUILT");
            string a24Hash = HashFile(Path.Combine(binaryRoot, "WorldSpatial.A24.dll"));
            string a13Hash = HashFile(Path.Combine(binaryRoot, "WorldSpatial.A13.dll"));
            string a11Hash = HashFile(Path.Combine(binaryRoot, "WorldSpatial.A11.dll"));
            Require(a24Hash == HashFile(Path.Combine(root, World, "Integration/PublicFacade/bin/Release/net10.0/WorldSpatial.A24.dll"))
                && a13Hash == HashFile(Path.Combine(root, World, "Observers/Subscriptions/bin/Release/net10.0/WorldSpatial.A13.dll"))
                && a11Hash == HashFile(Path.Combine(root, World, "Deadline/Providers/bin/Release/net10.0/WorldSpatial.A11.dll")),
                "N-P03.PRODUCT_DLL");
            Write(new { kind = "childBinding", caseDllSha = HashFile(executable), actualA24Sha256 = a24Hash,
                actualA13Sha256 = a13Hash, actualA11Sha256 = a11Hash, argument = "all", testSymbol = "C2_ATOMIC_TEST" });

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
            Require(lines.Length > 1 && child.ExitCode is 0 or 1, "N-P03.CHILD_EXECUTION");

            var labels = new HashSet<string>(StringComparer.Ordinal);
            var successful = new HashSet<string>(StringComparer.Ordinal);
            var failed = new List<string>();
            var providers = new HashSet<string>(StringComparer.Ordinal);
            var nativeTickets = new HashSet<string>(StringComparer.Ordinal);
            var faults = new HashSet<string>(StringComparer.Ordinal);
            for (int i = 0; i < lines.Length - 1; i++)
            {
                using JsonDocument document = JsonDocument.Parse(lines[i]);
                JsonElement row = document.RootElement;
                string label = row.GetProperty("label").GetString()!;
                bool passed = row.GetProperty("passed").GetBoolean();
                string detail = row.GetProperty("detail").GetString()!;
                Require(labels.Add(label), "N-P03.DUPLICATE_ASSERTION");
                assertions++;
                Write(new { kind = "assertion", label, status = passed ? "PASS" : "FAIL", detail });
                if (passed)
                {
                    successful.Add(label);
                }
                else
                {
                    failed.Add(label);
                }

                if (label.EndsWith(".native-Wheel-live", StringComparison.Ordinal)
                    || label.EndsWith(".native-ticket-clock-stable", StringComparison.Ordinal))
                {
                    using JsonDocument receipt = JsonDocument.Parse(detail);
                    JsonElement ticket = receipt.RootElement;
                    Require(ticket.GetProperty("provider").GetString() == "WorldSpatial.V1.Deadline.FishMMODeadlineScheduler",
                        "N-P03.ACTUAL_NATIVE_PROVIDER");
                    providers.Add(FishId);
                    if (passed && ticket.GetProperty("found").GetBoolean() && ticket.GetProperty("loc").GetString() == "Wheel"
                        && ticket.GetProperty("due").GetInt64() == 280 && ticket.GetProperty("wheelTime").GetInt64() == 80
                        && ticket.GetProperty("now").GetInt64() == 80)
                    {
                        nativeTickets.Add(label);
                    }
                }

                if (passed && label.EndsWith(".fault-reached-once", StringComparison.Ordinal) && detail == "1")
                {
                    faults.Add(label);
                }
            }

            using JsonDocument end = JsonDocument.Parse(lines[^1]);
            JsonElement summary = end.RootElement;
            Require(assertions > 0 && summary.GetProperty("summary").GetBoolean()
                && summary.GetProperty("count").GetInt32() == assertions && summary.GetProperty("failures").GetInt32() == failed.Count
                && child.ExitCode == (failed.Count == 0 ? 0 : 1), "N-P03.CHILD_SUMMARY");
            if (failed.Count == 0)
            {
                string[] cases = { "N-P03.register-fault", "N-P03.update-fault" };
                string[] phases = { "register-V", "register-U", "update-V", "update-U" };
                string[] access = { "update-internal", "commit-internal", "only-trusted-friend", "public-view-old" };
                Require(assertions == 112 && providers.SetEquals(new[] { FishId }) && diagnostics.Length == 0
                    && nativeTickets.SetEquals(cases.SelectMany(name => new[] { name + ".native-Wheel-live", name + ".native-ticket-clock-stable" }))
                    && faults.SetEquals(cases.Select(name => name + ".fault-reached-once"))
                    && cases.All(name => successful.Contains(name + ".fault-before-publication"))
                    && phases.All(name => successful.Contains("P-P03.success." + name + "-prepare-exact-once-old-state"))
                    && access.All(name => successful.Contains("P-P03.access." + name)), "N-P03.ASSERTION_INVENTORY");
            }

            Write(new { kind = "summary", status = failed.Count == 0 ? "PASS" : "FAIL", card = "P03", assertions,
                failures = failed.Count, failedLabels = failed, actualProviderIds = providers.OrderBy(id => id, StringComparer.Ordinal).ToArray(),
                nativeTicketWitnesses = nativeTickets.Count, faultWitnesses = faults.Count, scope = "P03_CLASSIFICATION_PREPARE_ONLY",
                historicalT04 = "UNRESOLVED_FAIL", worldExecuted = providers.Count > 0 });
            Console.WriteLine("P03 " + (failed.Count == 0 ? "PASS" : "FAIL") + " assertions=" + assertions + " failures=" + failed.Count
                + " historicalT04=FAIL_UNRESOLVED");
            return child.ExitCode;
        }
    }
}
