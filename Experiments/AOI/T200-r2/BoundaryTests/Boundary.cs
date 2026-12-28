using System;using System.Collections.Generic;using AOITest;using UnityEngine;
using G=AOITest.IncrementalLooseGridCandidate;
static class Boundary{
 static int n;
 static void C(bool c,string why){n++;if(!c)throw new Exception(why);}
 static Vector3 V(float x,float z=4)=>new Vector3(x,0,z);
 static void Case(bool neg,bool diagonal){
 var g=new G(fatMargin:.25f,predictionStrategy:PredictionStrategy.DirectionalDualBoundsCommittedTime200);
 float a=neg?.75f:7.25f, v=neg?-5:5;var b=new Bounds(V(a,diagonal?a:4),new Vector3(.5f,.5f,.5f));
 g.BeginObserverFrame();C(g.QueueUpsert(0,1,b),"initial register");g.FlushDirty();var rr=g.TotalSpatialReindexes;
 C(g.TryCommitPresentationPlan(0,1,1,0,b,V(v,diagonal?v:0),12,out var h),"producer accepted");
 C(g.TryReadPresentationWindow(0,1,out var w)&&w.Branch==3&&w.DueFrame==6,"half-open safe prefix");g.SealObserverFrame();
 long meta=g.TotalT200MetaGrowth;
 for(int f=1;f<=7;f++){
 g.BeginObserverFrame();C(g.QueuePresentationSample(h,f),"accept sample");g.FlushDirty();g.SealObserverFrame();
 C(g.TryReadDualBounds(0,1,out var q),"body snapshot");var a1=b;a1.center=b.center+V(v,diagonal?v:0)*(f/60f);
 C(a1.center.Equals(q.Body.center)&&a1.extents.Equals(q.Body.extents),"published exactly correct actual B");
 var hits=new List<int>();g.Query(q.Body,hits);C(hits.Count==1&&hits[0]==0,"current exact query sees entity");
 if(f<6){C(g.TotalSpatialReindexes==rr&&g.LastBucketAdds==0&&g.LastBucketRemoves==0,"no early add");continue;}
 if(f==6){
  Console.WriteLine($"due negative={neg} diagonal={diagonal} actualMin={q.Body.min.x} max={q.Body.max.x} ri={g.TotalSpatialReindexes-rr} adds={g.LastBucketAdds} removes={g.LastBucketRemoves} meta={g.TotalT200MetaGrowth-meta}");
  if(neg){C(q.Body.min.x==0&&g.TotalSpatialReindexes==rr&&g.LastBucketAdds==0&&g.LastBucketRemoves==0,"negative touch is not entry into -1");
   C(g.TotalT200MetaGrowth==meta+1,"one actual-backed metadata extension");}
  else C(q.Body.max.x==8&&g.TotalSpatialReindexes==rr+1&&g.LastBucketAdds>0,"positive equality does occupy next cell");}
 if(f==7&&neg)C(q.Body.min.x<0&&g.TotalSpatialReindexes==rr+1&&g.LastBucketAdds>0,"negative side enters next cell only now");
 }}
 static void Main(){foreach(bool neg in new[]{false,true})foreach(bool diagonal in new[]{false,true})Case(neg,diagonal);
 Console.WriteLine($"PASS 4 groups, {n} assertions: real-body closed faces and signed floor membership, X and diagonal.");}
}
