using System;
using System.Collections.Generic;
using System.Reflection;
using AOITest.Research.Deadlines;

internal static class Cases
{
    private static int checks, groups;
    private static DeadlineOwner O(int slot,long gen=1){return new DeadlineOwner(slot,gen);}
    private static void Ok(bool condition,string label){++checks;if(!condition)throw new Exception(label);}
    private static void Throws<T>(Action work) where T:Exception{bool hit=false;try{work();}catch(T){hit=true;}Ok(hit,typeof(T).Name);}
    private static DeadlineTicket Arm(IAoiDeadlineScheduler w,DeadlineOwner owner,long due)
    {DeadlineTicket t;Ok(w.TrySchedule(owner,due,out t)&&t.IsIssued,"arm");return t;}
    private static void Group(string name,Action run){int before=checks;run();++groups;Console.WriteLine(name+" PASS "+(checks-before));}
    private static void Interchange(IAoiDeadlineScheduler s)
    {
        using(s){
            var first=Arm(s,O(73),6);
            DeadlineTicket second;Ok(s.TryReschedule(first,18,out second)&&first!=second,"replace");
            s.AdvanceTo(6);var b=new DeadlineDue[1];bool more;Ok(s.DrainDue(b,0,1,out more)==0&&!more,"early");
            s.AdvanceTo(18);Ok(s.DrainDue(b,0,1,out more)==1&&!more,"one due");
            Ok(b[0].Ticket==second&&b[0].Owner==O(73)&&b[0].DueTick==18,"same boundary");Ok(!s.TryCancel(first)&&!s.TryCancel(second),"consumed");
        }
    }
    private static void Mix()
    {
        using(var a=new ReferenceDeadlineScheduler(3))using(var b=new ReferenceDeadlineScheduler(3)){
            var k=O(7);var x=Arm(a,k,9);var y=Arm(b,k,9);
            DeadlineTicket r;Ok(x!=y&&!b.TryCancel(x)&&!a.TryReschedule(y,12,out r)&&!r.IsIssued,"world");
            Ok(!a.TrySchedule(k,17,out r),"unique");Ok(!a.TryReschedule(x,0,out r)&&!r.IsIssued,"atomic");
            var x2=Arm(a,O(30),9);var x3=Arm(a,O(31),9);Ok(!a.TrySchedule(O(32),8,out r),"capacity");
            a.AdvanceTo(9);var d=new DeadlineDue[2];bool more;Ok(a.DrainDue(d,1,1,out more)==1&&more&&d[1].Ticket==x,"FIFO partial");
            Throws<InvalidOperationException>(()=>a.AdvanceTo(10));Ok(a.NowTick==9,"clock held");
            Ok(a.TryReschedule(x2,12,out r)&&!a.TryCancel(x2)&&a.TryCancel(x3),"ready replace / ready cancel");
            Ok(a.DrainDue(d,0,1,out more)==0&&!more,"retired");a.AdvanceTo(12);Ok(a.DrainDue(d,0,1,out more)==1&&d[0].Ticket==r,"replacement only");
            a.Reset(12);Ok(!a.TryCancel(r),"reset");
            b.AdvanceTo(9);Ok(b.DrainDue(d,0,1,out more)==1&&d[0].Ticket==y,"other world intact");
        }
    }
    private static void Boundaries()
    {
        Throws<ArgumentOutOfRangeException>(()=>new ReferenceDeadlineScheduler(0));
        using(var s=new ReferenceDeadlineScheduler(2)){
            var v=new DeadlineDue[2];bool more;DeadlineTicket t;
            Ok(!s.TrySchedule(O(-1),1,out t)&&!s.TrySchedule(O(1,0),10,out t),"owner valid");
            Throws<ArgumentOutOfRangeException>(()=>s.Reset(-1));Throws<ArgumentOutOfRangeException>(()=>s.AdvanceTo(-1));
            Throws<ArgumentNullException>(()=>s.DrainDue(null,0,1,out more));Throws<ArgumentOutOfRangeException>(()=>s.DrainDue(v,0,0,out more));
            Throws<ArgumentOutOfRangeException>(()=>s.DrainDue(v,int.MaxValue,1,out more));
            var old=Arm(s,O(1),uint.MaxValue);s.AdvanceTo((long)uint.MaxValue);Ok(s.DrainDue(v,0,1,out more)==1&&old==v[0].Ticket,"32 clock");
            var t64=Arm(s,O(2),long.MaxValue);s.AdvanceTo(long.MaxValue);Ok(s.DrainDue(v,0,1,out more)==1&&t64==v[0].Ticket,"64 clock");
            Ok(!s.TrySchedule(O(1),long.MinValue,out t),"negative");s.Reset(0);var z=Arm(s,O(1),1);s.Reset(0);var z2=Arm(s,O(1),1);
            Ok(z!=z2&&!s.TryReschedule(z,9,out t)&&s.TryCancel(z2),"epoch");
            s.Dispose();Ok(!s.TryCancel(z)&&!s.TrySchedule(O(1),1,out t)&&!s.TryReschedule(z,10,out t),"disposed try");Throws<ObjectDisposedException>(()=>s.DrainDue(v,0,1,out more));
            Throws<ObjectDisposedException>(()=>s.AdvanceTo(2));Throws<ObjectDisposedException>(()=>s.Reset(2));s.Dispose();
        }
    }
    private static void Extremes()
    {
        const BindingFlags priv=BindingFlags.NonPublic|BindingFlags.Instance;
        var typ=typeof(ReferenceDeadlineScheduler);var d=new DeadlineDue[1];bool more;DeadlineTicket replacement;
        using(var s=new ReferenceDeadlineScheduler(1)){
            typ.GetField("epoch",priv).SetValue(s,long.MaxValue);var t=Arm(s,O(1),1);
            Throws<OverflowException>(()=>s.Reset(0));Ok(!s.TryCancel(t),"epoch exhausted retired");Throws<ObjectDisposedException>(()=>s.AdvanceTo(1));
        }
        using(var s=new ReferenceDeadlineScheduler(1)){
            typ.GetField("sequence",priv).SetValue(s,long.MaxValue-1);var t=Arm(s,O(1),1);
            Ok(!s.TryReschedule(t,2,out replacement),"seq retired arm");s.AdvanceTo(1);
            Ok(s.DrainDue(d,0,1,out more)==1&&d[0].Ticket==t,"old obligation intact");Throws<OverflowException>(()=>s.Reset(0));
        }
        using(var s=new ReferenceDeadlineScheduler(1)){
            var a=(Array)typ.GetField("entries",priv).GetValue(s);var entry=a.GetValue(0);
            entry.GetType().GetField("SlotGeneration",priv).SetValue(entry,long.MaxValue-1);a.SetValue(entry,0);
            var t=Arm(s,O(0),1);Ok(s.TryCancel(t),"last generation retires");
            Ok(!s.TrySchedule(O(1),2,out replacement),"no gen rollover");Throws<OverflowException>(()=>s.Reset(0));
        }
    }
    // Test-only application ledger. No product geometry, fake body, or AOI code.
    private sealed class Ledger
    {
        public long Session=1;public DeadlineOwner Owner; public DeadlineTicket Expected;
        public long Due;public bool Pending;public int RealWrites; public long LastReal=-1;
        public void Bind(DeadlineOwner o,DeadlineTicket t,long due){Owner=o;Expected=t;Due=due;Pending=false;}
        public bool Accept(DeadlineDue d,long session)
        { if(session!=Session||Expected!=d.Ticket||Owner!=d.Owner||!Expected.IsIssued||Pending)return false;Pending=true;return true; }
        public bool CanSkip(long tick){return Expected.IsIssued&&!Pending&&tick<Due;}
        public bool Actual(long token){ if(LastReal==token)return false;LastReal=token;++RealWrites;Expected=default;Pending=false;return true;}
        public void Abort(IAoiDeadlineScheduler w){++Session;Expected=default;Pending=true;w.Reset(w.NowTick);}
    }
    private static void Lifecycle()
    {
        var x=new Ledger();var owner=O(0);var a=new DeadlineDue[1];bool more;using(var w=new ReferenceDeadlineScheduler(2))using(var other=new ReferenceDeadlineScheduler(1)){
            var initial=Arm(w,owner,6);var partial=Arm(w,O(1),6);x.Bind(owner,initial,6);
            w.AdvanceTo(6);Ok(!x.CanSkip(6),"absolute gate closes before drain");Ok(w.DrainDue(a,0,1,out more)==1&&more,"partial");
            var previous=a[0];long session=x.Session;Ok(x.Accept(previous,session),"claim, no sample");Ok(!x.CanSkip(6)&&x.RealWrites==0,"no synthetic body");
            x.Abort(w);Ok(!x.Accept(previous,session)&&!w.TryCancel(partial)&&!w.TryCancel(initial),"abort partial + delivered");
            w.AdvanceTo(9);Ok(!x.CanSkip(9)&&x.RealWrites==0,"remains needs actual");Ok(x.Actual(10)&&!x.Actual(10)&&x.RealWrites==1,"first real, once");
            var t=Arm(w,O(0,2),18);x.Bind(O(0,2),t,18);Ok(!x.Accept(previous,x.Session)&&x.CanSkip(12),"late old gen");
            var r=Arm(other,O(0,2),18);other.AdvanceTo(18);Ok(other.DrainDue(a,0,1,out more)==1&&a[0].Ticket==r&&!x.Accept(a[0],x.Session),"foreign delivery");
            w.AdvanceTo(18);Ok(w.DrainDue(a,0,1,out more)==1,"ready");var stale=a[0];x.Bind(O(0,2),Arm(w,O(0,2),30),30);
            Ok(!x.Accept(stale,x.Session)&&x.CanSkip(19),"delivery after same tick rearm");
            x.Actual(21);x.Abort(w);Ok(x.RealWrites==2&&!x.CanSkip(22),"abort after publish does not undo actual");
        }
    }
    private static void Deterministic()
    {
        const int n=256;var random=new Random(88117);var due=new long[n];var serial=new int[n];var order=new List<int>(n);var current=new DeadlineTicket[n];var old=new DeadlineTicket[n];var outv=new DeadlineDue[7];
        using(var w=new ReferenceDeadlineScheduler(n)){int seq=0;long now=0;
            for(int it=0;it<70000;it++){
                int id=random.Next(n),op=random.Next(9);long dt=now+1+random.Next(40);
                if(op<3){DeadlineTicket r;bool added=w.TrySchedule(O(id),dt,out r);Ok(added==(due[id]==0),"oracle arm");if(added){current[id]=r;due[id]=dt;serial[id]=++seq;}}
                else if(op<6){DeadlineTicket r;bool re=w.TryReschedule(current[id],dt,out r);Ok(re==(due[id]!=0),"oracle re");if(re){old[id]=current[id];current[id]=r;due[id]=dt;serial[id]=++seq;}}
                else if(op==6){bool c=w.TryCancel(current[id]);Ok(c==(due[id]!=0),"oracle cancel");if(c)due[id]=0;}
                else if(op==7){Ok(!w.TryCancel(old[id]),"oracle stale");}
                else {
                    now+=random.Next(17);w.AdvanceTo(now);order.Clear();for(int j=0;j<n;j++)if(due[j]!=0&&due[j]<=now)order.Add(j);
                    order.Sort((lhs,rhs)=>{int q=due[lhs].CompareTo(due[rhs]);return q==0?serial[lhs].CompareTo(serial[rhs]):q;});
                    int at=0;bool more;do{int k=w.DrainDue(outv,0,7,out more);for(int j=0;j<k;j++){int s=order[at++];Ok(outv[j].DueTick==due[s]&&outv[j].Ticket==current[s]&&outv[j].Owner==O(s),"oracle delivered exactly");due[s]=0;}
                        Ok(more==(at<order.Count),"more");}while(more);Ok(at==order.Count,"all due");
                }
            }
        }
    }
    private static void Alloc()
    {
        const int n=17689;var a=new DeadlineDue[128];var ts=new DeadlineTicket[n];
        using(var w=new ReferenceDeadlineScheduler(n)){
            for(int round=0;round<6;round++){
                long now=w.NowTick;long before=GC.GetAllocatedBytesForCurrentThread();
                for(int i=0;i<n;i++)Ok(w.TrySchedule(O(i),now+12,out ts[i]),"hot arm");
                for(int i=1;i<n;i+=4){DeadlineTicket replacement;Ok(w.TryReschedule(ts[i],now+12,out replacement),"hot re");ts[i]=replacement;}
                for(int i=0;i<n;i+=4)Ok(w.TryCancel(ts[i]),"hot cancel");
                w.AdvanceTo(now+12);bool more;int seen=0;do{int k=w.DrainDue(a,0,a.Length,out more);seen+=k;for(int j=0;j<k;j++)Ok(a[j].Ticket==ts[a[j].Owner.Slot],"hot truth");}while(more);
                long alloc=GC.GetAllocatedBytesForCurrentThread()-before;Ok(seen==n-(n+3)/4,"hot delivery count");
                if(round>0)Ok(alloc==0,"zero GC");Console.WriteLine($"bulk round={round}, count={n}, delivered={seen}, allocatedBytes={alloc}");
            }
        }
    }
    static void Main(){
        Group("M1a interchangeable reference",()=>Interchange(new ReferenceDeadlineScheduler(1)));
        Group("M1a interchangeable fake",()=>Interchange(new FakeOneSlot()));
        Group("M1b cross-world / partial / cancellation / re-arm",Mix);Group("M1b boundaries / lifecycle",Boundaries);
        Group("M1b single-step counter boundaries",Extremes);Group("M1c application fixture",Lifecycle);
        Group("M1b differential stable-order replay",Deterministic);Group("M1b bounded hot path",Alloc);
        Console.WriteLine($"PASS groups={groups}, assertions={checks}");
    }
}
