using System;
using WorldSpatial.V1.Contracts;
using WorldSpatial.V1.Ports;

namespace WorldSpatial.V1.TestHarness.Replay;

/// <summary>由实际坐标与体型重算粗格占用及观察者粗区带，不依赖产品 AOI 或桶结构。</summary>
internal static class ReplayGeometry
{
    public static ReplayCell[] OccupiedCells(Position position, ShapeConfig shape, double cellSize)
    {
        double centerX = position.X + shape.LocalCenter.X;
        double centerZ = position.Z + shape.LocalCenter.Z;
        if (shape.Kind == ShapeKind.Box)
        {
            double halfX = shape.Size.X * 0.5;
            double halfZ = shape.Size.Z * 0.5;
            return BoxCells(centerX - halfX, centerX + halfX, centerZ - halfZ, centerZ + halfZ, cellSize);
        }

        double radius = shape.Radius;
        return CircleCells(centerX, centerZ, radius, cellSize);
    }

    private static ReplayCell[] BoxCells(double minX, double maxX, double minZ, double maxZ, double cellSize)
    {
        (int startX, int endX) = WorldConventions.ClosedAxisCells(minX, maxX, cellSize);
        (int startZ, int endZ) = WorldConventions.ClosedAxisCells(minZ, maxZ, cellSize);
        int count = checked((endX - startX + 1) * (endZ - startZ + 1));
        ReplayCell[] cells = new ReplayCell[count];
        int index = 0;
        for (int x = startX; ; x++)
        {
            for (int z = startZ; ; z++)
            {
                cells[index++] = new ReplayCell(x, z);
                if (z == endZ)
                {
                    break;
                }
            }

            if (x == endX)
            {
                break;
            }
        }

        return cells;
    }

    private static ReplayCell[] CircleCells(double centerX, double centerZ, double radius, double cellSize)
    {
        (int startX, int endX) = WorldConventions.ClosedAxisCells(centerX - radius, centerX + radius, cellSize);
        (int startZ, int endZ) = WorldConventions.ClosedAxisCells(centerZ - radius, centerZ + radius, cellSize);
        ReplayCell[] buffer = new ReplayCell[checked((endX - startX + 1) * (endZ - startZ + 1))];
        double radiusSquared = radius * radius;
        int count = 0;
        for (int x = startX; ; x++)
        {
            for (int z = startZ; ; z++)
            {
                if (CircleIntersectsClosedCell(centerX, centerZ, radiusSquared, x, z, cellSize))
                {
                    buffer[count++] = new ReplayCell(x, z);
                }

                if (z == endZ)
                {
                    break;
                }
            }

            if (x == endX)
            {
                break;
            }
        }

        ReplayCell[] result = new ReplayCell[count];
        Array.Copy(buffer, result, count);
        return result;
    }

    private static bool CircleIntersectsClosedCell(double centerX, double centerZ, double radiusSquared, int cellX, int cellZ, double cellSize)
    {
        double minX = cellX * cellSize;
        double maxX = (cellX + 1) * cellSize;
        double minZ = cellZ * cellSize;
        double maxZ = (cellZ + 1) * cellSize;
        double nearestX = Math.Clamp(centerX, minX, maxX);
        double nearestZ = Math.Clamp(centerZ, minZ, maxZ);
        double dx = centerX - nearestX;
        double dz = centerZ - nearestZ;
        return dx * dx + dz * dz <= radiusSquared;
    }

    public static Zone ClassifyZone(ReplayCell[] cells, ViewSpec view, double cellSize)
    {
        bool inPreload = false;
        for (int index = 0; index < cells.Length; index++)
        {
            ReplayCell cell = cells[index];
            if (CellInRegion(cell, view.Visible, view.VisibleFootprint, cellSize))
            {
                return Zone.Visible;
            }

            if (!inPreload && CellInRegion(cell, view.Preload, view.PreloadFootprint, cellSize))
            {
                inPreload = true;
            }
        }

        return inPreload ? Zone.Preload : Zone.Hidden;
    }

    private static bool CellInRegion(ReplayCell cell, ViewRect rect, IViewFootprint? footprint, double cellSize)
    {
        if (footprint != null)
        {
            ViewRect cellRect = new(
                cell.X * cellSize,
                cell.Z * cellSize,
                (cell.X + 1) * cellSize,
                (cell.Z + 1) * cellSize);
            return footprint.ClassifyCell(cellRect) != RegionCellRelation.Outside;
        }

        (int startX, int endX) = WorldConventions.ClosedAxisCells(rect.MinX, rect.MaxX, cellSize);
        if (cell.X < startX || cell.X > endX)
        {
            return false;
        }

        (int startZ, int endZ) = WorldConventions.ClosedAxisCells(rect.MinZ, rect.MaxZ, cellSize);
        return cell.Z >= startZ && cell.Z <= endZ;
    }
}
