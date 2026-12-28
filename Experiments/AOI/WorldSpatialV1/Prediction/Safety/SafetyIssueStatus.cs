namespace WorldSpatial.V1.Prediction.Safety;

/// <summary>一次可信安全时段签发尝试的结果类别。</summary>
public enum SafetyIssueStatus
{
    /// <summary>已按可信输入和 A09 保守截至时刻建立有效证书。</summary>
    Issued,
    /// <summary>实体当前没有已发布快照或动态登记，需先建立。</summary>
    NotRegistered,
    /// <summary>A09 无法证明安全窗口或没有严格向前的安全时段，不得签发。</summary>
    Unproven,
    /// <summary>预测基准 tick 与权威当前 tick 不一致，不得签发或延后立即重核。</summary>
    ClockMismatch,
    /// <summary>句柄不属于本世界会话或已失效。</summary>
    InvalidHandle,
    /// <summary>时刻或参数非法，未签发。</summary>
    InvalidInput,
    /// <summary>权威存储存在未提交修改或与动态登记/预约版本不一致，未签发。</summary>
    Conflict
}
