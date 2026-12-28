using WorldSpatial.V1.Contracts;

namespace WorldSpatial.V1.Presentation;

/// <summary>一次已发布观察者净区带转换的只读值副本；独立于内部输入缓冲，可在通知返回后保留。</summary>
public readonly record struct ZoneTransition
{
    /// <summary>用观察者、实体、旧新粗区带和已发布版本构造不可变事件副本。</summary>
    public ZoneTransition(ObserverHandle observer, EntityHandle entity, Zone oldZone, Zone newZone, long version)
    {
        Observer = observer;
        Entity = entity;
        OldZone = oldZone;
        NewZone = newZone;
        Version = version;
    }

    /// <summary>接收本事件的观察者。</summary>
    public ObserverHandle Observer { get; init; }

    /// <summary>发生区带净转换的实体句柄。</summary>
    public EntityHandle Entity { get; init; }

    /// <summary>转换前粗区带。</summary>
    public Zone OldZone { get; init; }

    /// <summary>转换后粗区带。</summary>
    public Zone NewZone { get; init; }

    /// <summary>产生本事件的已发布版本。</summary>
    public long Version { get; init; }

    /// <summary>按属性顺序解构事件副本，供模式匹配与值读取使用。</summary>
    public void Deconstruct(
        out ObserverHandle observer,
        out EntityHandle entity,
        out Zone oldZone,
        out Zone newZone,
        out long version)
    {
        observer = Observer;
        entity = Entity;
        oldZone = OldZone;
        newZone = NewZone;
        version = Version;
    }
}
