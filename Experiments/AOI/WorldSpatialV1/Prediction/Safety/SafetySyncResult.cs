namespace WorldSpatial.V1.Prediction.Safety;

/// <summary>普通属性同步后的证书保持结果。</summary>
public readonly record struct SafetySyncResult
{
    /// <summary>创建属性同步结果。</summary>
    public SafetySyncResult(SafetySyncStatus status, SafetyCertificate certificate)
    {
        Status = status;
        Certificate = certificate;
    }

    /// <summary>本次同步结果类别。</summary>
    public SafetySyncStatus Status { get; init; }

    /// <summary>保持或撤销后的证书快照；撤销时为默认值。</summary>
    public SafetyCertificate Certificate { get; init; }

    /// <summary>解构结果。</summary>
    public void Deconstruct(out SafetySyncStatus status, out SafetyCertificate certificate)
    {
        status = Status;
        certificate = Certificate;
    }
}
