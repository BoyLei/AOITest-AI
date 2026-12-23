namespace WorldSpatial.V1.Prediction.Boundaries;

/// <summary>本次临时预测是否得到可证明的截止时刻；默认值表示不可证明，不授予向前安全期。</summary>
public enum BoundaryOutcome
{
    Unprovable,
    Proven
}
