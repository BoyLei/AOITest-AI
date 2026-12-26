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
        CountLayer(cell.Layer, "Layer.A18.Read.Add.Fine", "Layer.A18.Read.Add.Coarse",
            "Layer.A18.Read.Add.Large", "Layer.A18.Read.Add.Static", "Layer.A18.Read.Add.Other");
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
            CountLayer(cell.Layer, "Layer.A18.Write.Add.Fine", "Layer.A18.Write.Add.Coarse",
                "Layer.A18.Write.Add.Large", "Layer.A18.Write.Add.Static", "Layer.A18.Write.Add.Other");
        }
#else
        members.Add(entity);
#endif
    }

    public void Remove(CellKey cell, EntityHandle entity)
    {
#if C2_ATOMIC_TEST
        global::WorldSpatial.V1.Contracts.X07StructureDiagnostics.Count("Bucket.Read.A18Remove", 1);
        CountLayer(cell.Layer, "Layer.A18.Read.Remove.Fine", "Layer.A18.Read.Remove.Coarse",
            "Layer.A18.Read.Remove.Large", "Layer.A18.Read.Remove.Static", "Layer.A18.Read.Remove.Other");
#endif
        if (buckets.TryGetValue(cell, out HashSet<EntityHandle>? members))
        {
#if C2_ATOMIC_TEST
            if (members.Remove(entity))
            {
                global::WorldSpatial.V1.Contracts.X07StructureDiagnostics.Count("Bucket.Write.A18", 1);
                CountLayer(cell.Layer, "Layer.A18.Write.Remove.Fine", "Layer.A18.Write.Remove.Coarse",
                    "Layer.A18.Write.Remove.Large", "Layer.A18.Write.Remove.Static", "Layer.A18.Write.Remove.Other");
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
        CountLayer(cell.Layer, "Layer.A18.Read.Contains.Fine", "Layer.A18.Read.Contains.Coarse",
            "Layer.A18.Read.Contains.Large", "Layer.A18.Read.Contains.Static", "Layer.A18.Read.Contains.Other");
#endif
        return buckets.TryGetValue(cell, out HashSet<EntityHandle>? members) && members.Contains(entity);
    }

    public int Count(CellKey cell)
    {
        return FindMembers(cell)?.Count ?? 0;
    }

    /// <summary>单写者在同一次查桶中取得所需容量并完整复制。短缓冲不写入，版本由发布方提供。</summary>
    internal ReadCount ReadCompleteCell(CellKey cell, Span<EntityHandle> destination, long version)
    {
        HashSet<EntityHandle>? members = FindMembers(cell);
        int required = members?.Count ?? 0;
        if (destination.Length < required)
        {
            return new ReadCount(ReadStatus.InsufficientCapacity, required, 0, version);
        }
        int written = members is null ? 0 : CopyFromBucket(cell, members, destination);
        return new ReadCount(ReadStatus.Complete, required, written, version);
    }

    private HashSet<EntityHandle>? FindMembers(CellKey cell)
    {
#if C2_ATOMIC_TEST
        global::WorldSpatial.V1.Contracts.X07StructureDiagnostics.Count("Bucket.Read.A18", 1);
        CountLayer(cell.Layer, "Layer.A18.Read.Count.Fine", "Layer.A18.Read.Count.Coarse",
            "Layer.A18.Read.Count.Large", "Layer.A18.Read.Count.Static", "Layer.A18.Read.Count.Other");
#endif
        return buckets.TryGetValue(cell, out HashSet<EntityHandle>? members) ? members : null;
    }

    public int CopyMembers(CellKey cell, Span<EntityHandle> destination)
    {
#if C2_ATOMIC_TEST
        global::WorldSpatial.V1.Contracts.X07StructureDiagnostics.Count("Bucket.Read.A18AddOrCopy", 1);
        CountLayer(cell.Layer, "Layer.A18.Read.Copy.Fine", "Layer.A18.Read.Copy.Coarse",
            "Layer.A18.Read.Copy.Large", "Layer.A18.Read.Copy.Static", "Layer.A18.Read.Copy.Other");
#endif
        if (!buckets.TryGetValue(cell, out HashSet<EntityHandle>? members))
        {
            return 0;
        }
        return CopyFromBucket(cell, members, destination);
    }

    private static int CopyFromBucket(CellKey cell, HashSet<EntityHandle> members, Span<EntityHandle> destination)
    {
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
            CountLayer(cell.Layer, "Layer.A18.Copy.Member.Fine", "Layer.A18.Copy.Member.Coarse",
                "Layer.A18.Copy.Member.Large", "Layer.A18.Copy.Member.Static", "Layer.A18.Copy.Member.Other");
#endif
        }
        return written;
    }
#if C2_ATOMIC_TEST

    /// <summary>在原计数点按格层补记一次操作，独立键前缀避免重复汇总。未知层单列。</summary>
    private static void CountLayer(IndexLayer layer, string fine, string coarse, string large, string staticLayer, string other)
    {
        X07StructureDiagnostics.Count(layer switch
        {
            IndexLayer.Fine => fine,
            IndexLayer.Coarse => coarse,
            IndexLayer.Large => large,
            IndexLayer.Static => staticLayer,
            _ => other
        }, 1);
    }
#endif
}
