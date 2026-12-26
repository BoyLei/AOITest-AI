using System;
using System.Collections.Generic;
using System.Text.Json;
using WorldSpatial.V1.Contracts;
using WorldSpatial.V1.Ports;
using WorldSpatial.V1.ContractProbe;

namespace Independent.A00;

/// <summary>只做合同消费、真实值类型及作者有限假件的独立黑盒检查；不构造生产世界。</summary>
internal static class Program
{
    private static readonly HashSet<string> ids = new();
    private static string group = "";
    private static readonly ShapeConfig body = new(ShapeKind.Box, new(0,0,0), new(1,1,1), 0, 0);
    private static readonly ViewSpec view = new(new(-1,-1,1,1), new(-4,-4,4,4));

    private static void Check<T>(string id, T expected, T actual)
    {
        if (!ids.Add(id))
        {
            throw new InvalidOperationException("duplicate case " + id);
        }
        bool pass = EqualityComparer<T>.Default.Equals(expected, actual);
        Console.WriteLine(JsonSerializer.Serialize(new { id, group, expected = expected?.ToString(), actual = actual?.ToString(), pass }));
        if (!pass)
        {
            throw new InvalidOperationException(id);
        }
    }

    /// <summary>只编译全部七组公共操作，不用空操作证明产品行为。</summary>
    private static void Surface(IAoiWorld world, IStaticSceneData scene, IViewFootprint region, Span<EntityHandle> output)
    {
        _ = scene.OriginalVertices(0); _ = scene.OriginalTriangles(0); _ = scene.At(0); _ = scene.OccupiedCells(0);
        _ = world.ImportStatic(scene); _ = world.UnloadStatic(scene.SceneId);
        EntityHandle e = world.Create(42, new(0,0,0), body);
        ObserverHandle o = world.RegisterObserver(view);
        _ = world.SetPosition(e, new(8,0,1)); _ = world.SetShape(e, body); _ = world.SetOrientation(e,Rotation.Identity);
        _ = world.SetMotion(e, new(new(1,0,0), 200, 1)); _ = world.InvalidateMotion(e);
        _ = world.UpdateObserver(o,new(view.Visible,view.Preload,region)); _ = world.GetState(o,e);
        _ = world.GetVisible(o,output); _ = world.GetPreload(o,output);
        _ = world.TryFindById(42,out _); _ = world.Owner; _ = world.TicksPerSecond;
        _ = world.PublishedVersion; world.Changed += Ignore; world.Changed -= Ignore;
        _ = world.Remove(e); _ = world.RemoveObserver(o); world.AbortPending(); _ = world.Tick(0);
    }

    private static void Ignore(ObserverHandle observer, long version, ReadOnlySpan<ZoneChange> batch) { }

    /// <summary>所有外部签名的项目类型均来自已冻结公共值/接口，而非内部登记、预测或提供方。</summary>
    private static void PublicClosure()
    {
        group="public-contract-reflection";
        HashSet<Type> seen=new();
        Queue<Type> queue=new();
        queue.Enqueue(typeof(IAoiWorld));
        while(queue.Count>0)
        {
            Type t=queue.Dequeue();
            if(!seen.Add(t))
            {
                continue;
            }
            if(t.HasElementType)
            {
                queue.Enqueue(t.GetElementType()!);
                continue;
            }
            foreach(Type a in t.GetGenericArguments())
            {
                queue.Enqueue(a);
            }
            if(t.Namespace=="System" || t.Namespace?.StartsWith("System.",StringComparison.Ordinal)==true)
            {
                continue;
            }
            if(t.Namespace!="WorldSpatial.V1.Contracts")
            {
                throw new InvalidOperationException("private provider or geometry leaked: "+t.FullName);
            }
            foreach(System.Reflection.MethodInfo m in t.GetMethods(System.Reflection.BindingFlags.Public|System.Reflection.BindingFlags.Instance|System.Reflection.BindingFlags.DeclaredOnly))
            {
                queue.Enqueue(m.ReturnType);
                foreach(System.Reflection.ParameterInfo a in m.GetParameters())
                {
                    queue.Enqueue(a.ParameterType);
                }
            }
        }
        Check("api.entityReachable",true,seen.Contains(typeof(EntityHandle)));
        Check("api.observerReachable",true,seen.Contains(typeof(ObserverHandle)));
        Check("api.borrowReachable",true,seen.Contains(typeof(ReadOnlySpan<ZoneChange>)));
    }

    private static void Values()
    {
        group = "frozen-contract-values";
        WorldSession w = new(1,1);
        EntityHandle a = new(w,7,3);
        Check("value.sumCollision", false, a == new EntityHandle(w,8,2));
        Check("value.generation", false, a == new EntityHandle(w,7,4));
        Check("value.session", false, a == new EntityHandle(new(1,2),7,3));
        Check("value.world", false, a == new EntityHandle(new(2,1),7,3));
        Check("motion.stationarySampleIsNotProof",MotionTrust.InstantaneousOnly,new MotionPlan(new(0,0,0),200,1).Trust);
        Check("motion.runningSampleIsNotProof",MotionTrust.InstantaneousOnly,new MotionPlan(new(5,0,0),200,1).Trust);
        Check("motion.explicitGuarantee",MotionTrust.GuaranteedLinear,new MotionPlan(new(5,0,0),200,1,MotionTrust.GuaranteedLinear).Trust);
        Rotation orient=new(0,1,0,0);
        RealPose pose=new(a,new(10,0,0),orient,7,11);
        Check("pose.orientation",orient,pose.Orientation);
        Check("pose.identity",new Rotation(0,0,0,1),Rotation.Identity);
        Check("grid.negativeUnderflow",-1,WorldConventions.PointCell(-double.Epsilon,8));
        double e = 1.0/1024;
        double[] x = {-8-e,-8,-8+e,-e,0,e,8-e,8,8+e};
        int[] golden = {-2,-1,-1,-1,0,0,0,1,1};
        for (int i=0;i<x.Length;i++)
        {
            Check("grid.point."+i,golden[i],WorldConventions.PointCell(x[i],8));
        }
        Check("grid.closedNegative",(-1,0),WorldConventions.ClosedAxisCells(-8,0,8));
        Check("grid.closedPositive",(0,1),WorldConventions.ClosedAxisCells(0,8,8));
        Check("grid.closedPoint",(1,1),WorldConventions.ClosedAxisCells(8,8,8));
        long[] d = {0,79,80,81,89,90};
        long[] t = {0,7,8,8,8,9};
        for (int i=0;i<d.Length;i++)
        {
            Check("time.earliest."+i,t[i],WorldConventions.LastSafeTick(d[i],10));
        }
    }

    private static void Lifecycle()
    {
        group = "finite-stub-not-product";
        WorldSession w1=new(1,101), w2=new(2,101);
        IAoiWorld a=new ScriptWorld(w1), b=new ScriptWorld(w2);
        ObserverHandle o=a.RegisterObserver(view);
        EntityHandle h=a.Create(42,new(0,0,0),body), k=b.Create(42,new(0,0,0),body);
        Check("id.noPending",false,a.TryFindById(42,out EntityHandle empty));
        Check("id.defaultOnMiss",default(EntityHandle),empty);
        Check("life.firstTick",TickStatus.Published,a.Tick(0)); _=b.Tick(0);
        Check("id.hitFirst",true,a.TryFindById(42,out EntityHandle actual)); Check("id.first",h,actual);
        Check("id.hitOther",true,b.TryFindById(42,out actual)); Check("id.other",k,actual);
        Check("id.unknown",false,a.TryFindById(43,out _)); Check("life.wrongWorld",Zone.NotFound,a.GetState(o,k));
        Check("life.badSessionWrite",WriteStatus.InvalidHandle,a.SetPosition(h with { Owner=new(w1.WorldId,102) },new(90,0,0)));
        Check("life.wrongWorldWrite",WriteStatus.InvalidHandle,a.SetPosition(k,new(90,0,0)));
        Check("life.wrongObserver",Zone.NotFound,a.GetState(o with { Owner=w2 },h));
        Check("life.duplicateId",default(EntityHandle),a.Create(42,new(88,0,0),body));
        Check("life.abortPrior",WriteStatus.Queued,a.Remove(h)); a.AbortPending();
        Check("life.abortKeepsId",true,a.TryFindById(42,out actual)); Check("life.abortKeepsHandle",h,actual);
        Check("life.removeValid",WriteStatus.Queued,a.Remove(h)); _=a.Tick(1);
        Check("id.removed",false,a.TryFindById(42,out actual)); Check("id.removedDefault",default(EntityHandle),actual);
        Check("life.tombstone",Zone.NotFound,a.GetState(o,h));
        EntityHandle next=a.Create(42,new(0,0,0),body); _=a.Tick(2);
        Check("life.newGen",true,h.Generation!=next.Generation);
        Check("id.reborn",true,a.TryFindById(42,out actual)); Check("id.rebornHandle",next,actual);
        Check("life.staleWrite",WriteStatus.InvalidHandle,a.SetPosition(h,new(99,0,0)));
        _=a.Tick(3); Check("life.staleNoMove",Zone.Visible,a.GetState(o,next));
        Check("life.otherSurvives",true,b.TryFindById(42,out actual)); Check("life.otherUntouched",k,actual);
    }

    private static void Stream()
    {
        group="finite-stub-not-product";
        ScriptWorld script=new(new(3,1)); IAoiWorld w=script;
        ObserverHandle o=w.RegisterObserver(view);
        EntityHandle h=w.Create(42,new(9,0,0),body);
        _=w.Tick(0);
        Check("zone.liveUnseen",Zone.Hidden,w.GetState(o,h)); Check("zone.invalid",Zone.NotFound,w.GetState(o,default));
        EntityHandle sentinel=new(new(99,99),42,9);
        EntityHandle[] buf={sentinel,sentinel};
        ReadCount r=w.GetVisible(default,buf); Check("bulk.invalid",ReadStatus.InvalidObserver,r.Status); Check("bulk.invalidWritten",0,r.Written);
        Check("bulk.invalidUntouched",sentinel,buf[0]);
        r=w.GetVisible(o,Span<EntityHandle>.Empty); Check("bulk.empty",ReadStatus.Complete,r.Status); Check("bulk.emptyCount",0,r.Required);
        int calls=0; ZoneChange[]? retained=null; long version0=w.PublishedVersion;
        w.Changed+=(observer,v,changes)=>
        {
            calls++;
            if(calls==1)
            {
                Check("batch.owner",o,observer); Check("batch.sameVersion",w.PublishedVersion,v);
                Check("batch.size",1,changes.Length); retained=changes.ToArray();
                Check("batch.entry",new ZoneChange(h,Zone.Hidden,Zone.Visible),changes[0]);
                Check("batch.seesCommit",Zone.Visible,w.GetState(o,h));
                Check("batch.staged",WriteStatus.Queued,w.SetPosition(h,new(3,100,0)));
                Check("batch.reentrant",TickStatus.Reentrant,w.Tick(999));
            }
        };
        script.ArmExampleDue(8); _=w.SetPosition(h,new(0,80,0));
        Check("time.sameNoPublish",TickStatus.Unchanged,w.Tick(0)); Check("time.sameVersion",version0,w.PublishedVersion);
        Check("time.t8",TickStatus.Published,w.Tick(8)); Check("queue.dueOnce",1,script.ExampleDeliveries);
        long v8=w.PublishedVersion;
        Check("time.duplicate",TickStatus.Unchanged,w.Tick(8)); Check("time.backwards",TickStatus.Backwards,w.Tick(7));
        Check("time.noVersionDrift",v8,w.PublishedVersion); Check("queue.noDoubleDue",1,script.ExampleDeliveries);
        Check("zone.yIgnored",Zone.Visible,w.GetState(o,h)); Check("batch.single",1,calls);
        r=w.GetVisible(o,buf.AsSpan(0,0)); Check("bulk.shortStatus",ReadStatus.InsufficientCapacity,r.Status);
        Check("bulk.shortNeed",1,r.Required); Check("bulk.shortWritten",0,r.Written); Check("bulk.shortVersion",v8,r.Version);
        Check("bulk.shortGuard",sentinel,buf[0]); r=w.GetVisible(o,buf.AsSpan(0,1));
        Check("bulk.exact",ReadStatus.Complete,r.Status); Check("bulk.visible",h,buf[0]); Check("bulk.exactWritten",1,r.Written); Check("bulk.guard",sentinel,buf[1]);
        Check("time.next",TickStatus.Published,w.Tick(9)); Check("zone.preload",Zone.Preload,w.GetState(o,h));
        r=w.GetPreload(o,buf); Check("bulk.preload",h,buf[0]); Check("bulk.preloadNeed",1,r.Required);
        Check("batch.commitCount",2,calls); Check("batch.copyStable",new ZoneChange(h,Zone.Hidden,Zone.Visible),retained![0]);
    }

    private static int Main()
    {
        PublicClosure(); Values(); Lifecycle(); Stream();
        Console.WriteLine("C00_CONTRACT_ONLY;E03_E07_PRODUCT=NOT_TESTED"); return 0;
    }
}
