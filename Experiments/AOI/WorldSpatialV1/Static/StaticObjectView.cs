using System;
using WorldSpatial.V1.Contracts;

namespace WorldSpatial.V1.StaticIndex;

/// <summary>静态实体稳定身份；同一场景重新导入有新世代，不把数组下标当身份。</summary>
public readonly record struct StaticKey(WorldSession Owner, long SceneId, long LocalId, long SceneEpoch);

/// <summary>不可变静态形状快照；保留旧视图不代表实体仍存活，查询当前身份用索引的 TryGet。</summary>
public sealed class StaticObjectView
{
    private readonly BakedCell[] cellPool;
    private readonly Position[] vertices;
    private readonly int[] triangles;

    internal StaticObjectView(StaticKey key, StaticEntity entity, BakedCell[] cellPool, int start, int count,
        bool large, Position[] vertices, int[] triangles)
    {
        Key = key;
        Entity = entity;
        this.cellPool = cellPool;
        CellStart = start;
        CellCount = count;
        IsLarge = large;
        this.vertices = vertices;
        this.triangles = triangles;
    }

    public StaticKey Key { get; }
    public StaticEntity Entity { get; }
    public bool IsLarge { get; }
    /// <summary>当前场景共享占格池的起始下标，不是格子编号。</summary>
    public int CellStart { get; }
    /// <summary>实际不重复占格数。格编号可不连续、形状可有洞。</summary>
    public int CellCount { get; }
    public ReadOnlySpan<BakedCell> Cells => cellPool.AsSpan(CellStart, CellCount);
    public ReadOnlySpan<Position> OriginalVertices => vertices;
    public ReadOnlySpan<int> OriginalTriangles => triangles;

    internal bool Occupies(BakedCell cell)
    {
        return Array.BinarySearch(cellPool, CellStart, CellCount, cell, SceneLoader.CellOrder) >= 0;
    }
}
