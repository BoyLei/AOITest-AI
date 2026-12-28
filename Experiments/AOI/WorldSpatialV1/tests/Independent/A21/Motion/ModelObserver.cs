using System.Collections.Generic;
using WorldSpatial.V1.Contracts;

namespace WorldSpatial.V1.Independent.A21Motion;

/// <summary>独立真值中单个观察者的可见与预载格集合。</summary>
internal sealed class ModelObserver
{
    public ModelObserver(string key, ViewSpec view)
    {
        Key = key;
        Visible = TruthGeometry.CellsOfRect(view.Visible, TruthGeometry.CellWidth);
        Preload = TruthGeometry.CellsOfRect(view.Preload, TruthGeometry.CellWidth);
    }

    public string Key { get; }

    public HashSet<GridCell> Visible { get; }

    public HashSet<GridCell> Preload { get; }
}
