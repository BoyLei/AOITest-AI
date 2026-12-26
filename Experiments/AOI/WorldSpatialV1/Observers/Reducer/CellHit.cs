using WorldSpatial.V1.Ports;

namespace WorldSpatial.V1.Observers.Reducer;

/// <summary>观察者订阅格内一条有效覆盖关系，表示实体覆盖该格且格位于对应粗区带。</summary>
public readonly record struct CellHit
{
    /// <summary>以显式参数构造命中关系；属性保持 PascalCase，参数保持 camelCase。</summary>
    public CellHit(CellKey cell, ZoneHitKind kind)
    {
        Cell = cell;
        Kind = kind;
    }

    /// <summary>实体覆盖的格，包含层级与坐标。</summary>
    public CellKey Cell { get; init; }

    /// <summary>该格在观察者关注集合中的互斥粗区带类别。</summary>
    public ZoneHitKind Kind { get; init; }

    /// <summary>按格、类别顺序解构，保持既有位置解构行为。</summary>
    public void Deconstruct(out CellKey cell, out ZoneHitKind kind)
    {
        cell = Cell;
        kind = Kind;
    }
}
