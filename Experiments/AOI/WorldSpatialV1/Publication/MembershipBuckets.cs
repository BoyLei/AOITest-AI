using System;
using System.Collections.Generic;
using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using WorldSpatial.V1.Contracts;
using WorldSpatial.V1.Ports;

namespace WorldSpatial.V1.Publication;

/// <summary>单写者的稀疏格成员集合；每格按完整实体身份去重，空格不保留。不保证成员顺序。</summary>
public sealed class MembershipBuckets : ICellMembershipStore
{
    // 格键只定位当前分段。各副本独占自己的连续节点池，格内使用相对下标。
    private struct CellHead
    {
        public int Start;
        public int Capacity;
        public int Used;
        public int Count;
        public int Free;
    }

    private struct Node
    {
        public EntityHandle Entity;
        // 本位置同时存放一个哈希入口。删除实体不得覆盖这里的入口。
        public int Bucket;
        // 活节点为下一节点的 1 起始下标，0 表示结束。负值为取反后的空位链。
        public int Next;
    }

    private readonly Dictionary<CellKey, CellHead> buckets = new();
    private Node[] nodes = Array.Empty<Node>();
    private readonly int[] available = new int[31];
    private int end;

    private int Rent(int capacity)
    {
        ref int first = ref available[BitOperations.Log2((uint)capacity)];
        if (first != 0)
        {
            int start = first - 1;
            first = nodes[start].Bucket;
            Array.Clear(nodes, start, capacity);
            return start;
        }
        int offset = end;
        int required = checked(offset + capacity);
        if (required > nodes.Length)
        {
            int grown = (int)Math.Min(Array.MaxLength, Math.Max(16L, nodes.Length * 2L));
            Array.Resize(ref nodes, Math.Max(required, grown));
        }
        end = required;
        return offset;
    }

    private void Return(int start, int capacity)
    {
        ref int first = ref available[BitOperations.Log2((uint)capacity)];
        nodes[start].Bucket = first;
        first = start + 1;
    }

    // 分段满且无空位才扩容。原序复制，重算新掩码下的入口。
    private void Grow(ref CellHead head)
    {
        int capacity = checked(head.Capacity * 2);
        int start = Rent(capacity);
        for (int i = 0; i < head.Used; i++)
        {
            EntityHandle entity = nodes[head.Start + i].Entity;
            ref int bucket = ref nodes[start + (entity.GetHashCode() & (capacity - 1))].Bucket;
            ref Node node = ref nodes[start + i];
            node.Entity = entity;
            node.Next = bucket;
            bucket = i + 1;
        }
        Return(head.Start, head.Capacity);
        head.Start = start;
        head.Capacity = capacity;
    }

    private bool Has(in CellHead head, EntityHandle entity, int hash)
    {
        int id = nodes[head.Start + (hash & (head.Capacity - 1))].Bucket;
        while (id != 0)
        {
            ref Node node = ref nodes[head.Start + id - 1];
            if (node.Entity == entity)
            {
                return true;
            }
            id = node.Next;
        }
        return false;
    }

    private bool Insert(CellKey cell, EntityHandle entity)
    {
        ref CellHead head = ref CollectionsMarshal.GetValueRefOrAddDefault(buckets, cell, out bool exists);
        int hash = entity.GetHashCode();
        if (!exists)
        {
            try
            {
                head = new CellHead { Start = Rent(1), Capacity = 1 };
            }
            catch
            {
                buckets.Remove(cell);
                throw;
            }
        }
        else
        {
            if (Has(in head, entity, hash))
            {
                return false;
            }
            if (head.Count == head.Capacity)
            {
                Grow(ref head);
            }
        }
        int id = head.Free != 0 ? head.Free : ++head.Used;
        ref Node node = ref nodes[head.Start + id - 1];
        if (head.Free != 0)
        {
            head.Free = ~node.Next;
        }
        ref int bucket = ref nodes[head.Start + (hash & (head.Capacity - 1))].Bucket;
        node.Entity = entity;
        node.Next = bucket;
        bucket = id;
        head.Count++;
        return true;
    }

    private bool Erase(CellKey cell, EntityHandle entity)
    {
        ref CellHead head = ref CollectionsMarshal.GetValueRefOrNullRef(buckets, cell);
        if (Unsafe.IsNullRef(ref head))
        {
            return false;
        }
        ref int link = ref nodes[head.Start + (entity.GetHashCode() & (head.Capacity - 1))].Bucket;
        while (link != 0)
        {
            int id = link;
            ref Node node = ref nodes[head.Start + id - 1];
            if (node.Entity == entity)
            {
                link = node.Next;
                node.Next = ~head.Free;
                head.Free = id;
                if (--head.Count == 0)
                {
                    Return(head.Start, head.Capacity);
                    buckets.Remove(cell);
                }
                return true;
            }
            link = ref node.Next;
        }
        return false;
    }

#if !C2_ATOMIC_TEST
    // 只有完整插入或摘除一个节点才会返回 true。幂等写仍由发布方读回验值。
    internal bool TryChange(CellKey cell, EntityHandle entity, bool added) =>
        added ? Insert(cell, entity) : Erase(cell, entity);
#endif

    public void Add(CellKey cell, EntityHandle entity)
    {
#if C2_ATOMIC_TEST
        global::WorldSpatial.V1.Contracts.X07StructureDiagnostics.Count("Bucket.Read.A18AddOrCopy", 1);
        CountLayer(cell.Layer, "Layer.A18.Read.Add.Fine", "Layer.A18.Read.Add.Coarse",
            "Layer.A18.Read.Add.Large", "Layer.A18.Read.Add.Static", "Layer.A18.Read.Add.Other");
#endif
#if C2_ATOMIC_TEST
        if (Insert(cell, entity))
        {
            global::WorldSpatial.V1.Contracts.X07StructureDiagnostics.Count("Bucket.Write.A18", 1);
            CountLayer(cell.Layer, "Layer.A18.Write.Add.Fine", "Layer.A18.Write.Add.Coarse",
                "Layer.A18.Write.Add.Large", "Layer.A18.Write.Add.Static", "Layer.A18.Write.Add.Other");
        }
#else
        Insert(cell, entity);
#endif
    }

    public void Remove(CellKey cell, EntityHandle entity)
    {
#if C2_ATOMIC_TEST
        global::WorldSpatial.V1.Contracts.X07StructureDiagnostics.Count("Bucket.Read.A18Remove", 1);
        CountLayer(cell.Layer, "Layer.A18.Read.Remove.Fine", "Layer.A18.Read.Remove.Coarse",
            "Layer.A18.Read.Remove.Large", "Layer.A18.Read.Remove.Static", "Layer.A18.Read.Remove.Other");
#endif
#if C2_ATOMIC_TEST
        if (Erase(cell, entity))
        {
            global::WorldSpatial.V1.Contracts.X07StructureDiagnostics.Count("Bucket.Write.A18", 1);
            CountLayer(cell.Layer, "Layer.A18.Write.Remove.Fine", "Layer.A18.Write.Remove.Coarse",
                "Layer.A18.Write.Remove.Large", "Layer.A18.Write.Remove.Static", "Layer.A18.Write.Remove.Other");
        }
#else
        Erase(cell, entity);
#endif
    }

    public bool Contains(CellKey cell, EntityHandle entity)
    {
#if C2_ATOMIC_TEST
        global::WorldSpatial.V1.Contracts.X07StructureDiagnostics.Count("Bucket.Read.A18", 1);
        CountLayer(cell.Layer, "Layer.A18.Read.Contains.Fine", "Layer.A18.Read.Contains.Coarse",
            "Layer.A18.Read.Contains.Large", "Layer.A18.Read.Contains.Static", "Layer.A18.Read.Contains.Other");
#endif
        return buckets.TryGetValue(cell, out CellHead members) && Has(in members, entity, entity.GetHashCode());
    }

    public int Count(CellKey cell)
    {
        return FindMembers(cell).Count;
    }

    /// <summary>单写者在同一次查桶中取得所需容量并完整复制。短缓冲不写入，版本由发布方提供。</summary>
    internal ReadCount ReadCompleteCell(CellKey cell, Span<EntityHandle> destination, long version)
    {
        CellHead members = FindMembers(cell);
        int required = members.Count;
        if (destination.Length < required)
        {
            return new ReadCount(ReadStatus.InsufficientCapacity, required, 0, version);
        }
        int written = required == 0 ? 0 : CopyFromBucket(cell, members, destination);
        return new ReadCount(ReadStatus.Complete, required, written, version);
    }

    private CellHead FindMembers(CellKey cell)
    {
#if C2_ATOMIC_TEST
        global::WorldSpatial.V1.Contracts.X07StructureDiagnostics.Count("Bucket.Read.A18", 1);
        CountLayer(cell.Layer, "Layer.A18.Read.Count.Fine", "Layer.A18.Read.Count.Coarse",
            "Layer.A18.Read.Count.Large", "Layer.A18.Read.Count.Static", "Layer.A18.Read.Count.Other");
#endif
        return buckets.TryGetValue(cell, out CellHead members) ? members : default;
    }

    public int CopyMembers(CellKey cell, Span<EntityHandle> destination)
    {
#if C2_ATOMIC_TEST
        global::WorldSpatial.V1.Contracts.X07StructureDiagnostics.Count("Bucket.Read.A18AddOrCopy", 1);
        CountLayer(cell.Layer, "Layer.A18.Read.Copy.Fine", "Layer.A18.Read.Copy.Coarse",
            "Layer.A18.Read.Copy.Large", "Layer.A18.Read.Copy.Static", "Layer.A18.Read.Copy.Other");
#endif
        if (!buckets.TryGetValue(cell, out CellHead members))
        {
            return 0;
        }
        return CopyFromBucket(cell, members, destination);
    }

    private int CopyFromBucket(CellKey cell, in CellHead members, Span<EntityHandle> destination)
    {
        int written = 0;
        for (int i = 0; i < members.Used; i++)
        {
            ref Node node = ref nodes[members.Start + i];
            if (node.Next < 0)
            {
                continue;
            }
#if C2_ATOMIC_TEST
            global::WorldSpatial.V1.Contracts.X07StructureDiagnostics.Count("Legacy.Visit.Entity.MembershipBuckets.52", 1);
#endif
            if (written >= destination.Length)
            {
                break;
            }
            destination[written++] = node.Entity;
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
