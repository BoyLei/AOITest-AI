using System;
using System.Collections.Generic;
using System.Linq;
using AOITest;

namespace IndependentObserverTests
{
    /// <summary>从独立实体真值全量重扫模型验证增量观察者跨帧输出。</summary>
    internal static class Program
    {
        private static int assertions;
        private static int totalFrames;
        private static long scans;
        private static long members;
        private static long exactTests;

        /// <summary>独立测试采用的权威实体数据快照。</summary>
        private sealed class Body
        {
            public ObserverEntityKey Key;
            public ObserverCellKey[] Cells;
            public bool Large;
            public int X;
            public int Z;
        }

        /// <summary>维护一个观察者的独立预期快照和相机输入。</summary>
        private sealed class Observer
        {
            public readonly AoiObserverHistory History = new AoiObserverHistory();
            public readonly Dictionary<ObserverEntityKey, (int Inside, int Outer, bool Visible)> Previous = new();
            public int X;
            public int Z;
            public int Yaw;
            public bool Precise;
            public bool PreviousPrecise;
            public readonly HashSet<ObserverCellKey> PreviousInsideCells = new();
            public readonly HashSet<ObserverCellKey> PreviousOuterCells = new();
        }

        private static void Require(bool condition, string message)
        {
            assertions++;
            if (!condition)
            {
                throw new InvalidOperationException(message);
            }
        }

        private static Body NewBody(Random random, int slot, long generation)
        {
            int x = random.Next(-12, 13);
            int z = random.Next(-12, 13);
            int layer = random.Next(3);
            var cells = new HashSet<ObserverCellKey>();
            if (layer != 2)
            {
                int span = random.Next(1, 4);
                for (int dx = 0; dx < span; dx++)
                {
                    for (int dz = 0; dz < span; dz++)
                    {
                        cells.Add(new ObserverCellKey(layer, x + dx, z + dz));
                    }
                }
            }

            return new Body { Key = new ObserverEntityKey(slot, generation), X = x, Z = z, Large = layer == 2, Cells = cells.ToArray() };
        }

        private static void Add(AoiMembershipJournal journal, Body entity)
        {
            foreach (var cell in entity.Cells)
            {
                journal.Add(cell, entity.Key);
            }

            journal.MarkBodyDirty(entity.Key);
        }

        private static void Remove(AoiMembershipJournal journal, Body entity)
        {
            foreach (var cell in entity.Cells)
            {
                journal.Remove(cell, entity.Key);
            }

            journal.MarkBodyDirty(entity.Key);
        }

        private static ObserverCellKey[] Region(Observer o, int margin)
        {
            var result = new List<ObserverCellKey>();
            for (int layer = 0; layer < 2; layer++)
            {
                int x = layer == 0 ? o.X : (int)Math.Floor(o.X / 4.0);
                int z = layer == 0 ? o.Z : (int)Math.Floor(o.Z / 4.0);
                int radius = margin + (layer == 0 ? 2 : 1);
                for (int dx = -radius; dx <= radius; dx++)
                {
                    for (int dz = -radius; dz <= radius; dz++)
                    {
                        result.Add(new ObserverCellKey(layer, x + dx, z + dz));
                    }
                }
            }

            return result.ToArray();
        }

        private static bool LargeHit(Body body, Observer observer, int margin)
        {
            return body.Large && Math.Abs(body.X - observer.X) <= 4 + margin && Math.Abs(body.Z - observer.Z) <= 4 + margin;
        }

        // 独立合成精判：体的位置和相机Yaw决定真实可见；不是Unity实际视锥。
        private static bool Exact(Body body, Observer observer)
        {
            int dx = body.X - observer.X;
            int dz = body.Z - observer.Z;
            int v = observer.Yaw % 4;
            return v == 0 ? dx >= 0 && Math.Abs(dz) <= 6 : v == 1 ? dz >= 0 && Math.Abs(dx) <= 6 : v == 2 ? dx <= 0 && Math.Abs(dz) <= 6 : dz <= 0 && Math.Abs(dx) <= 6;
        }

        private static int Zone((int Inside, int Outer, bool Visible) value) => value.Inside > 0 ? 2 : value.Outer > 0 ? 1 : 0;

        private static void Tick(Observer o, AoiMembershipFrame frame, Dictionary<int, Body> bodies, bool cameraChanged, bool noWork, string tag, bool requireNoChanges = false, HashSet<ObserverEntityKey> bodyDirty = null)
        {
            var inside = Region(o, 0);
            var outer = Region(o, 2);
            var inSet = new HashSet<ObserverCellKey>(inside);
            var outSet = new HashSet<ObserverCellKey>(outer);
            var byKey = bodies.Values.ToDictionary(b => b.Key);
            var expected = new Dictionary<ObserverEntityKey, (int Inside, int Outer, bool Visible)>();
            foreach (var body in bodies.Values)
            {
                int ic = body.Cells.Count(c => inSet.Contains(c)) + (LargeHit(body, o, 0) ? 1 : 0);
                int oc = body.Cells.Count(c => outSet.Contains(c)) + (LargeHit(body, o, 2) ? 1 : 0);
                expected[body.Key] = (ic, oc, ic > 0 && (!o.Precise || Exact(body, o)));
            }

            int actualScans = 0;
            int actualMemberVisits = 0;
            int callbackTests = 0;
            var visited = new HashSet<ObserverEntityKey>();
            var bucketCache = new Dictionary<ObserverCellKey, List<ObserverEntityKey>>();
            foreach (var body in bodies.Values)
            {
                foreach (var cell in body.Cells)
                {
                    if (!bucketCache.TryGetValue(cell, out var list))
                    {
                        list = new List<ObserverEntityKey>();
                        bucketCache.Add(cell, list);
                    }

                    list.Add(body.Key);
                }
            }

            o.History.Advance(frame, inside.Concat(inside.Take(3)), outer.Concat(outer.Take(3)), cell =>
            {
                actualScans++;
                if (!bucketCache.TryGetValue(cell, out var list))
                {
                    return Array.Empty<ObserverEntityKey>();
                }

                actualMemberVisits += list.Count;
                return list;
            }, bodies.Values.Where(b => LargeHit(b, o, 0)).Select(b => b.Key), bodies.Values.Where(b => LargeHit(b, o, 2)).Select(b => b.Key), o.Precise, cameraChanged, key =>
            {
                callbackTests++;
                Require(visited.Add(key), tag + " repeated exact test for same identity");
                Require(byKey.ContainsKey(key), tag + " tested dead identity");
                return Exact(byKey[key], o);
            });

            Require(o.History.BucketScans == actualScans, tag + " scan count mismatch");
            Require(o.History.BucketMemberVisits == actualMemberVisits, tag + " member count mismatch");
            Require(o.History.ExactTests == callbackTests, tag + " exact count mismatch");
            if (!o.Precise)
            {
                Require(callbackTests == 0, tag + " coarse performed exact");
            }
            else if (cameraChanged || !o.PreviousPrecise || o.History.Rebuilt)
            {
                Require(callbackTests == expected.Values.Count(x => x.Inside > 0), tag + " camera/precise refresh did not test all current Inside");
            }
            else if (bodyDirty != null)
            {
                int expectedTests = expected.Count(p => p.Value.Inside > 0 && (bodyDirty.Contains(p.Key) || !o.Previous.TryGetValue(p.Key, out var prior) || prior.Inside == 0));
                Require(callbackTests == expectedTests, tag + " precise dirty/new count mismatch actual=" + callbackTests + " expected=" + expectedTests);
            }

            if (!o.History.Rebuilt)
            {
                var cellDiff = new HashSet<ObserverCellKey>(o.PreviousInsideCells);
                cellDiff.SymmetricExceptWith(inSet);
                var outerDiff = new HashSet<ObserverCellKey>(o.PreviousOuterCells);
                outerDiff.SymmetricExceptWith(outSet);
                Require(actualScans <= cellDiff.Count + outerDiff.Count, tag + " retained cells read whole bucket");
            }

            if (noWork)
            {
                Require(actualScans == 0 && actualMemberVisits == 0 && callbackTests == 0 && o.History.RetainedDeltaVisits == 0 && o.History.TouchedEntities == 0, tag + " unchanged observer not zero work");
            }

            var keys = new HashSet<ObserverEntityKey>(expected.Keys);
            keys.UnionWith(o.Previous.Keys);
            var actualZones = new Dictionary<ObserverEntityKey, (int Before, int After)>();
            foreach (var change in o.History.ZoneChanges)
            {
                Require(actualZones.TryAdd(change.Entity, (change.Before, change.After)), tag + " duplicate zone transition");
            }

            var actualVisibility = new Dictionary<ObserverEntityKey, (bool Before, bool After)>();
            foreach (var change in o.History.VisibilityChanges)
            {
                Require(actualVisibility.TryAdd(change.Entity, (change.Before, change.After)), tag + " duplicate visibility transition");
            }

            int zoneTransitions = 0;
            int visibilityTransitions = 0;
            foreach (var key in keys)
            {
                expected.TryGetValue(key, out var next);
                o.Previous.TryGetValue(key, out var prev);
                Require(o.History.GetZone(key) == Zone(next), tag + " wrong zone: slot=" + key.Slot + ", generation=" + key.Generation);
                Require(o.History.InsideCount(key) == next.Inside && o.History.OuterCount(key) == next.Outer, tag + " wrong multi-cell reference");
                Require(o.History.IsVisible(key) == next.Visible, tag + " wrong visibility");
                if (Zone(prev) != Zone(next))
                {
                    zoneTransitions++;
                    Require(actualZones.TryGetValue(key, out var zone) && zone == (Zone(prev), Zone(next)), tag + " missing/wrong zone event");
                }

                if (prev.Visible != next.Visible)
                {
                    visibilityTransitions++;
                    Require(actualVisibility.TryGetValue(key, out var visibility) && visibility == (prev.Visible, next.Visible), tag + " missing/wrong visibility event");
                }
            }

            Require(zoneTransitions == actualZones.Count && visibilityTransitions == actualVisibility.Count, tag + " excess net transitions");
            if (requireNoChanges)
            {
                Require(zoneTransitions == 0 && visibilityTransitions == 0, tag + " cross cell caused transient visibility");
            }

            o.PreviousPrecise = o.Precise;
            o.PreviousInsideCells.Clear();
            o.PreviousInsideCells.UnionWith(inSet);
            o.PreviousOuterCells.Clear();
            o.PreviousOuterCells.UnionWith(outSet);
            o.Previous.Clear();
            foreach (var pair in expected)
            {
                o.Previous.Add(pair.Key, pair.Value);
            }

            totalFrames++;
            scans += actualScans;
            members += actualMemberVisits;
            exactTests += callbackTests;
        }

        private static void Targeted()
        {
            var sample = new Body { Key = new ObserverEntityKey(0, 1), Cells = new[] { new ObserverCellKey(0, 0, 0), new ObserverCellKey(0, 1, 0) }, X = 1, Z = 0 };
            var bodies = new Dictionary<int, Body> { [0] = sample };
            var o = new Observer { Precise = true, Yaw = 0 };
            var first = new AoiMembershipJournal(0);
            Add(first, sample);
            Tick(o, first.Seal(1), bodies, true, false, "target bootstrap");
            var second = new AoiMembershipJournal(1);
            var oldCell = sample.Cells[0];
            var newCell = new ObserverCellKey(0, 2, 0);
            second.Remove(oldCell, sample.Key);
            second.Add(newCell, sample.Key);
            second.MarkBodyDirty(sample.Key);
            sample.Cells = new[] { sample.Cells[1], newCell };
            Tick(o, second.Seal(2), bodies, false, false, "visible A to visible B", true);

            var third = new AoiMembershipJournal(2);
            third.Remove(newCell, sample.Key);
            third.Add(newCell, sample.Key);
            Tick(o, third.Seal(3), bodies, false, true, "same-frame remove/add cancels", true);
            o.Yaw = 2;
            var fourth = new AoiMembershipJournal(3);
            Tick(o, fourth.Seal(4), bodies, true, false, "same grid yaw only changes exact");
            Require(!o.History.IsVisible(sample.Key), "yaw failed to change visibility");
            var fifth = new AoiMembershipJournal(4);
            Tick(o, fifth.Seal(5), bodies, false, true, "precise idle");
            sample.X = -1;
            var sixth = new AoiMembershipJournal(5);
            sixth.MarkBodyDirty(sample.Key);
            Tick(o, sixth.Seal(6), bodies, false, false, "same grid dirty body only changes exact");
            Require(o.History.IsVisible(sample.Key), "body dirty failed to change visibility");
            var seventh = new AoiMembershipJournal(6);
            Remove(seventh, sample);
            var replacement = new Body { Key = new ObserverEntityKey(0, 2), Cells = sample.Cells, X = -1, Z = 0 };
            Add(seventh, replacement);
            bodies[0] = replacement;
            Tick(o, seventh.Seal(7), bodies, false, false, "same slot death/respawn");
            Require(o.History.GetZone(sample.Key) == 0 && o.History.IsVisible(replacement.Key), "generation identity not respected");
            o.X = 100;
            o.Z = 100;
            var eighth = new AoiMembershipJournal(7);
            Tick(o, eighth.Seal(8), bodies, true, false, "observer leaves all");
            Require(o.History.GetZone(replacement.Key) == 0, "observer exit left a reference");
        }

        private static void LayerAndGap()
        {
            var o = new Observer { Precise = true };
            var remote = new Observer { X = 30, Z = 30, Precise = false };
            var key = new ObserverEntityKey(5, 10);
            var body = new Body { Key = key, Cells = new[] { new ObserverCellKey(0, 0, 0), new ObserverCellKey(0, 1, 0), new ObserverCellKey(0, 1, 1) }, X = 1, Z = 1 };
            var far = new Body { Key = new ObserverEntityKey(6, 10), Cells = new[] { new ObserverCellKey(0, 30, 30) }, X = 30, Z = 30 };
            var bodies = new Dictionary<int, Body> { [5] = body, [6] = far };
            var one = new AoiMembershipJournal(0);
            Add(one, body);
            Add(one, far);
            var frame1 = one.Seal(1);
            Tick(o, frame1, bodies, true, false, "layer initial");
            Tick(remote, frame1, bodies, true, false, "remote initial");
            Require(o.History.InsideCount(key) == 3, "Boss multi-cell references");

            var two = new AoiMembershipJournal(1);
            Remove(two, body);
            body.Cells = new[] { new ObserverCellKey(1, 0, 0) };
            Add(two, body);
            var frame2 = two.Seal(2);
            Tick(o, frame2, bodies, false, false, "fine to coarse", true);
            Tick(remote, frame2, bodies, false, false, "remote isolated from promotion", true);
            var three = new AoiMembershipJournal(2);
            Remove(three, body);
            body.Cells = Array.Empty<ObserverCellKey>();
            body.Large = true;
            Add(three, body);
            var frame3 = three.Seal(3);
            Tick(o, frame3, bodies, false, false, "coarse to large", true);
            Tick(remote, frame3, bodies, false, false, "remote isolated from Large", true);
            var four = new AoiMembershipJournal(3);
            var oldFarCell = far.Cells[0];
            four.Remove(oldFarCell, far.Key);
            far.Cells = new[] { new ObserverCellKey(0, 31, 30) };
            four.Add(far.Cells[0], far.Key);
            four.MarkBodyDirty(far.Key);
            var frame4 = four.Seal(4);
            Tick(o, frame4, bodies, false, true, "far mutation no local work", true);
            Tick(remote, frame4, bodies, false, false, "remote affected by far mutation", true);
            var five = new AoiMembershipJournal(4);
            Remove(five, body);
            bodies.Remove(5);
            five.Seal(5); // Intentionally omit this frame for both observers.
            var six = new AoiMembershipJournal(5);
            var frame6 = six.Seal(6);
            Tick(o, frame6, bodies, false, false, "gap rebuild from authoritative full buckets");
            Tick(remote, frame6, bodies, false, false, "remote gap rebuild");
            Require(o.History.Rebuilt && remote.History.Rebuilt, "missed journal must rebuild");
            Require(o.History.GetZone(key) == 0 && remote.History.GetZone(far.Key) == 2, "gap identity lost/stale");
            // Move observer o far away, then validate independent remote state again.
            o.X = -100;
            o.Z = -100;
            var seven = new AoiMembershipJournal(6).Seal(7);
            Tick(o, seven, bodies, true, false, "observer exit");
            Tick(remote, seven, bodies, false, true, "other observer unaffected", true);
        }

        private static void RejectAndRetry()
        {
            var o = new Observer { Precise = true };
            var key = new ObserverEntityKey(3, 42);
            var body = new Body { Key = key, Cells = new[] { new ObserverCellKey(0, 1, 0) }, X = 1, Z = 0 };
            var bodies = new Dictionary<int, Body> { [3] = body };
            var one = new AoiMembershipJournal(0);
            Add(one, body);
            var first = one.Seal(1);
            Tick(o, first, bodies, true, false, "reject bootstrap");

            bool rejected = false;
            try
            {
                one.MarkBodyDirty(key);
            }
            catch (InvalidOperationException)
            {
                rejected = true;
            }

            Require(rejected, "sealed journal changed");
            rejected = false;
            try
            {
                Tick(o, first, bodies, false, false, "duplicate frame");
            }
            catch (InvalidOperationException exception)
            {
                rejected = exception.Message.StartsWith("Cannot consume", StringComparison.Ordinal);
            }

            Require(rejected && o.History.Version == 1 && o.History.IsVisible(key), "duplicate consumption corrupts published state");
            body.X = -1;
            var two = new AoiMembershipJournal(1);
            two.MarkBodyDirty(key);
            var second = two.Seal(2);
            rejected = false;
            try
            {
                o.History.Advance(second, Region(o, 0), Region(o, 2), cell => Array.Empty<ObserverEntityKey>(), Array.Empty<ObserverEntityKey>(), Array.Empty<ObserverEntityKey>(), true, false, entity => throw new ApplicationException("injected exact failure"));
            }
            catch (ApplicationException)
            {
                rejected = true;
            }

            Require(rejected && o.History.Version == 1 && o.History.GetZone(key) == 2 && o.History.IsVisible(key) && o.History.InsideCount(key) == 1, "failed exact mutated published identity/zone/reference/visibility");
            Tick(o, second, bodies, false, false, "same frame retry after exact failure");
            Require(o.History.Version == 2 && !o.History.IsVisible(key), "retry did not publish");
        }

        private static void Randomized(int seed)
        {
            var random = new Random(seed);
            var bodies = new Dictionary<int, Body>();
            var generations = new long[120];
            var a = new Observer { Precise = true };
            var b = new Observer { X = 9, Z = -7, Precise = false };
            for (int i = 1; i <= 500; i++)
            {
                var journal = new AoiMembershipJournal(i - 1);
                var dirty = new HashSet<ObserverEntityKey>();
                bool idle = i % 11 == 0;
                if (!idle)
                {
                    for (int j = 0; j < 18; j++)
                    {
                        int slot = random.Next(generations.Length);
                        bool exists = bodies.TryGetValue(slot, out var old);
                        int op = random.Next(4);
                        if (exists && op == 0)
                        {
                            Remove(journal, old);
                            dirty.Add(old.Key);
                            bodies.Remove(slot);
                        }
                        else if (exists && op == 1)
                        {
                            old.X += random.Next(-2, 3);
                            old.Z += random.Next(-2, 3);
                            journal.MarkBodyDirty(old.Key);
                            dirty.Add(old.Key);
                        }
                        else
                        {
                            if (exists)
                            {
                                Remove(journal, old);
                                dirty.Add(old.Key);
                            }

                            if (!exists || op == 2)
                            {
                                generations[slot]++;
                            }

                            var next = NewBody(random, slot, generations[slot]);
                            bodies[slot] = next;
                            Add(journal, next);
                            dirty.Add(next.Key);
                        }
                    }
                }

                var frame = journal.Seal(i);
                bool aChanged = !idle && i % 3 == 0;
                bool bChanged = !idle && i % 5 == 0;
                if (aChanged)
                {
                    a.X += random.Next(-2, 3);
                    a.Z += random.Next(-2, 3);
                    a.Yaw = random.Next(4);
                }

                if (bChanged)
                {
                    b.X += random.Next(-2, 3);
                    b.Z += random.Next(-2, 3);
                    b.Yaw = random.Next(4);
                }

                // Toggle only non-idle; skipped-frame handling is intentionally a separate targeted scenario.
                if (!idle && i % 7 == 0)
                {
                    a.Precise = !a.Precise;
                }

                if (!idle && i % 13 == 0)
                {
                    b.Precise = !b.Precise;
                }

                Tick(a, frame, bodies, aChanged, idle, $"seed={seed} frame={i} observer=A", bodyDirty: dirty);
                Tick(b, frame, bodies, bChanged, idle, $"seed={seed} frame={i} observer=B", bodyDirty: dirty);
                // After both independently consume the same immutable frame, A must retain its own data.
                foreach (var p in a.Previous)
                {
                    Require(a.History.GetZone(p.Key) == Zone(p.Value) && a.History.IsVisible(p.Key) == p.Value.Visible, "observer B mutated A");
                }
            }
        }

        private static int Main()
        {
            try
            {
                Targeted();
                LayerAndGap();
                RejectAndRetry();
                foreach (int seed in new[] { 72943, 41081, 1729, 9863 })
                {
                    Randomized(seed);
                }

                Console.WriteLine($"PASS assertions={assertions} observerFrames={totalFrames} scans={scans} memberVisits={members} exactTests={exactTests}");
                return 0;
            }
            catch (Exception error)
            {
                Console.WriteLine("FAIL " + error);
                return 1;
            }
        }
    }
}
