using System;
using System.Collections.Generic;
using WorldSpatial.V1.Contracts;
using WorldSpatial.V1.Integration.Deadline;

namespace WorldSpatial.V1.Integration.PublicFacade;

// The ordinary business-state lane contains no derived AOI commands. The old timeline is an ordering
// adapter for legacy mixed batches, cold anchors and reserved rows; it does not own an additional state copy.
internal enum FrameInputLane : byte { Entity, LegacyDerived, Independent }

internal sealed class FrameInputBatch
{
#if AOI_INTEREST_R2
    internal (int X, int Z)? PlayerCell;
    internal int PlayerWrites;
#endif
    internal readonly List<PublicBatchSlot> Timeline = new();
    internal readonly List<PublicPositionWrite> Positions = new();
    internal readonly List<PublicBatchOperation> EntityOperations = new();
    internal readonly List<PublicMotionWrite> CompatibilityMotions = new(AoiRuntimeDefaults.MotionCommandInitialCapacity);
    internal readonly List<PublicBatchOperation> CompatibilityDerivations = new();
    internal readonly List<PublicBatchOperation> IndependentOperations = new();

    internal void AppendEntity(PublicBatchOperation operation)
    {
        if (operation.Kind is not (PublicBatchKind.Create or PublicBatchKind.Remove or PublicBatchKind.SetOrientation or PublicBatchKind.SetShape))
            throw new InvalidOperationException("Not an entity state operation.");
        Add(EntityOperations, FrameInputLane.Entity, operation);
    }

    internal void AppendIndependent(PublicBatchOperation operation)
    {
        if (operation.Kind is not (PublicBatchKind.RegisterObserver or PublicBatchKind.UpdateObserver or PublicBatchKind.RemoveObserver
            or PublicBatchKind.ImportStatic or PublicBatchKind.UnloadStatic))
            throw new InvalidOperationException("Not an independent operation.");
        Add(IndependentOperations, FrameInputLane.Independent, operation);
    }

    // Frozen compatibility only: trusted source motion, explicit invalidation and legacy coverage remain
    // ordered. They are not part of the new narrow entity-state surface.
    internal void AppendCompatibilityDerivation(PublicBatchOperation operation)
    {
        if (operation.Kind is not (PublicBatchKind.InvalidateMotion or PublicBatchKind.LayerCoverage or PublicBatchKind.FinalSnapshot))
            throw new InvalidOperationException("Not an ordered compatibility operation.");
        Add(CompatibilityDerivations, FrameInputLane.LegacyDerived, operation);
    }

    private void Add(List<PublicBatchOperation> lane, FrameInputLane kind, PublicBatchOperation operation)
    {
        int index = lane.Count;
        lane.Add(operation);
        try { Timeline.Add(PublicBatchSlot.ForObject(this, kind, index, operation.Kind)); }
        catch { lane.RemoveAt(lane.Count - 1); throw; }
    }

    internal PublicBatchOperation GetObject(FrameInputLane lane, int index) => lane switch
    {
        FrameInputLane.Entity => EntityOperations[index],
        FrameInputLane.LegacyDerived => CompatibilityDerivations[index],
        FrameInputLane.Independent => IndependentOperations[index],
        _ => throw new InvalidOperationException("Invalid frame input lane.")
    };

    internal void AppendCompatibilityMotion(EntityHandle entity, MotionPlan plan)
    {
        int index = CompatibilityMotions.Count;
        CompatibilityMotions.Add(new PublicMotionWrite(entity, plan));
        try { Timeline.Add(PublicBatchSlot.ForMotion(index)); }
        catch { CompatibilityMotions.RemoveAt(index); throw; }
    }

    internal void TrimObjectLanes()
    {
        EntityOperations.TrimExcess();
        CompatibilityDerivations.TrimExcess();
        IndependentOperations.TrimExcess();
    }

    internal void ClearObjectLanes()
    {
#if AOI_INTEREST_R2
        PlayerCell = null;
        PlayerWrites = 0;
#endif
        EntityOperations.Clear();
        CompatibilityDerivations.Clear();
        IndependentOperations.Clear();
    }
}
