using WorldSpatial.V1.Contracts;

namespace WorldSpatial.V1.Presentation;

/// <summary>一次已发布观察者净区带转换的只读值副本；独立于内部输入缓冲，可在通知返回后保留。</summary>
public readonly record struct ZoneTransition(
    ObserverHandle Observer,
    EntityHandle Entity,
    Zone OldZone,
    Zone NewZone,
    long Version);
