using System;
using System.Diagnostics;
using System.Globalization;
using WorldSpatial.V1.Contracts;
using WorldSpatial.V1.Deadline;
using WorldSpatial.V1.Integration.Deadline;
using WorldSpatial.V1.Integration.PublicFacade;

internal static class Life59
{
    const int N=17625, Fixed=64, K=128, Warm=16, Frames=32, Seed=20261224;
    static readonly ShapeConfig Box=new(ShapeKind.Box,default,new Position(1,1,1),0,0);
    static readonly MotionPlan Plan=new(new Position(1,0,0),200,1,MotionTrust.GuaranteedLinear);
    static Position At(int i,int f,int epoch) =>
        new((i%5==0 ? 0.125 : 2.0)+8*(i%133)+(epoch%2)*2.0+f*.001,0,4+8*(i/133));
    static void Check(bool b,string reason,int f,int i)
    {
        if(!b) throw new InvalidOperationException($"FAIL {reason} frame={f} entity={i}");
    }
    static ulong Mix(ulong value,long item)=>unchecked((value^(ulong)item)*1099511628211UL);
    static void Main()
    {
        CultureInfo.CurrentCulture=CultureInfo.InvariantCulture;
        using var w=new PublicAoiWorld(new WorldSession(725900,17),DeadlineProviderKind.FishMMO,
            new DeadlineHostOptions{Capacity=18000,CellWidth=8,PredictionEnabled=true,TicksPerSecond=1000});
        var rng=new Random(Seed);
        var h=new EntityHandle[N+Fixed];
        var epoch=new int[N+Fixed];
        var dieAt=new int[N];
        var prev=new int[K];
        var next=new int[K];
        var retired=new EntityHandle[K];
        for(int i=0;i<h.Length;i++)
        {
            h[i]=w.Create(50000+i,At(i,0,0),Box);
            Check(h[i]!=default,"setup create",0,i);
        }
        for(int i=0;i<N;i++) Check(w.SetMotion(h[i],Plan)==WriteStatus.Queued,"setup plan",0,i);
        Check(w.Tick(0)==TickStatus.Published,"setup tick",0,0);
        Console.WriteLine("frame,phase,positions,births,deaths,live,input,tick,total,alloc,gc0,gc1,gc2,frequency,selection,digest,version,due");
        long v=w.PublishedVersion;
        for(int f=1;f<=Warm+Frames+1;f++)
        {
            int births=f==1?0:K, deaths=f>Warm+Frames?0:K;
            ulong selection=1;
            for(int k=0;k<deaths;k++)
            {
                int i;
                do { i=rng.Next(N); } while(dieAt[i]==f || (f>1 && dieAt[i]==f-1));
                dieAt[i]=f;
                next[k]=i;
                selection=Mix(selection,i);
            }
            for(int k=0;k<births;k++)
            {
                int i=prev[k];
                retired[k]=h[i];
                epoch[i]++;
            }
            int errors=0;
            int g0=GC.CollectionCount(0), g1=GC.CollectionCount(1), g2=GC.CollectionCount(2);
            long bytes=GC.GetAllocatedBytesForCurrentThread();
            long begin=Stopwatch.GetTimestamp();
            for(int k=0;k<births;k++)
            {
                int i=prev[k];
                h[i]=w.Create(50000+i,At(i,f-1,epoch[i]),Box);
                if(h[i]==default) errors++;
            }
            for(int i=0;i<N;i++)
                if(w.SetPosition(h[i],At(i,f,epoch[i]))!=WriteStatus.Queued) errors++;
            for(int k=0;k<births;k++)
                if(w.SetMotion(h[prev[k]],Plan)!=WriteStatus.Queued) errors++;
            for(int k=0;k<deaths;k++)
                if(w.Remove(h[next[k]])!=WriteStatus.Queued) errors++;
            long middle=Stopwatch.GetTimestamp();
            var status=w.Tick(f);
            long end=Stopwatch.GetTimestamp();
            long alloc=GC.GetAllocatedBytesForCurrentThread()-bytes;
            g0=GC.CollectionCount(0)-g0; g1=GC.CollectionCount(1)-g1; g2=GC.CollectionCount(2)-g2;
            Check(errors==0 && status==TickStatus.Published && w.PublishedVersion==v+1 && w.NowTick==f,"publish",f,errors);
            v=w.PublishedVersion;
            Check(w.PendingStagedCount==0 && w.AppointmentFailures==0 && w.PublishFailures==0 && w.ObserverSyncFailures==0,"host",f,0);
            for(int k=0;k<births;k++)
            {
                int i=prev[k]; var old=retired[k];
                Check(h[i]!=old && (old.Slot!=h[i].Slot || h[i].Generation>old.Generation),"new identity",f,i);
                Check(!w.TryGetPublishedEntity(old,out _) && !w.TryGetAppointment(old,out _) && !w.TryGetCertificate(old,out _),"retired",f,i);
                Check(w.SetPosition(old,At(i,f,0))==WriteStatus.InvalidHandle && w.Remove(old)==WriteStatus.InvalidHandle,"stale writer",f,i);
            }
            ulong digest=1; int live=0;
            for(int i=0;i<h.Length;i++)
            {
                bool found=w.TryFindById(50000+i,out var actual);
                if(i<N && dieAt[i]==f)
                {
                    Check(!found && !w.TryGetPublishedEntity(h[i],out _) && !w.TryGetAppointment(h[i],out _) && !w.TryGetCertificate(h[i],out _),"death",f,i);
                    continue;
                }
                Check(found && actual==h[i] && actual.Owner==w.Owner,"lookup",f,i);
                Check(w.TryGetPublishedEntity(h[i],out var s) && s.Entity==h[i],"snapshot",f,i);
                Position expected=At(i,i<N?f:0,epoch[i]);
                Check(s.X==expected.X && s.Y==expected.Y && s.Z==expected.Z && s.Shape==Box,"coordinates",f,i);
                if(i<N)
                {
                    Check(s.HasPlan && s.Plan==Plan && w.TryGetAppointment(h[i],out var a) && a.Entity==h[i] && a.MotionRevision==1 && a.DueTick>f,"live plan",f,i);
                }
                else Check(!s.HasPlan,"static guard",f,i);
                live++;
                digest=Mix(Mix(Mix(Mix(digest,i),actual.Slot),actual.Generation),s.PoseVersion);
                digest=Mix(Mix(digest,BitConverter.DoubleToInt64Bits(s.X)),BitConverter.DoubleToInt64Bits(s.Z));
            }
            Check(live==N+Fixed-deaths && w.PendingStagedCount==0,"population",f,live);
            string phase=f<=Warm?"warm":deaths==0?"restore":"measure";
            Console.WriteLine($"{f},{phase},{N},{births},{deaths},{live},{middle-begin},{end-middle},{end-begin},{alloc},{g0},{g1},{g2},{Stopwatch.Frequency},{selection},{digest},{v},{w.ProcessedDueCount}");
            (prev,next)=(next,prev);
        }
        Console.Error.WriteLine($"PASS Life59 seed={Seed} measured={Frames} restored={N+Fixed}");
    }
}
