using System;using System.Linq;using System.Text.Json;using System.Collections.Generic;using AOITest;using UnityEngine;
static partial class T {
 static void Geo(){for(int j=0;j<38;j++) {
  var w=Make();Bounds b=B(4,2,4),v=B(4,2,4,8,4,8);float off=0;bool custom=false,expected=true,virtualR=false;
  // Independent table of reachable worlds; no fabricated or patched private membership.
  switch(j){
   case 0:break;case 1:b=B(20,2,4);expected=false;break;
   case 2:b=B(8.75f,2,4);expected=false;break;case 3:b=B(8.25f,2,4);break;
   case 4:b=B(8.125f,2,4);break;case 5:b=B(-.25f,2,4);break;
   case 6:b=B(-.375f,2,4);expected=false;break;case 7:b=B(4,4.25f,4);break;
   case 8:b=B(4,4.375f,4);expected=false;break;case 9:b=B(4,-.25f,4);break;
   case 10:b=B(4,-.375f,4);expected=false;break;case 11:b=B(-4,2,-4);v=B(-4,2,-4,8,4,8);break;
   case 12:b=B(4,2,4);custom=true;expected=false;break;case 13:b=B(12,2,12);custom=true;break;
   case 14:b=B(4,2,4,72,2,24);break;case 15:b=B(4,2,4,270,2,270);break;
   case 16:b=B(7.9375f,2,4,.125f,.5f,.5f);off=-.125f;break;
   case 17:b=B(4,2,4);virtualR=true;break;
   default:{int t=j-18;float a=(t%5-2)*.125f;b=B(8.25f+a,2,4);expected=a<=0;
    if(t>=5&&t<10){b=B(-.25f-a,2,4);expected=a<=0;}
    if(t>=10&&t<15){b=B(4,4.25f+a,4);expected=a<=0;}
    if(t>=15){b=B(4,2,8.25f+a);expected=a<=0;}break;}
  }
  var o=new AoiGridObserver(w);w.BeginObserverFrame();A(w.QueueUpsert(23,1,b),"spawn");w.FlushDirty();var frame=w.SealObserverFrame();
  A(w.TryReadPrediction(23,1,out var pub,out var fat,out _,out _,out _),"snapshot");Eq(b,pub,"real B");var members=ActualG(w,frame,23,1,fat);
  var rough=B(b.center.x,2,b.center.z,virtualR?100000:2,1000,virtualR?100000:2);
  var outer=rough; int calls=0;bool seen=false;
  if(custom) o.Advance(frame,rough,outer,true,true,true,x=>{calls++;Eq(x,b,"legacy callback payload");return j==13;});
  else {if(j==16){v.center=v.center+new Vector3(off,0,0);expected=true;}Rect(o,frame,rough,outer,v,true,true,true);}
  seen=o.History.IsVisible(new ObserverEntityKey(23,1));A(custom?calls==1:calls==0,"wrong callback cardinality");
  A(seen==expected && (custom||Hit(b,v)==seen),"unexpected visibility "+j);A(o.UsedFallback==virtualR,"unproven virtual case "+j);
  var l=w.GetLayer(23);if(j==14)A(l==1 && members.Count>1,"no real promoted coarse fixture");if(l<2)A(members.Count>0,"no real fine/coarse member");if(j==17)A(members.Count==1&&o.UsedFallback,"virtual fixture not activated");
  
#if VARIANT
  string route="legacy";
  int width=l==0?8:32;var lo=v.min;var hi=v.max;
  bool allfull=members.Count>0&&members.All(k=>k.X*width>=lo.x && (k.X+1)*width<=hi.x && k.Z*width>=lo.z && (k.Z+1)*width<=hi.z);
  bool allout=members.Count>0&&members.All(k=>(k.X+1)*width<lo.x || k.X*width>hi.x || (k.Z+1)*width<lo.z || k.Z*width>hi.z);
  if(G&&!custom){A(w.TotalRectCalls==1,"no classifier call");A(w.TotalFull+w.TotalOut==o.ClassifiedTests && o.ClassifiedTests+o.ExactBodyReads==1,"invalid classifier counters");
    if(o.ClassifiedTests>0)A(l<2&&((allfull&&w.TotalFull==1)||(allout&&w.TotalOut==1)),"unsafe proof"); 
    if(j==0||j==1)A(o.ClassifiedTests==1,"unexercised full/out");if(j==15)A(o.ExactBodyReads==1,"large must use B");
    if(w.TotalObserverRectangleProofPasses>0)A(w.TotalObserverNominalCoveredMembers==members.Count,"nominal != real G cardinality");
    // In this revision the rectangle path visits no member key directly; ActualG above is a deliberately independent, positive bucket-read calibration.
    A(w.TotalKeys==0,"unexpected actual key iteration, investigate");route=o.ClassifiedTests>0?(allfull?"full":"out"):"exact";
  }else{A(w.TotalRectCalls==0&&o.ExactBodyReads==1,"legacy must read real B");}
  Work(new{kind="geometry",j,o.UsedFallback,route,nominal=w.TotalObserverNominalCoveredMembers,actualKeyReads=w.TotalKeys,proofSuccess=w.TotalObserverRectangleProofPasses,observedActualMembers=members.Count,full=w.TotalFull,outside=w.TotalOut,mixed=w.TotalObserverRectangleProofPasses-w.TotalFull-w.TotalOut,fallback=w.TotalRectCalls-w.TotalObserverRectangleProofPasses,o.ExactBodyReads});
#endif
  Row("geo",j,$"{j}:{seen}:{calls}:{l}:{GStr(members)}:{o.UsedFallback}");
 }PredictionCounters();}
}

