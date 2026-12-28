using System;
using System.Collections.Generic;
using System.Linq;
using AOITest.Research.Scheduling;
using Q = AOITest.Research.Scheduling.LogicalDeadlineWheel;
class Probe {
 static int checks;
 static void A(bool b,string msg){if(!b)throw new Exception(msg);checks++;}
 static void Err<T>(Action a) where T:Exception {try{a();}catch(T){checks++;return;}throw new Exception(typeof(T).Name);}
 static Q.Ticket Add(Q w,int s,long g,long t){Q.Ticket h;A(w.TrySchedule(s,g,t,out h),"add");return h;}
 static void RejectsAndOrder(){
 var q=new Q(8,4);var r=new Q(8,4);var buf=new Q.DueItem[3];bool m;Q.Ticket h;
 var a=Add(q,0,1,8);var b=Add(q,1,7,8);var c=Add(q,2,2,8);
 A(!q.TrySchedule(0,2,9,out h)&&!q.TrySchedule(-1,1,1,out h)&&!q.TrySchedule(3,0,1,out h),"duplicate/range");
 A(!q.TryReschedule(a,0,out h)&&!q.TryReschedule(a,(long)int.MaxValue+1,out h),"failure atomic");
 A(!r.TryCancel(a),"wrong world");A(q.TryReschedule(b,8,out h)&&!q.TryCancel(b),"rearm invalidates");b=h;
 q.AdvanceTo(8);Err<InvalidOperationException>(()=>q.AdvanceTo(9));Err<ArgumentOutOfRangeException>(()=>q.DrainDue(buf,0,0,out m));
 A(q.DrainDue(buf,1,1,out m)==1&&m&&buf[1].Ticket.Slot==0,"first-in");
 A(q.TryReschedule(c,10,out h)&&!q.TryCancel(c),"replace ready");
 A(q.TryCancel(b)&&!q.TryCancel(b),"drop ready");A(q.DrainDue(buf,0,3,out m)==0&&!m,"discard stale");
 Add(q,1,8,9);q.AdvanceTo(9);A(q.DrainDue(buf,0,3,out m)==1&&buf[0].Ticket.Generation==8,"reuse owner");
 q.Reset(uint.MaxValue-4L);A(!q.TryCancel(h),"reset stale");
 for(int i=0;i<8;i++)Add(q,i,90,((long)uint.MaxValue-4)+(i%3)+7);
 q.AdvanceTo((long)uint.MaxValue+99);var got=new List<int>();do{int z=q.DrainDue(buf,0,2,out m);for(int j=0;j<z;j++)got.Add(buf[j].Ticket.Slot);}while(m);
 A(got.SequenceEqual(new[]{0,3,6,1,4,7,2,5}),"stable jump/wrap");
 Add(q,1,33,q.NowTick+int.MaxValue);q.AdvanceTo(long.MaxValue-1);A(q.DrainDue(buf,0,3,out m)==1&&!m,"huge jump rebase");
 Add(q,2,34,long.MaxValue);q.AdvanceTo(long.MaxValue);A(q.DrainDue(buf,0,3,out m)==1,"long upper bound");Err<ArgumentOutOfRangeException>(()=>q.AdvanceTo(1));
 q.Dispose();A(!q.TrySchedule(0,1,1,out h),"dispose");Err<ObjectDisposedException>(()=>q.AdvanceTo(0));q.Dispose();
 }
 static void Differential(){
 const int n=257;var q=new Q(n,32);var d=new long[n];var h=new Q.Ticket[n];var o=new long[n];var buf=new Q.DueItem[7];var rng=new Random(88412);long tick=0,seq=0;int deliveries=0;
 for(int k=0;k<60000;k++){
 int s=rng.Next(n),cmd=rng.Next(10);
 if(cmd<6){long t=tick+1+rng.Next(850);Q.Ticket next;if(d[s]==0)A(q.TrySchedule(s,1+k,t,out next),"model add");else {var old=h[s];A(q.TryReschedule(old,t,out next),"model change");A(!q.TryCancel(old),"retired");}d[s]=t;o[s]=++seq;h[s]=next;}
 else if(cmd<8){A(q.TryCancel(h[s])==(d[s]!=0),"model cancel");d[s]=0;}
 else {tick+=rng.Next(65);q.AdvanceTo(tick);var expected=Enumerable.Range(0,n).Where(i=>d[i]!=0&&d[i]<=tick).OrderBy(i=>d[i]).ThenBy(i=>o[i]).ToArray();int seen=0;bool more;
 do{int z=q.DrainDue(buf,0,buf.Length,out more);for(int j=0;j<z;j++){var got=buf[j];int idx=expected[seen++];A(got.Ticket.Slot==idx&&got.Deadline==d[idx]&&got.Ticket.Generation==h[idx].Generation,"oracle");A(!q.TryCancel(got.Ticket),"delivered stale");d[idx]=0;}}while(more);A(seen==expected.Length,"missing");deliveries+=seen;}
 }
 Console.WriteLine("differential: seed=88412, operations=60000 delivered="+deliveries);
 }
 static void OwnerThread(){var q=new Q(17689);var h=new Q.Ticket[17689];var b=new Q.DueItem[96];long t=0;bool m;
 for(int pass=0;pass<2;pass++){long before=GC.GetAllocatedBytesForCurrentThread();for(int round=0;round<20;round++){int seen=0;t+=12;for(int i=0;i<h.Length;i++){if(!q.TrySchedule(i,round+1,t,out h[i]))throw new Exception("warm add");if(i%8==0 && !q.TryReschedule(h[i],t,out h[i])) throw new Exception("rearm");}
 q.AdvanceTo(t);do{seen+=q.DrainDue(b,0,b.Length,out m);}while(m);if(seen!=h.Length)throw new Exception("lost herd");}long bytes=GC.GetAllocatedBytesForCurrentThread()-before;Console.WriteLine("facade burst 353780 published pass="+pass+" allocated="+bytes);if(pass==1)A(bytes==0,"hot bytes");}}

 static void ReviewEdges(){
 var a=new Q(2,4);var b=new Q(2,4);var x=Add(a,0,7,3);var y=Add(b,0,7,3);Q.Ticket h;bool m;var outp=new Q.DueItem[1];
 A(x.Slot==y.Slot && x.Epoch==y.Epoch && x.Generation==y.Generation && x.Revision==y.Revision,"ambiguous handle fields test precondition");
 A(!a.TryCancel(y)&&!b.TryCancel(x)&&!a.TryReschedule(y,5,out h)&&!b.TryReschedule(x,5,out h),"two-live-owners wrong-world");
 a.AdvanceTo(3);b.AdvanceTo(3);A(a.DrainDue(outp,0,1,out m)==1&&!m&&outp[0].Deadline==3,"world-a preserved");A(b.DrainDue(outp,0,1,out m)==1&&!m&&outp[0].Deadline==3,"world-b preserved");
 var ef=typeof(Q).GetField("epoch",System.Reflection.BindingFlags.Instance|System.Reflection.BindingFlags.NonPublic);
 var cf=typeof(Q).GetField("sequence",System.Reflection.BindingFlags.Instance|System.Reflection.BindingFlags.NonPublic);
 var exhausted=new Q(2,4);ef.SetValue(exhausted,long.MaxValue);var old=Add(exhausted,1,1,8);
 exhausted.Dispose();A(!exhausted.TryCancel(old)&&!exhausted.TrySchedule(1,1,9,out h),"dispose even on final epoch");exhausted.Dispose();
 var final=new Q(2,4);ef.SetValue(final,long.MaxValue);old=Add(final,1,1,9);
 Err<OverflowException>(()=>final.Reset(0));A(!final.TryCancel(old)&&!final.TrySchedule(1,1,9,out h),"exhausted reset fails closed");
 var rev=new Q(2,4);old=Add(rev,0,1,7);cf.SetValue(rev,long.MaxValue);A(!rev.TryReschedule(old,8,out h),"revision exhaustion atomic");
 rev.AdvanceTo(7);A(rev.DrainDue(outp,0,1,out m)==1&&outp[0].Deadline==7,"original survived rejected rearm");
 }
 public static int Main(string[] args){if(args.Length==3){Timing.Run(int.Parse(args[0]),int.Parse(args[1]),args[2]=="0");return 0;}ReviewEdges();RejectsAndOrder();Differential();OwnerThread();Console.WriteLine("PASS facade checks="+checks);return 0;}
}