using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using WorldSpatial.V1.Contracts;
using WorldSpatial.V1.Deadline;
using WorldSpatial.V1.Integration.Deadline;
using WorldSpatial.V1.Integration.PublicFacade;
using WorldSpatial.V1.Precision;
using WorldSpatial.V1.StaticIndex;

namespace WorldSpatial.FinalStaticPublic;

/// <summary>普通外部消费者的最终Z01/静态复用定向验收：不等长净差、多观察者隔离与新代复用。</summary>
internal static class Program
{
    private static readonly ShapeConfig Box = new(ShapeKind.Box, default, new Position(1,1,1), 0, 0);
    private static readonly Zone H = Zone.Hidden, V = Zone.Visible, P = Zone.Preload;
    private static readonly HashSet<string> Labels = new();
    private const BindingFlags Instance = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
    private sealed class Scene : IStaticSceneData
    {
        private readonly Position center;
        private readonly BakedCell[] occupied;
        public Scene(int id, int x, double offset = 4)
        {
            SceneId = id;
            center = new Position(x * 8 + offset, 0, 4);
            occupied = new[] { new BakedCell(x, 0) };
        }
        public long SceneId { get; }
        public int Count => 1;
        public StaticEntity At(int index) => new(9, center, Box);
        public ReadOnlySpan<BakedCell> OccupiedCells(int index) => occupied;
        public ReadOnlySpan<Position> OriginalVertices(int index) => default;
        public ReadOnlySpan<int> OriginalTriangles(int index) => default;
    }
    private static ViewSpec View(int v, int low, int high) =>
        new(new ViewRect(v*8,0,v*8+7.9,7.9), new ViewRect(low*8,0,high*8+7.9,7.9));
    private static object Value(object o, string n) =>
        o.GetType().GetField(n, Instance)?.GetValue(o) ?? o.GetType().GetProperty(n, Instance)?.GetValue(o)
        ?? throw new MissingMemberException(o.GetType().FullName, n);
    private static void Need(string label, bool pass)
    {
        if (!Labels.Add(label) || !pass) { Console.WriteLine("FAIL "+label); throw new InvalidOperationException(label); }
        Console.WriteLine("PASS "+label);
    }
    private static PublicAoiWorld World(long id) => new(new WorldSession(id, 17),
        DeadlineProviderKind.FishMMO, new DeadlineHostOptions { Capacity = 8, CellWidth = 8 });
    private static void State(IAoiWorld w, IAoiStaticQueries s, ObserverHandle o, StaticKey[] keys,
        Zone[] expected, string label)
    {
        Need(label+".states", keys.Select(k => s.GetStaticState(o,k)).SequenceEqual(expected));
        foreach(Zone band in new[] {V,P})
        {
            StaticKey[] want = keys.Where((_,i) => expected[i] == band).ToArray();
            var buffer = new StaticKey[keys.Length+1];
            // All valid results must refer to this exact committed version, with no extra items.
            ReadCount count = band == V ? s.GetStaticVisible(o,buffer) : s.GetStaticPreload(o,buffer);
            Need(label+"."+band+".buffer", count == new ReadCount(ReadStatus.Complete,want.Length,want.Length,w.PublishedVersion)
                && buffer.Take(want.Length).ToHashSet().SetEquals(want) && buffer.Skip(want.Length).All(k => k == default));
        }
    }
    private static bool Exact(PublicAoiWorld w, ObserverHandle o, StaticKey k, IPrecisionView view, out PrecisionResult r)
    {
        MethodInfo method = w.GetType().GetMethod("TryEvaluateStaticPrecision",Instance)
            ?? throw new MissingMemberException("Actual typed precision method");
        object?[] args = {o,k,view,null};
        bool result = (bool)(method.Invoke(w,args) ?? false);
        r = (PrecisionResult)(args[3] ?? default(PrecisionResult));
        return result;
    }
    private static void Run()
    {
        using PublicAoiWorld actual = World(718991);
        IAoiWorld w=actual;
        IAoiStaticQueries s=actual;
        var a=w.RegisterObserver(View(0,0,1));
        var b=w.RegisterObserver(View(1,1,2));
        var c=w.RegisterObserver(View(3,3,3));
        var e=w.Create(9001,new Position(4,0,4),Box);
        Need("setup.real-identities", a!=default && b!=default && c!=default && e!=default);
        // Five separate exact baked memberships; cell0 has two keys, forcing unequal lengths.
        Need("setup.queued", w.ImportStatic(new Scene(1,0))==WriteStatus.Queued
            && w.ImportStatic(new Scene(2,0,5))==WriteStatus.Queued
            && w.ImportStatic(new Scene(3,1))==WriteStatus.Queued
            && w.ImportStatic(new Scene(4,2))==WriteStatus.Queued
            && w.ImportStatic(new Scene(5,3))==WriteStatus.Queued);
        Need("setup.read-before-tick", !s.TryFindStatic(1,9,out _) && !w.TryFindById(9001,out _));
        var batches = new Dictionary<ObserverHandle,(long Version,StaticZoneChange[] Items)>();
        var dynamic = new List<(ObserverHandle Observer,long Version,ZoneChange Change)>();
        int firstCalls=0; bool throwOnce=false, leaseOK=true, duplicate=false, committedRead=true;
        StaticZoneBatch first=(o,v,changes)=>{
            firstCalls++;
            leaseOK &= actual.Diagnostics.ActiveCallbackLeaseCount>0;
            if(throwOnce) { throwOnce=false; throw new InvalidOperationException("final-static-consumer-fault"); }
        };
        StaticZoneBatch second=(o,v,changes)=>{
            leaseOK &= actual.Diagnostics.ActiveCallbackLeaseCount>0;
            committedRead &= v==w.PublishedVersion;
            foreach(StaticZoneChange entry in changes) committedRead &= s.GetStaticState(o,entry.Key)==entry.New;
            duplicate |= batches.ContainsKey(o);
            batches[o]=(v,changes.ToArray());
        };
        s.StaticChanged+=first;
        s.StaticChanged+=second;
        w.Changed+=(o,v,changes)=>{foreach(ZoneChange entry in changes) dynamic.Add((o,v,entry));};
        Need("setup.initial-publish-silent",w.Tick(0)==TickStatus.Published && w.PublishedVersion==1 && batches.Count==0 && dynamic.Count==0);
        var keys=new StaticKey[5];
        for(int i=0;i<keys.Length;i++) Need("setup.key"+i,s.TryFindStatic(i+1,9,out keys[i]));
        Zone[][] old = {new[]{V,V,P,H,H},new[]{H,H,V,P,H},new[]{H,H,H,H,V}};
        Zone[][] next={new[]{H,H,H,V,P},new[]{H,H,P,V,H},new[]{H,H,H,P,V}};
        State(w,s,a,keys,old[0],"before.A");
        State(w,s,b,keys,old[1],"before.B");
        State(w,s,c,keys,old[2],"before.C");
        var tx=Value(actual,"staticObservers");
        var rows=(IDictionary)Value(Value(tx,"ReadStore"),"rows");
        var directory=Value(tx,"Directory");
        var reverse=(IDictionary)Value(directory,"cellObservers");
        var savedA=rows[a];
        var savedB=rows[b]; var savedC=rows[c];
        Need("pool.real-distinct-old-rows", savedA!=null && savedB!=null && savedC!=null
             && !ReferenceEquals(savedA,savedB) && !ReferenceEquals(savedA,savedC));
        // Seed a genuine typed exact cache for A, so a fresh observer generation cannot inherit it.
        var exactView=new BoxPrecisionView(61,new(3.5,0,3.5,4.5,0.4,4.5));
        Need("typed.warm-old",Exact(actual,a,keys[0],exactView,out PrecisionResult warm) && !warm.FromCache);
        Need("typed.rehit-old",Exact(actual,a,keys[0],exactView,out PrecisionResult hit) && hit.FromCache);
        Need("mixed.stage",w.UpdateObserver(a,View(2,2,3))==WriteStatus.Queued
            && w.UpdateObserver(b,View(2,1,2))==WriteStatus.Queued
            && w.UpdateObserver(c,View(3,2,3))==WriteStatus.Queued
            && w.SetPosition(e,new Position(20,0,4))==WriteStatus.Queued);
        State(w,s,a,keys,old[0],"pending.A-unchanged");
        throwOnce=true;
        Need("mixed.commit",w.Tick(1)==TickStatus.Published && w.PublishedVersion==2);
        Need("mixed.three-exact-batches",!duplicate && batches.Count==3 && firstCalls==3 && batches[a].Items.Length==5
            && batches[b].Items.Length==2 && batches[c].Items.Length==1);
        var obs=new[]{a,b,c};
        for (int i=0;i<obs.Length;i++)
        {
            var want=keys.Select((k,j)=>(k,j)).Where(x=>old[i][x.j]!=next[i][x.j])
                .Select(x=>new StaticZoneChange(x.k,old[i][x.j],next[i][x.j])).ToHashSet();
            Need("mixed.slice."+i,batches[obs[i]].Version==2 && batches[obs[i]].Items.ToHashSet().SetEquals(want)
                && batches[obs[i]].Items.Length==want.Count);
            State(w,s,obs[i],keys,next[i],"after."+i);
        }
        Need("mixed.dynamic-stream-same-version",dynamic.Count==2 && dynamic.All(x=>x.Version==2 && x.Change.Entity==e)
            && dynamic.Any(x=>x.Observer==b && x.Change.Old==H && x.Change.New==V)
            && dynamic.Any(x=>x.Observer==c && x.Change.Old==H && x.Change.New==P));
        Need("mixed.callback-error-isolated",actual.CallbackFailures.Count==1
            && actual.CallbackFailures[0].Version==2 && actual.CallbackFailures[0].Message.Contains("final-static-consumer-fault")
            && leaseOK && committedRead && actual.Diagnostics.ActiveCallbackLeaseCount==0);
        batches.Clear(); dynamic.Clear(); duplicate=false;
        // A vacates every positive contribution, creating a unique reverse bucket with no entity.
        Need("pool.vacate-A",w.UpdateObserver(a,View(4,4,4))==WriteStatus.Queued && w.Tick(2)==TickStatus.Published);
        State(w,s,a,keys,new[]{H,H,H,H,H},"pool.A-empty");
        Need("pool.real-row-detached",!rows.Contains(a) && ReferenceEquals(rows[b],savedB) && ReferenceEquals(rows[c],savedC));
        object? uniqueBucket=reverse.Values.Cast<object>().SingleOrDefault(x=>(x as IEnumerable)?.Cast<object>().SequenceEqual(new object[]{a})==true);
        Need("pool.actual-unique-bucket",uniqueBucket!=null);
        Need("pool.remove-old",w.RemoveObserver(a)==WriteStatus.Queued && w.Tick(3)==TickStatus.Published);
        Need("pool.old-invalid",s.GetStaticState(a,keys[0])==Zone.NotFound
            && s.GetStaticVisible(a,new StaticKey[6]).Status==ReadStatus.InvalidObserver
            && !Exact(actual,a,keys[0],exactView,out _));
        batches.Clear(); dynamic.Clear(); duplicate=false;
        var fresh=w.RegisterObserver(View(0,0,1));
        Need("pool.same-slot-new-generation",fresh.Slot==a.Slot && fresh.Generation!=a.Generation);
        Need("pool.re-register-silent",w.Tick(4)==TickStatus.Published && batches.Count==0 && dynamic.Count==0);
        State(w,s,fresh,keys,old[0],"pool.fresh-only");
        State(w,s,b,keys,next[1],"pool.other-B");
        State(w,s,c,keys,next[2],"pool.other-C");
        Need("pool.actual-reused-sparse-row",ReferenceEquals(rows[fresh],savedA) && !rows.Contains(a));
        Need("pool.actual-reused-reverse-bucket",reverse.Values.Cast<object>().Any(x=>ReferenceEquals(x,uniqueBucket)));
        Need("typed.fresh-generation-not-old-hit",Exact(actual,fresh,keys[0],exactView,out PrecisionResult freshResult)
            && !freshResult.FromCache && freshResult.IsVisible==warm.IsVisible);
        Need("typed.fresh-generation-rehit",Exact(actual,fresh,keys[0],exactView,out PrecisionResult freshHit) && freshHit.FromCache);
        using PublicAoiWorld other=World(718992);
        IAoiStaticQueries otherS=other;
        var foreign=other.RegisterObserver(View(0,0,0));
        Need("isolation.other-real-world",other.ImportStatic(new Scene(1,0))==WriteStatus.Queued && other.Tick(0)==TickStatus.Published
            && otherS.TryFindStatic(1,9,out StaticKey fk) && s.GetStaticState(fresh,fk)==Zone.NotFound
            && otherS.GetStaticState(foreign,keys[0])==Zone.NotFound && s.GetStaticState(foreign,keys[0])==Zone.NotFound);
        Need("isolation.final-after-reuse",w.Tick(5)==TickStatus.Unchanged && actual.Diagnostics.ActiveCallbackLeaseCount==0
            && actual.CallbackFailures.Count==1 && !duplicate && batches.Count==0);
    }
    public static int Main()
    {
        try { Run(); Console.WriteLine("FINAL_STATIC_PUBLIC checks="+Labels.Count+" failures=0"); return 0; }
        catch(Exception ex) { Console.Error.WriteLine(ex); return 1; }
    }
}
