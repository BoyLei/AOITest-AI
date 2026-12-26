using System;
using System.IO;
using System.Security.Cryptography;
using System.Text;

namespace WorldSpatial.V1.Independent.A05
{
    /// <summary>A05 实际几何按需构建独立验收入口，输出脱敏证据并以非零码报告失败。</summary>
    internal static class Program
    {
        private const string SourceCommit = "691c2d4d32504a9dbbcac8b65448d6039cd487ec";

        private static int Main()
        {
            var log = new CheckLog();
            DynamicCases.CrossAxisSeparatedRotatedBox(log);
            DynamicCases.TangencyClosedBoundary(log);
            DynamicCases.RotatedOffCenter(log);
            DynamicCases.RotatedCapsule(log);
            DynamicCases.OnDemandCacheAndCounts(log);
            StaticCases.ConcavePlanarAndSolid(log);
            StaticCases.StaticStableAcrossFrames(log);

            string a05Directory = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", ".."));
            string worldDirectory = Path.GetFullPath(Path.Combine(a05Directory, "..", "..", ".."));
            string evidenceDirectory = Path.Combine(a05Directory, "evidence");
            string receiptJson = BuildReceipt(log, worldDirectory, a05Directory);
            log.WriteEvidence(evidenceDirectory, receiptJson);

            Console.WriteLine("A05_INDEPENDENT_SUMMARY passed=" + log.PassedCount +
                " failed=" + log.FailedCount + " firstError=" + (log.FirstError.Length == 0 ? "none" : log.FirstError));
            return log.FailedCount == 0 ? 0 : 1;
        }

        private static string BuildReceipt(CheckLog log, string worldDirectory, string a05Directory)
        {
            var builder = new StringBuilder();
            builder.Append("{\n");
            builder.Append("  \"taskId\": \"A05\",\n");
            builder.Append("  \"card\": \"F02 dynamic geometry + O03 on-demand count\",\n");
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
                "G01 cross-axis-only-separated rotated box and registration scalar",
                "G02 closed-boundary tangency for sphere / box / capsule / tilted box",
                "G03 rotated off-center box and contract center example",
                "G04 rotated capsule and degenerate height=2r",
                "G05 concave planar/solid L, hole cells, original mesh and analytic static",
                "G06 on-demand counts, two-observer version sharing and invalidation",
                "G07 200 static frames without reconstruction"
            };
            for (int i = 0; i < cases.Length; i++)
            {
                builder.Append("    \"" + Escape(cases[i]) + "\"" + (i + 1 < cases.Length ? "," : "") + "\n");
            }

            builder.Append("  ],\n");
            builder.Append("  \"negativeControls\": [\n");
            builder.Append("    \"rotated box AABB-hit but SAT-separate on cross axis only\",\n");
            builder.Append("    \"concave hole box inside AABB must not intersect\",\n");
            builder.Append("    \"off-plane / separated tangency probes must not intersect\",\n");
            builder.Append("    \"invalid shape / pose / margin / identity rejected without cache mutation\"\n");
            builder.Append("  ],\n");
            builder.Append("  \"unverified\": [\n");
            builder.Append("    \"Unity runtime, full AOI world integration and A22 cloud performance (not in A05 scope)\"\n");
            builder.Append("  ],\n");
            builder.Append("  \"productSha256\": {\n");
            AppendHashes(builder, worldDirectory, new[]
            {
                "Geometry/BodyGeometry.cs",
                "Geometry/GeometryMath.cs",
                "Geometry/OnDemandGeometry.cs",
                "Geometry/ShapeGeometry.cs",
                "Geometry/StaticGeometry.cs",
                "Geometry/WorldBounds.cs",
                "Geometry/WorldSpatial.A05.csproj",
                "Geometry/SelfTest/NuGet.Config",
                "Geometry/SelfTest/Program.cs",
                "Geometry/SelfTest/SelfTest.csproj"
            });
            builder.Append("  },\n");
            builder.Append("  \"suiteSha256\": {\n");
            AppendHashes(builder, a05Directory, new[]
            {
                "Independent.csproj",
                "Program.cs",
                "Harness.cs",
                "Oracle.cs",
                "DynamicCases.cs",
                "StaticCases.cs"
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
