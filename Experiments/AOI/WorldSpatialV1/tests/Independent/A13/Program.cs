using System;
using System.Collections.Generic;
using System.Reflection;
using System.Text.Json;
using WorldSpatial.V1.Contracts;
using WorldSpatial.V1.ObserverSubscriptions;
using WorldSpatial.V1.Ports;

namespace Independent.A13
{
    /// <summary>独立只读格成员源：只从测试侧世界表按格返回成员，记录每次真实读格与反向订阅企图。</summary>
    internal sealed class CountingCellSource : ICellMemberSource
    {
        private readonly Dictionary<CellKey, HashSet<EntityHandle>> cells;
        private readonly string fault;
        private readonly Action? onReverseAttempt;

        public CountingCellSource(Dictionary<CellKey, HashSet<EntityHandle>> cells, string fault, Action? onReverseAttempt)
        {
            this.cells = cells;
            this.fault = fault;
            this.onReverseAttempt = onReverseAttempt;
        }

        public List<CellKey> Reads { get; } = new();

        public int ReverseAttempts { get; private set; }

        public void ReadCell(CellKey cell, List<EntityHandle> destination)
        {
            Reads.Add(cell);
            if (fault == "reverse-subscribe" && onReverseAttempt != null)
            {
                ReverseAttempts++;
                onReverseAttempt();
            }

            if (cells.TryGetValue(cell, out HashSet<EntityHandle>? members))
            {
                foreach (EntityHandle entity in members)
                {
                    destination.Add(entity);
                }
            }
        }
    }

    /// <summary>只由外部输入格集合与自维护世界成员推导期望 V/U、订阅差、读格集合与区带，不调用产品算法。</summary>
    internal sealed class TruthModel
    {
        private readonly double cellWidth;
        private readonly IndexLayer layer;

        public TruthModel(WorldSession owner, double cellWidth, IndexLayer layer)
        {
            Owner = owner;
            this.cellWidth = cellWidth;
            this.layer = layer;
        }

        public WorldSession Owner { get; }

        public Dictionary<CellKey, HashSet<EntityHandle>> WorldCells { get; } = new();

        public HashSet<EntityHandle> LiveEntities { get; } = new();

        public Dictionary<ObserverHandle, HashSet<CellKey>> Visible { get; } = new();

        public Dictionary<ObserverHandle, HashSet<CellKey>> PreloadOnly { get; } = new();

        public CellKey Cell(int x, int z)
        {
            return new CellKey(layer, x, z);
        }

        public EntityHandle Entity(int slot, long generation)
        {
            return new EntityHandle(Owner, slot, generation);
        }

        public ObserverHandle Observer(int slot, long generation)
        {
            return new ObserverHandle(Owner, slot, generation);
        }

        public HashSet<CellKey> CellsForRect(ViewRect rect)
        {
            int startX = FloorCell(rect.MinX);
            int endX = FloorCell(rect.MaxX);
            int startZ = FloorCell(rect.MinZ);
            int endZ = FloorCell(rect.MaxZ);
            HashSet<CellKey> result = new();
            for (int z = startZ; z <= endZ; z++)
            {
                for (int x = startX; x <= endX; x++)
                {
                    result.Add(Cell(x, z));
                }
            }

            return result;
        }

        public static void ResolveView(ViewRect visibleRect, ViewRect preloadRect, IViewFootprint? visibleFootprint,
            IViewFootprint? preloadFootprint, double cellWidth, IndexLayer layer,
            out HashSet<CellKey> visible, out HashSet<CellKey> preloadOnly)
        {
            TruthModel probe = new(default, cellWidth, layer);
            visible = FilterByFootprint(probe.CellsForRect(visibleRect), visibleFootprint, cellWidth);
            preloadOnly = FilterByFootprint(probe.CellsForRect(preloadRect), preloadFootprint, cellWidth);
            preloadOnly.ExceptWith(visible);
        }

        public static void ResolveKnownSets(CellKey[] visibleCells, CellKey[] preloadCells,
            out HashSet<CellKey> visible, out HashSet<CellKey> preloadOnly)
        {
            visible = new HashSet<CellKey>(visibleCells);
            preloadOnly = new HashSet<CellKey>(preloadCells);
            preloadOnly.ExceptWith(visible);
        }

        public static List<(CellKey Cell, SubscriptionCellChange Change)> Diff(
            HashSet<CellKey> oldVisible, HashSet<CellKey> oldPreload,
            HashSet<CellKey> nextVisible, HashSet<CellKey> nextPreload)
        {
            List<(CellKey, SubscriptionCellChange)> diff = new();
            foreach (CellKey cell in oldVisible)
            {
                if (nextVisible.Contains(cell))
                {
                    continue;
                }

                diff.Add((cell, nextPreload.Contains(cell)
                    ? SubscriptionCellChange.VisibleToPreload : SubscriptionCellChange.LeaveVisible));
            }

            foreach (CellKey cell in oldPreload)
            {
                if (nextPreload.Contains(cell))
                {
                    continue;
                }

                diff.Add((cell, nextVisible.Contains(cell)
                    ? SubscriptionCellChange.PreloadToVisible : SubscriptionCellChange.LeavePreload));
            }

            foreach (CellKey cell in nextVisible)
            {
                if (!oldVisible.Contains(cell) && !oldPreload.Contains(cell))
                {
                    diff.Add((cell, SubscriptionCellChange.EnterVisible));
                }
            }

            foreach (CellKey cell in nextPreload)
            {
                if (!oldVisible.Contains(cell) && !oldPreload.Contains(cell))
                {
                    diff.Add((cell, SubscriptionCellChange.EnterPreload));
                }
            }

            diff.Sort((left, right) => Compare(left.Item1, right.Item1));
            return diff;
        }

        public static int Compare(CellKey left, CellKey right)
        {
            int byLayer = left.Layer.CompareTo(right.Layer);
            if (byLayer != 0)
            {
                return byLayer;
            }

            int byX = left.X.CompareTo(right.X);
            return byX != 0 ? byX : left.Z.CompareTo(right.Z);
        }

        public void SetObserver(ObserverHandle observer, HashSet<CellKey> visible, HashSet<CellKey> preloadOnly)
        {
            Visible[observer] = visible;
            PreloadOnly[observer] = preloadOnly;
        }

        public Zone ZoneOf(ObserverHandle observer, EntityHandle entity)
        {
            if (!Visible.ContainsKey(observer) || !OwnerMatches(entity) || !LiveEntities.Contains(entity))
            {
                return Zone.NotFound;
            }

            HashSet<CellKey> hitVisible = Visible[observer];
            HashSet<CellKey> hitPreload = PreloadOnly.TryGetValue(observer, out HashSet<CellKey>? preload)
                ? preload : new HashSet<CellKey>();
            bool hitPreloadOnly = false;
            foreach (KeyValuePair<CellKey, HashSet<EntityHandle>> pair in WorldCells)
            {
                if (!pair.Value.Contains(entity))
                {
                    continue;
                }

                if (hitVisible.Contains(pair.Key))
                {
                    return Zone.Visible;
                }

                if (hitPreload.Contains(pair.Key))
                {
                    hitPreloadOnly = true;
                }
            }

            return hitPreloadOnly ? Zone.Preload : Zone.Hidden;
        }

        public HashSet<EntityHandle> ZoneMembers(ObserverHandle observer, Zone zone)
        {
            HashSet<EntityHandle> result = new();
            foreach (EntityHandle entity in LiveEntities)
            {
                if (ZoneOf(observer, entity) == zone)
                {
                    result.Add(entity);
                }
            }

            return result;
        }

        public List<CellMembershipChange> ReplaceCell(CellKey cell, params EntityHandle[] entities)
        {
            HashSet<EntityHandle> desired = new(entities);
            HashSet<EntityHandle> current = WorldCells.TryGetValue(cell, out HashSet<EntityHandle>? existing)
                ? existing : new HashSet<EntityHandle>();
            List<CellMembershipChange> changes = new();
            foreach (EntityHandle entity in current)
            {
                if (!desired.Contains(entity))
                {
                    changes.Add(new CellMembershipChange(cell, entity, false));
                }
            }

            foreach (EntityHandle entity in desired)
            {
                if (!current.Contains(entity))
                {
                    changes.Add(new CellMembershipChange(cell, entity, true));
                }
            }

            WorldCells[cell] = desired;
            return changes;
        }

        public List<CellMembershipChange> MoveEntity(EntityHandle entity, HashSet<CellKey> oldCells, HashSet<CellKey> newCells)
        {
            List<CellMembershipChange> changes = new();
            foreach (CellKey cell in oldCells)
            {
                if (!newCells.Contains(cell))
                {
                    changes.Add(new CellMembershipChange(cell, entity, false));
                }
            }

            foreach (CellKey cell in newCells)
            {
                if (!oldCells.Contains(cell))
                {
                    changes.Add(new CellMembershipChange(cell, entity, true));
                }
            }

            foreach (CellKey cell in oldCells)
            {
                if (WorldCells.TryGetValue(cell, out HashSet<EntityHandle>? members))
                {
                    members.Remove(entity);
                }
            }

            foreach (CellKey cell in newCells)
            {
                if (!WorldCells.TryGetValue(cell, out HashSet<EntityHandle>? members))
                {
                    members = new HashSet<EntityHandle>();
                    WorldCells[cell] = members;
                }

                members.Add(entity);
            }

            return changes;
        }

        private int FloorCell(double value)
        {
            double quotient = value / cellWidth;
            double floor = quotient == 0 && value < 0 ? -1 : Math.Floor(quotient);
            return (int)floor;
        }

        private bool OwnerMatches(EntityHandle entity)
        {
            return entity.Owner == Owner && entity.Slot >= 0 && entity.Generation > 0;
        }

        private static HashSet<CellKey> FilterByFootprint(HashSet<CellKey> source, IViewFootprint? footprint, double cellWidth)
        {
            if (footprint is null)
            {
                return source;
            }

            HashSet<CellKey> result = new();
            foreach (CellKey cell in source)
            {
                ViewRect rect = new((double)cell.X * cellWidth, (double)cell.Z * cellWidth,
                    ((double)cell.X + 1.0) * cellWidth, ((double)cell.Z + 1.0) * cellWidth);
                if (footprint.ClassifyCell(rect) != RegionCellRelation.Outside)
                {
                    result.Add(cell);
                }
            }

            return result;
        }
    }

    /// <summary>测试侧自定义非矩形分类器，用于独立检验 Outside 过滤与 V 优先，不借用产品解析。</summary>
    internal sealed class ExcludeCellFootprint : IViewFootprint
    {
        private readonly long version;
        private readonly HashSet<string> excluded;

        public ExcludeCellFootprint(long version, params string[] excludedCells)
        {
            this.version = version;
            excluded = new HashSet<string>(excludedCells);
        }

        public long Version => version;

        public RegionCellRelation ClassifyCell(ViewRect cell)
        {
            string key = cell.MinX + ":" + cell.MinZ;
            return excluded.Contains(key) ? RegionCellRelation.Outside : RegionCellRelation.Inside;
        }
    }

    /// <summary>在真实产品入口前注入可撤故障，证明断言对目标缺陷敏感；不修改产品代码。</summary>
    internal sealed class Subject
    {
        private readonly ObserverSubscriptionRegistry registry;
        private readonly string fault;
        private readonly HashSet<EntityHandle> validEntities;
        private readonly CellKey leakCell;
        private readonly EntityHandle leakEntity;
        private readonly ObserverHandle staleReplacement;
        private HashSet<CellKey> lastVisible = new();
        private HashSet<CellKey> lastPreload = new();

        public Subject(ObserverSubscriptionRegistry registry, string fault,
            HashSet<EntityHandle> validEntities, CellKey leakCell, EntityHandle leakEntity, ObserverHandle staleReplacement)
        {
            this.registry = registry;
            this.fault = fault;
            this.validEntities = validEntities;
            this.leakCell = leakCell;
            this.leakEntity = leakEntity;
            this.staleReplacement = staleReplacement;
        }

        public ObserverSubscriptionRegistry Registry => registry;

        public void RecordSets(HashSet<CellKey> visible, HashSet<CellKey> preloadOnly)
        {
            lastVisible = new HashSet<CellKey>(visible);
            lastPreload = new HashSet<CellKey>(preloadOnly);
        }

        public ObserverHandle Register(ViewSpec view)
        {
            return registry.RegisterObserver(view);
        }

        public ObserverHandle Register(CellKey[] visible, CellKey[] preloadOnly)
        {
            if (fault == "ignore-v-priority")
            {
                return registry.RegisterObserver(preloadOnly, visible);
            }

            return registry.RegisterObserver(visible, preloadOnly);
        }

        public SubscriptionUpdateResult Update(ObserverHandle observer, ViewSpec view)
        {
            return registry.UpdateObserver(observer, view);
        }

        public SubscriptionUpdateResult Update(ObserverHandle observer, CellKey[] visible, CellKey[] preloadOnly)
        {
            if (fault == "omit-diff")
            {
                CellKey[] oldV = new CellKey[lastVisible.Count];
                lastVisible.CopyTo(oldV);
                CellKey[] oldU = new CellKey[lastPreload.Count];
                lastPreload.CopyTo(oldU);
                return registry.UpdateObserver(observer, oldV, oldU);
            }

            if (fault == "ignore-v-priority")
            {
                return registry.UpdateObserver(observer, preloadOnly, visible);
            }

            SubscriptionUpdateResult result = registry.UpdateObserver(observer, visible, preloadOnly);
            if (fault == "rescan-static" || fault == "double-read-entering")
            {
                if (result.Succeeded)
                {
                    registry.RebuildObserver(observer);
                }
            }

            return result;
        }

        public WriteStatus Apply(CellMembershipChange[] changes)
        {
            CellMembershipChange[] sanitized = new CellMembershipChange[changes.Length];
            for (int i = 0; i < changes.Length; i++)
            {
                sanitized[i] = changes[i];
                if (fault == "ignore-validation" && !validEntities.Contains(changes[i].Entity))
                {
                    EntityHandle substitute = default;
                    foreach (EntityHandle valid in validEntities)
                    {
                        substitute = valid;
                        break;
                    }

                    sanitized[i] = new CellMembershipChange(changes[i].Cell, substitute, changes[i].Added);
                }
            }

            if (fault == "cross-observer-leak")
            {
                CellMembershipChange[] withLeak = new CellMembershipChange[sanitized.Length + 1];
                Array.Copy(sanitized, withLeak, sanitized.Length);
                withLeak[sanitized.Length] = new CellMembershipChange(leakCell, leakEntity, true);
                return registry.ApplyMemberChanges(withLeak);
            }

            return registry.ApplyMemberChanges(sanitized);
        }

        public WriteStatus Rebuild(ObserverHandle observer)
        {
            return registry.RebuildObserver(observer);
        }

        public WriteStatus Remove(ObserverHandle observer)
        {
            return registry.RemoveObserver(observer);
        }

        public Zone GetState(ObserverHandle observer, EntityHandle entity)
        {
            ObserverHandle target = fault == "stale-observer" ? staleReplacement : observer;
            return registry.GetState(target, entity);
        }

        public ReadCount GetVisible(ObserverHandle observer, Span<EntityHandle> destination)
        {
            return registry.GetVisible(observer, destination);
        }

        public ReadCount GetPreload(ObserverHandle observer, Span<EntityHandle> destination)
        {
            return registry.GetPreload(observer, destination);
        }
    }

    /// <summary>观察执行席 A13 独立验收：以集合真值核 V/U 互斥、订阅差、读格边界、多观察者隔离与负控灵敏度。</summary>
    internal static class Program
    {
        private const double CellWidth = 8.0;
        private static readonly WorldSession world = new(31, 7);
        private static readonly WorldSession foreignWorld = new(99, 3);
        private static readonly IndexLayer layer = IndexLayer.Coarse;
        private static int checks;
        private static int errors;
        private static string fault = "none";
        private static readonly List<string> failures = new();
        private static readonly Dictionary<string, string> negativeExpectations = new()
        {
            { "omit-diff", "O02.diff.count" },
            { "rescan-static", "O02.staticZeroRead" },
            { "double-read-entering", "O02.readLog.beforeVU" },
            { "ignore-validation", "invalid.batchAtomic" },
            { "ignore-v-priority", "resolver.vPriority" },
            { "stale-observer", "A3.destroyOldHandle" },
            { "cross-observer-leak", "A3.isolation" }
        };

        private static void Eq<T>(string id, T expected, T actual)
        {
            bool ok = EqualityComparer<T>.Default.Equals(expected, actual);
            checks++;
            if (!ok)
            {
                errors++;
                failures.Add(id);
            }

            Console.WriteLine(JsonSerializer.Serialize(new { kind = "assert", id, expected, actual, ok }));
        }

        private static void SetEq<T>(string id, IEnumerable<T> expected, IEnumerable<T> actual)
        {
            HashSet<T> want = new(expected);
            HashSet<T> got = new(actual);
            bool ok = want.SetEquals(got);
            checks++;
            if (!ok)
            {
                errors++;
                failures.Add(id);
            }

            Console.WriteLine(JsonSerializer.Serialize(new
            {
                kind = "assert",
                id,
                expected = Sorted(want),
                actual = Sorted(got),
                ok
            }));
        }

        private static string Sorted<T>(IEnumerable<T> items)
        {
            List<string> text = new();
            foreach (T item in items)
            {
                text.Add(item?.ToString() ?? "null");
            }

            text.Sort(StringComparer.Ordinal);
            return string.Join("|", text);
        }

        private static void ExpectThrows<TException>(string id, Action action)
            where TException : Exception
        {
            bool thrown = false;
            try
            {
                action();
            }
            catch (TException)
            {
                thrown = true;
            }

            Eq(id, true, thrown);
        }

        private static ZoneChange LastChange(List<(ObserverHandle Observer, long Version, ZoneChange[] Changes)> batches)
        {
            return batches.Count > 0 && batches[^1].Changes.Length > 0
                ? batches[^1].Changes[0] : default;
        }

        private static int LastChangeCount(List<(ObserverHandle Observer, long Version, ZoneChange[] Changes)> batches)
        {
            return batches.Count > 0 ? batches[^1].Changes.Length : 0;
        }

        private static CountingCellSource NewSource(TruthModel truth, string activeFault, Action? onReverseAttempt)
        {
            return new CountingCellSource(truth.WorldCells, activeFault, onReverseAttempt);
        }

        private static ObserverSubscriptionRegistry NewRegistry(CountingCellSource source, Func<EntityHandle, bool> isLive)
        {
            return new ObserverSubscriptionRegistry(world, CellWidth, source, isLive, layer);
        }

        private static CellKey[] ToArray(ICollection<CellKey> cells)
        {
            CellKey[] result = new CellKey[cells.Count];
            cells.CopyTo(result, 0);
            Array.Sort(result, TruthModel.Compare);
            return result;
        }

        private static void ResolverAndVPriority()
        {
            TruthModel truth = new(world, CellWidth, layer);
            ViewSpec view = new(new ViewRect(0, 0, 16, 16), new ViewRect(-8, -8, 8, 8));
            TruthModel.ResolveView(view.Visible, view.Preload, null, null, CellWidth, layer,
                out HashSet<CellKey> wantV, out HashSet<CellKey> wantU);
            bool ok = SubscriptionCellResolver.TryResolveView(view, CellWidth, layer, out SubscriptionCellSet? resolved);
            Eq("resolver.validRect", true, ok);
            Eq("resolver.vCount", wantV.Count, resolved!.VisibleCount);
            Eq("resolver.uCount", wantU.Count, resolved.PreloadOnlyCount);
            SetEq("resolver.visibleCells", wantV, resolved.VisibleCells);
            SetEq("resolver.preloadOnlyCells", wantU, resolved.PreloadOnlyCells);
            Eq("resolver.noOverlap", true, Disjoint(resolved.VisibleCells, resolved.PreloadOnlyCells));

            ExcludeCellFootprint footprint = new(3, "8:8", "0:0");
            TruthModel.ResolveView(view.Visible, view.Preload, footprint, null, CellWidth, layer,
                out HashSet<CellKey> filteredV, out HashSet<CellKey> filteredU);
            ok = SubscriptionCellResolver.TryResolveView(
                view with { VisibleFootprint = footprint }, CellWidth, layer, out SubscriptionCellSet? filtered);
            Eq("resolver.footprintValid", true, ok);
            SetEq("resolver.footprintVisible", filteredV, filtered!.VisibleCells);
            SetEq("resolver.footprintPreload", filteredU, filtered.PreloadOnlyCells);

            CellKey shared = truth.Cell(2, 2);
            CellKey uniqueU = truth.Cell(3, 3);
            CellKey otherLayer = new(IndexLayer.Fine, 2, 2);
            SubscriptionCellSet known = SubscriptionCellResolver.ResolveKnownSets(
                new[] { shared, shared }, new[] { shared, uniqueU, shared });
            Eq("resolver.knownVPriority", true, known.ContainsVisible(shared));
            Eq("resolver.knownVPriorityExcluded", false, known.ContainsPreloadOnly(shared));
            Eq("resolver.uRetained", true, known.ContainsPreloadOnly(uniqueU));
            Eq("resolver.vCountDedup", 1, known.VisibleCount);
            Eq("resolver.uCountDedup", 1, known.PreloadOnlyCount);
            CountingCellSource prioritySource = NewSource(truth, "none", null);
            Subject prioritySubject = MakeSubject(truth, prioritySource);
            ObserverHandle priorityObserver = prioritySubject.Register(
                new[] { shared, shared }, new[] { shared, uniqueU });
            Eq("resolver.vPriority", true, prioritySubject.Registry.TryGetSubscription(priorityObserver, out SubscriptionSnapshot? prioritySnap)
                && prioritySnap.Cells.ContainsVisible(shared)
                && !prioritySnap.Cells.ContainsPreloadOnly(shared)
                && prioritySnap.Cells.ContainsPreloadOnly(uniqueU));
            SubscriptionCellSet layered = SubscriptionCellResolver.ResolveKnownSets(
                new[] { shared }, new[] { otherLayer });
            Eq("resolver.layerDistinct", 2, layered.VisibleCount + layered.PreloadOnlyCount);
            Eq("resolver.layerSeparate", true, layered.ContainsPreloadOnly(otherLayer));

            ViewSpec badRect = new(new ViewRect(16, 0, 0, 8), new ViewRect(0, 0, 8, 8));
            Eq("resolver.invalidRect", false, SubscriptionCellResolver.TryResolveView(badRect, CellWidth, layer, out _));
            Eq("resolver.invalidWidth", false, SubscriptionCellResolver.TryResolveView(view, 0, layer, out _));
            Eq("resolver.nanRect", false,
                SubscriptionCellResolver.TryResolveView(
                    new ViewSpec(new ViewRect(double.NaN, 0, 8, 8), new ViewRect(0, 0, 8, 8)), CellWidth, layer, out _));
            Eq("resolver.emptyDiff", true, SubscriptionDiff.Empty.IsEmpty);
        }

        private static bool Disjoint(IReadOnlyList<CellKey> left, IReadOnlyList<CellKey> right)
        {
            HashSet<CellKey> set = new(right);
            for (int i = 0; i < left.Count; i++)
            {
                if (set.Contains(left[i]))
                {
                    return false;
                }
            }

            return true;
        }

        private static void O01DualObservers(bool swapOrder)
        {
            TruthModel truth = new(world, CellWidth, layer);
            EntityHandle boss = truth.Entity(3, 4);
            truth.LiveEntities.Add(boss);
            HashSet<CellKey> va = new() { truth.Cell(1, 0), truth.Cell(2, 0) };
            HashSet<CellKey> ua = new() { truth.Cell(3, 0) };
            HashSet<CellKey> vb = new() { truth.Cell(4, 0) };
            HashSet<CellKey> ub = new() { truth.Cell(2, 0) };
            int[][] steps =
            {
                new[] { 1, 2 }, new[] { 2, 3 }, new[] { 3, 4 }, new[] { 4 },
                Array.Empty<int>(), new[] { 3 }, new[] { 1, 2 }, new[] { 2, 3 }, new[] { 3, 4 }
            };
            truth.ReplaceCell(truth.Cell(1, 0), boss);
            truth.ReplaceCell(truth.Cell(2, 0), boss);

            CountingCellSource source = NewSource(truth, fault == "reverse-subscribe" ? fault : "none", null);
            ObserverSubscriptionRegistry registry = NewRegistry(source, truth.LiveEntities.Contains);
            List<(ObserverHandle Observer, long Version, ZoneChange[] Changes)> batches = new();
            registry.BatchCommitted += (observer, version, changes) =>
            {
                ZoneChange[] copy = new ZoneChange[changes.Length];
                changes.CopyTo(copy);
                batches.Add((observer, version, copy));
            };

            ObserverHandle first = registry.RegisterObserver(ToArray(swapOrder ? vb : va), ToArray(swapOrder ? ub : ua));
            ObserverHandle second = registry.RegisterObserver(ToArray(swapOrder ? va : vb), ToArray(swapOrder ? ua : ub));
            ObserverHandle a = swapOrder ? second : first;
            ObserverHandle b = swapOrder ? first : second;
            truth.SetObserver(a, va, ua);
            truth.SetObserver(b, vb, ub);
            string tag = swapOrder ? "O01.BA" : "O01.AB";
            Eq(tag + ".registered", 2, registry.ObserverCount);
            Eq(tag + ".initialSnapshotReads", 5, source.Reads.Count);
            Eq(tag + ".initialBatch", 0, batches.Count);
            Eq(tag + ".pageFromIndex", new ObserverHandle(world, 0, 1), first);

            ObserverHandle[] order = swapOrder ? new[] { b, a } : new[] { a, b };
            HashSet<CellKey> prior = new() { truth.Cell(1, 0), truth.Cell(2, 0) };
            int expectedEvents = 0;
            List<(ObserverHandle, Zone, Zone, long)> golden = new();
            for (int i = 1; i < steps.Length; i++)
            {
                HashSet<CellKey> next = new();
                foreach (int x in steps[i])
                {
                    next.Add(truth.Cell(x, 0));
                }

                Dictionary<ObserverHandle, Zone> before = new();
                foreach (ObserverHandle observer in order)
                {
                    before[observer] = truth.ZoneOf(observer, boss);
                }

                List<CellMembershipChange> changes = truth.MoveEntity(boss, prior, next);
                int readsBefore = source.Reads.Count;
                Eq(tag + ".applyStatus" + i, WriteStatus.Queued, registry.ApplyMemberChanges(changes.ToArray()));
                Eq(tag + ".applyZeroReads" + i, readsBefore, source.Reads.Count);
                foreach (ObserverHandle observer in order)
                {
                    Zone after = truth.ZoneOf(observer, boss);
                    Eq(tag + ".state" + i + "." + (observer == a ? "A" : "B"), after, registry.GetState(observer, boss));
                    if (after != before[observer])
                    {
                        expectedEvents++;
                        golden.Add((observer, before[observer], after, 1L));
                    }
                }

                prior = next;
            }

            Eq(tag + ".totalNetEvents", expectedEvents, batches.Count);
            Eq(tag + ".goldenCount", 9, golden.Count);
            for (int i = 0; i < Math.Min(golden.Count, batches.Count); i++)
            {
                Eq(tag + ".event" + i + ".observer", golden[i].Item1, batches[i].Observer);
                Eq(tag + ".event" + i + ".subscriptionVersion", golden[i].Item4, batches[i].Version);
                Eq(tag + ".event" + i + ".old", golden[i].Item2, batches[i].Changes[0].Old);
                Eq(tag + ".event" + i + ".new", golden[i].Item3, batches[i].Changes[0].New);
            }

            SetEq(tag + ".visibleA", truth.ZoneMembers(a, Zone.Visible), ReadZoneMembers(registry, a, true));
            SetEq(tag + ".preloadB", truth.ZoneMembers(b, Zone.Preload), ReadZoneMembers(registry, b, false));
        }

        private static List<EntityHandle> ReadZoneMembers(ObserverSubscriptionRegistry registry, ObserverHandle observer, bool visible)
        {
            EntityHandle[] buffer = new EntityHandle[64];
            ReadCount count = visible ? registry.GetVisible(observer, buffer) : registry.GetPreload(observer, buffer);
            List<EntityHandle> result = new();
            for (int i = 0; i < count.Written; i++)
            {
                result.Add(buffer[i]);
            }

            return result;
        }

        private static void O02SubscriptionDiffAndReads()
        {
            TruthModel truth = new(world, CellWidth, layer);
            EntityHandle boss = truth.Entity(3, 4);
            EntityHandle distant = truth.Entity(5, 1);
            EntityHandle unseen = truth.Entity(77, 1);
            truth.LiveEntities.Add(boss);
            truth.LiveEntities.Add(distant);
            truth.LiveEntities.Add(unseen);
            truth.ReplaceCell(truth.Cell(1, 0), boss);
            truth.ReplaceCell(truth.Cell(2, 0), boss);
            truth.ReplaceCell(truth.Cell(5, 0), distant);
            truth.ReplaceCell(truth.Cell(9, 0), truth.Entity(9, 1));

            CountingCellSource source = NewSource(truth, fault == "reverse-subscribe" ? fault : "none", null);
            Subject subject = MakeSubject(truth, source);
            List<(ObserverHandle Observer, long Version, ZoneChange[] Changes)> batches = new();
            subject.Registry.BatchCommitted += (observer, version, changes) =>
            {
                ZoneChange[] copy = new ZoneChange[changes.Length];
                changes.CopyTo(copy);
                batches.Add((observer, version, copy));
            };

            HashSet<CellKey> v1 = new() { truth.Cell(1, 0), truth.Cell(2, 0), truth.Cell(3, 0) };
            HashSet<CellKey> u1 = new() { truth.Cell(5, 0) };
            ObserverHandle obs = subject.Register(ToArray(v1), ToArray(u1));
            truth.SetObserver(obs, v1, u1);
            subject.RecordSets(v1, u1);
            Eq("O02.initialReads", 4, source.Reads.Count);
            Eq("O02.initialVisible", Zone.Visible, subject.GetState(obs, boss));
            Eq("O02.initialPreload", Zone.Preload, subject.GetState(obs, distant));

            long readsBefore = source.Reads.Count;
            long versionBefore = subject.Registry.Version;
            long batchBefore = batches.Count;
            SubscriptionUpdateResult same = subject.Update(obs, ToArray(v1), ToArray(u1));
            Eq("O02.staticZeroRead", readsBefore, source.Reads.Count);
            Eq("O02.staticNoVersion", versionBefore, subject.Registry.Version);
            Eq("O02.staticNoBatch", batchBefore, batches.Count);
            Eq("O02.staticEmptyDiff", true, same.Diff.IsEmpty);
            Eq("O02.staticNoRebuild", 0L, subject.Registry.FullRebuilds);

            source.Reads.Clear();
            HashSet<CellKey> v2 = new() { truth.Cell(2, 0), truth.Cell(3, 0), truth.Cell(4, 0) };
            HashSet<CellKey> u2 = new() { truth.Cell(5, 0) };
            SubscriptionUpdateResult moved = subject.Update(obs, ToArray(v2), ToArray(u2));
            List<(CellKey Cell, SubscriptionCellChange Change)> wantDiff = TruthModel.Diff(v1, u1, v2, u2);
            Eq("O02.diff.count", wantDiff.Count, moved.Diff.Count);
            for (int i = 0; i < Math.Min(wantDiff.Count, moved.Diff.Count); i++)
            {
                Eq("O02.diff.item" + i + ".cell", wantDiff[i].Cell, moved.Diff.Changes[i].Cell);
                Eq("O02.diff.item" + i + ".change", wantDiff[i].Change, moved.Diff.Changes[i].Change);
            }

            List<CellKey> wantReads = new() { truth.Cell(4, 0) };
            Eq("O02.readLog.beforeVU", Sorted(wantReads), Sorted(source.Reads));
            truth.SetObserver(obs, v2, u2);
            subject.RecordSets(v2, u2);
            Eq("O02.afterShiftVisible", Zone.Visible, subject.GetState(obs, boss));
            Eq("O02.afterShiftPreload", Zone.Preload, subject.GetState(obs, distant));

            source.Reads.Clear();
            long batchesBeforeConvert = batches.Count;
            HashSet<CellKey> v3 = new() { truth.Cell(3, 0), truth.Cell(4, 0) };
            HashSet<CellKey> u3 = new() { truth.Cell(2, 0), truth.Cell(5, 0) };
            SubscriptionUpdateResult convert = subject.Update(obs, ToArray(v3), ToArray(u3));
            Eq("O02.convert.enterLeave", false, convert.Diff.Contains(truth.Cell(2, 0), SubscriptionCellChange.EnterPreload)
                || convert.Diff.Contains(truth.Cell(2, 0), SubscriptionCellChange.EnterVisible));
            Eq("O02.convert.vToU", true, convert.Diff.Contains(truth.Cell(2, 0), SubscriptionCellChange.VisibleToPreload));
            Eq("O02.readLog.vToU", 0, source.Reads.Count);
            truth.SetObserver(obs, v3, u3);
            subject.RecordSets(v3, u3);
            Eq("O02.convert.visible", Zone.Preload, subject.GetState(obs, boss));
            Eq("O02.convert.noTransientHidden", 1, batches.Count - batchesBeforeConvert);
            Eq("O02.convert.directPreload", new ZoneChange(boss, Zone.Visible, Zone.Preload), LastChange(batches));
            Eq("O02.convert.noHiddenNow", Zone.Hidden, subject.GetState(obs, unseen));

            int batchesBeforeReverse = batches.Count;
            source.Reads.Clear();
            HashSet<CellKey> v4 = new() { truth.Cell(2, 0), truth.Cell(5, 0) };
            HashSet<CellKey> u4 = new() { truth.Cell(3, 0), truth.Cell(4, 0) };
            SubscriptionUpdateResult reverseV = subject.Update(obs, ToArray(v4), ToArray(u4));
            Eq("O02.convert.uToV", true, reverseV.Diff.Contains(truth.Cell(2, 0), SubscriptionCellChange.PreloadToVisible));
            Eq("O02.convert.vToUCell", true, reverseV.Diff.Contains(truth.Cell(3, 0), SubscriptionCellChange.VisibleToPreload));
            Eq("O02.readLog.uToV", 0, source.Reads.Count);
            truth.SetObserver(obs, v4, u4);
            subject.RecordSets(v4, u4);
            Eq("O02.convert.afterUToV", Zone.Visible, subject.GetState(obs, boss));
            Eq("O02.convert.afterDistant", Zone.Visible, subject.GetState(obs, distant));
            Eq("O02.convert.noHiddenBatch", 1, batches.Count - batchesBeforeReverse);
            Eq("O02.convert.reverseChanges", 2, LastChangeCount(batches));
            Eq("O02.convert.reverseDirectVisible", new ZoneChange(boss, Zone.Preload, Zone.Visible), LastChange(batches));

            source.Reads.Clear();
            HashSet<CellKey> jumpV = new() { truth.Cell(100, 0), truth.Cell(101, 0) };
            HashSet<CellKey> jumpU = new() { truth.Cell(102, 0) };
            subject.Update(obs, ToArray(jumpV), ToArray(jumpU));
            List<CellKey> jumpReads = new() { truth.Cell(100, 0), truth.Cell(101, 0), truth.Cell(102, 0) };
            Eq("O02.readLog.jumpCut", Sorted(jumpReads), Sorted(source.Reads));
            truth.SetObserver(obs, jumpV, jumpU);
            subject.RecordSets(jumpV, jumpU);
            Eq("O02.jumpOldBoss", Zone.Hidden, subject.GetState(obs, boss));
            Eq("O02.jumpOldDistant", Zone.Hidden, subject.GetState(obs, distant));

            source.Reads.Clear();
            Eq("O02.rebuildStatus", WriteStatus.Queued, subject.Rebuild(obs));
            Eq("O02.readLog.rebuild", Sorted(jumpReads), Sorted(source.Reads));
            Eq("O02.rebuildCount", 1L, subject.Registry.FullRebuilds);
        }

        private static void A3IsolationAndLifecycle()
        {
            TruthModel truth = new(world, CellWidth, layer);
            EntityHandle shared = truth.Entity(1, 1);
            EntityHandle other = truth.Entity(2, 1);
            EntityHandle leakEntity = truth.Entity(8, 1);
            truth.LiveEntities.Add(shared);
            truth.LiveEntities.Add(other);
            truth.LiveEntities.Add(leakEntity);
            truth.ReplaceCell(truth.Cell(2, 0), shared);
            truth.ReplaceCell(truth.Cell(7, 0), other);

            int reverseSeen = 0;
            CountingCellSource source = NewSource(truth, "none", () => reverseSeen++);
            Subject subject = MakeSubject(truth, source, truth.Cell(7, 0), leakEntity, truth.Observer(1, 1));
            List<(ObserverHandle Observer, long Version, ZoneChange[] Changes)> batches = new();
            subject.Registry.BatchCommitted += (observer, version, changes) =>
            {
                ZoneChange[] copy = new ZoneChange[changes.Length];
                changes.CopyTo(copy);
                batches.Add((observer, version, copy));
            };

            HashSet<CellKey> av = new() { truth.Cell(2, 0) };
            HashSet<CellKey> bu = new() { truth.Cell(2, 0) };
            HashSet<CellKey> cv = new() { truth.Cell(7, 0) };
            ObserverHandle a = subject.Register(ToArray(av), Array.Empty<CellKey>());
            ObserverHandle b = subject.Register(Array.Empty<CellKey>(), ToArray(bu));
            ObserverHandle c = subject.Register(ToArray(cv), Array.Empty<CellKey>());
            truth.SetObserver(a, av, new HashSet<CellKey>());
            truth.SetObserver(b, new HashSet<CellKey>(), bu);
            truth.SetObserver(c, cv, new HashSet<CellKey>());
            Eq("A3.registered", 3, subject.Registry.ObserverCount);
            Eq("A3.noReverseInRegister", 0, source.ReverseAttempts);

            long readsBefore = source.Reads.Count;
            int batchesBefore = batches.Count;
            Eq("A3.applyStatus", WriteStatus.Queued, subject.Apply(new[]
            {
                new CellMembershipChange(truth.Cell(2, 0), shared, false)
            }));
            Eq("A3.applyStatus2", WriteStatus.Queued, subject.Apply(new[]
            {
                new CellMembershipChange(truth.Cell(2, 0), shared, true)
            }));
            Eq("A3.noReverseInApply", readsBefore, source.Reads.Count);
            Eq("A3.isolation", 4, batches.Count - batchesBefore);
            for (int i = 0; i < Math.Min(4, batches.Count - batchesBefore); i++)
            {
                Eq("A3.isolationWho" + i, i % 2 == 0 ? a : b, batches[batchesBefore + i].Observer);
            }

            Eq("A3.sameCellA", Zone.Visible, subject.GetState(a, shared));
            Eq("A3.sameCellB", Zone.Preload, subject.GetState(b, shared));
            Eq("A3.sameCellC", Zone.Hidden, subject.GetState(c, shared));
            Eq("A3.cOwnVisible", Zone.Visible, subject.GetState(c, other));
            Eq("A3.noReverseInGetState", 0, source.ReverseAttempts);
            Eq("A3.reverseAttempts", 0, reverseSeen);

            long readsBeforeState = source.Reads.Count;
            Eq("A3.getStateVisible", Zone.Visible, subject.GetState(a, shared));
            Eq("A3.getStateZeroReads", readsBeforeState, source.Reads.Count);

            Eq("A3.removeStatus", WriteStatus.Queued, subject.Remove(a));
            Eq("A3.destroyOldHandle", Zone.NotFound, subject.GetState(a, shared));
            Eq("A3.destroySnapshot", false, subject.Registry.TryGetSubscription(a, out _));
            Eq("A3.destroyUpdate", WriteStatus.InvalidHandle, subject.Update(a, ToArray(av), Array.Empty<CellKey>()).Status);
            Eq("A3.destroyRebuild", WriteStatus.InvalidHandle, subject.Rebuild(a));
            Eq("A3.destroyRemove", WriteStatus.InvalidHandle, subject.Remove(a));
            Eq("A3.otherObserversAlive", 2, subject.Registry.ObserverCount);
            Eq("A3.bUnaffected", Zone.Preload, subject.GetState(b, shared));
            Eq("A3.cUnaffected", Zone.Visible, subject.GetState(c, other));
            truth.Visible.Remove(a);
            truth.PreloadOnly.Remove(a);

            source.Reads.Clear();
            ObserverHandle regenerated = subject.Register(ToArray(av), Array.Empty<CellKey>());
            Eq("A3.regeneratedGeneration", a.Generation + 1, regenerated.Generation);
            Eq("A3.regeneratedSlotReused", a.Slot, regenerated.Slot);
            Eq("A3.regeneratedReads", Sorted(new[] { truth.Cell(2, 0) }), Sorted(source.Reads));
            Eq("A3.oldHandleStillDead", Zone.NotFound, subject.GetState(a, shared));
            Eq("A3.regeneratedState", Zone.Visible, subject.GetState(regenerated, shared));
            truth.SetObserver(regenerated, av, new HashSet<CellKey>());

            Assembly product = typeof(ObserverSubscriptionRegistry).Assembly;
            int globalVisibleState = 0;
            int mutablePublicStatic = 0;
            foreach (Type type in product.GetTypes())
            {
                foreach (FieldInfo field in type.GetFields(BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic))
                {
                    if (field.IsLiteral || field.IsInitOnly)
                    {
                        continue;
                    }

                    if (field.Name.IndexOf("Visible", StringComparison.OrdinalIgnoreCase) >= 0
                        || field.Name.IndexOf("Global", StringComparison.OrdinalIgnoreCase) >= 0)
                    {
                        globalVisibleState++;
                    }

                    if (field.IsPublic && !field.Name.StartsWith("<", StringComparison.Ordinal))
                    {
                        mutablePublicStatic++;
                    }
                }

                foreach (PropertyInfo property in type.GetProperties(BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic))
                {
                    if (property.CanWrite && property.SetMethod != null && property.SetMethod.IsPublic
                        && !property.Name.StartsWith("<", StringComparison.Ordinal))
                    {
                        mutablePublicStatic++;
                    }

                    if (property.Name.IndexOf("Visible", StringComparison.OrdinalIgnoreCase) >= 0
                        || property.Name.IndexOf("Global", StringComparison.OrdinalIgnoreCase) >= 0)
                    {
                        globalVisibleState++;
                    }
                }
            }

            Eq("A3.noGlobalVisibleState", 0, globalVisibleState + mutablePublicStatic);
        }

        private static void InvalidAndAtomicity()
        {
            TruthModel truth = new(world, CellWidth, layer);
            EntityHandle live = truth.Entity(1, 1);
            EntityHandle dead = truth.Entity(2, 1);
            EntityHandle unseen = truth.Entity(7, 1);
            truth.LiveEntities.Add(live);
            truth.LiveEntities.Add(unseen);
            truth.ReplaceCell(truth.Cell(2, 0), live);

            CountingCellSource source = NewSource(truth, "none", null);
            ExpectThrows<ArgumentOutOfRangeException>("invalid.ctorWorld",
                () => new ObserverSubscriptionRegistry(new WorldSession(0, 1), CellWidth, source, truth.LiveEntities.Contains));
            ExpectThrows<ArgumentOutOfRangeException>("invalid.ctorWidth",
                () => new ObserverSubscriptionRegistry(world, 0, source, truth.LiveEntities.Contains));
            ExpectThrows<ArgumentNullException>("invalid.ctorSource",
                () => new ObserverSubscriptionRegistry(world, CellWidth, null!, truth.LiveEntities.Contains));
            ExpectThrows<ArgumentNullException>("invalid.ctorLive",
                () => new ObserverSubscriptionRegistry(world, CellWidth, source, null!));

            Subject subject = MakeSubject(truth, source);
            ObserverHandle obs = subject.Register(ToArray(new[] { truth.Cell(2, 0) }), Array.Empty<CellKey>());
            truth.SetObserver(obs, new HashSet<CellKey> { truth.Cell(2, 0) }, new HashSet<CellKey>());
            Eq("invalid.validNoRecordHidden", Zone.Hidden, subject.GetState(obs, unseen));
            Eq("invalid.deadNotFound", Zone.NotFound, subject.GetState(obs, dead));
            Eq("invalid.defaultNotFound", Zone.NotFound, subject.GetState(obs, default));
            Eq("invalid.foreignWorldNotFound", Zone.NotFound,
                subject.GetState(obs, new EntityHandle(foreignWorld, 1, 1)));
            Eq("invalid.observerForeignNotFound", Zone.NotFound,
                subject.GetState(new ObserverHandle(foreignWorld, 0, 1), live));
            Eq("invalid.observerDefaultNotFound", Zone.NotFound, subject.GetState(default(ObserverHandle), live));
            Eq("invalid.badViewRegister", default(ObserverHandle),
                subject.Register(new ViewSpec(new ViewRect(8, 0, 0, 8), new ViewRect(0, 0, 8, 8))));
            Eq("invalid.observerCountUnchanged", 1, subject.Registry.ObserverCount);

            long versionBefore = subject.Registry.Version;
            long readsBefore = source.Reads.Count;
            SubscriptionUpdateResult badView = subject.Update(obs,
                new ViewSpec(new ViewRect(8, 0, 0, 8), new ViewRect(0, 0, 8, 8)));
            Eq("invalid.badViewStatus", WriteStatus.InvalidInput, badView.Status);
            Eq("invalid.badViewDiff", true, badView.Diff.IsEmpty);
            Eq("invalid.badViewAtomic", versionBefore, subject.Registry.Version);
            Eq("invalid.badViewReads", readsBefore, source.Reads.Count);

            int batchesBefore = 0;
            subject.Registry.BatchCommitted += (observer, version, changes) => batchesBefore++;
            Eq("invalid.badHandleUpdate", WriteStatus.InvalidHandle,
                subject.Update(new ObserverHandle(foreignWorld, 0, 1), ToArray(new[] { truth.Cell(2, 0) }), Array.Empty<CellKey>()).Status);
            Eq("invalid.batchAtomic", WriteStatus.InvalidHandle, subject.Apply(new[]
            {
                new CellMembershipChange(truth.Cell(2, 0), live, false),
                new CellMembershipChange(truth.Cell(2, 0), new EntityHandle(foreignWorld, 4, 1), true)
            }));
            Eq("invalid.batchVersionAtomic", versionBefore, subject.Registry.Version);
            Eq("invalid.batchNoNotification", 0, batchesBefore);
            Eq("invalid.batchStateAtomic", Zone.Visible, subject.GetState(obs, live));

            Eq("invalid.duplicateAdd", WriteStatus.Queued, subject.Apply(new[]
            {
                new CellMembershipChange(truth.Cell(2, 0), live, true),
                new CellMembershipChange(truth.Cell(2, 0), live, true)
            }));
            Eq("invalid.duplicateNoVersion", versionBefore, subject.Registry.Version);
            Eq("invalid.duplicateDelete", WriteStatus.Queued, subject.Apply(new[]
            {
                new CellMembershipChange(truth.Cell(2, 0), live, false),
                new CellMembershipChange(truth.Cell(2, 0), live, false)
            }));
            Eq("invalid.deletedHidden", Zone.Hidden, subject.GetState(obs, live));
            Eq("invalid.emptyApply", WriteStatus.Queued, subject.Apply(Array.Empty<CellMembershipChange>()));
        }

        private static void A5BulkCapacity()
        {
            TruthModel truth = new(world, CellWidth, layer);
            EntityHandle first = truth.Entity(1, 1);
            EntityHandle second = truth.Entity(2, 2);
            EntityHandle third = truth.Entity(3, 3);
            truth.LiveEntities.Add(first);
            truth.LiveEntities.Add(second);
            truth.LiveEntities.Add(third);
            truth.ReplaceCell(truth.Cell(1, 0), first, second);
            truth.ReplaceCell(truth.Cell(2, 0), second, third);

            CountingCellSource source = NewSource(truth, "none", null);
            Subject subject = MakeSubject(truth, source);
            ObserverHandle obs = subject.Register(
                ToArray(new[] { truth.Cell(1, 0), truth.Cell(2, 0) }), Array.Empty<CellKey>());
            truth.SetObserver(obs, new HashSet<CellKey> { truth.Cell(1, 0), truth.Cell(2, 0) }, new HashSet<CellKey>());
            HashSet<EntityHandle> wantVisible = truth.ZoneMembers(obs, Zone.Visible);
            Eq("A5.truthVisibleCount", 3, wantVisible.Count);
            Eq("A5.truthPreloadCount", 0, truth.ZoneMembers(obs, Zone.Preload).Count);

            EntityHandle sentinel = truth.Entity(99, 9);
            EntityHandle[] dest = { sentinel, sentinel, sentinel, sentinel };
            ReadCount shortRead = subject.GetVisible(obs, dest.AsSpan(0, 2));
            Eq("A5.insufficientStatus", ReadStatus.InsufficientCapacity, shortRead.Status);
            Eq("A5.insufficientRequired", 3, shortRead.Required);
            Eq("A5.insufficientWritten", 0, shortRead.Written);
            Eq("A5.insufficientVersion", subject.Registry.Version, shortRead.Version);
            Eq("A5.insufficientBufferUntouched", true,
                dest[0] == sentinel && dest[1] == sentinel && dest[2] == sentinel && dest[3] == sentinel);

            ReadCount exact = subject.GetVisible(obs, dest.AsSpan(0, 3));
            Eq("A5.exactStatus", ReadStatus.Complete, exact.Status);
            Eq("A5.exactRequired", 3, exact.Required);
            Eq("A5.exactWritten", 3, exact.Written);
            Eq("A5.exactVersion", subject.Registry.Version, exact.Version);
            SetEq("A5.exactSet", wantVisible, new HashSet<EntityHandle> { dest[0], dest[1], dest[2] });

            ReadCount preload = subject.GetPreload(obs, dest.AsSpan(0, 0));
            Eq("A5.emptyPreloadComplete", ReadStatus.Complete, preload.Status);
            Eq("A5.emptyPreloadWritten", 0, preload.Written);
            ReadCount invalidObserver = subject.GetVisible(new ObserverHandle(foreignWorld, 0, 1), dest.AsSpan());
            Eq("A5.invalidObserverStatus", ReadStatus.InvalidObserver, invalidObserver.Status);
            Eq("A5.invalidObserverWritten", 0, invalidObserver.Written);
            Eq("A5.invalidObserverVersion", subject.Registry.Version, invalidObserver.Version);
        }

        private static Subject MakeSubject(TruthModel truth, CountingCellSource source,
            CellKey? leakCell = null, EntityHandle? leakEntity = null, ObserverHandle? staleReplacement = null)
        {
            ObserverSubscriptionRegistry registry = NewRegistry(source, truth.LiveEntities.Contains);
            return new Subject(registry, fault, truth.LiveEntities,
                leakCell ?? truth.Cell(7, 0), leakEntity ?? truth.Entity(8, 1),
                staleReplacement ?? truth.Observer(1, 1));
        }

        public static int Main(string[] args)
        {
            fault = args.Length > 0 ? args[0] : "none";
            bool known = fault == "none" || negativeExpectations.ContainsKey(fault);
            Eq("harness.knownFault", true, known);
            if (!known)
            {
                Console.WriteLine(JsonSerializer.Serialize(new { kind = "result", suite = "A13", fault, checks, errors }));
                return 64;
            }

            ResolverAndVPriority();
            O01DualObservers(false);
            O01DualObservers(true);
            O02SubscriptionDiffAndReads();
            A3IsolationAndLifecycle();
            InvalidAndAtomicity();
            A5BulkCapacity();

            if (fault != "none")
            {
                string expectedRed = negativeExpectations[fault];
                Eq("negativeControl." + fault + ".triggered", true, failures.Contains(expectedRed));
            }

            Console.WriteLine(JsonSerializer.Serialize(new { kind = "result", suite = "A13", fault, checks, errors }));
            return errors == 0 ? 0 : 3;
        }
    }
}
