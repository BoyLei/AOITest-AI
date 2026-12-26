using WorldSpatial.V1.Contracts;
using WorldSpatial.V1.StaticIndex;

namespace WorldSpatial.V1.Presentation
{
    /// <summary>一次静态实体净区带变化的独立只读值副本，可在通知返回后保留。</summary>
    public readonly record struct StaticZoneTransition
    {
        public StaticZoneTransition(ObserverHandle observer, StaticKey key, Zone oldZone, Zone newZone, long version)
        {
            Observer = observer;
            Key = key;
            OldZone = oldZone;
            NewZone = newZone;
            Version = version;
        }

        /// <summary>本次转换所属的完整观察者身份。</summary>
        public ObserverHandle Observer { get; }

        /// <summary>完整静态实体身份，不转换为动态句柄。</summary>
        public StaticKey Key { get; }

        /// <summary>转换前的粗区带。</summary>
        public Zone OldZone { get; }

        /// <summary>转换后的粗区带。</summary>
        public Zone NewZone { get; }

        /// <summary>该净变化所属的公共发布版本。</summary>
        public long Version { get; }
    }
}
