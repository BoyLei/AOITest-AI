using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;

namespace WorldSpatial.StaticV2.Independent;

/// <summary>ST-C00 可执行注册与只读冻结门禁。只有 C00 实际接线，未实现产品卡全部拒绝。</summary>
internal static class Program
{
    private static int Main(string[] args)
    {
        StreamWriter? report = null;
        try
        {
            Dictionary<string, string> parameters = Parse(args);
            report = OpenNewReport(parameters["--report"]);
            void Record(object value)
            {
                report.WriteLine(JsonSerializer.Serialize(value));
                report.Flush();
            }

            FrozenBinding binding = FrozenBinding.Load();
            string card = parameters["--card"];
            Gate.CheckCard(binding.Cards, card);
            string mode = parameters["--mode"];
            Record(new
            {
                kind = "binding", card, mode, bindingSha256 = binding.BindingSha,
                head = binding.Document.Head, planSha256 = binding.Document.PlanSha256,
                productSha256 = binding.Document.ProductSha256, suiteSha256 = binding.Document.SuiteSha256,
                fixtureSha256 = binding.Document.FixtureSha256, catalogSha256 = binding.Document.CatalogSha256,
                runnerAssemblySha256 = binding.Document.RunnerAssemblySha256,
                requestedProvider = parameters["--provider"], actualProviderIds = Array.Empty<string>(),
                providerApplicability = "N/A: C00 tool-only gate, no AOI world created",
                productLeaves = binding.Document.Product.Length, suiteLeaves = binding.Document.Suite.Length
            });
            if (parameters.TryGetValue("--guard-probe", out string? probe))
            {
                Gate.Require(mode == "negative", "N-C00.ARGUMENT", "a gate probe must be a negative request");
                C00Checks.RejectProbe(probe);
            }
            EvidenceOutcome outcome = C00Checks.Run(binding, mode, (label, detail) => Record(new
            {
                kind = "assertion", result = "PASS", label, detail
            }));
            Gate.ValidateOutcome(outcome, false, null, Array.Empty<string>());
            Record(new { kind = "summary", status = "PASS", card, mode, assertions = outcome.Assertions,
                scope = "C00_GATE_ONLY", actualProviderIds = outcome.ActualProviderIds });
            Console.WriteLine($"ST-C00 {mode} PASS assertions={outcome.Assertions} actualProviders=N/A");
            return 0;
        }
        catch (GateRejected rejected)
        {
            WriteRejection(report, rejected.Label, rejected.Message);
            Console.Error.WriteLine("REJECT " + rejected.Message);
            return 2;
        }
        catch (Exception error)
        {
            WriteRejection(report, "N-C00.EXECUTION", error.GetType().Name + ": " + error.Message);
            Console.Error.WriteLine("REJECT N-C00.EXECUTION " + error.GetType().Name + ": " + error.Message);
            return 2;
        }
        finally
        {
            report?.Dispose();
        }
    }

    private static Dictionary<string, string> Parse(string[] args)
    {
        string[] required = { "--card", "--provider", "--mode", "--report" };
        HashSet<string> accepted = new(required, StringComparer.Ordinal) { "--guard-probe" };
        Dictionary<string, string> result = new(StringComparer.Ordinal);
        Gate.Require(args.Length % 2 == 0, "N-C00.ARGUMENT", "each option requires a value");
        for (int index = 0; index < args.Length; index += 2)
        {
            string flag = args[index];
            Gate.Require(accepted.Contains(flag) && result.TryAdd(flag, args[index + 1]),
                "N-C00.ARGUMENT", "unknown or duplicated flag: " + flag);
        }
        foreach (string flag in required)
        {
            Gate.Require(result.ContainsKey(flag) && !string.IsNullOrWhiteSpace(result[flag]),
                "N-C00.ARGUMENT", "missing " + flag);
        }
        Gate.Require(result["--mode"] is "positive" or "negative", "N-C00.ARGUMENT", "invalid mode");
        Gate.Require(result["--provider"] is "both" or "Reference" or "FishMMO",
            "N-C00.ARGUMENT", "invalid provider request");
        return result;
    }

    private static StreamWriter OpenNewReport(string path)
    {
        string? evidenceRoot = Environment.GetEnvironmentVariable("C2_STATIC_EVIDENCE_ROOT");
        Gate.Require(!string.IsNullOrWhiteSpace(evidenceRoot), "N-C00.REPORT_ROOT", "external evidence root missing");
        string directory = Path.GetFullPath(evidenceRoot!);
        string candidate = FrozenBinding.FindRoot();
        string fullPath = Path.GetFullPath(path);
        Gate.Require(directory != candidate && !directory.StartsWith(candidate + Path.DirectorySeparatorChar, StringComparison.Ordinal) &&
            Path.GetDirectoryName(fullPath) == directory && Directory.Exists(directory),
            "N-C00.REPORT_ROOT", "report must be a direct child of authorized external evidence root");
        DirectoryInfo? current = new(directory);
        while (current != null)
        {
            Gate.Require(current.LinkTarget == null, "N-C00.REPORT_ROOT", "symbolic links in evidence path are not accepted");
            current = current.Parent;
        }
        Gate.Require(!File.Exists(fullPath), "N-C00.REPORT_EXISTS", "raw evidence cannot be overwritten");
        path = fullPath;
        return new StreamWriter(new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.Read));
    }

    private static void WriteRejection(StreamWriter? report, string label, string detail)
    {
        if (report == null)
        {
            return;
        }
        report.WriteLine(JsonSerializer.Serialize(new { kind = "summary", status = "REJECT", label, detail }));
        report.Flush();
    }
}
