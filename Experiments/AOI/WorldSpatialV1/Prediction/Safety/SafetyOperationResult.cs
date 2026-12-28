namespace WorldSpatial.V1.Prediction.Safety;

/// <summary>一次变化或失效操作后的状态与可能的新证书。</summary>
public readonly record struct SafetyOperationResult
{
    /// <summary>创建操作结果。</summary>
    public SafetyOperationResult(SafetyOperationStatus status, SafetyCertificate certificate)
    {
        Status = status;
        Certificate = certificate;
    }

    /// <summary>操作结果类别。</summary>
    public SafetyOperationStatus Status { get; init; }

    /// <summary>重新签发成功时的证书；否则为默认值。</summary>
    public SafetyCertificate Certificate { get; init; }

    /// <summary>解构操作结果。</summary>
    public void Deconstruct(out SafetyOperationStatus status, out SafetyCertificate certificate)
    {
        status = Status;
        certificate = Certificate;
    }
}
