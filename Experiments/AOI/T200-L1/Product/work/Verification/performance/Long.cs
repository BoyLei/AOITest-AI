using System; using System.IO; using System.Linq; using System.Collections.Generic; using System.Diagnostics; using System.Reflection; using System.Globalization; using AOITest; using UnityEngine;
internal static class KnownPlanPerf {
 static ulong H(ulong a,long x)=>unchecked((a^(ulong)x)*1099511628211UL);
 static Bounds Box(float x,float z,float n)=>new Bounds(new Vector3(x,0,z),new Vector3(n,12,n));
 static bool Exact(Bounds a,Bounds b)=>a.min.x<=b.max.x&&a.max.x>=b.min.x&&a.min.y<=b.max.y&&a.max.y>=b.min.y&&a.min.z<=b.max.z&&a.max.z>=b.min.z;
 static double Ms(long n)=>n*1000d/Stopwatch.Frequency;
 static PropertyInfo[] Counters()=>typeof(IncrementalLooseGridCandidate).GetProperties().Where(v=>v.CanRead&&v.Name.StartsWith("Total")&&(v.PropertyType==typeof(long)||v.PropertyType==typeof(int))).OrderBy(v=>v.Name).ToArray();
 static long[] Read(IncrementalLooseGridCandidate g,PropertyInfo[] ps){var x=new long[ps.Length];for(int i=0;i<x.Length;i++)x[i]=Convert.ToInt64(ps[i].GetValue(g));return x;}
 static int Main(string[] args){CultureInfo.CurrentCulture=CultureInfo.InvariantCulture;string dst=args[0],arm=args[1];int n=int.Parse(args[2]),seed=int.Parse(args[3]),warm=int.Parse(args[4]),samples=int.Parse(args[5]);var ps=Counters();var ctl=new CausalController(n,seed);
 var g=new IncrementalLooseGridCandidate(predictionWindowMs:200,predictionStrategy:DomainAPI.Mode(arm));
 string mode=Environment.GetEnvironmentVariable("AOI_MODE")??"N";
 g.Narrow=mode.Contains("L");bool classify=mode.Contains("G"),dirty=!mode.Contains("D");
 var a=new AoiGridObserver(g);var b=new AoiGridObserver(g);float mid=(float)Math.Ceiling(Math.Sqrt(n))*.75f; var ai=Box(mid,mid,24);var ao=ai;ao.Expand(8);var bi=Box(mid*.5f,mid*.5f,20);var bo=bi;bo.Expand(8);Func<Bounds,bool> af=x=>Exact(x,ai),bf=x=>Exact(x,bi);
 var line=new StreamWriter(dst);line.WriteLine("n,seed,tick,command_count,samples,trace,truth,main_truth,remote_truth,main_extra,remote_extra,adds,removes,obs_exact,obs_body_reads,obs_classified,begin_ms,samples_ms,flush_ms,command_ms,seal_ms,query_ms,full_ms,bytes,"+string.Join(",",ps.Select(p=>p.Name)));var prev=Read(g,ps);
 for(int f=0;f<warm+samples;f++){
  ctl.Settle(f); // reference independent of product and not part of its registered trajectory cost.
  long al=GC.GetAllocatedBytesForCurrentThread(),t0=Stopwatch.GetTimestamp();g.BeginObserverFrame(true,dirty);long t1=Stopwatch.GetTimestamp();
  int submitted=0,actuals=0;
  if(f==0)for(int i=0;i<n;i++){if(!g.QueueUpsert(i,1,ctl.Actual[i]))throw new Exception("initial admission");}
  if(f>0)for(int i=0;i<n;i++){var p=ctl.Active[i];if(!DomainAPI.Sample(g,i,1,p.Id,f))throw new Exception("sample denied "+arm+" "+i+" "+f);actuals++;}
  long t2=Stopwatch.GetTimestamp();g.FlushDirty();long t3=Stopwatch.GetTimestamp();
  if(f%12==0)for(int i=0;i<n;i++){if(!ctl.Submit(f,i))throw new Exception("control absent");var p=ctl.Active[i];if(!DomainAPI.Commit(g,i,1,p.Id,f,p.B0,p.V))throw new Exception("commit denied "+arm+" "+i+" "+f);submitted++;}
  long t4=Stopwatch.GetTimestamp(); var frame=g.SealObserverFrame();long t5=Stopwatch.GetTimestamp(); if(classify){a.AdvanceBox(frame,ai,ao,ai); b.AdvanceBox(frame,bi,bo,bi);}
 else {a.Advance(frame,ai,ao,true,true,false,af);b.Advance(frame,bi,bo,true,true,false,bf);} long t6=Stopwatch.GetTimestamp(),bytes=GC.GetAllocatedBytesForCurrentThread()-al;
  ulong th=14695981039346656037UL,truth=th;int ma=0,mb=0,ea=0,eb=0;
  for(int i=0;i<n;i++){var actual=ctl.Actual[i];if(!g.TryReadPrediction(i,1,out var body,out var fat,out _,out _,out _)||!actual.center.Equals(body.center)||!actual.size.Equals(body.size))throw new Exception($"published actual mismatch {arm} {i}/{f} actual= {actual.center.x:R} got={body.center.x:R}");var key=new ObserverEntityKey(i,1);bool ax=Exact(actual,ai), bx=Exact(actual,bi);
   if(ax!=a.History.IsVisible(key)||bx!=b.History.IsVisible(key))throw new Exception("dual observer exact discrepancy "+i+"/"+f);if(ax)ma++;if(bx)mb++;if(!ax&&a.History.GetZone(key)==2)ea++;if(!bx&&b.History.GetZone(key)==2)eb++;
   th=H(th,BitConverter.SingleToInt32Bits(actual.center.x));th=H(th,BitConverter.SingleToInt32Bits(actual.center.z));th=H(th,BitConverter.SingleToInt32Bits(actual.size.x));truth=H(truth,(ax?1:0)+(bx?2:0));
  }
  var cur=Read(g,ps);if(f>=warm)line.WriteLine($"{n},{seed},{f},{submitted},{actuals},{th:X16},{truth:X16},{ma},{mb},{ea},{eb},{g.LastBucketAdds},{g.LastBucketRemoves},{a.History.ExactTests+b.History.ExactTests},{a.ExactBodyReads+b.ExactBodyReads},{a.ClassifiedTests+b.ClassifiedTests},{Ms(t1-t0):F6},{Ms(t2-t1):F6},{Ms(t3-t2):F6},{Ms(t4-t3):F6},{Ms(t5-t4):F6},{Ms(t6-t5):F6},{Ms(t6-t0):F6},{bytes},"+string.Join(",",cur.Select((v,i)=>v-prev[i])));prev=cur;
 }
 line.Dispose();return 0;}
}
