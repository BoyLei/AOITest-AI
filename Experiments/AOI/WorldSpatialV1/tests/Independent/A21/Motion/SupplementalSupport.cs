using System;
using System.Collections.Generic;
using WorldSpatial.V1.Contracts;
using WorldSpatial.V1.Integration.Deadline;
using WorldSpatial.V1.Ports;

namespace WorldSpatial.V1.Independent.A21Motion;

/// <summary>补充公开场景共用的配置与输入构造；全部值显式给出，不读取产品默认期望。</summary>
internal static class SupplementalSupport
{
    public static DeadlineHostOptions Options(long predictionLimit, long visibleTicks, long preloadTicks, long externalTicks)
    {
        return new DeadlineHostOptions
        {
            CellWidth = 8.0,
            SafetyMargin = 0.25,
            Layer = IndexLayer.Coarse,
            TicksPerSecond = 1000,
            PredictionLimitTicks = predictionLimit,
            Capacity = 64,
            FishSpokes = 256,
            FineCellLimit = 64,
            CoarseCellLimit = 16,
            CoarseRatio = 2,
            StartTick = 0,
            VisibleTicks = visibleTicks,
            PreloadTicks = preloadTicks,
            ExternalTicks = externalTicks
        };
    }

    public static ShapeConfig Box(double size)
    {
        return new ShapeConfig(ShapeKind.Box, default, new Position(size, 1, size), 0, 0);
    }

    public static MotionPlan Plan(double vx, double vy, double vz, long validUntil, long revision)
    {
        return new MotionPlan(new Position(vx, vy, vz), validUntil, revision, MotionTrust.GuaranteedLinear);
    }

    public static Position Pos(double x, double y, double z)
    {
        return new Position(x, y, z);
    }

    public static BakedCell Cell(int x, int z)
    {
        return new BakedCell(x, z);
    }

    public static void AssertCells(HostEntitySnapshot snapshot, string tag, params BakedCell[] expected)
    {
        HashSet<string> expectedSet = new HashSet<string>();
        for (int index = 0; index < expected.Length; index++)
        {
            expectedSet.Add("Coarse:" + expected[index].X + ":" + expected[index].Z);
        }

        HashSet<string> actual = new HashSet<string>();
        for (int index = 0; index < snapshot.RegisteredCells.Length; index++)
        {
            CellKey cell = snapshot.RegisteredCells[index];
            actual.Add(cell.Layer.ToString() + ":" + cell.X + ":" + cell.Z);
        }

        Suite.True(actual.SetEquals(expectedSet), tag,
            "cells expected=" + string.Join(";", expectedSet) + " actual=" + string.Join(";", actual));
    }
}
