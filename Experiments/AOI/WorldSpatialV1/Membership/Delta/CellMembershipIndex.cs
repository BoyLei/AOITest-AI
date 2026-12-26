using System;
using System.Collections.Generic;
using WorldSpatial.V1.Contracts;
using WorldSpatial.V1.Ports;

[assembly: System.Runtime.CompilerServices.InternalsVisibleTo("WorldSpatial.A07")]
[assembly: System.Runtime.CompilerServices.InternalsVisibleTo("WorldSpatial.A08")]

namespace WorldSpatial.V1.Membership.Delta;

/// <summary>
/// 单世界单写者的正式格成员索引：按实体保存当前正式格集合及对应层/XZ 反向桶，
/// 以集合差量只更新真实增删，并提供单格反向读取和失败时保持旧状态的原语。
/// 不发布观察者事件、不拥有位姿或身份发号职责。
/// </summary>
public sealed class CellMembershipIndex
{
    /// <summary>成员事务单条真实写入的逆操作类别。</summary>
    private enum MembershipUndoKind : byte
    {
        /// <summary>本次写入新建桶字典项，撤销时移除该项。</summary>
        BucketCreated,
        /// <summary>本次写入向桶加入成员，撤销时从同一桶移除。</summary>
        BucketMemberAdded,
        /// <summary>本次写入从桶移除成员，撤销时向同一桶加回。</summary>
        BucketMemberRemoved,
        /// <summary>本次写入因桶清空移除字典项，撤销时恢复同一桶引用。</summary>
        BucketRemoved,
        /// <summary>本次写入向正向成员集合加入格，撤销时从同一集合移除。</summary>
        ForwardCellAdded,
        /// <summary>本次写入从正向成员集合移除格，撤销时向同一集合加回。</summary>
        ForwardCellRemoved,
        /// <summary>本次写入创建正向成员字典项，撤销时移除该项。</summary>
        ForwardEntryCreated,
        /// <summary>本次写入移除正向成员字典项，撤销时恢复同一集合引用。</summary>
        ForwardEntryRemoved
    }

    /// <summary>成员事务中一次真实写入的可回收逆操作记录，只保存完整句柄、格键与真实集合引用。</summary>
    private struct MembershipUndoEntry
    {
        public MembershipUndoKind Kind;
        public EntityHandle Entity;
        public CellKey Cell;
        public HashSet<EntityHandle>? Bucket;
        public HashSet<CellKey>? Forward;
    }

    /// <summary>单槽世代水位的首写前像：是否曾存在及原世代。</summary>
    private struct WatermarkBackup
    {
        public bool Existed;
        public long Generation;
    }

    private readonly WorldSession owner;
    private readonly Dictionary<CellKey, HashSet<EntityHandle>> buckets = new();
    private readonly Dictionary<EntityHandle, HashSet<CellKey>> memberships = new();
    private readonly Dictionary<int, long> generationWatermarks = new();
    private readonly HashSet<CellKey> emptyCells = new();
    private readonly HashSet<CellKey> scratchTarget = new();
    private readonly List<CellKey> scratchAdded = new();
    private readonly List<CellKey> scratchRemoved = new();
    private readonly List<MembershipUndoEntry> transactionUndo = new();
    private readonly Dictionary<int, WatermarkBackup> watermarkBackups = new();
    private bool membershipTransactionActive;
    private long transactionVersion;
    private long transactionBucketAdds;
    private long transactionBucketRemoves;
    private long transactionBucketVisits;

#if C2_ATOMIC_TEST
    /// <summary>仅供测试在单个真实桶写入开始前请求拒绝；返回 true 时当前调用以 Conflict 拒绝，已发生的真实写入留待显式回滚。</summary>
    internal Func<CellKey, EntityHandle, bool>? BeforeBucketWrite { get; set; }
#endif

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

    /// <summary>开启本索引局部成员事务；已有活动事务时抛异常拒绝，普通无事务调用保持原行为。</summary>
    internal void BeginMembershipTransaction()
    {
        if (membershipTransactionActive)
        {
            throw new InvalidOperationException("成员事务已处于活动状态。");
        }
        membershipTransactionActive = true;
        transactionUndo.Clear();
        watermarkBackups.Clear();
        transactionVersion = Version;
        transactionBucketAdds = BucketAdds;
        transactionBucketRemoves = BucketRemoves;
        transactionBucketVisits = BucketVisits;
    }

    /// <summary>提交当前局部成员事务并丢弃逆操作账；无活动事务时抛异常拒绝。</summary>
    internal void CompleteMembershipTransaction()
    {
        if (!membershipTransactionActive)
        {
            throw new InvalidOperationException("没有活动的成员事务可完成。");
        }
        membershipTransactionActive = false;
        transactionUndo.Clear();
        watermarkBackups.Clear();
    }

    /// <summary>逆序撤销当前事务的真实桶、正向集合、水位与四计数写入；无活动事务时抛异常拒绝。</summary>
    internal void RollbackMembershipTransaction()
    {
        if (!membershipTransactionActive)
        {
            throw new InvalidOperationException("没有活动的成员事务可回滚。");
        }
        for (int i = transactionUndo.Count - 1; i >= 0; i--)
        {
#if C2_ATOMIC_TEST
            global::WorldSpatial.V1.Contracts.X07StructureDiagnostics.Count("New.Visit.Local.CellMembershipIndex.143", 1);
#endif
            UndoMembershipWrite(transactionUndo[i]);
        }
        foreach (KeyValuePair<int, WatermarkBackup> item in watermarkBackups)
        {
#if C2_ATOMIC_TEST
            global::WorldSpatial.V1.Contracts.X07StructureDiagnostics.Count("New.Visit.Local.CellMembershipIndex.147", 1);
#endif
            if (item.Value.Existed)
            {
                generationWatermarks[item.Key] = item.Value.Generation;
            }
            else
            {
                generationWatermarks.Remove(item.Key);
            }
        }
        Version = transactionVersion;
        BucketAdds = transactionBucketAdds;
        BucketRemoves = transactionBucketRemoves;
        BucketVisits = transactionBucketVisits;
        membershipTransactionActive = false;
        transactionUndo.Clear();
        watermarkBackups.Clear();
    }

    /// <summary>只读确认同一完整柄的当前水位及真实单格成员，缺失或升代仍须正式提交。</summary>
    internal bool HasCurrentSingleMember(EntityHandle entity, CellKey cell)
    {
        return IsOwned(entity) && generationWatermarks.TryGetValue(entity.Slot, out long generation)
            && generation == entity.Generation && memberships.TryGetValue(entity, out HashSet<CellKey>? cells)
            && IsSameSingleCell(cells, cell);
    }

    /// <summary>全柄和水位必须相符。严格有序排除重复后，等长且逐项属于原集合即为同一集合。</summary>
    internal bool HasCurrentOrderedFineMembers(EntityHandle entity, ReadOnlySpan<CellKey> target, IndexLayer sourceLayer)
    {
        if (!IsOwned(entity) || !generationWatermarks.TryGetValue(entity.Slot, out long generation)
            || generation != entity.Generation || !memberships.TryGetValue(entity, out HashSet<CellKey>? cells)
            || cells == null || cells.Count != target.Length || target.IsEmpty)
        {
            return false;
        }
        for (int i = 0; i < target.Length; i++)
        {
            CellKey key = target[i];
            if (key.Layer != sourceLayer || !cells.Contains(new CellKey(IndexLayer.Fine, key.X, key.Z)))
            {
                return false;
            }
            if (i > 0 && (key.X < target[i - 1].X || (key.X == target[i - 1].X && key.Z <= target[i - 1].Z)))
            {
                return false;
            }
        }
        return true;
    }

    private static bool IsSameSingleCell(HashSet<CellKey>? cells, CellKey cell)
    {
        return cells is { Count: 1 } && CellDeltaRules.IsValidCell(cell) && cells.Contains(cell);
    }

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
        if (!TryValidateGeneration(entity, out WatermarkBackup previous, out MembershipChangeStatus failure))
        {
            return new MembershipUpdate(Version, failure, 0, 0);
        }
        bool hadMembership = memberships.TryGetValue(entity, out HashSet<CellKey>? oldCells);
        // 已校验世代。合法单格与原集合唯一的格键相同，增删差量必为空。
        if (targetCells.Length == 1 && IsSameSingleCell(oldCells, targetCells[0]))
        {
            WriteWatermark(entity, previous);
            return new MembershipUpdate(Version, MembershipChangeStatus.Unchanged, 0, 0);
        }
        if (!CellDeltaRules.TryCollectSet(targetCells, scratchTarget))
        {
            return new MembershipUpdate(Version, MembershipChangeStatus.InvalidInput, 0, 0);
        }
        CellDeltaRules.Compute(oldCells ?? emptyCells, scratchTarget, scratchAdded, scratchRemoved);
        int addedCount = scratchAdded.Count;
        int removedCount = scratchRemoved.Count;
        if (addedCount == 0 && removedCount == 0)
        {
            WriteWatermark(entity, previous);
            return new MembershipUpdate(Version, MembershipChangeStatus.Unchanged, 0, 0);
        }
        for (int i = 0; i < scratchRemoved.Count; i++)
        {
#if C2_ATOMIC_TEST
            global::WorldSpatial.V1.Contracts.X07StructureDiagnostics.Count("Legacy.Visit.Local.CellMembershipIndex.194", 1);
#endif
            if (!TryRemoveBucketMember(entity, scratchRemoved[i]))
            {
                return new MembershipUpdate(Version, MembershipChangeStatus.Conflict, 0, 0);
            }
        }
        for (int i = 0; i < scratchAdded.Count; i++)
        {
#if C2_ATOMIC_TEST
            global::WorldSpatial.V1.Contracts.X07StructureDiagnostics.Count("Legacy.Visit.Local.CellMembershipIndex.201", 1);
#endif
            if (!TryAddBucketMember(entity, scratchAdded[i]))
            {
                return new MembershipUpdate(Version, MembershipChangeStatus.Conflict, 0, 0);
            }
        }
        HashSet<CellKey> current = hadMembership && oldCells is not null ? oldCells : new HashSet<CellKey>();
        for (int i = 0; i < scratchRemoved.Count; i++)
        {
#if C2_ATOMIC_TEST
            global::WorldSpatial.V1.Contracts.X07StructureDiagnostics.Count("Legacy.Visit.Local.CellMembershipIndex.209", 1);
#endif
            CellKey cell = scratchRemoved[i];
            current.Remove(cell);
        }
        for (int i = 0; i < scratchAdded.Count; i++)
        {
#if C2_ATOMIC_TEST
            global::WorldSpatial.V1.Contracts.X07StructureDiagnostics.Count("Legacy.Visit.Local.CellMembershipIndex.215", 1);
#endif
            CellKey cell = scratchAdded[i];
            current.Add(cell);
        }
        if (current.Count == 0)
        {
            memberships.Remove(entity);
        }
        else
        {
            memberships[entity] = current;
            if (!hadMembership)
            {
            }
        }
        WriteWatermark(entity, previous);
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
        if (!TryValidateGeneration(entity, out WatermarkBackup previous, out MembershipChangeStatus failure))
        {
            return new MembershipUpdate(Version, failure, 0, 0);
        }
        if (!memberships.TryGetValue(entity, out HashSet<CellKey>? existing))
        {
            WriteWatermark(entity, previous);
            return new MembershipUpdate(Version, MembershipChangeStatus.Unchanged, 0, 0);
        }
        int removedCount = existing.Count;
        foreach (CellKey cell in existing)
        {
#if C2_ATOMIC_TEST
            global::WorldSpatial.V1.Contracts.X07StructureDiagnostics.Count("Legacy.Visit.Cell.CellMembershipIndex.261", 1);
#endif
            if (!TryRemoveBucketMember(entity, cell))
            {
                return new MembershipUpdate(Version, MembershipChangeStatus.Conflict, 0, 0);
            }
        }
        memberships.Remove(entity);
        WriteWatermark(entity, previous);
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
#if C2_ATOMIC_TEST
        global::WorldSpatial.V1.Contracts.X07StructureDiagnostics.Count("Bucket.Read.A06", 1);
        // 合法读请求含空桶和容量不足。独立前缀避免重复计入原有 Bucket 汇总。
        X07StructureDiagnostics.Count(cell.Layer switch
        {
            IndexLayer.Static => "Layer.A06.Read.Static",
            IndexLayer.Fine => "Layer.A06.Read.Fine",
            IndexLayer.Coarse => "Layer.A06.Read.Coarse",
            IndexLayer.Large => "Layer.A06.Read.Large",
            _ => "Layer.A06.Read.Other"
        }, 1);
#endif
#if C2_ATOMIC_TEST
        global::WorldSpatial.V1.Contracts.X07StructureDiagnostics.Count("Bucket.Read.A06WriteOrQueryLookup", 1);
#endif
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
#if C2_ATOMIC_TEST
            global::WorldSpatial.V1.Contracts.X07StructureDiagnostics.Count("Legacy.Visit.Entity.CellMembershipIndex.297", 1);
#endif
            destination[written] = entity;
            written++;
#if C2_ATOMIC_TEST
            global::WorldSpatial.V1.Contracts.X07StructureDiagnostics.Count("Copy.BucketMember.A06", 1);
#endif
        }
        return new CellReadResult(CellReadStatus.Complete, required, written, Version);
    }

    /// <summary>从真实反向桶移除一个成员并记录实际写入逆操作；测试钩子可在写入前请求拒绝。</summary>
    private bool TryRemoveBucketMember(EntityHandle entity, CellKey cell)
    {
#if C2_ATOMIC_TEST
        if (BeforeBucketWrite is not null && BeforeBucketWrite(cell, entity))
        {
            return false;
        }
#endif
        HashSet<EntityHandle> bucket = buckets[cell];
#if C2_ATOMIC_TEST
        global::WorldSpatial.V1.Contracts.X07StructureDiagnostics.Count("Bucket.Read.A06WriteLookup", 1);
#endif
        if (!bucket.Remove(entity))
        {
            throw new InvalidOperationException("当前正式成员与反向桶不一致。");
        }
#if C2_ATOMIC_TEST
        global::WorldSpatial.V1.Contracts.X07StructureDiagnostics.Count("Bucket.Write.A06", 1);
        // 只计成功修改的桶成员，事务回滚不扣减。独立前缀避免重复计入原有 Bucket 汇总。
        X07StructureDiagnostics.Count(cell.Layer switch
        {
            IndexLayer.Static => "Layer.A06.Remove.Static",
            IndexLayer.Fine => "Layer.A06.Remove.Fine",
            IndexLayer.Coarse => "Layer.A06.Remove.Coarse",
            IndexLayer.Large => "Layer.A06.Remove.Large",
            _ => "Layer.A06.Remove.Other"
        }, 1);
#endif
        if (bucket.Count == 0)
        {
            buckets.Remove(cell);
#if C2_ATOMIC_TEST
            global::WorldSpatial.V1.Contracts.X07StructureDiagnostics.Count("Bucket.Write.A06Structure", 1);
#endif
        }
        return true;
    }

    /// <summary>向真实反向桶加入一个成员并记录实际写入逆操作；测试钩子可在写入前请求拒绝。</summary>
    private bool TryAddBucketMember(EntityHandle entity, CellKey cell)
    {
#if C2_ATOMIC_TEST
        if (BeforeBucketWrite is not null && BeforeBucketWrite(cell, entity))
        {
            return false;
        }
#endif
#if C2_ATOMIC_TEST
        global::WorldSpatial.V1.Contracts.X07StructureDiagnostics.Count("Bucket.Read.A06WriteOrQueryLookup", 1);
#endif
        if (!buckets.TryGetValue(cell, out HashSet<EntityHandle>? bucket))
        {
            bucket = new HashSet<EntityHandle>();
            buckets.Add(cell, bucket);
#if C2_ATOMIC_TEST
            global::WorldSpatial.V1.Contracts.X07StructureDiagnostics.Count("Bucket.Write.A06Structure", 1);
#endif
        }
        if (!bucket.Add(entity))
        {
            throw new InvalidOperationException("当前正式成员与反向桶不一致。");
        }
#if C2_ATOMIC_TEST
        global::WorldSpatial.V1.Contracts.X07StructureDiagnostics.Count("Bucket.Write.A06", 1);
        // 只计成功修改的桶成员，事务回滚不扣减。独立前缀避免重复计入原有 Bucket 汇总。
        X07StructureDiagnostics.Count(cell.Layer switch
        {
            IndexLayer.Static => "Layer.A06.Add.Static",
            IndexLayer.Fine => "Layer.A06.Add.Fine",
            IndexLayer.Coarse => "Layer.A06.Add.Coarse",
            IndexLayer.Large => "Layer.A06.Add.Large",
            _ => "Layer.A06.Add.Other"
        }, 1);
#endif
        return true;
    }

    /// <summary>事务活动时记录一次已成功真实写入的逆操作；普通无事务调用不写账。</summary>
    private void RecordUndo(MembershipUndoKind kind, EntityHandle entity, CellKey cell,
        HashSet<EntityHandle>? bucket, HashSet<CellKey>? forward)
    {
        if (!membershipTransactionActive)
        {
            return;
        }
        transactionUndo.Add(new MembershipUndoEntry
        {
            Kind = kind,
            Entity = entity,
            Cell = cell,
            Bucket = bucket,
            Forward = forward
        });
#if C2_ATOMIC_TEST
        global::WorldSpatial.V1.Contracts.X07StructureDiagnostics.Count("Spatial.Journal.Membership", 1);
#endif
    }

    /// <summary>仅新槽或升代写水位；事务内首次实际写入时保留校验读到的原值。</summary>
    private void WriteWatermark(EntityHandle entity, WatermarkBackup previous)
    {
        if (previous.Existed && previous.Generation == entity.Generation)
        {
            return;
        }
        generationWatermarks[entity.Slot] = entity.Generation;
    }

    /// <summary>按实际写入逆序执行一条成员事务逆操作，保持原集合引用与字典存在性。</summary>
    private void UndoMembershipWrite(MembershipUndoEntry entry)
    {
        switch (entry.Kind)
        {
            case MembershipUndoKind.BucketCreated:
                buckets.Remove(entry.Cell);
                break;
            case MembershipUndoKind.BucketMemberAdded:
                entry.Bucket!.Remove(entry.Entity);
                break;
            case MembershipUndoKind.BucketMemberRemoved:
                entry.Bucket!.Add(entry.Entity);
                break;
            case MembershipUndoKind.BucketRemoved:
                buckets.Add(entry.Cell, entry.Bucket!);
                break;
            case MembershipUndoKind.ForwardCellAdded:
                entry.Forward!.Remove(entry.Cell);
                break;
            case MembershipUndoKind.ForwardCellRemoved:
                entry.Forward!.Add(entry.Cell);
                break;
            case MembershipUndoKind.ForwardEntryCreated:
                memberships.Remove(entry.Entity);
                break;
            case MembershipUndoKind.ForwardEntryRemoved:
                memberships.Add(entry.Entity, entry.Forward!);
                break;
            default:
                throw new InvalidOperationException("未知成员事务逆操作。");
        }
    }

    /// <summary>校验并返回槽的写前水位；旧代或同槽旧代仍有正式成员时拒绝且不修改状态。</summary>
    private bool TryValidateGeneration(EntityHandle entity, out WatermarkBackup previous, out MembershipChangeStatus failure)
    {
        failure = MembershipChangeStatus.Applied;
        bool existed = generationWatermarks.TryGetValue(entity.Slot, out long watermark);
        previous = new WatermarkBackup
        {
            Existed = existed,
            Generation = watermark
        };
        if (!existed)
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
