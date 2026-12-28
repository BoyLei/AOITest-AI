using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Xml.Linq;

namespace WorldSpatial.StaticV2.Independent;

/// <summary>冻结候选叶入口；完整路径与内容摘要，不依赖进程输出中的自报版本。</summary>
internal sealed record FrozenLeaf
{
    public FrozenLeaf(string path, string sha256)
    {
        Path = path;
        Sha256 = sha256;
    }

    public string Path { get; init; }
    public string Sha256 { get; init; }
}

/// <summary>绑定当前候选 Git 提交、计划和实际产品/独立用例清单。</summary>
internal sealed record BindingDocument
{
    public BindingDocument(int schema, string head, string planSha256, FrozenLeaf[] product,
        string productSha256, FrozenLeaf[] suite, string suiteSha256, string fixtureSha256, string catalogSha256,
        string runnerAssemblySha256)
    {
        Schema = schema;
        Head = head;
        PlanSha256 = planSha256;
        Product = product;
        ProductSha256 = productSha256;
        Suite = suite;
        SuiteSha256 = suiteSha256;
        FixtureSha256 = fixtureSha256;
        CatalogSha256 = catalogSha256;
        RunnerAssemblySha256 = runnerAssemblySha256;
    }

    public int Schema { get; init; }
    public string Head { get; init; }
    public string PlanSha256 { get; init; }
    public FrozenLeaf[] Product { get; init; }
    public string ProductSha256 { get; init; }
    public FrozenLeaf[] Suite { get; init; }
    public string SuiteSha256 { get; init; }
    public string FixtureSha256 { get; init; }
    public string CatalogSha256 { get; init; }
    public string RunnerAssemblySha256 { get; init; }
}

/// <summary>仅只读校验当前隔离树；任何源、测试、计划或缺失叶不相符立即拒绝。</summary>
internal sealed class FrozenBinding
{
    internal const string PlanSha = "58961d4003a9bab70dc1204694da64075326a2487398fd51f7133063c26f2ecc";
    internal const string SuitePath = "Experiments/AOI/WorldSpatialV1/tests/Independent/StaticV2";
    private static readonly HashSet<string> sourceExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".cs", ".csproj", ".props", ".targets"
    };
    private static readonly HashSet<string> suiteExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".cs", ".csproj", ".py", ".txt", ".json", ".md"
    };
    private static readonly HashSet<string> rootConfigs = new(StringComparer.Ordinal)
    {
        "global.json", "NuGet.Config", "nuget.config", "Directory.Build.props", "Directory.Build.targets", "Directory.Packages.props"
    };
    private static readonly HashSet<string> linkedSources = new(StringComparer.Ordinal)
    {
        "Experiments/AOI/GenericDeadlines-M1/Runtime/DeadlineContract.cs",
        "Experiments/AOI/GenericDeadlines-M1/Reference/ReferenceDeadlineScheduler.cs",
        "Experiments/AOI/OpenSourceDeadlineWheels/upstream/FishMMO/TimerWheel.cs"
    };
    private static readonly HashSet<string> productExcluded = new(StringComparer.Ordinal)
    {
        "tests", "SelfTest", "DevSelfTest", "Probe", "CampaignRunner", "Benchmarks", "evidence", "bin", "obj"
    };
    private readonly string root;

    private FrozenBinding(string root, BindingDocument document, string bindingSha, HashSet<string> cards)
    {
        this.root = root;
        Document = document;
        BindingSha = bindingSha;
        Cards = cards;
    }

    internal BindingDocument Document { get; }
    internal string BindingSha { get; }
    internal HashSet<string> Cards { get; }
    internal string FixturePath => System.IO.Path.Combine(root, SuitePath, "gate-fixture.json");

    internal static FrozenBinding Load()
    {
        string bindingPath = RequiredEnvironment("C2_STATIC_BINDING");
        string expectedDigest = RequiredEnvironment("C2_STATIC_BINDING_SHA256");
        string planPath = RequiredEnvironment("C2_STATIC_PLAN");
        byte[] bytes = File.ReadAllBytes(bindingPath);
        VerifyHash(bytes, expectedDigest, "N-C00.BINDING_SHA", "binding bytes");
        BindingDocument? doc = JsonSerializer.Deserialize<BindingDocument>(bytes, new JsonSerializerOptions
        {
            PropertyNameCaseInsensitive = true
        });
        Gate.Require(doc != null && doc.Schema == 1 && doc.Product != null && doc.Suite != null,
            "N-C00.BINDING_SCHEMA", "schema or manifest missing");
        BindingDocument document = doc!;
        Gate.Require(document.PlanSha256 == PlanSha, "N-C00.PLAN_SHA", "binding does not name the approved plan");
        VerifyHash(File.ReadAllBytes(planPath), PlanSha, "N-C00.PLAN_SHA", "actual approved plan");
        string root = FindRoot();
        Gate.Require(Git(root, "rev-parse", "HEAD").Trim() == document.Head,
            "N-C00.HEAD", "candidate commit changed");
        string[] allGitPaths = Git(root, "ls-files", "-z", "--cached", "--others", "--exclude-standard")
            .Split('\0', StringSplitOptions.RemoveEmptyEntries).Distinct(StringComparer.Ordinal).ToArray();
        string[] products = allGitPaths.Where(IsProductPath).OrderBy(value => value, StringComparer.Ordinal).ToArray();
        string suiteRoot = System.IO.Path.Combine(root, SuitePath);
        string[] suites = Directory.EnumerateFiles(suiteRoot, "*", SearchOption.AllDirectories)
            .Select(path => System.IO.Path.GetRelativePath(root, path))
            .Where(IsSuitePath).OrderBy(value => value, StringComparer.Ordinal).ToArray();
        ValidateManifest(root, document.Product!, products, document.ProductSha256, "product");
        ValidateManifest(root, document.Suite!, suites, document.SuiteSha256, "suite");
        ValidateProjectReferences(root, products);
        VerifyHash(File.ReadAllBytes(System.IO.Path.Combine(suiteRoot, "gate-fixture.json")),
            document.FixtureSha256, "N-C00.FIXTURE_SHA", "fixture");
        byte[] catalog = File.ReadAllBytes(System.IO.Path.Combine(suiteRoot, "cards.txt"));
        VerifyHash(catalog, document.CatalogSha256, "N-C00.CATALOG_SHA", "catalog");
        string[] planIds = Regex.Matches(File.ReadAllText(planPath), @"(?m)^\|ST-([A-Z][0-9]{2}) ")
            .Select(match => "ST-" + match.Groups[1].Value).ToArray();
        string[] catalogIds = Encoding.UTF8.GetString(catalog).Split('\n', StringSplitOptions.RemoveEmptyEntries);
        HashSet<string> cards = new(catalogIds, StringComparer.Ordinal);
        Gate.Require(planIds.Length == 60 && cards.Count == 60 && catalogIds.Length == cards.Count &&
            cards.SetEquals(planIds), "N-C00.CATALOG", "registered IDs are not exactly the frozen plan");
        VerifyHash(File.ReadAllBytes(typeof(FrozenBinding).Assembly.Location), document.RunnerAssemblySha256,
            "N-C00.RUNNER_BINARY_SHA", "actual loaded gate assembly");
        return new FrozenBinding(root, document, expectedDigest, cards);
    }

    internal static string FindRoot()
    {
        return Git(Environment.CurrentDirectory, "rev-parse", "--show-toplevel").Trim();
    }

    internal static void VerifyHash(byte[] bytes, string? expected, string label, string subject)
    {
        string actual = Hash(bytes);
        Gate.Require(expected != null && Regex.IsMatch(expected, "^[a-f0-9]{64}$") && actual == expected,
            label, subject + " expected=" + expected + " actual=" + actual);
    }

    private static void ValidateManifest(string root, FrozenLeaf[] leaves, string[] expectedPaths, string digest, string label)
    {
        Gate.Require(leaves.Length > 0 && expectedPaths.SequenceEqual(leaves.Select(leaf => leaf.Path), StringComparer.Ordinal),
            "N-C00.MANIFEST_PATHS", label + " inventory not exact");
        StringBuilder canonical = new();
        foreach (FrozenLeaf leaf in leaves)
        {
            string actualPath = System.IO.Path.GetFullPath(System.IO.Path.Combine(root, leaf.Path));
            Gate.Require(actualPath.StartsWith(root + System.IO.Path.DirectorySeparatorChar, StringComparison.Ordinal) &&
                IsOrdinaryPath(actualPath, root), "N-C00.LEAF_PATH", leaf.Path);
            VerifyHash(File.ReadAllBytes(actualPath), leaf.Sha256, "N-C00.LEAF_SHA", leaf.Path);
            canonical.Append(leaf.Sha256).Append("  ").Append(leaf.Path).Append('\n');
        }
        VerifyHash(Encoding.UTF8.GetBytes(canonical.ToString()), digest, "N-C00.MANIFEST_SHA", label);
    }

    /// <summary>验证当前显式编译/项目依赖的真实源均在冻结清单内；遇到未审的项目语法拒绝而非猜测。</summary>
    private static void ValidateProjectReferences(string root, string[] products)
    {
        HashSet<string> inventory = new(products, StringComparer.Ordinal);
        foreach (string project in products.Where(path => path.EndsWith(".csproj", StringComparison.OrdinalIgnoreCase)))
        {
            string projectPath = System.IO.Path.Combine(root, project);
            XDocument xml = XDocument.Load(projectPath);
            Gate.Require(xml.Descendants().Any(node => node.Name.LocalName == "EnableDefaultCompileItems" && node.Value == "false"),
                "N-C00.PROJECT_SCOPE", project + " must explicitly freeze its compile items");
            foreach (XElement item in xml.Descendants())
            {
                string kind = item.Name.LocalName;
                if (kind is not ("Compile" or "ProjectReference"))
                {
                    continue;
                }
                string? include = item.Attribute("Include")?.Value;
                Gate.Require(!string.IsNullOrEmpty(include), "N-C00.PROJECT_SCOPE", project + " unsupported " + kind);
                string pattern = include!;
                Gate.Require(!pattern.Contains('$') && !pattern.Contains(';') && !pattern.Contains('?') && !pattern.Contains("**"),
                    "N-C00.PROJECT_SCOPE", project + " unresolved include " + pattern);
                string directory = System.IO.Path.GetDirectoryName(projectPath)!;
                string resolved = System.IO.Path.GetFullPath(System.IO.Path.Combine(directory, pattern));
                if (pattern.Contains('*'))
                {
                    Gate.Require(kind == "Compile" && System.IO.Path.GetFileName(resolved) == "*.cs" &&
                        !System.IO.Path.GetDirectoryName(resolved)!.Contains('*'),
                        "N-C00.PROJECT_SCOPE", "only explicit final-directory *.cs compile glob is supported");
                    foreach (string matched in Directory.EnumerateFiles(System.IO.Path.GetDirectoryName(resolved)!, "*.cs"))
                    {
                        RequireProjectLeaf(root, inventory, project, matched);
                    }
                }
                else
                {
                    RequireProjectLeaf(root, inventory, project, resolved);
                }
            }
        }
    }

    private static void RequireProjectLeaf(string root, HashSet<string> inventory, string project, string actual)
    {
        string relative = System.IO.Path.GetRelativePath(root, actual);
        Gate.Require(inventory.Contains(relative), "N-C00.UNBOUND_PROJECT_LEAF", project + " -> " + relative);
    }

    private static bool IsOrdinaryPath(string path, string root)
    {
        FileInfo file = new(path);
        if (!file.Exists || file.LinkTarget != null)
        {
            return false;
        }
        DirectoryInfo? directory = file.Directory;
        while (directory != null && directory.FullName != root)
        {
            if (directory.LinkTarget != null)
            {
                return false;
            }
            directory = directory.Parent;
        }
        return directory != null;
    }

    private static bool IsProductPath(string path)
    {
        string[] parts = path.Split('/');
        string fileName = System.IO.Path.GetFileName(path);
        string? parent = System.IO.Path.GetDirectoryName(path);
        bool buildConfig = rootConfigs.Contains(fileName) && (parent is "" or "Experiments" or "Experiments/AOI");
        bool relevant = path.StartsWith("Experiments/AOI/WorldSpatialV1/", StringComparison.Ordinal) ||
            linkedSources.Contains(path) || buildConfig;
        return relevant && !parts.Any(productExcluded.Contains) &&
            (sourceExtensions.Contains(System.IO.Path.GetExtension(path)) ||
                fileName.Equals("global.json", StringComparison.OrdinalIgnoreCase) ||
                fileName.Equals("nuget.config", StringComparison.OrdinalIgnoreCase));
    }

    private static bool IsSuitePath(string path)
    {
        string remainder = path.Substring(SuitePath.Length + 1);
        string[] parts = remainder.Split('/');
        return !parts.Any(part => part is "bin" or "obj" or "__pycache__") &&
            suiteExtensions.Contains(System.IO.Path.GetExtension(path));
    }

    private static string RequiredEnvironment(string name)
    {
        string? value = Environment.GetEnvironmentVariable(name);
        Gate.Require(!string.IsNullOrWhiteSpace(value), "N-C00.BINDING_ENV", name + " missing");
        return value!;
    }

    private static string Hash(byte[] bytes)
    {
        return Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();
    }

    private static string Git(string directory, params string[] args)
    {
        ProcessStartInfo start = new("git")
        {
            WorkingDirectory = directory,
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true
        };
        foreach (string arg in args)
        {
            start.ArgumentList.Add(arg);
        }
        using Process process = Process.Start(start) ?? throw new InvalidOperationException("git did not start");
        string output = process.StandardOutput.ReadToEnd();
        string error = process.StandardError.ReadToEnd();
        process.WaitForExit();
        Gate.Require(process.ExitCode == 0, "N-C00.GIT", error);
        return output;
    }
}
