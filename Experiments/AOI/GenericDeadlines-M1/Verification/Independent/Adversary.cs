using System;
using System.Reflection;
using System.Linq;
using System.Collections.Generic;
using AOITest.Research.Deadlines;
internal static class Adversary {
 static void Assert(bool b,string s){if(!b)throw new Exception(s);}
 // Test-only structural inspection of reachable managed containers, not process RSS.
 public static long ManagedStorageSignature(object source){var seen=new HashSet<object>(System.Collections.Generic.ReferenceEqualityComparer.Instance);return Size(source,seen,0);}
 static long Size(object o,HashSet<object> seen,int depth){if(o==null||o is string||depth>6||!seen.Add(o))return 0;if(o is Array a)return a.LongLength;
   Type t=o.GetType();if(t.IsPrimitive||t.IsEnum||t.IsValueType||t==typeof(Type))return 0;long cells=0;for(;t!=null;t=t.BaseType)foreach(var f in t.GetFields(BindingFlags.NonPublic|BindingFlags.Public|BindingFlags.Instance|BindingFlags.DeclaredOnly)){
      if(!f.FieldType.IsValueType)cells+=Size(f.GetValue(o),seen,depth+1);}return cells;}
 static FieldInfo[] Fields(Type t){var all=new List<FieldInfo>();for(;t!=null;t=t.BaseType)all.AddRange(t.GetFields(BindingFlags.Instance|BindingFlags.NonPublic|BindingFlags.Public|BindingFlags.DeclaredOnly));return all.Where(x=>x.FieldType==typeof(long)&&!x.IsInitOnly).ToArray();}
 static FieldInfo Identify(ReferenceDeadlineScheduler q,Action mutate){var fs=Fields(q.GetType());var v=fs.Select(f=>(long)f.GetValue(q)).ToArray();mutate();var hit=fs.Where((f,i)=>(long)f.GetValue(q)==v[i]+1).ToArray();if(hit.Length!=1)throw new Exception("unambiguous counter instrumentation unavailable; do not mark PASS");return hit[0];}
 // Counter exhaustion cannot be reached by 2^63 actual operations. Reflection solely seeds the two counters;
 // their identities are discovered by public diffs, rather than reading developer tests.
 public static void Exhaustion(){var o=new DeadlineOwner(0,1);var q=new ReferenceDeadlineScheduler(3);var epoch=Identify(q,()=>q.Reset(q.NowTick));epoch.SetValue(q,long.MaxValue);
   DeadlineTicket k,x;Assert(q.TrySchedule(o,8,out k),"setup");bool thrown=false;try{q.Reset(0);}catch(OverflowException){thrown=true;}Assert(thrown,"epoch must retire");Assert(!q.TryCancel(k)&&!q.TrySchedule(o,8,out x),"epoch no resurrection");q.Dispose();q.Dispose();
   var q2=new ReferenceDeadlineScheduler(2);epoch.SetValue(q2,long.MaxValue);Assert(q2.TrySchedule(o,8,out k),"setup2");q2.Dispose();q2.Dispose();Assert(!q2.TryCancel(k),"dispose at max");
   var q3=new ReferenceDeadlineScheduler(2);DeadlineTicket tk=default(DeadlineTicket);Assert(q3.TrySchedule(o,12,out tk),"setup3");var rev=Identify(q3,()=>{DeadlineTicket n;Assert(q3.TryReschedule(tk,12,out n),"normal refresh");tk=n;});rev.SetValue(q3,long.MaxValue);
   Assert(!q3.TryReschedule(tk,15,out x)&&!x.IsIssued,"rev no wrap");q3.AdvanceTo(12);var a=new DeadlineDue[1];bool more;Assert(q3.DrainDue(a,0,1,out more)==1&&!more&&a[0].Ticket.Equals(tk),"failed reschedule retained");q3.Dispose();}
}
internal static class Replacement {
 static void A(bool b){if(!b)throw new Exception("port contract mismatch");}
 // Same host source + public types under both providers; compares portable output, not private ticket fields.
 static string Script(IAoiDeadlineScheduler s){var a=new DeadlineOwner(0,1);var b=new DeadlineOwner(1,2);DeadlineTicket x,y,z; A(s.TrySchedule(a,8,out x)); A(s.TrySchedule(b,6,out y));A(s.TryReschedule(x,6,out z));s.AdvanceTo(6);bool more;var buf=new DeadlineDue[1];A(s.DrainDue(buf,0,1,out more)==1&&more);string r=buf[0].Owner.Slot+":"+buf[0].DueTick;A(s.DrainDue(buf,0,1,out more)==1&&!more);return r+","+buf[0].Owner.Slot+":"+buf[0].DueTick;}
 static bool SameVerifier(IAoiDeadlineScheduler s)=>Script(s)=="1:6,0:6";
 public static void Check(){using(var r=new ReferenceDeadlineScheduler(4))using(var f=new PortFake(4))using(var intentionallyWrong=new PortFake(4,true)){A(SameVerifier(r));A(SameVerifier(f));A(!SameVerifier(intentionallyWrong));Console.WriteLine("negative control: reversed ties rejected by same verifier");A(f.GetType().Assembly!=typeof(IAoiDeadlineScheduler).Assembly);foreach(var asm in new[]{typeof(IAoiDeadlineScheduler).Assembly,r.GetType().Assembly})foreach(var n in asm.GetReferencedAssemblies()) A(!n.Name.StartsWith("Unity",StringComparison.OrdinalIgnoreCase)&&!n.Name.Contains("Fish")&&!n.Name.Contains("AOITest.Core"));}}
}
