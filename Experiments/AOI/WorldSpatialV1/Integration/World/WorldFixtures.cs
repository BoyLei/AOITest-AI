using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using WorldSpatial.V1.Contracts;

namespace WorldSpatial.V1.Integration.World;

/// <summary>真实 A04 静态场景包夹具的不可变单行：原形保守几何、原场景局部 ID 与实际烘焙占格。</summary>
internal sealed class WorldStaticRow
{
    public WorldStaticRow(long localId, Position position, ShapeConfig broadGeometry, BakedCell[] cells, Position[] vertices, int[] triangles)
    {
        LocalId = localId;
        Position = position;
        BroadGeometry = broadGeometry;
        Cells = cells;
        Vertices = vertices;
        Triangles = triangles;
    }

    public long LocalId { get; }

    public Position Position { get; }

    public ShapeConfig BroadGeometry { get; }

    public BakedCell[] Cells { get; }

    public Position[] Vertices { get; }

    public int[] Triangles { get; }
}

/// <summary>固定夹具静态场景包：直接以 IStaticSceneData 真实接口向 A04 提供原形、顶点三角形与实际烘焙格，不回填 AABB 洞。</summary>
internal sealed class WorldStaticPackage : IStaticSceneData
{
    private readonly WorldStaticRow[] rows;

    public WorldStaticPackage(long sceneId, params WorldStaticRow[] rows)
    {
        SceneId = sceneId;
        this.rows = rows;
    }

    public long SceneId { get; }

    public int Count => rows.Length;

    public StaticEntity At(int index)
    {
        WorldStaticRow row = rows[index];
        return new StaticEntity(row.LocalId, row.Position, row.BroadGeometry);
    }

    public ReadOnlySpan<BakedCell> OccupiedCells(int index)
    {
        return rows[index].Cells;
    }

    public ReadOnlySpan<Position> OriginalVertices(int index)
    {
        return rows[index].Vertices;
    }

    public ReadOnlySpan<int> OriginalTriangles(int index)
    {
        return rows[index].Triangles;
    }
}

/// <summary>固定静态包目录与规范文本哈希：大立方体、五格球、带洞 L 形、负坐标、跨场景同局部 ID 与第三包卸载隔离。</summary>
internal static class WorldFixtures
{
    public static readonly string[] AllIds = { "scene-core", "scene-dup", "scene-extra" };

    public static WorldStaticPackage Resolve(string packageId)
    {
        switch (packageId)
        {
            case "scene-core":
            {
                return BuildCore();
            }
            case "scene-dup":
            {
                return new WorldStaticPackage(
                    2,
                    BoxRow(1, new Position(44, 2, 12), new Position(4, 4, 4), new[] { new BakedCell(5, 1) }),
                    BoxRow(10, new Position(60, 2, 44), new Position(4, 4, 4), new[] { new BakedCell(7, 5) }));
            }
            case "scene-extra":
            {
                return new WorldStaticPackage(3, BoxRow(1, new Position(12, 2, 44), new Position(4, 4, 4), new[] { new BakedCell(1, 5) }));
            }
            default:
            {
                throw new ArgumentOutOfRangeException(nameof(packageId), "unknown fixture package " + packageId);
            }
        }
    }

    public static string CanonicalText()
    {
        StringBuilder builder = new();
        for (int i = 0; i < AllIds.Length; i++)
        {
            string id = AllIds[i];
            WorldStaticPackage package = Resolve(id);
            builder.Append("package=").Append(id).Append('|').Append(package.SceneId.ToString(CultureInfo.InvariantCulture)).Append('|')
                .Append(package.Count.ToString(CultureInfo.InvariantCulture)).Append('\n');
            for (int r = 0; r < package.Count; r++)
            {
                StaticEntity entity = package.At(r);
                builder.Append("  row=").Append(entity.LocalId.ToString(CultureInfo.InvariantCulture)).Append('|')
                    .Append(WorldCanon.Pos(entity.WorldPosition)).Append('|').Append(WorldCanon.Shape(entity.BroadGeometry)).Append("|cells=");
                ReadOnlySpan<BakedCell> cells = package.OccupiedCells(r);
                builder.Append(CellsText(cells)).Append("|verts=");
                ReadOnlySpan<Position> verts = package.OriginalVertices(r);
                for (int v = 0; v < verts.Length; v++)
                {
                    if (v > 0)
                    {
                        builder.Append(';');
                    }

                    builder.Append(WorldCanon.Pos(verts[v]));
                }

                builder.Append("|tris=");
                ReadOnlySpan<int> tris = package.OriginalTriangles(r);
                for (int t = 0; t < tris.Length; t++)
                {
                    if (t > 0)
                    {
                        builder.Append(',');
                    }

                    builder.Append(tris[t].ToString(CultureInfo.InvariantCulture));
                }

                builder.Append('\n');
            }
        }

        return builder.ToString();
    }

    public static string Hash()
    {
        return WorldCanon.Sha256(CanonicalText());
    }

    private static WorldStaticPackage BuildCore()
    {
        WorldStaticRow bigCube = BoxRow(
            1,
            new Position(12, 4, 12),
            new Position(16, 8, 16),
            new[]
            {
                new BakedCell(0, 0), new BakedCell(1, 0), new BakedCell(2, 0),
                new BakedCell(0, 1), new BakedCell(1, 1), new BakedCell(2, 1),
                new BakedCell(0, 2), new BakedCell(1, 2), new BakedCell(2, 2)
            });
        WorldStaticRow sphere = new WorldStaticRow(
            2,
            new Position(12, 4, 12),
            new ShapeConfig(ShapeKind.Sphere, default, default, 5, 0),
            new[]
            {
                new BakedCell(1, 1), new BakedCell(0, 1), new BakedCell(2, 1), new BakedCell(1, 0), new BakedCell(1, 2)
            },
            Array.Empty<Position>(),
            Array.Empty<int>());
        WorldStaticRow lShape = CreateLShape();
        WorldStaticRow negative = BoxRow(
            4,
            new Position(-8, 2, -4),
            new Position(14, 4, 6),
            new[] { new BakedCell(-2, -1), new BakedCell(-1, -1) });
        return new WorldStaticPackage(1, bigCube, sphere, lShape, negative);
    }

    private static WorldStaticRow BoxRow(long localId, Position position, Position size, BakedCell[] cells)
    {
        double hx = size.X * 0.5;
        double hy = size.Y * 0.5;
        double hz = size.Z * 0.5;
        Position[] vertices = new[]
        {
            new Position(position.X - hx, position.Y - hy, position.Z - hz),
            new Position(position.X + hx, position.Y - hy, position.Z - hz),
            new Position(position.X + hx, position.Y - hy, position.Z + hz),
            new Position(position.X - hx, position.Y - hy, position.Z + hz),
            new Position(position.X - hx, position.Y + hy, position.Z - hz),
            new Position(position.X + hx, position.Y + hy, position.Z - hz),
            new Position(position.X + hx, position.Y + hy, position.Z + hz),
            new Position(position.X - hx, position.Y + hy, position.Z + hz)
        };
        int[] triangles = new[]
        {
            0, 2, 1, 0, 3, 2,
            4, 5, 6, 4, 6, 7,
            0, 1, 5, 0, 5, 4,
            1, 2, 6, 1, 6, 5,
            2, 3, 7, 2, 7, 6,
            3, 0, 4, 3, 4, 7
        };
        ShapeConfig geometry = new ShapeConfig(ShapeKind.Box, default, size, 0, 0);
        return new WorldStaticRow(localId, position, geometry, cells, vertices, triangles);
    }

    private static WorldStaticRow CreateLShape()
    {
        // 真实 L 形由两块闭合盒组成，占据 (3,0),(4,0),(3,1) 三格，凹洞 (4,1) 不填入。
        List<Position> vertices = new();
        List<int> triangles = new();
        AppendBox(vertices, triangles, new Position(28, 2, 8), new Position(8, 4, 16));
        AppendBox(vertices, triangles, new Position(36, 2, 4), new Position(8, 4, 8));
        ShapeConfig broad = new ShapeConfig(ShapeKind.Box, default, new Position(16, 4, 16), 0, 0);
        return new WorldStaticRow(
            3,
            new Position(32, 2, 8),
            broad,
            new[] { new BakedCell(3, 0), new BakedCell(4, 0), new BakedCell(3, 1) },
            vertices.ToArray(),
            triangles.ToArray());
    }

    private static void AppendBox(List<Position> vertices, List<int> triangles, Position center, Position size)
    {
        int start = vertices.Count;
        double hx = size.X * 0.5;
        double hy = size.Y * 0.5;
        double hz = size.Z * 0.5;
        vertices.Add(new Position(center.X - hx, center.Y - hy, center.Z - hz));
        vertices.Add(new Position(center.X + hx, center.Y - hy, center.Z - hz));
        vertices.Add(new Position(center.X + hx, center.Y - hy, center.Z + hz));
        vertices.Add(new Position(center.X - hx, center.Y - hy, center.Z + hz));
        vertices.Add(new Position(center.X - hx, center.Y + hy, center.Z - hz));
        vertices.Add(new Position(center.X + hx, center.Y + hy, center.Z - hz));
        vertices.Add(new Position(center.X + hx, center.Y + hy, center.Z + hz));
        vertices.Add(new Position(center.X - hx, center.Y + hy, center.Z + hz));
        int[] local =
        {
            0, 2, 1, 0, 3, 2,
            4, 5, 6, 4, 6, 7,
            0, 1, 5, 0, 5, 4,
            1, 2, 6, 1, 6, 5,
            2, 3, 7, 2, 7, 6,
            3, 0, 4, 3, 4, 7
        };
        for (int i = 0; i < local.Length; i++)
        {
            triangles.Add(start + local[i]);
        }
    }

    private static string CellsText(ReadOnlySpan<BakedCell> cells)
    {
        StringBuilder builder = new();
        for (int i = 0; i < cells.Length; i++)
        {
            if (i > 0)
            {
                builder.Append(';');
            }

            builder.Append(WorldCanon.Cell(cells[i]));
        }

        return builder.ToString();
    }
}
