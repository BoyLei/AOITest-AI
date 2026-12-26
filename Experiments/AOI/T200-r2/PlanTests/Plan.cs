using System; using System.Collections; using System.Collections.Generic;using System.Reflection;
using AOITest;using UnityEngine;using G=AOITest.IncrementalLooseGridCandidate;
static class Plan {
 static int n,groups;static void C(bool b,string s){n++;if(!b)throw new Exception(s);}
 static Vector3 V(float x,float y=0,float z=0)=>new Vector3(x,y,z);
 static Bounds B(Vector3 x,float s=.5f)=>new Bounds(x,V(s,s,s));
 static bool Same(Bounds a,Bounds b)=>a.center.Equals(b.center)&&a.extents.Equals(b.extents);
 static G Gt(bool on,float m=.25f)=>new G(fatMargin:m,predictionStrategy:on?PredictionStrategy.DirectionalDualBoundsCommittedTime200:PredictionStrategy.DirectionalDualBoundsGrowInPlace);
 static G.DualBoundsSnapshot Snap(G g){C(g.TryReadDualBounds(0,1,out var q),"snapshot");return q;}
 static int[] Query(G g,Bounds view){var l=new List<int>();g.Query(view,l);return l.ToArray();}
 static void Case(string name,Action a){a();groups++;Console.WriteLine("PASS "+name);}
 static G.PresentationSourceHandle Begin(G g,Bounds b,Vector3 v,long end=12){
  g.BeginObserverFrame();C(g.QueueUpsert(0,1,b),"birth");g.FlushDirty();
  C(g.TryCommitPresentationPlan(0,1,1,0,b,v,end,out var h),"commit");g.SealObserverFrame();return h;}
 static void Track(Vector3 x,Vector3 v,float size,int branch,int due,float m=.25f){
  var on=Gt(true,m);var off=Gt(false,m);var start=B(x,size);
  var a=Begin(on,start,v);var b=Begin(off,start,v);C(on.TryReadPresentationWindow(0,1,out var w)&&w.Branch==branch,"branch "+w.Branch);
  if(branch>0)C(w.DueFrame==due,"due "+w.DueFrame+" vs "+due);
  long idx=on.TotalSpatialReindexes,geo=on.TotalT200IssueContains,range=on.TotalT200IssueRange,keys=on.TotalT200MemberChecks,pc=on.TotalDualAreaChecks,actual=on.TotalT200ActualChecks;
  for(int f=1;f<=12;f++){
   on.BeginObserverFrame();off.BeginObserverFrame();long writes=on.TotalActualBodyWrites;
   C(on.QueuePresentationSample(a,f)==off.QueuePresentationSample(b,f),"same accepted");
   on.FlushDirty();off.FlushDirty();on.SealObserverFrame();off.SealObserverFrame();
   var vbody=B(x+v*(f/60f),size);
   C(Same(Snap(on).Body,vbody)&&Same(Snap(off).Body,vbody),"true streamed entity");
   C(on.TotalActualBodyWrites==writes+1,"no duplicate real write");
   foreach(var view in new[]{vbody,B(vbody.center+V(2)),B(x)})C(string.Join(",",Query(on,view))==string.Join(",",Query(off,view)),"true observer");
   if(f<due&&branch>0){
    C(on.TotalSpatialReindexes==idx && on.TotalT200IssueContains==geo && on.TotalT200IssueRange==range &&on.TotalT200MemberChecks==keys,"no hidden geometry/hash work");
    C(on.TotalDualAreaChecks==pc&&on.TotalT200ActualChecks==actual&&on.TotalT200Skips==f,"fast physical counts");
   }
  }
  if(branch>0)C(on.TotalT200Due==1&&on.TotalT200Skips==due-1,"one due");
 }
 static void Invalid(string which){
  var g=Gt(true);var start=B(V(4,0,4));var h=Begin(g,start,V(1));g.BeginObserverFrame();C(g.QueuePresentationSample(h,1),"first sample");
  if(which=="cancel")C(g.CancelPresentationPlan(h),"cancel");
  if(which=="raw")C(g.QueueUpsert(0,1,B(V(12))),"direct");
  if(which=="merge")C(g.QueuePresentationSample(h,2),"second coalesced");
  if(which=="abort"){g.AbortObserverTracking();g.BeginObserverFrame();}
  if(which=="advance")g.AdvancePresentationClock(10);
  if(which=="stale")C(!g.QueuePresentationSample(h,1),"reject duplicate");
  long before=g.TotalActualBodyWrites;g.FlushDirty();g.SealObserverFrame();C(g.TotalActualBodyWrites==before+1,"one final actual");C(g.TotalT200Skips==0,"old evidence cannot skip");
  var expect=which=="raw"?V(12):V(4+(which=="merge"?2:1)/60f,0,4);C(Snap(g).Body.center.Equals(expect),"published actual "+which);
 }
 static void Renew(){
  var g=Gt(true);var x=V(4,0,4);var vel=V(1);var h=Begin(g,B(x),vel,24);
  for(int f=1;f<=24;f++){g.BeginObserverFrame();C(g.QueuePresentationSample(h,f),"sample");g.FlushDirty();g.SealObserverFrame();}
  C(g.TotalT200PlanBuilds==2&&g.TotalT200Skips==22&&g.TotalT200Due==2,"renew same original promised function not synthetic new segment");
  g.AdvancePresentationClock(40);C(g.TotalActualBodyWrites==25,"no fictitious silent publication");
 }
 static void Hole(){
  var g=Gt(true);var b=B(V(12,0,12),20);g.BeginObserverFrame();g.QueueUpsert(0,1,b);g.FlushDirty();
  var entries=(IDictionary)g.GetType().GetField("entries",BindingFlags.NonPublic|BindingFlags.Instance).GetValue(g);
  var e=entries[0];var m=(IDictionary)e.GetType().GetField("Members").GetValue(e);
  Type k=m.GetType().GetGenericArguments()[0];object K(int x,int z)=>Activator.CreateInstance(k,new object[]{g.GetLayer(0),x,z});
  var key=K(1,1);C(m.Contains(key),"true interior member");var value=m[key];m.Remove(key);m.Add(K(5,5),value);
  C(g.TryCommitPresentationPlan(0,1,1,0,b,V(2),12,out var h),"source command valid");g.TryReadPresentationWindow(0,1,out var w);
  C(!w.Certified&&w.Branch==0&&g.TotalT200Fallbacks==1,"no proof through hole");g.SealObserverFrame();
 }
 static void Main(){
  Case("all in A",()=>Track(V(4,0,4),V(.5f),.5f,1,12));
  Case("same actual G, metadata only",()=>Track(V(4,0,4),V(4),.5f,2,12));
  Case("partial positive corner",()=>Track(V(7.25f,0,7.25f),V(5,0,5),.5f,3,6));
  Case("conservative negative touching",()=>Track(V(.75f,0,4),V(-5),.5f,3,6));
  Case("first frame genuinely reaches new bucket",()=>Track(V(7.72f,0,4),V(5),.5f,0,0,.01f));
  Case("stationary including closed bounds",()=>Track(V(0),V(0),.5f,1,12));
  Case("float-sensitive long coordinates",()=>Track(V(100004,0,4),V(1),.5f,1,12));
  foreach(string s in new[]{"raw","cancel","stale","abort","advance","merge"})Case(s,()=>Invalid(s));
  Case("renewal within 24 already committed frames",Renew);Case("interior hole",Hole);
  Console.WriteLine($"PASS {groups} groups, {n} assertions");
 }
}
