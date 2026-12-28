using System;using System.Linq;using System.Collections.Generic;using AOITest;using UnityEngine;
static partial class T {
 static void Life(){
   int k=0; PublicReplay.Run(Make,Rect,s=>Row("history",k++,s)); A(k==324,"truncated indexed history");
   // Three isolated universes per diagnostic stage: reading a mid-frame cannot warm the measured run or advance another observer.
   foreach(int phase in new[]{0,1,2}){var w=Make();var b=B(4,1,4);var vel=new Vector3(3,0,0);var q=B(4,1,4,2,2,2);
    w.BeginObserverFrame();A(w.QueueUpsert(2,1,b),"birth");w.FlushDirty();A(w.TryCommitPresentationPlan(2,1,8,0,b,vel,24,out var h),"issue");var prev=w.SealObserverFrame();
    var oldObserver=new AoiGridObserver(w); oldObserver.Advance(prev,q,q,true,true,true,v=>Hit(q,v));
    w.BeginObserverFrame();A(w.QueuePresentationSample(h,1),"sample1");A(w.QueuePresentationSample(h,2),"sample2 must supersede");A(!w.QueuePresentationSample(h,1),"late overwrote newer");
    string state=""; int wire=0;var wanted=b;
    if(phase>0){w.FlushDirty();wanted.center=b.center+vel*(2f/60f);}
    if(phase>1){var f=w.SealObserverFrame();A(f.HasCompleteBodyDirty&&f.IsBodyDirty(new ObserverEntityKey(2,1)),"published dirty missing");
       oldObserver.Advance(f,q,q,true,true,true,v=>{wire++;Eq(v,wanted,"observer read stale body");return true;});A(wire==1,"observer callback missing");}
    A(w.TryReadPrediction(2,1,out var a,out _,out _,out _,out _),"public pose");Eq(a,wanted,"incorrect phase body");
    A(w.TryReadDualBounds(2,1,out var db),"dual published");Eq(db.Body,wanted,"dual wrong phase");var got=new List<int>();w.Query(q,got);A(got.SequenceEqual(new[]{2}),"mid-phase query");
    try{oldObserver.Advance(prev,q,q,true,true,true,v=>true);}catch(InvalidOperationException){state="invalid-old-frame";}A(state!="","stale frame accepted");
    Row("phase",phase,VB(a)+"|"+wire+"|"+state);
   }
   // Real observer hysteresis: same alive body remains coarse Inside -> Outer-only -> Outside -> Inside; compare exact delivery transitions incl ordering.
   {var w=Make();var os=new[]{new AoiGridObserver(w),new AoiGridObserver(w)};var b=B(4,2,4);var identity=new ObserverEntityKey(3,1);
   for(int f=0;f<5;f++){w.BeginObserverFrame();if(f==0)A(w.QueueUpsert(3,1,b),"birth");w.FlushDirty();var sf=w.SealObserverFrame();
      var i=f==1?B(21,2,4,1,3,1):f==2?B(60,2,4,1,3,1):B(4,2,4,1,3,1);
      var u=f==1?B(10,2,4,30,4,4):i;int zone=f==1?1:f==2?0:2;
      for(int o=0;o<2;o++){if(o==1&&f==2)continue;var x=o==0?B(4,2,4,8,4,8):B(4,10,4,8,2,8);
       Rect(os[o],sf,i,u,x,true,true,true);A(os[o].History.GetZone(identity)==zone,"hysteresis region");A(os[o].History.IsVisible(identity)==(zone==2&&o==0),"hysteresis exposed wrong");
       if(o==1&&f==3)A(os[o].History.Rebuilt,"skipped frame must rebuild");
      }Row("lease",f,zone+":"+os[0].History.IsVisible(identity)+":"+os[1].History.IsVisible(identity));}}
   Row("session",0,"same-version-after-stop x3 independent worlds"); DeathGeneration(); SharedBody();
 }
 static void SharedBody(){var w=Make();var b=B(4,2,4);var vel=new Vector3(3,0,0);var q=B(4,2,4,5,5,5);
   w.BeginObserverFrame();A(w.QueueUpsert(35,1,b),"birth");w.FlushDirty();A(w.TryCommitPresentationPlan(35,1,1,0,b,vel,24,out var h),"issue");w.SealObserverFrame();
   var v=b;v.center=b.center+vel*(1f/60f);var z=w.TotalActualBodyWrites;
#if VARIANT
   var sb=w.TotalSampleBoxes;var cw=w.TotalCenterWrites;
#endif
   w.BeginObserverFrame();A(w.QueuePresentationSample(h,1),"ordinary sample");w.FlushDirty();var f=w.SealObserverFrame();
   var sig=new ObserverEntityKey(35,1);var found=new List<int>();w.Query(q,found);A(found.SequenceEqual(new[]{35}),"space query");int cb=0;
   foreach(var o in new[]{new AoiGridObserver(w),new AoiGridObserver(w)}){o.Advance(f,q,q,true,true,true,x=>{cb++;Eq(v,x,"reused wrong B");return Hit(q,x);});A(o.History.IsVisible(sig),"lost same-frame exact");}
   A(w.TryReadPrediction(35,1,out var publicB,out _,out _,out _,out _),"current read");Eq(v,publicB,"current B");A(cb==2&&w.TotalActualBodyWrites-z==1,"repeated B publication");
#if VARIANT
   long bs=w.TotalSampleBoxes-sb, cs=w.TotalCenterWrites-cw;A(bs==(L?0:1)&&cs==(L?1:0),"unexpected safe-path sample geometry");
#else
   long bs=-1,cs=-1;
#endif
   Work(new{kind="share",callbacks=cb,queryHits=found.Count,sampleBoxes=bs,centerWrites=cs,writes=w.TotalActualBodyWrites-z});
   Row("share",0,VB(publicB)+":query1:callbacks2:publish1");
 }
}
