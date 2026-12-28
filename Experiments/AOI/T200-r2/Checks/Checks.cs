using System;
using System.Collections.Generic;
using AOITest;
using UnityEngine;

static class Checks {
 static int n;
 static void C(bool x,string m){n++;if(!x)throw new Exception(m);}
 static Vector3 V(float x,float y=0,float z=0)=>new Vector3(x,y,z);
 static Bounds B(float x,float y=0,float z=0,float s=1)=>new Bounds(V(x,y,z),V(s,s,s));
 static IncrementalLooseGridCandidate G(float m=1,PredictionStrategy mode=PredictionStrategy.DirectionalDualBounds)=>new IncrementalLooseGridCandidate(fatMargin:m,predictionStrategy:mode);
 static IncrementalLooseGridCandidate.DualBoundsSnapshot Rd(IncrementalLooseGridCandidate g){C(g.TryReadDualBounds(0,1,out var p),"read");return p;}
 static void Pub(IncrementalLooseGridCandidate g,Bounds b,Vector3 v,int tick,long generation=1,PredictionInvalidation flags=PredictionInvalidation.None,int authority=-1,int version=-1){
  C(g.QueueMotionUpsert(0,generation,b,v,tick,version<0?tick+1:version,flags,tick*3,authority<0?tick+1:authority),"accept real");g.FlushDirty();
 }
 static void Geo(){
  foreach(var v in new[]{V(5),V(-5,2,-3),V(0),V(0,-1,2),V(1e-5f)}){
   var g=G();var o=B(0);Pub(g,o,v,0);var p=Rd(g);
   C(p.Active&&p.SeedTick==0&&p.DueTick==4&&p.PlanVersion==1,"plan active");
   var end=o;end.center=o.center+v*.2f;
   C(p.PredictionMin.Equals(V(Math.Min(o.min.x,end.min.x),Math.Min(o.min.y,end.min.y),Math.Min(o.min.z,end.min.z))),"world min");
   C(p.PredictionMax.Equals(V(Math.Max(o.max.x,end.max.x),Math.Max(o.max.y,end.max.y),Math.Max(o.max.z,end.max.z))),"world max");
   C(p.SourceBody.center.Equals(o.center)&&p.FormalFat.center.Equals(o.center),"source");
  }
  foreach(float x in new[]{1e17f,-1e17f,1e30f,-1e30f}){
   var g=G();Pub(g,B(x),V(2),0);var p=Rd(g);
   C(p.Active&&p.PredictionMin.x<=p.Body.min.x&&p.PredictionMax.x>=p.Body.max.x,"extreme");
  }
 }
 static void Window(){
  var g=G();var v=V(1);Pub(g,B(0),v,0);var p=Rd(g);long r=g.TotalSpatialReindexes;
  for(int t=1;t<=3;t++){Pub(g,B(t*.05f),v,t);var q=Rd(g);C(q.PlanVersion==p.PlanVersion&&q.PredictionMin.Equals(p.PredictionMin)&&q.DueTick==4,"stable");}
  C(g.TotalDualPlanHits==3&&g.TotalDualPlanMisses==0&&g.TotalSpatialReindexes==r,"hit/no register");
  g.AdvanceDualClock(4);C(!Rd(g).Active&&g.TotalDualPlanBuilds==1,"expiry without source");
  Pub(g,B(.2f),v,4);var a=Rd(g);C(a.SeedTick==4&&a.DueTick==8&&a.PlanVersion==2&&a.SourceBody.center.x==.2f&&g.TotalSpatialReindexes==r,"real renew");
  Pub(g,B(.9f),v,10);C(!Rd(g).Active,"jump lacks trust; old plan unavailable");Pub(g,B(.95f),v,11);C(Rd(g).SeedTick==11,"trusted post-jump actual can renew");
 }
 static void Four(){
  foreach(var k in new[]{(0.2f,5f,true,true),(0.3f,0f,false,true),(1.2f,10f,true,false),(1.2f,0f,false,false)}){
   var g=G();Pub(g,B(0),V(k.Item2),0);var p=Rd(g);var count=g.TotalSpatialReindexes;
   Pub(g,B(k.Item1),V(k.Item2),1);
   var q=Rd(g);C((g.TotalDualPlanHits==1)==k.Item3&&(g.TotalDualPlanMisses==1)==!k.Item3,"P membership");
   C((g.TotalSpatialReindexes==count)==k.Item4,"A independent");C(q.Body.center.x==k.Item1,"publish true");
   if(!k.Item4)C(q.FormalFat.center.x==k.Item1,"real fat not target");
  }
 }
 static void Safety(){
  var g=G();Pub(g,B(0),V(5),0);
  long before=g.TotalPublishedFinalBodyCount;
  bool threw=false;try{g.QueueMotionUpsert(0,1,B(float.NaN),V(0),1,2);}catch(ArgumentException){threw=true;}C(threw,"NaN");
  g.FlushDirty();C(g.TotalPublishedFinalBodyCount==before,"no invalid publication");
  C(!g.QueueMotionUpsert(0,1,B(0),V(5),0,1),"direct stale");g.FlushDirty();C(g.TotalPublishedFinalBodyCount==before,"rejected direct did not republish");
  g.BeginObserverFrame();C(g.RegisterMotionSegment(0,1,B(0),B(.25f),V(5),1,2),"reg1");
  C(g.QueueCertifiedSample(0,1,2,3,2,.5f),"accept");
  C(!g.QueueCertifiedSample(0,1,2,3,2,.5f),"stale");
  g.FlushDirty();var fr=g.SealObserverFrame();C(Rd(g).Body.center.x==.125f,"pending remains");
  g.StopObserverTracking();C(!Rd(g).Active,"session expires");
  Pub(g,B(0),V(1),0,2);C(!g.TryReadDualBounds(0,1,out _),"old life");C(g.TryReadDualBounds(0,2,out var p)&&p.Active&&p.PlanVersion==1,"new life");
  C(g.QueueRemove(0,2),"die");g.FlushDirty();C(!g.TryReadDualBounds(0,2,out _),"dead");
 }
 static void SameAuthorityUntrusted(){
  var g=G();Pub(g,B(0),V(1),0);var n0=g.TotalPublishedFinalBodyCount;
  C(g.QueueMotionUpsert(0,1,B(.01f),V(1),0,2,PredictionInvalidation.Unknown,1,1),"same-authority real accepted");
  g.FlushDirty();var p=Rd(g);C(!p.Active&&p.Body.center.x==.01f&&g.TotalPublishedFinalBodyCount==n0+1,"same-authority unknown invalidates P alone");
 }
 static void BothArms(){
  var a=G(1,PredictionStrategy.FixedFormalR9);var b=G();var rng=new Random(762);
  for(int t=0;t<60;t++){
   float x=t*.13f+(float)rng.NextDouble()*.02f;var real=B(x);foreach(var g in new[]{a,b})Pub(g,real,V(2.6f),t);
   var p=Rd(a);var q=Rd(b);C(!p.Active&&q.Active&&p.FormalFat.center.Equals(q.FormalFat.center)&&p.FatRevision==q.FatRevision,"isolated formal rules");
   foreach(var xq in new[]{x,x+8}){var aa=new List<int>();var bb=new List<int>();a.Query(B(xq),aa);b.Query(B(xq),bb);C(aa.Count==bb.Count,"exact query");}
  }
 }
 static void Main(){Geo();Window();Four();Safety();SameAuthorityUntrusted();BothArms();Console.WriteLine("PASS "+n+" local assertions: world sweep, lifecycle, 4 quadrants, authority publication, two-arm exact-query checks.");}
}
