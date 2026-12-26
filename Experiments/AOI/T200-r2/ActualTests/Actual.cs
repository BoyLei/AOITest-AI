using System;
using System.Collections.Generic;
using AOITest;
using UnityEngine;
internal static class Actual {
 static int n;static bool old;
 static void Check(bool ok,string what){n++;if(!ok)throw new Exception(what);}
 static Vector3 V(float x)=>new Vector3(x,0,0);static Bounds B(float x)=>new Bounds(V(x),new Vector3(.25f,.5f,.25f));
 static long Reuses(IncrementalLooseGridCandidate g)=>(long)(g.GetType().GetProperty("TotalDualR9ActualProofReuses")?.GetValue(g)??0L);
 static IncrementalLooseGridCandidate Init(){
  var g=new IncrementalLooseGridCandidate(fatMargin:.125f,predictionStrategy:PredictionStrategy.DirectionalDualBounds);
  Check(g.QueueUpsert(0,1,B(0)),"initial actual");g.FlushDirty();
  for(int i=0;i<3;i++){g.BeginObserverFrame();if(i==0)Check(g.RegisterMotionSegment(0,1,B(0),B(.05f),V(3),0,1),"first seg");Check(g.QueueCertifiedSample(0,1,1,i,i+1,(i+1)/3f),"seed sample");g.FlushDirty();if(i==0)Check(g.RegisterTrustedClockAnchor(0,1,0,1,2),"clock");g.SealObserverFrame();}
  Check(g.TryReadDualBounds(0,1,out var p)&&p.Active&&!p.IsCoveredByFormal,"precondition: live P not in A");return g;
 }
 static void Run(string name,float end,float t,string extra,bool shouldReuse,bool shouldDirect,bool shouldIndex){
  var g=Init(); g.BeginObserverFrame();
  Check(g.RegisterMotionSegment(0,1,B(.05f),B(end),V(3),1,2),"seg");
  long a=g.TotalDualActualFormalChecks,r=Reuses(g),w=g.TotalActualBodyWrites,index=g.TotalSpatialReindexes,hit=g.TotalDualPlanHits,pSkip=g.TotalDualProofSkips,pre=g.TotalPrefixSkips;
  Check(g.QueueCertifiedSample(0,1,2,3,4,t),"sample");float actual=.05f+(end-.05f)*t;
  if(extra=="merge"){Check(g.QueueCertifiedSample(0,1,2,4,5,1),"second same transaction");actual=.05f+(end-.05f)*1;}
  if(extra=="reject"){Check(!g.QueueCertifiedSample(0,1,2,3,4,t),"stale");}
  if(extra=="badT"){Check(!g.QueueCertifiedSample(0,1,2,4,5,float.NaN),"reject invalid t not accepted");}
  if(extra=="expire"){g.AdvanceDualClock(5);}
  if(extra=="abort"){g.AbortObserverTracking();g.BeginObserverFrame();}
  g.FlushDirty();g.SealObserverFrame();Check(g.TryReadDualBounds(0,1,out var p),"actual snapshot");
  Console.WriteLine($"{name}: reuse={Reuses(g)-r} A={g.TotalDualActualFormalChecks-a} PHit={g.TotalDualPlanHits-hit} prefix={g.TotalPrefixSkips-pre} reindex={g.TotalSpatialReindexes-index} bodyWrites={g.TotalActualBodyWrites-w}");
  Check(p.Body.center.x==actual && p.Body.size.Equals(B(actual).size),"actual B exact");
  var ids=new List<int>();g.Query(B(actual),ids);Check(ids.Contains(0),"query returns real body");
  Check(g.TotalActualBodyWrites==w+1,"one real publication");
  Check(g.TotalSpatialReindexes==index+(shouldIndex?1:0),"reindex behavior");
  Check(g.TotalDualProofSkips==pSkip,"never claimed a P proof");
  Check(Reuses(g)-r==(shouldReuse&&!old?1:0),"R9 exact one");
  Check(g.TotalDualActualFormalChecks-a==((shouldDirect||(old&&shouldReuse))?1:0),"physical A exact");
  if(name=="prefix t=SafeThrough")Check(g.TotalPrefixSkips-pre==1,"actual prefix witness");
 }
 static void Main(string[] args){old=Array.IndexOf(args,"--baseline")>=0;
  Run("complete segment",.1f,1f/3,"",true,false,false);
  Run("prefix t=SafeThrough",.23f,1f/3,"",true,false,false);
  Run("above prefix and real A exit",.23f,2f/3,"",false,true,true);
  Run("coalesced",.1f,1f/3,"merge",false,true,false);
  Run("out of order invalidates",.1f,1f/3,"reject",false,true,false);
  Run("invalid rejected event never becomes sample",.1f,1f/3,"badT",true,false,false);
  Run("clock expiry",.1f,1f/3,"expire",false,true,false);
  Run("aborted session",.1f,1f/3,"abort",false,true,false);
  Console.WriteLine($"PASS {n} assertions; baseline={old}.");
 }
}
