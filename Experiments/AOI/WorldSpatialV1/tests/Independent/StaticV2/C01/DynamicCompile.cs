using System;
using WorldSpatial.V1.Contracts;

namespace WorldSpatial.StaticV2.Independent.C01;

/// <summary>旧动态消费者原签名编译证明；从不实例化或调用测试假世界。</summary>
internal static class DynamicCompile
{
    internal static void CompileAllOriginalCalls(IAoiWorld world, IStaticSceneData package,
        ObserverHandle observer, EntityHandle entity, Span<EntityHandle> buffer, NetZoneBatch callback,
        ShapeConfig shape, MotionPlan plan)
    {
        WorldSession owner = world.Owner;
        long version = world.PublishedVersion;
        long tps = world.TicksPerSecond;
        WriteStatus imported = world.ImportStatic(package);
        WriteStatus unloaded = world.UnloadStatic(package.SceneId);
        EntityHandle created = world.Create(1, default, shape);
        WriteStatus removed = world.Remove(entity);
        WriteStatus position = world.SetPosition(entity, default);
        WriteStatus orientation = world.SetOrientation(entity, Rotation.Identity);
        WriteStatus resized = world.SetShape(entity, shape);
        WriteStatus planned = world.SetMotion(entity, plan);
        WriteStatus invalidated = world.InvalidateMotion(entity);
        bool found = world.TryFindById(1, out EntityHandle foundEntity);
        ObserverHandle registered = world.RegisterObserver(default);
        WriteStatus updated = world.UpdateObserver(observer, default);
        WriteStatus observerRemoved = world.RemoveObserver(observer);
        Zone zone = world.GetState(observer, entity);
        ReadCount visible = world.GetVisible(observer, buffer);
        ReadCount preload = world.GetPreload(observer, buffer);
        world.Changed += callback;
        world.Changed -= callback;
        TickStatus tick = world.Tick(version);
        world.AbortPending();
        _ = (owner, tps, imported, unloaded, created, removed, position, orientation, resized, planned,
            invalidated, found, foundEntity, registered, updated, observerRemoved, zone, visible, preload, tick);
    }
}
