using System;using System.Collections.Generic;using System.Collections;using System.Linq;using System.Reflection;using AOITest;using UnityEngine;
internal static class IndependentTrace {
 static int assertions,fails,groups; static List<Fixture> worlds=new List<Fixture>();static string arm="N";
 static Vector3 V(float x=0,float y=0,float z=0)=>new Vector3(x,y,z);static Bounds B(float x,float z=4,float size=.5f)=>new Bounds(V(x,0,z),V(size,1,size));
 static Bounds Camera(float x,float z)=>new Bounds(V(x,0,z),V(.1f,4,1));
 static bool BoxEq(Bounds x,Bounds y)=>x.center.Equals(y.center)&&x.size.Equals(y.size);
 static bool Fits(Bounds a,Bounds b)=>a.min.x<=b.min.x&&a.max.x>=b.max.x&&a.min.y<=b.min.y&&a.max.y>=b.max.y&&a.min.z<=b.min.z&&a.max.z>=b.max.z;
 static void C(bool ok,string t){assertions++;if(!ok)throw new Exception(t);}static void Run(string name,Action act){groups++;try{worlds.Clear();act();foreach(var q in worlds)q.EndCheck();Console.WriteLine("PASS "+name);}catch(Exception e){fails++;Console.WriteLine("FAIL "+name+" "+e.GetBaseException().Message);}}
 class Fixture{
  public IncrementalLooseGridCandidate g;public AoiGridObserver l,r;public Bounds body;public TestCommand cmd;public long gen=1,ver;public Bounds v1,v2; public bool open=true; public void Next(){EndCheck();g.BeginObserverFrame();open=true;}
  public Fixture(float x,float z=4,float width=.5f,float margin=.25f){body=B(x,z,width);v1=Camera(x,z);float edge=8*((float)Math.Floor(x/8f)+1);v2=Camera(edge+.05f,z);g=new IncrementalLooseGridCandidate(fatMargin:margin,predictionWindowMs:200,predictionStrategy:DomainAPI.Mode(arm));g.BeginObserverFrame();C(g.QueueUpsert(0,gen,body),"seed");g.FlushDirty();l=new AoiGridObserver(g);r=new AoiGridObserver(g);worlds.Add(this);}
  public IncrementalLooseGridCandidate.DualBoundsSnapshot Snap(){C(g.TryReadDualBounds(0,gen,out var s),"snapshot");return s;}
  public long Val(string key)=>DomainAPI.Count(g,key);
  public void EndCheck(){if(!open)return;open=false;var mf=g.SealObserverFrame();var s=Snap();C(BoxEq(s.Body,body)&&Fits(s.FormalFat,body),"actual in registered A");foreach(var q in new[]{(l,v1),(r,v2)}){var cam=q.Item2;var outer=cam;outer.Expand(.5f);q.Item1.Advance(mf,cam,outer,true,true,false,x=>x.Intersects(cam));C(q.Item1.History.IsVisible(new ObserverEntityKey(0,gen))==body.Intersects(cam),"observer exact");var ids=new List<int>();g.QueryBucketMembers(cam,ids);C(!body.Intersects(cam)||ids.Contains(0),"miss conservative");g.Query(cam,ids);C(ids.Contains(0)==body.Intersects(cam),"exact independent query");}}
  public void Start(long f,Vector3 v){cmd=new TestCommand(++ver,f,body,v);C(DomainAPI.Commit(g,0,gen,cmd.Id,f,body,v),"accept governed plan");}
  public void Step(int f){Next();C(DomainAPI.Sample(g,0,gen,cmd.Id,f),"governed actual f="+f);body=cmd.Eval(f);g.FlushDirty();}
  public void Empty(){Next();g.FlushDirty();}
 }
 static void Tr(int type,float x,float z,float size,float margin,Vector3 v,int firstNewCell=-1){
  var w=new Fixture(x,z,size,margin);var g=w.g;var s0=w.Snap();long guard0=w.Val("skip"),ri0=g.TotalSpatialReindexes;w.Start(0,v);long preWrite=g.TotalActualBodyWrites;var init=w.Snap();if(arm=="N"&&type<4){C(g.TryReadPresentationWindow(0,1,out var sched)&&sched.Certified,"missing issued window");C(sched.Branch==type,"wrong branch "+sched.Branch+" not "+type);if(type<3)C(sched.DueFrame==12,"not a full window");else if(firstNewCell>0)C(sched.DueFrame<=firstNewCell,"due past first noncovered publication");}
  C(g.TotalSpatialReindexes==ri0,"P must not formally register a future grid");int fast=0,oldAExitFast=0,newCellChanges=0;
  for(int f=1;f<=12;f++){long sk=w.Val("skip"),p=g.TotalDualAreaChecks,a=g.TotalDualActualFormalChecks,m=w.Val("members"),rg=w.Val("range"),ri=g.TotalSpatialReindexes,wr=g.TotalActualBodyWrites;w.Step(f);
   bool skip=w.Val("skip")>sk;var s=w.Snap();if(skip){fast++;if(!Fits(s0.FormalFat,w.body))oldAExitFast++;C(g.TotalDualAreaChecks==p&&g.TotalDualActualFormalChecks==a&&w.Val("members")==m&&w.Val("range")==rg,"geometry hidden inside fast path "+f);C(ri==g.TotalSpatialReindexes,"skip changed registered members");}
   C(g.TotalActualBodyWrites==wr+1,"must publish once "+f);if(g.LastBucketAdds+g.LastBucketRemoves>0)newCellChanges++;
   if(firstNewCell>0&&f<firstNewCell)C(g.LastBucketAdds==0&&g.LastBucketRemoves==0&&g.TotalSpatialReindexes==ri,"actual B still inside original G; premature Reindex/bucket write at f="+f+" minX="+w.body.min.x);
   if(firstNewCell>0&&f==firstNewCell)C(!skip,"first crossing unverified");
   if(f==12)C(!skip,"half-open end borrowed");if(type==1||type==2)C(f==12||skip,"in-window ordinary sample failed to skip "+f);
   Console.WriteLine($"POINT,{type},{x:R},{f},real={w.body.center.x:R},aMax={s.FormalFat.max.x:R},fast={skip},p={g.TotalDualAreaChecks-p},a={g.TotalDualActualFormalChecks-a},range={w.Val("range")-rg},member={w.Val("members")-m},ri={g.TotalSpatialReindexes-ri},adds={g.LastBucketAdds},removes={g.LastBucketRemoves}");
  }
  if(type==1||type==2){C(fast==11,"need eleven interior steps, not a single middle step");C(BoxEq(init.FormalFat,s0.FormalFat)==(type==1),"whole branch formal-growth mismatch");C(newCellChanges==0,"full coverage caused a bucket change");}
  if(type==3){C(fast>0,"positive safe prefix missing");C(oldAExitFast>0,"not actually bridging B outside old A");}
  if(type==4)C(fast==0,"Large cannot issue proof");
 }

 static void SignedFace(float edge,int sign,bool useZ) {
 float origin=edge-sign*.75f;
 var w=new Fixture(useZ?4:origin,useZ?origin:4,.5f,.25f);var g=w.g; w.v2=Camera(useZ?4:edge+sign*.04f,useZ?edge+sign*.04f:4);w.Start(0,useZ?V(0,0,sign*5):V(sign*5));long riInitial=g.TotalSpatialReindexes;var lastA=w.Snap();
 for(int f=1;f<=7;f++){long ri=g.TotalSpatialReindexes,wr=g.TotalActualBodyWrites;w.Step(f);var s=w.Snap();float lo=useZ?w.body.min.z:w.body.min.x,hi=useZ?w.body.max.z:w.body.max.x;int oldCell=(int)Math.Floor(origin/8),realCell=(int)Math.Floor((sign<0?lo:hi)/8);
 Console.WriteLine($"EDGE,axis={(useZ?"z":"x")},edge={edge},sign={sign},f={f},min={lo:R},max={hi:R},oldCell={oldCell},realCell={realCell},ri={g.TotalSpatialReindexes-ri},add={g.LastBucketAdds},del={g.LastBucketRemoves},revchange={s.FatRevision-lastA.FatRevision}");
 if(f==6)C((sign<0?lo:hi)==edge,"endpoint should be exactly representable");
 if(realCell==oldCell){C(g.TotalSpatialReindexes==riInitial&&g.LastBucketAdds==0&&g.LastBucketRemoves==0,"registered before G actually changed");if(!Fits(lastA.FormalFat,w.body))C(s.FatRevision>lastA.FatRevision&&Fits(s.FormalFat,w.body)&&Fits(s.FormalFat,lastA.FormalFat),"due failed actual-only metadata growth");}
 else if(f==(sign<0?7:6)){C(g.TotalSpatialReindexes==ri+1&&g.LastBucketAdds>0,"first true crossing cannot be lost");}
 C(g.TotalActualBodyWrites==wr+1,"due published twice");lastA=s;}
 }

 static int[] MemberXs(Fixture w){object en=((IDictionary)w.g.GetType().GetField("entries",BindingFlags.Instance|BindingFlags.NonPublic).GetValue(w.g))[0];var map=(IDictionary)en.GetType().GetField("Members").GetValue(en);return map.Keys.Cast<object>().Select(k=>(int)k.GetType().GetField("X").GetValue(k)).Distinct().OrderBy(i=>i).ToArray();}
 static void Multiple(bool onlyInternal,bool sparse){float start=7.875f,speed=onlyInternal?5:96;var w=new Fixture(start);w.v1=Camera(7.9f,4);w.v2=Camera(onlyInternal?8.75f:24.05f,4);long old=w.g.TotalSpatialReindexes;int[] init=MemberXs(w);C(init.SequenceEqual(new[]{0,1}),"real body formally spans exactly x buckets 0,1");w.Start(0,V(speed));C(MemberXs(w).SequenceEqual(init)&&w.g.TotalSpatialReindexes==old,"plan wrote missing bucket at t0");
 C(w.g.TryReadPresentationWindow(0,1,out var ticket)&&ticket.Certified,"legitimate multi-bucket plan");C(ticket.Branch==(onlyInternal?2:3),"multi branch "+ticket.Branch);C((int)Math.Floor(ticket.PredictionMax.x/8)==(onlyInternal?1:3),"future sweep doesn't touch expected cells");
 var frameSet=sparse?new[]{12}:Enumerable.Range(1,12).ToArray();foreach(var f in frameSet){var before=MemberXs(w);long n=w.g.TotalSpatialReindexes,sk=w.Val("skip");w.Step(f);var after=MemberXs(w);int low=(int)Math.Floor(w.body.min.x/8),high=(int)Math.Floor(w.body.max.x/8);
 for(int k=low;k<=high;k++)C(after.Contains(k),"current body missing actual bucket "+k);
 if(onlyInternal||f<5){C(w.g.TotalSpatialReindexes==old&&after.SequenceEqual(init)&&w.g.LastBucketAdds+w.g.LastBucketRemoves==0,"crossing inside registered G must not rewrite");if(f<12)C(w.Val("skip")==sk+1,"interior should skip");}
 if(!onlyInternal&&!sparse){if(f<5)C(!after.Contains(2)&&!after.Contains(3),"invented new G");
 if(f==5){C(high==2&&!before.Contains(2)&&after.Contains(2)&&!after.Contains(3)&&w.g.LastBucketAdds>0,"first real external bucket not reconciled");}
 if(f<10)C(!after.Contains(3),"third external face registered before actual");if(f==10)C(high==3&&after.Contains(3)&&w.g.LastBucketAdds>0,"second external bucket missing");}
 if(sparse)C(!after.Contains(2)&&after.Contains(3)&&w.g.TotalSpatialReindexes==n+1,"late sample added unoccupied intermediate cell");
 Console.WriteLine($"MULTI,internal={onlyInternal},sparse={sparse},f={f},actual={low}:{high},members={string.Join(":",after)},skip={w.Val("skip")-sk},ri={w.g.TotalSpatialReindexes-n},add={w.g.LastBucketAdds},del={w.g.LastBucketRemoves}");}
 }
 static void CancelTest(bool reverse){var w=new Fixture(7.25f);w.Start(0,V(5));w.Step(1);w.Step(2);w.Step(3);var real=w.body;long prior=w.cmd.Id;C(DomainAPI.Cancel(w.g,0,1,prior),"interrupt");w.Start(3,reverse?V(-5):V(0));C(!DomainAPI.Sample(w.g,0,1,prior,4),"old version accepted");for(int i=4;i<=15;i++)w.Step(i);C(w.g.LastBucketAdds==0&&w.g.LastBucketRemoves==0,"predictive crossing on reversal");
 }
 static void NoFuture(){var w=new Fixture(7.25f);w.Start(0,V(5));w.Step(1);long wr=w.g.TotalActualBodyWrites;var s=w.Snap();w.g.AdvancePresentationClock(16);for(int i=0;i<16;i++)w.Empty();C(w.g.TryReadPresentationWindow(0,1,out var t)&&!t.Certified,"expired ticket on idle clock");C(w.g.TotalActualBodyWrites==wr&&BoxEq(w.Snap().Body,s.Body),"clock advanced without real publication");}
 static void CausalFork(){ulong[] trace(bool turn){var w=new Fixture(7.25f);w.Start(0,V(5));var h=new List<ulong>();for(int i=1;i<=12;i++){if(i==7&&turn){DomainAPI.Cancel(w.g,0,1,w.cmd.Id);w.Start(6,V(-5));}w.Step(i);var s=w.Snap();h.Add(unchecked((ulong)BitConverter.SingleToInt32Bits(w.body.center.x)+(ulong)w.g.TotalSpatialReindexes*1664525+(ulong)w.Val("skip")*1009+(ulong)BitConverter.SingleToInt32Bits(s.FormalFat.max.x)));}return h.ToArray();}
 var x=trace(false);var y=trace(true);C(x.Take(6).SequenceEqual(y.Take(6)),"prefix leaks future decisions");C(x.Skip(6).Where((z,i)=>z!=y[6+i]).Any(),"fork that failed to change input");}
 static void Late(){var w=new Fixture(7.25f);w.Start(0,V(5));w.Step(2);w.Step(4);w.Step(9);C(w.body.max.x>8,"late first cross");}
 static void LegacySource(){var w=new Fixture(4);long sk=w.Val("skip");Bounds b=w.body;for(int i=0;i<18;i++){float x=4+i/128f;b.center=V(x,0,4);w.Next();C(w.g.QueueMotionUpsert(0,1,b,V(.5f),i/3,i+2,PredictionInvalidation.None,i,i/3+1),"legacy received observation");w.body=b;w.g.FlushDirty();w.EndCheck();}C(w.Val("skip")==sk,"borrowed undisclosed future from old lane");}

 static void Handoff(int order){
  var w=new Fixture(3);var g=w.g;w.Next();
  Bounds x=B(3),y=B(3.046875f),z=B(3.09375f);
  Bounds Inter(Bounds a,Bounds b,float t)=>new Bounds(a.center+(b.center-a.center)*t,a.size);
  C(g.RegisterMotionSegment(0,1,x,y,V(.9375f),0,1),"receive old seg");
  for(int i=0;i<3;i++){if(i>0)w.Next();C(g.QueueCertifiedSample(0,1,1,i,i+1,(i+1)/3f),"real old sample");w.body=Inter(x,y,(i+1)/3f);g.FlushDirty();if(i==0)C(g.RegisterTrustedClockAnchor(0,1,0,1,2),"clock");}
  w.Next();C(g.RegisterMotionSegment(0,1,y,z,V(.9375f),1,2),"next old segment");C(g.QueueCertifiedSample(0,1,2,3,4,1/3f),"segment begins");w.body=Inter(y,z,1/3f);g.FlushDirty();w.Start(3,V(-.5f));w.Next();long wr=g.TotalActualBodyWrites,sk=w.Val("skip");
  bool old=false,news=false;
  if(order==0)old=g.QueueCertifiedSample(0,1,2,4,6,2f/3);
  if(order==1){news=DomainAPI.Sample(g,0,1,w.ver,4);C(news,"pending governed input");old=g.QueueCertifiedSample(0,1,2,4,6,2f/3);}
  if(order==2){old=g.QueueCertifiedSample(0,1,2,4,6,2f/3);news=DomainAPI.Sample(g,0,1,w.ver,4);}
  var expected=(order==2&&news)||(!old&&news)?w.cmd.Eval(4):old?Inter(y,z,2f/3):w.body;g.FlushDirty();
  g.TryReadPresentationWindow(0,1,out var t);var got=w.Snap().Body;Console.WriteLine($"MIXED,order={order},offOrOn={arm},oldAccepted={old},newAccepted={news},actual={got.center.x:R},expected={expected.center.x:R},writes={g.TotalActualBodyWrites-wr},active={t.Active},fast={w.Val("skip")-sk}");
  C(!old,"pre-existing 50ms callback accepted after source ownership change");if(order>0)C(news,"ignored stale callback revoked authorized pending sample");C(t.Active,"ignored stale callback revoked T200");
  C(g.TotalActualBodyWrites-wr==(old||news?1:0),"coalesced conflicting old/new samples wrote more than once");
  C(BoxEq(got,expected),"last accepted real publication lost");if(old){C(!t.Certified&&!t.Active,"old sample accepted but new plan remains live");if(order==2)C(!news,"old accepted but stale new handle reclaimed source");}
  w.body=expected;
 }
 static void ArtificialHole(){
  var w=new Fixture(7.5f,7.5f,4.5f,.25f);object en=((IDictionary)w.g.GetType().GetField("entries",BindingFlags.Instance|BindingFlags.NonPublic).GetValue(w.g))[0];
  var map=(IDictionary)en.GetType().GetField("Members").GetValue(en);C(map.Count>=4,"fixture has grid rectangle");object k=map.Keys.Cast<object>().First();var saved=map[k];map.Remove(k);
  try {w.Start(0,V(3));C(w.g.TryReadPresentationWindow(0,1,out var window)&&!window.Certified,"missed hole issued optimistic promise");}finally{map[k]=saved;}
 }

 static void FreshOld(bool pending,bool newAfter){
 var w=new Fixture(4);w.Start(0,V(5));w.Step(1);w.Next();long wr=w.g.TotalActualBodyWrites;
 if(pending)C(DomainAPI.Sample(w.g,0,1,w.cmd.Id,2),"governed queue before takeover");
 var start=w.body;var end=start;end.center=end.center+V(-.3f);
 C(w.g.RegisterMotionSegment(0,1,start,end,V(-6),2,8,PredictionInvalidation.None,true),"new separately authorized 50ms source takes over");
 if(!newAfter)C(!DomainAPI.Sample(w.g,0,1,w.cmd.Id,3),"superseded prediction before new sample");
 C(w.g.QueueCertifiedSample(0,1,8,6,10,.5f),"fresh legal 50ms sample");
 if(newAfter)C(!DomainAPI.Sample(w.g,0,1,w.cmd.Id,7),"superseded prediction after new sample");
 w.body=new Bounds(start.center+(end.center-start.center)*.5f,start.size);w.g.FlushDirty();w.EndCheck();
 C(w.g.TotalActualBodyWrites==wr+1,"competing transition did not publish exactly once");C(w.g.TryReadPresentationWindow(0,1,out var z)&&!z.Active&&!z.Certified,"old plan survived fresh source");
 }
 static void ExtraChecks() {
 Run("two Fine registered cells, internal line only",()=>Multiple(true,false));Run("two further Fine cells forecast: first and second actual transitions",()=>Multiple(false,false));Run("one delayed real sample leaps occupied and intermediary cells",()=>Multiple(false,true));
 foreach(float edge in new[]{0f,-8f,8f})foreach(int sign in new[]{-1,1})foreach(bool z in new[]{true,false})Run("A1 truthful due edge="+edge+" sign="+sign+" z="+z,()=>SignedFace(edge,sign,z));
 foreach(bool pending in new[]{true,false})foreach(bool last in new[]{true,false})Run("fresh legacy source pending="+pending+",late="+last,()=>FreshOld(pending,last));
 Run("old segment->new plan; delayed sample alone",()=>Handoff(0));Run("new pending before delayed old sample",()=>Handoff(1));Run("delayed old before next plan sample",()=>Handoff(2));Run("missing actual G member rejects rectangle proof",ArtificialHole);

 Run("input too short no accepted 200ms plan",()=>{var w=new Fixture(4);C(!DomainAPI.Commit(w.g,0,1,1,0,w.body,V(3),3),"50ms invented a commitment");});
 Run("false seed and invalid source values",()=>{var w=new Fixture(4);C(!DomainAPI.Commit(w.g,0,1,1,0,B(4.125f),V(3)),"different real starting pose");C(!DomainAPI.Commit(w.g,0,1,1,0,w.body,V(float.NaN)),"NaN controller speed");C(!DomainAPI.Commit(w.g,0,2,1,0,w.body,V(3)),"wrong generation");});
 Run("stale frame/id cannot publish twice",()=>{var w=new Fixture(4);w.Start(0,V(5));w.Step(1);long wr=w.g.TotalActualBodyWrites;C(!DomainAPI.Sample(w.g,0,1,w.cmd.Id,1),"repeated time accepted");w.Empty();C(w.g.TotalActualBodyWrites==wr,"rejected duplicate wrote body");});
 Run("lost session cannot authorize old handle",()=>{var w=new Fixture(4);w.Start(0,V(5));w.Step(1);w.g.AbortObserverTracking();w.l=new AoiGridObserver(w.g);w.r=new AoiGridObserver(w.g);w.open=false;w.Next();long sk=w.Val("skip");bool ok=DomainAPI.Sample(w.g,0,1,w.cmd.Id,2);if(ok)w.body=w.cmd.Eval(2);w.g.FlushDirty();w.EndCheck();C(w.Val("skip")==sk,"lost session fast-published");});
 Run("ordinary attribute changed not motion",()=>{var w=new Fixture(4);w.Start(0,V(5));long n=w.Val("TotalT200PlanBuilds");int hp=100;for(int f=1;f<=11;f++){if(f%3==0)hp-=1;w.Step(f);}C(hp==97&&w.Val("TotalT200PlanBuilds")==n,"non-geometric attribute renewed plan");});
 Run("arbitrary real teleport cannot use known plan",()=>{var w=new Fixture(4);w.Start(0,V(5));w.Step(1);long sk=w.Val("skip");w.Next();var b=B(44,4,2);C(w.g.QueueMotionUpsert(0,1,b,V(-3),2,4,PredictionInvalidation.AuthorityCorrection,2,2),"external genuine B");w.body=b;w.g.FlushDirty();w.EndCheck();C(sk==w.Val("skip"),"replacement skipped equality");w.Next();C(!DomainAPI.Sample(w.g,0,1,w.cmd.Id,3),"old handle revived");});
 Run("slot replacement cannot use previous plan",()=>{var w=new Fixture(4);w.Start(0,V(5));w.Step(1);w.Next();C(w.g.QueueRemove(0,1),"despawn");C(w.g.QueueUpsert(0,2,B(33)),"new generation");w.gen=2;w.body=B(33);w.g.FlushDirty();w.EndCheck();w.Next();C(!DomainAPI.Sample(w.g,0,1,w.cmd.Id,2),"old handle reached reused slot");});
 Run("two promised samples coalesce to latest",()=>{var w=new Fixture(4);w.Start(0,V(5));w.Next();w.body=w.cmd.Eval(2);long wr=w.g.TotalActualBodyWrites;C(DomainAPI.Sample(w.g,0,1,w.ver,1)&&DomainAPI.Sample(w.g,0,1,w.ver,2),"valid two enqueues");w.g.FlushDirty();w.EndCheck();C(w.g.TotalActualBodyWrites==wr+1,"more than once or lost latest");});
 Run("turn at boundary before touching target",()=>{var w=new Fixture(7.25f);w.Start(0,V(5));for(int f=1;f<=5;f++)w.Step(f);C(w.body.max.x<8,"should approach right edge only");long ri=w.g.TotalSpatialReindexes;C(DomainAPI.Cancel(w.g,0,1,w.ver),"cancel");w.Start(5,V(-5));for(int f=6;f<=11;f++)w.Step(f);C(w.body.max.x<8&&w.g.TotalSpatialReindexes==ri,"abandoned rightward crossing wrote buckets");});
 Run("external ordinary real B cannot masquerade",()=>{var w=new Fixture(7.25f);w.Start(0,V(5));w.Step(2);long sk=w.Val("skip");var p=B(-14);w.Next();C(w.g.QueueMotionUpsert(0,1,p,V(5),5,100,PredictionInvalidation.None,4,100),"submit external realized B");w.body=p;w.g.FlushDirty();w.EndCheck();C(sk==w.Val("skip"),"generic sample borrowed plan ticket");});
 }
 static int Main(string[] args){arm=args.Length>0?args[0]:"N";if(args.Length>1&&args[1]=="handoff"){for(int n=0;n<3;n++){var k=n;Run("old 50ms source dispatch "+n,()=>Handoff(k));}foreach(bool pending in new[]{true,false})foreach(bool last in new[]{true,false})Run("valid new 50ms takeover",()=>FreshOld(pending,last));Console.WriteLine($"groups={groups} integer_assertions={assertions} failed={fails}");return fails==0?0:1;}Run("P subset A 200ms",()=>Tr(1,4,4,.5f,1.25f,V(5)));Run("P extends A inside G 200ms",()=>Tr(2,4,4,.5f,.25f,V(5)));Run("stationary",()=>Tr(1,4,4,.5f,.5f,V()));Run("negative coordinate",()=>Tr(2,-4,-4,.5f,.25f,V(-5)));Run("diagonal",()=>Tr(2,4,4,.5f,.25f,V(3,0,4)));Run("G prefix straight exact",()=>Tr(3,7.25f,4,.5f,.25f,V(5),6));Run("G prefix diagonal corner",()=>Tr(3,7.25f,7.25f,.5f,.25f,V(5,0,5),6));Run("G prefix negative direction",()=>Tr(3,.75f,4,.5f,.25f,V(-5),7));Run("coarse real members",()=>Tr(1,4,4,45,1.25f,V(5)));Run("large no finite certificate",()=>Tr(4,4,4,600,.25f,V(5)));Run("reverse",()=>CancelTest(true));Run("stop without predicted cross",()=>CancelTest(false));Run("two future forks",CausalFork);Run("no samples do not move body",NoFuture);Run("late between samples",Late);Run("legacy 50ms cannot issue 200ms certificate",LegacySource);ExtraChecks();Console.WriteLine($"groups={groups} integer_assertions={assertions} failed={fails}");return fails==0?0:1;}
}
