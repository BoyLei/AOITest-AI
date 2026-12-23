using System;
using System.Collections.Generic;
using WorldSpatial.V1.Contracts;

namespace WorldSpatial.V1.Presentation;

/// <summary>
/// 把已提交的观察者净区带批次单向转换为只读消费者事件的边界。
/// 只保存各观察者的已交付版本水位；不持有世界、观察者登记、资源或订阅入口。
/// </summary>
public sealed class ZonePresentationBoundary
{
    private readonly IZoneTransitionConsumer consumer;
    private readonly Dictionary<ObserverHandle, long> lastVersions = new();

    /// <summary>绑定只读消费者；空消费者视为调用方契约错误。</summary>
    public ZonePresentationBoundary(IZoneTransitionConsumer consumer)
    {
        this.consumer = consumer ?? throw new ArgumentNullException(nameof(consumer));
    }

    /// <summary>
    /// 接收与 NetZoneBatch 同形的已发布净批次；可直接作为世界 Changed 的处理器。
    /// 每个观察者只接受严格更高的版本，重复或更旧版本整批忽略；版本可跳号。
    /// 批次先整体校验，非法观察者、实体、跨世界句柄、未知区带或负版本抛异常且不交付、不记版本。
    /// 校验通过后先记版本再按原顺序同步交付每条 OldZone != NewZone 的独立值副本；
    /// 输入跨度只在本次调用借用。消费者异常原样传播，本批已交付项不回滚，重放不会补发。
    /// 单线程使用；本方法只输出事件，不创建资源，也不回写任何空间状态。
    /// </summary>
    public void OnZoneBatch(ObserverHandle observer, long version, ReadOnlySpan<ZoneChange> changes)
    {
        if (!IsValid(observer))
        {
            throw new ArgumentException("Observer identity is invalid.", nameof(observer));
        }
        if (version < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(version));
        }
        if (lastVersions.TryGetValue(observer, out long last) && version <= last)
        {
            return;
        }
        for (int i = 0; i < changes.Length; i++)
        {
            ZoneChange change = changes[i];
            if (!IsValid(change.Entity) || change.Entity.Owner != observer.Owner)
            {
                throw new ArgumentException("Entity handle is invalid for the observer scope.", nameof(changes));
            }
            if (!IsKnownZone(change.Old) || !IsKnownZone(change.New))
            {
                throw new ArgumentException("Zone value is invalid.", nameof(changes));
            }
        }
        lastVersions[observer] = version;
        for (int i = 0; i < changes.Length; i++)
        {
            ZoneChange change = changes[i];
            if (change.Old == change.New)
            {
                continue;
            }
            consumer.OnZoneChanged(new ZoneTransition(observer, change.Entity, change.Old, change.New, version));
        }
    }

    private static bool IsValid(ObserverHandle observer)
    {
        return observer != default
            && observer.Owner.WorldId > 0
            && observer.Owner.SessionId > 0
            && observer.Slot >= 0
            && observer.Generation > 0;
    }

    private static bool IsValid(EntityHandle entity)
    {
        return entity != default
            && entity.Owner.WorldId > 0
            && entity.Owner.SessionId > 0
            && entity.Slot >= 0
            && entity.Generation > 0;
    }

    private static bool IsKnownZone(Zone zone)
    {
        return zone == Zone.NotFound
            || zone == Zone.Hidden
            || zone == Zone.Preload
            || zone == Zone.Visible;
    }
}
