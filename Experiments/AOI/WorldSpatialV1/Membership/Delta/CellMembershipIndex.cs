using System;
using System.Collections.Generic;
using WorldSpatial.V1.Contracts;
using WorldSpatial.V1.Ports;

namespace WorldSpatial.V1.Membership.Delta;

/// <summary>
/// 单世界单写者的正式格成员索引：按实体保存当前正式格集合及对应层/XZ 反向桶，
/// 以集合差量只更新真实增删，并提供单格反向读取和失败时保持旧状态的原语。
/// 不发布观察者事件、不拥有位姿或身份发号职责。
/// </summary>
public sealed class CellMembershipIndex
{
    private readonly WorldSession owner;
    private readonly Dictionary<CellKey, HashSet<EntityHandle>> buckets = new();
    private readonly Dictionary<EntityHandle, HashSet<CellKey>> memberships = new();
    private readonly Dictionary<int, long> generationWatermarks = new();
    private readonly HashSet<CellKey> emptyCells = new();
    private readonly HashSet<CellKey> scratchTarget = new();
    private readonly List<CellKey> scratchAdded = new();
    private readonly List<CellKey> scratchRemoved = new();

    /// <summary>创建仅属于指定世界会话的成员索引，初始为空版本。</summary>
    public CellMembershipIndex(WorldSession owner)
    {
        if (owner.WorldId <= 0 || owner.SessionId <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(owner));
        }
        this.owner = owner;
    }

    /// <summary>本索引校验句柄属主所用的世界会话。</summary>
    public WorldSession Owner => owner;

    /// <summary>每次成员实际改变或移除时递增；无变化与拒绝调用不递增。</summary>
    public long Version { get; private set; }

    /// <summary>实际写入反向桶的成员增次累计，恰等于各次差量新增数之和。</summary>
    public long BucketAdds { get; private set; }

    /// <summary>实际从反向桶移除的成员次累计，恰等于各次差量移除数之和。</summary>
    public long BucketRemoves { get; private set; }

    /// <summary>当前非空反向桶数量。</summary>
    public int BucketCount => buckets.Count;

    /// <summary>当前至少拥有一个正式格的实体数量。</summary>
    public int EntityCount => memberships.Count;

    /// <summary>单格读取定位桶的累计探测次数；每次合法单格读取增加一，用于核对未扫描全场。</summary>
    public long BucketVisits { get; private set; }

    /// <summary>
    /// 把实体正式格集合原子更新为目标集合，只对差量新增与移除写真实桶；
    /// 校验失败时索引、版本、计数和桶均保持调用前完整状态。
    /// </summary>
    public MembershipUpdate SetMembership(EntityHandle entity, ReadOnlySpan<CellKey> targetCells)
    {
        if (!IsOwned(entity))
        {
            return new MembershipUpdate(Version, MembershipChangeStatus.InvalidHandle, 0, 0);
        }
        if (!TryValidateGeneration(entity, out MembershipChangeStatus failure))
        {
            return new MembershipUpdate(Version, failure, 0, 0);
        }
        if (!CellDeltaRules.TryCollectSet(targetCells, scratchTarget))
        {
            return new MembershipUpdate(Version, MembershipChangeStatus.InvalidInput, 0, 0);
        }
        bool hadMembership = memberships.TryGetValue(entity, out HashSet<CellKey>? oldCells);
        CellDeltaRules.Compute(oldCells ?? emptyCells, scratchTarget, scratchAdded, scratchRemoved);
        int addedCount = scratchAdded.Count;
        int removedCount = scratchRemoved.Count;
        if (addedCount == 0 && removedCount == 0)
        {
            generationWatermarks[entity.Slot] = entity.Generation;
            return new MembershipUpdate(Version, MembershipChangeStatus.Unchanged, 0, 0);
        }
        for (int i = 0; i < scratchRemoved.Count; i++)
        {
            CellKey cell = scratchRemoved[i];
            HashSet<EntityHandle> bucket = buckets[cell];
            if (!bucket.Remove(entity))
            {
                throw new InvalidOperationException("当前正式成员与反向桶不一致。");
            }
            if (bucket.Count == 0)
            {
                buckets.Remove(cell);
            }
        }
        for (int i = 0; i < scratchAdded.Count; i++)
        {
            CellKey cell = scratchAdded[i];
            if (!buckets.TryGetValue(cell, out HashSet<EntityHandle>? bucket))
            {
                bucket = new HashSet<EntityHandle>();
                buckets.Add(cell, bucket);
            }
            if (!bucket.Add(entity))
            {
                throw new InvalidOperationException("当前正式成员与反向桶不一致。");
            }
        }
        HashSet<CellKey> current = hadMembership && oldCells is not null ? oldCells : new HashSet<CellKey>();
        for (int i = 0; i < scratchRemoved.Count; i++)
        {
            current.Remove(scratchRemoved[i]);
        }
        for (int i = 0; i < scratchAdded.Count; i++)
        {
            current.Add(scratchAdded[i]);
        }
        if (current.Count == 0)
        {
            memberships.Remove(entity);
        }
        else
        {
            memberships[entity] = current;
        }
        generationWatermarks[entity.Slot] = entity.Generation;
        BucketAdds += addedCount;
        BucketRemoves += removedCount;
        Version++;
        return new MembershipUpdate(Version, MembershipChangeStatus.Applied, addedCount, removedCount);
    }

    /// <summary>
    /// 移除实体当前全部正式格成员，按旧集合大小从反向桶移除；
    /// 旧世代句柄拒绝，未知当前世代无成员时返回 Unchanged。
    /// </summary>
    public MembershipUpdate ClearMembership(EntityHandle entity)
    {
        if (!IsOwned(entity))
        {
            return new MembershipUpdate(Version, MembershipChangeStatus.InvalidHandle, 0, 0);
        }
        if (!TryValidateGeneration(entity, out MembershipChangeStatus failure))
        {
            return new MembershipUpdate(Version, failure, 0, 0);
        }
        if (!memberships.TryGetValue(entity, out HashSet<CellKey>? existing))
        {
            generationWatermarks[entity.Slot] = entity.Generation;
            return new MembershipUpdate(Version, MembershipChangeStatus.Unchanged, 0, 0);
        }
        int removedCount = existing.Count;
        foreach (CellKey cell in existing)
        {
            HashSet<EntityHandle> bucket = buckets[cell];
            if (!bucket.Remove(entity))
            {
                throw new InvalidOperationException("当前正式成员与反向桶不一致。");
            }
            if (bucket.Count == 0)
            {
                buckets.Remove(cell);
            }
        }
        memberships.Remove(entity);
        generationWatermarks[entity.Slot] = entity.Generation;
        BucketRemoves += removedCount;
        Version++;
        return new MembershipUpdate(Version, MembershipChangeStatus.Applied, 0, removedCount);
    }

    /// <summary>
    /// 读取一个层/XZ 格的当前成员集合，只定位该桶而不遍历其他格；
    /// 缓冲不足时原子拒绝，Required 报告所需容量且调用方缓冲保持原样。
    /// </summary>
    public CellReadResult ReadCell(CellKey cell, Span<EntityHandle> destination)
    {
        if (!CellDeltaRules.IsValidCell(cell))
        {
            return new CellReadResult(CellReadStatus.InvalidCell, 0, 0, Version);
        }
        BucketVisits++;
        if (!buckets.TryGetValue(cell, out HashSet<EntityHandle>? bucket))
        {
            return new CellReadResult(CellReadStatus.Complete, 0, 0, Version);
        }
        int required = bucket.Count;
        if (destination.Length < required)
        {
            return new CellReadResult(CellReadStatus.InsufficientCapacity, required, 0, Version);
        }
        int written = 0;
        foreach (EntityHandle entity in bucket)
        {
            destination[written] = entity;
            written++;
        }
        return new CellReadResult(CellReadStatus.Complete, required, written, Version);
    }

    /// <summary>校验世代水位；旧代或同槽旧代仍有正式成员时拒绝且不修改状态。</summary>
    private bool TryValidateGeneration(EntityHandle entity, out MembershipChangeStatus failure)
    {
        failure = MembershipChangeStatus.Applied;
        if (!generationWatermarks.TryGetValue(entity.Slot, out long watermark))
        {
            return true;
        }
        if (entity.Generation < watermark)
        {
            failure = MembershipChangeStatus.StaleGeneration;
            return false;
        }
        if (entity.Generation > watermark &&
            memberships.ContainsKey(new EntityHandle(owner, entity.Slot, watermark)))
        {
            failure = MembershipChangeStatus.Conflict;
            return false;
        }
        return true;
    }

    /// <summary>句柄必须属于本索引世界会话、非负槽且正世代。</summary>
    private bool IsOwned(EntityHandle entity)
    {
        return entity.Owner == owner && entity.Slot >= 0 && entity.Generation > 0;
    }
}
