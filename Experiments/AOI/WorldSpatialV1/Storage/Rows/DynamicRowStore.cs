using System;
using System.Collections.Generic;
using WorldSpatial.V1.Contracts;
using WorldSpatial.V1.Ports;
using WorldSpatial.V1.Storage.Handles;

namespace WorldSpatial.V1.Storage.Rows;

/// <summary>动态实体的密集热行与独立冷体型存储；单写者，按稳定 Handle 校验归属并维护连续行关联。</summary>
public sealed class DynamicRowStore
{
    /// <summary>冷区单条体型配置及其独立形状版本，不随密集热行尾交换移动。</summary>
    private readonly record struct ColdRecord(ShapeConfig Shape, long ShapeVersion);

    private readonly WorldSession owner;
    private readonly ICommittedPoseReader poses;
    private readonly EntityHandleStore handles;
    private readonly Dictionary<EntityHandle, ColdRecord> coldRows;
    private EntityHandle[] hotRows;
    private int count;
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
        hotRows = new EntityHandle[initialCapacity];
        coldRows = new Dictionary<EntityHandle, ColdRecord>(initialCapacity);
    }

    /// <summary>本存储绑定的世界与会话。</summary>
    public WorldSession Owner => owner;

    /// <summary>当前有效密集热行数；有效行连续位于 [0, Count)。</summary>
    public int Count => count;

    /// <summary>成功读取冷体型配置的累计次数，用于核对普通热读不访问冷区。</summary>
    public long ColdShapeReads => coldShapeReads;

    /// <summary>按业务 ID 查找当前已提交的稳定身份；未注册或已注销返回 false。</summary>
    public bool TryFindById(long entityId, out EntityHandle handle)
    {
        return handles.TryFindById(entityId, out handle);
    }

    /// <summary>创建实体身份并尾插热行与冷配置；无效形状、仍存活的重复业务 ID 或满容量时返回 default。</summary>
    public EntityHandle Create(long entityId, ShapeConfig shape)
    {
        if (!IsValidShape(shape))
        {
            return default;
        }
        int row = count;
        EnsureCapacity(row + 1);
        EntityHandle handle = handles.StageCreate(entityId, row);
        if (handle == default)
        {
            return default;
        }
        bool added = false;
        try
        {
            coldRows.Add(handle, new ColdRecord(shape, 1));
            added = true;
            hotRows[row] = handle;
            count = row + 1;
            handles.Commit();
            return handle;
        }
        catch
        {
            if (added)
            {
                coldRows.Remove(handle);
            }
            hotRows[row] = default;
            count = row;
            handles.AbortPending();
            throw;
        }
    }

    /// <summary>按稳定 Handle 移除行并解除冷配置；中项由当前尾行补位，仅修改行关联，不读取或改写冷体型。</summary>
    public WriteStatus Remove(EntityHandle handle)
    {
        if (!handles.TryResolveCommitted(handle, out int row) || (uint)row >= (uint)count || hotRows[row] != handle)
        {
            return WriteStatus.InvalidHandle;
        }
        int last = count - 1;
        if (!handles.StageRemove(handle))
        {
            return WriteStatus.InvalidHandle;
        }
        EntityHandle tail = hotRows[last];
        if (row != last)
        {
            if (!handles.StageRemap(tail, row))
            {
                handles.AbortPending();
                return WriteStatus.Conflict;
            }
            hotRows[row] = tail;
        }
        hotRows[last] = default;
        coldRows.Remove(handle);
        count = last;
        handles.Commit();
        return WriteStatus.Queued;
    }

    /// <summary>按稳定 Handle 更新冷体型；即使位置未动也递增形状版本使旧几何结论失效，旧代与无效形状无副作用。</summary>
    public WriteStatus SetShape(EntityHandle handle, ShapeConfig shape)
    {
        if (!handles.TryResolveCommitted(handle, out int row) || (uint)row >= (uint)count || hotRows[row] != handle)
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
            (uint)index >= (uint)count || hotRows[index] != handle)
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
        if ((uint)denseIndex >= (uint)count || hotRows[denseIndex] == default)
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

    private void EnsureCapacity(int needed)
    {
        if (needed <= hotRows.Length)
        {
            return;
        }
        int length = (int)Math.Min(Array.MaxLength, Math.Max(needed, Math.Max(4L, 2L * hotRows.Length)));
        if (needed > length)
        {
            throw new InvalidOperationException("The dense row store is full.");
        }
        Array.Resize(ref hotRows, length);
    }
}
