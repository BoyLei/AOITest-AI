using System;using AOITest;using UnityEngine;using G=AOITest.IncrementalLooseGridCandidate;
class Verify{
 static Vector3 V(float x)=>new Vector3(x,0,0);static Bounds B(float x)=>new Bounds(V(x),new Vector3(.25f,.5f,.25f));
 static void Need(bool a,string n){if(!a)throw new Exception(n);}static G.DualBoundsSnapshot Read(G g){g.TryReadDualBounds(0,1,out var s);return s;}
 static void Run(bool on,int order){
 var g=new G(fatMargin:.5f,predictionStrategy:on?PredictionStrategy.DirectionalDualBoundsCommittedTime200:PredictionStrategy.DirectionalDualBoundsGrowInPlace);
 Need(g.QueueUpsert(0,1,B(3)),"born");g.FlushDirty();
 for(int i=0;i<3;i++){g.BeginObserverFrame();if(i==0)Need(g.RegisterMotionSegment(0,1,B(3),B(3.05f),V(1),0,1),"seg0");Need(g.QueueCertifiedSample(0,1,1,i,i+1,(i+1)/3f),"s0");g.FlushDirty();if(i==0)Need(g.RegisterTrustedClockAnchor(0,1,0,1,2),"clock");g.SealObserverFrame();}
 g.BeginObserverFrame();Need(g.RegisterMotionSegment(0,1,B(3.05f),B(3.1f),V(1),1,2),"seg1");Need(g.QueueCertifiedSample(0,1,2,3,4,1/3f),"s1");g.FlushDirty();var seed=Read(g).Body;Need(g.TryCommitPresentationPlan(0,1,1,3,seed,V(-.5f),15,out var h),"plan");g.TryReadPresentationWindow(0,1,out var w);g.SealObserverFrame();
 g.BeginObserverFrame();long old=g.TotalActualBodyWrites;bool first=true,second=true;if(order==1){first=g.QueuePresentationSample(h,4);second=g.QueueCertifiedSample(0,1,2,4,6,2/3f);}if(order==0){first=g.QueueCertifiedSample(0,1,2,4,6,2/3f);}g.FlushDirty();g.SealObserverFrame();g.TryReadPresentationWindow(0,1,out var a);
 Console.WriteLine($"arm={on} order={order} initialBranch={w.Branch} accepted={first},{second} body={Read(g).Body.center.x:R} expectedLegacy={3.05f+(3.1f-3.05f)*(2f/3):R} writes={g.TotalActualBodyWrites-old} activeAfterLegacy={a.Active} gateAfterLegacy={a.Certified}");g.BeginObserverFrame();Console.WriteLine($"nextPlanHandle={g.QueuePresentationSample(h,5)}");g.FlushDirty();g.SealObserverFrame();}
 static void Main(){Run(false,0);Run(true,0);Run(false,1);Run(true,1);}
}
