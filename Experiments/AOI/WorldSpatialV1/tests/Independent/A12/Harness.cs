using System;
using System.Collections.Generic;
using System.Text.Json;

namespace Independent.A12;

/// <summary>记录独立断言、失败红项与 JSONL 原始行；仅做测试记录，不引用产品状态。</summary>
internal sealed class CheckLog
{
    private readonly List<string> lines = new List<string>();
    private readonly List<string> redIds = new List<string>();
    private readonly string fault;
    private int checks;

    public CheckLog(string fault)
    {
        this.fault = fault;
    }

    public int Checks => checks;

    public int Errors => redIds.Count;

    public IReadOnlyList<string> RedIds => redIds;

    public IReadOnlyList<string> Lines => lines;

    public void Check(string id, string expected, string actual)
    {
        bool ok = expected == actual;
        checks++;
        if (!ok)
        {
            redIds.Add(id);
        }
        string line = "{\"kind\":\"assert\",\"id\":" + JsonSerializer.Serialize(id)
            + ",\"expected\":" + JsonSerializer.Serialize(expected)
            + ",\"actual\":" + JsonSerializer.Serialize(actual)
            + ",\"ok\":" + (ok ? "true" : "false") + "}";
        lines.Add(line);
    }

    public string ResultLine()
    {
        return "{\"kind\":\"result\",\"suite\":\"A12\",\"fault\":" + JsonSerializer.Serialize(fault)
            + ",\"checks\":" + checks + ",\"errors\":" + Errors + "}";
    }
}
