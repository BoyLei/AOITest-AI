using System;
using System.Collections.Generic;

namespace AOITest.Research.Scheduling
{
    // Optional standalone adapter. The caller, never this library, determines when a simulation tick occurs.
    // Single writer only. No background thread; never invoke game logic during AdvanceTo.
    public sealed class LogicalDeadlineWheel : IDisposable
    {
        public readonly struct Ticket
        {
            internal readonly LogicalDeadlineWheel Source;
            public readonly int Slot;
            public readonly long Generation, Epoch, Revision;
            internal Ticket(LogicalDeadlineWheel source,int slot,long generation,long epoch,long revision)
            { Source=source; Slot=slot; Generation=generation; Epoch=epoch; Revision=revision; }
        }
        public readonly struct DueItem
        {
            public readonly Ticket Ticket;
            public readonly long Deadline;
            internal DueItem(Ticket ticket,long deadline) { Ticket=ticket; Deadline=deadline; }
        }
        private struct Entry { internal long Generation, Revision, Deadline; internal byte State; }
        private readonly FishMMO.Core.TimerWheel wheel;
        private readonly Entry[] entries;
        private readonly List<int> fired;
        private readonly DueItem[] ready;
        private int cursor, readyCount;
        private long epoch=1, sequence;
        private bool disposed;
        public long NowTick { get; private set; }

        public LogicalDeadlineWheel(int capacity,int spokes=256,long startTick=0)
        {
            if(capacity<=0 || spokes<1 || spokes>65536 || startTick<0) throw new ArgumentOutOfRangeException();
            entries=new Entry[capacity]; ready=new DueItem[capacity]; fired=new List<int>(capacity);
            wheel=new FishMMO.Core.TimerWheel(spokes,capacity,unchecked((uint)startTick)); NowTick=startTick;
        }
        private bool InRange(int slot) { return (uint)slot<(uint)entries.Length; }
        private bool CanArm(long due) { return !disposed && due>NowTick && due-NowTick<=int.MaxValue && sequence<long.MaxValue; }
        private bool Matches(Ticket ticket) {
            if(disposed || ticket.Source!=this || ticket.Epoch!=epoch || !InRange(ticket.Slot)) return false;
            ref Entry e=ref entries[ticket.Slot];
            return e.State!=0 && e.Generation==ticket.Generation && e.Revision==ticket.Revision;
        }
        private Ticket Set(int slot,long generation,long due) {
            // Validated slot. Raw Schedule replaces its old appointment in place and never allocates.
            wheel.Schedule(slot,unchecked((uint)due)); ref Entry e=ref entries[slot];
            e.State=1;e.Generation=generation;e.Revision=++sequence;e.Deadline=due;
            return new Ticket(this,slot,generation,epoch,sequence);
        }
        public bool TrySchedule(int slot,long generation,long due,out Ticket ticket) {
            ticket=default;
            if(!InRange(slot)||generation<1||!CanArm(due)||entries[slot].State!=0) return false;
            ticket=Set(slot,generation,due);return true;
        }
        public bool TryReschedule(Ticket old,long due,out Ticket replacement) {
            replacement=default;
            if(!CanArm(due)||!Matches(old))return false;
            replacement=Set(old.Slot,old.Generation,due);return true;
        }
        public bool TryCancel(Ticket ticket) {
            if(!Matches(ticket))return false;
            if(entries[ticket.Slot].State==1)wheel.Cancel(ticket.Slot);
            entries[ticket.Slot].State=0;return true;
        }
        public void AdvanceTo(long now) {
            if(disposed)throw new ObjectDisposedException(nameof(LogicalDeadlineWheel));
            if(now<NowTick)throw new ArgumentOutOfRangeException(nameof(now));
            if(now==NowTick)return;
            SkipStale();if(cursor<readyCount)throw new InvalidOperationException("Drain due work before advancing the clock.");
            long span=now-NowTick;fired.Clear();cursor=0;readyCount=0;
            // Beyond the uint half-range all live tickets are due. Retire them, then rebase the empty raw wheel.
            long target=span>int.MaxValue?NowTick+int.MaxValue:now;
            wheel.Advance(unchecked((uint)target),fired); if(target!=now)wheel.Clear(unchecked((uint)now));
            NowTick=now;
            for(int i=0;i<fired.Count;i++){int s=fired[i];ref Entry e=ref entries[s];e.State=2;
                ready[readyCount++]=new DueItem(new Ticket(this,s,e.Generation,epoch,e.Revision),e.Deadline);}
            if(span<wheel.Slots) {
                // Raw wheel visits each due spoke in chronological order, but prepends equal-deadline members.
                for(int i=0;i<readyCount;){int j=i+1;while(j<readyCount&&ready[j].Deadline==ready[i].Deadline)j++;
                    for(int l=i,r=j-1;l<r;l++,r--){DueItem t=ready[l];ready[l]=ready[r];ready[r]=t;}i=j;}
            } else {SortAll();}
        }
        private static bool Later(DueItem a,DueItem b) {
            return a.Deadline>b.Deadline || (a.Deadline==b.Deadline && a.Ticket.Revision>b.Ticket.Revision);
        }
        private void Sift(int p,int end) {
            for(;;){if(p>=end/2)return;int c=p*2+1;
                if(c+1<end&&Later(ready[c+1],ready[c]))c++;
                if(!Later(ready[c],ready[p]))return;DueItem t=ready[c];ready[c]=ready[p];ready[p]=t;p=c;}
        }
        private void SortAll() {
            for(int p=readyCount/2-1;p>=0;p--)Sift(p,readyCount);
            for(int end=readyCount-1;end>0;end--){DueItem t=ready[0];ready[0]=ready[end];ready[end]=t;Sift(0,end);}
        }
        private void SkipStale() {while(cursor<readyCount&&!Matches(ready[cursor].Ticket))cursor++;}
        public int DrainDue(DueItem[] output,int offset,int length,out bool more) {
            if(disposed)throw new ObjectDisposedException(nameof(LogicalDeadlineWheel));
            if(output==null)throw new ArgumentNullException(nameof(output));
            if(length<1||offset<0||offset>output.Length-length)throw new ArgumentOutOfRangeException();
            int n=0;SkipStale();while(n<length&&cursor<readyCount){DueItem t=ready[cursor++];entries[t.Ticket.Slot].State=0;
                output[offset+n++]=t;SkipStale();}more=cursor<readyCount;return n;
        }
        private void ClearState(long startTick) {
            wheel.Clear(unchecked((uint)startTick));Array.Clear(entries,0,entries.Length);Array.Clear(ready,0,readyCount);
            fired.Clear();cursor=readyCount=0;NowTick=startTick;sequence=0;
        }
        public void Reset(long startTick) {
            if(disposed)throw new ObjectDisposedException(nameof(LogicalDeadlineWheel));
            if(startTick<0)throw new ArgumentOutOfRangeException(nameof(startTick));
            if(epoch==long.MaxValue){Dispose();throw new OverflowException("No fresh epoch: scheduler retired.");}
            ClearState(startTick);epoch++;
        }
        public void Dispose() {
            if(disposed)return;
            disposed=true;ClearState(0);
        }
    }
}