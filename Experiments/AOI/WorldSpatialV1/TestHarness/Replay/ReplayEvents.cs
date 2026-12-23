using System;
using WorldSpatial.V1.Contracts;

namespace WorldSpatial.V1.TestHarness.Replay;

/// <summary>回放帧类别；首帧、普通、集中续签与真实同刻到期分别可核对。</summary>
public enum ReplayFrameKind
{
    First,
    Normal,
    ConcentratedRenewal,
    SameTickExpiry
}

/// <summary>不可变输入流中的事件种类。</summary>
public enum ReplayEventKind
{
    Motion,
    Teleport,
    Death,
    Spawn,
    ObserverUpdate
}

/// <summary>粗格坐标；属于回放夹具，不作为产品桶键。</summary>
public readonly record struct ReplayCell
{
    public ReplayCell(int cellX, int cellZ)
    {
        X = cellX;
        Z = cellZ;
    }

    public int X { get; init; }

    public int Z { get; init; }
}

/// <summary>初始实体：合法句柄、正业务标识、有限坐标与有效体型。</summary>
public readonly record struct ReplayEntitySeed
{
    public ReplayEntitySeed(EntityHandle handle, long businessId, Position position, ShapeConfig shape)
    {
        Handle = handle;
        BusinessId = businessId;
        Position = position;
        Shape = shape;
    }

    public EntityHandle Handle { get; init; }

    public long BusinessId { get; init; }

    public Position Position { get; init; }

    public ShapeConfig Shape { get; init; }
}

/// <summary>初始观察者及独立粗视域。</summary>
public readonly record struct ReplayObserverSeed
{
    public ReplayObserverSeed(ObserverHandle handle, ViewSpec view)
    {
        Handle = handle;
        View = view;
    }

    public ObserverHandle Handle { get; init; }

    public ViewSpec View { get; init; }
}

/// <summary>带逻辑时刻和同刻顺序的不可变输入事件；无效组合由脚本构建器拒绝。</summary>
public readonly record struct ReplayEvent
{
    public long Tick { get; init; }
    public int Sequence { get; init; }
    public ReplayEventKind Kind { get; init; }
    public EntityHandle Entity { get; init; }
    public long BusinessId { get; init; }
    public Position Target { get; init; }
    public double SpeedPerSecond { get; init; }
    public long ValidUntilTick { get; init; }
    public ShapeConfig Shape { get; init; }
    public ObserverHandle Observer { get; init; }
    public ViewSpec View { get; init; }
}
