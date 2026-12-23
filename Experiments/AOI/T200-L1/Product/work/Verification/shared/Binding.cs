using System;using System.Linq;using System.Reflection;using AOITest;using UnityEngine;
internal static class DomainAPI{
 internal static PredictionStrategy Mode(string arm)=>(PredictionStrategy)Enum.Parse(typeof(PredictionStrategy),arm=="N"?"DirectionalDualBoundsCommittedTime200":"DirectionalDualBoundsGrowInPlace");
 private struct Slot {internal long OldId,Id;internal IncrementalLooseGridCandidate.PresentationSourceHandle Old,Cur;}
 static IncrementalLooseGridCandidate world;static Slot[] slots=Array.Empty<Slot>();
 static void Allocate(IncrementalLooseGridCandidate g,int n){if(!ReferenceEquals(world,g)){world=g;slots=new Slot[Math.Max(32,n)];}else if(n>slots.Length)Array.Resize(ref slots,Math.Max(n,slots.Length*2));}
 public static bool Commit(IncrementalLooseGridCandidate g,int slot,long gen,long v,long frame,Bounds b,Vector3 velocity,long duration=12){
  Allocate(g,slot+1);bool ok=g.TryCommitPresentationPlan(slot,gen,v,frame,b,velocity,frame+duration,out var h);if(ok){ref var s=ref slots[slot];s.Old=s.Cur;s.OldId=s.Id;s.Cur=h;s.Id=v;}return ok;}
 static ref IncrementalLooseGridCandidate.PresentationSourceHandle Handle(int slot,long v){ref var s=ref slots[slot];if(v==s.Id)return ref s.Cur;if(v==s.OldId)return ref s.Old;throw new ArgumentException("driver supplied unknown handle");}
 public static bool Sample(IncrementalLooseGridCandidate g,int slot,long gen,long v,long frame){ref var h=ref Handle(slot,v);return g.QueuePresentationSample(in h,frame);}
 public static bool Cancel(IncrementalLooseGridCandidate g,int slot,long gen,long v){ref var h=ref Handle(slot,v);return g.CancelPresentationPlan(in h);}
 public static long Count(IncrementalLooseGridCandidate g,string key){string name=key switch{"skip"=>"TotalT200Skips","range"=>"TotalT200IssueRange","members"=>"TotalT200MemberChecks",_=>key};var p=typeof(IncrementalLooseGridCandidate).GetProperty(name);return p!=null?Convert.ToInt64(p.GetValue(g)):throw new Exception("missing public diagnostic "+name);}
}
