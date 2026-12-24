using System;
using System.Collections.Generic;
using WorldSpatial.V1.Integration.World;

namespace A21GeometryIndependent;

/// <summary>测试侧可撤观察故障：仅在断言读取点注入遗漏端点格/填洞/忽略卸载/错路由/丢失净批症状，不改产品与原始驱动。</summary>
internal static class FaultInjection
{
    public static string Active { get; set; } = "none";

    /// <summary>模拟错误的 setter 提前发布，不改产品或 oracle。</summary>
    public static long ReadCommandVersion(WorldOpReadout operation)
    {
        return Active == "premature-version" && operation.Index == 0 ? operation.VersionAfter + 1 : operation.VersionAfter;
    }

    public static GridCell[] Cells(WorldEntityReadout entity)
    {
        GridCell[] parsed = ReadoutParser.Cells(entity.RegisteredCells);
        if (Active == "drop-endpoint" && entity.Key == "neg" && parsed.Length > 0)
        {
            GridCell[] reduced = new GridCell[parsed.Length - 1];
            Array.Copy(parsed, reduced, reduced.Length);
            return reduced;
        }
        return parsed;
    }

    public static string Route(WorldEntityReadout entity)
    {
        if (Active == "wrong-route" && entity.Key == "neg")
        {
            return "Fine";
        }
        return entity.Route;
    }

    public static ExpectedStatic Static(WorldFrameReadout frame)
    {
        ExpectedStatic result = new ExpectedStatic
        {
            Scenes = frame.StaticState.Scenes,
            Entities = frame.StaticState.Entities,
            Version = frame.StaticState.Version,
            Queries = new List<string>(frame.StaticState.Queries),
            Identities = new List<string>(frame.StaticState.Identities)
        };
        if (Active == "fill-hole")
        {
            for (int i = 0; i < result.Queries.Count; i++)
            {
                if (result.Queries[i].StartsWith("4,1=>", StringComparison.Ordinal))
                {
                    result.Queries[i] = "4,1=>s1:l3:e1";
                }
            }
        }
        if (Active == "ignore-unload" && frame.Kind.Contains("unload", StringComparison.Ordinal))
        {
            result.Scenes += 1;
            result.Entities += 1;
            result.Version += 1;
        }
        return result;
    }

    public static List<string> CallbackCanonical(WorldFrameReadout frame)
    {
        List<string> lines = new List<string>();
        for (int i = 0; i < frame.Callbacks.Length; i++)
        {
            WorldCallbackRecord record = frame.Callbacks[i];
            List<string> changes = new List<string>();
            for (int c = 0; c < record.Changes.Length; c++)
            {
                WorldZoneChangeReadout change = record.Changes[c];
                if (Active == "drop-large-net" && frame.Tick == 200 && change.Entity == "big")
                {
                    continue;
                }
                changes.Add(change.Entity + ":" + change.OldZone + ">" + change.NewZone);
            }
            if (changes.Count == 0)
            {
                continue;
            }
            changes.Sort(StringComparer.Ordinal);
            lines.Add(record.ObserverKey + "|" + record.Version + "|" + string.Join(",", changes));
        }
        lines.Sort(StringComparer.Ordinal);
        return lines;
    }

    public static List<string> ExpectedCallbackCanonical(ExpectedFrame frame)
    {
        List<string> lines = new List<string>();
        for (int i = 0; i < frame.Callbacks.Count; i++)
        {
            ExpectedCallback record = frame.Callbacks[i];
            List<string> changes = new List<string>();
            for (int c = 0; c < record.Changes.Count; c++)
            {
                ExpectedChange change = record.Changes[c];
                changes.Add(change.Entity + ":" + change.Old + ">" + change.New);
            }
            changes.Sort(StringComparer.Ordinal);
            lines.Add(record.Observer + "|" + record.Version + "|" + string.Join(",", changes));
        }
        lines.Sort(StringComparer.Ordinal);
        return lines;
    }
}
