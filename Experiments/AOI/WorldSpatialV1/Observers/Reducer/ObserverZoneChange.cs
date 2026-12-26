using WorldSpatial.V1.Contracts;

namespace WorldSpatial.V1.Observers.Reducer;

/// <summary>按观察者归属的一条批末净变化；同一观察者×稳定实体至多一条。</summary>
public readonly record struct ObserverZoneChange
{
    /// <summary>以显式参数构造净变化；属性保持 PascalCase，参数保持 camelCase。</summary>
    public ObserverZoneChange(ObserverHandle observer, ZoneChange change)
    {
        Observer = observer;
        Change = change;
    }

    /// <summary>收到该净变化的独立观察者。</summary>
    public ObserverHandle Observer { get; init; }

    /// <summary>该观察者名下的区带净变化。</summary>
    public ZoneChange Change { get; init; }

    /// <summary>按观察者、净变化顺序解构，保持既有位置解构行为。</summary>
    public void Deconstruct(out ObserverHandle observer, out ZoneChange change)
    {
        observer = Observer;
        change = Change;
    }
}
