using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text.Json;
using WorldSpatial.V1.Contracts;
using WorldSpatial.V1.Deadline;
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
        private static void RunApi()
        {
            Scenario("F02-store", "public create, SetPosition, abort and commit", "A and default mirror, dedicated single", VerifyStores);
            Scenario("F02-standalone", "A03 stand-alone create, publish, move and abort", "two independent maps", Standalone);
            Scenario("E10-ordinary", "t20 x=(2,7.375,-7.875)", "one pose and one world advance", Ordinary);
            Scenario("E11-mixed", "t20 x=4,5,6,NaN, yaw90, shape2, motion, layer", "pose 5, shape 2, no extra version", Mixed);
            Scenario("E11-rebirth", "remove e1 t40 then reuse logical ID t60", "old generation invalid", Rebirth);
            Scenario("E11-abort", "position and creation then abort", "no pose advance and no live reservation", Abort);
            Scenario("D08-retired", "x4 remove t20 re-create same ID at 12,t40. Wrong owner, session, old",
                "only the new generation in cell1 is readable and writable", StaleReads);
            Scenario("D08-buffers", "two visible, two preload, capacity 1", "required 2, written 0, unchanged sentinel", ShortReads);
#if CANDIDATE
            if (arm is "C-default" or "C-direct" or "inputs")
            {
                Scenario("E01-default", "default struct and old public world with unequal lengths", "Invalid then WrongMode", () =>
                {
                    Result(default, "Invalid");
                    using PublicAoiWorld w = NewWorld(true);
                    Result(w.AdvancePositions(-1, new EntityHandle[1], Array.Empty<Position>()), "WrongMode");
                });
            }
            if (direct || arm == "inputs")
            {
                Scenario("E02-pending", "reserved but never ticked", "NotInitialized before lengths or pending", () =>
                {
                    using PublicAoiWorld w = NewWorld();
                    EntityHandle h = w.Create(1, X(4), Unit);
                    Result(w.AdvancePositions(1, new[] { h }, Array.Empty<Position>()), "NotInitialized");
                    Equal(w.PendingStagedCount, 1, "pending unchanged");
                    Equal(w.Tick(1), TickStatus.Published, "first valid create");
                    Result(w.AdvancePositions(2, new[] { h }, new[] { X(5) }), "Published");
                });
                foreach (bool refuse in new[] { false, true })
                {
                    Scenario("E02-first-" + refuse, "first empty or rejected Tick(0)", refuse ? "NotInitialized" : "Empty", () =>
                    {
                        using PublicAoiWorld w = NewWorld();
                        if (refuse)
                        {
                            var footprint = new Classifier();
                            ObserverHandle o = w.RegisterObserver(View with { VisibleFootprint = footprint });
                            Verify(o != default, "reserve initial observer");
                            footprint.Fail = true;
                        }
                        Equal(w.Tick(0), TickStatus.Unchanged, "no initial publication");
                        Result(w.AdvancePositions(1, [], []), refuse ? "NotInitialized" : "Empty");
                        EntityHandle h = w.Create(105, X(4), Unit);
                        Equal(w.Tick(2), TickStatus.Published, "later valid init");
                        Result(w.AdvancePositions(3, new[] { h }, new[] { X(5) }), "Published");
                    });
                }
                Scenario("E03-classifier", "external view classification", "both entry points reject before time", () =>
                {
                    using PublicAoiWorld w = Ready(out EntityHandle[] h);
                    var footprint = new Classifier { World = w };
                    Verify(w.RegisterObserver(View with { VisibleFootprint = footprint }) != default, "accepted observer");
                    Verify(footprint.Reentered, "classification ran");
                    Verify(footprint.Refused, "nested writes rejected");
                    footprint.Reentered = false;
                    Equal(w.Tick(1), TickStatus.Published, "outer commit");
                    Verify(footprint.Reentered, "preparation classified again");
                    Verify(footprint.Refused, "nested writes in prepare rejected");
                });
                Scenario("E04-idle", "empty W0, malformed t-1 and t0", "Backwards and Unchanged", () =>
                {
                    using PublicAoiWorld w = Ready(out EntityHandle[] h);
                    long version = w.PublishedVersion;
                    Result(w.AdvancePositions(-1, h, []), "Backwards");
                    Result(w.AdvancePositions(0, h, []), "Unchanged");
                    Unchanged(w, h, 0, version);
                });
                Scenario("E04-clock", "pending e0 move, malformed span, -1 and 0", "Backwards then Unchanged", () =>
                {
                    using PublicAoiWorld w = Ready(out EntityHandle[] h);
                    Equal(w.SetPosition(h[0], X(4)), WriteStatus.Queued, "queue");
                    Result(w.AdvancePositions(-1, h, []), "Backwards");
                    Result(w.AdvancePositions(0, h, []), "Unchanged");
                    Equal(w.PendingStagedCount, 1, "old batch preserved");
                    Equal(w.Tick(1), TickStatus.Published, "old batch later consumed");
                });
                Scenario("E04-retired", "retire actual deadline book, -1 and wrong length", "resource exception first", () =>
                {
                    using PublicAoiWorld w = Ready(out EntityHandle[] h);
                    ((IDisposable)Field(Host(w), "dueBook")).Dispose();
                    Throws<ObjectDisposedException>(() => w.AdvancePositions(-1, h, []), "resources");
                });
                PendingCases();
                Scenario("E06-empty", "length mismatch and empty", "no state change", () =>
                {
                    using PublicAoiWorld w = Ready(out EntityHandle[] h);
                    long version = w.PublishedVersion;
                    Result(w.AdvancePositions(20, h, []), "LengthMismatch");
                    Result(w.AdvancePositions(20, [], []), "Empty");
                    Unchanged(w, h, 0, version);
                });
                Scenario("E06-ticket", "T0 subscribed x4 motion to 1000. Empty or malformed at due200", "no consume, no notices", () =>
                {
                    using var w = NewWorld();
                    EntityHandle h = w.Create(801, X(4), Unit);
                    ObserverHandle observer = w.RegisterObserver(View);
                    Equal(w.SetMotion(h, Plan), WriteStatus.Queued, "motion");
                    int count = 0;
                    w.Changed += (o, v, changes) => count++;
                    Equal(w.Tick(0), TickStatus.Published, "initial");
                    long version = w.PublishedVersion;
                    Verify(w.TryGetAppointment(h, out var original) && original.DueTick == 200, "original appointment");
                    Result(w.AdvancePositions(200, [], [X(3)]), "LengthMismatch");
                    Result(w.AdvancePositions(200, [], []), "Empty");
                    Verify(w.TryGetAppointment(h, out var current) && current == original, "ticket retained");
                    Equal(w.GetState(observer, h), Zone.Visible, "observer retained");
                    Equal(w.NowTick, 0L, "clock retained");
                    Equal(w.PublishedVersion, version, "no empty version");
                    Equal(w.ProcessedDueCount, 0L, "not consumed");
                    Equal(count, 0, "no notifications");
                });
                InvalidCases();
                LimitCases();
            }
#endif
        }

        private static void VerifyStores()
        {
            using PublicAoiWorld w = NewWorld();
            IAoiWorld api = w;
            MovementInputStore store = Store(w);
            object published = Field(store, "publishedStates");
            object staged = Field(store, "stagedStates");
            Verify(staged != null && !ReferenceEquals(staged, published), "no alias");
            Equal(published == null, single, "published allocation");
            EntityHandle h = api.Create(33, X(2), Unit);
            Verify(!api.TryFindById(33, out _), "not yet visible");
            Equal(api.Tick(0), TickStatus.Published, "identity install");
            HostEntitySnapshot held = Read(w, h);
            Equal(api.SetPosition(h, X(3)), WriteStatus.Queued, "pending");
            Equal(Read(w, h).X, 2d, "before commit");
            api.AbortPending();
            Equal(Read(w, h).X, 2d, "after abort");
            Equal(api.SetPosition(h, X(6)), WriteStatus.Queued, "next move");
            Equal(api.Tick(20), TickStatus.Published, "consume");
            Equal(held.X, 2d, "old copy");
            Equal(Read(w, h).X, 6d, "current copy");
            Equal(((IDictionary)staged).Count, 1, "active map");
            if (!single)
            {
                Equal(((IDictionary)published).Count, 1, "legacy published map");
            }
        }

        private static void Standalone()
        {
            var movement = new MovementInputStore(new WorldSession(7401, ++nextSession));
            EntityHandle h = movement.Create(99, X(3), Unit);
            Verify(!movement.TryGetPublished(h, out _), "create private");
            movement.Commit();
            Equal(movement.SetPosition(h, X(4)), WriteStatus.Queued, "stage");
            Verify(movement.TryGetPublished(h, out EntitySnapshot old) && old.Position == X(3), "published stays old");
            movement.AbortPending();
            Verify(movement.TryGetLatest(h, out EntitySnapshot current) && current.Position == X(3), "standalone abort");
            Verify(Field(movement, "publishedStates") != null &&
                !ReferenceEquals(Field(movement, "publishedStates"), Field(movement, "stagedStates")), "two maps");
        }

        /// <summary>输入及真值逐项按世界表重算。格成员以集合比较，净通知另按原序核查。</summary>
        private static void ExactCell(PublicAoiWorld w, CellKey cell, params EntityHandle[] expected)
        {
            EntityHandle[] list = new EntityHandle[8];
            var result = w.ReadPublishedCell(cell, list);
            Equal(result, new ReadCount(ReadStatus.Complete, expected.Length, expected.Length, w.PublishedVersion), "read " + cell);
            var members = list.Take(result.Written).ToArray();
            Facts.Add(new { cell, members, expected });
            Verify(members.Length == expected.Length && members.ToHashSet().SetEquals(expected), "members " + cell);
        }

        private static CellKey[] ExpectedCells(int i)
        {
            return i switch
            {
                0 => [Cell(0)],
                1 => [Cell(0), Cell(1)],
                _ => [new(IndexLayer.Coarse, -2, -2), new(IndexLayer.Coarse, -1, -2),
                    new(IndexLayer.Coarse, -2, -1), new(IndexLayer.Coarse, -1, -1)]
            };
        }

        private static void ConfirmPlan(PublicAoiWorld w, EntityHandle h)
        {
            Verify(w.TryGetAppointment(h, out var appointment) && appointment.HasProviderTicket, "physical ticket");
            Equal(appointment.DueTick, 220L, "t20 plus 200");
#if SINGLE_PROBE
            CheckProvider(w, appointment, true, "mixed or pending T20");
#endif
            Equal(appointment.MotionRevision, Plan.Revision, "plan revision");
            Verify(w.TryGetCertificate(h, out var cert), "certificate");
            Equal(cert.IssuedTick, 20L, "issued now");
            Equal(cert.ExpiresTick, 220L, "valid through 220");
            Equal(cert.Plan, Plan, "certificate plan");
        }

        private static void StaleReads()
        {
            using PublicAoiWorld w = NewWorld();
            var cached = w.Diagnostics;
            EntityHandle old = w.Create(101, X(4), Unit);
            ObserverHandle observer = w.RegisterObserver(View);
            Equal(w.Tick(0), TickStatus.Published, "initial");
            Equal(w.Remove(old), WriteStatus.Queued, "remove old");
            Equal(w.Tick(20), TickStatus.Published, "remove");
            EntityHandle live = w.Create(101, X(12), Unit);
            Equal(w.Tick(40), TickStatus.Published, "new identity");
            Verify(live.Slot == old.Slot && live.Generation > old.Generation, "same slot newer generation");
            Verify(cached.TryGetDenseRow(live, out var row) && row.Handle == live &&
                cached.TryGetDenseHandle(row.DenseIndex, out var reverse) && reverse == live, "live dense identity");
            foreach (EntityHandle bad in new[] { old, live with { Owner = new WorldSession(live.Owner.WorldId + 9, live.Owner.SessionId) },
                live with { Owner = new WorldSession(live.Owner.WorldId, live.Owner.SessionId + 9) } })
            {
                Verify(!cached.TryGetDenseRow(bad, out _), "retired dense row");
                Verify(!w.TryGetPublishedEntity(bad, out _) && !w.TryGetDynamicRoute(bad, out _) &&
                    !w.TryGetAppointment(bad, out _) && !w.TryGetCertificate(bad, out _), "wrong identity");
                Equal(w.GetState(observer, bad), Zone.NotFound, "not in subscription");
                Equal(w.SetPosition(bad, X(0)), WriteStatus.InvalidHandle, "rejected write");
            }
            ExactCell(w, Cell(0));
            ExactCell(w, Cell(1), live);
            Equal(w.GetState(observer, live), Zone.Preload, "new occupant");
        }

        private static void Ordinary()
        {
            using PublicAoiWorld w = Ready(out EntityHandle[] h);
            long version = w.PublishedVersion;
            Position[] p = { Seed[0], X(7.375), new Position(-7.875, 0, -8) };
            var original = h.ToArray();
            Move(w, 20, h, p);
            Array.Clear(h);
            h = original;
            Equal(w.PendingStagedCount, 0, "no own pending");
            Equal(w.PublishedVersion, version + 1, "incremented once");
            for (int i = 0; i < h.Length; i++)
            {
                Position expected = p[i];
                p[i] = default;
                HostEntitySnapshot now = Read(w, h[i]);
                Equal(now.X, expected.X, "x copied");
                Equal(now.Z, expected.Z, "z copied");
                Equal(now.PoseVersion, 2L, "pose once");
                Equal(now.ShapeVersion, 1L, "shape fixed");
                Verify(now.RegisteredCells.Length == ExpectedCells(i).Length &&
                    now.RegisteredCells.ToHashSet().SetEquals(ExpectedCells(i)), "exact physical cells");
                Verify(!now.HasPlan && !now.HasCertificate && !w.TryGetAppointment(h[i], out _), "no spurious prediction");
                Verify(w.TryGetDynamicRoute(h[i], out var route) && route == DynamicRoute.Fine, "route");
            }
            ExactCell(w, Cell(0), h[0], h[1]);
            ExactCell(w, Cell(1), h[1]);
            foreach (CellKey cell in ExpectedCells(2))
            {
                ExactCell(w, cell, h[2]);
            }
            Equal(w.ObserverCount, 0, "unchanged observers");
            Equal(w.Diagnostics.CallbackBatchCount, 0L, "no callback");
        }

        private static void Mixed()
        {
            using PublicAoiWorld w = Ready(out EntityHandle[] h);
            long v = w.PublishedVersion;
            Rotation rotation = new(0, Math.Sqrt(.5), 0, Math.Sqrt(.5));
            ShapeConfig box = Unit with { Size = new Position(2, 1, 2) };
            foreach (int x in new[] { 4, 5, 6 })
            {
                Equal(w.SetPosition(h[0], X(x)), WriteStatus.Queued, "position");
            }
            Equal(w.SetPosition(h[0], X(double.NaN)), WriteStatus.InvalidInput, "invalid position");
            Equal(w.SetOrientation(h[0], rotation), WriteStatus.Queued, "orientation");
            Equal(w.SetShape(h[0], box), WriteStatus.Queued, "shape");
            Equal(w.SetMotion(h[0], Plan), WriteStatus.Queued, "motion");
            Verify(w.TryGetDynamicRoute(h[0], out DynamicRoute route), "known route");
            long beforeRoute = w.LayerRouterVersion;
            LayerDecision result = w.UpdateLayerCoverage(h[0], new[] { new BakedCell(0, 0) });
            Equal(result, new LayerDecision(beforeRoute, LayerRouteStatus.Unchanged, route, false, 0, 0, 0, 0), "layer");
            Equal(w.PendingStagedCount, 7, "logical commands");
            Equal(w.Tick(0), TickStatus.Unchanged, "same tick");
            Equal(w.Tick(-1), TickStatus.Backwards, "backwards");
            Equal(w.CommitPending().Status, HostBatchStatus.Unchanged, "query only");
            Unchanged(w, h, 0, v);
            Equal(w.Tick(20), TickStatus.Published, "one mixed tick");
            HostEntitySnapshot after = Read(w, h[0]);
            Equal(after.PoseVersion, 5L, "count merged poses");
            Equal(after.ShapeVersion, 2L, "shape update");
            Equal(after.Shape, box, "shape");
            Equal(after.Orientation, rotation, "yaw");
            Equal(after.X, 6d, "last position");
            Verify(after.HasPlan && after.Plan == Plan, "new plan");
            ConfirmPlan(w, h[0]);
            Verify(after.RegisteredCells.SequenceEqual(ExpectedCells(0)), "new extent in cell0");
            ExactCell(w, Cell(0), h[0], h[1]);
            ExactCell(w, Cell(1), h[1]);
            for (int i = 1; i < 3; i++)
            {
                HostEntitySnapshot untouched = Read(w, h[i]);
                Equal(new Position(untouched.X, untouched.Y, untouched.Z), Seed[i], "untouched position");
                Verify(untouched.RegisteredCells.ToHashSet().SetEquals(ExpectedCells(i)) &&
                    !untouched.HasPlan && untouched.Shape == Unit, "untouched fields");
            }
            Equal(w.PublishedVersion, v + 1, "one version");
            Equal(Read(w, h[1]).PoseVersion, 1L, "unaffected e1");
            Equal(Read(w, h[2]).PoseVersion, 1L, "unaffected e2");
        }

        private static void Rebirth()
        {
            using PublicAoiWorld w = Ready(out EntityHandle[] h);
            Equal(w.Remove(h[1]), WriteStatus.Queued, "remove");
            Equal(w.Tick(40), TickStatus.Published, "removed");
            Verify(!w.TryFindById(11, out _) && !w.TryGetPublishedEntity(h[1], out _), "old identity gone");
            EntityHandle born = w.Create(11, X(1), Unit);
            Equal(w.Tick(60), TickStatus.Published, "reborn");
            Equal(born.Slot, h[1].Slot, "first available");
            Verify(born.Generation > h[1].Generation, "new generation");
            Verify(w.TryFindById(11, out EntityHandle live) && live == born, "new mapping");
            Equal(w.SetPosition(h[1], X(5)), WriteStatus.InvalidHandle, "old handle refused");
            HostEntitySnapshot state = Read(w, born);
            Equal(state.PoseVersion, 1L, "new pose");
            Equal(state.ShapeVersion, 1L, "new shape");
        }

        private static void Abort()
        {
            using PublicAoiWorld w = Ready(out EntityHandle[] h);
            long version = w.PublishedVersion;
            EntityHandle cancelled = w.Create(99, X(4), Unit);
            Equal(w.SetPosition(h[0], X(5)), WriteStatus.Queued, "queue");
            w.AbortPending();
            Unchanged(w, h, 0, version);
            EntityHandle next = w.Create(99, X(4), Unit);
            Verify(next.Slot == cancelled.Slot && next.Generation > cancelled.Generation, "generation monotone");
            Equal(w.Tick(20), TickStatus.Published, "later create");
            Verify(!w.TryGetPublishedEntity(cancelled, out _), "cancelled invisible");
        }

        private static void ShortReads()
        {
            using PublicAoiWorld w = NewWorld();
            ObserverHandle watcher = w.RegisterObserver(View);
            for (int i = 0; i < 4; i++)
            {
                w.Create(40 + i, X(i < 2 ? 4 : 12), Unit);
            }
            Equal(w.Tick(0), TickStatus.Published, "initial");
            var sentinel = new EntityHandle(new WorldSession(9, 9), 99, 42);
            var one = new[] { sentinel };
            ReadCount shortRead = new(ReadStatus.InsufficientCapacity, 2, 0, w.PublishedVersion);
            Equal(w.GetVisible(watcher, one), shortRead, "visible capacity");
            Equal(one[0], sentinel, "visible zero writes");
            Equal(w.GetPreload(watcher, one), shortRead, "preload capacity");
            Equal(one[0], sentinel, "preload zero writes");
            Equal(w.ReadPublishedCell(Cell(0), one), shortRead, "cell capacity");
            Equal(one[0], sentinel, "cell zero writes");
        }

#if CANDIDATE
        /// <summary>制造合法外读重入和兼容准备拒绝，区分同为 Unchanged 的两条路径。</summary>
        private sealed class Classifier : IViewFootprint
        {
            public long Version => 1;
            internal PublicAoiWorld World;
            internal bool Fail;
            internal bool Reentered;
            internal bool Refused = true;

            public RegionCellRelation ClassifyCell(ViewRect cell)
            {
                if (Fail)
                {
                    throw new ArgumentException("preparation refuses");
                }
                if (World != null)
                {
                    Reentered = true;
                    Refused &= World.Tick(-1) == TickStatus.Reentrant &&
                        World.AdvancePositions(-1, [], new[] { X(1) }).Status.ToString() == "Reentrant";
                }
                return RegionCellRelation.Inside;
            }
        }

        private static void PendingCases()
        {
            foreach (string key in new[] { "create", "remove", "position", "motion", "observer", "layer", "static" })
            {
                Scenario("E05-live-" + key, key + " then direct(t20)", "Pending before length then old Tick", () =>
                {
                    using PublicAoiWorld w = Ready(out EntityHandle[] h);
                    EntityHandle created = default;
                    ObserverHandle watcher = default;
                    switch (key)
                    {
                        case "create":
                            created = w.Create(99, X(4), Unit);
                            Verify(created != default, key);
                            break;
                        case "remove":
                            Equal(w.Remove(h[0]), WriteStatus.Queued, key);
                            break;
                        case "position":
                            Equal(w.SetPosition(h[1], X(7)), WriteStatus.Queued, key);
                            break;
                        case "motion":
                            Equal(w.SetMotion(h[0], Plan), WriteStatus.Queued, key);
                            break;
                        case "observer":
                            watcher = w.RegisterObserver(View);
                            Verify(watcher != default, key);
                            break;
                        case "layer":
                            Equal(w.StageLayerCoverage(h[0], new[] { new BakedCell(1, 0) }), WriteStatus.Queued, key);
                            break;
                        case "static":
                            Equal(w.ImportStatic(new Scene()), WriteStatus.Queued, key);
                            break;
                    }
                    long v = w.PublishedVersion;
                    Result(w.AdvancePositions(20, h, []), "Pending");
                    Result(w.AdvancePositions(20, h, Seed), "Pending");
                    Equal(w.PendingStagedCount, 1, "preserved");
                    Unchanged(w, h, 0, v);
                    Equal(w.Tick(20), TickStatus.Published, "consume old batch");
                    Equal(w.PendingStagedCount, 0, "consumed once");
                    Equal(w.PublishedVersion, v + 1, "one publication");
                    switch (key)
                    {
                        case "create":
                            Verify(w.TryFindById(99, out var born) && born == created, "same reservation");
                            Equal(Read(w, created).X, 4d, "created position");
                            break;
                        case "remove":
                            Verify(!w.TryFindById(10, out _) && !w.TryGetPublishedEntity(h[0], out _), "removed");
                            break;
                        case "position":
                            Equal(Read(w, h[1]).X, 7d, "queued position");
                            Equal(Read(w, h[1]).PoseVersion, 2L, "one pose");
                            break;
                        case "motion":
                            ConfirmPlan(w, h[0]);
                            Verify(Read(w, h[0]).Plan == Plan, "queued plan");
                            break;
                        case "observer":
                            Equal(w.GetState(watcher, h[0]), Zone.Visible, "watcher subscribed");
                            break;
                        case "layer":
                            ExactCell(w, Cell(0), h[1]);
                            ExactCell(w, Cell(1), h[0], h[1]);
                            break;
                        case "static":
                            Verify(w.TryFindStatic(7101, 81, out var key81) && key81.Owner == w.Owner, "installed scene");
                            break;
                    }
                });
            }
            foreach (string key in new[] { "positionOperations", "motionOperations", "pending", "mergedPositionWriteCount",
                "validationCount", "transformCount", "pendingObservers", "pendingRemovedObservers", "reservedObservers",
                "pendingRectangles", "A03", "A18", "publishedBatches", "preparedBatches", "preparedStaticBatches",
                "atomicHostActive", "transactionStaging", "transactionMode", "ClosedWrite", "DirectHost",
                "untrackedObserver", "preparingStatic", "installingStatic", "staticInstalled", "batchApplying",
                "atomicDomains", "liveBefore", "layerBefore", "pendingOps", "pendingMotionRevisions", "validationPage", "pendingIndex" })
            {
                Scenario("E05-isolated-" + key, "one isolated " + key, "Pending, never commit artificial entries", () =>
                {
                    using PublicAoiWorld w = Ready(out EntityHandle[] h);
                    object host = Host(w);
                    var observer = new ObserverHandle(w.Owner, 1, 1);
                    long old = w.PublishedVersion;
                    switch (key)
                    {
                        case "validationPage":
                            w.GetType().GetMethod("StoreTransform", Members).Invoke(w, [h[0], null]);
                            Put(w, "transformCount", 0);
                            Equal((int)Field(w, "validationCount"), 1, "one current validation marker");
                            break;
                        case "pendingIndex":
                            ((IDictionary)Field(Store(w), "pendingIndex")).Add(h[0], 0);
                            break;
                        case "untrackedObserver":
                            Put(w, key, observer);
                            break;
                        case "preparingStatic":
                        case "installingStatic":
                        case "staticInstalled":
                            Put(w, key, true);
                            break;
                        case "atomicDomains":
                            Put(host, key, Enum.ToObject(Field(host, key).GetType(), 1));
                            break;
                        case "DirectHost":
                            object safety = Field(host, "safety");
                            safety.GetType().GetProperty(key, Members).SetValue(safety, true);
                            break;
                        case "liveBefore":
                        case "layerBefore":
                        case "pendingMotionRevisions":
                            object map = Field(host, key);
                            ((IDictionary)map).Add(h[0], DefaultArgument(map.GetType().GetGenericArguments()[1]));
                            break;
                        case "pendingOps":
                            ((IList)Field(host, key)).Add(null);
                            break;
                        case "positionOperations":
                        case "motionOperations":
                        case "pending":
                        case "preparedStaticBatches":
                            object list = Field(w, key);
                            ((IList)list).Add(DefaultArgument(list.GetType().GetGenericArguments()[0]));
                            break;
                        case "mergedPositionWriteCount":
                        case "validationCount":
                        case "transformCount":
                            Put(w, key, 1);
                            break;
                        case "pendingObservers":
                        case "pendingRemovedObservers":
                            ((HashSet<ObserverHandle>)Field(w, key)).Add(observer);
                            break;
                        case "reservedObservers":
                            ((List<ObserverHandle>)Field(w, key)).Add(observer);
                            break;
                        case "pendingRectangles":
                            Type table = w.GetType().GetField(key, Members).FieldType;
                            var rectangles = (IDictionary)Activator.CreateInstance(table);
                            rectangles.Add(observer, DefaultArgument(table.GetGenericArguments()[1]));
                            Put(w, key, rectangles);
                            break;
                        case "ClosedWrite":
                            Put(host, key, true);
                            break;
                        case "A03":
                            Equal(Store(w).SetPosition(h[0], Seed[0]), WriteStatus.Queued, "stage maintenance");
                            break;
                        case "A18":
                            Equal(((SpatialPublication)Field(host, "publication")).Stage(new CellDelta(h[0], Cell(9), true)),
                                WriteStatus.Queued, "stage delta");
                            break;
                        case "publishedBatches":
                        case "preparedBatches":
                            ((IList)Field(host, key)).Add(new PublishedObserverBatch(observer, 1, Array.Empty<ZoneChange>()));
                            break;
                        case "transactionMode":
                            Put(Store(w), key, true);
                            break;
                        default:
                            Put(host, key, true);
                            break;
                    }
                    Result(w.AdvancePositions(20, h, Seed), "Pending");
                    Result(w.AdvancePositions(20, h, []), "Pending");
                    if (key == "ClosedWrite")
                    {
                        Verify((bool)Field(host, key), "busy flag preserved");
                        Put(host, key, false);
                    }
                    if (key is "preparingStatic" or "installingStatic" or "staticInstalled")
                    {
                        Put(w, key, false);
                    }
                    if (key == "untrackedObserver")
                    {
                        Put(w, key, default(ObserverHandle));
                    }
                    Equal(w.PublishedVersion, old, "isolated version");
                    Equal(w.NowTick, 0L, "isolated clock");
                    if (key == "reservedObservers")
                    {
                        ((IList)Field(w, key)).Clear();
                    }
                });
            }
        }

        private static void InvalidCases()
        {
            foreach (bool remove in new[] { false, true })
            {
                Scenario("E07-pre-" + remove, "pending create/abort or remove/tick", "Pending then InvalidHandle", () =>
                {
                    using PublicAoiWorld w = Ready(out EntityHandle[] h);
                    EntityHandle invalid = remove ? h[0] : w.Create(99, X(4), Unit);
                    if (remove)
                    {
                        Equal(w.Remove(invalid), WriteStatus.Queued, "pending removal");
                    }
                    Result(w.AdvancePositions(1, new[] { invalid }, new[] { X(4) }), "Pending");
                    if (remove)
                    {
                        Equal(w.Tick(1), TickStatus.Published, "remove");
                    }
                    else
                    {
                        w.AbortPending();
                    }
                    Result(w.AdvancePositions(2, new[] { invalid }, new[] { X(4) }), "InvalidItem", 0, WriteStatus.InvalidHandle);
                });
            }
            foreach (int index in new[] { 0, 1, 2 })
            {
                foreach (string invalid in new[] { "retired", "aborted", "nonwritable" })
                {
                    Scenario($"E07-{invalid}-{index}", $"x13,14,15; index {index} is {invalid}, same-slot new occupant included when issued",
                        $"InvalidItem/{index}/InvalidHandle, no prefix or commit", () =>
                        {
                            using var w = Ready(out EntityHandle[] h);
                            EntityHandle bad = h[index];
                            if (invalid == "retired")
                            {
                                Equal(w.Remove(bad), WriteStatus.Queued, "retire");
                                Equal(w.Tick(1), TickStatus.Published, "retired");
                                h[index] = w.Create(10 + index, Seed[index], Unit);
                                Equal(w.Tick(2), TickStatus.Published, "reborn");
                            }
                            else if (invalid == "aborted")
                            {
                                bad = w.Create(199, Seed[index], Unit);
                                w.AbortPending();
                                h[index] = w.Create(199, Seed[index], Unit);
                                Equal(w.Tick(2), TickStatus.Published, "new generation");
                            }
                            else
                            {
                                Verify(Store(w).Handles.StageRemove(bad), "only A01 staged");
                                Verify(Store(w).Handles.TryResolveCommitted(bad, out _) &&
                                    !Store(w).Handles.TryResolveWritable(bad, out _), "published but not writable");
                            }
                            EntityHandle[] test = h.ToArray();
                            if (invalid != "nonwritable")
                            {
                                Verify(h[index].Slot == bad.Slot && h[index].Generation > bad.Generation, "real old generation");
                                test[index == 0 ? 1 : 0] = h[index];
                            }
                            test[index] = bad;
                            long time = w.NowTick;
                            long version = w.PublishedVersion;
                            Facts.Add(new { test, bad, valid = h });
                            Result(w.AdvancePositions(20, test, [X(13), X(14), X(15)]), "InvalidItem", index, WriteStatus.InvalidHandle);
                            if (invalid == "nonwritable")
                            {
                                Store(w).Handles.AbortPending();
                            }
                            Unchanged(w, h, time, version);
                        });
                }
                foreach (string kind in new[] { "owner", "session", "generation", "negative", "outside", "default", "badHandle",
                    "NaN", "positiveInfinity", "negativeInfinity", "range", "duplicate", "badDuplicate" })
                {
                    if (index == 0 && kind.EndsWith("uplicate", StringComparison.Ordinal))
                    {
                        continue;
                    }
                    Scenario((kind is "owner" or "session" or "generation" or "negative" or "outside" or "default" or "badHandle" ?
                        "E07-" : "E08-") + kind + "-" + index, $"x13,14,15; {kind} at {index}, following item invalid if present",
                        $"InvalidItem/{index}/" + (kind == "duplicate" ? "Conflict" : kind is "NaN" or "positiveInfinity"
                        or "negativeInfinity" or "range" or "badDuplicate" ? "InvalidInput" : "InvalidHandle"), () =>
                    {
                        using PublicAoiWorld w = Ready(out EntityHandle[] live);
                        EntityHandle[] h = live.ToArray();
                        Position[] pos = { X(13), X(14), X(15) };
                        EntityHandle a = h[index];
                        WriteStatus code = WriteStatus.InvalidHandle;
                        switch (kind)
                        {
                            case "owner":
                                h[index] = a with { Owner = new WorldSession(a.Owner.WorldId + 1, a.Owner.SessionId) };
                                break;
                            case "session":
                                h[index] = a with { Owner = new WorldSession(a.Owner.WorldId, a.Owner.SessionId + 1) };
                                break;
                            case "generation":
                                h[index] = a with { Generation = a.Generation + 1 };
                                break;
                            case "negative":
                                h[index] = a with { Slot = -1 };
                                break;
                            case "outside":
                                h[index] = a with { Slot = int.MaxValue };
                                break;
                            case "badHandle":
                                pos[index] = X(double.NaN);
                                h[index] = default;
                                break;
                            case "default":
                                h[index] = default;
                                break;
                            case "duplicate":
                                h[index] = h[0];
                                code = WriteStatus.Conflict;
                                break;
                            case "badDuplicate":
                                h[index] = h[0];
                                pos[index] = X(double.NaN);
                                code = WriteStatus.InvalidInput;
                                break;
                            default:
                                pos[index] = X(kind switch
                                {
                                    "NaN" => double.NaN,
                                    "positiveInfinity" => double.PositiveInfinity,
                                    "negativeInfinity" => double.NegativeInfinity,
                                    _ => double.MaxValue
                                });
                                code = WriteStatus.InvalidInput;
                                break;
                        }
                        if (index < 2)
                        {
                            h[index + 1] = default;
                        }
                        long v = w.PublishedVersion;
                        Facts.Add(new { h, xyzBits = pos.Select(v => new[] { BitConverter.DoubleToInt64Bits(v.X),
                            BitConverter.DoubleToInt64Bits(v.Y), BitConverter.DoubleToInt64Bits(v.Z) }).ToArray() });
                        Result(w.AdvancePositions(20, h, pos), "InvalidItem", index, code);
                        Unchanged(w, live, 0, v);
                        Result(w.AdvancePositions(20, live, Seed), "Published");
                    });
                }
            }
            Scenario("E08-shape", "noncentral box near final representable X cell", "invalid placement with current orientation", () =>
            {
                using PublicAoiWorld w = NewWorld();
                ShapeConfig shape = Unit with { LocalCenter = new Position(0, 0, 12) };
                EntityHandle h = w.Create(1, X(4), shape);
                Equal(w.SetOrientation(h, new Rotation(0, Math.Sqrt(.5), 0, Math.Sqrt(.5))), WriteStatus.Queued, "yaw");
                Equal(w.Tick(0), TickStatus.Published, "init");
                Result(w.AdvancePositions(20, new[] { h }, new[] { X(8d * int.MaxValue + 4) }), "InvalidItem", 0, WriteStatus.InvalidInput);
                Equal(Read(w, h).X, 4d, "old value");
            });
        }

        private static void LimitCases()
        {
            foreach (int index in new[] { -1, 0, 1, 2 })
            {
                foreach (bool invalid in new[] { false, true })
                {
                    Scenario($"E09-limit-{index}-{invalid}", "max version and optional trailing error", "reject before all writes", () =>
                    {
                        using PublicAoiWorld w = Ready(out EntityHandle[] h);
                        SetVersion(w, h, index, long.MaxValue);
                        Position[] positions = Seed.ToArray();
                        long version = w.PublishedVersion;
                        if (invalid)
                        {
                            positions[2] = X(double.NaN);
                            Result(w.AdvancePositions(20, h, positions), "InvalidItem", 2, WriteStatus.InvalidInput);
                        }
                        else
                        {
                            Result(w.AdvancePositions(20, h, positions), "VersionExhausted");
                        }
                        Equal(w.NowTick, 0L, "clock unchanged");
                        Equal(w.PublishedVersion, version, "no version wrap");
                        for (int i = 0; i < h.Length; i++)
                        {
                            Equal(Read(w, h[i]).PoseVersion, i == index ? long.MaxValue : 1L, "pose unchanged");
                        }
                    });
                }
            }
            foreach (int index in new[] { -1, 0 })
            {
                Scenario("E09-last-" + index, "same coordinate at Max-1", "max once then reject", () =>
                {
                    using PublicAoiWorld w = Ready(out EntityHandle[] h);
                    SetVersion(w, h, index, long.MaxValue - 1);
                    if (index < 0)
                    {
                        object dispatcher = Field(Host(w), "dispatcher");
                        Put(dispatcher, "<LastPublishedVersion>k__BackingField", long.MaxValue - 1);
                    }
                    Result(w.AdvancePositions(20, [h[0]], [Seed[0]]), "Published");
                    Equal(index < 0 ? w.PublishedVersion : Read(w, h[0]).PoseVersion, long.MaxValue, "max reached");
                    Result(w.AdvancePositions(21, [h[0]], [Seed[0]]), "VersionExhausted");
                });
            }
            Scenario("E09-wrap", "validation page MaxValue then duplicate", "reset to 1 and detect repeated identity", () =>
            {
                using PublicAoiWorld w = Ready(out EntityHandle[] h);
                Put(w, "validationBatch", int.MaxValue);
                Result(w.AdvancePositions(20, [h[0]], [Seed[0]]), "Published");
                Equal((int)Field(w, "validationBatch"), 1, "batch wrap");
                Result(w.AdvancePositions(21, [h[1], h[1]], [X(1), X(2)]), "InvalidItem", 1, WriteStatus.Conflict);
                Result(w.AdvancePositions(21, h, Seed), "Published");
            });
        }

        private static void SetVersion(PublicAoiWorld world, EntityHandle[] handles, int index, long value)
        {
            if (index < 0)
            {
                Put(Field(Host(world), "publication"), "<PublishedVersion>k__BackingField", value);
                return;
            }
            var map = (Dictionary<EntityHandle, EntitySnapshot>)Field(Store(world), "stagedStates");
            map[handles[index]] = map[handles[index]] with { PoseVersion = value };
        }
#endif
    }
}
