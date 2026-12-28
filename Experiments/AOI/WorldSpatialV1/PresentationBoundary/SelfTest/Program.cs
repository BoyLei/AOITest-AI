using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using WorldSpatial.V1.Contracts;
using WorldSpatial.V1.Presentation;

/// <summary>作者的 A17 区带事件到表现边界自测；不替代独立测试、真实资源或 Unity 验收。</summary>
internal static class Program
{
    private static int checks;
    private static readonly WorldSession world = new(21, 5);
    private static readonly ObserverHandle observerA = new(world, 0, 1);
    private static readonly ObserverHandle observerB = new(world, 1, 1);
    private static readonly EntityHandle boss = new(world, 3, 4);
    private static readonly EntityHandle other = new(world, 4, 7);

    /// <summary>按可见与预载格集合独立重算观察者区带与期望转换的自测参考。</summary>
    private sealed class ReferenceObserver
    {
        private readonly ObserverHandle handle;
        private readonly HashSet<int> visible;
        private readonly HashSet<int> preload;
        private Zone current;

        public ReferenceObserver(ObserverHandle handle, int[] visibleCells, int[] preloadCells, int[] initialCells)
        {
            this.handle = handle;
            visible = new HashSet<int>(visibleCells);
            preload = new HashSet<int>(preloadCells);
            current = Classify(initialCells);
        }

        public ObserverHandle Handle => handle;

        public List<ZoneTransition> Expected { get; } = new();

        public void Apply(EntityHandle entity, int[] covered, long version)
        {
            Zone next = Classify(covered);
            if (next == current)
            {
                return;
            }
            Expected.Add(new ZoneTransition(handle, entity, current, next, version));
            current = next;
        }

        private Zone Classify(int[] covered)
        {
            bool buffer = false;
            foreach (int cell in covered)
            {
                if (visible.Contains(cell))
                {
                    return Zone.Visible;
                }
                if (preload.Contains(cell))
                {
                    buffer = true;
                }
            }
            return buffer ? Zone.Preload : Zone.Hidden;
        }
    }

    /// <summary>模拟宿主发布事件与反向订阅计数的自测替身；不依赖真实世界。</summary>
    private sealed class FakeWorldPublisher
    {
        public event NetZoneBatch? Changed;

        public long PublishedVersion { get; private set; }

        public long SpatialVersion { get; private set; }

        public int RegistrationRequests { get; private set; }

        public int ReverseSubscriptionAttempts { get; private set; }

        public void Publish(ObserverHandle observer, long version, ZoneChange[] changes)
        {
            if (version > PublishedVersion)
            {
                PublishedVersion = version;
                SpatialVersion++;
            }
            Changed?.Invoke(observer, version, changes);
        }

        public void ReverseSubscribe()
        {
            ReverseSubscriptionAttempts++;
            RegistrationRequests++;
        }
    }

    /// <summary>模拟异步资源失败与隐藏的表现消费者；用于验证不反写空间状态。</summary>
    private sealed class FailingResourceConsumer : IZoneTransitionConsumer
    {
        public TaskCompletionSource<bool> Load { get; } = new();

        public int Received { get; private set; }

        public bool Hidden { get; private set; }

        public bool LoadFailed { get; private set; }

        public void OnZoneChanged(ZoneTransition transition)
        {
            Received++;
            if (!LoadFailed)
            {
                Load.TrySetException(new InvalidOperationException("simulated resource failure"));
                LoadFailed = Load.Task.IsFaulted;
            }
            Hidden = true;
        }
    }

    private static void Expect(bool condition, string label)
    {
        if (!condition)
        {
            throw new InvalidOperationException(label);
        }
        checks++;
    }

    private static void ExpectThrows<TException>(Action action, string label)
        where TException : Exception
    {
        try
        {
            action();
        }
        catch (TException)
        {
            checks++;
            return;
        }
        throw new InvalidOperationException("missing exception: " + label);
    }

    private static void ExpectEvents(ZoneTransitionRecorder recorder, params ZoneTransition[] expected)
    {
        Expect(recorder.Count == expected.Length, "recorded count " + recorder.Count + " expected " + expected.Length);
        for (int i = 0; i < expected.Length; i++)
        {
            Expect(recorder.Transitions[i] == expected[i], "recorded event " + i);
        }
    }

    private static void ExpectList(List<ZoneTransition> actual, List<ZoneTransition> expected, string label)
    {
        Expect(actual.Count == expected.Count, label + " count");
        for (int i = 0; i < expected.Count; i++)
        {
            Expect(actual[i] == expected[i], label + " item " + i);
        }
    }

    private static List<ZoneTransition> Filter(ZoneTransitionRecorder recorder, ObserverHandle observer)
    {
        List<ZoneTransition> result = new();
        foreach (ZoneTransition transition in recorder.Transitions)
        {
            if (transition.Observer == observer)
            {
                result.Add(transition);
            }
        }
        return result;
    }

    private static void ApplyStep(ZonePresentationBoundary boundary, ReferenceObserver[] observers, int[] covered, long version)
    {
        foreach (ReferenceObserver observer in observers)
        {
            int prior = observer.Expected.Count;
            observer.Apply(boss, covered, version);
            if (observer.Expected.Count == prior)
            {
                continue;
            }
            ZoneTransition transition = observer.Expected[^1];
            boundary.OnZoneBatch(observer.Handle, version,
                new[] { new ZoneChange(boss, transition.OldZone, transition.NewZone) });
        }
    }

    private static void O01Stream(bool swapObservers)
    {
        int[] initial = { 1, 2 };
        int[] middle = { 2, 3 };
        int[] final = { 3, 4 };
        ReferenceObserver a = new(observerA, new[] { 1, 2 }, new[] { 3 }, initial);
        ReferenceObserver b = new(observerB, new[] { 4 }, new[] { 2 }, initial);
        ReferenceObserver[] observers = swapObservers ? new[] { b, a } : new[] { a, b };
        ZoneTransitionRecorder recorder = new();
        ZonePresentationBoundary boundary = new(recorder);
        ApplyStep(boundary, observers, middle, 1);
        ApplyStep(boundary, observers, final, 2);
        Expect(a.Expected.Count == 1 && b.Expected.Count == 1, "O01 reference transitions");
        Expect(a.Expected[0] == new ZoneTransition(observerA, boss, Zone.Visible, Zone.Preload, 2), "O01 A Visible->Preload");
        Expect(b.Expected[0] == new ZoneTransition(observerB, boss, Zone.Preload, Zone.Visible, 2), "O01 B Preload->Visible");
        ExpectList(Filter(recorder, observerA), a.Expected, "O01 recorded A");
        ExpectList(Filter(recorder, observerB), b.Expected, "O01 recorded B");
        Expect(recorder.Count == 2, "O01 total net stream");
    }

    private static void ForwardingAndNoOp()
    {
        ZoneTransitionRecorder recorder = new();
        ZonePresentationBoundary boundary = new(recorder);
        EntityHandle first = new(world, 5, 2);
        EntityHandle second = new(world, 6, 3);
        ZoneChange[] batch =
        {
            new ZoneChange(first, Zone.Hidden, Zone.Hidden),
            new ZoneChange(first, Zone.Hidden, Zone.Preload),
            new ZoneChange(second, Zone.Visible, Zone.NotFound)
        };
        boundary.OnZoneBatch(observerA, 7, batch);
        ExpectEvents(recorder,
            new ZoneTransition(observerA, first, Zone.Hidden, Zone.Preload, 7),
            new ZoneTransition(observerA, second, Zone.Visible, Zone.NotFound, 7));
    }

    private static void IdempotenceAndIsolation()
    {
        ZoneTransitionRecorder recorder = new();
        ZonePresentationBoundary boundary = new(recorder);
        ZoneChange[] first = { new ZoneChange(boss, Zone.Hidden, Zone.Visible) };
        boundary.OnZoneBatch(observerA, 0, first);
        ExpectEvents(recorder, new ZoneTransition(observerA, boss, Zone.Hidden, Zone.Visible, 0));
        boundary.OnZoneBatch(observerA, 0, first);
        boundary.OnZoneBatch(observerA, 0, new[] { new ZoneChange(boss, Zone.Hidden, Zone.Preload) });
        Expect(recorder.Count == 1, "duplicate version ignored regardless payload");
        boundary.OnZoneBatch(observerA, 2, new[] { new ZoneChange(boss, Zone.Visible, Zone.Preload) });
        boundary.OnZoneBatch(observerA, 1, new[] { new ZoneChange(boss, Zone.Preload, Zone.Hidden) });
        Expect(recorder.Count == 2, "older version ignored after newer");
        boundary.OnZoneBatch(observerA, 3, Array.Empty<ZoneChange>());
        boundary.OnZoneBatch(observerA, 2, first);
        boundary.OnZoneBatch(observerA, 4, new[] { new ZoneChange(boss, Zone.Preload, Zone.Hidden) });
        Expect(recorder.Count == 3 && recorder.Transitions[2].Version == 4, "empty higher version advances watermark");
        boundary.OnZoneBatch(observerB, 0, new[] { new ZoneChange(other, Zone.Hidden, Zone.Preload) });
        Expect(recorder.Count == 4 && recorder.Transitions[3].Observer == observerB, "observer watermark independent");
        ObserverHandle regenerated = new(world, observerA.Slot, observerA.Generation + 1);
        EntityHandle regeneratedEntity = new(world, boss.Slot, boss.Generation + 1);
        boundary.OnZoneBatch(regenerated, 1, new[] { new ZoneChange(regeneratedEntity, Zone.Hidden, Zone.Visible) });
        Expect(recorder.Count == 5 && recorder.Transitions[4].Observer == regenerated, "observer generation independent");
        WorldSession foreign = new(22, 6);
        ObserverHandle foreignObserver = new(foreign, observerA.Slot, 1);
        EntityHandle foreignEntity = new(foreign, boss.Slot, 1);
        boundary.OnZoneBatch(foreignObserver, 0, new[] { new ZoneChange(foreignEntity, Zone.Hidden, Zone.Preload) });
        Expect(recorder.Count == 6 && recorder.Transitions[5].Observer == foreignObserver, "world/session isolated");
    }

    private static void InvalidInputs()
    {
        ExpectThrows<ArgumentNullException>(() => new ZonePresentationBoundary(null!), "null consumer");
        ZoneTransitionRecorder recorder = new();
        ZonePresentationBoundary boundary = new(recorder);
        WorldSession foreign = new(22, 6);
        EntityHandle foreignEntity = new(foreign, boss.Slot, boss.Generation);
        ExpectThrows<ArgumentException>(() => boundary.OnZoneBatch(observerA, 1, new[]
        {
            new ZoneChange(boss, Zone.Hidden, Zone.Visible),
            new ZoneChange(foreignEntity, Zone.Hidden, Zone.Visible)
        }), "cross-world entity rejects whole batch");
        Expect(recorder.Count == 0, "invalid batch has no partial delivery");
        boundary.OnZoneBatch(observerA, 1, new[] { new ZoneChange(boss, Zone.Hidden, Zone.Visible) });
        Expect(recorder.Count == 1, "rejected batch leaves watermark unrecorded");
        ExpectThrows<ArgumentException>(() => boundary.OnZoneBatch(default(ObserverHandle), 2, Array.Empty<ZoneChange>()), "default observer");
        ObserverHandle invalidWorld = new(new WorldSession(0, 5), 0, 1);
        ExpectThrows<ArgumentException>(() => boundary.OnZoneBatch(invalidWorld, 0, Array.Empty<ZoneChange>()), "invalid observer owner");
        ExpectThrows<ArgumentOutOfRangeException>(() => boundary.OnZoneBatch(observerA, -1, Array.Empty<ZoneChange>()), "negative version");
        ExpectThrows<ArgumentException>(() => boundary.OnZoneBatch(observerA, 2,
            new[] { new ZoneChange(default(EntityHandle), Zone.Hidden, Zone.Visible) }), "default entity");
        ExpectThrows<ArgumentException>(() => boundary.OnZoneBatch(observerA, 2,
            new[] { new ZoneChange(boss, Zone.Hidden, (Zone)99) }), "unknown zone");
        Expect(recorder.Count == 1, "rejected batches never deliver");
    }

    private static void BorrowedBufferCopy()
    {
        ZoneTransitionRecorder recorder = new();
        ZonePresentationBoundary boundary = new(recorder);
        EntityHandle entity = new(world, 9, 2);
        ZoneChange[] buffer = { new ZoneChange(entity, Zone.Hidden, Zone.Preload) };
        boundary.OnZoneBatch(observerB, 5, buffer);
        buffer[0] = new ZoneChange(other, Zone.Visible, Zone.Hidden);
        ExpectEvents(recorder, new ZoneTransition(observerB, entity, Zone.Hidden, Zone.Preload, 5));
        Expect(recorder.Transitions[0].Entity == entity && recorder.Transitions[0].NewZone == Zone.Preload,
            "retained copy independent of caller buffer");
    }

    private static void StaleGenerationsStayDistinct()
    {
        ZoneTransitionRecorder recorder = new();
        ZonePresentationBoundary boundary = new(recorder);
        EntityHandle oldEntity = new(world, 7, 1);
        EntityHandle newEntity = new(world, 7, 2);
        ObserverHandle observer = new(world, 2, 1);
        boundary.OnZoneBatch(observer, 1, new[] { new ZoneChange(oldEntity, Zone.Visible, Zone.NotFound) });
        boundary.OnZoneBatch(observer, 2, new[] { new ZoneChange(newEntity, Zone.Hidden, Zone.Preload) });
        ExpectEvents(recorder,
            new ZoneTransition(observer, oldEntity, Zone.Visible, Zone.NotFound, 1),
            new ZoneTransition(observer, newEntity, Zone.Hidden, Zone.Preload, 2));
        Expect(recorder.Transitions[0].Entity.Generation == 1 && recorder.Transitions[1].Entity.Generation == 2,
            "old generation event not retargeted");
    }

    private static void OutcomeDoesNotWriteBack()
    {
        FakeWorldPublisher source = new();
        FailingResourceConsumer consumer = new();
        ZonePresentationBoundary boundary = new(consumer);
        source.Changed += boundary.OnZoneBatch;
        source.Publish(observerA, 3, new[] { new ZoneChange(boss, Zone.Hidden, Zone.Visible) });
        Expect(consumer.Received == 1 && consumer.LoadFailed && consumer.Hidden,
            "fake async load failure and hide handled only in presentation");
        Expect(source.SpatialVersion == 1 && source.PublishedVersion == 3,
            "presentation outcome cannot rewrite G or version");
        Expect(source.RegistrationRequests == 0 && source.ReverseSubscriptionAttempts == 0,
            "no reverse server subscription");
        source.Publish(observerA, 4, new[] { new ZoneChange(boss, Zone.Visible, Zone.Preload) });
        Expect(consumer.Received == 2, "stream continues after resource failure/hide");
        source.Publish(observerA, 4, new[] { new ZoneChange(boss, Zone.Preload, Zone.Hidden) });
        Expect(consumer.Received == 2, "duplicate publish still idempotent");
        Expect(source.SpatialVersion == 2 && source.PublishedVersion == 4, "only host publishes advance source state");
    }

    private static int Main()
    {
        try
        {
            O01Stream(false);
            O01Stream(true);
            ForwardingAndNoOp();
            IdempotenceAndIsolation();
            InvalidInputs();
            BorrowedBufferCopy();
            StaleGenerationsStayDistinct();
            OutcomeDoesNotWriteBack();
            Console.WriteLine($"A17 author self-test PASS ({checks} assertions): O01 net stream, idempotent replay, validation, borrowed copies, no resource/G back-write.");
            return 0;
        }
        catch (Exception error)
        {
            Console.Error.WriteLine($"A17 author self-test FAIL after {checks} assertions: {error}");
            return 1;
        }
    }
}
