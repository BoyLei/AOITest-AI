using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using WorldSpatial.V1.Contracts;

namespace WorldSpatial.V1.StaticIndex;

/// <summary>仅在场景加载时校验、拷贝并冻结实际烘焙格与原形；不访问活动索引。</summary>
internal static class SceneLoader
{
    internal static readonly IComparer<BakedCell> CellOrder =
        Comparer<BakedCell>.Create((left, right) =>
        {
            int x = left.X.CompareTo(right.X);
            return x != 0 ? x : left.Z.CompareTo(right.Z);
        });

    private readonly record struct Pending(StaticEntity Entity, int Start, int Count, Position[] Vertices, int[] Triangles);

    internal static Dictionary<long, StaticObjectView>? Read(IStaticSceneData source, WorldSession owner,
        long sceneId, long epoch, int threshold)
    {
        int count = source.Count;
        if (count < 0)
        {
            return null;
        }
        List<Pending> rows = new();
        List<BakedCell> pool = new();
        HashSet<long> ids = new();
        for (int i = 0; i < count; i++)
        {
            StaticEntity entity = source.At(i);
            if (!ids.Add(entity.LocalId) || !Finite(entity.WorldPosition) || !ValidShape(entity.BroadGeometry))
            {
                return null;
            }
            ReadOnlySpan<BakedCell> cells = source.OccupiedCells(i);
            if (cells.IsEmpty)
            {
                return null;
            }
            int start = pool.Count;
            pool.EnsureCapacity(checked(start + cells.Length));
            foreach (BakedCell cell in cells)
            {
                pool.Add(cell);
            }
            pool.Sort(start, cells.Length, CellOrder);
            int unique = 1;
            for (int j = 1; j < cells.Length; j++)
            {
                if (pool[start + j] != pool[start + unique - 1])
                {
                    pool[start + unique++] = pool[start + j];
                }
            }
            pool.RemoveRange(start + unique, cells.Length - unique);
            Position[] vertices = source.OriginalVertices(i).ToArray();
            int[] triangles = source.OriginalTriangles(i).ToArray();
            if (!ValidMesh(vertices, triangles))
            {
                return null;
            }
            rows.Add(new Pending(entity, start, unique, vertices, triangles));
        }
        BakedCell[] frozenCells = pool.ToArray();
        Dictionary<long, StaticObjectView> records = new(rows.Count);
        foreach (Pending row in rows)
        {
            StaticKey key = new(owner, sceneId, row.Entity.LocalId, epoch);
            records.Add(key.LocalId, new StaticObjectView(key, row.Entity, frozenCells, row.Start, row.Count,
                row.Count > threshold, row.Vertices, row.Triangles));
        }
        return records;
    }

    private static bool Finite(Position p) => double.IsFinite(p.X) && double.IsFinite(p.Y) && double.IsFinite(p.Z);

    private static bool ValidShape(ShapeConfig shape)
    {
        if (!Finite(shape.LocalCenter) || !Finite(shape.Size) || !double.IsFinite(shape.Radius) || !double.IsFinite(shape.Height))
        {
            return false;
        }
        // 零宽格点、平面与线段是可表示的静态粗包；只校验所选原语使用的物理量。
        return shape.Kind switch
        {
            ShapeKind.Box => shape.Size.X >= 0 && shape.Size.Y >= 0 && shape.Size.Z >= 0,
            ShapeKind.Sphere => shape.Radius >= 0,
            ShapeKind.Capsule => shape.Radius >= 0 && shape.Height >= 2 * shape.Radius,
            _ => false
        };
    }

    private static bool ValidMesh(Position[] vertices, int[] triangles)
    {
        if (vertices.Length == 0 || triangles.Length == 0)
        {
            return vertices.Length == 0 && triangles.Length == 0;
        }
        if (vertices.Length < 3 || triangles.Length % 3 != 0)
        {
            return false;
        }
        foreach (Position v in vertices)
        {
            if (!Finite(v))
            {
                return false;
            }
        }
        foreach (int index in triangles)
        {
            if ((uint)index >= (uint)vertices.Length)
            {
                return false;
            }
        }
        return true;
    }
}
