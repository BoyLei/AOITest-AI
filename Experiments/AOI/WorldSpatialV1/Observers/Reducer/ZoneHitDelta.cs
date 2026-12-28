using WorldSpatial.V1.Contracts;
using WorldSpatial.V1.Ports;

namespace WorldSpatial.V1.Observers.Reducer;

/// <summary>同批内某观察者×稳定实体的一条关系增删输入，由归约器合并并去重。</summary>
public readonly record struct ZoneHitDelta
{
    /// <summary>以显式参数构造增删输入；属性保持 PascalCase，参数保持 camelCase。</summary>
    public ZoneHitDelta(ObserverHandle observer, EntityHandle entity, CellKey cell, ZoneHitKind kind, bool added)
    {
        Observer = observer;
        Entity = entity;
        Cell = cell;
        Kind = kind;
        Added = added;
    }

    /// <summary>受影响的独立观察者。</summary>
    public ObserverHandle Observer { get; init; }

    /// <summary>受影响的稳定实体身份。</summary>
    public EntityHandle Entity { get; init; }

    /// <summary>发生关系增删的格。</summary>
    public CellKey Cell { get; init; }

    /// <summary>该格在观察者关注集合中的互斥粗区带类别。</summary>
    public ZoneHitKind Kind { get; init; }

    /// <summary>为 true 表示新增关系命中，为 false 表示移除关系命中。</summary>
    public bool Added { get; init; }

    /// <summary>按观察者、实体、格、类别、增删顺序解构，保持既有位置解构行为。</summary>
    public void Deconstruct(out ObserverHandle observer, out EntityHandle entity, out CellKey cell, out ZoneHitKind kind, out bool added)
    {
        observer = Observer;
        entity = Entity;
        cell = Cell;
        kind = Kind;
        added = Added;
    }
}
