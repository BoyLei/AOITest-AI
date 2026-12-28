using System;using System.Linq;using System.Collections.Generic;using AOITest;using UnityEngine;
static partial class T {
 // Both implementations see the same independently enumerated bucket keys, but r2 witnesses enumeration and the corrected candidate witnesses a constant-time proof.
 static void PredictionCounters(){
  foreach(int j in new[]{0,1,2}){var w=Make();var b=j==0?B(4,2,4):j==1?B(4,2,4,72,2,24):B(4,2,4,270,2,270);
   w.BeginObserverFrame();A(w.QueueUpsert(401,1,b),"probe birth");w.FlushDirty();var sf=w.SealObserverFrame();
   A(w.TryReadPrediction(401,1,out var bb,out var fat,out _,out _,out _),"probe body"); Eq(bb,b,"probe pose");
   var set=ActualG(w,sf,401,1,fat);int layer=w.GetLayer(401);A(layer==j,"fixture layer");A(j==0?set.Count==1:j==1?set.Count>1:set.Count==0,"fixture independent member count");
   w.BeginObserverFrame();A(w.QueueUpsert(401,1,b),"refresh for issue");w.FlushDirty();
   long v=w.TotalT200MemberChecks;
#if VARIANT
   long n=w.TotalT200NominalCoveredMembers,r=w.TotalT200RectangleProofPasses;
#endif
   A(w.TryCommitPresentationPlan(401,1,13,0,b,new Vector3(0,0,0),24,out var hand),"valid issue");
   long visits=w.TotalT200MemberChecks-v;
#if VARIANT
   n=w.TotalT200NominalCoveredMembers-n;r=w.TotalT200RectangleProofPasses-r;
   A(n==set.Count && r==(j==2?0:1) && visits==0,"wrong T200 proof/nominal/physical counts");
#else
   long n=-1,r=-1;A(visits==set.Count,"r2 genuine individual-key positive control");
#endif
   long m=w.TotalT200MemberChecks;
#if VARIANT
   var nn=w.TotalT200NominalCoveredMembers;var rr=w.TotalT200RectangleProofPasses;
#endif
   A(!w.TryCommitPresentationPlan(401,1,13,0,b,new Vector3(0,0,0),24,out _),"duplicate issue accepted");
   A(w.TotalT200MemberChecks==m,"reject inspected keys");
#if VARIANT
   A(nn==w.TotalT200NominalCoveredMembers&&rr==w.TotalT200RectangleProofPasses,"rejected command claims work");
#endif
   w.SealObserverFrame();Work(new{kind="t200",j,layer,real=set.Count,visits,nominal=n,proof=r,duplicate="rejected:no work"});Row("t200",j,layer+":"+GStr(set)+":duplicateRejected");
  }
 }
 // Separate world for each misuse. Keeping old handles after actual destruction and slot reuse is independent of restarting observer sessions.
 static void DeathGeneration(){
  for(int mode=0;mode<3;mode++){var w=Make();var oldb=B(12,2,4);var b=B(4,2,4);var vel=new Vector3(3,0,0);
   w.BeginObserverFrame();A(w.QueueUpsert(419,3,oldb),"old spawn");w.FlushDirty();A(w.TryCommitPresentationPlan(419,3,11,0,oldb,vel,24,out var old),"old issue");w.SealObserverFrame();
   w.BeginObserverFrame();A(w.QueueRemove(419,3),"death");w.FlushDirty();w.SealObserverFrame();A(!w.TryReadPrediction(419,3,out _,out _,out _,out _,out _),"dead body remained");
   w.BeginObserverFrame();A(w.QueueUpsert(419,4,b),"new generation");w.FlushDirty();A(w.TryCommitPresentationPlan(419,4,11,2,b,vel,26,out var fresh),"same slot/version issued");
   if(mode==0)A(!w.QueuePresentationSample(old,3),"dead generation sample accepted");if(mode==1)A(!w.CancelPresentationPlan(old),"dead generation cancelled fresh");
   A(w.QueuePresentationSample(fresh,3),"fresh enqueue");if(mode==2)A(!w.CancelPresentationPlan(old),"dead generation cancelled pending fresh");
   w.FlushDirty();var f=w.SealObserverFrame();var expected=b;expected.center=b.center+vel*(1f/60f);A(w.TryReadPrediction(419,4,out var act,out _,out _,out _,out _),"fresh vanished");Eq(act,expected,"dead generation replaced fresh");A(!w.TryReadPrediction(419,3,out _,out _,out _,out _,out _),"old alive");
   var ob=new AoiGridObserver(w);var vol=B(4,2,4,4,4,4);Rect(ob,f,vol,vol,vol,true,true,true);A(ob.History.IsVisible(new ObserverEntityKey(419,4))&&!ob.History.IsVisible(new ObserverEntityKey(419,3)),"generation history leaked");
   w.BeginObserverFrame();A(w.CancelPresentationPlan(fresh),"fresh handle lost");A(!w.QueuePresentationSample(fresh,4),"cancelled current accepted");w.FlushDirty();w.SealObserverFrame();
   Row("generation",mode,VB(act)+":new4-only:freshCancel");
  }
 }
}
