#if SINGLE_PROBE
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
        /// <summary>在副本真实语句旁记录到达顺序。首个故障与清理故障始终是不同的实例。</summary>
        private sealed class Trace
        {
            internal readonly List<string> Hits = new();
            internal readonly Exception First = new ArithmeticException("primary injection");
            internal readonly Exception Second = new ApplicationException("release injection");
            internal string Site { get; set; }
            internal string Secondary { get; set; }
            internal Action Snapshot { get; set; }
            internal int Ordinal { get; set; } = 1;

            internal Trace(string site = null)
            {
                Site = site;
                Facts.Add(new { hits = Hits });
                FaultProbe.OnHit = Observe;
            }

            private void Observe(string label)
            {
                Hits.Add(label);
                if (label == Site && Count(label) == Ordinal)
                {
                    Snapshot?.Invoke();
                    throw First;
                }
                if (label == Secondary && Count(label) == 1)
                {
                    throw Second;
                }
            }

            internal void ArmNext(string label)
            {
                Site = label;
                Ordinal = Count(label) + 1;
                Facts.Add(new { armNext = label, Ordinal });
            }

            internal int Count(string label) => Hits.Count(x => x == label);

            internal void Times(string label, int count) => Equal(Count(label), count, "hook " + label);

            internal void Before(string previous, string next)
            {
                Verify(Count(previous) > 0 && Hits.LastIndexOf(previous) < Hits.IndexOf(next), previous + " before " + next);
            }

            internal void CheckFirst(Exception actual)
            {
                Facts.Add(new { site = Site, Ordinal, Secondary, exception = actual?.GetType().FullName, actual?.Message });
                Equal(Count(Site), Ordinal, "reached target invocation");
                Verify(ReferenceEquals(actual, First), "same exception instance");
            }
        }

        private static void RunProbes()
        {
            Scenario("E10-probe-" + ProbeProfile(), "3 coordinates, same x2, x20 crosses, x=-7.875",
                "3 authority writes; mirrors only in old mode; one cell version", () => Mechanism(false, false));
#if CANDIDATE
            Scenario("E10-probe-legacy", "dedicated instance with old Tick only",
                "one identity commit; no mirror", () => Mechanism(true, false));
            Scenario("E10-probe-default", "non-dedicated instance with old Tick",
                "old mode, three mirrored writes", () => Mechanism(true, true));
            Scenario("E06-provider", "malformed then empty at due200; later genuine Tick200",
                "unconsumed physical ticket then consumed once, due400 replacement", RejectAtDue);
            Scenario("G10-pending-route", "T20 direct callback queues a position, T40 new coordinate for another entity",
                "one compatibility Tick, both updates, no direct retry", PendingRoute);
            RunAdmissions();
            RunClosedWrites();
            RunSubscriberFaults();
            RunReleaseFaults();
            RunMutants();
#endif
        }

        private static string ProbeProfile()
        {
#if CANDIDATE
            return "direct";
#else
            return "base";
#endif
        }

        /// <summary>A、兼容及直写均走公开入口。只计本拍，观察者与跨格变化有独立结果断言。</summary>
        private static void Mechanism(bool compat, bool old)
        {
            using PublicAoiWorld w = NewWorld(old);
            EntityHandle[] h = Seed.Select((p, i) => w.Create(10 + i, p, Unit)).ToArray();
            ObserverHandle watcher = w.RegisterObserver(View);
            Equal(w.Tick(0), TickStatus.Published, "start");
            Equal(w.GetState(watcher, h[1]), Zone.Visible, "before crossing");
            var seen = new List<ZoneChange>();
            w.Changed += (o, v, changes) =>
            {
                Equal(o, watcher, "same watcher");
                Equal(v, 2L, "one complete frame");
                seen.AddRange(changes.ToArray());
            };
            Position[] points = [Seed[0], X(20), new Position(-7.875, 0, -8)];
            var t = new Trace();
            bool pure = direct && !compat;
            if (pure)
            {
                Move(w, 20, h, points);
            }
            else
            {
                for (int i = 0; i < h.Length; i++)
                {
                    Equal(w.SetPosition(h[i], points[i]), WriteStatus.Queued, "queue position");
                }
                Equal(w.Tick(20), TickStatus.Published, "old path");
            }
            t.Times("legacy.queue", pure ? 0 : 3);
            t.Times("position.core", 3);
            t.Times("store.authority", 3);
            t.Times("store.mirror", !single || old ? 3 : 0);
            t.Times("position.validated", pure ? 3 : 0);
            foreach (string step in new[] { "tick.entry", "store.begin", "store.end", "id.commit", "batch.validate", "static.prepare" })
            {
                t.Times(step, pure ? 0 : 1);
            }
            foreach (string step in new[] { "host.begin", "host.identity", "host.rollback", "cell.begin" })
            {
                t.Times(step, 0);
            }
            if (pure)
            {
                t.Before("position.validated", "position.ready");
                t.Before("position.ready", "position.core");
                t.Before("position.ready", "store.authority");
                t.Times("static.begin", 0);
                t.Times("store.maintenance", 0);
                t.Times("store.commit", 0);
                Equal(((IDictionary)Field(Host(w), "liveBefore")).Count, 0, "no live preimages");
                Equal(((IDictionary)Field(Host(w), "layerBefore")).Count, 0, "no layer preimages");
            }
            foreach (string stage in new[] { "cell.publish", "cell.working", "cell.committed", "cell.history", "cell.version",
                "sync.start", "dispatch.before" })
            {
                t.Times(stage, 1);
            }
            t.Before("cell.version", "sync.start");
            t.Before("sync.start", "dispatch.before");
            Equal(w.PublishedVersion, 2L, "one publication");
            Equal(w.PendingStagedCount, 0, "no pending commands");
            for (int i = 0; i < h.Length; i++)
            {
                HostEntitySnapshot state = Read(w, h[i]);
                Equal(new Position(state.X, state.Y, state.Z), points[i], "position unchanged after return");
                Equal(state.PoseVersion, 2L, "single pose increment");
            }
            Equal(w.GetState(watcher, h[1]), Zone.Hidden, "crossed the subscription");
            Equal(seen.Single(), new ZoneChange(h[1], Zone.Visible, Zone.Hidden), "exact departure");
            ExactCell(w, Cell(0), h[0]);
            ExactCell(w, Cell(1));
            ExactCell(w, Cell(2), h[1]);
            FaultProbe.OnHit = null;
        }

        /// <summary>校对真实调度器中的预约所有者、代次与到期时刻，独立于快照中的 HasProviderTicket。</summary>
        private static void CheckProvider(PublicAoiWorld w, EntityAppointment ticket, bool expected, string step)
        {
            object book = Field(Host(w), "dueBook");
            MethodInfo query = book.GetType().GetMethod("HasCurrentProviderTicket", Members);
            bool live = (bool)query.Invoke(book, new object[] { ticket });
            Facts.Add(new { step, ticket, live });
            Equal(live, expected, "physical appointment " + step);
        }

#if CANDIDATE
        private static void RejectAtDue()
        {
            using PublicAoiWorld w = NewWorld();
            EntityHandle h = w.Create(801, X(4), Unit);
            ObserverHandle o = w.RegisterObserver(View);
            Equal(w.SetMotion(h, Plan), WriteStatus.Queued, "motion");
            Equal(w.Tick(0), TickStatus.Published, "initial");
            Verify(w.TryGetAppointment(h, out var due) && due.DueTick == 200, "original due");
            int calls = 0;
            w.Changed += (_, _, _) => calls++;
            var t = new Trace();
            CheckProvider(w, due, true, "before rejection");
            Result(w.AdvancePositions(200, [], [X(3)]), "LengthMismatch");
            CheckProvider(w, due, true, "after malformed");
            Result(w.AdvancePositions(200, [], []), "Empty");
            CheckProvider(w, due, true, "after empty");
            Equal(w.NowTick, 0L, "no time advancement");
            Equal(w.PublishedVersion, 1L, "no empty publication");
            Equal(w.GetState(o, h), Zone.Visible, "unchanged observation");
            t.Times("due.consume", 0);
            t.Times("tick.entry", 0);
            Equal(w.Tick(200), TickStatus.Published, "scheduled expiry");
            t.Times("due.consume", 1);
            t.Times("tick.entry", 1);
            Equal(w.ProcessedDueCount, 1L, "physical consume");
            CheckProvider(w, due, false, "retired first");
            Verify(w.TryGetAppointment(h, out var current) && current.DueTick == 400, "replacement");
            CheckProvider(w, current, true, "new appointment");
            Equal(calls, 0, "no synthetic observer change");
        }

        private static void PendingRoute()
        {
            using PublicAoiWorld w = NewWorld();
            EntityHandle first = w.Create(801, X(20), Unit);
            EntityHandle second = w.Create(802, X(28), Unit);
            ObserverHandle o = w.RegisterObserver(View);
            Equal(w.Tick(0), TickStatus.Published, "initial");
            var seen = new List<ZoneChange>();
            w.Changed += (watcher, stamp, items) =>
            {
                Equal(watcher, o, "identity");
                seen.AddRange(items.ToArray());
                if (stamp == 2)
                {
                    Equal(w.SetPosition(first, X(12)), WriteStatus.Queued, "next frame position");
                }
            };
            Move(w, 20, [first], [X(4)]);
            Equal(w.PendingStagedCount, 1, "pending before selection");
            var t = new Trace();
            Facts.Add(new { route = "Tick", tick = 40, pending = w.PendingStagedCount, newInput = second, position = X(20) });
            Equal(w.SetPosition(second, X(20)), WriteStatus.Queued, "additional movement");
            Equal(w.Tick(40), TickStatus.Published, "pending forces old path");
            t.Times("tick.entry", 1);
            t.Times("position.ready", 0);
            t.Times("store.authority", 2);
            Equal(w.PendingStagedCount, 0, "both consumed");
            Equal(Read(w, first).X, 12d, "callback movement");
            Equal(Read(w, first).PoseVersion, 3L, "once");
            Equal(Read(w, second).X, 20d, "new movement");
            Equal(Read(w, second).PoseVersion, 2L, "once");
            Verify(seen.SequenceEqual(new[] { new ZoneChange(first, Zone.Hidden, Zone.Visible),
                new ZoneChange(first, Zone.Visible, Zone.Preload) }), "two frames, two genuine changes");
        }
#endif
    }
}
#endif
