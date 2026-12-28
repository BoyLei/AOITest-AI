namespace WorldSpatial.V1.Presentation;

/// <summary>只读区带事件消费者；只接收净转换值副本，不回写空间登记或反向订阅服务器。</summary>
public interface IZoneTransitionConsumer
{
    /// <summary>同步接收一条净转换值副本；消费者可保留副本，不依赖边界或世界的借用缓冲。</summary>
    void OnZoneChanged(ZoneTransition transition);
}
