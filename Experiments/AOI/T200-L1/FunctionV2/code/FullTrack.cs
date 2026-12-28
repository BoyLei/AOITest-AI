using System;using System.Linq;using System.Collections.Generic;using System.Security.Cryptography;using AOITest;using UnityEngine;
static partial class T {
 // FNV is only a compact order-preserving log column; body and visible truth are directly asserted actor-by-actor too.
 struct D {public ulong v;public void Add(long x){unchecked{v=(v^(ulong)x)*1099511628211UL;}}public void Vec(Vector3 p){Add(BitConverter.SingleToInt32Bits(p.x));Add(BitConverter.SingleToInt32Bits(p.y));Add(BitConverter.SingleToInt32Bits(p.z));}public void Box(Bounds p){Vec(p.center);Vec(p.size);}}
 static void Full(){const int n=17689, frames=26;int row=0;
 foreach(int seed in new[]{7193,104729})foreach(int ratio in new[]{0,10,100})foreach(int order in new[]{0,1}){
  var w=Make();var o=new[]{new AoiGridObserver(w),new AoiGridObserver(w)};var rnd=new Random(seed);
  var body=new Bounds[n];var orig=new Bounds[n];var vel=new Vector3[n];var gen=new int[n];var start=new int[n];var alive=new bool[n];var move=new bool[n];var h=new IncrementalLooseGridCandidate.PresentationSourceHandle[n];
  for(int i=0;i<n;i++){alive[i]=true;gen[i]=1;float x=(i%133-66)*1.5f,z=(i/133-66)*1.5f;float dx=(rnd.Next(5,81)-43)/16f,dz=(rnd.Next(5,81)-43)/16f;
   orig[i]=B(x,i%23==0?6:2,z);body[i]=orig[i];move[i]=(i*47)%100<ratio;vel[i]=new Vector3(dx,0,dz);}
  string[] signatures=new string[2];int totalSamples=0;
  for(int f=0;f<frames;f++){
   w.BeginObserverFrame(true,true);var input=new D();int dob=0,death=0,submitted=0;
   for(int i=0;i<n;i++){
    if(f==10&&i%997==0){A(w.QueueRemove(i,gen[i]),"remove");alive[i]=false;death++;continue;}
    bool birth=f==0 || f==12&&i%997==0;
    if(!alive[i]&&!birth)continue;
    if(birth){if(f>0){gen[i]++;alive[i]=true;orig[i]=body[i];orig[i].center=orig[i].center+new Vector3(0,.25f,0);body[i]=orig[i];start[i]=f;}
     A(w.QueueMotionUpsert(i,gen[i],body[i],vel[i],f/3,f+1,PredictionInvalidation.None,f,f/3+1),"birth/frame");dob++;
    }else if(move[i]){A(w.QueuePresentationSample(h[i],f),"valid sample");body[i]=orig[i];body[i].center=orig[i].center+vel[i]*((f-start[i])/60f);submitted++;}
    input.Add(gen[i]);input.Box(body[i]);}
   totalSamples+=submitted;w.FlushDirty();
   for(int i=0;i<n;i++)if(alive[i]&&move[i]&&(f==0||f==12||f==24)){A(w.TryCommitPresentationPlan(i,gen[i],f+1,f,body[i],vel[i],f+24,out h[i]),"issue");start[i]=f;orig[i]=body[i];}
   var snap=w.SealObserverFrame();A(w.ActiveCount==n-(f==10||f==11?18:0),"wrong active population");
   var geo=new D();var ids=new D();var live=0;
   for(int i=0;i<n;i++){bool exists=w.TryReadPrediction(i,gen[i],out var b,out var a,out var due,out var why,out var predicted);A(exists==alive[i],"alive");
    if(!exists)continue;live++;var expected=body[i];A(b.center.x==expected.center.x&&b.center.y==expected.center.y&&b.center.z==expected.center.z&&b.size.x==expected.size.x&&b.size.y==expected.size.y&&b.size.z==expected.size.z,"wrong real pose");geo.Box(b);geo.Box(a);geo.Add(due);geo.Add((int)why);geo.Add(predicted?1:0);geo.Add(w.GetLayer(i));}
   for(int ord=0;ord<2;ord++){int oi=ord^order;var obs=o[oi];var view=B(oi==0?((f%8)*.125f):47,2,oi==0?1:-35,oi==0?16:20,oi==0?3:10,oi==0?20:12);
    var inner=view;inner.Expand(6);var outer=view;outer.Expand(12);
    bool camera=f==0||oi==0;
#if VARIANT
    long[] z={w.TotalRectCalls,w.TotalFull,w.TotalOut,w.TotalObserverRectangleProofPasses,w.TotalObserverNominalCoveredMembers,w.TotalKeys};
#endif
    Rect(obs,snap,inner,outer,view,true,true,camera);var sig=new D();int visible=0;
    for(int i=0;i<n;i++){var key=new ObserverEntityKey(i,gen[i]);bool actual=obs.History.IsVisible(key);bool want=alive[i]&&Hit(body[i],view);
     A(actual==want,"observer vs 3D independent brute force");int zone=obs.History.GetZone(key);sig.Add(zone);sig.Add(actual?1:0);if(actual)visible++;}
    A(visible>0,"empty observer sentinel");foreach(var d in obs.History.ZoneChanges){sig.Add(d.Entity.Slot);sig.Add(d.Entity.Generation);sig.Add(d.Before);sig.Add(d.After);}
    foreach(var d in obs.History.VisibilityChanges){sig.Add(d.Entity.Slot);sig.Add(d.Entity.Generation);sig.Add(d.Before?1:0);sig.Add(d.After?1:0);}
    signatures[oi]=sig.v.ToString("x16")+":"+visible;
#if VARIANT
    long calls=w.TotalRectCalls-z[0],ful=w.TotalFull-z[1],outc=w.TotalOut-z[2],pr=w.TotalObserverRectangleProofPasses-z[3];
    A(calls>=pr&&pr>=ful+outc&&obs.ClassifiedTests==ful+outc,"miscounted classifier paths");
    Work(new{kind="observer",seed,ratio,order,f,observer=oi,exact=obs.ExactBodyReads,quick=obs.ClassifiedTests,calls,full=ful,outside=outc,mixed=pr-ful-outc,fallback=calls-pr,nominal=w.TotalObserverNominalCoveredMembers-z[4],actualKeys=w.TotalKeys-z[5],proofs=pr,history=obs.History.ExactTests,obs.History.BucketMemberVisits});
#endif
   }
   A(live==w.ActiveCount,"active");foreach(var k in snap.BodyDirty.OrderBy(k=>k.Slot).ThenBy(k=>k.Generation)){ids.Add(k.Slot);ids.Add(k.Generation);}
   var delta=new D();foreach(var c in snap.ChangedCells.OrderBy(k=>k.Layer).ThenBy(k=>k.X).ThenBy(k=>k.Z)){delta.Add(c.Layer);delta.Add(c.X);delta.Add(c.Z);foreach(var kv in snap.CellDelta(c).OrderBy(k=>k.Key.Slot).ThenBy(k=>k.Key.Generation)){delta.Add(kv.Key.Slot);delta.Add(kv.Key.Generation);delta.Add(kv.Value);}}
   Row("full",row++,$"{seed}:{ratio}:{order}:{f}:{live}:{dob}:{death}:{submitted}:{input.v:x16}:{geo.v:x16}:{ids.v:x16}:{delta.v:x16}:{w.LastBucketAdds}:{w.LastBucketRemoves}:{w.LastReindexedCount}:{signatures[0]}:{signatures[1]}");
  }
  A((ratio==0&&totalSamples==0)||(ratio>0&&totalSamples>0),"movement stress not exercised");
#if VARIANT
  Work(new{kind="production",seed,ratio,order,totalSamples,actualFullSamples=w.TotalSampleBoxes,centers=w.TotalCenterWrites,actualChecks=w.TotalT200ActualChecks,pubs=w.TotalT200BodyQueues});
#endif
 }}
}

