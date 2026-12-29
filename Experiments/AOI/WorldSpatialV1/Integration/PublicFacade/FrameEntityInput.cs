using System;
using System.Collections.Generic;
using WorldSpatial.V1.Contracts;
using WorldSpatial.V1.Integration.Deadline;

namespace WorldSpatial.V1.Integration.PublicFacade;

// One ordinary final Position state per complete identity. No original pose/shape copy or AOI command.
internal struct FrameEntityChange
{
    internal EntityHandle Entity;
    internal Position Position;
    internal Rotation Rotation;
    internal ShapeConfig Shape;
    internal bool Created, Removed, Measured, DeferredMeasuredShape;
    internal double Radius;
}

public sealed partial class PublicAoiWorld
{
    private struct FrameEntitySlot { internal int Stamp, Index, Accepted; }
    private FrameEntitySlot[] frameEntitySlots = Array.Empty<FrameEntitySlot>();
    private FrameEntityChange[] frameEntityChanges = Array.Empty<FrameEntityChange>();
    private int frameEntityStamp = 1, frameEntityCount, frameOrdinaryCreates;
    private bool frameDirectLifecycle, frameDirectObservers;
    private int directPointAccepted, compatibilityExtraAccepted;
    // Only explicit compatibility entities/physical slots enter this set; ordinary reads are indexed.
    private readonly HashSet<int> compatibilitySlots = new();
    private bool compatibilityCreate = false;

    private bool TrySealEntityChanges(out bool lifecycle, out bool observerOperations)
    {
        lifecycle=frameDirectLifecycle; observerOperations=frameDirectObservers;
        return frameEntityCount!=0;
    }

    private void ResetFinalRows()
    {
        frameEntityCount=directPointAccepted=frameOrdinaryCreates=compatibilityExtraAccepted=0;
        frameDirectLifecycle=frameDirectObservers=false;
        compatibilitySlots.Clear();
        if(frameEntityStamp==int.MaxValue) { Array.Clear(frameEntitySlots,0,frameEntitySlots.Length);frameEntityStamp=1; }
        else frameEntityStamp++;
    }

    private bool UsesOrdinary(EntityHandle h)
    {
#if C2_ATOMIC_TEST
        return false;
#else
        if (compatibilityCreate || (compatibilitySlots.Count!=0 && compatibilitySlots.Contains(h.Slot))) return false;
#if AOI_INTEREST_R2
        if (authority?.Active(h)!=null || (!host.PointFirst && IsPositionStream(h))) return false;
#endif
        return !host.PublicHasExplicitCoverage(h);
#endif
    }

    private int FindFinal(EntityHandle h)
    {
        if ((uint)h.Slot >= (uint)frameEntitySlots.Length) return -1;
        FrameEntitySlot m=frameEntitySlots[h.Slot];
        return m.Stamp==frameEntityStamp && (uint)m.Index<(uint)frameEntityCount && frameEntityChanges[m.Index].Entity==h ? m.Index : -1;
    }

    private int ReserveFinal(int slot)
    {
        if(slot>=frameEntitySlots.Length) Array.Resize(ref frameEntitySlots,Math.Max(slot+1,Math.Max(16,frameEntitySlots.Length*2)));
        if(frameEntityCount==frameEntityChanges.Length) Array.Resize(ref frameEntityChanges,Math.Max(16,frameEntityChanges.Length*2));
        return frameEntityCount;
    }

    private void CommitFinal(int slot,int index)
    {
        frameEntitySlots[slot]=new FrameEntitySlot {Stamp=frameEntityStamp,Index=index,Accepted=1};
        frameEntityCount++;
    }

    // Initialize the reserved (not yet accepted) actual final row. A rejected write never
    // exposes the row or increments the frame count. A position write need not seed old point.
    private bool TrySeedFinal(EntityHandle h,PublicBatchKind kind,in Position position,ref FrameEntityChange row,out bool measuredDomain)
    {
        measuredDomain=false;
#if AOI_INTEREST_R2
        if(host.TryCheckMeasuredSeed(h,out bool measured))
        {
            measuredDomain=kind==PublicBatchKind.SetPosition && MeasuredGrid.Supports(in position);
            if(measuredDomain)
            {
                // Existing unpinned fixed point: true immutable shape remains in the interest
                // entry. No full row clear/copy, no old coordinate or shape fetch.
                row.Entity=h;
                row.Created=row.Removed=false;
                row.Measured=row.DeferredMeasuredShape=true;
                row.Rotation=Rotation.Identity;
                row.Radius=0;
                return true; // caller writes the new valid point before publishing map/count
            }
            row=default;
            row.Entity=h;
            if(!host.TryReadMeasuredSeed(h,kind==PublicBatchKind.SetPosition,out row.Position,out row.Shape,out _))return false;
            row.Measured=true;
            row.Rotation=Rotation.Identity;
            return true;
        }
        row=default;
        row.Entity=h;
        row.Measured=measured || (pendingMeasured!=null && pendingMeasured.Contains(h));
#else
        row=default;
        row.Entity=h;
#endif
        if(!host.PublicTryReadFinalAdmission(h,kind==PublicBatchKind.SetPosition,kind==PublicBatchKind.SetShape,kind==PublicBatchKind.SetOrientation,out row.Position,out row.Shape,out row.Rotation)) return false;
#if AOI_INTEREST_R2
        if(row.Measured && !host.ReadAuthority(h,out row.Position,out _,out _,out _))return false;
        measuredDomain=row.Measured && kind==PublicBatchKind.SetPosition && MeasuredGrid.Supports(in position);
#endif
        return true;
    }

    // Only exceptional out-of-domain validation or real compatibility needs the immutable
    // fixed shape in this row. Resolve through the same complete measured identity before use.
    private bool MaterializeMeasuredShape(ref FrameEntityChange row)
    {
#if AOI_INTEREST_R2
        if(row.DeferredMeasuredShape)
        {
            if(!host.TryReadMeasuredSeed(row.Entity,true,out _,out row.Shape,out _))return false;
            row.Rotation=Rotation.Identity;
            row.DeferredMeasuredShape=false;
        }
#endif
        return true;
    }

    private void AddOrdinaryCreate(EntityHandle h,Position p,ShapeConfig shape)
    {
        int i=ReserveFinal(h.Slot);
        ref FrameEntityChange row=ref frameEntityChanges[i];
        row=default; row.Entity=h; row.Position=p; row.Rotation=Rotation.Identity; row.Shape=shape; row.Created=true;
        CommitFinal(h.Slot,i); directPointAccepted++;frameOrdinaryCreates++;
    }

    private void MarkMeasuredFinal(EntityHandle h)
    {
        int i=FindFinal(h);if(i>=0)frameEntityChanges[i].Measured=true;
    }

    private void AddOrdinaryRemove(EntityHandle h)
    {
        int i=FindFinal(h);
        if(i<0)
        {
            // A deletion does not need the old transform, only the actual complete identity.
            i=ReserveFinal(h.Slot);
            ref FrameEntityChange row=ref frameEntityChanges[i];
            row=default;row.Entity=h;row.Removed=true;
            CommitFinal(h.Slot,i);
        }
        else
        {
            frameEntityChanges[i].Removed=true;
            frameEntitySlots[h.Slot].Accepted++;
        }
        directPointAccepted++;frameDirectLifecycle=true;
    }

    private bool TryOrdinaryEdit(EntityHandle h,PublicBatchKind kind,Position position,Rotation rotation,ShapeConfig shape,out WriteStatus status,bool writableChecked=false,int knownIndex=-2)
    {
        status=WriteStatus.Conflict;
        int i=knownIndex==-2?FindFinal(h):knownIndex;
        bool repeated=i>=0 && !frameEntityChanges[i].Removed && !compatibilityCreate
            && (compatibilitySlots.Count==0 || !compatibilitySlots.Contains(h.Slot));
        if(!repeated)
        {
            if(!UsesOrdinary(h))return false;
            if(!writableChecked && !host.PublicIsWritableEntity(h)){status=WriteStatus.InvalidHandle;return true;}
        }
        // A repeated accepted row cannot become non-writable except Remove/compatibility,
        // both of which invalidate this path before entering it. Fixed measured R/Shape
        // rejection precedes capacity validation as in the public endpoint.
        if(repeated && kind!=PublicBatchKind.SetPosition && frameEntityChanges[i].Measured) return true;
        if(PendingStagedCount==int.MaxValue)throw new OverflowException("Pending write count cannot represent another accepted operation.");
        bool fresh=i<0;
        if(fresh)i=ReserveFinal(h.Slot);
        ref FrameEntityChange row=ref frameEntityChanges[i];
        bool measuredDomain=false;
        if(fresh && !TrySeedFinal(h,kind,in position,ref row,out measuredDomain)){status=WriteStatus.InvalidInput;return true;}
        if(row.Removed){status=WriteStatus.InvalidHandle;return true;}
        if(kind==PublicBatchKind.SetPosition)
        {
#if AOI_INTEREST_R2
            if(!fresh)measuredDomain=row.Measured && MeasuredGrid.Supports(in position);
            // Strict finite measured bounds already reject NaN and both infinities.
            if(!measuredDomain)
#endif
            {
                if(!IsFinite(position)){status=WriteStatus.InvalidInput;return true;}
                if(!(repeated && row.Position==position) &&
                    ((row.DeferredMeasuredShape && !MaterializeMeasuredShape(ref row)) || !host.PublicCanPlace(position,row.Shape,row.Rotation)))
                {status=WriteStatus.InvalidInput;return true;}
            }
            row.Position=position;
        }
        else if(kind==PublicBatchKind.SetOrientation)
        {
            if(row.Measured){status=WriteStatus.Conflict;return true;}
            if(!(repeated && row.Rotation==rotation) && (!IsValidRotation(rotation)||!host.PublicCanPlace(row.Position,row.Shape,rotation))){status=WriteStatus.InvalidInput;return true;}
            row.Rotation=rotation;
        }
        else
        {
            if(row.Measured){status=WriteStatus.Conflict;return true;}
            if(!(repeated && row.Shape==shape) && (!IsValidShape(shape)||!host.PublicCanPlace(row.Position,shape,row.Rotation))){status=WriteStatus.InvalidInput;return true;}
            row.Shape=shape;
        }
        directPointAccepted++;
        if(fresh)CommitFinal(h.Slot,i);
        else frameEntitySlots[h.Slot].Accepted++;
        status=WriteStatus.Queued;return true;
    }

    // Compatibility admission is a true boundary for the affected slot only. Move that one row
    // (and no unrelated row) to the old ordered lane, including the accepted position count.
    // No global ordinary frame materialization. Prior ordinary edits are the final state as of this barrier.
    private void MakeCompatibility(EntityHandle h)
    {
#if !C2_ATOMIC_TEST
        if(!compatibilitySlots.Add(h.Slot)) return;
        int i=FindFinal(h);
        if(i<0)return;
        if(frameEntityChanges[i].Removed)throw new InvalidOperationException("Cannot queue compatibility for removed identity.");
        if(frameEntityChanges[i].DeferredMeasuredShape && !MaterializeMeasuredShape(ref frameEntityChanges[i]))throw new InvalidOperationException("Measured shape disappeared before compatibility boundary.");
        FrameEntityChange row=frameEntityChanges[i];
        int last=--frameEntityCount;
        if(i!=last)
        {
            frameEntityChanges[i]=frameEntityChanges[last];
            EntityHandle moved=frameEntityChanges[i].Entity;
            ref FrameEntitySlot map=ref frameEntitySlots[moved.Slot];
            if(map.Stamp==frameEntityStamp && map.Index==last)map.Index=i;
        }
        int accepted=frameEntitySlots[h.Slot].Accepted;
        frameEntitySlots[h.Slot]=default;
        directPointAccepted-=accepted;
        int represented=0;
        var transform=new PendingTransform {Position=row.Position,Orientation=row.Rotation,Shape=row.Shape};
        if(!row.Created)
        {
            if(!host.PublicTryGetPublishedTransform(h,out _,out ShapeConfig actualShape,out Rotation actualRotation,out transform.MotionRevision))
                throw new InvalidOperationException("Published identity disappeared before compatibility boundary.");
            // Only effective terminal changes invalidate a trusted prior plan at this barrier.
            if(actualShape!=row.Shape || actualRotation!=row.Rotation)transform.MotionRevision=null;
        }
        if(row.Created || !row.Measured)
        {
            if(row.Created)frameOrdinaryCreates--;
            // Preserve the exact final ordinary transform as one compatibility-prefix entry, not
            // a sequence of reconstructed intermediate geometries. It is removed from the ordinary array.
            frameInput.AppendCompatibilityDerivation(new PublicBatchOperation {Kind=PublicBatchKind.FinalSnapshot,Entity=h,FinalSnapshot=row,FinalAccepted=accepted});
            represented=1;
        }
        else if(accepted>0)
        {
            int index=positionOperations.Count;
            positionOperations.Add(new PublicPositionWrite(h,row.Position,accepted));
            pending.Add(new PublicBatchSlot(index));
            mergedPositionWriteCount+=accepted-1;
            represented+=accepted;
        }
        if(represented<accepted)compatibilityExtraAccepted+=accepted-represented;
        ReserveTransformRow();StoreTransform(h,transform);
#endif
    }
}
