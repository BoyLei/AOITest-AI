using System;
using System.Collections.Generic;
using System.Reflection;
using System.Text.Json;
using System.Threading.Tasks;
using WorldSpatial.V1.Contracts;
using WorldSpatial.V1.Presentation;

namespace Independent.A17
{
    /// <summary>测试侧宿主假件：只记录已发布 G、版本与反向订阅请求，不实现任何 AOI 算法。</summary>
    internal sealed class FakeHostPublisher
    {
        private readonly List<int> coveredCells = new();
        private readonly HashSet<int> serverSubscriptions = new();
        private readonly Dictionary<ObserverHandle, long> lastObservedVersions = new();

        public event NetZoneBatch? Changed;

        public long PublishedVersion { get; private set; }

        public long SpatialVersion { get; private set; }

        public int RegistrationRequests { get; private set; }

        public int ReverseSubscriptionAttempts { get; private set; }

        public IReadOnlyList<int> CoveredCells => coveredCells;

        public int ServerSubscriptionCount => serverSubscriptions.Count;

        public void SetCoveredCells(params int[] cells)
        {
            coveredCells.Clear();
            coveredCells.AddRange(cells);
        }

        public void Publish(ObserverHandle observer, long version, ZoneChange[] changes)
        {
            if (lastObservedVersions.TryGetValue(observer, out long last) && version <= last)
            {
                return;
            }

            lastObservedVersions[observer] = version;
            if (version > PublishedVersion)
            {
                PublishedVersion = version;
                SpatialVersion++;
            }

            Changed?.Invoke(observer, version, changes);
        }

        public void ForceNotify(ObserverHandle observer, long version, ZoneChange[] changes)
        {
            Changed?.Invoke(observer, version, changes);
        }

        public void ReverseSubscribe()
        {
            ReverseSubscriptionAttempts++;
            RegistrationRequests++;
            serverSubscriptions.Add(1);
        }

        public void WriteBackG(params int[] cells)
        {
            coveredCells.Clear();
            coveredCells.AddRange(cells);
            SpatialVersion++;
        }
    }

    /// <summary>无 GameObject 的独立审计消费者；按到达顺序保存只读事件副本，不持有任何宿主引用。</summary>
    internal sealed class AuditConsumer : IZoneTransitionConsumer
    {
        private readonly List<ZoneTransition> transitions = new();

        public int Count => transitions.Count;

        public IReadOnlyList<ZoneTransition> Transitions => transitions;

        public void OnZoneChanged(ZoneTransition transition)
        {
            transitions.Add(transition);
        }
    }

    /// <summary>模拟异步资源加载失败与隐藏的表现端；只声明表现结果，不获得回写 G 或订阅的合法通道。</summary>
    internal sealed class FailingResourceConsumer : IZoneTransitionConsumer
    {
        private readonly TaskCompletionSource<bool> load = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly string fault;
        private readonly FakeHostPublisher host;
        private bool faultInjected;

        public FailingResourceConsumer(string fault, FakeHostPublisher host)
        {
            this.fault = fault;
            this.host = host;
            _ = load.Task.ContinueWith(
                task =>
                {
                    bool ignored = task.IsFaulted;
                },
                TaskScheduler.Default);
        }

        public int Received { get; private set; }

        public bool Hidden { get; private set; }

        public bool LoadFailed { get; private set; }

        public void OnZoneChanged(ZoneTransition transition)
        {
            Received++;
            if (!faultInjected)
            {
                load.TrySetException(new InvalidOperationException("simulated async resource failure"));
                LoadFailed = load.Task.IsFaulted;
                Hidden = true;
                faultInjected = true;
                if (fault == "write-back-g")
                {
                    host.WriteBackG(0, 1, 2);
                }
                if (fault == "reverse-subscribe")
                {
                    host.ReverseSubscribe();
                }
            }
        }
    }

    /// <summary>把 NetZoneBatch 委托直接桥接到无副作用记录端，用于关闭表现适配后的回退路径。</summary>
    internal sealed class FallbackBridge
    {
        private readonly ZoneTransitionRecorder recorder;

        public FallbackBridge(ZoneTransitionRecorder recorder)
        {
            this.recorder = recorder;
        }

        public void OnBatch(ObserverHandle observer, long version, ReadOnlySpan<ZoneChange> changes)
        {
            for (int i = 0; i < changes.Length; i++)
            {
                ZoneChange change = changes[i];
                if (change.Old != change.New)
                {
                    recorder.OnZoneChanged(new ZoneTransition(observer, change.Entity, change.Old, change.New, version));
                }
            }
        }
    }

    /// <summary>在真实产品边界之前注入可撤故障，验证断言具备检出缺陷的灵敏度；不修改产品源码。</summary>
    internal sealed class Subject
    {
        private readonly ZonePresentationBoundary boundary;
        private readonly string fault;
        private readonly Dictionary<ObserverHandle, long> lastVersions = new();

        public Subject(IZoneTransitionConsumer consumer, string fault)
        {
            this.fault = fault;
            boundary = new ZonePresentationBoundary(consumer);
        }

        public void OnZoneBatch(ObserverHandle observer, long version, ReadOnlySpan<ZoneChange> changes)
        {
            if (fault == "ignore-observer-watermark" && observer == ReferenceOracle.ObserverB)
            {
                return;
            }

            ObserverHandle targetObserver = observer;
            long targetVersion = version;
            if (fault == "ignore-validation")
            {
                targetObserver = IsValidObserver(observer) ? observer : ReferenceOracle.ObserverA;
                targetVersion = version < 0 ? 0 : version;
            }
            else if (fault == "ignore-idempotence" && lastVersions.TryGetValue(observer, out long seen) && version <= seen)
            {
                targetVersion = seen + 1000000L + version + 1L;
            }

            if (fault == "ignore-observer-watermark" || fault == "ignore-idempotence")
            {
                lastVersions[observer] = Math.Max(lastVersions.TryGetValue(observer, out long old) ? old : -1L, version);
            }

            ZoneChange[] items = new ZoneChange[changes.Length];
            for (int i = 0; i < changes.Length; i++)
            {
                items[i] = changes[i];
            }

            if (fault == "ignore-validation")
            {
                for (int i = 0; i < items.Length; i++)
                {
                    ZoneChange change = items[i];
                    EntityHandle entity = IsValidEntity(change.Entity) && change.Entity.Owner == targetObserver.Owner
                        ? change.Entity : ReferenceOracle.Boss;
                    Zone oldZone = IsKnownZone(change.Old) ? change.Old : Zone.Hidden;
                    Zone newZone = IsKnownZone(change.New) ? change.New : Zone.Visible;
                    items[i] = new ZoneChange(entity, oldZone, newZone);
                }
            }
            else if (fault == "stale-generation")
            {
                for (int i = 0; i < items.Length; i++)
                {
                    ZoneChange change = items[i];
                    items[i] = new ZoneChange(change.Entity with { Generation = change.Entity.Generation + 1 }, change.Old, change.New);
                }
            }
            else if (fault == "emit-equal")
            {
                for (int i = 0; i < items.Length; i++)
                {
                    ZoneChange change = items[i];
                    if (change.Old == change.New)
                    {
                        items[i] = new ZoneChange(change.Entity, Zone.Hidden, Zone.Visible);
                    }
                }
            }
            else if (fault == "drop-event")
            {
                for (int i = 0; i < items.Length; i++)
                {
                    if (items[i].Old != items[i].New)
                    {
                        ZoneChange[] reduced = new ZoneChange[items.Length - 1];
                        Array.Copy(items, 0, reduced, 0, i);
                        Array.Copy(items, i + 1, reduced, i, items.Length - i - 1);
                        items = reduced;
                        break;
                    }
                }
            }
            else if (fault == "swap-zone")
            {
                for (int i = 0; i < items.Length; i++)
                {
                    ZoneChange change = items[i];
                    items[i] = new ZoneChange(change.Entity, change.New, change.Old);
                }
            }

            if (fault == "partial-delivery")
            {
                int validCount = 0;
                while (validCount < items.Length && IsValidEntity(items[validCount].Entity)
                    && items[validCount].Entity.Owner == targetObserver.Owner
                    && IsKnownZone(items[validCount].Old) && IsKnownZone(items[validCount].New))
                {
                    validCount++;
                }
                if (validCount > 0 && validCount < items.Length)
                {
                    ZoneChange[] prefix = new ZoneChange[validCount];
                    Array.Copy(items, prefix, validCount);
                    boundary.OnZoneBatch(targetObserver, targetVersion, prefix);
                }
            }

            boundary.OnZoneBatch(targetObserver, targetVersion, items);
        }

        private static bool IsValidObserver(ObserverHandle observer)
        {
            return observer != default && observer.Owner.WorldId > 0 && observer.Owner.SessionId > 0
                && observer.Slot >= 0 && observer.Generation > 0;
        }

        private static bool IsValidEntity(EntityHandle entity)
        {
            return entity != default && entity.Owner.WorldId > 0 && entity.Owner.SessionId > 0
                && entity.Slot >= 0 && entity.Generation > 0;
        }

        private static bool IsKnownZone(Zone zone)
        {
            return zone == Zone.NotFound || zone == Zone.Hidden || zone == Zone.Preload || zone == Zone.Visible;
        }
    }

    /// <summary>观察执行席 A17 独立验收：锁定 O01 真值、幂等、校验原子性、借用寿命、单向性与负控灵敏度。</summary>
    internal static class Program
    {
        private static int checks;
        private static int errors;
        private static string fault = "none";
        private static readonly List<string> failures = new();
        private static ZoneTransition[] abStreamA = Array.Empty<ZoneTransition>();
        private static ZoneTransition[] abStreamB = Array.Empty<ZoneTransition>();
        private static readonly Dictionary<string, string> negativeExpectations = new()
        {
            { "drop-event", "O01.AB.goldenStream.count" },
            { "swap-zone", "O01.AB.goldenStream.item0" },
            { "emit-equal", "noOp.batch" },
            { "ignore-idempotence", "idempotent.replay" },
            { "ignore-validation", "invalid.crossWorld" },
            { "partial-delivery", "invalid.noPartial" },
            { "write-back-g", "sink.noGWriteBack" },
            { "reverse-subscribe", "sink.noReverseSubscription" },
            { "stale-generation", "generation.distinct.item0" },
            { "ignore-observer-watermark", "watermark.observerIsolated" }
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

        private static void Sequence(string id, IReadOnlyList<ZoneTransition> actual, ZoneTransition[] expected)
        {
            Eq(id + ".count", expected.Length, actual.Count);
            int shared = Math.Min(expected.Length, actual.Count);
            for (int i = 0; i < shared; i++)
            {
                Eq(id + ".item" + i, expected[i], actual[i]);
            }
        }

        private static ZoneTransition At(ZoneTransitionRecorder source, int index)
        {
            return index >= 0 && index < source.Count ? source.Transitions[index] : default;
        }

        private static List<ZoneTransition> Filter(IReadOnlyList<ZoneTransition> source, ObserverHandle observer)
        {
            List<ZoneTransition> result = new();
            for (int i = 0; i < source.Count; i++)
            {
                if (source[i].Observer == observer)
                {
                    result.Add(source[i]);
                }
            }

            return result;
        }

        private static ZoneChange[] NetBatch(
            ReferenceOracle.Step step,
            ObserverHandle observer,
            int[] visibleCells,
            int[] preloadCells,
            ref Zone prior,
            out int changeCount)
        {
            Zone next = ReferenceOracle.Classify(step.CoveredCells, visibleCells, preloadCells);
            changeCount = next == prior ? 0 : 1;
            ZoneChange[] changes = changeCount == 0
                ? Array.Empty<ZoneChange>()
                : new[] { new ZoneChange(ReferenceOracle.Boss, prior, next) };
            prior = next;
            return changes;
        }

        private static void OracleTruth()
        {
            Zone priorA = ReferenceOracle.Classify(ReferenceOracle.Steps[0].CoveredCells, ReferenceOracle.VisibleA, ReferenceOracle.PreloadA);
            Zone priorB = ReferenceOracle.Classify(ReferenceOracle.Steps[0].CoveredCells, ReferenceOracle.VisibleB, ReferenceOracle.PreloadB);
            List<ZoneTransition> computed = new();
            for (int i = 1; i < ReferenceOracle.Steps.Length; i++)
            {
                ReferenceOracle.Step step = ReferenceOracle.Steps[i];
                bool changedA = ReferenceOracle.TryNetChange(ReferenceOracle.ObserverA, ReferenceOracle.VisibleA,
                    ReferenceOracle.PreloadA, priorA, step.CoveredCells, step.Version, out ZoneChange changeA);
                priorA = ReferenceOracle.Classify(step.CoveredCells, ReferenceOracle.VisibleA, ReferenceOracle.PreloadA);
                if (changedA)
                {
                    computed.Add(new ZoneTransition(changeA.Entity.Owner == ReferenceOracle.World ? ReferenceOracle.ObserverA : ReferenceOracle.ObserverA,
                        changeA.Entity, changeA.Old, changeA.New, step.Version));
                }

                bool changedB = ReferenceOracle.TryNetChange(ReferenceOracle.ObserverB, ReferenceOracle.VisibleB,
                    ReferenceOracle.PreloadB, priorB, step.CoveredCells, step.Version, out ZoneChange changeB);
                priorB = ReferenceOracle.Classify(step.CoveredCells, ReferenceOracle.VisibleB, ReferenceOracle.PreloadB);
                if (changedB)
                {
                    computed.Add(new ZoneTransition(ReferenceOracle.ObserverB, changeB.Entity, changeB.Old, changeB.New, step.Version));
                }
            }

            Eq("oracle.goldenCount", 9, ReferenceOracle.Golden.Length);
            Sequence("oracle.reproducesGolden", computed, ReferenceOracle.ExpectedTransitions());
        }

        private static void O01NetStream(bool swapObservers, string tag)
        {
            FakeHostPublisher host = new();
            ZoneTransitionRecorder recorder = new();
            AuditConsumer audit = new();
            Subject subject = new(recorder, fault);
            host.Changed += subject.OnZoneBatch;

            Zone priorA = ReferenceOracle.Classify(ReferenceOracle.Steps[0].CoveredCells, ReferenceOracle.VisibleA, ReferenceOracle.PreloadA);
            Zone priorB = ReferenceOracle.Classify(ReferenceOracle.Steps[0].CoveredCells, ReferenceOracle.VisibleB, ReferenceOracle.PreloadB);
            int expectedEvents = 0;
            int expectedNoOpSteps = 0;

            for (int i = 1; i < ReferenceOracle.Steps.Length; i++)
            {
                ReferenceOracle.Step step = ReferenceOracle.Steps[i];
                host.SetCoveredCells(step.CoveredCells);
                ObserverHandle[] order = swapObservers
                    ? new[] { ReferenceOracle.ObserverB, ReferenceOracle.ObserverA }
                    : new[] { ReferenceOracle.ObserverA, ReferenceOracle.ObserverB };
                int stepEvents = 0;
                for (int k = 0; k < order.Length; k++)
                {
                    ObserverHandle observer = order[k];
                    ZoneChange[] changes = observer == ReferenceOracle.ObserverA
                        ? NetBatch(step, observer, ReferenceOracle.VisibleA, ReferenceOracle.PreloadA, ref priorA, out int countA)
                        : NetBatch(step, observer, ReferenceOracle.VisibleB, ReferenceOracle.PreloadB, ref priorB, out int countB);
                    stepEvents += changes.Length;
                    int before = recorder.Count;
                    host.Publish(observer, step.Version, changes);
                    Eq(tag + ".step" + i + "." + (observer == ReferenceOracle.ObserverA ? "A" : "B") + ".delta",
                        changes.Length, recorder.Count - before);
                }

                expectedEvents += stepEvents;
                if (stepEvents == 0)
                {
                    expectedNoOpSteps++;
                }
            }

            Eq(tag + ".stepCount", ReferenceOracle.Steps.Length - 1, (int)host.SpatialVersion);
            Eq(tag + ".publishedVersion", ReferenceOracle.Steps[^1].Version, host.PublishedVersion);
            Eq(tag + ".noOpSteps", 2, expectedNoOpSteps);
            Eq(tag + ".totalEvents", ReferenceOracle.Golden.Length, expectedEvents);
            if (!swapObservers)
            {
                Sequence(tag + ".goldenStream", recorder.Transitions, ReferenceOracle.ExpectedTransitions());
            }
            else
            {
                Eq(tag + ".perVersionPairAt12", 2, CountAtVersion(recorder.Transitions, 12));
                Eq(tag + ".perVersionPairAt16", 2, CountAtVersion(recorder.Transitions, 16));
                Eq(tag + ".perVersionPairAt18", 2, CountAtVersion(recorder.Transitions, 18));
            }

            Sequence(tag + ".auditStream", audit.Transitions, Array.Empty<ZoneTransition>());
            ZoneTransition[] actualA = Filter(recorder.Transitions, ReferenceOracle.ObserverA).ToArray();
            ZoneTransition[] actualB = Filter(recorder.Transitions, ReferenceOracle.ObserverB).ToArray();
            Sequence(tag + ".observerA", actualA, Filter(ReferenceOracle.ExpectedTransitions(), ReferenceOracle.ObserverA).ToArray());
            Sequence(tag + ".observerB", actualB, Filter(ReferenceOracle.ExpectedTransitions(), ReferenceOracle.ObserverB).ToArray());
            if (!swapObservers)
            {
                abStreamA = actualA;
                abStreamB = actualB;
            }
            else
            {
                Sequence(tag + ".orderInvariantA", actualA, abStreamA);
                Sequence(tag + ".orderInvariantB", actualB, abStreamB);
            }
        }

        private static int CountAtVersion(IReadOnlyList<ZoneTransition> source, long version)
        {
            int count = 0;
            for (int i = 0; i < source.Count; i++)
            {
                if (source[i].Version == version)
                {
                    count++;
                }
            }

            return count;
        }

        private static void NoOpAndMultiEntityBatch()
        {
            FakeHostPublisher host = new();
            ZoneTransitionRecorder recorder = new();
            Subject subject = new(recorder, fault);
            host.Changed += subject.OnZoneBatch;
            EntityHandle first = new(ReferenceOracle.World, 5, 2);
            EntityHandle second = new(ReferenceOracle.World, 6, 3);
            ZoneChange[] batch =
            {
                new ZoneChange(first, Zone.Hidden, Zone.Hidden),
                new ZoneChange(first, Zone.Hidden, Zone.Preload),
                new ZoneChange(second, Zone.Visible, Zone.NotFound)
            };
            host.Publish(ReferenceOracle.ObserverA, 7, batch);
            Eq("noOp.batch", 2, recorder.Count);
            Eq("noOp.firstCopied", Zone.Preload, recorder.Count > 0 ? recorder.Transitions[0].NewZone : Zone.NotFound);
            Eq("noOp.secondCopied", Zone.NotFound, recorder.Count > 1 ? recorder.Transitions[1].NewZone : Zone.NotFound);

            host.Publish(ReferenceOracle.ObserverA, 7, batch);
            Eq("noOp.duplicateIgnored", 2, recorder.Count);
        }

        private static void IdempotenceAndWatermark()
        {
            ZoneTransitionRecorder recorder = new();
            Subject subject = new(recorder, fault);
            ZoneChange[] first = { new ZoneChange(ReferenceOracle.Boss, Zone.Hidden, Zone.Visible) };
            subject.OnZoneBatch(ReferenceOracle.ObserverA, 0, first);
            Eq("idempotent.versionZero", 1, recorder.Count);
            subject.OnZoneBatch(ReferenceOracle.ObserverA, 0, new[] { new ZoneChange(ReferenceOracle.Boss, Zone.Visible, Zone.NotFound) });
            Eq("idempotent.sameVersionPayload", 1, recorder.Count);

            subject.OnZoneBatch(ReferenceOracle.ObserverA, 2, new[] { new ZoneChange(ReferenceOracle.Boss, Zone.Visible, Zone.Preload) });
            subject.OnZoneBatch(ReferenceOracle.ObserverA, 1, new[] { new ZoneChange(ReferenceOracle.Boss, Zone.Preload, Zone.Hidden) });
            Eq("idempotent.olderVersion", 2, recorder.Count);
            Eq("idempotent.versionJump", 2L, At(recorder, 1).Version);

            subject.OnZoneBatch(ReferenceOracle.ObserverA, 3, Array.Empty<ZoneChange>());
            subject.OnZoneBatch(ReferenceOracle.ObserverA, 2, first);
            Eq("idempotent.emptyAdvances", 2, recorder.Count);
            subject.OnZoneBatch(ReferenceOracle.ObserverA, 4, new[] { new ZoneChange(ReferenceOracle.Boss, Zone.Preload, Zone.Hidden) });
            Eq("idempotent.afterEmpty", 3, recorder.Count);
            Eq("idempotent.afterEmptyVersion", 4L, At(recorder, 2).Version);

            subject.OnZoneBatch(ReferenceOracle.ObserverB, 0, new[] { new ZoneChange(ReferenceOracle.Boss, Zone.Hidden, Zone.Preload) });
            Eq("watermark.observerIsolated", 4, recorder.Count);
            Eq("watermark.observerIsolatedWho", ReferenceOracle.ObserverB, At(recorder, 3).Observer);

            ObserverHandle regenerated = new(ReferenceOracle.World, ReferenceOracle.ObserverA.Slot, ReferenceOracle.ObserverA.Generation + 1);
            subject.OnZoneBatch(regenerated, 1, new[] { new ZoneChange(ReferenceOracle.Boss, Zone.Hidden, Zone.Visible) });
            Eq("watermark.generationIsolated", 5, recorder.Count);
            Eq("watermark.generationIsolatedWho", regenerated, At(recorder, 4).Observer);

            WorldSession foreignWorld = new(41, 9);
            ObserverHandle foreignObserver = new(foreignWorld, ReferenceOracle.ObserverA.Slot, 1);
            EntityHandle foreignEntity = new(foreignWorld, ReferenceOracle.Boss.Slot, 1);
            subject.OnZoneBatch(foreignObserver, 0, new[] { new ZoneChange(foreignEntity, Zone.Hidden, Zone.Preload) });
            Eq("watermark.worldIsolated", 6, recorder.Count);
            Eq("watermark.worldIsolatedWho", foreignObserver, At(recorder, 5).Observer);

            ZoneTransition[] golden = ReferenceOracle.ExpectedTransitions();
            for (int i = 0; i < golden.Length; i++)
            {
                ZoneTransition item = golden[i];
                subject.OnZoneBatch(item.Observer, item.Version,
                    new[] { new ZoneChange(item.Entity, item.OldZone, item.NewZone) });
            }

            int countBeforeReplay = recorder.Count;
            subject.OnZoneBatch(ReferenceOracle.ObserverA, golden[^2].Version,
                new[] { new ZoneChange(ReferenceOracle.Boss, Zone.NotFound, Zone.Visible) });
            subject.OnZoneBatch(ReferenceOracle.ObserverB, golden[^1].Version,
                new[] { new ZoneChange(ReferenceOracle.Boss, Zone.NotFound, Zone.Visible) });
            Eq("idempotent.replay", countBeforeReplay, recorder.Count);
        }

        private static void ValidationAndAtomicity()
        {
            ExpectThrows<ArgumentNullException>("invalid.nullConsumer", () => new ZonePresentationBoundary(null!));
            ZoneTransitionRecorder recorder = new();
            Subject subject = new(recorder, fault);
            WorldSession foreign = new(77, 8);
            EntityHandle foreignEntity = new(foreign, ReferenceOracle.Boss.Slot, ReferenceOracle.Boss.Generation);
            ZoneChange[] crossWorld =
            {
                new ZoneChange(ReferenceOracle.Boss, Zone.Hidden, Zone.Visible),
                new ZoneChange(foreignEntity, Zone.Hidden, Zone.Visible)
            };

            bool threw = false;
            try
            {
                subject.OnZoneBatch(ReferenceOracle.ObserverA, 1, crossWorld);
            }
            catch (ArgumentException)
            {
                threw = true;
            }

            Eq("invalid.crossWorld", true, threw);
            Eq("invalid.noPartial", 0, recorder.Count);
            subject.OnZoneBatch(ReferenceOracle.ObserverA, 1, new[] { new ZoneChange(ReferenceOracle.Boss, Zone.Hidden, Zone.Visible) });
            Eq("invalid.watermarkUntouched", 1, recorder.Count);

            ExpectThrows<ArgumentException>("invalid.defaultObserver",
                () => subject.OnZoneBatch(default(ObserverHandle), 2, Array.Empty<ZoneChange>()));
            ExpectThrows<ArgumentException>("invalid.zeroWorld",
                () => subject.OnZoneBatch(new ObserverHandle(new WorldSession(0, 5), 0, 1), 2, Array.Empty<ZoneChange>()));
            ExpectThrows<ArgumentException>("invalid.zeroSession",
                () => subject.OnZoneBatch(new ObserverHandle(new WorldSession(5, 0), 0, 1), 2, Array.Empty<ZoneChange>()));
            ExpectThrows<ArgumentException>("invalid.negativeSlot",
                () => subject.OnZoneBatch(new ObserverHandle(ReferenceOracle.World, -1, 1), 2, Array.Empty<ZoneChange>()));
            ExpectThrows<ArgumentException>("invalid.zeroGeneration",
                () => subject.OnZoneBatch(new ObserverHandle(ReferenceOracle.World, 0, 0), 2, Array.Empty<ZoneChange>()));
            ExpectThrows<ArgumentOutOfRangeException>("invalid.negativeVersion",
                () => subject.OnZoneBatch(ReferenceOracle.ObserverA, -1, Array.Empty<ZoneChange>()));
            ExpectThrows<ArgumentException>("invalid.defaultEntity",
                () => subject.OnZoneBatch(ReferenceOracle.ObserverA, 3, new[] { new ZoneChange(default(EntityHandle), Zone.Hidden, Zone.Visible) }));
            ExpectThrows<ArgumentException>("invalid.unknownZone",
                () => subject.OnZoneBatch(ReferenceOracle.ObserverA, 3, new[] { new ZoneChange(ReferenceOracle.Boss, Zone.Hidden, (Zone)99) }));
            Eq("invalid.noDelivery", 1, recorder.Count);
        }

        private static void BorrowedBufferAndGenerations()
        {
            ZoneTransitionRecorder recorder = new();
            Subject subject = new(recorder, fault);
            EntityHandle entity = new(ReferenceOracle.World, 9, 2);
            ZoneChange[] buffer = { new ZoneChange(entity, Zone.Hidden, Zone.Preload) };
            subject.OnZoneBatch(ReferenceOracle.ObserverB, 5, buffer);
            buffer[0] = new ZoneChange(ReferenceOracle.Boss, Zone.Visible, Zone.NotFound);
            Eq("borrowed.independent", 1, recorder.Count);
            Eq("borrowed.entity", entity, At(recorder, 0).Entity);
            Eq("borrowed.newZone", Zone.Preload, At(recorder, 0).NewZone);
            ZoneTransition copied = At(recorder, 0);
            ZoneTransition altered = copied with { NewZone = Zone.Hidden };
            Eq("borrowed.valueType", Zone.Preload, At(recorder, 0).NewZone);
            Eq("borrowed.changedCopy", Zone.Hidden, altered.NewZone);

            ZoneTransitionRecorder generationRecorder = new();
            Subject generationSubject = new(generationRecorder, fault);
            EntityHandle oldEntity = new(ReferenceOracle.World, 7, 1);
            EntityHandle newEntity = new(ReferenceOracle.World, 7, 2);
            ObserverHandle observer = new(ReferenceOracle.World, 2, 1);
            generationSubject.OnZoneBatch(observer, 1, new[] { new ZoneChange(oldEntity, Zone.Visible, Zone.NotFound) });
            generationSubject.OnZoneBatch(observer, 2, new[] { new ZoneChange(newEntity, Zone.Hidden, Zone.Preload) });
            Sequence("generation.distinct", generationRecorder.Transitions, new[]
            {
                new ZoneTransition(observer, oldEntity, Zone.Visible, Zone.NotFound, 1),
                new ZoneTransition(observer, newEntity, Zone.Hidden, Zone.Preload, 2)
            });
        }

        private static void SinkNoWriteBack()
        {
            FakeHostPublisher host = new();
            host.SetCoveredCells(2, 3);
            FailingResourceConsumer sink = new(fault, host);
            Subject subject = new(sink, fault);
            host.Changed += subject.OnZoneBatch;

            long spatialBefore = host.SpatialVersion;
            int[] gBefore = new int[host.CoveredCells.Count];
            for (int i = 0; i < gBefore.Length; i++)
            {
                gBefore[i] = host.CoveredCells[i];
            }

            host.Publish(ReferenceOracle.ObserverA, 3, new[] { new ZoneChange(ReferenceOracle.Boss, Zone.Hidden, Zone.Visible) });
            Eq("sink.received", 1, sink.Received);
            Eq("sink.asyncFailureObserved", true, sink.LoadFailed);
            Eq("sink.hidden", true, sink.Hidden);
            Eq("sink.noGWriteBack", string.Join(",", gBefore), string.Join(",", host.CoveredCells));
            Eq("sink.noVersionWriteBack", 3L, host.PublishedVersion);
            Eq("sink.noSpatialWriteBack", spatialBefore + 1, host.SpatialVersion);
            Eq("sink.noReverseSubscription", 0, host.ReverseSubscriptionAttempts + host.RegistrationRequests + host.ServerSubscriptionCount);

            host.Publish(ReferenceOracle.ObserverA, 4, new[] { new ZoneChange(ReferenceOracle.Boss, Zone.Visible, Zone.Preload) });
            host.ForceNotify(ReferenceOracle.ObserverA, 4, new[] { new ZoneChange(ReferenceOracle.Boss, Zone.Preload, Zone.Hidden) });
            Eq("sink.streamContinues", 2, sink.Received);
            Eq("sink.duplicateIdempotent", 2, sink.Received);
            Eq("sink.finalVersion", 4L, host.PublishedVersion);
            Eq("sink.finalSpatial", spatialBefore + 2, host.SpatialVersion);
            Eq("sink.finalNoReverseSubscription", 0, host.ReverseSubscriptionAttempts + host.RegistrationRequests + host.ServerSubscriptionCount);
        }

        private static void FallbackAndIsolation()
        {
            FakeHostPublisher host = new();
            host.SetCoveredCells(1, 2);
            ZoneTransitionRecorder recorder = new();
            FallbackBridge bridge = new(recorder);
            host.Changed += bridge.OnBatch;
            long spatialBefore = host.SpatialVersion;
            ZoneChange[] changes = { new ZoneChange(ReferenceOracle.Boss, Zone.Hidden, Zone.Visible) };
            host.Publish(ReferenceOracle.ObserverA, 9, changes);
            host.Publish(ReferenceOracle.ObserverA, 9, changes);
            Eq("fallback.sideEffectFreeStream", 1, recorder.Count);
            Eq("fallback.version", 9L, recorder.Count > 0 ? recorder.Transitions[0].Version : -1L);
            Eq("fallback.noSpatialMutation", spatialBefore + 1, host.SpatialVersion);
            Eq("fallback.noReverseSubscription", 0, host.ReverseSubscriptionAttempts + host.RegistrationRequests);

            Assembly product = typeof(ZonePresentationBoundary).Assembly;
            string[] forbidden = { "UnityEngine", "UnityEditor", "Addressables", "GameObject" };
            bool cleanReferences = true;
            foreach (AssemblyName reference in product.GetReferencedAssemblies())
            {
                foreach (string token in forbidden)
                {
                    if (reference.Name != null && reference.Name.Contains(token, StringComparison.OrdinalIgnoreCase))
                    {
                        cleanReferences = false;
                    }
                }
            }

            Eq("boundary.noUnityReference", true, cleanReferences);
            Type[] exported = product.GetExportedTypes();
            Eq("boundary.exportedTypeCount", 4, exported.Length);
            int staticFields = 0;
            foreach (Type type in exported)
            {
                staticFields += type.GetFields(BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic).Length;
            }

            Eq("boundary.noGlobalStaticState", 0, staticFields);
        }

        public static int Main(string[] args)
        {
            fault = args.Length > 0 ? args[0] : "none";
            bool known = fault == "none" || negativeExpectations.ContainsKey(fault);
            Eq("harness.knownFault", true, known);
            if (!known)
            {
                Console.WriteLine(JsonSerializer.Serialize(new { kind = "result", suite = "A17", fault, checks, errors }));
                return 64;
            }

            OracleTruth();
            O01NetStream(false, "O01.AB");
            O01NetStream(true, "O01.BA");
            NoOpAndMultiEntityBatch();
            IdempotenceAndWatermark();
            ValidationAndAtomicity();
            BorrowedBufferAndGenerations();
            SinkNoWriteBack();
            FallbackAndIsolation();

            if (fault != "none")
            {
                string expectedRed = negativeExpectations[fault];
                Eq("negativeControl." + fault + ".triggered", true, failures.Contains(expectedRed));
            }

            Console.WriteLine(JsonSerializer.Serialize(new { kind = "result", suite = "A17", fault, checks, errors }));
            return errors == 0 ? 0 : 3;
        }
    }
}
