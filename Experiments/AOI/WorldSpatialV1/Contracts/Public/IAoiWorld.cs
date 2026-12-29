using System;

namespace WorldSpatial.V1.Contracts;

/// <summary>业务提交真实实体状态的窄入口，不包含预测、运动计划、显式格覆盖或观察者管理。</summary>
public interface IAoiEntityStateInput
{
    EntityHandle Create(long entityId, Position initialPosition, ShapeConfig shape);
    WriteStatus Remove(EntityHandle handle);
    WriteStatus SetPosition(EntityHandle handle, Position position);
    WriteStatus SetOrientation(EntityHandle handle, Rotation orientation);
    WriteStatus SetShape(EntityHandle handle, ShapeConfig shape);
}

/// <summary>点流世界的可选玩家输入。业务在 Tick 前提交权威玩家位置，未提交时沿用已发布格，null 解除。</summary>
public interface IAoiPlayerPositionInput
{
    WriteStatus SetPlayerPosition(Position? position);
}

// Single-writer. Inputs stage; queries read only the last committed version. No Unity/worker/timer ownership.
/// <summary>非引擎依赖的单线程外部契约；独立输入、查询与发布。</summary>
public interface IAoiWorld
{
    WorldSession Owner { get; }
    long PublishedVersion { get; }
    long TicksPerSecond { get; }
    WriteStatus ImportStatic(IStaticSceneData package);
    WriteStatus UnloadStatic(long sceneId);
    EntityHandle Create(long entityId, Position initialPosition, ShapeConfig shape);
    WriteStatus Remove(EntityHandle handle);
    WriteStatus SetPosition(EntityHandle handle, Position position);
    /// <summary>提交有效刚体朝向；同一版本姿态和体型一并可见，偏心体旋转不得沿用过时覆盖证明。</summary>
    WriteStatus SetOrientation(EntityHandle handle, Rotation orientation);
    WriteStatus SetShape(EntityHandle handle, ShapeConfig shape);
    WriteStatus SetMotion(EntityHandle handle, MotionPlan plan);
    WriteStatus InvalidateMotion(EntityHandle handle);
    bool TryFindById(long entityId, out EntityHandle handle);
    ObserverHandle RegisterObserver(ViewSpec view);
    WriteStatus UpdateObserver(ObserverHandle observer, ViewSpec view);
    WriteStatus RemoveObserver(ObserverHandle observer);
    Zone GetState(ObserverHandle observer, EntityHandle entity);
    ReadCount GetVisible(ObserverHandle observer, Span<EntityHandle> destination);
    ReadCount GetPreload(ObserverHandle observer, Span<EntityHandle> destination);
    event NetZoneBatch? Changed;
    TickStatus Tick(long nowTick);
    void AbortPending();
}
