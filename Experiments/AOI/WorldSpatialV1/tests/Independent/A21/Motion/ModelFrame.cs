using System;
using System.Collections.Generic;
using WorldSpatial.V1.Contracts;

namespace WorldSpatial.V1.Independent.A21Motion;

/// <summary>独立真值中一帧的完整期望：实体、观察者区带、桶成员与合同计数。</summary>
internal sealed class ModelFrame
{
    public int Index { get; init; }

    public long Tick { get; init; }

    public string Kind { get; init; } = "";

    public string TickStatus { get; init; } = "";

    public long VersionBefore { get; init; }

    public long VersionAfter { get; init; }

    public Dictionary<string, ModelEntityState> Entities { get; init; } = new Dictionary<string, ModelEntityState>();

    public Dictionary<string, Dictionary<string, Zone>> Zones { get; init; } = new Dictionary<string, Dictionary<string, Zone>>();

    public Dictionary<string, Dictionary<string, Zone>> CallbackZones { get; init; } = new Dictionary<string, Dictionary<string, Zone>>();

    public Dictionary<GridCell, HashSet<string>> Buckets { get; init; } = new Dictionary<GridCell, HashSet<string>>();

    public long PoseOnlySampleCount { get; init; }

    public long ProcessedDueCount { get; init; }

    public long BoundaryPredictionCount { get; init; }

    public long IssuedCertificateCount { get; init; }

    public long RebuildCount { get; init; }

    public string ProviderKind { get; init; } = "";

    public bool FallbackThisFrame { get; init; }

    public string[] EntityKeys { get; init; } = Array.Empty<string>();

    public string[] ObserverKeys { get; init; } = Array.Empty<string>();
}
