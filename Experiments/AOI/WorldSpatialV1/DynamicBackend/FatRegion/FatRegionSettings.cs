using System;
using WorldSpatial.V1.Ports;

namespace WorldSpatial.V1.DynamicBackend.FatRegion;

/// <summary>FatRegion 单写者配置：登记层与格宽、普通安全余量、宿主时基与预测时长上限；构造时校验。</summary>
public sealed class FatRegionSettings
{
    /// <summary>校验并保存本后端使用的动态层、格宽、正常余量、时钟频率与可向前看的预约上限。</summary>
    public FatRegionSettings(IndexLayer layer, double cellWidth, double safetyMargin, long ticksPerSecond, long predictionLimitTicks)
    {
        if (!IsDynamicLayer(layer))
        {
            throw new ArgumentOutOfRangeException(nameof(layer), "FatRegion requires Fine, Coarse or Large layer.");
        }
        if (!double.IsFinite(cellWidth) || cellWidth <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(cellWidth));
        }
        if (!double.IsFinite(safetyMargin) || safetyMargin < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(safetyMargin));
        }
        if (ticksPerSecond <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(ticksPerSecond));
        }
        if (predictionLimitTicks <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(predictionLimitTicks));
        }
        Layer = layer;
        CellWidth = cellWidth;
        SafetyMargin = safetyMargin;
        TicksPerSecond = ticksPerSecond;
        PredictionLimitTicks = predictionLimitTicks;
    }

    /// <summary>本后端固定的动态层标识，不与别的层混算。</summary>
    public IndexLayer Layer { get; }

    /// <summary>本层格宽（世界米），每格为 [i*w,(i+1)*w)。</summary>
    public double CellWidth { get; }

    /// <summary>从真实包围盒求正常 A 时使用的非负安全余量。</summary>
    public double SafetyMargin { get; }

    /// <summary>宿主绝对时刻与速度换算所用固定每秒 tick 数。</summary>
    public long TicksPerSecond { get; }

    /// <summary>世界预测最长向前看的绝对 tick 时长，小于等于零被拒绝。</summary>
    public long PredictionLimitTicks { get; }

    /// <summary>动态登记允许使用 Fine、Coarse 或 Large 层，Static 层不由此后端登记。</summary>
    internal static bool IsDynamicLayer(IndexLayer layer)
    {
        return layer == IndexLayer.Fine || layer == IndexLayer.Coarse || layer == IndexLayer.Large;
    }
}
