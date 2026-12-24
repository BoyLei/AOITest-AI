using System;
using System.Collections.Generic;

/// <summary>A18职责模块独立输入输出断言执行入口。</summary>
internal static class Program
{
    private static int count;
    private static int failures;
    private static readonly HashSet<string> seen = new();

    private static int Main()
    {
        Run("O01", () => O01Cases.Run(Check));
        Run("O02-O03", () => JournalNoticeCases.Run(Check));
        Console.WriteLine($"ASSERTIONS={count} FAILURES={failures} UNIQUE={seen.Count}");
        return failures == 0 ? 0 : 1;
    }

    private static void Run(string group, Action run)
    {
        try
        {
            run();
        }
        catch (Exception error)
        {
            Check(group + ".unexpected-exception." + error.GetType().Name, false);
            Console.WriteLine(error.ToString());
        }
    }

    private static void Check(string label, bool result)
    {
        count++;
        bool unique = seen.Add(label);
        if (!result || !unique)
        {
            failures++;
        }
        Console.WriteLine($"{(result && unique ? "PASS" : "FAIL")} {label}");
    }
}
