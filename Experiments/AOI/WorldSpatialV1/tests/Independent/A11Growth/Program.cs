using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Xml.Linq;

namespace Independent.A11Growth
{
    /// <summary>仅负责 C00 冻结来源、静态规模和旧红证门禁；不链接或创建任何产品调度器。</summary>
    internal static class Program
    {
        private const string WorldRelative = "Experiments/AOI/WorldSpatialV1";
        private const string FishRelative = "Experiments/AOI/OpenSourceDeadlineWheels/upstream/FishMMO/TimerWheel.cs";
        private const string FishSha = "e77c5e9bffecb41d26e5b6022cbe744cb008104cf452c8b0bc60ce98dec7ad00";
        private const string PlanSha = "b379d96889b0ba6bebde65b7db3645841f50a84b07d3f7cc72839cac1ab910c8";
        private const string OldAtomicSha = "74854f3e35f60d466822476fe66605d7c52b23a2c842f1c2c44680eb77800aad";
        private const string NewAtomicSha = "21feca0d6c0832f0f48409d64567db871d506edfd039c5611cb76c890852fd07";
        private static readonly string[] productExternal =
        {
            FishRelative,
            "Experiments/AOI/OpenSourceDeadlineWheels/bench/upstream.lock.json",
            "Experiments/AOI/GenericDeadlines-M1/Runtime/DeadlineContract.cs",
            "Experiments/AOI/GenericDeadlines-M1/Reference/ReferenceDeadlineScheduler.cs"
        };
        private static readonly string[] gateArguments =
        {
            "card", "provider", "mode", "plan-file", "product-sha", "suite-sha", "output", "world-root", "fault"
        };
        private static readonly int[] sizes = { 17689, 50000, 100000, 200000 };
        private static readonly HashSet<string> excludedProductParts = new(StringComparer.OrdinalIgnoreCase)
        {
            "tests", "SelfTest", "evidence", "Probe", "bin", "obj"
        };
        private static StreamWriter output;
        private static string requestedProvider = string.Empty;

        /// <summary>静态断言的结构化结果；不含模拟产品值。</summary>
        private readonly struct Check
        {
            public Check(string id, bool ok)
            {
                Id = id;
                Ok = ok;
            }

            public string Id { get; }
            public bool Ok { get; }
        }

        /// <summary>参数或来源校验拒绝，精确记录不通过原因。</summary>
        private sealed class GateReject : Exception
        {
            public GateReject(string reason) : base(reason)
            {
            }
        }

        private static int Main(string[] args)
        {
            string card = string.Empty;
            string mode = string.Empty;
            string product = string.Empty;
            string suite = string.Empty;
            try
            {
                Dictionary<string, string> options = ParseArguments(args);
                card = Get(options, "card");
                mode = Get(options, "mode");
                product = Get(options, "product-sha");
                suite = Get(options, "suite-sha");
                requestedProvider = Get(options, "provider");
                string path = Get(options, "output");
                output = new StreamWriter(new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.Read),
                    new UTF8Encoding(false));
#if !AOI_GROWTH_TEST
                throw new GateReject("N-C00.TEST_SYMBOL");
#else
                if (requestedProvider != "fish")
                {
                    throw new GateReject("N-C00.PROVIDER");
                }
                if (!IsKnownCard(card))
                {
                    throw new GateReject("N-C00.UNKNOWN_CARD");
                }
                bool hasFault = options.TryGetValue("fault", out string fault);
                if ((mode == "positive" && hasFault) ||
                    (mode == "negative" && (!hasFault || fault != "empty-assertions")) ||
                    (mode != "positive" && mode != "negative"))
                {
                    throw new GateReject("N-C00.MODE");
                }
                string world = Path.TrimEndingDirectorySeparator(Path.GetFullPath(
                    options.TryGetValue("world-root", out string worldPath) ? worldPath : Environment.CurrentDirectory));
                string repo = Path.GetFullPath(Path.Combine(world, "../../.."));
                if (Path.GetFullPath(Path.Combine(repo, WorldRelative)) != world)
                {
                    throw new GateReject("N-C00.WORLD_ROOT");
                }
                string suiteRoot = Path.Combine(world, "tests/Independent/A11Growth");
                if (ShaFile(Get(options, "plan-file")) != PlanSha)
                {
                    throw new GateReject("N-C00.PLAN_SHA");
                }
                string productManifest = Path.Combine(suiteRoot, "PRODUCT.sha256");
                string suiteManifest = Path.Combine(suiteRoot, "SUITE.sha256");
                Dictionary<string, string> productLeaves = VerifyManifest(repo, productManifest, product,
                    "N-C00.PRODUCT_SHA", "N-C00.PRODUCT_LEAF");
                Dictionary<string, string> suiteLeaves = VerifyManifest(suiteRoot, suiteManifest, suite,
                    "N-C00.SUITE_SHA", "N-C00.SUITE_LEAF");
                RequireProductFileSet(repo, world, productLeaves);
                RequireSuiteFileSet(suiteRoot, suiteLeaves);
                if (card != "C00")
                {
                    return Finish(card, mode, product, suite, new List<Check>(), "BLOCKED", "CARD_NOT_CONNECTED", 2);
                }
                List<Check> checks = hasFault ? new List<Check>() : VerifyC00(repo, suiteRoot, productLeaves, suiteLeaves);
                return CompleteCard(card, mode, product, suite, checks);
#endif
            }
            catch (GateReject error)
            {
                return Finish(card, mode, product, suite, new List<Check>(), "REJECTED", error.Message, 1);
            }
            catch (Exception error)
            {
                Console.Error.WriteLine(error.GetType().Name + ": " + error.Message);
                return Finish(card, mode, product, suite, new List<Check>(), "REJECTED", "N-C00.IO_OR_PARSE", 1);
            }
            finally
            {
                output?.Dispose();
            }
        }

        private static Dictionary<string, string> ParseArguments(string[] args)
        {
            Dictionary<string, string> options = new(StringComparer.Ordinal);
            for (int i = 0; i < args.Length; i += 2)
            {
                if (i + 1 >= args.Length || !args[i].StartsWith("--", StringComparison.Ordinal))
                {
                    throw new GateReject("N-C00.ARGUMENTS");
                }
                string key = args[i].Substring(2);
                if (!gateArguments.Contains(key) || !options.TryAdd(key, args[i + 1]))
                {
                    throw new GateReject("N-C00.ARGUMENTS");
                }
            }
            return options;
        }

        private static string Get(Dictionary<string, string> values, string key)
        {
            if (!values.TryGetValue(key, out string value) || string.IsNullOrWhiteSpace(value))
            {
                throw new GateReject("N-C00.ARGUMENTS");
            }
            return value;
        }

        private static bool IsKnownCard(string card)
        {
            if (card.Length != 3 || card[1] < '0' || card[1] > '9' || card[2] < '0' || card[2] > '9' ||
                !int.TryParse(card.Substring(1), out int number))
            {
                return false;
            }
            return (card[0] == 'C' && number >= 0 && number <= 11) ||
                (card[0] == 'D' && number >= 1 && number <= 3);
        }

        private static string ShaFile(string path)
        {
            return Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(path))).ToLowerInvariant();
        }

        /// <summary>期望 manifest 指纹来自协调人冻结；每个相对路径必须安全、唯一且真实字节逐叶吻合。</summary>
        private static Dictionary<string, string> VerifyManifest(string root, string manifest, string expected,
            string manifestReason, string leafReason)
        {
            if (expected.Length != 64 || expected != ShaFile(manifest))
            {
                throw new GateReject(manifestReason);
            }
            Dictionary<string, string> leaves = new(StringComparer.Ordinal);
            foreach (string line in File.ReadAllLines(manifest))
            {
                if (line.Length <= 66 || line.Substring(64, 2) != "  ")
                {
                    throw new GateReject(leafReason);
                }
                string path = line.Substring(66);
                string hash = line.Substring(0, 64);
                if (Path.IsPathRooted(path) || path.Contains("\\") ||
                    path.Split('/').Any(part => part is "" or "." or "..") || !leaves.TryAdd(path, hash))
                {
                    throw new GateReject(leafReason);
                }
                string full = Path.Combine(root, path);
                if (!File.Exists(full) || ShaFile(full) != hash)
                {
                    throw new GateReject(leafReason);
                }
            }
            if (leaves.Count == 0)
            {
                throw new GateReject(leafReason);
            }
            return leaves;
        }

        private static IEnumerable<string> EnumerateFiles(string root, HashSet<string> exclude)
        {
            foreach (string file in Directory.EnumerateFiles(root))
            {
                yield return file;
            }
            foreach (string folder in Directory.EnumerateDirectories(root))
            {
                if (!exclude.Contains(Path.GetFileName(folder)))
                {
                    foreach (string file in EnumerateFiles(folder, exclude))
                    {
                        yield return file;
                    }
                }
            }
        }

        private static string Relative(string root, string file)
        {
            return Path.GetRelativePath(root, file).Replace(Path.DirectorySeparatorChar, '/');
        }

        private static void RequireProductFileSet(string repo, string world, Dictionary<string, string> leaves)
        {
            HashSet<string> actual = new(productExternal, StringComparer.Ordinal);
            foreach (string file in EnumerateFiles(world, excludedProductParts))
            {
                if (Path.GetExtension(file) is ".cs" or ".csproj" or ".props" or ".targets")
                {
                    actual.Add(Relative(repo, file));
                }
            }
            if (!actual.SetEquals(leaves.Keys))
            {
                throw new GateReject("N-C00.PRODUCT_FILE_SET");
            }
        }

        private static void RequireSuiteFileSet(string root, Dictionary<string, string> leaves)
        {
            HashSet<string> excluded = new(StringComparer.OrdinalIgnoreCase) { "obj", "bin", "evidence" };
            HashSet<string> actual = new(EnumerateFiles(root, excluded).Select(file => Relative(root, file)), StringComparer.Ordinal);
            actual.Remove("SUITE.sha256");
            if (!actual.SetEquals(leaves.Keys))
            {
                throw new GateReject("N-C00.SUITE_FILE_SET");
            }
        }

        private static List<Check> VerifyC00(string repo, string root, Dictionary<string, string> product,
            Dictionary<string, string> suite)
        {
            string lockPath = Path.Combine(repo, "Experiments/AOI/OpenSourceDeadlineWheels/bench/upstream.lock.json");
            using JsonDocument pin = JsonDocument.Parse(File.ReadAllText(lockPath));
            JsonElement fish = pin.RootElement.GetProperty("upstream/FishMMO/TimerWheel.cs");
            string projectPath = Path.Combine(repo, WorldRelative, "Deadline/Providers/WorldSpatial.A11.csproj");
            XDocument project = XDocument.Load(projectPath);
            List<string> includes = new(project.Descendants("Compile").Select(node => (string)node.Attribute("Include")));
            return new List<Check>
            {
                new Check("P-C00.PRODUCT_BOUND", product.Count > 0 && product.ContainsKey(FishRelative)),
                new Check("P-C00.SUITE_BOUND", suite.ContainsKey("Program.cs") && suite.ContainsKey("CASES.md")),
                new Check("P-C00.FISH_PIN", product[FishRelative] == FishSha &&
                    fish.GetProperty("blob").GetString() == "a263d0aab5125448b72984ec1b4de9f0d4251091" &&
                    fish.GetProperty("url").GetString().Contains("/1155a0dee2f99be82fb358628c88f1bb4c280577/")),
                new Check("P-C00.STATIC_FISH_LINK", includes.Contains("FishMMODeadlineScheduler.cs") &&
                    includes.Contains("../../../OpenSourceDeadlineWheels/upstream/FishMMO/TimerWheel.cs")),
                new Check("P-C00.SCALE_EIGHT", CheckScale(Path.Combine(root, "scale-cases.json"))),
                new Check("P-C00.HISTORY_V1", CheckHistory(Path.Combine(root, "history/T04-atomic-v1.jsonl"), OldAtomicSha, 28)),
                new Check("P-C00.HISTORY_V2", CheckHistory(Path.Combine(root, "history/T04-atomic-v2.jsonl"), NewAtomicSha, 30))
            };
        }

        /// <summary>校验四档、两分布及确定性计数；不安排或模拟任何真实调度器。</summary>
        private static bool CheckScale(string path)
        {
            using JsonDocument doc = JsonDocument.Parse(File.ReadAllText(path));
            JsonElement data = doc.RootElement;
            if (data.GetProperty("execution").GetString() != "future-mandatory-not-run-by-C00")
            {
                return false;
            }
            HashSet<string> ids = new(StringComparer.Ordinal);
            foreach (JsonElement row in data.GetProperty("cases").EnumerateArray())
            {
                int n = row.GetProperty("size").GetInt32();
                int q = n / 4;
                string mode = row.GetProperty("mode").GetString();
                string id = "P-C04.scale." + n + "." + mode;
                if (!sizes.Contains(n) || (mode != "same" && mode != "spread") ||
                    row.GetProperty("id").GetString() != id || !ids.Add(id) ||
                    row.GetProperty("initialCapacity").GetInt32() != 2 || row.GetProperty("spokes").GetInt32() != 256 ||
                    row.GetProperty("seed").GetInt32() != 20261224 || row.GetProperty("cancelCount").GetInt32() != q ||
                    row.GetProperty("rescheduleCount").GetInt32() != q ||
                    row.GetProperty("expectedDelivered").GetInt32() != n - q ||
                    row.GetProperty("drainBuffer").GetInt32() != 17)
                {
                    return false;
                }
            }
            return ids.Count == 8;
        }

        private static bool CheckHistory(string path, string expected, int checks)
        {
            if (ShaFile(path) != expected)
            {
                return false;
            }
            string[] failures = { "failedVersionStable", "failedClockStable", "failedPoseStable", "failedTicketStable", "failedReadStable" };
            HashSet<string> expectedRed = new(StringComparer.Ordinal);
            foreach (string provider in new[] { "ref", "fish" })
            {
                foreach (string failure in failures)
                {
                    expectedRed.Add(provider + ".a24.atomic." + failure);
                }
            }
            HashSet<string> found = new(StringComparer.Ordinal);
            int counted = 0;
            int results = 0;
            foreach (string line in File.ReadLines(path))
            {
                using JsonDocument doc = JsonDocument.Parse(line);
                JsonElement row = doc.RootElement;
                string kind = row.GetProperty("kind").GetString();
                if (kind == "assert")
                {
                    counted++;
                    if (!row.GetProperty("ok").GetBoolean() && !found.Add(row.GetProperty("id").GetString()))
                    {
                        return false;
                    }
                }
                else if (kind == "result")
                {
                    results++;
                    if (row.GetProperty("checks").GetInt32() != checks ||
                        row.GetProperty("failures").GetInt32() != 10 || row.GetProperty("result").GetString() != "FAIL")
                    {
                        return false;
                    }
                }
            }
            return counted == checks && results == 1 && found.SetEquals(expectedRed);
        }

        private static int CompleteCard(string card, string mode, string product, string suite, List<Check> checks)
        {
            if (checks.Count == 0)
            {
                return Finish(card, mode, product, suite, checks, "REJECTED", "N-C00.EMPTY_ASSERTIONS", 1);
            }
            bool ok = checks.All(check => check.Ok);
            return Finish(card, mode, product, suite, checks, ok ? "PASS" : "REJECTED",
                ok ? "P-C00.GATE_ONLY" : "N-C00.ASSERTION_FAILED", ok ? 0 : 1);
        }

        private static int Finish(string card, string mode, string product, string suite, List<Check> checks,
            string result, string reason, int exit)
        {
            foreach (Check check in checks)
            {
                Emit(new { kind = "assert", id = check.Id, ok = check.Ok });
            }
            Emit(new
            {
                kind = "result", card, mode, requestedProvider, allowedProvider = "fish", productSha = product, suiteSha = suite, expectedPlanSha = PlanSha,
                executionScope = "static-gate-only", productExecuted = false, t04 = "HISTORICAL_FAIL_UNRESOLVED",
                checks = checks.Count, failures = checks.Count(check => !check.Ok), status = result, reason, exit
            });
            return exit;
        }

        private static void Emit(object record)
        {
            string line = JsonSerializer.Serialize(record);
            Console.WriteLine(line);
            output?.WriteLine(line);
        }
    }
}
