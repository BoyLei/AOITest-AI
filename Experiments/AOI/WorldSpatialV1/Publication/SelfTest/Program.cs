using System;
using System.Collections.Generic;
using WorldSpatial.V1.Contracts;
using WorldSpatial.V1.Ports;
using WorldSpatial.V1.Publication;

namespace WorldSpatial.V1.Publication.SelfTest;

/// <summary>A18 发布边界正反自测入口；任一用例失败打印首错并以非零退出码结束。</summary>
internal static class Program
{
    private static readonly WorldSession owner = new(701, 31);
    private static int checks;
    private static int failures;

    private static int Main()
    {
        Run("suspended-remove-add-sees-previous-batch", SuspendedBatchVisibility);
        Run("commit-publishes-all-layers-and-cells", MultiLayerAllCells);
        Run("abort-and-failed-commit-do-not-leak", AbortAndFailedCommit);
        Run("net-noop-publishes-nothing", NetNoopPublishesNothing);
        Run("notice-reads-published-and-reentrant-writes-wait", NoticeAndReentrantWrites);
        Run("abort-inside-notice-drops-only-next-writes", AbortInsideNotice);
        Run("throwing-observer-does-not-block-others", ThrowingObserverIsolation);
        Run("slow-observer-cursor-and-gap-local-rebuild", SlowObserverAndGap);
        Run("consume-capacity-and-replay-consistency", ConsumeCapacityAndReplay);
        Run("registration-and-input-validation", RegistrationAndValidation);
        Run("commit-replays-net-deltas-not-full-copy", NoFullCopyEvidence);
        Run("versions-are-monotonic-on-rebuild", VersionMonotonicRebuild);
        Console.WriteLine($"A18 SelfTest: checks={checks}, failures={failures}");
        return failures == 0 ? 0 : 1;
    }

    private static void SuspendedBatchVisibility()
    {
        HookedStore a = new("A");
        HookedStore b = new("B");
        SpatialPublication publication = new(owner, a, b);
        EntityHandle mover = Entity(0, 1);
        EntityHandle other = Entity(1, 1);
        CellKey oldStatic = Cell(IndexLayer.Static, 0, 0);
        CellKey oldFine = Cell(IndexLayer.Fine, 1, 1);
        CellKey newFine = Cell(IndexLayer.Fine, 2, 2);
        CellKey newCoarse = Cell(IndexLayer.Coarse, 3, 3);
        Equal(WriteStatus.Queued, publication.Stage(Add(mover, oldStatic)), "seed static");
        Equal(WriteStatus.Queued, publication.Stage(Add(other, oldFine)), "seed fine");
        Equal(PublishStatus.Published, publication.Commit(), "seed publish");
        Equal(1L, publication.PublishedVersion, "seed version");
        CellHas(publication, oldStatic, mover);
        CellHas(publication, oldFine, other);

        List<string> observed = new();
        Action<HookedStore, CellKey, EntityHandle, bool> hook = (store, cell, entity, added) =>
        {
            if (publication.PublishedVersion != 1L)
            {
                return;
            }
            EntityHandle[] buffer = new EntityHandle[4];
            ReadCount currentOld = publication.ReadCell(oldStatic, buffer);
            Check(currentOld.Version == 1L && currentOld.Written == 1 && buffer[0] == mover, "old static visible between mutations");
            ReadCount currentFine = publication.ReadCell(oldFine, buffer);
            Check(currentFine.Version == 1L && currentFine.Written == 1 && buffer[0] == other, "old fine visible between mutations");
            ReadCount newFineRead = publication.ReadCell(newFine, buffer);
            Check(newFineRead.Version == 1L && newFineRead.Written == 0, "new fine absent between mutations");
            ReadCount newCoarseRead = publication.ReadCell(newCoarse, buffer);
            Check(newCoarseRead.Version == 1L && newCoarseRead.Written == 0, "new coarse absent between mutations");
            observed.Add($"{(added ? "add" : "remove")}:{cell.Layer}:{cell.X}:{cell.Z}:{store.Label}");
        };
        a.BeforeMutation = hook;
        b.BeforeMutation = hook;
        Equal(WriteStatus.Queued, publication.Stage(Remove(mover, oldStatic)), "stage remove static");
        Equal(WriteStatus.Queued, publication.Stage(Remove(other, oldFine)), "stage remove fine");
        Equal(WriteStatus.Queued, publication.Stage(Add(mover, newFine)), "stage add fine");
        Equal(WriteStatus.Queued, publication.Stage(Add(other, newCoarse)), "stage add coarse");
        Equal(PublishStatus.Published, publication.Commit(), "move publish");
        Equal(2L, publication.PublishedVersion, "move version");
        Equal(4, observed.Count, "apply-phase mutations observed");
        Check(observed[0].StartsWith("remove:", StringComparison.Ordinal), "first observed mutation removes old");
        Check(observed[1].StartsWith("remove:", StringComparison.Ordinal), "second observed mutation removes old");
        Check(observed[2].StartsWith("add:", StringComparison.Ordinal), "third observed mutation adds new");
        Check(observed[3].StartsWith("add:", StringComparison.Ordinal), "fourth observed mutation adds new");
        CellEmpty(publication, oldStatic);
        CellEmpty(publication, oldFine);
        CellHas(publication, newFine, mover);
        CellHas(publication, newCoarse, other);
        for (int i = 0; i < 3; i++)
        {
            Equal(2L, publication.PublishedVersion, "repeat version");
            CellEmpty(publication, oldStatic);
            CellHas(publication, newFine, mover);
            CellHas(publication, newCoarse, other);
        }
    }

    private static void MultiLayerAllCells()
    {
        SpatialPublication publication = SpatialPublication.Create(owner);
        EntityHandle first = Entity(0, 1);
        EntityHandle second = Entity(1, 1);
        CellKey[] cells =
        {
            Cell(IndexLayer.Static, -2, -1),
            Cell(IndexLayer.Static, 0, 0),
            Cell(IndexLayer.Static, 3, 4),
            Cell(IndexLayer.Fine, -1, 2),
            Cell(IndexLayer.Fine, 1, 1),
            Cell(IndexLayer.Fine, 2, 2),
            Cell(IndexLayer.Coarse, 0, -3),
            Cell(IndexLayer.Coarse, 5, 5),
            Cell(IndexLayer.Coarse, 7, 6),
            Cell(IndexLayer.Large, 8, -8),
            Cell(IndexLayer.Large, 9, 9),
            Cell(IndexLayer.Large, 10, 10)
        };
        foreach (CellKey cell in cells)
        {
            Equal(WriteStatus.Queued, publication.Stage(Add(first, cell)), "stage multi-layer");
        }
        Equal(WriteStatus.Queued, publication.Stage(Add(second, cells[1])), "stage co-located");
        foreach (CellKey cell in cells)
        {
            CellEmpty(publication, cell);
        }
        Equal(PublishStatus.Published, publication.Commit(), "single publish");
        Equal(1L, publication.PublishedVersion, "published once");
        for (int i = 0; i < cells.Length; i++)
        {
            if (i == 1)
            {
                CellHas(publication, cells[i], first, second);
            }
            else
            {
                CellHas(publication, cells[i], first);
            }
        }
        EntityHandle[] small = new EntityHandle[1];
        small[0] = Entity(9, 9);
        ReadCount shortRead = publication.ReadCell(cells[1], small);
        Equal(ReadStatus.InsufficientCapacity, shortRead.Status, "short read status");
        Equal(2, shortRead.Required, "short read required");
        Equal(0, shortRead.Written, "short read written");
        Equal(1L, shortRead.Version, "short read version");
        Equal(Entity(9, 9), small[0], "short read destination untouched");
        Equal(PublishStatus.Unchanged, publication.Commit(), "empty commit unchanged");
        Equal(1L, publication.PublishedVersion, "empty commit keeps version");
        for (int i = 0; i < cells.Length; i += 2)
        {
            Equal(WriteStatus.Queued, publication.Stage(Remove(first, cells[i])), "stage removals");
        }
        Equal(PublishStatus.Published, publication.Commit(), "second publish");
        Equal(2L, publication.PublishedVersion, "second version");
        for (int i = 0; i < cells.Length; i++)
        {
            if (i % 2 == 0)
            {
                CellEmpty(publication, cells[i]);
            }
            else if (i == 1)
            {
                CellHas(publication, cells[i], first, second);
            }
            else
            {
                CellHas(publication, cells[i], first);
            }
        }
    }

    private static void AbortAndFailedCommit()
    {
        EntityHandle entity = Entity(0, 1);
        CellKey firstCell = Cell(IndexLayer.Static, 0, 0);
        CellKey abortedCell = Cell(IndexLayer.Static, 1, 1);
        CellKey keptCell = Cell(IndexLayer.Fine, 2, 2);
        SpatialPublication publication = SpatialPublication.Create(owner);
        Equal(WriteStatus.Queued, publication.Stage(Add(entity, firstCell)), "seed add");
        Equal(PublishStatus.Published, publication.Commit(), "seed commit");
        Equal(WriteStatus.Queued, publication.Stage(Remove(entity, firstCell)), "stage remove");
        Equal(WriteStatus.Queued, publication.Stage(Add(entity, abortedCell)), "stage aborted add");
        CellHas(publication, firstCell, entity);
        CellEmpty(publication, abortedCell);
        publication.AbortPending();
        CellHas(publication, firstCell, entity);
        CellEmpty(publication, abortedCell);
        Equal(PublishStatus.Unchanged, publication.Commit(), "commit after abort");
        Equal(1L, publication.PublishedVersion, "abort keeps version");
        Equal(WriteStatus.Queued, publication.Stage(Add(entity, keptCell)), "stage kept");
        Equal(PublishStatus.Published, publication.Commit(), "commit kept");
        Equal(2L, publication.PublishedVersion, "kept version");
        CellHas(publication, keptCell, entity);
        CellEmpty(publication, abortedCell);

        HookedStore a = new("A");
        HookedStore b = new("B");
        SpatialPublication failing = new(owner, a, b);
        CellKey oldCell = Cell(IndexLayer.Static, 0, 0);
        CellKey newCell = Cell(IndexLayer.Fine, 1, 1);
        Equal(WriteStatus.Queued, failing.Stage(Add(entity, oldCell)), "seed failing");
        Equal(PublishStatus.Published, failing.Commit(), "seed failing commit");
        bool thrown = false;
        Action<HookedStore, CellKey, EntityHandle, bool> hook = (store, cell, entityValue, added) =>
        {
            if (!thrown && added && cell == newCell)
            {
                thrown = true;
                throw new InvalidOperationException("injected add failure");
            }
        };
        a.BeforeMutation = hook;
        b.BeforeMutation = hook;
        Equal(WriteStatus.Queued, failing.Stage(Remove(entity, oldCell)), "stage failing remove");
        Equal(WriteStatus.Queued, failing.Stage(Add(entity, newCell)), "stage failing add");
        InvalidOperationException error = ExpectThrow<InvalidOperationException>(() => failing.Commit(), "failed commit rethrow");
        Equal("injected add failure", error.Message, "original failure preserved");
        Check(thrown, "injected hook fired");
        Equal(1L, failing.PublishedVersion, "failed commit keeps version");
        CellHas(failing, oldCell, entity);
        CellEmpty(failing, newCell);
        Equal(PublishStatus.Unchanged, failing.Commit(), "pending discarded after failure");
        Equal(1L, failing.PublishedVersion, "still original version");
        Equal(WriteStatus.Queued, failing.Stage(Remove(entity, oldCell)), "retry remove");
        Equal(WriteStatus.Queued, failing.Stage(Add(entity, newCell)), "retry add");
        Equal(PublishStatus.Published, failing.Commit(), "retry publishes");
        Equal(2L, failing.PublishedVersion, "retry version");
        CellEmpty(failing, oldCell);
        CellHas(failing, newCell, entity);
    }

    private static void NetNoopPublishesNothing()
    {
        SpatialPublication publication = SpatialPublication.Create(owner);
        EntityHandle entity = Entity(0, 1);
        CellKey original = Cell(IndexLayer.Static, 0, 0);
        CellKey extra = Cell(IndexLayer.Fine, 1, 1);
        Equal(WriteStatus.Queued, publication.Stage(Add(entity, original)), "seed");
        Equal(PublishStatus.Published, publication.Commit(), "seed publish");
        ObserverHandle observer = Observer(0, 1);
        int notices = 0;
        Equal(WriteStatus.Queued, publication.RegisterObserver(observer, (who, version) => notices++), "register");
        Equal(WriteStatus.Queued, publication.Stage(Remove(entity, original)), "transient remove");
        Equal(WriteStatus.Queued, publication.Stage(Add(entity, original)), "transient re-add");
        Equal(PublishStatus.Unchanged, publication.Commit(), "round trip unchanged");
        Equal(0, notices, "no notice for round trip");
        Equal(1L, publication.PublishedVersion, "round trip version");
        CellHas(publication, original, entity);
        Equal(WriteStatus.Queued, publication.Stage(Add(entity, extra)), "transient add");
        Equal(WriteStatus.Queued, publication.Stage(Remove(entity, extra)), "transient remove");
        Equal(PublishStatus.Unchanged, publication.Commit(), "added then removed unchanged");
        Equal(0, notices, "no notice for added then removed");
        CellEmpty(publication, extra);
        Equal(WriteStatus.Queued, publication.Stage(Add(entity, extra)), "duplicate add one");
        Equal(WriteStatus.Queued, publication.Stage(Add(entity, extra)), "duplicate add two");
        Equal(PublishStatus.Published, publication.Commit(), "duplicate add publishes");
        Equal(2L, publication.PublishedVersion, "duplicate add version");
        Equal(1, notices, "one notice");
        CellHas(publication, extra, entity);
        EntityHandle[] buffer = new EntityHandle[1];
        ReadCount count = publication.ReadCell(extra, buffer);
        Equal(1, count.Written, "duplicate add stores once");
        ClaimDeltas(publication, observer, new[] { Add(entity, extra) }, 2L);
    }

    private static void NoticeAndReentrantWrites()
    {
        SpatialPublication publication = SpatialPublication.Create(owner);
        EntityHandle first = Entity(0, 1);
        EntityHandle second = Entity(1, 1);
        CellKey oldCell = Cell(IndexLayer.Static, 0, 0);
        CellKey newCell = Cell(IndexLayer.Static, 1, 1);
        CellKey reentrantCell = Cell(IndexLayer.Fine, 3, 3);
        Equal(WriteStatus.Queued, publication.Stage(Add(first, oldCell)), "seed");
        Equal(PublishStatus.Published, publication.Commit(), "seed publish");
        ObserverHandle one = Observer(0, 1);
        ObserverHandle two = Observer(1, 1);
        List<string> notices = new();
        bool staged = false;
        PublicationNotice notice = (who, version) =>
        {
            Equal(publication.PublishedVersion, version, "notice sees published version");
            notices.Add($"{who.Slot}@{version}");
            if (version == 2L)
            {
                CellHas(publication, newCell, first);
                CellEmpty(publication, oldCell);
            }
            if (version == 3L)
            {
                CellHas(publication, reentrantCell, second);
            }
            CellDelta[] buffer = new CellDelta[4];
            ObserverConsumeResult consumed = publication.ConsumeObserver(who, buffer);
            Equal(ObserverConsumeStatus.Delivered, consumed.Status, "notice consumes own next version");
            Equal(version, consumed.CursorAfter, "notice cursor reaches version");
            Equal(version, consumed.Version, "consume reports published version");
            Equal(version == 2L ? 2 : 1, consumed.Written, "notice net delta count");
            if (who == one && version == 2L && !staged)
            {
                staged = true;
                Equal(WriteStatus.Queued, publication.Stage(Add(second, reentrantCell)), "reentrant stage queued");
                Equal(PublishStatus.Reentrant, publication.Commit(), "nested commit rejected");
                Equal(version, publication.PublishedVersion, "nested commit keeps version");
                CellEmpty(publication, reentrantCell);
            }
        };
        Equal(WriteStatus.Queued, publication.RegisterObserver(one, notice), "register one");
        Equal(WriteStatus.Queued, publication.RegisterObserver(two, notice), "register two");
        Equal(WriteStatus.Queued, publication.Stage(Remove(first, oldCell)), "outer remove");
        Equal(WriteStatus.Queued, publication.Stage(Add(first, newCell)), "outer add");
        Equal(PublishStatus.Published, publication.Commit(), "outer publish");
        Equal(2L, publication.PublishedVersion, "outer version");
        CellEmpty(publication, reentrantCell);
        Equal(2, notices.Count, "two notices for version two");
        Equal(PublishStatus.Published, publication.Commit(), "next commit publishes reentrant write");
        Equal(3L, publication.PublishedVersion, "version three");
        CellHas(publication, reentrantCell, second);
        Equal(4, notices.Count, "four notices through version three");
        Check(notices.Contains("0@2") && notices.Contains("0@3") && notices.Contains("1@2") && notices.Contains("1@3"), "both observers notified both versions");
        CellDelta[] buffer = new CellDelta[1];
        Equal(ObserverConsumeStatus.UpToDate, publication.ConsumeObserver(one, buffer).Status, "one up to date");
        Equal(ObserverConsumeStatus.UpToDate, publication.ConsumeObserver(two, buffer).Status, "two up to date");
    }

    private static void AbortInsideNotice()
    {
        SpatialPublication publication = SpatialPublication.Create(owner);
        EntityHandle first = Entity(0, 1);
        EntityHandle second = Entity(1, 1);
        CellKey oldCell = Cell(IndexLayer.Static, 0, 0);
        CellKey addedCell = Cell(IndexLayer.Static, 1, 1);
        CellKey droppedCell = Cell(IndexLayer.Coarse, 2, 2);
        CellKey nextCell = Cell(IndexLayer.Fine, 3, 3);
        Equal(WriteStatus.Queued, publication.Stage(Add(first, oldCell)), "seed");
        Equal(PublishStatus.Published, publication.Commit(), "seed publish");
        ObserverHandle observer = Observer(0, 1);
        PublicationNotice notice = (who, version) =>
        {
            if (version != 2L)
            {
                return;
            }
            Equal(WriteStatus.Queued, publication.Stage(Add(second, droppedCell)), "stage dropped");
            publication.AbortPending();
            Equal(WriteStatus.Queued, publication.Stage(Add(second, nextCell)), "stage next");
            Equal(PublishStatus.Reentrant, publication.Commit(), "nested still reentrant");
            Equal(version, publication.PublishedVersion, "notice version intact");
            CellHas(publication, addedCell, first);
        };
        Equal(WriteStatus.Queued, publication.RegisterObserver(observer, notice), "register");
        Equal(WriteStatus.Queued, publication.Stage(Add(first, addedCell)), "stage outer add");
        Equal(PublishStatus.Published, publication.Commit(), "outer publish");
        Equal(2L, publication.PublishedVersion, "outer version");
        CellEmpty(publication, droppedCell);
        CellEmpty(publication, nextCell);
        CellHas(publication, addedCell, first);
        Equal(PublishStatus.Published, publication.Commit(), "next publish");
        Equal(3L, publication.PublishedVersion, "next version");
        CellEmpty(publication, droppedCell);
        CellHas(publication, nextCell, second);
    }

    private static void ThrowingObserverIsolation()
    {
        SpatialPublication publication = SpatialPublication.Create(owner);
        EntityHandle entity = Entity(0, 1);
        CellKey oldCell = Cell(IndexLayer.Static, 0, 0);
        CellKey newCell = Cell(IndexLayer.Static, 1, 1);
        CellKey laterCell = Cell(IndexLayer.Fine, 2, 2);
        Equal(WriteStatus.Queued, publication.Stage(Add(entity, oldCell)), "seed");
        Equal(PublishStatus.Published, publication.Commit(), "seed publish");
        ObserverHandle bad = Observer(0, 1);
        ObserverHandle good = Observer(1, 1);
        List<long> goodVersions = new();
        PublicationNotice badNotice = (who, version) =>
        {
            if (version == 2L)
            {
                throw new InvalidOperationException("observer A failed");
            }
        };
        PublicationNotice goodNotice = (who, version) =>
        {
            goodVersions.Add(version);
            CellDelta[] buffer = new CellDelta[4];
            ObserverConsumeResult consumed = publication.ConsumeObserver(who, buffer);
            Equal(ObserverConsumeStatus.Delivered, consumed.Status, "good observer consumes");
            Equal(version, consumed.CursorAfter, "good cursor advances");
        };
        Equal(WriteStatus.Queued, publication.RegisterObserver(bad, badNotice), "register bad");
        Equal(WriteStatus.Queued, publication.RegisterObserver(good, goodNotice), "register good");
        Equal(WriteStatus.Queued, publication.Stage(Remove(entity, oldCell)), "stage remove");
        Equal(WriteStatus.Queued, publication.Stage(Add(entity, newCell)), "stage add");
        InvalidOperationException error = ExpectThrow<InvalidOperationException>(() => publication.Commit(), "bad notice surfaces");
        Equal("observer A failed", error.Message, "first callback error preserved");
        Equal(2L, publication.PublishedVersion, "version published despite callback error");
        CellHas(publication, newCell, entity);
        Equal(1, goodVersions.Count, "good observer still notified");
        Equal(2L, goodVersions[0], "good observer got version two");
        ObserverConsumeResult goodState = publication.ConsumeObserver(good, new CellDelta[4]);
        Equal(ObserverConsumeStatus.UpToDate, goodState.Status, "good cursor advanced independently");
        ObserverConsumeResult badState = publication.ConsumeObserver(bad, new CellDelta[4]);
        Equal(ObserverConsumeStatus.Delivered, badState.Status, "bad cursor still behind");
        Equal(1L, badState.CursorBefore, "bad cursor before");
        Equal(2L, badState.CursorAfter, "bad cursor catches own version");
        Equal(WriteStatus.Queued, publication.Stage(Add(entity, laterCell)), "next stage");
        Equal(PublishStatus.Published, publication.Commit(), "publishing flag reset");
        Equal(3L, publication.PublishedVersion, "third version");
        Equal(2, goodVersions.Count, "good observer notified twice");
        Check(goodVersions[0] == 2L && goodVersions[1] == 3L, "good notice versions ordered");
    }

    private static void SlowObserverAndGap()
    {
        HookedStore a = new("A");
        HookedStore b = new("B");
        SpatialPublication publication = new(owner, a, b, 2);
        EntityHandle first = Entity(0, 1);
        EntityHandle second = Entity(1, 1);
        EntityHandle third = Entity(2, 1);
        CellKey cellOne = Cell(IndexLayer.Static, 0, 0);
        CellKey cellTwo = Cell(IndexLayer.Static, 1, 1);
        CellKey cellThree = Cell(IndexLayer.Static, 2, 2);
        ObserverHandle slow = Observer(0, 1);
        ObserverHandle fast = Observer(1, 1);
        Equal(WriteStatus.Queued, publication.RegisterObserver(slow), "register slow");
        Equal(WriteStatus.Queued, publication.RegisterObserver(fast), "register fast");
        Equal(WriteStatus.Queued, publication.Stage(Add(first, cellOne)), "v1 stage");
        Equal(PublishStatus.Published, publication.Commit(), "v1 publish");
        Equal(WriteStatus.Queued, publication.Stage(Add(second, cellTwo)), "v2 stage");
        Equal(PublishStatus.Published, publication.Commit(), "v2 publish");
        Equal(2L, publication.PublishedVersion, "version two");

        CellDelta[] buffer = new CellDelta[8];
        ObserverConsumeResult fastOne = publication.ConsumeObserver(fast, buffer);
        Equal(ObserverConsumeStatus.Delivered, fastOne.Status, "fast consumes v1");
        Equal(1L, fastOne.CursorAfter, "fast cursor v1");
        Equal(1, fastOne.Written, "fast v1 one delta");
        Check(buffer[0] == Add(first, cellOne), "fast v1 delta");
        ObserverConsumeResult fastTwo = publication.ConsumeObserver(fast, buffer);
        Equal(ObserverConsumeStatus.Delivered, fastTwo.Status, "fast consumes v2");
        Equal(2L, fastTwo.CursorAfter, "fast cursor v2");
        Check(buffer[0] == Add(second, cellTwo), "fast v2 delta");

        Equal(WriteStatus.Queued, publication.Stage(Add(third, cellThree)), "v3 stage");
        Equal(PublishStatus.Published, publication.Commit(), "v3 publish");
        Equal(3L, publication.PublishedVersion, "version three");
        ObserverConsumeResult slowGap = publication.ConsumeObserver(slow, buffer);
        Equal(ObserverConsumeStatus.Gap, slowGap.Status, "slow observer gap");
        Equal(0L, slowGap.CursorBefore, "slow cursor before gap");
        Equal(0L, slowGap.CursorAfter, "slow cursor stays after gap");
        Equal(3L, slowGap.Version, "gap reports published version");
        Equal(0, slowGap.Required, "gap required zero");
        Equal(0, slowGap.Written, "gap written zero");
        ObserverConsumeResult fastThree = publication.ConsumeObserver(fast, buffer);
        Equal(ObserverConsumeStatus.Delivered, fastThree.Status, "fast consumes v3");
        Equal(2L, fastThree.CursorBefore, "slow gap left fast cursor");
        Equal(3L, fastThree.CursorAfter, "fast cursor v3");
        Equal(1, fastThree.Written, "fast v3 only new delta");
        Check(buffer[0] == Add(third, cellThree), "fast v3 delta has no replay");
        ObserverConsumeResult fastRepeat = publication.ConsumeObserver(fast, buffer);
        Equal(ObserverConsumeStatus.UpToDate, fastRepeat.Status, "fast duplicate is up to date");
        Equal(0, fastRepeat.Written, "fast duplicate no delta");

        HashSet<CellKey> allowedReads = new() { cellOne, cellThree };
        HashSet<CellKey> recordedReads = new();
        bool recording = false;
        Action<HookedStore, CellKey> readHook = (store, cell) =>
        {
            if (recording)
            {
                recordedReads.Add(cell);
            }
        };
        a.OnRead = readHook;
        b.OnRead = readHook;
        EntityHandle[] readBuffer = new EntityHandle[4];
        recording = true;
        ReadCount one = publication.ReadCell(cellOne, readBuffer);
        ReadCount three = publication.ReadCell(cellThree, readBuffer);
        recording = false;
        Equal(ReadStatus.Complete, one.Status, "local rebuild read one");
        Equal(ReadStatus.Complete, three.Status, "local rebuild read three");
        Check(recordedReads.Count > 0 && recordedReads.IsSubsetOf(allowedReads), "local rebuild reads only subscribed cells");
        Check(!recordedReads.Contains(cellTwo), "local rebuild does not scan unrelated cells");
        Check(publication.RebuildObserver(slow), "slow observer rebuild succeeds");
        ObserverConsumeResult slowAfter = publication.ConsumeObserver(slow, buffer);
        Equal(ObserverConsumeStatus.UpToDate, slowAfter.Status, "slow up to date after rebuild");
        Equal(3L, slowAfter.CursorAfter, "slow cursor advanced by rebuild");
        ObserverConsumeResult fastAfter = publication.ConsumeObserver(fast, buffer);
        Equal(ObserverConsumeStatus.UpToDate, fastAfter.Status, "fast unaffected by slow rebuild");
        Equal(3L, fastAfter.CursorAfter, "fast cursor unchanged");
        Check(!publication.RebuildObserver(Observer(9, 1)), "unknown observer rebuild rejected");
        ObserverConsumeResult invalid = publication.ConsumeObserver(Observer(9, 1), buffer);
        Equal(ObserverConsumeStatus.InvalidObserver, invalid.Status, "invalid observer consume");
        Equal(3L, invalid.Version, "invalid observer reports current version");
    }

    private static void ConsumeCapacityAndReplay()
    {
        SpatialPublication publication = SpatialPublication.Create(owner);
        EntityHandle first = Entity(0, 1);
        EntityHandle second = Entity(1, 1);
        CellKey firstCell = Cell(IndexLayer.Static, 0, 0);
        CellKey secondCell = Cell(IndexLayer.Fine, 1, 1);
        ObserverHandle observer = Observer(0, 1);
        Equal(WriteStatus.Queued, publication.RegisterObserver(observer), "register");
        Equal(WriteStatus.Queued, publication.Stage(Add(first, firstCell)), "stage first");
        Equal(WriteStatus.Queued, publication.Stage(Add(second, secondCell)), "stage second");
        Equal(PublishStatus.Published, publication.Commit(), "publish two deltas");
        CellDelta[] small = new CellDelta[1];
        small[0] = new CellDelta(Entity(9, 9), Cell(IndexLayer.Static, 9, 9), true);
        CellDelta sentinel = small[0];
        ObserverConsumeResult shortResult = publication.ConsumeObserver(observer, small);
        Equal(ObserverConsumeStatus.InsufficientCapacity, shortResult.Status, "consume short status");
        Equal(2, shortResult.Required, "consume short required");
        Equal(0, shortResult.Written, "consume short written");
        Equal(0L, shortResult.CursorBefore, "consume short cursor before");
        Equal(0L, shortResult.CursorAfter, "consume short cursor after");
        Equal(1L, shortResult.Version, "consume short version");
        Equal(sentinel, small[0], "consume short destination untouched");
        CellDelta[] buffer = new CellDelta[4];
        ObserverConsumeResult delivered = publication.ConsumeObserver(observer, buffer);
        Equal(ObserverConsumeStatus.Delivered, delivered.Status, "retry consumes");
        Equal(2, delivered.Written, "retry writes both");
        Equal(1L, delivered.CursorAfter, "retry advances cursor");
        HashSet<CellDelta> got = new();
        for (int i = 0; i < delivered.Written; i++)
        {
            got.Add(buffer[i]);
        }
        Check(got.Count == 2 && got.Contains(Add(first, firstCell)) && got.Contains(Add(second, secondCell)), "retry returns full net delta set");
        ObserverConsumeResult again = publication.ConsumeObserver(observer, buffer);
        Equal(ObserverConsumeStatus.UpToDate, again.Status, "duplicate consume no event");
        Equal(0, again.Written, "duplicate consume writes nothing");
        Equal(WriteStatus.Queued, publication.Stage(Remove(first, firstCell)), "stage removal");
        Equal(PublishStatus.Published, publication.Commit(), "publish removal");
        ObserverConsumeResult secondVersion = publication.ConsumeObserver(observer, buffer);
        Equal(ObserverConsumeStatus.Delivered, secondVersion.Status, "second version delivered");
        Equal(1L, secondVersion.CursorBefore, "second cursor before");
        Equal(2L, secondVersion.CursorAfter, "second cursor after");
        Equal(1, secondVersion.Written, "second version one delta");
        Check(buffer[0] == Remove(first, firstCell), "second version delta");
    }

    private static void RegistrationAndValidation()
    {
        ExpectThrow<ArgumentOutOfRangeException>(() => new SpatialPublication(new WorldSession(0, 1), new MembershipBuckets(), new MembershipBuckets()), "zero world");
        ExpectThrow<ArgumentNullException>(() => new SpatialPublication(owner, null!, new MembershipBuckets()), "null committed");
        MembershipBuckets shared = new();
        ExpectThrow<ArgumentException>(() => new SpatialPublication(owner, shared, shared), "same store");
        ExpectThrow<ArgumentOutOfRangeException>(() => new SpatialPublication(owner, new MembershipBuckets(), new MembershipBuckets(), 0), "zero journal capacity");
        ExpectThrow<ArgumentOutOfRangeException>(() => SpatialPublication.Create(owner, 4, -1), "negative initial version");
        SpatialPublication publication = SpatialPublication.Create(owner);
        CellKey cell = Cell(IndexLayer.Static, 0, 0);
        EntityHandle entity = Entity(0, 1);
        Equal(WriteStatus.InvalidHandle, publication.Stage(new CellDelta(default, cell, true)), "default entity handle");
        Equal(WriteStatus.InvalidHandle, publication.Stage(new CellDelta(new EntityHandle(new WorldSession(999, 31), 0, 1), cell, true)), "foreign entity handle");
        Equal(WriteStatus.InvalidHandle, publication.Stage(new CellDelta(new EntityHandle(owner, -1, 1), cell, true)), "negative slot handle");
        Equal(WriteStatus.InvalidHandle, publication.Stage(new CellDelta(new EntityHandle(owner, 0, 0), cell, true)), "zero generation handle");
        Equal(WriteStatus.InvalidInput, publication.Stage(new CellDelta(entity, new CellKey((IndexLayer)99, 0, 0), true)), "bad layer");
        Equal(PublishStatus.Unchanged, publication.Commit(), "invalid stages queued nothing");
        Equal(0L, publication.PublishedVersion, "invalid stages keep version");
        Equal(WriteStatus.Queued, publication.Stage(Add(entity, cell)), "valid stage");
        publication.AbortPending();
        Equal(PublishStatus.Unchanged, publication.Commit(), "abort before commit");
        ObserverHandle observer = Observer(0, 1);
        Equal(WriteStatus.InvalidHandle, publication.RegisterObserver(default), "default observer");
        Equal(WriteStatus.InvalidHandle, publication.RegisterObserver(new ObserverHandle(new WorldSession(999, 31), 0, 1)), "foreign observer");
        Equal(WriteStatus.InvalidHandle, publication.RegisterObserver(new ObserverHandle(owner, -1, 1)), "negative observer slot");
        Equal(WriteStatus.InvalidHandle, publication.RegisterObserver(new ObserverHandle(owner, 0, 0)), "zero observer generation");
        Equal(WriteStatus.Queued, publication.RegisterObserver(observer), "valid observer");
        Equal(WriteStatus.Conflict, publication.RegisterObserver(observer), "duplicate observer");
        Equal(WriteStatus.InvalidHandle, publication.UnregisterObserver(Observer(5, 1)), "unknown observer unregister");
        Equal(WriteStatus.Queued, publication.UnregisterObserver(observer), "valid observer unregister");
        Equal(WriteStatus.InvalidHandle, publication.UnregisterObserver(observer), "double unregister");
        ObserverConsumeResult invalid = publication.ConsumeObserver(observer, new CellDelta[1]);
        Equal(ObserverConsumeStatus.InvalidObserver, invalid.Status, "unregistered consume");
        SpatialPublication full = new(owner, new MembershipBuckets(), new MembershipBuckets(), 4, long.MaxValue);
        Equal(WriteStatus.Queued, full.Stage(Add(entity, cell)), "stage at max version");
        Equal(PublishStatus.Conflict, full.Commit(), "max version conflict");
        Equal(long.MaxValue, full.PublishedVersion, "max version not wrapped");
        CellEmpty(full, cell);
        SpatialPublication offset = SpatialPublication.Create(owner, 4, 41);
        Equal(41L, offset.PublishedVersion, "initial version preserved");
        Equal(WriteStatus.Queued, offset.Stage(Add(entity, cell)), "stage offset");
        Equal(PublishStatus.Published, offset.Commit(), "publish offset");
        Equal(42L, offset.PublishedVersion, "publish increments from initial");
    }

    private static void NoFullCopyEvidence()
    {
        HookedStore a = new("A");
        HookedStore b = new("B");
        EntityHandle[] entities = new EntityHandle[200];
        CellKey[] cells = new CellKey[201];
        for (int i = 0; i < 201; i++)
        {
            cells[i] = Cell(IndexLayer.Static, i, i);
            if (i < 200)
            {
                entities[i] = Entity(i, 1);
                a.Add(cells[i], entities[i]);
                b.Add(cells[i], entities[i]);
            }
        }
        a.ResetMutations();
        b.ResetMutations();
        SpatialPublication publication = new(owner, a, b, 8, 10);
        Equal(WriteStatus.Queued, publication.Stage(Remove(entities[0], cells[0])), "stage large remove");
        Equal(WriteStatus.Queued, publication.Stage(Add(entities[0], cells[200])), "stage large add");
        Equal(PublishStatus.Published, publication.Commit(), "large publish");
        Equal(11L, publication.PublishedVersion, "large version");
        Equal(2, a.Mutations, "old front only receives net replay");
        Equal(2, b.Mutations, "working only receives staged writes");
        CellEmpty(publication, cells[0]);
        CellHas(publication, cells[200], entities[0]);
        CellHas(publication, cells[50], entities[50]);
        CellHas(publication, cells[199], entities[199]);
    }

    private static void VersionMonotonicRebuild()
    {
        SpatialPublication publication = SpatialPublication.Create(owner, 4, 41);
        EntityHandle entity = Entity(0, 1);
        CellKey cell = Cell(IndexLayer.Static, 0, 0);
        CellKey nextCell = Cell(IndexLayer.Fine, 1, 1);
        Equal(WriteStatus.Queued, publication.Stage(Add(entity, cell)), "stage first");
        Equal(PublishStatus.Published, publication.Commit(), "publish first");
        Equal(42L, publication.PublishedVersion, "version forty two");
        Equal(WriteStatus.Queued, publication.Stage(Remove(entity, cell)), "stage aborted removal");
        publication.AbortPending();
        Equal(PublishStatus.Unchanged, publication.Commit(), "abort leaves version");
        Equal(42L, publication.PublishedVersion, "version unchanged after abort");
        SpatialPublication rebuilt = SpatialPublication.Create(owner, 4, publication.PublishedVersion);
        Equal(WriteStatus.Queued, rebuilt.Stage(Add(entity, nextCell)), "rebuilt stage");
        Equal(PublishStatus.Published, rebuilt.Commit(), "rebuilt publish");
        Equal(43L, rebuilt.PublishedVersion, "rebuilt opens next version without rewind");
        CellHas(rebuilt, nextCell, entity);
    }

    private static void ClaimDeltas(SpatialPublication publication, ObserverHandle observer, CellDelta[] expected, long expectedVersion)
    {
        CellDelta[] buffer = new CellDelta[expected.Length];
        ObserverConsumeResult result = publication.ConsumeObserver(observer, buffer);
        Equal(ObserverConsumeStatus.Delivered, result.Status, "claim deltas delivered");
        Equal(expectedVersion, result.CursorAfter, "claim deltas version");
        Equal(expected.Length, result.Written, "claim delta count");
        HashSet<CellDelta> actual = new();
        for (int i = 0; i < result.Written; i++)
        {
            actual.Add(buffer[i]);
        }
        foreach (CellDelta delta in expected)
        {
            Check(actual.Contains(delta), "claim delta missing");
        }
    }

    private static void Run(string name, Action test)
    {
        try
        {
            test();
            Console.WriteLine($"[PASS] {name}");
        }
        catch (Exception error)
        {
            failures++;
            Console.WriteLine($"[FAIL] {name}: {error.Message}");
        }
    }

    private static void Check(bool condition, string message)
    {
        checks++;
        if (!condition)
        {
            throw new InvalidOperationException(message);
        }
    }

    private static void Equal<T>(T expected, T actual, string name)
    {
        checks++;
        if (!EqualityComparer<T>.Default.Equals(expected, actual))
        {
            throw new InvalidOperationException($"{name}: expected {expected}, actual {actual}");
        }
    }

    private static T ExpectThrow<T>(Action action, string name) where T : Exception
    {
        try
        {
            action();
        }
        catch (T error)
        {
            checks++;
            return error;
        }
        throw new InvalidOperationException($"{name}: expected {typeof(T).Name}");
    }

    private static EntityHandle Entity(int slot, long generation)
    {
        return new EntityHandle(owner, slot, generation);
    }

    private static ObserverHandle Observer(int slot, long generation)
    {
        return new ObserverHandle(owner, slot, generation);
    }

    private static CellKey Cell(IndexLayer layer, int x, int z)
    {
        return new CellKey(layer, x, z);
    }

    private static CellDelta Add(EntityHandle entity, CellKey cell)
    {
        return new CellDelta(entity, cell, true);
    }

    private static CellDelta Remove(EntityHandle entity, CellKey cell)
    {
        return new CellDelta(entity, cell, false);
    }

    private static List<EntityHandle> ReadCell(SpatialPublication publication, CellKey cell)
    {
        EntityHandle[] buffer = new EntityHandle[16];
        ReadCount read = publication.ReadCell(cell, buffer);
        Equal(ReadStatus.Complete, read.Status, "read complete");
        Equal(publication.PublishedVersion, read.Version, "read sees published version");
        Equal(read.Required, read.Written, "read fully written");
        List<EntityHandle> members = new();
        for (int i = 0; i < read.Written; i++)
        {
            members.Add(buffer[i]);
        }
        return members;
    }

    private static void CellHas(SpatialPublication publication, CellKey cell, params EntityHandle[] expected)
    {
        List<EntityHandle> actual = ReadCell(publication, cell);
        Equal(expected.Length, actual.Count, $"cell {cell.Layer}({cell.X},{cell.Z}) count");
        foreach (EntityHandle entity in expected)
        {
            Check(actual.Contains(entity), $"cell {cell.Layer}({cell.X},{cell.Z}) missing {entity}");
        }
    }

    private static void CellEmpty(SpatialPublication publication, CellKey cell)
    {
        CellHas(publication, cell);
    }

    /// <summary>带读写观测钩子的假成员后端；记录每次写前回调并可在其中挂起查询或注入失败。</summary>
    private sealed class HookedStore : ICellMembershipStore
    {
        private readonly Dictionary<CellKey, HashSet<EntityHandle>> buckets = new();

        public HookedStore(string label)
        {
            Label = label;
        }

        public string Label { get; }

        public Action<HookedStore, CellKey, EntityHandle, bool>? BeforeMutation { get; set; }

        public Action<HookedStore, CellKey>? OnRead { get; set; }

        public int Mutations { get; private set; }

        public void Add(CellKey cell, EntityHandle entity)
        {
            BeforeMutation?.Invoke(this, cell, entity, true);
            Mutations++;
            if (!buckets.TryGetValue(cell, out HashSet<EntityHandle>? members))
            {
                members = new HashSet<EntityHandle>();
                buckets.Add(cell, members);
            }
            members.Add(entity);
        }

        public void Remove(CellKey cell, EntityHandle entity)
        {
            BeforeMutation?.Invoke(this, cell, entity, false);
            Mutations++;
            if (buckets.TryGetValue(cell, out HashSet<EntityHandle>? members))
            {
                members.Remove(entity);
                if (members.Count == 0)
                {
                    buckets.Remove(cell);
                }
            }
        }

        public bool Contains(CellKey cell, EntityHandle entity)
        {
            OnRead?.Invoke(this, cell);
            return buckets.TryGetValue(cell, out HashSet<EntityHandle>? members) && members.Contains(entity);
        }

        public int Count(CellKey cell)
        {
            OnRead?.Invoke(this, cell);
            return buckets.TryGetValue(cell, out HashSet<EntityHandle>? members) ? members.Count : 0;
        }

        public int CopyMembers(CellKey cell, Span<EntityHandle> destination)
        {
            OnRead?.Invoke(this, cell);
            if (!buckets.TryGetValue(cell, out HashSet<EntityHandle>? members))
            {
                return 0;
            }
            int written = 0;
            foreach (EntityHandle entity in members)
            {
                if (written >= destination.Length)
                {
                    break;
                }
                destination[written++] = entity;
            }
            return written;
        }

        public void ResetMutations()
        {
            Mutations = 0;
        }
    }
}
