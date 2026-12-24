using System;
using System.Collections.Generic;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using WorldSpatial.V1.Benchmarks.Cloud;

namespace A22SelfTest;

/// <summary>作者自测断言异常：携带失败标签，供负控与普通失败区分输出。</summary>
internal sealed class SelfTestFailure : Exception
{
    public SelfTestFailure(string label)
        : base(label)
    {
        Label = label;
    }

    public string Label { get; }
}

/// <summary>作者自测断言计数与逐条输出：每个检查打印一行，失败立即抛出指定标签。</summary>
internal static class TestLog
{
    public static int Assertions { get; private set; }

    public static void Check(bool condition, string label)
    {
        Assertions++;
        if (!condition)
        {
            throw new SelfTestFailure(label);
        }

        Console.Out.WriteLine("ASSERT " + Assertions + " " + label);
    }

    public static void Near(double actual, double expected, double tolerance, string label)
    {
        Check(Math.Abs(actual - expected) <= tolerance, label);
    }
}

/// <summary>自测临时工作区与共享的小规模真实会话状态；所有路径只留在临时目录，不写入证据。</summary>
internal sealed class SelfTestContext
{
    public SelfTestContext(string workspace)
    {
        Workspace = workspace;
    }

    public string Workspace { get; }

    public string MiniSessionDir { get; set; } = "";

    public SessionDocument? MiniDocument { get; set; }

    public BenchmarkFixture? MiniFixture { get; set; }

    public SourceTreeSnapshot? Source { get; set; }

    public BenchmarkOrchestrationPlan? MiniOrchestrationPlan { get; set; }

    public string MiniOrchestrationDir { get; set; } = "";
}

/// <summary>A22 本地基准工具作者自测入口：夹具/两臂/顺序/真实 FishMMO 两臂冒烟/独立复算/脱敏与可撤负控。</summary>
internal static partial class Program
{
    private static int Main(string[] args)
    {
        string fault = "";
        for (int i = 0; i < args.Length; i++)
        {
            if (args[i] == "--fault" && i + 1 < args.Length)
            {
                fault = args[++i];
            }
            else
            {
                Console.Error.WriteLine("A22-SELFTEST-USAGE unknown argument " + args[i]);
                return 2;
            }
        }

        string workspace = Path.Combine(Path.GetTempPath(), "A22-SelfTest-" + Guid.NewGuid().ToString("N"));
        int exitCode = 0;
        try
        {
            Directory.CreateDirectory(workspace);
            SelfTestContext context = new(workspace);
            RunFixtureChecks();
            RunArmAndOrderChecks();
            RunSessionChecks(context);
            RunRecomputeChecks(context);
            RunOrchestrationChecks(context);
            if (fault.Length > 0)
            {
                RunFaultChecks(context, fault);
            }

            Console.Out.WriteLine("A22 author self-test PASS checks=" + TestLog.Assertions + " faults=" + (fault.Length > 0 ? "injected" : "0"));
        }
        catch (SelfTestFailure failure)
        {
            if (fault.Length > 0 && failure.Label.StartsWith("neg.", StringComparison.Ordinal))
            {
                Console.Out.WriteLine("A22 NEGATIVE " + fault + " HIT FAIL " + failure.Label);
            }
            else
            {
                Console.Out.WriteLine("A22 SELF-TEST FAIL " + failure.Label);
            }

            exitCode = 1;
        }
        finally
        {
            if (Directory.Exists(workspace))
            {
                Directory.Delete(workspace, true);
            }
        }

        return exitCode;
    }

    internal static void CopyDirectory(string source, string destination)
    {
        Directory.CreateDirectory(destination);
        string[] files = Directory.GetFiles(source);
        for (int i = 0; i < files.Length; i++)
        {
            string name = Path.GetFileName(files[i]);
            File.Copy(files[i], Path.Combine(destination, name), true);
        }

        string[] dirs = Directory.GetDirectories(source);
        for (int i = 0; i < dirs.Length; i++)
        {
            string name = Path.GetFileName(dirs[i]);
            CopyDirectory(dirs[i], Path.Combine(destination, name));
        }
    }

    internal static string Sha256(string text)
    {
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text))).ToLowerInvariant();
    }

    internal static void CheckNoForbiddenPaths(string directory, string label)
    {
        string[] files = Directory.GetFiles(directory, "*", SearchOption.AllDirectories);
        Array.Sort(files, StringComparer.Ordinal);
        bool clean = true;
        for (int i = 0; i < files.Length; i++)
        {
            string text = File.ReadAllText(files[i]);
            if (A22EvidenceHygiene.FindForbiddenPath(text).Length != 0)
            {
                clean = false;
                break;
            }
        }

        TestLog.Check(clean, label);
    }
}
