using System;
using System.Collections.Generic;
using WorldSpatial.V1.Contracts;
using WorldSpatial.V1.Ports;

namespace Independent.A21.Observer;

/// <summary>固定 campaign 哈希绑定与独立几何/区带真值；全部由输入与合同推导。</summary>
internal static class Oracle
{
    public const string FixtureHash = "1e37d9fd6b6445c35d5aa0166dd9a572732fe4acd42266045f56f7a3e1f0cbc3";
    public const string ObserverCampaignHash = "65f3407701164cae0a364b97b786e041b9b9250b7c78003486bf7a08ba49da5b";
    public const string JointCampaignHash = "e60a9152a7373f8c4fd141991ad217f70a231ab2eab738589c218a7d7df7cc10";
    public const string ObserverReferenceFramesHash = "89768e84df6914a0a121873fa5c6640db6cd986404e2db4df65c398567dffc0c";
    public const string ObserverFishFramesHash = "6cfc091db7d8e44168ef2c61de38c6c6448a1ef089be49c7a88a741eed27f47a";
    public const string JointReferenceFramesHash = "f5f3876946af91078828120c926f5f8c74e1f4363367df76b1ae1eb77be76fc0";
    public const string JointFishFramesHash = "b8a0067fa3c9dc1da9daa90308dd975242280660aaad42da2d1f0a5a52695a56";
    public const string ReferenceProviderKind = "Reference";
    public const string FishProviderKind = "FishMMO";
    public const string ReferenceProviderId = "reference-deadline-m1";
    public const string FishProviderId = "fishmmo-timerwheel-1155a0dee2f9";

    private const double CellWidth = 8.0;

    public static ViewRect ViewRectCell(int x, int z)
    {
        return new ViewRect(x * CellWidth, z * CellWidth, (x + 1) * CellWidth - 0.001, (z + 1) * CellWidth - 0.001);
    }

    public static ViewSpec View(int visualX, int visualZ, int preloadX, int preloadZ)
    {
        return new ViewSpec(ViewRectCell(visualX, visualZ), ViewRectCell(preloadX, preloadZ));
    }

    public static HashSet<CellKey> RectCells(ViewRect rect)
    {
        int minX = PointCell(rect.MinX);
        int maxX = PointCell(rect.MaxX);
        int minZ = PointCell(rect.MinZ);
        int maxZ = PointCell(rect.MaxZ);
        HashSet<CellKey> cells = new();
        for (int z = minZ; z <= maxZ; z++)
        {
            for (int x = minX; x <= maxX; x++)
            {
                cells.Add(new CellKey(IndexLayer.Coarse, x, z));
            }
        }
        return cells;
    }

    public static int PointCell(double value)
    {
        double quotient = value / CellWidth;
        double floor = quotient == 0 && value < 0 ? -1 : Math.Floor(quotient);
        return (int)floor;
    }

    public static (HashSet<CellKey> Visible, HashSet<CellKey> PreloadOnly) ResolveView(ViewSpec view)
    {
        HashSet<CellKey> visible = RectCells(view.Visible);
        HashSet<CellKey> preload = RectCells(view.Preload);
        preload.ExceptWith(visible);
        return (visible, preload);
    }

    public static HashSet<CellKey> BoxCells(double x, double z, double sizeX, double sizeZ, double margin = 0.25)
    {
        int minX = PointCell(x - sizeX / 2.0 - margin);
        int maxX = PointCell(x + sizeX / 2.0 + margin);
        int minZ = PointCell(z - sizeZ / 2.0 - margin);
        int maxZ = PointCell(z + sizeZ / 2.0 + margin);
        HashSet<CellKey> cells = new();
        for (int cz = minZ; cz <= maxZ; cz++)
        {
            for (int cx = minX; cx <= maxX; cx++)
            {
                cells.Add(new CellKey(IndexLayer.Coarse, cx, cz));
            }
        }
        return cells;
    }

    public static string ZoneOf(IEnumerable<CellKey> occupied, HashSet<CellKey> visible, HashSet<CellKey> preloadOnly)
    {
        bool inVisible = false;
        bool inPreload = false;
        foreach (CellKey cell in occupied)
        {
            if (visible.Contains(cell))
            {
                inVisible = true;
            }
            else if (preloadOnly.Contains(cell))
            {
                inPreload = true;
            }
        }
        return inVisible ? "Visible" : inPreload ? "Preload" : "Hidden";
    }
}
