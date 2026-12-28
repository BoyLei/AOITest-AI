using System;
using System.Collections.Generic;
using System.Linq;
using WorldSpatial.V1.Contracts;
using WorldSpatial.V1.StaticIndex;

/// <summary>作者的静态场景包快照与双路径回归；不替代独立测试。</summary>
internal static class Program
{
    private static int checks;
    private static readonly WorldSession World = new(11, 7);
    private static readonly ShapeConfig Box = new(ShapeKind.Box, default, new Position(16, 3, 16), 0, 0);
    private static readonly ShapeConfig Sphere = new(ShapeKind.Sphere, default, default, 5, 0);

    private sealed record Row(long Id, ShapeConfig Shape, BakedCell[] Cells, Position[] Vertices, int[] Triangles);

    private sealed class Package : IStaticSceneData
    {
        internal Row[] Rows { get; }
        internal Action? ReadHook { get; set; }
        internal Package(long scene, params Row[] rows)
        {
            SceneId = scene;
            Rows = rows;
        }
        public long SceneId { get; }
        public int Count => Rows.Length;
        public StaticEntity At(int index)
        {
            ReadHook?.Invoke();
            return new(Rows[index].Id, new(12, 0, 12), Rows[index].Shape);
        }
        public ReadOnlySpan<BakedCell> OccupiedCells(int index) => Rows[index].Cells;
        public ReadOnlySpan<Position> OriginalVertices(int index) => Rows[index].Vertices;
        public ReadOnlySpan<int> OriginalTriangles(int index) => Rows[index].Triangles;
    }

    private static Row Geometry(long id, ShapeConfig shape, params (int x, int z)[] cells) =>
        new(id, shape, cells.Select(c => new BakedCell(c.x, c.z)).ToArray(), [], []);

    private static void Expect(bool value, string label)
    {
        if (!value)
        {
            throw new InvalidOperationException(label);
        }
        checks++;
    }

    private static void Route(int limit)
    {
        var grid = new StaticSpatialIndex(World, limit);
        var cube = Geometry(1, Box, (0,0),(0,1),(0,2),(1,0),(1,1),(1,2),(2,0),(2,1),(2,2));
        var ball = Geometry(2, Sphere, (1,0),(0,1),(1,1),(2,1),(1,2),(1,2));
        var l = Geometry(3, Box, (-2,-2),(-1,-2),(0,-2),(-2,-1),(-2,0)) with
        {
            Vertices = [new(-15,0,-15),new(6,0,-15),new(6,0,-9),new(-9,0,-9),new(-9,0,6),new(-15,0,6)],
            Triangles = [0,1,2,0,2,3,0,3,4,0,4,5]
        };
        var p = new Package(10, cube, ball, l);
        Expect(grid.Import(p) == WriteStatus.Queued, "load");
        BakedCell originalCell = l.Cells[0];
        Position originalVertex = l.Vertices[0];
        var expected = p.Rows.Select(r => r.Cells.ToHashSet()).ToArray();
        l.Cells[0] = new(99,99);
        l.Vertices[0] = default;
        long writes = grid.BucketAdds + grid.LargeAdds;
        var found = new HashSet<StaticKey>();
        for (int z = -3; z <= 3; z++)
        {
            for (int x = -3; x <= 3; x++)
            {
                BakedCell q = new(x,z);
                grid.Query([q,q], found);
                var truth = p.Rows.Where((r,i) => expected[i].Contains(q)).Select(r => r.Id);
                Expect(found.Select(k => k.LocalId).ToHashSet().SetEquals(truth), "route at " + q);
            }
        }
        grid.Query([new(1,1),new(1,0),new(1,1)], found);
        Expect(found.Count == 2 && grid.EntityCount == 3 && grid.SceneCount == 1, "dedup and counts");
        Expect(grid.TryResolve(10,3,out var old) && grid.TryGet(old,out var obj) &&
            obj.CellCount == 5 && obj.Cells.Contains(originalCell) && obj.OriginalVertices[0] == originalVertex &&
            obj.OriginalTriangles.Length == 12, "preserves copied original footprint and mesh");
        long normalRefs = expected.Where(set => set.Count <= limit).Sum(set => set.Count);
        int big = expected.Count(set => set.Count > limit);
        Expect(grid.BucketAdds == normalRefs && grid.LargeCount == big, "exact exclusive route");
        Expect(writes == grid.BucketAdds + grid.LargeAdds && grid.Version == 1, "stationary no writes/version");
        var shadow = new Package(20, Geometry(3, Box, (-2,-2)));
        Expect(grid.Import(shadow) == WriteStatus.Queued && grid.TryResolve(20,3,out var other) && old != other, "two scenes");
        grid.Query([new(-2,-2)],found);
        Expect(found.Count == 2, "scene keys not conflated");
        Expect(grid.Remove(old with {Owner = new WorldSession(99,99)}) == WriteStatus.InvalidHandle, "foreign owner");
        Expect(grid.Remove(old) == WriteStatus.Queued && !grid.TryGet(old,out _), "individual remove");
        Expect(grid.Unload(10) == WriteStatus.Queued && grid.EntityCount == 1 && grid.LargeCount == (limit==0?1:0), "unload only target");
        Expect(grid.Import(new Package(10,Geometry(3,Box,(-2,-2)))) == WriteStatus.Queued &&
            grid.TryResolve(10,3,out var fresh) && old != fresh && !grid.TryGet(old,out _), "no stale key after reload");
        Expect(grid.Unload(10) == WriteStatus.Queued && grid.Unload(20) == WriteStatus.Queued &&
            grid.BucketCount == 0 && grid.BucketReferenceCount == 0 && grid.LargeCount == 0 &&
            grid.BucketAdds == grid.BucketRemoves && grid.LargeAdds == grid.LargeRemoves, "balanced cleanup");
    }

    private static void Invalid()
    {
        var grid = new StaticSpatialIndex(World, 1);
        var good = Geometry(1, Box, (0,0));
        Row[] bad =
        [
            Geometry(2, Box), Geometry(2, Box with {Size = new(-1,1,1)}, (0,1)),
            Geometry(2, Sphere with {Radius=double.NaN}, (0,1)),
            good with {Id=2,Vertices = [new(0,0,0),new(1,0,0),new(2,0,2)],Triangles=[0,1,3]},
            good with {Id=2,Triangles=[0,1,2]}, good with {Id=2,Vertices=[new(0,0,0)]}, good
        ];
        foreach (Row r in bad)
        {
            Expect(grid.Import(new Package(7,good,r)) == WriteStatus.InvalidInput &&
                grid.SceneCount == 0 && grid.Version == 0 && grid.BucketAdds == 0, "invalid entire package");
        }
        var p = new Package(8,good);
        p.ReadHook = () => Expect(grid.Import(new Package(11)) == WriteStatus.Conflict &&
            grid.Unload(8) == WriteStatus.Conflict && grid.EntityCount == 0, "reentrant host");
        Expect(grid.Import(p)==WriteStatus.Queued && grid.Import(p)==WriteStatus.Conflict, "repeat load");
        var broken = new Package(9,good);
        broken.ReadHook = () => throw new FormatException("invalid package reader");
        try
        {
            grid.Import(broken);
            throw new Exception("exception swallowed");
        }
        catch (FormatException)
        {
            Expect(grid.SceneCount == 1 && grid.BucketAdds==1 && grid.Version==1, "throw does not partially write");
        }
        Expect(grid.Import(new Package(9)) == WriteStatus.Queued && grid.Unload(9) == WriteStatus.Queued, "empty scene");
    }

    private static void InteriorVoid()
    {
        // 烘焙输入是一圈窄带，方环中心完全未占。原始三角网格的八个点、八个面保留内洞。
        var ring = Geometry(0, Box, (-1,-1),(0,-1),(1,-1),(-1,0),(1,0),(-1,1),(0,1),(1,1)) with
        {
            Vertices = [new(-5,0,-5),new(13,0,-5),new(13,0,13),new(-5,0,13),
                new(-1,0,-1),new(9,0,-1),new(9,0,9),new(-1,0,9)],
            Triangles = [0,1,5,0,5,4,1,2,6,1,6,5,2,3,7,2,7,6,3,0,4,3,4,7]
        };
        var result = new HashSet<StaticKey>();
        foreach (int t in new[] {0,8})
        {
            var grid = new StaticSpatialIndex(World, t);
            Expect(grid.Import(new Package(-3,ring)) == WriteStatus.Queued, "closed ring");
            grid.Query([new(0,0)], result);
            Expect(result.Count == 0, "enclosed hole must stay empty");
            grid.Query([new(-1,0),new(1,1),new(0,-1)], result);
            Expect(result.Count == 1 && result.Single().SceneId == -3, "ring corners and edges");
            Expect(grid.TryResolve(-3,0,out var key) && grid.TryGet(key,out var item) &&
                item.CellCount == 8 && item.OriginalTriangles.Length == 24 && item.IsLarge == (t == 0), "ring record");
        }
    }

    private static void Main()
    {
        Route(0);
        Route(5);
        Route(9);
        Invalid();
        InteriorVoid();
        Console.WriteLine($"A04 author self-test PASS ({checks} assertions): all-Large/mixed/all-bucket, source isolation, stale handles, invalid input, lifecycle.");
    }
}
