using System;
using System.Runtime.CompilerServices;

namespace AOITest.Research.Deadlines
{
    /// <summary>A world-local entity slot and its live generation. Reused entity slots must change generation.</summary>
    public readonly struct DeadlineOwner : IEquatable<DeadlineOwner>
    {
        public int Slot { get; }
        public long Generation { get; }
        public DeadlineOwner(int slot, long generation) { Slot = slot; Generation = generation; }
        public bool IsValid { get { return Slot >= 0 && Generation > 0; } }
        public bool Equals(DeadlineOwner other) { return Slot == other.Slot && Generation == other.Generation; }
        public override bool Equals(object obj) { return obj is DeadlineOwner && Equals((DeadlineOwner)obj); }
        public override int GetHashCode() { return unchecked(Slot * 397 ^ Generation.GetHashCode()); }
        public static bool operator ==(DeadlineOwner a, DeadlineOwner b) { return a.Equals(b); }
        public static bool operator !=(DeadlineOwner a, DeadlineOwner b) { return !a.Equals(b); }
    }

    /// <summary>An opaque receipt; equality compares all identity/version fields. Having a receipt is not proof it is still live.</summary>
    public readonly struct DeadlineTicket : IEquatable<DeadlineTicket>
    {
        internal readonly object Identity;
        internal readonly long Epoch, Generation, Revision;
        internal readonly int Slot;
        internal DeadlineTicket(object identity, long epoch, int slot, long generation, long revision)
        { Identity = identity; Epoch = epoch; Slot = slot; Generation = generation; Revision = revision; }
        public bool IsIssued { get { return Identity != null; } }
        public bool Equals(DeadlineTicket other)
        { return ReferenceEquals(Identity,other.Identity) && Epoch==other.Epoch && Slot==other.Slot && Generation==other.Generation && Revision==other.Revision; }
        public override bool Equals(object obj) { return obj is DeadlineTicket && Equals((DeadlineTicket)obj); }
        public override int GetHashCode()
        {
            unchecked {
                int h = Identity == null ? 0 : RuntimeHelpers.GetHashCode(Identity);
                h = h * 397 ^ Epoch.GetHashCode(); h = h * 397 ^ Slot;
                h = h * 397 ^ Generation.GetHashCode(); return h * 397 ^ Revision.GetHashCode();
            }
        }
        public static bool operator ==(DeadlineTicket a, DeadlineTicket b) { return a.Equals(b); }
        public static bool operator !=(DeadlineTicket a, DeadlineTicket b) { return !a.Equals(b); }
    }

    /// <summary>One physical delivery, not proof of a body update or of a current session.</summary>
    public readonly struct DeadlineDue
    {
        public DeadlineOwner Owner { get; }
        public DeadlineTicket Ticket { get; }
        public long DueTick { get; }
        internal DeadlineDue(DeadlineOwner owner, DeadlineTicket ticket, long dueTick) { Owner=owner; Ticket=ticket; DueTick=dueTick; }
    }

    /// <summary>Single writer, absolute integer clock. Does not invoke application code or own world state.</summary>
    public interface IAoiDeadlineScheduler : IDisposable
    {
        long NowTick { get; }
        void AdvanceTo(long nowTick);
        bool TrySchedule(DeadlineOwner owner, long dueTick, out DeadlineTicket ticket);
        bool TryReschedule(DeadlineTicket old, long dueTick, out DeadlineTicket replacement);
        bool TryCancel(DeadlineTicket ticket);
        int DrainDue(DeadlineDue[] output, int offset, int count, out bool moreDue);
        void Reset(long startTick);
    }

    /// <summary>Issue and inspect receipts scoped to this provider. Its private identity never retains the scheduler or world.</summary>
    public abstract class DeadlineSchedulerBase : IAoiDeadlineScheduler
    {
        private readonly object identity = new object();
        protected DeadlineTicket Issue(long epoch, int slot, long generation, long revision)
        {
            if (epoch <= 0 || slot < 0 || generation <= 0 || revision <= 0) throw new ArgumentOutOfRangeException();
            return new DeadlineTicket(identity,epoch,slot,generation,revision);
        }
        protected bool TryUnpack(DeadlineTicket ticket, out long epoch, out int slot, out long generation, out long revision)
        {
            if (!ReferenceEquals(ticket.Identity,identity)) { epoch=generation=revision=0; slot=-1; return false; }
            epoch=ticket.Epoch; slot=ticket.Slot; generation=ticket.Generation; revision=ticket.Revision; return true;
        }
        protected DeadlineDue Delivery(DeadlineOwner owner, DeadlineTicket ticket, long dueTick)
        {
            if (!ReferenceEquals(ticket.Identity,identity)) throw new ArgumentException("Receipt belongs to another provider.");
            return new DeadlineDue(owner,ticket,dueTick);
        }
        public abstract long NowTick { get; }
        public abstract void AdvanceTo(long nowTick);
        public abstract bool TrySchedule(DeadlineOwner owner,long dueTick,out DeadlineTicket ticket);
        public abstract bool TryReschedule(DeadlineTicket old,long dueTick,out DeadlineTicket replacement);
        public abstract bool TryCancel(DeadlineTicket ticket);
        public abstract int DrainDue(DeadlineDue[] output,int offset,int count,out bool moreDue);
        public abstract void Reset(long startTick);
        public abstract void Dispose();
    }
}
