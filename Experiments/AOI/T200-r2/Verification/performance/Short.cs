using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using AOITest;
using UnityEngine;

/// <summary>固定20Hz队列输入、60Hz观察更新的托管真实索引对照；不运行Unity或渲染。</summary>
internal static class IndependentR4TrustedBenchmark
{
    /// <summary>独立权威事件；构造在计时之外，队列提交在计时以内。</summary>
    private readonly struct Mutation
    {
        internal readonly int Slot;
        internal readonly long Generation;
        internal readonly Bounds Body;
        internal readonly bool Alive;
        internal readonly Vector3 Velocity;
        internal readonly int ServerVersion;
        internal readonly ushort Reasons;

        internal Mutation(int slot,long generation,Bounds body,bool alive,Vector3 velocity=default,int serverVersion=1,ushort reasons=0)
        {
            Slot=slot;
            Generation=generation;
            Body=body;
            Alive=alive;
            Velocity=velocity;ServerVersion=serverVersion;Reasons=reasons;
        }
    }

    /// <summary>独立全量真值的活动与松散几何。</summary>
    private sealed class Oracle
    {
        internal readonly Bounds[] Body, Fat;
        internal readonly bool[] Alive, PreviousAlive;
        internal readonly long[] Gen, PreviousGeneration;
        internal readonly int[] Layer;
        internal readonly Bounds[] PreviousBody;
        internal Oracle(int count)
        {
            Body=new Bounds[count];
            Fat=new Bounds[count];
            Alive=new bool[count];
            PreviousAlive=new bool[count];
            Gen=new long[count];
            PreviousGeneration=new long[count];
            Layer=new int[count];
            PreviousBody=new Bounds[count];
        }

        internal void Apply(Mutation mutation)
        {
            int slot=mutation.Slot;
            if (mutation.Generation < Gen[slot] || mutation.Generation == Gen[slot] && !Alive[slot])
            {
                return;
            }

            Gen[slot]=mutation.Generation;
            Alive[slot]=mutation.Alive;
            if(mutation.Alive)
            {
                Body[slot]=mutation.Body;
            }
        }

        internal void CommitDirty(IReadOnlyList<Mutation> mutations)
        {
            // Called outside timed core. Final event per slot, since the production Flush coalesces.
            var unique=new HashSet<int>();
            foreach(var m in mutations)
            {
                if(!unique.Add(m.Slot))
                {
                    continue;
                }

                int slot=m.Slot;
                if(Alive[slot])
                {
                    Bounds body=Body[slot],fat=body;
                    fat.Expand(2);
                    bool fresh=!PreviousAlive[slot]||PreviousGeneration[slot]!=Gen[slot];
                    int prior=fresh?-1:Layer[slot];
                    long fine=Count(fat,fat,8),coarse=Count(fat,fat,32);
                    bool shrink=!fresh&&(body.size.x<PreviousBody[slot].size.x||body.size.z<PreviousBody[slot].size.z);
                    bool demote=shrink&&prior>0&&(fine<=8||prior==2&&coarse<=32);
                    if(fresh||!Contains(Fat[slot],body)||demote)
                    {
                        Layer[slot]=fine<=(prior>0?8:16)?0:coarse<=(prior==2?32:64)?1:2;
                        Fat[slot]=fat;
                    }
                }

                PreviousAlive[slot]=Alive[slot];
                PreviousGeneration[slot]=Gen[slot];
                PreviousBody[slot]=Body[slot];
            }
        }
    }

    private static Bounds Body(float x,float z,float radius=.3f,float height=1.2f)
    {
        return new Bounds(new Vector3(x,height*.5f,z),new Vector3(radius*2,height,radius*2));
    }

    private static long Axis(float low,float high,float otherLow,float otherHigh,int width)
    {
        double start=Math.Max(Math.Floor(low/(double)width),Math.Floor(otherLow/(double)width));
        double end=Math.Min(Math.Floor(high/(double)width),Math.Floor(otherHigh/(double)width));
        return (long)Math.Max(0,end-start+1);
    }

    private static long Count(Bounds a,Bounds b,int width)=>Axis(a.min.x,a.max.x,b.min.x,b.max.x,width)*Axis(a.min.z,a.max.z,b.min.z,b.max.z,width);
    private static bool Contains(Bounds a,Bounds b)=>a.min.x<=b.min.x&&a.min.y<=b.min.y&&a.min.z<=b.min.z&&a.max.x>=b.max.x&&a.max.y>=b.max.y&&a.max.z>=b.max.z;
    private static bool Exact(Bounds a,Bounds b)=>a.min.x<=b.max.x&&a.max.x>=b.min.x&&a.min.y<=b.max.y&&a.max.y>=b.min.y&&a.min.z<=b.max.z&&a.max.z>=b.min.z;
    private static ulong Mix(ulong hash,long value)=>unchecked((hash^(ulong)value)*1099511628211UL);
    private static uint Next(ref uint seed)
    {
        seed^=seed<<13;
        seed^=seed>>17;
        seed^=seed<<5;
        return seed;
    }

    // Simulation owns 20Hz snapshots; client samples interpolate between already received previous/current snapshots,
    // exactly one service interval behind. No future position is exposed to index or observer.
    private sealed class Server
    {
        internal readonly Bounds[] Previous, Current;
        internal readonly Vector3[] Velocity;
        internal readonly long[] Generation;
        internal readonly bool[] Alive, Moved, Died;
        internal bool[] Discontinuous;
        internal readonly int[] SegmentEnd, Version;
        internal readonly ushort[] Reasons;
        internal Server(Oracle model)
        {
            int n=model.Body.Length;
            Previous=(Bounds[])model.Body.Clone();Current=(Bounds[])model.Body.Clone();
            Velocity=new Vector3[n];Generation=(long[])model.Gen.Clone();Alive=(bool[])model.Alive.Clone();
            Moved=new bool[n];Died=new bool[n];SegmentEnd=new int[n];Version=new int[n];Reasons=new ushort[n];
            Array.Fill(Version,1);
        }
    }

    private const ushort Skill=1,Forced=2,Teleport=4,Direction=8,Size=16,Correction=32;
    private static bool Same(Vector3 a,Vector3 b)=>a.x==b.x&&a.y==b.y&&a.z==b.z;
    private static int GenerateRealistic(Oracle state,Server server,List<Mutation> events,int mode,int tick,ref uint random)
    {
        events.Clear();
        int serverTick=tick/3, sub=tick%3, packets=0;
        int n=state.Body.Length;
        if(sub==0)
        {
            for(int slot=0;slot<n;slot++)
            {
                server.Died[slot]=false;server.Reasons[slot]=0;server.Discontinuous[slot]=false;
                server.Previous[slot]=server.Current[slot];
                bool move=mode==2||mode==1&&slot%10==0||mode==3&&slot%37==0||mode==4&&slot%10==0;
                server.Moved[slot]=move;
                if(mode==4&&(slot+serverTick)%97==0&&server.Alive[slot]&&serverTick>0)
                {
                    server.Alive[slot]=false;server.Died[slot]=true;server.Version[slot]++;packets++;
                    continue;
                }
                if(!server.Alive[slot]&&mode==4)
                {
                    server.Alive[slot]=true;server.Generation[slot]++;
                    server.Current[slot]=Body((slot%133)*1.5f+.75f,(slot/133)*1.5f+.75f);
                    server.Previous[slot]=server.Current[slot];server.Velocity[slot]=default;
                    server.SegmentEnd[slot]=serverTick;server.Version[slot]=1;packets++;
                    continue;
                }
                if(!move)continue;
                packets++;server.Version[slot]++;
                if(serverTick>=server.SegmentEnd[slot])
                {
                    int d=(int)(Next(ref random)%8), dur=12+(int)(Next(ref random)%89);
                    float speed=.6f+(Next(ref random)%441)/100f;
                    if(Next(ref random)%12==0)speed=0;
                    Vector3 v=d switch{0=>new Vector3(speed,0,0),1=>new Vector3(-speed,0,0),2=>new Vector3(0,0,speed),3=>new Vector3(0,0,-speed),4=>new Vector3(speed*.70710678f,0,speed*.70710678f),5=>new Vector3(-speed*.70710678f,0,speed*.70710678f),6=>new Vector3(speed*.70710678f,0,-speed*.70710678f),_=>new Vector3(-speed*.70710678f,0,-speed*.70710678f)};
                    if(mode==3)v=new Vector3((serverTick/20%2==0?1:-1)*1.5f,0,0);
                    if(!Same(v,server.Velocity[slot]))server.Reasons[slot]|=Direction;
                    server.Velocity[slot]=v;server.SegmentEnd[slot]=serverTick+dur;
                }
                Bounds body=server.Current[slot];
                body.center+=server.Velocity[slot]*.05f;
                bool snap=false;
                if(mode==3&&serverTick==0)
                {
                    body.center=new Vector3((slot%30)*8f-.1f,body.center.y,body.center.z);
                    server.Reasons[slot]|=Correction;snap=true;
                }
                if(serverTick>0&&(serverTick+slot)%197==0){body.center+=new Vector3(2,0,-1);server.Reasons[slot]|=Skill|Forced;snap=true;}
                if(serverTick>0&&(serverTick+slot)%307==0){body.center+=new Vector3(20,0,16);server.Reasons[slot]|=Teleport;snap=true;}
                if(serverTick>0&&(serverTick+slot)%113==0){body.center+=new Vector3(.4f,0,-.2f);server.Reasons[slot]|=Correction;snap=true;}
                if(mode==3&&slot%333==0&&serverTick%20==0)
                {
                    float r=serverTick%40==0?175f:.3f;body=Body(body.center.x,body.center.z,r,Math.Max(1.2f,r*2));server.Reasons[slot]|=Size;snap=true;
                }
                server.Current[slot]=body;
                if(snap)server.Previous[slot]=body;
                server.Discontinuous[slot]=snap;
            }
        }
        for(int slot=0;slot<n;slot++)
        {
            if(!server.Alive[slot])
            {
                if(sub==0&&server.Died[slot])
                {
                    events.Add(new Mutation(slot,server.Generation[slot],default,false,default,server.Version[slot]));
                    events.Add(new Mutation(slot,server.Generation[slot],state.Body[slot],true,default,server.Version[slot])); // stale after death
                }
                continue;
            }
            Bounds a=server.Previous[slot],b=server.Current[slot],body=b;
            body.center=a.center+(b.center-a.center)*((sub+1)/3f);
            ushort flags=sub==0?server.Reasons[slot]:(ushort)0;
            bool same=state.Alive[slot]&&state.Gen[slot]==server.Generation[slot]&&Same(body.center,state.Body[slot].center)&&Same(body.size,state.Body[slot].size);
            if(same&&flags==0)continue;
            events.Add(new Mutation(slot,server.Generation[slot],body,true,server.Velocity[slot],server.Version[slot],flags));
        }
        return packets;
    }

    private static ulong Verify(Oracle state,AoiGridObserver observer,Bounds inner,Bounds outer,bool precise,IncrementalLooseGridCandidate index,out int inside,out int preview,out int extra,out int exactVisible)
    {
        ulong hash=14695981039346656037UL;
        inside=preview=extra=exactVisible=0;
        for(int slot=0;slot<state.Body.Length;slot++)
        {
            var key=new ObserverEntityKey(slot,state.Gen[slot]);
            int zone=0;
            bool visible=false;
            if(state.Alive[slot])
            {
                Bounds fat=state.Fat[slot];
                int layer=state.Layer[slot];
#if PRED
                if(!index.TryReadPrediction(slot,state.Gen[slot],out var real,out fat,out _,out _,out _) ||
                    !Contains(fat,state.Body[slot]) ||
                    !real.center.Equals(state.Body[slot].center) || !real.size.Equals(state.Body[slot].size))
                    throw new InvalidOperationException("predicted authoritative body/Fat mismatch");
                layer=index.GetLayer(slot);
#endif
                int width=layer==0?8:32;
                int ic=(int)Count(fat,inner,width);
                int oc=(int)Count(fat,outer,width);
                if(layer==2||observer.UsedFallback)
                {
                    ic=ic>0?1:0;
                    oc=oc>0?1:0;
                }

                zone=ic>0?2:oc>0?1:0;
                bool truth=Exact(state.Body[slot],inner);
                if(truth&&ic==0 || Exact(state.Body[slot],outer)&&oc==0)
                    throw new InvalidOperationException("authoritative true body lost");
                visible=ic>0&&(!precise||truth);
                if(zone==2){inside++;if(!truth)extra++;}
                if(zone==1)preview++;
                if(truth)exactVisible++;
                if(observer.History.InsideCount(key)!=ic||observer.History.OuterCount(key)!=oc)
                {
                    throw new InvalidOperationException("oracle reference mismatch slot="+slot);
                }
            }

            if(observer.History.GetZone(key)!=zone||observer.History.IsVisible(key)!=visible)
            {
                throw new InvalidOperationException("oracle zone/visible mismatch slot="+slot);
            }

            hash=Mix(hash,state.Gen[slot]);
            hash=Mix(hash,zone);
            hash=Mix(hash,visible?1:0);
        }

        return hash;
    }

    private static readonly System.Reflection.PropertyInfo[] Custom=typeof(IncrementalLooseGridCandidate).GetProperties().Where(x=>x.Name.StartsWith("Total")&&(x.PropertyType==typeof(long)||x.PropertyType==typeof(int))).OrderBy(x=>x.Name).ToArray();
    static long[] Extra(IncrementalLooseGridCandidate g)=>Custom.Select(p=>Convert.ToInt64(p.GetValue(g))).ToArray();
    private static double Ms(long ticks)=>ticks*1000d/Stopwatch.Frequency;

    private static void RunGroup(StreamWriter output,int n,int mode,int repeat,int window,bool estimated)
    {
        int side=(int)Math.Ceiling(Math.Sqrt(n));
        var model=new Oracle(n);
        var events=new List<Mutation>(n*2);
        var initial=new List<Mutation>(n);
        for(int i=0;i<n;i++)
        {
            var mutation=new Mutation(i,i+1,Body((i%side)*1.5f+.75f,(i/side)*1.5f+.75f),true);
            initial.Add(mutation);
            model.Apply(mutation);
        }
        model.CommitDirty(initial);
        var server=new Server(model);

        long memoryBefore=GC.GetTotalMemory(true);
        long allocationBefore=GC.GetAllocatedBytesForCurrentThread();
        long buildStart=Stopwatch.GetTimestamp();
        server.Discontinuous=new bool[n];
#if R4
        var registeredVersion=new long[n];var registeredGeneration=new long[n];
        var anchoredGeneration=new long[n];
        var handles=new IncrementalLooseGridCandidate.MotionSourceHandle[n];
        var boundGeneration=new long[n]; int liveReferences=0;
        var anchorsPending=new List<Mutation>(n);
#endif
#if PRED
        var index=new IncrementalLooseGridCandidate(predictionWindowMs:window,predictionStrategy:Environment.GetEnvironmentVariable("AOI_PAIR_STRATEGY") switch
        {
#if GREEN
#if GROW
            "DirectionalDualBoundsGrowInPlace" => PredictionStrategy.DirectionalDualBoundsGrowInPlace,
            "DirectionalDualBoundsCommittedTime200" => (PredictionStrategy)Enum.Parse(typeof(PredictionStrategy),"DirectionalDualBoundsCommittedTime200"),
#endif
#if CLIENT
            "DirectionalDualBoundsClientTime" => PredictionStrategy.DirectionalDualBoundsClientTime,
#endif
            "FixedFormalR9" => PredictionStrategy.FixedFormalR9,
            "DirectionalDualBounds" => PredictionStrategy.DirectionalDualBounds,
#endif
            "Deferred" => PredictionStrategy.Deferred,
            "SafeWindow" => PredictionStrategy.SafeWindow,
            _ => throw new InvalidOperationException("Unknown strategy")
        });

#else
        var index=new IncrementalLooseGridCandidate();
#endif
        foreach(var m in initial)
        {
            if(!index.QueueUpsert(m.Slot,m.Generation,m.Body))
            {
                throw new InvalidOperationException("initial registration rejected");
            }
        }
        index.FlushDirty();
        double buildMs=Ms(Stopwatch.GetTimestamp()-buildStart);
        long buildAlloc=GC.GetAllocatedBytesForCurrentThread()-allocationBefore;
        long retained=GC.GetTotalMemory(true)-memoryBefore;
#if R4
        GC.KeepAlive(registeredVersion);GC.KeepAlive(registeredGeneration);GC.KeepAlive(anchoredGeneration);GC.KeepAlive(anchorsPending);GC.KeepAlive(handles);GC.KeepAlive(boundGeneration);
#endif
        var main=new AoiGridObserver(index);
        var remote=new AoiGridObserver(index);
        uint seed=unchecked((uint)(72943+repeat*104729+n*31+mode));
        float center=side*.75f;
        Bounds inner=new Bounds(new Vector3(center,0,center),new Vector3(24,20,24));
        Bounds outer=inner;outer.Expand(8);
        Bounds remoteInner=new Bounds(new Vector3(center*.5f,0,center*.5f),new Vector3(20,20,20));
        Bounds remoteOuter=remoteInner;remoteOuter.Expand(8);
        Func<Bounds,bool> visibility=body=>body.Intersects(inner), remoteVisibility=body=>body.Intersects(remoteInner);
        var pr=Extra(index);
        for(int tick=0;tick<300;tick++)
        {
            int serverPackets=GenerateRealistic(model,server,events,mode,tick,ref seed);
            ulong traceHash=14695981039346656037UL;
            foreach(var m in events)
            {
                traceHash=Mix(traceHash,m.Slot);
                traceHash=Mix(traceHash,m.Generation);
                traceHash=Mix(traceHash,m.Alive?1:0);
                traceHash=Mix(traceHash,BitConverter.SingleToInt32Bits(m.Body.center.x));
                traceHash=Mix(traceHash,BitConverter.SingleToInt32Bits(m.Body.center.z));
                traceHash=Mix(traceHash,BitConverter.SingleToInt32Bits(m.Body.size.x));
                traceHash=Mix(traceHash,BitConverter.SingleToInt32Bits(m.Body.center.y));
                traceHash=Mix(traceHash,BitConverter.SingleToInt32Bits(m.Body.size.y));
                traceHash=Mix(traceHash,BitConverter.SingleToInt32Bits(m.Body.size.z));
                traceHash=Mix(traceHash,BitConverter.SingleToInt32Bits(m.Velocity.x));
                traceHash=Mix(traceHash,BitConverter.SingleToInt32Bits(m.Velocity.y));
                traceHash=Mix(traceHash,BitConverter.SingleToInt32Bits(m.Velocity.z));
                traceHash=Mix(traceHash,m.ServerVersion);
                traceHash=Mix(traceHash,m.Reasons);
            }

            #if R4
            long prefix0=index.TotalPrefixSkips;
            long p0=index.TotalPublishedFinalBodyCount,w0=index.TotalActualBodyWrites,q0=index.TotalSpatialEnqueues,c0=index.TotalFullContainsChecks,k0=index.TotalCertifiedSkips,d0=index.TotalSpatialProcessed,z0=index.TotalSkipFullContains;
#endif
            #if R4
            long b0=index.TotalMotionBindLookups, bind0=index.TotalMotionBindings, e0=index.TotalMotionEntryLookups,
                hr0=index.TotalMotionHandleRejects, ep0=index.TotalEnvelopeChecks, hit0=index.TotalEnvelopeCacheHits,
                bv0=index.TotalSegmentBoundsValidations, vv0=index.TotalSegmentVelocityValidations, sv0=index.TotalSampleBoundsValidations;
            long fp0=index.TotalFullPredictionCalculations, ce0=index.TotalCheapEndpointChecks, pr0=index.TotalPreviousEndpointReuses,
                ps0=index.TotalPlanStarts, pn0=index.TotalPlanRenewals, pi0=index.TotalPlanInvalidations, sr0=index.TotalSpatialReindexes;
            int producerChecks=0, producerReleases=0;
#endif
#if GREEN
            long g0=index.TotalDualPlanBuilds,g1=index.TotalDualPlanRenewals,g2=index.TotalDualPlanExpiries,g3=index.TotalDualPlanHits,g4=index.TotalDualPlanMisses,g5=index.TotalDualAreaChecks,g6=index.TotalDualProofSkips,g7=index.TotalDualActualFormalChecks,g8=index.TotalDualCoverageProofs;
#endif
#if REUSE
            long rr0=index.TotalDualR9ActualProofReuses;
#endif
#if GROW
            long xa=index.TotalFormalGrowAttempts,xs=index.TotalFormalGrowApplied,xr=index.TotalFormalGrowRejected,xl=index.TotalFormalGrowLargeSkips;
#endif
#if CLIENT
            long cs0=index.TotalClientTimeSkips,cb0=index.TotalClientTimeProofBuilds,cg0=index.TotalClientTimeGeometryChecks,cex0=index.TotalClientTimeExpiredFallbacks,ca0=index.TotalClientTimeProofAttempts,cph0=index.TotalClientTimePhaseFallbacks,cf0=index.TotalClientTimeFlushRejects,csrv0=index.TotalClientTimeServerSamples,csp0=index.TotalClientTimeSuperseded;
#endif
            long t0=Stopwatch.GetTimestamp(),alloc0=GC.GetAllocatedBytesForCurrentThread();
#if R4
            anchorsPending.Clear();
#endif
            index.BeginObserverFrame(true,true);
            long t1=Stopwatch.GetTimestamp(),alloc1=GC.GetAllocatedBytesForCurrentThread();
            int rejected=0;
            foreach(var m in events)
            {
#if PRED
                #if R4
                bool accepted;
                if(!m.Alive)
                {
                    accepted=index.QueueRemove(m.Slot,m.Generation);
                    if(accepted)
                    {
                        registeredVersion[m.Slot]=registeredGeneration[m.Slot]=0;
                        if(boundGeneration[m.Slot]!=0){producerReleases++;liveReferences--;}
                        boundGeneration[m.Slot]=0;handles[m.Slot]=default;
                    }
                }
                else
                {
                    // Production cache is maintained only by accepted real-index events and actual index binding.
                    // The independent Oracle does not determine whether this input has a usable handle.
                    producerChecks++;
                    bool bound=boundGeneration[m.Slot]==m.Generation;
                    if(!bound && index.TryBindMotionSource(m.Slot,m.Generation,out var fresh))
                    {
                        if(boundGeneration[m.Slot]!=0){producerReleases++;liveReferences--;}
                        handles[m.Slot]=fresh;boundGeneration[m.Slot]=m.Generation;bound=true;liveReferences++;
                    }
                    if (!bound || server.Discontinuous[m.Slot])
                    {
                        if(bound && server.Discontinuous[m.Slot] && (registeredGeneration[m.Slot]!=m.Generation||registeredVersion[m.Slot]!=m.ServerVersion))
                        {
                            if(!index.RegisterMotionSegment(in handles[m.Slot],server.Previous[m.Slot],server.Current[m.Slot],m.Velocity,tick/3,m.ServerVersion,(PredictionInvalidation)m.Reasons,false)) throw new InvalidOperationException("explicit actual discontinuity rejected");
                            registeredGeneration[m.Slot]=m.Generation;registeredVersion[m.Slot]=m.ServerVersion;
                        }
                        accepted=index.QueueMotionUpsert(m.Slot,m.Generation,m.Body,m.Velocity,tick/3,tick+2,(PredictionInvalidation)m.Reasons,tick,m.ServerVersion);
                        if(accepted && boundGeneration[m.Slot]!=0 && boundGeneration[m.Slot]!=m.Generation)
                        {
                            producerReleases++;liveReferences--;boundGeneration[m.Slot]=0;handles[m.Slot]=default;
                            registeredVersion[m.Slot]=registeredGeneration[m.Slot]=0;
                        }
                    }
                    else
                    {
                        if(registeredGeneration[m.Slot]!=m.Generation||registeredVersion[m.Slot]!=m.ServerVersion)
                        {
                            bool reg=index.RegisterMotionSegment(in handles[m.Slot],server.Previous[m.Slot],server.Current[m.Slot],m.Velocity,tick/3,m.ServerVersion,(PredictionInvalidation)m.Reasons,true);
                            if(!reg) throw new InvalidOperationException("authoritative bound segment rejected");
                            registeredGeneration[m.Slot]=m.Generation;registeredVersion[m.Slot]=m.ServerVersion;
                        }
                        accepted=index.QueueCertifiedSample(in handles[m.Slot],m.ServerVersion,tick,tick+2,(tick%3+1)/3f);
                    }
                }
#else
                bool accepted=m.Alive?index.QueueMotionUpsert(m.Slot,m.Generation,m.Body,m.Velocity,tick/3,tick+2,(PredictionInvalidation)m.Reasons,tick,m.ServerVersion):index.QueueRemove(m.Slot,m.Generation);
#endif
#else
                bool accepted=m.Alive?index.QueueUpsert(m.Slot,m.Generation,m.Body):index.QueueRemove(m.Slot,m.Generation);
#endif
                bool expected=m.Generation>model.Gen[m.Slot]||m.Generation==model.Gen[m.Slot]&&model.Alive[m.Slot];
                if(accepted!=expected)
                {
                    throw new InvalidOperationException("queue identity mismatch");
                }

                #if R4
                // Actual accepted first sample per generation is the only opportunity to attest producer phase.
                // Retain the per-sample bookkeeping and transport cost inside the timed candidate path.
                if(accepted&&m.Alive&&anchoredGeneration[m.Slot]!=m.Generation)
                    anchorsPending.Add(m);
                if(accepted&&!m.Alive)anchoredGeneration[m.Slot]=0;
#endif
                model.Apply(m);
                if(!accepted)
                {
                    rejected++;
                }
            }

            long t2=Stopwatch.GetTimestamp(),alloc2=GC.GetAllocatedBytesForCurrentThread();
            index.FlushDirty();
#if R4
            foreach(var a in anchorsPending)
            {
                if(anchoredGeneration[a.Slot]==a.Generation||!index.TryReadPrediction(a.Slot,a.Generation,out _,out _,out _,out _,out _))continue;
                // The same fixed r3 server generator schedules sub=0,1,2 within serverTick.
                // This is trusted scheduler metadata, not a guess from coordinate equality or t.
                long serverTick=tick/3;
                long scheduledEnd=checked(serverTick*3+2);
                if(!index.RegisterTrustedClockAnchor(a.Slot,a.Generation,serverTick,a.ServerVersion,scheduledEnd))
                    throw new InvalidOperationException("trusted producer anchor rejected");
                anchoredGeneration[a.Slot]=a.Generation;
            }
#endif
            long t3=Stopwatch.GetTimestamp(),alloc3=GC.GetAllocatedBytesForCurrentThread();
            var frame=index.SealObserverFrame();
            long t4=Stopwatch.GetTimestamp(),alloc4=GC.GetAllocatedBytesForCurrentThread();
            main.Advance(frame,inner,outer,true,true,false,visibility);
            remote.Advance(frame,remoteInner,remoteOuter,true,true,false,remoteVisibility);
            long t5=Stopwatch.GetTimestamp(),alloc5=GC.GetAllocatedBytesForCurrentThread();
#if R4
            int referencesBeforeClose=liveReferences;
            double closeMs=0; long closeBytes=0;
            if(tick==299)
            {
                long closeStart=Stopwatch.GetTimestamp(),closeAlloc=GC.GetAllocatedBytesForCurrentThread();
                Array.Clear(handles,0,handles.Length);Array.Clear(boundGeneration,0,boundGeneration.Length);
                producerReleases+=liveReferences;liveReferences=0;
                closeMs=Ms(Stopwatch.GetTimestamp()-closeStart);closeBytes=GC.GetAllocatedBytesForCurrentThread()-closeAlloc;
            }
#endif
            model.CommitDirty(events);
            ulong stateHash=Mix(Verify(model,main,inner,outer,true,index,out int mainInside,out int mainPreview,out int mainExtra,out int mainTruth),
                (long)Verify(model,remote,remoteInner,remoteOuter,true,index,out int remoteInside,out int remotePreview,out int remoteExtra,out int remoteTruth));
            int predictedEarly=0,predictionFallback=0,swept=0;
#if PRED
            predictedEarly=index.LastEarlyReindexes;predictionFallback=index.LastPredictionFallbacks;swept=index.LastSweptReindexes;
#endif
            #if R4
            string work=FormattableString.Invariant($",{index.TotalPublishedFinalBodyCount-p0},{index.TotalActualBodyWrites-w0},{index.TotalSpatialEnqueues-q0},{index.TotalFullContainsChecks-c0},{index.TotalCertifiedSkips-k0},{index.TotalSpatialProcessed-d0},{index.TotalSkipFullContains-z0},{index.TotalMotionBindLookups-b0},{index.TotalMotionBindings-bind0},{index.TotalMotionEntryLookups-e0},{index.TotalMotionHandleRejects-hr0},{index.TotalEnvelopeChecks-ep0},{index.TotalEnvelopeCacheHits-hit0},{index.TotalSegmentBoundsValidations-bv0},{index.TotalSegmentVelocityValidations-vv0},{index.TotalSampleBoundsValidations-sv0},{producerChecks},{producerReleases},{referencesBeforeClose},{liveReferences},{closeMs:F6},{closeBytes},{index.TotalFullPredictionCalculations-fp0},{index.TotalCheapEndpointChecks-ce0},{index.TotalPreviousEndpointReuses-pr0},{index.TotalPlanStarts-ps0},{index.TotalPlanRenewals-pn0},{index.TotalPlanInvalidations-pi0},{index.TotalSpatialReindexes-sr0},{index.TotalPrefixSkips-prefix0}");
#else
            string work=",NA,NA,NA,NA,NA,NA,NA,NA,NA,NA,NA,NA,NA,NA,NA,NA,NA,NA,NA,NA,NA,NA,NA,NA,NA,NA,NA,NA,NA";
#endif
#if GREEN
            work+=FormattableString.Invariant($",{index.TotalDualPlanBuilds-g0},{index.TotalDualPlanRenewals-g1},{index.TotalDualPlanExpiries-g2},{index.TotalDualPlanHits-g3},{index.TotalDualPlanMisses-g4},{index.TotalDualAreaChecks-g5},{index.TotalDualProofSkips-g6},{index.TotalDualActualFormalChecks-g7},{index.TotalDualCoverageProofs-g8}");
#else
            work+=",NA,NA,NA,NA,NA,NA,NA,NA,NA";
#endif
#if REUSE
            work+=","+(index.TotalDualR9ActualProofReuses-rr0).ToString(System.Globalization.CultureInfo.InvariantCulture);
#else
            work+=",0";
#endif
#if GROW
            work+=FormattableString.Invariant($",{index.TotalFormalGrowAttempts-xa},{index.TotalFormalGrowApplied-xs},{index.TotalFormalGrowRejected-xr},{index.TotalFormalGrowLargeSkips-xl}");
#else
            work+=",0,0,0,0";
#endif
#if CLIENT
            work+=FormattableString.Invariant($",{index.TotalClientTimeSkips-cs0},{index.TotalClientTimeProofBuilds-cb0},{index.TotalClientTimeGeometryChecks-cg0},{index.TotalClientTimeExpiredFallbacks-cex0},{index.TotalClientTimeProofAttempts-ca0},{index.TotalClientTimePhaseFallbacks-cph0},{index.TotalClientTimeFlushRejects-cf0},{index.TotalClientTimeServerSamples-csrv0},{index.TotalClientTimeSuperseded-csp0}");
#else
            work+=",0,0,0,0,0,0,0,0,0";
#endif
            var cu=Extra(index);work+=","+string.Join(",",cu.Select((v,i)=>v-pr[i]));pr=cu;
            if(tick>=60)
            {
                output.WriteLine(FormattableString.Invariant($"{n},{mode},{repeat},{tick},{traceHash:X16},{stateHash:X16},{events.Count},{rejected},{index.LastDirtyCount},{index.LastReindexedCount},{index.LastBucketAdds},{index.LastBucketRemoves},{main.History.BucketScans+remote.History.BucketScans},{main.History.ExactTests},{Ms(t1-t0):F6},{Ms(t2-t1):F6},{Ms(t3-t2):F6},{Ms(t4-t3):F6},{Ms(t5-t4):F6},{Ms(t5-t0):F6},{alloc1-alloc0},{alloc2-alloc1},{alloc3-alloc2},{alloc4-alloc3},{alloc5-alloc4},{alloc5-alloc0},{buildMs:F6},{buildAlloc},{retained},{window},{serverPackets},{mainInside},{mainPreview},{mainExtra},{mainTruth},{remoteInside},{remotePreview},{remoteExtra},{remoteTruth},{predictedEarly},{predictionFallback},{swept}")+work);
            }
        }

        GC.KeepAlive(index);
    }

    private static int Main(string[] args)
    {
        string destination=args.Length>0?args[0]:"Samples.csv";
        using var output=new StreamWriter(destination);
        output.WriteLine("n,mode,repeat,tick,trace,state,event_count,rejected,dirty,reindexed,bucket_add,bucket_remove,bucket_scans,exact_tests,begin_ms,queue_ms,flush_ms,seal_ms,observer_ms,full_ms,begin_bytes,queue_bytes,flush_bytes,seal_bytes,observer_bytes,full_bytes,build_ms,build_bytes,retained_bytes,window_ms,server_packets,main_inside,main_preview,main_extra,main_truth,remote_inside,remote_preview,remote_extra,remote_truth,early,fallback,swept,published_body_count,actual_body_writes,spatial_enqueues,full_contains,certified_enqueue_skips,spatial_processed,skip_contains,bind_lookups,bindings,motion_entry_lookups,handle_rejects,envelope_checks,envelope_cache_hits,segment_bounds_validations,segment_velocity_validations,sample_bounds_validations,producer_cache_checks,producer_releases,producer_refs_preclose,producer_refs,producer_close_ms,producer_close_bytes,full_prediction_calculations,cheap_endpoint_checks,previous_endpoint_reuses,plan_starts,plan_renewals,plan_invalidations,spatial_reindexes,prefix_skips,p_builds,p_renew,p_expire,p_hits,p_misses,p_checks,p_proof_skips,p_formal_checks,p_coverage_proofs,r9_actual_reuses,grow_attempt,grow_ok,grow_reject,grow_large,client_skip,client_build,client_cert_geometry,client_expired_fallback,client_attempt,client_phase_fallback,client_flush_reject,client_server_samples,client_superseded,"+string.Join(",",Custom.Select(c=>c.Name)));
        int firstRepeat=args.Length>1?int.Parse(args[1],CultureInfo.InvariantCulture):0;
        int endRepeat=args.Length>1?firstRepeat+1:2;
        int window=args.Length>2?int.Parse(args[2],CultureInfo.InvariantCulture):200;
        bool estimated=args.Length>3&&args[3]=="estimate";
        for(int repeat=firstRepeat;repeat<endRepeat;repeat++)
        {
            foreach(int n in (args.Length>4?new[]{int.Parse(args[4],CultureInfo.InvariantCulture)}:new[]{500,1000,2000,3000,17689}))
            {
                for(int mode=args.Length>5?int.Parse(args[5],CultureInfo.InvariantCulture):0;mode<(args.Length>5?int.Parse(args[5],CultureInfo.InvariantCulture)+1:5);mode++)
                {
                    RunGroup(output,n,mode,repeat,window,estimated);
                    output.Flush();
                }
            }
        }

        return 0;
    }
}
