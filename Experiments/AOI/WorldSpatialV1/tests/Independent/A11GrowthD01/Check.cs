using System;
using System.Text.Json;

namespace Independent.A11GrowthD01;

/// <summary>独立消费者记录实际结果，精确拒绝的异常不得泛化为任意异常。</summary>
internal static class Check
{
    private static int checks;
    private static int failures;

    /// <summary>记录非空真实断言。</summary>
    public static void That(string id, bool ok)
    {
        checks++;
        if (!ok)
        {
            failures++;
        }
        Console.WriteLine(JsonSerializer.Serialize(new { kind = "assert", id, ok }));
    }

    /// <summary>仅允许参数名为provider的真实参数拒绝；构造成功即失败。</summary>
    public static void RejectProvider(string id, Action action)
    {
        bool rejected = false;
        try
        {
            action();
        }
        catch (ArgumentOutOfRangeException error)
        {
            rejected = error.ParamName == "provider";
        }
        That(id, rejected);
    }

    /// <summary>所有真实断言通过才允许退出零。</summary>
    public static int Finish(string arm)
    {
        bool passed = checks > 0 && failures == 0;
        Console.WriteLine(JsonSerializer.Serialize(new { kind = "result", arm, checks, failures, passed }));
        return passed ? 0 : 1;
    }
}
