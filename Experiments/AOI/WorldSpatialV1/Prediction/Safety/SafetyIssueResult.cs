namespace WorldSpatial.V1.Prediction.Safety;

/// <summary>一次可信安全时段签发尝试的结果与成功时证书。</summary>
public readonly record struct SafetyIssueResult
{
    /// <summary>创建签发结果。</summary>
    public SafetyIssueResult(SafetyIssueStatus status, SafetyCertificate certificate)
    {
        Status = status;
        Certificate = certificate;
    }

    /// <summary>签发结果类别。</summary>
    public SafetyIssueStatus Status { get; init; }

    /// <summary>成功签发时的有效证书；失败时为默认值。</summary>
    public SafetyCertificate Certificate { get; init; }

    /// <summary>解构签发结果。</summary>
    public void Deconstruct(out SafetyIssueStatus status, out SafetyCertificate certificate)
    {
        status = Status;
        certificate = Certificate;
    }
}
