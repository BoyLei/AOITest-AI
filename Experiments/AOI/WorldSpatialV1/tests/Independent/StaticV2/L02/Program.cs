using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using WorldSpatial.V1.Contracts;
using WorldSpatial.V1.Deadline;
using WorldSpatial.V1.Integration.Deadline;
using WorldSpatial.V1.Integration.PublicFacade;
using WorldSpatial.V1.MovementInput;
using WorldSpatial.V1.Ports;

internal static class Program
{
    private static int worldId = 19000, checks, failures;
    private static readonly ShapeConfig Unit = new(ShapeKind.Box, default, new Position(1, 1, 1), 0, 0);
    private static readonly ShapeConfig LargeBox = new(ShapeKind.Box, default, new Position(23.8, 1, 1), 0, 0);
    private static readonly MotionPlan Plan = new(new Position(1, 0, 0), 10000, 1, MotionTrust.GuaranteedLinear);
    private static readonly string Bucket = "New.Visit.Cell.StaticSpatialIndex.607";
    private static readonly string Member = "New.Visit.Local.StaticSpatialIndex.611";
    private static readonly string Large = "New.Visit.Local.StaticSpatialIndex.629";
    private static readonly string Probe = "New.Visit.Cell.StaticSpatialIndex.633";
    private static readonly string RealS = "New.Visit.Cell.StaticContributionReducer.55";
    private static readonly string Tuples = "New.Visit.Local.StaticContributionReducer.100";
    private static readonly string Journal = "New.Journal.StaticContribution";
    private static readonly string NoticeCopy = "L02.Copy.StaticNotificationElements";
    private static readonly string KeyCopy = "L02.Copy.StaticReadKeys";
    private static readonly string ReverseVisit = "New.Visit.Observer.StaticObserverTransaction.164";
    private static readonly string DispatchVisit = "New.Visit.Observer.PublicFacadeStatic.186";
    private static void Check(string label, bool value) { checks++; if (!value) failures++; Console.WriteLine($"{(value ? "PASS" : "FAIL")} {label}"); }
    private static void Need(string label, bool value) { Check(label, value); if (!value) throw new InvalidOperationException(label); }
    private static ViewSpec View(int x, int z = 0) { var rect = new ViewRect(x * 8, z * 8, x * 8 + 7.99, z * 8 + 7.99); return new(rect, rect); }
    private sealed record Item(long Id, Position Position, ShapeConfig Shape, BakedCell[] Cells);
    private static Item Small(long id, int cell) => new(id, new(cell * 8 + 4, 0, 4), Unit, [new(cell, 0)]);
    private static Item Big(long id, int a) => new(id, new(a * 8 + 12, 0, 4), LargeBox, [new(a, 0), new(a + 1, 0), new(a + 2, 0)]);
    private sealed class Package(long id, Item[] items) : IStaticSceneData
    {
        public long SceneId => id;
        public int Count => items.Length;
        public StaticEntity At(int index) => new(items[index].Id, items[index].Position, items[index].Shape);
        public ReadOnlySpan<BakedCell> OccupiedCells(int index) => items[index].Cells;
        public ReadOnlySpan<Position> OriginalVertices(int index) => default;
        public ReadOnlySpan<int> OriginalTriangles(int index) => default;
    }
    private sealed record Row(int N,int O,string Kind,long VersionBefore,long Version,long Tick,string Status,long Poses,int Notices,Dictionary<string,long> ActualCounts)
    { public long Get(string key) => ActualCounts.GetValueOrDefault(key); }
    private static bool IsStatic(string k) => k.Contains("StaticSpatialIndex",StringComparison.Ordinal) || k.Contains("StaticObserver",StringComparison.Ordinal) || k.Contains("StaticCellResolver",StringComparison.Ordinal) || k.Contains("StaticContribution",StringComparison.Ordinal) || k.Contains("StaticSubscriptionBook",StringComparison.Ordinal) || k.Contains("PublicFacadeStatic",StringComparison.Ordinal) || k.Contains("StaticReadStore",StringComparison.Ordinal) || k.Contains("StaticMembership",StringComparison.Ordinal) || k.Contains("StaticScene",StringComparison.Ordinal) || k.Contains("Bucket.Write.Static",StringComparison.Ordinal) || k.StartsWith("L02.",StringComparison.Ordinal);
    private static Dictionary<string,long> StaticCounts(Row row) => row.ActualCounts.Where(x=>IsStatic(x.Key)).ToDictionary(x=>x.Key,x=>x.Value);
    private static bool EqualStatic(Row a,Row b) => StaticCounts(a).OrderBy(x=>x.Key).SequenceEqual(StaticCounts(b).OrderBy(x=>x.Key));
    private static Row Measure(PublicAoiWorld world,int n,int o,string kind,long tick,Func<int> count)
    {
        long version=world.PublishedVersion, pose=world.PoseOnlySampleCount; int notice=count();
        X07StructureDiagnostics.Begin(); TickStatus state=world.Tick(tick); Dictionary<string,long> counts=X07StructureDiagnostics.End();
        var row=new Row(n,o,kind,version,world.PublishedVersion,world.NowTick,state.ToString(),world.PoseOnlySampleCount-pose,count()-notice,counts);
        Console.WriteLine(JsonSerializer.Serialize(row));return row;
    }
    private static List<Row> Fixture(int n,int o,bool negatives)
    {
        using var world=new PublicAoiWorld(new WorldSession(++worldId,1),DeadlineProviderKind.FishMMO,new DeadlineHostOptions { Capacity=32,CellWidth=8,CoarseRatio=2,SafetyMargin=.25,Layer=IndexLayer.Coarse,TicksPerSecond=1000,PredictionLimitTicks=200,FishSpokes=256 },staticMaxBucketCells:2);
        string k=$"L02.{n}.{o}";
        var remote=Enumerable.Range(0,n).Select(i=>Small(i+1,1000+i)).ToArray();
        var local=new[]{Small(1,0),Small(2,1),Big(3,0),Big(4,500)};
        Need(k+".import",world.ImportStatic(new Package(11,remote))==WriteStatus.Queued && world.ImportStatic(new Package(12,local))==WriteStatus.Queued);
        EntityHandle entity=world.Create(7001,new Position(4,0,4),Unit); Need(k+".move-seed", entity!=default && world.SetMotion(entity,Plan)==WriteStatus.Queued);
        ObserverHandle observer=world.RegisterObserver(View(0)); var far=new ObserverHandle[o-1];
        for(int i=0;i<far.Length;i++)far[i]=world.RegisterObserver(View(2500+i*2));
        Need(k+".seed",observer!=default && far.All(x=>x!=default) && world.Tick(0)==TickStatus.Published && world.StaticEntityCount==n+4 && world.ObserverCount==o && world.ProviderId==DeadlineProviders.FishMMOProviderId);
        Need(k+".knownKeys",world.TryFindStatic(12,1,out var a) && world.TryFindStatic(12,2,out var b) && world.TryFindStatic(12,3,out var l) && world.TryFindStatic(12,4,out var distant));
        world.TryFindStatic(12,1,out var keyA);world.TryFindStatic(12,2,out var keyB);world.TryFindStatic(12,3,out var keyL);world.TryFindStatic(12,4,out var farLarge);
        Need(k+".real-index",world.TryGetStatic(keyL,out var obj) && obj.Cells.Length==3 && obj.IsLarge && world.TryGetStatic(farLarge,out var fobj) && fobj.IsLarge && fobj.Cells.Length==3 && world.TryGetStatic(keyA,out var ao) && !ao.IsLarge);
        Need(k+".seed-truth",world.GetStaticState(observer,keyA)==Zone.Visible && world.GetStaticState(observer,keyB)==Zone.Hidden && world.GetStaticState(observer,keyL)==Zone.Visible && world.GetStaticState(observer,farLarge)==Zone.Hidden);
        var changes=new List<StaticZoneChange>(); bool observerOnly=true; world.StaticChanged+=(ob,v,span)=>{observerOnly&=ob==observer;foreach(var c in span)changes.Add(c);};
        var ret=new List<Row>();
        if(!negatives)
        {
            var empty=Measure(world,n,o,"empty",1,()=>changes.Count);ret.Add(empty);Check(k+".empty-static-zero",empty.Status=="Unchanged" && empty.Notices==0 && StaticCounts(empty).Values.Sum()==0);
            Need(k+".pose-accepted",world.SetPosition(entity,new Position(4.002,0,4))==WriteStatus.Queued);
            var pose=Measure(world,n,o,"pose",2,()=>changes.Count);ret.Add(pose);Check(k+".pose-static-zero",pose.Status=="Published" && pose.Poses==1 && pose.Notices==0 && StaticCounts(pose).Values.Sum()==0);
        }
        Need(k+".focus-accepted",world.UpdateObserver(observer,View(1))==WriteStatus.Queued);
        var focus=Measure(world,n,o,"focus",3,()=>changes.Count);ret.Add(focus);
        Check(k+".focus-truth",focus.Status=="Published"&&focus.Version==focus.VersionBefore+1&&focus.Notices==2&&observerOnly&&changes.Contains(new StaticZoneChange(keyA,Zone.Visible,Zone.Hidden))&&changes.Contains(new StaticZoneChange(keyB,Zone.Hidden,Zone.Visible))&&world.GetStaticState(observer,keyL)==Zone.Visible&&world.GetStaticState(observer,farLarge)==Zone.Hidden&&far.All(x=>world.GetStaticState(x,keyL)==Zone.Hidden));
        Check(k+".ordinary-real",focus.Get(Bucket)==2&&focus.Get(Member)==2);
        Check(k+".large-real-candidate",focus.Get(Large)==2&&focus.Get(Probe)>focus.Get(Large));
        Check(negatives ? $"N-L02-realS-not-candidate {n}" : k+".realS-not-candidate",focus.Get(RealS)==5&&focus.Get(Tuples)==3&&focus.Get(Journal)==3);
        Check(negatives ? $"N-L02-full-static-scan {n}" : k+".no-full-static-scan",focus.Get("L02.Forbidden.WorldStaticScan")==0);
        Check(k+".actual-copy-and-observer",focus.Get(NoticeCopy)==2&&focus.Get(KeyCopy)==0&&focus.Get(DispatchVisit)==1&&focus.Get(ReverseVisit)==0);
        if(!negatives)
        {
            Need(k+".remote-write",world.ImportStatic(new Package(13,[Small(1,2000)]))==WriteStatus.Queued);
            var distance=Measure(world,n,o,"remote",4,()=>changes.Count);ret.Add(distance);
            Check(k+".remote-no-observer-scan",distance.Status=="Published"&&distance.Notices==0&&distance.Get(Bucket)==0&&distance.Get(Large)==0&&distance.Get(RealS)==0&&distance.Get(ReverseVisit)==0&&distance.Get(Tuples)==0&&distance.Get(NoticeCopy)==0);
            Need(k+".local-write",world.ImportStatic(new Package(14,[Small(1,1)]))==WriteStatus.Queued);
            var member=Measure(world,n,o,"member",5,()=>changes.Count);ret.Add(member);
            Check(k+".member-direct-only",member.Status=="Published"&&member.Notices==1&&member.Get(Bucket)==0&&member.Get(Large)==0&&member.Get(RealS)==1&&member.Get(ReverseVisit)==2&&member.Get("New.Visit.Observer.StaticSubscriptionBook.405")==2&&member.Get("New.Visit.Cell.StaticObserverTransaction.160")==2&&member.Get(Tuples)==1&&member.Get(Journal)==1&&member.Get(NoticeCopy)==1);
        }
        return ret;
    }
    private static int Main(string[] args)
    {
        try
        {
            bool negative=args.Length==1;
            if(negative) Fixture(320,20,true);
            else
            {
                var a=Fixture(32,2,false);var b=Fixture(320,2,false);var c=Fixture(32,20,false);var d=Fixture(320,20,false);
                foreach(string kind in a.Select(x=>x.Kind))
                {
                    var expected=a.Single(x=>x.Kind==kind);Check("L02.fixed-attention-invariance."+kind,EqualStatic(expected,b.Single(x=>x.Kind==kind))&&EqualStatic(expected,c.Single(x=>x.Kind==kind))&&EqualStatic(expected,d.Single(x=>x.Kind==kind)));
                }
            }
        }
        catch(Exception ex){Console.Error.WriteLine(ex);failures++;}
        Console.WriteLine($"L02_STRUCTURE count={checks} failures={failures}"); return failures==0?0:1;
    }
}
