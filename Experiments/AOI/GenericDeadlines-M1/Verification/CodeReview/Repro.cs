using System;
using System.Reflection;
using AOITest.Research.Deadlines;
public class Repro {
 static int checks;
 static void E(bool b,string label){++checks; if(!b)throw new Exception(label);}
 static void Throws<T>(Action a,string label) where T:Exception { try{a();}catch(T){E(true,label); return;} throw new Exception(label);}
 static DeadlineOwner O(int x){return new DeadlineOwner(x,7);}
 static DeadlineTicket Add(IAoiDeadlineScheduler s,int i,long t){DeadlineTicket a;E(s.TrySchedule(O(i),t,out a),"add");return a;}
 static void Set(object o,string name,long value){var f=o.GetType().GetField(name,BindingFlags.NonPublic|BindingFlags.Instance);f.SetValue(o,value);}
 static void Main(){var s=new ReferenceDeadlineScheduler(5);var w=new ReferenceDeadlineScheduler(5); var d=new DeadlineDue[3];DeadlineTicket x;
 var a=Add(s,1,12);var b=Add(s,2,12);var c=Add(s,3,8);var q=Add(w,1,12);E(q!=a&&!s.TryCancel(q)&&!w.TryReschedule(a,13,out x),"foreign only identity");
 E(!s.TrySchedule(O(1),13,out x)&&!x.IsIssued&&!s.TryCancel(default(DeadlineTicket)),"duplicate and default refuse");
 var cap=new ReferenceDeadlineScheduler(1);var one=Add(cap,9,2);E(!cap.TrySchedule(O(10),1,out x)&&cap.TryCancel(one),"full preserves old");
 E(s.TryReschedule(a,12,out x)&&x!=a&&!s.TryCancel(a),"tie reorders as new admission");var a2=x;s.AdvanceTo(12);bool more;
 E(s.DrainDue(d,1,1,out more)==1&&more&&d[1].Ticket==c,"partial,sorted by oldest deadline");var already=d[1];
 Throws<InvalidOperationException>(()=>s.AdvanceTo(13),"no late advance");Throws<ArgumentOutOfRangeException>(()=>s.DrainDue(d,int.MaxValue,2,out more),"no overflowing slice mutation");
 E(!s.TryReschedule(b,12,out x)&&s.DrainDue(d,0,1,out more)==1&&more&&d[0].Ticket==b,"failed reschedule leaves ready in place");
 E(s.TryCancel(a2),"cancel remaining ready");E(s.DrainDue(d,0,2,out more)==0&&!more,"empty");var same=Add(s,3,20);E(same!=already.Ticket&&!s.TryCancel(already.Ticket),"old outstanding delivery cannot affect new");
 s.Reset(0);var after=Add(s,3,8);E(!s.TryCancel(same)&&after!=already.Ticket,"epoch invalidation");
 s.Dispose();s.Dispose();Throws<ObjectDisposedException>(()=>s.DrainDue(d,0,2,out more),"no delivery after dispose");E(!s.TryCancel(after)&&!s.TrySchedule(O(9),77,out x),"no resurrection");
 var end=new ReferenceDeadlineScheduler(2,long.MaxValue-3);var orig=Add(end,2,long.MaxValue);
 Set(end,"sequence",long.MaxValue);E(!end.TryReschedule(orig,long.MaxValue-1,out x),"overflow cannot consume legitimate old ticket");end.AdvanceTo(long.MaxValue);E(end.DrainDue(d,0,1,out more)==1&&!more&&d[0].Ticket==orig&&d[0].DueTick==long.MaxValue,"old survives near max clock");Throws<OverflowException>(()=>end.Reset(0),"sequence latch retires");Throws<ObjectDisposedException>(()=>end.AdvanceTo(0),"retired permanent");
 var epoch=new ReferenceDeadlineScheduler(1);Set(epoch,"epoch",long.MaxValue);var ee=Add(epoch,1,1);Throws<OverflowException>(()=>epoch.Reset(0),"epoch exhausted");E(!epoch.TryCancel(ee),"retired epoch");
 var sg=new ReferenceDeadlineScheduler(1);var f=typeof(ReferenceDeadlineScheduler).GetField("entries",BindingFlags.NonPublic|BindingFlags.Instance);var arr=(Array)f.GetValue(sg);var e=arr.GetValue(0);e.GetType().GetField("SlotGeneration",BindingFlags.NonPublic|BindingFlags.Instance).SetValue(e,long.MaxValue);arr.SetValue(e,0);E(!sg.TrySchedule(O(0),1,out x),"slot overflow refused");Throws<OverflowException>(()=>sg.Reset(1),"new instance required");
 const int N=17689;var t=new DeadlineTicket[N];var outp=new DeadlineDue[31];
 var warm=new ReferenceDeadlineScheduler(N);Churn(warm,t,outp,0);long f0=GC.GetAllocatedBytesForCurrentThread();var h=new ReferenceDeadlineScheduler(N);long cold=GC.GetAllocatedBytesForCurrentThread()-f0;
 Churn(h,t,outp,0);long m0=GC.GetAllocatedBytesForCurrentThread();int physical=0;for(int i=1;i<=16;i++)physical+=Churn(h,t,outp,i*100);long hot=GC.GetAllocatedBytesForCurrentThread()-m0;E(hot==0,"zero steady-state allocated bytes");
 Console.WriteLine("PASS checks="+checks+" capacity="+N+" steady rounds=16 deliveries="+physical+" bytes="+hot+" constructor bytes(excludes caller buffers)="+cold);
 }
 static int Churn(IAoiDeadlineScheduler h,DeadlineTicket[] t,DeadlineDue[] output,int st){h.Reset(st);for(int i=0;i<t.Length;i++){E(h.TrySchedule(O(i),st+2,out t[i]),"dense add");}
 for(int i=0;i<t.Length;i+=4){DeadlineTicket nu;E(h.TryReschedule(t[i],st+2,out nu),"dense reschedule");t[i]=nu;}
 for(int i=1;i<t.Length;i+=4)E(h.TryCancel(t[i]),"dense cancel");h.AdvanceTo(st+2);int n=0,pass=0,prior=-1;bool more;
 do{int m=h.DrainDue(output,0,output.Length,out more);n+=m;for(int k=0;k<m;k++){int i=output[k].Owner.Slot;if(i%4==0&&pass==0){pass=1;prior=-1;}
 E(output[k].DueTick==st+2&&output[k].Ticket==t[i]&&i>prior&&(pass==1?i%4==0:i%4>=2),"stable chunked ordering");prior=i;}}while(more);
 E(n==t.Length-(t.Length+2)/4,"count");return n;}
}
