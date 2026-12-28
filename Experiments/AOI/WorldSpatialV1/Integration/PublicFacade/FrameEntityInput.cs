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
    internal bool Created, Removed, Measured;
    internal int Accepted;
}

public sealed partial class PublicAoiWorld
{
    private struct FrameEntitySlot { internal int Stamp, Index; }
    private FrameEntitySlot[] frameEntitySlots = Array.Empty<FrameEntitySlot>();
    private FrameEntityChange[] frameEntityChanges = Array.Empty<FrameEntityChange>();
    private int frameEntityStamp, frameEntityCount;
    private int[] framePositionMarks = Array.Empty<int>();
    private bool frameHasEntityWrites;

    // Seal only the admitted ordinary input lane. Compatibility events remain in the original ordered lane.
    // The original operation slots remain intact for identity reservations and the legacy transaction path.
    private bool TrySealEntityChanges(out bool lifecycle, out bool observerOperations)
    {
        lifecycle = observerOperations = false;
        frameEntityCount = 0;
        if (!frameHasEntityWrites || pending.Count == 0 || motionOperations.Count != 0 || frameInput.CompatibilityDerivations.Count != 0) return false;
#if AOI_INTEREST_R2
        if (authority != null) return false;
        // A mixed ordinary state frame may also contain compact measured points. Their original anchors
        // can be restored with the existing lossless expansion before final rows are sealed.
        if (host.PendingColdCount != 0) RestoreColdBatch();
#endif
        if (frameEntityStamp == int.MaxValue) { Array.Clear(frameEntitySlots, 0, frameEntitySlots.Length); Array.Clear(framePositionMarks, 0, framePositionMarks.Length); frameEntityStamp = 0; }
        frameEntityStamp++;
        int seenPositions = 0;
        if (framePositionMarks.Length < positionOperations.Count) Array.Resize(ref framePositionMarks, Math.Max(positionOperations.Count, framePositionMarks.Length * 2));
        for (int i = 0; i < pending.Count; i++)
        {
            PublicBatchSlot slot = pending[i];
            PublicBatchOperation op = slot.Command;
            PublicBatchKind kind = slot.Kind;
            EntityHandle entity;
            if (kind == PublicBatchKind.SetPosition)
            {
                if ((uint)slot.PositionIndex >= (uint)positionOperations.Count
                    || framePositionMarks[slot.PositionIndex] == frameEntityStamp) return false;
                framePositionMarks[slot.PositionIndex] = frameEntityStamp; seenPositions++;
                entity = positionOperations[slot.PositionIndex].Entity;
            }
            else
            {
                switch (kind)
                {
                    case PublicBatchKind.Create:
                    case PublicBatchKind.Remove:
                    case PublicBatchKind.SetOrientation:
                    case PublicBatchKind.SetShape: entity = op.Entity; break;
                    case PublicBatchKind.RegisterObserver:
                    case PublicBatchKind.UpdateObserver:
                    case PublicBatchKind.RemoveObserver: observerOperations = true; continue;
                    case PublicBatchKind.ImportStatic:
                    case PublicBatchKind.UnloadStatic: continue;
                    default: return false; // ordered legacy plan, invalidation or coverage
                }
            }
            if (entity.Owner != Owner || entity.Generation <= 0 || entity.Slot < 0) return false;
            bool measured = false;
#if AOI_INTEREST_R2
            measured = IsPositionStream(entity) || (kind == PublicBatchKind.Create && op.Measured);
            if (measured && (!host.PointFirst || kind == PublicBatchKind.SetOrientation || kind == PublicBatchKind.SetShape)) return false;
#endif
            if (host.PublicHasExplicitCoverage(entity)) return false;
            int slotIndex = entity.Slot;
            if (slotIndex >= frameEntitySlots.Length) Array.Resize(ref frameEntitySlots, Math.Max(slotIndex + 1, frameEntitySlots.Length * 2));
            ref FrameEntitySlot marker = ref frameEntitySlots[slotIndex];
            bool seen = marker.Stamp == frameEntityStamp;
            if (seen && frameEntityChanges[marker.Index].Entity != entity)
            {
                if (!frameEntityChanges[marker.Index].Removed || kind != PublicBatchKind.Create) return false;
                seen = false; // same physical slot, different generation: append a new stable record, keep old row
            }
            if (!seen)
            {
                if (frameEntityCount == frameEntityChanges.Length)
                    Array.Resize(ref frameEntityChanges, Math.Max(16, frameEntityChanges.Length * 2));
                marker = new FrameEntitySlot { Stamp = frameEntityStamp, Index = frameEntityCount++ };
                FrameEntityChange prepared = new FrameEntityChange { Entity = entity, Measured = measured };
                if (kind == PublicBatchKind.Create)
                {
                    prepared.Created = true;
                    prepared.Position = op.Position; prepared.Rotation = Rotation.Identity; prepared.Shape = op.Shape;
                }
                else
                {
                    if (!host.PublicTryGetPublishedTransform(entity, out prepared.Position, out prepared.Shape, out prepared.Rotation, out _))
                        return false;
#if AOI_INTEREST_R2
                    if (measured && !host.ReadAuthority(entity, out prepared.Position, out _, out _, out _)) return false;
#endif
                }
                frameEntityChanges[marker.Index] = prepared;
            }
            else if (kind == PublicBatchKind.Create || frameEntityChanges[marker.Index].Removed) return false;

            ref FrameEntityChange row = ref frameEntityChanges[marker.Index];
            switch (kind)
            {
                case PublicBatchKind.Create: lifecycle = true; row.Accepted++; break;
                case PublicBatchKind.Remove: lifecycle = true; row.Removed = true; row.Accepted++; break;
                case PublicBatchKind.SetPosition:
                    PublicPositionWrite sample = positionOperations[slot.PositionIndex];
                    row.Position = sample.Position; row.Accepted = checked(row.Accepted + sample.PositionWriteCount); break;
                case PublicBatchKind.SetOrientation: row.Rotation = op.Orientation; row.Accepted++; break;
                case PublicBatchKind.SetShape: row.Shape = op.Shape; row.Accepted++; break;
            }
        }
        if (seenPositions != positionOperations.Count || frameEntityCount == 0) return false;
        for (int i = 0; i < frameEntityCount; i++)
        {
            ref FrameEntityChange row = ref frameEntityChanges[i];
            if (!IsFinite(row.Position) || !IsValidRotation(row.Rotation) || !IsValidShape(row.Shape)
                || !host.PublicCanPlace(row.Position, row.Shape, row.Rotation)) return false;
        }
        return true;
    }
}
