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
    private readonly List<StagedImport> stagedImports = new();
    private readonly HashSet<long> stagedUnloads = new();
    private long nextEpoch;
    private long draftEpoch;
    private bool importing;

    /// <summary>一次已校验并冻结的待提交场景包导入；不提前暴露身份或占格。</summary>
    private readonly struct StagedImport
    {
        public StagedImport(long sceneId, Dictionary<long, StaticObjectView> records, long epoch)
        {
            SceneId = sceneId;
            Records = records;
            Epoch = epoch;
        }

        public long SceneId { get; }

        public Dictionary<long, StaticObjectView> Records { get; }

        public long Epoch { get; }
    }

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

    /// <summary>暂存一次场景包导入：当场读取并冻结全部几何/占格，不改变任何已提交可见状态。</summary>
    public WriteStatus StageImport(IStaticSceneData package)
    {
        if (package is null)
        {
            return WriteStatus.InvalidInput;
        }
        if (importing || nextEpoch == long.MaxValue || draftEpoch == long.MaxValue || Version == long.MaxValue)
        {
            return WriteStatus.Conflict;
        }
        importing = true;
        try
        {
            long sceneId = package.SceneId;
            if ((scenes.ContainsKey(sceneId) && !stagedUnloads.Contains(sceneId)) || HasStagedImport(sceneId))
            {
                return WriteStatus.Conflict;
            }
            long epoch = draftEpoch + 1;
            Dictionary<long, StaticObjectView>? records = SceneLoader.Read(package, Owner, sceneId, epoch, threshold);
            if (records is null || records.Count > int.MaxValue - EntityCount)
            {
                return WriteStatus.InvalidInput;
            }
            draftEpoch = epoch;
            stagedImports.Add(new StagedImport(sceneId, records, epoch));
            return WriteStatus.Queued;
        }
        finally
        {
            importing = false;
        }
    }

    /// <summary>暂存一次按场景整包卸载；仅当场景已提交或同批暂存导入存在时受理。</summary>
    public WriteStatus StageUnload(long sceneId)
    {
        if (importing || Version == long.MaxValue)
        {
            return WriteStatus.Conflict;
        }
        if (stagedUnloads.Contains(sceneId))
        {
            return WriteStatus.InvalidInput;
        }
        int staged = IndexOfStagedImport(sceneId);
        if (staged >= 0)
        {
            stagedImports.RemoveAt(staged);
            return WriteStatus.Queued;
        }
        if (!scenes.ContainsKey(sceneId))
        {
            return WriteStatus.InvalidInput;
        }
        stagedUnloads.Add(sceneId);
        return WriteStatus.Queued;
    }

    /// <summary>丢弃全部暂存静态操作及候选世代；已提交静态索引保持不变。</summary>
    public void AbortStaged()
    {
        if (stagedImports.Count == 0 && stagedUnloads.Count == 0)
        {
            return;
        }
        stagedImports.Clear();
        stagedUnloads.Clear();
        if (draftEpoch > nextEpoch)
        {
            nextEpoch = draftEpoch;
        }
    }

    /// <summary>一次提交全部暂存静态操作并仅递增一次静态版本；无实际变化时返回 false。</summary>
    public bool CommitStaged()
    {
        if (stagedImports.Count == 0 && stagedUnloads.Count == 0)
        {
            return false;
        }
        if (Version == long.MaxValue)
        {
            return false;
        }
        foreach (long sceneId in stagedUnloads)
        {
            if (scenes.Remove(sceneId, out Dictionary<long, StaticObjectView>? scene))
            {
                foreach (StaticObjectView item in scene.Values)
                {
                    RemoveMembership(item);
                }
                EntityCount -= scene.Count;
            }
        }
        for (int i = 0; i < stagedImports.Count; i++)
        {
            StagedImport pending = stagedImports[i];
            if (scenes.ContainsKey(pending.SceneId))
            {
                continue;
            }
            scenes.Add(pending.SceneId, pending.Records);
            foreach (StaticObjectView item in pending.Records.Values)
            {
                AddMembership(item);
            }
            EntityCount += pending.Records.Count;
            if (pending.Epoch > nextEpoch)
            {
                nextEpoch = pending.Epoch;
            }
        }
        stagedImports.Clear();
        stagedUnloads.Clear();
        Version++;
        return true;
    }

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

    private bool HasStagedImport(long sceneId)
    {
        return IndexOfStagedImport(sceneId) >= 0;
    }

    private int IndexOfStagedImport(long sceneId)
    {
        for (int i = 0; i < stagedImports.Count; i++)
        {
            if (stagedImports[i].SceneId == sceneId)
            {
                return i;
            }
        }
        return -1;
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
