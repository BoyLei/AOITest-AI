using System;
using System.Collections.Generic;
using WorldSpatial.V1.Contracts;
using WorldSpatial.V1.Ports;
using WorldSpatial.V1.Publication;

/// <summary>真实成员桶修饰器：在实际写前后观测，允许在实际写后抛出或精准拒绝该写。</summary>
internal sealed class ObservedBucket : ICellMembershipStore
{
    internal MembershipBuckets Actual { get; } = new();
    internal Action? Before { get; set; }
    internal Action? After { get; set; }
    internal bool DropNext { get; set; }
    internal int Mutations { get; set; }

    public void Add(CellKey cell, EntityHandle entity)
    {
        Before?.Invoke();
        if (DropNext)
        {
            DropNext = false;
            return;
        }
        Actual.Add(cell, entity);
        Mutations++;
        After?.Invoke();
    }

    public void Remove(CellKey cell, EntityHandle entity)
    {
        Before?.Invoke();
        if (DropNext)
        {
            DropNext = false;
            return;
        }
        Actual.Remove(cell, entity);
        Mutations++;
        After?.Invoke();
    }

    public bool Contains(CellKey cell, EntityHandle entity) => Actual.Contains(cell, entity);
    public int Count(CellKey cell) => Actual.Count(cell);
    public int CopyMembers(CellKey cell, Span<EntityHandle> destination) => Actual.CopyMembers(cell, destination);
}

/// <summary>真实A18双桶、同步旧视图、故障后重试与零净变化。</summary>
internal static class O01Cases
{
    private static readonly WorldSession owner = new(801, 41);
    private static readonly EntityHandle mover = new(owner, 0, 1);
    private static readonly EntityHandle neighbor = new(owner, 1, 1);
    private static readonly EntityHandle unrelated = new(owner, 2, 1);
    private static readonly CellKey oldShared = new(IndexLayer.Fine, 1, 0);
    private static readonly CellKey oldSolo = new(IndexLayer.Fine, 2, 0);
    private static readonly CellKey newShared = new(IndexLayer.Coarse, 3, 0);
    private static readonly CellKey newSolo = new(IndexLayer.Large, 4, 0);
    private static readonly CellKey far = new(IndexLayer.Fine, 90, 90);

    internal static void Run(Action<string,bool> check)
    {
        VerifyFault(check, true, "after-write");
        VerifyFault(check, false, "silent-rejection");
        VerifySuccessfulOldReads(check);
        VerifyUnrecoverableStore(check);
    }

    private static void VerifyFault(Action<string,bool> check, bool throwAfterActualWrite, string label)
    {
        ObservedBucket a = new();
        ObservedBucket b = new();
        SpatialPublication publication = Seed(a, b, check, label);
        CellDelta[] oldLast = publication.LastPublishedChanges;
        ObserverHandle observer = new(owner, 0, 1);
        int notices = 0;
        check("O01." + label + ".register", publication.RegisterObserver(observer, (who, version) => notices++) == WriteStatus.Queued);
        int oldReads = 0;
        int incorrectReads = 0;
        void Inspect()
        {
            oldReads++;
            if (!PublicOld(publication))
            {
                incorrectReads++;
            }
        }
        a.Before = Inspect;
        b.Before = Inspect;
        a.After = Inspect;
        int secondActual = 0;
        bool injected = false;
        if (throwAfterActualWrite)
        {
            b.After = () =>
            {
                Inspect();
                secondActual++;
                if (!injected && secondActual == 2)
                {
                    injected = true;
                    throw new FormatException("real second bucket write completed");
                }
            };
        }
        else
        {
            b.Before = () =>
            {
                Inspect();
                if (!injected && b.Mutations == 1)
                {
                    injected = true;
                    b.DropNext = true;
                }
            };
            b.After = Inspect;
        }
        QueueMove(publication, check, label);
        Exception? failure = null;
        try
        {
            publication.Commit();
        }
        catch (Exception error)
        {
            failure = error;
        }
        check("O01." + label + ".fault-reached", injected && a.Mutations >= 4 && b.Mutations >= 1);
        check("O01." + label + ".failure-propagates", throwAfterActualWrite
            ? failure is FormatException && failure.Message == "real second bucket write completed"
            : failure is InvalidOperationException && failure.Message.Contains("拒绝实际变更", StringComparison.Ordinal));
        check("O01." + label + ".both-old", StoreOld(a.Actual) && StoreOld(b.Actual));
        check("O01." + label + ".version-last-pending", publication.PublishedVersion == 1 && ReferenceEquals(oldLast, publication.LastPublishedChanges) && !publication.HasPending && notices == 0);
        check("O01." + label + ".old-public-during-prepare-rollback", oldReads >= 8 && incorrectReads == 0 && PublicOld(publication));
        check("O01." + label + ".old-cursor", publication.ConsumeObserver(observer, new CellDelta[8]).Status == ObserverConsumeStatus.UpToDate);
        a.Before = a.After = b.Before = b.After = null;
        a.Mutations = b.Mutations = 0;
        QueueMove(publication, check, label + ".retry");
        check("O01." + label + ".real-retry", publication.Commit() == PublishStatus.Published && publication.PublishedVersion == 2 && notices == 1 && !publication.HasPending);
        check("O01." + label + ".retry-buckets", StoreNew(a.Actual) && StoreNew(b.Actual) && a.Mutations == 4 && b.Mutations == 4);
        CellDelta[] deltas = new CellDelta[4];
        ObserverConsumeResult delivered = publication.ConsumeObserver(observer, deltas);
        check("O01." + label + ".retry-deltas", delivered.Status == ObserverConsumeStatus.Delivered && delivered.Written == 4 && new HashSet<CellDelta>(deltas).SetEquals(MoveDeltas()));
    }

    private static void VerifySuccessfulOldReads(Action<string,bool> check)
    {
        ObservedBucket a = new();
        ObservedBucket b = new();
        const string Label = "both-success";
        SpatialPublication publication = Seed(a, b, check, Label);
        int reads = 0;
        int errors = 0;
        void Inspect()
        {
            reads++;
            if (!PublicOld(publication))
            {
                errors++;
            }
        }
        a.Before = a.After = b.Before = b.After = Inspect;
        QueueMove(publication, check, Label);
        check("O01." + Label + ".publish", publication.Commit() == PublishStatus.Published && publication.PublishedVersion == 2);
        check("O01." + Label + ".16-before-after-views", reads == 16 && errors == 0);
        check("O01." + Label + ".both-new", StoreNew(a.Actual) && StoreNew(b.Actual));
        check("O01." + Label + ".four-real-writes-each", a.Mutations == 4 && b.Mutations == 4);
        a.Before = a.After = b.Before = b.After = null;
        a.Mutations = b.Mutations = 0;
        check("O01." + Label + ".net-zero-queued", publication.Stage(new CellDelta(mover, newSolo, false)) == WriteStatus.Queued
            && publication.Stage(new CellDelta(mover, newSolo, true)) == WriteStatus.Queued);
        check("O01." + Label + ".net-zero-no-write", publication.Commit() == PublishStatus.Unchanged &&
            publication.PublishedVersion == 2 && a.Mutations == 0 && b.Mutations == 0 && StoreNew(a.Actual) && StoreNew(b.Actual));
    }

    private static void VerifyUnrecoverableStore(Action<string,bool> check)
    {
        ObservedBucket a = new();
        ObservedBucket b = new();
        const string Label = "restore-failure";
        SpatialPublication publication = Seed(a, b, check, Label);
        int notices = 0;
        check("O01." + Label + ".register", publication.RegisterObserver(new ObserverHandle(owner, 0, 1), (who, version) => notices++) == WriteStatus.Queued);
        bool applied = false;
        b.After = () =>
        {
            if (!applied)
            {
                applied = true;
                b.Before = () => throw new FormatException("actual cleanup unavailable");
                throw new InvalidOperationException("actual second store write completed");
            }
        };
        QueueMove(publication, check, Label);
        AggregateException? failure = null;
        try
        {
            publication.Commit();
        }
        catch (AggregateException error)
        {
            failure = error;
        }
        check("O01." + Label + ".both-errors-preserved", applied && failure?.InnerExceptions.Count == 2
            && failure.InnerExceptions[0].Message == "actual second store write completed"
            && failure.InnerExceptions[1].Message == "actual cleanup unavailable");
        check("O01." + Label + ".no-notice-reject-future-writes", notices == 0 && publication.PublishedVersion == 1
            && publication.Commit() == PublishStatus.Conflict && publication.Stage(new CellDelta(mover, newSolo, true)) == WriteStatus.Conflict);
        bool cellReadRejected = false;
        bool memberReadRejected = false;
        try
        {
            publication.ReadCell(oldShared, new EntityHandle[2]);
        }
        catch (InvalidOperationException)
        {
            cellReadRejected = true;
        }
        try
        {
            publication.Contains(oldShared, mover);
        }
        catch (InvalidOperationException)
        {
            memberReadRejected = true;
        }
        check("O01." + Label + ".cannot-read-uncertain-bucket", cellReadRejected && memberReadRejected);
    }

    private static SpatialPublication Seed(ObservedBucket a, ObservedBucket b, Action<string,bool> check, string label)
    {
        SpatialPublication publication = new(owner, a, b, 2);
        check("O01." + label + ".seed-queue", publication.Stage(new CellDelta(mover, oldShared, true)) == WriteStatus.Queued
            && publication.Stage(new CellDelta(neighbor, oldShared, true)) == WriteStatus.Queued
            && publication.Stage(new CellDelta(mover, oldSolo, true)) == WriteStatus.Queued
            && publication.Stage(new CellDelta(neighbor, newShared, true)) == WriteStatus.Queued
            && publication.Stage(new CellDelta(unrelated, far, true)) == WriteStatus.Queued);
        check("O01." + label + ".seed", publication.Commit() == PublishStatus.Published && StoreOld(a.Actual) && StoreOld(b.Actual));
        a.Mutations = b.Mutations = 0;
        return publication;
    }

    private static CellDelta[] MoveDeltas()
    {
        return new[]
        {
            new CellDelta(mover, oldShared, false), new CellDelta(mover, oldSolo, false),
            new CellDelta(mover, newShared, true), new CellDelta(mover, newSolo, true)
        };
    }

    private static void QueueMove(SpatialPublication publication, Action<string,bool> check, string label)
    {
        bool queued = true;
        foreach (CellDelta delta in MoveDeltas())
        {
            queued &= publication.Stage(delta) == WriteStatus.Queued;
        }
        check("O01." + label + ".queued", queued);
    }

    private static bool StoreOld(MembershipBuckets store)
    {
        return Members(store, oldShared, mover, neighbor) && Members(store, oldSolo, mover)
            && Members(store, newShared, neighbor) && Members(store, newSolo) && Members(store, far, unrelated);
    }

    private static bool StoreNew(MembershipBuckets store)
    {
        return Members(store, oldShared, neighbor) && Members(store, oldSolo)
            && Members(store, newShared, neighbor, mover) && Members(store, newSolo, mover) && Members(store, far, unrelated);
    }

    private static bool Members(MembershipBuckets store, CellKey cell, params EntityHandle[] expected)
    {
        EntityHandle[] destination = new EntityHandle[4];
        int count = store.CopyMembers(cell, destination);
        return store.Count(cell) == expected.Length && count == expected.Length &&
            new HashSet<EntityHandle>(destination.AsSpan(0, count).ToArray()).SetEquals(expected);
    }

    private static bool PublicOld(SpatialPublication publication)
    {
        EntityHandle[] small = { unrelated };
        ReadCount shortRead = publication.ReadCell(oldShared, small);
        return publication.PublishedVersion == 1 && publication.Contains(oldShared, mover) &&
            publication.Contains(oldSolo, mover) && !publication.Contains(newShared, mover) &&
            !publication.Contains(newSolo, mover) && shortRead.Status == ReadStatus.InsufficientCapacity &&
            shortRead.Required == 2 && shortRead.Written == 0 && small[0] == unrelated &&
            PublicMembers(publication, oldShared, mover, neighbor) && PublicMembers(publication, oldSolo, mover) &&
            PublicMembers(publication, newShared, neighbor) && PublicMembers(publication, newSolo) &&
            PublicMembers(publication, far, unrelated);
    }

    private static bool PublicMembers(SpatialPublication publication, CellKey cell, params EntityHandle[] expected)
    {
        EntityHandle[] destination = new EntityHandle[expected.Length];
        ReadCount read = publication.ReadCell(cell, destination);
        return read.Status == ReadStatus.Complete && read.Version == 1 && read.Required == expected.Length
            && read.Written == expected.Length && new HashSet<EntityHandle>(destination).SetEquals(expected);
    }
}
