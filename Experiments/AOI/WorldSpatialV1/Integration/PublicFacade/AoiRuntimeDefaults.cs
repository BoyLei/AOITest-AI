namespace WorldSpatial.V1.Integration.PublicFacade;

/// <summary>定义 AOI 运行时缓冲区的默认初始容量。</summary>
internal static class AoiRuntimeDefaults
{
    /// <summary>每个世界的运动命令缓冲区初始可容纳的命令数，超出后按需扩容。</summary>
    internal const int MotionCommandInitialCapacity = 256;
}
