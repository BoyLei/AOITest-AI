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
  var notices=new List<ZoneChange>();long noticeVersion=-1;
  w.Changed+=(o,v,changes)=>{noticeVersion=v;foreach(var c in changes)notices.Add(c);};
  w.Changed+=(o,v,changes)=>{batches++;events+=changes.Length;};
  var ob=w.RegisterObserver(new ViewSpec(new ViewRect(0,0,7.999,7.999),new ViewRect(0,0,15.999,7.999)));
  for(int i=0;i<n;i++){hs[i]=w.Create(i+1,P(i,0,true),Shape);C(hs[i]!=default,"create");}
  C(w.Tick(0)==TickStatus.Published,"initial");
  int e0=events,b0=batches;
  int next=0;
  for(int g=0;g<10;g++){
   int t=1+20*g, stop=phased?(g+1)*n/10:g==9?n:0;
   int old=next;var b=Counters(w);
   for(int i=0;i<n;i++)C(w.SetPosition(hs[i],P(i,t-1,true))==WriteStatus.Queued,"setup coordinate");
   for(;next<stop;next++){C(w.SetMotion(hs[next],plan)==WriteStatus.Queued,"plan");first[next]=t+200;}
   var status=w.Tick(t);
   C(status==(TickStatus.Published),"setup status "+status);
   for(int i=old;i<stop;i++)C(w.TryGetAppointment(hs[i],out var a)&&a.DueTick==first[i]&&a.HasProviderTicket&&a.MotionRevision==1,"initial due");
   var z=Counters(w);
   for(int i=0;i<n;i++){
    C(w.TryGetPublishedEntity(hs[i],out var st)&&st.X==P(i,t-1,true).X&&st.Z==P(i,t-1,true).Z&&st.Y==0&&st.Shape==Shape&&st.RegisteredCells.Length==1,"setup actual");
    C((st.Plan==plan)==(i<next),"setup plan");
    bool has=w.TryGetAppointment(hs[i],out var a);
    C(has==(i<next)&&(!has||a.DueTick==first[i]),"setup ticket");
   }
   C(events==e0&&batches==b0,"setup notices");
   if(!warm)Console.Error.WriteLine($"work,{t},{z[0]-b[0]},{z[1]-b[1]},{z[3]-b[3]},{z[4]-b[4]}");
   if(!warm)Console.Error.WriteLine($"setup,{t},{stop-old},{status},{w.PublishedVersion},{first[Math.Max(0,stop-1)]}");
  }
  C(next==n,"count");
  var dst=new EntityHandle[4];var cells=new CellKey[n];var prev=new long[n];
  var pos=new Position[n];var pv=new long[n];var zones=new Zone[n];
  int edge=Math.Min(n,133);
  int cam=0;bool cross=false;
  void Audit(int t,long[] before,long ticks,long alloc,long pause,int gc){
   int lost=0,scheduled=0,changed=0,late=0,live=0,plans=0,expired=0;
   long lo=long.MaxValue,hi=0;ulong digest=1,tickets=1;
   C(w.CallbackFailures.Count==0&&w.PublishFailures==0&&w.ObserverSyncFailures==0&&w.AppointmentFailures==0&&w.RejectedDue==0,"errors");
   int visible=0,preload=0,net=0;
   for(int i=0;i<n;i++){
    var h=hs[i];var p=pos[i];
    C(w.TryGetPublishedEntity(h,out var st)&&st.Entity==h&&st.X==p.X&&st.Y==p.Y&&st.Z==p.Z&&st.Shape==Shape,"pose");
    if(st.Plan==plan)plans++;
    bool expected=t<4001&&!(cross&&i==0);
    C((st.Plan==plan)==expected,"plan "+t+" "+i);
    if(t>181)C(st.PoseVersion==pv[i]+1,"poseVersion");
    pv[i]=st.PoseVersion;
    C(st.RegisteredCells.Length==1,"single");
    var k=st.RegisteredCells[0];
    int col=cross&&i==0?edge:i%133;
    if(t==181)cells[i]=k;
    C((k==cells[i]||cross&&i==0)&&k.X==col&&k.Z==i/133&&k.Layer==IndexLayer.Coarse,"key");
    var m=w.ReadPublishedCell(k,dst);
    C(m.Status==ReadStatus.Complete&&m.Written==1&&dst[0]==h&&m.Version==w.PublishedVersion,"member");
    if(cross&&i==0)C(w.ReadPublishedCell(cells[0],dst).Written==0,"old cell");
    var zone=w.GetState(ob,h);var want=i/133==0&&col==cam?Zone.Visible:i/133==0&&col==cam+1?Zone.Preload:Zone.Hidden;
    C(zone==want,"zone "+i+" "+zone+" "+want);
    if(zone==Zone.Visible)visible++;if(zone==Zone.Preload)preload++;
    if(t>181&&zones[i]!=zone){net++;C(notices.Contains(new ZoneChange(h,zones[i],zone)),"missing notice");}
    zones[i]=zone;
    digest=MixCell(Mix(Mix(Mix(Mix(Mix(Mix(digest,h.Slot),h.Generation),st.PoseVersion),(int)zone),BitConverter.DoubleToInt64Bits(st.X)),col),k);
    bool has=w.TryGetAppointment(h,out var a);
    C(has==expected,"appointment "+t+" "+i);
    if(prev[i]==t){scheduled++;seen[i]++;if(t>381+(seen[i]-1)*200)late++;}
    if(has){
     C(a.DueTick==Math.Min(4001,first[i]+seen[i]*200),"phase "+t+" "+i);
     if(prev[i]>t)C(rev[i]==a.AppointmentRevision,"premature");
     C(a.Entity==h&&a.DueTick>t&&a.DueTick<=4001&&a.HasProviderTicket&&a.MotionRevision==1,"ticket");
     if(prev[i]>0&&rev[i]!=a.AppointmentRevision)changed++;
     if(prev[i]==t)C(a.AppointmentRevision>rev[i],"revision");
     live++;lo=Math.Min(lo,a.DueTick);hi=Math.Max(hi,a.DueTick);
     prev[i]=a.DueTick;rev[i]=a.AppointmentRevision;
     tickets=Mix(Mix(tickets,prev[i]),rev[i]);
    }else{if(prev[i]>0){lost++;if(t>=prev[i])expired++;}prev[i]=0;}
    if(!warm&&(n==16||i<3))Console.Error.WriteLine($"row,{t},{i},{pv[i]},{st.Plan==plan},{prev[i]},{rev[i]},{seen[i]},{zone}");
   }
   var r=w.GetVisible(ob,dst);C(r.Status==ReadStatus.Complete&&r.Written==visible&&r.Version==w.PublishedVersion,"visible");
   for(int j=0;j<visible;j++)C(zones[Array.IndexOf(hs,dst[j])]==Zone.Visible,"visible id");
   r=w.GetPreload(ob,dst);C(r.Status==ReadStatus.Complete&&r.Written==preload&&r.Version==w.PublishedVersion,"preload");
   for(int j=0;j<preload;j++)C(zones[Array.IndexOf(hs,dst[j])]==Zone.Preload,"preload id");
   if(t>181)C(net==notices.Count&&(net==0||noticeVersion==w.PublishedVersion),"events");
   foreach(var c in notices)if(!warm)Console.Error.WriteLine($"event,{t},{c.Entity.Slot},{c.Old},{c.New}");
   C(late==0,"late");
   if(t==4001)C(live==0,"terminal");
   var z=Counters(w);
   if(!warm)Console.WriteLine($"{t},{w.PublishedVersion},{ticks},{alloc},{pause},{gc},{digest:X},{tickets:X},{plans},{live},{(live>0?lo:0)},{hi},{scheduled},{changed},{lost},{expired},{late},{net},{z[0]-before[0]},{z[1]-before[1]},{z[3]-before[3]},{z[4]-before[4]},{z[5]-before[5]},{seen.Min()},{seen.Max()}");
  }
  for(int i=0;i<n;i++)pos[i]=P(i,180,true);
  Audit(181,Counters(w),0,0,0,0);
  for(int t=201;t<=(extend?4001:981);t+=20){
   notices.Clear();
   if(mirror&&t==401){cam=edge-1;C(w.UpdateObserver(ob,new ViewSpec(new ViewRect(8*cam,0,8*cam+7.999,7.999),new ViewRect(8*cam,0,8*cam+15.999,7.999)))==WriteStatus.Queued,"camera");}
   if(mirror&&t==421)cross=true;
   if(mirror&&t==441){cam=edge;C(w.UpdateObserver(ob,new ViewSpec(new ViewRect(8*cam,0,8*cam+7.999,7.999),new ViewRect(8*cam,0,8*cam+15.999,7.999)))==WriteStatus.Queued,"camera2");}
   for(int i=0;i<n;i++)pos[i]=cross&&i==0?new Position(8*edge+4+.125*((t-1)/1000.0),0,4):P(i,t-1,true);
   var before=Counters(w);var gc=GC.CollectionCount(0);
   long pause=GC.GetTotalPauseDuration().Ticks,al=GC.GetAllocatedBytesForCurrentThread();
   long start=Stopwatch.GetTimestamp();
   for(int i=0;i<n;i++)C(w.SetPosition(hs[i],pos[i])==WriteStatus.Queued,"set");
   var status=w.Tick(t);long end=Stopwatch.GetTimestamp();
   long alloc=GC.GetAllocatedBytesForCurrentThread()-al;
   C(status==TickStatus.Published,"publish");
   Audit(t,before,end-start,alloc,GC.GetTotalPauseDuration().Ticks-pause,GC.CollectionCount(0)-gc);
  }
 }
 static bool mirror;
 static void Main(string[] a){
  mirror=a[2].Contains("mirror");int n=int.Parse(a[0]);bool ph=a[1]=="B";
  Console.Error.WriteLine($"pid,{Environment.ProcessId},{Stopwatch.Frequency}");
  if(a[2].StartsWith("timed"))Trial(n,ph,true,false);
  Console.WriteLine("tick,version,ticks,alloc,pause,gc,hash,ticket,plans,live,lo,hi,scheduled,changed,lost,expired,late,events,due,check,pose,cert,rebuild,minSeen,maxSeen");
  Trial(n,ph,false,a[2].StartsWith("audit"));
  foreach(var asm in AppDomain.CurrentDomain.GetAssemblies().Where(x=>x.GetName().Name.StartsWith("WorldSpatial.")))
   Console.Error.WriteLine($"dll,{asm.Location},{asm.ManifestModule.ModuleVersionId},{Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(asm.Location)))}");
 }
}
