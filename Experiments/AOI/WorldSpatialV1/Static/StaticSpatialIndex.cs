using System;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using WorldSpatial.V1.Contracts;

[assembly: InternalsVisibleTo("WorldSpatial.A24")]
[assembly: InternalsVisibleTo("WorldSpatial.StaticObservers")]
#if AOI_STATIC_TEST
[assembly: InternalsVisibleTo("WorldSpatial.T04.Static.Author")]
#endif

namespace WorldSpatial.V1.StaticIndex;

/// <summary>内部宿主区分静态实际变化、合法无差及失败，不能用旧bool推断。</summary>
internal enum StaticCommitStatus
{
    Unchanged,
    Changed,
    Rejected
}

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
    // 事务账仅随本次实际受影响的场景和成员增量增长，空批不启动。
    private readonly Dictionary<long, Dictionary<long, StaticObjectView>?> sceneBefore = new();
    private readonly List<MembershipUndo> membershipBefore = new();
    private (long Version, int Entities, long Epoch, long BucketAdds, long BucketRemoves,
        long LargeAdds, long LargeRemoves) metadataBefore;
    private bool commitActive;
    // 工作与已提交成员差双缓冲：工作区仅当前活动批，成功后交换并清旧工作。
    private List<StaticMembershipDelta> membershipWork = new();
    private List<StaticMembershipDelta> membershipCommitted = new();
#if AOI_STATIC_TEST
    // 独立真故障：只在真实成员写及计数已发生后调用；普通构建无此入口。
    internal Action? AfterStagedMembershipWrite { get; set; }
    internal long CommittedEpochForTest => nextEpoch;
    internal long IssuedEpochForTest => IssuedEpoch;
    internal void SetVersionForTest(long version) => Version = version;
#endif

    /// <summary>当前活动批已真实写入的成员差；借用只读，仅在本批未结束前有效。</summary>
    internal ReadOnlySpan<StaticMembershipDelta> PreparedMembershipChanges => CollectionsMarshal.AsSpan(membershipWork);

    /// <summary>最近一次成功提交绑定的成员差，借用只读并有效至下次成功提交；拒绝、回滚和未变批不改变它。</summary>
    internal ReadOnlySpan<StaticMembershipDelta> LastCommittedMembershipChanges => CollectionsMarshal.AsSpan(membershipCommitted);

    private readonly struct MembershipUndo
    {
        public MembershipUndo(StaticKey key, BakedCell cell, HashSet<StaticKey>? previousBucket,
            bool wasPresent, bool isLarge)
        {
            Key = key;
            Cell = cell;
            PreviousBucket = previousBucket;
            WasPresent = wasPresent;
            IsLarge = isLarge;
        }

        public StaticKey Key { get; }
        public BakedCell Cell { get; }
        public HashSet<StaticKey>? PreviousBucket { get; }
        public bool WasPresent { get; }
        public bool IsLarge { get; }
    }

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
        if (importing || commitActive || IssuedEpoch == long.MaxValue || Version == long.MaxValue)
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
            long epoch = IssuedEpoch + 1;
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
        if (importing || commitActive || Version == long.MaxValue)
        {
            return WriteStatus.Conflict;
        }
        int staged = IndexOfStagedImport(sceneId);
        if (staged >= 0)
        {
            stagedImports.RemoveAt(staged);
            return WriteStatus.Queued;
        }
        if (stagedUnloads.Contains(sceneId))
        {
            return WriteStatus.InvalidInput;
        }
        if (!scenes.ContainsKey(sceneId))
        {
            return WriteStatus.InvalidInput;
        }
        stagedUnloads.Add(sceneId);
        return WriteStatus.Queued;
    }

    // 已承认的发布高水位与已发（含失败、取消）代次分离；两条导入路径使用同一发代序列。
    private long IssuedEpoch => Math.Max(nextEpoch, draftEpoch);

    /// <summary>丢弃全部未提交静态操作；已发代次不复活，已提交元数据保持不变。</summary>
    public void AbortStaged()
    {
        if (importing)
        {
            throw new InvalidOperationException("Static package readers cannot abort the staged batch.");
        }
        RollbackStagedCommit();
    }

    /// <summary>兼容直接提交；宿主必须使用内部三态入口以区别失败与无差。</summary>
    public bool CommitStaged()
    {
        StaticCommitStatus status = BeginStagedCommit();
        if (status != StaticCommitStatus.Changed)
        {
            return false;
        }
        CompleteStagedCommit();
        return true;
    }

    /// <summary>真实写入当前静态批，保留局部撤销账至宿主最终确认；合法空批不建账。</summary>
    internal StaticCommitStatus BeginStagedCommit()
    {
        if (importing || commitActive)
        {
            return StaticCommitStatus.Rejected;
        }
        membershipWork.Clear();
        if (stagedImports.Count == 0 && stagedUnloads.Count == 0)
        {
            return StaticCommitStatus.Unchanged;
        }
        if (!ValidateStagedCommit())
        {
            ClearStaged();
            return StaticCommitStatus.Rejected;
        }

        metadataBefore = (Version, EntityCount, nextEpoch, BucketAdds, BucketRemoves, LargeAdds, LargeRemoves);
        commitActive = true;
        try
        {
            if (!ApplyStagedChanges())
            {
                RollbackStagedCommit();
                return StaticCommitStatus.Rejected;
            }
            Version++;
            return StaticCommitStatus.Changed;
        }
        catch
        {
            RollbackStagedCommit();
            throw;
        }
    }

    /// <summary>仅宿主整体成功后确认静态实际写；不重新读外部包或再次写成员。</summary>
    internal void CompleteStagedCommit()
    {
        if (!commitActive)
        {
            return;
        }
        ClearStaged();
        ClearCommitJournal();
        (membershipWork, membershipCommitted) = (membershipCommitted, membershipWork);
        membershipWork.Clear();
    }

    /// <summary>丢弃失败批，反序还原实际桶成员及原始场景引用，保持已发代次不可重用。</summary>
    internal void RollbackStagedCommit()
    {
        if (commitActive)
        {
            for (int i = membershipBefore.Count - 1; i >= 0; i--)
            {
#if C2_ATOMIC_TEST
                global::WorldSpatial.V1.Contracts.X07StructureDiagnostics.Count("New.Visit.Local.StaticSpatialIndex.258", 1);
#endif
                RestoreMembership(membershipBefore[i]);
            }
            foreach (var entry in sceneBefore)
            {
#if C2_ATOMIC_TEST
                global::WorldSpatial.V1.Contracts.X07StructureDiagnostics.Count("New.Visit.Local.StaticSpatialIndex.262", 1);
#endif
                if (entry.Value is null)
                {
                    scenes.Remove(entry.Key);
                }
                else
                {
                    scenes[entry.Key] = entry.Value;
                }
            }
            (Version, EntityCount, nextEpoch, BucketAdds, BucketRemoves, LargeAdds, LargeRemoves) = metadataBefore;
            ClearCommitJournal();
        }
        membershipWork.Clear();
        ClearStaged();
    }

    private bool ValidateStagedCommit()
    {
        if (Version == long.MaxValue)
        {
            return false;
        }
        long entityCount = EntityCount;
        foreach (long sceneId in stagedUnloads)
        {
#if C2_ATOMIC_TEST
            global::WorldSpatial.V1.Contracts.X07StructureDiagnostics.Count("Legacy.Visit.Local.StaticSpatialIndex.287", 1);
#endif
            if (!scenes.TryGetValue(sceneId, out var scene))
            {
                return false;
            }
            entityCount -= scene.Count;
        }
        foreach (StagedImport pending in stagedImports)
        {
#if C2_ATOMIC_TEST
            global::WorldSpatial.V1.Contracts.X07StructureDiagnostics.Count("New.Visit.Local.StaticSpatialIndex.295", 1);
#endif
            if (scenes.ContainsKey(pending.SceneId) && !stagedUnloads.Contains(pending.SceneId))
            {
                return false;
            }
            entityCount += pending.Records.Count;
        }
        return entityCount >= 0 && entityCount <= int.MaxValue;
    }

    private bool ApplyStagedChanges()
    {
        foreach (long sceneId in stagedUnloads)
        {
#if C2_ATOMIC_TEST
            global::WorldSpatial.V1.Contracts.X07StructureDiagnostics.Count("New.Visit.Local.StaticSpatialIndex.308", 1);
#endif
            if (!scenes.TryGetValue(sceneId, out var scene))
            {
                return false;
            }
#if C2_ATOMIC_TEST
            if (sceneBefore.TryAdd(sceneId, scene))
            {
                global::WorldSpatial.V1.Contracts.X07StructureDiagnostics.Count("Spatial.Journal.StaticScene", 1);
            }
#else
            sceneBefore.TryAdd(sceneId, scene);
#endif
            if (!scenes.Remove(sceneId))
            {
                return false;
            }
            foreach (StaticObjectView item in scene.Values)
            {
#if C2_ATOMIC_TEST
                global::WorldSpatial.V1.Contracts.X07StructureDiagnostics.Count("New.Visit.Local.StaticSpatialIndex.319", 1);
#endif
                if (!TryWriteStagedMembership(item, adding: false))
                {
                    return false;
                }
            }
            EntityCount -= scene.Count;
        }
        foreach (StagedImport pending in stagedImports)
        {
#if C2_ATOMIC_TEST
            global::WorldSpatial.V1.Contracts.X07StructureDiagnostics.Count("New.Visit.Local.StaticSpatialIndex.328", 1);
#endif
            // 重载同场景时原引用已由卸载记录，不能用新值覆盖首写账。
#if C2_ATOMIC_TEST
            if (sceneBefore.TryAdd(pending.SceneId, null))
            {
                global::WorldSpatial.V1.Contracts.X07StructureDiagnostics.Count("Spatial.Journal.StaticScene", 1);
            }
#else
            sceneBefore.TryAdd(pending.SceneId, null);
#endif
            if (!scenes.TryAdd(pending.SceneId, pending.Records))
            {
                return false;
            }
            foreach (StaticObjectView item in pending.Records.Values)
            {
#if C2_ATOMIC_TEST
                global::WorldSpatial.V1.Contracts.X07StructureDiagnostics.Count("New.Visit.Entity.StaticSpatialIndex.336", 1);
#endif
                if (!TryWriteStagedMembership(item, adding: true))
                {
                    return false;
                }
            }
            EntityCount += pending.Records.Count;
            nextEpoch = Math.Max(nextEpoch, pending.Epoch);
        }
        return true;
    }

    private bool TryWriteStagedMembership(StaticObjectView item, bool adding)
    {
        if (item.IsLarge)
        {
            bool present = large.Contains(item.Key);
            if (present == adding)
            {
                return false;
            }
            membershipBefore.Add(new MembershipUndo(item.Key, default, null, present, true));
#if C2_ATOMIC_TEST
            global::WorldSpatial.V1.Contracts.X07StructureDiagnostics.Count("Spatial.Journal.StaticMembership", 1);
#endif
            if (adding ? !large.Add(item.Key) : !large.Remove(item.Key))
            {
                return false;
            }
            if (adding)
            {
                LargeAdds = checked(LargeAdds + 1);
#if C2_ATOMIC_TEST
                global::WorldSpatial.V1.Contracts.X07StructureDiagnostics.Count("Bucket.Write.StaticLarge", 1);
#endif
            }
            else
            {
                LargeRemoves = checked(LargeRemoves + 1);
#if C2_ATOMIC_TEST
                global::WorldSpatial.V1.Contracts.X07StructureDiagnostics.Count("Bucket.Write.StaticLarge", 1);
#endif
            }
            foreach (BakedCell cell in item.Cells)
            {
#if C2_ATOMIC_TEST
                global::WorldSpatial.V1.Contracts.X07StructureDiagnostics.Count("New.Visit.Cell.StaticSpatialIndex.371", 1);
#endif
                membershipWork.Add(new StaticMembershipDelta(item.Key, cell, adding));
            }
#if AOI_STATIC_TEST
            AfterStagedMembershipWrite?.Invoke();
#endif
            return true;
        }
        foreach (BakedCell cell in item.Cells)
        {
#if C2_ATOMIC_TEST
            global::WorldSpatial.V1.Contracts.X07StructureDiagnostics.Count("New.Visit.Cell.StaticSpatialIndex.380", 1);
#endif
            buckets.TryGetValue(cell, out var members);
            bool present = members?.Contains(item.Key) ?? false;
            if (present == adding)
            {
                return false;
            }
            membershipBefore.Add(new MembershipUndo(item.Key, cell, members, present, false));
#if C2_ATOMIC_TEST
            global::WorldSpatial.V1.Contracts.X07StructureDiagnostics.Count("Spatial.Journal.StaticMembership", 1);
#endif
            if (adding)
            {
                if (members is null)
                {
                    members = new HashSet<StaticKey>();
                    buckets.Add(cell, members);
                }
                if (!members.Add(item.Key))
                {
                    return false;
                }
                BucketAdds = checked(BucketAdds + 1);
#if C2_ATOMIC_TEST
                global::WorldSpatial.V1.Contracts.X07StructureDiagnostics.Count("Bucket.Write.Static", 1);
#endif
            }
            else
            {
                if (!members!.Remove(item.Key))
                {
                    return false;
                }
                if (members.Count == 0)
                {
                    buckets.Remove(cell);
                }
                BucketRemoves = checked(BucketRemoves + 1);
#if C2_ATOMIC_TEST
                global::WorldSpatial.V1.Contracts.X07StructureDiagnostics.Count("Bucket.Write.Static", 1);
#endif
            }
            membershipWork.Add(new StaticMembershipDelta(item.Key, cell, adding));
#if AOI_STATIC_TEST
            AfterStagedMembershipWrite?.Invoke();
#endif
        }
        return true;
    }

    private void RestoreMembership(MembershipUndo undo)
    {
        if (undo.IsLarge)
        {
            if (undo.WasPresent)
            {
                large.Add(undo.Key);
            }
            else
            {
                large.Remove(undo.Key);
            }
            return;
        }
        if (undo.WasPresent)
        {
            // 空桶曾被移除时重新挂回原HashSet；逆序保证后来的新桶已撤。
            var original = undo.PreviousBucket!;
            buckets[undo.Cell] = original;
            original.Add(undo.Key);
        }
        else if (buckets.TryGetValue(undo.Cell, out var members))
        {
            members.Remove(undo.Key);
            if (undo.PreviousBucket is null && members.Count == 0)
            {
                buckets.Remove(undo.Cell);
            }
        }
    }

    private void ClearStaged()
    {
        stagedImports.Clear();
        stagedUnloads.Clear();
    }

    private void ClearCommitJournal()
    {
        sceneBefore.Clear();
        membershipBefore.Clear();
        commitActive = false;
    }

    /// <summary>主事务内安装完整场景。Queued 表示当前后端已接受，外观仅于整帧提交后对外发布。</summary>
    public WriteStatus Import(IStaticSceneData package)
    {
        if (package is null)
        {
            return WriteStatus.InvalidInput;
        }
        if (importing || commitActive || IssuedEpoch == long.MaxValue || Version == long.MaxValue)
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
            long epoch = IssuedEpoch + 1;
            Dictionary<long, StaticObjectView>? records = SceneLoader.Read(package, Owner, sceneId, epoch, threshold);
            if (records is null || records.Count > int.MaxValue - EntityCount)
            {
                return WriteStatus.InvalidInput;
            }
            // 所有包回调均已完成；下方只访问本地校验过的不可变快照。
            scenes.Add(sceneId, records);
            foreach (StaticObjectView item in records.Values)
            {
#if C2_ATOMIC_TEST
                global::WorldSpatial.V1.Contracts.X07StructureDiagnostics.Count("Legacy.Visit.Entity.StaticSpatialIndex.494", 1);
#endif
                AddMembership(item);
            }
            EntityCount += records.Count;
            nextEpoch = epoch;
            draftEpoch = epoch;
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
        if (importing || commitActive || Version == long.MaxValue)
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
        if (importing || commitActive || Version == long.MaxValue)
        {
            return WriteStatus.Conflict;
        }
        if (!scenes.Remove(sceneId, out var scene))
        {
            return WriteStatus.InvalidInput;
        }
        foreach (StaticObjectView item in scene.Values)
        {
#if C2_ATOMIC_TEST
            global::WorldSpatial.V1.Contracts.X07StructureDiagnostics.Count("Legacy.Visit.Local.StaticSpatialIndex.560", 1);
#endif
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
#if C2_ATOMIC_TEST
            global::WorldSpatial.V1.Contracts.X07StructureDiagnostics.Count("Legacy.Visit.Cell.StaticSpatialIndex.582", 1);
#endif
            if (buckets.TryGetValue(cell, out var members))
            {
                destination.UnionWith(members);
            }
        }
        foreach (StaticKey key in large)
        {
#if C2_ATOMIC_TEST
            global::WorldSpatial.V1.Contracts.X07StructureDiagnostics.Count("Legacy.Visit.Local.StaticSpatialIndex.589", 1);
#endif
            StaticObjectView item = scenes[key.SceneId][key.LocalId];
            foreach (BakedCell cell in cells)
            {
#if C2_ATOMIC_TEST
                global::WorldSpatial.V1.Contracts.X07StructureDiagnostics.Count("Legacy.Visit.Cell.StaticSpatialIndex.592", 1);
#endif
                if (item.Occupies(cell))
                {
                    destination.Add(key);
                    break;
                }
            }
        }
    }

    /// <summary>只探查调用方传入的实际普通格；返回实际桶读取次数，不访问Large。</summary>
    internal int QueryOrdinaryCells(ReadOnlySpan<BakedCell> cells, HashSet<StaticKey> destination)
    {
        PrepareQueryDestination(destination);
        foreach (BakedCell cell in cells)
        {
#if C2_ATOMIC_TEST
            global::WorldSpatial.V1.Contracts.X07StructureDiagnostics.Count("New.Visit.Cell.StaticSpatialIndex.607", 1);
#endif
            if (buckets.TryGetValue(cell, out var members))
            {
                foreach (StaticKey key in members)
                {
#if C2_ATOMIC_TEST
                    global::WorldSpatial.V1.Contracts.X07StructureDiagnostics.Count("New.Visit.Local.StaticSpatialIndex.611", 1);
#endif
                    destination.Add(key);
                }
            }
        }
        return cells.Length;
    }

    /// <summary>整个变化格批次只扫描一次Large候选；根据冻结实际S去重返回，统计实际扫描数。</summary>
    internal int QueryLargeCells(ReadOnlySpan<BakedCell> cells, HashSet<BakedCell> changedSet,
        HashSet<StaticKey> destination)
    {
        PrepareQueryDestination(destination);
        if (cells.IsEmpty)
        {
            return 0;
        }
        int scanned = 0;
        foreach (StaticKey key in large)
        {
#if C2_ATOMIC_TEST
            global::WorldSpatial.V1.Contracts.X07StructureDiagnostics.Count("New.Visit.Local.StaticSpatialIndex.629", 1);
#endif
            scanned++;
            StaticObjectView item = scenes[key.SceneId][key.LocalId];
            // cells 与 changedSet 是同一批唯一变化格。遍历较短一侧，始终按实际占格求交。
            bool scanOccupied = changedSet.Count >= item.CellCount;
            ReadOnlySpan<BakedCell> probes = scanOccupied ? item.Cells : cells;
            foreach (BakedCell cell in probes)
            {
#if C2_ATOMIC_TEST
                global::WorldSpatial.V1.Contracts.X07StructureDiagnostics.Count("New.Visit.Cell.StaticSpatialIndex.633", 1);
#endif
                if (scanOccupied ? changedSet.Contains(cell) : item.Occupies(cell))
                {
                    destination.Add(key);
                    break;
                }
            }
        }
        return scanned;
    }

    private static void PrepareQueryDestination(HashSet<StaticKey> destination)
    {
        ArgumentNullException.ThrowIfNull(destination);
        if (!ReferenceEquals(destination.Comparer, EqualityComparer<StaticKey>.Default))
        {
            throw new ArgumentException("The destination must use the default full static-key comparer.", nameof(destination));
        }
        destination.Clear();
    }

    private bool HasStagedImport(long sceneId)
    {
        return IndexOfStagedImport(sceneId) >= 0;
    }

    private int IndexOfStagedImport(long sceneId)
    {
        for (int i = 0; i < stagedImports.Count; i++)
        {
#if C2_ATOMIC_TEST
            global::WorldSpatial.V1.Contracts.X07StructureDiagnostics.Count("Legacy.Visit.Local.StaticSpatialIndex.662", 1);
#endif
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
#if C2_ATOMIC_TEST
            global::WorldSpatial.V1.Contracts.X07StructureDiagnostics.Count("Legacy.Visit.Cell.StaticSpatialIndex.680", 1);
#endif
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
#if C2_ATOMIC_TEST
            global::WorldSpatial.V1.Contracts.X07StructureDiagnostics.Count("Legacy.Visit.Cell.StaticSpatialIndex.700", 1);
#endif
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
