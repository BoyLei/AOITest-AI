using System;
using WorldSpatial.V1.Contracts;
using WorldSpatial.V1.Observers.Reducer;
using WorldSpatial.V1.Ports;

/// <summary>作者自测：手算 O01 多格/双观察者净归约与边界；不替代独立测试或实际世界集成。</summary>
internal static class Program
{
    private static readonly WorldSession world = new(21, 5);
    private static int checks;

    private static ObserverHandle Obs(int slot, long generation = 1)
    {
        return new ObserverHandle(world, slot, generation);
    }

    private static EntityHandle Ent(int slot, long generation = 1)
    {
        return new EntityHandle(world, slot, generation);
    }

    private static CellKey Cell(int x, int z = 0, IndexLayer layer = IndexLayer.Coarse)
    {
        return new CellKey(layer, x, z);
    }

    private static ZoneHitDelta Add(ObserverHandle observer, EntityHandle entity, CellKey cell, ZoneHitKind kind)
    {
        return new ZoneHitDelta(observer, entity, cell, kind, true);
    }

    private static ZoneHitDelta Remove(ObserverHandle observer, EntityHandle entity, CellKey cell, ZoneHitKind kind)
    {
        return new ZoneHitDelta(observer, entity, cell, kind, false);
    }

    private static void Expect(bool condition, string label)
    {
        if (!condition)
        {
            throw new InvalidOperationException(label);
        }
        checks++;
    }

    private static bool StateEquals(ZoneBatchResult result, ObserverHandle observer, EntityHandle entity, int visibleHits, int preloadHits, Zone band)
    {
        int matches = 0;
        foreach (ObserverZoneState state in result.States)
        {
            if (state.Observer != observer || state.Entity != entity)
            {
                continue;
            }
            matches++;
            if (state.VisibleHits != visibleHits || state.PreloadHits != preloadHits || state.Band != band)
            {
                return false;
            }
        }
        return matches == 1;
    }

    private static bool ChangeEquals(ZoneBatchResult result, ObserverHandle observer, EntityHandle entity, Zone oldZone, Zone newZone)
    {
        int matches = 0;
        foreach (ObserverZoneChange item in result.Changes)
        {
            if (item.Observer != observer || item.Change.Entity != entity)
            {
                continue;
            }
            matches++;
            if (item.Change.Old != oldZone || item.Change.New != newZone)
            {
                return false;
            }
        }
        return matches == 1;
    }

    private static bool SameResult(ZoneBatchResult left, ZoneBatchResult right)
    {
        if (left.States.Length != right.States.Length || left.Changes.Length != right.Changes.Length)
        {
            return false;
        }
        for (int i = 0; i < left.States.Length; i++)
        {
            if (left.States[i] != right.States[i])
            {
                return false;
            }
        }
        for (int i = 0; i < left.Changes.Length; i++)
        {
            if (left.Changes[i] != right.Changes[i])
            {
                return false;
            }
        }
        return true;
    }

    private static (ZoneBatchResult First, ZoneBatchResult Second) ReplayO01(bool reverse)
    {
        var reducer = new ObserverZoneReducer(world);
        ObserverHandle jia = Obs(0);
        ObserverHandle yi = Obs(1);
        EntityHandle boss = Ent(0);
        CellKey c1 = Cell(1);
        CellKey c2 = Cell(2);
        CellKey c3 = Cell(3);
        CellKey c4 = Cell(4);
        Expect(reducer.Establish(jia, boss, [new CellHit(c1, ZoneHitKind.Visible), new CellHit(c2, ZoneHitKind.Visible)]) == ZoneHitApplyStatus.Applied, "O01 jia initial Visible on cells 1,2");
        Expect(reducer.Establish(yi, boss, [new CellHit(c2, ZoneHitKind.Preload)]) == ZoneHitApplyStatus.Applied, "O01 yi initial Preload on cell 2");
        Expect(reducer.TryGetState(jia, boss, out ObserverZoneState jiaStart) && jiaStart == new ObserverZoneState(jia, boss, 2, 0), "O01 jia baseline 2/0");
        Expect(reducer.TryGetState(yi, boss, out ObserverZoneState yiStart) && yiStart == new ObserverZoneState(yi, boss, 0, 1), "O01 yi baseline 0/1");
        ZoneBatchResult baseline = reducer.PublishBatch();
        Expect(baseline.States.Length == 0 && baseline.Changes.Length == 0, "O01 establish emits no change");
        if (reverse)
        {
            Expect(reducer.Apply(Add(jia, boss, c3, ZoneHitKind.Preload)) == ZoneHitApplyStatus.Applied, "O01 jia enter preload cell 3");
            Expect(reducer.Apply(Remove(jia, boss, c1, ZoneHitKind.Visible)) == ZoneHitApplyStatus.Applied, "O01 jia leave visible cell 1");
        }
        else
        {
            Expect(reducer.Apply(Remove(jia, boss, c1, ZoneHitKind.Visible)) == ZoneHitApplyStatus.Applied, "O01 jia leave visible cell 1");
            Expect(reducer.Apply(Add(jia, boss, c3, ZoneHitKind.Preload)) == ZoneHitApplyStatus.Applied, "O01 jia enter preload cell 3");
        }
        ZoneBatchResult first = reducer.PublishBatch();
        if (reverse)
        {
            Expect(reducer.Apply(Add(yi, boss, c4, ZoneHitKind.Visible)) == ZoneHitApplyStatus.Applied, "O01 yi enter visible cell 4");
            Expect(reducer.Apply(Remove(yi, boss, c2, ZoneHitKind.Preload)) == ZoneHitApplyStatus.Applied, "O01 yi leave preload cell 2");
            Expect(reducer.Apply(Remove(jia, boss, c2, ZoneHitKind.Visible)) == ZoneHitApplyStatus.Applied, "O01 jia leave visible cell 2");
        }
        else
        {
            Expect(reducer.Apply(Remove(jia, boss, c2, ZoneHitKind.Visible)) == ZoneHitApplyStatus.Applied, "O01 jia leave visible cell 2");
            Expect(reducer.Apply(Remove(yi, boss, c2, ZoneHitKind.Preload)) == ZoneHitApplyStatus.Applied, "O01 yi leave preload cell 2");
            Expect(reducer.Apply(Add(yi, boss, c4, ZoneHitKind.Visible)) == ZoneHitApplyStatus.Applied, "O01 yi enter visible cell 4");
        }
        ZoneBatchResult second = reducer.PublishBatch();
        return (first, second);
    }

    private static void ManualO01()
    {
        (ZoneBatchResult first, ZoneBatchResult second) = ReplayO01(false);
        (ZoneBatchResult swappedFirst, ZoneBatchResult swappedSecond) = ReplayO01(true);
        ObserverHandle jia = Obs(0);
        ObserverHandle yi = Obs(1);
        EntityHandle boss = Ent(0);
        Expect(first.States.Length == 1 && StateEquals(first, jia, boss, 1, 1, Zone.Visible), "O01 Boss loses cell 1 but jia remains Visible with 1/1");
        Expect(first.Changes.Length == 0, "O01 jia branch change stays Visible: no notification");
        Expect(second.States.Length == 2, "O01 second move touches both observers once");
        Expect(StateEquals(second, jia, boss, 0, 1, Zone.Preload), "O01 jia final 0/1 Preload");
        Expect(StateEquals(second, yi, boss, 1, 0, Zone.Visible), "O01 yi final 1/0 Visible");
        Expect(second.Changes.Length == 2, "O01 two observers each one net change");
        Expect(ChangeEquals(second, jia, boss, Zone.Visible, Zone.Preload), "O01 jia only Visible to Preload");
        Expect(ChangeEquals(second, yi, boss, Zone.Preload, Zone.Visible), "O01 yi only Preload to Visible");
        Expect(SameResult(first, swappedFirst) && SameResult(second, swappedSecond), "O01 observer and delta order swap yields same per-observer result");
    }

    private static void VisiblePriorityAndPruning()
    {
        var reducer = new ObserverZoneReducer(world);
        ObserverHandle observer = Obs(0);
        EntityHandle entity = Ent(1);
        CellKey visibleCell = Cell(1);
        CellKey preloadCell = Cell(2);
        Expect(reducer.Establish(observer, entity, [new CellHit(visibleCell, ZoneHitKind.Visible), new CellHit(preloadCell, ZoneHitKind.Preload)]) == ZoneHitApplyStatus.Applied, "visible+preload establish");
        Expect(reducer.TryGetState(observer, entity, out ObserverZoneState both) && both.VisibleHits == 1 && both.PreloadHits == 1 && both.Band == Zone.Visible, "Visible wins over Preload");
        Expect(reducer.Apply(Add(observer, entity, visibleCell, ZoneHitKind.Visible)) == ZoneHitApplyStatus.Unchanged, "duplicate add is idempotent");
        Expect(reducer.Apply(Remove(observer, entity, preloadCell, ZoneHitKind.Preload)) == ZoneHitApplyStatus.Applied, "drop preload hit while visible remains");
        ZoneBatchResult first = reducer.PublishBatch();
        Expect(first.States.Length == 1 && StateEquals(first, observer, entity, 1, 0, Zone.Visible) && first.Changes.Length == 0, "Visible priority hides preload decrement from notification");
        Expect(reducer.Apply(Remove(observer, entity, visibleCell, ZoneHitKind.Visible)) == ZoneHitApplyStatus.Applied, "drop last visible hit");
        ZoneBatchResult second = reducer.PublishBatch();
        Expect(second.States.Length == 1 && StateEquals(second, observer, entity, 0, 0, Zone.Hidden) && second.Changes.Length == 1 && ChangeEquals(second, observer, entity, Zone.Visible, Zone.Hidden), "last hit yields one Visible to Hidden change");
        Expect(!reducer.TryGetState(observer, entity, out _), "hidden record pruned and reads as default Hidden");
    }

    private static void SwapAndRoundTrip()
    {
        ObserverHandle observer = Obs(3);
        EntityHandle entity = Ent(3);
        CellKey cell4 = Cell(4);
        var first = new ObserverZoneReducer(world);
        Expect(first.Establish(observer, entity, [new CellHit(cell4, ZoneHitKind.Preload)]) == ZoneHitApplyStatus.Applied, "U to V baseline");
        Expect(first.Apply(Remove(observer, entity, cell4, ZoneHitKind.Preload)) == ZoneHitApplyStatus.Applied, "U leave");
        Expect(first.Apply(Add(observer, entity, cell4, ZoneHitKind.Visible)) == ZoneHitApplyStatus.Applied, "V enter same cell");
        ZoneBatchResult swap = first.PublishBatch();
        Expect(swap.States.Length == 1 && StateEquals(swap, observer, entity, 1, 0, Zone.Visible) && swap.Changes.Length == 1 && ChangeEquals(swap, observer, entity, Zone.Preload, Zone.Visible), "V/U swap emits one Preload to Visible without transient Hidden");
        Expect(first.Apply(Remove(observer, entity, cell4, ZoneHitKind.Visible)) == ZoneHitApplyStatus.Applied && first.Apply(Add(observer, entity, cell4, ZoneHitKind.Preload)) == ZoneHitApplyStatus.Applied, "V to U swap");
        ZoneBatchResult reverseSwap = first.PublishBatch();
        Expect(reverseSwap.Changes.Length == 1 && ChangeEquals(reverseSwap, observer, entity, Zone.Visible, Zone.Preload) && StateEquals(reverseSwap, observer, entity, 0, 1, Zone.Preload), "reverse swap emits one Visible to Preload");
        var second = new ObserverZoneReducer(world);
        Expect(second.Establish(observer, entity, [new CellHit(cell4, ZoneHitKind.Preload)]) == ZoneHitApplyStatus.Applied, "alternate order baseline");
        Expect(second.Apply(Add(observer, entity, cell4, ZoneHitKind.Visible)) == ZoneHitApplyStatus.Applied, "add new band before removing old");
        Expect(second.Apply(Remove(observer, entity, cell4, ZoneHitKind.Preload)) == ZoneHitApplyStatus.Unchanged, "stale old-kind remove does not corrupt converted relation");
        ZoneBatchResult alternate = second.PublishBatch();
        Expect(SameResult(swap, alternate), "add-before-remove swap equals remove-before-add swap");

        var roundTrip = new ObserverZoneReducer(world);
        EntityHandle boss = Ent(5);
        CellKey c1 = Cell(1);
        CellKey c2 = Cell(2);
        Expect(roundTrip.Establish(observer, boss, [new CellHit(c1, ZoneHitKind.Visible)]) == ZoneHitApplyStatus.Applied, "round trip baseline");
        Expect(roundTrip.Apply(Add(observer, boss, c2, ZoneHitKind.Visible)) == ZoneHitApplyStatus.Applied, "enter cell 2");
        Expect(roundTrip.Apply(Remove(observer, boss, c2, ZoneHitKind.Visible)) == ZoneHitApplyStatus.Applied, "leave cell 2");
        Expect(roundTrip.Apply(Remove(observer, boss, c2, ZoneHitKind.Visible)) == ZoneHitApplyStatus.Unchanged, "duplicate leave unchanged");
        Expect(roundTrip.Apply(Remove(observer, boss, c1, ZoneHitKind.Visible)) == ZoneHitApplyStatus.Applied, "leave cell 1");
        Expect(roundTrip.Apply(Add(observer, boss, c2, ZoneHitKind.Visible)) == ZoneHitApplyStatus.Applied, "re-enter cell 2");
        Expect(roundTrip.Apply(Remove(observer, boss, c2, ZoneHitKind.Visible)) == ZoneHitApplyStatus.Applied, "leave cell 2 again");
        Expect(roundTrip.Apply(Remove(observer, boss, c2, ZoneHitKind.Visible)) == ZoneHitApplyStatus.Unchanged, "duplicate leave after re-entry unchanged");
        Expect(roundTrip.Apply(Add(observer, boss, c1, ZoneHitKind.Visible)) == ZoneHitApplyStatus.Applied, "back to cell 1");
        ZoneBatchResult same = roundTrip.PublishBatch();
        Expect(same.States.Length == 1 && StateEquals(same, observer, boss, 1, 0, Zone.Visible) && same.Changes.Length == 0, "same-frame multi-cell round trip yields zero notification");

        EntityHandle transient = Ent(6);
        CellKey c3 = Cell(3);
        Expect(roundTrip.Apply(Add(observer, transient, c3, ZoneHitKind.Visible)) == ZoneHitApplyStatus.Applied && roundTrip.Apply(Remove(observer, transient, c3, ZoneHitKind.Visible)) == ZoneHitApplyStatus.Applied, "hidden to visible to hidden in one batch");
        ZoneBatchResult transientResult = roundTrip.PublishBatch();
        Expect(transientResult.States.Length == 1 && StateEquals(transientResult, observer, transient, 0, 0, Zone.Hidden) && transientResult.Changes.Length == 0, "enter/leave transient yields no net event");
        Expect(!roundTrip.TryGetState(observer, transient, out _), "transient hidden pruned");
    }

    private static void GenerationsUnderflowAndRebuild()
    {
        var reducer = new ObserverZoneReducer(world);
        ObserverHandle observer = Obs(5);
        EntityHandle oldGeneration = Ent(6, 1);
        EntityHandle newGeneration = Ent(6, 2);
        CellKey c1 = Cell(1);
        Expect(reducer.Establish(observer, oldGeneration, [new CellHit(c1, ZoneHitKind.Visible)]) == ZoneHitApplyStatus.Applied, "old generation baseline");
        Expect(reducer.Apply(Remove(observer, oldGeneration, c1, ZoneHitKind.Visible)) == ZoneHitApplyStatus.Applied, "old generation loses hit");
        Expect(reducer.Apply(Add(observer, newGeneration, c1, ZoneHitKind.Visible)) == ZoneHitApplyStatus.Applied, "new generation gains hit same slot/cell");
        ZoneBatchResult generationResult = reducer.PublishBatch();
        Expect(generationResult.States.Length == 2, "same slot different generations remain two records");
        Expect(StateEquals(generationResult, observer, oldGeneration, 0, 0, Zone.Hidden) && StateEquals(generationResult, observer, newGeneration, 1, 0, Zone.Visible), "old generation Hidden and new generation Visible");
        Expect(generationResult.Changes.Length == 2 && ChangeEquals(generationResult, observer, oldGeneration, Zone.Visible, Zone.Hidden) && ChangeEquals(generationResult, observer, newGeneration, Zone.Hidden, Zone.Visible), "old exit and new enter do not cancel each other");
        Expect(!reducer.TryGetState(observer, oldGeneration, out _) && reducer.TryGetState(observer, newGeneration, out ObserverZoneState fresh) && fresh.Band == Zone.Visible, "old generation removed, new generation queryable");

        Expect(reducer.Apply(Remove(observer, newGeneration, Cell(9), ZoneHitKind.Visible)) == ZoneHitApplyStatus.Unchanged, "remove absent cell is idempotent");
        ZoneBatchResult absent = reducer.PublishBatch();
        Expect(absent.States.Length == 0 && absent.Changes.Length == 0, "absent remove cannot produce negative count or event");
        Expect(reducer.Apply(Remove(observer, newGeneration, c1, ZoneHitKind.Visible)) == ZoneHitApplyStatus.Applied, "remove real hit");
        Expect(reducer.Apply(Remove(observer, newGeneration, c1, ZoneHitKind.Visible)) == ZoneHitApplyStatus.Unchanged, "duplicate remove cannot underflow");
        ZoneBatchResult hidden = reducer.PublishBatch();
        Expect(hidden.States.Length == 1 && StateEquals(hidden, observer, newGeneration, 0, 0, Zone.Hidden) && hidden.Changes.Length == 1 && ChangeEquals(hidden, observer, newGeneration, Zone.Visible, Zone.Hidden), "duplicate remove yields one clean exit");
        Expect(reducer.Apply(Remove(observer, newGeneration, c1, ZoneHitKind.Visible)) == ZoneHitApplyStatus.Unchanged, "remove after hidden is unchanged");
        ZoneBatchResult stillHidden = reducer.PublishBatch();
        Expect(stillHidden.States.Length == 0 && stillHidden.Changes.Length == 0, "no repeated notification");

        bool rejectedNegative = false;
        try
        {
            _ = new ObserverZoneState(observer, newGeneration, -1, 0);
        }
        catch (ArgumentOutOfRangeException)
        {
            rejectedNegative = true;
        }
        Expect(rejectedNegative, "state type rejects negative counts");

        var rebuild = new ObserverZoneReducer(world);
        EntityHandle entity = Ent(7);
        CellKey c2 = Cell(2);
        Expect(rebuild.Establish(observer, entity, [new CellHit(c1, ZoneHitKind.Visible)]) == ZoneHitApplyStatus.Applied, "rebuild initial");
        Expect(rebuild.ClearObserver(observer) && !rebuild.TryGetState(observer, entity, out _), "clear drops observer local state");
        Expect(rebuild.Establish(observer, entity, [new CellHit(c1, ZoneHitKind.Visible), new CellHit(c2, ZoneHitKind.Preload)]) == ZoneHitApplyStatus.Applied, "rebuild from published local cells");
        Expect(rebuild.TryGetState(observer, entity, out ObserverZoneState rebuilt) && rebuilt == new ObserverZoneState(observer, entity, 1, 1), "rebuilt counts match local cells");
        ZoneBatchResult rebuildBaseline = rebuild.PublishBatch();
        Expect(rebuildBaseline.States.Length == 0 && rebuildBaseline.Changes.Length == 0, "baseline rebuild emits nothing");
        Expect(rebuild.Apply(Remove(observer, entity, c1, ZoneHitKind.Visible)) == ZoneHitApplyStatus.Applied, "increment after rebuild");
        ZoneBatchResult afterRebuild = rebuild.PublishBatch();
        Expect(afterRebuild.States.Length == 1 && StateEquals(afterRebuild, observer, entity, 0, 1, Zone.Preload) && afterRebuild.Changes.Length == 1 && ChangeEquals(afterRebuild, observer, entity, Zone.Visible, Zone.Preload), "post-rebuild increments continue from rebuilt truth");
    }

    private static void ObserverIsolation()
    {
        var reducer = new ObserverZoneReducer(world);
        ObserverHandle first = Obs(0);
        ObserverHandle second = Obs(1);
        EntityHandle entity = Ent(2);
        CellKey c1 = Cell(1);
        Expect(reducer.Establish(first, entity, [new CellHit(c1, ZoneHitKind.Visible)]) == ZoneHitApplyStatus.Applied, "first observer state");
        Expect(reducer.Establish(second, entity, [new CellHit(c1, ZoneHitKind.Preload)]) == ZoneHitApplyStatus.Applied, "second observer state");
        Expect(reducer.TryGetState(first, entity, out ObserverZoneState firstState) && firstState.Band == Zone.Visible, "first sees Visible");
        Expect(reducer.TryGetState(second, entity, out ObserverZoneState secondState) && secondState.Band == Zone.Preload, "second sees Preload");
        Expect(reducer.Apply(Remove(first, entity, c1, ZoneHitKind.Visible)) == ZoneHitApplyStatus.Applied, "first loses hit");
        ZoneBatchResult result = reducer.PublishBatch();
        Expect(result.States.Length == 1 && StateEquals(result, first, entity, 0, 0, Zone.Hidden) && result.Changes.Length == 1 && ChangeEquals(result, first, entity, Zone.Visible, Zone.Hidden), "first change isolated");
        Expect(reducer.TryGetState(second, entity, out ObserverZoneState untouched) && untouched == secondState, "second observer unaffected by first removal");
        CellKey c2 = Cell(2);
        Expect(reducer.Establish(first, entity, [new CellHit(c2, ZoneHitKind.Visible)]) == ZoneHitApplyStatus.Applied, "re-establish first for clear test");
        Expect(reducer.ClearObserver(first) && reducer.ClearObserver(first) == false && reducer.ClearObserver(new ObserverHandle(new WorldSession(21, 6), 0, 1)) == false, "clear only valid existing observer");
        Expect(reducer.TryGetState(second, entity, out ObserverZoneState afterClear) && afterClear == secondState, "clearing first leaves second state");
    }

    private static void ValidationLayersAndOrdering()
    {
        var reducer = new ObserverZoneReducer(world);
        ObserverHandle observer = Obs(0);
        EntityHandle entity = Ent(0);
        CellKey c1 = Cell(1);
        Expect(reducer.Apply(Add(new ObserverHandle(world, -1, 1), entity, c1, ZoneHitKind.Visible)) == ZoneHitApplyStatus.InvalidHandle, "negative observer slot rejected");
        Expect(reducer.Apply(Add(new ObserverHandle(world, 0, 0), entity, c1, ZoneHitKind.Visible)) == ZoneHitApplyStatus.InvalidHandle, "zero observer generation rejected");
        Expect(reducer.Apply(Add(new ObserverHandle(new WorldSession(21, 6), 0, 1), entity, c1, ZoneHitKind.Visible)) == ZoneHitApplyStatus.InvalidHandle, "wrong session observer rejected");
        Expect(reducer.Apply(Add(new ObserverHandle(new WorldSession(22, 5), 0, 1), entity, c1, ZoneHitKind.Visible)) == ZoneHitApplyStatus.InvalidHandle, "wrong world observer rejected");
        Expect(reducer.Apply(Add(observer, new EntityHandle(world, 0, 0), c1, ZoneHitKind.Visible)) == ZoneHitApplyStatus.InvalidHandle, "zero entity generation rejected");
        Expect(reducer.Apply(Add(observer, new EntityHandle(new WorldSession(21, 6), 0, 1), c1, ZoneHitKind.Visible)) == ZoneHitApplyStatus.InvalidHandle, "wrong session entity rejected");
        Expect(reducer.Apply(Add(new ObserverHandle(world, 0, 1), entity, new CellKey((IndexLayer)99, 0, 0), ZoneHitKind.Visible)) == ZoneHitApplyStatus.InvalidInput, "unknown layer rejected");
        Expect(reducer.Apply(Add(observer, entity, c1, (ZoneHitKind)99)) == ZoneHitApplyStatus.InvalidInput, "unknown hit kind rejected");
        Expect(reducer.Apply(Remove(observer, entity, c1, ZoneHitKind.Visible)) == ZoneHitApplyStatus.Unchanged, "remove on untouched valid key unchanged");
        Expect(!reducer.TryGetState(observer, entity, out _), "rejected inputs did not create or corrupt state");

        Expect(reducer.Establish(observer, entity, [new CellHit(c1, ZoneHitKind.Visible)]) == ZoneHitApplyStatus.Applied, "valid establish before rejected snapshot");
        Expect(reducer.Establish(observer, entity, [new CellHit(c1, ZoneHitKind.Visible), new CellHit(c1, ZoneHitKind.Preload)]) == ZoneHitApplyStatus.InvalidInput, "same cell both V and U rejected");
        Expect(reducer.Apply(Add(observer, entity, new CellKey((IndexLayer)99, 0, 0), ZoneHitKind.Visible)) == ZoneHitApplyStatus.InvalidInput, "invalid delta rejected");
        Expect(reducer.TryGetState(observer, entity, out ObserverZoneState kept) && kept == new ObserverZoneState(observer, entity, 1, 0), "failed establish preserves previous baseline");

        var layers = new ObserverZoneReducer(world);
        ObserverHandle layerObserver = Obs(2);
        EntityHandle layerEntity = Ent(2);
        CellKey coarse = Cell(0, 0, IndexLayer.Coarse);
        CellKey fine = Cell(0, 0, IndexLayer.Fine);
        CellKey other = Cell(0, 1, IndexLayer.Coarse);
        Expect(layers.Establish(layerObserver, layerEntity, [new CellHit(coarse, ZoneHitKind.Visible), new CellHit(coarse, ZoneHitKind.Visible), new CellHit(fine, ZoneHitKind.Visible), new CellHit(other, ZoneHitKind.Preload)]) == ZoneHitApplyStatus.Applied, "multi-layer establish dedupes same cell");
        Expect(layers.TryGetState(layerObserver, layerEntity, out ObserverZoneState layerStart) && layerStart == new ObserverZoneState(layerObserver, layerEntity, 2, 1), "same coordinates on Fine and Coarse count as distinct cells");
        Expect(layers.Apply(Remove(layerObserver, layerEntity, coarse, ZoneHitKind.Visible)) == ZoneHitApplyStatus.Applied, "lose coarse layer cell");
        ZoneBatchResult layerLoss = layers.PublishBatch();
        Expect(layerLoss.States.Length == 1 && StateEquals(layerLoss, layerObserver, layerEntity, 1, 1, Zone.Visible) && layerLoss.Changes.Length == 0, "fine cell keeps entity Visible without event");
        Expect(layers.Apply(Remove(layerObserver, layerEntity, fine, ZoneHitKind.Visible)) == ZoneHitApplyStatus.Applied, "lose fine layer cell");
        ZoneBatchResult layerPreload = layers.PublishBatch();
        Expect(layerPreload.Changes.Length == 1 && ChangeEquals(layerPreload, layerObserver, layerEntity, Zone.Visible, Zone.Preload) && StateEquals(layerPreload, layerObserver, layerEntity, 0, 1, Zone.Preload), "coarse-only hit remains Preload");

        var ordering = new ObserverZoneReducer(world);
        ObserverHandle highObserver = Obs(2);
        ObserverHandle lowObserver = Obs(1);
        EntityHandle highEntity = Ent(3);
        EntityHandle lowEntity = Ent(1);
        EntityHandle middleEntity = Ent(2);
        CellKey c9 = Cell(9);
        Expect(ordering.Apply(Add(highObserver, highEntity, c9, ZoneHitKind.Visible)) == ZoneHitApplyStatus.Applied, "ordering high/high");
        Expect(ordering.Apply(Add(lowObserver, highEntity, c9, ZoneHitKind.Visible)) == ZoneHitApplyStatus.Applied, "ordering low observer");
        Expect(ordering.Apply(Add(highObserver, lowEntity, c9, ZoneHitKind.Visible)) == ZoneHitApplyStatus.Applied, "ordering high/low");
        Expect(ordering.Apply(Add(highObserver, middleEntity, c9, ZoneHitKind.Visible)) == ZoneHitApplyStatus.Applied, "ordering high/middle");
        ZoneBatchResult ordered = ordering.PublishBatch();
        Expect(ordered.States.Length == 4 && ordered.Changes.Length == 4, "ordering four distinct keys one change each");
        Expect(ordered.States[0] == new ObserverZoneState(lowObserver, highEntity, 1, 0), "low observer first, entity slot 3");
        Expect(ordered.States[1] == new ObserverZoneState(highObserver, lowEntity, 1, 0), "high observer then entity slot 1");
        Expect(ordered.States[2] == new ObserverZoneState(highObserver, middleEntity, 1, 0), "high observer then entity slot 2");
        Expect(ordered.States[3] == new ObserverZoneState(highObserver, highEntity, 1, 0), "high observer then entity slot 3");
        Expect(ordered.Changes[0].Observer == lowObserver && ordered.Changes[1].Observer == highObserver && ordered.Changes[1].Change.Entity == lowEntity && ordered.Changes[2].Change.Entity == middleEntity && ordered.Changes[3].Change.Entity == highEntity, "changes use same stable ordering");
    }

    private static int Main()
    {
        try
        {
            ManualO01();
            VisiblePriorityAndPruning();
            SwapAndRoundTrip();
            GenerationsUnderflowAndRebuild();
            ObserverIsolation();
            ValidationLayersAndOrdering();
            Console.WriteLine($"A15 author self-test PASS ({checks} assertions): O01 multi-cell/two observers, V/U swap, round-trip zero net, Visible priority, generations, no negative hits, rebuild, validation.");
            return 0;
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"A15 author self-test FAIL after {checks} assertions: {ex.GetType().Name}: {ex.Message}");
            return 1;
        }
    }
}
