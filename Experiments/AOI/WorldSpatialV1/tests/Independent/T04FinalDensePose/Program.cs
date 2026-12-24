using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using AOITest.Research.Deadlines;
using WorldSpatial.V1.Contracts;
using WorldSpatial.V1.Deadline;
using WorldSpatial.V1.Deadline.EntityDue;
using WorldSpatial.V1.DynamicBackend.FatRegion;
using WorldSpatial.V1.Integration.Deadline;
using WorldSpatial.V1.Integration.PublicFacade;
using WorldSpatial.V1.Membership.Delta;
using WorldSpatial.V1.Membership.LayerRouter;
using WorldSpatial.V1.MovementInput;
using WorldSpatial.V1.Ports;
using WorldSpatial.V1.StaticIndex;
using WorldSpatial.V1.Storage.Rows;

namespace WorldSpatial.T04.FinalDensePose;

/// <summary>独立T04-1/2实世界：实际跨格/冷热版本/尾换和身份映射已写才注入异常；旧态完整恢复。</summary>
internal static class Program
{
    private static readonly BindingFlags Instance = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
    private static readonly ShapeConfig Unit = new(ShapeKind.Box, default, new Position(1,1,1), 0, 0);
    private static readonly ShapeConfig LongBox = new(ShapeKind.Box, default, new Position(2,2,10), 0, 0);
    private static readonly Rotation Turn = new(0,Math.Sqrt(0.5),0,Math.Sqrt(0.5));
    private static readonly Position Intermediate = new(20,0,4), Final = new(36,0,4), RebornPosition = new(44,0,4);
    private static readonly HashSet<string> Labels = new();
    private static readonly Exception Fault = new InvalidOperationException("T04-real-density-transform-late-mapping-write");
    private sealed class Scene : IStaticSceneData
    {
        private readonly BakedCell[] cells;
        private readonly Position position;
        public Scene(long id, int cell) { SceneId=id; cells=new[]{new BakedCell(cell,0)}; position=new(cell*8+4,0,4); }
        public long SceneId { get; }
        public int Count => 1;
        public StaticEntity At(int index) => new(9,position,Unit);
        public ReadOnlySpan<BakedCell> OccupiedCells(int index) => cells;
        public ReadOnlySpan<Position> OriginalVertices(int index) => default;
        public ReadOnlySpan<int> OriginalTriangles(int index) => default;
    }
    private static T Field<T>(object o,string n) => (T)(o.GetType().GetField(n,Instance)?.GetValue(o)
        ?? throw new MissingFieldException(o.GetType().FullName,n));
    private static bool Close(double a,double b) => Math.Abs(a-b)<1e-9;
    private static void Need(string id,bool ok)
    {
        if(!Labels.Add(id)||!ok) { Console.WriteLine("FAIL "+id); throw new InvalidOperationException(id); }
        Console.WriteLine("PASS "+id);
    }
    private static bool Same(HostEntitySnapshot a,HostEntitySnapshot b) =>
        a.Entity==b.Entity && a.X==b.X && a.Y==b.Y && a.Z==b.Z && a.Orientation==b.Orientation
        && a.Shape==b.Shape && a.PoseVersion==b.PoseVersion && a.ShapeVersion==b.ShapeVersion
        && a.FatBounds==b.FatBounds && a.TightBounds==b.TightBounds
        && a.RegisteredCells.SequenceEqual(b.RegisteredCells) && a.HasPlan==b.HasPlan && a.Plan==b.Plan
        && a.ReservationRevision==b.ReservationRevision && a.ReservationDueTick==b.ReservationDueTick
        && a.HasCertificate==b.HasCertificate && a.Certificate==b.Certificate;
    private static EntityHandle[] ReadCell(IAoiWorld w, PublicAoiWorld actual, CellKey cell)
    {
        EntityHandle[] buffer = new EntityHandle[16];
        ReadCount count=actual.ReadPublishedCell(cell,buffer);
        if(count.Status!=ReadStatus.Complete || count.Version!=w.PublishedVersion || count.Written!=count.Required)
            throw new InvalidOperationException("bad actual cell read "+cell);
        return buffer.Take(count.Written).ToArray();
    }
    private static HashSet<EntityHandle> RawCell(CellMembershipIndex index,CellKey key)
    {
        EntityHandle[] buffer=new EntityHandle[16];
        CellReadResult r=index.ReadCell(key,buffer);
        if(r.Required!=r.Written || r.Written>buffer.Length) throw new InvalidOperationException("bad raw A06 cell");
        return buffer.Take(r.Written).ToHashSet();
    }
    private static HashSet<EntityHandle> VisibleOrPreload(IAoiWorld w,ObserverHandle observer,bool visible)
    {
        EntityHandle[] buffer=new EntityHandle[16];
        ReadCount r=visible?w.GetVisible(observer,buffer):w.GetPreload(observer,buffer);
        if(r.Status!=ReadStatus.Complete || r.Version!=w.PublishedVersion || r.Written!=r.Required)
            throw new InvalidOperationException("bad committed query");
        return buffer.Take(r.Written).ToHashSet();
    }
    private static bool Native(object fish,EntityAppointment ticket)
    {
        MethodInfo m=fish.GetType().GetMethod("MatchesAppointment",Instance)
            ?? throw new MissingMethodException("real native Fish receipt matcher");
        return ticket.HasProviderTicket && (bool)(m.Invoke(fish,new object[]{ticket.Ticket,new DeadlineOwner(ticket.Entity.Slot,ticket.Entity.Generation),ticket.DueTick})??false);
    }
    private static void Run()
    {
        using PublicAoiWorld actual=new(new WorldSession(955812,13),DeadlineProviderKind.FishMMO,
            new DeadlineHostOptions{Capacity=8,CellWidth=8,SafetyMargin=0.25,TicksPerSecond=1000,PredictionLimitTicks=200,FishSpokes=256});
        IAoiWorld world=actual; IAoiStaticQueries statics=actual;
        var a=world.Create(1,new Position(7.1,0,4),Unit);
        var b=world.Create(2,new Position(4,0,4),Unit);
        var c=world.Create(3,new Position(12,0,4),Unit);
        var d=world.Create(4,new Position(12,0,4),Unit);
        var e=world.Create(5,new Position(4,0,4),Unit);
        var all=new[]{a,b,c,d,e};
        var observer=world.RegisterObserver(new ViewSpec(new ViewRect(0,0,7.9,7.9),new ViewRect(0,0,47.9,7.9)));
        Need("dense.seed.handles",all.All(h=>h!=default)&&all.Distinct().Count()==5&&observer!=default);
        Need("dense.seed.queued",world.SetMotion(a,new MotionPlan(new Position(5,0,0),1000,1,MotionTrust.GuaranteedLinear))==WriteStatus.Queued
            && world.ImportStatic(new Scene(40,0))==WriteStatus.Queued && world.Tick(0)==TickStatus.Published);
        Need("dense.seed.static-key",statics.TryFindStatic(40,9,out StaticKey staticOld)&&statics.GetStaticState(observer,staticOld)==Zone.Visible);
        object host=Field<object>(actual,"host");
        var movement=Field<MovementInputStore>(host,"movement");
        var handles=movement.Handles;
        var rows=Field<DenseHandleRows>(host,"denseRows");
        var rawStates=Field<Dictionary<EntityHandle,EntitySnapshot>>(movement,"publishedStates");
        var mapping=Field<IDictionary>(handles,"committedById");
        var backend=Field<FatRegionBackend>(host,"backend");
        var members=Field<CellMembershipIndex>(backend,"membership");
        var router=Field<DynamicLayerRouter>(host,"layerRouter");
        var due=Field<EntityDueBook>(host,"dueBook");
        var fish=Field<object>(due,"scheduler");
        var nativeWheel=Field<object>(fish,"wheel");
        Need("dense.seed.row-order",rows.Count==5&&Enumerable.Range(0,5).Select(i=>rows[i]).SequenceEqual(all));
        Need("dense.seed.route-mapping",all.All(x=>router.TryGetRoute(x,out _)));
        var oldStates=new Dictionary<EntityHandle,HostEntitySnapshot>();
        var oldRoutes=new Dictionary<EntityHandle,DynamicRoute>();
        var oldRaw=new Dictionary<EntityHandle,EntitySnapshot>();
        foreach(EntityHandle h in all)
        {
            Need("dense.seed.snapshot."+h.Slot,actual.TryGetPublishedEntity(h,out var old));
            oldStates[h]=old; oldRaw[h]=rawStates[h];
            Need("dense.seed.route."+h.Slot,router.TryGetRoute(h,out var route));
            oldRoutes[h]=route;
        }
        Need("dense.seed.real-ticket",actual.TryGetAppointment(a,out EntityAppointment oldTicket)&&oldTicket.DueTick==80&&Native(fish,oldTicket));
        long oldTime=actual.NowTick,oldVersion=world.PublishedVersion,oldStaticVersion=actual.StaticVersion,
             oldTail=rows.TailSwaps,oldRecheck=actual.RecheckCount,oldProcessed=actual.ProcessedDueCount,oldRouteVersion=router.Version,oldMemberVersion=members.Version;
        var oldVisible=VisibleOrPreload(world,observer,true);
        var oldPreload=VisibleOrPreload(world,observer,false);
        Need("dense.seed.independent-zones",oldVisible.SetEquals(new[]{a,b,e})&&oldPreload.SetEquals(new[]{c,d}));
        // B/E and C/D share actual buckets; include all possibly affected old/new physical and route cells.
        var cells=Enumerable.Range(-1,8).SelectMany(x=>Enumerable.Range(-1,3).Select(z=>new CellKey(IndexLayer.Coarse,x,z))).ToArray();
        var oldBuckets=cells.ToDictionary(k=>k,k=>ReadCell(world,actual,k).ToHashSet());
        var oldRawBuckets=cells.ToDictionary(k=>k,k=>RawCell(members,k));
        var routeCells=cells.SelectMany(k=>new[]{k,new CellKey(IndexLayer.Fine,k.X,k.Z)}).Distinct().ToArray();
        HashSet<EntityHandle> RouteCell(CellKey k)
        {
            EntityHandle[] buf=new EntityHandle[16]; var r=router.ReadCell(k,buf);
            if(r.Written!=r.Required) throw new InvalidOperationException("bad route cell");
            return buf.Take(r.Written).ToHashSet();
        }
        var oldRouteBuckets=routeCells.ToDictionary(k=>k,k=>RouteCell(k));
        int dynamicEvents=0,staticEvents=0; bool callbacksFinal=true;
        world.Changed+=(o,v,changes)=>{dynamicEvents++; callbacksFinal &= v==world.PublishedVersion;};
        statics.StaticChanged+=(o,v,changes)=>{staticEvents++; callbacksFinal &= v==world.PublishedVersion;};
        EntityHandle Queue(string prefix)
        {
            Need(prefix+".position1",world.SetPosition(e,Intermediate)==WriteStatus.Queued);
            // Actual preflight invalid geometry rejects only itself, not the preceding legitimate position.
            Need(prefix+".invalid-single",world.SetShape(e,Unit with{Size=new Position(-1,1,1)})==WriteStatus.InvalidInput);
            Need(prefix+".rotation-and-shape",world.SetOrientation(e,Turn)==WriteStatus.Queued&&world.SetShape(e,LongBox)==WriteStatus.Queued);
            Need(prefix+".position2",world.SetPosition(e,Final)==WriteStatus.Queued);
            Need(prefix+".remove-B-D",world.Remove(b)==WriteStatus.Queued&&world.Remove(d)==WriteStatus.Queued);
            EntityHandle candidate=world.Create(2,RebornPosition,Unit);
            Need(prefix+".same-id-reservation",candidate!=default&&candidate!=b);
            Need(prefix+".static-change",world.ImportStatic(new Scene(41,4))==WriteStatus.Queued);
            return candidate;
        }
        EntityHandle reserved=Queue("failed");
        Need("dense.pending-old-lookup",world.TryFindById(2,out var beforeB)&&beforeB==b
            && actual.TryGetPublishedEntity(e,out var beforeE)&&Same(oldStates[e],beforeE)
            && !statics.TryFindStatic(41,9,out _)&&!actual.TryGetPublishedEntity(reserved,out _));
        PropertyInfo hook=handles.GetType().GetProperty("AfterCommitWrite",Instance)??throw new MissingMemberException("test-only real hook missing");
        Need("dense.real-test-hook",hook.PropertyType==typeof(Action<string>)&&hook.SetMethod?.IsAssembly==true);
        int reached=0; bool sawIdentity=false,sawRows=false,sawPose=false,sawSpatial=false,sawTicket=false;
        var newKeys=new[]{new CellKey(IndexLayer.Coarse,3,0),new CellKey(IndexLayer.Coarse,4,0),new CellKey(IndexLayer.Coarse,5,0)};
        hook.SetValue(handles,(Action<string>)(point=>{
            reached++;
            sawIdentity=point=="mapping-remove"&&mapping.Count==4&&(!mapping.Contains(2L)||!mapping.Contains(4L))
                && handles.TryResolveWritable(e,out int erow)&&erow==1&&handles.TryResolveWritable(reserved,out int rrow)&&rrow==3;
            sawRows=rows.Count==4&&Enumerable.Range(0,4).Select(i=>rows[i]).SequenceEqual(new[]{a,e,c,reserved})
                && rows.TailSwaps==oldTail+1&&rows.RemapFailures==0;
            sawPose=rawStates.TryGetValue(e,out var latest)&&latest.Position==Final&&latest.Orientation==Turn&&latest.Shape==LongBox
                && latest.PoseVersion==oldRaw[e].PoseVersion+3&&latest.ShapeVersion==oldRaw[e].ShapeVersion+1
                && !rawStates.ContainsKey(b)&&!rawStates.ContainsKey(d)&&rawStates.ContainsKey(reserved);
            sawSpatial=backend.TryGetSnapshot(e,out var region)&&region.Shape==LongBox&&
                Close(region.TightBounds.MinX,31)&&Close(region.TightBounds.MaxX,41)&&Close(region.TightBounds.MinZ,3)&&Close(region.TightBounds.MaxZ,5)&&
                region.RegisteredCells.ToHashSet().SetEquals(newKeys)&&newKeys.All(k=>RawCell(members,k).Contains(e))
                && !RawCell(members,new CellKey(IndexLayer.Coarse,0,0)).Contains(e)
                && !backend.TryGetSnapshot(b,out _)&&!backend.TryGetSnapshot(d,out _)&&backend.TryGetSnapshot(reserved,out _)
                && router.TryGetRoute(e,out var eRoute)&&eRoute==DynamicRoute.Fine
                && newKeys.All(k=>RouteCell(new CellKey(IndexLayer.Fine,k.X,k.Z)).Contains(e));
            sawTicket=actual.NowTick==80&&!Native(fish,oldTicket)&&actual.ProcessedDueCount==oldProcessed+1
                && dynamicEvents==0&&staticEvents==0;
            throw Fault;
        }));
        bool rejected=false;
        try { world.Tick(80); }
        catch(Exception error) when(ReferenceEquals(error,Fault)) { rejected=true; }
        finally { hook.SetValue(handles,null); }
        Console.WriteLine($"WITNESS reached={reached} identity={sawIdentity} rows={sawRows} installedPose={sawPose} realSpatial={sawSpatial} physicalDue={sawTicket}");
        Need("N-T04-1/2.true-mid-mapping-fault",rejected&&reached==1);
        Need("N-T04-2.actual-mapping-first-removed",sawIdentity);
        Need("N-T04-2.actual-dense-tail-swap",sawRows);
        Need("N-T04-1.actual-installed-pose-cold-versions",sawPose);
        Need("N-T04-1.actual-three-grid-and-router-writes",sawSpatial);
        Need("N-T04-4.actual-physical-due-before-fault",sawTicket);
        Need("rollback.world-version-clock-no-callback",world.PublishedVersion==oldVersion&&actual.NowTick==oldTime
            && actual.StaticVersion==oldStaticVersion&&actual.PendingStagedCount==0&&dynamicEvents==0&&staticEvents==0
            && actual.Diagnostics.ActiveCallbackLeaseCount==0&&actual.RecheckCount==oldRecheck&&actual.ProcessedDueCount==oldProcessed);
        Need("rollback.rows-reverse-count",rows.Count==5&&rows.TailSwaps==oldTail&&actual.Diagnostics.DenseRowCount==5
            && rows.RemapFailures==0&&Enumerable.Range(0,5).Select(i=>rows[i]).SequenceEqual(all));
        for(int i=0;i<5;i++)
        {
            EntityHandle h=all[i];
            Need("rollback.identity-dense."+i,world.TryFindById(i+1,out var found)&&found==h
                && actual.Diagnostics.TryGetDenseRow(h,out var hot)&&hot.DenseIndex==i
                && actual.Diagnostics.TryGetDenseHandle(i,out var reverse)&&reverse==h);
            Need("rollback.complete-hot-cold."+i,actual.TryGetPublishedEntity(h,out var now)&&Same(now,oldStates[h])
                && rawStates.TryGetValue(h,out var raw)&&raw==oldRaw[h]
                && router.TryGetRoute(h,out var route)&&route==oldRoutes[h]);
        }
        Need("rollback.both-grid-sides-all-members",cells.All(k=>oldBuckets[k].SetEquals(ReadCell(world,actual,k))
            && oldRawBuckets[k].SetEquals(RawCell(members,k)))&&routeCells.All(k=>oldRouteBuckets[k].SetEquals(RouteCell(k)))
            && router.Version==oldRouteVersion&&members.Version==oldMemberVersion);
        Need("rollback.observer-reads",oldVisible.SetEquals(VisibleOrPreload(world,observer,true))
            && oldPreload.SetEquals(VisibleOrPreload(world,observer,false)));
        Need("rollback.static-old-and-no-new",statics.TryFindStatic(40,9,out var key)&&key==staticOld
            && statics.GetStaticState(observer,staticOld)==Zone.Visible&&!statics.TryFindStatic(41,9,out _));
        Need("rollback.original-provider-receipt",actual.TryGetAppointment(a,out var restored)&&restored==oldTicket&&Native(fish,restored)
            && ReferenceEquals(fish,Field<object>(due,"scheduler"))&&ReferenceEquals(nativeWheel,Field<object>(fish,"wheel")));
        Need("rollback.reservation-permanently-invalid",world.SetPosition(reserved,Final)==WriteStatus.InvalidHandle
            && !actual.TryGetPublishedEntity(reserved,out _)&&!actual.Diagnostics.TryGetDenseRow(reserved,out _));
        EntityHandle fresh=Queue("retry");
        Need("retry.burned-generation-not-reused",fresh!=reserved&&fresh!=b);
        Need("retry.same-target-single-publication",world.Tick(80)==TickStatus.Published&&world.PublishedVersion==oldVersion+1&&actual.NowTick==80
            && actual.ProcessedDueCount==oldProcessed+1&&actual.StaticVersion==oldStaticVersion+1);
        Need("retry.rows-and-business-key",actual.Diagnostics.DenseRowCount==4&&Enumerable.Range(0,4).Select(i=>rows[i]).SequenceEqual(new[]{a,e,c,fresh})
            &&world.TryFindById(2,out var newB)&&newB==fresh&&!world.TryFindById(4,out _)
            && !actual.TryGetPublishedEntity(b,out _)&&!actual.TryGetPublishedEntity(d,out _));
        Need("retry.current-final-pose-shape-and-exact-g",actual.TryGetPublishedEntity(e,out var finalE)
            && finalE.X==36&&finalE.Orientation==Turn&&finalE.Shape==LongBox
            && finalE.PoseVersion==oldRaw[e].PoseVersion+3&&finalE.ShapeVersion==oldRaw[e].ShapeVersion+1
            && finalE.RegisteredCells.ToHashSet().SetEquals(newKeys)&&newKeys.All(k=>ReadCell(world,actual,k).Contains(e)));
        Need("retry.static-and-dynamic-final-state",statics.TryFindStatic(41,9,out var staticNew)&&statics.GetStaticState(observer,staticNew)==Zone.Preload
            && VisibleOrPreload(world,observer,true).SetEquals(new[]{a})
            && VisibleOrPreload(world,observer,false).SetEquals(new[]{c,e,fresh}));
        Need("retry.notifications-once",dynamicEvents==1&&staticEvents==1&&callbacksFinal&&actual.Diagnostics.ActiveCallbackLeaseCount==0);
        Need("retry.no-repeat",world.Tick(80)==TickStatus.Unchanged&&dynamicEvents==1&&staticEvents==1&&actual.ProcessedDueCount==oldProcessed+1);
    }
    public static int Main()
    {
        try {Run();Console.WriteLine("FINAL_DENSE_POSE checks="+Labels.Count+" failures=0");return 0;}
        catch(Exception e){Console.Error.WriteLine(e);return 1;}
    }
}
