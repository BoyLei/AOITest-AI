using System;
using System.Collections.Generic;
using WorldSpatial.V1.Contracts;
using WorldSpatial.V1.TestHarness.Replay;

namespace WorldSpatial.V1.Independent.A19.Fp05Probe;

/// <summary>
/// FP05 独立补充探针：单独核对 tick4 瞬移反例的分叉前帧输入/真值摘要不变、
/// 分叉帧摘要不同、整脚本摘要不同；不修改或混入原 26 例套件计数。
/// </summary>
internal static class Program
{
    /// <summary>已执行检查断言总数；每次 Check 实际累加。</summary>
    private static int checkCount;

    /// <summary>分叉前 tick0..3 的输入与真值前缀检查实际计数（共8条）。</summary>
    private static int prefixCheckCount;

    /// <summary>失败断言计数。</summary>
    private static int failures;

    /// <summary>执行补充探针，任一断言失败返回非零。</summary>
    private static int Main()
    {
        WorldSession owner = new WorldSession(1, 1);
        EntityHandle entity = new EntityHandle(owner, 0, 1);
        ObserverHandle observer = new ObserverHandle(owner, 0, 1);
        ViewRect visible = new ViewRect(0, 0, 4, 4);
        ViewRect preload = new ViewRect(-8, -8, 16, 16);
        FixedCellFootprint footprint = new FixedCellFootprint(7, 8, new CellKey(0, 0));
        ViewSpec view = new ViewSpec(visible, preload, footprint, null);
        ReplayScript prefix = Build(owner, entity, observer, view, false);
        ReplayScript future = Build(owner, entity, observer, view, true);
        ReplayTruth prefixTruth = new ReplayTruth(prefix);
        ReplayTruth futureTruth = new ReplayTruth(future);

        Check(!prefixTruth.FrameAt(7).TryGetEntity(entity, out TruthEntityFrame prefixLast) ||
            !ContainsCell(prefixLast.Cells.Span, 5, 5), "fixture_prefix_cells", "baseline must not occupy 5:5");
        Check(futureTruth.FrameAt(7).TryGetEntity(entity, out TruthEntityFrame futureLast) &&
            ContainsCell(futureLast.Cells.Span, 5, 5), "fixture_future_cells", "future branch must occupy 5:5");
        for (long tick = 0; tick <= 3; tick++)
        {
            Check(prefix.FrameDigest(tick) == future.FrameDigest(tick),
                "input_prefix_" + tick, "分叉前帧输入摘要应相同", true);
            Check(prefixTruth.FrameDigest(tick) == futureTruth.FrameDigest(tick),
                "truth_prefix_" + tick, "分叉前真值帧摘要应相同", true);
        }
        Check(prefix.FrameDigest(4) != future.FrameDigest(4),
            "input_divergent_4", "分叉帧输入摘要应不同");
        Check(prefixTruth.FrameDigest(4) != futureTruth.FrameDigest(4),
            "truth_divergent_4", "分叉帧真值摘要应不同");
        Check(prefix.Digest != future.Digest, "script_digest", "整脚本摘要应不同");
        Console.WriteLine($"TRUTH_PROBE input0Prefix={prefix.FrameDigest(0)} input0Future={future.FrameDigest(0)}");
        Console.WriteLine($"TRUTH_PROBE truth0Prefix={prefixTruth.FrameDigest(0)} truth0Future={futureTruth.FrameDigest(0)}");
        Console.WriteLine($"TRUTH_PROBE input4Prefix={prefix.FrameDigest(4)} input4Future={future.FrameDigest(4)}");
        Console.WriteLine($"TRUTH_PROBE truth4Prefix={prefixTruth.FrameDigest(4)} truth4Future={futureTruth.FrameDigest(4)}");
        Console.WriteLine($"TRUTH_PROBE scriptDigestPrefix={prefix.Digest} scriptDigestFuture={future.Digest}");
        Console.WriteLine($"TRUTH_PROBE_PREFIX_CHECKS={prefixCheckCount}");
        Console.WriteLine($"TRUTH_PROBE_CASES={checkCount} FAILURES={failures}");
        return failures == 0 ? 0 : 1;
    }

    /// <summary>构造 tick4 瞬移反例的基线或分叉脚本。</summary>
    private static ReplayScript Build(
        WorldSession owner,
        EntityHandle entity,
        ObserverHandle observer,
        ViewSpec view,
        bool withFutureTeleport)
    {
        ReplayScriptBuilder builder = new ReplayScriptBuilder(owner, 1000, 8, 8);
        ShapeConfig box = new ShapeConfig(ShapeKind.Box, default, new Position(1, 1, 1), 0, 0);
        builder.AddEntity(entity, 1, new Position(1, 0, 1), box);
        builder.AddObserver(observer, view);
        if (withFutureTeleport)
        {
            builder.AddTeleport(4, entity, new Position(41, 0, 41));
        }
        return builder.Build(11);
    }

    /// <summary>核对占用格列表是否包含指定格。</summary>
    private static bool ContainsCell(ReadOnlySpan<ReplayCell> cells, int x, int z)
    {
        for (int index = 0; index < cells.Length; index++)
        {
            if (cells[index].X == x && cells[index].Z == z)
            {
                return true;
            }
        }
        return false;
    }

    /// <summary>累加每次实际检查、记录前缀分类与失败断言并打印首个错误。</summary>
    private static void Check(bool condition, string name, string detail, bool prefix = false)
    {
        checkCount++;
        if (prefix)
        {
            prefixCheckCount++;
        }
        if (!condition)
        {
            failures++;
            Console.WriteLine($"TRUTH_PROBE_FAIL {name}: {detail}");
        }
    }

    /// <summary>固定版本与固定分类集合的探针 footprint。</summary>
    private sealed class FixedCellFootprint : IViewFootprint
    {
        private readonly long version;
        private readonly double cellSize;
        private readonly CellKey inside;

        /// <summary>以版本、格宽与唯一 Inside 格构造 footprint。</summary>
        public FixedCellFootprint(long version, double cellSize, CellKey inside)
        {
            this.version = version;
            this.cellSize = cellSize;
            this.inside = inside;
        }

        /// <summary>视域版本。</summary>
        public long Version => version;

        /// <summary>仅指定格返回 Inside，其余返回 Outside。</summary>
        public RegionCellRelation ClassifyCell(ViewRect cell)
        {
            int x = (int)Math.Floor(cell.MinX / cellSize);
            int z = (int)Math.Floor(cell.MinZ / cellSize);
            bool aligned = cell.MinX == x * cellSize && cell.MinZ == z * cellSize &&
                cell.MaxX == (x + 1) * cellSize && cell.MaxZ == (z + 1) * cellSize;
            return aligned && x == inside.X && z == inside.Z
                ? RegionCellRelation.Inside
                : RegionCellRelation.Outside;
        }
    }

    /// <summary>探针使用的整数格坐标。</summary>
    private readonly struct CellKey
    {
        private readonly int cellX;
        private readonly int cellZ;

        /// <summary>以整数格 X/Z 坐标构造键。</summary>
        public CellKey(int cellX, int cellZ)
        {
            this.cellX = cellX;
            this.cellZ = cellZ;
        }

        /// <summary>X 格坐标。</summary>
        public int X => cellX;

        /// <summary>Z 格坐标。</summary>
        public int Z => cellZ;
    }
}
