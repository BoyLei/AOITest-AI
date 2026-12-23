using System;
using System.Collections.Generic;
using WorldSpatial.V1.Contracts;
using WorldSpatial.V1.Ports;

namespace WorldSpatial.V1.Publication;

/// <summary>单写者的稀疏格成员集合；每格按完整实体身份去重，空格不保留。不保证成员顺序。</summary>
public sealed class MembershipBuckets : ICellMembershipStore
{
    private readonly Dictionary<CellKey, HashSet<EntityHandle>> buckets = new();

    public void Add(CellKey cell, EntityHandle entity)
    {
        if (!buckets.TryGetValue(cell, out HashSet<EntityHandle>? members))
        {
            members = new HashSet<EntityHandle>();
            buckets.Add(cell, members);
        }
        members.Add(entity);
    }

    public void Remove(CellKey cell, EntityHandle entity)
    {
        if (buckets.TryGetValue(cell, out HashSet<EntityHandle>? members))
        {
            members.Remove(entity);
            if (members.Count == 0)
            {
                buckets.Remove(cell);
            }
        }
    }

    public bool Contains(CellKey cell, EntityHandle entity)
    {
        return buckets.TryGetValue(cell, out HashSet<EntityHandle>? members) && members.Contains(entity);
    }

    public int Count(CellKey cell)
    {
        return buckets.TryGetValue(cell, out HashSet<EntityHandle>? members) ? members.Count : 0;
    }

    public int CopyMembers(CellKey cell, Span<EntityHandle> destination)
    {
        if (!buckets.TryGetValue(cell, out HashSet<EntityHandle>? members))
        {
            return 0;
        }
        int written = 0;
        foreach (EntityHandle entity in members)
        {
            if (written >= destination.Length)
            {
                break;
            }
            destination[written++] = entity;
        }
        return written;
    }
}
