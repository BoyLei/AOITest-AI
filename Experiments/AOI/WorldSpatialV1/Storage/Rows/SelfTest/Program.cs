using System;
using System.Collections.Generic;
using WorldSpatial.V1.Contracts;
using WorldSpatial.V1.Ports;
using WorldSpatial.V1.Storage.Rows;

/// <summary>A02 开发侧自测入口：验证密集热行尾交换、冷热分离、尺寸更新与旧代拒绝；不是独立验收。</summary>
internal static class Program
{
    private static readonly WorldSession world = new(41, 9);
    private static readonly ShapeConfig boxSmall = new(ShapeKind.Box, default, new Position(1, 2, 1), 0, 0);
    private static readonly ShapeConfig boxLarge = new(ShapeKind.Box, new Position(0.5, 0, 0), new Position(4, 2, 4), 0, 0);
    private static readonly ShapeConfig sphere = new(ShapeKind.Sphere, default, default, 2, 0);
    private static readonly ShapeConfig capsule = new(ShapeKind.Capsule, default, default, 1, 2);
    private static readonly ShapeConfig[] allShapes = { boxSmall, boxLarge, sphere, capsule };

    private static long checks;

    /// <summary>跑完所有分组，断言失败或异常时以非零退出码结束。</summary>
    private static int Main()
    {
        try
        {
            LifecycleAndTailFill();
            ContinuousCreateAndChurn();
            ResizeAndStaleHandle();
            ColdHotIsolation();
            RandomOracle(20261223);
            Console.WriteLine($"A02 developer self-test PASS: {checks} assertions; seed=20261223");
            return 0;
        }
        catch (Exception error)
        {
            Console.Error.WriteLine(error.Message);
            return 1;
        }
    }

    private static void Check(bool condition, string message)
    {
        checks++;
        if (!condition)
        {
            throw new InvalidOperationException("A02 self-test failed: " + message);
        }
    }

    private static bool Throws<T>(Action action) where T : Exception
    {
        try
        {
            action();
            return false;
        }
        catch (T)
        {
            return true;
        }
    }

    private static void LifecycleAndTailFill()
    {
        var book = new PoseBook();
        var store = new DynamicRowStore(world, book, 0);
        Check(store.Owner == world && store.Count == 0 && store.ColdShapeReads == 0, "initial state");
        Check(store.Create(1, boxSmall with { Size = new Position(double.NaN, 1, 1) }) == default, "invalid shape rejected");
        Check(store.Create(2, boxSmall with { Size = new Position(-1, 1, 1) }) == default, "negative box rejected");
        Check(store.Create(3, sphere with { Radius = -1 }) == default, "negative radius rejected");
        Check(store.Create(4, capsule with { Height = 1 }) == default, "capsule height rejected");
        Check(store.Create(5, new ShapeConfig((ShapeKind)99, default, default, 0, 0)) == default, "unknown shape rejected");
        Check(store.Count == 0 && book.Reads == 0 && store.ColdShapeReads == 0, "invalid create leaves store empty");

        EntityHandle a = store.Create(10, boxSmall);
        EntityHandle b = store.Create(20, sphere);
        EntityHandle c = store.Create(30, capsule);
        Check(a != default && b != default && c != default && a != b && b != c && a != c, "distinct handles");
        Check(store.Count == 3 && book.Reads == 0 && store.ColdShapeReads == 0, "three dense rows without reads");
        Check(store.TryGetHot(a, out HotRow ha) && ha.Handle == a && ha.DenseIndex == 0, "a at 0");
        Check(store.TryGetHot(b, out HotRow hb) && hb.Handle == b && hb.DenseIndex == 1, "b at 1");
        Check(store.TryGetHot(c, out HotRow hc) && hc.Handle == c && hc.DenseIndex == 2, "c at 2");
        Check(store.TryGetHotAt(0, out HotRow h0) && h0 == ha, "dense 0 matches");
        Check(store.TryGetHotAt(1, out HotRow h1) && h1 == hb, "dense 1 matches");
        Check(store.TryGetHotAt(2, out HotRow h2) && h2 == hc, "dense 2 matches");
        Check(!store.TryGetHotAt(3, out _) && !store.TryGetHotAt(-1, out _), "dense bounds");
        Check(store.Create(10, boxSmall) == default && store.Count == 3 &&
            store.TryFindById(10, out EntityHandle foundA) && foundA == a, "duplicate live id rejected");
        Check(store.TryFindById(30, out EntityHandle foundC) && foundC == c && !store.TryFindById(999, out _), "business lookup");
        Check(store.ColdShapeReads == 0 && book.Reads == 0, "hot lookups do not touch pose or cold shape");

        book.Set(a, new Position(1, 0, 2), 1, 1);
        book.Set(b, new Position(-3, 1, 4), 1, 1);
        book.Set(c, new Position(7, 2, -5), 1, 1);
        int readsBefore = book.Reads;
        Check(store.TryReadPose(a, out RealPose pa) && pa.Owner == a && pa.Position == new Position(1, 0, 2), "authoritative pose a");
        Check(store.TryReadPose(b, out RealPose pb) && pb.Position == new Position(-3, 1, 4), "authoritative pose b");
        Check(book.Reads == readsBefore + 2 && store.ColdShapeReads == 0, "pose read uses authoritative view only");
        Position moved = new(9, 0, 9);
        book.Move(b, moved, 2);
        Check(store.TryReadPose(b, out RealPose updated) && updated.Position == moved && updated.PoseVersion == 2,
            "no independent writable coordinate copy");
        Check(store.TryGetCold(c, out ColdShapeRow coldC) && coldC.Handle == c && coldC.Shape == capsule && coldC.ShapeVersion == 1,
            "cold row c");
        long coldReads = store.ColdShapeReads;
        Check(coldReads == 1, "cold read counted");
        Check(!store.TryGetCold(default, out _) && !store.TryGetHot(default, out _) && !store.TryReadPose(default, out _),
            "default handle rejected");
        Check(store.ColdShapeReads == coldReads, "failed lookups do not read cold");

        long marker = store.ColdShapeReads;
        Check(store.Remove(b) == WriteStatus.Queued, "remove middle");
        Check(store.Count == 2, "count after middle remove");
        Check(!store.TryGetHot(b, out _) && !store.TryGetCold(b, out _) && !store.TryReadPose(b, out _), "removed handle rejected");
        Check(store.Remove(b) == WriteStatus.InvalidHandle && store.SetShape(b, boxLarge) == WriteStatus.InvalidHandle,
            "removed handle updates rejected");
        Check(!store.TryFindById(20, out _) && store.TryFindById(10, out EntityHandle fa) && fa == a &&
            store.TryFindById(30, out EntityHandle fc) && fc == c, "business lookup after remove");
        Check(store.TryGetHot(a, out ha) && ha.DenseIndex == 0, "head unchanged");
        Check(store.TryGetHot(c, out hc) && hc.Handle == c && hc.DenseIndex == 1, "tail remapped to freed index");
        Check(store.TryGetHotAt(1, out HotRow movedTail) && movedTail.Handle == c && movedTail.DenseIndex == 1,
            "tail dense row valid");
        Check(!store.TryGetHotAt(2, out _), "old tail slot cleared");
        Check(store.TryReadPose(c, out RealPose pc) && pc.Position == new Position(7, 2, -5), "tail pose unchanged");
        Check(store.ColdShapeReads == marker, "tail fill does not read cold rows");
        Check(store.TryGetCold(c, out ColdShapeRow movedCold) && movedCold.Handle == c && movedCold.Shape == capsule &&
            movedCold.ShapeVersion == 1, "tail cold association unchanged");
        Check(store.ColdShapeReads == marker + 1, "explicit tail cold read counted");

        long tailMarker = store.ColdShapeReads;
        Check(store.Remove(c) == WriteStatus.Queued && store.Count == 1, "remove tail");
        Check(!store.TryGetHot(c, out _) && !store.TryGetHotAt(1, out _) && !store.TryGetCold(c, out _), "tail removed cleanly");
        Check(store.TryGetHot(a, out ha) && ha.DenseIndex == 0, "head still at 0");
        Check(store.ColdShapeReads == tailMarker, "tail removal does not read cold rows");
        Check(store.Remove(a) == WriteStatus.Queued && store.Count == 0, "remove last");
        Check(!store.TryGetHotAt(0, out _) && !store.TryGetCold(a, out _) && !store.TryFindById(10, out _), "empty after last remove");
        EntityHandle d = store.Create(40, boxLarge);
        Check(d != default && store.Count == 1 && store.TryGetHot(d, out HotRow hd) && hd.DenseIndex == 0,
            "create after empty starts at dense 0");
        book.Set(d, new Position(0, 0, 0), 1, 1);
        Check(store.TryGetCold(d, out ColdShapeRow coldD) && coldD.Shape == boxLarge && coldD.ShapeVersion == 1,
            "create after empty has fresh cold row");
    }

    private static void ContinuousCreateAndChurn()
    {
        var book = new PoseBook();
        var store = new DynamicRowStore(world, book, 1);
        var expected = new List<EntityHandle>();
        var shapes = new Dictionary<EntityHandle, ShapeConfig>();
        for (int i = 0; i < 300; i++)
        {
            ShapeConfig shape = allShapes[i % allShapes.Length];
            EntityHandle handle = store.Create(1000 + i, shape);
            Check(handle != default && store.Count == expected.Count + 1, "continuous create " + i);
            Check(store.TryFindById(1000 + i, out EntityHandle looked) && looked == handle, "continuous lookup " + i);
            book.Set(handle, new Position(i, i % 5, -i), 1, 1);
            expected.Add(handle);
            shapes.Add(handle, shape);
        }
        VerifyDense(store, expected, shapes, book, "growth");

        int[] modes = { 0, 1, 2, 0, 2 };
        for (int m = 0; m < modes.Length && expected.Count > 1; m++)
        {
            int index = modes[m] == 0 ? 0 : modes[m] == 1 ? expected.Count / 2 : expected.Count - 1;
            EntityHandle victim = expected[index];
            Check(store.Remove(victim) == WriteStatus.Queued, "pattern remove");
            int lastIndex = expected.Count - 1;
            expected[index] = expected[lastIndex];
            expected.RemoveAt(lastIndex);
            shapes.Remove(victim);
            book.Forget(victim);
            Check(!store.TryGetHot(victim, out _) && !store.TryGetCold(victim, out _), "victim gone");
            VerifyDense(store, expected, shapes, book, "after remove mode " + modes[m]);
        }

        EntityHandle appended = store.Create(2000, boxLarge);
        Check(appended != default, "append after removals");
        expected.Add(appended);
        shapes.Add(appended, boxLarge);
        book.Set(appended, new Position(2000, 0, 0), 1, 1);
        VerifyDense(store, expected, shapes, book, "append");
    }

    private static void VerifyDense(DynamicRowStore store, List<EntityHandle> expected,
        Dictionary<EntityHandle, ShapeConfig> shapes, PoseBook book, string label)
    {
        Check(store.Count == expected.Count, label + ": count");
        var seen = new HashSet<EntityHandle>();
        for (int i = 0; i < expected.Count; i++)
        {
            EntityHandle handle = expected[i];
            Check(seen.Add(handle), label + ": unique handle");
            Check(store.TryGetHotAt(i, out HotRow at) && at.Handle == handle && at.DenseIndex == i,
                label + ": dense row " + i);
            Check(store.TryGetHot(handle, out HotRow hot) && hot.Handle == handle && hot.DenseIndex == i,
                label + ": reverse row " + i);
            Check(store.TryGetCold(handle, out ColdShapeRow cold) && cold.Handle == handle && cold.Shape == shapes[handle] &&
                cold.ShapeVersion == 1, label + ": cold row " + i);
            Check(store.TryReadPose(handle, out RealPose read) && book.TryRead(handle, out RealPose pose) && read == pose,
                label + ": pose " + i);
        }
        Check(!store.TryGetHotAt(expected.Count, out _), label + ": end sentinel");
    }

    private static void ResizeAndStaleHandle()
    {
        var book = new PoseBook();
        var store = new DynamicRowStore(world, book, 4, 2);
        EntityHandle first = store.Create(5, boxSmall);
        Check(first != default, "create first");
        Position fixedPosition = new(3, 0, 4);
        book.Set(first, fixedPosition, 1, 1);
        long coldReads = store.ColdShapeReads;
        Check(store.SetShape(first, boxLarge) == WriteStatus.Queued, "resize accepted");
        Check(store.ColdShapeReads == coldReads, "resize does not count as cold read");
        Check(store.TryGetCold(first, out ColdShapeRow resized) && resized.Shape == boxLarge && resized.ShapeVersion == 2,
            "shape version advanced");
        Check(store.SetShape(first, boxLarge) == WriteStatus.Queued &&
            store.TryGetCold(first, out ColdShapeRow same) && same.ShapeVersion == 2, "same shape keeps version");
        Check(store.SetShape(first, capsule with { Height = 1 }) == WriteStatus.InvalidInput &&
            store.TryGetCold(first, out ColdShapeRow still) && still.Shape == boxLarge && still.ShapeVersion == 2,
            "invalid resize rejected");
        Check(store.TryGetHot(first, out HotRow hotBefore) && hotBefore.DenseIndex == 0 && hotBefore.Handle == first,
            "resize leaves dense slot stable");
        Check(store.TryReadPose(first, out RealPose beforePose) && beforePose.Position == fixedPosition &&
            beforePose.PoseVersion == 1, "resize leaves authoritative pose");

        Check(store.Remove(first) == WriteStatus.Queued, "remove first");
        EntityHandle firstAgain = store.Create(5, sphere);
        Check(firstAgain != default && firstAgain != first && firstAgain.Slot == first.Slot &&
            firstAgain.Generation > first.Generation, "rebirth on new generation");
        Check(store.Count == 1 && store.TryGetHot(firstAgain, out HotRow reborn) && reborn.DenseIndex == 0,
            "reborn at dense 0");
        book.Set(firstAgain, new Position(8, 0, 8), 1, 1);
        Check(store.TryGetCold(firstAgain, out ColdShapeRow fresh) && fresh.Shape == sphere && fresh.ShapeVersion == 1,
            "reborn fresh cold shape");
        Check(store.SetShape(first, boxLarge) == WriteStatus.InvalidHandle, "old handle cannot resize new entity");
        Check(store.Remove(first) == WriteStatus.InvalidHandle, "old handle cannot remove new entity");
        Check(!store.TryGetHot(first, out _) && !store.TryGetCold(first, out _) && !store.TryReadPose(first, out _),
            "old handle cannot read new entity");
        Check(store.TryGetCold(firstAgain, out ColdShapeRow untouched) && untouched.Shape == sphere &&
            untouched.ShapeVersion == 1, "old handle did not alter new cold shape");
        EntityHandle forged = firstAgain with { Generation = firstAgain.Generation + 1 };
        EntityHandle wrongWorld = firstAgain with { Owner = new WorldSession(999, 9) };
        EntityHandle wrongSession = firstAgain with { Owner = new WorldSession(41, 10) };
        Check(store.SetShape(forged, boxLarge) == WriteStatus.InvalidHandle &&
            store.SetShape(wrongWorld, boxLarge) == WriteStatus.InvalidHandle &&
            store.SetShape(wrongSession, boxLarge) == WriteStatus.InvalidHandle, "forged and foreign handles rejected");
        Check(!store.TryGetHot(wrongWorld, out _) && !store.TryGetHot(wrongSession, out _) &&
            store.Remove(wrongWorld) == WriteStatus.InvalidHandle, "foreign reads and removes rejected");

        var limited = new DynamicRowStore(world, new PoseBook(), 1, 1);
        EntityHandle old = limited.Create(77, boxSmall);
        Check(old != default && old.Generation == 1, "limited create");
        Check(limited.Remove(old) == WriteStatus.Queued, "limited remove");
        EntityHandle retired = limited.Create(77, boxSmall);
        Check(retired != default && retired != old && retired.Slot != old.Slot, "retired slot never reused");
        Check(!limited.TryGetHot(old, out _) && limited.Remove(old) == WriteStatus.InvalidHandle,
            "retired handle rejected");
        Check(limited.TryGetHot(retired, out HotRow active) && active.DenseIndex == 0 && active.Handle == retired,
            "newcomer intact");
    }

    private static void ColdHotIsolation()
    {
        var book = new PoseBook();
        var store = new DynamicRowStore(world, book, 2);
        EntityHandle a = store.Create(1, boxSmall);
        EntityHandle b = store.Create(2, sphere);
        EntityHandle c = store.Create(3, capsule);
        Check(a != default && b != default && c != default && store.ColdShapeReads == 0 && book.Reads == 0,
            "create writes without shape or pose reads");
        book.Set(a, new Position(1, 1, 1), 1, 1);
        book.Set(b, new Position(2, 2, 2), 1, 1);
        book.Set(c, new Position(3, 3, 3), 1, 1);
        int poseReads = book.Reads;
        Check(store.TryGetHot(a, out _) && store.TryGetHot(b, out _) && store.TryGetHot(c, out _), "hot lookups");
        Check(store.TryGetHotAt(0, out _) && store.TryGetHotAt(1, out _) && store.TryGetHotAt(2, out _), "dense lookups");
        Check(store.TryFindById(2, out EntityHandle lookup) && lookup == b, "id lookup");
        Check(store.ColdShapeReads == 0 && book.Reads == poseReads, "hot lookup reads neither pose nor cold shape");
        Check(store.TryReadPose(a, out RealPose pa) && pa.Position == new Position(1, 1, 1) &&
            book.Reads == poseReads + 1, "pose read counts authoritative reads");
        Check(store.ColdShapeReads == 0, "pose read does not read cold shape");
        Check(store.Remove(b) == WriteStatus.Queued && store.ColdShapeReads == 0,
            "middle remove only fixes association without cold read");
        Check(store.TryGetCold(c, out _) && store.ColdShapeReads == 1, "explicit cold read counted once");
        Check(store.SetShape(a, boxLarge) == WriteStatus.Queued && store.ColdShapeReads == 1,
            "resize writes cold without cold read");
        Check(store.SetShape(c, capsule) == WriteStatus.Queued && store.ColdShapeReads == 1,
            "same-shape write does not read");
        Check(!store.TryGetCold(default, out _) && store.ColdShapeReads == 1, "missed cold lookup not counted");
        Check(!store.TryReadPose(default, out _) && book.Reads == poseReads + 1, "invalid pose read skips authoritative view");

        var missing = new DynamicRowStore(world, new PoseBook(), 1);
        EntityHandle only = missing.Create(9, boxSmall);
        Check(only != default && !missing.TryReadPose(only, out RealPose none) && none == default,
            "missing authoritative pose returns default");
        var foreignReader = new DynamicRowStore(world, new ForeignPoseReader(), 1);
        EntityHandle foreignEntity = foreignReader.Create(9, boxSmall);
        Check(foreignEntity != default && !foreignReader.TryReadPose(foreignEntity, out RealPose wrong),
            "mismatched pose owner rejected");
        Check(Throws<ArgumentNullException>(() => new DynamicRowStore(world, null!)), "null pose reader rejected");
        Check(Throws<ArgumentOutOfRangeException>(() => new DynamicRowStore(new WorldSession(0, 1), book)),
            "zero world rejected");
        Check(Throws<ArgumentOutOfRangeException>(() => new DynamicRowStore(new WorldSession(1, 0), book)),
            "zero session rejected");
        Check(Throws<ArgumentOutOfRangeException>(() => new DynamicRowStore(world, book, -1)),
            "negative capacity rejected");
        Check(Throws<ArgumentOutOfRangeException>(() => new DynamicRowStore(world, book, 1, 0)),
            "zero generation limit rejected");
    }

    private static void RandomOracle(int seed)
    {
        var random = new Random(seed);
        var book = new PoseBook();
        var store = new DynamicRowStore(world, book, 0);
        var order = new List<EntityHandle>();
        var cold = new Dictionary<EntityHandle, ColdShapeRow>();
        var stale = new List<EntityHandle>();
        long nextId = 1;
        for (int step = 0; step < 400; step++)
        {
            int action = random.Next(10);
            if (order.Count == 0 || action < 6)
            {
                long id = nextId++;
                ShapeConfig shape = allShapes[random.Next(allShapes.Length)];
                EntityHandle handle = store.Create(id, shape);
                Check(handle != default, "random create");
                book.Set(handle, new Position(id, 0, -id), 1, 1);
                order.Add(handle);
                cold.Add(handle, new ColdShapeRow(handle, shape, 1));
            }
            else if (action < 9)
            {
                int index = random.Next(order.Count);
                EntityHandle victim = order[index];
                Check(store.Remove(victim) == WriteStatus.Queued, "random remove");
                book.Forget(victim);
                int last = order.Count - 1;
                order[index] = order[last];
                order.RemoveAt(last);
                cold.Remove(victim);
                stale.Add(victim);
                Check(!store.TryGetHot(victim, out _) && !store.TryGetCold(victim, out _) &&
                    store.Remove(victim) == WriteStatus.InvalidHandle &&
                    store.SetShape(victim, boxSmall) == WriteStatus.InvalidHandle, "random stale rejected");
            }
            else
            {
                int index = random.Next(order.Count);
                EntityHandle target = order[index];
                ColdShapeRow prior = cold[target];
                ShapeConfig next = allShapes[random.Next(allShapes.Length)];
                Check(store.SetShape(target, next) == WriteStatus.Queued, "random resize");
                long version = next == prior.Shape ? prior.ShapeVersion : prior.ShapeVersion + 1;
                cold[target] = new ColdShapeRow(target, next, version);
            }
            VerifyOracle(store, order, cold, book, step);
            if (stale.Count > 3 && step % 7 == 0)
            {
                EntityHandle old = stale[random.Next(stale.Count)];
                Check(!store.TryGetHot(old, out _) && !store.TryGetCold(old, out _), "sampled stale rejected");
            }
        }
    }

    private static void VerifyOracle(DynamicRowStore store, List<EntityHandle> order,
        Dictionary<EntityHandle, ColdShapeRow> cold, PoseBook book, int step)
    {
        Check(store.Count == order.Count, "oracle count at " + step);
        for (int i = 0; i < order.Count; i++)
        {
            EntityHandle handle = order[i];
            Check(store.TryGetHotAt(i, out HotRow at) && at.Handle == handle && at.DenseIndex == i,
                "oracle dense row at " + step + ":" + i);
            Check(store.TryGetHot(handle, out HotRow hot) && hot.Handle == handle && hot.DenseIndex == i,
                "oracle reverse row at " + step + ":" + i);
            ColdShapeRow expected = cold[handle];
            Check(store.TryGetCold(handle, out ColdShapeRow actual) && actual == expected,
                "oracle cold row at " + step + ":" + i);
            Check(store.TryReadPose(handle, out RealPose read) && book.TryRead(handle, out RealPose pose) && read == pose,
                "oracle pose at " + step + ":" + i);
        }
        Check(!store.TryGetHotAt(order.Count, out _), "oracle end sentinel at " + step);
    }

    /// <summary>自测用权威姿态只读视图；记录读取次数并可原地更新，用于验证存储不另存可写坐标。</summary>
    private sealed class PoseBook : ICommittedPoseReader
    {
        private readonly Dictionary<EntityHandle, RealPose> poses = new();

        public int Reads { get; private set; }

        public void Set(EntityHandle handle, Position position, long poseVersion, long shapeVersion)
        {
            poses[handle] = new RealPose(handle, position, Rotation.Identity, poseVersion, shapeVersion);
        }

        public void Move(EntityHandle handle, Position position, long poseVersion)
        {
            RealPose prior = poses[handle];
            poses[handle] = prior with { Position = position, PoseVersion = poseVersion };
        }

        public void Forget(EntityHandle handle)
        {
            poses.Remove(handle);
        }

        public bool TryRead(EntityHandle entity, out RealPose pose)
        {
            Reads++;
            return poses.TryGetValue(entity, out pose);
        }
    }

    /// <summary>返回错误归属姿态的只读视图替身，用于验证存储拒绝不属于请求身份的姿态结果。</summary>
    private sealed class ForeignPoseReader : ICommittedPoseReader
    {
        public bool TryRead(EntityHandle entity, out RealPose pose)
        {
            pose = new RealPose(default, new Position(1, 0, 1), Rotation.Identity, 1, 1);
            return true;
        }
    }
}
