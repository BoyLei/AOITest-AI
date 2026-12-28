using System;
using WorldSpatial.V1.Contracts;
using WorldSpatial.V1.Integration.Deadline;

namespace WorldSpatial.V1.Integration.PublicFacade;

// Actual final entity state only. No prediction, motion plan, coverage, reservation or observer commands.
internal struct FrameEntityChange
{
    internal EntityHandle Entity;
    internal Position Position;
    internal Rotation Rotation;
    internal ShapeConfig Shape;
    internal bool Created, Removed, Measured, Applied;
    internal bool HasOld, HasPlan;
    internal double Radius;
    internal Position OldPosition;
    internal Rotation OldRotation;
    internal ShapeConfig OldShape;
    internal bool PoseChanged => Position != OldPosition || Rotation != OldRotation;
    internal bool ShapeChanged => Shape != OldShape;
    internal int Accepted;
}

public sealed partial class PublicAoiWorld
{
    private struct FrameEntitySlot { internal int Stamp, Index; }
    private FrameEntitySlot[] frameEntitySlots = Array.Empty<FrameEntitySlot>();
    private FrameEntityChange[] frameEntityChanges = Array.Empty<FrameEntityChange>();
    private int frameEntityStamp = 1, frameEntityCount;
    private bool frameDirectInvalid, frameDirectLifecycle, frameDirectObservers;
    private int directPointAccepted;

    // Seal only the admitted ordinary input lane. Compatibility events remain in the original ordered lane.
    // The original operation slots remain intact for identity reservations and the legacy transaction path.
    private bool TrySealEntityChanges(out bool lifecycle, out bool observerOperations)
    {
        lifecycle = frameDirectLifecycle; observerOperations = frameDirectObservers;
        if (!frameDirectInvalid && motionOperations.Count == 0 && frameInput.CompatibilityDerivations.Count == 0
#if AOI_INTEREST_R2
            && authority == null && host.PendingColdCount == 0
#endif
            && frameEntityCount != 0) return true;
        // Pure ordinary writes were accumulated during admission. The old ordered path remains
        // only for frozen compatibility conditions; do not re-aggregate its input.
        lifecycle = observerOperations = false;
        return false;
    }

    private void ResetFinalRows()
    {
        frameEntityCount = directPointAccepted = 0;
        frameDirectInvalid = frameDirectLifecycle = frameDirectObservers = false;
        if (frameEntityStamp == int.MaxValue) { Array.Clear(frameEntitySlots, 0, frameEntitySlots.Length); frameEntityStamp = 1; }
        else frameEntityStamp++;
    }

    private bool RecordFinal(EntityHandle entity, PublicBatchKind kind, in PendingTransform prior,
        Position position = default, Rotation rotation = default, ShapeConfig shape = default, bool measured = false)
    {
        if (frameDirectInvalid || motionOperations.Count != 0 || frameInput.CompatibilityDerivations.Count != 0) { frameDirectInvalid = true; return false; }
#if AOI_INTEREST_R2
        if (authority != null || (measured && !host.PointFirst)) { frameDirectInvalid = true; return false; }
#endif
        if (entity.Owner != Owner || entity.Generation <= 0 || entity.Slot < 0 || (!measured && host.PublicHasExplicitCoverage(entity)))
        { frameDirectInvalid = true; return false; }
        int slot = entity.Slot;
        if (slot >= frameEntitySlots.Length) Array.Resize(ref frameEntitySlots, Math.Max(slot+1, Math.Max(16, frameEntitySlots.Length*2)));
        ref FrameEntitySlot mark = ref frameEntitySlots[slot];
        bool seen = mark.Stamp == frameEntityStamp && frameEntityChanges[mark.Index].Entity == entity;
        if (!seen)
        {
            if (mark.Stamp == frameEntityStamp && (!frameEntityChanges[mark.Index].Removed || kind != PublicBatchKind.Create))
            { frameDirectInvalid = true; return false; }
            if (frameEntityCount == frameEntityChanges.Length) Array.Resize(ref frameEntityChanges, Math.Max(16, frameEntityChanges.Length*2));
            mark = new FrameEntitySlot { Stamp=frameEntityStamp, Index=frameEntityCount++ };
            frameEntityChanges[mark.Index] = new FrameEntityChange { Entity=entity, Measured=measured,
                Position=prior.Position, Rotation=prior.Orientation, Shape=prior.Shape,
                OldPosition=prior.Position, OldRotation=prior.Orientation, OldShape=prior.Shape,
                HasOld=kind != PublicBatchKind.Create && kind != PublicBatchKind.Remove,
                HasPlan=prior.MotionRevision.HasValue };
        }
        ref FrameEntityChange row = ref frameEntityChanges[mark.Index];
        switch (kind)
        {
            case PublicBatchKind.Create: row.Created = true; row.Position=position; row.Rotation=Rotation.Identity; row.Shape=shape; frameDirectLifecycle=true; break;
            case PublicBatchKind.Remove: row.Removed = true; frameDirectLifecycle=true; break;
            case PublicBatchKind.SetPosition: row.Position=position; break;
            case PublicBatchKind.SetOrientation: row.Rotation=rotation; break;
            case PublicBatchKind.SetShape: row.Shape=shape; break;
        }
        row.Accepted=checked(row.Accepted+1); return true;
    }

    private bool IsFrameMeasured(EntityHandle entity)
    {
#if AOI_INTEREST_R2
        return IsPositionStream(entity);
#else
        return false;
#endif
    }

    private void MarkMeasuredFinal(EntityHandle entity)
    {
        if ((uint)entity.Slot < (uint)frameEntitySlots.Length)
        {
            FrameEntitySlot m=frameEntitySlots[entity.Slot];
            if(m.Stamp==frameEntityStamp && frameEntityChanges[m.Index].Entity==entity) frameEntityChanges[m.Index].Measured=true;
        }
    }

#if AOI_INTEREST_R2
    // Only an actual legacy/other command requests materialization of the already accepted fixed-point
    // prefix. Normal position-only frames have no position list/timeline duplication.
    private void MaterializeDirectPoints()
    {
        if (directPointAccepted==0) return;
        for(int i=0;i<frameEntityCount;i++)
        {
            ref FrameEntityChange row=ref frameEntityChanges[i];
            int index=positionOperations.Count;
            positionOperations.Add(new PublicPositionWrite(row.Entity,row.Position,row.Accepted));
            pending.Add(new PublicBatchSlot(index));
            ref ValidationSlot slot=ref GetValidationSlot(row.Entity.Slot);
            slot.Index=index; slot.Batch=validationBatch;
            validationCount++; mergedPositionWriteCount+=row.Accepted-1;
        }
        directPointAccepted=0;
    }

    private bool TryDirectMeasured(EntityHandle h, Position position, out WriteStatus status)
    {
        status=WriteStatus.Conflict;
        if (pending.Count!=0 || !host.PointFirst || authority!=null || frameDirectInvalid || host.PendingColdCount!=0
            || !MeasuredGrid.Supports(position) || !host.TryReadMeasuredSeed(h,out Position old,out ShapeConfig shape)) return false;
        if (!host.PublicIsWritableEntity(h)) { status=WriteStatus.InvalidHandle; return true; }
        if(directPointAccepted==int.MaxValue) throw new OverflowException("Pending write count cannot represent another accepted operation.");
        PendingTransform seed=new PendingTransform { Position=old, Orientation=Rotation.Identity, Shape=shape };
        if(!RecordFinal(h,PublicBatchKind.SetPosition,in seed,position,measured:true)) return false;
        directPointAccepted++; status=WriteStatus.Queued; return true;
    }
#endif
}
