namespace WorldSpatial.V1.Observers.Reducer;

/// <summary>有效覆盖关系在观察者关注格中的互斥粗区带类别。</summary>
public enum ZoneHitKind : byte
{
    /// <summary>该格属于观察者可见格集合 V。</summary>
    Visible = 0,
    /// <summary>该格属于观察者仅预加载格集合 U。</summary>
    Preload = 1
}
