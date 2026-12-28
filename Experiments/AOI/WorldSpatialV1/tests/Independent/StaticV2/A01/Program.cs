using System;
using System.Collections.Generic;
using WorldSpatial.V1.Contracts;
using WorldSpatial.V1.Presentation;
using WorldSpatial.V1.StaticIndex;

namespace WorldSpatial.StaticV2.Independent.A01
{
    /// <summary>独立真实 A17 消费者。测试不创建空间索引、不模拟 Tick 或水位。</summary>
    internal static class Program
    {
        private static int assertions;

        /// <summary>外部测试消费者，只保存接收的值副本。</summary>
        private sealed class Sink : IStaticZoneTransitionConsumer
        {
            public List<StaticZoneTransition> Received { get; } = new();

            public void OnZoneChanged(StaticZoneTransition transition)
            {
                Received.Add(transition);
            }
        }

        public static int Main()
        {
            try
            {
                var owner = new WorldSession(37, 92);
                var observer = new ObserverHandle(owner, 5, 18);
                var key = new StaticKey(owner, -13, 0, 64);
                var newEpoch = new StaticKey(owner, -13, 0, 65);
                var otherScene = new StaticKey(owner, 14, 0, 64);
                var otherLocal = new StaticKey(owner, -13, -9, 64);
                var sink = new Sink();
                var boundary = new StaticZonePresentationBoundary(sink);
                StaticZoneBatch listener = boundary.OnZoneBatch;

                var changes = new StaticZoneChange[]
                {
                    new StaticZoneChange(key, Zone.NotFound, Zone.Preload),
                    new StaticZoneChange(newEpoch, Zone.Hidden, Zone.Hidden),
                    new StaticZoneChange(newEpoch, Zone.Preload, Zone.Visible),
                    new StaticZoneChange(otherScene, Zone.Visible, Zone.Hidden),
                    new StaticZoneChange(otherLocal, Zone.Hidden, Zone.NotFound)
                };
                listener(observer, 103, changes);
                Check(sink.Received.Count == 4, "N-A01.FILTER");
                // Overwrite the entire caller buffer after delivery. The sink's records must survive.
                Array.Fill(changes, new StaticZoneChange(default, (Zone)88, (Zone)89));
                Verify(sink.Received[0], observer, key, Zone.NotFound, Zone.Preload, 103, "first");
                Verify(sink.Received[1], observer, newEpoch, Zone.Preload, Zone.Visible, 103, "new-epoch");
                Verify(sink.Received[2], observer, otherScene, Zone.Visible, Zone.Hidden, 103, "other-scene");
                Verify(sink.Received[3], observer, otherLocal, Zone.Hidden, Zone.NotFound, 103, "other-local");

                var otherOwner = new WorldSession(73, 29);
                var otherObserver = new ObserverHandle(otherOwner, 0, 79);
                var otherKey = new StaticKey(otherOwner, 0, LongLocal(), 1);
                listener(otherObserver, 0, new[] { new StaticZoneChange(otherKey, Zone.Hidden, Zone.Visible) });
                Verify(sink.Received[4], otherObserver, otherKey, Zone.Hidden, Zone.Visible, 0, "other-owner");
                // Distinct full observer identity and published version; no A02 ordering/watermark assumption.
                var nextObserver = new ObserverHandle(owner, 5, 19);
                listener(nextObserver, long.MaxValue, new[] { new StaticZoneChange(key, Zone.Visible, Zone.Preload) });
                Verify(sink.Received[5], nextObserver, key, Zone.Visible, Zone.Preload, long.MaxValue, "next-observer");

                Zone[] zones = { Zone.NotFound, Zone.Hidden, Zone.Preload, Zone.Visible };
                long version = 104;
                foreach (Zone oldZone in zones)
                {
                    foreach (Zone newZone in zones)
                    {
                        int before = sink.Received.Count;
                        listener(observer, version, new[] { new StaticZoneChange(key, oldZone, newZone) });
                        Check(sink.Received.Count == before + (oldZone == newZone ? 0 : 1), "pair.count");
                        if (oldZone != newZone)
                        {
                            Verify(sink.Received[before], observer, key, oldZone, newZone, version, "pair");
                        }

                        version++;
                    }
                }
                int oldCount = sink.Received.Count;
                listener(observer, 121, ReadOnlySpan<StaticZoneChange>.Empty);
                Check(sink.Received.Count == oldCount, "empty");

                var valid = new StaticZoneChange(key, Zone.Hidden, Zone.Preload);
                // A malformed second input must reject every item including a valid first item.
                RejectBatch(listener, sink, observer, valid,
                    new StaticZoneChange(default, Zone.Visible, Zone.Hidden), "N-A01.HALF_BATCH");
                RejectBatch(listener, sink, observer, valid,
                    new StaticZoneChange(new StaticKey(new WorldSession(38, 92), -13, 0, 64), Zone.Hidden, Zone.Hidden),
                    "invalid.world.same-zone");
                RejectBatch(listener, sink, observer, valid,
                    new StaticZoneChange(new StaticKey(new WorldSession(37, 93), -13, 0, 64), Zone.Visible, Zone.Hidden),
                    "invalid.session");
                RejectBatch(listener, sink, observer, valid,
                    new StaticZoneChange(new StaticKey(owner, -13, 0, 0), Zone.Preload, Zone.Visible), "invalid.zero-epoch");
                RejectBatch(listener, sink, observer, valid,
                    new StaticZoneChange(new StaticKey(owner, -13, 0, -1), Zone.Preload, Zone.Visible), "invalid.negative-epoch");
                RejectBatch(listener, sink, observer, valid,
                    new StaticZoneChange(key, (Zone)(-1), Zone.Hidden), "invalid.old-zone");
                RejectBatch(listener, sink, observer, valid,
                    new StaticZoneChange(key, Zone.Hidden, (Zone)99), "invalid.new-zone");
                RejectBatch(listener, sink, observer, valid,
                    new StaticZoneChange(key, (Zone)99, (Zone)99), "invalid.equal-zone");

                ObserverHandle[] invalidObservers =
                {
                    default,
                    new ObserverHandle(new WorldSession(0, 92), 5, 18),
                    new ObserverHandle(new WorldSession(37, 0), 5, 18),
                    new ObserverHandle(owner, -1, 18),
                    new ObserverHandle(owner, 5, 0),
                    new ObserverHandle(owner, 5, -1)
                };
                foreach (ObserverHandle invalid in invalidObservers)
                {
                    // Empty batch isolates observer validation from key validation.
                    Reject(() => listener(invalid, 122, ReadOnlySpan<StaticZoneChange>.Empty), sink,
                        "observer", "invalid.observer");
                }

                Reject(() => listener(observer, -1, new[] { valid }), sink, "version", "invalid.version");
                Reject(() => listener(observer, long.MinValue, ReadOnlySpan<StaticZoneChange>.Empty), sink,
                    "version", "invalid.empty-version");
                ExpectNullConsumer();

                var recorder = new StaticZoneTransitionRecorder();
                var recordingBoundary = new StaticZonePresentationBoundary(recorder);
                var borrowed = new[] { valid, new StaticZoneChange(newEpoch, Zone.Hidden, Zone.Visible) };
                recordingBoundary.OnZoneBatch(observer, 333, borrowed);
                Array.Clear(borrowed);
                Check(recorder.Count == 2 && recorder.Transitions.Count == 2, "recorder.count");
                Verify(recorder.Transitions[0], observer, key, Zone.Hidden, Zone.Preload, 333, "recorder.first");
                Verify(recorder.Transitions[1], observer, newEpoch, Zone.Hidden, Zone.Visible, 333, "recorder.second");
                if (recorder.Transitions is IList<StaticZoneTransition> list)
                {
                    Check(list.IsReadOnly, "recorder.readonly");
                    try
                    {
                        list[0] = default;
                        Check(false, "recorder.write.reject");
                    }
                    catch (NotSupportedException)
                    {
                        Check(true, "recorder.write.reject");
                    }
                }
                else
                {
                    Check(true, "recorder.readonly");
                    Check(true, "recorder.write.reject");
                }
                Verify(recorder.Transitions[0], observer, key, Zone.Hidden, Zone.Preload, 333, "recorder.unchanged");

                // Legacy dynamic signatures remain usable. Not testing mixed-stream watermark (A02).
                var dynamicRecorder = new ZoneTransitionRecorder();
                var dynamicBoundary = new ZonePresentationBoundary(dynamicRecorder);
                NetZoneBatch dynamicListener = dynamicBoundary.OnZoneBatch;
                var dynamicHandle = new EntityHandle(owner, 9, 27);
                dynamicListener(observer, 7, new[] { new ZoneChange(dynamicHandle, Zone.Hidden, Zone.Visible) });
                Check(dynamicRecorder.Count == 1, "legacy.dynamic.count");
                ZoneTransition dynamicValue = dynamicRecorder.Transitions[0];
                Check(dynamicValue.Entity == dynamicHandle && dynamicValue.Observer == observer &&
                    dynamicValue.Version == 7 && dynamicValue.OldZone == Zone.Hidden &&
                    dynamicValue.NewZone == Zone.Visible, "legacy.dynamic.fields");

                Console.WriteLine("ST-A01 PURE PASS assertions=" + assertions + "; worldInstances=0; providers=N/A");
                return 0;
            }
            catch (InvalidOperationException failure)
            {
                Console.Error.WriteLine("ST-A01 FAIL " + failure.Message);
                return failure.Message.StartsWith("N-A01.", StringComparison.Ordinal) ? 1 : 5;
            }
        }

        private static long LongLocal()
        {
            return long.MinValue + 19;
        }

        private static void Verify(StaticZoneTransition actual, ObserverHandle observer, StaticKey key,
            Zone oldZone, Zone newZone, long version, string label)
        {
            Check(actual.Observer.Owner.WorldId == observer.Owner.WorldId, label + ".observer.world");
            Check(actual.Observer.Owner.SessionId == observer.Owner.SessionId, label + ".observer.session");
            Check(actual.Observer.Slot == observer.Slot, label + ".observer.slot");
            Check(actual.Observer.Generation == observer.Generation, label + ".observer.generation");
            Check(actual.Key.Owner.WorldId == key.Owner.WorldId, label + ".key.world");
            Check(actual.Key.Owner.SessionId == key.Owner.SessionId, label + ".key.session");
            Check(actual.Key.SceneId == key.SceneId, label + ".key.scene");
            Check(actual.Key.LocalId == key.LocalId, label + ".key.local");
            Check(actual.Key.SceneEpoch == key.SceneEpoch, "N-A01.MISSING_EPOCH." + label);
            Check(actual.OldZone == oldZone, label + ".old");
            Check(actual.NewZone == newZone, label + ".new");
            Check(actual.Version == version, label + ".version");
        }

        private static void RejectBatch(StaticZoneBatch listener, Sink sink, ObserverHandle observer,
            StaticZoneChange first, StaticZoneChange bad, string label)
        {
            Reject(() => listener(observer, 122, new[] { first, bad }), sink, "changes", label);
        }

        private static void Reject(Action action, Sink sink, string parameter, string label)
        {
            int before = sink.Received.Count;
            try
            {
                action();
                Check(false, label + ".throws");
            }
            catch (ArgumentException failure)
            {
                Check(failure.ParamName == parameter, label + ".parameter");
            }
            Check(sink.Received.Count == before, label + ".zero-delivery");
        }

        private static void ExpectNullConsumer()
        {
            try
            {
                _ = new StaticZonePresentationBoundary(null!);
                Check(false, "invalid.consumer");
            }
            catch (ArgumentNullException failure)
            {
                Check(failure.ParamName == "consumer", "invalid.consumer");
            }
        }

        private static void Check(bool value, string label)
        {
            if (!value)
            {
                throw new InvalidOperationException(label);
            }
            assertions++;
            Console.WriteLine("ASSERT " + label);
        }
    }
}
