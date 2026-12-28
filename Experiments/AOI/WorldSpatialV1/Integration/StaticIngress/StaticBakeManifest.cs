using System;

namespace WorldSpatial.V1.Integration.StaticIngress;

/// <summary>静态占格烘焙使用的轴向和单位约定，必须由输入方明示。</summary>
public enum StaticBakeAxisConvention
{
    Unspecified = 0,
    XzMetres = 1
}

/// <summary>静态包原形约定；没有网格时必须提供真实解析原语，而非任意粗包围盒。</summary>
public enum StaticOriginalGeometryConvention
{
    Unspecified = 0,
    WorldMeshOrExactAnalytic = 1
}

/// <summary>
/// 描述静态包的烘焙格式、世界网格和原形输入约定。
/// 仅校验描述值本身，不读取包、创建世界或承担宿主匹配和入库职责。
/// </summary>
public readonly record struct StaticBakeManifest
{
    public const int SupportedFormatVersion = 1;

    public StaticBakeManifest(
        int formatVersion,
        double cellWidth,
        double originX,
        double originZ,
        StaticBakeAxisConvention axisConvention,
        StaticOriginalGeometryConvention originalGeometryConvention)
    {
        FormatVersion = formatVersion;
        CellWidth = cellWidth;
        OriginX = originX;
        OriginZ = originZ;
        AxisConvention = axisConvention;
        OriginalGeometryConvention = originalGeometryConvention;
    }

    /// <summary>烘焙格式号；当前仅接受版本1。</summary>
    public int FormatVersion { get; }

    /// <summary>烘焙格宽，单位米；必须为正有限数。</summary>
    public double CellWidth { get; }

    /// <summary>烘焙网格世界X原点；当前必须为零。</summary>
    public double OriginX { get; }

    /// <summary>烘焙网格世界Z原点；当前必须为零。</summary>
    public double OriginZ { get; }

    /// <summary>轴与单位的显式约定；当前仅接受XZ米制。</summary>
    public StaticBakeAxisConvention AxisConvention { get; }

    /// <summary>原始世界网格或实际解析原语的显式承诺。</summary>
    public StaticOriginalGeometryConvention OriginalGeometryConvention { get; }

    /// <summary>只判描述自身合法性；与实际宿主格宽是否相等由后续适配入口另验。</summary>
    public bool IsValid =>
        FormatVersion == SupportedFormatVersion &&
        double.IsFinite(CellWidth) && CellWidth > 0 &&
        OriginX == 0 && OriginZ == 0 &&
        AxisConvention == StaticBakeAxisConvention.XzMetres &&
        OriginalGeometryConvention == StaticOriginalGeometryConvention.WorldMeshOrExactAnalytic;
}
