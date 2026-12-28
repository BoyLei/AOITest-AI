using System;
using System.Collections.Generic;
using System.Linq;
using WorldSpatial.V1.Contracts;
using WorldSpatial.V1.ObserverChanges;
using WorldSpatial.V1.ObserverSubscriptions;
using WorldSpatial.V1.Ports;

/// <summary>作者对 A14 订阅格净成员分发的正反自测；不替代独立测试。</summary>
internal static class Program
{
    private static readonly WorldSession world = new(14, 201);
    private static int checks;

    /// <summary>可变版本的测试快照源，只按请求格返回成员并统计每格读取次数。</summary>
    private sealed class SnapshotSource : ICellSnapshotSource
    {
        private readonly Dictionary<CellKey, HashSet<EntityHandle>> cells = new();

        public long Version { get; set; }
        public Dictionary<CellKey, int> Reads { get; } = new();

        public void SetCell(CellKey cell, params EntityHandle[] members)
        {
            cells[cell] = new HashSet<EntityHandle>(members);
        }

        public void ReadCell(CellKey cell, List<EntityHandle> destination)
        {
            destination.Clear();
            Reads.TryGetValue(cell, out int count);
            Reads[cell] = count + 1;
            if (cells.TryGetValue(cell, out HashSet<EntityHandle>? members))
            {
                foreach (EntityHandle member in members)
                {
                    destination.Add(member);
                }
            }
        }

        public int ReadsOf(CellKey cell)
        {
            Reads.TryGetValue(cell, out int count);
            return count;
        }
    }

    /// <summary>A13 契约夹具的空白格成员源，仅用于生成合法 SubscriptionDiff。</summary>
    private sealed class A13Source : ICellMemberSource
    {
        public void ReadCell(CellKey cell, List<EntityHandle> destination)
        {
            destination.Clear();
        }
    }

    /// <summary>一次本地成员流批次的事件快照。</summary>
    private sealed class FlowBatch
    {
        public FlowBatch(ObserverHandle observer, long version, MemberFlowKind kind, ObserverMemberChange[] changes)
        {
            Observer = observer;
            Version = version;
            Kind = kind;
            Changes = changes;
        }

        public ObserverHandle Observer { get; }
        public long Version { get; }
        public MemberFlowKind Kind { get; }
        public ObserverMemberChange[] Changes { get; }
    }

    /// <summary>记录本地成员流回调的批次列表。</summary>
    private sealed class FlowRecorder
    {
        public List<FlowBatch> Batches { get; } = new();

        public void Add(ObserverHandle observer, long version, MemberFlowKind kind, ReadOnlySpan<ObserverMemberChange> changes)
        {
            Batches.Add(new FlowBatch(observer, version, kind, changes.ToArray()));
        }

        public void Clear()
        {
            Batches.Clear();
        }
    }

    private static CellKey C(int x, int z = 0)
    {
        return new CellKey(IndexLayer.Coarse, x, z);
    }

    private static EntityHandle E(int slot, long generation = 1)
    {
        return new EntityHandle(world, slot, generation);
    }

    private static ObserverHandle O(int slot, long generation = 1)
    {
        return new ObserverHandle(world, slot, generation);
    }

    private static SubscriptionCellSet Cells(CellKey[] visible, CellKey[] preload)
    {
        return SubscriptionCellResolver.ResolveKnownSets(visible, preload);
    }

    private static void Expect(bool value, string label)
    {
        if (!value)
        {
            throw new InvalidOperationException(label);
        }
        checks++;
    }

    private static bool HasChange(FlowBatch batch, CellKey cell, EntityHandle entity, MemberBand band, bool added)
    {
        foreach (ObserverMemberChange change in batch.Changes)
        {
            if (change.Cell == cell && change.Entity == entity && change.Band == band && change.Added == added)
            {
                return true;
            }
        }
        return false;
    }

    private static ObserverLocalSnapshot State(ObserverChangeDispatcher dispatcher, ObserverHandle observer)
    {
        if (!dispatcher.TryGetLocalState(observer, out ObserverLocalSnapshot? snapshot) || snapshot is null)
        {
            throw new InvalidOperationException("缺少观察者本地状态");
        }
        return snapshot;
    }

    private static SubscriptionDiff MakeDiff(SubscriptionCellSet before, SubscriptionCellSet after)
    {
        ObserverSubscriptionRegistry registry = new(world, 8, new A13Source(), ignored => false);
        ObserverHandle handle = registry.RegisterObserver(before.VisibleCells.ToArray(), before.PreloadOnlyCells.ToArray());
        SubscriptionUpdateResult result = registry.UpdateObserver(handle, after.VisibleCells.ToArray(), after.PreloadOnlyCells.ToArray());
        Expect(result.Succeeded, "A13 diff fixture update succeeded");
        return result.Diff;
    }

    private static int Main()
    {
        try
        {
            RegisterSnapshotAndIsolation();
            StaticCameraMonsterMove();
            SameVersionRoundtripAndReplay();
            FirstSubscribeSameFrameNoDouble();
            SubscriptionDiffAndEnteringCells();
            O02SameBeatBandAndMemberChange();
            MissedVersionLocalRebuild();
            ReentrancyGuardAndSameVersionRead();
            GenerationMultiCellAndInvalidInputs();
            RemoveAndUnrelatedObserverIsolation();
            Console.WriteLine("PASS A14 SelfTest checks=" + checks);
            return 0;
        }
        catch (Exception error)
        {
            Console.Error.WriteLine("FAIL A14 SelfTest after checks=" + checks + ": " + error.Message);
            Console.Error.WriteLine(error);
            return 1;
        }
    }

    private static void RegisterSnapshotAndIsolation()
    {
        SnapshotSource source = new() { Version = 0 };
        source.SetCell(C(1), E(1));
        source.SetCell(C(2), E(1), E(2));
        source.SetCell(C(3), E(3));
        source.SetCell(C(9), E(9));
        FlowRecorder recorder = new();
        ObserverChangeDispatcher dispatcher = new(world, source);
        dispatcher.MemberFlow += recorder.Add;
        ObserverHandle a = O(1);
        SubscriptionCellSet cellsA = Cells(new[] { C(1), C(2) }, new[] { C(3) });
        Expect(dispatcher.RegisterObserver(a, 0, cellsA) == MemberDispatchStatus.Applied, "register A applied");
        Expect(recorder.Batches.Count == 1 && recorder.Batches[0].Observer == a && recorder.Batches[0].Kind == MemberFlowKind.Snapshot, "A snapshot flow");
        FlowBatch snapshot = recorder.Batches[0];
        Expect(snapshot.Version == 0 && snapshot.Changes.Length == 4, "snapshot relation count");
        Expect(HasChange(snapshot, C(1), E(1), MemberBand.Visible, true), "C1 E1 visible");
        Expect(HasChange(snapshot, C(2), E(1), MemberBand.Visible, true) && HasChange(snapshot, C(2), E(2), MemberBand.Visible, true), "C2 members visible");
        Expect(HasChange(snapshot, C(3), E(3), MemberBand.PreloadOnly, true) && !HasChange(snapshot, C(3), E(3), MemberBand.Visible, true), "C3 preload only");
        Expect(dispatcher.SnapshotCellReads == 3 && source.ReadsOf(C(1)) == 1 && source.ReadsOf(C(2)) == 1 && source.ReadsOf(C(3)) == 1, "reads only subscribed cells");
        Expect(State(dispatcher, a).Members.Count == 4 && State(dispatcher, a).Contains(C(3), E(3), MemberBand.PreloadOnly), "local snapshot contents");

        Expect(dispatcher.RegisterObserver(a, 0, cellsA) == MemberDispatchStatus.Unchanged, "repeat register idempotent");
        Expect(recorder.Batches.Count == 1 && dispatcher.SnapshotCellReads == 3, "repeat register no event/read");
        Expect(dispatcher.RegisterObserver(a, 0, Cells(new[] { C(1) }, Array.Empty<CellKey>())) == MemberDispatchStatus.Conflict, "different cells conflict");

        ObserverHandle b = O(2);
        Expect(dispatcher.RegisterObserver(b, 0, Cells(new[] { C(9) }, Array.Empty<CellKey>())) == MemberDispatchStatus.Applied, "register B applied");
        Expect(recorder.Batches.Count == 2 && recorder.Batches[1].Observer == b && recorder.Batches[1].Changes.Length == 1, "B own snapshot flow");
        Expect(State(dispatcher, b).Contains(C(9), E(9), MemberBand.Visible) && dispatcher.ObserverCount == 2, "B local state");

        ObserverHandle unknown = O(99);
        Expect(dispatcher.RegisterObserver(new ObserverHandle(new WorldSession(999, 1), 0, 1), 0, cellsA) == MemberDispatchStatus.InvalidObserver, "foreign observer invalid");
        Expect(dispatcher.RegisterObserver(new ObserverHandle(world, -1, 1), 0, cellsA) == MemberDispatchStatus.InvalidObserver, "negative slot observer invalid");
        Expect(dispatcher.RegisterObserver(new ObserverHandle(world, 0, 0), 0, cellsA) == MemberDispatchStatus.InvalidObserver, "zero generation observer invalid");
        Expect(!dispatcher.TryGetLocalState(unknown, out _), "unknown observer no state");
        Expect(dispatcher.RegisterObserver(O(6), 1, cellsA) == MemberDispatchStatus.VersionMismatch, "snapshot version mismatch");
        Expect(dispatcher.RegisterObserver(O(5), 0, null!) == MemberDispatchStatus.InvalidInput, "null cells invalid");
    }

    private static void StaticCameraMonsterMove()
    {
        SnapshotSource source = new() { Version = 1 };
        source.SetCell(C(7), E(1), E(2), E(3));
        source.SetCell(C(8), E(9));
        FlowRecorder recorder = new();
        ObserverChangeDispatcher dispatcher = new(world, source, 1);
        dispatcher.MemberFlow += recorder.Add;
        ObserverHandle a = O(1);
        ObserverHandle b = O(2);
        ObserverHandle c = O(3);
        Expect(dispatcher.RegisterObserver(a, 1, Cells(new[] { C(7) }, Array.Empty<CellKey>())) == MemberDispatchStatus.Applied, "A visible cell7");
        Expect(dispatcher.RegisterObserver(b, 1, Cells(Array.Empty<CellKey>(), new[] { C(7) })) == MemberDispatchStatus.Applied, "B preload cell7");
        Expect(dispatcher.RegisterObserver(c, 1, Cells(new[] { C(8) }, Array.Empty<CellKey>())) == MemberDispatchStatus.Applied, "C visible cell8");
        recorder.Clear();
        long readsBefore = dispatcher.SnapshotCellReads;
        CellMemberDelta[] deltas = new[] { new CellMemberDelta(C(7), new[] { E(4) }, new[] { E(1) }) };
        Expect(dispatcher.PublishVersion(2, deltas) == MemberDispatchStatus.Applied, "publish 2 applied");
        Expect(recorder.Batches.Count == 2, "only A and B receive flows");
        FlowBatch batchA = recorder.Batches.Single(x => x.Observer == a);
        FlowBatch batchB = recorder.Batches.Single(x => x.Observer == b);
        Expect(batchA.Kind == MemberFlowKind.Delta && batchA.Version == 2 && batchA.Changes.Length == 2, "A net delta two entries");
        Expect(HasChange(batchA, C(7), E(1), MemberBand.Visible, false) && HasChange(batchA, C(7), E(4), MemberBand.Visible, true), "A band delta");
        Expect(batchB.Kind == MemberFlowKind.Delta && batchB.Version == 2 && batchB.Changes.Length == 2, "B net delta two entries");
        Expect(HasChange(batchB, C(7), E(1), MemberBand.PreloadOnly, false) && HasChange(batchB, C(7), E(4), MemberBand.PreloadOnly, true), "B preload delta");
        Expect(!recorder.Batches.Any(x => x.Observer == c), "unrelated observer no push");
        Expect(dispatcher.SnapshotCellReads == readsBefore, "continuous delta no snapshot rescan");
        ObserverLocalSnapshot stateA = State(dispatcher, a);
        Expect(stateA.Version == 2 && stateA.CountMembers(C(7), MemberBand.Visible) == 3, "A local updated");
        Expect(stateA.Contains(C(7), E(2), MemberBand.Visible) && stateA.Contains(C(7), E(3), MemberBand.Visible) && stateA.Contains(C(7), E(4), MemberBand.Visible), "unchanged members remain");
        Expect(!stateA.Contains(C(7), E(1), MemberBand.Visible), "removed member gone");
        Expect(State(dispatcher, c).Version == 2 && State(dispatcher, c).Contains(C(8), E(9), MemberBand.Visible), "C cursor advanced without flow");
    }

    private static void SameVersionRoundtripAndReplay()
    {
        SnapshotSource source = new() { Version = 1 };
        source.SetCell(C(1), E(1));
        FlowRecorder recorder = new();
        ObserverChangeDispatcher dispatcher = new(world, source, 1);
        dispatcher.MemberFlow += recorder.Add;
        ObserverHandle a = O(1);
        SubscriptionCellSet cells = Cells(new[] { C(1) }, Array.Empty<CellKey>());
        Expect(dispatcher.RegisterObserver(a, 1, cells) == MemberDispatchStatus.Applied, "register baseline");
        recorder.Clear();
        CellMemberDelta[] roundtrip = new[]
        {
            new CellMemberDelta(C(1), Array.Empty<EntityHandle>(), new[] { E(2) }),
            new CellMemberDelta(C(1), new[] { E(2) }, Array.Empty<EntityHandle>())
        };
        Expect(dispatcher.PublishVersion(2, roundtrip) == MemberDispatchStatus.Applied, "roundtrip publish applied");
        Expect(recorder.Batches.Count == 0 && State(dispatcher, a).Version == 2 && !State(dispatcher, a).Contains(C(1), E(2), MemberBand.Visible), "roundtrip zero flow and zero member");
        CellMemberDelta[] add = new[] { new CellMemberDelta(C(1), new[] { E(2) }, Array.Empty<EntityHandle>()) };
        Expect(dispatcher.PublishVersion(3, add) == MemberDispatchStatus.Applied, "add publish applied");
        Expect(recorder.Batches.Count == 1 && recorder.Batches[0].Changes.Length == 1 && HasChange(recorder.Batches[0], C(1), E(2), MemberBand.Visible, true), "add flow once");
        Expect(dispatcher.PublishVersion(3, add) == MemberDispatchStatus.Unchanged, "same version replay unchanged");
        Expect(dispatcher.PublishVersion(2, roundtrip) == MemberDispatchStatus.Unchanged, "older replay unchanged");
        Expect(recorder.Batches.Count == 1 && State(dispatcher, a).Version == 3 && State(dispatcher, a).CountMembers(C(1), MemberBand.Visible) == 2, "replay no duplicate event or relation");
        Expect(dispatcher.PublishVersion(4, Array.Empty<CellMemberDelta>()) == MemberDispatchStatus.Applied, "empty version publish advances");
        Expect(recorder.Batches.Count == 1 && State(dispatcher, a).Version == 4 && State(dispatcher, a).CountMembers(C(1), MemberBand.Visible) == 2, "empty publish no flow");
    }

    private static void FirstSubscribeSameFrameNoDouble()
    {
        // Publish first, then new observer snapshot at the same published version.
        SnapshotSource source = new() { Version = 9 };
        source.SetCell(C(7), E(1));
        FlowRecorder recorder = new();
        ObserverChangeDispatcher dispatcher = new(world, source, 9);
        dispatcher.MemberFlow += recorder.Add;
        ObserverHandle a = O(1);
        SubscriptionCellSet cell7 = Cells(new[] { C(7) }, Array.Empty<CellKey>());
        Expect(dispatcher.RegisterObserver(a, 9, cell7) == MemberDispatchStatus.Applied, "existing observer at 9");
        recorder.Clear();
        source.Version = 10;
        source.SetCell(C(7), E(4));
        CellMemberDelta[] deltas = new[] { new CellMemberDelta(C(7), new[] { E(4) }, new[] { E(1) }) };
        Expect(dispatcher.PublishVersion(10, deltas) == MemberDispatchStatus.Applied, "publish 10");
        Expect(recorder.Batches.Count == 1 && recorder.Batches[0].Observer == a && recorder.Batches[0].Kind == MemberFlowKind.Delta, "A gets delta 10");
        ObserverHandle n = O(2);
        Expect(dispatcher.RegisterObserver(n, 10, cell7) == MemberDispatchStatus.Applied, "new observer subscribes at 10");
        Expect(recorder.Batches.Count == 2, "new observer gets own snapshot flow only");
        FlowBatch newBatch = recorder.Batches[1];
        Expect(newBatch.Observer == n && newBatch.Kind == MemberFlowKind.Snapshot && newBatch.Changes.Length == 1, "snapshot contains only post-delta member");
        Expect(HasChange(newBatch, C(7), E(4), MemberBand.Visible, true) && !HasChange(newBatch, C(7), E(1), MemberBand.Visible, false), "snapshot not double applied");
        Expect(State(dispatcher, n).CountMembers(C(7), MemberBand.Visible) == 1 && State(dispatcher, n).Contains(C(7), E(4), MemberBand.Visible) && !State(dispatcher, n).Contains(C(7), E(1), MemberBand.Visible), "new observer local count once");
        recorder.Clear();
        Expect(dispatcher.PublishVersion(10, deltas) == MemberDispatchStatus.Unchanged && recorder.Batches.Count == 0, "same frame replay does not reapply to new observer");

        // Register at the upcoming version before PublishVersion.
        SnapshotSource source2 = new() { Version = 9 };
        source2.SetCell(C(7), E(1));
        FlowRecorder recorder2 = new();
        ObserverChangeDispatcher dispatcher2 = new(world, source2, 9);
        dispatcher2.MemberFlow += recorder2.Add;
        ObserverHandle a2 = O(3);
        Expect(dispatcher2.RegisterObserver(a2, 9, cell7) == MemberDispatchStatus.Applied, "existing A2 at 9");
        recorder2.Clear();
        source2.Version = 10;
        source2.SetCell(C(7), E(4));
        ObserverHandle m = O(4);
        Expect(dispatcher2.RegisterObserver(m, 10, cell7) == MemberDispatchStatus.Applied, "new M pre-registers at 10");
        Expect(recorder2.Batches.Count == 1 && recorder2.Batches[0].Observer == m && recorder2.Batches[0].Kind == MemberFlowKind.Snapshot, "M snapshot once");
        recorder2.Clear();
        Expect(dispatcher2.PublishVersion(10, deltas) == MemberDispatchStatus.Applied, "publish 10 after pre-register");
        Expect(recorder2.Batches.Count == 1 && recorder2.Batches[0].Observer == a2 && recorder2.Batches[0].Kind == MemberFlowKind.Delta, "M skipped because snapshot already at 10");
        Expect(State(dispatcher2, m).CountMembers(C(7), MemberBand.Visible) == 1 && State(dispatcher2, m).Contains(C(7), E(4), MemberBand.Visible), "M no double count");
    }

    private static void SubscriptionDiffAndEnteringCells()
    {
        SnapshotSource source = new() { Version = 1 };
        source.SetCell(C(1), E(1));
        source.SetCell(C(2), E(2));
        source.SetCell(C(3), E(3));
        source.SetCell(C(4), E(4));
        FlowRecorder recorder = new();
        ObserverChangeDispatcher dispatcher = new(world, source, 1);
        dispatcher.MemberFlow += recorder.Add;
        ObserverHandle a = O(1);
        SubscriptionCellSet oldCells = Cells(new[] { C(1) }, new[] { C(2) });
        Expect(dispatcher.RegisterObserver(a, 1, oldCells) == MemberDispatchStatus.Applied, "register old cells");
        recorder.Clear();
        long reads = dispatcher.SnapshotCellReads;

        SubscriptionCellSet promoted = Cells(new[] { C(1), C(2) }, Array.Empty<CellKey>());
        SubscriptionDiff diff = MakeDiff(oldCells, promoted);
        Expect(dispatcher.UpdateSubscription(a, 1, promoted, diff) == MemberDispatchStatus.Applied, "U->V diff applied");
        Expect(recorder.Batches.Count == 1 && recorder.Batches[0].Kind == MemberFlowKind.Delta && recorder.Batches[0].Version == 1, "conversion one batch");
        FlowBatch bandBatch = recorder.Batches[0];
        Expect(bandBatch.Changes.Length == 2 && HasChange(bandBatch, C(2), E(2), MemberBand.PreloadOnly, false) && HasChange(bandBatch, C(2), E(2), MemberBand.Visible, true), "preload to visible net relation change");
        Expect(dispatcher.SnapshotCellReads == reads, "band conversion no snapshot read");
        Expect(State(dispatcher, a).Contains(C(2), E(2), MemberBand.Visible) && !State(dispatcher, a).Contains(C(2), E(2), MemberBand.PreloadOnly), "local band updated");

        recorder.Clear();
        SubscriptionDiff reverse = MakeDiff(promoted, oldCells);
        Expect(dispatcher.UpdateSubscription(a, 1, oldCells, reverse) == MemberDispatchStatus.Applied, "V->U diff applied");
        Expect(recorder.Batches.Count == 1 && recorder.Batches[0].Changes.Length == 2 && HasChange(recorder.Batches[0], C(2), E(2), MemberBand.Visible, false) && HasChange(recorder.Batches[0], C(2), E(2), MemberBand.PreloadOnly, true), "visible to preload net relation change");
        Expect(dispatcher.SnapshotCellReads == reads, "reverse conversion no snapshot read");

        recorder.Clear();
        Expect(dispatcher.UpdateSubscription(a, 1, promoted, SubscriptionDiff.Empty) == MemberDispatchStatus.InvalidInput, "mismatched diff rejected");
        Expect(recorder.Batches.Count == 0 && State(dispatcher, a).Contains(C(2), E(2), MemberBand.PreloadOnly) && !State(dispatcher, a).Contains(C(2), E(2), MemberBand.Visible), "rejected diff leaves state");
        Expect(dispatcher.UpdateSubscription(a, 1, oldCells, null) == MemberDispatchStatus.Unchanged, "same cells unchanged");
        Expect(dispatcher.UpdateSubscription(a, 0, oldCells, null) == MemberDispatchStatus.VersionMismatch, "older version mismatch");

        Expect(dispatcher.UpdateSubscription(a, 1, promoted, null) == MemberDispatchStatus.Applied, "null diff conversion applied");
        Expect(State(dispatcher, a).Contains(C(2), E(2), MemberBand.Visible), "converted via derived diff");

        // Entering cells at a newer consistent snapshot rebuild this observer only.
        recorder.Clear();
        source.Version = 2;
        long builds = dispatcher.LocalRebuilds;
        long beforeEnterReads = dispatcher.SnapshotCellReads;
        SubscriptionCellSet newer = Cells(new[] { C(1), C(3) }, Array.Empty<CellKey>());
        Expect(dispatcher.UpdateSubscription(a, 2, newer, null) == MemberDispatchStatus.Applied, "catch-up subscription rebuild applied");
        Expect(dispatcher.LocalRebuilds == builds + 1, "subscription catch-up counted as local rebuild");
        Expect(dispatcher.SnapshotCellReads == beforeEnterReads + 2, "rebuild reads only new subscription cells");
        Expect(recorder.Batches.Count == 1 && recorder.Batches[0].Kind == MemberFlowKind.Rebuild && recorder.Batches[0].Version == 2 && HasChange(recorder.Batches[0], C(3), E(3), MemberBand.Visible, true), "entering cell snapshot flow");

        // Same-version entering cell reads only that cell from snapshot.
        recorder.Clear();
        long sameVersionReads = dispatcher.SnapshotCellReads;
        SubscriptionCellSet withCell4 = Cells(new[] { C(1), C(3), C(4) }, Array.Empty<CellKey>());
        Expect(dispatcher.UpdateSubscription(a, 2, withCell4, null) == MemberDispatchStatus.Applied, "enter cell4 applied");
        Expect(dispatcher.SnapshotCellReads == sameVersionReads + 1, "only entering cell read");
        Expect(recorder.Batches.Count == 1 && recorder.Batches[0].Changes.Length == 1 && HasChange(recorder.Batches[0], C(4), E(4), MemberBand.Visible, true), "entered cell members flow");
        Expect(State(dispatcher, a).Version == 2 && State(dispatcher, a).Contains(C(4), E(4), MemberBand.Visible), "local state has entering cell");

        // Entering snapshot version mismatch is rejected atomically.
        recorder.Clear();
        source.Version = 3;
        Expect(dispatcher.UpdateSubscription(a, 2, Cells(new[] { C(1), C(3), C(4), C(6) }, Array.Empty<CellKey>()), null) == MemberDispatchStatus.VersionMismatch, "entering snapshot version mismatch");
        Expect(recorder.Batches.Count == 0 && !State(dispatcher, a).VisibleCells.Contains(C(6)), "mismatch leaves state");
    }

    private static void O02SameBeatBandAndMemberChange()
    {
        SnapshotSource source = new() { Version = 1 };
        source.SetCell(C(1), E(1));
        source.SetCell(C(2), E(2));
        source.SetCell(C(3), E(3));
        source.SetCell(C(4), E(4));
        source.SetCell(C(5), E(5));
        source.SetCell(C(6), E(6));
        FlowRecorder recorder = new();
        ObserverChangeDispatcher dispatcher = new(world, source, 1);
        dispatcher.MemberFlow += recorder.Add;
        ObserverHandle a = O(1);
        ObserverHandle b = O(2);
        ObserverHandle c = O(3);
        SubscriptionCellSet aInitial = Cells(new[] { C(1), C(2), C(3) }, new[] { C(5) });
        Expect(dispatcher.RegisterObserver(a, 1, aInitial) == MemberDispatchStatus.Applied, "O02 setup A");
        Expect(dispatcher.RegisterObserver(b, 1, Cells(new[] { C(6) }, Array.Empty<CellKey>())) == MemberDispatchStatus.Applied, "O02 setup B");
        Expect(dispatcher.RegisterObserver(c, 1, Cells(new[] { C(4) }, Array.Empty<CellKey>())) == MemberDispatchStatus.Applied, "O02 setup C");
        recorder.Clear();

        source.Version = 2;
        source.SetCell(C(4), E(4));
        SubscriptionCellSet aMoved = Cells(new[] { C(2), C(3), C(4) }, new[] { C(5) });
        SubscriptionDiff movedDiff = MakeDiff(aInitial, aMoved);
        long readsBefore = dispatcher.SnapshotCellReads;
        ObserverSubscriptionUpdate[] updates2 = new[] { new ObserverSubscriptionUpdate(a, aMoved, movedDiff) };
        Expect(dispatcher.ApplyVersion(2, Array.Empty<CellMemberDelta>(), updates2) == MemberDispatchStatus.Applied, "O02 version2 move applied");
        Expect(dispatcher.SnapshotCellReads == readsBefore + 1, "O02 version2 reads only entering cell4");
        Expect(recorder.Batches.Count == 1 && recorder.Batches[0].Observer == a && recorder.Batches[0].Kind == MemberFlowKind.Delta && recorder.Batches[0].Changes.Length == 2, "O02 version2 one net batch for A");
        Expect(HasChange(recorder.Batches[0], C(1), E(1), MemberBand.Visible, false) && HasChange(recorder.Batches[0], C(4), E(4), MemberBand.Visible, true), "O02 version2 leave1 enter4");
        Expect(State(dispatcher, a).Version == 2 && State(dispatcher, a).Contains(C(4), E(4), MemberBand.Visible), "O02 A state v2");

        recorder.Clear();
        source.Version = 3;
        source.SetCell(C(4), E(7));
        SubscriptionCellSet aSwitched = Cells(new[] { C(2), C(3) }, new[] { C(4), C(5) });
        SubscriptionDiff switchDiff = MakeDiff(aMoved, aSwitched);
        long readsV3 = dispatcher.SnapshotCellReads;
        CellMemberDelta[] delta3 = new[] { new CellMemberDelta(C(4), new[] { E(7) }, new[] { E(4) }) };
        ObserverSubscriptionUpdate[] updates3 = new[] { new ObserverSubscriptionUpdate(a, aSwitched, switchDiff) };
        Expect(dispatcher.ApplyVersion(3, delta3, updates3) == MemberDispatchStatus.Applied, "O02 version3 same-beat band+member applied");
        Expect(dispatcher.SnapshotCellReads == readsV3, "O02 V->U plus member delta reads no snapshot cells");
        Expect(recorder.Batches.Count == 2 && !recorder.Batches.Any(x => x.Observer == b), "O02 version3 A and C only, B no push");
        FlowBatch batchA3 = recorder.Batches.Single(x => x.Observer == a);
        Expect(batchA3.Kind == MemberFlowKind.Delta && batchA3.Version == 3 && batchA3.Changes.Length == 2, "O02 A single net batch two relations");
        Expect(HasChange(batchA3, C(4), E(4), MemberBand.Visible, false) && HasChange(batchA3, C(4), E(7), MemberBand.PreloadOnly, true), "O02 A net remove old visible add new preload only");
        Expect(!HasChange(batchA3, C(4), E(4), MemberBand.PreloadOnly, false) && !HasChange(batchA3, C(4), E(7), MemberBand.Visible, true) && !HasChange(batchA3, C(4), E(7), MemberBand.Visible, false), "O02 no intermediate band relation");
        ObserverLocalSnapshot stateA3 = State(dispatcher, a);
        Expect(stateA3.Version == 3 && stateA3.Contains(C(4), E(7), MemberBand.PreloadOnly) && !stateA3.Contains(C(4), E(4), MemberBand.PreloadOnly) && !stateA3.Contains(C(4), E(4), MemberBand.Visible) && !stateA3.Contains(C(4), E(7), MemberBand.Visible), "O02 A local final state no double");
        Expect(stateA3.CountMembers(C(4), MemberBand.PreloadOnly) == 1 && stateA3.CountMembers(C(2), MemberBand.Visible) == 1 && stateA3.CountMembers(C(3), MemberBand.Visible) == 1 && stateA3.CountMembers(C(5), MemberBand.PreloadOnly) == 1, "O02 A counts single hit each");
        FlowBatch batchC3 = recorder.Batches.Single(x => x.Observer == c);
        Expect(batchC3.Changes.Length == 2 && HasChange(batchC3, C(4), E(4), MemberBand.Visible, false) && HasChange(batchC3, C(4), E(7), MemberBand.Visible, true), "O02 C keeps visible band under member delta");
        Expect(State(dispatcher, b).Version == 3 && State(dispatcher, b).CountMembers(C(6), MemberBand.Visible) == 1, "O02 B cursor advanced only");

        recorder.Clear();
        source.Version = 4;
        source.SetCell(C(4), E(8));
        SubscriptionCellSet aBack = Cells(new[] { C(2), C(3), C(4) }, new[] { C(5) });
        SubscriptionDiff backDiff = MakeDiff(aSwitched, aBack);
        long readsV4 = dispatcher.SnapshotCellReads;
        CellMemberDelta[] delta4 = new[] { new CellMemberDelta(C(4), new[] { E(8) }, new[] { E(7) }) };
        ObserverSubscriptionUpdate[] updates4 = new[] { new ObserverSubscriptionUpdate(a, aBack, backDiff) };
        Expect(dispatcher.ApplyVersion(4, delta4, updates4) == MemberDispatchStatus.Applied, "O02 version4 U->V plus member change applied");
        Expect(dispatcher.SnapshotCellReads == readsV4, "O02 U->V plus member delta reads no snapshot cells");
        Expect(recorder.Batches.Count == 2, "O02 version4 A and C batches");
        FlowBatch batchA4 = recorder.Batches.Single(x => x.Observer == a);
        Expect(batchA4.Changes.Length == 2 && HasChange(batchA4, C(4), E(7), MemberBand.PreloadOnly, false) && HasChange(batchA4, C(4), E(8), MemberBand.Visible, true), "O02 A reverse net relation change");
        Expect(State(dispatcher, a).Contains(C(4), E(8), MemberBand.Visible) && State(dispatcher, a).CountMembers(C(4), MemberBand.Visible) == 1 && State(dispatcher, a).CountMembers(C(4), MemberBand.PreloadOnly) == 0, "O02 A local no double at version4");

        recorder.Clear();
        Expect(dispatcher.ApplyVersion(4, delta4, updates4) == MemberDispatchStatus.Unchanged, "O02 replay version4 unchanged");
        Expect(recorder.Batches.Count == 0 && State(dispatcher, a).CountMembers(C(4), MemberBand.Visible) == 1, "O02 replay no duplicate");

        recorder.Clear();
        source.Version = 5;
        source.SetCell(C(6), E(6), E(10));
        ObserverHandle d = O(4);
        ObserverSubscriptionUpdate[] updates5 = new[] { new ObserverSubscriptionUpdate(d, Cells(new[] { C(6) }, Array.Empty<CellKey>())) };
        CellMemberDelta[] delta5 = new[] { new CellMemberDelta(C(6), new[] { E(10) }, Array.Empty<EntityHandle>()) };
        Expect(dispatcher.ApplyVersion(5, delta5, updates5) == MemberDispatchStatus.Applied, "O02 atomic first-sub plus delta applied");
        Expect(recorder.Batches.Count == 2, "O02 version5 B delta and D snapshot batches");
        FlowBatch batchD = recorder.Batches.Single(x => x.Observer == d);
        Expect(batchD.Kind == MemberFlowKind.Snapshot && batchD.Version == 5 && batchD.Changes.Length == 2 && HasChange(batchD, C(6), E(6), MemberBand.Visible, true) && HasChange(batchD, C(6), E(10), MemberBand.Visible, true), "O02 D snapshot includes delta once");
        Expect(State(dispatcher, d).CountMembers(C(6), MemberBand.Visible) == 2, "O02 D no double count");
        FlowBatch batchB5 = recorder.Batches.Single(x => x.Observer == b);
        Expect(batchB5.Kind == MemberFlowKind.Delta && batchB5.Changes.Length == 1 && HasChange(batchB5, C(6), E(10), MemberBand.Visible, true), "O02 B gets delta once");
    }

    private static void MissedVersionLocalRebuild()
    {
        SnapshotSource source = new() { Version = 5 };
        source.SetCell(C(1), E(1));
        source.SetCell(C(2), E(2));
        source.SetCell(C(3), E(3));
        FlowRecorder recorder = new();
        ObserverChangeDispatcher dispatcher = new(world, source, 5);
        dispatcher.MemberFlow += recorder.Add;
        ObserverHandle a = O(1);
        ObserverHandle b = O(2);
        Expect(dispatcher.RegisterObserver(a, 5, Cells(new[] { C(1) }, Array.Empty<CellKey>())) == MemberDispatchStatus.Applied, "A at 5");
        Expect(dispatcher.RegisterObserver(b, 5, Cells(new[] { C(2) }, Array.Empty<CellKey>())) == MemberDispatchStatus.Applied, "B at 5");
        recorder.Clear();
        source.Version = 8;
        source.SetCell(C(1), E(5));
        source.SetCell(C(2), E(9));
        source.SetCell(C(3), E(3));
        ObserverHandle c = O(3);
        Expect(dispatcher.RegisterObserver(c, 8, Cells(new[] { C(3) }, Array.Empty<CellKey>())) == MemberDispatchStatus.Applied, "C already at 8");
        recorder.Clear();
        long reads = dispatcher.SnapshotCellReads;
        long builds = dispatcher.LocalRebuilds;
        CellMemberDelta[] deltas = new[] { new CellMemberDelta(C(1), new[] { E(5) }, new[] { E(1) }) };
        Expect(dispatcher.PublishVersion(8, deltas) == MemberDispatchStatus.Applied, "gap publish applied");
        Expect(dispatcher.SnapshotCellReads == reads + 2, "gap rebuild reads only A/B subscribed cells");
        Expect(dispatcher.LocalRebuilds == builds + 2, "two gap rebuilds");
        Expect(recorder.Batches.Count == 2, "only A and B rebuild flows");
        FlowBatch batchA = recorder.Batches.Single(x => x.Observer == a);
        FlowBatch batchB = recorder.Batches.Single(x => x.Observer == b);
        Expect(batchA.Kind == MemberFlowKind.Rebuild && batchA.Version == 8 && HasChange(batchA, C(1), E(1), MemberBand.Visible, false) && HasChange(batchA, C(1), E(5), MemberBand.Visible, true), "A rebuild from snapshot");
        Expect(batchB.Kind == MemberFlowKind.Rebuild && batchB.Version == 8 && HasChange(batchB, C(2), E(2), MemberBand.Visible, false) && HasChange(batchB, C(2), E(9), MemberBand.Visible, true), "B rebuild resolves its own gap via C2 snapshot");
        Expect(!recorder.Batches.Any(x => x.Observer == c), "already-current C not rebuilt or pushed");
        Expect(State(dispatcher, a).Version == 8 && State(dispatcher, a).CountMembers(C(1), MemberBand.Visible) == 1 && State(dispatcher, a).Contains(C(1), E(5), MemberBand.Visible), "A rebuilt local state");
        Expect(State(dispatcher, b).Version == 8 && State(dispatcher, b).CountMembers(C(2), MemberBand.Visible) == 1 && State(dispatcher, b).Contains(C(2), E(9), MemberBand.Visible), "B rebuilt local state");
        Expect(State(dispatcher, c).Version == 8 && State(dispatcher, c).CountMembers(C(3), MemberBand.Visible) == 1, "C untouched");

        recorder.Clear();
        reads = dispatcher.SnapshotCellReads;
        Expect(dispatcher.PublishVersion(9, new[] { new CellMemberDelta(C(1), new[] { E(6) }, Array.Empty<EntityHandle>()) }) == MemberDispatchStatus.Applied, "after rebuild continuous 9");
        Expect(recorder.Batches.Count == 1 && recorder.Batches[0].Observer == a && recorder.Batches[0].Kind == MemberFlowKind.Delta && recorder.Batches[0].Changes.Length == 1, "only A delta 9");
        Expect(dispatcher.SnapshotCellReads == reads && State(dispatcher, a).Version == 9 && State(dispatcher, b).Version == 9 && State(dispatcher, c).Version == 9, "continuous publish no rescan and all cursors 9");

        // Stale snapshot blocks gap rebuild atomically; retry succeeds after snapshot catches up.
        SnapshotSource staleSource = new() { Version = 5 };
        staleSource.SetCell(C(1), E(1));
        FlowRecorder staleRecorder = new();
        ObserverChangeDispatcher staleDispatcher = new(world, staleSource, 5);
        staleDispatcher.MemberFlow += staleRecorder.Add;
        ObserverHandle s = O(7);
        Expect(staleDispatcher.RegisterObserver(s, 5, Cells(new[] { C(1) }, Array.Empty<CellKey>())) == MemberDispatchStatus.Applied, "stale setup register");
        staleRecorder.Clear();
        staleSource.SetCell(C(1), E(1), E(2));
        Expect(staleDispatcher.PublishVersion(6, new[] { new CellMemberDelta(C(1), new[] { E(2) }, Array.Empty<EntityHandle>()) }) == MemberDispatchStatus.Applied, "stale setup publish 6");
        staleRecorder.Clear();
        long staleReads = staleDispatcher.SnapshotCellReads;
        Expect(staleDispatcher.PublishVersion(8, new[] { new CellMemberDelta(C(1), new[] { E(3) }, Array.Empty<EntityHandle>()) }) == MemberDispatchStatus.SnapshotStale, "stale snapshot blocked");
        Expect(staleDispatcher.LastPublishedVersion == 6 && staleRecorder.Batches.Count == 0 && staleDispatcher.SnapshotCellReads == staleReads, "stale rejection atomic");
        Expect(State(staleDispatcher, s).Version == 6 && !State(staleDispatcher, s).Contains(C(1), E(3), MemberBand.Visible), "stale observer unchanged");
        staleSource.Version = 8;
        staleSource.SetCell(C(1), E(1), E(2), E(3));
        Expect(staleDispatcher.PublishVersion(8, new[] { new CellMemberDelta(C(1), new[] { E(3) }, Array.Empty<EntityHandle>()) }) == MemberDispatchStatus.Applied, "retry after snapshot catches up");
        Expect(staleRecorder.Batches.Count == 1 && staleRecorder.Batches[0].Kind == MemberFlowKind.Rebuild && staleRecorder.Batches[0].Version == 8 && staleRecorder.Batches[0].Changes.Length == 1 && HasChange(staleRecorder.Batches[0], C(1), E(3), MemberBand.Visible, true), "retry rebuild flow");
        Expect(staleDispatcher.LocalRebuilds == 1 && State(staleDispatcher, s).Version == 8, "retry local rebuild committed");
    }

    private static void ReentrancyGuardAndSameVersionRead()
    {
        SnapshotSource source = new() { Version = 1 };
        source.SetCell(C(1), E(1));
        FlowRecorder recorder = new();
        ObserverChangeDispatcher dispatcher = new(world, source, 1);
        dispatcher.MemberFlow += recorder.Add;
        ObserverHandle a = O(1);
        SubscriptionCellSet cells = Cells(new[] { C(1) }, Array.Empty<CellKey>());
        Expect(dispatcher.RegisterObserver(a, 1, cells) == MemberDispatchStatus.Applied, "reentrant setup register");
        recorder.Clear();
        long batchesBefore = dispatcher.BatchCount;
        int calls = 0;
        bool sawCommittedState = false;
        List<MemberDispatchStatus> nested = new();
        dispatcher.MemberFlow += (observer, version, kind, changes) =>
        {
            if (version != 2)
            {
                return;
            }
            calls++;
            CellMemberDelta[] nestedDeltas = new[] { new CellMemberDelta(C(1), new[] { E(3) }, Array.Empty<EntityHandle>()) };
            nested.Add(dispatcher.PublishVersion(2, nestedDeltas));
            nested.Add(dispatcher.RegisterObserver(O(2), 2, cells));
            nested.Add(dispatcher.UpdateSubscription(a, 1, cells, null));
            nested.Add(dispatcher.RemoveObserver(a));
            sawCommittedState = dispatcher.TryGetLocalState(a, out ObserverLocalSnapshot? snapshot) && snapshot is not null &&
                snapshot.Version == 2 && snapshot.Contains(C(1), E(2), MemberBand.Visible) && snapshot.CountMembers(C(1), MemberBand.Visible) == 2;
        };
        CellMemberDelta[] first = new[] { new CellMemberDelta(C(1), new[] { E(2) }, Array.Empty<EntityHandle>()) };
        Expect(dispatcher.PublishVersion(2, first) == MemberDispatchStatus.Applied, "publish 2 with reentrant handler");
        Expect(calls == 1 && recorder.Batches.Count == 1 && dispatcher.BatchCount == batchesBefore + 1, "single net batch and one handler call");
        Expect(sawCommittedState, "callback reads committed same version state");
        Expect(nested.Count == 4 && nested.All(x => x == MemberDispatchStatus.Reentrant), "all nested mutations rejected reentrant");
        Expect(dispatcher.ObserverCount == 1 && dispatcher.LastPublishedVersion == 2, "nested calls did not add observer or advance version");
        Expect(State(dispatcher, a).CountMembers(C(1), MemberBand.Visible) == 2 && State(dispatcher, a).Version == 2, "no duplicate relation from nested call");

        Expect(dispatcher.PublishVersion(3, new[] { new CellMemberDelta(C(1), new[] { E(3) }, Array.Empty<EntityHandle>()) }) == MemberDispatchStatus.Applied, "version 3 after callback");
        Expect(recorder.Batches.Count == 2 && State(dispatcher, a).CountMembers(C(1), MemberBand.Visible) == 3, "version 3 works and adds once");
    }

    private static void GenerationMultiCellAndInvalidInputs()
    {
        SnapshotSource source = new() { Version = 1 };
        EntityHandle gen1 = E(1, 1);
        EntityHandle gen2 = E(1, 2);
        source.SetCell(C(1), gen1);
        source.SetCell(C(2), gen1);
        FlowRecorder recorder = new();
        ObserverChangeDispatcher dispatcher = new(world, source, 1);
        dispatcher.MemberFlow += recorder.Add;
        ObserverHandle a = O(1);
        Expect(dispatcher.RegisterObserver(a, 1, Cells(new[] { C(1), C(2) }, Array.Empty<CellKey>())) == MemberDispatchStatus.Applied, "generation setup register");
        recorder.Clear();
        Expect(dispatcher.PublishVersion(2, new[] { new CellMemberDelta(C(1), new[] { gen2 }, new[] { gen1 }) }) == MemberDispatchStatus.Applied, "generation swap publish");
        Expect(recorder.Batches.Count == 1 && recorder.Batches[0].Changes.Length == 2, "different generations not cancelled");
        Expect(HasChange(recorder.Batches[0], C(1), gen1, MemberBand.Visible, false) && HasChange(recorder.Batches[0], C(1), gen2, MemberBand.Visible, true), "old generation removed new added");
        ObserverLocalSnapshot state = State(dispatcher, a);
        Expect(state.Contains(C(1), gen2, MemberBand.Visible) && !state.Contains(C(1), gen1, MemberBand.Visible) && state.Contains(C(2), gen1, MemberBand.Visible), "multi-cell keeps other cell old generation");
        Expect(dispatcher.PublishVersion(3, new[] { new CellMemberDelta(C(2), Array.Empty<EntityHandle>(), new[] { gen1 }) }) == MemberDispatchStatus.Applied, "remove old generation other cell");
        Expect(recorder.Batches.Count == 2 && recorder.Batches[1].Changes.Length == 1 && HasChange(recorder.Batches[1], C(2), gen1, MemberBand.Visible, false), "only one cell relation removed");

        recorder.Clear();
        EntityHandle foreign = new(new WorldSession(999, 1), 0, 1);
        long version = dispatcher.LastPublishedVersion;
        Expect(dispatcher.PublishVersion(4, new[] { new CellMemberDelta(C(1), new[] { foreign }, Array.Empty<EntityHandle>()) }) == MemberDispatchStatus.InvalidInput, "foreign delta rejected");
        Expect(dispatcher.PublishVersion(4, new[] { new CellMemberDelta(C(1), new[] { new EntityHandle(world, -1, 1) }, Array.Empty<EntityHandle>()) }) == MemberDispatchStatus.InvalidInput, "negative slot delta rejected");
        Expect(dispatcher.PublishVersion(4, new[] { new CellMemberDelta(C(1), new[] { new EntityHandle(world, 0, 0) }, Array.Empty<EntityHandle>()) }) == MemberDispatchStatus.InvalidInput, "zero generation delta rejected");
        Expect(dispatcher.PublishVersion(-1, Array.Empty<CellMemberDelta>()) == MemberDispatchStatus.InvalidInput, "negative version rejected");
        Expect(dispatcher.LastPublishedVersion == version && recorder.Batches.Count == 0 && State(dispatcher, a).Version == version, "invalid publish leaves state");
        Expect(dispatcher.UpdateSubscription(O(99), 3, Cells(new[] { C(1) }, Array.Empty<CellKey>()), null) == MemberDispatchStatus.InvalidObserver, "update unknown observer invalid");
        Expect(dispatcher.UpdateSubscription(a, 3, null!, null) == MemberDispatchStatus.InvalidInput, "update null cells invalid");
        Expect(dispatcher.UpdateSubscription(a, -1, Cells(new[] { C(1) }, Array.Empty<CellKey>()), null) == MemberDispatchStatus.InvalidInput, "update negative version invalid");
        Expect(dispatcher.RemoveObserver(O(99)) == MemberDispatchStatus.InvalidObserver, "remove unknown observer invalid");

        SnapshotSource badSource = new() { Version = 0 };
        badSource.SetCell(C(1), foreign);
        FlowRecorder badRecorder = new();
        ObserverChangeDispatcher bad = new(world, badSource);
        bad.MemberFlow += badRecorder.Add;
        Expect(bad.RegisterObserver(O(1), 0, Cells(new[] { C(1) }, Array.Empty<CellKey>())) == MemberDispatchStatus.InvalidInput, "foreign snapshot rejected");
        Expect(bad.ObserverCount == 0 && bad.BatchCount == 0 && badRecorder.Batches.Count == 0, "foreign snapshot leaves no observer");
    }

    private static void RemoveAndUnrelatedObserverIsolation()
    {
        SnapshotSource source = new() { Version = 1 };
        source.SetCell(C(1), E(1));
        FlowRecorder recorder = new();
        ObserverChangeDispatcher dispatcher = new(world, source, 1);
        dispatcher.MemberFlow += recorder.Add;
        ObserverHandle a = O(1);
        ObserverHandle b = O(2);
        SubscriptionCellSet cells = Cells(new[] { C(1) }, Array.Empty<CellKey>());
        Expect(dispatcher.RegisterObserver(a, 1, cells) == MemberDispatchStatus.Applied, "remove setup A");
        Expect(dispatcher.RegisterObserver(b, 1, cells) == MemberDispatchStatus.Applied, "remove setup B");
        recorder.Clear();
        Expect(dispatcher.PublishVersion(2, new[] { new CellMemberDelta(C(1), new[] { E(2) }, Array.Empty<EntityHandle>()) }) == MemberDispatchStatus.Applied, "publish to both");
        Expect(recorder.Batches.Count == 2 && recorder.Batches.Any(x => x.Observer == a) && recorder.Batches.Any(x => x.Observer == b), "each observer own batch");
        Expect(dispatcher.RemoveObserver(a) == MemberDispatchStatus.Applied, "remove A applied");
        Expect(!dispatcher.TryGetLocalState(a, out _) && dispatcher.ObserverCount == 1, "A state gone");
        Expect(dispatcher.RemoveObserver(a) == MemberDispatchStatus.InvalidObserver, "remove twice invalid");
        Expect(dispatcher.UpdateSubscription(a, 2, cells, null) == MemberDispatchStatus.InvalidObserver, "removed observer update invalid");
        recorder.Clear();
        Expect(dispatcher.PublishVersion(3, new[] { new CellMemberDelta(C(1), Array.Empty<EntityHandle>(), new[] { E(2) }) }) == MemberDispatchStatus.Applied, "publish after A removed");
        Expect(recorder.Batches.Count == 1 && recorder.Batches[0].Observer == b && recorder.Batches[0].Changes.Length == 1, "only B still gets flow");
        Expect(State(dispatcher, b).Version == 3 && State(dispatcher, b).CountMembers(C(1), MemberBand.Visible) == 1, "B local state updated");
    }
}
