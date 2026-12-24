using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using WorldSpatial.V1.Contracts;
using WorldSpatial.V1.Ports;
using WorldSpatial.V1.Publication;

/// <summary>真实双MembershipBuckets与真实SpatialPublication的journal逐出回滚、显式发布事务通知及净零验证。</summary>
internal static class JournalNoticeCases
{
    internal static void Run(Action<string,bool> check)
    {
        VerifyJournalRollback(check);
        VerifyEmptyVersion(check);
        VerifyScopeNotice(check);
        VerifyNoticeFailure(check);
        VerifyNetZero(check);
    }

    private static void VerifyJournalRollback(Action<string,bool> check)
    {
        WorldSession owner = new(902, 51);
        EntityHandle firstEntity = new(owner, 0, 1);
        EntityHandle secondEntity = new(owner, 1, 1);
        EntityHandle thirdEntity = new(owner, 2, 1);
        CellKey firstCell = new(IndexLayer.Fine, 1, 0);
        CellKey secondCell = new(IndexLayer.Fine, 2, 0);
        CellKey thirdCell = new(IndexLayer.Coarse, 3, 0);
        CellDelta firstDelta = new(firstEntity, firstCell, true);
        CellDelta secondDelta = new(secondEntity, secondCell, true);
        CellDelta thirdDelta = new(thirdEntity, thirdCell, true);
        MembershipBuckets first = new();
        MembershipBuckets second = new();
        SpatialPublication publication = new(owner, first, second, 2);
        ObserverHandle slow = new(owner, 0, 1);
        ObserverHandle fast = new(owner, 1, 1);
        int slowNotices = 0;
        int fastNotices = 0;
        bool registered = publication.RegisterObserver(slow, (who, version) => slowNotices++) == WriteStatus.Queued
            && publication.RegisterObserver(fast, (who, version) => fastNotices++) == WriteStatus.Queued;
        check("O02.register", registered);
        check("O02.v1-published", publication.Stage(firstDelta) == WriteStatus.Queued
            && publication.Commit() == PublishStatus.Published && publication.PublishedVersion == 1);
        CellDelta[] buffer = new CellDelta[4];
        ObserverConsumeResult fastFirst = publication.ConsumeObserver(fast, buffer);
        check("O02.fast-v1", fastFirst.Status == ObserverConsumeStatus.Delivered
            && fastFirst.CursorBefore == 0 && fastFirst.CursorAfter == 1 && fastFirst.Version == 1
            && fastFirst.Required == 1 && fastFirst.Written == 1 && buffer[0] == firstDelta);
        check("O02.v2-published", publication.Stage(secondDelta) == WriteStatus.Queued
            && publication.Commit() == PublishStatus.Published && publication.PublishedVersion == 2);
        CellDelta[] versionTwoLast = publication.LastPublishedChanges;
        slowNotices = 0;
        fastNotices = 0;
        publication.BeginCommitScope();
        check("O02.scope-installed", publication.Stage(thirdDelta) == WriteStatus.Queued
            && publication.Commit() == PublishStatus.Published && publication.PublishedVersion == 3);
        check("O02.scope-journal-evicted", JournalKeys(publication).SequenceEqual(new long[] { 2, 3 })
            && !JournalHas(publication, 1)
            && SameChanges(JournalChanges(publication, 2), secondDelta)
            && SameChanges(JournalChanges(publication, 3), thirdDelta));
        check("O02.scope-order-tail", OrderValues(publication).SequenceEqual(new long[] { 1, 2 }));
        check("O02.scope-no-notice", slowNotices == 0 && fastNotices == 0);
        ObserverConsumeResult slowGap = publication.ConsumeObserver(slow, buffer);
        check("O02.slow-gap", slowGap.Status == ObserverConsumeStatus.Gap
            && slowGap.CursorBefore == 0 && slowGap.CursorAfter == 0 && slowGap.Version == 3
            && slowGap.Required == 0 && slowGap.Written == 0);
        ObserverConsumeResult fastDuringScope = publication.ConsumeObserver(fast, buffer);
        check("O02.fast-advances", fastDuringScope.Status == ObserverConsumeStatus.Delivered
            && fastDuringScope.CursorBefore == 1 && fastDuringScope.CursorAfter == 2 && fastDuringScope.Version == 3
            && fastDuringScope.Required == 1 && fastDuringScope.Written == 1 && buffer[0] == secondDelta);
        Exception? hostFailure = null;
        try
        {
            throw new FormatException("controlled host failure");
        }
        catch (FormatException error)
        {
            hostFailure = error;
            publication.RollbackCommitScope();
        }
        check("O02.host-fault", hostFailure is FormatException && hostFailure.Message == "controlled host failure");
        check("O02.rollback-version-last", publication.PublishedVersion == 2
            && ReferenceEquals(publication.LastPublishedChanges, versionTwoLast)
            && SameChanges(publication.LastPublishedChanges, secondDelta));
        check("O02.rollback-buckets", Only(first, firstCell, firstEntity)
            && Only(first, secondCell, secondEntity) && Absent(first, thirdCell, thirdEntity)
            && Only(second, firstCell, firstEntity)
            && Only(second, secondCell, secondEntity) && Absent(second, thirdCell, thirdEntity));
        check("O02.rollback-journal", JournalKeys(publication).SequenceEqual(new long[] { 1, 2 })
            && !JournalHas(publication, 3)
            && SameChanges(JournalChanges(publication, 1), firstDelta)
            && SameChanges(JournalChanges(publication, 2), secondDelta));
        check("O02.rollback-order", OrderValues(publication).SequenceEqual(new long[] { 1, 2 }));
        Span<CellDelta> emptyDestination = Span<CellDelta>.Empty;
        ObserverConsumeResult slowRestored = publication.ConsumeObserver(slow, emptyDestination);
        ObserverConsumeResult fastRestored = publication.ConsumeObserver(fast, emptyDestination);
        check("O02.rollback-cursors", slowRestored.Status == ObserverConsumeStatus.InsufficientCapacity
            && slowRestored.CursorBefore == 0 && slowRestored.CursorAfter == 0 && slowRestored.Version == 2
            && slowRestored.Required == 1 && slowRestored.Written == 0
            && fastRestored.Status == ObserverConsumeStatus.InsufficientCapacity
            && fastRestored.CursorBefore == 1 && fastRestored.CursorAfter == 1 && fastRestored.Version == 2
            && fastRestored.Required == 1 && fastRestored.Written == 0);
        check("O02.rollback-no-notice", slowNotices == 0 && fastNotices == 0);
        check("O02.retry-published", publication.Stage(thirdDelta) == WriteStatus.Queued
            && publication.Commit() == PublishStatus.Published && publication.PublishedVersion == 3
            && slowNotices == 1 && fastNotices == 1);
        check("O02.retry-journal", JournalKeys(publication).SequenceEqual(new long[] { 2, 3 })
            && !JournalHas(publication, 1)
            && SameChanges(JournalChanges(publication, 2), secondDelta)
            && SameChanges(JournalChanges(publication, 3), thirdDelta));
        check("O02.retry-order", OrderValues(publication).SequenceEqual(new long[] { 2, 3 }));
        ObserverConsumeResult retryVersionTwo = publication.ConsumeObserver(fast, buffer);
        check("O02.retry-fast-v2", retryVersionTwo.Status == ObserverConsumeStatus.Delivered
            && retryVersionTwo.CursorBefore == 1 && retryVersionTwo.CursorAfter == 2 && retryVersionTwo.Version == 3
            && retryVersionTwo.Required == 1 && retryVersionTwo.Written == 1 && buffer[0] == secondDelta);
        ObserverConsumeResult retryVersionThree = publication.ConsumeObserver(fast, buffer);
        check("O02.retry-fast-v3", retryVersionThree.Status == ObserverConsumeStatus.Delivered
            && retryVersionThree.CursorBefore == 2 && retryVersionThree.CursorAfter == 3 && retryVersionThree.Version == 3
            && retryVersionThree.Required == 1 && retryVersionThree.Written == 1 && buffer[0] == thirdDelta);
        ObserverConsumeResult retrySlowGap = publication.ConsumeObserver(slow, buffer);
        check("O02.retry-slow-gap", retrySlowGap.Status == ObserverConsumeStatus.Gap
            && retrySlowGap.CursorBefore == 0 && retrySlowGap.CursorAfter == 0 && retrySlowGap.Version == 3);
        check("O02.retry-buckets", Only(first, firstCell, firstEntity)
            && Only(first, secondCell, secondEntity) && Only(first, thirdCell, thirdEntity)
            && Only(second, firstCell, firstEntity)
            && Only(second, secondCell, secondEntity) && Only(second, thirdCell, thirdEntity));
    }

    private static void VerifyEmptyVersion(Action<string,bool> check)
    {
        WorldSession owner = new(903, 61);
        EntityHandle entity = new(owner, 0, 1);
        CellKey cell = new(IndexLayer.Fine, 1, 0);
        CellDelta delta = new(entity, cell, true);
        MembershipBuckets first = new();
        MembershipBuckets second = new();
        SpatialPublication publication = new(owner, first, second, 4);
        check("O03.empty-seed", publication.Stage(delta) == WriteStatus.Queued
            && publication.Commit() == PublishStatus.Published && publication.PublishedVersion == 1);
        ObserverHandle observer = new(owner, 0, 1);
        int notices = 0;
        bool registered = publication.RegisterObserver(observer, (who, version) => notices++) == WriteStatus.Queued;
        PublishStatus emptyStatus = publication.CommitEmptyVersion();
        check("O03.empty-published", registered && emptyStatus == PublishStatus.Published
            && publication.PublishedVersion == 2 && publication.LastPublishedChanges.Length == 0);
        check("O03.empty-no-notice", notices == 0);
        check("O03.empty-buckets", Only(first, cell, entity) && Only(second, cell, entity));
        CellDelta[] buffer = new CellDelta[1];
        ObserverConsumeResult consumed = publication.ConsumeObserver(observer, buffer);
        check("O03.empty-consume", consumed.Status == ObserverConsumeStatus.Delivered
            && consumed.CursorBefore == 1 && consumed.CursorAfter == 2 && consumed.Version == 2
            && consumed.Required == 0 && consumed.Written == 0);
        check("O03.empty-journal", JournalKeys(publication).SequenceEqual(new long[] { 1, 2 })
            && JournalChanges(publication, 2).Length == 0
            && OrderValues(publication).SequenceEqual(new long[] { 1, 2 }));
    }

    private static void VerifyScopeNotice(Action<string,bool> check)
    {
        WorldSession owner = new(904, 62);
        EntityHandle seedEntity = new(owner, 0, 1);
        EntityHandle scopedEntity = new(owner, 1, 1);
        EntityHandle nextEntity = new(owner, 2, 1);
        CellKey seedCell = new(IndexLayer.Fine, 1, 0);
        CellKey scopedCell = new(IndexLayer.Fine, 2, 0);
        CellKey nextCell = new(IndexLayer.Coarse, 3, 0);
        CellDelta seedDelta = new(seedEntity, seedCell, true);
        CellDelta scopedDelta = new(scopedEntity, scopedCell, true);
        CellDelta nextDelta = new(nextEntity, nextCell, true);
        MembershipBuckets first = new();
        MembershipBuckets second = new();
        SpatialPublication publication = new(owner, first, second, 4);
        check("O03.scope-seed", publication.Stage(seedDelta) == WriteStatus.Queued
            && publication.Commit() == PublishStatus.Published && publication.PublishedVersion == 1);
        ObserverHandle observer = new(owner, 0, 1);
        int notices = 0;
        bool callbackVersion = false;
        bool callbackBuckets = false;
        bool callbackConsume = false;
        bool callbackStaged = false;
        bool callbackReentrant = false;
        bool callbackGuard = false;
        PublicationNotice callback = (who, version) =>
        {
            notices++;
            if (version != 2)
            {
                return;
            }
            callbackVersion = who == observer && version == publication.PublishedVersion;
            callbackBuckets = publication.Contains(scopedCell, scopedEntity)
                && Only(first, seedCell, seedEntity) && Only(second, seedCell, seedEntity)
                && Only(first, scopedCell, scopedEntity) && Only(second, scopedCell, scopedEntity);
            CellDelta[] sink = new CellDelta[4];
            ObserverConsumeResult consume = publication.ConsumeObserver(observer, sink);
            callbackConsume = consume.Status == ObserverConsumeStatus.Delivered
                && consume.CursorBefore == 1 && consume.CursorAfter == 2 && consume.Version == 2
                && consume.Required == 1 && consume.Written == 1 && sink[0] == scopedDelta;
            WriteStatus staged = publication.Stage(nextDelta);
            PublishStatus reentrant = publication.Commit();
            callbackStaged = staged == WriteStatus.Queued;
            callbackReentrant = reentrant == PublishStatus.Reentrant && publication.PublishedVersion == 2;
            callbackGuard = true;
        };
        bool registered = publication.RegisterObserver(observer, callback) == WriteStatus.Queued;
        publication.BeginCommitScope();
        check("O03.scope-begin", registered && publication.Stage(scopedDelta) == WriteStatus.Queued);
        check("O03.scope-install-silent", publication.Commit() == PublishStatus.Published
            && publication.PublishedVersion == 2 && publication.Contains(scopedCell, scopedEntity)
            && Only(first, scopedCell, scopedEntity) && Only(second, scopedCell, scopedEntity)
            && notices == 0);
        publication.CompleteCommitScope();
        check("O03.scope-complete-once", notices == 1);
        check("O03.scope-callback-version", callbackVersion);
        check("O03.scope-callback-buckets", callbackBuckets);
        check("O03.scope-callback-consume", callbackConsume);
        check("O03.scope-callback-stage-reentrant", callbackGuard && callbackStaged && callbackReentrant
            && publication.PublishedVersion == 2 && publication.HasPending);
        check("O03.scope-next-commit", publication.Commit() == PublishStatus.Published
            && publication.PublishedVersion == 3 && notices == 2 && !publication.HasPending);
        check("O03.scope-next-buckets", Only(first, seedCell, seedEntity) && Only(second, seedCell, seedEntity)
            && Only(first, scopedCell, scopedEntity) && Only(second, scopedCell, scopedEntity)
            && Only(first, nextCell, nextEntity) && Only(second, nextCell, nextEntity));
        CellDelta[] buffer = new CellDelta[4];
        ObserverConsumeResult delivered = publication.ConsumeObserver(observer, buffer);
        check("O03.scope-next-consume", delivered.Status == ObserverConsumeStatus.Delivered
            && delivered.CursorBefore == 2 && delivered.CursorAfter == 3 && delivered.Version == 3
            && delivered.Written == 1 && buffer[0] == nextDelta);
    }

    private static void VerifyNoticeFailure(Action<string,bool> check)
    {
        WorldSession owner = new(905, 63);
        EntityHandle seedEntity = new(owner, 0, 1);
        EntityHandle secondEntity = new(owner, 1, 1);
        EntityHandle thirdEntity = new(owner, 2, 1);
        CellKey seedCell = new(IndexLayer.Fine, 1, 0);
        CellKey secondCell = new(IndexLayer.Fine, 2, 0);
        CellKey thirdCell = new(IndexLayer.Coarse, 3, 0);
        CellDelta seedDelta = new(seedEntity, seedCell, true);
        CellDelta secondDelta = new(secondEntity, secondCell, true);
        CellDelta thirdDelta = new(thirdEntity, thirdCell, true);
        MembershipBuckets first = new();
        MembershipBuckets second = new();
        SpatialPublication publication = new(owner, first, second, 4);
        bool seeded = publication.Stage(seedDelta) == WriteStatus.Queued
            && publication.Commit() == PublishStatus.Published && publication.PublishedVersion == 1;
        int throwerNotices = 0;
        int listenerNotices = 0;
        ObserverHandle thrower = new(owner, 0, 1);
        ObserverHandle listener = new(owner, 1, 1);
        bool registered = publication.RegisterObserver(thrower, (who, version) =>
        {
            throwerNotices++;
            if (version == 2)
            {
                throw new FormatException("notice failure at version 2");
            }
        }) == WriteStatus.Queued;
        registered &= publication.RegisterObserver(listener, (who, version) => listenerNotices++) == WriteStatus.Queued;
        check("O03.exc-register", seeded && registered && publication.Stage(secondDelta) == WriteStatus.Queued);
        Exception? failure = null;
        try
        {
            publication.Commit();
        }
        catch (FormatException error)
        {
            failure = error;
        }
        check("O03.exc-throws", failure is FormatException && failure.Message == "notice failure at version 2"
            && throwerNotices == 1 && listenerNotices == 1);
        check("O03.exc-published", publication.PublishedVersion == 2 && !publication.HasPending
            && SameChanges(publication.LastPublishedChanges, secondDelta)
            && Only(first, seedCell, seedEntity) && Only(second, seedCell, seedEntity)
            && Only(first, secondCell, secondEntity) && Only(second, secondCell, secondEntity));
        CellDelta[] buffer = new CellDelta[4];
        ObserverConsumeResult delivered = publication.ConsumeObserver(listener, buffer);
        check("O03.exc-consume", delivered.Status == ObserverConsumeStatus.Delivered
            && delivered.CursorBefore == 1 && delivered.CursorAfter == 2 && delivered.Version == 2
            && delivered.Required == 1 && delivered.Written == 1 && buffer[0] == secondDelta);
        check("O03.exc-later-commit", publication.Stage(thirdDelta) == WriteStatus.Queued
            && publication.Commit() == PublishStatus.Published && publication.PublishedVersion == 3
            && throwerNotices == 2 && listenerNotices == 2
            && Only(first, thirdCell, thirdEntity) && Only(second, thirdCell, thirdEntity));
    }

    private static void VerifyNetZero(Action<string,bool> check)
    {
        WorldSession owner = new(906, 64);
        EntityHandle entity = new(owner, 0, 1);
        CellKey cell = new(IndexLayer.Fine, 1, 0);
        CellDelta delta = new(entity, cell, true);
        MembershipBuckets first = new();
        MembershipBuckets second = new();
        SpatialPublication publication = new(owner, first, second, 4);
        bool seeded = publication.Stage(delta) == WriteStatus.Queued
            && publication.Commit() == PublishStatus.Published && publication.PublishedVersion == 1;
        ObserverHandle observer = new(owner, 0, 1);
        int notices = 0;
        bool registered = publication.RegisterObserver(observer, (who, version) => notices++) == WriteStatus.Queued;
        CellDelta duplicate = new(entity, cell, true);
        bool queued = publication.Stage(duplicate) == WriteStatus.Queued;
        PublishStatus status = publication.Commit();
        check("O03.zero-noop", seeded && registered && queued && status == PublishStatus.Unchanged
            && publication.PublishedVersion == 1 && notices == 0 && !publication.HasPending);
        CellDelta[] buffer = new CellDelta[1];
        ObserverConsumeResult consume = publication.ConsumeObserver(observer, buffer);
        check("O03.zero-consumer", consume.Status == ObserverConsumeStatus.UpToDate
            && consume.CursorBefore == 1 && consume.CursorAfter == 1 && consume.Version == 1);
        check("O03.zero-buckets", Only(first, cell, entity) && Only(second, cell, entity));
    }

    private static T ReadField<T>(SpatialPublication publication, string name)
    {
        FieldInfo? field = typeof(SpatialPublication).GetField(name, BindingFlags.Instance | BindingFlags.NonPublic);
        if (field is null)
        {
            throw new MissingFieldException(typeof(SpatialPublication).FullName, name);
        }
        object? value = field.GetValue(publication);
        if (value is not T typed)
        {
            throw new InvalidOperationException("Unexpected publication field: " + name);
        }
        return typed;
    }

    private static long[] JournalKeys(SpatialPublication publication)
    {
        return ReadField<Dictionary<long, CellDelta[]>>(publication, "journal").Keys.OrderBy(key => key).ToArray();
    }

    private static long[] OrderValues(SpatialPublication publication)
    {
        return ReadField<Queue<long>>(publication, "journalOrder").ToArray();
    }

    private static bool JournalHas(SpatialPublication publication, long version)
    {
        return ReadField<Dictionary<long, CellDelta[]>>(publication, "journal").ContainsKey(version);
    }

    private static CellDelta[] JournalChanges(SpatialPublication publication, long version)
    {
        Dictionary<long, CellDelta[]> journal = ReadField<Dictionary<long, CellDelta[]>>(publication, "journal");
        return journal.TryGetValue(version, out CellDelta[]? changes) && changes is not null
            ? changes
            : Array.Empty<CellDelta>();
    }

    private static bool SameChanges(CellDelta[] actual, params CellDelta[] expected)
    {
        return actual.Length == expected.Length && actual.SequenceEqual(expected);
    }

    private static bool Only(MembershipBuckets store, CellKey cell, EntityHandle entity)
    {
        EntityHandle[] buffer = new EntityHandle[2];
        int copied = store.CopyMembers(cell, buffer);
        return store.Count(cell) == 1 && copied == 1 && buffer[0] == entity && store.Contains(cell, entity);
    }

    private static bool Absent(MembershipBuckets store, CellKey cell, EntityHandle entity)
    {
        return store.Count(cell) == 0 && !store.Contains(cell, entity);
    }
}
