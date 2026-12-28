using System;
using WorldSpatial.V1.Contracts;
using WorldSpatial.V1.Geometry;

namespace WorldSpatial.V1.DynamicBackend.FatRegion;

/// <summary>一次 FatRegion 操作后的结果摘要：结果类别、当前 A、当前预约、失效标记与实际格差量。</summary>
public readonly record struct FatRegionResult
{
    /// <summary>保存操作实体、结果类别、当前 A、当前预约及本次实际变化计数。</summary>
    public FatRegionResult(
        EntityHandle entity,
        FatRegionOutcome outcome,
        WorldBounds fatBounds,
        FatReservation reservation,
        bool reservationInvalidated,
        bool fatBoundsChanged,
        int addedCells,
        int removedCells)
    {
        if (addedCells < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(addedCells));
        }
        if (removedCells < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(removedCells));
        }
        Entity = entity;
        Outcome = outcome;
        FatBounds = fatBounds;
        Reservation = reservation;
        ReservationInvalidated = reservationInvalidated;
        FatBoundsChanged = fatBoundsChanged;
        AddedCells = addedCells;
        RemovedCells = removedCells;
    }

    /// <summary>操作针对的稳定实体身份。</summary>
    public EntityHandle Entity { get; }

    /// <summary>本次操作结果类别。</summary>
    public FatRegionOutcome Outcome { get; }

    /// <summary>操作后的正式抗抖外盒 A；失败结果可能为默认值。</summary>
    public WorldBounds FatBounds { get; }

    /// <summary>操作后的当前预约；失败或无记录结果可能为默认值。</summary>
    public FatReservation Reservation { get; }

    /// <summary>本次操作是否使操作前的预约修订失效。</summary>
    public bool ReservationInvalidated { get; }

    /// <summary>本次操作是否改动了 A 的几何边界。</summary>
    public bool FatBoundsChanged { get; }

    /// <summary>本次实际从 A06 反向桶新增的成员数，预测扩展恒为 0。</summary>
    public int AddedCells { get; }

    /// <summary>本次实际从 A06 反向桶移除的成员数，预测扩展恒为 0。</summary>
    public int RemovedCells { get; }
}
