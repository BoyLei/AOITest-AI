using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;
using AOITest.Research.Deadlines;
using WorldSpatial.V1.Deadline;
using WorldSpatial.V1.Storage.Handles;

namespace WorldSpatial.T04T06.Independent
{
    /// <summary>冻结原子事务卡的根门禁；P00历史和Fish、I01/I02句柄、I03密集行、I04动作快照、P01真实前置校验、P03分类预物化、P04普通重入守卫、P05特殊控制重入守卫。</summary>
    internal static partial class Program
    {
        private const string PlanSha = "efec2c41ddf460cf7039ecc19c8452fee5dcae55fa4578352bbf4bd7d01fa726";
        private const string GrowthSha = "b379d96889b0ba6bebde65b7db3645841f50a84b07d3f7cc72839cac1ab910c8";
        private const string OldHistorySha = "74854f3e35f60d466822476fe66605d7c52b23a2c842f1c2c44680eb77800aad";
        private const string NewHistorySha = "21feca0d6c0832f0f48409d64567db871d506edfd039c5611cb76c890852fd07";
        private const string FishId = "fishmmo-timerwheel-1155a0dee2f9";
        private const string World = "Experiments/AOI/WorldSpatialV1/";
        private const string Suite = World + "tests/Independent/T04T06/";
        private static StreamWriter? output;
        private static int assertions;

        private static int Main(string[] args)
        {
            try
            {
                var flags = Parse(args);
                string root = Git(Environment.CurrentDirectory, "rev-parse", "--show-toplevel").Trim();
                string destination = Path.GetFullPath(flags["--report"]);
                Require(!destination.StartsWith(root + Path.DirectorySeparatorChar, StringComparison.Ordinal), "N-P00.REPORT_SCOPE");
                output = new StreamWriter(new FileStream(destination, FileMode.CreateNew, FileAccess.Write, FileShare.Read));
                Require(flags["--provider"] == "FishMMO", "N-P00.PROVIDER");
                Require(HasAtomicTestSymbol(), "N-P00.TEST_SYMBOL");
                string plan = flags["--plan"];
                string growth = flags["--growth-plan"];
                VerifyHash(plan, PlanSha, "N-P00.PLAN_SHA");
                VerifyHash(growth, GrowthSha, "N-P00.GROWTH_SHA");
                string suiteRoot = Path.Combine(root, Suite);
                VerifyHash(Path.Combine(suiteRoot, "PRODUCT.sha256"), flags["--product-sha"], "N-P00.PRODUCT_SHA");
                VerifyHash(Path.Combine(suiteRoot, "SUITE.sha256"), flags["--suite-sha"], "N-P00.SUITE_SHA");
                string[] productPaths = Git(root, "ls-files", "-z", "--cached", "--others", "--exclude-standard")
                    .Split('\0', StringSplitOptions.RemoveEmptyEntries).Distinct(StringComparer.Ordinal)
                    .Where(IsProduct).OrderBy(path => path, StringComparer.Ordinal).ToArray();
                string[] suitePaths = Directory.EnumerateFiles(suiteRoot, "*", SearchOption.TopDirectoryOnly)
                    .Select(Path.GetFileName).Where(name => name != "SUITE.sha256").Select(name => name!)
                    .Concat(Directory.EnumerateFiles(Path.Combine(suiteRoot, "../T04P01"), "*", SearchOption.TopDirectoryOnly)
                        .Select(path => "../T04P01/" + Path.GetFileName(path)))
                    .Concat(Directory.EnumerateFiles(Path.Combine(suiteRoot, "../T04P03"), "*", SearchOption.TopDirectoryOnly)
                        .Select(path => "../T04P03/" + Path.GetFileName(path)))
                    .Concat(Directory.EnumerateFiles(Path.Combine(suiteRoot, "../T04P03/Access"), "*", SearchOption.TopDirectoryOnly)
                        .Select(path => "../T04P03/Access/" + Path.GetFileName(path)))
                    .Concat(Directory.EnumerateFiles(Path.Combine(suiteRoot, "../T04P04"), "*", SearchOption.TopDirectoryOnly)
                        .Select(path => "../T04P04/" + Path.GetFileName(path)))
                    .Concat(Directory.EnumerateFiles(Path.Combine(suiteRoot, "../T04P05"), "*", SearchOption.TopDirectoryOnly)
                        .Select(path => "../T04P05/" + Path.GetFileName(path)))
                    .OrderBy(path => path, StringComparer.Ordinal).ToArray();
                VerifyLeaves(root, Path.Combine(suiteRoot, "PRODUCT.sha256"), productPaths, "PRODUCT");
                VerifyLeaves(suiteRoot, Path.Combine(suiteRoot, "SUITE.sha256"), suitePaths, "SUITE");
                string[] catalog = File.ReadAllLines(Path.Combine(suiteRoot, "cards.txt"));
                string[] planIds = Regex.Matches(File.ReadAllText(plan), @"(?m)^\|([PIGSOX][0-9][0-9]) ")
                    .Select(match => match.Groups[1].Value).ToArray();
                Require(catalog.Length == 47 && catalog.Distinct(StringComparer.Ordinal).Count() == 47
                    && catalog.SequenceEqual(planIds, StringComparer.Ordinal), "N-P00.CATALOG");
                Write(new { kind = "binding", card = flags["--card"], planSha = PlanSha, growthPlanSha = GrowthSha,
                    productSha = flags["--product-sha"], suiteSha = flags["--suite-sha"], productLeaves = productPaths.Length,
                    suiteLeaves = suitePaths.Length, requestedProvider = flags["--provider"], worldExecuted = false,
                    historicalT04 = "UNRESOLVED_FAIL", retired = new[] { "S00", "S01" } });

                string card = flags["--card"];
                Require(catalog.Contains(card, StringComparer.Ordinal), "N-P00.UNKNOWN_CARD");
                Require(card != "S00" && card != "S01", "N-P00.RETIRED_CARD");
                Require(card is "P00" or "I01" or "P01" or "I02" or "P03" or "I03" or "P04" or "I04" or "P05", "N-P00.CARD_NOT_CONNECTED");
                if (card == "P05")
                {
                    Require(flags["--mode"] == "positive" && !flags.ContainsKey("--probe"), "N-P05.NO_ALTERNATE_ROUTE");
                    return RunP05(root);
                }

                if (card == "I04")
                {
                    Require(flags["--mode"] == "positive" && !flags.ContainsKey("--probe"), "N-I04.NO_NEGATIVE_ROUTE");
                    return RunI04(root);
                }

                if (card == "P04")
                {
                    Require(flags["--mode"] == "positive" && !flags.ContainsKey("--probe"), "N-P04.NO_ALTERNATE_ROUTE");
                    return RunP04(root);
                }

                if (card == "I03")
                {
                    Require(flags["--mode"] == "positive" && !flags.ContainsKey("--probe"), "N-I03.NO_NEGATIVE_ROUTE");
                    return RunI03(root);
                }

                if (card == "P03")
                {
                    Require(flags["--mode"] == "positive" && !flags.ContainsKey("--probe"), "N-P03.NO_ALTERNATE_ROUTE");
                    return RunP03(root);
                }

                if (card == "I02")
                {
                    Require(flags["--mode"] == "positive" && !flags.ContainsKey("--probe"), "N-I02.NO_NEGATIVE_ROUTE");
                    return RunI02(root);
                }

                if (card == "P01")
                {
                    Require(flags["--mode"] == "positive" && !flags.ContainsKey("--probe"), "N-P01.NO_ALTERNATE_ROUTE");
                    return RunP01(root);
                }

                if (card == "I01")
                {
                    Require(flags["--mode"] == "positive" && !flags.ContainsKey("--probe"), "N-I01.NO_NEGATIVE_ROUTE");
                    return RunI01(root);
                }

                if (flags["--mode"] == "negative")
                {
                    Require(flags.TryGetValue("--probe", out string? probe), "N-P00.ARGUMENT");
                    RejectProbe(probe!);
                    throw new GateReject("N-P00.PROBE_DID_NOT_REJECT");
                }

                Require(!flags.ContainsKey("--probe"), "N-P00.ARGUMENT");
                CheckHistory(Path.Combine(root, World, "tests/Independent/A11Growth/history/T04-atomic-v1.jsonl"),
                    OldHistorySha, 28, "P-P00.HISTORICAL_V1");
                CheckHistory(Path.Combine(root, World, "tests/Independent/A11Growth/history/T04-atomic-v2.jsonl"),
                    NewHistorySha, 30, "P-P00.HISTORICAL_V2");
                Check("P-P00.ACTIVE_ENUM_FISH_ONLY", Enum.GetNames<DeadlineProviderKind>().SequenceEqual(new[] { "FishMMO" })
                    && (int)DeadlineProviderKind.FishMMO == 1, "only FishMMO=1");
                using IAoiDeadlineScheduler scheduler = DeadlineProviders.Create(DeadlineProviderKind.FishMMO, 2, 7);
                Check("P-P00.ACTIVE_REAL_PROVIDER", scheduler.GetType() == typeof(FishMMODeadlineScheduler)
                    && DeadlineProviders.FishMMOProviderId == FishId && scheduler.NowTick == 7,
                    "actualType=" + scheduler.GetType().FullName + " now=" + scheduler.NowTick);
                string actualDll = typeof(DeadlineProviders).Assembly.Location;
                string builtDll = Path.Combine(root, World, "Deadline/Providers/bin/Release/net10.0/WorldSpatial.A11.dll");
                Check("P-P00.PROVIDER_DLL", HashFile(actualDll) == HashFile(builtDll),
                    "actualA11Sha256=" + HashFile(actualDll));
                string fishProject = File.ReadAllText(Path.Combine(root, World, "Deadline/Providers/WorldSpatial.A11.csproj"));
                Check("P-P00.PINNED_FISH_LINK", fishProject.Contains("FishMMODeadlineScheduler.cs", StringComparison.Ordinal)
                    && fishProject.Contains("FishMMO/TimerWheel.cs", StringComparison.Ordinal)
                    && !fishProject.Contains("ReferenceDeadlineScheduler.cs", StringComparison.Ordinal)
                    && HashFile(Path.Combine(root, "Experiments/AOI/OpenSourceDeadlineWheels/upstream/FishMMO/TimerWheel.cs"))
                        == "e77c5e9bffecb41d26e5b6022cbe744cb008104cf452c8b0bc60ce98dec7ad00",
                    "pinned real upstream and no production Reference link");
                ValidateOutcome(assertions, FishId, false, false, null, null);
                Write(new { kind = "summary", status = "PASS", card = "P00", assertions,
                    actualProviderIds = new[] { FishId }, scope = "P00_GATE_ONLY", historicalT04 = "UNRESOLVED_FAIL", worldExecuted = false });
                Console.WriteLine("P00 GATE PASS assertions=" + assertions + " provider=" + FishId + " historicalT04=FAIL_UNRESOLVED");
                return 0;
            }
            catch (I01AssertionFailure error)
            {
                Write(new { kind = "summary", status = "FAIL", card = "I01", label = error.Message, assertions,
                    actualProviderIds = Array.Empty<string>(), scope = "I01_HANDLE_ONLY", historicalT04 = "UNRESOLVED_FAIL", worldExecuted = false });
                Console.Error.WriteLine("I01 FAIL " + error.Message);
                return 1;
            }
            catch (GateReject error)
            {
                Write(new { kind = "summary", status = "REJECT", label = error.Message, assertions });
                Console.Error.WriteLine("REJECT " + error.Message);
                return 2;
            }
            catch (Exception error)
            {
                Write(new { kind = "summary", status = "REJECT", label = "N-P00.EXECUTION", detail = error.Message, assertions });
                Console.Error.WriteLine("REJECT N-P00.EXECUTION " + error.GetType().Name + " " + error.Message);
                return 2;
            }
            finally
            {
                output?.Dispose();
            }
        }

        /// <summary>I01只连接已独验的真实A01纯叶测试，不创建世界或调度器，不声称验证I02。</summary>
        private static int RunI01(string root)
        {
            VerifyHash(Path.Combine(root, World, "tests/Independent/A11Growth/history/T04-atomic-v1.jsonl"),
                OldHistorySha, "N-P00.HISTORY_SHA");
            VerifyHash(Path.Combine(root, World, "tests/Independent/A11Growth/history/T04-atomic-v2.jsonl"),
                NewHistorySha, "N-P00.HISTORY_SHA");
            string actualDll = typeof(EntityHandleStore).Assembly.Location;
            string builtDll = Path.Combine(root, World, "Storage/Handles/bin/Release/net10.0/WorldSpatial.Handles.dll");
            string actualHash = HashFile(actualDll);
            Require(actualHash == HashFile(builtDll), "N-I01.HANDLES_DLL");
            Write(new { kind = "identity", actualProvider = "N/A", actualProviderIds = Array.Empty<string>(),
                actualHandlesType = typeof(EntityHandleStore).FullName, actualHandlesDllSha = actualHash, worldExecuted = false });
            var labels = new HashSet<string>(StringComparer.Ordinal);
            I01Case.Run((label, condition, detail) =>
            {
                Require(labels.Add(label), "N-I01.DUPLICATE_ASSERTION");
                assertions++;
                Write(new { kind = "assertion", label, status = condition ? "PASS" : "FAIL", detail });
                if (!condition)
                {
                    throw new I01AssertionFailure(label);
                }
            });
            Require(assertions == 43 && labels.Count == 43, "N-I01.ASSERTION_INVENTORY");
            Write(new { kind = "summary", status = "PASS", card = "I01", assertions,
                actualProviderIds = Array.Empty<string>(), scope = "I01_HANDLE_ONLY", historicalT04 = "UNRESOLVED_FAIL", worldExecuted = false });
            Console.WriteLine("I01 PASS assertions=" + assertions + " actualProvider=N/A historicalT04=FAIL_UNRESOLVED");
            return 0;
        }

        private static bool HasAtomicTestSymbol()
        {
#if C2_ATOMIC_TEST
            return true;
#else
            return false;
#endif
        }

        private static Dictionary<string, string> Parse(string[] args)
        {
            string[] required = { "--card", "--provider", "--mode", "--plan", "--growth-plan", "--product-sha", "--suite-sha", "--report" };
            var allowed = new HashSet<string>(required, StringComparer.Ordinal) { "--probe" };
            var parsed = new Dictionary<string, string>(StringComparer.Ordinal);
            Require(args.Length % 2 == 0, "N-P00.ARGUMENT");
            for (int i = 0; i < args.Length; i += 2)
            {
                Require(allowed.Contains(args[i]) && !string.IsNullOrWhiteSpace(args[i + 1])
                    && parsed.TryAdd(args[i], args[i + 1]), "N-P00.ARGUMENT");
            }

            Require(required.All(parsed.ContainsKey), "N-P00.ARGUMENT");
            Require(parsed["--mode"] is "positive" or "negative", "N-P00.ARGUMENT");
            return parsed;
        }

        /// <summary>实际证据提交门禁：不允许空断言、非Fish或没有真实故障命中标志的负控自封通过。</summary>
        private static void ValidateOutcome(int count, string actualProvider, bool requiresFault, bool reached, string? expectedLabel, string? actualLabel)
        {
            Require(count > 0, "N-P00.ZERO_ASSERTIONS");
            Require(actualProvider == FishId, "N-P00.ACTUAL_PROVIDER");
            if (requiresFault)
            {
                Require(reached, "N-P00.FAULT_NOT_REACHED");
                Require(expectedLabel != null && expectedLabel == actualLabel, "N-P00.WRONG_FAULT");
            }
            else
            {
                Require(!reached && actualLabel == null, "N-P00.WRONG_FAULT");
            }
        }

        /// <summary>将实际无效证据交给上述同一个门禁；只用作P00工具负控，不模拟成功产品故障。</summary>
        private static void RejectProbe(string probe)
        {
            switch (probe)
            {
                case "zero-assertions":
                    ValidateOutcome(0, FishId, false, false, null, null);
                    break;
                case "missed-marker":
                    ValidateOutcome(1, FishId, true, false, "N-S02.X", "N-S02.X");
                    break;
                case "wrong-fault":
                    ValidateOutcome(1, FishId, true, true, "N-S02.X", "N-S02.Y");
                    break;
                case "wrong-actual-provider":
                    ValidateOutcome(1, "Reference", false, false, null, null);
                    break;
                default:
                    throw new GateReject("N-P00.UNKNOWN_PROBE");
            }
        }

        private static void CheckHistory(string path, string expectedSha, int expectedCount, string label)
        {
            VerifyHash(path, expectedSha, "N-P00.HISTORY_SHA");
            string[] lines = File.ReadAllLines(path);
            var ids = new HashSet<string>(StringComparer.Ordinal);
            var failures = new HashSet<string>(StringComparer.Ordinal);
            var witnesses = new HashSet<string>(StringComparer.Ordinal);
            for (int i = 0; i < lines.Length - 1; i++)
            {
                using JsonDocument doc = JsonDocument.Parse(lines[i]);
                JsonElement row = doc.RootElement;
                string kind = row.GetProperty("kind").GetString()!;
                if (kind == "atomicWitness")
                {
                    string provider = row.GetProperty("provider").GetString()!;
                    Require(witnesses.Add(provider) && row.GetProperty("classifierFaultCalls").GetInt32() == 1
                        && row.GetProperty("threw").GetBoolean() && row.GetProperty("beforeVersion").GetInt64() == 2
                        && row.GetProperty("afterVersion").GetInt64() == 3 && row.GetProperty("beforeClock").GetInt64() == 80
                        && row.GetProperty("afterClock").GetInt64() == 81 && row.GetProperty("beforeX").GetDouble() == 7.5
                        && row.GetProperty("afterX").GetDouble() == 40 && row.GetProperty("beforeDue").GetInt64() == 280
                        && row.GetProperty("beforeRevision").GetInt64() == 2 && row.GetProperty("afterDue").ValueKind == JsonValueKind.Null
                        && row.GetProperty("afterRevision").ValueKind == JsonValueKind.Null
                        && row.GetProperty("beforeZone").GetString() == "Visible" && row.GetProperty("afterZone").GetString() == "Hidden"
                        && row.GetProperty("previousCallbacks").GetInt32() == 0 && row.GetProperty("afterCallbacks").GetInt32() == 0
                        && row.GetProperty("reservedObserverState").GetString() == "NotFound",
                        "N-P00.HISTORICAL_WITNESS");
                    continue;
                }

                Require(kind == "assert", "N-P00.HISTORY_FORMAT");
                string id = row.GetProperty("id").GetString()!;
                Require(ids.Add(id), "N-P00.HISTORY_DUPLICATE");
                if (!row.GetProperty("ok").GetBoolean())
                {
                    failures.Add(id);
                }
            }

            using JsonDocument end = JsonDocument.Parse(lines[^1]);
            var expected = new HashSet<string>(StringComparer.Ordinal);
            foreach (string provider in new[] { "fish", "ref" })
            {
                foreach (string suffix in new[] { "failedVersionStable", "failedClockStable", "failedPoseStable", "failedTicketStable", "failedReadStable" })
                {
                    expected.Add(provider + ".a24.atomic." + suffix);
                }
            }

            JsonElement summary = end.RootElement;
            Check(label, ids.Count == expectedCount && failures.SetEquals(expected)
                && (expectedCount == 28 ? witnesses.Count == 0 : witnesses.SetEquals(new[] { "FishMMO", "Reference" }))
                && summary.GetProperty("kind").GetString() == "result" && summary.GetProperty("result").GetString() == "FAIL"
                && summary.GetProperty("checks").GetInt32() == expectedCount
                && summary.GetProperty("failures").GetInt32() == 10
                && summary.GetProperty("providers").GetInt32() == 2,
                "historical assertions=" + expectedCount + " red=10 (5 Fish, 5 Reference history only); result=FAIL_UNRESOLVED");
        }

        private static bool IsProduct(string path)
        {
            string[] parts = path.Split('/');
            string name = parts[^1];
            string parent = path.Contains('/') ? path[..path.LastIndexOf('/')] : "";
            string[] excluded = { "tests", "SelfTest", "DevSelfTest", "Probe", "CampaignRunner", "Benchmarks", "evidence", "bin", "obj" };
            string[] configs = { "global.json", "NuGet.Config", "nuget.config", "Directory.Build.props", "Directory.Build.targets", "Directory.Packages.props" };
            bool external = path == "Experiments/AOI/GenericDeadlines-M1/Runtime/DeadlineContract.cs"
                || path == "Experiments/AOI/OpenSourceDeadlineWheels/upstream/FishMMO/TimerWheel.cs";
            bool config = (parent is "" or "Experiments" or "Experiments/AOI") && configs.Contains(name, StringComparer.Ordinal);
            return external || config || (path.StartsWith(World, StringComparison.Ordinal) && !parts.Any(excluded.Contains)
                && (Path.GetExtension(path).ToLowerInvariant() is ".cs" or ".csproj" or ".props" or ".targets" || configs.Contains(name, StringComparer.Ordinal)));
        }

        private static void VerifyLeaves(string root, string manifestPath, string[] paths, string domain)
        {
            string[] manifest = File.ReadAllLines(manifestPath);
            Require(manifest.Length > 0 && manifest.Length == paths.Length, "N-P00." + domain + "_INVENTORY");
            for (int i = 0; i < manifest.Length; i++)
            {
                string line = manifest[i];
                Require(line.Length > 66 && line.Substring(64, 2) == "  " && line.Substring(66) == paths[i],
                    "N-P00." + domain + "_INVENTORY");
                string path = Path.Combine(root, paths[i]);
                VerifyHash(path, line[..64], "N-P00." + domain + "_LEAF");
            }
        }

        private static string Git(string root, params string[] arguments)
        {
            var start = new ProcessStartInfo("git") { WorkingDirectory = root, RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false };
            foreach (string argument in arguments)
            {
                start.ArgumentList.Add(argument);
            }

            using Process process = Process.Start(start)!;
            string stdout = process.StandardOutput.ReadToEnd();
            string stderr = process.StandardError.ReadToEnd();
            process.WaitForExit();
            Require(process.ExitCode == 0, "N-P00.GIT " + stderr);
            return stdout;
        }

        private static void Check(string label, bool condition, string detail)
        {
            Require(condition, label);
            assertions++;
            Write(new { kind = "assertion", label, status = "PASS", detail });
        }

        private static void VerifyHash(string path, string expected, string label)
        {
            Require(Regex.IsMatch(expected, "^[0-9a-f]{64}$") && File.Exists(path)
                && HashFile(path) == expected, label);
        }

        private static string HashFile(string path)
        {
            return Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(path))).ToLowerInvariant();
        }

        private static void Write(object value)
        {
            if (output != null)
            {
                output.WriteLine(JsonSerializer.Serialize(value));
                output.Flush();
            }
        }

        private static void Require(bool condition, string label)
        {
            if (!condition)
            {
                throw new GateReject(label);
            }
        }

        /// <summary>实际I01断言红，不得归类为门禁拒绝或伪造负控通过。</summary>
        private sealed class I01AssertionFailure : Exception
        {
            internal I01AssertionFailure(string label) : base(label)
            {
            }
        }

        /// <summary>确定性拒绝标签，不得代表任一实际待实现产品卡通过。</summary>
        private sealed class GateReject : Exception
        {
            internal GateReject(string label) : base(label)
            {
            }
        }
    }
}
