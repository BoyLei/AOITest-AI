using System;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using WorldSpatial.V1.Contracts;

namespace WorldSpatial.V1.StaticIndex;

/// <summary>每世界单写者的静态空间后端。仅显式输入导致登记；无自主 Tick 或表现系统依赖。</summary>
public sealed class StaticSpatialIndex
{
    // 一个包是卸载单位；每个对象只有一个不可变权威静态记录。
    private readonly Dictionary<long, Dictionary<long, StaticObjectView>> scenes = new();
    private readonly Dictionary<BakedCell, HashSet<StaticKey>> buckets = new();
    private readonly HashSet<StaticKey> large = new();
    private readonly int threshold;
    private long nextEpoch;
    private bool importing;

    public StaticSpatialIndex(WorldSession owner, int maxBucketCells)
    {
        if (owner.WorldId <= 0 || owner.SessionId <= 0 || maxBucketCells < 0)
        {
            throw new ArgumentOutOfRangeException();
        }
        Owner = owner;
        threshold = maxBucketCells;
    }

    public WorldSession Owner { get; }
    public long Version { get; private set; }
    public int SceneCount => scenes.Count;
    public int EntityCount { get; private set; }
    public int BucketCount => buckets.Count;
    public long BucketReferenceCount => BucketAdds - BucketRemoves;
    public int LargeCount => large.Count;
    public long BucketAdds { get; private set; }
    public long BucketRemoves { get; private set; }
    public long LargeAdds { get; private set; }
    public long LargeRemoves { get; private set; }

    /// <summary>主事务内安装完整场景。Queued 表示当前后端已接受，外观仅于整帧提交后对外发布。</summary>
    public WriteStatus Import(IStaticSceneData package)
    {
        if (package is null)
        {
            return WriteStatus.InvalidInput;
        }
        if (importing || nextEpoch == long.MaxValue || Version == long.MaxValue)
        {
            return WriteStatus.Conflict;
        }
        // 包是宿主实现的读取接口。读取期间拒绝递归写，并且查询仍看旧版。
        importing = true;
        try
        {
            long sceneId = package.SceneId;
            if (scenes.ContainsKey(sceneId))
            {
                return WriteStatus.Conflict;
            }
            long epoch = nextEpoch + 1;
            Dictionary<long, StaticObjectView>? records = SceneLoader.Read(package, Owner, sceneId, epoch, threshold);
            if (records is null || records.Count > int.MaxValue - EntityCount)
            {
                return WriteStatus.InvalidInput;
            }
            // 所有包回调均已完成；下方只访问本地校验过的不可变快照。
            scenes.Add(sceneId, records);
            foreach (StaticObjectView item in records.Values)
            {
                AddMembership(item);
            }
            EntityCount += records.Count;
            nextEpoch = epoch;
            Version++;
            return WriteStatus.Queued;
        }
        finally
        {
            importing = false;
        }
    }

    public bool TryResolve(long sceneId, long localId, out StaticKey key)
    {
        if (scenes.TryGetValue(sceneId, out var scene) && scene.TryGetValue(localId, out var item))
        {
            key = item.Key;
            return true;
        }
        key = default;
        return false;
    }

    public bool TryGet(StaticKey key, [NotNullWhen(true)] out StaticObjectView? item)
    {
        if (key.Owner == Owner && scenes.TryGetValue(key.SceneId, out var scene) &&
            scene.TryGetValue(key.LocalId, out item) && item.Key == key)
        {
            return true;
        }
        item = null;
        return false;
    }

    /// <summary>注销单条仍然有效的静态记录；不会创建动态记录。跨后端转换应由同一宿主事务组合。</summary>
    public WriteStatus Remove(StaticKey key)
    {
        if (importing || Version == long.MaxValue)
        {
            return WriteStatus.Conflict;
        }
        if (!TryGet(key, out var item))
        {
            return WriteStatus.InvalidHandle;
        }
        RemoveMembership(item);
        scenes[key.SceneId].Remove(key.LocalId);
        EntityCount--;
        Version++;
        return WriteStatus.Queued;
    }

    public WriteStatus Unload(long sceneId)
    {
        if (importing || Version == long.MaxValue)
        {
            return WriteStatus.Conflict;
        }
        if (!scenes.Remove(sceneId, out var scene))
        {
            return WriteStatus.InvalidInput;
        }
        foreach (StaticObjectView item in scene.Values)
        {
            RemoveMembership(item);
        }
        EntityCount -= scene.Count;
        Version++;
        return WriteStatus.Queued;
    }

    /// <summary>用实际关注格查询两条互斥路径；复用调用方标准值比较的集合，先清空，结果按完整身份去重。</summary>
    public void Query(ReadOnlySpan<BakedCell> cells, HashSet<StaticKey> destination)
    {
        ArgumentNullException.ThrowIfNull(destination);
        if (!ReferenceEquals(destination.Comparer, EqualityComparer<StaticKey>.Default))
        {
            throw new ArgumentException("The destination must use the default full static-key comparer.", nameof(destination));
        }
        destination.Clear();
        if (cells.IsEmpty)
        {
            return;
        }
        foreach (BakedCell cell in cells)
        {
            if (buckets.TryGetValue(cell, out var members))
            {
                destination.UnionWith(members);
            }
        }
        foreach (StaticKey key in large)
        {
            StaticObjectView item = scenes[key.SceneId][key.LocalId];
            foreach (BakedCell cell in cells)
            {
                if (item.Occupies(cell))
                {
                    destination.Add(key);
                    break;
                }
            }
        }
    }

    private void AddMembership(StaticObjectView item)
    {
        if (item.IsLarge)
        {
            large.Add(item.Key);
            LargeAdds++;
            return;
        }
        foreach (BakedCell cell in item.Cells)
        {
            if (!buckets.TryGetValue(cell, out var members))
            {
                members = new HashSet<StaticKey>();
                buckets.Add(cell, members);
            }
            members.Add(item.Key);
            BucketAdds++;
        }
    }

    private void RemoveMembership(StaticObjectView item)
    {
        if (item.IsLarge)
        {
            large.Remove(item.Key);
            LargeRemoves++;
            return;
        }
        foreach (BakedCell cell in item.Cells)
        {
            var members = buckets[cell];
            members.Remove(item.Key);
            BucketRemoves++;
            if (members.Count == 0)
            {
                buckets.Remove(cell);
            }
        }
    }
}
