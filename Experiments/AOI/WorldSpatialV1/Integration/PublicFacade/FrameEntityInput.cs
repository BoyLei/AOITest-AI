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
    internal bool Created, Removed, Measured, Applied;
    internal double Radius;
    internal int Accepted, PositionWrites;
}

public sealed partial class PublicAoiWorld
{
    private struct FrameEntitySlot { internal int Stamp, Index; }
    private FrameEntitySlot[] frameEntitySlots = Array.Empty<FrameEntitySlot>();
    private FrameEntityChange[] frameEntityChanges = Array.Empty<FrameEntityChange>();
    private int frameEntityStamp = 1, frameEntityCount, frameOrdinaryCreates;
    private bool frameDirectLifecycle, frameDirectObservers;
    private int directPointAccepted, compatibilityExtraAccepted;
    // Only explicit compatibility entities/physical slots enter this set; ordinary reads are indexed.
    private readonly HashSet<int> compatibilitySlots = new();
    private bool compatibilityCreate;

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
        frameEntitySlots[slot]=new FrameEntitySlot {Stamp=frameEntityStamp,Index=index};
        frameEntityCount++;
    }

    private int AppendFinal(in FrameEntityChange row)
    {
        int index=ReserveFinal(row.Entity.Slot);
        frameEntityChanges[index]=row;
        CommitFinal(row.Entity.Slot,index);
        return index;
    }

    // Initialize the reserved (not yet accepted) actual final row. A rejected write never
    // exposes the row or increments the frame count. A position write need not seed old point.
    private bool TrySeedFinal(EntityHandle h,PublicBatchKind kind,ref FrameEntityChange row)
    {
        row=default;
        row.Entity=h;
#if AOI_INTEREST_R2
        if(host.TryReadMeasuredSeed(h,kind==PublicBatchKind.SetPosition,out row.Position,out row.Shape,out bool measured))
        {
            row.Measured=true;
            row.Rotation=Rotation.Identity;
            return true;
        }
        row.Measured=measured || (pendingMeasured!=null && pendingMeasured.Contains(h));
#endif
        if(!host.PublicTryReadFinalAdmission(h,kind==PublicBatchKind.SetPosition,out row.Position,out row.Shape,out row.Rotation)) return false;
#if AOI_INTEREST_R2
        if(row.Measured && !host.ReadAuthority(h,out row.Position,out _,out _,out _))return false;
#endif
        return true;
    }

    private void AddOrdinaryCreate(EntityHandle h,Position p,ShapeConfig shape)
    {
        var row=new FrameEntityChange {Entity=h,Position=p,Rotation=Rotation.Identity,Shape=shape,Created=true,Accepted=1};
        AppendFinal(in row); directPointAccepted++;frameOrdinaryCreates++;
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
            var removed=new FrameEntityChange {Entity=h,Removed=true,Accepted=1};
            AppendFinal(in removed);
        }
        else
        {
            frameEntityChanges[i].Removed=true;
            frameEntityChanges[i].Accepted++;
        }
        directPointAccepted++;frameDirectLifecycle=true;
    }

    private bool TryOrdinaryEdit(EntityHandle h,PublicBatchKind kind,Position position,Rotation rotation,ShapeConfig shape,out WriteStatus status,bool writableChecked=false)
    {
        status=WriteStatus.Conflict;
        if(!UsesOrdinary(h))return false;
        if(!writableChecked && !host.PublicIsWritableEntity(h)){status=WriteStatus.InvalidHandle;return true;}
        if(PendingStagedCount==int.MaxValue)throw new OverflowException("Pending write count cannot represent another accepted operation.");
        int i=FindFinal(h);
        bool fresh=i<0;
        if(fresh)i=ReserveFinal(h.Slot);
        ref FrameEntityChange row=ref frameEntityChanges[i];
        if(fresh && !TrySeedFinal(h,kind,ref row)){status=WriteStatus.InvalidInput;return true;}
        if(row.Removed){status=WriteStatus.InvalidHandle;return true;}
        if(kind==PublicBatchKind.SetPosition)
        {
            if(!IsFinite(position)){status=WriteStatus.InvalidInput;return true;}
#if AOI_INTEREST_R2
            if(!(row.Measured && MeasuredGrid.Supports(position)) && !host.PublicCanPlace(position,row.Shape,row.Rotation))
#else
            if(!host.PublicCanPlace(position,row.Shape,row.Rotation))
#endif
            {status=WriteStatus.InvalidInput;return true;}
            row.Position=position;row.PositionWrites++;
        }
        else if(kind==PublicBatchKind.SetOrientation)
        {
            if(row.Measured){status=WriteStatus.Conflict;return true;}
            if(!IsValidRotation(rotation)||!host.PublicCanPlace(row.Position,row.Shape,rotation)){status=WriteStatus.InvalidInput;return true;}
            row.Rotation=rotation;
        }
        else
        {
            if(row.Measured){status=WriteStatus.Conflict;return true;}
            if(!IsValidShape(shape)||!host.PublicCanPlace(row.Position,shape,row.Rotation)){status=WriteStatus.InvalidInput;return true;}
            row.Shape=shape;
        }
        row.Accepted++;directPointAccepted++;
        if(fresh)CommitFinal(h.Slot,i);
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
        FrameEntityChange row=frameEntityChanges[i];
        if(row.Removed)throw new InvalidOperationException("Cannot queue compatibility for removed identity.");
        int last=--frameEntityCount;
        if(i!=last)
        {
            frameEntityChanges[i]=frameEntityChanges[last];
            EntityHandle moved=frameEntityChanges[i].Entity;
            ref FrameEntitySlot map=ref frameEntitySlots[moved.Slot];
            if(map.Stamp==frameEntityStamp && map.Index==last)map.Index=i;
        }
        frameEntitySlots[h.Slot]=default;
        directPointAccepted-=row.Accepted;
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
            frameInput.AppendCompatibilityDerivation(new PublicBatchOperation {Kind=PublicBatchKind.FinalSnapshot,Entity=h,FinalSnapshot=row});
            represented=1;
        }
        else if(row.PositionWrites>0)
        {
            int index=positionOperations.Count;
            positionOperations.Add(new PublicPositionWrite(h,row.Position,row.PositionWrites));
            pending.Add(new PublicBatchSlot(index));
            mergedPositionWriteCount+=row.PositionWrites-1;
            represented+=row.PositionWrites;
        }
        if(represented<row.Accepted)compatibilityExtraAccepted+=row.Accepted-represented;
        ReserveTransformRow();StoreTransform(h,transform);
#endif
    }
}
