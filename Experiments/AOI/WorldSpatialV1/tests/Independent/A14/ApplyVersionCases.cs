using System;
using System.Collections.Generic;
using WorldSpatial.V1.Contracts;
using WorldSpatial.V1.ObserverChanges;
using WorldSpatial.V1.ObserverSubscriptions;
using WorldSpatial.V1.Ports;

namespace Independent.A14;

/// <summary>A14 ApplyVersion 合并批补充黑盒用例：同拍双向换带与成员变化、首订/新格快照不双算、漏版/陈旧/非法整批原子、回调重入与合并路径可撤故障。</summary>
internal static partial class Program
{
    private static void RunApplyVersionCombined(CheckLog log)
    {
        string prefix = "apply";
        WorldSession world = new(14, 501);
        WorldTruth truth = new(world, 1);
        CellKey c1 = C(1);
        CellKey c2 = C(2);
        CellKey c3 = C(3);
        CellKey c4 = C(4);
        CellKey c5 = C(5);
        CellKey c6 = C(6);
        CellKey c7 = C(7);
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
        EntityHandle e12 = E(world, 12);
        EntityHandle e13 = E(world, 13);
        EntityHandle e15 = E(world, 15);
        EntityHandle e16 = E(world, 16);
        EntityHandle e17 = E(world, 17);
        EntityHandle e18 = E(world, 18);
        truth.SetCell(c1, e1);
        truth.SetCell(c2, e1, e2);
        truth.SetCell(c3, e3);
        truth.SetCell(c4, e4, e6);
        truth.SetCell(c5, e5);
        truth.SetCell(c6, e6);
        truth.SetCell(c7, e17);
        truth.SetCell(c9, e9);
        CountingSnapshotSource source = new();
        truth.LoadInto(source);
        Subject subject = new(world, source, 1);
        ObserverHandle a = O(world, 1);
        ObserverHandle b = O(world, 2);
        ObserverHandle c = O(world, 3);
        ObserverTruth truthA = Register(subject, truth, a, new[] { c1, c2, c3 }, new[] { c5 }, log, prefix + ".init.a");
        ObserverTruth truthB = Register(subject, truth, b, new[] { c9 }, Array.Empty<CellKey>(), log, prefix + ".init.b");
        ObserverTruth truthC = Register(subject, truth, c, new[] { c4 }, Array.Empty<CellKey>(), log, prefix + ".init.c");

        TruthDelta[] v2 = { new TruthDelta(c4, new[] { e7 }, new[] { e4 }) };
        truth.Advance(2, v2);
        truth.LoadInto(source);
        SubscriptionDiff diffA2 = MakeDiff(world, new[] { c1, c2, c3 }, new[] { c5 }, new[] { c2, c3, c4 }, new[] { c5 });
        ObserverSubscriptionUpdate[] updates2 =
        {
            new ObserverSubscriptionUpdate(a, MakeCells(new[] { c2, c3, c4 }, new[] { c5 }), diffA2)
        };
        subject.ClearBatches();
        ReadMark mark = new(subject);
        long rebuilds = subject.LocalRebuilds;
        log.Expect(subject.ApplyVersion(2, ToProduct(v2), updates2) == MemberDispatchStatus.Applied, prefix + ".v2.status");
        ExpectReads(subject, mark, new[] { c4 }, log, prefix + ".v2");
        truthA.Visible.Clear();
        truthA.Visible.Add(c2);
        truthA.Visible.Add(c3);
        truthA.Visible.Add(c4);
        HashSet<Relation> newA = truth.Relations(truthA.Visible, truthA.Preload);
        HashSet<Relation> newB = truth.Relations(truthB.Visible, truthB.Preload);
        HashSet<Relation> newC = truth.Relations(truthC.Visible, truthC.Preload);
        ExpectSingleBatch(subject, a, truthA.Accumulator, newA, 2, MemberFlowKind.Delta, log, prefix + ".v2.a");
        ExpectSingleBatch(subject, c, truthC.Accumulator, newC, 2, MemberFlowKind.Delta, log, prefix + ".v2.c");
        ExpectNoBatch(subject, b, truthB.Accumulator, newB, log, prefix + ".v2.b");
        log.Expect(subject.Batches.Count == 2, prefix + ".v2.onlyAC");
        CheckLocalState(subject, a, 2, newA, log, prefix + ".v2.a");
        CheckLocalState(subject, b, 2, newB, log, prefix + ".v2.b");
        CheckLocalState(subject, c, 2, newC, log, prefix + ".v2.c");
        log.Expect(subject.LastPublishedVersion == 2 && subject.LocalRebuilds == rebuilds, prefix + ".v2.counters");
        truthA.Version = 2;
        truthB.Version = 2;
        truthC.Version = 2;

        TruthDelta[] v3 =
        {
            new TruthDelta(c4, new[] { e8 }, new[] { e7 }),
            new TruthDelta(c5, new[] { e10 }, new[] { e5 }),
            new TruthDelta(c1, new[] { e12 }, Array.Empty<EntityHandle>())
        };
        truth.Advance(3, v3);
        truth.LoadInto(source);
        SubscriptionDiff diffA3 = MakeDiff(world, new[] { c2, c3, c4 }, new[] { c5 }, new[] { c2, c3 }, new[] { c4, c5 });
        ObserverSubscriptionUpdate[] updates3 =
        {
            new ObserverSubscriptionUpdate(a, MakeCells(new[] { c2, c3 }, new[] { c4, c5 }), diffA3)
        };
        subject.ClearBatches();
        mark = new(subject);
        rebuilds = subject.LocalRebuilds;
        log.Expect(subject.ApplyVersion(3, ToProduct(v3), updates3) == MemberDispatchStatus.Applied, prefix + ".v3.status");
        ExpectNoSnapshotReads(subject, mark, log, prefix + ".v3");
        truthA.Visible.Clear();
        truthA.Visible.Add(c2);
        truthA.Visible.Add(c3);
        truthA.Preload.Clear();
        truthA.Preload.Add(c4);
        truthA.Preload.Add(c5);
        newA = truth.Relations(truthA.Visible, truthA.Preload);
        newB = truth.Relations(truthB.Visible, truthB.Preload);
        newC = truth.Relations(truthC.Visible, truthC.Preload);
        ExpectSingleBatch(subject, a, truthA.Accumulator, newA, 3, MemberFlowKind.Delta, log, prefix + ".v3.a");
        ExpectSingleBatch(subject, c, truthC.Accumulator, newC, 3, MemberFlowKind.Delta, log, prefix + ".v3.c");
        ExpectNoBatch(subject, b, truthB.Accumulator, newB, log, prefix + ".v3.b");
        log.Expect(subject.Batches.Count == 2, prefix + ".v3.onlyAC");
        CheckLocalState(subject, a, 3, newA, log, prefix + ".v3.a");
        CheckLocalState(subject, b, 3, newB, log, prefix + ".v3.b");
        CheckLocalState(subject, c, 3, newC, log, prefix + ".v3.c");
        log.Expect(subject.LastPublishedVersion == 3 && subject.LocalRebuilds == rebuilds, prefix + ".v3.counters");
        truthA.Version = 3;
        truthB.Version = 3;
        truthC.Version = 3;

        TruthDelta[] v4 =
        {
            new TruthDelta(c4, new[] { e13 }, new[] { e8 }),
            new TruthDelta(c5, new[] { e5 }, new[] { e10 })
        };
        truth.Advance(4, v4);
        truth.LoadInto(source);
        SubscriptionDiff diffA4 = MakeDiff(world, new[] { c2, c3 }, new[] { c4, c5 }, new[] { c2, c3, c4 }, new[] { c5 });
        ObserverSubscriptionUpdate[] updates4 =
        {
            new ObserverSubscriptionUpdate(a, MakeCells(new[] { c2, c3, c4 }, new[] { c5 }), diffA4)
        };
        subject.ClearBatches();
        mark = new(subject);
        rebuilds = subject.LocalRebuilds;
        log.Expect(subject.ApplyVersion(4, ToProduct(v4), updates4) == MemberDispatchStatus.Applied, prefix + ".v4.status");
        ExpectNoSnapshotReads(subject, mark, log, prefix + ".v4");
        truthA.Visible.Add(c4);
        truthA.Preload.Remove(c4);
        newA = truth.Relations(truthA.Visible, truthA.Preload);
        newB = truth.Relations(truthB.Visible, truthB.Preload);
        newC = truth.Relations(truthC.Visible, truthC.Preload);
        ExpectSingleBatch(subject, a, truthA.Accumulator, newA, 4, MemberFlowKind.Delta, log, prefix + ".v4.a");
        ExpectSingleBatch(subject, c, truthC.Accumulator, newC, 4, MemberFlowKind.Delta, log, prefix + ".v4.c");
        ExpectNoBatch(subject, b, truthB.Accumulator, newB, log, prefix + ".v4.b");
        log.Expect(subject.Batches.Count == 2, prefix + ".v4.onlyAC");
        CheckLocalState(subject, a, 4, newA, log, prefix + ".v4.a");
        CheckLocalState(subject, b, 4, newB, log, prefix + ".v4.b");
        CheckLocalState(subject, c, 4, newC, log, prefix + ".v4.c");
        log.Expect(subject.LastPublishedVersion == 4 && subject.LocalRebuilds == rebuilds, prefix + ".v4.counters");
        truthA.Version = 4;
        truthB.Version = 4;
        truthC.Version = 4;

        ObserverHandle d = O(world, 4);
        TruthDelta[] v5 =
        {
            new TruthDelta(c6, new[] { e15 }, new[] { e6 }),
            new TruthDelta(c2, new[] { e16 }, Array.Empty<EntityHandle>())
        };
        truth.Advance(5, v5);
        truth.LoadInto(source);
        ObserverSubscriptionUpdate[] updates5 =
        {
            new ObserverSubscriptionUpdate(d, MakeCells(new[] { c6 }, Array.Empty<CellKey>()))
        };
        subject.ClearBatches();
        mark = new(subject);
        rebuilds = subject.LocalRebuilds;
        log.Expect(subject.ApplyVersion(5, ToProduct(v5), updates5) == MemberDispatchStatus.Applied, prefix + ".v5.status");
        ExpectReads(subject, mark, new[] { c6 }, log, prefix + ".v5");
        newA = truth.Relations(truthA.Visible, truthA.Preload);
        newB = truth.Relations(truthB.Visible, truthB.Preload);
        newC = truth.Relations(truthC.Visible, truthC.Preload);
        ObserverTruth truthD = new(5, new[] { c6 }, Array.Empty<CellKey>());
        HashSet<Relation> newD = truth.Relations(truthD.Visible, truthD.Preload);
        ExpectSingleBatch(subject, a, truthA.Accumulator, newA, 5, MemberFlowKind.Delta, log, prefix + ".v5.a");
        ExpectSingleBatch(subject, d, truthD.Accumulator, newD, 5, MemberFlowKind.Snapshot, log, prefix + ".v5.d");
        ExpectNoBatch(subject, b, truthB.Accumulator, newB, log, prefix + ".v5.b");
        ExpectNoBatch(subject, c, truthC.Accumulator, newC, log, prefix + ".v5.c");
        log.Expect(subject.Batches.Count == 2, prefix + ".v5.onlyAD");
        CheckLocalState(subject, a, 5, newA, log, prefix + ".v5.a");
        CheckLocalState(subject, b, 5, newB, log, prefix + ".v5.b");
        CheckLocalState(subject, c, 5, newC, log, prefix + ".v5.c");
        CheckLocalState(subject, d, 5, newD, log, prefix + ".v5.d");
        log.Expect(subject.LastPublishedVersion == 5 && subject.LocalRebuilds == rebuilds, prefix + ".v5.counters");
        truthA.Version = 5;
        truthB.Version = 5;
        truthC.Version = 5;
        truthD.Version = 5;

        TruthDelta[] v6 = { new TruthDelta(c7, new[] { e18 }, new[] { e17 }) };
        truth.Advance(6, v6);
        truth.LoadInto(source);
        SubscriptionDiff diffA6 = MakeDiff(world, new[] { c2, c3, c4 }, new[] { c5 }, new[] { c2, c3, c4, c7 }, new[] { c5 });
        ObserverSubscriptionUpdate[] updates6 =
        {
            new ObserverSubscriptionUpdate(a, MakeCells(new[] { c2, c3, c4, c7 }, new[] { c5 }), diffA6)
        };
        subject.ClearBatches();
        mark = new(subject);
        rebuilds = subject.LocalRebuilds;
        log.Expect(subject.ApplyVersion(6, ToProduct(v6), updates6) == MemberDispatchStatus.Applied, prefix + ".v6.status");
        ExpectReads(subject, mark, new[] { c7 }, log, prefix + ".v6");
        truthA.Visible.Add(c7);
        newA = truth.Relations(truthA.Visible, truthA.Preload);
        newB = truth.Relations(truthB.Visible, truthB.Preload);
        newC = truth.Relations(truthC.Visible, truthC.Preload);
        newD = truth.Relations(truthD.Visible, truthD.Preload);
        ExpectSingleBatch(subject, a, truthA.Accumulator, newA, 6, MemberFlowKind.Delta, log, prefix + ".v6.a");
        ExpectNoBatch(subject, b, truthB.Accumulator, newB, log, prefix + ".v6.b");
        ExpectNoBatch(subject, c, truthC.Accumulator, newC, log, prefix + ".v6.c");
        ExpectNoBatch(subject, d, truthD.Accumulator, newD, log, prefix + ".v6.d");
        log.Expect(subject.Batches.Count == 1, prefix + ".v6.onlyA");
        CheckLocalState(subject, a, 6, newA, log, prefix + ".v6.a");
        CheckLocalState(subject, b, 6, newB, log, prefix + ".v6.b");
        CheckLocalState(subject, c, 6, newC, log, prefix + ".v6.c");
        CheckLocalState(subject, d, 6, newD, log, prefix + ".v6.d");
        log.Expect(subject.LastPublishedVersion == 6 && subject.LocalRebuilds == rebuilds, prefix + ".v6.counters");
        truthA.Version = 6;
        truthB.Version = 6;
        truthC.Version = 6;
        truthD.Version = 6;

        subject.ClearBatches();
        mark = new(subject);
        log.Expect(subject.ApplyVersion(6, ToProduct(v6), updates6) == MemberDispatchStatus.Unchanged, prefix + ".replay.status");
        log.Expect(subject.ApplyVersion(5, ToProduct(v4), Array.Empty<ObserverSubscriptionUpdate>()) == MemberDispatchStatus.Unchanged, prefix + ".older.status");
        ExpectNoSnapshotReads(subject, mark, log, prefix + ".replay");
        log.Expect(subject.Batches.Count == 0, prefix + ".replay.noBatch");
        CheckLocalState(subject, a, 6, newA, log, prefix + ".replay.a");
        CheckLocalState(subject, b, 6, newB, log, prefix + ".replay.b");
        CheckLocalState(subject, c, 6, newC, log, prefix + ".replay.c");
        CheckLocalState(subject, d, 6, newD, log, prefix + ".replay.d");
    }

    private static void ExpectApplyRejected(
        Subject subject,
        ObserverHandle p,
        ObserverHandle q,
        ObserverTruth truthP,
        ObserverTruth truthQ,
        HashSet<Relation> expectedP,
        HashSet<Relation> expectedQ,
        CellMemberDelta[] deltas,
        ObserverSubscriptionUpdate[] updates,
        MemberDispatchStatus expectedStatus,
        CheckLog log,
        string prefix)
    {
        long lastVersion = subject.LastPublishedVersion;
        long rebuilds = subject.LocalRebuilds;
        long batchCount = subject.BatchCount;
        int observerCount = subject.ObserverCount;
        subject.ClearBatches();
        ReadMark mark = new(subject);
        MemberDispatchStatus status = subject.ApplyVersion(2, deltas, updates);
        log.Expect(status == expectedStatus, prefix + ".status");
        log.Expect(subject.LastPublishedVersion == lastVersion && subject.LocalRebuilds == rebuilds &&
            subject.BatchCount == batchCount && subject.ObserverCount == observerCount, prefix + ".unchangedCounters");
        ExpectNoSnapshotReads(subject, mark, log, prefix);
        log.Expect(subject.Batches.Count == 0, prefix + ".noBatch");
        CheckLocalState(subject, p, 1, expectedP, log, prefix + ".p");
        CheckLocalState(subject, q, 1, expectedQ, log, prefix + ".q");
        log.Expect(truthP.Accumulator.SetEquals(expectedP) && truthQ.Accumulator.SetEquals(expectedQ), prefix + ".accumulators");
    }

    private static void RunApplyVersionAtomicAndReentry(CheckLog log)
    {
        string prefix = "apply.atomic";
        WorldSession world = new(14, 502);
        WorldTruth truth = new(world, 1);
        CellKey c1 = C(1);
        CellKey c2 = C(2);
        CellKey c3 = C(3);
        EntityHandle e1 = E(world, 1);
        EntityHandle e2 = E(world, 2);
        EntityHandle e3 = E(world, 3);
        EntityHandle e4 = E(world, 4);
        EntityHandle e5 = E(world, 5);
        truth.SetCell(c1, e1);
        truth.SetCell(c2, e2);
        truth.SetCell(c3, e3);
        CountingSnapshotSource source = new();
        truth.LoadInto(source);
        Subject subject = new(world, source, 1);
        ObserverHandle p = O(world, 1);
        ObserverHandle q = O(world, 2);
        ObserverTruth truthP = Register(subject, truth, p, new[] { c1 }, Array.Empty<CellKey>(), log, prefix + ".setup.p");
        ObserverTruth truthQ = Register(subject, truth, q, new[] { c2 }, Array.Empty<CellKey>(), log, prefix + ".setup.q");
        HashSet<Relation> expectedP = truth.Relations(truthP.Visible, truthP.Preload);
        HashSet<Relation> expectedQ = truth.Relations(truthQ.Visible, truthQ.Preload);
        TruthDelta[] delta2 =
        {
            new TruthDelta(c1, new[] { e4 }, Array.Empty<EntityHandle>()),
            new TruthDelta(c2, new[] { e5 }, Array.Empty<EntityHandle>())
        };
        truth.Advance(2, delta2);
        truth.LoadInto(source);
        SubscriptionDiff diffP = MakeDiff(world, new[] { c1 }, Array.Empty<CellKey>(), new[] { c1, c3 }, Array.Empty<CellKey>());
        ObserverSubscriptionUpdate validP = new(p, MakeCells(new[] { c1, c3 }, Array.Empty<CellKey>()), diffP);
        ObserverHandle newObs = O(world, 7);
        ObserverHandle foreignObs = new(new WorldSession(99, 1), 0, 1);

        ExpectApplyRejected(subject, p, q, truthP, truthQ, expectedP, expectedQ, ToProduct(delta2),
            new[] { validP, new ObserverSubscriptionUpdate(foreignObs, MakeCells(new[] { c1 }, Array.Empty<CellKey>()), null) },
            MemberDispatchStatus.InvalidObserver, log, prefix + ".foreignObserver");
        ExpectApplyRejected(subject, p, q, truthP, truthQ, expectedP, expectedQ, ToProduct(delta2),
            new[] { new ObserverSubscriptionUpdate(p, null!, null) },
            MemberDispatchStatus.InvalidInput, log, prefix + ".nullCells");
        ExpectApplyRejected(subject, p, q, truthP, truthQ, expectedP, expectedQ, ToProduct(delta2),
            new[] { validP, validP },
            MemberDispatchStatus.InvalidInput, log, prefix + ".duplicateUpdate");
        ExpectApplyRejected(subject, p, q, truthP, truthQ, expectedP, expectedQ, ToProduct(delta2),
            new[] { new ObserverSubscriptionUpdate(p, MakeCells(new[] { c1, c3 }, Array.Empty<CellKey>()), SubscriptionDiff.Empty) },
            MemberDispatchStatus.InvalidInput, log, prefix + ".mismatchedDiff");
        ExpectApplyRejected(subject, p, q, truthP, truthQ, expectedP, expectedQ, ToProduct(delta2),
            new[] { new ObserverSubscriptionUpdate(newObs, MakeCells(new[] { c1 }, Array.Empty<CellKey>()), diffP) },
            MemberDispatchStatus.InvalidInput, log, prefix + ".newObserverDiff");
        ExpectApplyRejected(subject, p, q, truthP, truthQ, expectedP, expectedQ,
            new CellMemberDelta[] { null! },
            new[] { validP },
            MemberDispatchStatus.InvalidInput, log, prefix + ".nullDelta");
        CellMemberDelta[] foreignDelta =
        {
            new CellMemberDelta(c1, new[] { new EntityHandle(new WorldSession(99, 1), 0, 1) }, Array.Empty<EntityHandle>())
        };
        ExpectApplyRejected(subject, p, q, truthP, truthQ, expectedP, expectedQ, foreignDelta,
            new[] { validP },
            MemberDispatchStatus.InvalidInput, log, prefix + ".foreignDelta");
        ExpectApplyRejected(subject, p, q, truthP, truthQ, expectedP, expectedQ, ToProduct(delta2),
            new[]
            {
                validP,
                new ObserverSubscriptionUpdate(newObs, MakeCells(new[] { c3 }, Array.Empty<CellKey>()), null),
                new ObserverSubscriptionUpdate(newObs, MakeCells(new[] { c1 }, Array.Empty<CellKey>()), null)
            },
            MemberDispatchStatus.InvalidInput, log, prefix + ".duplicateNewObserver");

        WorldSession worldS = new(14, 503);
        WorldTruth truthS = new(worldS, 5);
        CellKey s1 = C(1);
        CellKey s2 = C(2);
        CellKey s3 = C(3);
        EntityHandle se1 = E(worldS, 1);
        EntityHandle se2 = E(worldS, 2);
        EntityHandle se3 = E(worldS, 3);
        EntityHandle se5 = E(worldS, 5);
        EntityHandle se6 = E(worldS, 6);
        EntityHandle se7 = E(worldS, 7);
        truthS.SetCell(s1, se1);
        truthS.SetCell(s2, se2);
        truthS.SetCell(s3, se3);
        CountingSnapshotSource sourceS = new();
        truthS.LoadInto(sourceS);
        Subject subjectS = new(worldS, sourceS, 5);
        ObserverHandle sObs = O(worldS, 1);
        ObserverTruth truthS1 = Register(subjectS, truthS, sObs, new[] { s1 }, new[] { s2 }, log, prefix + ".stale.setup");
        HashSet<Relation> oldS = truthS.Relations(truthS1.Visible, truthS1.Preload);
        TruthDelta[] v8 =
        {
            new TruthDelta(s1, new[] { se5 }, new[] { se1 }),
            new TruthDelta(s2, new[] { se6 }, Array.Empty<EntityHandle>()),
            new TruthDelta(s3, new[] { se7 }, new[] { se3 })
        };
        truthS.Advance(8, v8);
        SubscriptionDiff diffS = MakeDiff(worldS, new[] { s1 }, new[] { s2 }, new[] { s1, s3 }, new[] { s2 });
        ObserverSubscriptionUpdate[] updatesS =
        {
            new ObserverSubscriptionUpdate(sObs, MakeCells(new[] { s1, s3 }, new[] { s2 }), diffS)
        };
        subjectS.ClearBatches();
        ReadMark markS = new(subjectS);
        log.Expect(subjectS.ApplyVersion(8, ToProduct(v8), updatesS) == MemberDispatchStatus.SnapshotStale, prefix + ".stale.status");
        ExpectNoSnapshotReads(subjectS, markS, log, prefix + ".stale");
        log.Expect(subjectS.LastPublishedVersion == 5 && subjectS.LocalRebuilds == 0 && subjectS.Batches.Count == 0, prefix + ".stale.unchanged");
        CheckLocalState(subjectS, sObs, 5, oldS, log, prefix + ".stale");
        log.Expect(truthS1.Accumulator.SetEquals(oldS), prefix + ".stale.accumulator");

        truthS.LoadInto(sourceS);
        subjectS.ClearBatches();
        markS = new(subjectS);
        long sRebuilds = subjectS.LocalRebuilds;
        long sBatches = subjectS.BatchCount;
        log.Expect(subjectS.ApplyVersion(8, ToProduct(v8), updatesS) == MemberDispatchStatus.Applied, prefix + ".staleRetry.status");
        ExpectReads(subjectS, markS, new[] { s1, s2, s3 }, log, prefix + ".staleRetry");
        truthS1.Visible.Clear();
        truthS1.Visible.Add(s1);
        truthS1.Visible.Add(s3);
        HashSet<Relation> newS = truthS.Relations(truthS1.Visible, truthS1.Preload);
        ExpectSingleBatch(subjectS, sObs, truthS1.Accumulator, newS, 8, MemberFlowKind.Rebuild, log, prefix + ".staleRetry.s");
        CheckLocalState(subjectS, sObs, 8, newS, log, prefix + ".staleRetry.s");
        log.Expect(subjectS.LastPublishedVersion == 8 && subjectS.LocalRebuilds == sRebuilds + 1 && subjectS.BatchCount == sBatches + 1, prefix + ".staleRetry.counters");

        WorldSession worldBad = new(14, 504);
        WorldTruth badTruth = new(worldBad, 1);
        EntityHandle badForeign = new(new WorldSession(99, 2), 0, 1);
        badTruth.SetCell(C(1), badForeign);
        CountingSnapshotSource badSource = new();
        badTruth.LoadInto(badSource);
        Subject badSubject = new(worldBad, badSource, 0);
        ObserverHandle badObs = O(worldBad, 1);
        ObserverSubscriptionUpdate[] badUpdates =
        {
            new ObserverSubscriptionUpdate(badObs, MakeCells(new[] { C(1) }, Array.Empty<CellKey>()), null)
        };
        badSubject.ClearBatches();
        log.Expect(badSubject.ApplyVersion(1, Array.Empty<CellMemberDelta>(), badUpdates) == MemberDispatchStatus.InvalidInput, prefix + ".badSnapshot.status");
        log.Expect(badSubject.ObserverCount == 0 && badSubject.LastPublishedVersion == 0 && badSubject.LocalRebuilds == 0 && badSubject.Batches.Count == 0, prefix + ".badSnapshot.unchanged");

        string rePrefix = "apply.callback";
        WorldSession worldR = new(14, 505);
        WorldTruth truthR = new(worldR, 1);
        CellKey rc1 = C(1);
        EntityHandle re1 = E(worldR, 1);
        EntityHandle re2 = E(worldR, 2);
        EntityHandle re3 = E(worldR, 3);
        truthR.SetCell(rc1, re1);
        CountingSnapshotSource sourceR = new();
        truthR.LoadInto(sourceR);
        Subject subjectR = new(worldR, sourceR, 1);
        ObserverHandle ra = O(worldR, 1);
        ObserverHandle rb = O(worldR, 2);
        ObserverTruth truthRA = Register(subjectR, truthR, ra, new[] { rc1 }, Array.Empty<CellKey>(), log, rePrefix + ".init.a");
        ObserverTruth truthRB = Register(subjectR, truthR, rb, new[] { rc1 }, Array.Empty<CellKey>(), log, rePrefix + ".init.b");
        int hookCalls = 0;
        bool sawCommitted = false;
        List<MemberDispatchStatus> nested = new();
        subjectR.Hook = (observer, version, kind, changes) =>
        {
            if (version != 2)
            {
                return;
            }
            hookCalls++;
            if (observer == ra)
            {
                bool aState = subjectR.TryGetLocalState(ra, out ObserverLocalSnapshot? stateA) && stateA is not null &&
                    stateA.Version == 2 && stateA.Contains(rc1, re1, MemberBand.PreloadOnly) &&
                    stateA.Contains(rc1, re2, MemberBand.PreloadOnly);
                bool bState = subjectR.TryGetLocalState(rb, out ObserverLocalSnapshot? stateB) && stateB is not null &&
                    stateB.Version == 2 && stateB.Contains(rc1, re1, MemberBand.Visible) &&
                    stateB.Contains(rc1, re2, MemberBand.Visible);
                sawCommitted = aState && bState && subjectR.LastPublishedVersion == 2;
                TruthDelta[] nestedDelta = { new TruthDelta(rc1, new[] { re3 }, Array.Empty<EntityHandle>()) };
                nested.Add(subjectR.ApplyVersion(2, ToProduct(nestedDelta), Array.Empty<ObserverSubscriptionUpdate>()));
                nested.Add(subjectR.ApplyVersion(3, ToProduct(nestedDelta), Array.Empty<ObserverSubscriptionUpdate>()));
                nested.Add(subjectR.PublishVersion(3, ToProduct(nestedDelta)));
                nested.Add(subjectR.UpdateSubscription(ra, 2, MakeCells(Array.Empty<CellKey>(), new[] { rc1 }), null));
                nested.Add(subjectR.RegisterObserver(O(worldR, 9), 2, MakeCells(new[] { rc1 }, Array.Empty<CellKey>())));
                nested.Add(subjectR.RemoveObserver(ra));
            }
        };
        TruthDelta[] rv2 = { new TruthDelta(rc1, new[] { re2 }, Array.Empty<EntityHandle>()) };
        truthR.Advance(2, rv2);
        truthR.LoadInto(sourceR);
        SubscriptionDiff diffRA = MakeDiff(worldR, new[] { rc1 }, Array.Empty<CellKey>(), Array.Empty<CellKey>(), new[] { rc1 });
        ObserverSubscriptionUpdate[] rUpdates2 =
        {
            new ObserverSubscriptionUpdate(ra, MakeCells(Array.Empty<CellKey>(), new[] { rc1 }), diffRA)
        };
        subjectR.ClearBatches();
        ReadMark markR = new(subjectR);
        long rBatches = subjectR.BatchCount;
        log.Expect(subjectR.ApplyVersion(2, ToProduct(rv2), rUpdates2) == MemberDispatchStatus.Applied, rePrefix + ".v2.status");
        subjectR.Hook = null;
        ExpectNoSnapshotReads(subjectR, markR, log, rePrefix + ".v2");
        log.Expect(hookCalls == 2, rePrefix + ".hook.twoObservers");
        log.Expect(sawCommitted, rePrefix + ".hook.sameVersionCommitted");
        log.Expect(nested.Count == 6, rePrefix + ".hook.nestedCount");
        bool allReentrant = true;
        foreach (MemberDispatchStatus status in nested)
        {
            if (status != MemberDispatchStatus.Reentrant)
            {
                allReentrant = false;
            }
        }
        log.Expect(allReentrant, rePrefix + ".hook.allReentrant");
        log.Expect(subjectR.ObserverCount == 2 && subjectR.LastPublishedVersion == 2, rePrefix + ".hook.noMutation");
        log.Expect(subjectR.BatchCount == rBatches + 2, rePrefix + ".hook.batchCount");
        truthRA.Visible.Clear();
        truthRA.Preload.Add(rc1);
        HashSet<Relation> rNewA = truthR.Relations(truthRA.Visible, truthRA.Preload);
        HashSet<Relation> rNewB = truthR.Relations(truthRB.Visible, truthRB.Preload);
        ExpectSingleBatch(subjectR, ra, truthRA.Accumulator, rNewA, 2, MemberFlowKind.Delta, log, rePrefix + ".v2.a");
        ExpectSingleBatch(subjectR, rb, truthRB.Accumulator, rNewB, 2, MemberFlowKind.Delta, log, rePrefix + ".v2.b");
        log.Expect(subjectR.Batches.Count == 2, rePrefix + ".v2.onlyAB");
        CheckLocalState(subjectR, ra, 2, rNewA, log, rePrefix + ".v2.a");
        CheckLocalState(subjectR, rb, 2, rNewB, log, rePrefix + ".v2.b");
        truthRA.Version = 2;
        truthRB.Version = 2;

        TruthDelta[] rv3 = { new TruthDelta(rc1, new[] { re3 }, Array.Empty<EntityHandle>()) };
        truthR.Advance(3, rv3);
        truthR.LoadInto(sourceR);
        SubscriptionDiff diffRB = MakeDiff(worldR, new[] { rc1 }, Array.Empty<CellKey>(), Array.Empty<CellKey>(), new[] { rc1 });
        ObserverSubscriptionUpdate[] rUpdates3 =
        {
            new ObserverSubscriptionUpdate(rb, MakeCells(Array.Empty<CellKey>(), new[] { rc1 }), diffRB)
        };
        subjectR.ClearBatches();
        markR = new(subjectR);
        log.Expect(subjectR.ApplyVersion(3, ToProduct(rv3), rUpdates3) == MemberDispatchStatus.Applied, rePrefix + ".v3.status");
        ExpectNoSnapshotReads(subjectR, markR, log, rePrefix + ".v3");
        truthRB.Visible.Clear();
        truthRB.Preload.Add(rc1);
        rNewA = truthR.Relations(truthRA.Visible, truthRA.Preload);
        rNewB = truthR.Relations(truthRB.Visible, truthRB.Preload);
        ExpectSingleBatch(subjectR, ra, truthRA.Accumulator, rNewA, 3, MemberFlowKind.Delta, log, rePrefix + ".v3.a");
        ExpectSingleBatch(subjectR, rb, truthRB.Accumulator, rNewB, 3, MemberFlowKind.Delta, log, rePrefix + ".v3.b");
        log.Expect(subjectR.Batches.Count == 2, rePrefix + ".v3.onlyAB");
        CheckLocalState(subjectR, ra, 3, rNewA, log, rePrefix + ".v3.a");
        CheckLocalState(subjectR, rb, 3, rNewB, log, rePrefix + ".v3.b");
    }

    private static void RunFaultCombinedDropNetChange(FaultMode fault, CheckLog log)
    {
        WorldSession world = new(14, 601);
        WorldTruth truth = new(world, 1);
        CellKey c1 = C(1);
        EntityHandle e1 = E(world, 1);
        EntityHandle e2 = E(world, 2);
        truth.SetCell(c1, e1);
        CountingSnapshotSource source = new();
        truth.LoadInto(source);
        Subject subject = new(world, source, 1);
        ObserverHandle a = O(world, 1);
        subject.RegisterObserver(a, 1, MakeCells(new[] { c1 }, Array.Empty<CellKey>()));
        ObserverTruth truthA = new(1, new[] { c1 }, Array.Empty<CellKey>());
        truthA.Accumulator.UnionWith(truth.Relations(truthA.Visible, truthA.Preload));
        subject.Fault = fault;
        subject.FaultObserver = a;
        TruthDelta[] deltas = { new TruthDelta(c1, new[] { e2 }, Array.Empty<EntityHandle>()) };
        truth.Advance(2, deltas);
        truth.LoadInto(source);
        SubscriptionDiff diff = MakeDiff(world, new[] { c1 }, Array.Empty<CellKey>(), Array.Empty<CellKey>(), new[] { c1 });
        ObserverSubscriptionUpdate[] updates =
        {
            new ObserverSubscriptionUpdate(a, MakeCells(Array.Empty<CellKey>(), new[] { c1 }), diff)
        };
        truthA.Visible.Clear();
        truthA.Preload.Add(c1);
        subject.ClearBatches();
        subject.ApplyVersion(2, ToProduct(deltas), updates);
        ExpectSingleBatch(subject, a, truthA.Accumulator, truth.Relations(truthA.Visible, truthA.Preload), 2, MemberFlowKind.Delta, log, "fault.apply");
    }

    private static void RunFaultCombinedExtraOldCellRead(FaultMode fault, CheckLog log)
    {
        WorldSession world = new(14, 602);
        WorldTruth truth = new(world, 1);
        CellKey c1 = C(1);
        CellKey c2 = C(2);
        CellKey c4 = C(4);
        EntityHandle e1 = E(world, 1);
        EntityHandle e2 = E(world, 2);
        EntityHandle e4 = E(world, 4);
        EntityHandle e5 = E(world, 5);
        truth.SetCell(c1, e1);
        truth.SetCell(c2, e2);
        truth.SetCell(c4, e4);
        CountingSnapshotSource source = new();
        truth.LoadInto(source);
        Subject subject = new(world, source, 1);
        ObserverHandle a = O(world, 1);
        subject.RegisterObserver(a, 1, MakeCells(new[] { c1, c2 }, Array.Empty<CellKey>()));
        ObserverTruth truthA = new(1, new[] { c1, c2 }, Array.Empty<CellKey>());
        truthA.Accumulator.UnionWith(truth.Relations(truthA.Visible, truthA.Preload));
        subject.Fault = fault;
        subject.FaultObserver = a;
        subject.FaultCell = c2;
        TruthDelta[] deltas = { new TruthDelta(c1, new[] { e5 }, Array.Empty<EntityHandle>()) };
        truth.Advance(2, deltas);
        truth.LoadInto(source);
        ObserverSubscriptionUpdate[] updates =
        {
            new ObserverSubscriptionUpdate(a, MakeCells(new[] { c2 }, new[] { c1 }), null)
        };
        truthA.Visible.Clear();
        truthA.Visible.Add(c2);
        truthA.Preload.Add(c1);
        subject.ClearBatches();
        ReadMark mark = new(subject);
        subject.ApplyVersion(2, ToProduct(deltas), updates);
        ExpectReads(subject, mark, Array.Empty<CellKey>(), log, "fault.apply.extra");
        ExpectSingleBatch(subject, a, truthA.Accumulator, truth.Relations(truthA.Visible, truthA.Preload), 2, MemberFlowKind.Delta, log, "fault.apply.extra");
    }

    private static void RunFaultCombinedCorruptBandSwitch(FaultMode fault, CheckLog log)
    {
        WorldSession world = new(14, 603);
        WorldTruth truth = new(world, 1);
        CellKey c4 = C(4);
        EntityHandle e4 = E(world, 4);
        EntityHandle e7 = E(world, 7);
        truth.SetCell(c4, e4);
        CountingSnapshotSource source = new();
        truth.LoadInto(source);
        Subject subject = new(world, source, 1);
        ObserverHandle a = O(world, 1);
        subject.RegisterObserver(a, 1, MakeCells(new[] { c4 }, Array.Empty<CellKey>()));
        ObserverTruth truthA = new(1, new[] { c4 }, Array.Empty<CellKey>());
        truthA.Accumulator.UnionWith(truth.Relations(truthA.Visible, truthA.Preload));
        subject.Fault = fault;
        subject.FaultObserver = a;
        subject.FaultCell = c4;
        TruthDelta[] deltas = { new TruthDelta(c4, new[] { e7 }, new[] { e4 }) };
        truth.Advance(2, deltas);
        truth.LoadInto(source);
        ObserverSubscriptionUpdate[] updates =
        {
            new ObserverSubscriptionUpdate(a, MakeCells(Array.Empty<CellKey>(), new[] { c4 }), null)
        };
        truthA.Visible.Clear();
        truthA.Preload.Add(c4);
        subject.ClearBatches();
        subject.ApplyVersion(2, ToProduct(deltas), updates);
        ExpectSingleBatch(subject, a, truthA.Accumulator, truth.Relations(truthA.Visible, truthA.Preload), 2, MemberFlowKind.Delta, log, "fault.apply.switch");
    }

    private static void RunFaultCombinedStaleCleanup(FaultMode fault, CheckLog log)
    {
        WorldSession world = new(14, 604);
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
        HashSet<Relation> oldRelations = truth.Relations(new[] { c1 }, Array.Empty<CellKey>());
        subject.Fault = fault;
        subject.FaultObserver = a;
        TruthDelta[] deltas = { new TruthDelta(c1, new[] { e5 }, new[] { e1 }) };
        truth.Advance(3, deltas);
        ObserverSubscriptionUpdate[] updates =
        {
            new ObserverSubscriptionUpdate(a, MakeCells(new[] { c1 }, Array.Empty<CellKey>()), null)
        };
        subject.ClearBatches();
        ReadMark mark = new(subject);
        subject.ApplyVersion(3, ToProduct(deltas), updates);
        ExpectNoSnapshotReads(subject, mark, log, "fault.apply.stale");
        CheckLocalState(subject, a, 1, oldRelations, log, "fault.apply.stale");
    }
}
