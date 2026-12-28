namespace WorldSpatial.V1.Presentation
{
    /// <summary>接收静态实体净区带变化值副本的单向消费者，不接管世界或资源。</summary>
    public interface IStaticZoneTransitionConsumer
    {
        /// <summary>同步接收一条独立值副本；消费者可以保留该值。</summary>
        void OnZoneChanged(StaticZoneTransition transition);
    }
}
