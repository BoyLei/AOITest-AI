using System;

namespace WorldSpatial.V1.Prediction.Boundaries;

/// <summary>按可见、缓冲和外部情形给出的候选预测期限；单位为主机 tick，不适用项填 long.MaxValue 表示无约束。</summary>
public readonly record struct RegionLimits
{
    /// <summary>创建三个情形的候选期限；非负，long.MaxValue 表示无约束。</summary>
    public RegionLimits(long visibleTicks, long preloadTicks, long externalTicks)
    {
        VisibleTicks = visibleTicks;
        PreloadTicks = preloadTicks;
        ExternalTicks = externalTicks;
    }

    /// <summary>可见区带允许的期限。</summary>
    public long VisibleTicks { get; init; }

    /// <summary>预载区带允许的期限。</summary>
    public long PreloadTicks { get; init; }

    /// <summary>外部情形允许的期限。</summary>
    public long ExternalTicks { get; init; }

    /// <summary>三项都不提供区域约束时的取值。</summary>
    public static RegionLimits None => new(long.MaxValue, long.MaxValue, long.MaxValue);

    /// <summary>当前适用准则中最严格的一项；调用方只应填入对本次实体生效的候选项。</summary>
    public long StrictestTicks => Math.Min(VisibleTicks, Math.Min(PreloadTicks, ExternalTicks));
}
