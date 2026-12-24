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
    public const string JointCampaignHash = "65943b0b4457a279d0fbcba15745b19ae4c75f182d1602b1bb5734799cd2fd1f";
    public const string ObserverReferenceFramesHash = "7ff3b136982a3df6282e0b201e654120853f10f37cc2bd6b6f7e811dc0ba7a57";
    public const string ObserverFishFramesHash = "9ac398004fffdf0c6286184e54340136b7b8fb1ff5ef4e84e25e897adc1a75e5";
    public const string JointReferenceFramesHash = "47b515f302787f99ecc0bc23b2b6e471354a9cf5c2e6fc995cd68fb81d582e65";
    public const string JointFishFramesHash = "6219e004ed55a6da2ef7de163144253374310cb4df2f28e91478a56e1b4e0b99";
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
