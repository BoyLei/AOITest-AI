using System;using AOITest;using UnityEngine;using G=AOITest.IncrementalLooseGridCandidate;
class Verify{
 static Vector3 V(float x)=>new Vector3(x,0,0);static Bounds B(float x)=>new Bounds(V(x),new Vector3(.25f,.5f,.25f));
 static void Need(bool a,string n){if(!a)throw new Exception(n);}static G.DualBoundsSnapshot Read(G g){g.TryReadDualBounds(0,1,out var s);return s;}
 static int n; static void C(bool ok,string why){n++;Need(ok,why);}
 static void Run(bool on,int order){
 var g=new G(fatMargin:.5f,predictionStrategy:on?PredictionStrategy.DirectionalDualBoundsCommittedTime200:PredictionStrategy.DirectionalDualBoundsGrowInPlace);
 Need(g.QueueUpsert(0,1,B(3)),"birth");g.FlushDirty();
 for(int i=0;i<3;i++){g.BeginObserverFrame();if(i==0)C(g.RegisterMotionSegment(0,1,B(3),B(3.05f),V(1),0,1),"old segment");C(g.QueueCertifiedSample(0,1,1,i,i+1,(i+1)/3f),"old sample");g.FlushDirty();if(i==0)C(g.RegisterTrustedClockAnchor(0,1,0,1,2),"clock");g.SealObserverFrame();}
 g.BeginObserverFrame();
 C(g.TryBindMotionSource(0,1,out var old),"bind former 50ms owner");
 C(g.RegisterMotionSegment(old,B(3.05f),B(3.1f),V(1),1,2),"old seg1");
 C(g.QueueCertifiedSample(old,2,3,4,1/3f),"last legal old before commit");g.FlushDirty();
 var seed=Read(g).Body; C(g.TryCommitPresentationPlan(0,1,1,3,seed,V(-.5f),15,out var p),"plan takeover");g.SealObserverFrame();
 g.BeginObserverFrame();var before=g.TotalActualBodyWrites;
 float x=seed.center.x;int expectedWrites=0;bool transferred=false;
 if(order==0){C(!g.QueueCertifiedSample(0,1,2,4,6,2/3f),"old only rejected");}
 if(order==1){C(g.QueuePresentationSample(p,4),"plan then old");C(!g.QueueCertifiedSample(0,1,2,4,6,2/3f),"old rejected");x=seed.center.x-.5f*(1f/60f);expectedWrites=1;}
 if(order==2){C(!g.QueueCertifiedSample(old,2,4,6,2/3f),"expired bound handle rejected");C(g.QueuePresentationSample(p,4),"new unaffected");x=seed.center.x-.5f*(1f/60f);expectedWrites=1;}
 if(order==3){C(!g.RegisterMotionSegment(old,B(3.1f),B(3.14f),V(1),2,3),"expired bound handle cannot reclaim");C(g.QueuePresentationSample(p,4),"new unaffected");x=seed.center.x-.5f*(1f/60f);expectedWrites=1;}
 if(order==4||order==5){
  if(order==5)C(g.QueuePresentationSample(p,4),"queued plan before explicit fresh source");
  C(g.TryBindMotionSource(0,1,out var fresh),"fresh legacy producer handle");
  C(g.RegisterMotionSegment(fresh,B(3.1f),B(3.16f),V(1),2,3),"new legal legacy registration transfers");
  C(!g.QueuePresentationSample(p,5),"outdated T200 handle must reject");
  C(g.QueueCertifiedSample(fresh,3,6,7,1f/3f),"first real sample of new 50ms source");
  x=3.1f+(3.16f-3.1f)*(1f/3f);expectedWrites=1;transferred=true;
 }
 if(order==6){C(g.CancelPresentationPlan(p),"cancel");C(!g.QueueCertifiedSample(old,2,4,6,2/3f),"cancel must not resurrect old handle");C(!g.QueueCertifiedSample(0,1,2,4,6,2/3f),"cancel must not resurrect old segment");transferred=true;}
 g.FlushDirty();g.SealObserverFrame();
 C(g.TotalActualBodyWrites-before==expectedWrites,"no extra write");C(Read(g).Body.center.x==x,"correct final real B");
 g.BeginObserverFrame();C(g.QueuePresentationSample(p,7)==!transferred,"current owner exclusive");g.FlushDirty();g.SealObserverFrame();
 }
 static void Main(){for(int order=0;order<=6;order++)foreach(bool on in new[]{false,true})Run(on,order);Console.WriteLine($"PASS 14 groups, {n} assertions: current sole producer and one actual publication, both orderings/arms.");}
}
