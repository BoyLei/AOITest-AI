using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Text.Json;
using WorldSpatial.V1.Contracts;
using WorldSpatial.V1.Ports;
using WorldSpatial.V1.Storage.Rows;

namespace Independent.A02
{
    /// <summary>独立权威姿态只读视图：唯一坐标真值来源，记录读取次数，可选返回错误归属。</summary>
    internal sealed class PoseBook : ICommittedPoseReader
    {
        private readonly Dictionary<EntityHandle, RealPose> poses = new Dictionary<EntityHandle, RealPose>();
        private readonly bool foreignOwner;

        public PoseBook(bool foreignOwner = false)
        {
            this.foreignOwner = foreignOwner;
        }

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

        /// <summary>不产生读取计数的真值窥视，仅供期望值构造。</summary>
        public bool Peek(EntityHandle handle, out RealPose pose)
        {
            return poses.TryGetValue(handle, out pose);
        }

        public bool TryRead(EntityHandle entity, out RealPose pose)
        {
            Reads++;
            if (foreignOwner)
            {
                pose = new RealPose(default, new Position(999, 999, 999), Rotation.Identity, 1, 1);
                return true;
            }
            return poses.TryGetValue(entity, out pose);
        }
    }

    /// <summary>真实 DynamicRowStore 的薄适配与可撤故障注入；正常档完全转发产品行为。</summary>
    internal sealed class Subject
    {
        private readonly DynamicRowStore live;
        private readonly string fault;
        private readonly Dictionary<EntityHandle, int> staleRow = new Dictionary<EntityHandle, int>();
        private readonly Dictionary<EntityHandle, ColdShapeRow> droppedCold = new Dictionary<EntityHandle, ColdShapeRow>();
        private readonly Dictionary<EntityHandle, RealPose> mirroredPose = new Dictionary<EntityHandle, RealPose>();
        private readonly Dictionary<EntityHandle, EntityHandle> alias = new Dictionary<EntityHandle, EntityHandle>();
        private readonly Dictionary<long, EntityHandle> firstByBusinessId = new Dictionary<long, EntityHandle>();
        private EntityHandle droppedTail;
        private bool hasDroppedTail;
        private bool holeOpen;

        public Subject(WorldSession owner, ICommittedPoseReader poses, string fault, int initialCapacity = 0,
            long generationLimit = long.MaxValue)
        {
            this.fault = fault;
            live = new DynamicRowStore(owner, poses, initialCapacity, generationLimit);
        }

        /// <summary>控制负控注入是否处于指定断言窗口内；默认开启。</summary>
        public bool Inject { get; set; } = true;

        public int Count => holeOpen ? live.Count + 1 : live.Count;

        public long ColdShapeReads => live.ColdShapeReads;

        public void ClearHole()
        {
            holeOpen = false;
        }

        public EntityHandle Create(long entityId, ShapeConfig shape)
        {
            EntityHandle result = live.Create(entityId, shape);
            if (result != default)
            {
                if (firstByBusinessId.TryGetValue(entityId, out EntityHandle prior))
                {
                    alias[prior] = result;
                }
                firstByBusinessId[entityId] = result;
            }
            return result;
        }

        public WriteStatus Remove(EntityHandle handle)
        {
            if (Inject && fault == "dense-hole")
            {
                holeOpen = true;
            }
            int victimRow = -1;
            for (int i = 0; i < live.Count; i++)
            {
                if (live.TryGetHotAt(i, out HotRow candidate) && candidate.Handle == handle)
                {
                    victimRow = i;
                    break;
                }
            }
            bool recordTail = Inject && (fault == "forget-tail-remap" || fault == "drop-tail-cold") &&
                victimRow >= 0 && victimRow < live.Count - 1;
            if (recordTail && live.TryGetHotAt(live.Count - 1, out HotRow lastRow))
            {
                staleRow[lastRow.Handle] = lastRow.DenseIndex;
                droppedTail = lastRow.Handle;
                hasDroppedTail = true;
            }
            if (fault == "stale-handle-alias" && Inject && alias.TryGetValue(handle, out EntityHandle redirected))
            {
                handle = redirected;
            }
            return live.Remove(handle);
        }

        public WriteStatus SetShape(EntityHandle handle, ShapeConfig shape)
        {
            if (fault == "stale-handle-alias" && Inject && alias.TryGetValue(handle, out EntityHandle redirected))
            {
                handle = redirected;
            }
            return live.SetShape(handle, shape);
        }

        public EntityHandle FindById(long entityId)
        {
            return live.TryFindById(entityId, out EntityHandle handle) ? handle : default;
        }

        /// <summary>按稳定身份读热行；forget-tail-remap 负控故意返回尾补前的旧下标。</summary>
        public bool TryGetHot(EntityHandle handle, out HotRow row)
        {
            if (fault == "stale-handle-alias" && Inject && alias.TryGetValue(handle, out EntityHandle redirected))
            {
                handle = redirected;
            }
            if (Inject && fault == "forget-tail-remap" && staleRow.TryGetValue(handle, out int oldIndex))
            {
                row = new HotRow(handle, oldIndex);
                return true;
            }
            if (Inject && fault == "hot-reads-cold" && live.TryGetHot(handle, out HotRow probe))
            {
                live.TryGetCold(probe.Handle, out _);
            }
            return live.TryGetHot(handle, out row);
        }

        /// <summary>按密集下标读热行；hot-reads-cold 负控在此注入额外冷区读取。</summary>
        public bool TryGetHotAt(int denseIndex, out HotRow row)
        {
            if (Inject && fault == "hot-reads-cold" && live.TryGetHotAt(denseIndex, out HotRow probe))
            {
                live.TryGetCold(probe.Handle, out _);
            }
            return live.TryGetHotAt(denseIndex, out row);
        }

        /// <summary>读权威姿态；pose-mirror 负控故意返回首次读到的缓存副本。</summary>
        public bool TryReadPose(EntityHandle handle, out RealPose pose)
        {
            if (fault == "stale-handle-alias" && Inject && alias.TryGetValue(handle, out EntityHandle redirected))
            {
                handle = redirected;
            }
            if (Inject && fault == "pose-mirror")
            {
                if (mirroredPose.TryGetValue(handle, out RealPose cached))
                {
                    pose = cached;
                    return true;
                }
                if (live.TryReadPose(handle, out RealPose first))
                {
                    mirroredPose[handle] = first;
                    pose = first;
                    return true;
                }
                pose = default;
                return false;
            }
            return live.TryReadPose(handle, out pose);
        }

        /// <summary>读冷体型；drop-tail-cold 与 resize-no-version 负控在此注入指定缺口。</summary>
        public bool TryGetCold(EntityHandle handle, out ColdShapeRow row)
        {
            if (fault == "stale-handle-alias" && Inject && alias.TryGetValue(handle, out EntityHandle redirected))
            {
                handle = redirected;
            }
            if (Inject && fault == "drop-tail-cold" && hasDroppedTail && handle == droppedTail)
            {
                row = default;
                return false;
            }
            bool ok = live.TryGetCold(handle, out row);
            if (ok && Inject && fault == "resize-no-version" && droppedCold.TryGetValue(handle, out ColdShapeRow frozen))
            {
                row = new ColdShapeRow(handle, row.Shape, frozen.ShapeVersion);
            }
            return ok;
        }

        /// <summary>登记变尺寸前的旧冷版本，供 resize-no-version 负控固定返回旧版本。</summary>
        public void MarkColdBaseline(EntityHandle handle)
        {
            if (live.TryGetCold(handle, out ColdShapeRow prior))
            {
                droppedCold[handle] = prior;
            }
        }
    }

    /// <summary>A02 / F05 独立功能预言机：固定外部真值、边界与可撤负控，不调用产品自测。</summary>
    internal static class Program
    {
        private static readonly WorldSession world = new WorldSession(701, 11);
        private static readonly ShapeConfig smallBox = new ShapeConfig(ShapeKind.Box, default, new Position(1, 2, 1), 0, 0);
        private static readonly ShapeConfig largeBox = new ShapeConfig(ShapeKind.Box, new Position(0.5, 0, 0), new Position(4, 2, 4), 0, 0);
        private static readonly ShapeConfig sphere = new ShapeConfig(ShapeKind.Sphere, default, default, 2, 0);
        private static readonly ShapeConfig capsule = new ShapeConfig(ShapeKind.Capsule, default, default, 1, 2);
        private static readonly ShapeConfig[] shapePool = { smallBox, sphere, capsule, largeBox };

        private static int checks;
        private static int errors;

        private static void Check<T>(string id, T expected, T actual)
        {
            bool ok = EqualityComparer<T>.Default.Equals(expected, actual);
            checks++;
            if (!ok)
            {
                errors++;
            }
            Console.WriteLine(JsonSerializer.Serialize(new { kind = "assert", id, expected, actual, ok }));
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

        private static int HotIndex(Subject subject, EntityHandle handle)
        {
            return subject.TryGetHot(handle, out HotRow row) ? row.DenseIndex : -1;
        }

        private static EntityHandle HotAt(Subject subject, int denseIndex)
        {
            return subject.TryGetHotAt(denseIndex, out HotRow row) ? row.Handle : default;
        }

        private static ColdShapeRow ColdOf(Subject subject, EntityHandle handle)
        {
            return subject.TryGetCold(handle, out ColdShapeRow row) ? row : default;
        }

        private static RealPose PoseOf(Subject subject, EntityHandle handle)
        {
            return subject.TryReadPose(handle, out RealPose pose) ? pose : default;
        }

        private static void ConstructorAndShapeBoundaries()
        {
            PoseBook book = new PoseBook();
            Check("ctor.nullReader", true, Throws<ArgumentNullException>(() => new DynamicRowStore(world, null!)));
            Check("ctor.worldZero", true, Throws<ArgumentOutOfRangeException>(() => new DynamicRowStore(new WorldSession(0, 1), book)));
            Check("ctor.sessionZero", true, Throws<ArgumentOutOfRangeException>(() => new DynamicRowStore(new WorldSession(1, 0), book)));
            Check("ctor.negativeCapacity", true, Throws<ArgumentOutOfRangeException>(() => new DynamicRowStore(world, book, -1)));
            Check("ctor.zeroGeneration", true, Throws<ArgumentOutOfRangeException>(() => new DynamicRowStore(world, book, 1, 0)));

            Subject subject = new Subject(world, book, "none", 0);
            Check("initial.count", 0, subject.Count);
            Check("initial.coldReads", 0L, subject.ColdShapeReads);
            Check("initial.poseReads", 0, book.Reads);
            Check("shape.reject.nan", default(EntityHandle), subject.Create(1, smallBox with { Size = new Position(double.NaN, 1, 1) }));
            Check("shape.reject.infinity", default(EntityHandle), subject.Create(2, sphere with { Radius = double.PositiveInfinity }));
            Check("shape.reject.negativeBox", default(EntityHandle), subject.Create(3, smallBox with { Size = new Position(-1, 1, 1) }));
            Check("shape.reject.negativeSphere", default(EntityHandle), subject.Create(4, sphere with { Radius = -0.5 }));
            Check("shape.reject.capsuleHeight", default(EntityHandle), subject.Create(5, capsule with { Height = 1 }));
            Check("shape.reject.unknownKind", default(EntityHandle), subject.Create(6, new ShapeConfig((ShapeKind)99, default, default, 0, 0)));
            Check("shape.reject.noMutation", 0, subject.Count);
            Check("shape.reject.noReads", 0L, subject.ColdShapeReads + book.Reads);
        }

        private static void FixedLifecycle(string fault, out PoseBook book, out Subject subject,
            out EntityHandle a, out EntityHandle b, out EntityHandle c, out EntityHandle d)
        {
            book = new PoseBook();
            subject = new Subject(world, book, fault, 0);
            subject.Inject = false;
            a = subject.Create(101, smallBox);
            b = subject.Create(102, sphere);
            c = subject.Create(103, capsule);
            d = subject.Create(104, largeBox);
            Check("create.distinct", true, a != default && b != default && c != default && d != default &&
                a != b && a != c && a != d && b != c && b != d && c != d);
            Check("create.count", 4, subject.Count);
            Check("create.owner", world, a.Owner);
            Check("create.generationPositive", true, a.Generation > 0 && b.Generation > 0 && c.Generation > 0 && d.Generation > 0);
            Check("create.id.a", a, subject.FindById(101));
            Check("create.id.b", b, subject.FindById(102));
            Check("create.id.c", c, subject.FindById(103));
            Check("create.id.d", d, subject.FindById(104));
            Check("create.id.absent", default(EntityHandle), subject.FindById(999));
            Check("create.duplicateId", default(EntityHandle), subject.Create(101, smallBox));
            Check("create.duplicateId.count", 4, subject.Count);
            Check("create.duplicateId.intact", a, subject.FindById(101));

            Check("initial.dense0", a, HotAt(subject, 0));
            Check("initial.dense1", b, HotAt(subject, 1));
            Check("initial.dense2", c, HotAt(subject, 2));
            Check("initial.dense3", d, HotAt(subject, 3));
            Check("initial.reverse0", 0, HotIndex(subject, a));
            Check("initial.reverse1", 1, HotIndex(subject, b));
            Check("initial.reverse2", 2, HotIndex(subject, c));
            Check("initial.reverse3", 3, HotIndex(subject, d));
            Check("initial.endSentinel", false, subject.TryGetHotAt(4, out _));
            Check("initial.negativeIndex", false, subject.TryGetHotAt(-1, out _));
            Check("initial.hotNoCold", 0L, subject.ColdShapeReads);
            Check("initial.hotNoPose", 0, book.Reads);

            book.Set(a, new Position(1, 0, 2), 7, 1);
            book.Set(b, new Position(-3, 1, 4), 8, 1);
            book.Set(c, new Position(7, 2, -5), 9, 1);
            book.Set(d, new Position(12, 3, -9), 10, 1);
            int poseMark = book.Reads;
            subject.Inject = fault == "pose-mirror";
            Check("pose.authoritative.a", book.Peek(a, out RealPose pa) ? pa : default, PoseOf(subject, a));
            Check("pose.authoritative.b", book.Peek(b, out RealPose pb) ? pb : default, PoseOf(subject, b));
            Check("pose.authoritative.c", book.Peek(c, out RealPose pc) ? pc : default, PoseOf(subject, c));
            Check("pose.authoritative.d", book.Peek(d, out RealPose pd) ? pd : default, PoseOf(subject, d));
            Check("pose.readsExact", poseMark + 4, book.Reads);
            Check("pose.noCold", 0L, subject.ColdShapeReads);

            book.Move(b, new Position(-4, 2, 6), 12);
            subject.Inject = fault == "pose-mirror";
            Check("authoritative.liveUpdate", book.Peek(b, out RealPose moved) ? moved : default, PoseOf(subject, b));
            subject.Inject = false;
            Check("authoritative.noCold", 0L, subject.ColdShapeReads);
            Check("authoritative.hotStable", 1, HotIndex(subject, b));

            PoseBook emptyBook = new PoseBook();
            Subject missingPose = new Subject(world, emptyBook, fault, 1);
            EntityHandle orphan = missingPose.Create(777, smallBox);
            Check("pose.missingRejected", false, missingPose.TryReadPose(orphan, out RealPose none) || none != default);
            Check("pose.missingNoCold", 0L, missingPose.ColdShapeReads);

            PoseBook foreignBook = new PoseBook(true);
            Subject foreignPose = new Subject(world, foreignBook, fault, 1);
            EntityHandle mislabeled = foreignPose.Create(778, smallBox);
            Check("pose.foreignOwnerRejected", false, foreignPose.TryReadPose(mislabeled, out _));

            string[] hotProperties = typeof(HotRow).GetProperties(BindingFlags.Public | BindingFlags.Instance)
                .Select(property => property.Name).OrderBy(name => name).ToArray();
            Check("structure.hotRowShape", "DenseIndex,Handle", string.Join(",", hotProperties));
            bool hasCoordinateField = typeof(HotRow).GetFields(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance)
                .Any(field => field.FieldType == typeof(Position) || field.FieldType == typeof(RealPose)) ||
                typeof(ColdShapeRow).GetFields(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance)
                .Any(field => field.FieldType == typeof(Position) || field.FieldType == typeof(RealPose));
            Check("structure.noCoordinateCopy", false, hasCoordinateField);
        }

        private static void MiddleRemovalAndTailFill(string fault, Subject subject, PoseBook book,
            EntityHandle a, EntityHandle b, EntityHandle c, EntityHandle d)
        {
            long coldMark = subject.ColdShapeReads;
            subject.Inject = fault == "forget-tail-remap" || fault == "drop-tail-cold" || fault == "dense-hole";
            Check("middle.remove.status", WriteStatus.Queued, subject.Remove(b));
            Check("middle.remove.count", 3, subject.Count);
            subject.ClearHole();
            subject.Inject = false;
            Check("middle.remove.deadHot", false, subject.TryGetHot(b, out _));
            Check("middle.remove.deadCold", false, subject.TryGetCold(b, out _));
            Check("middle.remove.deadPose", false, subject.TryReadPose(b, out _));
            Check("middle.remove.deadId", default(EntityHandle), subject.FindById(102));
            Check("middle.remove.deadRemove", WriteStatus.InvalidHandle, subject.Remove(b));
            Check("middle.remove.deadSetShape", WriteStatus.InvalidHandle, subject.SetShape(b, largeBox));
            Check("middle.remove.otherIds", true, subject.FindById(101) == a && subject.FindById(103) == c && subject.FindById(104) == d);
            Check("middle.remove.headUnchanged", 0, HotIndex(subject, a));
            Check("middle.remove.headRow", a, HotAt(subject, 0));
            Check("middle.remove.nonTailUnchanged", 2, HotIndex(subject, c));
            Check("middle.remove.nonTailRow", c, HotAt(subject, 2));

            subject.Inject = fault == "forget-tail-remap";
            Check("tail.remap.handle", 1, HotIndex(subject, d));
            subject.Inject = false;
            Check("tail.remap.reverse", d, HotAt(subject, 1));
            Check("tail.remap.oldSlotCleared", false, subject.TryGetHotAt(3, out _));
            Check("tail.remap.coldReadsUnchanged", coldMark, subject.ColdShapeReads);
            Check("tail.remap.pose", book.Peek(d, out RealPose cp) ? cp : default, PoseOf(subject, d));
            Check("tail.remap.poseNoCold", coldMark, subject.ColdShapeReads);

            subject.Inject = fault == "drop-tail-cold";
            Check("tail.remap.cold", new ColdShapeRow(d, largeBox, 1), ColdOf(subject, d));
            subject.Inject = false;
            Check("tail.remap.coldReadsAfter", coldMark + 1, subject.ColdShapeReads);

            Check("head.remove.status", WriteStatus.Queued, subject.Remove(a));
            Check("head.remove.count", 2, subject.Count);
            Check("head.remove.movedToZero", c, HotAt(subject, 0));
            Check("head.remove.movedIndex", 0, HotIndex(subject, c));
            Check("head.remove.otherIndex", 1, HotIndex(subject, d));
            Check("head.remove.coldIntact", new ColdShapeRow(c, capsule, 1), ColdOf(subject, c));
            Check("head.remove.dead", default(EntityHandle), subject.FindById(101));

            Check("tail.remove.status", WriteStatus.Queued, subject.Remove(d));
            Check("tail.remove.count", 1, subject.Count);
            Check("tail.remove.survivor", c, HotAt(subject, 0));
            Check("tail.remove.survivorCold", new ColdShapeRow(c, capsule, 1), ColdOf(subject, c));
            Check("tail.remove.survivorPose", book.Peek(c, out RealPose still) ? still : default, PoseOf(subject, c));

            Check("last.remove.status", WriteStatus.Queued, subject.Remove(c));
            Check("last.remove.count", 0, subject.Count);
            Check("last.remove.empty", false, subject.TryGetHotAt(0, out _));
            Check("last.remove.deadCold", false, subject.TryGetCold(c, out _));
            Check("last.remove.deadId", default(EntityHandle), subject.FindById(103));
        }

        private static void VerifyDense(Subject subject, List<EntityHandle> order,
            Dictionary<EntityHandle, long> ids, Dictionary<EntityHandle, ColdShapeRow> cold,
            PoseBook book, string label)
        {
            Check(label + ".count", order.Count, subject.Count);
            long coldBefore = subject.ColdShapeReads;
            for (int i = 0; i < order.Count; i++)
            {
                EntityHandle handle = order[i];
                Check(label + ".at." + i, new HotRow(handle, i), HotAtDense(subject, i));
                Check(label + ".reverse." + i, i, HotIndex(subject, handle));
                Check(label + ".id." + i, handle, subject.FindById(ids[handle]));
                Check(label + ".cold." + i, cold[handle], ColdOf(subject, handle));
                Check(label + ".pose." + i, book.Peek(handle, out RealPose pose) ? pose : default, PoseOf(subject, handle));
            }
            Check(label + ".endSentinel", false, subject.TryGetHotAt(order.Count, out _));
            Check(label + ".coldReadsExact", order.Count, subject.ColdShapeReads - coldBefore);
        }

        private static HotRow HotAtDense(Subject subject, int denseIndex)
        {
            return subject.TryGetHotAt(denseIndex, out HotRow row) ? row : default;
        }

        /// <summary>连续 churn 的紧凑全量核对：逐行顺序、反向定位、业务 ID、冷配置、权威姿态与冷读计数。</summary>
        private static void VerifyCompact(Subject subject, List<EntityHandle> order,
            Dictionary<EntityHandle, long> ids, Dictionary<EntityHandle, ColdShapeRow> cold,
            PoseBook book, string label)
        {
            Check(label + ".count", order.Count, subject.Count);
            long coldBefore = subject.ColdShapeReads;
            List<string> expectedOrder = new List<string>();
            List<string> actualOrder = new List<string>();
            List<string> expectedCold = new List<string>();
            List<string> actualCold = new List<string>();
            List<string> expectedPose = new List<string>();
            List<string> actualPose = new List<string>();
            bool reverse = true;
            bool identity = true;
            for (int i = 0; i < order.Count; i++)
            {
                EntityHandle handle = order[i];
                expectedOrder.Add(handle.ToString());
                actualOrder.Add(HotAtDense(subject, i).Handle.ToString());
                reverse &= HotIndex(subject, handle) == i;
                identity &= subject.FindById(ids[handle]) == handle;
                expectedCold.Add(cold[handle].ToString());
                actualCold.Add(ColdOf(subject, handle).ToString());
                expectedPose.Add(book.Peek(handle, out RealPose want) ? want.ToString() : "missing");
                actualPose.Add(PoseOf(subject, handle).ToString());
            }
            Check(label + ".denseOrder", string.Join("|", expectedOrder), string.Join("|", actualOrder));
            Check(label + ".reverse", true, reverse);
            Check(label + ".identity", true, identity);
            Check(label + ".coldRows", string.Join("|", expectedCold), string.Join("|", actualCold));
            Check(label + ".poses", string.Join("|", expectedPose), string.Join("|", actualPose));
            Check(label + ".endSentinel", false, subject.TryGetHotAt(order.Count, out _));
            Check(label + ".coldReadsExact", order.Count, subject.ColdShapeReads - coldBefore);
        }

        private static void ContinuousCreateAndChurn()
        {
            PoseBook book = new PoseBook();
            Subject subject = new Subject(world, book, "none", 1);
            List<EntityHandle> order = new List<EntityHandle>();
            Dictionary<EntityHandle, long> ids = new Dictionary<EntityHandle, long>();
            Dictionary<EntityHandle, ColdShapeRow> cold = new Dictionary<EntityHandle, ColdShapeRow>();
            long nextId = 20000;

            for (int i = 0; i < 48; i++)
            {
                long id = nextId++;
                ShapeConfig shape = shapePool[i % shapePool.Length];
                EntityHandle handle = subject.Create(id, shape);
                Check("growth.create." + i, true, handle != default);
                book.Set(handle, new Position(i * 0.5, i % 4, -i * 0.25), 1, 1);
                order.Add(handle);
                ids.Add(handle, id);
                cold.Add(handle, new ColdShapeRow(handle, shape, 1));
            }
            VerifyDense(subject, order, ids, cold, book, "growth");

            int[] removePattern = { 0, 1, 2, 0, 1, 2 };
            for (int step = 0; step < removePattern.Length; step++)
            {
                int mode = removePattern[step];
                int index = mode == 0 ? 0 : mode == 1 ? order.Count / 2 : order.Count - 1;
                EntityHandle victim = order[index];
                Check("pattern.remove." + step, WriteStatus.Queued, subject.Remove(victim));
                book.Forget(victim);
                int last = order.Count - 1;
                order[index] = order[last];
                order.RemoveAt(last);
                ids.Remove(victim);
                cold.Remove(victim);
                Check("pattern.dead." + step, false, subject.TryGetHot(victim, out _) ||
                    subject.TryGetCold(victim, out _) || subject.TryReadPose(victim, out _));
                VerifyDense(subject, order, ids, cold, book, "pattern" + step);
            }

            Random random = new Random(715041);
            List<EntityHandle> stale = new List<EntityHandle>();
            for (int step = 0; step < 80; step++)
            {
                int action = random.Next(10);
                if (order.Count == 0 || action < 5)
                {
                    long id = nextId++;
                    ShapeConfig shape = shapePool[random.Next(shapePool.Length)];
                    EntityHandle handle = subject.Create(id, shape);
                    Check("churn.create." + step, true, handle != default);
                    book.Set(handle, new Position(id % 97, step % 5, -id % 89), 1, 1);
                    order.Add(handle);
                    ids.Add(handle, id);
                    cold.Add(handle, new ColdShapeRow(handle, shape, 1));
                }
                else if (action < 8)
                {
                    int index = random.Next(order.Count);
                    EntityHandle victim = order[index];
                    Check("churn.remove." + step, WriteStatus.Queued, subject.Remove(victim));
                    book.Forget(victim);
                    int last = order.Count - 1;
                    order[index] = order[last];
                    order.RemoveAt(last);
                    ids.Remove(victim);
                    cold.Remove(victim);
                    stale.Add(victim);
                    bool dead = !subject.TryGetHot(victim, out _) && !subject.TryGetCold(victim, out _) &&
                        !subject.TryReadPose(victim, out _) && subject.Remove(victim) == WriteStatus.InvalidHandle &&
                        subject.SetShape(victim, smallBox) == WriteStatus.InvalidHandle;
                    Check("churn.stale." + step, true, dead);
                }
                else
                {
                    int index = random.Next(order.Count);
                    EntityHandle target = order[index];
                    ColdShapeRow prior = cold[target];
                    ShapeConfig nextShape = shapePool[random.Next(shapePool.Length)];
                    Check("churn.resize." + step, WriteStatus.Queued, subject.SetShape(target, nextShape));
                    long version = nextShape == prior.Shape ? prior.ShapeVersion : prior.ShapeVersion + 1;
                    cold[target] = new ColdShapeRow(target, nextShape, version);
                }
                VerifyCompact(subject, order, ids, cold, book, "churn" + step);
                if (stale.Count > 2 && step % 9 == 0)
                {
                    EntityHandle old = stale[random.Next(stale.Count)];
                    Check("churn.oldProbe." + step, false, subject.TryGetHot(old, out _) || subject.TryGetCold(old, out _));
                }
            }

            EntityHandle appended = subject.Create(99001, largeBox);
            Check("append.valid", true, appended != default);
            book.Set(appended, new Position(990, 0, 0), 1, 1);
            order.Add(appended);
            ids.Add(appended, 99001);
            cold.Add(appended, new ColdShapeRow(appended, largeBox, 1));
            VerifyDense(subject, order, ids, cold, book, "append");
        }

        private static void ResizeAndOldHandle(string fault)
        {
            PoseBook book = new PoseBook();
            Subject subject = new Subject(world, book, fault, 2, 3);
            subject.Inject = false;
            EntityHandle old = subject.Create(501, smallBox);
            Check("resize.create", true, old != default && old.Generation == 1);
            book.Set(old, new Position(3, 0, 4), 5, 1);
            subject.MarkColdBaseline(old);
            long coldMark = subject.ColdShapeReads;
            Check("resize.baselineNoMutation", 0, HotIndex(subject, old));
            Check("resize.accept", WriteStatus.Queued, subject.SetShape(old, largeBox));
            Check("resize.noColdRead", coldMark, subject.ColdShapeReads);
            subject.Inject = fault == "resize-no-version";
            Check("resize.version", 2L, ColdOf(subject, old).ShapeVersion);
            subject.Inject = false;
            Check("resize.shape", largeBox, ColdOf(subject, old).Shape);
            Check("resize.sameShape", WriteStatus.Queued, subject.SetShape(old, largeBox));
            Check("resize.sameShapeVersion", 2L, ColdOf(subject, old).ShapeVersion);
            Check("resize.invalidShape", WriteStatus.InvalidInput, subject.SetShape(old, capsule with { Height = 1 }));
            Check("resize.invalidNoVersionChange", 2L, ColdOf(subject, old).ShapeVersion);
            Check("resize.hotStable", 0, HotIndex(subject, old));
            Check("resize.poseStable", book.Peek(old, out RealPose fixedPose) ? fixedPose : default, PoseOf(subject, old));

            Check("rebirth.remove", WriteStatus.Queued, subject.Remove(old));
            EntityHandle reborn = subject.Create(501, sphere);
            Check("rebirth.fresh", true, reborn != default && reborn != old && reborn.Generation > old.Generation);
            Check("rebirth.id", reborn, subject.FindById(501));
            Check("rebirth.cold", new ColdShapeRow(reborn, sphere, 1), ColdOf(subject, reborn));
            book.Set(reborn, new Position(8, 0, 8), 1, 1);
            Check("rebirth.pose", book.Peek(reborn, out RealPose freshPose) ? freshPose : default, PoseOf(subject, reborn));

            subject.Inject = fault == "stale-handle-alias";
            bool oldHot = subject.TryGetHot(old, out _);
            bool oldCold = subject.TryGetCold(old, out _);
            bool oldPose = subject.TryReadPose(old, out _);
            WriteStatus oldSet = subject.SetShape(old, largeBox);
            WriteStatus oldRemove = subject.Remove(old);
            Check("oldHandle.reject", false, oldHot || oldCold || oldPose ||
                oldSet != WriteStatus.InvalidHandle || oldRemove != WriteStatus.InvalidHandle);
            subject.Inject = false;
            Check("oldHandle.noNewMutation", new ColdShapeRow(reborn, sphere, 1), ColdOf(subject, reborn));
            Check("oldHandle.noNewRemoval", 1, subject.Count);

            EntityHandle forged = reborn with { Generation = reborn.Generation + 100 };
            EntityHandle wrongWorld = reborn with { Owner = new WorldSession(999, reborn.Owner.SessionId) };
            EntityHandle wrongSession = reborn with { Owner = new WorldSession(reborn.Owner.WorldId, 888) };
            Check("scope.forged", false, subject.TryGetHot(forged, out _) || subject.SetShape(forged, largeBox) != WriteStatus.InvalidHandle);
            Check("scope.world", false, subject.TryGetHot(wrongWorld, out _) || subject.Remove(wrongWorld) != WriteStatus.InvalidHandle);
            Check("scope.session", false, subject.TryGetHot(wrongSession, out _) || subject.Remove(wrongSession) != WriteStatus.InvalidHandle);
            Check("scope.default", false, subject.TryGetHot(default, out _) || subject.TryGetCold(default, out _) ||
                subject.TryReadPose(default, out _) || subject.Remove(default) != WriteStatus.InvalidHandle);

            PoseBook retiredBook = new PoseBook();
            Subject retired = new Subject(world, retiredBook, fault, 1, 1);
            retired.Inject = false;
            EntityHandle first = retired.Create(77, smallBox);
            Check("retire.first", true, first != default && first.Generation == 1);
            Check("retire.remove", WriteStatus.Queued, retired.Remove(first));
            EntityHandle newer = retired.Create(77, sphere);
            Check("retire.noAlias", true, newer != default && newer != first && newer.Slot != first.Slot);
            Check("retire.oldRejected", false, retired.TryGetHot(first, out _) || retired.Remove(first) != WriteStatus.InvalidHandle);
            Check("retire.newIntact", 0, HotIndex(retired, newer));
        }

        private static void ColdHotIsolation(string fault)
        {
            PoseBook book = new PoseBook();
            Subject subject = new Subject(world, book, fault, 1);
            subject.Inject = false;
            EntityHandle e1 = subject.Create(901, smallBox);
            EntityHandle e2 = subject.Create(902, sphere);
            book.Set(e1, new Position(1, 0, 1), 1, 1);
            book.Set(e2, new Position(2, 0, 2), 1, 1);
            long coldMark = subject.ColdShapeReads;
            Check("isolation.setupNoCold", coldMark, subject.ColdShapeReads);
            Check("isolation.hotByHandle", true, subject.TryGetHot(e1, out _));
            Check("isolation.hotByIndex", true, subject.TryGetHotAt(0, out _));
            Check("isolation.idLookup", e2, subject.FindById(902));
            Check("isolation.poseLookup", book.Peek(e1, out RealPose p1) ? p1 : default, PoseOf(subject, e1));
            Check("isolation.setShape", WriteStatus.Queued, subject.SetShape(e1, largeBox));
            Check("isolation.remove", WriteStatus.Queued, subject.Remove(e2));
            Check("isolation.create", true, subject.Create(903, capsule) != default);
            Check("isolation.hotNoCold", coldMark, subject.ColdShapeReads);

            subject.Inject = fault == "hot-reads-cold";
            Check("isolation.hotByHandle", true, subject.TryGetHot(e1, out _));
            subject.Inject = false;
            Check("isolation.afterHotRead", coldMark, subject.ColdShapeReads);
            Check("isolation.explicitCold", true, subject.TryGetCold(e1, out _));
            Check("isolation.coldCountedOnce", coldMark + 1, subject.ColdShapeReads);
            Check("isolation.failedCold", false, subject.TryGetCold(default, out _));
            Check("isolation.failedColdNoCount", coldMark + 1, subject.ColdShapeReads);
        }

        public static int Main(string[] args)
        {
            if (args.Length > 1)
            {
                return 64;
            }
            string fault = args.Length == 0 ? "none" : args[0];
            string[] known = { "none", "forget-tail-remap", "drop-tail-cold", "dense-hole",
                "pose-mirror", "hot-reads-cold", "resize-no-version", "stale-handle-alias" };
            if (!known.Contains(fault))
            {
                return 64;
            }

            ConstructorAndShapeBoundaries();
            FixedLifecycle(fault, out PoseBook book, out Subject subject,
                out EntityHandle a, out EntityHandle b, out EntityHandle c, out EntityHandle d);
            MiddleRemovalAndTailFill(fault, subject, book, a, b, c, d);
            ContinuousCreateAndChurn();
            ResizeAndOldHandle(fault);
            ColdHotIsolation(fault);

            Console.WriteLine(JsonSerializer.Serialize(new { kind = "result", suite = "A02", fault, checks, errors }));
            return errors == 0 ? 0 : 3;
        }
    }
}
