namespace WorldSpatial.V1.DynamicBackend.FatRegion;

/// <summary>FatRegion 一次实际登记、刷新、预测扩展或预约操作的明确结果类别。</summary>
public enum FatRegionOutcome : byte
{
    /// <summary>初次登记 A/G 并建立预约。</summary>
    Registered = 0,
    /// <summary>普通实际位姿仍在有效 A 内且未到期，只更新记录的状态。</summary>
    Retained = 1,
    /// <summary>计划与原记录完全相同，没有重新预测或改动预约。</summary>
    Unchanged = 2,
    /// <summary>已到期或实际值触发复核，真实覆盖仍落在旧 G 内，无桶写入。</summary>
    Rechecked = 3,
    /// <summary>新预测扫掠盒仍在旧 A 内，无需扩大或迁移。</summary>
    Contained = 4,
    /// <summary>预测扫掠超出旧 A，但合并后的整盒全格都在旧 G 内，只扩大 A。</summary>
    Expanded = 5,
    /// <summary>整盒无法全落入旧 G，只按可证明的格边界截断扩大 A，并需更早复查。</summary>
    Truncated = 6,
    /// <summary>预测超出 A 且任一方向都不能安全扩大，保持 A/G 并预约边界复查。</summary>
    Blocked = 7,
    /// <summary>实际形状不再被旧 G 完整覆盖，按真实输入重建 A/G 并写入实际集合差量。</summary>
    Rebuilt = 8,
    /// <summary>实体已注销并从本后端移除，正式成员已清理。</summary>
    Removed = 9,
    /// <summary>运动证据被主动作废，旧预约修订失效，A/G 保持不变。</summary>
    MotionInvalidated = 10,
    /// <summary>计划不是可信线性保证、已过期或无法证明安全窗口，不扩 A 且需立即实际检查。</summary>
    NoGuaranteedMotion = 11,
    /// <summary>句柄不属于本世界会话、槽为负或世代非正。</summary>
    InvalidHandle = 12,
    /// <summary>位姿、形状、计划或时刻输入非法，未改变状态。</summary>
    InvalidInput = 13,
    /// <summary>实体已有记录，不能重复初次登记。</summary>
    AlreadyRegistered = 14,
    /// <summary>实体当前没有记录，不能执行更新、预约或注销。</summary>
    NotRegistered = 15,
    /// <summary>正式成员索引拒绝写入（如世代冲突），状态保持不变。</summary>
    MembershipRejected = 16
}
