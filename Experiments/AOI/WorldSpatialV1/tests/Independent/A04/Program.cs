using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using WorldSpatial.V1.Contracts;
using WorldSpatial.V1.StaticIndex;

namespace Independent.A04;

/// <summary>独立烘焙夹具，不使用待测库的网格/几何函数。IStaticSceneData 的烘焙格输入不是声称产品会烘焙。</summary>
internal sealed class Pack : IStaticSceneData
{
    internal sealed record Row(StaticEntity Item,BakedCell[] Cells,Position[] Mesh,int[] Triangles);
    private readonly Row[] rows;
    public Pack(long id, params Row[] rows) { SceneId=id; this.rows=rows; }
    public long SceneId { get; }
    public int Count => rows.Length;
    public StaticEntity At(int i)=>rows[i].Item;
    public ReadOnlySpan<BakedCell> OccupiedCells(int i)=>rows[i].Cells;
    public ReadOnlySpan<Position> OriginalVertices(int i)=>rows[i].Mesh;
    public ReadOnlySpan<int> OriginalTriangles(int i)=>rows[i].Triangles;
}

internal static class Program
{
    private static int checks,errors;
    private static string fault="";
    private static void Eq<T>(string label,T want,T actual)
    {
        bool ok=EqualityComparer<T>.Default.Equals(want,actual); checks++;
        if(!ok){errors++;}
        Console.WriteLine(JsonSerializer.Serialize(new {kind="assert",id=label,expected=want,actual,ok}));
    }
    private static string Keys(IEnumerable<StaticKey> keys) => string.Join(";", keys.Select(k=>$"{k.Owner.WorldId}:{k.Owner.SessionId}/{k.SceneId}:{k.LocalId}@{k.SceneEpoch}").OrderBy(t=>t,StringComparer.Ordinal));
    // Known cube covers [4,20]^2; original world mesh supplied. Analytic sphere is not converted to its AABB.
    private static readonly BakedCell[] Nine = { new(0,0),new(0,1),new(0,2),new(1,0),new(1,1),new(1,2),new(2,0),new(2,1),new(2,2) };
    private static readonly BakedCell[] Five = { new(0,1),new(1,0),new(1,1),new(1,2),new(2,1) };
    private static readonly BakedCell[] Ell = { new(0,0),new(0,1),new(0,2),new(1,0),new(2,0) };
    private static readonly BakedCell[] Neg = {new(-2,-1),new(-1,-1),new(-1,0)};
    private static Pack.Row Cube(long id)
    {
        Position[] verts={new(4,-1,4),new(20,-1,4),new(20,-1,20),new(4,-1,20),new(4,1,4),new(20,1,4),new(20,1,20),new(4,1,20)};
        int[] tri={0,2,1,0,3,2,4,5,6,4,6,7,0,1,5,0,5,4,1,2,6,1,6,5,2,3,7,2,7,6,3,0,4,3,4,7};
        return new(new(id,new Position(12,0,12),new ShapeConfig(ShapeKind.Box,default,new(16,2,16),0,0)),Nine,verts,tri);
    }
    private static Pack.Row Ball(long id)
    {
        // Generate baked input via circle-to-cell nearest distance. Gold expected list Five is hand-written separately.
        List<BakedCell> cells=new();
        for(int x=-2;x<=4;x++){for(int z=-2;z<=4;z++){
            double dx=12-Math.Clamp(12,8*x,8*(x+1)), dz=12-Math.Clamp(12,8*z,8*(z+1));
            if(dx*dx+dz*dz<=25){cells.Add(new(x,z));}
        }}
        return new(new(id,new(12,0,12),new(ShapeKind.Sphere,default,new(10,10,10),5,10)),cells.ToArray(),Array.Empty<Position>(),Array.Empty<int>());
    }
    private static Pack.Row L(long id)
    {
        Position[] verts={new(1,0,1),new(23,0,1),new(23,0,7),new(7,0,7),new(7,0,23),new(1,0,23)};
        return new(new(id,new(12,0,12),new(ShapeKind.Box,default,new(22,0.1,22),0,0)),Ell.Concat(new[]{Ell[0]}).Reverse().ToArray(),verts,new[]{0,1,3,1,2,3,0,3,5,3,4,5});
    }
    private static Pack.Row Negative(long id)
    {
        Position[] v={new(-15,0,-7),new(-1,0,-7),new(-1,0,1),new(-7,0,1),new(-7,0,-1),new(-15,0,-1)};
        return new(new(id,new(-8,0,-3),new(ShapeKind.Box,default,new(14,0.1,8),0,0)),Neg,v,new[]{0,1,4,0,4,5,1,2,4,2,3,4});
    }
    private static void Arm(int threshold,string tag)
    {
        WorldSession owner=new(7,1);
        StaticSpatialIndex s=new(owner,threshold);
        Pack.Row box=Cube(7),sphere=Ball(8),ell=L(9),neg=Negative(7);
        Eq(tag+".authorSphere",true,Five.ToHashSet().SetEquals(sphere.Cells));
        s.Import(new Pack(100,box,sphere,ell));s.Import(new Pack(200,neg));
        bool rb=s.TryResolve(100,7,out var kb),rs=s.TryResolve(100,8,out var ks),rl=s.TryResolve(100,9,out var kl),rn=s.TryResolve(200,7,out var kn);
        Eq(tag+".resolve",true,rb&&rs&&rl&&rn);
        Eq(tag+".sameLocalAcrossScenes",true,kb!=kn);
        Eq(tag+".readable",true,s.TryGet(kb,out _)&&s.TryGet(ks,out _)&&s.TryGet(kl,out _)&&s.TryGet(kn,out _));
        Eq(tag+".entityCount",4,s.EntityCount); Eq(tag+".sceneCount",2,s.SceneCount);
        Eq(tag+".singleLargeRoute",threshold==0?4:threshold==5?1:0,s.LargeCount+(fault=="double-route"?1:0));
        Eq(tag+".bucketReferences",threshold==0?0:threshold==5?13:22,s.BucketReferenceCount);
        Eq(tag+".bucketCount",threshold==0?0:threshold==5?11:12,s.BucketCount);
        if (!s.TryGet(kl,out var lview)||!s.TryGet(kb,out var bview)||!s.TryGet(ks,out var sview)) { Eq(tag+".missingView",true,false); return; }
        Eq(tag+".L.genuineCells",true,lview.CellCount==5 && lview.Cells.ToArray().ToHashSet().SetEquals(Ell));
        Eq(tag+".L.originalGeometry",true,lview.OriginalVertices.SequenceEqual(ell.Mesh)&&lview.OriginalTriangles.SequenceEqual(ell.Triangles)&&fault!="drop-mesh");
        Eq(tag+".box.originalGeometry",true,bview.Entity.Equals(box.Item)&&bview.OriginalVertices.SequenceEqual(box.Mesh)&&bview.OriginalTriangles.SequenceEqual(box.Triangles));
        Eq(tag+".sphere.analyticGeometry",true,sview.Entity.Equals(sphere.Item)&&sview.Cells.ToArray().ToHashSet().SetEquals(Five));
        Eq(tag+".routeAtThreshold",true,bview.IsLarge==(Nine.Length>threshold) && sview.IsLarge==(Five.Length>threshold)&&lview.IsLarge==(Ell.Length>threshold));
        var counters=(s.BucketAdds,s.BucketRemoves,s.LargeAdds,s.LargeRemoves,s.Version);
        var golden=new Dictionary<StaticKey,BakedCell[]> {[kb]=Nine,[ks]=Five,[kl]=Ell,[kn]=Neg};
        var dst=new HashSet<StaticKey>();
        void Query(BakedCell[] input,string label)
        {
            var prior=dst.ToArray();var inputSet=input.ToHashSet();
            var want=golden.Where(pair=>pair.Value.Any(inputSet.Contains)).Select(pair=>pair.Key).ToArray();
            s.Query(input,dst);
            if(fault=="fill-l-hole"&&inputSet.Contains(new(1,1))&&golden.ContainsKey(kl)){dst.Add(kl);}
            if(fault=="sphere-aabb"&&inputSet.Contains(new(2,2))&&golden.ContainsKey(ks)){dst.Add(ks);}
            if(fault=="ignore-large"&&threshold==0){dst.Clear();}
            if(fault=="leave-stale"){dst.UnionWith(prior);}
            if(fault=="owner-collision"&&dst.Contains(kn)){dst.Remove(kn);dst.Add(kb);}
            Eq(tag+"."+label,Keys(want),Keys(dst));
        }
        for(int x=-3;x<=3;x++){for(int z=-2;z<=3;z++){Query(new[]{new BakedCell(x,z)},$"cell.{x}.{z}");}}
        Query(new[]{new BakedCell(0,1),new(0,1),new(1,0),new(2,2),new(-2,-1)},"multiDedup");
        Query(Array.Empty<BakedCell>(),"emptyClears");
        BakedCell[] left=new[]{new BakedCell(0,1),new(0,2)}, right=new[]{new BakedCell(2,1),new(2,2)};
        for(int i=0;i<4;i++){Query(left,"readerLeft."+i);Query(right,"readerRight."+i);}
        Eq(tag+".reads.noRegistrationWrites",true,counters==(s.BucketAdds,s.BucketRemoves,s.LargeAdds,s.LargeRemoves,s.Version));
        int sc=s.SceneCount;
        s.Import(new Pack(201)); Eq(tag+".emptyScene.import",sc+1,s.SceneCount);
        s.Unload(201); Eq(tag+".emptyScene.unload",sc,s.SceneCount);
        var beforeBad=(s.EntityCount,s.SceneCount,s.BucketReferenceCount,s.LargeCount,s.Version);
        var first=Cube(31);s.Import(new Pack(222,first,first));
        Eq(tag+".dupImportAtomic",false,s.TryResolve(222,31,out _));
        s.Import(new Pack(223,Cube(32), L(33) with {Cells=Array.Empty<BakedCell>()}));
        Eq(tag+".emptyEntityAtomic",false,s.TryResolve(223,32,out _));
        Eq(tag+".failedImport.noWrites",true,beforeBad==(s.EntityCount,s.SceneCount,s.BucketReferenceCount,s.LargeCount,s.Version));
        s.Unload(100);
        golden.Remove(kb);golden.Remove(ks);golden.Remove(kl);
        Eq(tag+".unloadScopes",true,!s.TryGet(kb,out _)&&!s.TryGet(ks,out _)&&!s.TryGet(kl,out _)&&s.TryGet(kn,out _));
        Query(new[]{new BakedCell(1,1),new(-1,0)},"afterUnload");
        s.Import(new Pack(100,Cube(7)));
        bool reload=s.TryResolve(100,7,out var replacement);
        Eq(tag+".reloadNewEpoch",true,reload&&replacement!=kb&&!s.TryGet(kb,out _));
        golden[replacement]=Nine;
        Query(new[]{new BakedCell(1,1)},"newScene");
        s.Remove(replacement);golden.Remove(replacement);
        Eq(tag+".remove",false,s.TryGet(replacement,out _));
        Query(new[]{new BakedCell(0,0),new(-1,0)},"lastStatic");
        var other=new StaticSpatialIndex(new WorldSession(8,1),threshold);
        other.Import(new Pack(200,Negative(7)));other.TryResolve(200,7,out var foreign);
        Eq(tag+".worldIsolation",true,foreign!=kn&&!s.TryGet(foreign,out _)&&!other.TryGet(kn,out _));
    }
    public static int Main(string[] args)
    {
        if(args.Length!=1){return 64;}
        fault=args[0];
        Arm(32,"ordinary");Arm(0,"large");Arm(5,"mixed");
        Console.WriteLine(JsonSerializer.Serialize(new{kind="result",suite="A04",fault,checks,errors}));
        return errors==0?0:3;
    }
}
