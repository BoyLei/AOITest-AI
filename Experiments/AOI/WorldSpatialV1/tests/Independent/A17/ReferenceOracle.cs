using System;
using WorldSpatial.V1.Contracts;
using WorldSpatial.V1.Presentation;

namespace Independent.A17;

/// <summary>
/// 依据设计 O01 与顶层 §5 独立固定的参考预期：格集合、手算黄金净转换表和三态分类，不引用产品算法。
/// </summary>
internal static class ReferenceOracle
{
    /// <summary>一步中已经正式登记的格集合及其已发布版本。</summary>
    internal readonly record struct Step(int[] CoveredCells, long Version);

    /// <summary>手算的黄金净转换：只有旧态与新态不同的观察者才有一条。</summary>
    internal readonly record struct GoldenEvent(int StepIndex, ObserverHandle Observer, Zone OldZone, Zone NewZone);

    internal static readonly WorldSession World = new(31, 7);
    internal static readonly ObserverHandle ObserverA = new(World, 0, 1);
    internal static readonly ObserverHandle ObserverB = new(World, 1, 1);
    internal static readonly EntityHandle Boss = new(World, 3, 4);

    internal static readonly int[] VisibleA = { 1, 2 };
    internal static readonly int[] PreloadA = { 3 };
    internal static readonly int[] VisibleB = { 4 };
    internal static readonly int[] PreloadB = { 2 };

    /// <summary>设计 O01 主序列及后续跨 Hidden/Preload/Visible 的往返步；步号 0 是初始态，不产生事件。</summary>
    internal static readonly Step[] Steps =
    {
        new(new[] { 1, 2 }, 10),
        new(new[] { 2, 3 }, 11),
        new(new[] { 3, 4 }, 12),
        new(new[] { 4 }, 13),
        new(Array.Empty<int>(), 14),
        new(new[] { 3 }, 15),
        new(new[] { 1, 2 }, 16),
        new(new[] { 2, 3 }, 17),
        new(new[] { 3, 4 }, 18)
    };

    /// <summary>按设计 O01（甲 V={1,2},U={3}；乙 V={4},U={2}）手算的九条净转换，含版本对应步号。</summary>
    internal static readonly GoldenEvent[] Golden =
    {
        new(2, ObserverA, Zone.Visible, Zone.Preload),
        new(2, ObserverB, Zone.Preload, Zone.Visible),
        new(3, ObserverA, Zone.Preload, Zone.Hidden),
        new(4, ObserverB, Zone.Visible, Zone.Hidden),
        new(5, ObserverA, Zone.Hidden, Zone.Preload),
        new(6, ObserverA, Zone.Preload, Zone.Visible),
        new(6, ObserverB, Zone.Hidden, Zone.Preload),
        new(8, ObserverA, Zone.Visible, Zone.Preload),
        new(8, ObserverB, Zone.Preload, Zone.Visible)
    };

    /// <summary>按观察者自身 V/U 格集合独立分类：命中任一可见格为 Visible，否则命中缓冲格为 Preload，否则 Hidden。</summary>
    internal static Zone Classify(int[] coveredCells, int[] visibleCells, int[] preloadCells)
    {
        bool hitPreload = false;
        for (int i = 0; i < coveredCells.Length; i++)
        {
            int cell = coveredCells[i];
            if (Contains(visibleCells, cell))
            {
                return Zone.Visible;
            }
            if (Contains(preloadCells, cell))
            {
                hitPreload = true;
            }
        }
        return hitPreload ? Zone.Preload : Zone.Hidden;
    }

    /// <summary>把黄金表展开为按发布顺序排列的只读事件期望值。</summary>
    internal static ZoneTransition[] ExpectedTransitions()
    {
        ZoneTransition[] expected = new ZoneTransition[Golden.Length];
        for (int i = 0; i < Golden.Length; i++)
        {
            GoldenEvent item = Golden[i];
            expected[i] = new ZoneTransition(item.Observer, Boss, item.OldZone, item.NewZone, Steps[item.StepIndex].Version);
        }
        return expected;
    }

    /// <summary>按当前格集合求本步每个观察者的净变化；不变时返回 false。</summary>
    internal static bool TryNetChange(
        ObserverHandle observer,
        int[] visibleCells,
        int[] preloadCells,
        Zone prior,
        int[] coveredCells,
        long version,
        out ZoneChange change)
    {
        Zone next = Classify(coveredCells, visibleCells, preloadCells);
        change = new ZoneChange(Boss, prior, next);
        return next != prior;
    }

    private static bool Contains(int[] cells, int target)
    {
        for (int i = 0; i < cells.Length; i++)
        {
            if (cells[i] == target)
            {
                return true;
            }
        }
        return false;
    }
}
