using WorldSpatial.V1.Contracts;

namespace WorldSpatial.V1.Prediction.Safety;

/// <summary>一次样本处理后的状态、仍有效或新签发的证书、实际发布位置与是否写入姿态。</summary>
public readonly record struct SafetySampleResult
{
    /// <summary>创建样本处理结果。</summary>
    public SafetySampleResult(
        SafetySampleStatus status,
        SafetyCertificate certificate,
        Position publishedPosition,
        bool posePublished)
    {
        Status = status;
        Certificate = certificate;
        PublishedPosition = publishedPosition;
        PosePublished = posePublished;
    }

    /// <summary>本次处理结果类别。</summary>
    public SafetySampleStatus Status { get; init; }

    /// <summary>处理结束后有效或新签发的证书；无证明时为默认值。</summary>
    public SafetyCertificate Certificate { get; init; }

    /// <summary>本次实际发布到权威存储的位置；未发布时为默认值。</summary>
    public Position PublishedPosition { get; init; }

    /// <summary>本次是否实际写入并发布了姿态坐标。</summary>
    public bool PosePublished { get; init; }

    /// <summary>解构结果。</summary>
    public void Deconstruct(
        out SafetySampleStatus status,
        out SafetyCertificate certificate,
        out Position publishedPosition,
        out bool posePublished)
    {
        status = Status;
        certificate = Certificate;
        publishedPosition = PublishedPosition;
        posePublished = PosePublished;
    }
}
