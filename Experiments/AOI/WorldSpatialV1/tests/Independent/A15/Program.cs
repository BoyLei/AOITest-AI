using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using WorldSpatial.V1.Contracts;
using WorldSpatial.V1.Observers.Reducer;
using WorldSpatial.V1.Ports;

namespace Independent.A15
{
    /// <summary>独立参考模型：仅按观察者×稳定身份的有效格集合归约，不复用产品归约器实现。</summary>
    internal sealed class Oracle
    {
        private readonly record struct Key(ObserverHandle observer, EntityHandle entity);

        private readonly Dictionary<ObserverHandle, Dictionary<EntityHandle, Dictionary<CellKey, ZoneHitKind>>> hits = new();
        private readonly Dictionary<ObserverHandle, Dictionary<EntityHandle, Zone>> published = new();
        private readonly HashSet<Key> touched = new();

        public ZoneHitApplyStatus Establish(ObserverHandle observer, EntityHandle entity, ReadOnlySpan<CellHit> input)
        {
            if (!IsValidOwner(observer.Owner) || !IsValidOwner(entity.Owner))
            {
                return ZoneHitApplyStatus.InvalidHandle;
            }

            var unique = new Dictionary<CellKey, ZoneHitKind>();
            for (int i = 0; i < input.Length; i++)
            {
                CellHit hit = input[i];
                if (!IsValidCell(hit.Cell) || !IsValidKind(hit.Kind))
                {
                    return ZoneHitApplyStatus.InvalidInput;
                }

                if (unique.TryGetValue(hit.Cell, out ZoneHitKind prior))
                {
                    if (prior != hit.Kind)
                    {
                        return ZoneHitApplyStatus.InvalidInput;
                    }

                    continue;
                }

                unique.Add(hit.Cell, hit.Kind);
            }

            touched.Remove(new Key(observer, entity));
            if (unique.Count == 0)
            {
                RemoveRecord(observer, entity);
                return ZoneHitApplyStatus.Applied;
            }

            if (!hits.TryGetValue(observer, out Dictionary<EntityHandle, Dictionary<CellKey, ZoneHitKind>>? byEntity))
            {
                byEntity = new Dictionary<EntityHandle, Dictionary<CellKey, ZoneHitKind>>();
                hits.Add(observer, byEntity);
            }

            if (!published.TryGetValue(observer, out Dictionary<EntityHandle, Zone>? bands))
            {
                bands = new Dictionary<EntityHandle, Zone>();
                published.Add(observer, bands);
            }

            byEntity[entity] = unique;
            bands[entity] = BandOf(unique.Values);
            return ZoneHitApplyStatus.Applied;
        }

        public ZoneHitApplyStatus Apply(ZoneHitDelta delta)
        {
            if (!IsValidOwner(delta.Observer.Owner) || !IsValidOwner(delta.Entity.Owner))
            {
                return ZoneHitApplyStatus.InvalidHandle;
            }

            if (!IsValidCell(delta.Cell) || !IsValidKind(delta.Kind))
            {
                return ZoneHitApplyStatus.InvalidInput;
            }

            if (!hits.TryGetValue(delta.Observer, out Dictionary<EntityHandle, Dictionary<CellKey, ZoneHitKind>>? byEntity))
            {
                if (!delta.Added)
                {
                    return ZoneHitApplyStatus.Unchanged;
                }

                byEntity = new Dictionary<EntityHandle, Dictionary<CellKey, ZoneHitKind>>();
                hits.Add(delta.Observer, byEntity);
            }

            if (!byEntity.TryGetValue(delta.Entity, out Dictionary<CellKey, ZoneHitKind>? byCell))
            {
                if (!delta.Added)
                {
                    return ZoneHitApplyStatus.Unchanged;
                }

                byCell = new Dictionary<CellKey, ZoneHitKind>();
                byEntity.Add(delta.Entity, byCell);
                EnsureBands(delta.Observer)[delta.Entity] = Zone.Hidden;
            }

            if (delta.Added)
            {
                if (byCell.TryGetValue(delta.Cell, out ZoneHitKind prior))
                {
                    if (prior == delta.Kind)
                    {
                        return ZoneHitApplyStatus.Unchanged;
                    }

                    byCell[delta.Cell] = delta.Kind;
                }
                else
                {
                    byCell.Add(delta.Cell, delta.Kind);
                }
            }
            else
            {
                if (!byCell.TryGetValue(delta.Cell, out ZoneHitKind prior) || prior != delta.Kind)
                {
                    return ZoneHitApplyStatus.Unchanged;
                }

                byCell.Remove(delta.Cell);
            }

            touched.Add(new Key(delta.Observer, delta.Entity));
            return ZoneHitApplyStatus.Applied;
        }

        public bool ClearObserver(ObserverHandle observer)
        {
            if (!IsValidOwner(observer.Owner))
            {
                return false;
            }

            hits.Remove(observer);
            published.Remove(observer);
            return true;
        }

        public bool TryGetState(ObserverHandle observer, EntityHandle entity, out ObserverZoneState state)
        {
            if (!IsValidOwner(observer.Owner) || !IsValidOwner(entity.Owner))
            {
                state = default;
                return false;
            }

            if (hits.TryGetValue(observer, out Dictionary<EntityHandle, Dictionary<CellKey, ZoneHitKind>>? byEntity) &&
                byEntity.TryGetValue(entity, out Dictionary<CellKey, ZoneHitKind>? byCell))
            {
                int visible = 0;
                int preload = 0;
                foreach (ZoneHitKind kind in byCell.Values)
                {
                    if (kind == ZoneHitKind.Visible)
                    {
                        visible++;
                    }
                    else
                    {
                        preload++;
                    }
                }

                state = new ObserverZoneState(observer, entity, visible, preload);
                return true;
            }

            state = default;
            return false;
        }

        public (ObserverZoneState[] States, ObserverZoneChange[] Changes) PublishBatch()
        {
            if (touched.Count == 0)
            {
                return (Array.Empty<ObserverZoneState>(), Array.Empty<ObserverZoneChange>());
            }

            var states = new List<ObserverZoneState>();
            var changes = new List<ObserverZoneChange>();
            foreach (Key key in touched)
            {
                if (!hits.TryGetValue(key.observer, out Dictionary<EntityHandle, Dictionary<CellKey, ZoneHitKind>>? byEntity) ||
                    !byEntity.TryGetValue(key.entity, out Dictionary<CellKey, ZoneHitKind>? byCell))
                {
                    continue;
                }

                Zone band = BandOf(byCell.Values);
                Zone prior = EnsureBands(key.observer)[key.entity];
                states.Add(new ObserverZoneState(key.observer, key.entity, Count(byCell.Values, ZoneHitKind.Visible), Count(byCell.Values, ZoneHitKind.Preload)));
                if (band != prior)
                {
                    changes.Add(new ObserverZoneChange(key.observer, new ZoneChange(key.entity, prior, band)));
                    EnsureBands(key.observer)[key.entity] = band;
                }

                if (band == Zone.Hidden)
                {
                    RemoveRecord(key.observer, key.entity);
                }
            }

            touched.Clear();
            ObserverZoneState[] orderedStates = states.ToArray();
            ObserverZoneChange[] orderedChanges = changes.ToArray();
            Array.Sort(orderedStates, CompareState);
            Array.Sort(orderedChanges, CompareChange);
            return (orderedStates, orderedChanges);
        }

        private Dictionary<EntityHandle, Zone> EnsureBands(ObserverHandle observer)
        {
            if (!published.TryGetValue(observer, out Dictionary<EntityHandle, Zone>? bands))
            {
                bands = new Dictionary<EntityHandle, Zone>();
                published.Add(observer, bands);
            }

            return bands;
        }

        private void RemoveRecord(ObserverHandle observer, EntityHandle entity)
        {
            if (hits.TryGetValue(observer, out Dictionary<EntityHandle, Dictionary<CellKey, ZoneHitKind>>? byEntity))
            {
                byEntity.Remove(entity);
                if (byEntity.Count == 0)
                {
                    hits.Remove(observer);
                }
            }

            if (published.TryGetValue(observer, out Dictionary<EntityHandle, Zone>? bands))
            {
                bands.Remove(entity);
                if (bands.Count == 0)
                {
                    published.Remove(observer);
                }
            }
        }

        private static Zone BandOf(IEnumerable<ZoneHitKind> kinds)
        {
            int visible = 0;
            int preload = 0;
            foreach (ZoneHitKind kind in kinds)
            {
                if (kind == ZoneHitKind.Visible)
                {
                    visible++;
                }
                else
                {
                    preload++;
                }
            }

            if (visible > 0)
            {
                return Zone.Visible;
            }

            return preload > 0 ? Zone.Preload : Zone.Hidden;
        }

        private static int Count(IEnumerable<ZoneHitKind> kinds, ZoneHitKind target)
        {
            int count = 0;
            foreach (ZoneHitKind kind in kinds)
            {
                if (kind == target)
                {
                    count++;
                }
            }

            return count;
        }

        private static bool IsValidOwner(WorldSession owner)
        {
            return owner.WorldId > 0 && owner.SessionId > 0;
        }

        private static bool IsValidCell(CellKey cell)
        {
            return cell.Layer is IndexLayer.Static or IndexLayer.Fine or IndexLayer.Coarse or IndexLayer.Large;
        }

        private static bool IsValidKind(ZoneHitKind kind)
        {
            return kind is ZoneHitKind.Visible or ZoneHitKind.Preload;
        }

        private static int CompareState(ObserverZoneState left, ObserverZoneState right)
        {
            int order = CompareHandle(left.Observer.Owner, left.Observer.Slot, left.Observer.Generation, right.Observer.Owner, right.Observer.Slot, right.Observer.Generation);
            return order != 0 ? order : CompareHandle(left.Entity.Owner, left.Entity.Slot, left.Entity.Generation, right.Entity.Owner, right.Entity.Slot, right.Entity.Generation);
        }

        private static int CompareChange(ObserverZoneChange left, ObserverZoneChange right)
        {
            int order = CompareHandle(left.Observer.Owner, left.Observer.Slot, left.Observer.Generation, right.Observer.Owner, right.Observer.Slot, right.Observer.Generation);
            return order != 0
                ? order
                : CompareHandle(left.Change.Entity.Owner, left.Change.Entity.Slot, left.Change.Entity.Generation, right.Change.Entity.Owner, right.Change.Entity.Slot, right.Change.Entity.Generation);
        }

        private static int CompareHandle(WorldSession lo, int ls, long lg, WorldSession ro, int rs, long rg)
        {
            int order = lo.WorldId.CompareTo(ro.WorldId);
            if (order != 0)
            {
                return order;
            }

            order = lo.SessionId.CompareTo(ro.SessionId);
            if (order != 0)
            {
                return order;
            }

            order = ls.CompareTo(rs);
            return order != 0 ? order : lg.CompareTo(rg);
        }
    }

    /// <summary>A15 独立观察执行席：固定流手算真值与独立参考模型交叉核对多格净状态归约。</summary>
    internal static class Program
    {
        private static readonly WorldSession own = new(7, 1);
        private static readonly WorldSession otherSession = new(7, 2);
        private static readonly WorldSession otherWorld = new(8, 1);
        private static readonly ObserverHandle obsA = new(own, 0, 1);
        private static readonly ObserverHandle obsB = new(own, 1, 1);
        private static readonly EntityHandle boss = new(own, 3, 5);
        private static readonly EntityHandle bossReborn = new(own, 3, 6);
        private static readonly EntityHandle mob = new(own, 4, 2);

        // 格编号 0–4 对应 test-design O01；层 Fine，Z=0。不同层同 X/Z 是不同 CellKey。
        private static readonly CellKey c0 = new(IndexLayer.Fine, 0, 0);
        private static readonly CellKey c1 = new(IndexLayer.Fine, 1, 0);
        private static readonly CellKey c2 = new(IndexLayer.Fine, 2, 0);
        private static readonly CellKey c3 = new(IndexLayer.Fine, 3, 0);
        private static readonly CellKey c4 = new(IndexLayer.Fine, 4, 0);
        private static readonly CellKey coarseC1 = new(IndexLayer.Coarse, 1, 0);
        private static readonly CellKey negC1 = new(IndexLayer.Fine, -1, -2);

        private static int checks;
        private static int failures;
        private static string firstError = string.Empty;

        private static void Expect<T>(string label, T expected, T actual)
        {
            checks++;
            bool ok = EqualityComparer<T>.Default.Equals(expected, actual);
            if (!ok)
            {
                failures++;
                if (firstError.Length == 0)
                {
                    firstError = label + ": expected=" + expected + " actual=" + actual;
                }
            }

            Console.WriteLine(JsonSerializer.Serialize(new { kind = "assert", id = label, expected, actual, ok }));
        }

        private static void ExpectState(string label, ObserverZoneReducer reducer, ObserverHandle observer, EntityHandle entity, bool present, int visible, int preload)
        {
            bool found = reducer.TryGetState(observer, entity, out ObserverZoneState state);
            Expect(label + ".present", present, found);
            if (present)
            {
                Expect(label + ".visible", visible, state.VisibleHits);
                Expect(label + ".preload", preload, state.PreloadHits);
                Zone wantBand = visible > 0 ? Zone.Visible : preload > 0 ? Zone.Preload : Zone.Hidden;
                Expect(label + ".band", wantBand, state.Band);
            }
        }

        private static string ChangesKey(IEnumerable<ObserverZoneChange> changes)
        {
            return string.Join("|", changes.Select(c =>
                c.Observer.Slot + ":" + c.Observer.Generation + "/" +
                c.Change.Entity.Slot + ":" + c.Change.Entity.Generation + "/" +
                c.Change.Old + "->" + c.Change.New).OrderBy(s => s, StringComparer.Ordinal));
        }

        private static string ExpectedChangesKey(params (ObserverHandle Observer, EntityHandle Entity, Zone Old, Zone New)[] items)
        {
            return string.Join("|", items.Select(i =>
                i.Observer.Slot + ":" + i.Observer.Generation + "/" +
                i.Entity.Slot + ":" + i.Entity.Generation + "/" +
                i.Old + "->" + i.New).OrderBy(s => s, StringComparer.Ordinal));
        }

        private static void ExpectBatch(string label, ZoneBatchResult result, params (ObserverHandle Observer, EntityHandle Entity, Zone Old, Zone New)[] expectedChanges)
        {
            ObserverZoneState[] states = result.States.ToArray();
            foreach (ObserverZoneState state in states)
            {
                Expect(label + ".nonneg", true, state.VisibleHits >= 0 && state.PreloadHits >= 0);
            }

            Expect(label + ".changes", ExpectedChangesKey(expectedChanges), ChangesKey(result.Changes.ToArray()));
            Expect(label + ".uniqueChanges", true, result.Changes.Length <= states.Length);
        }

        private static ZoneHitDelta Add(ObserverHandle obs, EntityHandle ent, CellKey cell, ZoneHitKind kind)
        {
            return new ZoneHitDelta(obs, ent, cell, kind, true);
        }

        private static ZoneHitDelta Remove(ObserverHandle obs, EntityHandle ent, CellKey cell, ZoneHitKind kind)
        {
            return new ZoneHitDelta(obs, ent, cell, kind, false);
        }

        private static void Establish(ObserverZoneReducer reducer, ObserverHandle obs, EntityHandle ent, params CellHit[] hits)
        {
            Expect("establish." + obs.Slot + "." + ent.Generation, ZoneHitApplyStatus.Applied, reducer.Establish(obs, ent, hits));
        }

        /// <summary>场景 O01 固定流手算：甲 V={1,2},U={3}，乙 V={4},U={2}；boss 失去一格仍可见，双观察者相异。</summary>
        private static void CaseO01FixedStream()
        {
            var reducer = new ObserverZoneReducer(own);
            Establish(reducer, obsA, boss, new CellHit(c1, ZoneHitKind.Visible), new CellHit(c2, ZoneHitKind.Visible));
            Establish(reducer, obsB, boss, new CellHit(c2, ZoneHitKind.Preload));
            ExpectBatch("O01.init.noNotify", reducer.PublishBatch());
            ExpectState("O01.init.A", reducer, obsA, boss, true, 2, 0);
            ExpectState("O01.init.B", reducer, obsB, boss, true, 0, 1);

            // boss G {1,2} -> {2,3}：甲失去可见格 1、得到仅缓冲格 3 -> vis=1,pre=1 仍 Visible；乙不变仍 Preload。
            Expect("O01.batch1.A.rmC1", ZoneHitApplyStatus.Applied, reducer.Apply(Remove(obsA, boss, c1, ZoneHitKind.Visible)));
            Expect("O01.batch1.A.addC3", ZoneHitApplyStatus.Applied, reducer.Apply(Add(obsA, boss, c3, ZoneHitKind.Preload)));
            ExpectBatch("O01.batch1.zeroNotify", reducer.PublishBatch());
            ExpectState("O01.batch1.A", reducer, obsA, boss, true, 1, 1);
            ExpectState("O01.batch1.B", reducer, obsB, boss, true, 0, 1);

            // boss G {2,3} -> {3,4}：甲仅 Visible->Preload，乙仅 Preload->Visible。
            Expect("O01.batch2.A.rmC2", ZoneHitApplyStatus.Applied, reducer.Apply(Remove(obsA, boss, c2, ZoneHitKind.Visible)));
            Expect("O01.batch2.B.rmC2", ZoneHitApplyStatus.Applied, reducer.Apply(Remove(obsB, boss, c2, ZoneHitKind.Preload)));
            Expect("O01.batch2.B.addC4", ZoneHitApplyStatus.Applied, reducer.Apply(Add(obsB, boss, c4, ZoneHitKind.Visible)));
            ExpectBatch("O01.batch2.net", reducer.PublishBatch(),
                (obsA, boss, Zone.Visible, Zone.Preload),
                (obsB, boss, Zone.Preload, Zone.Visible));
            ExpectState("O01.batch2.A", reducer, obsA, boss, true, 0, 1);
            ExpectState("O01.batch2.B", reducer, obsB, boss, true, 1, 0);

            // 观察者执行顺序与批内 delta 顺序交换，逐观察者真值必须相同。
            var reversed = new ObserverZoneReducer(own);
            Establish(reversed, obsA, boss, new CellHit(c1, ZoneHitKind.Visible), new CellHit(c2, ZoneHitKind.Visible));
            Establish(reversed, obsB, boss, new CellHit(c2, ZoneHitKind.Preload));
            reversed.PublishBatch();
            Expect("O01.rev.A.rmC1", ZoneHitApplyStatus.Applied, reversed.Apply(Remove(obsA, boss, c1, ZoneHitKind.Visible)));
            Expect("O01.rev.A.addC3", ZoneHitApplyStatus.Applied, reversed.Apply(Add(obsA, boss, c3, ZoneHitKind.Preload)));
            ExpectBatch("O01.rev.batch1", reversed.PublishBatch());
            Expect("O01.rev.B.addC4", ZoneHitApplyStatus.Applied, reversed.Apply(Add(obsB, boss, c4, ZoneHitKind.Visible)));
            Expect("O01.rev.A.rmC2", ZoneHitApplyStatus.Applied, reversed.Apply(Remove(obsA, boss, c2, ZoneHitKind.Visible)));
            Expect("O01.rev.B.rmC2", ZoneHitApplyStatus.Applied, reversed.Apply(Remove(obsB, boss, c2, ZoneHitKind.Preload)));
            ExpectBatch("O01.rev.batch2", reversed.PublishBatch(),
                (obsA, boss, Zone.Visible, Zone.Preload),
                (obsB, boss, Zone.Preload, Zone.Visible));
            ExpectState("O01.rev.A", reversed, obsA, boss, true, 0, 1);
            ExpectState("O01.rev.B", reversed, obsB, boss, true, 1, 0);
        }

        /// <summary>场景 design/12 §3 手算表：多格部分进出、同帧可见格换格、Visible 优先、Preload->Hidden。</summary>
        private static void CaseMultiCellTable()
        {
            var reducer = new ObserverZoneReducer(own);
            // 初始占格 1、2 在可见，格 3 在缓冲：vis=2, pre=1，只进入一次 Visible。
            Establish(reducer, obsA, boss,
                new CellHit(c1, ZoneHitKind.Visible),
                new CellHit(c2, ZoneHitKind.Visible),
                new CellHit(c3, ZoneHitKind.Preload));
            ExpectBatch("T12.init", reducer.PublishBatch());
            ExpectState("T12.row1", reducer, obsA, boss, true, 2, 1);

            // 离开可见格 1：vis=1, pre=1，仍 Visible，无通知。
            Expect("T12.row2.apply", ZoneHitApplyStatus.Applied, reducer.Apply(Remove(obsA, boss, c1, ZoneHitKind.Visible)));
            ExpectBatch("T12.row2", reducer.PublishBatch());
            ExpectState("T12.row2", reducer, obsA, boss, true, 1, 1);

            // 同批从可见格 2 搬到另一可见格 4：合并删/加后仍 Visible，不发假退出。
            Expect("T12.row3.rm", ZoneHitApplyStatus.Applied, reducer.Apply(Remove(obsA, boss, c2, ZoneHitKind.Visible)));
            Expect("T12.row3.add", ZoneHitApplyStatus.Applied, reducer.Apply(Add(obsA, boss, c4, ZoneHitKind.Visible)));
            ExpectBatch("T12.row3", reducer.PublishBatch());
            ExpectState("T12.row3", reducer, obsA, boss, true, 1, 1);

            // 格 4 改为缓冲（同格 V->U 迁移）：vis=0, pre=2，Visible->Preload 一次。
            Expect("T12.row4.migrate", ZoneHitApplyStatus.Applied, reducer.Apply(Add(obsA, boss, c4, ZoneHitKind.Preload)));
            ExpectBatch("T12.row4", reducer.PublishBatch(), (obsA, boss, Zone.Visible, Zone.Preload));
            ExpectState("T12.row4", reducer, obsA, boss, true, 0, 2);

            // 最后两个缓冲命中都失效：Preload->Hidden 一次，Hidden 记录清理。
            Expect("T12.row5.rmC3", ZoneHitApplyStatus.Applied, reducer.Apply(Remove(obsA, boss, c3, ZoneHitKind.Preload)));
            Expect("T12.row5.rmC4", ZoneHitApplyStatus.Applied, reducer.Apply(Remove(obsA, boss, c4, ZoneHitKind.Preload)));
            ExpectBatch("T12.row5", reducer.PublishBatch(), (obsA, boss, Zone.Preload, Zone.Hidden));
            ExpectState("T12.row5", reducer, obsA, boss, false, 0, 0);
            ExpectBatch("T12.row5.empty", reducer.PublishBatch());
        }

        /// <summary>场景往返零通知与 Visible 优先：同帧多次进出只按批初/批末产出至多一条净变化。</summary>
        private static void CaseSameFrameRoundTrip()
        {
            var reducer = new ObserverZoneReducer(own);
            // 同帧往返：Hidden -> Visible -> Hidden -> Preload -> Hidden，批末等于批初 -> 零通知。
            Expect("RT1.addV", ZoneHitApplyStatus.Applied, reducer.Apply(Add(obsA, mob, c1, ZoneHitKind.Visible)));
            Expect("RT1.rmV", ZoneHitApplyStatus.Applied, reducer.Apply(Remove(obsA, mob, c1, ZoneHitKind.Visible)));
            Expect("RT1.addP", ZoneHitApplyStatus.Applied, reducer.Apply(Add(obsA, mob, c3, ZoneHitKind.Preload)));
            Expect("RT1.rmP", ZoneHitApplyStatus.Applied, reducer.Apply(Remove(obsA, mob, c3, ZoneHitKind.Preload)));
            ExpectBatch("RT1.zero", reducer.PublishBatch());
            ExpectState("RT1", reducer, obsA, mob, false, 0, 0);

            // 同批多次往返但终态不同：Hidden -> ... -> Visible，恰好一条 Hidden->Visible。
            Expect("RT2.addP", ZoneHitApplyStatus.Applied, reducer.Apply(Add(obsA, mob, c3, ZoneHitKind.Preload)));
            Expect("RT2.addV", ZoneHitApplyStatus.Applied, reducer.Apply(Add(obsA, mob, c1, ZoneHitKind.Visible)));
            Expect("RT2.dupP", ZoneHitApplyStatus.Unchanged, reducer.Apply(Add(obsA, mob, c3, ZoneHitKind.Preload)));
            Expect("RT2.rmP", ZoneHitApplyStatus.Applied, reducer.Apply(Remove(obsA, mob, c3, ZoneHitKind.Preload)));
            Expect("RT2.rmV", ZoneHitApplyStatus.Applied, reducer.Apply(Remove(obsA, mob, c1, ZoneHitKind.Visible)));
            Expect("RT2.addV2", ZoneHitApplyStatus.Applied, reducer.Apply(Add(obsA, mob, c1, ZoneHitKind.Visible)));
            ExpectBatch("RT2.one", reducer.PublishBatch(), (obsA, mob, Zone.Hidden, Zone.Visible));
            ExpectState("RT2", reducer, obsA, mob, true, 1, 0);

            // Visible 优先：已有可见命中时增删缓冲格均不影响 Visible，重复可见关系不增计数。
            Expect("RT3.addP", ZoneHitApplyStatus.Applied, reducer.Apply(Add(obsA, mob, c3, ZoneHitKind.Preload)));
            Expect("RT3.dupV", ZoneHitApplyStatus.Unchanged, reducer.Apply(Add(obsA, mob, c1, ZoneHitKind.Visible)));
            Expect("RT3.rmP", ZoneHitApplyStatus.Applied, reducer.Apply(Remove(obsA, mob, c3, ZoneHitKind.Preload)));
            ExpectBatch("RT3.zero", reducer.PublishBatch());
            ExpectState("RT3", reducer, obsA, mob, true, 1, 0);

            // 可见命中消失后 Hidden；再移除同一格不减穿，重复移除幂等。
            Expect("RT4.rmV", ZoneHitApplyStatus.Applied, reducer.Apply(Remove(obsA, mob, c1, ZoneHitKind.Visible)));
            Expect("RT4.rmVagain", ZoneHitApplyStatus.Unchanged, reducer.Apply(Remove(obsA, mob, c1, ZoneHitKind.Visible)));
            Expect("RT4.rmPmissing", ZoneHitApplyStatus.Unchanged, reducer.Apply(Remove(obsA, mob, c3, ZoneHitKind.Preload)));
            ExpectBatch("RT4.one", reducer.PublishBatch(), (obsA, mob, Zone.Visible, Zone.Hidden));
            ExpectState("RT4", reducer, obsA, mob, false, 0, 0);
        }

        /// <summary>场景双观察者相异与 V/U 互换：同一实体同一格在两观察者得到不同粗区带。</summary>
        private static void CaseObserverDivergenceAndSwap()
        {
            var reducer = new ObserverZoneReducer(own);
            Expect("DIV.A.addC1", ZoneHitApplyStatus.Applied, reducer.Apply(Add(obsA, mob, c1, ZoneHitKind.Visible)));
            Expect("DIV.B.addC1", ZoneHitApplyStatus.Applied, reducer.Apply(Add(obsB, mob, c1, ZoneHitKind.Preload)));
            ExpectBatch("DIV.batch1", reducer.PublishBatch(),
                (obsA, mob, Zone.Hidden, Zone.Visible),
                (obsB, mob, Zone.Hidden, Zone.Preload));
            ExpectState("DIV.batch1.A", reducer, obsA, mob, true, 1, 0);
            ExpectState("DIV.batch1.B", reducer, obsB, mob, true, 0, 1);

            // V/U 互换：对同格用相反类别 Add，触发类别迁移而不是重复计数。
            Expect("DIV.A.swap", ZoneHitApplyStatus.Applied, reducer.Apply(Add(obsA, mob, c1, ZoneHitKind.Preload)));
            Expect("DIV.B.swap", ZoneHitApplyStatus.Applied, reducer.Apply(Add(obsB, mob, c1, ZoneHitKind.Visible)));
            ExpectBatch("DIV.batch2", reducer.PublishBatch(),
                (obsA, mob, Zone.Visible, Zone.Preload),
                (obsB, mob, Zone.Preload, Zone.Visible));
            ExpectState("DIV.batch2.A", reducer, obsA, mob, true, 0, 1);
            ExpectState("DIV.batch2.B", reducer, obsB, mob, true, 1, 0);

            // 清单观察者只影响本方；另一观察者计数与区带保持，且未触及不产生通知。
            Expect("DIV.clear.A", true, reducer.ClearObserver(obsA));
            Expect("DIV.clear.invalid", false, reducer.ClearObserver(new ObserverHandle(otherWorld, 0, 1)));
            ExpectState("DIV.afterClear.A", reducer, obsA, mob, false, 0, 0);
            ExpectState("DIV.afterClear.B", reducer, obsB, mob, true, 1, 0);
            ExpectBatch("DIV.afterClear.empty", reducer.PublishBatch());
            Expect("DIV.rejoin.A", ZoneHitApplyStatus.Applied, reducer.Apply(Add(obsA, mob, c1, ZoneHitKind.Visible)));
            ExpectBatch("DIV.rejoin", reducer.PublishBatch(), (obsA, mob, Zone.Hidden, Zone.Visible));
            ExpectState("DIV.rejoin.B", reducer, obsB, mob, true, 1, 0);
        }

        /// <summary>场景世代隔离、跨层格键、输入负控与不可负计数。</summary>
        private static void CaseGenerationAndInvalidInputs()
        {
            var reducer = new ObserverZoneReducer(own);
            Establish(reducer, obsA, bossReborn,
                new CellHit(c1, ZoneHitKind.Visible),
                new CellHit(c2, ZoneHitKind.Visible),
                new CellHit(coarseC1, ZoneHitKind.Visible),
                new CellHit(negC1, ZoneHitKind.Preload));
            ExpectBatch("GEN.init", reducer.PublishBatch());
            ExpectState("GEN.init", reducer, obsA, bossReborn, true, 3, 1);

            // 旧世代删除不得抵消新世代命中；同槽新代与旧代互不串记。
            Expect("GEN.oldRm.c1", ZoneHitApplyStatus.Unchanged, reducer.Apply(Remove(obsA, boss, c1, ZoneHitKind.Visible)));
            Expect("GEN.oldAdd.c0", ZoneHitApplyStatus.Applied, reducer.Apply(Add(obsA, boss, c0, ZoneHitKind.Visible)));
            ExpectState("GEN.beforePublish.old", reducer, obsA, boss, true, 1, 0);
            ExpectState("GEN.beforePublish.new", reducer, obsA, bossReborn, true, 3, 1);
            ExpectBatch("GEN.oldBatch", reducer.PublishBatch(), (obsA, boss, Zone.Hidden, Zone.Visible));
            ExpectState("GEN.newIntact", reducer, obsA, bossReborn, true, 3, 1);

            // 新世代自身重复/缺失删除后计数不减为负，旧世代不得代为抵消。
            Expect("GEN.newRm.c1", ZoneHitApplyStatus.Applied, reducer.Apply(Remove(obsA, bossReborn, c1, ZoneHitKind.Visible)));
            Expect("GEN.newRm.c1.again", ZoneHitApplyStatus.Unchanged, reducer.Apply(Remove(obsA, bossReborn, c1, ZoneHitKind.Visible)));
            Expect("GEN.newRm.wrongKind", ZoneHitApplyStatus.Unchanged, reducer.Apply(Remove(obsA, bossReborn, c2, ZoneHitKind.Preload)));
            Expect("GEN.oldRm.c2", ZoneHitApplyStatus.Unchanged, reducer.Apply(Remove(obsA, boss, c2, ZoneHitKind.Preload)));
            ExpectBatch("GEN.newPartial", reducer.PublishBatch());
            ExpectState("GEN.newPartial", reducer, obsA, bossReborn, true, 2, 1);

            // 句柄与输入负控：错会话、错世界、非法槽/代、非法层、非法类别、自相矛盾基线。
            Expect("NEG.observer.otherSession", ZoneHitApplyStatus.InvalidHandle, reducer.Apply(Add(new ObserverHandle(otherSession, 0, 1), bossReborn, c1, ZoneHitKind.Visible)));
            Expect("NEG.entity.otherWorld", ZoneHitApplyStatus.InvalidHandle, reducer.Apply(Add(obsA, new EntityHandle(otherWorld, 3, 5), c1, ZoneHitKind.Visible)));
            Expect("NEG.observer.negativeSlot", ZoneHitApplyStatus.InvalidHandle, reducer.Apply(Add(new ObserverHandle(own, -1, 1), bossReborn, c1, ZoneHitKind.Visible)));
            Expect("NEG.entity.zeroGen", ZoneHitApplyStatus.InvalidHandle, reducer.Apply(Add(obsA, new EntityHandle(own, 3, 0), c1, ZoneHitKind.Visible)));
            Expect("NEG.cell.badLayer", ZoneHitApplyStatus.InvalidInput, reducer.Apply(Add(obsA, bossReborn, new CellKey((IndexLayer)99, 0, 0), ZoneHitKind.Visible)));
            Expect("NEG.kind.bad", ZoneHitApplyStatus.InvalidInput, reducer.Apply(Add(obsA, bossReborn, c0, (ZoneHitKind)9)));
            Expect("NEG.establish.badHandle", ZoneHitApplyStatus.InvalidHandle, reducer.Establish(obsA, new EntityHandle(otherWorld, 3, 5), new[] { new CellHit(c1, ZoneHitKind.Visible) }));
            Expect("NEG.establish.badCell", ZoneHitApplyStatus.InvalidInput, reducer.Establish(obsA, mob, new[] { new CellHit(new CellKey((IndexLayer)7, 0, 0), ZoneHitKind.Visible) }));
            Expect("NEG.establish.conflict", ZoneHitApplyStatus.InvalidInput, reducer.Establish(obsA, bossReborn, new[] { new CellHit(c2, ZoneHitKind.Visible), new CellHit(c2, ZoneHitKind.Preload) }));
            ExpectState("NEG.unchangedAfterReject", reducer, obsA, bossReborn, true, 2, 1);
            ExpectBatch("NEG.empty", reducer.PublishBatch());

            // 批初基线同格重复同类别去重，只算一次命中；不产生通知。
            Expect("NEG.establish.dedup", ZoneHitApplyStatus.Applied,
                reducer.Establish(obsB, mob, new[] { new CellHit(c1, ZoneHitKind.Visible), new CellHit(c1, ZoneHitKind.Visible), new CellHit(c2, ZoneHitKind.Preload) }));
            ExpectBatch("NEG.establish.dedup.noNotify", reducer.PublishBatch());
            ExpectState("NEG.establish.dedup.state", reducer, obsB, mob, true, 1, 1);
        }

        /// <summary>场景回退边界：按已发布局部格重建每观察者计数，不共享状态。</summary>
        private static void CaseBaselineRebuild()
        {
            var reducer = new ObserverZoneReducer(own);
            Establish(reducer, obsA, boss, new CellHit(c1, ZoneHitKind.Visible), new CellHit(c3, ZoneHitKind.Preload));
            Establish(reducer, obsB, boss, new CellHit(c4, ZoneHitKind.Visible));
            ExpectBatch("RB.init", reducer.PublishBatch());
            ExpectState("RB.init.A", reducer, obsA, boss, true, 1, 1);
            ExpectState("RB.init.B", reducer, obsB, boss, true, 1, 0);

            // 版本断裂：按本观察者已发布局部格重建，不通知，且不影响另一观察者。
            Establish(reducer, obsA, boss, new CellHit(c2, ZoneHitKind.Preload));
            ExpectBatch("RB.rebuild.noNotify", reducer.PublishBatch());
            ExpectState("RB.rebuild.A", reducer, obsA, boss, true, 0, 1);
            ExpectState("RB.rebuild.B", reducer, obsB, boss, true, 1, 0);
            Expect("RB.rebuild.apply", ZoneHitApplyStatus.Applied, reducer.Apply(Remove(obsA, boss, c2, ZoneHitKind.Preload)));
            ExpectBatch("RB.rebuild.transition", reducer.PublishBatch(), (obsA, boss, Zone.Preload, Zone.Hidden));
            ExpectState("RB.rebuild.after", reducer, obsA, boss, false, 0, 0);
            ExpectState("RB.rebuild.B.still", reducer, obsB, boss, true, 1, 0);

            // 空基线清除局部记录；下一次进入从 Hidden 重新发出。
            Establish(reducer, obsB, boss);
            ExpectState("RB.emptyBaseline", reducer, obsB, boss, false, 0, 0);
            Expect("RB.reenter.apply", ZoneHitApplyStatus.Applied, reducer.Apply(Add(obsB, boss, c4, ZoneHitKind.Visible)));
            ExpectBatch("RB.reenter", reducer.PublishBatch(), (obsB, boss, Zone.Hidden, Zone.Visible));
        }

        /// <summary>场景固定差分流：独立参考模型逐步逐字段交叉核对，含多观察者多实体与排序不变量。</summary>
        private static void CaseDifferentialFixedStream()
        {
            var product = new ObserverZoneReducer(own);
            var oracle = new Oracle();
            var stream = new List<Func<bool>>
            {
                () => Step(product, oracle, Add(obsA, boss, c1, ZoneHitKind.Visible)),
                () => Step(product, oracle, Add(obsA, boss, c2, ZoneHitKind.Visible)),
                () => Step(product, oracle, Add(obsB, boss, c2, ZoneHitKind.Preload)),
                // 批 1：touched = {A×boss, B×boss}；A Hidden->Visible，B Hidden->Preload。
                () => Commit(product, oracle, 2, 2),
                () => Step(product, oracle, Remove(obsA, boss, c1, ZoneHitKind.Visible)),
                () => Step(product, oracle, Add(obsA, boss, c3, ZoneHitKind.Preload)),
                () => Step(product, oracle, Remove(obsA, boss, c3, ZoneHitKind.Preload)),
                () => Step(product, oracle, Add(obsA, boss, c3, ZoneHitKind.Visible)),
                () => Step(product, oracle, Add(obsB, boss, c2, ZoneHitKind.Visible)),
                // 批 2：A 仍 Visible 无变化，B Preload->Visible。
                () => Commit(product, oracle, 2, 1),
                () => Step(product, oracle, Remove(obsA, boss, c2, ZoneHitKind.Visible)),
                () => Step(product, oracle, Remove(obsA, boss, c3, ZoneHitKind.Visible)),
                () => Step(product, oracle, Remove(obsB, boss, c2, ZoneHitKind.Visible)),
                () => Step(product, oracle, Add(obsB, mob, negC1, ZoneHitKind.Preload)),
                () => Step(product, oracle, Add(obsA, mob, coarseC1, ZoneHitKind.Visible)),
                // 批 3：A×boss、B×boss 归 Hidden；A×mob Hidden->Visible，B×mob Hidden->Preload。
                () => Commit(product, oracle, 4, 4),
                () => EstablishStep(product, oracle, obsA, mob, new CellHit(c0, ZoneHitKind.Visible), new CellHit(c0, ZoneHitKind.Visible)),
                () => Step(product, oracle, Remove(obsA, bossReborn, c1, ZoneHitKind.Visible)),
                () => Step(product, oracle, Add(obsA, bossReborn, c4, ZoneHitKind.Preload)),
                // 批 4：Establish 不通知；仅 A×bossReborn Hidden->Preload。
                () => Commit(product, oracle, 1, 1),
                () => Step(product, oracle, Remove(obsA, mob, c0, ZoneHitKind.Visible)),
                () => Step(product, oracle, Remove(obsB, mob, negC1, ZoneHitKind.Preload)),
                // 批 5：A×mob Visible->Hidden，B×mob Preload->Hidden。
                () => Commit(product, oracle, 2, 2)
            };
            for (int i = 0; i < stream.Count; i++)
            {
                Expect("DIFF.step" + i, true, stream[i]());
            }
        }

        private static bool Step(ObserverZoneReducer product, Oracle oracle, ZoneHitDelta delta)
        {
            ZoneHitApplyStatus want = oracle.Apply(delta);
            ZoneHitApplyStatus got = product.Apply(delta);
            Expect("DIFF.apply." + delta.Observer.Slot + "." + delta.Entity.Generation + "." + delta.Cell.X + "." + (int)delta.Kind + "." + delta.Added, want, got);
            return want == got;
        }

        private static bool EstablishStep(ObserverZoneReducer product, Oracle oracle, ObserverHandle observer, EntityHandle entity, params CellHit[] hits)
        {
            ZoneHitApplyStatus want = oracle.Establish(observer, entity, hits);
            ZoneHitApplyStatus got = product.Establish(observer, entity, hits);
            Expect("DIFF.establish." + observer.Slot + "." + entity.Generation, want, got);
            return want == got;
        }

        private static bool Commit(ObserverZoneReducer product, Oracle oracle, int expectedStates, int expectedChanges)
        {
            ZoneBatchResult actual = product.PublishBatch();
            (ObserverZoneState[] wantStates, ObserverZoneChange[] wantChanges) = oracle.PublishBatch();
            Expect("DIFF.states.count", expectedStates, actual.States.Length);
            Expect("DIFF.states.match", CompareStates(wantStates, actual.States.ToArray()), true);
            Expect("DIFF.changes.count", expectedChanges, actual.Changes.Length);
            Expect("DIFF.changes.match", CompareChanges(wantChanges, actual.Changes.ToArray()), true);
            foreach (ObserverZoneState state in actual.States)
            {
                Expect("DIFF.nonneg", true, state.VisibleHits >= 0 && state.PreloadHits >= 0);
            }

            foreach (ObserverZoneState state in wantStates)
            {
                // 批末 Hidden 的记录应已清理；TryGetState 无记录即按合同等价于 Hidden。
                bool wantPresent = state.Band != Zone.Hidden;
                bool found = product.TryGetState(state.Observer, state.Entity, out ObserverZoneState observed);
                Expect("DIFF.state." + state.Observer.Slot + "." + state.Entity.Generation + ".present", wantPresent, found);
                if (wantPresent)
                {
                    Expect("DIFF.state." + state.Observer.Slot + "." + state.Entity.Generation + ".v", state.VisibleHits, observed.VisibleHits);
                    Expect("DIFF.state." + state.Observer.Slot + "." + state.Entity.Generation + ".p", state.PreloadHits, observed.PreloadHits);
                }
            }

            return expectedStates == actual.States.Length && expectedChanges == actual.Changes.Length;
        }

        private static bool CompareStates(ObserverZoneState[] left, ObserverZoneState[] right)
        {
            if (left.Length != right.Length)
            {
                return false;
            }

            for (int i = 0; i < left.Length; i++)
            {
                if (left[i] != right[i])
                {
                    return false;
                }
            }

            return true;
        }

        private static bool CompareChanges(ObserverZoneChange[] left, ObserverZoneChange[] right)
        {
            if (left.Length != right.Length)
            {
                return false;
            }

            for (int i = 0; i < left.Length; i++)
            {
                if (left[i] != right[i])
                {
                    return false;
                }
            }

            return true;
        }

        private static int Main()
        {
            Expect("owner.valid", own, new ObserverZoneReducer(own).Owner);
            Expect("owner.rejectZero", true, Throws(() => new ObserverZoneReducer(new WorldSession(0, 1))));
            Expect("owner.rejectNegative", true, Throws(() => new ObserverZoneReducer(new WorldSession(7, -1))));

            CaseO01FixedStream();
            CaseMultiCellTable();
            CaseSameFrameRoundTrip();
            CaseObserverDivergenceAndSwap();
            CaseGenerationAndInvalidInputs();
            CaseBaselineRebuild();
            CaseDifferentialFixedStream();

            Console.WriteLine(JsonSerializer.Serialize(new
            {
                kind = "summary",
                checks,
                failures,
                firstError,
                result = failures == 0 ? "PASS" : "FAIL"
            }));
            return failures == 0 ? 0 : 1;
        }

        private static bool Throws(Action action)
        {
            try
            {
                action();
                return false;
            }
            catch (ArgumentOutOfRangeException)
            {
                return true;
            }
        }
    }
}
