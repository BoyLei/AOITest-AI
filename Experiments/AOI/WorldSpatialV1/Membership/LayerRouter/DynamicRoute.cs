namespace WorldSpatial.V1.Membership.LayerRouter;

/// <summary>动态实体当前唯一正式登记路径；None 只表示尚未登记或已移除，不参与查询。</summary>
public enum DynamicRoute
{
    /// <summary>没有有效登记路径。</summary>
    None,
    /// <summary>按实际所需细格登记。</summary>
    Fine,
    /// <summary>按完整粗格保守登记。</summary>
    Coarse,
    /// <summary>单列大型实体路径，不枚举细格。</summary>
    Large
}
