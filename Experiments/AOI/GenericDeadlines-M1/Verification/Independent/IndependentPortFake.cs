using System;
using System.Collections.Generic;
using AOITest.Research.Deadlines;
// A second, deliberately slow external provider. No production subclass or private reference types.
public sealed class PortFake : DeadlineSchedulerBase {
    private sealed class E { public DeadlineOwner O; public DeadlineTicket K; public long D,R; }
    private readonly List<E> a=new List<E>(); private long epoch=1,rev,clock; private bool dead; private readonly int cap; private readonly bool reversedTies;
    public PortFake(int capacity,bool reversedTies=false) {cap=capacity;this.reversedTies=reversedTies;}
    public override long NowTick => clock;
    private E Find(DeadlineTicket k){long ep,g,r; int s;if(!TryUnpack(k,out ep,out s,out g,out r)||ep!=epoch)return null;return a.Find(v=>v.K.Equals(k));}
    public override bool TrySchedule(DeadlineOwner o,long d,out DeadlineTicket k){k=default(DeadlineTicket);if(dead||!o.IsValid||d<=clock||a.Count>=cap||rev==long.MaxValue||a.Exists(e=>e.O.Equals(o)))return false;
      k=Issue(epoch,o.Slot,o.Generation,++rev);a.Add(new E{O=o,D=d,K=k,R=rev});return true;}
    public override bool TryReschedule(DeadlineTicket old,long d,out DeadlineTicket n){n=default(DeadlineTicket);if(dead||d<=clock||rev==long.MaxValue)return false;E e=Find(old);if(e==null)return false;e.D=d;e.R=++rev;e.K=Issue(epoch,e.O.Slot,e.O.Generation,rev);n=e.K;return true;}
    public override bool TryCancel(DeadlineTicket k){if(dead)return false;E e=Find(k);return e!=null&&a.Remove(e);}
    public override void AdvanceTo(long t){if(dead)throw new ObjectDisposedException("fake");if(t<clock)throw new ArgumentOutOfRangeException("t");if(t>clock&&a.Exists(e=>e.D<=clock))throw new InvalidOperationException();clock=t;}
    public override int DrainDue(DeadlineDue[] dst,int off,int count,out bool more){if(dead)throw new ObjectDisposedException("fake");if(dst==null)throw new ArgumentNullException("dst");if(count<=0||off<0||off>dst.Length-count)throw new ArgumentOutOfRangeException("range");int i=0;
      while(i<count){E best=null;foreach(var e in a)if(e.D<=clock&&(best==null||e.D<best.D||(e.D==best.D&&(reversedTies?e.R>best.R:e.R<best.R))))best=e;if(best==null)break;
      dst[off+i++]=Delivery(best.O,best.K,best.D);a.Remove(best);}more=a.Exists(e=>e.D<=clock);return i;}
    public override void Reset(long t){if(dead)throw new ObjectDisposedException("fake");if(t<0)throw new ArgumentOutOfRangeException("t");if(epoch==long.MaxValue){Dispose();throw new OverflowException();}a.Clear();epoch++;clock=t;rev=0;}
    public override void Dispose(){dead=true;a.Clear();}
}
