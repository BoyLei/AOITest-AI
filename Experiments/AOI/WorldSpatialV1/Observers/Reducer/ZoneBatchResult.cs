using System;

namespace WorldSpatial.V1.Observers.Reducer;

/// <summary>一次批归约完成后的批末状态与净变化只读快照。</summary>
public sealed class ZoneBatchResult
{
    private readonly ObserverZoneState[] states;
    private readonly ObserverZoneChange[] changes;

    internal ZoneBatchResult(ObserverZoneState[] states, ObserverZoneChange[] changes)
    {
        this.states = states;
        this.changes = changes;
    }

    /// <summary>本批没有实际触及任何局部状态时的空结果。</summary>
    public static ZoneBatchResult Empty { get; } = new(Array.Empty<ObserverZoneState>(), Array.Empty<ObserverZoneChange>());

    /// <summary>本批实际触及的观察者×实体批末状态，按观察者、实体稳定排序。</summary>
    public ReadOnlySpan<ObserverZoneState> States => states;

    /// <summary>本批区带实际改变后的净变化，每个观察者×实体至多一条，按稳定顺序排列。</summary>
    public ReadOnlySpan<ObserverZoneChange> Changes => changes;
}
