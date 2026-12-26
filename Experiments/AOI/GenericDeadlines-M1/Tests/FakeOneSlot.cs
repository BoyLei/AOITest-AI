using System;
using AOITest.Research.Deadlines;
// Test-only single-owner fake, separate representation and no reference dependency.
internal sealed class FakeOneSlot : DeadlineSchedulerBase
{
    long tick,epoch=1,revision,gen,at;bool stop,live;
    DeadlineOwner owner;DeadlineTicket current;
    public override long NowTick {get{return tick;}}
    public override bool TrySchedule(DeadlineOwner key,long due,out DeadlineTicket ticket)
    {
        ticket=default;if(stop||live||!key.IsValid||due<=tick||revision==long.MaxValue||gen==long.MaxValue)return false;
        owner=key;live=true;at=due;ticket=current=Issue(epoch,0,++gen,++revision);return true;
    }
    public override bool TryReschedule(DeadlineTicket old,long due,out DeadlineTicket ticket)
    {ticket=default;if(stop||!live||old!=current||due<=tick||revision==long.MaxValue)return false;
        at=due;ticket=current=Issue(epoch,0,gen,++revision);return true;}
    public override bool TryCancel(DeadlineTicket ticket)
    {if(stop||!live||ticket!=current)return false;live=false;return true;}
    public override void AdvanceTo(long now)
    {if(stop)throw new ObjectDisposedException(nameof(FakeOneSlot));if(now<tick)throw new ArgumentOutOfRangeException();if(now>tick&&live&&at<=tick)throw new InvalidOperationException();tick=now;}
    public override int DrainDue(DeadlineDue[] a,int off,int count,out bool more)
    {if(stop)throw new ObjectDisposedException(nameof(FakeOneSlot));if(a==null)throw new ArgumentNullException();if(off<0||count<=0||off>a.Length-count)throw new ArgumentOutOfRangeException();
        more=false;if(!live||at>tick)return 0;a[off]=Delivery(owner,current,at);live=false;return 1;}
    public override void Reset(long now)
    {if(stop)throw new ObjectDisposedException(nameof(FakeOneSlot));if(now<0)throw new ArgumentOutOfRangeException();
        if(epoch==long.MaxValue){Dispose();throw new OverflowException();}++epoch;tick=now;live=false;gen=0;revision=0;}
    public override void Dispose(){stop=true;live=false;}
}
