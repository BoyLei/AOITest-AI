using System;
using System.Collections.Generic;
using System.Text.Json;
using WorldSpatial.V1.Contracts;
using WorldSpatial.V1.Geometry;
using WorldSpatial.V1.Precision;
using WorldSpatial.V1.Ports;

namespace Independent.A23;

/// <summary>独立测试断言记录；正常档打印逐条断言与真实计数，负控档打印红项与摘要。</summary>
internal sealed class CheckLog
{
    private readonly bool echo;

    public CheckLog(bool echo)
    {
        this.echo = echo;
    }

    public int Checks { get; private set; }

    public int Failures { get; private set; }

    public string FirstError { get; private set; } = string.Empty;

    public List<string> RedIds { get; } = new();

    public void Expect(bool condition, string id)
    {
        Checks++;
        if (!condition)
        {
            Failures++;
            RedIds.Add(id);
            if (FirstError.Length == 0)
            {
                FirstError = id;
            }
        }
        if (echo || !condition)
        {
            Console.WriteLine(JsonSerializer.Serialize(new { kind = "assert", id, ok = condition }));
        }
    }
}

/// <summary>仅测试侧的单一可撤故障开关；产品与真实依赖不被替换，观察/入口包装只模拟单类错误。</summary>
internal static class FaultState
{
    public static string Active { get; set; } = "none";

    public static bool Has(string name)
    {
        return string.Equals(Active, name, StringComparison.Ordinal);
    }
}

/// <summary>独立精判视域夹具：按给定格关系分类，并在需几何回退时返回固定真实判定；不修改世界。</summary>
internal sealed class PrecisionProbeView : IPrecisionView
{
    private readonly Dictionary<CellKey, RegionCellRelation> relations;
    private readonly bool exactVisible;

    public PrecisionProbeView(long version, Dictionary<CellKey, RegionCellRelation> relations, bool exactVisible)
    {
        Version = version;
        this.relations = relations;
        this.exactVisible = exactVisible;
    }

    public long Version { get; }

    public RegionCellRelation ClassifyCell(CellKey cell, double cellWidth)
    {
        return relations.TryGetValue(cell, out RegionCellRelation relation) ? relation : RegionCellRelation.Outside;
    }

    public bool Intersects(BodyGeometry body)
    {
        return exactVisible;
    }

    public bool Intersects(StaticGeometry geometry)
    {
        return exactVisible;
    }
}
