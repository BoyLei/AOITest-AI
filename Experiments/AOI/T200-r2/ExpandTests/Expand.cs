using System; using System.Collections; using System.Collections.Generic; using System.Reflection; using AOITest; using UnityEngine;
static class Expand {
 static int n,groups; static void C(bool pass,string msg){n++;if(!pass)throw new Exception(msg);}
 static Vector3 V(float x,float y=0,float z=0)=>new Vector3(x,y,z);
 static Bounds B(float x,float z=4,float size=.5f)=>new Bounds(V(x,0,z),V(size,size,size));
 static bool Eq(Bounds a,Bounds b)=>a.center.Equals(b.center)&&a.size.Equals(b.size);
 static bool In(Bounds a,Vector3 lo,Vector3 hi)=>a.min.x<=lo.x&&a.min.y<=lo.y&&a.min.z<=lo.z&&a.max.x>=hi.x&&a.max.y>=hi.y&&a.max.z>=hi.z;
 static IncrementalLooseGridCandidate G(bool on=true,int fine=16,int coarse=64,float margin=.25f)=>new IncrementalLooseGridCandidate(fatMargin:margin,finePromoteCells:fine,fineDemoteCells:1,coarsePromoteCells:coarse,coarseDemoteCells:1,predictionStrategy:on?PredictionStrategy.DirectionalDualBoundsGrowInPlace:PredictionStrategy.DirectionalDualBounds);
 static IncrementalLooseGridCandidate.DualBoundsSnapshot R(IncrementalLooseGridCandidate g){C(g.TryReadDualBounds(0,1,out var q),"read");return q;}
 static void Seed(IncrementalLooseGridCandidate g,Bounds b){C(g.QueueUpsert(0,1,b),"birth"); g.FlushDirty();}
 static void Pub(IncrementalLooseGridCandidate g,Bounds b,Vector3 v,long tick,PredictionInvalidation f=PredictionInvalidation.None){g.BeginObserverFrame();C(g.QueueMotionUpsert(0,1,b,v,tick,tick+1,f,tick*3,tick+1),"real sample accepted");g.FlushDirty();g.SealObserverFrame();}
 static void Case(string name,Action act){act();groups++;Console.WriteLine("PASS "+name);}
 static void Geom(float x,float z,float size,Vector3 v,bool allowed,int fine=16,int coarse=64,bool large=false,float margin=.25f){
  var g=G(true,fine,coarse,margin);var body=B(x,z,size);Seed(g,body);var before=R(g);var layer=g.GetLayer(0);long ri=g.TotalSpatialReindexes;var buckets=g.BucketCount;
  Pub(g,body,v,0);var after=R(g);C(after.Active,"valid P");C(!In(before.FormalFat,after.PredictionMin,after.PredictionMax),"precondition P outside old A");C(g.GetLayer(0)==layer&&g.BucketCount==buckets&&g.LastBucketAdds==0&&g.LastBucketRemoves==0&&g.TotalSpatialReindexes==ri,"no bucket ops");C(g.TotalFormalGrowAttempts==1&&g.TotalFormalGrowApplied==(allowed?1:0)&&g.TotalFormalGrowRejected==(allowed?0:1)&&g.TotalFormalGrowLargeSkips==(large?1:0),"counter accounting");C(after.FatRevision==before.FatRevision+(allowed?1:0),"atomic one revision");C(Eq(body,after.Body)&&In(after.FormalFat,before.FormalFat.min,before.FormalFat.max),"keep true Body and A");C(allowed?In(after.FormalFat,after.PredictionMin,after.PredictionMax):Eq(after.FormalFat,before.FormalFat),"safe union or no change");C(after.IsCoveredByFormal==allowed,"covered pair new version");
  Pub(g,body,v,1);C(g.TotalFormalGrowAttempts==1,"cached success or rejection");}
 static void AfterGrow(){
  var on=G();var off=G(false);foreach(var g in new[]{on,off}){Seed(g,B(4));Pub(g,B(4),V(5),0);}var prior=R(on);long ron=on.TotalSpatialReindexes,roff=off.TotalSpatialReindexes;
  foreach(var g in new[]{on,off}){Pub(g,B(4.30f),V(5),1);var ids=new List<int>();g.Query(B(4.3f),ids);C(ids.Contains(0),"actual visible");}C(on.TotalSpatialReindexes==ron&&off.TotalSpatialReindexes==roff+1,"new area stops real reindex only in on");C(Eq(R(on).Body,R(off).Body),"same true geometry");C(R(on).FatRevision==prior.FatRevision,"no repeat revision");}
 static void NoShrink(){
  var g=G();Seed(g,B(4));Pub(g,B(4),V(5),0);var old=R(g);for(int t=1;t<=4;t++)Pub(g,B(4),V(0),t);var q=R(g);C(q.SeedTick==4&&q.DueTick==8&&Eq(old.FormalFat,q.FormalFat)&&q.FatRevision==old.FatRevision,"expiry/reversal never shrink");}
 static void OldActualFirst(){
  var g=G();Seed(g,B(4));Pub(g,B(4),V(0),0);var old=R(g);var n=g.TotalSpatialReindexes;Pub(g,B(4.37f),V(5),1);var p=R(g);C(g.TotalSpatialReindexes==n+1&&p.FatRevision>old.FatRevision,"actual outside old A paid before candidate");}
 static void Invalid(){
  var g=G();Seed(g,B(4));var initial=R(g);Pub(g,B(4),V(float.NaN),0);var next=R(g);C(!next.Active&&g.TotalFormalGrowAttempts==0&&next.FatRevision==initial.FatRevision,"untrusted P unavailable");}
 static void Hole(){
  var g=G(true,64,128);var body=B(12,12,20);Seed(g,body);var entries=(IDictionary)g.GetType().GetField("entries",BindingFlags.Instance|BindingFlags.NonPublic).GetValue(g);
  var entry=entries[0];var members=(IDictionary)entry.GetType().GetField("Members").GetValue(entry);
  Type key=memberKey(members);object K(int x,int z)=>Activator.CreateInstance(key,new object[]{g.GetLayer(0),x,z});
  var k=K(1,1);C(members.Contains(k),"registered interior key");var val=members[k];int count=members.Count;members.Remove(k);members.Add(K(5,5),val);C(count==members.Count,"same member count");
  Pub(g,body,V(3),0);C(g.TotalFormalGrowRejected==1&&g.TotalFormalGrowApplied==0,"hole prevents grow despite extrema/count");}
 static Type memberKey(IDictionary map)=>map.GetType().GetGenericArguments()[0];
 static void Main(){
  Case("one-fine-cell",()=>Geom(4,4,.5f,V(3),true));Case("negative diagonal",()=>Geom(-4,-4,.5f,V(-3,1,-2),true));
  Case("multiple fine members",()=>Geom(8,8,2,V(4,0,2),true));Case("coarse layer uses its own registered cells",()=>Geom(16,16,17,V(3),true,2,64));
  Case("outside one key, don't clip",()=>Geom(7.4f,4,.5f,V(3),false));Case("exact positive grid boundary inclusive",()=>Geom(7.25f,4,.5f,V(2.5f),false));
  Case("large has no uniform witness",()=>Geom(32,32,65,V(5),false,2,2,true));Case("representable rounds conservative",()=>Geom(4.12345f,3.34f,.6775f,V(2.393f,.75435f,1.826f),true));
  Case("normal actual moves into newly covered region",AfterGrow);Case("renew/reverse no active shrink",NoShrink);Case("real exit first",OldActualFirst);Case("invalid motion",Invalid);Case("hole with same count and corners",Hole);
  Console.WriteLine("PASS "+groups+" groups, "+n+" assertions");}
}
