using System;
using System.Collections.Generic;
using WorldSpatial.V1.Contracts;
using WorldSpatial.V1.Ports;

// A08 复用本次重核的紧盒，A16 使用精判读账，A23/A24 管理外层几何事务。
[assembly: System.Runtime.CompilerServices.InternalsVisibleTo("WorldSpatial.A08")]
[assembly: System.Runtime.CompilerServices.InternalsVisibleTo("WorldSpatial.A16")]
[assembly: System.Runtime.CompilerServices.InternalsVisibleTo("WorldSpatial.A23")]
[assembly: System.Runtime.CompilerServices.InternalsVisibleTo("WorldSpatial.A24")]

namespace WorldSpatial.V1.Geometry;

/// <summary>由权威姿态、冷形状与余量直接算出的保守登记外接盒标量；不物化也不缓存精确 B。</summary>
public readonly record struct RegistrationExtent
{
    public RegistrationExtent(GeometryVersionKey version, WorldBounds bounds)
    {
        Version = version;
        Bounds = bounds;
    }

    public GeometryVersionKey Version { get; }
    public WorldBounds Bounds { get; }
}

/// <summary>
/// 单写者的按需几何提供者：普通登记只需保守标量时直接按参考几何计算，确需精判时才为当前实体几何版本
/// 构建一次 B 并供同版调用者共享；姿态/形状修订、内容变化或注销立即使旧缓存失效，不触碰空间桶。
/// </summary>
public sealed class OnDemandGeometry
{
    private readonly Dictionary<EntityHandle, BodyGeometry> bodies = new();
    private readonly PrecisionReadLedger precisionRead = new();
    private readonly PrecisionReadLedger geometryTransaction = new();

    /// <summary>已物化精确 B 的累计次数；仅计算保守标量不计入。</summary>
    public long BodyBuildCount { get; private set; }
    /// <summary>同一实体同一修订重复取得 B 而共享旧实例的次数。</summary>
    public long BodyReuseCount { get; private set; }
    /// <summary>因修订、内容变化或显式注销淘汰旧 B 缓存的次数。</summary>
    public long BodyInvalidationCount { get; private set; }
    /// <summary>直接计算保守登记标量的次数。</summary>
    public long RegistrationScalarCount { get; private set; }
    /// <summary>当前保留的按需 B 条目数。</summary>
    public int CachedBodyCount => bodies.Count;

    /// <summary>
    /// 由权威真实姿态、冷形状与扩展余量直接计算保守登记外接盒；不读取、不构建也不改变 B 缓存。
    /// 非法姿态、非法形状、负余量或溢出到非有限边界时抛出 ArgumentOutOfRangeException。
    /// </summary>
    public RegistrationExtent ComputeRegistrationExtent(RealPose pose, ShapeConfig shape, double margin)
    {
        ValidatePose(pose);
        if (!double.IsFinite(margin) || margin < 0)
        {
            // 正常路径由 ComputeBounds 首先校验形状，余量非法时也要优先报告形状错误。
            ShapeGeometry.ValidateShape(shape);
            throw new ArgumentOutOfRangeException(nameof(margin));
        }
        WorldBounds bounds = ShapeGeometry.ComputeBounds(shape, pose.Position, pose.Orientation);
        return FinishRegistrationExtent(pose, bounds, margin);
    }

    /// <summary>调用方已校验姿态、形状与余量，并用同一姿态和形状计算了紧盒。扩展成功后才记一次登记。</summary>
    internal RegistrationExtent FinishRegistrationExtent(RealPose pose, WorldBounds bounds, double margin)
    {
        WorldBounds result = FinishRegistrationBounds(bounds, margin);
        return new RegistrationExtent(CreateKey(pose), result);
    }

    /// <summary>使用已校验的紧盒和余量完成扩边。仅需边界的调用方无需传入姿态或生成版本键。</summary>
    internal WorldBounds FinishRegistrationBounds(WorldBounds bounds, double margin)
    {
        if (margin > 0)
        {
            bounds = bounds.Expand(margin);
        }
        if (!bounds.IsValid)
        {
            // 保留完整登记入口的原异常参数名。
            throw new ArgumentOutOfRangeException("pose");
        }
        RegistrationScalarCount++;
        return bounds;
    }

    /// <summary>
    /// 按当前权威姿态与冷形状取得精确 B：同实体同修订及相同输入时复用同一只读实例，否则构建新实例并淘汰旧缓存。
    /// 非法姿态、非法形状或不可表示边界时抛出 ArgumentOutOfRangeException 且不改变现有缓存与计数。
    /// </summary>
    public BodyGeometry GetBody(RealPose pose, ShapeConfig shape)
    {
        ValidatePose(pose);
        ShapeGeometry.ValidateShape(shape);
        GeometryVersionKey key = CreateKey(pose);
        bool hasExisting = bodies.TryGetValue(pose.Owner, out BodyGeometry? existing);
        if (hasExisting && existing is not null && existing.Version == key && existing.Matches(pose, shape))
        {
            BodyReuseCount++;
            return existing;
        }
        BodyGeometry body = new BodyGeometry(shape, pose.Position, pose.Orientation, key);
        if (!body.Bounds.IsValid)
        {
            throw new ArgumentOutOfRangeException(nameof(pose));
        }
        RecordBodyBefore(pose.Owner, existing);
        if (hasExisting)
        {
            bodies.Remove(pose.Owner);
            BodyInvalidationCount++;
        }

        bodies.Add(pose.Owner, body);
        BodyBuildCount++;
        return body;
    }

    /// <summary>注销指定稳定实体的当前按需 B 缓存；不存在的有效实体返回 false 且不增加失效计数。</summary>
    public bool Invalidate(EntityHandle entity)
    {
        if (!ShapeGeometry.IsValidEntityIdentity(entity))
        {
            throw new ArgumentOutOfRangeException(nameof(entity));
        }
        if ((precisionRead.IsActive || geometryTransaction.IsActive) && bodies.TryGetValue(entity, out BodyGeometry? previous))
        {
            RecordBodyBefore(entity, previous);
        }

        if (!bodies.Remove(entity))
        {
            return false;
        }
        BodyInvalidationCount++;
        return true;
    }

    /// <summary>
    /// 开始一次精判读账：备份当前 BodyBuildCount、BodyReuseCount、BodyInvalidationCount、RegistrationScalarCount，
    /// 此后到结束前只记录被实际新建、替换或删除的实体及其原只读 B 引用。同一实例同时只允许一次活动读账，重入抛出
    /// InvalidOperationException 且不改变已有账目；读账不复制缓存，也不改变普通调用的结果。
    /// </summary>
    internal void BeginPrecisionRead()
    {
        precisionRead.Begin(BodyBuildCount, BodyReuseCount, BodyInvalidationCount, RegistrationScalarCount);
    }

    /// <summary>
    /// 结束当前精判读账。keep 为 true 时只丢弃账目，保留期间的写入与计数；为 false 时把四个计数写回开始时的值，
    /// 并把账内每个实体恢复为原引用，原本没有缓存的实体移除。无活动读账时抛出 InvalidOperationException。
    /// 调用方失败时负责在 finally 中以 keep=false 结束。
    /// </summary>
    internal void EndPrecisionRead(bool keep)
    {
        EndLedger(precisionRead, keep);
    }

    /// <summary>开启外层几何事务；P06单次临时读账可在其内独立起止，不丢失首次写前像。</summary>
    internal void BeginGeometryTransaction()
    {
        if (precisionRead.IsActive)
        {
            throw new InvalidOperationException("Cannot begin a geometry transaction during a precision read.");
        }

        geometryTransaction.Begin(BodyBuildCount, BodyReuseCount, BodyInvalidationCount, RegistrationScalarCount);
    }

    /// <summary>确认外层实际几何写入及计数，不做全缓存清理。</summary>
    internal void CompleteGeometryTransaction()
    {
        RequireNoPrecisionRead();
        EndLedger(geometryTransaction, true);
    }

    /// <summary>恢复外层实际触及B及四计数，未触及的原缓存引用原样保留。</summary>
    internal void RollbackGeometryTransaction()
    {
        RequireNoPrecisionRead();
        EndLedger(geometryTransaction, false);
    }

    private void RequireNoPrecisionRead()
    {
        if (precisionRead.IsActive)
        {
            throw new InvalidOperationException("A precision read is still active.");
        }
    }

    private void RecordBodyBefore(EntityHandle entity, BodyGeometry? previous)
    {
        if (precisionRead.IsActive)
        {
            precisionRead.RecordFirstTouch(entity, previous);
        }

        if (geometryTransaction.IsActive)
        {
            geometryTransaction.RecordFirstTouch(entity, previous);
        }
    }

    private void EndLedger(PrecisionReadLedger ledger, bool keep)
    {
        if (!ledger.IsActive)
        {
            throw new InvalidOperationException("Geometry ledger is not active.");
        }

        if (!keep)
        {
            BodyBuildCount = ledger.BodyBuildCount;
            BodyReuseCount = ledger.BodyReuseCount;
            BodyInvalidationCount = ledger.BodyInvalidationCount;
            RegistrationScalarCount = ledger.RegistrationScalarCount;
            foreach (KeyValuePair<EntityHandle, BodyGeometry?> entry in ledger.Touched)
            {
#if C2_ATOMIC_TEST
                global::WorldSpatial.V1.Contracts.X07StructureDiagnostics.Count("New.Visit.Entity.OnDemandGeometry.203", 1);
#endif
                if (entry.Value is null)
                {
                    bodies.Remove(entry.Key);
                }
                else
                {
                    bodies[entry.Key] = entry.Value;
                }
            }
        }

        ledger.End();
    }

    private static GeometryVersionKey CreateKey(RealPose pose)
    {
        return new GeometryVersionKey(pose.Owner, pose.PoseVersion, pose.ShapeVersion);
    }

    private static void ValidatePose(RealPose pose)
    {
        if (!ShapeGeometry.IsValidPose(pose))
        {
            throw new ArgumentOutOfRangeException(nameof(pose));
        }
    }

    /// <summary>
    /// 单次精判读账的账目：保存进入时的四个计数，并按实体记录首次被写入或删除前的原只读 B 引用（null 表示原先没有缓存）。
    /// 只在活动期间记录，同一实体只保留第一次的原值；由 OnDemandGeometry 协调开始、结束与还原。
    /// </summary>
    private sealed class PrecisionReadLedger
    {
        private readonly Dictionary<EntityHandle, BodyGeometry?> touched = new();

        public bool IsActive { get; private set; }
        public long BodyBuildCount { get; private set; }
        public long BodyReuseCount { get; private set; }
        public long BodyInvalidationCount { get; private set; }
        public long RegistrationScalarCount { get; private set; }
        public IReadOnlyDictionary<EntityHandle, BodyGeometry?> Touched => touched;

        public void Begin(long bodyBuildCount, long bodyReuseCount, long bodyInvalidationCount, long registrationScalarCount)
        {
            if (IsActive)
            {
                throw new InvalidOperationException("A precision read is already active.");
            }

            BodyBuildCount = bodyBuildCount;
            BodyReuseCount = bodyReuseCount;
            BodyInvalidationCount = bodyInvalidationCount;
            RegistrationScalarCount = registrationScalarCount;
            IsActive = true;
        }

        public void RecordFirstTouch(EntityHandle entity, BodyGeometry? previous)
        {
#if C2_ATOMIC_TEST
            if (touched.TryAdd(entity, previous))
            {
                global::WorldSpatial.V1.Contracts.X07StructureDiagnostics.Count("New.Journal.GeometryBody", 1);
            }
#else
            touched.TryAdd(entity, previous);
#endif
        }

        public void End()
        {
            touched.Clear();
            IsActive = false;
        }
    }
}
