using System;

namespace WorldSpatial.V1.Contracts;

// A host supplies positive, non-reused world/session tokens. Both are checked, not hashed into an identity.
/// <summary>隔离一个宿主世界的单次有效会话。</summary>
public readonly record struct WorldSession(long WorldId, long SessionId);
/// <summary>稳定动态实体身份，不随紧凑行尾交换而变化。</summary>
public readonly record struct EntityHandle(WorldSession Owner, int Slot, long Generation);
/// <summary>独立观察者身份，与被观察对象不互转。</summary>
public readonly record struct ObserverHandle(WorldSession Owner, int Slot, long Generation);
/// <summary>真实的世界坐标或显式注明的向量。</summary>
public readonly record struct Position(double X, double Y, double Z);
/// <summary>世界空间刚体姿态的单位四元数；新实体默认使用 Identity 而非零四元数。</summary>
public readonly record struct Rotation(double X, double Y, double Z, double W)
{
    public static Rotation Identity => new(0, 0, 0, 1);
}
/// <summary>运动信息是瞬时样本还是宿主承诺的整段恒速直线。</summary>
public enum MotionTrust
{
    InstantaneousOnly,
    GuaranteedLinear
}
/// <summary>动态基础体型原语。</summary>
public enum ShapeKind
{
    Box,
    Sphere,
    Capsule
}
// Shape is local to the entity; full size for Box, radius/total height for Capsule, radius for Sphere.
/// <summary>只在初次注册或形状实际变化时输入的体型。</summary>
public readonly record struct ShapeConfig(ShapeKind Kind, Position LocalCenter, Position Size, double Radius, double Height);
/// <summary>有明确有效期和版本的连续表现运动计划。</summary>
public readonly record struct MotionPlan(Position VelocityPerSecond, long ValidUntilTick, long Revision, MotionTrust Trust = MotionTrust.InstantaneousOnly);
// Rectangular world-space XZ regions, closed bounds; preload contains visible; the rings are disjoint internally.
/// <summary>世界 XZ 平面的粗关注矩形。</summary>
public readonly record struct ViewRect(double MinX, double MinZ, double MaxX, double MaxZ);
/// <summary>外部区域对一个格子的相交分类。</summary>
public enum RegionCellRelation
{
    Outside,
    Boundary,
    Inside
}
// Optional immutable region classifier, for non-rectangular coarse footprints. It must not mutate or publish the world.
/// <summary>只读的非矩形视域描述。</summary>
public interface IViewFootprint
{
    long Version { get; } RegionCellRelation ClassifyCell(ViewRect cell);
}
/// <summary>互相嵌套的可见和预载视域；区带输出互斥。</summary>
public readonly record struct ViewSpec(ViewRect Visible, ViewRect Preload, IViewFootprint? VisibleFootprint = null, IViewFootprint? PreloadFootprint = null);
/// <summary>某观察者在已发布版本下看到的粗状态。</summary>
public enum Zone
{
    NotFound,
    Hidden,
    Preload,
    Visible
}
/// <summary>本次输入是否进入待提交批。</summary>
public enum WriteStatus
{
    Queued,
    InvalidHandle,
    InvalidInput,
    Conflict
}
/// <summary>宿主本次推进时钟与发布的结果。</summary>
public enum TickStatus
{
    Published,
    Unchanged,
    Backwards,
    Reentrant
}
/// <summary>批量只读请求完成情况。</summary>
public enum ReadStatus
{
    Complete,
    InsufficientCapacity,
    InvalidObserver
}
/// <summary>携带实际写入数、所需容量和已发布版本的结果。</summary>
public readonly record struct ReadCount(ReadStatus Status, int Required, int Written, long Version);
/// <summary>按实体一批合并后的区带变化。</summary>
public readonly record struct ZoneChange(EntityHandle Entity, Zone Old, Zone New);
/// <summary>提交后给单观察者一次只读批通知。</summary>
public delegate void NetZoneBatch(ObserverHandle observer, long version, ReadOnlySpan<ZoneChange> changes);
// The package is application-owned, immutable during import, and must supply actual shape and spatial data.
// Static member keys are baked coordinates, not dynamic G, not implementation buckets; permit L/hole shapes.
/// <summary>场景预烘焙占格坐标，不是运行时桶索引。</summary>
public readonly record struct BakedCell(int X, int Z);
/// <summary>包内对象及其保守粗几何。</summary>
public readonly record struct StaticEntity(long LocalId, Position WorldPosition, ShapeConfig BroadGeometry);
// Package retains original shapes as well as each deduplicated baked cell list. Triangle indices refer to world-space vertices;
// an analytic shape instead uses BroadGeometry only when it is that primitive's actual geometry.
/// <summary>提供原始静态几何与实际烘焙占格的不可变场景数据。</summary>
public interface IStaticSceneData
{
    long SceneId { get; }
    int Count { get; }
    StaticEntity At(int index);
    ReadOnlySpan<BakedCell> OccupiedCells(int index);
    ReadOnlySpan<Position> OriginalVertices(int index);
    ReadOnlySpan<int> OriginalTriangles(int index);
}
