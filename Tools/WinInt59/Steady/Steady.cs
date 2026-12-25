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
  for(int f=1;f<=80;f++){
   int err=0; var next=new MotionPlan(new Position(f%2==1?-1:1,0,0),200,f+1,MotionTrust.GuaranteedLinear);
   double dx=mode==0?f*.001:f%2*.001;
   long al=GC.GetAllocatedBytesForCurrentThread(),t=Stopwatch.GetTimestamp();
   for(int i=0;i<count;i++){
    if(w.SetPosition(handles[i],Pos(i,dx))!=WriteStatus.Queued)err++;
    if(mode!=0 && w.SetMotion(handles[i],next)!=WriteStatus.Queued)err++;
   }
   long t1=Stopwatch.GetTimestamp();var status=w.Tick(f);long end=Stopwatch.GetTimestamp(),alloc=GC.GetAllocatedBytesForCurrentThread()-al;
   Check(err==0 && status==TickStatus.Published);
   int reuse=0;ulong digest=1;
   for(int i=0;i<count;i++){
    Check(w.TryGetPublishedEntity(handles[i],out var st)&&st.X==Pos(i,dx).X&&st.Plan==(mode==0?plan:next));
    Check(w.TryGetAppointment(handles[i],out var a)&&a.MotionRevision==st.Plan.Revision);
    if(a.AppointmentRevision==old[i]&&a.Ticket==rev[i].Ticket&&a.DueTick==rev[i].DueTick)reuse++;
    digest=unchecked(digest*31+(ulong)BitConverter.DoubleToInt64Bits(st.X)+(ulong)st.PoseVersion+(ulong)st.Plan.Revision);
   }
   Console.WriteLine($"{f},{mode},{count},{t1-t},{end-t1},{end-t},{alloc},{reuse},{digest},{w.PublishedVersion}");
  }
 }
 static void Main(){
  Console.WriteLine("frame,mode,count,input,tick,total,alloc,reuse,digest,version");
  Run(0,0,17625);Run(1,1,17625);
  Console.Error.WriteLine(Process.GetCurrentProcess().PeakWorkingSet64);
 }
}