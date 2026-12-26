using System;
using WorldSpatial.V1.Contracts;

namespace WorldSpatial.StaticV2.Independent.C02
{
    /// <summary>对原有动态公共接口的仅编译消费者；不生成或调用一个假的世界。</summary>
    internal static class LegacyDynamic
    {
        internal static void Compile(IAoiWorld world, long id, EntityHandle entity, ObserverHandle observer,
            Position position, ShapeConfig shape, Rotation orientation, MotionPlan plan, ViewSpec view,
            IStaticSceneData package, Span<EntityHandle> destination, NetZoneBatch callback)
        {
            WorldSession owner = world.Owner;
            long version = world.PublishedVersion;
            long ticksPerSecond = world.TicksPerSecond;
            WriteStatus imported = world.ImportStatic(package);
            WriteStatus unloaded = world.UnloadStatic(id);
            EntityHandle created = world.Create(id, position, shape);
            WriteStatus removed = world.Remove(entity);
            WriteStatus moved = world.SetPosition(entity, position);
            WriteStatus turned = world.SetOrientation(entity, orientation);
            WriteStatus shaped = world.SetShape(entity, shape);
            WriteStatus motion = world.SetMotion(entity, plan);
            WriteStatus invalidated = world.InvalidateMotion(entity);
            bool found = world.TryFindById(id, out EntityHandle actual);
            ObserverHandle registered = world.RegisterObserver(view);
            WriteStatus updated = world.UpdateObserver(observer, view);
            WriteStatus removedObserver = world.RemoveObserver(observer);
            Zone state = world.GetState(observer, entity);
            ReadCount visible = world.GetVisible(observer, destination);
            ReadCount preload = world.GetPreload(observer, destination);
            world.Changed += callback;
            world.Changed -= callback;
            TickStatus tick = world.Tick(0);
            world.AbortPending();
            _ = (owner, version, ticksPerSecond, imported, unloaded, created, removed, moved,
                turned, shaped, motion, invalidated, found, actual, registered,
                updated, removedObserver, state, visible, preload, tick);
        }
    }
}
