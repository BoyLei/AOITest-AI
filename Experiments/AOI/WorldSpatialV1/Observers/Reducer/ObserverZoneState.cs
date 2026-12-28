using System;
using WorldSpatial.V1.Contracts;

namespace WorldSpatial.V1.Observers.Reducer;

/// <summary>观察者×稳定实体的批末或已发布局部命中计数与粗区带。</summary>
public readonly record struct ObserverZoneState
{
    /// <summary>保存有效句柄和非负命中计数；计数来自互斥 V/U 有效关系。</summary>
    public ObserverZoneState(ObserverHandle observer, EntityHandle entity, int visibleHits, int preloadHits)
    {
        if (visibleHits < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(visibleHits));
        }
        if (preloadHits < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(preloadHits));
        }
        Observer = observer;
        Entity = entity;
        VisibleHits = visibleHits;
        PreloadHits = preloadHits;
    }

    /// <summary>拥有此局部状态的独立观察者。</summary>
    public ObserverHandle Observer { get; }

    /// <summary>稳定实体身份，含世界/会话、槽号与世代。</summary>
    public EntityHandle Entity { get; }

    /// <summary>本观察者可见格内的有效命中数，绝不借用其他观察者结果。</summary>
    public int VisibleHits { get; }

    /// <summary>本观察者仅预加载格内的有效命中数，不含可见格重复计数。</summary>
    public int PreloadHits { get; }

    /// <summary>三态互斥且 Visible 优先；仅描述粗区带，不读写全局可见位。</summary>
    public Zone Band
    {
        get
        {
            if (VisibleHits > 0)
            {
                return Zone.Visible;
            }
            return PreloadHits > 0 ? Zone.Preload : Zone.Hidden;
        }
    }
}
