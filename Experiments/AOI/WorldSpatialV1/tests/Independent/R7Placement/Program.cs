using System;
using System.Reflection;
using WorldSpatial.V1.Contracts;
using WorldSpatial.V1.Deadline;
using WorldSpatial.V1.Deadline.EntityDue;
using WorldSpatial.V1.DynamicBackend.FatRegion;
using WorldSpatial.V1.Geometry;
using WorldSpatial.V1.Integration.Deadline;
using WorldSpatial.V1.Ports;

namespace WorldSpatial.R7.W1.Independent;

internal static class Program
{
    private static void Main()
    {
        var options = new DeadlineHostOptions();
        using var host = new DeadlineAoiHost(new WorldSession(1701, 1), DeadlineProviderKind.FishMMO, options);
        const BindingFlags flags = BindingFlags.Instance | BindingFlags.NonPublic;
        MethodInfo actual = typeof(DeadlineAoiHost).GetMethod("PublicCanPlace", flags)
            ?? throw new MissingMethodException("PublicCanPlace");
        FieldInfo counter = typeof(DeadlineAoiHost).GetField("placementFallbackCount", flags)
            ?? throw new InvalidOperationException("Build A24 with W1_PLACEMENT_TEST in an isolated checkout.");
        int fastCount = 0, fallbackTrue = 0, fallbackFalse = 0;
        void Check(string label, Position position, ShapeConfig shape, Rotation rotation, bool fast = false,
            double width = 8, double margin = 0.25, IndexLayer layer = IndexLayer.Coarse)
        {
            // 仅测试：在构造后注入宿主平时已拒绝的配置，验证预检自身也保留原防线。
            typeof(DeadlineHostOptions).GetProperty(nameof(options.CellWidth)).SetValue(options, width);
            typeof(DeadlineHostOptions).GetProperty(nameof(options.SafetyMargin)).SetValue(options, margin);
            typeof(DeadlineHostOptions).GetProperty(nameof(options.Layer)).SetValue(options, layer);
            bool expected = Original(position, shape, rotation, options);
            int before = (int)counter.GetValue(host);
            bool result = (bool)actual.Invoke(host, new object[] { position, shape, rotation });
            int visits = (int)counter.GetValue(host) - before;
            if (visits != (fast ? 0 : 1) || result != expected || (fast && !result))
            {
                throw new InvalidOperationException($"{label} fast={fast} fallback={visits} R7={expected} actual={result}");
            }
            if (fast) fastCount++;
            else if (expected) fallbackTrue++;
            else fallbackFalse++;
        }

        var box = new ShapeConfig(ShapeKind.Box, default, new Position(1, 1, 1), 0, 0);
        var ball = new ShapeConfig(ShapeKind.Sphere, default, default, 0.75, 0);
        var p = new Position(4.5, 0, -4.5);
        var q = Rotation.Identity;
        const double limit = 4096 * 8;
        double inside = Math.BitDecrement(limit);
        double minusZero = BitConverter.Int64BitsToDouble(long.MinValue);
        Check("unit", p, box, q, true);
        Check("giant", p, box with { Size = new Position(40, 1, 40) }, q, true, layer: IndexLayer.Large);
        Check("sphere", default, ball, q, true, layer: IndexLayer.Fine);
        Check("all-just-inside", new Position(-inside, inside, inside), ball with { Radius = inside }, q, true, margin: inside);
        Check("box-just-inside", p, box with { Size = new Position(inside * 2, 1, 1) }, q, true);
        Check("position-negative-zero", p with { Y = minusZero }, box, q);
        Check("center-negative-zero", p, box with { LocalCenter = new Position(0, minusZero, 0) }, q);
        Check("rotation-negative-zero", p, ball, q with { Z = minusZero });
        Check("nonzero-center", p, ball with { LocalCenter = new Position(0, 0, double.Epsilon) }, q);
        Check("rotation-scaled", p, box, q with { W = 2 });
        Check("rotation-flipped", p, box, q with { W = -1 });
        Check("rotation-near", p, box, q with { X = double.Epsilon });
        Check("rotation-zero", p, ball, default);
        Check("capsule", p, new ShapeConfig(ShapeKind.Capsule, default, default, 0.5, 2), q);
        Check("unknown", p, box with { Kind = (ShapeKind)127 }, q);
        Check("negative-size", p, box with { Size = new Position(1, -1, 1) }, q);
        Check("negative-radius", p, ball with { Radius = -1 }, q);
        Check("layer", p, box, q, layer: (IndexLayer)127);
        Check("negative-margin", p, box, q, margin: -1);
        double tiny = Math.ScaleB(1.0, -1022);
        Check("min-normal", default, ball with { Radius = tiny }, q, true, width: tiny, margin: tiny);
        Check("max-subnormal", default, ball with { Radius = tiny }, q, width: Math.BitDecrement(tiny), margin: tiny);
        Check("finite-4L", p, box, q, true, width: Math.ScaleB(1.0, 1009));
        Check("overflow-4L", p, box, q, width: Math.ScaleB(1.0, 1010));
        foreach (double v in new[] { 0.0, minusZero, double.Epsilon, limit * 2, double.MaxValue })
        {
            Check($"box-{v:R}", p, box with { Size = new Position(1, 1, v) }, q);
        }
        foreach (double v in new[] { 0.0, minusZero, limit, Math.BitIncrement(limit), double.MaxValue })
        {
            Check($"radius-{v:R}", p, ball with { Radius = v }, q);
            Check($"margin-{v:R}", p, box, q, margin: v);
        }
        foreach (double v in new[] { -1.0, 0.0, minusZero, double.Epsilon, double.MaxValue })
        {
            Check($"width-{v:R}", p, box, q, width: v);
        }
        double edge = 4 * limit - 0.75; // 单位盒的半尺寸加余量恰好触及 K04 的界。
        foreach (double v in new[] { limit, Math.BitIncrement(limit), Math.BitDecrement(edge), edge, Math.BitIncrement(edge), double.MaxValue })
        {
            Check($"x-{v:R}", p with { X = -v }, box, q);
            Check($"y-{v:R}", p with { Y = v }, ball, q);
            Check($"z-{v:R}", p with { Z = v }, box, q);
        }
        foreach (double v in new[] { double.NaN, double.NegativeInfinity, double.PositiveInfinity })
        {
            Check($"position-{v:R}", p with { X = v }, box, q);
            Check($"orientation-{v:R}", p, ball, q with { W = v });
            Check($"unused-radius-{v:R}", p, box with { Radius = v }, q);
            Check($"unused-size-{v:R}", p, ball with { Size = new Position(0, v, 0) }, q);
            Check($"unused-height-{v:R}", p, box with { Height = v }, q);
            Check($"width-{v:R}", p, box, q, width: v);
            Check($"margin-{v:R}", p, box, q, margin: v);
        }
        Check("restore", p, ball, q, true);
        if (fastCount == 0 || fallbackTrue == 0 || fallbackFalse == 0)
            throw new InvalidOperationException("Missing path coverage");
        Console.WriteLine($"W1 PASS fast={fastCount} fallbackTrue={fallbackTrue} fallbackFalse={fallbackFalse}");
    }

    // e2258283 PublicFacadeBatch.cs 151–171 原方法体，仅将原宿主配置改为显式参数。
    private static bool Original(Position position, ShapeConfig shape, Rotation orientation, DeadlineHostOptions options)
    {
        if (!double.IsFinite(position.X) || !double.IsFinite(position.Y) || !double.IsFinite(position.Z))
        {
            return false;
        }
        try
        {
            WorldBounds bounds = ShapeGeometry.ComputeBounds(shape, position, orientation);
            WorldBounds extent = bounds.Expand(options.SafetyMargin);
            FatCoverageRules.ValidateCellsForBox(extent, options.Layer, options.CellWidth);
            return true;
        }
        catch (ArgumentException)
        {
            return false;
        }
        catch (OverflowException)
        {
            return false;
        }
    }
}
