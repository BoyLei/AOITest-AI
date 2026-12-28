using System;
using WorldSpatial.V1.Contracts;

namespace WorldSpatial.V1.DynamicBackend.FatRegion;

/// <summary>单个实体的当前复查预约票据：绑定实体、单调预约修订与绝对到期 tick。</summary>
public readonly record struct FatReservation
{
    /// <summary>校验并构造预约票据；无效身份、负修订或负时刻被拒绝。</summary>
    public FatReservation(EntityHandle entity, long revision, long dueTick)
    {
        if (entity.Owner.WorldId <= 0 || entity.Owner.SessionId <= 0 || entity.Slot < 0 || entity.Generation <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(entity));
        }
        if (revision < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(revision));
        }
        if (dueTick < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(dueTick));
        }
        Entity = entity;
        Revision = revision;
        DueTick = dueTick;
    }

    /// <summary>本预约归属的稳定实体身份。</summary>
    public EntityHandle Entity { get; }

    /// <summary>实体预约修订号；作废或重签后旧修订不再有效。</summary>
    public long Revision { get; }

    /// <summary>不晚于安全边界或预测上限的绝对复查 tick。</summary>
    public long DueTick { get; }

    /// <summary>按实体、修订、到期时刻顺序解构。</summary>
    public void Deconstruct(out EntityHandle entity, out long revision, out long dueTick)
    {
        entity = Entity;
        revision = Revision;
        dueTick = DueTick;
    }
}
