using System;
using WorldSpatial.V1.Contracts;
using WorldSpatial.V1.Ports;
using WorldSpatial.V1.StaticObservers;

namespace WorldSpatial.StaticV2.Independent.G04;

/// <summary>静态点格、闭范围和单格几何盒的独立手算合同用例；不读取实体、视角、世界或时间轮。</summary>
internal static class Program
{
    private static int assertions;

    public static int Main()
    {
        try
        {
            Point(0, 0, 8, 0, 0, "N-G04.STATIC_LAYER", "P-G04.ORIGIN");
            Point(-0.5, -0.125, 8, -1, -1, "P-G04.NEGATIVE_LAYER", "N-G04.ROUND_NEGATIVE");
            Point(8, -8, 8, 1, -1, "P-G04.LAYER", "P-G04.EXACT8");
            Point(-16, 16, 8, -2, 2, "P-G04.LAYER", "P-G04.EXACT16");
            Point(Math.BitDecrement(8), Math.BitIncrement(-8), 8, 0, -1, "P-G04.LAYER", "P-G04.BEFORE8_AFTER_NEG8");
            Point(Math.BitIncrement(8), Math.BitDecrement(-8), 8, 1, -2, "P-G04.LAYER", "P-G04.AFTER8_BEFORE_NEG8");
            Point(-double.Epsilon, double.Epsilon, 8, -1, 0, "P-G04.LAYER", "P-G04.SUBNORMAL8");
            Point(-0.0, 0.0, 8, 0, 0, "P-G04.LAYER", "P-G04.NEGATIVE_ZERO");
            Point(8, -8, 16, 0, -1, "P-G04.LAYER", "P-G04.DIFFERENT_WIDTH");
            Point(16, -16, 16, 1, -1, "P-G04.LAYER", "P-G04.WIDTH16_EDGE");
            Point(Math.BitDecrement(16), Math.BitDecrement(-16), 16, 0, -2, "P-G04.LAYER", "P-G04.WIDTH16_NEAR");
            Point(-double.Epsilon, double.Epsilon, 16, -1, 0, "P-G04.LAYER", "P-G04.SUBNORMAL16");
            Point(17179869176.0, -17179869184.0, 8, int.MaxValue, int.MinValue, "P-G04.LAYER", "P-G04.MAX_MIN_INDEX");
            Point(17179869180.0, -17179869180.0, 8, int.MaxValue, int.MinValue, "P-G04.LAYER", "P-G04.INDEX_EDGE_INSIDE");

            Range(new ViewRect(0, -8, 8, 0), 8, 0, -1, 1, 0, "P-G04.CLOSED_POS");
            Range(new ViewRect(-16, -16, -8, -8), 8, -2, -2, -1, -1, "P-G04.CLOSED_NEG");
            Range(new ViewRect(8, -8, 8, -8), 8, 1, -1, 1, -1, "P-G04.POINT_RANGE");
            Range(new ViewRect(-double.Epsilon, 0, 0, double.Epsilon), 16, -1, 0, 0, 0, "P-G04.CLOSED_SUBNORMAL");
            Range(new ViewRect(-16, 8, 16, 32), 16, -1, 0, 1, 2, "P-G04.CLOSED16");
            Range(new ViewRect(-17179869184.0, -17179869184.0, 17179869176.0, 17179869176.0),
                8, int.MinValue, int.MinValue, int.MaxValue, int.MaxValue, "P-G04.CLOSED_MAX_MIN");

            Rect(new CellKey(IndexLayer.Static, 0, 0), 8, new ViewRect(0, 0, 8, 8), "P-G04.RECT_ORIGIN");
            Rect(new CellKey(IndexLayer.Static, -1, -2), 8, new ViewRect(-8, -16, 0, -8), "P-G04.RECT_NEG");
            Rect(new CellKey(IndexLayer.Static, 1, 0), 16, new ViewRect(16, 0, 32, 16), "P-G04.RECT_WIDTH16");
            Rect(new CellKey(IndexLayer.Static, -1, 1), 16, new ViewRect(-16, 16, 0, 32), "P-G04.RECT_DIAGONAL");
            Rect(new CellKey(IndexLayer.Static, int.MaxValue, int.MinValue), 8,
                new ViewRect(17179869176.0, -17179869184.0, 17179869184.0, -17179869176.0), "P-G04.RECT_INDEX_OVERFLOW_SAFE");
            Rect(new CellKey(IndexLayer.Static, 0, -1), double.Epsilon,
                new ViewRect(0, -double.Epsilon, double.Epsilon, 0), "P-G04.RECT_TINY_VALID_WIDTH");

            double[] invalidWidths = { 0, -0.0, -1, double.NaN, double.PositiveInfinity, double.NegativeInfinity };
            for (int index = 0; index < invalidWidths.Length; index++)
            {
                double width = invalidWidths[index];
                BadPoint(0, 0, width, "P-G04.BAD_POINT_WIDTH." + index);
                BadRange(new ViewRect(0, 0, 8, 8), width, "P-G04.BAD_RANGE_WIDTH." + index);
                BadRect(new CellKey(IndexLayer.Static, 0, 0), width, "P-G04.BAD_RECT_WIDTH." + index);
            }
            BadPoint(double.NaN, 0, 8, "P-G04.BAD_X_NAN");
            BadPoint(0, double.NaN, 8, "P-G04.BAD_Z_NAN");
            BadPoint(double.PositiveInfinity, 0, 8, "P-G04.BAD_X_INFINITY");
            BadPoint(0, double.NegativeInfinity, 8, "P-G04.BAD_Z_INFINITY");
            BadPoint(17179869184.0, 0, 8, "P-G04.X_ABOVE_MAX");
            BadPoint(-17179869192.0, 0, 8, "P-G04.X_BELOW_MIN");
            BadPoint(0, 17179869184.0, 8, "P-G04.Z_ABOVE_MAX");
            BadPoint(0, -17179869192.0, 8, "P-G04.Z_BELOW_MIN");
            BadPoint(double.MaxValue, 0, double.Epsilon, "P-G04.QUOTIENT_OVERFLOW");
            BadRange(new ViewRect(8, 0, 0, 1), 8, "P-G04.REVERSED_X");
            BadRange(new ViewRect(0, 8, 1, 0), 8, "P-G04.REVERSED_Z");
            BadRange(new ViewRect(0, 0, double.NaN, 1), 8, "P-G04.RANGE_NAN_MAX");
            BadRange(new ViewRect(0, double.NegativeInfinity, 1, 1), 8, "P-G04.RANGE_INF_MIN");
            BadRange(new ViewRect(0, 0, 17179869184.0, 1), 8, "P-G04.RANGE_OVERFLOW_MAX");
            BadRange(new ViewRect(-17179869192.0, 0, 1, 1), 8, "P-G04.RANGE_OVERFLOW_MIN");
            BadRect(new CellKey(IndexLayer.Fine, 1, 1), 8, "P-G04.LAYER_FINE_REJECT");
            BadRect(new CellKey(IndexLayer.Coarse, 1, 1), 8, "P-G04.LAYER_COARSE_REJECT");
            BadRect(new CellKey(IndexLayer.Large, 1, 1), 8, "P-G04.LAYER_LARGE_REJECT");
            BadRect(new CellKey((IndexLayer)99, 1, 1), 8, "P-G04.LAYER_UNKNOWN_REJECT");
            BadRect(new CellKey(IndexLayer.Static, 1, 0), double.MaxValue, "P-G04.RECT_MAX_EDGE_OVERFLOW");
            BadRect(new CellKey(IndexLayer.Static, 0, -2), double.MaxValue, "P-G04.RECT_MIN_EDGE_OVERFLOW");
            BadRect(new CellKey(IndexLayer.Static, int.MaxValue, int.MinValue), double.MaxValue, "P-G04.RECT_BOTH_OVERFLOW");

            Console.WriteLine("ST-G04 PURE PASS assertions=" + assertions + "; providers=N/A; noWorld=true");
            return 0;
        }
        catch (InvalidOperationException failure)
        {
            Console.Error.WriteLine("ST-G04 FAIL " + failure.Message);
            return failure.Message.StartsWith("N-G04.", StringComparison.Ordinal) ? 1 : 5;
        }
    }

    private static void Point(double x, double z, double width, int expectedX, int expectedZ, string layerLabel, string cellLabel)
    {
        Check(StaticCellResolver.TryGetPointCell(x, z, width, out CellKey actual), cellLabel + ".ACCEPT");
        Check(actual.Layer == IndexLayer.Static, layerLabel);
        Check(actual.X == expectedX && actual.Z == expectedZ, cellLabel);
    }

    private static void Range(ViewRect rect, double width, int minX, int minZ, int maxX, int maxZ, string label)
    {
        Check(StaticCellResolver.TryGetClosedRange(rect, width, out CellKey min, out CellKey max), label + ".ACCEPT");
        Check(min.Layer == IndexLayer.Static && max.Layer == IndexLayer.Static, label + ".LAYER");
        Check(min.X == minX && min.Z == minZ, label + ".MIN");
        Check(max.X == maxX && max.Z == maxZ, label + ".MAX");
    }

    private static void Rect(CellKey cell, double width, ViewRect expected, string label)
    {
        Check(StaticCellResolver.TryGetCellRect(cell, width, out ViewRect actual), label + ".ACCEPT");
        Check(actual == expected, label);
    }

    private static void BadPoint(double x, double z, double width, string label)
    {
        CellKey actual = new CellKey(IndexLayer.Large, 123, 456);
        Check(!StaticCellResolver.TryGetPointCell(x, z, width, out actual), label + ".REJECT");
        Check(actual == default, label + ".DEFAULT");
    }

    private static void BadRange(ViewRect rect, double width, string label)
    {
        CellKey min = new CellKey(IndexLayer.Large, 123, 456);
        CellKey max = new CellKey(IndexLayer.Fine, 12, 34);
        Check(!StaticCellResolver.TryGetClosedRange(rect, width, out min, out max), label + ".REJECT");
        Check(min == default && max == default, label + ".DEFAULT");
    }

    private static void BadRect(CellKey cell, double width, string label)
    {
        ViewRect rect = new ViewRect(1, 2, 3, 4);
        Check(!StaticCellResolver.TryGetCellRect(cell, width, out rect), label + ".REJECT");
        Check(rect == default, label + ".DEFAULT");
    }

    private static void Check(bool condition, string label)
    {
        assertions++;
        if (!condition)
        {
            throw new InvalidOperationException(label);
        }
        Console.WriteLine("ASSERT " + label);
    }
}
