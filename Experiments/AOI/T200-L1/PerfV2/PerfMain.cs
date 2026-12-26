using System;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Globalization;
using System.Diagnostics;
using System.Collections.Generic;
using AOITest;
using UnityEngine;

static class PerfMain {
 const int N=17689,W=60,K=240;
 struct Plan { public Bounds origin; public Vector3 velocity; public int start; public long version; }
 static ulong H(ulong a,long b) => unchecked((a^(ulong)b)*1099511628211UL);
 const ulong Init=14695981039346656037UL;
 static ulong HV(ulong h,Vector3 a) => H(H(H(h,BitConverter.SingleToInt32Bits(a.x)),BitConverter.SingleToInt32Bits(a.y)),BitConverter.SingleToInt32Bits(a.z));
 static bool Exact(Bounds a,Bounds b) => a.min.x<=b.max.x&&a.max.x>=b.min.x&&a.min.y<=b.max.y&&a.max.y>=b.min.y&&a.min.z<=b.max.z&&a.max.z>=b.min.z;
 static bool Same(Vector3 a,Vector3 b)=> a.x==b.x&&a.y==b.y&&a.z==b.z;
 static void Must(bool ok,string msg) {if(!ok)throw new InvalidOperationException(msg);}
 static uint Mix(uint a){unchecked{a^=a>>16;a*=0x7feb352d;a^=a>>15;a*=0x846ca68b;return a^(a>>16);}}
 static Vector3 Velocity(int i,int seed,int f){uint a=Mix(unchecked((uint)(i+911*seed+17)));int life=2+(int)(a%15);uint h=Mix(a+(uint)(((f/12)/life)*99877));float s=.75f+(h%401)*.01f;int d=(int)((h>>19)%8);float x=d==0||d==4||d==6?s:d==1||d==5||d==7?-s:0,z=d==2||d==4||d==5?s:d==3||d==6||d==7?-s:0;if(x!=0&&z!=0){x*=.70710677f;z*=.70710677f;}return new Vector3(x,0,z);}
 static double Ms(long a,long b)=>(b-a)*1000d/Stopwatch.Frequency;
 static readonly string[] Counters={"TotalActualBodyWrites","TotalSpatialReindexes","TotalSpatialEnqueues","TotalT200Skips","TotalT200BodyQueues","TotalT200Due","TotalT200PlanBuilds","TotalSampleBoxes","TotalCenterWrites","TotalRectCalls","TotalKeys","TotalObserverNominalCoveredMembers","TotalObserverRectangleProofPasses","TotalFull","TotalOut","TotalT200MemberChecks","TotalT200NominalCoveredMembers","TotalT200RectangleProofPasses"};
 static ulong EventHash(AoiObserverHistory h) {
   ulong r=Init;
   // Compare canonical sets, not process-randomized enumeration order. Baseline semantics already checked by functional suite.
   foreach(var e in h.ZoneChanges.OrderBy(x=>x.Entity.Slot).ThenBy(x=>x.Entity.Generation)){r=H(H(H(H(r,e.Entity.Slot),e.Entity.Generation),e.Before),e.After);}
   r=H(r,-111);foreach(var e in h.VisibilityChanges.OrderBy(x=>x.Entity.Slot).ThenBy(x=>x.Entity.Generation))r=H(H(H(H(r,e.Entity.Slot),e.Entity.Generation),e.Before?1:0),e.After?1:0);return r;
 }
 static long[] SnapClass(IncrementalLooseGridCandidate g) {
#if CANDIDATE
   return new long[]{g.TotalRectCalls,g.TotalObserverRectangleProofPasses,g.TotalFull,g.TotalOut,g.TotalKeys,g.TotalObserverNominalCoveredMembers};
#else
   return new long[6];
#endif
 }
 static string AuditClass(long[] s,long[] m,long[] f) {
   if(s==null)return string.Join(",",Enumerable.Repeat("NA",12));var rows=new List<long>(12);
   foreach(var pair in new[]{(s,m),(m,f)}){var x=pair.Item1;var y=pair.Item2;long calls=y[0]-x[0],proof=y[1]-x[1],full=y[2]-x[2],o=y[3]-x[3];rows.AddRange(new[]{full,o,proof-full-o,calls-proof,y[4]-x[4],y[5]-x[5]});}return string.Join(",",rows);
 }
 public static int Main(string[] a){
   CultureInfo.CurrentCulture=CultureInfo.InvariantCulture;
   if(a.Length!=5)throw new ArgumentException("out mode seed ratio [audit|timed]");
   var file=a[0];var mode=a[1];int seed=int.Parse(a[2]),ratio=int.Parse(a[3]);bool audit=a[4]=="audit";Must(audit||a[4]=="timed","kind");Must((seed==0||seed==1)&&(ratio==0||ratio==10||ratio==100),"fixture");
   var g=new IncrementalLooseGridCandidate(predictionWindowMs:200,predictionStrategy:PredictionStrategy.DirectionalDualBoundsCommittedTime200);
#if CANDIDATE
   Must(new[]{"N","L","G","GL"}.Contains(mode),"candidate mode");g.Narrow=mode.Contains("L");
#else
   Must(mode=="R2","reference mode");
#endif
   var a0=new AoiGridObserver(g);var a1=new AoiGridObserver(g);
   Bounds v0=new Bounds(new Vector3(99.75f,0,99.75f),new Vector3(24,12,24)),v1=new Bounds(new Vector3(49.875f,0,49.875f),new Vector3(20,12,20));var o0=v0;var o1=v1;o0.Expand(8);o1.Expand(8);
   Func<Bounds,bool> f0=b=>Exact(b,v0),f1=b=>Exact(b,v1);
   int moving=(N*ratio+50)/100; var ids=Enumerable.Range(0,N).Where(i=>(i*7919+seed*997)%N<moving).ToArray();Must(ids.Length==moving,"movement mask");
   var actual=new Bounds[N];var plan=new Plan[N];var vel=new Vector3[N];var handles=new IncrementalLooseGridCandidate.PresentationSourceHandle[N];var oldIds=new long[N];var altHandles=new IncrementalLooseGridCandidate.PresentationSourceHandle[N];var currentIds=new long[N];
   for(int i=0;i<N;i++){float r=i%257==0?5f:.25f;actual[i]=new Bounds(new Vector3((i%133)*1.5f+.75f,0,(i/133)*1.5f+.75f),new Vector3(2*r,1,2*r));}
   long[] prev=new long[Counters.Length],cur=new long[prev.Length];var props=Counters.Select(k=>g.GetType().GetProperty(k)).ToArray();
   ulong input=Init;using var w=new StreamWriter(file);w.WriteLine("arm,kind,n,seed,ratio,tick,movers,samples,commands,input,body,observer,events,checked_entities,adds,removes,samples_ms,flush_ms,command_ms,begin_ms,seal_ms,query_ms,full_ms,alloc_bytes,gc0,gc1,gc2,heap_live,rss,main_calls,remote_calls,main_reads,remote_reads,main_class,remote_class,main_bucket_visits,remote_bucket_visits,body_dirty,main_full,main_out,main_mixed,main_unproved,main_classifier_actual_keys,main_classifier_nominal,remote_full,remote_out,remote_mixed,remote_unproved,remote_classifier_actual_keys,remote_classifier_nominal,"+string.Join(",",Counters));
   for(int frame=0;frame<W+K;frame++){
     // The independent continuous controller owns its pose. Ordinary frames do not issue new commands.
     if(frame>0)foreach(int i in ids){var p=plan[i];Bounds b=p.origin;b.center=p.origin.center+p.velocity*((frame-p.start)/60f);actual[i]=b;}
     if(frame%12==0)foreach(int i in ids){vel[i]=Velocity(i,seed,frame);input=HV(HV(H(input,i),actual[i].center),vel[i]);}
     int samples=0,commands=0;int gc0=GC.CollectionCount(0),gc1=GC.CollectionCount(1),gc2=GC.CollectionCount(2);
     long alloc=GC.GetAllocatedBytesForCurrentThread(),t0=Stopwatch.GetTimestamp();
     g.BeginObserverFrame(true,true);long t1=Stopwatch.GetTimestamp();
     if(frame==0){for(int i=0;i<N;i++)Must(g.QueueUpsert(i,1,actual[i]),"initial");}
     else foreach(var i in ids){long v=plan[i].version;ref var h=ref (v==currentIds[i]?ref handles[i]:ref altHandles[i]);Must(v==currentIds[i]||v==oldIds[i],"bound ID");Must(g.QueuePresentationSample(in h,frame),"sample");samples++;}
     long t2=Stopwatch.GetTimestamp();g.FlushDirty();long t3=Stopwatch.GetTimestamp();
     if(frame%12==0)foreach(var i in ids){var v=vel[i];var b=actual[i];long version=frame/12+1;Must(g.TryCommitPresentationPlan(i,1,version,frame,b,v,frame+12,out var h),"commit");oldIds[i]=currentIds[i];altHandles[i]=handles[i];handles[i]=h;currentIds[i]=version;plan[i]=new Plan{origin=b,velocity=v,start=frame,version=version};commands++;}
     long t4=Stopwatch.GetTimestamp();var snap=g.SealObserverFrame();long t5=Stopwatch.GetTimestamp();
     long[] cStart=null,cMid=null,cEnd=null;
#if CANDIDATE
     if(mode.Contains("G")){if(audit)cStart=SnapClass(g);a0.AdvanceBox(snap,v0,o0,v0);if(audit)cMid=SnapClass(g);a1.AdvanceBox(snap,v1,o1,v1);if(audit)cEnd=SnapClass(g);}else
#endif
     {a0.Advance(snap,v0,o0,true,true,false,f0);a1.Advance(snap,v1,o1,true,true,false,f1);}
     long t6=Stopwatch.GetTimestamp();long deltaAlloc=GC.GetAllocatedBytesForCurrentThread()-alloc;gc0=GC.CollectionCount(0)-gc0;gc1=GC.CollectionCount(1)-gc1;gc2=GC.CollectionCount(2)-gc2;
     bool check=audit||frame==W+K-1;ulong bh=Init,obs=Init,ev=Init;
     if(check){for(int i=0;i<N;i++){if(!g.TryReadPrediction(i,1,out var b,out var fat,out _,out _,out _)||!Same(b.center,actual[i].center)||!Same(b.size,actual[i].size))throw new Exception("published pose "+i+"/"+frame);
      var key=new ObserverEntityKey(i,1);bool av=a0.History.IsVisible(key),bv=a1.History.IsVisible(key);if(av!=Exact(actual[i],v0)||bv!=Exact(actual[i],v1))throw new Exception("visible "+i+"/"+frame);
      bh=HV(HV(HV(HV(bh,b.center),b.size),fat.center),fat.size);obs=H(H(H(H(obs,a0.History.GetZone(key)),a1.History.GetZone(key)),av?1:0),bv?1:0);}
      ev=H(EventHash(a0.History),unchecked((long)EventHash(a1.History)));}
     int r0=a0.History.ExactTests,r1=a1.History.ExactTests,c0=0,c1=0;
#if CANDIDATE
     r0=a0.ExactBodyReads;r1=a1.ExactBodyReads;c0=a0.ClassifiedTests;c1=a1.ClassifiedTests;
#endif
     for(int j=0;j<cur.Length;j++)cur[j]=props[j]==null?0:Convert.ToInt64(props[j].GetValue(g));
     if(frame>=W){long rss=-1,heap=-1;if(frame==W||frame==W+K-1){using var pr=Process.GetCurrentProcess();rss=pr.WorkingSet64;heap=GC.GetTotalMemory(false);}
       w.WriteLine(string.Join(",",new object[]{mode,a[4],N,seed,ratio,frame,moving,samples,commands,input.ToString("X16"),check?bh.ToString("X16"):"NA",check?obs.ToString("X16"):"NA",check?ev.ToString("X16"):"NA",check?N:0,g.LastBucketAdds,g.LastBucketRemoves,Ms(t1,t2),Ms(t2,t3),Ms(t3,t4),Ms(t0,t1),Ms(t4,t5),Ms(t5,t6),Ms(t0,t6),deltaAlloc,gc0,gc1,gc2,heap,rss,a0.History.ExactTests,a1.History.ExactTests,r0,r1,c0,c1,a0.History.BucketMemberVisits,a1.History.BucketMemberVisits,snap.BodyDirtyCount})+","+AuditClass(cStart,cMid,cEnd)+","+string.Join(",",cur.Select((v,j)=>props[j]==null?"NA":(v-prev[j]).ToString())));}
     Array.Copy(cur,prev,cur.Length);
   }return 0;
 }
}