namespace WorldSpatial.V1.Prediction.Safety;

/// <summary>一次普通移动样本或强制位移处理的结果类别；不在窗口内时先保守重核再决定是否发布。</summary>
public enum SafetySampleStatus
{
    /// <summary>证书有效且样本沿已证明路径：仅写姿态并发布坐标，证书保持。</summary>
    PoseOnly,
    /// <summary>证书到期、缺失或样本偏离路径：已先做实际几何重核并在成功后发布坐标，无新证书。</summary>
    RecheckedPoseWritten,
    /// <summary>已实际重核并发布坐标，同时按新实际状态重新签发有效证书。</summary>
    RecheckedAndReissued,
    /// <summary>重核被动态后端拒绝，坐标未发布且证书已撤销。</summary>
    RecheckRejected,
    /// <summary>存在外部未提交修改或状态冲突，未发布坐标。</summary>
    Conflict,
    /// <summary>句柄无效，未发布任何状态。</summary>
    InvalidHandle,
    /// <summary>输入位置或时刻非法，未发布任何状态。</summary>
    InvalidInput
}
