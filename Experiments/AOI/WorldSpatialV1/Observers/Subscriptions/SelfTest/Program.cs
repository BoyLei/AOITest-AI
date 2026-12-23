using System;
using System.Collections.Generic;
using System.Linq;
using WorldSpatial.V1.Contracts;
using WorldSpatial.V1.ObserverSubscriptions;
using WorldSpatial.V1.Ports;

/// <summary>作者对 A13 观察者独立 V/U、订阅差、局部重建与销毁的正反自测；不替代独立测试。</summary>
internal static class Program
{
    private static readonly WorldSession world = new(13, 101);
    private static int checks;

    /// <summary>测试用每格成员快照源，并统计各格读取次数。</summary>
    private sealed class Source : ICellMemberSource
    {
        private readonly Dictionary<CellKey, HashSet<EntityHandle>> cells = new();

        public Dictionary<CellKey, int> Reads { get; } = new();
        public int TotalReads { get; private set; }

        public void Set(CellKey cell, params EntityHandle[] members)
        {
            cells[cell] = new HashSet<EntityHandle>(members);
        }

        public void ReadCell(CellKey cell, List<EntityHandle> destination)
        {
            destination.Clear();
            TotalReads++;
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

    /// <summary>按固定格集合返回 Inside/Boundary/Outside 并记录分类调用的测试视域形状。</summary>
    private sealed class CountedFootprint : IViewFootprint
    {
        private readonly HashSet<(int X, int Z)> inside;
        private readonly HashSet<(int X, int Z)> boundary;
        private readonly Dictionary<(int X, int Z), RegionCellRelation> calls = new();

        public CountedFootprint(int[] insideCells, int[] boundaryCells)
        {
            inside = insideCells.Select(c => (c / 100, c % 100)).ToHashSet();
            boundary = boundaryCells.Select(c => (c / 100, c % 100)).ToHashSet();
        }

        public long Version => 1;

        public Dictionary<(int X, int Z), RegionCellRelation> Calls => calls;

        public RegionCellRelation ClassifyCell(ViewRect cell)
        {
            double width = cell.MaxX - cell.MinX;
            int x = (int)Math.Round(cell.MinX / width);
            int z = (int)Math.Round(cell.MinZ / width);
            RegionCellRelation relation = inside.Contains((x, z))
                ? RegionCellRelation.Inside
                : boundary.Contains((x, z)) ? RegionCellRelation.Boundary : RegionCellRelation.Outside;
            calls[(x, z)] = relation;
            return relation;
        }
    }

    /// <summary>一次净区带批次的事件快照，供自测断言观察者、版本及变化集合。</summary>
    private sealed class Batch
    {
        public Batch(ObserverHandle observer, long version, ZoneChange[] changes)
        {
            Observer = observer;
            Version = version;
            Changes = changes;
        }

        public ObserverHandle Observer { get; }
        public long Version { get; }
        public ZoneChange[] Changes { get; }
    }

    /// <summary>记录订阅登记回调的净区带批次列表。</summary>
    private sealed class Recorder
    {
        public List<Batch> Batches { get; } = new();

        public void Add(ObserverHandle observer, long version, ReadOnlySpan<ZoneChange> changes)
        {
            Batches.Add(new Batch(observer, version, changes.ToArray()));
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

    private static void Expect(bool value, string label)
    {
        if (!value)
        {
            throw new InvalidOperationException(label);
        }
        checks++;
    }

    private static ObserverSubscriptionRegistry Create(Source source, HashSet<EntityHandle> live, Recorder? recorder = null)
    {
        ObserverSubscriptionRegistry registry = new(world, 8, source, live.Contains);
        if (recorder is not null)
        {
            registry.BatchCommitted += recorder.Add;
        }
        return registry;
    }

    private static int Main()
    {
        try
        {
            ResolverBoundariesAndPriority();
            TwoObserversO01AndOrderIndependence();
            StationaryNoReadsAndSubscriptionDiff();
            VisiblePreloadTransitionsAndPriority();
            MembershipDeltasBatchesAndDuplicateAdd();
            BulkReadsInvalidAndHidden();
            RebuildShallowLocalAndJumpCut();
            ViewSpecRegistryAndOffBoundary();
            ObserverDestroyRebuildAndIsolation();
            NegativeInputsDoNotMutate();
            Console.WriteLine("PASS A13 SelfTest checks=" + checks);
            return 0;
        }
        catch (Exception error)
        {
            Console.Error.WriteLine("FAIL A13 SelfTest after checks=" + checks + ": " + error.Message);
            Console.Error.WriteLine(error);
            return 1;
        }
    }

    private static void ResolverBoundariesAndPriority()
    {
        ViewSpec view = new(new ViewRect(0, 0, 8, 8), new ViewRect(-8, -8, 16, 16));
        Expect(SubscriptionCellResolver.TryResolveView(view, 8, IndexLayer.Coarse, out SubscriptionCellSet? cells) && cells is not null, "resolve valid view");
        Expect(cells!.VisibleCount == 4, "closed max boundary includes positive cell");
        Expect(cells.ContainsVisible(C(0, 0)) && cells.ContainsVisible(C(1, 0)) && cells.ContainsVisible(C(0, 1)) && cells.ContainsVisible(C(1, 1)), "four visible cells");
        Expect(cells.PreloadOnlyCount == 12, "preload excludes visible by priority");
        Expect(!cells.PreloadOnlyCells.Any(c => cells.ContainsVisible(c)), "mutually exclusive sets");

        ViewSpec negative = new(new ViewRect(-8, -8, -8, -8), new ViewRect(-8, -8, 0, 0));
        Expect(SubscriptionCellResolver.TryResolveView(negative, 8, IndexLayer.Fine, out SubscriptionCellSet? neg) && neg is not null, "resolve negative boundary");
        Expect(neg!.VisibleCount == 1 && neg.ContainsVisible(new CellKey(IndexLayer.Fine, -1, -1)), "negative point floor to -1 with layer");
        Expect(neg.PreloadOnlyCount == 3, "fine layer preload minus visible");
        Expect(!neg.ContainsVisible(C(1, 1)), "layer separation coarse vs fine");

        SubscriptionCellSet known = SubscriptionCellResolver.ResolveKnownSets(new[] { C(1), C(2), C(2) }, new[] { C(2), C(3), C(3) });
        Expect(known.VisibleCount == 2 && known.PreloadOnlyCount == 1, "known dedupe V wins");
        Expect(known.ContainsVisible(C(2)) && !known.ContainsPreloadOnly(C(2)) && known.ContainsPreloadOnly(C(3)), "overlap belongs to V");

        CountedFootprint visibleFootprint = new(new[] { 0 }, new[] { 100 });
        CountedFootprint preloadFootprint = new(new[] { 0, 100, 200 }, Array.Empty<int>());
        ViewSpec shaped = new(new ViewRect(-8, -8, 24, 24), new ViewRect(-8, -8, 24, 24), visibleFootprint, preloadFootprint);
        Expect(SubscriptionCellResolver.TryResolveView(shaped, 8, IndexLayer.Coarse, out SubscriptionCellSet? shapedCells) && shapedCells is not null, "resolve footprint");
        Expect(shapedCells!.VisibleCount == 2 && shapedCells.ContainsVisible(C(0, 0)) && shapedCells.ContainsVisible(C(1, 0)), "inside and boundary footprint included");
        Expect(shapedCells.PreloadOnlyCount == 1 && shapedCells.ContainsPreloadOnly(C(2, 0)), "preload footprint minus visible");
        Expect(!shapedCells.ContainsVisible(C(0, 1)), "outside footprint excluded");

        Expect(!SubscriptionCellResolver.TryResolveView(new ViewSpec(new ViewRect(5, 0, 4, 1), new ViewRect(0, 0, 1, 1)), 8, IndexLayer.Coarse, out _), "inverted rect rejected");
        Expect(!SubscriptionCellResolver.TryResolveView(new ViewSpec(new ViewRect(0, 0, double.NaN, 1), new ViewRect(0, 0, 1, 1)), 8, IndexLayer.Coarse, out _), "nan rect rejected");
        Expect(!SubscriptionCellResolver.TryResolveView(view, 0, IndexLayer.Coarse, out _), "zero width rejected");
    }

    private static void TwoObserversO01AndOrderIndependence()
    {
        RunO01(false);
        RunO01(true);
    }

    private static void RunO01(bool yiFirst)
    {
        HashSet<EntityHandle> live = new() { E(1) };
        Source source = new();
        EntityHandle boss = E(1);
        source.Set(C(1), boss);
        source.Set(C(2), boss);
        Recorder recorder = new();
        ObserverSubscriptionRegistry registry = Create(source, live, recorder);
        ObserverHandle jia;
        ObserverHandle yi;
        if (yiFirst)
        {
            yi = registry.RegisterObserver(new[] { C(4) }, new[] { C(2) });
            jia = registry.RegisterObserver(new[] { C(1), C(2) }, new[] { C(3) });
        }
        else
        {
            jia = registry.RegisterObserver(new[] { C(1), C(2) }, new[] { C(3) });
            yi = registry.RegisterObserver(new[] { C(4) }, new[] { C(2) });
        }
        Expect(registry.GetState(jia, boss) == Zone.Visible, "甲 initial visible");
        Expect(registry.GetState(yi, boss) == Zone.Preload, "乙 initial preload");
        // {1,2} -> {2,3}: both keep their band.
        Apply(registry, new CellMembershipChange(C(1), boss, false), new CellMembershipChange(C(3), boss, true));
        Expect(registry.GetState(jia, boss) == Zone.Visible, "甲 still visible via cell2");
        Expect(registry.GetState(yi, boss) == Zone.Preload, "乙 still preload via cell2");
        Expect(recorder.Batches.Count == 0, "no event when bands unchanged");
        // {2,3} -> {3,4}: 甲 Visible->Preload, 乙 Preload->Visible.
        Apply(registry, new CellMembershipChange(C(2), boss, false), new CellMembershipChange(C(4), boss, true));
        Expect(registry.GetState(jia, boss) == Zone.Preload, "甲 becomes preload via cell3");
        Expect(registry.GetState(yi, boss) == Zone.Visible, "乙 becomes visible via cell4");
        Expect(recorder.Batches.Count == 2, "one batch per changed observer");
        Batch jiaBatch = recorder.Batches.Single(b => b.Observer == jia);
        Batch yiBatch = recorder.Batches.Single(b => b.Observer == yi);
        Expect(jiaBatch.Changes.Length == 1 && jiaBatch.Changes[0].Old == Zone.Visible && jiaBatch.Changes[0].New == Zone.Preload, "甲 net change");
        Expect(yiBatch.Changes.Length == 1 && yiBatch.Changes[0].Old == Zone.Preload && yiBatch.Changes[0].New == Zone.Visible, "乙 net change");
    }

    private static void Apply(ObserverSubscriptionRegistry registry, params CellMembershipChange[] changes)
    {
        Expect(registry.ApplyMemberChanges(changes) == WriteStatus.Queued, "apply member changes queued");
    }

    private static void StationaryNoReadsAndSubscriptionDiff()
    {
        HashSet<EntityHandle> live = new() { E(1), E(2) };
        Source source = new();
        source.Set(C(1), E(1));
        source.Set(C(2), E(1));
        source.Set(C(3), E(2));
        source.Set(C(4));
        source.Set(C(5), E(2));
        Recorder recorder = new();
        ObserverSubscriptionRegistry registry = Create(source, live, recorder);
        ObserverHandle observer = registry.RegisterObserver(new[] { C(1), C(2), C(3) }, new[] { C(5) });
        long readsAfterRegister = registry.CellMemberReads;
        long versionAfterRegister = registry.Version;

        SubscriptionUpdateResult same = registry.UpdateObserver(observer, new[] { C(1), C(2), C(3) }, new[] { C(5) });
        Expect(same.Succeeded && same.Diff.IsEmpty, "same cells empty diff");
        Expect(registry.CellMemberReads == readsAfterRegister, "stationary no cell reads");
        Expect(registry.Version == versionAfterRegister, "stationary no version bump");
        Expect(recorder.Batches.Count == 0, "stationary no batch");

        int before2 = source.ReadsOf(C(2));
        int before3 = source.ReadsOf(C(3));
        int before5 = source.ReadsOf(C(5));
        int before1 = source.ReadsOf(C(1));
        SubscriptionUpdateResult moved = registry.UpdateObserver(observer, new[] { C(2), C(3), C(4) }, new[] { C(5) });
        Expect(moved.Succeeded && moved.Diff.Count == 2, "move one cell diff count");
        Expect(moved.Diff.Contains(C(1), SubscriptionCellChange.LeaveVisible), "leave cell1");
        Expect(moved.Diff.Contains(C(4), SubscriptionCellChange.EnterVisible), "enter cell4");
        Expect(registry.CellMemberReads == readsAfterRegister + 1, "only entering cell read from source");
        Expect(source.ReadsOf(C(4)) == 1 && source.ReadsOf(C(1)) == before1 && source.ReadsOf(C(2)) == before2 && source.ReadsOf(C(3)) == before3 && source.ReadsOf(C(5)) == before5, "unchanged cells and cached leave not reread");
        Expect(registry.TryGetSubscription(observer, out SubscriptionSnapshot? snapshot) && snapshot!.Cells.VisibleCount == 3 && snapshot.Cells.PreloadOnlyCount == 1, "snapshot matches new view");

        recorder.Clear();
        SubscriptionUpdateResult overlap = registry.UpdateObserver(observer, new[] { C(2), C(3), C(4) }, new[] { C(4), C(5) });
        Expect(overlap.Succeeded && overlap.Diff.IsEmpty, "V priority ignores duplicate preload of visible cell");
        Expect(recorder.Batches.Count == 0 && registry.CellMemberReads == readsAfterRegister + 1, "no reads or batch for overlap no-op");
    }

    private static void VisiblePreloadTransitionsAndPriority()
    {
        HashSet<EntityHandle> live = new() { E(1), E(2) };
        Source source = new();
        source.Set(C(2), E(1));
        source.Set(C(4), E(1), E(2));
        Recorder recorder = new();
        ObserverSubscriptionRegistry registry = Create(source, live, recorder);
        ObserverHandle observer = registry.RegisterObserver(new[] { C(2), C(4) }, Array.Empty<CellKey>());
        Expect(registry.GetState(observer, E(1)) == Zone.Visible && registry.GetState(observer, E(2)) == Zone.Visible, "initial visible in cell4");

        recorder.Clear();
        long reads = registry.CellMemberReads;
        SubscriptionUpdateResult toPreload = registry.UpdateObserver(observer, new[] { C(2) }, new[] { C(4) });
        Expect(toPreload.Diff.Contains(C(4), SubscriptionCellChange.VisibleToPreload), "V->U diff");
        Expect(registry.CellMemberReads == reads, "V->U converts cached relation without cell read");
        Expect(registry.GetState(observer, E(1)) == Zone.Visible, "E1 still visible via cell2");
        Expect(registry.GetState(observer, E(2)) == Zone.Preload, "E2 only preload after cell4 conversion");
        Expect(recorder.Batches.Count == 1, "only E2 changes band");
        ZoneChange e2 = recorder.Batches[0].Changes.Single();
        Expect(e2.Entity == E(2) && e2.Old == Zone.Visible && e2.New == Zone.Preload, "no transient hidden on V->U");

        recorder.Clear();
        SubscriptionUpdateResult back = registry.UpdateObserver(observer, new[] { C(2), C(4) }, Array.Empty<CellKey>());
        Expect(back.Diff.Contains(C(4), SubscriptionCellChange.PreloadToVisible), "U->V diff");
        Expect(registry.GetState(observer, E(2)) == Zone.Visible, "E2 visible after U->V");
        Expect(recorder.Batches.Count == 1 && recorder.Batches[0].Changes[0].Old == Zone.Preload && recorder.Batches[0].Changes[0].New == Zone.Visible, "U->V net change");

        // Entity in one V cell and one U cell stays Visible; converting the V cell to U drops to Preload without touching the other cell.
        recorder.Clear();
        registry.UpdateObserver(observer, Array.Empty<CellKey>(), new[] { C(2), C(4) });
        Expect(registry.GetState(observer, E(1)) == Zone.Preload, "both cells U -> Preload");
        registry.UpdateObserver(observer, new[] { C(2) }, new[] { C(4) });
        Expect(registry.GetState(observer, E(1)) == Zone.Visible, "V beats U when both subscribed");
        recorder.Clear();
        SubscriptionUpdateResult convert = registry.UpdateObserver(observer, Array.Empty<CellKey>(), new[] { C(2), C(4) });
        Expect(convert.Diff.Contains(C(2), SubscriptionCellChange.VisibleToPreload), "second V->U");
        Expect(registry.GetState(observer, E(1)) == Zone.Preload, "E1 stays preload with two U hits");
        Expect(recorder.Batches.Count == 1 && recorder.Batches[0].Changes.Single().New == Zone.Preload, "single net change despite two cells remaining");
    }

    private static void MembershipDeltasBatchesAndDuplicateAdd()
    {
        HashSet<EntityHandle> live = new() { E(1), E(2), E(3), E(9) };
        Source source = new();
        source.Set(C(1), E(1));
        source.Set(C(2), E(1));
        source.Set(C(3), E(2));
        Recorder recorder = new();
        ObserverSubscriptionRegistry registry = Create(source, live, recorder);
        ObserverHandle observer = registry.RegisterObserver(new[] { C(1), C(2) }, new[] { C(3) });
        Expect(registry.GetState(observer, E(3)) == Zone.Hidden, "live entity without record is Hidden");
        Expect(registry.GetState(observer, E(99)) == Zone.NotFound, "unknown entity is NotFound");

        recorder.Clear();
        Apply(registry, new CellMembershipChange(C(1), E(3), true));
        Expect(registry.GetState(observer, E(3)) == Zone.Visible && recorder.Batches.Count == 1, "add to visible cell");
        long version = registry.Version;
        Apply(registry, new CellMembershipChange(C(1), E(3), true));
        Expect(registry.Version == version && recorder.Batches.Count == 1, "duplicate add idempotent");
        recorder.Clear();
        Apply(registry, new CellMembershipChange(C(1), E(3), false));
        Expect(registry.GetState(observer, E(3)) == Zone.Hidden && recorder.Batches.Count == 1 && recorder.Batches[0].Changes[0].New == Zone.Hidden, "duplicate did not double count");

        recorder.Clear();
        Apply(registry, new CellMembershipChange(C(1), E(1), false));
        Expect(registry.GetState(observer, E(1)) == Zone.Visible && recorder.Batches.Count == 0, "second V cell keeps Visible without event");
        Apply(registry, new CellMembershipChange(C(2), E(1), false));
        Expect(registry.GetState(observer, E(1)) == Zone.Hidden && recorder.Batches.Count == 1 && recorder.Batches[0].Changes[0].Old == Zone.Visible, "last V hit removal publishes Hidden");

        recorder.Clear();
        Apply(registry, new CellMembershipChange(C(3), E(1), true));
        Expect(registry.GetState(observer, E(1)) == Zone.Preload && recorder.Batches.Count == 1, "add to preload cell");
        Apply(registry, new CellMembershipChange(C(1), E(1), true));
        Expect(registry.GetState(observer, E(1)) == Zone.Visible && recorder.Batches.Count == 2 && recorder.Batches[1].Changes[0].Old == Zone.Preload, "V hit upgrades Preload to Visible");
        Apply(registry, new CellMembershipChange(C(1), E(1), false));
        Expect(registry.GetState(observer, E(1)) == Zone.Preload && recorder.Batches.Count == 3 && recorder.Batches[2].Changes[0].New == Zone.Preload, "V removal falls back to Preload");

        recorder.Clear();
        long before = registry.CellMemberReads;
        Apply(registry, new CellMembershipChange(C(9), E(9), true));
        Expect(recorder.Batches.Count == 0 && registry.GetState(observer, E(9)) == Zone.Hidden && registry.CellMemberReads == before, "unsubscribed cell delta ignored for this observer");
        Expect(registry.Version > 0, "version tracked");

        // Same-call add then remove nets to zero notices; remove from one cell and add to another keeps Visible with no notice.
        recorder.Clear();
        Apply(registry, new CellMembershipChange(C(1), E(9), true), new CellMembershipChange(C(1), E(9), false));
        Expect(registry.GetState(observer, E(9)) == Zone.Hidden && recorder.Batches.Count == 0, "same-call roundtrip zero notice");
        Apply(registry, new CellMembershipChange(C(1), E(1), true));
        Expect(registry.GetState(observer, E(1)) == Zone.Visible, "E1 visible again before relocation");
        recorder.Clear();
        Apply(registry, new CellMembershipChange(C(1), E(1), false), new CellMembershipChange(C(2), E(1), true));
        Expect(registry.GetState(observer, E(1)) == Zone.Visible && recorder.Batches.Count == 0, "same-call relocation keeps Visible without notice");
        EntityHandle[] preloadBuffer = new EntityHandle[4];
        ReadCount pre = registry.GetPreload(observer, preloadBuffer);
        Expect(pre.Status == ReadStatus.Complete && !preloadBuffer.AsSpan(0, pre.Written).Contains(E(1)), "E1 not duplicated in preload after relocation");
    }

    private static void BulkReadsInvalidAndHidden()
    {
        HashSet<EntityHandle> live = new() { E(1), E(2), E(3), E(4), E(6) };
        Source source = new();
        source.Set(C(1), E(1), E(2));
        source.Set(C(2), E(3));
        source.Set(C(3), E(4));
        Recorder recorder = new();
        ObserverSubscriptionRegistry registry = Create(source, live, recorder);
        ObserverHandle a = registry.RegisterObserver(new[] { C(1) }, new[] { C(2) });
        ObserverHandle b = registry.RegisterObserver(new[] { C(3) }, Array.Empty<CellKey>());
        Expect(registry.GetState(a, E(6)) == Zone.Hidden, "valid unobserved Hidden");
        EntityHandle[] buffer = new EntityHandle[] { E(50), E(51), E(52) };
        ReadCount fit = registry.GetVisible(a, buffer.AsSpan(0, 2));
        Expect(fit.Status == ReadStatus.Complete && fit.Required == 2 && fit.Written == 2 && fit.Version == registry.Version, "visible fits exactly");
        Expect(new HashSet<EntityHandle>(buffer.Take(2)) is var set && set.SetEquals(new[] { E(1), E(2) }) && buffer[2] == E(52), "visible set and untouched tail");
        EntityHandle[] small = new EntityHandle[] { E(60) };
        ReadCount tooSmall = registry.GetVisible(a, small);
        Expect(tooSmall.Status == ReadStatus.InsufficientCapacity && tooSmall.Required == 2 && tooSmall.Written == 0 && small[0] == E(60), "insufficient capacity leaves buffer unmodified");
        EntityHandle[] preload = new EntityHandle[2];
        ReadCount pre = registry.GetPreload(a, preload);
        Expect(pre.Status == ReadStatus.Complete && pre.Written == 1 && preload[0] == E(3), "preload excludes visible");
        ReadCount empty = registry.GetPreload(b, Span<EntityHandle>.Empty);
        Expect(empty.Status == ReadStatus.Complete && empty.Required == 0 && empty.Written == 0, "empty result complete with empty span");
        Expect(registry.GetVisible(new ObserverHandle(new WorldSession(99, 1), 0, 1), buffer) is ReadCount invalid && invalid.Status == ReadStatus.InvalidObserver && invalid.Required == 0 && invalid.Written == 0 && invalid.Version == registry.Version, "foreign observer invalid 0/0 with version");
        Expect(registry.GetState(new ObserverHandle(world, 99, 1), E(1)) == Zone.NotFound, "invalid observer state NotFound");
        Expect(registry.GetState(a, new EntityHandle(new WorldSession(99, 1), 1, 1)) == Zone.NotFound, "foreign entity NotFound");
        Expect(registry.GetState(a, E(1, 2)) == Zone.NotFound, "dead generation NotFound");
        Expect(registry.GetState(a, E(99)) == Zone.NotFound, "unregistered entity NotFound");
        Expect(registry.GetState(b, E(4)) == Zone.Visible && registry.GetState(a, E(4)) == Zone.Hidden, "same entity different observers");

        // Entity dies: single and bulk switch to NotFound/exclusion, and member removal publishes NotFound.
        live.Remove(E(2));
        Expect(registry.GetState(a, E(2)) == Zone.NotFound, "dead entity becomes NotFound");
        EntityHandle[] afterDeath = new EntityHandle[4];
        ReadCount survived = registry.GetVisible(a, afterDeath);
        Expect(survived.Status == ReadStatus.Complete && survived.Required == 1 && survived.Written == 1 && new HashSet<EntityHandle>(afterDeath.Take(survived.Written)).SetEquals(new[] { E(1) }), "bulk excludes dead record");
        Apply(registry, new CellMembershipChange(C(1), E(2), false));
        Expect(recorder.Batches.Count == 1 && recorder.Batches[0].Changes.Any(c => c.Entity == E(2) && c.New == Zone.NotFound), "removal of dead entity reports NotFound");

        // Observer A removed: B unaffected, A stale.
        recorder.Clear();
        Expect(registry.RemoveObserver(a) == WriteStatus.Queued, "remove observer queued");
        Expect(registry.RemoveObserver(a) == WriteStatus.InvalidHandle, "remove twice invalid");
        Expect(registry.GetState(a, E(1)) == Zone.NotFound, "removed observer state NotFound");
        Expect(registry.GetVisible(a, buffer).Status == ReadStatus.InvalidObserver, "removed observer bulk invalid");
        Expect(!registry.TryGetSubscription(a, out _), "removed observer no snapshot");
        Expect(registry.UpdateObserver(a, new[] { C(1) }, Array.Empty<CellKey>()).Status == WriteStatus.InvalidHandle, "removed observer update invalid");
        Expect(registry.CellMemberReads > 0 && registry.GetState(b, E(4)) == Zone.Visible, "other observer untouched by removal");
        Expect(recorder.Batches.Count == 0, "removal emits no batch");
    }

    private static void RebuildShallowLocalAndJumpCut()
    {
        HashSet<EntityHandle> live = new() { E(1), E(2), E(7) };
        Source source = new();
        source.Set(C(1), E(1));
        source.Set(C(2), E(2));
        Recorder recorder = new();
        ObserverSubscriptionRegistry registry = Create(source, live, recorder);
        ObserverHandle a = registry.RegisterObserver(new[] { C(1) }, Array.Empty<CellKey>());
        ObserverHandle b = registry.RegisterObserver(new[] { C(2) }, Array.Empty<CellKey>());
        Expect(registry.GetState(a, E(1)) == Zone.Visible && registry.GetState(a, E(2)) == Zone.Hidden, "initial stale baseline");

        source.Set(C(1), E(2));
        long reads = registry.CellMemberReads;
        recorder.Clear();
        Expect(registry.RebuildObserver(a) == WriteStatus.Queued, "local rebuild queued");
        Expect(registry.CellMemberReads == reads + 1 && registry.FullRebuilds == 1, "rebuild reads only own subscribed cells");
        Expect(registry.GetState(a, E(1)) == Zone.Hidden && registry.GetState(a, E(2)) == Zone.Visible, "rebuild repairs local counts");
        Expect(registry.GetState(b, E(2)) == Zone.Visible, "other observer unaffected by rebuild");
        Expect(recorder.Batches.Count == 1 && recorder.Batches[0].Changes.Length == 2, "rebuild emits one net batch for this observer");
        Expect(registry.RebuildObserver(new ObserverHandle(world, 99, 1)) == WriteStatus.InvalidHandle, "rebuild invalid handle");

        source.Set(C(10), E(7));
        source.Set(C(11));
        reads = registry.CellMemberReads;
        recorder.Clear();
        SubscriptionUpdateResult jump = registry.UpdateObserver(a, new[] { C(10), C(11) }, Array.Empty<CellKey>());
        Expect(jump.Succeeded && jump.Diff.Count == 3, "jump cut diff leaves one enters two");
        Expect(jump.Diff.Contains(C(1), SubscriptionCellChange.LeaveVisible) && jump.Diff.Contains(C(10), SubscriptionCellChange.EnterVisible) && jump.Diff.Contains(C(11), SubscriptionCellChange.EnterVisible), "jump cut cell kinds");
        Expect(registry.CellMemberReads == reads + 2, "jump cut reads only new cells");
        Expect(registry.GetState(a, E(7)) == Zone.Visible && registry.GetState(a, E(2)) == Zone.Hidden, "jump cut state");
        Expect(registry.GetState(b, E(2)) == Zone.Visible && recorder.Batches.Count == 1 && recorder.Batches[0].Observer == a, "jump cut does not touch other observer");

        // Rebuild with V and U reads only this observer's V+U.
        HashSet<EntityHandle> live2 = new() { E(2), E(7) };
        Source source2 = new();
        source2.Set(C(1), E(2));
        source2.Set(C(2), E(7));
        ObserverSubscriptionRegistry registry2 = Create(source2, live2);
        ObserverHandle mixed = registry2.RegisterObserver(new[] { C(1) }, new[] { C(2) });
        long readBefore = registry2.CellMemberReads;
        Expect(registry2.RebuildObserver(mixed) == WriteStatus.Queued && registry2.CellMemberReads == readBefore + 2, "rebuild reads V and U only");
    }

    private static void ViewSpecRegistryAndOffBoundary()
    {
        HashSet<EntityHandle> live = new();
        Source source = new();
        ObserverSubscriptionRegistry registry = Create(source, live);
        ViewSpec first = new(new ViewRect(0, 0, 7, 7), new ViewRect(-8, -8, 15, 15));
        ObserverHandle observer = registry.RegisterObserver(first);
        Expect(observer.Generation == 1 && registry.ObserverCount == 1, "register from ViewSpec");
        Expect(registry.TryGetSubscription(observer, out SubscriptionSnapshot? snapshot) && snapshot!.Cells.VisibleCount == 1 && snapshot.Cells.PreloadOnlyCount == 8, "rect resolution counts");
        long reads = registry.CellMemberReads;
        SubscriptionUpdateResult same = registry.UpdateObserver(observer, first);
        Expect(same.Succeeded && same.Diff.IsEmpty && registry.CellMemberReads == reads, "same ViewSpec no reads");

        ViewSpec boundary = new(new ViewRect(0, 0, 8, 8), new ViewRect(-8, -8, 15, 15));
        SubscriptionUpdateResult grown = registry.UpdateObserver(observer, boundary);
        Expect(grown.Succeeded && grown.Diff.Count == 3 && grown.Diff.Changes.All(c => c.Change == SubscriptionCellChange.PreloadToVisible), "closed boundary promotes three U cells to V");
        Expect(registry.TryGetSubscription(observer, out SubscriptionSnapshot? next) && next!.Cells.VisibleCount == 4 && next.Cells.PreloadOnlyCount == 5, "mutually exclusive after boundary expansion");
        Expect(registry.CellMemberReads == reads, "cells already subscribed do not reread on V->U/V");

        ObserverHandle invalid = registry.RegisterObserver(new ViewSpec(new ViewRect(1, 0, 0, 1), new ViewRect(0, 0, 1, 1)));
        Expect(invalid == default && registry.ObserverCount == 1, "invalid view registration returns default without state change");
    }

    private static void ObserverDestroyRebuildAndIsolation()
    {
        HashSet<EntityHandle> live = new() { E(1) };
        Source source = new();
        source.Set(C(2), E(1));
        Recorder recorder = new();
        ObserverSubscriptionRegistry registry = Create(source, live, recorder);
        ObserverHandle a = registry.RegisterObserver(new[] { C(1), C(2) }, Array.Empty<CellKey>());
        ObserverHandle b = registry.RegisterObserver(new[] { C(2), C(3) }, Array.Empty<CellKey>());
        Expect(registry.GetState(a, E(1)) == Zone.Visible && registry.GetState(b, E(1)) == Zone.Visible, "same cell two observers");
        long reads = registry.CellMemberReads;
        SubscriptionUpdateResult narrowed = registry.UpdateObserver(a, new[] { C(1) }, Array.Empty<CellKey>());
        Expect(recorder.Batches.Count == 1 && recorder.Batches[0].Observer == a && recorder.Batches[0].Changes[0].New == Zone.Hidden, "A loses entity");
        Expect(registry.GetState(b, E(1)) == Zone.Visible && registry.TryGetSubscription(b, out SubscriptionSnapshot? snapB) && snapB!.Cells.VisibleCount == 2, "B untouched by A view change");
        Expect(registry.CellMemberReads == reads, "A leaving cells no reread");

        Expect(registry.RemoveObserver(a) == WriteStatus.Queued && registry.ObserverCount == 1, "destroy A");
        Expect(registry.GetState(a, E(1)) == Zone.NotFound, "stale A NotFound");
        ObserverHandle rebuilt = registry.RegisterObserver(new[] { C(2) }, new[] { C(4) });
        Expect(rebuilt.Generation == a.Generation + 1 && rebuilt != a, "rebuilt observer new generation");
        Expect(registry.GetState(rebuilt, E(1)) == Zone.Visible && registry.GetState(a, E(1)) == Zone.NotFound, "rebuilt handle works old remains stale");
        Expect(registry.GetVisible(a, new EntityHandle[2]).Status == ReadStatus.InvalidObserver, "old handle bulk invalid");
        Expect(registry.GetState(b, E(1)) == Zone.Visible, "B still independent after A rebuild");
        Expect(registry.ObserverCount == 2, "observer count after rebuild");

        // Reverse subscription direction U->V and V->U with same-cell multi observers.
        recorder.Clear();
        SubscriptionUpdateResult flip = registry.UpdateObserver(b, new[] { C(4) }, new[] { C(2) });
        Expect(flip.Succeeded && flip.Diff.Contains(C(2), SubscriptionCellChange.VisibleToPreload) && flip.Diff.Contains(C(4), SubscriptionCellChange.EnterVisible), "reverse subscription diff");
        Expect(registry.GetState(b, E(1)) == Zone.Preload && registry.GetState(rebuilt, E(1)) == Zone.Visible, "same entity different observers after reverse");
        Expect(registry.GetState(b, E(7)) == Zone.NotFound, "dead unknown remains NotFound");
    }

    private static void NegativeInputsDoNotMutate()
    {
        HashSet<EntityHandle> live = new() { E(1) };
        Source source = new();
        source.Set(C(1), E(1));
        Recorder recorder = new();
        ObserverSubscriptionRegistry registry = Create(source, live, recorder);
        ObserverHandle observer = registry.RegisterObserver(new[] { C(1) }, Array.Empty<CellKey>());
        long version = registry.Version;
        long reads = registry.CellMemberReads;
        SubscriptionUpdateResult badView = registry.UpdateObserver(observer, new ViewSpec(new ViewRect(3, 0, 2, 1), new ViewRect(0, 0, 1, 1)));
        Expect(badView.Status == WriteStatus.InvalidInput && badView.Diff.IsEmpty, "invalid view status");
        Expect(registry.Version == version && registry.CellMemberReads == reads && recorder.Batches.Count == 0, "invalid view no mutation");
        SubscriptionUpdateResult stale = registry.UpdateObserver(new ObserverHandle(world, 0, 99), new[] { C(2) }, Array.Empty<CellKey>());
        Expect(stale.Status == WriteStatus.InvalidHandle && stale.Diff.IsEmpty, "stale update invalid handle");
        WriteStatus badDelta = registry.ApplyMemberChanges(new[] { new CellMembershipChange(C(1), new EntityHandle(new WorldSession(99, 1), 0, 1), true) });
        Expect(badDelta == WriteStatus.InvalidHandle && registry.Version == version && registry.GetState(observer, E(1)) == Zone.Visible, "foreign delta rejected atomically");
        WriteStatus malformed = registry.ApplyMemberChanges(new[] { new CellMembershipChange(C(1), new EntityHandle(world, -1, 1), true) });
        Expect(malformed == WriteStatus.InvalidHandle && registry.Version == version, "malformed entity handle rejected");
    }
}
