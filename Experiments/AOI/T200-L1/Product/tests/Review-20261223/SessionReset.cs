using System;
using UnityEngine; using AOITest;
class Audit {
 static int Main(){ int failures=0;
   foreach(bool testCancel in new[]{false,true}){
     var g = new IncrementalLooseGridCandidate(predictionStrategy: PredictionStrategy.DirectionalDualBoundsCommittedTime200);
     var b = new Bounds(new Vector3(2,0,2), new Vector3(1,2,1)); var v = new Vector3(1,0,0);
     g.BeginObserverFrame(); g.QueueUpsert(0,1,b); g.FlushDirty();
     if(!g.TryCommitPresentationPlan(0,1,1,0,b,v,24,out var old))throw new Exception("old commit");
     g.SealObserverFrame(); g.StopObserverTracking();
     g.BeginObserverFrame(); g.QueueUpsert(0,1,b);g.FlushDirty();
     if(!g.TryCommitPresentationPlan(0,1,1,0,b,v,24,out var current))throw new Exception("new commit");
     bool staleAccepted=testCancel?g.CancelPresentationPlan(in old):g.QueuePresentationSample(in old,1);
     bool freshAccepted=g.QueuePresentationSample(in current,1);
     if(staleAccepted || !freshAccepted) failures++;
     Console.WriteLine((testCancel?"cancel":"sample")+" staleAccepted="+staleAccepted+" freshAccepted="+freshAccepted);
   }
   return failures;
 }}