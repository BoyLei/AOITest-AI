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
        /// <summary>同一条业务输入在专用世界分别走两入口，各自有不注入的完整对照。</summary>
        private static void RunClosedWrites()
        {
            foreach (bool pure in new[] { true, false })
            {
                string route = pure ? "direct" : "compat";
                foreach (string window in new[] { "healthy", "notice.before", "notice.publication", "notice.subscription",
                    "notice.open", "clock.advanced", "write-code", "store.authority:1", "store.authority:2", "store.authority:3",
                    "cell.staged", "due.before", "due.drained", "due.process", "due.consume", "due.after", "publication.start",
                    "cell.working", "cell.committed", "cell.history", "cell.version", "publication.done", "sync.start",
                    "sync.done", "flush.publication", "flush.subscription", "flush.dispatch", "dispatch.before" })
                {
                    Scenario("D03-" + route + "-" + window, "T200 x20,28,36 to x4,12,4 with separate live x44 due, " + window,
                        window == "healthy" ? "one consumption, one publication, three changes" :
                        "all completed writes persist, no user callback, failed forever, physical resources retired once",
                        () => ClosedWrite(pure, window));
                }
            }
            foreach (string window in new[] { "notice.open", "static.installing", "static.installed", "static.collected", "sync.done" })
            {
                Scenario("D07-domain-" + window, "two streams, fail at " + window,
                    "only prepared state may cancel, only installed state may finish, no user callback", () => DomainFailure(window));
            }
        }

        private static void ClosedWrite(bool pure, string window)
        {
            using PublicAoiWorld w = NewWorld();
            Position[] start = [X(20), X(28), X(36)];
            Position[] end = [X(4), X(12), X(4)];
            EntityHandle[] h = start.Select((x, i) => w.Create(10 + i, x, Unit)).ToArray();
            EntityHandle stationary = w.Create(14, X(44), Unit);
            Equal(w.SetMotion(stationary, Plan), WriteStatus.Queued, "independent due item");
            ObserverHandle watcher = w.RegisterObserver(View);
            Equal(w.Tick(0), TickStatus.Published, "initial");
            Verify(w.TryGetAppointment(stationary, out var ticket) && ticket.DueTick == 200, "appointment due");
            CheckProvider(w, ticket, true, "armed at T0");
            var life = new Lifetime(w);
            var previous = Read(w, h[0]);
            var delivered = new List<ZoneChange>();
            w.Changed += (o, version, changes) =>
            {
                Facts.Add(new { o, version, changes = changes.ToArray() });
                delivered.AddRange(changes.ToArray());
            };
            if (!pure)
            {
                for (int i = 0; i < h.Length; i++)
                {
                    Equal(w.SetPosition(h[i], end[i]), WriteStatus.Queued, "old path");
                }
            }
            var parts = window.Split(':');
            bool internalCode = window == "write-code";
            var t = new Trace(window == "healthy" || internalCode ? null : parts[0])
            {
                Ordinal = parts.Length == 1 ? 1 : int.Parse(parts[1])
            };
            if (internalCode)
            {
                FaultProbe.Mutation = "write-code";
            }
            long rawClock = -1;
            long rawVersion = -1;
            bool closed = false;
            t.Snapshot = () =>
            {
                rawClock = ((EntityDueBook)life.Book).NowTick;
                rawVersion = life.Publication.PublishedVersion;
                closed = Flag(life.Original, "ClosedWrite");
                Facts.Add(new { rawClock, rawVersion, closed, pending = life.Publication.HasPending,
                    realDue = Size(life.Book, "pendingDue"), undelivered = Size(life.Original, "publishedBatches") });
                if (closed)
                {
                    Throws<InvalidOperationException>(() => _ = w.NowTick, "read sealed");
                    Throws<InvalidOperationException>(() => _ = life.Cached.DenseRowCount, "cached read sealed");
                }
            };
            Exception fault = Failure(() =>
            {
                if (pure)
                {
                    Result(w.AdvancePositions(200, h, end), "Published");
                }
                else
                {
                    Equal(w.Tick(200), TickStatus.Published, "closed compatibility result");
                }
            });
            t.Times("position.ready", pure ? 1 : 0);
            t.Times("tick.entry", pure ? 0 : 1);
            if (window == "healthy")
            {
                Verify(fault == null, "no failure expected");
                t.Times("due.consume", 1);
                t.Times("cell.version", 1);
                t.Times("store.authority", 3);
                Equal(w.PublishedVersion, 2L, "one version");
                Equal(w.ProcessedDueCount, 1L, "due consumed once");
                Equal(delivered.Count, 3, "three genuine changes");
                for (int i = 0; i < h.Length; i++)
                {
                    Zone after = i == 1 ? Zone.Preload : Zone.Visible;
                    Equal(w.GetState(watcher, h[i]), after, "observer state");
                    Verify(delivered.Contains(new ZoneChange(h[i], Zone.Hidden, after)), "actual net change");
                }
                CheckProvider(w, ticket, false, "old appointment retired");
                Verify(w.TryGetAppointment(stationary, out var renewed) && renewed.DueTick == 400, "renewal");
                CheckProvider(w, renewed, true, "renewal");
                return;
            }
            if (internalCode)
            {
                Equal(fault?.GetType(), typeof(InvalidOperationException), "returned failure status in closed path");
                t.Times("mutant.write-code", 1);
                t.Times("store.authority", 0);
            }
            else
            {
                t.CheckFirst(fault);
                bool clockChanged = !window.StartsWith("notice.", StringComparison.Ordinal);
                Equal(rawClock, clockChanged ? 200L : 0L, "raw clock at specified site");
                bool issued = window is "cell.version" or "publication.done" or "sync.start" or "sync.done" or
                    "flush.publication" or "flush.subscription" or "flush.dispatch" or "dispatch.before";
                Equal(rawVersion, issued ? 2L : 1L, "raw version at specified site");
                Equal(closed, window != "dispatch.before", "write sealed at internal site");
                int writes = !clockChanged || window == "clock.advanced" ? 0 :
                    parts.Length == 2 ? t.Ordinal : window == "cell.staged" ? 1 : 3;
                t.Times("store.authority", writes);
                Equal(life.Publication.PublishedVersion, rawVersion, "internal version did not roll back");
            }
            Equal(delivered.Count, 0, "no user callbacks");
            t.Times("store.mirror", 0);
            t.Times("host.rollback", 0);
            for (int i = 0; i < h.Length; i++)
            {
                Verify(life.Movement.TryGetLatest(h[i], out var saved), "private retained entity after retirement");
                bool written = i < t.Count("store.authority");
                Facts.Add(new { h = h[i], saved, written });
                Equal(saved.Position, written ? end[i] : start[i], "actual prefix");
                Equal(saved.PoseVersion, written ? 2L : 1L, "no version restoration");
            }
            Equal(previous.X, 20d, "old value copy retained");
            Equal(previous.PoseVersion, 1L, "stored copy untouched");
            Verify(Flag(w, "disposed"), "stopped at safe point");
            life.Closed(fault, window == "store.authority:2");
            life.Released(t);
        }

        private static void DomainFailure(string site)
        {
            using var test = new Delivery(true);
            var life = new Lifetime(test.World);
            object statics = Field(test.World, "staticObservers");
            var t = new Trace(site);
            t.Snapshot = () =>
            {
                Facts.Add(new { site, preparing = Flag(test.World, "preparingStatic"), installing = Flag(test.World, "installingStatic"),
                    installed = Flag(test.World, "staticInstalled"), active = Flag(statics, "active"),
                    changes = Size(statics, "publishedChanges"), work = Size(statics, "work"),
                    queued = Size(test.World, "preparedStaticBatches") });
            };
            t.CheckFirst(Failure(test.Publish));
            Equal(test.Seen.Count, 0, "no dispatch");
            bool prepared = site == "notice.open";
            bool incomplete = site == "static.installing";
            t.Times("static.cancelled", prepared ? 1 : 0);
            t.Times("static.finished", prepared || incomplete ? 0 : 1);
            t.Times("static.discarded", incomplete ? 0 : 1);
            if (!incomplete)
            {
                Verify(!Flag(statics, "active") && Size(statics, "work") == 0 &&
                    Size(statics, "publishedChanges") == 0, "completed or cancelled cleanly");
            }
            else
            {
                Verify(Flag(statics, "active") && !Flag(statics, "installed"), "interrupted installation abandoned");
            }
            life.Closed(t.First, false);
            life.Released(t);
        }
    }
}
#endif
