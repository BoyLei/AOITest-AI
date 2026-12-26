namespace WorldSpatial.V1.Membership.Delta;

/// <summary>单格反向读取的结果类别。</summary>
public enum CellReadStatus
{
    /// <summary>目标格成员已全部读出，空桶同样为 Complete。</summary>
    Complete,
    /// <summary>调用方缓冲不足；缓冲区未修改且未写出任何成员。</summary>
    InsufficientCapacity,
    /// <summary>格键层未定义，未读取桶。</summary>
    InvalidCell
}
