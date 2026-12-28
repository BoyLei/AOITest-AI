#if AOI_INTEREST_R2 && !C2_ATOMIC_TEST
using System;
using WorldSpatial.V1.Contracts;
using WorldSpatial.V1.MovementInput;
using WorldSpatial.V1.Integration.PublicFacade;

namespace WorldSpatial.V1.Integration.Deadline;

public sealed partial class DeadlineAoiHost
{
    private sealed partial class InterestPartition
    {
        private int lastPartitionHot, lastPartitionCold;
        private bool lastPartitionUsed;
        internal bool LastPartitionUsed => lastPartitionUsed;
        internal int LastPartitionHot => lastPartitionHot;
        internal int LastPartitionCold => lastPartitionCold;
        internal bool CanPartitionFinalStates => PointFirst && !Locked;

        // General shapes can rotate freely: use a conservative sphere around the entity origin.
        // Fixed measured footprints retain their existing exact coarse predicate.
        private double GenericRadius(in ShapeConfig shape)
        {
            double x = shape.Size.X * .5, y = shape.Size.Y * .5, z = shape.Size.Z * .5;
            double radius = shape.Kind == ShapeKind.Box ? Math.Sqrt(x*x+y*y+z*z)
                : shape.Kind == ShapeKind.Capsule ? shape.Height * .5 + shape.Radius : shape.Radius;
            Position c = shape.LocalCenter;
            radius += Math.Sqrt(c.X*c.X+c.Y*c.Y+c.Z*c.Z) + host.settings.SafetyMargin;
            return radius;
        }

        private bool GenericTouches(in Position p,double radius)
        {
            foreach (ref readonly PointBand b in bands.AsSpan())
                if (p.X >= b.L-radius && p.X <= b.R+radius && p.Z >= b.B-radius && p.Z <= b.T+radius) return true;
            return false;
        }

        private bool ClassifyMeasuredCreate(in FrameEntityChange row)
        {
            ShapeConfig shape=row.Shape;
            Position p=row.Position;
            // Same footprint formula as the fixed-point entry, before binding its slot.
            if (shape.Kind==ShapeKind.Box && shape.Size.X==1 && shape.Size.Z==1 && shape.LocalCenter.X==0 && shape.LocalCenter.Z==0)
            {
                foreach (ref readonly PointBand b in bands.AsSpan())
                    if(p.X>=b.UnitL && p.X<=b.UnitR && p.Z>=b.UnitB && p.Z<=b.UnitT) return true;
                return false;
            }
            double radius=shape.Radius;
            if (shape.Kind==ShapeKind.Box)
            {
                double x=shape.Size.X*.5,z=shape.Size.Z*.5;
                radius=Math.Max(Math.Max(x,z),Math.Sqrt(x*x+z*z));
            }
            double px=p.X+shape.LocalCenter.X,pz=p.Z+shape.LocalCenter.Z;
            foreach (ref readonly PointBand b in bands.AsSpan())
                if(px>=b.L-radius && px<=b.R+radius && pz>=b.B-radius && pz<=b.T+radius) return true;
            return false;
        }

        // Fixed points never need the generic authoritative snapshot. Identity and pin state
        // are checked only for this synchronous row; creation binds a fresh entry.
        private bool ApplyMeasuredState(in FrameEntityChange row, ref int applied, ref bool changed,out bool hot)
        {
            if (row.Created)
            {
                hot=ClassifyMeasuredCreate(in row);
                return CreateState(in row,hot,ref applied,ref changed);
            }
            EntityHandle h=row.Entity;
            if (!Contains(h)) { hot=false; return false; }
            if (entries[h.Slot].Pinned)
            {
                hot=true;
                return host.ApplyFinalEntity(in row,ref applied,ref changed);
            }
            int slot=h.Slot;
            bool effective=points[slot]!=row.Position;
            // The default unit footprint uses the same exact boundary at creation and movement.
            // Nondefault projections retain the original live test (including its rounding guard).
            hot=!effective && stableObserver && !pointSweep && !entries[slot].Different ? !entries[slot].Cold
                : PointTouches(slot,in row.Position,false);
            return ApplyMeasured(in row,hot,effective,ref changed);
        }

        private bool ClassifyGeneric(ref FrameEntityChange row,out EntitySnapshot? current,out bool knownEntry)
        {
            current=null;
            knownEntry=!row.Created && Contains(row.Entity);
            if (knownEntry && entries[row.Entity.Slot].Pinned) return true;
            // Trusted active plan and explicit coverage are compatibility requirements, not cold point samples.
            if(!row.Created && host.TryGetMaintenanceEntity(row.Entity,out EntitySnapshot old)) current=old;
            row.Radius = current.HasValue && current.Value.Shape==row.Shape && knownEntry && entries[row.Entity.Slot].Generic
                ? entries[row.Entity.Slot].GenericRadius : GenericRadius(in row.Shape);
            // Do not erase trusted actual motion semantics for a live compatibility/plan state.
            if(current.HasValue && current.Value.HasMotionPlan)return true;
            return GenericTouches(in row.Position,row.Radius);
        }

        internal bool ApplyFinalStates(Span<FrameEntityChange> frame, bool lifecycle, ref int applied, out bool changed)
        {
            changed = false;
            // Lifecycle-only exception: release old generations before any new generation can occupy its slot.
            // Removal never enters the spatial hot path; transient create/remove never registers.
            if (lifecycle)
            {
                for (int k=0; k<frame.Length; k++)
                    if (frame[k].Removed)
                    {
                        if (!host.ApplyFinalEntity(in frame[k], ref applied, ref changed)) return false;
                    }
            }
            int hot=0;
            // Keep the admitted final array in its original order. A cold entry only updates
            // authoritative state (and any real transition) and immediately advances the cursor.
            // No full-record movement and no second hot scan.
            for (int i=0; i<frame.Length; i++)
            {
                ref FrameEntityChange row=ref frame[i];
                if (row.Removed)
                {
                    // Removed generations were retired in the lifecycle-only prepass above.
                    if (!lifecycle) return false;
                    continue;
                }
                bool isHot;
                if (row.Measured)
                {
                    if (!ApplyMeasuredState(in row,ref applied,ref changed,out isHot)) return false;
                }
                else if (!ApplyGenericState(ref row,ref applied,ref changed,out isHot)) return false;
                if (isHot) hot++;
            }
            lastPartitionUsed=true; lastPartitionHot=hot; lastPartitionCold=frame.Length-hot;
            return true;
        }

        private bool ApplyGenericState(ref FrameEntityChange row,ref int applied,ref bool changed,out bool hot)
        {
            hot=ClassifyGeneric(ref row,out EntitySnapshot? current,out bool knownEntry);
            return hot ? ApplyHotState(in row,ref applied,ref changed,current,knownEntry)
                : ApplyColdState(in row,ref applied,ref changed,current,knownEntry);
        }

        private void TrackGeneric(EntityHandle h, Position point, bool cold, double radius, bool justParked=false,bool? knownEntry=null)
        {
            int slot=h.Slot;
            if (slot>=entries.Length)
            {
                int n=Math.Max(slot+1, Math.Max(16, entries.Length*2));
                Array.Resize(ref entries,n); Array.Resize(ref points,n);
                if (ColdGridRegistration) Array.Resize(ref codes,n);
            }
            extent=Math.Max(extent,slot+1);
            bool fresh=!(knownEntry ?? Contains(h));
            if (fresh) entries[slot]=new Entry { Generation=h.Generation, Generic=true };
            ref Entry entry=ref entries[slot];
            bool updateCell=cold && (fresh || justParked || !entry.Cold || points[slot]!=point);
            if (points[slot]!=point) points[slot]=point;
            entry.Cold=cold; entry.GenericRadius=radius;
            if (updateCell) CachePointCell(slot,in point);
            entry.Classified=pointSweep;
        }

        private bool CreateState(in FrameEntityChange row, bool hot, ref int applied, ref bool changed)
        {
            PublicBatchOperation measured=row.Measured ? new PublicBatchOperation { Kind=PublicBatchKind.Create,
                Entity=row.Entity, Position=row.Position, Shape=row.Shape, Measured=true } : null;
            if (!host.ApplyReservedCreateCore(row.Entity,row.Position,row.Rotation,row.Shape,measured,hot)) return false;
            if (!row.Measured) TrackGeneric(row.Entity,row.Position,!hot,row.Radius);
            else entries[row.Entity.Slot].Classified=pointSweep;
            changed=true; return true;
        }

        private bool ApplyMeasured(in FrameEntityChange row, bool hot, bool effective, ref bool changed)
        {
            EntityHandle h=row.Entity;
            int slot=h.Slot;
            ref Entry e=ref entries[slot];
            if (effective)
            {
                if (!hot)
                {
                    points[slot]=row.Position;
                    if (e.Cold) { e.Unapplied=checked(e.Unapplied+1); CachePointCell(slot,in row.Position); }
                    else { if (!DropPoint(h,ref e,1)) return false; e.Unapplied=Held(h)?0:1; }
                }
                else if (e.Cold)
                {
                    points[slot]=row.Position; e.Unapplied=checked(e.Unapplied+1);
                    if (!Wake(h, ref e)) return false;
                }
                else
                {
                    if (host.SetPositionCore(h,row.Position,1,stableObserver)!=WriteStatus.Queued) return false;
                    points[slot]=row.Position;
                }
                changed=true;
            }
            else if (hot!=!e.Cold)
            {
                if (hot) { if (!Wake(h,ref e)) return false; }
                else if (!DropPoint(h,ref e)) return false;
                changed=true;
            }
            e.Pending=false; e.Classified=pointSweep;
            return true;
        }

        private bool DropGeneric(EntityHandle h, ref Entry e)
        {
            if (!host.CancelCurrentAppointment(h)) return false;
            host.safety.RevokeCertificate(h);
            return Park(h, ref e);
        }

        private bool StoreGeneric(in FrameEntityChange row, ref bool changed,EntitySnapshot? current)
        {
            if(current.HasValue && current.Value.Position==row.Position && current.Value.Orientation==row.Rotation && current.Value.Shape==row.Shape)return true;
            if (host.movement.WriteAndCommitColdFinal(row.Entity,row.Position,row.Rotation,row.Shape)!=WriteStatus.Queued) return false;
            changed=true; return true;
        }

        private bool ApplyColdState(in FrameEntityChange row, ref int applied, ref bool changed,EntitySnapshot? current,bool knownEntry)
        {
            if (row.Created) return CreateState(in row,false,ref applied,ref changed);
            EntityHandle h=row.Entity;
            if (!knownEntry) TrackGeneric(h,row.Position,false,row.Radius,knownEntry:false);
            ref Entry e=ref entries[h.Slot];
            bool justParked=!e.Cold;
            if (justParked) { if (!DropGeneric(h,ref e)) return false; changed=true; }
            if (!StoreGeneric(in row,ref changed,current)) return false;
            TrackGeneric(h,row.Position,true,row.Radius,justParked,knownEntry:true);
            return true;
        }

        private bool ApplyHotState(in FrameEntityChange row, ref int applied, ref bool changed,EntitySnapshot? current,bool knownEntry)
        {
            if (row.Created) return CreateState(in row,true,ref applied,ref changed);
            EntityHandle h=row.Entity;
            if (knownEntry && entries[h.Slot].Cold)
            {
                if (!StoreGeneric(in row,ref changed,current)) return false;
                points[h.Slot]=row.Position;
                if (!Wake(h,ref entries[h.Slot])) return false;
                changed=true;
            }
            else if (!host.ApplyFinalEntity(in row,ref applied,ref changed,current)) return false;
            TrackGeneric(h,row.Position,false,row.Radius,knownEntry:knownEntry); return true;
        }

        private bool ReconcileGeneric(int slot, ref Entry e)
        {
            EntityHandle h=Handle(slot);
            if (!host.TryGetMaintenanceEntity(h,out EntitySnapshot state)) return false;
            Position p=state.Position;
            bool hot=state.HasMotionPlan || GenericTouches(in p,e.GenericRadius);
            if (hot && e.Cold) return Wake(h,ref e);
            if (!hot && !e.Cold)
            {
                if (!DropGeneric(h,ref e)) return false;
                CachePointCell(slot,in p);
            }
            return true;
        }

        // A real legacy operation must keep its original semantics rather than silently changing a
        // trusted motion or layer contract. Only the touched generic entity leaves the ordinary lane.
        internal bool LeaveGenericForLegacy(EntityHandle h)
        {
            if (!Contains(h) || !entries[h.Slot].Generic) return true;
            if (entries[h.Slot].Cold && !Wake(h,ref entries[h.Slot])) return false;
            Forget(h); return true;
        }
    }
}
#endif
