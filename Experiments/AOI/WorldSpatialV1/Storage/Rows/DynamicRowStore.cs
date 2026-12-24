using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using WorldSpatial.V1.Contracts;
using WorldSpatial.V1.Ports;
using WorldSpatial.V1.Storage.Handles;

// 只有实际 A23/A24 宿主可接行事务；不向业务或任意外部程序集开放。
[assembly: InternalsVisibleTo("WorldSpatial.A23")]
[assembly: InternalsVisibleTo("WorldSpatial.A24")]

namespace WorldSpatial.V1.Storage.Rows;

/// <summary>动态实体的密集热行与独立冷体型存储；单写者，按稳定 Handle 校验归属并维护连续行关联。</summary>
/// <remarks>
/// Create/Remove/SetShape 在调用内直接提交存储状态并返回 WriteStatus.Queued，不等待外层 Tick 或发布；集成方必须在正式发布前保持这些写入对外不可见。
/// SetShape 只递增冷行 ShapeVersion，不改只读权威姿态的 RealPose.ShapeVersion；A03/A23 等集成方须明确哪一侧版本驱动几何失效并由谁推进。
/// </remarks>
public sealed class DynamicRowStore
{
    /// <summary>冷区单条体型配置及其独立形状版本，不随密集热行尾交换移动。</summary>
    private readonly record struct ColdRecord
    {
        /// <summary>冷区保存的体型配置。</summary>
        public ShapeConfig Shape { get; init; }

        /// <summary>该实体冷体型的版本；有效形状变化时递增。</summary>
        public long ShapeVersion { get; init; }

        /// <summary>按体型配置与形状版本创建冷记录。</summary>
        public ColdRecord(ShapeConfig shape, long shapeVersion)
        {
            Shape = shape;
            ShapeVersion = shapeVersion;
        }

        /// <summary>解构为体型配置与形状版本。</summary>
        public void Deconstruct(out ShapeConfig shape, out long shapeVersion)
        {
            shape = Shape;
            shapeVersion = ShapeVersion;
        }
    }

    private readonly WorldSession owner;
    private readonly ICommittedPoseReader poses;
    private readonly EntityHandleStore handles;
    private readonly Dictionary<EntityHandle, ColdRecord> coldRows;
    private readonly DenseHandleRows hotRows;
    private long coldShapeReads;

    /// <summary>创建绑定世界、会话与权威只读姿态视图的存储；身份分配和校验复用 A01 槽表。</summary>
    /// <param name="owner">本存储所属世界与会话；标识必须为正。</param>
    /// <param name="poses">权威姿态只读视图；坐标只从此读取，不在本存储建立可写坐标副本。</param>
    /// <param name="initialCapacity">初始预留热行数；只是预留，不是上限。</param>
    /// <param name="generationLimit">单槽最大已发代次上限；达到后槽位退休，不回绕。</param>
    public DynamicRowStore(WorldSession owner, ICommittedPoseReader poses, int initialCapacity = 16,
        long generationLimit = long.MaxValue)
    {
        if (owner.WorldId <= 0 || owner.SessionId <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(owner));
        }
        ArgumentNullException.ThrowIfNull(poses);
        if (initialCapacity < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(initialCapacity));
        }
        if (generationLimit <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(generationLimit));
        }
        this.owner = owner;
        this.poses = poses;
        handles = new EntityHandleStore(owner, initialCapacity, generationLimit);
        hotRows = new DenseHandleRows(handles, initialCapacity);
        coldRows = new Dictionary<EntityHandle, ColdRecord>(initialCapacity);
    }

    /// <summary>本存储绑定的世界与会话。</summary>
    public WorldSession Owner => owner;

    /// <summary>当前有效密集热行数；有效行连续位于 [0, Count)。</summary>
    public int Count => hotRows.Count;

    /// <summary>成功读取冷体型配置的累计次数，用于核对普通热读不访问冷区。</summary>
    public long ColdShapeReads => coldShapeReads;

    /// <summary>按业务 ID 查找当前已提交的稳定身份；未注册或已注销返回 false。</summary>
    public bool TryFindById(long entityId, out EntityHandle handle)
    {
        return handles.TryFindById(entityId, out handle);
    }

    /// <summary>创建实体身份并尾插热行与冷配置；无效形状、仍存活的重复业务 ID 或槽表冲突时返回 default，数组达到上限时抛 InvalidOperationException。</summary>
    public EntityHandle Create(long entityId, ShapeConfig shape)
    {
        if (!IsValidShape(shape))
        {
            return default;
        }
        int row = hotRows.Count;
        hotRows.Reserve(1);
        EntityHandle handle = handles.StageCreate(entityId, row);
        if (handle == default)
        {
            return default;
        }
        bool added = false;
        hotRows.BeginRowTransaction();
        try
        {
            coldRows.Add(handle, new ColdRecord(shape, 1));
            added = true;
            // 暂存身份已有对应行，先完成可撤的热行尾插，再安装身份映射。
            hotRows.Append(handle);
            handles.Commit();
            hotRows.CompleteRowTransaction();
            return handle;
        }
        catch
        {
            hotRows.RollbackRowTransaction();
            if (added)
            {
                coldRows.Remove(handle);
            }
            handles.AbortPending();
            throw;
        }
    }

    /// <summary>按稳定 Handle 移除行并解除冷配置；中项由当前尾行补位，仅修改行关联，不读取或改写冷体型。</summary>
    public WriteStatus Remove(EntityHandle handle)
    {
        if (!handles.TryResolveCommitted(handle, out int row) || (uint)row >= (uint)hotRows.Count || hotRows[row] != handle)
        {
            return WriteStatus.InvalidHandle;
        }
        if (!handles.StageRemove(handle))
        {
            return WriteStatus.InvalidHandle;
        }
        hotRows.BeginRowTransaction();
        try
        {
            if (!hotRows.TryRemove(handle, row))
            {
                hotRows.RollbackRowTransaction();
                handles.AbortPending();
                return WriteStatus.Conflict;
            }
            handles.Commit();
            // 只有身份与热行都安装成功后才移除原冷记录。
            coldRows.Remove(handle);
            hotRows.CompleteRowTransaction();
            return WriteStatus.Queued;
        }
        catch
        {
            hotRows.RollbackRowTransaction();
            handles.AbortPending();
            throw;
        }
    }

    /// <summary>按稳定 Handle 更新冷体型；即使位置未动也递增形状版本使旧几何结论失效，旧代与无效形状无副作用。</summary>
    public WriteStatus SetShape(EntityHandle handle, ShapeConfig shape)
    {
        if (!handles.TryResolveCommitted(handle, out int row) || (uint)row >= (uint)hotRows.Count || hotRows[row] != handle)
        {
            return WriteStatus.InvalidHandle;
        }
        if (!IsValidShape(shape))
        {
            return WriteStatus.InvalidInput;
        }
        if (!coldRows.TryGetValue(handle, out ColdRecord record))
        {
            return WriteStatus.Conflict;
        }
        if (record.Shape == shape)
        {
            return WriteStatus.Queued;
        }
        if (record.ShapeVersion == long.MaxValue)
        {
            return WriteStatus.Conflict;
        }
        coldRows[handle] = new ColdRecord(shape, record.ShapeVersion + 1);
        return WriteStatus.Queued;
    }

    /// <summary>按稳定 Handle 定位当前密集热行；无效、旧代、异世界或默认 Handle 返回 false。</summary>
    public bool TryGetHot(EntityHandle handle, out HotRow row)
    {
        if (handle == default || !handles.TryResolveCommitted(handle, out int index) ||
            (uint)index >= (uint)hotRows.Count || hotRows[index] != handle)
        {
            row = default;
            return false;
        }
        row = new HotRow(handle, index);
        return true;
    }

    /// <summary>按连续行下标读取热行；下标只在当前读取版本内有效，越界或空槽返回 false。</summary>
    public bool TryGetHotAt(int denseIndex, out HotRow row)
    {
        if ((uint)denseIndex >= (uint)hotRows.Count || hotRows[denseIndex] == default)
        {
            row = default;
            return false;
        }
        row = new HotRow(hotRows[denseIndex], denseIndex);
        return true;
    }

    /// <summary>经有效热行向权威只读视图取当前姿态；不写坐标副本，不访问冷区。</summary>
    public bool TryReadPose(EntityHandle handle, out RealPose pose)
    {
        if (!TryGetHot(handle, out _) || !poses.TryRead(handle, out RealPose read) || read.Owner != handle)
        {
            pose = default;
            return false;
        }
        pose = read;
        return true;
    }

    /// <summary>按稳定 Handle 读取冷体型与形状版本；先验证当前活体归属，不移动或复制冷记录。</summary>
    public bool TryGetCold(EntityHandle handle, out ColdShapeRow row)
    {
        if (!TryGetHot(handle, out _) || !coldRows.TryGetValue(handle, out ColdRecord record))
        {
            row = default;
            return false;
        }
        coldShapeReads++;
        row = new ColdShapeRow(handle, record.Shape, record.ShapeVersion);
        return true;
    }

    private static bool IsValidShape(ShapeConfig shape)
    {
        if (!Finite(shape.LocalCenter) || !Finite(shape.Size) ||
            !double.IsFinite(shape.Radius) || !double.IsFinite(shape.Height))
        {
            return false;
        }
        return shape.Kind switch
        {
            ShapeKind.Box => shape.Size.X >= 0 && shape.Size.Y >= 0 && shape.Size.Z >= 0,
            ShapeKind.Sphere => shape.Radius >= 0,
            ShapeKind.Capsule => shape.Radius >= 0 && shape.Height >= 2 * shape.Radius,
            _ => false
        };
    }

    private static bool Finite(Position point)
    {
        return double.IsFinite(point.X) && double.IsFinite(point.Y) && double.IsFinite(point.Z);
    }
}

/// <summary>在创建方的同一张句柄槽表上维护密集行。调用方负责暂存创建或删除并提交，尾行重映射失败时不改变行表。</summary>
public sealed class DenseHandleRows
{
    private readonly EntityHandleStore handles;
    private readonly List<EntityHandle> rows;
    private readonly List<RowUndo> rowUndo = new();
    private bool rowTransactionActive;
    private long previousTailSwaps;
    private long previousRemapFailures;

    /// <summary>一次真实行写入的前像：尾插只需原Count；删除还保存hole与原tail身份。</summary>
    private readonly struct RowUndo
    {
        public readonly int Count;
        public readonly int Row;
        public readonly EntityHandle Removed;
        public readonly EntityHandle Tail;

        public RowUndo(int count, int row, EntityHandle removed, EntityHandle tail)
        {
            Count = count;
            Row = row;
            Removed = removed;
            Tail = tail;
        }
    }

#if C2_ATOMIC_TEST
    /// <summary>仅测试用：真实行写入完成且撤销记录已保存后注入故障，生产构建没有此入口。</summary>
    internal Action<string>? AfterRowWrite { get; set; }
#endif

    public DenseHandleRows(EntityHandleStore handles, int capacity)
    {
        this.handles = handles ?? throw new ArgumentNullException(nameof(handles));
        rows = new List<EntityHandle>(capacity);
    }

    public int Count => rows.Count;

    public EntityHandle this[int index] => rows[index];

    public long TailSwaps { get; private set; }

    public long RemapFailures { get; private set; }

    public void Reserve(int additional)
    {
        rows.EnsureCapacity(checked(rows.Count + additional));
    }

    /// <summary>开启局部行事务；仅记真实行写入，不复制现有密集表。</summary>
    internal void BeginRowTransaction()
    {
        if (rowTransactionActive)
        {
            throw new InvalidOperationException("A dense row transaction is already active.");
        }
        rowTransactionActive = true;
        previousTailSwaps = TailSwaps;
        previousRemapFailures = RemapFailures;
    }

    /// <summary>在调用方确认有关写入全部成功后释放局部撤销记录；不提交其他域。</summary>
    internal void CompleteRowTransaction()
    {
        RequireRowTransaction();
        rowUndo.Clear();
        rowTransactionActive = false;
    }

    /// <summary>仅逆序恢复实际行写入和计数；调用方同时负责撤销身份表暂存行映射。</summary>
    internal void RollbackRowTransaction()
    {
        RequireRowTransaction();
        for (int i = rowUndo.Count - 1; i >= 0; i--)
        {
#if C2_ATOMIC_TEST
            global::WorldSpatial.V1.Contracts.X07StructureDiagnostics.Count("New.Visit.Local.DynamicRowStore.341", 1);
#endif
            RowUndo previous = rowUndo[i];
            if (previous.Row == previous.Count)
            {
                // 尾插：后续变化都已逐条复原，原Count即该尾插的下标。
                rows.RemoveAt(previous.Row);
            }
            else
            {
                // 删除：原数组空间不会因RemoveAt缩小，恢复原tail、hole及Count。
                rows.Add(previous.Tail);
                rows[previous.Row] = previous.Removed;
            }
        }
        TailSwaps = previousTailSwaps;
        RemapFailures = previousRemapFailures;
        rowUndo.Clear();
        rowTransactionActive = false;
    }

    private void RequireRowTransaction()
    {
        if (!rowTransactionActive)
        {
            throw new InvalidOperationException("No active dense row transaction.");
        }
    }

    public void Append(EntityHandle handle)
    {
        int count = rows.Count;
        if (handle == default || !handles.TryResolveRecordedRow(handle, out int recordedRow) || recordedRow != count)
        {
            throw new InvalidOperationException("Invalid dense row append identity or row.");
        }
        if (rowTransactionActive)
        {
            rowUndo.EnsureCapacity(checked(rowUndo.Count + 1));
        }
        rows.Add(handle);
#if C2_ATOMIC_TEST
        global::WorldSpatial.V1.Contracts.X07StructureDiagnostics.Count("Affected.DenseRow", 1);
#endif
        if (rowTransactionActive)
        {
            rowUndo.Add(new RowUndo(count, count, default, default));
#if C2_ATOMIC_TEST
            global::WorldSpatial.V1.Contracts.X07StructureDiagnostics.Count("New.Journal.DenseRow", 1);
#endif
#if C2_ATOMIC_TEST
            AfterRowWrite?.Invoke("append");
#endif
        }
    }

    public bool TryRemove(EntityHandle handle, int row)
    {
        if ((uint)row >= (uint)rows.Count || rows[row] != handle)
        {
            return false;
        }
        int last = rows.Count - 1;
        EntityHandle tail = rows[last];
        if (rowTransactionActive)
        {
            rowUndo.EnsureCapacity(checked(rowUndo.Count + 1));
        }
        if (row != last && !handles.StageRemap(tail, row))
        {
            RemapFailures++;
            return false;
        }
        if (rowTransactionActive)
        {
            rowUndo.Add(new RowUndo(rows.Count, row, handle, tail));
#if C2_ATOMIC_TEST
            global::WorldSpatial.V1.Contracts.X07StructureDiagnostics.Count("New.Journal.DenseRow", 1);
#endif
        }
        if (row != last)
        {
            rows[row] = tail;
#if C2_ATOMIC_TEST
            global::WorldSpatial.V1.Contracts.X07StructureDiagnostics.Count("Affected.DenseRow", 1);
#endif
            TailSwaps++;
        }
        rows.RemoveAt(last);
#if C2_ATOMIC_TEST
        global::WorldSpatial.V1.Contracts.X07StructureDiagnostics.Count("Affected.DenseRow", 1);
#endif
#if C2_ATOMIC_TEST
        if (rowTransactionActive)
        {
            AfterRowWrite?.Invoke(row == last ? "remove-tail" : "remove-swap");
        }
#endif
        return true;
    }
}
