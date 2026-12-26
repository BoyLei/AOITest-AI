using System;
using WorldSpatial.V1.StaticIndex;

namespace WorldSpatial.V1.Contracts
{
    /// <summary>
    /// 同一次成功提交中，一个静态实体对指定观察者的净区带变化。
    /// </summary>
    public readonly record struct StaticZoneChange
    {
        public StaticKey Key { get; }
        public Zone Old { get; }
        public Zone New { get; }

        public StaticZoneChange(StaticKey key, Zone oldZone, Zone newZone)
        {
            Key = key;
            Old = oldZone;
            New = newZone;
        }
    }

    /// <summary>
    /// 成功提交后单次非空静态差量通知；版本为世界公共发布版本。
    /// 只读借用区间仅在当前订阅调用期间有效，跨期使用须自行复制。
    /// </summary>
    public delegate void StaticZoneBatch(
        ObserverHandle observer, long version, ReadOnlySpan<StaticZoneChange> changes);
}
