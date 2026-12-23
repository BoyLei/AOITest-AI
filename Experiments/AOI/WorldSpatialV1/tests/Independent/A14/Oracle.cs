using System;
using System.Collections.Generic;
using WorldSpatial.V1.Contracts;
using WorldSpatial.V1.ObserverChanges;
using WorldSpatial.V1.Ports;

namespace Independent.A14;

/// <summary>独立真值集合中的一条观察者局部成员关系：格、稳定身份与区带。</summary>
internal readonly struct Relation : IEquatable<Relation>
{
    public Relation(CellKey cell, EntityHandle entity, MemberBand band)
    {
        Cell = cell;
        Entity = entity;
        Band = band;
    }

    public CellKey Cell { get; }

    public EntityHandle Entity { get; }

    public MemberBand Band { get; }

    public bool Equals(Relation other)
    {
        return Cell == other.Cell && Entity == other.Entity && Band == other.Band;
    }

    public override bool Equals(object? obj)
    {
        return obj is Relation other && Equals(other);
    }

    public override int GetHashCode()
    {
        return HashCode.Combine(Cell, Entity, Band);
    }
}

/// <summary>测试侧独立的发布批净格成员增删输入，不依赖产品归一化实现。</summary>
internal readonly struct TruthDelta
{
    public TruthDelta(CellKey cell, EntityHandle[] added, EntityHandle[] removed)
    {
        Cell = cell;
        Added = added;
        Removed = removed;
    }

    public CellKey Cell { get; }

    public EntityHandle[] Added { get; }

    public EntityHandle[] Removed { get; }
}

/// <summary>独立世界成员真值：按格维护实体集合，按集合语义推进发布版本并推导观察者局部关系。</summary>
internal sealed class WorldTruth
{
    private readonly WorldSession owner;
    private readonly Dictionary<CellKey, HashSet<EntityHandle>> cells = new();

    public WorldTruth(WorldSession owner, long version)
    {
        this.owner = owner;
        Version = version;
    }

    public long Version { get; private set; }

    public void SetCell(CellKey cell, params EntityHandle[] members)
    {
        cells[cell] = new HashSet<EntityHandle>(members);
    }

    public void Advance(long version, IReadOnlyList<TruthDelta> deltas)
    {
        Dictionary<CellKey, CellNet> net = new();
        foreach (TruthDelta delta in deltas)
        {
            if (!net.TryGetValue(delta.Cell, out CellNet? change))
            {
                change = new CellNet();
                net.Add(delta.Cell, change);
            }
            foreach (EntityHandle entity in delta.Removed)
            {
                if (!change.Added.Remove(entity))
                {
                    change.Removed.Add(entity);
                }
            }
            foreach (EntityHandle entity in delta.Added)
            {
                if (!change.Removed.Remove(entity))
                {
                    change.Added.Add(entity);
                }
            }
        }
        foreach (KeyValuePair<CellKey, CellNet> pair in net)
        {
            if (!cells.TryGetValue(pair.Key, out HashSet<EntityHandle>? members))
            {
                members = new HashSet<EntityHandle>();
                cells.Add(pair.Key, members);
            }
            foreach (EntityHandle entity in pair.Value.Removed)
            {
                members.Remove(entity);
            }
            foreach (EntityHandle entity in pair.Value.Added)
            {
                members.Add(entity);
            }
        }
        Version = version;
    }

    public IReadOnlyCollection<EntityHandle> Members(CellKey cell)
    {
        return cells.TryGetValue(cell, out HashSet<EntityHandle>? members)
            ? new List<EntityHandle>(members)
            : Array.Empty<EntityHandle>();
    }

    public IReadOnlyDictionary<CellKey, IReadOnlyCollection<EntityHandle>> ExportCells()
    {
        Dictionary<CellKey, IReadOnlyCollection<EntityHandle>> copy = new();
        foreach (KeyValuePair<CellKey, HashSet<EntityHandle>> pair in cells)
        {
            copy.Add(pair.Key, new List<EntityHandle>(pair.Value));
        }
        return copy;
    }

    public void LoadInto(CountingSnapshotSource source)
    {
        source.Load(this);
    }

    public HashSet<Relation> Relations(IEnumerable<CellKey> visible, IEnumerable<CellKey> preload)
    {
        HashSet<Relation> result = new();
        foreach (CellKey cell in visible)
        {
            foreach (EntityHandle entity in Members(cell))
            {
                result.Add(new Relation(cell, entity, MemberBand.Visible));
            }
        }
        foreach (CellKey cell in preload)
        {
            foreach (EntityHandle entity in Members(cell))
            {
                result.Add(new Relation(cell, entity, MemberBand.PreloadOnly));
            }
        }
        return result;
    }

    public WorldSession Owner => owner;

    /// <summary>单格净增删集合，按集合语义抵消同批往返。</summary>
    private sealed class CellNet
    {
        public HashSet<EntityHandle> Added { get; } = new();

        public HashSet<EntityHandle> Removed { get; } = new();
    }
}

/// <summary>测试侧观察者预期状态：订阅格、版本及由观察到的回调累计的成员关系。</summary>
internal sealed class ObserverTruth
{
    public ObserverTruth(long version, IEnumerable<CellKey> visible, IEnumerable<CellKey> preload)
    {
        Version = version;
        Visible = new HashSet<CellKey>(visible);
        Preload = new HashSet<CellKey>(preload);
    }

    public long Version { get; set; }

    public HashSet<CellKey> Visible { get; }

    public HashSet<CellKey> Preload { get; }

    public HashSet<Relation> Accumulator { get; } = new();
}
