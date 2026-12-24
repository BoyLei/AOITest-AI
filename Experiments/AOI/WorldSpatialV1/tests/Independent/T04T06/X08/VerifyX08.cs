#:property PublishAot=false
using System.Diagnostics;
using System.Reflection;
using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

/// <summary>只读核对 X08 冻结工作负载的原始输出和实际运行目录，不执行子套件或替 X07 签发结论。</summary>
internal static class VerifyX08
{
    private const string Product = "3a4d2e761777d3191e403203956816cfb38873a2";
    private const string Plan = "efec2c41ddf460cf7039ecc19c8452fee5dcae55fa4578352bbf4bd7d01fa726";
    private const string Suite = "Experiments/AOI/WorldSpatialV1/tests/Independent/T04T06/";
    private const string Entry = Suite + "X08/";
    private static readonly JsonDocumentOptions json = new() { AllowDuplicateProperties = false };
    private static readonly string[] products = ("A02 A03 A05 A06 A07 A08 A09 A10 A11 A12 A13 A14 A15 A16 A18 A20 A24 " +
        "Contracts Handles Static StaticObservers").Split(' ').Select(id => "WorldSpatial." + id + ".dll").ToArray();

    // 原独测全部断言名按 Ordinal 排序，以 LF 连接，无末尾换行。包含实际故障命中、原生票、恢复和同刻重试。
    private static readonly Dictionary<string, (string Dll, string Summary, int Count, string Labels)> frozen = new()
    {
        ["A24.atomic"] = ("Independent.dll", "", 15, "56e303786c2451e6ee3bcbd7a2fbf344457abd2e84203657dddd21539fdb2854"),
        ["T04X01Gaps"] = ("WorldSpatial.T04.X01.Gaps.dll", "X01_GAPS", 45, "1365a79f7751f76b03f21a561c577a3ab5852ba61bc6e97b34312e8da6520d34"),
        ["T04PrecisionLate"] = ("WorldSpatial.T04.PrecisionLate.dll", "T04_PRECISION_LATE", 68, "52e9702d95ca463f30b00f867cd57e5e4a93492a3e2fb12a085a18993036b66e"),
        ["T04Z01PoolAtomic"] = ("WorldSpatial.T04.Z01.PoolAtomic.dll", "Z01_POOL_ATOMIC", 26, "dce5ebb527fb423728f1d4f31d093468bd3dd62889166e06c25d2377101b43b5")
    };

    private static void Require(bool ok, string reason)
    {
        if (!ok)
        {
            throw new InvalidDataException(reason);
        }
    }

    private static string Git(params string[] args)
    {
        var start = new ProcessStartInfo("git") { RedirectStandardOutput = true, UseShellExecute = false };
        foreach (string arg in args)
        {
            start.ArgumentList.Add(arg);
        }

        using var process = Process.Start(start)!;
        string text = process.StandardOutput.ReadToEnd();
        process.WaitForExit();
        Require(process.ExitCode == 0, "git " + args[0]);
        return text.TrimEnd();
    }

    private static string Sha(byte[] bytes) => Convert.ToHexStringLower(SHA256.HashData(bytes));

    private static string Text(JsonElement row, string key)
    {
        string? value = row.GetProperty(key).GetString();
        Require(!string.IsNullOrWhiteSpace(value), key);
        return value!;
    }

    /// <summary>文件路径相对外部交接清单。对读取的同一份字节验哈希，禁止用摘要文本替代原文件。</summary>
    private static byte[] Read(string root, JsonElement file, out string path)
    {
        path = Path.GetFullPath(Text(file, "path"), root);
        byte[] data = File.ReadAllBytes(path);
        Require(Sha(data) == Text(file, "sha256"), "sha256 " + path);
        return data;
    }

    private static void CheckAssembly(byte[] bytes, string name, bool consumer, bool requireRevision)
    {
        using var pe = new PEReader(new MemoryStream(bytes));
        MetadataReader metadata = pe.GetMetadataReader();
        Require(metadata.GetString(metadata.GetAssemblyDefinition().Name) + ".dll" == name, "assembly " + name);
        if (requireRevision)
        {
            // 直接读取 SDK 写入的提交标识，不加载或执行交接的程序集。
            string? version = null;
            foreach (CustomAttributeHandle handle in metadata.GetAssemblyDefinition().GetCustomAttributes())
            {
                CustomAttribute attribute = metadata.GetCustomAttribute(handle);
                if (attribute.Constructor.Kind != HandleKind.MemberReference)
                {
                    continue;
                }

                EntityHandle type = metadata.GetMemberReference((MemberReferenceHandle)attribute.Constructor).Parent;
                if (type.Kind == HandleKind.TypeReference &&
                    metadata.GetString(metadata.GetTypeReference((TypeReferenceHandle)type).Name) == nameof(AssemblyInformationalVersionAttribute))
                {
                    BlobReader value = metadata.GetBlobReader(attribute.Value);
                    Require(value.ReadUInt16() == 1 && version == null, "invalid version " + name);
                    version = value.ReadSerializedString();
                }
            }

            Require(version?.EndsWith("+" + Product, StringComparison.Ordinal) == true, "wrong product revision " + name + " " + version);
        }

        if (name == "WorldSpatial.A11.dll")
        {
            var types = metadata.TypeDefinitions.Select(id => metadata.GetString(metadata.GetTypeDefinition(id).Name)).ToHashSet();
            Require(types.Contains("FishMMODeadlineScheduler") && !types.Contains("ReferenceDeadlineScheduler"), "A11 FishMMO only");
        }

        if (consumer)
        {
            Require(pe.PEHeaders.CorHeader!.EntryPointTokenOrRelativeVirtualAddress != 0 &&
                metadata.AssemblyReferences.Any(id => metadata.GetString(metadata.GetAssemblyReference(id).Name) == "WorldSpatial.A24"),
                "missing A24 consumer entry " + name);
        }
    }

    /// <summary>逐个核对实际生产 DLL 和可执行独测旁的副本。禁止把生产目录本身当消费副本。</summary>
    private static string CheckConsumer(string root, JsonElement run, JsonElement producers, string name)
    {
        byte[] binary = Read(root, run.GetProperty("dll"), out string path);
        string directory = Path.GetDirectoryName(path)!;
        string dll = Path.GetFileName(path);
        if (frozen.TryGetValue(name, out var spec))
        {
            Require(dll == spec.Dll, "wrong workload " + dll);
            string[] expected = name == "A24.atomic" ? ["none", "atomic"] : [];
            Require(run.GetProperty("args").EnumerateArray().Select(x => x.GetString()).SequenceEqual(expected), "args " + name);
        }

        CheckAssembly(binary, dll, true, frozen.ContainsKey(name));
        foreach (string product in products)
        {
            JsonElement source = producers.GetProperty(product);
            string copy = Path.Combine(directory, product);
            string original = Path.GetFullPath(Text(source, "path"), root);
            Require(!string.Equals(original, copy, StringComparison.OrdinalIgnoreCase) &&
                Sha(File.ReadAllBytes(copy)) == Text(source, "sha256"), "consumer copy " + copy);
        }

        return Sha(binary);
    }

    private static string[] Atomic(string[] lines)
    {
        JsonElement[] rows = lines.Select(line =>
        {
            using var row = JsonDocument.Parse(line, json);
            return row.RootElement.Clone();
        }).ToArray();
        JsonElement end = rows[^1];
        Require(rows.Length == 17 && Text(end, "kind") == "result" && Text(end, "suite") == "A24" &&
            Text(end, "result") == "PASS" && end.GetProperty("checks").GetInt32() == 15 &&
            end.GetProperty("providers").GetInt32() == 1 && end.GetProperty("failures").GetInt32() == 0 &&
            end.GetProperty("firstError").GetString() == "", "A24 summary");
        JsonElement w = rows[9];
        Require(Text(w, "kind") == "atomicWitness" && Text(w, "provider") == "FishMMO" &&
            w.GetProperty("classifierFaultCalls").GetInt32() == 1 &&
            (w.GetProperty("threw").GetBoolean() ? w.GetProperty("returnedStatus").ValueKind == JsonValueKind.Null
                : Text(w, "returnedStatus") == "Unchanged") &&
            w.GetProperty("beforeVersion").GetInt64() == 2 && w.GetProperty("beforeClock").GetInt64() == 80 &&
            w.GetProperty("beforeX").GetDouble() == 7.5 && w.GetProperty("beforeDue").GetInt64() == 280 &&
            w.GetProperty("beforeRevision").GetInt64() == 2 && Text(w, "beforeZone") == "Visible" &&
            Text(w, "reservedObserverState") == "NotFound" && w.GetProperty("previousCallbacks").GetInt32() == 0 &&
            w.GetProperty("afterCallbacks").GetInt32() == 0, "A24 real classifier fault / old reads");
        foreach (string field in new[] { "Version", "Clock", "X", "Due", "Revision", "Zone" })
        {
            Require(JsonElement.DeepEquals(w.GetProperty("before" + field), w.GetProperty("after" + field)), "A24 leaked " + field);
        }

        return rows[..^1].Where((_, i) => i != 9).Select(row =>
        {
            Require(Text(row, "kind") == "assert" && row.GetProperty("ok").GetBoolean(), row.ToString());
            return Text(row, "id");
        }).ToArray();
    }

    /// <summary>内置负控的原程序只有在真实注入和后置断言均成立时才返回零。拒绝只交汇总或丢失任何标签。</summary>
    private static int CheckOutput(string name, string[] lines)
    {
        var spec = frozen[name];
        string[] labels;
        if (name == "A24.atomic")
        {
            labels = Atomic(lines);
        }
        else
        {
            string summary = name == "T04Z01PoolAtomic" ? $"{spec.Summary} unique={spec.Count} failed=0"
                : $"{spec.Summary} checks={spec.Count} unique={spec.Count} failures=0";
            Require(lines.Length == spec.Count + 1 && lines[^1] == summary, "inventory or summary " + name);
            labels = lines[..^1].Select(line =>
            {
                Require(line.StartsWith("PASS ", StringComparison.Ordinal), line);
                return line[5..];
            }).ToArray();
        }

        Require(labels.Distinct().Count() == spec.Count &&
            Sha(Encoding.UTF8.GetBytes(string.Join("\n", labels.Order(StringComparer.Ordinal)))) == spec.Labels, "labels " + name);
        return labels.Length;
    }

    private static readonly Dictionary<string, string> external = new()
    {
        ["T04.positive"] = "original frozen integration positives + exact assertion inventory",
        ["T04.negative"] = "original frozen negative controls + expected vs reached fault IDs and exact red/rollback witnesses",
        ["DensePose"] = "independent DensePose workload + actual before/fault/restore evidence",
        ["legacy"] = "independent six legacy case identities + individual raw outcomes"
    };

    /// <summary>只绑定独立交接的原件。不接受由同一份清单自报断言、故障命中或通过状态。</summary>
    private static void Bind(string path, string digest, List<string> pending)
    {
        string root = Path.GetDirectoryName(Path.GetFullPath(path))!;
        byte[] bytes = File.ReadAllBytes(path);
        Require(Sha(bytes) == digest, "independently reviewed binding SHA-256");
        using var doc = JsonDocument.Parse(bytes, json);
        JsonElement binding = doc.RootElement;
        Require(Text(binding, "productCommit") == Product && Text(binding, "planSha") == Plan, "binding revision");
        JsonElement producers = binding.GetProperty("producers");
        string[] missing = products.Where(name => !producers.TryGetProperty(name, out _)).ToArray();
        Require(missing.Length == 0, "missing producers " + string.Join(", ", missing));
        foreach (string name in products)
        {
            byte[] dll = Read(root, producers.GetProperty(name), out string source);
            Require(Path.GetFileName(source) == name, "producer path " + source);
            CheckAssembly(dll, name, false, true);
        }

        Console.WriteLine(JsonSerializer.Serialize(new { kind = "producers", count = products.Length, bindingSha = digest }));
        JsonElement runs = binding.GetProperty("runs");
        Require(runs.EnumerateObject().All(x => frozen.ContainsKey(x.Name) || external.ContainsKey(x.Name)), "unknown run");
        var seen = new HashSet<string>();
        foreach (string name in frozen.Keys.Concat(external.Keys))
        {
            if (!runs.TryGetProperty(name, out JsonElement run))
            {
                pending.Add(name + " raw run + consumer");
                continue;
            }

            try
            {
                string dllSha = CheckConsumer(root, run, producers, name);
                string[] arguments = run.GetProperty("args").EnumerateArray().Select(x => x.GetString()!).ToArray();
                Console.WriteLine(JsonSerializer.Serialize(new { kind = "consumer", name, dllSha, arguments, matched = products.Length }));
                string[] requiredFiles = external.ContainsKey(name) ? ["stdout", "stderr", "exit", "workload", "receipt"] : ["stdout", "stderr", "exit"];
                string[] absent = requiredFiles.Where(key => !run.TryGetProperty(key, out _)).ToArray();
                Require(absent.Length == 0, "missing " + string.Join(", ", absent));
                byte[] raw = Read(root, run.GetProperty("stdout"), out _);
                Require(seen.Add(Sha(raw)), "reused output");
                byte[] diagnostics = Read(root, run.GetProperty("stderr"), out _);
                string exit = Encoding.ASCII.GetString(Read(root, run.GetProperty("exit"), out _)).Trim();
                Require(raw.Length > 0 && int.TryParse(exit, out _), "missing raw output or exit");
                if (external.TryGetValue(name, out string? required))
                {
                    byte[] workload = Read(root, run.GetProperty("workload"), out _);
                    byte[] receipt = Read(root, run.GetProperty("receipt"), out _);
                    Require(workload.Length > 0 && receipt.Length > 0, "missing frozen workload or receipt");
                    Console.WriteLine(JsonSerializer.Serialize(new { kind = "externalRawOnly", name, dllSha, exit,
                        stdoutSha = Sha(raw), stderrSha = Sha(diagnostics), workloadSha = Sha(workload), receiptSha = Sha(receipt) }));
                    pending.Add(name + " pending independent verification: " + required);
                    continue;
                }

                Require(diagnostics.Length == 0 && exit == "0", "child exit " + exit + ", stderr bytes " + diagnostics.Length);
                string[] lines = new UTF8Encoding(false, true).GetString(raw).Replace("\r\n", "\n").TrimEnd('\n').Split('\n');
                Require(lines.Length > 1 && !lines.Any(string.IsNullOrWhiteSpace), "missing raw assertions");
                int count = CheckOutput(name, lines);
                Console.WriteLine(JsonSerializer.Serialize(new { kind = "verifiedInventory", name,
                    assertions = count, stdoutSha = Sha(raw), dllSha }));
            }
            catch (Exception error)
            {
                pending.Add(name + " rejected: " + error.Message);
            }
        }
    }

    /// <summary>X07 仍由独立工作项验证。未取得真实结构访问和复制原始证据前，任何输入都不能通过 X08。</summary>
    private static int Main(string[] args)
    {
        var pending = new List<string> { "X07 PENDING: genuine structural access/copy counters, raw trace and independent verification on " + Product };
        string head = "unavailable";
        bool checkoutVerified = false;
        bool planVerified = false;
        try
        {
            head = Git("rev-parse", "HEAD");
            Git("merge-base", "--is-ancestor", Product, head);
            Require(Git("diff", "--name-only", Product, "--", ":/", ":(top,exclude)" + Entry).Length == 0 &&
                Git("ls-files", "--others", "--exclude-standard", "--", ":/", ":(top,exclude)" + Entry).Length == 0,
                "checkout differs outside " + Entry);
            checkoutVerified = true;
            if (args.Length != 3)
            {
                pending.Add("Usage: dotnet run --file " + Entry + "VerifyX08.cs -- PLAN BINDING.json REVIEWED_BINDING_SHA256");
            }
            else
            {
                byte[] plan = File.ReadAllBytes(args[0]);
                Require(Sha(plan) == Plan, "actual plan SHA-256 " + Sha(plan));
                string[] cards = Regex.Matches(Encoding.UTF8.GetString(plan), @"(?m)^\|([PIGSOX][0-9][0-9]) ")
                    .Select(m => m.Groups[1].Value).ToArray();
                string catalog = Git("show", Product + ":" + Suite + "cards.txt");
                Require(cards.Length == 47 && cards.SequenceEqual(catalog.Replace("\r\n", "\n").Split('\n')), "V3 card catalog");
                planVerified = true;
            }
        }
        catch (Exception error)
        {
            pending.Add("rejected: " + error.Message);
        }

        if (args.Length == 3 && checkoutVerified)
        {
            try
            {
                Bind(args[1], args[2], pending);
            }
            catch (Exception error)
            {
                pending.Add("binding rejected: " + error.Message);
            }
        }

        Console.WriteLine(JsonSerializer.Serialize(new { kind = "summary", card = "X08", status = "BLOCKED",
            head, productCommit = Product, checkoutVerified, planSha = Plan, planVerified, worldExecuted = false, pending,
            required = new { raw = "original stdout, stderr, exit, args, tested DLL and independently reviewed SHA-256 binding",
                provenance = "original build and run receipts tying actual loaded DLL hashes to this revision and each raw capture",
                independentWorkloads = external,
                probes = frozen.Select(x => new { name = x.Key, dll = x.Value.Dll, args = x.Key == "A24.atomic" ? "none atomic" : "",
                    assertions = x.Value.Count, labelSha = x.Value.Labels }),
                producerAndConsumerCopies = products } }));
        return 2;
    }
}
