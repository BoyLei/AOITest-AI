using System;
using System.Collections.Generic;
using WorldSpatial.V1.Contracts;
using WorldSpatial.V1.Deadline;
using WorldSpatial.V1.Integration.Deadline;
using WorldSpatial.V1.Integration.PublicFacade;
using WorldSpatial.V1.Ports;
using WorldSpatial.V1.Precision;

namespace Independent.A24;

/// <summary>A24 独立套件公共夹具：创建真实 PublicAoiWorld、独立几何/格真值与缓冲读取辅助，不改产品。</summary>
internal static class A24TestSupport
{
    public static readonly ShapeConfig UnitBox = new(ShapeKind.Box, default, new Position(1, 1, 1), 0, 0);
    private static int nextWorldId = 8001;

    public static PublicAoiWorld NewWorld(DeadlineProviderKind provider, long? worldId = null, long sessionId = 1, int fine = 64, int coarse = 16, int ratio = 2,
        IndexLayer layer = IndexLayer.Coarse, double margin = 0.25, long visible = 200, long preload = 300, long external = 500)
    {
        DeadlineHostOptions options = BuildOptions(fine, coarse, ratio, layer, margin, visible, preload, external);
        long id = worldId ?? nextWorldId++;
        return new PublicAoiWorld(new WorldSession(id, sessionId), provider, options);
    }

    public static TestWorld NewTestWorld(DeadlineProviderKind provider, long? worldId = null, long sessionId = 1, int fine = 64, int coarse = 16, int ratio = 2,
        IndexLayer layer = IndexLayer.Coarse, double margin = 0.25, long visible = 200, long preload = 300, long external = 500)
    {
        DeadlineHostOptions options = BuildOptions(fine, coarse, ratio, layer, margin, visible, preload, external);
        long id = worldId ?? nextWorldId++;
        return new TestWorld(new WorldSession(id, sessionId), provider, options);
    }

    private static DeadlineHostOptions BuildOptions(int fine, int coarse, int ratio, IndexLayer layer, double margin, long visible, long preload, long external)
    {
        return new DeadlineHostOptions
        {
            Capacity = 32,
            CellWidth = 8.0,
            SafetyMargin = margin,
            Layer = layer,
            TicksPerSecond = 1000,
            PredictionLimitTicks = 200,
            FishSpokes = 256,
            FineCellLimit = fine,
            CoarseCellLimit = coarse,
            CoarseRatio = ratio,
            StartTick = 0,
            VisibleTicks = visible,
            PreloadTicks = preload,
            ExternalTicks = external
        };
    }

    public static ViewRect Rect(int cellX, int cellZ)
    {
        return new ViewRect(cellX * 8.0, cellZ * 8.0, (cellX + 1) * 8.0 - 0.001, (cellZ + 1) * 8.0 - 0.001);
    }

    public static ViewSpec ViewAt(int visibleX, int visibleZ, int preloadX, int preloadZ)
    {
        return new ViewSpec(Rect(visibleX, visibleZ), Rect(preloadX, preloadZ));
    }

    public static MotionPlan LinearPlan(double vx, double vz, long validUntil, long revision)
    {
        return new MotionPlan(new Position(vx, 0, vz), validUntil, revision, MotionTrust.GuaranteedLinear);
    }

    public static Rotation Yaw90()
    {
        double half = Math.Sqrt(0.5);
        return new Rotation(0, half, 0, half);
    }

    public static Position RotateUnit(Rotation rotation, Position vector)
    {
        double norm = Math.Sqrt(rotation.X * rotation.X + rotation.Y * rotation.Y + rotation.Z * rotation.Z + rotation.W * rotation.W);
        double x = rotation.X / norm;
        double y = rotation.Y / norm;
        double z = rotation.Z / norm;
        double w = rotation.W / norm;
        double tx = 2.0 * (y * vector.Z - z * vector.Y);
        double ty = 2.0 * (z * vector.X - x * vector.Z);
        double tz = 2.0 * (x * vector.Y - y * vector.X);
        return new Position(
            vector.X + w * tx + (y * tz - z * ty),
            vector.Y + w * ty + (z * tx - x * tz),
            vector.Z + w * tz + (x * ty - y * tx));
    }

    /// <summary>独立几何真值：按局部中心/朝向/盒尺寸、安全余量展开与闭区间取整得到保守登记格。</summary>
    public static CellKey[] FatBoxCells(Position origin, Rotation orientation, ShapeConfig shape, double cellWidth, double margin, IndexLayer layer)
    {
        Position rotatedCenter = RotateUnit(orientation, shape.LocalCenter);
        Position center = new(origin.X + rotatedCenter.X, origin.Y + rotatedCenter.Y, origin.Z + rotatedCenter.Z);
        Position axisX = RotateUnit(orientation, new Position(1, 0, 0));
        Position axisY = RotateUnit(orientation, new Position(0, 1, 0));
        Position axisZ = RotateUnit(orientation, new Position(0, 0, 1));
        double hx = shape.Size.X * 0.5;
        double hy = shape.Size.Y * 0.5;
        double hz = shape.Size.Z * 0.5;
        double ex = Math.Abs(axisX.X) * hx + Math.Abs(axisY.X) * hy + Math.Abs(axisZ.X) * hz;
        double ez = Math.Abs(axisX.Z) * hx + Math.Abs(axisY.Z) * hy + Math.Abs(axisZ.Z) * hz;
        int minX = (int)Math.Floor((center.X - ex - margin) / cellWidth);
        int maxX = (int)Math.Floor((center.X + ex + margin) / cellWidth);
        int minZ = (int)Math.Floor((center.Z - ez - margin) / cellWidth);
        int maxZ = (int)Math.Floor((center.Z + ez + margin) / cellWidth);
        List<CellKey> cells = new();
        for (int x = minX; x <= maxX; x++)
        {
            for (int z = minZ; z <= maxZ; z++)
            {
                cells.Add(new CellKey(layer, x, z));
            }
        }
        cells.Sort(CompareCell);
        return cells.ToArray();
    }

    public static int CompareCell(CellKey left, CellKey right)
    {
        int layer = left.Layer.CompareTo(right.Layer);
        if (layer != 0)
        {
            return layer;
        }
        int x = left.X.CompareTo(right.X);
        return x != 0 ? x : left.Z.CompareTo(right.Z);
    }

    public static bool SameCells(CellKey[] left, CellKey[] right)
    {
        return TruthOracle.SameCells(left, right);
    }

    public static bool SameBaked(BakedCell[] actual, BakedCell[] expected)
    {
        if (actual.Length != expected.Length)
        {
            return false;
        }
        foreach (BakedCell cell in expected)
        {
            if (!ContainsBaked(actual, cell))
            {
                return false;
            }
        }
        foreach (BakedCell cell in actual)
        {
            if (!ContainsBaked(expected, cell))
            {
                return false;
            }
        }
        return true;
    }

    public static bool ContainsBaked(BakedCell[] items, BakedCell target)
    {
        for (int i = 0; i < items.Length; i++)
        {
            if (items[i] == target)
            {
                return true;
            }
        }
        return false;
    }

    public static List<EntityHandle> CellMembers(PublicAoiWorld world, CellKey cell)
    {
        EntityHandle[] buffer = new EntityHandle[16];
        ReadCount count = world.ReadPublishedCell(cell, buffer);
        if (count.Status == ReadStatus.InsufficientCapacity)
        {
            buffer = new EntityHandle[count.Required];
            count = world.ReadPublishedCell(cell, buffer);
        }
        List<EntityHandle> members = new();
        for (int i = 0; i < count.Written; i++)
        {
            members.Add(buffer[i]);
        }
        return members;
    }

    public static bool CellHas(PublicAoiWorld world, CellKey cell, EntityHandle entity)
    {
        return CellMembers(world, cell).Contains(entity);
    }

    public static void CheckZone(PublicAoiWorld world, ObserverHandle observer, EntityHandle entity, Zone expected, CheckLog log, string id)
    {
        log.Expect(world.GetState(observer, entity) == expected, id);
    }

    public static Dictionary<CellKey, RegionCellRelation> MakeRelations(params (CellKey Cell, RegionCellRelation Relation)[] items)
    {
        Dictionary<CellKey, RegionCellRelation> result = new();
        for (int i = 0; i < items.Length; i++)
        {
            result[items[i].Cell] = items[i].Relation;
        }
        return result;
    }

    public static List<EntityHandle> CellMembers(TestWorld host, CellKey cell)
    {
        EntityHandle[] buffer = new EntityHandle[16];
        ReadCount count = host.ReadPublishedCell(cell, buffer);
        if (count.Status == ReadStatus.InsufficientCapacity)
        {
            buffer = new EntityHandle[count.Required];
            count = host.ReadPublishedCell(cell, buffer);
        }
        List<EntityHandle> members = new();
        for (int i = 0; i < count.Written; i++)
        {
            members.Add(buffer[i]);
        }
        return members;
    }

    public static bool CellHas(TestWorld host, CellKey cell, EntityHandle entity)
    {
        return CellMembers(host, cell).Contains(entity);
    }

    public static void CheckZone(TestWorld host, ObserverHandle observer, EntityHandle entity, Zone expected, CheckLog log, string id)
    {
        log.Expect(host.TryGetObserverZone(observer, entity, out Zone actual) && actual == expected, id);
    }

    public static bool SameSet(HashSet<EntityHandle> left, IEnumerable<EntityHandle> right)
    {
        HashSet<EntityHandle> other = new(right);
        return left.SetEquals(other);
    }

    public static PublishedObserverBatch FindBatch(TestWorld host, ObserverHandle observer, long version)
    {
        for (int i = 0; i < host.PublishedBatches.Count; i++)
        {
            PublishedObserverBatch batch = host.PublishedBatches[i];
            if (batch.Observer == observer && batch.Version == version)
            {
                return batch;
            }
        }
        return null;
    }

    public static bool BatchExact(TestWorld host, ObserverHandle observer, long version, EntityHandle entity, Zone oldZone, Zone newZone)
    {
        PublishedObserverBatch batch = FindBatch(host, observer, version);
        return batch != null && batch.Changes.Length == 1 && batch.Changes[0].Entity == entity &&
            batch.Changes[0].Old == oldZone && batch.Changes[0].New == newZone;
    }

    public static string HandleSetText(IEnumerable<EntityHandle> handles)
    {
        List<string> parts = new();
        foreach (EntityHandle handle in handles)
        {
            parts.Add(handle.Slot + ":" + handle.Generation);
        }
        parts.Sort(StringComparer.Ordinal);
        return string.Join(",", parts);
    }
}
