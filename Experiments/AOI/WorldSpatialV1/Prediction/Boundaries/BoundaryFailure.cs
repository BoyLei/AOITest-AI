namespace WorldSpatial.V1.Prediction.Boundaries;

/// <summary>临时预测不能证明时的保守原因；可证明时固定为 None。</summary>
public enum BoundaryFailure
{
    None,
    InvalidInput,
    UntrustedMotion,
    PlanExpired,
    UncoveredPose,
    OutOfRange,
    DeadlineElapsed
}
