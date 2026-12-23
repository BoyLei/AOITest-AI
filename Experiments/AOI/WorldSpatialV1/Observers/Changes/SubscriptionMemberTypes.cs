using System;
using System.Collections.Generic;
using WorldSpatial.V1.Contracts;
using WorldSpatial.V1.ObserverSubscriptions;
using WorldSpatial.V1.Ports;

namespace WorldSpatial.V1.ObserverChanges;

/// <summary>观察者订阅格的区带：可见或仅预载。</summary>
public enum MemberBand
{
    Visible,
    PreloadOnly
}

/// <summary>单观察者本地成员流的产生原因：首订快照、版本差量或漏版局部重建。</summary>
public enum MemberFlowKind
{
    Snapshot,
    Delta,
    Rebuild
}

/// <summary>成员分发操作结果；Applied/Unchanged 为成功，其余为拒绝且不改变状态。</summary>
public enum MemberDispatchStatus
{
    Applied,
    Unchanged,
    Reentrant,
    InvalidObserver,
    InvalidInput,
    VersionMismatch,
    SnapshotStale,
    Conflict
}

/// <summary>单格在某一发布批的净成员增删；构造时复制输入身份，同一实体同时出现在两集合时按差量抵消。</summary>
public sealed class CellMemberDelta
{
    private readonly EntityHandle[] added;
    private readonly EntityHandle[] removed;

    public CellMemberDelta(CellKey cell, ReadOnlySpan<EntityHandle> added, ReadOnlySpan<EntityHandle> removed)
    {
        Cell = cell;
        this.added = added.ToArray();
        this.removed = removed.ToArray();
    }

    public CellKey Cell { get; }
    public ReadOnlySpan<EntityHandle> Added => added;
    public ReadOnlySpan<EntityHandle> Removed => removed;
}

/// <summary>按格读取发布版本一致成员快照的只读入口；只读取指定格，不扫描世界。</summary>
public interface ICellSnapshotSource
{
    /// <summary>当前可读一致快照的发布版本。</summary>
    long Version { get; }

    /// <summary>写入该格在本快照版本的完整成员；调用前 destination 已清空，只读不修改世界。</summary>
    void ReadCell(CellKey cell, List<EntityHandle> destination);
}

/// <summary>观察者本地一条格成员关系：格、稳定身份及所在订阅区带。</summary>
public readonly struct LocalMemberRelation : IEquatable<LocalMemberRelation>
{
    public LocalMemberRelation(CellKey cell, EntityHandle entity, MemberBand band)
    {
        Cell = cell;
        Entity = entity;
        Band = band;
    }

    public CellKey Cell { get; }
    public EntityHandle Entity { get; }
    public MemberBand Band { get; }

    public bool Equals(LocalMemberRelation other)
    {
        return Cell == other.Cell && Entity == other.Entity && Band == other.Band;
    }

    public override bool Equals(object? obj)
    {
        return obj is LocalMemberRelation other && Equals(other);
    }

    public override int GetHashCode()
    {
        return HashCode.Combine(Cell, Entity, Band);
    }
}

/// <summary>发给单个观察者的一条净本地成员变化；同一批内同一格/身份/区带不会重复。</summary>
public readonly struct ObserverMemberChange
{
    public ObserverMemberChange(CellKey cell, EntityHandle entity, MemberBand band, bool added)
    {
        Cell = cell;
        Entity = entity;
        Band = band;
        Added = added;
    }

    public CellKey Cell { get; }
    public EntityHandle Entity { get; }
    public MemberBand Band { get; }
    public bool Added { get; }
}

/// <summary>观察者本地成员关系的不可变只读快照，用于核对计数与区带归属。</summary>
public sealed class ObserverLocalSnapshot
{
    internal ObserverLocalSnapshot(long version, IReadOnlyList<CellKey> visibleCells, IReadOnlyList<CellKey> preloadOnlyCells,
        IReadOnlyList<LocalMemberRelation> members)
    {
        Version = version;
        VisibleCells = visibleCells;
        PreloadOnlyCells = preloadOnlyCells;
        Members = members;
    }

    public long Version { get; }
    public IReadOnlyList<CellKey> VisibleCells { get; }
    public IReadOnlyList<CellKey> PreloadOnlyCells { get; }
    public IReadOnlyList<LocalMemberRelation> Members { get; }

    public bool Contains(CellKey cell, EntityHandle entity, MemberBand band)
    {
        foreach (LocalMemberRelation relation in Members)
        {
            if (relation.Cell == cell && relation.Entity == entity && relation.Band == band)
            {
                return true;
            }
        }
        return false;
    }

    public int CountMembers(CellKey cell, MemberBand band)
    {
        int count = 0;
        foreach (LocalMemberRelation relation in Members)
        {
            if (relation.Cell == cell && relation.Band == band)
            {
                count++;
            }
        }
        return count;
    }
}

/// <summary>同一发布版本内要合并的观察者订阅变化；已注册为更新订阅差，未注册为首订快照。</summary>
public readonly struct ObserverSubscriptionUpdate
{
    public ObserverSubscriptionUpdate(ObserverHandle observer, SubscriptionCellSet cells, SubscriptionDiff? diff = null)
    {
        Observer = observer;
        Cells = cells;
        Diff = diff;
    }

    public ObserverHandle Observer { get; }
    public SubscriptionCellSet? Cells { get; }
    public SubscriptionDiff? Diff { get; }
}

/// <summary>单观察者一次净本地成员流回调；变化数组仅在本次调用有效。</summary>
public delegate void ObserverMemberFlowHandler(ObserverHandle observer, long version, MemberFlowKind kind,
    ReadOnlySpan<ObserverMemberChange> changes);
