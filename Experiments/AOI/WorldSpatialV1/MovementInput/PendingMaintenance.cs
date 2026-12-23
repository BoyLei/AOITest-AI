using WorldSpatial.V1.Contracts;

namespace WorldSpatial.V1.MovementInput
{
    /// <summary>同一批内同一稳定身份合并后的唯一待维护项，携带优先原因与最新真实值。</summary>
    public readonly record struct PendingMaintenance
    {
        /// <summary>以显式 camelCase 参数初始化待维护身份、优先原因、存活标记与最新快照。</summary>
        public PendingMaintenance(EntityHandle entity, MaintenanceReason reason, bool alive, EntitySnapshot state)
        {
            Entity = entity;
            Reason = reason;
            Alive = alive;
            State = state;
        }

        public EntityHandle Entity { get; init; }

        public MaintenanceReason Reason { get; init; }

        public bool Alive { get; init; }

        public EntitySnapshot State { get; init; }

        /// <summary>按构造顺序解构待维护身份、原因、存活标记与快照，保持既有位置解构和值语义。</summary>
        public void Deconstruct(out EntityHandle entity, out MaintenanceReason reason, out bool alive, out EntitySnapshot state)
        {
            entity = Entity;
            reason = Reason;
            alive = Alive;
            state = State;
        }
    }
}
