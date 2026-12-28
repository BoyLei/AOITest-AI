using System;
using System.Collections.Generic;

namespace AOITest.Research.Deadlines
{
    /// <summary>Independent reference backend: fixed-capacity indexed min-heap, ordered by (deadline, admission sequence).
    /// O(log n) schedule/cancel/reschedule/pop, constant-time advance; no wall clock or callback.</summary>
    public sealed class ReferenceDeadlineScheduler : DeadlineSchedulerBase
    {
        private struct Entry
        {
            internal DeadlineOwner Owner;
            internal long Due, SlotGeneration, Revision;
            internal int HeapIndex; // Only read after Live.
            internal bool Live;
        }
        private readonly Entry[] entries;
        private readonly int[] heap, free;
        private readonly Dictionary<DeadlineOwner,int> owners;
        private int count, freeCount;
        private long now, epoch=1, sequence;
        private bool disposed, exhausted;
        public override long NowTick { get { return now; } }
        public ReferenceDeadlineScheduler(int capacity,long startTick=0)
        {
            if (capacity<=0) throw new ArgumentOutOfRangeException(nameof(capacity));
            if (startTick<0) throw new ArgumentOutOfRangeException(nameof(startTick));
            entries=new Entry[capacity]; heap=new int[capacity]; free=new int[capacity];
            owners=new Dictionary<DeadlineOwner,int>(capacity); ClearEntries(startTick);
        }
        private void CheckOpen()
        { if (disposed) throw new ObjectDisposedException(nameof(ReferenceDeadlineScheduler)); }
        private void ClearEntries(long tick)
        {
            owners.Clear(); Array.Clear(entries,0,entries.Length);
            for(int i=0;i<free.Length;i++) free[i]=free.Length-1-i;
            count=0; freeCount=free.Length; sequence=0; now=tick;
        }
        private bool CanIssue(long due)
        {
            if (disposed || exhausted || due<=now) return false;
            if (sequence!=long.MaxValue) return true;
            // Never mutate an old appointment to make room. It may still be cancelled or drained.
            exhausted=true; return false;
        }
        private bool Matches(DeadlineTicket ticket,out int slot)
        {
            long e,g,r;
            if (!TryUnpack(ticket,out e,out slot,out g,out r) || disposed || e!=epoch || (uint)slot>=(uint)entries.Length) return false;
            return entries[slot].Live && entries[slot].SlotGeneration==g && entries[slot].Revision==r;
        }
        private DeadlineTicket Receipt(int s) { return Issue(epoch,s,entries[s].SlotGeneration,entries[s].Revision); }
        public override bool TrySchedule(DeadlineOwner owner,long dueTick,out DeadlineTicket ticket)
        {
            ticket=default(DeadlineTicket);
            if (!owner.IsValid || freeCount==0 || !CanIssue(dueTick) || owners.ContainsKey(owner)) return false;
            int s=free[freeCount-1];
            if (entries[s].SlotGeneration==long.MaxValue) {exhausted=true; return false;}
            --freeCount; ref Entry entry=ref entries[s]; entry.SlotGeneration++; entry.Live=true;
            entry.Owner=owner; entry.Due=dueTick; entry.Revision=++sequence;
            owners.Add(owner,s); int pos=count++; Move(pos,s); Up(pos);
            ticket=Receipt(s); return true;
        }
        public override bool TryReschedule(DeadlineTicket old,long dueTick,out DeadlineTicket replacement)
        {
            replacement=default(DeadlineTicket); int s;
            if (!Matches(old,out s) || !CanIssue(dueTick)) return false;
            // Validate all failure conditions before invalidating old revision.
            entries[s].Due=dueTick; entries[s].Revision=++sequence; Fix(entries[s].HeapIndex);
            replacement=Receipt(s); return true;
        }
        public override bool TryCancel(DeadlineTicket ticket)
        {
            int s; if (!Matches(ticket,out s)) return false;
            Remove(s); return true;
        }
        private bool Less(int s,int t)
        { return entries[s].Due<entries[t].Due || (entries[s].Due==entries[t].Due && entries[s].Revision<entries[t].Revision); }
        private void Move(int pos,int s) { heap[pos]=s;entries[s].HeapIndex=pos; }
        private void Up(int i)
        {
            int s=heap[i];
            while(i>0) {int parent=(i-1)/2; if(!Less(s,heap[parent]))break; Move(i,heap[parent]); i=parent;}
            Move(i,s);
        }
        private void Down(int i)
        {
            int s=heap[i];
            while(i<count/2){int c=i*2+1; if(c+1<count&&Less(heap[c+1],heap[c]))++c;
                if(!Less(heap[c],s))break; Move(i,heap[c]);i=c;}
            Move(i,s);
        }
        private void Fix(int i) { if(i>0&&Less(heap[i],heap[(i-1)/2]))Up(i);else Down(i); }
        private void Remove(int s)
        {
            ref Entry entry=ref entries[s];int pos=entry.HeapIndex;
            owners.Remove(entry.Owner); entry.Live=false; entry.Owner=default(DeadlineOwner);
            --count; if(pos<count){Move(pos,heap[count]);Fix(pos);}
            free[freeCount++]=s;
        }
        private bool HasDue() { return count>0 && entries[heap[0]].Due<=now; }
        public override void AdvanceTo(long nowTick)
        {
            CheckOpen(); if(nowTick<now)throw new ArgumentOutOfRangeException(nameof(nowTick));
            if(nowTick==now)return;
            if(HasDue())throw new InvalidOperationException("Drain or retire outstanding due items in this tick before advancing.");
            now=nowTick;
        }
        public override int DrainDue(DeadlineDue[] output,int offset,int length,out bool moreDue)
        {
            CheckOpen();if(output==null)throw new ArgumentNullException(nameof(output));
            if(offset<0||length<1||offset>output.Length-length)throw new ArgumentOutOfRangeException();
            int n=0;while(n<length&&HasDue()){
                int s=heap[0];output[offset+n++]=Delivery(entries[s].Owner,Receipt(s),entries[s].Due);Remove(s);
            }moreDue=HasDue();return n;
        }
        public override void Reset(long startTick)
        {
            CheckOpen(); if(startTick<0)throw new ArgumentOutOfRangeException(nameof(startTick));
            if(epoch==long.MaxValue || exhausted){Dispose(); throw new OverflowException("Instance retired; create a new identity.");}
            ++epoch; ClearEntries(startTick);
        }
        public override void Dispose() { if(disposed)return; disposed=true; ClearEntries(0); }
    }
}
