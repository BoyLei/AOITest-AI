using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text.Json;

namespace WorldSpatial.T04T06.Independent
{
    /// <summary>只连接P01原有独立程序，保留真实子进程断言与退出码。</summary>
    internal static partial class Program
    {
        /// <summary>直接运行已独验的P01原程序；只校验真实执行回执，不改任何业务断言。</summary>
        private static int RunP01(string root)
        {
            VerifyHash(Path.Combine(root, World, "tests/Independent/A11Growth/history/T04-atomic-v1.jsonl"),
                OldHistorySha, "N-P00.HISTORY_SHA");
            VerifyHash(Path.Combine(root, World, "tests/Independent/A11Growth/history/T04-atomic-v2.jsonl"),
                NewHistorySha, "N-P00.HISTORY_SHA");
            string binaryRoot = Path.Combine(root, World, "tests/Independent/T04P01/bin/Release/net10.0");
            string executable = Path.Combine(binaryRoot, "WorldSpatial.T04.P01.Independent.dll");
            Require(File.Exists(executable), "N-P01.CHILD_NOT_BUILT");
            string a24Hash = HashFile(Path.Combine(binaryRoot, "WorldSpatial.A24.dll"));
            string a11Hash = HashFile(Path.Combine(binaryRoot, "WorldSpatial.A11.dll"));
            Require(a24Hash == HashFile(Path.Combine(root, World, "Integration/PublicFacade/bin/Release/net10.0/WorldSpatial.A24.dll"))
                && a11Hash == HashFile(Path.Combine(root, World, "Deadline/Providers/bin/Release/net10.0/WorldSpatial.A11.dll")),
                "N-P01.PRODUCT_DLL");
            Write(new { kind = "childBinding", caseDllSha = HashFile(executable), actualA24Sha256 = a24Hash,
                actualA11Sha256 = a11Hash, argument = "all", testSymbol = "C2_ATOMIC_TEST" });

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
            Require(lines.Length > 1 && child.ExitCode is 0 or 1, "N-P01.CHILD_EXECUTION");

            var labels = new HashSet<string>(StringComparer.Ordinal);
            var failed = new List<string>();
            var providers = new HashSet<string>(StringComparer.Ordinal);
            var fixtures = new HashSet<string>(StringComparer.Ordinal);
            var injections = new HashSet<string>(StringComparer.Ordinal);
            var nativeTickets = new HashSet<string>(StringComparer.Ordinal);
            for (int i = 0; i < lines.Length - 1; i++)
            {
                using JsonDocument document = JsonDocument.Parse(lines[i]);
                JsonElement row = document.RootElement;
                string label = row.GetProperty("label").GetString()!;
                bool passed = row.GetProperty("passed").GetBoolean();
                string detail = row.GetProperty("detail").GetString()!;
                Require(labels.Add(label), "N-P01.DUPLICATE_ASSERTION");
                assertions++;
                Write(new { kind = "assertion", label, status = passed ? "PASS" : "FAIL", detail });
                if (!passed)
                {
                    failed.Add(label);
                }
                if (label.EndsWith(".fixture-published", StringComparison.Ordinal))
                {
                    const string Marker = "provider=";
                    string provider = detail.Split(';')[0];
                    Require(provider.StartsWith(Marker, StringComparison.Ordinal), "N-P01.ACTUAL_PROVIDER");
                    providers.Add(provider[Marker.Length..]);
                    if (passed)
                    {
                        fixtures.Add(label);
                    }
                }
                else if (passed && label.EndsWith(".injection", StringComparison.Ordinal) && detail.Length > 0)
                {
                    injections.Add(label);
                }
                else if (label.EndsWith(".old-native-ticket-clock", StringComparison.Ordinal))
                {
                    using JsonDocument ticket = JsonDocument.Parse(detail);
                    Require(ticket.RootElement.GetProperty("provider").GetString() == "WorldSpatial.V1.Deadline.FishMMODeadlineScheduler",
                        "N-P01.ACTUAL_NATIVE_PROVIDER");
                    if (passed)
                    {
                        nativeTickets.Add(label);
                    }
                }
            }

            using JsonDocument end = JsonDocument.Parse(lines[^1]);
            JsonElement summary = end.RootElement;
            Require(assertions > 0 && summary.GetProperty("summary").GetBoolean()
                && summary.GetProperty("count").GetInt32() == assertions && summary.GetProperty("failures").GetInt32() == failed.Count
                && child.ExitCode == (failed.Count == 0 ? 0 : 1), "N-P01.CHILD_SUMMARY");
            Require(providers.All(id => id == FishId), "N-P01.ACTUAL_PROVIDER");
            if (failed.Count == 0)
            {
                string[] faultCases = {
                    "finite-position", "shape", "rotation", "missing-position", "missing-shape", "missing-rotation",
                    "missing-remove", "missing-motion", "missing-invalidate", "missing-coverage", "removed-target",
                    "duplicate-create", "default-create", "published-create", "foreign-create", "version"
                };
                Require(assertions == 503 && providers.SetEquals(new[] { FishId }) && diagnostics.Length == 0
                    && fixtures.SetEquals(faultCases.Select(name => "N-P01." + name + ".fixture-published").Append("P-P01.legal.fixture-published"))
                    && injections.SetEquals(faultCases.Select(name => "N-P01." + name + ".injection"))
                    && nativeTickets.SetEquals(faultCases.Select(name => "N-P01." + name + ".old-native-ticket-clock"))
                    && labels.Contains("N-P01.version.initial-version-injection"), "N-P01.ASSERTION_INVENTORY");
            }

            Write(new { kind = "summary", status = failed.Count == 0 ? "PASS" : "FAIL", card = "P01", assertions,
                failures = failed.Count, failedLabels = failed, actualProviderIds = providers.OrderBy(id => id, StringComparer.Ordinal).ToArray(),
                fixtureWitnesses = fixtures.Count, injectionWitnesses = injections.Count, nativeTicketWitnesses = nativeTickets.Count,
                scope = "P01_PREFLIGHT_ONLY", historicalT04 = "UNRESOLVED_FAIL", worldExecuted = fixtures.Count > 0 });
            Console.WriteLine("P01 " + (failed.Count == 0 ? "PASS" : "FAIL") + " assertions=" + assertions + " failures=" + failed.Count
                + " historicalT04=FAIL_UNRESOLVED");
            return child.ExitCode;
        }
    }
}
