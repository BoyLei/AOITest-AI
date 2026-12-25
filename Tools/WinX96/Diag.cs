using System;
using System.Linq;
using System.IO;
using System.Collections.Generic;
using System.Diagnostics;
using System.Reflection;
using System.Runtime.Loader;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using WorldSpatial.V1.Contracts;
using WorldSpatial.V1.Ports;
using WorldSpatial.V1.Deadline;
using WorldSpatial.V1.Integration.Deadline;
using WorldSpatial.V1.Integration.PublicFacade;

static class ColdWindow {
 static readonly ShapeConfig Shape=new(ShapeKind.Box,default,new Position(1,1,1),0,0);
 static DeadlineHostOptions Options(int h,int n)=>new(){PredictionEnabled=true,Capacity=n+16,CellWidth=8,SafetyMargin=.25,Layer=IndexLayer.Coarse,TicksPerSecond=1000,PredictionLimitTicks=h,FishSpokes=256,FineCellLimit=64,CoarseCellLimit=16,CoarseRatio=2,StartTick=0,VisibleTicks=h,PreloadTicks=h==200?300:500,ExternalTicks=500};
 static void C(bool b,string why){if(!b)throw new Exception(why);}
 static Position P(int i,int t,bool linear)=>new(8*(i%133)+4+(linear?0.125*(t/1000.0):0),0,8*(i/133)+4);
 static long[] Counters(PublicAoiWorld w)=>new[]{w.ProcessedDueCount,w.RecheckCount,w.BoundaryPredictionCount,w.PoseOnlySampleCount,w.IssuedCertificateCount,w.RebuildCount,w.ExpansionCount,w.RegistrationScalarCount,w.BodyBuildCount,w.RejectedDue,w.AppointmentFailures,w.ObserverSyncFailures,w.PublishFailures};
 static string Id(EntityHandle e)=>$"{e.Owner.WorldId}:{e.Owner.SessionId}:{e.Slot}:{e.Generation}";
 static ulong Mix(ulong h,long x)=>unchecked((h^(ulong)x)*1099511628211UL);
 static ulong MixCell(ulong h,CellKey k)=>Mix(Mix(Mix(h,(int)k.Layer),k.X),k.Z);
 static string Ms(long x)=>((double)x*1000/Stopwatch.Frequency).ToString("F9",System.Globalization.CultureInfo.InvariantCulture);

 static void Trial(int n,bool phased,bool warm,bool extend){
  using var w=new PublicAoiWorld(new WorldSession(881,42),DeadlineProviderKind.FishMMO,Options(200,n));
  var hs=new EntityHandle[n];var first=new long[n];var seen=new int[n];var rev=new long[n];
  var plan=new MotionPlan(new Position(.125,0,0),4001,1,MotionTrust.GuaranteedLinear);
  int events=0,batches=0;
  w.Changed+=(o,v,changes)=>{batches++;events+=changes.Length;};
  var ob=w.RegisterObserver(new ViewSpec(new ViewRect(0,0,7.999,7.999),new ViewRect(0,0,15.999,7.999)));
  for(int i=0;i<n;i++){hs[i]=w.Create(i+1,P(i,0,true),Shape);C(hs[i]!=default,"create");}
  C(w.Tick(0)==TickStatus.Published,"initial");
  int e0=events,b0=batches;
  int next=0;
  for(int g=0;g<10;g++){
   int t=1+20*g, stop=phased?(g+1)*n/10:g==9?n:0;
   int old=next;
   for(;next<stop;next++){C(w.SetMotion(hs[next],plan)==WriteStatus.Queued,"plan");first[next]=t+200;}
   var status=w.Tick(t);
   C(status==(old==stop?TickStatus.Unchanged:TickStatus.Published),"setup status "+status);
   for(int i=old;i<stop;i++)C(w.TryGetAppointment(hs[i],out var a)&&a.DueTick==first[i]&&a.HasProviderTicket&&a.MotionRevision==1,"initial due");
   if(!warm)Console.Error.WriteLine($"setup,{t},{stop-old},{status},{w.PublishedVersion},{first[Math.Max(0,stop-1)]}");
  }
  C(next==n,"count");
  var dst=new EntityHandle[4];var cells=new CellKey[n];var prev=new long[n];
  ulong Audit(int t,out ulong tickets){
   C(events==e0&&batches==b0&&w.CallbackFailures.Count==0&&w.PublishFailures==0&&w.ObserverSyncFailures==0&&w.AppointmentFailures==0&&w.RejectedDue==0,"event");
   var r=w.GetVisible(ob,dst);C(r.Status==ReadStatus.Complete&&r.Written==1&&dst[0]==hs[0]&&r.Version==w.PublishedVersion,"visible");
   r=w.GetPreload(ob,dst);C(r.Status==ReadStatus.Complete&&r.Written==1&&dst[0]==hs[1]&&r.Version==w.PublishedVersion,"preload");
   ulong digest=1;tickets=1;
   for(int i=0;i<n;i++){
    var h=hs[i];var p=P(i,0,true);
    C(w.TryGetPublishedEntity(h,out var st)&&st.Entity==h&&st.X==p.X&&st.Y==p.Y&&st.Z==p.Z&&st.Shape==Shape&&st.Plan==plan,"pose");
    C(st.RegisteredCells.Length==1,"single");
    var k=st.RegisteredCells[0];
    if(t==181)cells[i]=k;
    C(k==cells[i]&&k.X==i%133&&k.Z==i/133&&k.Layer==IndexLayer.Coarse,"key");
    var m=w.ReadPublishedCell(k,dst);
    C(m.Status==ReadStatus.Complete&&m.Written==1&&dst[0]==h&&m.Version==w.PublishedVersion,"member");
    var zone=w.GetState(ob,h);C(zone==(i==0?Zone.Visible:i==1?Zone.Preload:Zone.Hidden),"zone");
    digest=MixCell(Mix(Mix(Mix(Mix(digest,h.Slot),h.Generation),st.PoseVersion),(int)zone),k);
    bool has=w.TryGetAppointment(h,out var a);
    if(t==4001){C(!has,"terminal");continue;}
    long due=Math.Min(first[i]+seen[i]*200,4001);
    C(has&&a.Entity==h&&a.DueTick==due&&a.MotionRevision==1&&a.HasProviderTicket,"ticket");
    if(prev[i]>0)C(prev[i]==t?a.AppointmentRevision>rev[i]:a.AppointmentRevision==rev[i],"revision");
    prev[i]=a.DueTick;rev[i]=a.AppointmentRevision;
    tickets=Mix(Mix(tickets,due),a.AppointmentRevision);
   }
   return digest;
  }
  var initial=Audit(181,out var initTickets);
  if(!warm)Console.Error.WriteLine($"ready,{initial:X},{initTickets:X},{w.PublishedVersion},{e0},{b0}");
  long total=0;
  for(int t=201;t<=(extend?4001:981);t+=20){
   int expected=0;
   for(int i=0;i<n;i++)if(prev[i]==t){C(t<=381+seen[i]*200,"later");seen[i]++;expected++;}
   long due0=w.ProcessedDueCount,rc=w.RecheckCount,ver=w.PublishedVersion,rb=w.RebuildCount;
   long gc=GC.GetTotalPauseDuration().Ticks,al=GC.GetAllocatedBytesForCurrentThread();
   Cpu94.Begin();long j=System.Runtime.JitInfo.GetCompilationTime(true).Ticks,cy=Cpu94.Cycles();long start=Stopwatch.GetTimestamp();var status=w.Tick(t);long end=Stopwatch.GetTimestamp();
   cy=Cpu94.Cycles()-cy;j=System.Runtime.JitInfo.GetCompilationTime(true).Ticks-j;var (sw,bits,cpu)=Cpu94.End();long alloc=GC.GetAllocatedBytesForCurrentThread()-al,pause=GC.GetTotalPauseDuration().Ticks-gc;
   long due=w.ProcessedDueCount-due0,check=w.RecheckCount-rc;
   C(due==expected&&check==expected&&w.RebuildCount==rb,"work "+t+" "+due+" "+check+" "+expected);
   C(status==(due>0?TickStatus.Published:TickStatus.Unchanged),"status "+status);
   total+=due;
   var hash=Audit(t,out var ticket);
   if(!warm)Console.WriteLine($"{t},{due},{check},{ver},{w.PublishedVersion},{end-start},{alloc},{pause},{hash:X},{ticket:X},{events-e0},{batches-b0},{start},{Stopwatch.Frequency},{Cpu94.GetCurrentThreadId()},{j},{cy},{sw},{bits},{cpu}");
   if(t==981)C(total==4*n&&seen.All(x=>x==4),"four");
   if(t==4001)C(due==n&&seen.All(x=>x==20),"common expiry");
  }
 }
 static void Main(string[] a){
  int n=int.Parse(a[0]);bool ph=a[1]=="B";
  if(a[2]=="timed")Trial(n,ph,true,false);
  Console.WriteLine("tick,due,check,version0,version,ticks,alloc,pause,hash,ticket,events,batches,qpc,hz,tid,jit,cycles,switches,waitbits,cpu100ns");
  Trial(n,ph,false,a[2]=="audit");
 }
}

static class Cpu94 {
 [System.Runtime.InteropServices.DllImport("kernel32")]static extern uint EnableThreadProfiling(IntPtr thread,uint flags,ulong mask,out IntPtr h);
 [System.Runtime.InteropServices.DllImport("kernel32")]static extern uint ReadThreadProfilingData(IntPtr h,uint flags,IntPtr buffer);
 [System.Runtime.InteropServices.DllImport("kernel32")]static extern uint DisableThreadProfiling(IntPtr h);
 [System.Runtime.InteropServices.DllImport("kernel32")]public static extern int GetCurrentThreadId();
 [System.Runtime.InteropServices.DllImport("kernel32")]static extern bool GetThreadTimes(IntPtr h,out long cr,out long ex,out long k,out long u);
 [System.Runtime.InteropServices.DllImport("kernel32")]static extern bool QueryThreadCycleTime(IntPtr h,out long c);
 public static long Cycles(){if(!QueryThreadCycleTime(new IntPtr(-2),out var c))throw new Exception();return c;}
 static readonly IntPtr b=System.Runtime.InteropServices.Marshal.AllocHGlobal(288);
 static IntPtr handle;
 static long start;
 static long Cpu(){if(!GetThreadTimes(new IntPtr(-2),out _,out _,out var k,out var u))throw new Exception();return k+u;}
 public static void Begin(){System.Runtime.InteropServices.Marshal.WriteInt16(b,288);System.Runtime.InteropServices.Marshal.WriteByte(b,2,1);if(EnableThreadProfiling(new IntPtr(-2),1,0,out handle)!=0)throw new Exception();start=Cpu();}
 public static (int,long,long) End(){
 if(ReadThreadProfilingData(handle,1,b)!=0||DisableThreadProfiling(handle)!=0)throw new Exception();
 return (System.Runtime.InteropServices.Marshal.ReadInt32(b,4),System.Runtime.InteropServices.Marshal.ReadInt64(b,8),Cpu()-start);
 }
}
