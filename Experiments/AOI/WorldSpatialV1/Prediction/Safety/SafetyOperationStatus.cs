namespace WorldSpatial.V1.Prediction.Safety;

/// <summary>运动、朝向、形状变化或失效/强制位移操作的保守处理结果。</summary>
public enum SafetyOperationStatus
{
    /// <summary>状态已发布并按新输入重新签发有效证书。</summary>
    Reissued,
    /// <summary>状态已在撤销旧证书后保守重核/发布，但当前没有向前安全时段。</summary>
    AppliedNoWindow,
    /// <summary>输入或动态后端拒绝，未发布新状态且旧证书已撤销。</summary>
    Rejected,
    /// <summary>句柄无效。</summary>
    InvalidHandle,
    /// <summary>输入参数非法。</summary>
    InvalidInput,
    /// <summary>实体未在动态后端或权威存储登记。</summary>
    NotRegistered,
    /// <summary>存在外部未提交修改或快照版本不一致。</summary>
    Conflict
}
