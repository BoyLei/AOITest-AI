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
 static void Snapshot(PublicAoiWorld w,EntityHandle[] hs,CellKey[][] baseCells,int tick,int posTick,bool linear,bool audit, int horizon, bool allRows, out ulong h,out ulong a,out long min,out long max,out long revSum,out int tickets){
  h=14695981039346656037UL;a=h;min=long.MaxValue;max=-1;revSum=0;tickets=0;
  var dst=new EntityHandle[8];
  // All rows in separate correctness process. Measured processes sample start/end only.
  int step=allRows?1:Math.Max(1,hs.Length-1);
  for(int i=0;i<hs.Length;i+=step){
   var e=hs[i];C(w.TryGetPublishedEntity(e,out var s),"missing "+i);
   var p=P(i,posTick,linear);C(s.Entity==e&&s.X==p.X&&s.Y==p.Y&&s.Z==p.Z&&s.Shape==Shape,"pose "+i+" tick "+tick+" "+s.X+" "+p.X);
   C(s.RegisteredCells.Length>0,"empty registration");
   if(baseCells[i]==null)baseCells[i]=(CellKey[])s.RegisteredCells.Clone();
   C(baseCells[i].SequenceEqual(s.RegisteredCells),"grid differs "+i);
   h=Mix(Mix(Mix(h,BitConverter.DoubleToInt64Bits(s.X)),BitConverter.DoubleToInt64Bits(s.Y)),BitConverter.DoubleToInt64Bits(s.Z));
   h=Mix(h,s.Entity.Slot);h=Mix(h,s.Entity.Generation);h=Mix(h,s.PoseVersion);
   foreach(var k in s.RegisteredCells){
    h=MixCell(h,k);
    if(audit){var r=w.ReadPublishedCell(k,dst);C(r.Status==ReadStatus.Complete&&r.Version==w.PublishedVersion&&r.Written==1&&dst[0]==e,"cell "+k+" member "+i);}
   }
   if(w.TryGetAppointment(e,out var t)){
    C(t.Entity==e&&t.DueTick>tick&&t.HasProviderTicket,"invalid ticket");
    tickets++;min=Math.Min(min,t.DueTick);max=Math.Max(max,t.DueTick);revSum+=t.AppointmentRevision;
    a=Mix(Mix(Mix(Mix(a,t.DueTick),t.AppointmentRevision),t.MotionRevision),s.ReservationRevision);
   } else a=Mix(Mix(a,-1),s.ReservationRevision);
  }
 }
 static void Trial(int horizon,int n,bool linear,bool silent,bool audit,bool emit,int trial){
  using var w=new PublicAoiWorld(new WorldSession(881,42),DeadlineProviderKind.FishMMO,Options(horizon,n));
  var hs=new EntityHandle[n];var baseCells=new CellKey[n][];
  for(int i=0;i<n;i++){hs[i]=w.Create(i+1,P(i,0,linear),Shape);C(hs[i]!=default,"create");}
  C(w.Tick(0)==TickStatus.Published,"create tick");
  // Exact planned velocity is known; all positions remain centered in the same independent 8m coarse cell.
  for(int i=0;i<n;i++)C(w.SetMotion(hs[i],new MotionPlan(new Position(linear?0.125:0,0,0),4001,1,MotionTrust.GuaranteedLinear))==WriteStatus.Queued,"plan");
  C(w.Tick(1)==TickStatus.Published,"plan tick");
  Snapshot(w,hs,baseCells,1,0,linear,audit,horizon,audit,out var ph,out var th,out var mn,out var mx,out var rs,out var tickets);
  C(tickets>0&&mn==horizon+1&&mx==horizon+1,"initial public ticket not requested actual "+mn+"/"+mx+" expected "+(horizon+1));
  if(emit) Console.WriteLine($"START,{horizon},{n},{linear},{silent},{audit},{trial},{w.ProviderId},{w.PublishedVersion},{ph:X16},{th:X16},{mn},{mx},{rs},{tickets}");
  var rows=new List<string>(40);int last=0;
  for(int t=50;t<=2000;t+=50){
   int at=t+1;bool writes=!silent; // two separate controls: every sample vs no new samples after plan
   var before=Counters(w);long ver=w.PublishedVersion;int g0=GC.CollectionCount(0)+GC.CollectionCount(1)+GC.CollectionCount(2);
   long ab=GC.GetAllocatedBytesForCurrentThread(),a=Stopwatch.GetTimestamp();
   if(writes){for(int i=0;i<n;i++)C(w.SetPosition(hs[i],P(i,t,linear))==WriteStatus.Queued,"write");last=t;}
   long b=Stopwatch.GetTimestamp();var stat=w.Tick(at);long c=Stopwatch.GetTimestamp(),ae=GC.GetAllocatedBytesForCurrentThread();
   var after=Counters(w);var d=after.Zip(before,(x,y)=>x-y).ToArray();
   int gc=GC.CollectionCount(0)+GC.CollectionCount(1)+GC.CollectionCount(2)-g0;
   C(w.NowTick==at && w.ObserverCount==0&&d[10]==0&&d[11]==0&&d[12]==0,"status "+at);
   C(!writes||stat==TickStatus.Published,"write not published");
   if(audit||t==2000) Snapshot(w,hs,baseCells,at,last,linear,audit||t==2000,horizon,true,out ph,out th,out mn,out mx,out rs,out tickets);
   else {ph=th=0;mn=mx=rs=-1;tickets=-1;}
   rows.Add($"{trial},{at},{last},{(writes?n:0)},{stat},{ver},{w.PublishedVersion},{Ms(b-a)},{Ms(c-b)},{Ms(c-a)},{ae-ab},{gc},{string.Join(',',d)},{ph:X16},{th:X16},{mn},{mx},{rs},{tickets}");
  }
  if(emit){Console.WriteLine("trial,tick,last_position_tick,writes,status,version_before,version_after,write_ms,tick_ms,total_ms,alloc_B,gc,processed_due,recheck,prediction,pose_only,issued,rebuild,expansion,registration,body,rejected,appointment_fail,observer_fail,publish_fail,pose_grid_hash,ticket_hash,min_due,max_due,revision_sum,active_tickets");foreach(string row in rows)Console.WriteLine(row);}
 }
 static ViewSpec V(int x)=>new(new ViewRect(x,0,x+7.999,7.999),new ViewRect(x,0,x+7.999,7.999));
 static void Negative(int h){
   using var w=new PublicAoiWorld(new WorldSession(992,4),DeadlineProviderKind.FishMMO,Options(h,64));
   var e=w.Create(1,new Position(20,0,4),Shape);var o=w.RegisterObserver(V(0));C(w.Tick(0)==TickStatus.Published&&w.GetState(o,e)==Zone.Hidden,"initial hidden");
   C(w.SetMotion(e,new MotionPlan(new Position(0.125,0,0),4001,1,MotionTrust.GuaranteedLinear))==WriteStatus.Queued&&w.Tick(1)==TickStatus.Published,"plan");
   C(w.TryGetAppointment(e,out var t0)&&t0.DueTick==h+1,"counter initial due");
   var evt=new List<ZoneChange>();w.Changed+=(h,v,changes)=>{foreach(var x in changes)evt.Add(x);};
   C(w.UpdateObserver(o,V(16))==WriteStatus.Queued&&w.Tick(100)==TickStatus.Published&&w.GetState(o,e)==Zone.Visible,"moving observer no immediate visible");
   C(evt.Count==1&&evt[0].Entity==e,"observer notification wrong");var vis=new EntityHandle[4];var r=w.GetVisible(o,vis);C(r.Status==ReadStatus.Complete&&r.Written==1&&vis[0]==e,"public visible list");
   Console.WriteLine($"NEGATIVE,{h},before_due={t0.DueTick},visible_tick={w.NowTick},events={evt.Count},version={w.PublishedVersion}");
 }
 static void Main(string[] args){
  int h=int.Parse(args[0]),n=int.Parse(args[1]);bool linear=true,silent=args[2]=="silent",audit=args[3]=="audit";
  if(args[3]=="negative"){Negative(h);return;}
  if(audit){Trial(h,n,linear,silent,true,true,0);}else{Trial(h,n,linear,silent,false,false,-1);Trial(h,n,linear,silent,false,true,1);}
  foreach(var asm in AppDomain.CurrentDomain.GetAssemblies().Where(x=>x.GetName().Name!.StartsWith("WorldSpatial.")).OrderBy(x=>x.GetName().Name)){
   var p=asm.Location;Console.Error.WriteLine($"BIND,{asm.GetName().Name},{AssemblyLoadContext.GetLoadContext(asm)?.Name},{asm.ManifestModule.ModuleVersionId},{Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(p))).ToLowerInvariant()},{p}");
  }
 }
}
