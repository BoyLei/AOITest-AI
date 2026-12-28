using System.Collections.Generic;
using System.Collections.ObjectModel;

namespace WorldSpatial.V1.Presentation;

/// <summary>无 GameObject、无资源、无世界依赖的记录型消费者；按到达顺序保存事件副本。</summary>
public sealed class ZoneTransitionRecorder : IZoneTransitionConsumer
{
    private readonly List<ZoneTransition> transitions = new();
    private readonly ReadOnlyCollection<ZoneTransition> view;

    /// <summary>创建空记录端；不订阅任何外部服务。</summary>
    public ZoneTransitionRecorder()
    {
        view = transitions.AsReadOnly();
    }

    /// <summary>已记录的净转换数量。</summary>
    public int Count => transitions.Count;

    /// <summary>只读事件视图；外部不能借它改写记录或反向影响边界。</summary>
    public IReadOnlyList<ZoneTransition> Transitions => view;

    /// <summary>追加一条事件值副本；不访问资源、世界登记或订阅入口。</summary>
    public void OnZoneChanged(ZoneTransition transition)
    {
        transitions.Add(transition);
    }
}
