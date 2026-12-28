using System;
using System.IO;
using System.Security.Cryptography;
using System.Text;

namespace WorldSpatial.V1.Independent.A20
{
    /// <summary>A20 帧级内存复用与满容量回退独立验收入口，输出脱敏证据并以非零码报告失败。</summary>
    internal static class Program
    {
        private const string SourceCommit = "e1fc56a54ccbfcc5c203ed01a1ebd66bcf418113";

        private static int Main(string[] args)
        {
            if (args.Length == 1 && args[0] == "--red-control")
            {
                return AllocationCases.RunRedControl();
            }

            var log = new CheckLog();
            FunctionalCases.CapacityBoundaries(log);
            FunctionalCases.FullCapacityFallback(log);
            FunctionalCases.ClearNoOldWorld(log);
            FunctionalCases.ExpansionAccounting(log);
            FunctionalCases.LifecycleNegativeControls(log);
            AllocationCases.SingleThreadHotPath(log);
            AllocationCases.MultiThreadHotPath(log);
            AllocationCases.DeliberateAllocationRedControl(log);

            string a20Directory = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", ".."));
            string worldDirectory = Path.GetFullPath(Path.Combine(a20Directory, "..", "..", ".."));
            string evidenceDirectory = Path.Combine(a20Directory, "evidence");
            string receiptJson = BuildReceipt(log, worldDirectory, a20Directory);
            log.WriteEvidence(evidenceDirectory, receiptJson);

            Console.WriteLine("A20_INDEPENDENT_SUMMARY passed=" + log.PassedCount +
                " failed=" + log.FailedCount + " firstError=" + (log.FirstError.Length == 0 ? "none" : log.FirstError));
            return log.FailedCount == 0 ? 0 : 1;
        }

        private static string BuildReceipt(CheckLog log, string worldDirectory, string a20Directory)
        {
            var builder = new StringBuilder();
            builder.Append("{\n");
            builder.Append("  \"taskId\": \"A20\",\n");
            builder.Append("  \"card\": \"O04 full-capacity / lease / allocation positive control\",\n");
            builder.Append("  \"productCommit\": \"" + SourceCommit + "\",\n");
            builder.Append("  \"runtime\": \"dotnet " + Environment.Version.ToString() + "\",\n");
            builder.Append("  \"architecture\": \"" + System.Runtime.InteropServices.RuntimeInformation.OSArchitecture + "\",\n");
            builder.Append("  \"status\": \"" + (log.FailedCount == 0 ? "PASS" : "FAIL") + "\",\n");
            builder.Append("  \"assertions\": " + log.PassedCount + ",\n");
            builder.Append("  \"failures\": " + log.FailedCount + ",\n");
            builder.Append("  \"firstError\": \"" + Escape(log.FirstError.Length == 0 ? "none" : log.FirstError) + "\",\n");
            builder.Append("  \"cases\": [\n");
            string[] cases =
            {
                "T01 capacity-minus-one/exact-full/plus-one/next-batch-after-expansion",
                "T02 full-capacity-fallback-and-published-frame-protection",
                "T03 clear-no-old-world-and-no-reference-retention",
                "T04a single-thread-zero-allocation-hot-path",
                "T04b two-worker-thread-zero-allocation-hot-path",
                "T05 initialization-and-expansion-single-column",
                "T06 lifecycle-and-api-negative-controls",
                "T07 deliberate-per-frame-allocation-red-control"
            };
            for (int i = 0; i < cases.Length; i++)
            {
                builder.Append("    \"" + Escape(cases[i]) + "\"" + (i + 1 < cases.Length ? "," : "") + "\n");
            }

            builder.Append("  ],\n");
            builder.Append("  \"negativeControls\": [\n");
            builder.Append("    \"short destination throws and does not truncate\",\n");
            builder.Append("    \"append after Seal / after Release / default lease throws\",\n");
            builder.Append("    \"expired Release returns false\",\n");
            builder.Append("    \"deliberate per-frame allocation subprocess exits 1\"\n");
            builder.Append("  ],\n");
            builder.Append("  \"unverified\": [\n");
            builder.Append("    \"Unity runtime/profiler and full AOI world integration (not in A20 scope)\"\n");
            builder.Append("  ],\n");
            builder.Append("  \"productSha256\": {\n");
            AppendHashes(builder, worldDirectory, new[]
            {
                "ScratchBuffers/ScratchBuffer.cs",
                "ScratchBuffers/ScratchBufferLease.cs",
                "ScratchBuffers/ScratchBufferPool.cs",
                "ScratchBuffers/ScratchBufferState.cs",
                "ScratchBuffers/WorldSpatial.A20.csproj"
            });
            builder.Append("  },\n");
            builder.Append("  \"suiteSha256\": {\n");
            AppendHashes(builder, a20Directory, new[]
            {
                "Independent.csproj",
                "Program.cs",
                "Harness.cs",
                "FunctionalCases.cs",
                "AllocationCases.cs"
            });
            builder.Append("  },\n");
            builder.Append("  \"evidence\": [\"evidence/receipt.json\", \"evidence/trace.jsonl\"]\n");
            builder.Append("}\n");
            return builder.ToString();
        }

        private static void AppendHashes(StringBuilder builder, string root, string[] relativePaths)
        {
            for (int i = 0; i < relativePaths.Length; i++)
            {
                string relative = relativePaths[i];
                byte[] bytes = File.ReadAllBytes(Path.Combine(root, relative));
                byte[] hash = SHA256.HashData(bytes);
                var hex = new StringBuilder(hash.Length * 2);
                for (int j = 0; j < hash.Length; j++)
                {
                    hex.Append(hash[j].ToString("x2"));
                }

                builder.Append("    \"" + Escape(relative) + "\": \"" + hex + "\"" +
                    (i + 1 < relativePaths.Length ? "," : "") + "\n");
            }
        }

        private static string Escape(string value)
        {
            return value.Replace("\\", "\\\\").Replace("\"", "\\\"").Replace("\r", "\\r").Replace("\n", "\\n");
        }
    }
}
