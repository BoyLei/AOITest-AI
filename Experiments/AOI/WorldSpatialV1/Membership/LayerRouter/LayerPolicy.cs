using System;

namespace WorldSpatial.V1.Membership.LayerRouter;

/// <summary>动态层路由阈值策略：占据细格不超过上限走 Fine，粗格不超过上限走 Coarse，否则走 Large；不固化最优阈值。</summary>
public readonly record struct LayerPolicy
{
    /// <summary>创建可配置阈值策略；上限为 0 表示不允许该层，粗格倍率必须为正整数倍。</summary>
    public LayerPolicy(int fineCellLimit, int coarseCellLimit, int coarseRatio)
    {
        if (fineCellLimit < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(fineCellLimit));
        }

        if (coarseCellLimit < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(coarseCellLimit));
        }

        if (coarseRatio <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(coarseRatio));
        }

        FineCellLimit = fineCellLimit;
        CoarseCellLimit = coarseCellLimit;
        CoarseRatio = coarseRatio;
    }

    /// <summary>Fine 路径允许的最大实际细格数。</summary>
    public int FineCellLimit { get; init; }

    /// <summary>Coarse 路径允许的最大完整粗格数。</summary>
    public int CoarseCellLimit { get; init; }

    /// <summary>一个粗格边长相当于多少个细格。</summary>
    public int CoarseRatio { get; init; }

    /// <summary>解构三个阈值配置项，便于按值传递。</summary>
    public void Deconstruct(out int fineCellLimit, out int coarseCellLimit, out int coarseRatio)
    {
        fineCellLimit = FineCellLimit;
        coarseCellLimit = CoarseCellLimit;
        coarseRatio = CoarseRatio;
    }
}
