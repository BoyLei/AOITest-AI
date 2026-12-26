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
 const int N=17689,W=48,K=96;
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
  CultureInfo.CurrentCulture=CultureInfo.InvariantCulture; if(a.Length!=9)throw new Exception("out ratio observers wide pan seed complement audit life");
  int n=int.Parse(a[2]),ratio=int.Parse(a[1]),seed=int.Parse(a[5]),v=int.Parse(a[6]);bool wide=a[3]=="1",pan=a[4]=="1",audit=a[7]=="audit",life=a[8]=="1";
  var g=new IncrementalLooseGridCandidate(predictionWindowMs:200,predictionStrategy:PredictionStrategy.DirectionalDualBoundsCommittedTime200);
  var ob=new AoiGridObserver[n];var inside=new Bounds[n];var outside=new Bounds[n];var fs=new Func<Bounds,bool>[n];
  for(int i=0;i<n;i++){ob[i]=new AoiGridObserver(g);int j=i;fs[i]=b=>Exact(b,inside[j]);}
  var actual=new Bounds[N];var plan=new Plan[N];var vel=new Vector3[N];var h=new IncrementalLooseGridCandidate.PresentationSourceHandle[N];var gen=new int[N];var live=new bool[N];
  int moving=(N*ratio+50)/100;int[] ids=Enumerable.Range(0,N).Where(i=>(i*7919+seed*997)%N<moving).ToArray();Must(ids.Length==moving,"movement mask");
  for(int i=0;i<N;i++){live[i]=true;gen[i]=1;float r=i%257==0?5f:.25f;actual[i]=new Bounds(new Vector3((i%133)*1.5f+.75f,0,(i/133)*1.5f+.75f),new Vector3(2*r,1,2*r));}
  // Include objects in both near and far view, not only an arbitrary stride of winners.
  var resp=Enumerable.Range(0,N).Where(i=>i%251==0||i%211==0||i==4422||i==8845).ToArray();var special=new bool[N];foreach(int i in resp)special[i]=true;
  ulong input=Init;using var w=new StreamWriter(a[0]);w.WriteLine("tick,capture,movers,samples,commits,dirty,exact,visits,full,begin,sample,flush,query,gc0,gc1,gc2,alloc,input,body,observer,events,adds,removes,live,death");
  for(int f=0;f<W+K;f++){
   bool die=life&&f==74,birth=life&&f==84;
   if(f>0)foreach(int i in ids)if(live[i]){var p=plan[i];var b=p.origin;b.center=p.origin.center+p.velocity*((f-p.start)/60f);actual[i]=b;}
   if(die)foreach(int i in resp)live[i]=false;
   if(birth)foreach(int i in resp){live[i]=true;gen[i]++;actual[i]=new Bounds(new Vector3(50+(i%11),0,50+i%7),actual[i].size);}
   if(f%12==0)foreach(int i in ids)if(live[i]){vel[i]=Velocity(i,seed,f);input=HV(HV(H(input,i),actual[i].center),vel[i]);}
   int step=f/3%32;float dx=pan?(step<=16?step:32-step)*.4f:0;bool changed=pan&&f%3==0;
   for(int j=0;j<n;j++){float c=j==0?99.75f:j==1?49.875f:j==2?144f:77.25f,side=(j%2==0?24:20)*(wide?2.5f:1f);
    inside[j]=new Bounds(new Vector3(c+dx,0,c+(j%2==0?dx*.4f:-dx*.3f)),new Vector3(side,12,side));outside[j]=inside[j];outside[j].Expand(8);}
   bool cap=(((f/12)%4 is 0 or 3)?1:0)==v;int samples=0,commits=0;int gc0=GC.CollectionCount(0),gc1=GC.CollectionCount(1),gc2=GC.CollectionCount(2);
   long al=GC.GetAllocatedBytesForCurrentThread(),t=Stopwatch.GetTimestamp();g.BeginObserverFrame(true,cap);long tb=Stopwatch.GetTimestamp();
   if(f==0)for(int i=0;i<N;i++)Must(g.QueueUpsert(i,gen[i],actual[i]),"initial");
   if(die)foreach(int i in resp)Must(g.QueueRemove(i,gen[i]),"remove");
   if(birth)foreach(int i in resp)Must(g.QueueUpsert(i,gen[i],actual[i]),"rebirth");
   if(f>0)foreach(int i in ids)if(live[i]&&!(birth&&special[i])){Must(g.QueuePresentationSample(in h[i],f),"sample");samples++;}
   long ts=Stopwatch.GetTimestamp();g.FlushDirty();long tf=Stopwatch.GetTimestamp();
   if(f%12==0)foreach(int i in ids)if(live[i]){var b=actual[i];var z=vel[i];long k=f/12+1;Must(g.TryCommitPresentationPlan(i,gen[i],k,f,b,z,f+12,out h[i]),"command");plan[i]=new Plan{origin=b,velocity=z,start=f,version=k};commits++;}
   var snap=g.SealObserverFrame();long tq=Stopwatch.GetTimestamp();for(int j=0;j<n;j++)ob[j].Advance(snap,inside[j],outside[j],true,true,changed,fs[j]);
   long end=Stopwatch.GetTimestamp(),alloc=GC.GetAllocatedBytesForCurrentThread()-al;gc0=GC.CollectionCount(0)-gc0;gc1=GC.CollectionCount(1)-gc1;gc2=GC.CollectionCount(2)-gc2;
   bool check=audit||f==W+K-1;ulong body=Init,view=Init,ev=Init;int liveNum=N-(life&&f>=74&&f<84?resp.Length:0);
   if(check){for(int i=0;i<N;i++){bool got=g.TryReadPrediction(i,gen[i],out var b,out var fat,out _,out _,out _);if(got!=live[i]||got&&(!Same(b.center,actual[i].center)||!Same(b.size,actual[i].size)))throw new Exception("body "+f+"/"+i);
    if(got)body=HV(HV(H(body,gen[i]),b.center),fat.center);
    var key=new ObserverEntityKey(i,gen[i]);for(int j=0;j<n;j++){bool seen=ob[j].History.IsVisible(key);if(seen!=(live[i]&&Exact(actual[i],inside[j]))||gen[i]>1&&ob[j].History.IsVisible(new ObserverEntityKey(i,gen[i]-1)))throw new Exception("oracle "+f+"/"+i+"/"+j);
     view=H(H(view,ob[j].History.GetZone(key)),seen?1:0);}}
    for(int j=0;j<n;j++)ev=H(ev,unchecked((long)EventHash(ob[j].History)));}
   if(f>=W){int ex=0,vis=0;for(int j=0;j<n;j++){ex+=ob[j].ExactBodyReads;vis+=ob[j].History.BucketMemberVisits;}
    w.WriteLine(string.Join(",",new object[]{f,cap?1:0,moving,samples,commits,snap.BodyDirtyCount,ex,vis,Ms(t,end),Ms(t,tb),Ms(tb,ts),Ms(ts,tf),Ms(tq,end),gc0,gc1,gc2,alloc,input.ToString("X16"),check?body.ToString("X16"):"NA",check?view.ToString("X16"):"NA",check?ev.ToString("X16"):"NA",g.LastBucketAdds,g.LastBucketRemoves,liveNum,die?resp.Length:birth?-resp.Length:0}));}
  }return 0;
 }
}
