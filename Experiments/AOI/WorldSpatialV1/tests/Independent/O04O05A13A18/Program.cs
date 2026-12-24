using System;
using System.Collections.Generic;
using WorldSpatial.V1.Contracts;
using WorldSpatial.V1.Ports;
using WorldSpatial.V1.ObserverSubscriptions;
using WorldSpatial.V1.Publication;

/// <summary>真实观察者关注格成员读取源，允许在实际后续局部读取触发故障。</summary>
internal sealed class MemberSource : ICellMemberSource
{
    internal readonly Dictionary<CellKey, EntityHandle[]> Members = new();
    internal CellKey? FaultCell;

    public void ReadCell(CellKey cell, List<EntityHandle> destination)
    {
        if (FaultCell == cell)
        {
            throw new FormatException("真实后续订阅格读取失败");
        }
        if (Members.TryGetValue(cell, out EntityHandle[]? entities))
        {
            destination.AddRange(entities);
        }
    }
}

/// <summary>O04/O05同一观察者职责模块编译/基本输入输出冒烟，非最终验收。</summary>
internal static class Program
{
    private static int checks;
    private static int failures;

    private static int Main()
    {
        Subscriptions();
        Publication();
        Console.WriteLine($"checks={checks}, failures={failures}");
        return failures == 0 ? 0 : 1;
    }

    private static void Subscriptions()
    {
        WorldSession owner = new(100, 1);
        EntityHandle entity = new(owner, 0, 1);
        EntityHandle neighbor = new(owner, 1, 1);
        CellKey oldCell = new(IndexLayer.Coarse, 0, 0);
        CellKey nextCell = new(IndexLayer.Coarse, 1, 0);
        CellKey faultCell = new(IndexLayer.Coarse, 2, 0);
        var source = new MemberSource();
        source.Members.Add(oldCell, new[] { entity, neighbor });
        source.Members.Add(nextCell, new[] { entity });
        var registry = new ObserverSubscriptionRegistry(owner, 8, source, handle => true);
        ObserverHandle one = registry.RegisterObserver(new[] { oldCell }, Array.Empty<CellKey>());
        ObserverHandle two = registry.RegisterObserver(new[] { oldCell }, Array.Empty<CellKey>());
        long oldVersion = registry.Version;
        long oldReads = registry.CellMemberReads;
        int notices = 0;
        registry.BatchCommitted += (observer, version, changes) => notices++;
        Check("O04.seed", one != default && two != default && registry.ObserverCount == 2);
        registry.BeginCommitScope();
        Check("O05.first-view-delta", registry.UpdateObserver(one, new[] { nextCell }, new[] { oldCell }).Status == WriteStatus.Queued
            && registry.GetState(one, entity) == Zone.Visible && registry.GetState(one, neighbor) == Zone.Preload);
        Check("O05.shared-member", registry.ApplyMemberChanges(new[] { new CellMembershipChange(oldCell, neighbor, false) }) == WriteStatus.Queued
            && registry.GetState(one, neighbor) == Zone.Hidden && registry.GetState(two, neighbor) == Zone.Hidden);
        Check("O04.removal-install", registry.RemoveObserver(one) == WriteStatus.Queued && registry.GetState(one, entity) == Zone.NotFound);
        ObserverHandle provisional = registry.ReserveObserverHandle();
        Check("O04.same-slot-new-generation", provisional.Slot == one.Slot && provisional.Generation > one.Generation);
        SubscriptionCellSet empty = SubscriptionCellResolver.ResolveKnownSets(Array.Empty<CellKey>(), Array.Empty<CellKey>());
        Check("O04.new-empty-reservation", registry.CommitReservedObserver(provisional, empty) == WriteStatus.Queued
            && registry.TryGetSubscription(provisional, out SubscriptionSnapshot? provisionalSnapshot)
            && provisionalSnapshot.Cells.VisibleCount == 0 && provisionalSnapshot.Cells.PreloadOnlyCount == 0);
        source.FaultCell = faultCell;
        bool failed = false;
        try
        {
            registry.UpdateObserver(two, new[] { faultCell }, Array.Empty<CellKey>());
        }
        catch (FormatException)
        {
            failed = true;
        }
        Check("O05.actual-late-failure-no-notice", failed && notices == 0);
        registry.RollbackCommitScope();
        Check("O04.rollback-old-identities", registry.TryGetSubscription(one, out SubscriptionSnapshot? snapshot)
            && snapshot.Cells.ContainsVisible(oldCell) && !registry.TryGetSubscription(provisional, out _) && registry.ObserverCount == 2);
        Check("O05.rollback-shared-counts", registry.GetState(one, entity) == Zone.Visible && registry.GetState(one, neighbor) == Zone.Visible
            && registry.GetState(two, neighbor) == Zone.Visible && registry.Version == oldVersion && registry.CellMemberReads == oldReads && notices == 0);
        Check("O04.remove-old", registry.RemoveObserver(one) == WriteStatus.Queued);
        ObserverHandle retry = registry.ReserveObserverHandle();
        Check("O04.burn-generation", retry.Slot == one.Slot && retry.Generation > provisional.Generation);
        registry.ReleaseReservedObserver(retry);
        registry.ReleaseReservedObserver(retry);
        Check("O04.released-no-revive", registry.CommitReservedObserver(retry, empty) == WriteStatus.InvalidHandle);
        ObserverHandle third = registry.ReserveObserverHandle();
        ObserverHandle fourth = registry.ReserveObserverHandle();
        Check("O04.no-duplicate-free", third.Slot != fourth.Slot && third.Generation > retry.Generation);
        registry.ReleaseReservedObserver(third);
        registry.ReleaseReservedObserver(fourth);
        Check("O04.removed-not-reservation", registry.CommitReservedObserver(one, empty) == WriteStatus.InvalidHandle);
        registry.BeginCommitScope();
        Check("O05.valid-update-silent", registry.UpdateObserver(two, new[] { nextCell }, new[] { oldCell }).Status == WriteStatus.Queued && notices == 0);
        registry.CompleteCommitScope();
        Check("O05.success-notice", notices == 1 && registry.GetState(two, neighbor) == Zone.Preload);
    }

    private static void Publication()
    {
        WorldSession owner = new(101, 1);
        EntityHandle entity = new(owner, 0, 1);
        CellKey cell = new(IndexLayer.Fine, 0, 0);
        ObserverHandle oldObserver = new(owner, 0, 1);
        ObserverHandle nextObserver = new(owner, 0, 2);
        var publication = SpatialPublication.Create(owner, 2);
        Check("O04.pub-register", publication.RegisterObserver(oldObserver) == WriteStatus.Queued);
        Check("O04.pub-seed", publication.Stage(new CellDelta(entity, cell, true)) == WriteStatus.Queued && publication.Commit() == PublishStatus.Published);
        publication.BeginCommitScope();
        CellDelta[] buffer = new CellDelta[1];
        Check("O04.pub-cursor", publication.ConsumeObserver(oldObserver, buffer).CursorAfter == 1);
        Check("O04.pub-lifecycle-silent", publication.UnregisterObserver(oldObserver) == WriteStatus.Queued && publication.RegisterObserver(nextObserver) == WriteStatus.Queued);
        Check("O04.pub-new-version", publication.CommitEmptyVersion() == PublishStatus.Published && publication.PublishedVersion == 2);
        publication.RollbackCommitScope();
        ObserverConsumeResult old = publication.ConsumeObserver(oldObserver, buffer);
        Check("O04.pub-rollback", publication.PublishedVersion == 1 && old.Status == ObserverConsumeStatus.Delivered && old.CursorBefore == 0 && old.CursorAfter == 1
            && publication.ConsumeObserver(nextObserver, buffer).Status == ObserverConsumeStatus.InvalidObserver && publication.Contains(cell, entity));
    }

    private static void Check(string label, bool result)
    {
        checks++;
        if (!result)
        {
            failures++;
        }
        Console.WriteLine($"{(result ? "PASS" : "FAIL")} {label}");
    }
}
