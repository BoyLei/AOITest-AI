using System;
using System.Collections.Generic;
using WorldSpatial.V1.Contracts;
using WorldSpatial.V1.StaticIndex;

namespace WorldSpatial.V1.Presentation
{
    /// <summary>把静态净区带批次转换为 typed 消费事件，不持有世界、动态句柄或资源对象。</summary>
    public sealed class StaticZonePresentationBoundary
    {
        private readonly IStaticZoneTransitionConsumer consumer;
        private readonly Dictionary<ObserverHandle, long> lastVersions = new();

        public StaticZonePresentationBoundary(IStaticZoneTransitionConsumer consumer)
        {
            this.consumer = consumer ?? throw new ArgumentNullException(nameof(consumer));
        }

        /// <summary>
        /// 接收一批已发布变化，先验证整个批次，再按输入顺序交付非同区的独立值副本。
        /// 输入跨度在同步调用期间借用，调用方须保持它不变；消费者可以保留输出值。
        /// 非法输入整批拒绝；消费者自身异常原样传播，不回滚已交付项。
        /// 每观察者的本流水位独立，重复或更旧的版本整批忽略；完成校验后先记水位，
        /// 再交付各值。消费者异常不回拨水位，不补发。
        /// </summary>
        public void OnZoneBatch(ObserverHandle observer, long version, ReadOnlySpan<StaticZoneChange> changes)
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
                StaticZoneChange change = changes[i];
                if (!IsValid(change.Key, observer.Owner))
                {
                    throw new ArgumentException("Static key is invalid for the observer scope.", nameof(changes));
                }

                if (!IsKnownZone(change.Old) || !IsKnownZone(change.New))
                {
                    throw new ArgumentException("Zone value is invalid.", nameof(changes));
                }
            }

            lastVersions[observer] = version;
            for (int i = 0; i < changes.Length; i++)
            {
                StaticZoneChange change = changes[i];
                if (change.Old != change.New)
                {
                    consumer.OnZoneChanged(new StaticZoneTransition(observer, change.Key, change.Old, change.New, version));
                }
            }
        }

        private static bool IsValid(ObserverHandle observer)
        {
            return observer.Owner.WorldId > 0
                && observer.Owner.SessionId > 0
                && observer.Slot >= 0
                && observer.Generation > 0;
        }

        private static bool IsValid(StaticKey key, WorldSession owner)
        {
            return key.Owner == owner && key.SceneEpoch > 0;
        }

        private static bool IsKnownZone(Zone zone)
        {
            return zone == Zone.NotFound
                || zone == Zone.Hidden
                || zone == Zone.Preload
                || zone == Zone.Visible;
        }
    }
}
