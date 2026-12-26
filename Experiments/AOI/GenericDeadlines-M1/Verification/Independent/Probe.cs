using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using AOITest.Research.Deadlines;

// Independent public-port acceptance client. No implementation-derived behavioral oracle.
internal static class Probe
{
    static long checks; static int failed; static long delivered;
    static void A(bool ok, string what) { checks++; if(!ok) throw new Exception(what); }
    static void Throws<T>(Action a,string why) where T:Exception { try {a();} catch(T) {checks++;return;} throw new Exception(why); }
    static void Group(string name,Action a) {long before=checks; try {a();Console.WriteLine("PASS "+name+" "+(checks-before));} catch(Exception e) {failed++; Console.WriteLine("FAIL "+name+" "+e);} }
    static DeadlineOwner O(int slot,long gen=1) => new DeadlineOwner(slot,gen);
    static DeadlineTicket Add(IAoiDeadlineScheduler s,DeadlineOwner o,long t) {DeadlineTicket k;A(s.TrySchedule(o,t,out k)&&k.IsIssued,"issue");return k;}
    static DeadlineDue[] Take(IAoiDeadlineScheduler s,int block=4) {var x=new List<DeadlineDue>(); var b=new DeadlineDue[block+2];bool more;int guard=0;do{int n=s.DrainDue(b,1,block,out more);A(n>=0&&n<=block&&(!more||n>0),"drain range/progress");A(!b[0].Ticket.IsIssued&&!b[b.Length-1].Ticket.IsIssued,"offset sentinel");for(int i=0;i<n;i++)x.Add(b[1+i]);A(++guard<50000,"stuck");}while(more);return x.ToArray();}
    static void Match(DeadlineDue[] d, params DeadlineTicket[] expected) {A(d.Length==expected.Length,"count "+d.Length+" vs "+expected.Length);for(int i=0;i<d.Length;i++)A(d[i].Ticket.Equals(expected[i]),"wrong identity/order i="+i);}
    static void Clock() {
        Throws<ArgumentOutOfRangeException>(()=>new ReferenceDeadlineScheduler(0),"capacity zero");
        Throws<ArgumentOutOfRangeException>(()=>new ReferenceDeadlineScheduler(1,-1),"negative origin");
        using(var q=new ReferenceDeadlineScheduler(3,5)) { DeadlineTicket k; A(q.NowTick==5,"origin");
        Throws<ArgumentOutOfRangeException>(()=>q.AdvanceTo(4),"backwards");Throws<ArgumentOutOfRangeException>(()=>q.Reset(-1),"negative reset");
        A(!q.TrySchedule(O(0),4,out k)&&!k.IsIssued,"past");A(!q.TrySchedule(O(0),5,out k)&&!k.IsIssued,"now"); A(!q.TrySchedule(default(DeadlineOwner),6,out k)&&!k.IsIssued,"defaultOwner");
        Throws<ArgumentNullException>(()=>{bool m;q.DrainDue(null,0,1,out m);},"null");
        foreach(var pair in new[]{new[]{-1,1},new[]{0,0},new[]{1,2},new[]{int.MaxValue,1},new[]{1,int.MaxValue}})Throws<ArgumentException>(()=>{bool m;q.DrainDue(new DeadlineDue[2],pair[0],pair[1],out m);},"buffer");
        var a=Add(q,O(0), (1L<<32)-1); var b=Add(q,O(1),(1L<<32)+1);var c=Add(q,O(2),long.MaxValue);
        q.AdvanceTo((1L<<32)-2);Match(Take(q));q.AdvanceTo((1L<<32)+1); var got=Take(q,1); Match(got,a,b); A(got[0].DueTick==(1L<<32)-1&&got[1].DueTick==(1L<<32)+1,"uint wrap");q.AdvanceTo(long.MaxValue);Match(Take(q),c);A(!q.TrySchedule(O(2),long.MinValue,out k),"max wrap");}
    }
    static void TimedOrdering() {
      using(var q=new ReferenceDeadlineScheduler(8)) {var a=Add(q,O(1),8);var b=Add(q,O(2),7);var c=Add(q,O(3),7);var x=Add(q,O(4),9);DeadlineTicket r;A(q.TryReschedule(x,7,out r),"reorder");A(!q.TryCancel(x),"rev stale");q.AdvanceTo(8);var buf=new DeadlineDue[2];bool more;int n=q.DrainDue(buf,0,1,out more);A(n==1&&more&&buf[0].Ticket.Equals(b),"oldest on deadline");Throws<InvalidOperationException>(()=>q.AdvanceTo(9),"no deferred hard due");q.AdvanceTo(8);
      A(q.TryReschedule(c,13,out x),"unclaimed ready reschedule");A(!q.TryCancel(c),"ready stale");Match(Take(q,1),r,a);Match(Take(q));q.AdvanceTo(13);Match(Take(q),x); }
    }
    static void OwnerLifecycle() {
      using(var q=new ReferenceDeadlineScheduler(2))using(var other=new ReferenceDeadlineScheduler(2)) {var a=Add(q,O(0),6);var ax=Add(other,O(0),6); DeadlineTicket t;
      A(!q.TryCancel(ax)&&!other.TryCancel(a)&&!q.TryReschedule(ax,9,out t)&&!t.IsIssued&&!other.TryReschedule(a,9,out t),"different worlds");A(!q.TrySchedule(O(0),13,out t)&&!t.IsIssued,"duplicate active owner");var b=Add(q,O(1),6);
      A(!q.TrySchedule(O(2),7,out t)&&!t.IsIssued,"capacity");A(!q.TryReschedule(a,0,out t)&&!t.IsIssued,"atomic invalid");q.AdvanceTo(6);other.AdvanceTo(6);Match(Take(other),ax);var buf=new DeadlineDue[1];bool m;A(q.DrainDue(buf,0,1,out m)==1&&m&&buf[0].Ticket.Equals(a),"partial");var old=buf[0];
      var c=Add(q,O(0),12);A(!q.TryCancel(old.Ticket)&&!q.TryReschedule(old.Ticket,11,out t),"stale after claim");A(q.TryCancel(c),"cancel replacement");var d=Add(q,O(0,2),10);A(!q.TryCancel(a)&&!q.TryCancel(c),"slot rebirth");q.Reset(0); A(!q.TryCancel(b)&&!q.TryCancel(d),"reset partial due");
      var e=Add(q,O(0,2),6);q.AdvanceTo(6);Match(Take(q),e);q.Dispose();q.Dispose();A(!q.TryCancel(e)&&!q.TrySchedule(O(0),10,out t)&&!q.TryReschedule(e,10,out t),"disposed");
      Throws<ObjectDisposedException>(()=>q.AdvanceTo(7),"dispose advance");Throws<ObjectDisposedException>(()=>q.Reset(0),"dispose reset");Throws<ObjectDisposedException>(()=>{bool mm;q.DrainDue(buf,0,1,out mm);},"dispose drain");}
    }
    static void HostFixture() { // Independent toy ledger: physical receipt is not a Body or delivery completion.
      using(var q=new ReferenceDeadlineScheduler(2)){var expect=Add(q,O(0),6);q.AdvanceTo(6);var old=Take(q)[0];bool needs=true;int actualWrites=0,checksDue=0;
      q.AdvanceTo(9);Match(Take(q));A(needs&&actualWrites==0&&checksDue==0,"no synthetic body");q.AdvanceTo(10);
      if(needs){checksDue++;needs=false;}actualWrites++;expect=Add(q,O(0),18);
      bool oldMatches=expect.Equals(old.Ticket);A(!oldMatches&&actualWrites==1&&checksDue==1&&!needs,"consume after missing and do not clear new revision");q.AdvanceTo(12);Match(Take(q));q.AdvanceTo(18);Match(Take(q),expect);
      q.Reset(0);expect=Add(q,O(0),6);q.AdvanceTo(6);old=Take(q)[0];q.Reset(0);var plus=Add(q,O(0),6);A(!q.TryCancel(old.Ticket)&&!plus.Equals(expect),"fixture Abort invalidates, no AOI claimed");q.AdvanceTo(6);Match(Take(q),plus);}
    }
    class E { public DeadlineOwner owner;public int slot;public long due,order; public DeadlineTicket ticket; }
    static void Differential(int seed) {var rng=new Random(seed);var act=new Dictionary<int,E>();var hist=new List<DeadlineTicket>(); int seq=0;long now=0;
      using(var q=new ReferenceDeadlineScheduler(128)) {for(int step=0;step<22000;step++){int slot=rng.Next(128);var own=O(slot);E e;act.TryGetValue(slot,out e);int op=rng.Next(100);DeadlineTicket k;
        if(op<35){long due=now+rng.Next(1,11);bool b=q.TrySchedule(own,due,out k);A(b==(e==null),"schedule "+seed+"/"+step);if(b){act[slot]=new E{slot=slot,owner=own,ticket=k,due=due,order=++seq};hist.Add(k);}else A(!k.IsIssued,"default failed issue");}
        else if(op<65 && e!=null){long due=now+rng.Next(-1,12);bool b=q.TryReschedule(e.ticket,due,out k);A(b==(due>now),"replace "+seed+"/"+step);if(b){e.ticket=k;e.due=due;e.order=++seq;hist.Add(k);}else A(!k.IsIssued,"default failed replace");}
        else if(op<82 && e!=null){A(q.TryCancel(e.ticket)&&!q.TryCancel(e.ticket),"cancel");act.Remove(slot);}
        else if(op<90 && hist.Count>0){var old=hist[rng.Next(hist.Count)];if(!act.Values.Any(v=>v.ticket.Equals(old)))A(!q.TryCancel(old),"stale hist");}
        else if(op>=90){now+=rng.Next(0,op==99?10000:5);q.AdvanceTo(now);var due=act.Values.Where(v=>v.due<=now).OrderBy(v=>v.due).ThenBy(v=>v.order).ToArray();var got=Take(q,rng.Next(1,8));A(got.Length==due.Length,"oracle count");for(int i=0;i<due.Length;i++){var v=due[i];A(v.owner.Equals(got[i].Owner)&&got[i].DueTick==v.due&&got[i].Ticket.Equals(v.ticket),"oracle identity, due, order");act.Remove(v.slot);}delivered+=due.Length;}
      }}}
    static void Burst() {const int N=17689;var b=new DeadlineDue[127]; using(var q=new ReferenceDeadlineScheduler(N)){for(int pass=0;pass<6;pass++){long start=q.NowTick,due=start+12;long al=GC.GetAllocatedBytesForCurrentThread();bool ok=true;
        for(int i=0;i<N;i++){DeadlineTicket h;ok&=q.TrySchedule(O(i),due,out h);}q.AdvanceTo(due); int total=0;bool more;
        do{int n=q.DrainDue(b,0,b.Length,out more);for(int j=0;j<n;j++){ok&=b[j].Owner.Equals(O(total))&&b[j].DueTick==due;total++;}if(n<0||n>b.Length||total>N||(more&&(n==0||total==N)))throw new Exception("invalid or unbounded burst batches");}while(more);
        long bytes=GC.GetAllocatedBytesForCurrentThread()-al; A(ok&&total==N,"burst order/every item");if(pass>=2){Console.WriteLine("burst measured pass="+pass+" delivered="+total+" allocated="+bytes);A(bytes==0,"nonzero hot managed bytes");}}
      }}
    static int ChurnOps(IAoiDeadlineScheduler q,int rounds,long horizon) {
        int errors=0;for(int i=0;i<rounds;i++){
          var o=O(2,1L+(i%997)); DeadlineTicket a,b,c;
          if(!q.TrySchedule(o,horizon+90001+(i%67),out a))errors++;
          if(!q.TryReschedule(a,horizon+80001+(i%43),out b))errors++;
          if(q.TryCancel(a))errors++;
          if(!q.TryReschedule(b,horizon+70001+(i%91),out c))errors++;
          if(!q.TryCancel(c))errors++;
          if(q.TryCancel(c))errors++;
        }return errors;
    }
    static void Churn(){const long horizon=1L<<48;long beforeConstruct=GC.GetAllocatedBytesForCurrentThread();using(var q=new ReferenceDeadlineScheduler(4)){long constructBytes=GC.GetAllocatedBytesForCurrentThread()-beforeConstruct;Console.WriteLine("capacity4 construct allocated="+constructBytes+" (not steady state)");
       var anchor=Add(q,O(0),horizon+17);var later=Add(q,O(1),horizon+19);A(ChurnOps(q,5000,horizon)==0,"warm cancellation/replacement");
       long occupied0=Adversary.ManagedStorageSignature(q);
       foreach(int n in new[]{30000,120000}) {
          long before=GC.GetAllocatedBytesForCurrentThread();int errors=ChurnOps(q,n,horizon);long added=GC.GetAllocatedBytesForCurrentThread()-before;
          long occupied=Adversary.ManagedStorageSignature(q);Console.WriteLine("churn rounds="+n+" live=2 bytes="+added+" inspected storage cells="+occupied);
          A(errors==0&&added==0,"churn hot bytes/failures");A(occupied==occupied0&&occupied>0,"retained direct storage grew/unobservable");}
       var last=Add(q,O(2,9999),horizon+15);q.AdvanceTo(horizon+15);Match(Take(q),last);q.AdvanceTo(horizon+17);Match(Take(q),anchor);
       q.AdvanceTo(horizon+19);Match(Take(q),later);q.AdvanceTo(horizon+200000);Match(Take(q));
    }}
    static void ReadyCancel(){using(var q=new ReferenceDeadlineScheduler(4)){
       var a=Add(q,O(0),6);var b=Add(q,O(1),6);var c=Add(q,O(2),6);q.AdvanceTo(6);var buf=new DeadlineDue[1];bool m;
       A(q.DrainDue(buf,0,1,out m)==1&&m&&buf[0].Ticket.Equals(a),"first ready");A(q.TryCancel(b)&&!q.TryCancel(b),"cancel ready");
       var d=Add(q,O(1,2),9); DeadlineTicket k;A(!q.TryReschedule(b,10,out k)&&!k.IsIssued,"stale ready revision");Match(Take(q,1),c);
       q.AdvanceTo(8);Match(Take(q));q.AdvanceTo(9);Match(Take(q),d); A(!q.TryCancel(b),"old cannot control replacement");}}
    public static int Main(){ Group("01 clock+absolute range",Clock);Group("02 ordering/partial ready",TimedOrdering);Group("03 capacity/world/epoch",OwnerLifecycle); Group("04 host ledger fixture only",HostFixture);foreach(int seed in new[]{1021,17389,85189})Group("05 diff/"+seed,()=>Differential(seed));Group("06 co-due/managed hot bytes",Burst);Group("06b high churn/retained storage",Churn);Group("06c cancel after ready",ReadyCancel);Group("07 overflow injection",Adversary.Exhaustion);Group("08 dependency + transparent replacement",Replacement.Check);Console.WriteLine("RESULT failures="+failed+" assertions="+checks+" oracle_delivered="+delivered);return failed==0?0:1;}
}
