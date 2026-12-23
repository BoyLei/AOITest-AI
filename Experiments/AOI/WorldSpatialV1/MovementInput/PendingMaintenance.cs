using WorldSpatial.V1.Contracts;

namespace WorldSpatial.V1.MovementInput
{
    /// <summary>同一批内同一稳定身份合并后的唯一待维护项，携带优先原因与最新真实值。</summary>
    public readonly record struct PendingMaintenance(
        EntityHandle Entity,
        MaintenanceReason Reason,
        bool Alive,
        EntitySnapshot State);
}
