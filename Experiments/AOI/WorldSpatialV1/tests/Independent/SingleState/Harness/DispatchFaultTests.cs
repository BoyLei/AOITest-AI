#if SINGLE_PROBE && CANDIDATE
using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text.Json;
using WorldSpatial.V1.Contracts;
using WorldSpatial.V1.Deadline;
using WorldSpatial.V1.Deadline.EntityDue;
using WorldSpatial.V1.Integration.Deadline;
using WorldSpatial.V1.Integration.PublicFacade;
using WorldSpatial.V1.Membership.LayerRouter;
using WorldSpatial.V1.MovementInput;
using WorldSpatial.V1.Ports;
using WorldSpatial.V1.Publication;
using WorldSpatial.V1.StaticIndex;

namespace Independent.SingleState
{
    /// <summary>逐个独立世界核对公开受理、生命周期、真实通知与故障停用，保留首差和实际观测。</summary>
    internal static partial class Checks
    {
        private static void RunSubscriberFaults()
        {
            foreach (string path in new[] { "dual-D00", "dual-S00", "pure-D00" })
            {
                foreach (string admission in new[] { "create.reserved", "position.queued" })
                {
                    foreach (bool propagate in new[] { false, true })
                    {
                        Scenario("D05-" + path + "-" + admission + (propagate ? "-throw" : "-swallow"),
                            "T20 two observers, two subscribers per stream, next admission at " + path + " site " + admission,
                            "all committed callbacks delivered, no more writes, original fault escapes after drain",
                            () => NextBatchFailure(path, admission, propagate));
                    }
                }
            }
            foreach (string site in new[] { "dynamic.borrowed", "static.borrowed" })
            {
                Scenario("D05-internal-" + site, "fail inside second leased batch at " + site,
                    "stop remaining delivery, preserve prefix, drain both pools", () => InternalDispatch(site));
            }
        }

        /// <summary>派发中只读窗口，目标订阅者吞错与外抛分别测试。断言失败从外部账本复核。</summary>
        private static void NextBatchFailure(string path, string admission, bool propagate)
        {
            bool dual = path.StartsWith("dual", StringComparison.Ordinal);
            string target = path.Substring(5);
            using var test = new Delivery(dual);
            var w = test.World;
            var life = new Lifetime(w);
            var t = new Trace();
            bool triggered = false;
            int denied = 0;
            test.AfterRead = id =>
            {
                Exception first = null;
                if (id == target)
                {
                    triggered = true;
                    t.Times(admission, dual && admission == "position.queued" ? 1 : 0);
                    t.ArmNext(admission);
                    first = admission == "create.reserved"
                        ? Failure(() => w.Create(99, X(4), Unit))
                        : Failure(() => w.SetPosition(test.Entity, X(12)));
                    Verify(ReferenceEquals(first, t.First), "subscriber received exact admission failure");
                    Verify(Size(life.Movement.Handles, "working") == (admission == "create.reserved" ? 1 : 0),
                        "only next identity is provisional");
                    Verify(!w.TryFindById(99, out _), "no next identity published");
                }
                if (!triggered)
                {
                    return;
                }
                denied++;
                Throws<InvalidOperationException>(() => w.SetPosition(test.Entity, X(12)), "later position blocked");
                Throws<InvalidOperationException>(() => w.Create(101, X(4), Unit), "later create blocked");
                Throws<InvalidOperationException>(() => w.ImportStatic(new AdditionalScene()), "later static write blocked");
                Throws<InvalidOperationException>(() => w.AbortPending(), "no abort after next fault");
                Throws<InvalidOperationException>(() => _ = w.PendingStagedCount, "no pending count");
                Throws<InvalidOperationException>(() => _ = test.Cached.QueuedWriteCount, "no cached pending count");
                NetZoneBatch onChanged = (_, _, _) => { };
                StaticZoneBatch onStatic = (_, _, _) => { };
                Throws<InvalidOperationException>(() => w.Changed += onChanged, "no dynamic subscribe");
                Throws<InvalidOperationException>(() => w.Changed -= onChanged, "no dynamic unsubscribe");
                Throws<InvalidOperationException>(() => w.StaticChanged += onStatic, "no static subscribe");
                Throws<InvalidOperationException>(() => w.StaticChanged -= onStatic, "no static unsubscribe");
                Equal(w.Tick(40), TickStatus.Reentrant, "compat reentrant after fault");
                Result(w.AdvancePositions(40, [test.Entity], [X(20)]), "Reentrant");
                w.Dispose();
                Verify(Flag(w, "disposeRequested") && !Flag(w, "disposed") && t.Count("cleanup.before") == 0,
                    "no release during borrowed view");
                Equal(test.Cached.ActiveCallbackLeaseCount, 1, "lease survives");
                Equal(w.PublishedVersion, test.Stamp, "same published stamp");
                if (first != null && propagate)
                {
                    throw first;
                }
            };
            Exception escaped = Failure(test.Publish);
            t.CheckFirst(escaped);
            Verify(triggered && Flag(w, "disposed"), "retired before returning to caller");
            test.VerifySeen();
            Equal(denied, test.Seen.Count - test.Seen.IndexOf(target), "all remaining subscribers checked");
            Equal(Size(w, "callbackFailures"), propagate ? 1 : 0, "ordinary subscriber record");
            Equal(life.Publication.PublishedVersion, test.Stamp, "completed frame not reverted");
            Verify(life.Movement.TryGetLatest(test.Entity, out var saved) && saved.Position == X(4) && saved.PoseVersion == 2,
                "next frame not consumed");
            Verify(!life.Movement.Handles.TryFindById(99, out _), "next identity never committed");
            t.Times("id.commit", dual ? 1 : 0);
            t.Times("dynamic.borrowed", 2);
            t.Times("dynamic.released", 2);
            t.Times("static.borrowed", dual ? 2 : 0);
            t.Times("static.released", dual ? 2 : 0);
            t.Before("dynamic.released", "dispatch.drained");
            if (dual)
            {
                t.Before("static.released", "dispatch.drained");
            }
            t.Before("dispatch.drained", "cleanup.before");
            life.Closed(t.First, !propagate && admission == "create.reserved");
            life.Released(t);
        }

        private static void InternalDispatch(string site)
        {
            using var test = new Delivery(true);
            var life = new Lifetime(test.World);
            var t = new Trace(site) { Ordinal = 2 };
            t.CheckFirst(Failure(test.Publish));
            bool atStatic = site == "static.borrowed";
            Equal(string.Join(" ", test.Seen), atStatic ? "D00 D01 D10 D11 S00 S01" : "D00 D01",
                "no replay or delivery beyond failing lease");
            Equal(Size(test.World, "callbackFailures"), 0, "internal fault not attributed to subscriber");
            Verify(test.CallbackError == null, "prefix readers succeeded");
            t.Times("dynamic.released", 2);
            t.Times("static.released", atStatic ? 2 : 0);
            t.Before(atStatic ? "static.released" : "dynamic.released", "dispatch.drained");
            t.Before("dispatch.drained", "cleanup.before");
            Equal(life.Publication.PublishedVersion, test.Stamp, "internal version not retracted");
            life.Closed(t.First, false);
            life.Released(t);
        }

        private static void RunReleaseFaults()
        {
            foreach (string secondary in new[] { "cleanup.before", "cleanup.reservations", "cleanup.hostDone", "cleanup.last",
                "host.detached", "host.queues", "host.wheel" })
            {
                Scenario("D07-release-" + secondary, "after observer reservation and callback subscriptions, throw at create.reserved then " + secondary,
                    "original wins, no premature disposed flag, retry unfinished steps once", () => ReleaseFailure(secondary));
            }
        }

        /// <summary>清理入口、中段、末段和真实宿主释放中段分别中断并续做。完成标记与对象实际状态共同取证。</summary>
        private static void ReleaseFailure(string secondary)
        {
            PublicAoiWorld w = Ready(out var h);
            var life = new Lifetime(w);
            WorldSession owner = w.Owner;
            w.Changed += (_, _, _) => { };
            w.StaticChanged += (_, _, _) => { };
            Verify(w.RegisterObserver(View) != default, "true reservation to be discarded");
            Equal(w.SetPosition(h[0], X(12)), WriteStatus.Queued, "real pending coordinate");
            var t = new Trace("create.reserved") { Secondary = secondary };
            Exception received = Failure(() => w.Create(99, X(4), Unit));
            var captured = (System.Runtime.ExceptionServices.ExceptionDispatchInfo)Field(w, "firstFault");
            Facts.Add(new { outerException = received?.GetType().FullName, stack = received?.StackTrace,
                gotPrimary = ReferenceEquals(received, t.First), gotSecondary = ReferenceEquals(received, t.Second),
                primaryRecorded = ReferenceEquals(captured?.SourceException, t.First),
                secondaryRecorded = ReferenceEquals(Field(w, "cleanupFailure"), t.Second),
                hostComplete = Flag(life.Original, "disposed"), wheelComplete = Flag(life.Book, "disposed"),
                worldComplete = Flag(w, "disposed") });
            t.CheckFirst(received);
            Verify(ReferenceEquals(t.Second, Field(w, "cleanupFailure")), "secondary separately retained");
            bool interruptedHost = secondary.StartsWith("host.", StringComparison.Ordinal);
            Verify(!Flag(w, "disposed") && Host(w) != null, "partial cleanup is not disposal");
            Equal(Flag(w, "hostReleased"), !interruptedHost, "real host state");
            Equal(Flag(life.Original, "disposed"), !interruptedHost, "no premature host retirement");
            Verify(Flag(life.Book, "disposed"), "due resources reached even after interruption");
            t.Times("due.dispose", 1);
            t.Times("wheel.clear", 1);
            t.Times("cleanup.complete", 0);
            t.Times(secondary, 1);
            Facts.Add(new { secondary, pass = 1, callbacksGone = Flag(w, "callbacksCleared"),
                reservationsGone = Flag(w, "reservationsCleared"), queueGone = Flag(w, "pendingCleared"),
                hostGone = Flag(w, "hostReleased"), finished = Flag(w, "disposed"), trace = t.Hits.ToArray() });
            life.Closed(t.First, false);
            Verify(!Flag(w, "disposed"), "ordinary calls cannot trigger another cleanup");
            w.Dispose();
            t.Times("cleanup.host", interruptedHost ? 2 : 1);
            t.Times("discard.registered", 1);
            t.Times("reservation.released", 1);
            t.Times("cleanup.before", 2);
            t.Times("cleanup.last", secondary == "cleanup.last" ? 2 : 1);
            life.Released(t);
            life.Closed(t.First, false);
            Verify(ReferenceEquals(t.Second, Field(w, "cleanupFailure")), "secondary preserved");
            FaultProbe.OnHit = null;
            using PublicAoiWorld fresh = Ready(out var next);
            Verify(fresh.Owner != owner && !fresh.TryGetPublishedEntity(h[0], out _), "session separation");
            Move(fresh, 20, [next[0]], [X(6)]);
            Equal(Read(fresh, next[0]).X, 6d, "new world usable");
        }

        private static void RunMutants()
        {
            foreach (string flaw in new[] { "old-generation", "no-lock", "repeat-dispose" })
            {
                Scenario("G04-mutation-" + flaw, "healthy and corrupted worlds, fault=" + flaw,
                    "same rule accepts healthy and rejects corrupted", () =>
                    {
                        foreach (bool broken in new[] { false, true })
                        {
                            var t = new Trace();
                            FaultProbe.Mutation = broken ? flaw : null;
                            bool accepted = flaw switch
                            {
                                "old-generation" => GenerationRule(t, broken),
                                "no-lock" => StopRule(t, broken),
                                "repeat-dispose" => ReleaseRule(t, broken),
                                _ => throw new ArgumentException(flaw)
                            };
                            t.Times("mutant." + flaw, broken ? 1 : 0);
                            var actual = Failure(() =>
                            {
                                if (!accepted)
                                {
                                    throw new InvalidDataException("rule failed: " + flaw);
                                }
                            });
                            Facts.Add(new { flaw, broken, accepted, rejection = actual?.Message });
                            Equal(actual?.GetType(), broken ? typeof(InvalidDataException) : null, "detector control");
                            ResetInjections();
                        }
                    });
            }
        }

        private static bool GenerationRule(Trace t, bool broken)
        {
            using PublicAoiWorld w = NewWorld();
            EntityHandle stale = w.Create(100, X(4), Unit);
            Equal(w.Tick(0), TickStatus.Published, "old entity");
            Equal(w.Remove(stale), WriteStatus.Queued, "remove");
            Equal(w.Tick(1), TickStatus.Published, "retirement");
            EntityHandle live = w.Create(100, X(12), Unit);
            Equal(w.Tick(2), TickStatus.Published, "replacement");
            Verify(stale.Slot == live.Slot && stale.Generation + 1 == live.Generation, "real generational reuse");
            DirectPositionResult result = w.AdvancePositions(3, [stale], [X(20)]);
            HostEntitySnapshot now = Read(w, live);
            Facts.Add(new { stale, live, result.Status, result.Index, result.Reason, now.X, now.PoseVersion });
            if (broken)
            {
                Result(result, "Published");
                Equal(now.X, 20d, "mutant moved wrong entity");
                t.Times("store.authority", 1);
            }
            return result.Status == DirectPositionStatus.InvalidItem && result.Index == 0 &&
                result.Reason == WriteStatus.InvalidHandle && now.X == 12 && now.PoseVersion == 1;
        }

        private static bool StopRule(Trace t, bool broken)
        {
            using PublicAoiWorld w = Ready(out var h);
            t.Times("create.reserved", 3);
            t.ArmNext("create.reserved");
            t.CheckFirst(Failure(() => w.Create(99, X(4), Unit)));
            TickStatus? tick = null;
            DirectPositionResult? directResult = null;
            Exception a = Failure(() => tick = w.Tick(0));
            Exception b = Failure(() => directResult = w.AdvancePositions(0, h, Seed));
            Facts.Add(new { tick, status = directResult?.Status, first = a?.GetType().FullName, second = b?.GetType().FullName });
            if (broken)
            {
                Verify(tick == TickStatus.Unchanged && directResult?.Status == DirectPositionStatus.Unchanged, "mutant exposed both entries");
            }
            return a?.GetType() == typeof(InvalidOperationException) && b?.GetType() == typeof(InvalidOperationException);
        }

        private static bool ReleaseRule(Trace t, bool broken)
        {
            PublicAoiWorld w = Ready(out _);
            w.Dispose();
            w.Dispose();
            t.Times("wheel.clear", 1);
            if (broken)
            {
                t.Times("due.dispose", 2);
            }
            return t.Count("due.dispose") == 1 && t.Count("host.detached") == 1;
        }
    }
}
#endif
