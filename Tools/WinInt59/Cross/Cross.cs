using System;
using System.Diagnostics;
using WorldSpatial.V1.Contracts;
using WorldSpatial.V1.Deadline;
using WorldSpatial.V1.Deadline.EntityDue;
using WorldSpatial.V1.Integration.Deadline;
using WorldSpatial.V1.Integration.PublicFacade;
class Turn {
 static void Check(bool b){if(!b)throw new Exception("business check");}
 static void Run(int round,int mode,int count){
  const int N=17625; double speed=mode==2?20:1;
  using var w=new PublicAoiWorld(new WorldSession(720010+round+20*mode,17),DeadlineProviderKind.FishMMO,new DeadlineHostOptions{Capacity=18000,CellWidth=8,PredictionEnabled=true});
  var handles=new EntityHandle[N+64];var shape=new ShapeConfig(ShapeKind.Box,default,new Position(1,1,1),0,0);
  Position Pos(int i,double dx)=>new Position((mode!=2 && i%5==0?0.125:2.0)+8*(i%133)+dx,0,4+8*(i/133));
  for(int i=0;i<handles.Length;i++)Check((handles[i]=w.Create(50000+i,Pos(i,0),shape))!=default);
  var plan=new MotionPlan(new Position(speed,0,0),200,1,MotionTrust.GuaranteedLinear);
  for(int i=0;i<N;i++)Check(w.SetMotion(handles[i],plan)==WriteStatus.Queued);
  Check(w.Tick(0)==TickStatus.Published);
  var old=new long[N];var min=new double[N];var startCell=new int[N];var rev=new EntityAppointment[N];int cert=0;
  for(int i=0;i<N;i++){
   Check(w.TryGetPublishedEntity(handles[i],out var state));
   if(state.HasCertificate)cert++;
   Check(w.TryGetAppointment(handles[i],out var ap));old[i]=ap.AppointmentRevision;rev[i]=ap;
   min[i]=state.FatBounds.MinX;startCell[i]=state.RegisteredCells.Length;
  }
  int err=0;
  var turn=new MotionPlan(new Position(-speed,0,0),200,2,MotionTrust.GuaranteedLinear);
  long al=GC.GetAllocatedBytesForCurrentThread(),t=Stopwatch.GetTimestamp();
  for(int i=0;i<count;i++){
   if(w.SetPosition(handles[i],Pos(i,speed*.04))!=WriteStatus.Queued)err++;
   if(mode!=0 && w.SetMotion(handles[i],turn)!=WriteStatus.Queued)err++;
  }
  long t1=Stopwatch.GetTimestamp();
  long ia=GC.GetAllocatedBytesForCurrentThread()-al; var status=w.Tick(40);
  long end=Stopwatch.GetTimestamp(),alloc=GC.GetAllocatedBytesForCurrentThread()-al;
  Check(err==0 && status==TickStatus.Published);
  int reuse=0,outside=0,actual=0,cell=0,d200=0,multi=0;ulong digest=1;
  for(int i=0;i<count;i++){
   Check(w.TryGetPublishedEntity(handles[i],out var st));
   Check(st.X==Pos(i,speed*.04).X && st.Plan==(mode==0?plan:turn));
   Check(w.TryGetAppointment(handles[i],out var a)&&a.MotionRevision==st.Plan.Revision);
   if(a.AppointmentRevision==old[i]){Check(a.Ticket==rev[i].Ticket && a.DueTick==rev[i].DueTick);reuse++;}
   if(a.DueTick==200)d200++;
   if(st.TightBounds.MinX-speed*.16<min[i] && mode!=0)outside++;
   if(startCell[i]>1)multi++;
   digest=unchecked(digest*31+(ulong)BitConverter.DoubleToInt64Bits(st.X)+(ulong)st.PoseVersion+(ulong)st.Plan.Revision);
  }
  long before=w.ProcessedDueCount;
  w.Tick(60);long early=w.ProcessedDueCount-before;
  long tin=t1-t,ttick=end-t1,tall=end-t,ta=alloc;
  long pose=w.PoseOnlySampleCount, j=System.Runtime.JitInfo.GetCompilationTime(true).Ticks,g=GC.GetTotalPauseDuration().Ticks;
  al=GC.GetAllocatedBytesForCurrentThread(); t=Stopwatch.GetTimestamp();
  for(int i=0;i<count;i++)Check(w.SetPosition(handles[i],Pos(i,speed*.04+(mode==0?speed:-speed)*.12))==WriteStatus.Queued);
  t1=Stopwatch.GetTimestamp(); status=w.Tick(160);end=Stopwatch.GetTimestamp();
  alloc=GC.GetAllocatedBytesForCurrentThread()-al;
  g=GC.GetTotalPauseDuration().Ticks-g;j=System.Runtime.JitInfo.GetCompilationTime(true).Ticks-j;
  pose=w.PoseOnlySampleCount-pose;Check(status==TickStatus.Published);
  for(int i=0;i<count;i++){
   Check(w.TryGetPublishedEntity(handles[i],out var st));
   Check(st.X==Pos(i,speed*.04+(mode==0?speed:-speed)*.12).X);
   if(st.TightBounds.MinX<min[i])actual++;
   if(st.RegisteredCells.Length!=startCell[i])cell++;
   digest=unchecked(digest*31+(ulong)BitConverter.DoubleToInt64Bits(st.X)+(ulong)st.RegisteredCells.Length);
  }
  long mid=w.ProcessedDueCount-before-early;
  long pre=w.ProcessedDueCount;w.Tick(200);long due=w.ProcessedDueCount-pre;
  long post=w.ProcessedDueCount;w.Tick(201);Check(w.ProcessedDueCount==post);
  Console.WriteLine($"{round},{mode},{count},{t1-t},{end-t1},{end-t},{alloc},{cert},{reuse},{outside},{actual},{cell},{multi},{d200},{early},{mid},{due},{digest},{w.PublishedVersion},{pose},{j},{g},{tin},{ttick},{tall},{ta},{System.Runtime.CompilerServices.Unsafe.SizeOf<WorldSpatial.V1.MovementInput.EntitySnapshot>()},{Stopwatch.Frequency},{ia}");
 }
 static void Main(string[] args){
  Console.WriteLine("round,mode,count,input,tick,total,alloc,cert,reuse,outside,actual,cell,multi,d200,early,mid,due,digest,version,pose,j,g,tin,ttick,tall,ta,size,hz,ia");
  for(int r=0;r<int.Parse(args[0]);r++){Run(r,2,17625);} Console.Error.WriteLine("rss,"+Process.GetCurrentProcess().PeakWorkingSet64);
 }
}
