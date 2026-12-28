using System;
using System.Collections.Generic;
using WorldSpatial.V1.Contracts;
using WorldSpatial.V1.Ports;

namespace WorldSpatial.V1.Independent.A06;

/// <summary>与产品格键、差量算法完全隔离的数学格坐标与集合真值。</summary>
internal readonly struct CellSpec
{
    private readonly int layer;
    private readonly int x;
    private readonly int z;

    /// <summary>用层级与 XZ 整数坐标构造独立真值格。</summary>
    public CellSpec(int layer, int x, int z)
    {
        this.layer = layer;
        this.x = x;
        this.z = z;
    }

    /// <summary>内部层级编号。</summary>
    public int Layer => layer;

    /// <summary>X 格坐标。</summary>
    public int X => x;

    /// <summary>Z 格坐标。</summary>
    public int Z => z;

    /// <summary>把格坐标序列化成唯一字符串键，供集合运算与诊断使用。</summary>
    public string Key => $"{layer}:{x}:{z}";

    /// <summary>把独立真值格坐标映射为被测产品格键，仅限向产品传参或解析产品输出。</summary>
    public CellKey ToProductKey()
    {
        return new CellKey((IndexLayer)layer, x, z);
    }

    /// <summary>从被测产品格键解析出独立真值格坐标。</summary>
    public static CellSpec FromProductKey(CellKey cell)
    {
        return new CellSpec((int)cell.Layer, cell.X, cell.Z);
    }
}

/// <summary>独立集合差量真值：新增、移除、交集以及输入合法性。</summary>
internal sealed class OracleDiff
{
    /// <summary>输入是否不含重复键且层级已定义。</summary>
    public bool IsValid { get; }

    /// <summary>目标集合减旧集合的键集合。</summary>
    public HashSet<string> Added { get; }

    /// <summary>旧集合减目标集合的键集合。</summary>
    public HashSet<string> Removed { get; }

    /// <summary>旧集合与目标集合的交集键集合。</summary>
    public HashSet<string> Shared { get; }

    /// <summary>以四个已算好的集合构造真值对象。</summary>
    public OracleDiff(bool isValid, HashSet<string> added, HashSet<string> removed, HashSet<string> shared)
    {
        IsValid = isValid;
        Added = added;
        Removed = removed;
        Shared = shared;
    }
}

/// <summary>不调用产品差量函数的独立数学集合 oracle。</summary>
internal static class SetOracle
{
    /// <summary>冻结契约中已定义的内部层级下界与上界。</summary>
    private const int MinLayer = 0;

    /// <summary>冻结契约中已定义的内部层级上界。</summary>
    private const int MaxLayer = 3;

    /// <summary>独立计算旧/目标格键集合的新增、移除与交集，并检测重复键与非法层级。</summary>
    public static OracleDiff Diff(CellSpec[] registered, CellSpec[] target)
    {
        Dictionary<string, CellSpec> oldSet = new Dictionary<string, CellSpec>();
        Dictionary<string, CellSpec> targetSet = new Dictionary<string, CellSpec>();
        if (!Collect(registered, oldSet) || !Collect(target, targetSet))
        {
            return new OracleDiff(false, new HashSet<string>(), new HashSet<string>(), new HashSet<string>());
        }

        HashSet<string> added = new HashSet<string>();
        HashSet<string> removed = new HashSet<string>();
        HashSet<string> shared = new HashSet<string>();
        foreach (string key in targetSet.Keys)
        {
            if (oldSet.ContainsKey(key))
            {
                shared.Add(key);
            }
            else
            {
                added.Add(key);
            }
        }
        foreach (string key in oldSet.Keys)
        {
            if (!targetSet.ContainsKey(key))
            {
                removed.Add(key);
            }
        }
        return new OracleDiff(true, added, removed, shared);
    }

    /// <summary>按冻结层级范围判断真值层级是否已定义。</summary>
    public static bool IsValidLayer(int layer)
    {
        return layer >= MinLayer && layer <= MaxLayer;
    }

    /// <summary>从格坐标数组构造唯一集合；有重复或非法层级时返回 false。</summary>
    private static bool Collect(CellSpec[] cells, Dictionary<string, CellSpec> destination)
    {
        for (int i = 0; i < cells.Length; i++)
        {
            CellSpec cell = cells[i];
            if (!IsValidLayer(cell.Layer) || destination.ContainsKey(cell.Key))
            {
                return false;
            }
            destination.Add(cell.Key, cell);
        }
        return true;
    }
}

/// <summary>实体稳定身份的文本表示，用于跨产品句柄与真值集合比较。</summary>
internal static class HandleText
{
    /// <summary>把实体句柄序列化为不含绝对路径的身份键。</summary>
    public static string Of(EntityHandle handle)
    {
        return $"{handle.Owner.WorldId}/{handle.Owner.SessionId}/{handle.Slot}/{handle.Generation}";
    }
}
