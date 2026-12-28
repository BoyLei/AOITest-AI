using System;
using WorldSpatial.V1.Contracts;

namespace WorldSpatial.V1.TestHarness.Replay;

/// <summary>A00 身份合法域的独立检查；不构造产品句柄表或世界状态。</summary>
public static class ReplayIdentity
{
    /// <summary>世界与会话都必须是正数；默认值为非法身份。</summary>
    public static bool IsValidOwner(WorldSession owner)
    {
        return owner.WorldId > 0 && owner.SessionId > 0;
    }

    /// <summary>实体身份要求合法世界会话、非负槽位和正世代。</summary>
    public static bool IsValidEntityHandle(EntityHandle handle)
    {
        return IsValidOwner(handle.Owner) && handle.Slot >= 0 && handle.Generation > 0;
    }

    /// <summary>观察者身份与实体分开，要求合法世界会话、非负槽位和正世代。</summary>
    public static bool IsValidObserverHandle(ObserverHandle handle)
    {
        return IsValidOwner(handle.Owner) && handle.Slot >= 0 && handle.Generation > 0;
    }

    /// <summary>实体句柄必须合法且属于回放夹具声明的世界会话。</summary>
    public static bool BelongsTo(WorldSession owner, EntityHandle handle)
    {
        return IsValidOwner(owner) && IsValidEntityHandle(handle) && handle.Owner == owner;
    }

    /// <summary>观察者句柄必须合法且属于回放夹具声明的世界会话。</summary>
    public static bool BelongsTo(WorldSession owner, ObserverHandle handle)
    {
        return IsValidOwner(owner) && IsValidObserverHandle(handle) && handle.Owner == owner;
    }

    /// <summary>完整身份相等才算同一生命期；同槽不同世代不是同一实体。</summary>
    public static bool IsSameLifetime(EntityHandle first, EntityHandle second)
    {
        return first.Owner == second.Owner && first.Slot == second.Slot && first.Generation == second.Generation;
    }

    /// <summary>观察者完整身份相等才算同一观察者。</summary>
    public static bool IsSameLifetime(ObserverHandle first, ObserverHandle second)
    {
        return first.Owner == second.Owner && first.Slot == second.Slot && first.Generation == second.Generation;
    }

    internal static void RequireOwner(WorldSession owner, string parameterName)
    {
        if (!IsValidOwner(owner))
        {
            throw new ArgumentOutOfRangeException(parameterName, "world and session must be positive");
        }
    }

    internal static void RequireEntity(WorldSession owner, EntityHandle handle, string parameterName)
    {
        if (!BelongsTo(owner, handle))
        {
            throw new ArgumentOutOfRangeException(parameterName, "entity handle is outside the legal owner domain");
        }
    }

    internal static void RequireObserver(WorldSession owner, ObserverHandle handle, string parameterName)
    {
        if (!BelongsTo(owner, handle))
        {
            throw new ArgumentOutOfRangeException(parameterName, "observer handle is outside the legal owner domain");
        }
    }
}
