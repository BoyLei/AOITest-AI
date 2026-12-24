using System;
using System.IO;

namespace WorldSpatial.V1.Benchmarks.Cloud.Recompute;

/// <summary>A22 独立复算命令行：只读取会话原始 receipt/trace/run.log，输出 recomputed.json/txt/sha256。</summary>
public static class RecomputeProgram
{
    private static int Main(string[] args)
    {
        try
        {
            return Run(args);
        }
        catch (Exception exception)
        {
            Console.Error.WriteLine("A22-RECOMPUTE-ERROR " + exception.GetType().Name + ": " + exception.Message);
            return 1;
        }
    }

    public static int Run(string[] args)
    {
        if (args.Length == 0)
        {
            PrintUsage();
            return 2;
        }

        string sessionDirectory = "";
        for (int i = 0; i < args.Length; i++)
        {
            if (args[i] == "--session" && i + 1 < args.Length)
            {
                sessionDirectory = args[++i];
            }
            else
            {
                Console.Error.WriteLine("A22-RECOMPUTE-USAGE unknown argument " + args[i]);
                PrintUsage();
                return 2;
            }
        }

        if (sessionDirectory.Length == 0)
        {
            Console.Error.WriteLine("A22-RECOMPUTE-USAGE --session is required");
            PrintUsage();
            return 2;
        }

        RecomputeReport report = RecomputeEngine.Recompute(sessionDirectory);
        RecomputeEngine.WriteReportFiles(sessionDirectory, report);
        Console.Out.WriteLine("A22-RECOMPUTE status=ok scenario=" + report.ScenarioId +
            " localSmoke=" + (report.LocalSmoke ? "true" : "false") +
            " inputsMergedSha256=" + report.InputsMergedSha256 +
            " f0f1Comparable=" + (report.Comparability.F0F1Comparable ? "true" : "false") +
            " files=recomputed.json,recomputed.txt,recomputed.sha256");
        return 0;
    }

    private static void PrintUsage()
    {
        Console.Error.WriteLine("Usage: Recompute --session <directory>");
        Console.Error.WriteLine("Reads only raw outputs; never queries cloud, network, candidate timing summaries or old data.");
    }
}
