using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using WorldSpatial.V1.Contracts;
using WorldSpatial.V1.ObserverChanges;
using WorldSpatial.V1.ObserverSubscriptions;
using WorldSpatial.V1.Ports;

namespace Independent.A14;

/// <summary>A14 非作者独立黑盒验收：独立集合真值、读取计数、首订/发布顺序、O02 同拍换带与成员变化、重建/陈旧/隔离/回调重入及可撤故障负控。</summary>
internal static partial class Program
{
    private static int negativeControls;
    private static int negativeFailures;

    private static int Main()
    {
        CheckLog log = new(true);
        try
        {
            RunFirstSubscriptionAndSameFrame(log);
            RunStaticCameraAndIdempotence(log);
            RunSubscriptionAndBandSwitch(log);
            RunMissedVersionAndStale(log);
            RunIsolationGenerationsAndInvalid(log);
            RunCallbackAndReentrancy(log);
            RunApplyVersionCombined(log);
            RunApplyVersionAtomicAndReentry(log);
            RunNegativeControls();
        }
        catch (Exception error)
        {
            log.Expect(false, "unhandled.exception");
            Console.Error.WriteLine(error.ToString());
        }
        Console.WriteLine(JsonSerializer.Serialize(new
        {
            kind = "result",
            suite = "A14",
            checks = log.Checks,
            failures = log.Failures,
            firstError = log.FirstError,
            negativeControls,
            negativeFailures,
            result = log.Failures == 0 && negativeFailures == 0 ? "PASS" : "FAIL"
        }));
        return log.Failures == 0 && negativeFailures == 0 ? 0 : 3;
    }

    private static CellKey C(int x, int z = 0)
    {
        return new CellKey(IndexLayer.Coarse, x, z);
    }

    private static EntityHandle E(WorldSession world, int slot, long generation = 1)
    {
        return new EntityHandle(world, slot, generation);
    }

    private static ObserverHandle O(WorldSession world, int slot, long generation = 1)
    {
        return new ObserverHandle(world, slot, generation);
    }

    private static SubscriptionCellSet MakeCells(IEnumerable<CellKey> visible, IEnumerable<CellKey> preload)
    {
        return SubscriptionCellResolver.ResolveKnownSets(visible.ToArray(), preload.ToArray());
    }

    private static CellMemberDelta[] ToProduct(IReadOnlyList<TruthDelta> deltas)
    {
        CellMemberDelta[] result = new CellMemberDelta[deltas.Count];
        for (int i = 0; i < deltas.Count; i++)
        {
            TruthDelta delta = deltas[i];
            result[i] = new CellMemberDelta(delta.Cell, delta.Added, delta.Removed);
        }
        return result;
    }

    private static List<FlowBatch> BatchesFor(Subject subject, ObserverHandle observer)
    {
        List<FlowBatch> result = new();
        foreach (FlowBatch batch in subject.Batches)
        {
            if (batch.Observer == observer)
            {
                result.Add(batch);
            }
        }
        return result;
    }

    private static void ExpectReads(Subject subject, ReadMark mark, CellKey[] expectedCells, CheckLog log, string prefix)
    {
        IReadOnlyList<CellKey> actual = subject.Source.ReadsSince(mark.SourceIndex);
        log.Expect(subject.SnapshotCellReads - mark.SnapshotReads == actual.Count, prefix + ".reads.counter");
        Dictionary<CellKey, int> expected = new();
        foreach (CellKey cell in expectedCells)
        {
            expected.TryGetValue(cell, out int count);
            expected[cell] = count + 1;
        }
        Dictionary<CellKey, int> observed = new();
        foreach (CellKey cell in actual)
        {
            observed.TryGetValue(cell, out int count);
            observed[cell] = count + 1;
        }
        bool equal = expected.Count == observed.Count;
        if (equal)
        {
            foreach (KeyValuePair<CellKey, int> pair in expected)
            {
                if (!observed.TryGetValue(pair.Key, out int count) || count != pair.Value)
                {
                    equal = false;
                    break;
                }
            }
        }
        log.Expect(equal, prefix + ".reads.exact");
    }

    private static void ExpectNoSnapshotReads(Subject subject, ReadMark mark, CheckLog log, string prefix)
    {
        ExpectReads(subject, mark, Array.Empty<CellKey>(), log, prefix);
    }

    private static HashSet<(CellKey Cell, EntityHandle Entity, MemberBand Band, bool Added)> NetChanges(
        HashSet<Relation> before,
        HashSet<Relation> after)
    {
        HashSet<(CellKey Cell, EntityHandle Entity, MemberBand Band, bool Added)> result = new();
        foreach (Relation relation in before)
        {
            if (!after.Contains(relation))
            {
                result.Add((relation.Cell, relation.Entity, relation.Band, false));
            }
        }
        foreach (Relation relation in after)
        {
            if (!before.Contains(relation))
            {
                result.Add((relation.Cell, relation.Entity, relation.Band, true));
            }
        }
        return result;
    }

    private static void ExpectSingleBatch(
        Subject subject,
        ObserverHandle observer,
        HashSet<Relation> accumulator,
        HashSet<Relation> newExpected,
        long expectedVersion,
        MemberFlowKind expectedKind,
        CheckLog log,
        string prefix)
    {
        List<FlowBatch> batches = BatchesFor(subject, observer);
        log.Expect(batches.Count == 1, prefix + ".batch.count");
        if (batches.Count != 1)
        {
            return;
        }
        FlowBatch batch = batches[0];
        log.Expect(batch.Version == expectedVersion, prefix + ".batch.version");
        log.Expect(batch.Kind == expectedKind, prefix + ".batch.kind");
        HashSet<Relation> before = new(accumulator);
        HashSet<(CellKey Cell, EntityHandle Entity, MemberBand Band, bool Added)> unique = new();
        bool allUnique = true;
        foreach (ObserverMemberChange change in batch.Changes)
        {
            var key = (change.Cell, change.Entity, change.Band, change.Added);
            if (!unique.Add(key))
            {
                allUnique = false;
            }
            Relation relation = new(change.Cell, change.Entity, change.Band);
            if (change.Added)
            {
                if (!accumulator.Add(relation))
                {
                    log.Expect(false, prefix + ".duplicateAdd");
                }
            }
            else
            {
                if (!accumulator.Remove(relation))
                {
                    log.Expect(false, prefix + ".missingRemove");
                }
            }
        }
        log.Expect(allUnique, prefix + ".batch.unique");
        HashSet<(CellKey Cell, EntityHandle Entity, MemberBand Band, bool Added)> expectedSet = NetChanges(before, newExpected);
        log.Expect(unique.SetEquals(expectedSet), prefix + ".batch.net");
        log.Expect(accumulator.SetEquals(newExpected), prefix + ".accumulator.matches");
    }

    private static void ExpectNoBatch(
        Subject subject,
        ObserverHandle observer,
        HashSet<Relation> accumulator,
        HashSet<Relation> currentExpected,
        CheckLog log,
        string prefix)
    {
        List<FlowBatch> batches = BatchesFor(subject, observer);
        log.Expect(batches.Count == 0, prefix + ".noBatch");
        log.Expect(accumulator.SetEquals(currentExpected), prefix + ".accumulator.matches");
    }

    private static void CheckLocalState(
        Subject subject,
        ObserverHandle observer,
        long expectedVersion,
        HashSet<Relation> expectedRelations,
        CheckLog log,
        string prefix)
    {
        bool found = subject.TryGetLocalState(observer, out ObserverLocalSnapshot? snapshot);
        log.Expect(found && snapshot is not null, prefix + ".state.present");
        if (!found || snapshot is null)
        {
            return;
        }
        log.Expect(snapshot.Version == expectedVersion, prefix + ".state.version");
        HashSet<Relation> relations = new();
        bool unique = true;
        foreach (LocalMemberRelation member in snapshot.Members)
        {
            if (!relations.Add(new Relation(member.Cell, member.Entity, member.Band)))
            {
                unique = false;
            }
        }
        log.Expect(unique, prefix + ".state.unique");
        log.Expect(relations.SetEquals(expectedRelations), prefix + ".state.relations");
    }

    private static ObserverTruth Register(
        Subject subject,
        WorldTruth world,
        ObserverHandle observer,
        CellKey[] visible,
        CellKey[] preload,
        CheckLog log,
        string prefix)
    {
        subject.ClearBatches();
        ReadMark mark = new(subject);
        MemberDispatchStatus status = subject.RegisterObserver(observer, world.Version, MakeCells(visible, preload));
        log.Expect(status == MemberDispatchStatus.Applied, prefix + ".status");
        ExpectReads(subject, mark, visible.Concat(preload).ToArray(), log, prefix);
        HashSet<Relation> expected = world.Relations(visible, preload);
        ObserverTruth truth = new(world.Version, visible, preload);
        if (expected.Count == 0)
        {
            ExpectNoBatch(subject, observer, truth.Accumulator, expected, log, prefix);
        }
        else
        {
            ExpectSingleBatch(subject, observer, truth.Accumulator, expected, world.Version, MemberFlowKind.Snapshot, log, prefix);
        }
        CheckLocalState(subject, observer, world.Version, expected, log, prefix);
        return truth;
    }

    private static void RunFirstSubscriptionAndSameFrame(CheckLog log)
    {
        string prefix = "first";
        WorldSession world = new(14, 101);
        WorldTruth truth = new(world, 1);
        CellKey c1 = C(1);
        CellKey c2 = C(2);
        CellKey c3 = C(3);
        CellKey c4 = C(4);
        CellKey c5 = C(-2, -3);
        EntityHandle e1 = E(world, 1);
        EntityHandle e2 = E(world, 2);
        EntityHandle e3 = E(world, 3);
        EntityHandle e4 = E(world, 4);
        EntityHandle e9 = E(world, 9);
        truth.SetCell(c1, e1, e2);
        truth.SetCell(c2, e2);
        truth.SetCell(c3, e3);
        truth.SetCell(c4);
        truth.SetCell(c5, e1);
        CountingSnapshotSource source = new();
        truth.LoadInto(source);
        Subject subject = new(world, source, 1);
        ObserverHandle a = O(world, 1);
        ObserverHandle b = O(world, 2);
        ObserverTruth truthA = Register(subject, truth, a, new[] { c1 }, new[] { c2 }, log, prefix + ".a");
        ObserverTruth truthB = Register(subject, truth, b, new[] { c3 }, new[] { c5 }, log, prefix + ".b");
        CheckLocalState(subject, a, 1, truth.Relations(truthA.Visible, truthA.Preload), log, prefix + ".a.afterB");

        subject.ClearBatches();
        ReadMark mark = new(subject);
        MemberDispatchStatus repeat = subject.RegisterObserver(a, 1, MakeCells(new[] { c1 }, new[] { c2 }));
        log.Expect(repeat == MemberDispatchStatus.Unchanged, prefix + ".repeat.status");
        ExpectNoSnapshotReads(subject, mark, log, prefix + ".repeat");
        ExpectNoBatch(subject, a, truthA.Accumulator, truth.Relations(truthA.Visible, truthA.Preload), log, prefix + ".repeat");
        CheckLocalState(subject, a, 1, truth.Relations(truthA.Visible, truthA.Preload), log, prefix + ".repeat");

        subject.ClearBatches();
        mark = new(subject);
        MemberDispatchStatus conflict = subject.RegisterObserver(a, 1, MakeCells(new[] { c3 }, Array.Empty<CellKey>()));
        log.Expect(conflict == MemberDispatchStatus.Conflict, prefix + ".conflict.status");
        ExpectNoSnapshotReads(subject, mark, log, prefix + ".conflict");
        ExpectNoBatch(subject, a, truthA.Accumulator, truth.Relations(truthA.Visible, truthA.Preload), log, prefix + ".conflict");
        CheckLocalState(subject, a, 1, truth.Relations(truthA.Visible, truthA.Preload), log, prefix + ".conflict");

        subject.ClearBatches();
        mark = new(subject);
        ObserverHandle foreign = new(new WorldSession(99, 1), 0, 1);
        log.Expect(subject.RegisterObserver(foreign, 1, MakeCells(new[] { c1 }, Array.Empty<CellKey>())) == MemberDispatchStatus.InvalidObserver, prefix + ".invalid.foreign");
        log.Expect(subject.RegisterObserver(new ObserverHandle(world, -1, 1), 1, MakeCells(new[] { c1 }, Array.Empty<CellKey>())) == MemberDispatchStatus.InvalidObserver, prefix + ".invalid.slot");
        log.Expect(subject.RegisterObserver(new ObserverHandle(world, 5, 0), 1, MakeCells(new[] { c1 }, Array.Empty<CellKey>())) == MemberDispatchStatus.InvalidObserver, prefix + ".invalid.generation");
        log.Expect(subject.RegisterObserver(O(world, 7), 0, MakeCells(new[] { c1 }, Array.Empty<CellKey>())) == MemberDispatchStatus.VersionMismatch, prefix + ".invalid.version");
        log.Expect(subject.RegisterObserver(O(world, 8), 1, null!) == MemberDispatchStatus.InvalidInput, prefix + ".invalid.nullCells");
        ExpectNoSnapshotReads(subject, mark, log, prefix + ".invalid");
        log.Expect(subject.Batches.Count == 0, prefix + ".invalid.noBatch");

        TruthDelta[] deltaV2 =
        {
            new TruthDelta(c1, new[] { e4 }, new[] { e1 }),
            new TruthDelta(c2, Array.Empty<EntityHandle>(), new[] { e2 })
        };
        truth.Advance(2, deltaV2);
        truth.LoadInto(source);
        HashSet<Relation> newA = truth.Relations(truthA.Visible, truthA.Preload);
        HashSet<Relation> newB = truth.Relations(truthB.Visible, truthB.Preload);
        subject.ClearBatches();
        mark = new(subject);
        log.Expect(subject.PublishVersion(2, ToProduct(deltaV2)) == MemberDispatchStatus.Applied, prefix + ".publish.status");
        ExpectNoSnapshotReads(subject, mark, log, prefix + ".publish");
        ExpectSingleBatch(subject, a, truthA.Accumulator, newA, 2, MemberFlowKind.Delta, log, prefix + ".publish.a");
        ExpectNoBatch(subject, b, truthB.Accumulator, newB, log, prefix + ".publish.b");
        log.Expect(subject.Batches.Count == 1, prefix + ".publish.onlyA");
        CheckLocalState(subject, a, 2, newA, log, prefix + ".publish.a");
        CheckLocalState(subject, b, 2, newB, log, prefix + ".publish.b");
        truthA.Version = 2;
        truthB.Version = 2;

        subject.ClearBatches();
        mark = new(subject);
        ObserverHandle n = O(world, 3);
        log.Expect(subject.RegisterObserver(n, 2, MakeCells(new[] { c1 }, new[] { c4 })) == MemberDispatchStatus.Applied, prefix + ".newAfterPublish.status");
        ExpectReads(subject, mark, new[] { c1, c4 }, log, prefix + ".newAfterPublish");
        ObserverTruth truthN = new(2, new[] { c1 }, new[] { c4 });
        HashSet<Relation> relationsN = truth.Relations(truthN.Visible, truthN.Preload);
        ExpectSingleBatch(subject, n, truthN.Accumulator, relationsN, 2, MemberFlowKind.Snapshot, log, prefix + ".newAfterPublish");
        CheckLocalState(subject, n, 2, relationsN, log, prefix + ".newAfterPublish");

        subject.ClearBatches();
        mark = new(subject);
        log.Expect(subject.PublishVersion(2, ToProduct(deltaV2)) == MemberDispatchStatus.Unchanged, prefix + ".replay.status");
        ExpectNoSnapshotReads(subject, mark, log, prefix + ".replay");
        log.Expect(subject.Batches.Count == 0, prefix + ".replay.noBatch");
        CheckLocalState(subject, a, 2, newA, log, prefix + ".replay.a");
        CheckLocalState(subject, b, 2, newB, log, prefix + ".replay.b");
        CheckLocalState(subject, n, 2, relationsN, log, prefix + ".replay.n");
        log.Expect(subject.PublishVersion(1, ToProduct(deltaV2)) == MemberDispatchStatus.Unchanged, prefix + ".older.status");

        WorldSession world2 = new(14, 102);
        WorldTruth truth2 = new(world2, 1);
        CellKey p1 = C(1);
        CellKey p2 = C(2);
        EntityHandle q1 = E(world2, 1);
        EntityHandle q2 = E(world2, 2);
        EntityHandle q3 = E(world2, 3);
        truth2.SetCell(p1, q1);
        truth2.SetCell(p2, q2);
        CountingSnapshotSource source2 = new();
        truth2.LoadInto(source2);
        Subject subject2 = new(world2, source2, 1);
        ObserverHandle a2 = O(world2, 1);
        ObserverHandle n2 = O(world2, 2);
        ObserverTruth truthA2 = Register(subject2, truth2, a2, new[] { p1 }, Array.Empty<CellKey>(), log, prefix + ".pre.a2");
        TruthDelta[] delta2 =
        {
            new TruthDelta(p1, new[] { q3 }, Array.Empty<EntityHandle>()),
            new TruthDelta(p2, new[] { q3 }, Array.Empty<EntityHandle>())
        };
        truth2.Advance(2, delta2);
        truth2.LoadInto(source2);
        subject2.ClearBatches();
        mark = new(subject2);
        log.Expect(subject2.RegisterObserver(n2, 2, MakeCells(new[] { p1 }, new[] { p2 })) == MemberDispatchStatus.Applied, prefix + ".pre.register");
        ExpectReads(subject2, mark, new[] { p1, p2 }, log, prefix + ".pre.register");
        ObserverTruth truthN2 = new(2, new[] { p1 }, new[] { p2 });
        HashSet<Relation> relationsN2 = truth2.Relations(truthN2.Visible, truthN2.Preload);
        ExpectSingleBatch(subject2, n2, truthN2.Accumulator, relationsN2, 2, MemberFlowKind.Snapshot, log, prefix + ".pre.register");
        CheckLocalState(subject2, n2, 2, relationsN2, log, prefix + ".pre.register");
        subject2.ClearBatches();
        mark = new(subject2);
        log.Expect(subject2.PublishVersion(2, ToProduct(delta2)) == MemberDispatchStatus.Applied, prefix + ".pre.publish.status");
        ExpectNoSnapshotReads(subject2, mark, log, prefix + ".pre.publish");
        HashSet<Relation> newA2 = truth2.Relations(truthA2.Visible, truthA2.Preload);
        ExpectSingleBatch(subject2, a2, truthA2.Accumulator, newA2, 2, MemberFlowKind.Delta, log, prefix + ".pre.publish.a2");
        ExpectNoBatch(subject2, n2, truthN2.Accumulator, relationsN2, log, prefix + ".pre.publish.n2");
        CheckLocalState(subject2, n2, 2, relationsN2, log, prefix + ".pre.publish.n2");
        log.Expect(subject2.Batches.Count == 1, prefix + ".pre.onlyA2");
    }

    private static void RunStaticCameraAndIdempotence(CheckLog log)
    {
        string prefix = "static";
        WorldSession world = new(14, 103);
        WorldTruth truth = new(world, 1);
        CellKey c7 = C(7);
        CellKey c8 = C(8);
        CellKey cNeg = C(-2, -1);
        EntityHandle e1 = E(world, 1);
        EntityHandle e2 = E(world, 2);
        EntityHandle e3 = E(world, 3);
        EntityHandle e4 = E(world, 4);
        EntityHandle e9 = E(world, 9);
        EntityHandle e5 = E(world, 5);
        truth.SetCell(c7, e1, e2, e3);
        truth.SetCell(c8, e9);
        truth.SetCell(cNeg, e5);
        CountingSnapshotSource source = new();
        truth.LoadInto(source);
        Subject subject = new(world, source, 1);
        ObserverHandle a = O(world, 1);
        ObserverHandle b = O(world, 2);
        ObserverHandle c = O(world, 3);
        ObserverTruth truthA = Register(subject, truth, a, new[] { c7 }, Array.Empty<CellKey>(), log, prefix + ".a");
        ObserverTruth truthB = Register(subject, truth, b, Array.Empty<CellKey>(), new[] { c7 }, log, prefix + ".b");
        ObserverTruth truthC = Register(subject, truth, c, new[] { c8 }, Array.Empty<CellKey>(), log, prefix + ".c");

        TruthDelta[] v2 = { new TruthDelta(c7, new[] { e4 }, new[] { e1 }) };
        truth.Advance(2, v2);
        truth.LoadInto(source);
        subject.ClearBatches();
        ReadMark mark = new(subject);
        log.Expect(subject.PublishVersion(2, ToProduct(v2)) == MemberDispatchStatus.Applied, prefix + ".move.status");
        ExpectNoSnapshotReads(subject, mark, log, prefix + ".move");
        HashSet<Relation> newA = truth.Relations(truthA.Visible, truthA.Preload);
        HashSet<Relation> newB = truth.Relations(truthB.Visible, truthB.Preload);
        ExpectSingleBatch(subject, a, truthA.Accumulator, newA, 2, MemberFlowKind.Delta, log, prefix + ".move.a");
        ExpectSingleBatch(subject, b, truthB.Accumulator, newB, 2, MemberFlowKind.Delta, log, prefix + ".move.b");
        ExpectNoBatch(subject, c, truthC.Accumulator, truth.Relations(truthC.Visible, truthC.Preload), log, prefix + ".move.c");
        log.Expect(subject.Batches.Count == 2, prefix + ".move.onlyAB");
        CheckLocalState(subject, a, 2, newA, log, prefix + ".move.a");
        CheckLocalState(subject, b, 2, newB, log, prefix + ".move.b");
        CheckLocalState(subject, c, 2, truth.Relations(truthC.Visible, truthC.Preload), log, prefix + ".move.c");
        truthA.Version = 2;
        truthB.Version = 2;
        truthC.Version = 2;

        EntityHandle e7 = E(world, 7);
        TruthDelta[] cancel1 =
        {
            new TruthDelta(c7, new[] { e7 }, Array.Empty<EntityHandle>()),
            new TruthDelta(c7, Array.Empty<EntityHandle>(), new[] { e7 })
        };
        truth.Advance(3, cancel1);
        truth.LoadInto(source);
        subject.ClearBatches();
        mark = new(subject);
        log.Expect(subject.PublishVersion(3, ToProduct(cancel1)) == MemberDispatchStatus.Applied, prefix + ".cancel.status");
        ExpectNoSnapshotReads(subject, mark, log, prefix + ".cancel");
        log.Expect(subject.Batches.Count == 0, prefix + ".cancel.noBatch");
        ExpectNoBatch(subject, a, truthA.Accumulator, truth.Relations(truthA.Visible, truthA.Preload), log, prefix + ".cancel.a");
        ExpectNoBatch(subject, b, truthB.Accumulator, truth.Relations(truthB.Visible, truthB.Preload), log, prefix + ".cancel.b");
        truthA.Version = 3;
        truthB.Version = 3;
        truthC.Version = 3;

        EntityHandle e8 = E(world, 8);
        TruthDelta[] cancel2 = { new TruthDelta(c7, new[] { e8 }, new[] { e8 }) };
        truth.Advance(4, cancel2);
        truth.LoadInto(source);
        subject.ClearBatches();
        log.Expect(subject.PublishVersion(4, ToProduct(cancel2)) == MemberDispatchStatus.Applied, prefix + ".selfCancel.status");
        log.Expect(subject.Batches.Count == 0, prefix + ".selfCancel.noBatch");
        truthA.Version = 4;
        truthB.Version = 4;
        truthC.Version = 4;

        EntityHandle e10 = E(world, 10);
        TruthDelta[] duplicateAdd = { new TruthDelta(c7, new[] { e10, e10 }, Array.Empty<EntityHandle>()) };
        truth.Advance(5, duplicateAdd);
        truth.LoadInto(source);
        subject.ClearBatches();
        log.Expect(subject.PublishVersion(5, ToProduct(duplicateAdd)) == MemberDispatchStatus.Applied, prefix + ".dupAdd.status");
        HashSet<Relation> dupNewA = truth.Relations(truthA.Visible, truthA.Preload);
        HashSet<Relation> dupNewB = truth.Relations(truthB.Visible, truthB.Preload);
        ExpectSingleBatch(subject, a, truthA.Accumulator, dupNewA, 5, MemberFlowKind.Delta, log, prefix + ".dupAdd.a");
        ExpectSingleBatch(subject, b, truthB.Accumulator, dupNewB, 5, MemberFlowKind.Delta, log, prefix + ".dupAdd.b");
        truthA.Version = 5;
        truthB.Version = 5;
        truthC.Version = 5;

        TruthDelta[] duplicateRemove = { new TruthDelta(c7, Array.Empty<EntityHandle>(), new[] { e2, e2 }) };
        truth.Advance(6, duplicateRemove);
        truth.LoadInto(source);
        subject.ClearBatches();
        log.Expect(subject.PublishVersion(6, ToProduct(duplicateRemove)) == MemberDispatchStatus.Applied, prefix + ".dupRemove.status");
        ExpectSingleBatch(subject, a, truthA.Accumulator, truth.Relations(truthA.Visible, truthA.Preload), 6, MemberFlowKind.Delta, log, prefix + ".dupRemove.a");
        ExpectSingleBatch(subject, b, truthB.Accumulator, truth.Relations(truthB.Visible, truthB.Preload), 6, MemberFlowKind.Delta, log, prefix + ".dupRemove.b");
        truthA.Version = 6;
        truthB.Version = 6;
        truthC.Version = 6;

        truth.Advance(7, Array.Empty<TruthDelta>());
        truth.LoadInto(source);
        subject.ClearBatches();
        mark = new(subject);
        log.Expect(subject.PublishVersion(7, Array.Empty<CellMemberDelta>()) == MemberDispatchStatus.Applied, prefix + ".empty.status");
        ExpectNoSnapshotReads(subject, mark, log, prefix + ".empty");
        log.Expect(subject.Batches.Count == 0, prefix + ".empty.noBatch");
        CheckLocalState(subject, a, 7, truth.Relations(truthA.Visible, truthA.Preload), log, prefix + ".empty.a");
        CheckLocalState(subject, b, 7, truth.Relations(truthB.Visible, truthB.Preload), log, prefix + ".empty.b");
        CheckLocalState(subject, c, 7, truth.Relations(truthC.Visible, truthC.Preload), log, prefix + ".empty.c");
        truthA.Version = 7;
        truthB.Version = 7;
        truthC.Version = 7;

        subject.ClearBatches();
        mark = new(subject);
        log.Expect(subject.PublishVersion(6, ToProduct(v2)) == MemberDispatchStatus.Unchanged, prefix + ".older.status");
        log.Expect(subject.PublishVersion(7, ToProduct(v2)) == MemberDispatchStatus.Unchanged, prefix + ".same.status");
        ExpectNoSnapshotReads(subject, mark, log, prefix + ".replay");
        log.Expect(subject.Batches.Count == 0, prefix + ".replay.noBatch");

        EntityHandle foreign = new(new WorldSession(99, 1), 1, 1);
        EntityHandle negativeSlot = new(world, -1, 1);
        EntityHandle zeroGeneration = new(world, 1, 0);
        CellMemberDelta[] invalidCases1 = { new CellMemberDelta(c7, new[] { e1 }, Array.Empty<EntityHandle>()), new CellMemberDelta(c8, new[] { foreign }, Array.Empty<EntityHandle>()) };
        CellMemberDelta[] invalidCases2 = { new CellMemberDelta(c7, new[] { negativeSlot }, Array.Empty<EntityHandle>()) };
        CellMemberDelta[] invalidCases3 = { new CellMemberDelta(c7, new[] { zeroGeneration }, Array.Empty<EntityHandle>()) };
        CellMemberDelta[] invalidCases4 = { null! };
        foreach (CellMemberDelta[] invalidDeltas in new[] { invalidCases1, invalidCases2, invalidCases3, invalidCases4 })
        {
            subject.ClearBatches();
            mark = new(subject);
            long lastVersion = subject.LastPublishedVersion;
            long rebuilds = subject.LocalRebuilds;
            log.Expect(subject.PublishVersion(8, invalidDeltas) == MemberDispatchStatus.InvalidInput, prefix + ".invalid.status");
            log.Expect(subject.LastPublishedVersion == lastVersion && subject.LocalRebuilds == rebuilds, prefix + ".invalid.unchangedVersion");
            ExpectNoSnapshotReads(subject, mark, log, prefix + ".invalid");
            log.Expect(subject.Batches.Count == 0, prefix + ".invalid.noBatch");
            CheckLocalState(subject, a, 7, truth.Relations(truthA.Visible, truthA.Preload), log, prefix + ".invalid.a");
        }
        log.Expect(subject.PublishVersion(-1, Array.Empty<CellMemberDelta>()) == MemberDispatchStatus.InvalidInput, prefix + ".invalid.negativeVersion");
    }

    private static SubscriptionDiff MakeDiff(
        WorldSession world,
        IEnumerable<CellKey> beforeVisible,
        IEnumerable<CellKey> beforePreload,
        IEnumerable<CellKey> afterVisible,
        IEnumerable<CellKey> afterPreload)
    {
        ObserverSubscriptionRegistry registry = new(world, 8, new EmptyCellMemberSource(), ignored => false);
        ObserverHandle handle = registry.RegisterObserver(beforeVisible.ToArray(), beforePreload.ToArray());
        SubscriptionUpdateResult result = registry.UpdateObserver(handle, afterVisible.ToArray(), afterPreload.ToArray());
        if (!result.Succeeded)
        {
            throw new InvalidOperationException("A13 diff fixture failed");
        }
        return result.Diff;
    }

    private static void RunSubscriptionAndBandSwitch(CheckLog log)
    {
        string prefix = "o02";
        WorldSession world = new(14, 104);
        WorldTruth truth = new(world, 1);
        CellKey c1 = C(1);
        CellKey c2 = C(2);
        CellKey c3 = C(3);
        CellKey c4 = C(4);
        CellKey c5 = C(5);
        CellKey c7 = C(7);
        CellKey c8 = C(8);
        CellKey c9 = C(9);
        EntityHandle e1 = E(world, 1);
        EntityHandle e2 = E(world, 2);
        EntityHandle e3 = E(world, 3);
        EntityHandle e4 = E(world, 4);
        EntityHandle e5 = E(world, 5);
        EntityHandle e6 = E(world, 6);
        EntityHandle e7 = E(world, 7);
        EntityHandle e8 = E(world, 8);
        EntityHandle e9 = E(world, 9);
        EntityHandle e10 = E(world, 10);
        truth.SetCell(c1, e1);
        truth.SetCell(c2, e1, e2);
        truth.SetCell(c3, e3);
        truth.SetCell(c4, e4, e6);
        truth.SetCell(c5, e5);
        truth.SetCell(c9, e9);
        truth.SetCell(c7);
        truth.SetCell(c8);
        CountingSnapshotSource source = new();
        truth.LoadInto(source);
        Subject subject = new(world, source, 1);
        ObserverHandle a = O(world, 1);
        ObserverTruth truthA = Register(subject, truth, a, new[] { c1, c2, c3 }, new[] { c5 }, log, prefix + ".init");

        subject.ClearBatches();
        ReadMark mark = new(subject);
        MemberDispatchStatus same = subject.UpdateSubscription(a, 1, MakeCells(new[] { c1, c2, c3 }, new[] { c5 }), null);
        log.Expect(same == MemberDispatchStatus.Unchanged, prefix + ".same.status");
        ExpectNoSnapshotReads(subject, mark, log, prefix + ".same");
        ExpectNoBatch(subject, a, truthA.Accumulator, truth.Relations(truthA.Visible, truthA.Preload), log, prefix + ".same");

        subject.ClearBatches();
        mark = new(subject);
        MemberDispatchStatus older = subject.UpdateSubscription(a, 0, MakeCells(new[] { c1, c2, c3 }, new[] { c5 }), null);
        log.Expect(older == MemberDispatchStatus.VersionMismatch, prefix + ".older.status");
        ExpectNoSnapshotReads(subject, mark, log, prefix + ".older");
        ExpectNoBatch(subject, a, truthA.Accumulator, truth.Relations(truthA.Visible, truthA.Preload), log, prefix + ".older");

        subject.ClearBatches();
        mark = new(subject);
        MemberDispatchStatus mismatch = subject.UpdateSubscription(a, 1, MakeCells(new[] { c2, c3, c4 }, new[] { c5 }), SubscriptionDiff.Empty);
        log.Expect(mismatch == MemberDispatchStatus.InvalidInput, prefix + ".mismatch.status");
        ExpectNoSnapshotReads(subject, mark, log, prefix + ".mismatch");
        ExpectNoBatch(subject, a, truthA.Accumulator, truth.Relations(truthA.Visible, truthA.Preload), log, prefix + ".mismatch");
        CheckLocalState(subject, a, 1, truth.Relations(truthA.Visible, truthA.Preload), log, prefix + ".mismatch");

        SubscriptionDiff viewDiff = MakeDiff(world,
            new[] { c1, c2, c3 }, new[] { c5 },
            new[] { c2, c3, c4 }, new[] { c5 });
        subject.ClearBatches();
        mark = new(subject);
        log.Expect(subject.UpdateSubscription(a, 1, MakeCells(new[] { c2, c3, c4 }, new[] { c5 }), viewDiff) == MemberDispatchStatus.Applied, prefix + ".view.status");
        ExpectReads(subject, mark, new[] { c4 }, log, prefix + ".view");
        truthA.Visible.Clear();
        truthA.Visible.Add(c2);
        truthA.Visible.Add(c3);
        truthA.Visible.Add(c4);
        HashSet<Relation> viewRelations = truth.Relations(truthA.Visible, truthA.Preload);
        ExpectSingleBatch(subject, a, truthA.Accumulator, viewRelations, 1, MemberFlowKind.Delta, log, prefix + ".view");
        CheckLocalState(subject, a, 1, viewRelations, log, prefix + ".view");
        log.Expect(truthA.Accumulator.Contains(new Relation(c2, e1, MemberBand.Visible)), prefix + ".view.multiCellRetained");

        ObserverHandle quiet = O(world, 2);
        ObserverTruth truthQuiet = Register(subject, truth, quiet, new[] { c8 }, Array.Empty<CellKey>(), log, prefix + ".quiet");
        subject.ClearBatches();
        mark = new(subject);
        log.Expect(subject.UpdateSubscription(quiet, 1, MakeCells(new[] { c7, c8 }, Array.Empty<CellKey>()), null) == MemberDispatchStatus.Applied, prefix + ".quiet.status");
        ExpectReads(subject, mark, new[] { c7 }, log, prefix + ".quiet");
        ExpectNoBatch(subject, quiet, truthQuiet.Accumulator, new HashSet<Relation>(), log, prefix + ".quiet");
        CheckLocalState(subject, quiet, 1, new HashSet<Relation>(), log, prefix + ".quiet");

        TruthDelta[] beatDeltas =
        {
            new TruthDelta(c4, new[] { e7 }, new[] { e4 }),
            new TruthDelta(c5, new[] { e8 }, new[] { e5 }),
            new TruthDelta(c9, new[] { e10 }, new[] { e9 })
        };
        HashSet<Relation> beforeBeat = new(truthA.Accumulator);
        truth.Advance(2, beatDeltas);
        truth.LoadInto(source);
        subject.ClearBatches();
        mark = new(subject);
        log.Expect(subject.PublishVersion(2, ToProduct(beatDeltas)) == MemberDispatchStatus.Applied, prefix + ".beat.publish.status");
        ExpectNoSnapshotReads(subject, mark, log, prefix + ".beat.publish");
        HashSet<Relation> intermediate = truth.Relations(truthA.Visible, truthA.Preload);
        ExpectSingleBatch(subject, a, truthA.Accumulator, intermediate, 2, MemberFlowKind.Delta, log, prefix + ".beat.publish.a");
        log.Expect(subject.Batches.Count == 1, prefix + ".beat.publish.onlyA");
        CheckLocalState(subject, a, 2, intermediate, log, prefix + ".beat.publish");
        truthA.Version = 2;

        SubscriptionDiff switchDiff = MakeDiff(world,
            new[] { c2, c3, c4 }, new[] { c5 },
            new[] { c2, c3 }, new[] { c4, c5 });
        subject.ClearBatches();
        mark = new(subject);
        log.Expect(subject.UpdateSubscription(a, 2, MakeCells(new[] { c2, c3 }, new[] { c4, c5 }), switchDiff) == MemberDispatchStatus.Applied, prefix + ".switch.status");
        ExpectNoSnapshotReads(subject, mark, log, prefix + ".switch");
        truthA.Visible.Clear();
        truthA.Visible.Add(c2);
        truthA.Visible.Add(c3);
        truthA.Preload.Clear();
        truthA.Preload.Add(c4);
        truthA.Preload.Add(c5);
        HashSet<Relation> finalRelations = truth.Relations(truthA.Visible, truthA.Preload);
        ExpectSingleBatch(subject, a, truthA.Accumulator, finalRelations, 2, MemberFlowKind.Delta, log, prefix + ".switch");
        CheckLocalState(subject, a, 2, finalRelations, log, prefix + ".switch");
        log.Expect(subject.Batches.Count == 1, prefix + ".switch.onlyA");
        log.Expect(truthA.Accumulator.SetEquals(finalRelations), prefix + ".beat.cumulativeNoLoss");
        log.Expect(finalRelations.Count == 6 && beforeBeat.Count == 6, prefix + ".beat.relationCount");
        log.Expect(truthA.Accumulator.Contains(new Relation(c4, e6, MemberBand.PreloadOnly)) &&
            truthA.Accumulator.Contains(new Relation(c4, e7, MemberBand.PreloadOnly)) &&
            !truthA.Accumulator.Contains(new Relation(c4, e4, MemberBand.PreloadOnly)), prefix + ".beat.switchMembers");
        log.Expect(subject.LastPublishedVersion == 2, prefix + ".beat.published");

        subject.ClearBatches();
        mark = new(subject);
        log.Expect(subject.PublishVersion(2, ToProduct(beatDeltas)) == MemberDispatchStatus.Unchanged, prefix + ".replay.status");
        log.Expect(subject.UpdateSubscription(a, 2, MakeCells(new[] { c2, c3 }, new[] { c4, c5 }), null) == MemberDispatchStatus.Unchanged, prefix + ".replay.subscription");
        ExpectNoSnapshotReads(subject, mark, log, prefix + ".replay");
        log.Expect(subject.Batches.Count == 0, prefix + ".replay.noBatch");

        SubscriptionDiff reverseDiff = MakeDiff(world,
            new[] { c2, c3 }, new[] { c4, c5 },
            new[] { c2, c3, c4 }, new[] { c5 });
        subject.ClearBatches();
        mark = new(subject);
        log.Expect(subject.UpdateSubscription(a, 2, MakeCells(new[] { c2, c3, c4 }, new[] { c5 }), reverseDiff) == MemberDispatchStatus.Applied, prefix + ".reverse.status");
        ExpectNoSnapshotReads(subject, mark, log, prefix + ".reverse");
        truthA.Visible.Add(c4);
        truthA.Preload.Remove(c4);
        HashSet<Relation> reverseRelations = truth.Relations(truthA.Visible, truthA.Preload);
        ExpectSingleBatch(subject, a, truthA.Accumulator, reverseRelations, 2, MemberFlowKind.Delta, log, prefix + ".reverse");
        CheckLocalState(subject, a, 2, reverseRelations, log, prefix + ".reverse");
    }

    private static void RunMissedVersionAndStale(CheckLog log)
    {
        string prefix = "rebuild";
        WorldSession world = new(14, 105);
        WorldTruth truth = new(world, 5);
        CellKey c1 = C(1);
        CellKey c2 = C(2);
        CellKey c3 = C(3);
        CellKey c4 = C(4);
        EntityHandle e1 = E(world, 1);
        EntityHandle e2 = E(world, 2);
        EntityHandle e3 = E(world, 3);
        EntityHandle e4 = E(world, 4);
        EntityHandle e5 = E(world, 5);
        EntityHandle e6 = E(world, 6);
        EntityHandle e7 = E(world, 7);
        EntityHandle e8 = E(world, 8);
        EntityHandle e9 = E(world, 9);
        EntityHandle e10 = E(world, 10);
        truth.SetCell(c1, e1);
        truth.SetCell(c2, e2);
        truth.SetCell(c3, e3);
        truth.SetCell(c4, e4);
        CountingSnapshotSource source = new();
        truth.LoadInto(source);
        Subject subject = new(world, source, 5);
        ObserverHandle a = O(world, 1);
        ObserverHandle b = O(world, 2);
        ObserverTruth truthA = Register(subject, truth, a, new[] { c1 }, new[] { c2 }, log, prefix + ".a");
        ObserverTruth truthB = Register(subject, truth, b, new[] { c3 }, Array.Empty<CellKey>(), log, prefix + ".b");

        TruthDelta[] step7 =
        {
            new TruthDelta(c1, new[] { e5 }, new[] { e1 }),
            new TruthDelta(c2, new[] { e6 }, Array.Empty<EntityHandle>()),
            new TruthDelta(c4, new[] { e7 }, Array.Empty<EntityHandle>())
        };
        truth.Advance(7, step7);
        truth.LoadInto(source);
        ObserverHandle c = O(world, 3);
        ObserverTruth truthC = Register(subject, truth, c, new[] { c4 }, Array.Empty<CellKey>(), log, prefix + ".c");

        TruthDelta[] step8 =
        {
            new TruthDelta(c1, new[] { e8 }, Array.Empty<EntityHandle>()),
            new TruthDelta(c2, Array.Empty<EntityHandle>(), new[] { e2 }),
            new TruthDelta(c3, new[] { e9 }, new[] { e3 }),
            new TruthDelta(c4, new[] { e10 }, new[] { e7 })
        };
        truth.Advance(8, step8);
        truth.LoadInto(source);
        subject.ClearBatches();
        ReadMark mark = new(subject);
        long rebuildsBefore = subject.LocalRebuilds;
        long batchesBefore = subject.BatchCount;
        log.Expect(subject.PublishVersion(8, ToProduct(step8)) == MemberDispatchStatus.Applied, prefix + ".publish.status");
        Dictionary<CellKey, int> reads = new();
        foreach (CellKey cell in source.ReadsSince(mark.SourceIndex))
        {
            reads.TryGetValue(cell, out int count);
            reads[cell] = count + 1;
        }
        log.Expect(reads.Count == 3 && reads[c1] == 1 && reads[c2] == 1 && reads[c3] == 1, prefix + ".reads.exactSubscribed");
        log.Expect(subject.SnapshotCellReads - mark.SnapshotReads == 3, prefix + ".reads.counter");
        log.Expect(subject.LocalRebuilds == rebuildsBefore + 2, prefix + ".localRebuilds");
        log.Expect(subject.BatchCount == batchesBefore + 3, prefix + ".batchCount");
        ExpectSingleBatch(subject, a, truthA.Accumulator, truth.Relations(truthA.Visible, truthA.Preload), 8, MemberFlowKind.Rebuild, log, prefix + ".a");
        ExpectSingleBatch(subject, b, truthB.Accumulator, truth.Relations(truthB.Visible, truthB.Preload), 8, MemberFlowKind.Rebuild, log, prefix + ".b");
        ExpectSingleBatch(subject, c, truthC.Accumulator, truth.Relations(truthC.Visible, truthC.Preload), 8, MemberFlowKind.Delta, log, prefix + ".c");
        CheckLocalState(subject, a, 8, truth.Relations(truthA.Visible, truthA.Preload), log, prefix + ".a");
        CheckLocalState(subject, b, 8, truth.Relations(truthB.Visible, truthB.Preload), log, prefix + ".b");
        CheckLocalState(subject, c, 8, truth.Relations(truthC.Visible, truthC.Preload), log, prefix + ".c");
        truthA.Version = 8;
        truthB.Version = 8;
        truthC.Version = 8;

        WorldSession worldS = new(14, 106);
        WorldTruth truthS = new(worldS, 5);
        CellKey s1 = C(1);
        CellKey s2 = C(2);
        EntityHandle se1 = E(worldS, 1);
        EntityHandle se2 = E(worldS, 2);
        EntityHandle se5 = E(worldS, 5);
        EntityHandle se6 = E(worldS, 6);
        truthS.SetCell(s1, se1);
        truthS.SetCell(s2, se2);
        CountingSnapshotSource sourceS = new();
        truthS.LoadInto(sourceS);
        Subject subjectS = new(worldS, sourceS, 5);
        ObserverHandle sObs = O(worldS, 1);
        ObserverTruth truthS1 = Register(subjectS, truthS, sObs, new[] { s1 }, new[] { s2 }, log, prefix + ".stale.setup");
        HashSet<Relation> oldRelationsS = truthS.Relations(truthS1.Visible, truthS1.Preload);
        TruthDelta[] staleDeltas =
        {
            new TruthDelta(s1, new[] { se5 }, new[] { se1 }),
            new TruthDelta(s2, new[] { se6 }, Array.Empty<EntityHandle>())
        };
        truthS.Advance(8, staleDeltas);
        subjectS.ClearBatches();
        mark = new(subjectS);
        long staleRebuilds = subjectS.LocalRebuilds;
        long staleBatches = subjectS.BatchCount;
        log.Expect(subjectS.PublishVersion(8, ToProduct(staleDeltas)) == MemberDispatchStatus.SnapshotStale, prefix + ".stale.status");
        ExpectNoSnapshotReads(subjectS, mark, log, prefix + ".stale");
        log.Expect(subjectS.LastPublishedVersion == 5 && subjectS.LocalRebuilds == staleRebuilds && subjectS.BatchCount == staleBatches, prefix + ".stale.unchangedCounters");
        log.Expect(subjectS.Batches.Count == 0, prefix + ".stale.noBatch");
        ExpectNoBatch(subjectS, sObs, truthS1.Accumulator, oldRelationsS, log, prefix + ".stale");
        CheckLocalState(subjectS, sObs, 5, oldRelationsS, log, prefix + ".stale");

        truthS.LoadInto(sourceS);
        subjectS.ClearBatches();
        mark = new(subjectS);
        log.Expect(subjectS.PublishVersion(8, ToProduct(staleDeltas)) == MemberDispatchStatus.Applied, prefix + ".staleRetry.status");
        ExpectReads(subjectS, mark, new[] { s1, s2 }, log, prefix + ".staleRetry");
        HashSet<Relation> newRelationsS = truthS.Relations(truthS1.Visible, truthS1.Preload);
        ExpectSingleBatch(subjectS, sObs, truthS1.Accumulator, newRelationsS, 8, MemberFlowKind.Rebuild, log, prefix + ".staleRetry");
        CheckLocalState(subjectS, sObs, 8, newRelationsS, log, prefix + ".staleRetry");
        log.Expect(subjectS.LocalRebuilds == 1, prefix + ".staleRetry.localRebuilds");

        WorldSession worldU = new(14, 107);
        WorldTruth truthU = new(worldU, 5);
        CellKey u1 = C(1);
        CellKey u2 = C(2);
        EntityHandle ue1 = E(worldU, 1);
        EntityHandle ue2 = E(worldU, 2);
        EntityHandle ue3 = E(worldU, 3);
        EntityHandle ue4 = E(worldU, 4);
        truthU.SetCell(u1, ue1);
        truthU.SetCell(u2, ue2);
        CountingSnapshotSource sourceU = new();
        truthU.LoadInto(sourceU);
        Subject subjectU = new(worldU, sourceU, 5);
        ObserverHandle uObs = O(worldU, 1);
        ObserverTruth truthU1 = Register(subjectU, truthU, uObs, new[] { u1 }, Array.Empty<CellKey>(), log, prefix + ".subStale.setup");
        TruthDelta[] uDeltas =
        {
            new TruthDelta(u1, new[] { ue3 }, Array.Empty<EntityHandle>()),
            new TruthDelta(u2, new[] { ue4 }, Array.Empty<EntityHandle>())
        };
        HashSet<Relation> uOld = truthU.Relations(truthU1.Visible, truthU1.Preload);
        truthU.Advance(6, uDeltas);
        subjectU.ClearBatches();
        mark = new(subjectU);
        log.Expect(subjectU.UpdateSubscription(uObs, 6, MakeCells(new[] { u1, u2 }, Array.Empty<CellKey>()), null) == MemberDispatchStatus.SnapshotStale, prefix + ".subStale.status");
        ExpectNoSnapshotReads(subjectU, mark, log, prefix + ".subStale");
        log.Expect(subjectU.LocalRebuilds == 0 && subjectU.Batches.Count == 0, prefix + ".subStale.noMutation");
        CheckLocalState(subjectU, uObs, 5, uOld, log, prefix + ".subStale");
        truthU.LoadInto(sourceU);
        subjectU.ClearBatches();
        mark = new(subjectU);
        log.Expect(subjectU.UpdateSubscription(uObs, 6, MakeCells(new[] { u1, u2 }, Array.Empty<CellKey>()), null) == MemberDispatchStatus.Applied, prefix + ".subRetry.status");
        ExpectReads(subjectU, mark, new[] { u1, u2 }, log, prefix + ".subRetry");
        truthU1.Visible.Add(u2);
        HashSet<Relation> uNew = truthU.Relations(truthU1.Visible, truthU1.Preload);
        ExpectSingleBatch(subjectU, uObs, truthU1.Accumulator, uNew, 6, MemberFlowKind.Rebuild, log, prefix + ".subRetry");
        CheckLocalState(subjectU, uObs, 6, uNew, log, prefix + ".subRetry");
        log.Expect(subjectU.LocalRebuilds == 1, prefix + ".subRetry.localRebuilds");
    }

    private static void RunIsolationGenerationsAndInvalid(CheckLog log)
    {
        string prefix = "isolation";
        WorldSession world = new(14, 108);
        WorldTruth truth = new(world, 1);
        CellKey c1 = C(1);
        CellKey c2 = C(2);
        CellKey c3 = C(3);
        EntityHandle gen1 = E(world, 1, 1);
        EntityHandle gen2 = E(world, 1, 2);
        EntityHandle e2 = E(world, 2);
        EntityHandle e9 = E(world, 9);
        truth.SetCell(c1, gen1);
        truth.SetCell(c2, gen1, e2);
        truth.SetCell(c3, e9);
        CountingSnapshotSource source = new();
        truth.LoadInto(source);
        Subject subject = new(world, source, 1);
        ObserverHandle a = O(world, 1);
        ObserverHandle b = O(world, 2);
        ObserverHandle c = O(world, 3);
        ObserverTruth truthA = Register(subject, truth, a, new[] { c1, c2 }, Array.Empty<CellKey>(), log, prefix + ".a");
        ObserverTruth truthB = Register(subject, truth, b, Array.Empty<CellKey>(), new[] { c1 }, log, prefix + ".b");
        ObserverTruth truthC = Register(subject, truth, c, new[] { c3 }, Array.Empty<CellKey>(), log, prefix + ".c");

        TruthDelta[] v2 =
        {
            new TruthDelta(c1, new[] { gen2 }, new[] { gen1 }),
            new TruthDelta(c2, Array.Empty<EntityHandle>(), new[] { gen1 })
        };
        truth.Advance(2, v2);
        truth.LoadInto(source);
        subject.ClearBatches();
        ReadMark mark = new(subject);
        log.Expect(subject.PublishVersion(2, ToProduct(v2)) == MemberDispatchStatus.Applied, prefix + ".gen.status");
        ExpectNoSnapshotReads(subject, mark, log, prefix + ".gen");
        HashSet<Relation> newA = truth.Relations(truthA.Visible, truthA.Preload);
        HashSet<Relation> newB = truth.Relations(truthB.Visible, truthB.Preload);
        ExpectSingleBatch(subject, a, truthA.Accumulator, newA, 2, MemberFlowKind.Delta, log, prefix + ".gen.a");
        ExpectSingleBatch(subject, b, truthB.Accumulator, newB, 2, MemberFlowKind.Delta, log, prefix + ".gen.b");
        ExpectNoBatch(subject, c, truthC.Accumulator, truth.Relations(truthC.Visible, truthC.Preload), log, prefix + ".gen.c");
        log.Expect(subject.Batches.Count == 2, prefix + ".gen.onlyAB");
        CheckLocalState(subject, a, 2, newA, log, prefix + ".gen.a");
        CheckLocalState(subject, b, 2, newB, log, prefix + ".gen.b");
        CheckLocalState(subject, c, 2, truth.Relations(truthC.Visible, truthC.Preload), log, prefix + ".gen.c");
        log.Expect(truthA.Accumulator.Contains(new Relation(c1, gen2, MemberBand.Visible)) && !truthA.Accumulator.Contains(new Relation(c1, gen1, MemberBand.Visible)), prefix + ".gen.newGenerationOnly");
        truthA.Version = 2;
        truthB.Version = 2;
        truthC.Version = 2;

        subject.ClearBatches();
        log.Expect(subject.RemoveObserver(a) == MemberDispatchStatus.Applied, prefix + ".remove.status");
        log.Expect(subject.Batches.Count == 0 && subject.ObserverCount == 2, prefix + ".remove.noBatch");
        log.Expect(!subject.TryGetLocalState(a, out _), prefix + ".remove.stateGone");
        log.Expect(subject.RemoveObserver(a) == MemberDispatchStatus.InvalidObserver, prefix + ".remove.twice");
        log.Expect(subject.UpdateSubscription(a, 2, MakeCells(new[] { c1 }, Array.Empty<CellKey>()), null) == MemberDispatchStatus.InvalidObserver, prefix + ".remove.update");

        TruthDelta[] v3 =
        {
            new TruthDelta(c1, Array.Empty<EntityHandle>(), new[] { gen2 }),
            new TruthDelta(c2, Array.Empty<EntityHandle>(), new[] { e2 })
        };
        truth.Advance(3, v3);
        truth.LoadInto(source);
        subject.ClearBatches();
        mark = new(subject);
        log.Expect(subject.PublishVersion(3, ToProduct(v3)) == MemberDispatchStatus.Applied, prefix + ".afterRemove.status");
        ExpectNoSnapshotReads(subject, mark, log, prefix + ".afterRemove");
        ExpectSingleBatch(subject, b, truthB.Accumulator, truth.Relations(truthB.Visible, truthB.Preload), 3, MemberFlowKind.Delta, log, prefix + ".afterRemove.b");
        ExpectNoBatch(subject, c, truthC.Accumulator, truth.Relations(truthC.Visible, truthC.Preload), log, prefix + ".afterRemove.c");
        log.Expect(subject.Batches.Count == 1, prefix + ".afterRemove.onlyB");
        CheckLocalState(subject, b, 3, truth.Relations(truthB.Visible, truthB.Preload), log, prefix + ".afterRemove.b");
        CheckLocalState(subject, c, 3, truth.Relations(truthC.Visible, truthC.Preload), log, prefix + ".afterRemove.c");
        truthB.Version = 3;
        truthC.Version = 3;

        EntityHandle foreign = new(new WorldSession(99, 1), 1, 1);
        EntityHandle negativeSlot = new(world, -1, 1);
        EntityHandle zeroGeneration = new(world, 1, 0);
        CellMemberDelta[][] invalidDeltasSet =
        {
            new[] { new CellMemberDelta(c1, new[] { E(world, 4) }, Array.Empty<EntityHandle>()), new CellMemberDelta(c1, new[] { foreign }, Array.Empty<EntityHandle>()) },
            new[] { new CellMemberDelta(c1, new[] { negativeSlot }, Array.Empty<EntityHandle>()) },
            new[] { new CellMemberDelta(c1, new[] { zeroGeneration }, Array.Empty<EntityHandle>()) },
            new CellMemberDelta[] { null! }
        };
        foreach (CellMemberDelta[] invalidDeltas in invalidDeltasSet)
        {
            subject.ClearBatches();
            mark = new(subject);
            log.Expect(subject.PublishVersion(4, invalidDeltas) == MemberDispatchStatus.InvalidInput, prefix + ".invalidDelta.status");
            ExpectNoSnapshotReads(subject, mark, log, prefix + ".invalidDelta");
            log.Expect(subject.Batches.Count == 0 && subject.LastPublishedVersion == 3, prefix + ".invalidDelta.unchanged");
            CheckLocalState(subject, b, 3, truth.Relations(truthB.Visible, truthB.Preload), log, prefix + ".invalidDelta.b");
        }
        log.Expect(subject.PublishVersion(-1, Array.Empty<CellMemberDelta>()) == MemberDispatchStatus.InvalidInput, prefix + ".invalid.negativeVersion");
        log.Expect(subject.UpdateSubscription(O(world, 99), 3, MakeCells(new[] { c1 }, Array.Empty<CellKey>()), null) == MemberDispatchStatus.InvalidObserver, prefix + ".invalid.updateObserver");
        log.Expect(subject.UpdateSubscription(b, 3, null!, null) == MemberDispatchStatus.InvalidInput, prefix + ".invalid.updateNull");
        log.Expect(subject.UpdateSubscription(b, -1, MakeCells(new[] { c1 }, Array.Empty<CellKey>()), null) == MemberDispatchStatus.InvalidInput, prefix + ".invalid.updateNegative");
        log.Expect(subject.RemoveObserver(O(world, 99)) == MemberDispatchStatus.InvalidObserver, prefix + ".invalid.removeUnknown");

        WorldSession worldBad = new(14, 109);
        WorldTruth badTruth = new(worldBad, 1);
        CellKey bc1 = C(1);
        EntityHandle badForeign = new(new WorldSession(99, 2), 1, 1);
        badTruth.SetCell(bc1, badForeign);
        CountingSnapshotSource badSource = new();
        badTruth.LoadInto(badSource);
        Subject badSubject = new(worldBad, badSource, 1);
        ObserverHandle badObs = O(worldBad, 1);
        log.Expect(badSubject.RegisterObserver(badObs, 1, MakeCells(new[] { bc1 }, Array.Empty<CellKey>())) == MemberDispatchStatus.InvalidInput, prefix + ".badSnapshot.status");
        log.Expect(badSubject.ObserverCount == 0 && badSubject.BatchCount == 0 && badSubject.Batches.Count == 0, prefix + ".badSnapshot.noState");
    }

    private static void RunCallbackAndReentrancy(CheckLog log)
    {
        string prefix = "callback";
        WorldSession world = new(14, 110);
        WorldTruth truth = new(world, 1);
        CellKey c1 = C(1);
        EntityHandle e1 = E(world, 1);
        EntityHandle e2 = E(world, 2);
        EntityHandle e3 = E(world, 3);
        truth.SetCell(c1, e1);
        CountingSnapshotSource source = new();
        truth.LoadInto(source);
        Subject subject = new(world, source, 1);
        ObserverHandle a = O(world, 1);
        ObserverHandle b = O(world, 2);
        ObserverTruth truthA = Register(subject, truth, a, new[] { c1 }, Array.Empty<CellKey>(), log, prefix + ".a");
        ObserverTruth truthB = Register(subject, truth, b, new[] { c1 }, Array.Empty<CellKey>(), log, prefix + ".b");

        int hookCalls = 0;
        bool sawCommittedState = false;
        List<MemberDispatchStatus> nested = new();
        subject.Hook = (observer, version, kind, changes) =>
        {
            if (version != 2)
            {
                return;
            }
            hookCalls++;
            if (observer == a)
            {
                bool aState = subject.TryGetLocalState(a, out ObserverLocalSnapshot? stateA) && stateA is not null &&
                    stateA.Version == 2 && stateA.Contains(c1, e2, MemberBand.Visible);
                bool bState = subject.TryGetLocalState(b, out ObserverLocalSnapshot? stateB) && stateB is not null &&
                    stateB.Version == 2 && stateB.Contains(c1, e2, MemberBand.Visible);
                sawCommittedState = aState && bState && subject.LastPublishedVersion == 2;
                TruthDelta[] nestedDelta = { new TruthDelta(c1, new[] { e3 }, Array.Empty<EntityHandle>()) };
                nested.Add(subject.PublishVersion(2, ToProduct(nestedDelta)));
                nested.Add(subject.PublishVersion(3, ToProduct(nestedDelta)));
                nested.Add(subject.RegisterObserver(O(world, 9), 2, MakeCells(new[] { c1 }, Array.Empty<CellKey>())));
                nested.Add(subject.UpdateSubscription(a, 1, MakeCells(new[] { c1 }, Array.Empty<CellKey>()), null));
                nested.Add(subject.RemoveObserver(a));
                ObserverMemberChange[] copied = changes.ToArray();
                if (copied.Length > 0)
                {
                    copied[0] = new ObserverMemberChange(copied[0].Cell, copied[0].Entity, copied[0].Band, false);
                }
            }
        };
        TruthDelta[] v2 = { new TruthDelta(c1, new[] { e2 }, Array.Empty<EntityHandle>()) };
        truth.Advance(2, v2);
        truth.LoadInto(source);
        subject.ClearBatches();
        ReadMark mark = new(subject);
        long batchesBefore = subject.BatchCount;
        log.Expect(subject.PublishVersion(2, ToProduct(v2)) == MemberDispatchStatus.Applied, prefix + ".publish.status");
        subject.Hook = null;
        ExpectNoSnapshotReads(subject, mark, log, prefix + ".publish");
        log.Expect(hookCalls == 2, prefix + ".hook.twoObservers");
        log.Expect(sawCommittedState, prefix + ".hook.sameVersionCommitted");
        log.Expect(nested.Count == 5, prefix + ".hook.nestedCount");
        bool allReentrant = true;
        foreach (MemberDispatchStatus status in nested)
        {
            if (status != MemberDispatchStatus.Reentrant)
            {
                allReentrant = false;
            }
        }
        log.Expect(allReentrant, prefix + ".hook.allReentrant");
        log.Expect(subject.ObserverCount == 2 && subject.LastPublishedVersion == 2, prefix + ".hook.noMutation");
        log.Expect(subject.BatchCount == batchesBefore + 2, prefix + ".hook.batchCount");
        ExpectSingleBatch(subject, a, truthA.Accumulator, truth.Relations(truthA.Visible, truthA.Preload), 2, MemberFlowKind.Delta, log, prefix + ".publish.a");
        ExpectSingleBatch(subject, b, truthB.Accumulator, truth.Relations(truthB.Visible, truthB.Preload), 2, MemberFlowKind.Delta, log, prefix + ".publish.b");
        log.Expect(subject.Batches.Count == 2, prefix + ".publish.onlyTwo");
        CheckLocalState(subject, a, 2, truth.Relations(truthA.Visible, truthA.Preload), log, prefix + ".publish.a");
        CheckLocalState(subject, b, 2, truth.Relations(truthB.Visible, truthB.Preload), log, prefix + ".publish.b");
        truthA.Version = 2;
        truthB.Version = 2;

        TruthDelta[] v3 = { new TruthDelta(c1, new[] { e3 }, Array.Empty<EntityHandle>()) };
        truth.Advance(3, v3);
        truth.LoadInto(source);
        subject.ClearBatches();
        mark = new(subject);
        log.Expect(subject.PublishVersion(3, ToProduct(v3)) == MemberDispatchStatus.Applied, prefix + ".after.status");
        ExpectNoSnapshotReads(subject, mark, log, prefix + ".after");
        ExpectSingleBatch(subject, a, truthA.Accumulator, truth.Relations(truthA.Visible, truthA.Preload), 3, MemberFlowKind.Delta, log, prefix + ".after.a");
        ExpectSingleBatch(subject, b, truthB.Accumulator, truth.Relations(truthB.Visible, truthB.Preload), 3, MemberFlowKind.Delta, log, prefix + ".after.b");
        CheckLocalState(subject, a, 3, truth.Relations(truthA.Visible, truthA.Preload), log, prefix + ".after.a");
        CheckLocalState(subject, b, 3, truth.Relations(truthB.Visible, truthB.Preload), log, prefix + ".after.b");
    }

    private static void RunNegativeControls()
    {
        RunNegativeControl(FaultMode.DropNetChange, "fault.publish.batch.net", RunFaultDropNetChange);
        RunNegativeControl(FaultMode.DuplicateChange, "fault.publish.batch.unique", RunFaultDuplicateChange);
        RunNegativeControl(FaultMode.FirstSnapshotDouble, "fault.snapshot.batch.unique", RunFaultFirstSnapshotDouble);
        RunNegativeControl(FaultMode.ExtraOldCellRead, "fault.view.reads.exact", RunFaultExtraOldCellRead);
        RunNegativeControl(FaultMode.CorruptBandSwitch, "fault.switch.batch.net", RunFaultCorruptBandSwitch);
        RunNegativeControl(FaultMode.StalePartialCleanup, "fault.stale.state.present", RunFaultStalePartialCleanup);
        RunNegativeControl(FaultMode.GhostUnrelatedPush, "fault.ghost.unrelated.noPush", RunFaultGhostUnrelatedPush);
        RunNegativeControl(FaultMode.CombinedDropNetChange, "fault.apply.batch.net", RunFaultCombinedDropNetChange);
        RunNegativeControl(FaultMode.CombinedExtraOldCellRead, "fault.apply.extra.reads.exact", RunFaultCombinedExtraOldCellRead);
        RunNegativeControl(FaultMode.CombinedCorruptBandSwitch, "fault.apply.switch.batch.net", RunFaultCombinedCorruptBandSwitch);
        RunNegativeControl(FaultMode.CombinedStaleCleanup, "fault.apply.stale.state.present", RunFaultCombinedStaleCleanup);
    }

    private delegate void FaultScenario(FaultMode fault, CheckLog log);

    private static void RunNegativeControl(FaultMode fault, string expectedRedId, FaultScenario scenario)
    {
        CheckLog probe = new(false);
        try
        {
            scenario(fault, probe);
        }
        catch (Exception error)
        {
            probe.Expect(false, "fault.unexpected." + error.GetType().Name);
        }
        CheckLog clean = new(false);
        try
        {
            scenario(FaultMode.None, clean);
        }
        catch (Exception error)
        {
            clean.Expect(false, "clean.unexpected." + error.GetType().Name);
        }
        bool triggered = probe.RedIds.Contains(expectedRedId);
        bool cleanOk = clean.Failures == 0;
        negativeControls++;
        if (!triggered || !cleanOk)
        {
            negativeFailures++;
        }
        Console.WriteLine(JsonSerializer.Serialize(new
        {
            kind = "negativeControl",
            fault = fault.ToString(),
            expectedRed = expectedRedId,
            redIds = probe.RedIds,
            triggered,
            cleanOk,
            cleanChecks = clean.Checks
        }));
    }

    private static Subject CreateFaultSubject(WorldTruth truth, out ObserverHandle observer, out ObserverTruth truthObserver)
    {
        CountingSnapshotSource source = new();
        truth.LoadInto(source);
        Subject subject = new(truth.Owner, source, truth.Version);
        observer = O(truth.Owner, 1);
        HashSet<Relation> expected = truth.Relations(new[] { C(1) }, Array.Empty<CellKey>());
        truthObserver = new ObserverTruth(truth.Version, new[] { C(1) }, Array.Empty<CellKey>());
        subject.RegisterObserver(observer, truth.Version, MakeCells(new[] { C(1) }, Array.Empty<CellKey>()));
        truthObserver.Accumulator.UnionWith(expected);
        return subject;
    }

    private static void RunFaultDropNetChange(FaultMode fault, CheckLog log)
    {
        WorldSession world = new(14, 301);
        WorldTruth truth = new(world, 1);
        CellKey c1 = C(1);
        EntityHandle e1 = E(world, 1);
        EntityHandle e2 = E(world, 2);
        truth.SetCell(c1, e1);
        Subject subject = CreateFaultSubject(truth, out ObserverHandle a, out ObserverTruth truthA);
        subject.Fault = fault;
        subject.FaultObserver = a;
        TruthDelta[] deltas = { new TruthDelta(c1, new[] { e2 }, new[] { e1 }) };
        truth.Advance(2, deltas);
        subject.ClearBatches();
        subject.PublishVersion(2, ToProduct(deltas));
        ExpectSingleBatch(subject, a, truthA.Accumulator, truth.Relations(truthA.Visible, truthA.Preload), 2, MemberFlowKind.Delta, log, "fault.publish");
    }

    private static void RunFaultDuplicateChange(FaultMode fault, CheckLog log)
    {
        WorldSession world = new(14, 302);
        WorldTruth truth = new(world, 1);
        CellKey c1 = C(1);
        EntityHandle e1 = E(world, 1);
        EntityHandle e2 = E(world, 2);
        truth.SetCell(c1, e1);
        Subject subject = CreateFaultSubject(truth, out ObserverHandle a, out ObserverTruth truthA);
        subject.Fault = fault;
        subject.FaultObserver = a;
        TruthDelta[] deltas = { new TruthDelta(c1, new[] { e2 }, new[] { e1 }) };
        truth.Advance(2, deltas);
        subject.ClearBatches();
        subject.PublishVersion(2, ToProduct(deltas));
        ExpectSingleBatch(subject, a, truthA.Accumulator, truth.Relations(truthA.Visible, truthA.Preload), 2, MemberFlowKind.Delta, log, "fault.publish");
    }

    private static void RunFaultFirstSnapshotDouble(FaultMode fault, CheckLog log)
    {
        WorldSession world = new(14, 303);
        WorldTruth truth = new(world, 1);
        CellKey c1 = C(1);
        EntityHandle e1 = E(world, 1);
        truth.SetCell(c1, e1);
        CountingSnapshotSource source = new();
        truth.LoadInto(source);
        Subject subject = new(world, source, 1);
        ObserverHandle a = O(world, 1);
        subject.Fault = fault;
        subject.FaultObserver = a;
        subject.ClearBatches();
        subject.RegisterObserver(a, 1, MakeCells(new[] { c1 }, Array.Empty<CellKey>()));
        ObserverTruth truthA = new(1, new[] { c1 }, Array.Empty<CellKey>());
        ExpectSingleBatch(subject, a, truthA.Accumulator, truth.Relations(truthA.Visible, truthA.Preload), 1, MemberFlowKind.Snapshot, log, "fault.snapshot");
    }

    private static void RunFaultExtraOldCellRead(FaultMode fault, CheckLog log)
    {
        WorldSession world = new(14, 304);
        WorldTruth truth = new(world, 1);
        CellKey c1 = C(1);
        CellKey c2 = C(2);
        CellKey c4 = C(4);
        EntityHandle e1 = E(world, 1);
        EntityHandle e2 = E(world, 2);
        EntityHandle e4 = E(world, 4);
        truth.SetCell(c1, e1);
        truth.SetCell(c2, e2);
        truth.SetCell(c4, e4);
        CountingSnapshotSource source = new();
        truth.LoadInto(source);
        Subject subject = new(world, source, 1);
        ObserverHandle a = O(world, 1);
        subject.RegisterObserver(a, 1, MakeCells(new[] { c1, c2 }, Array.Empty<CellKey>()));
        subject.Fault = fault;
        subject.FaultObserver = a;
        subject.FaultCell = c1;
        subject.ClearBatches();
        ReadMark mark = new(subject);
        subject.UpdateSubscription(a, 1, MakeCells(new[] { c2, c4 }, Array.Empty<CellKey>()), null);
        ExpectReads(subject, mark, new[] { c4 }, log, "fault.view");
        ObserverTruth truthA = new(1, new[] { c2, c4 }, Array.Empty<CellKey>());
        truthA.Accumulator.UnionWith(truth.Relations(new[] { c1, c2 }, Array.Empty<CellKey>()));
        ExpectSingleBatch(subject, a, truthA.Accumulator, truth.Relations(truthA.Visible, truthA.Preload), 1, MemberFlowKind.Delta, log, "fault.view");
    }

    private static void RunFaultCorruptBandSwitch(FaultMode fault, CheckLog log)
    {
        WorldSession world = new(14, 305);
        WorldTruth truth = new(world, 1);
        CellKey c4 = C(4);
        EntityHandle e6 = E(world, 6);
        truth.SetCell(c4, e6);
        CountingSnapshotSource source = new();
        truth.LoadInto(source);
        Subject subject = new(world, source, 1);
        ObserverHandle a = O(world, 1);
        subject.RegisterObserver(a, 1, MakeCells(new[] { c4 }, Array.Empty<CellKey>()));
        subject.Fault = fault;
        subject.FaultObserver = a;
        subject.FaultCell = c4;
        ObserverTruth truthA = new(1, Array.Empty<CellKey>(), new[] { c4 });
        truthA.Accumulator.UnionWith(truth.Relations(new[] { c4 }, Array.Empty<CellKey>()));
        subject.ClearBatches();
        subject.UpdateSubscription(a, 1, MakeCells(Array.Empty<CellKey>(), new[] { c4 }), null);
        ExpectSingleBatch(subject, a, truthA.Accumulator, truth.Relations(truthA.Visible, truthA.Preload), 1, MemberFlowKind.Delta, log, "fault.switch");
    }

    private static void RunFaultStalePartialCleanup(FaultMode fault, CheckLog log)
    {
        WorldSession world = new(14, 306);
        WorldTruth truth = new(world, 1);
        CellKey c1 = C(1);
        EntityHandle e1 = E(world, 1);
        EntityHandle e5 = E(world, 5);
        truth.SetCell(c1, e1);
        CountingSnapshotSource source = new();
        truth.LoadInto(source);
        Subject subject = new(world, source, 1);
        ObserverHandle a = O(world, 1);
        subject.RegisterObserver(a, 1, MakeCells(new[] { c1 }, Array.Empty<CellKey>()));
        subject.Fault = fault;
        subject.FaultObserver = a;
        HashSet<Relation> oldRelations = truth.Relations(new[] { c1 }, Array.Empty<CellKey>());
        truth.Advance(3, new[] { new TruthDelta(c1, new[] { e5 }, new[] { e1 }) });
        subject.ClearBatches();
        ReadMark mark = new(subject);
        subject.UpdateSubscription(a, 3, MakeCells(new[] { c1 }, Array.Empty<CellKey>()), null);
        ExpectNoSnapshotReads(subject, mark, log, "fault.stale");
        CheckLocalState(subject, a, 1, oldRelations, log, "fault.stale");
    }

    private static void RunFaultGhostUnrelatedPush(FaultMode fault, CheckLog log)
    {
        WorldSession world = new(14, 307);
        WorldTruth truth = new(world, 1);
        CellKey c1 = C(1);
        CellKey c9 = C(9);
        EntityHandle e1 = E(world, 1);
        EntityHandle e2 = E(world, 2);
        EntityHandle e9 = E(world, 9);
        truth.SetCell(c1, e1);
        truth.SetCell(c9, e9);
        CountingSnapshotSource source = new();
        truth.LoadInto(source);
        Subject subject = new(world, source, 1);
        ObserverHandle a = O(world, 2);
        ObserverHandle c = O(world, 3);
        subject.RegisterObserver(a, 1, MakeCells(new[] { c1 }, Array.Empty<CellKey>()));
        subject.RegisterObserver(c, 1, MakeCells(new[] { c9 }, Array.Empty<CellKey>()));
        ObserverTruth truthA = new(1, new[] { c1 }, Array.Empty<CellKey>());
        truthA.Accumulator.UnionWith(truth.Relations(truthA.Visible, truthA.Preload));
        subject.Fault = fault;
        subject.FaultObserver = a;
        subject.GhostObserver = c;
        subject.GhostCell = c9;
        subject.GhostEntity = E(world, 8);
        TruthDelta[] deltas = { new TruthDelta(c1, new[] { e2 }, Array.Empty<EntityHandle>()) };
        truth.Advance(2, deltas);
        subject.ClearBatches();
        subject.PublishVersion(2, ToProduct(deltas));
        ExpectSingleBatch(subject, a, truthA.Accumulator, truth.Relations(truthA.Visible, truthA.Preload), 2, MemberFlowKind.Delta, log, "fault.ghost");
        log.Expect(BatchesFor(subject, c).Count == 0, "fault.ghost.unrelated.noPush");
    }

    /// <summary>用于构造 A13 订阅差的空格成员源。</summary>
    private sealed class EmptyCellMemberSource : ICellMemberSource
    {
        public void ReadCell(CellKey cell, List<EntityHandle> destination)
        {
            destination.Clear();
        }
    }

    /// <summary>一次操作前的快照源读取序号和产品读计数。</summary>
    private sealed class ReadMark
    {
        public ReadMark(Subject subject)
        {
            SourceIndex = subject.Source.ReadLogCount;
            SnapshotReads = subject.SnapshotCellReads;
        }

        public int SourceIndex { get; }

        public long SnapshotReads { get; }
    }
}
