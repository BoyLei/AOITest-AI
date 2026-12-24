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
#if C2_ATOMIC_TEST
        global::WorldSpatial.V1.Contracts.X07StructureDiagnostics.Count("Bucket.Read.A18AddOrCopy", 1);
#endif
        if (!buckets.TryGetValue(cell, out HashSet<EntityHandle>? members))
        {
            members = new HashSet<EntityHandle>();
            buckets.Add(cell, members);
        }
#if C2_ATOMIC_TEST
        if (members.Add(entity))
        {
            global::WorldSpatial.V1.Contracts.X07StructureDiagnostics.Count("Bucket.Write.A18", 1);
        }
#else
        members.Add(entity);
#endif
    }

    public void Remove(CellKey cell, EntityHandle entity)
    {
#if C2_ATOMIC_TEST
        global::WorldSpatial.V1.Contracts.X07StructureDiagnostics.Count("Bucket.Read.A18Remove", 1);
#endif
        if (buckets.TryGetValue(cell, out HashSet<EntityHandle>? members))
        {
#if C2_ATOMIC_TEST
            if (members.Remove(entity))
            {
                global::WorldSpatial.V1.Contracts.X07StructureDiagnostics.Count("Bucket.Write.A18", 1);
            }
#else
            members.Remove(entity);
#endif
            if (members.Count == 0)
            {
                buckets.Remove(cell);
            }
        }
    }

    public bool Contains(CellKey cell, EntityHandle entity)
    {
#if C2_ATOMIC_TEST
        global::WorldSpatial.V1.Contracts.X07StructureDiagnostics.Count("Bucket.Read.A18", 1);
#endif
        return buckets.TryGetValue(cell, out HashSet<EntityHandle>? members) && members.Contains(entity);
    }

    public int Count(CellKey cell)
    {
#if C2_ATOMIC_TEST
        global::WorldSpatial.V1.Contracts.X07StructureDiagnostics.Count("Bucket.Read.A18", 1);
#endif
        return buckets.TryGetValue(cell, out HashSet<EntityHandle>? members) ? members.Count : 0;
    }

    public int CopyMembers(CellKey cell, Span<EntityHandle> destination)
    {
#if C2_ATOMIC_TEST
        global::WorldSpatial.V1.Contracts.X07StructureDiagnostics.Count("Bucket.Read.A18AddOrCopy", 1);
#endif
        if (!buckets.TryGetValue(cell, out HashSet<EntityHandle>? members))
        {
            return 0;
        }
        int written = 0;
        foreach (EntityHandle entity in members)
        {
#if C2_ATOMIC_TEST
            global::WorldSpatial.V1.Contracts.X07StructureDiagnostics.Count("Legacy.Visit.Entity.MembershipBuckets.52", 1);
#endif
            if (written >= destination.Length)
            {
                break;
            }
            destination[written++] = entity;
#if C2_ATOMIC_TEST
            global::WorldSpatial.V1.Contracts.X07StructureDiagnostics.Count("Copy.BucketMember.A18", 1);
#endif
        }
        return written;
    }
}
