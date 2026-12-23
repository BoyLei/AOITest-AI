using System;
using System.Collections.Generic;
using WorldSpatial.V1.Contracts;
using WorldSpatial.V1.Ports;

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
        ShapeGeometry.ValidateShape(shape);
        if (!double.IsFinite(margin) || margin < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(margin));
        }
        WorldBounds bounds = ShapeGeometry.ComputeBounds(shape, pose.Position, pose.Orientation);
        if (margin > 0)
        {
            bounds = bounds.Expand(margin);
        }
        if (!bounds.IsValid)
        {
            throw new ArgumentOutOfRangeException(nameof(pose));
        }
        RegistrationScalarCount++;
        return new RegistrationExtent(CreateKey(pose), bounds);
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
        if (!bodies.Remove(entity))
        {
            return false;
        }
        BodyInvalidationCount++;
        return true;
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
}
