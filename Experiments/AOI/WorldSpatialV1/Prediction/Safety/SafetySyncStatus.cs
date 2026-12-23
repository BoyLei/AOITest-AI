namespace WorldSpatial.V1.Prediction.Safety;

/// <summary>普通属性同步通知后的证书保持状态。</summary>
public enum SafetySyncStatus
{
    /// <summary>属性同步不改变表现轨迹或几何，原有效证书保持且不触发任何空间检查。</summary>
    Retained,
    /// <summary>证书已到或超过截至时刻，已撤销并需要立即重核。</summary>
    RecheckRequired,
    /// <summary>当前没有可保持的安全证书。</summary>
    NoCertificate,
    /// <summary>句柄无效。</summary>
    InvalidHandle,
    /// <summary>时刻非法或倒退。</summary>
    InvalidInput
}
