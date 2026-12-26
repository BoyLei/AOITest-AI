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
        /// <summary>同时核对停用后的公开边界、清理标志及真正被清掉的对象。提前保留宿主供取证。</summary>
        private sealed class Lifetime
        {
            internal readonly PublicAoiWorld World;
            internal readonly PublicFacadeDiagnostics Cached;
            internal readonly object Original;
            internal readonly object Book;
            internal readonly MovementInputStore Movement;
            internal readonly SpatialPublication Publication;

            internal Lifetime(PublicAoiWorld w)
            {
                World = w;
                Original = Host(w);
                Book = Field(Original, "dueBook");
                Movement = Store(w);
                Cached = w.Diagnostics;
                Publication = (SpatialPublication)Field(Original, "publication");
                Verify(Field(Field(Original, "dispatcher"), "PreparedMemberFlow") is Delegate, "initial flow attached");
                Verify(!Flag(Original, "disposed") && !Flag(Book, "disposed"), "initial resources alive");
            }

            internal void Closed(Exception failure, bool walk)
            {
                var info = (System.Runtime.ExceptionServices.ExceptionDispatchInfo)Field(World, "firstFault");
                Verify(ReferenceEquals(failure, info.SourceException), "stored first failure");
                Exception blocked = Failure(() => _ = World.NowTick);
                Verify(blocked?.GetType() == typeof(InvalidOperationException) &&
                    ReferenceEquals(blocked.InnerException, failure), "first failure precedes closed-write status");
                Throws<InvalidOperationException>(() => _ = World.Diagnostics, "fresh diagnostics blocked");
                Throws<InvalidOperationException>(() => _ = Cached.DenseRowCount, "stored diagnostic blocked");
                Throws<InvalidOperationException>(() => _ = World.PublishedVersion, "version blocked");
                Throws<InvalidOperationException>(() => World.Tick(400), "compatibility permanently closed");
                Throws<InvalidOperationException>(() => World.AdvancePositions(400, [], []), "direct permanently closed");
                Throws<InvalidOperationException>(() => World.AbortPending(), "abort blocked");
                Throws<InvalidOperationException>(() => World.Create(99, X(4), Unit), "new write blocked");
                Throws<InvalidOperationException>(() => World.TryFindById(99, out _), "id lookup blocked");
                Throws<InvalidOperationException>(() => World.Tick(401), "no unlock");
                if (walk)
                {
                    WalkClosedWorld(World, Cached, typeof(InvalidOperationException));
                }
            }

            internal void Released(Trace t)
            {
                Verify(Flag(World, "disposed") && Flag(World, "hostReleased") && Host(World) == null, "world released");
                Verify(Field(Cached, "world") == null, "cached diagnostics retired");
                Verify(Flag(World, "callbacksCleared") && Field(World, "changed") == null &&
                    Field(World, "staticChanged") == null && ((Array)Field(World, "staticChangedCallbacks")).Length == 0,
                    "callback references gone");
                Verify(Flag(World, "reservationsCleared") && Size(World, "reservedObservers") == 0 &&
                    (ObserverHandle)Field(World, "untrackedObserver") == default, "reservations released");
                Verify(Flag(World, "pendingCleared") && Size(World, "pending") == 0 && Size(World, "positionOperations") == 0 &&
                    Size(World, "motionOperations") == 0 && Field(World, "pendingRectangles") == null &&
                    Size(World, "pendingRemovedObservers") == 0 && Size(World, "pendingObservers") == 0 &&
                    ((Array)Field(World, "validationPages")).Length == 0 &&
                    ((Array)Field(World, "transformPages")).Length == 0, "no pending work");
                Verify(Size(World, "preparedStaticBatches") == 0 && Size(Original, "publishedBatches") == 0 &&
                    Size(Original, "preparedBatches") == 0, "undelivered batches drained");
                Verify(!Publication.HasPending, "no A18 deferred work");
                Verify(Flag(Original, "disposed") && Flag(Original, "flowDetached") &&
                    Flag(Original, "hostQueuesCleared") && Flag(Original, "wheelReleased"), "host fully released");
                Verify(Field(Field(Original, "dispatcher"), "PreparedMemberFlow") == null, "no member flow subscription");
                Verify(Flag(Book, "disposed") && Size(Book, "appointments") == 0 && Size(Book, "pendingDue") == 0,
                    "deadline book really released");
                Equal(Size(Movement.Handles, "working"), 0, "no unfinished A01 binding");
                PoolsReleased(World);
                World.Dispose();
                World.Dispose();
                foreach (string name in new[] { "cleanup.callbacks", "cleanup.reservations", "cleanup.pending",
                    "host.detached", "host.queues", "due.dispose", "wheel.clear", "host.wheel", "host.complete",
                    "cleanup.hostDone", "cleanup.complete" })
                {
                    t.Times(name, 1);
                }
                t.Before("due.dispose", "wheel.clear");
                t.Before("wheel.clear", "host.complete");
                t.Before("cleanup.hostDone", "cleanup.complete");
                t.Times("host.rollback", 0);
            }
        }

        private static int Size(object container, string name)
        {
            object value = Field(container, name);
            return (int)value.GetType().GetProperty("Count", Members).GetValue(value);
        }

        private static bool Flag(object instance, string name) => (bool)Field(instance, name);

        private static void RunAdmissions()
        {
            Scenario("D01-normal", "reject invalid import, unload, create, remove and observer before mutation",
                "no change; both entries available", InvalidWrites);
            Scenario("D01-first-page", "reserve id in a fresh empty world, first transform page allocated before enqueue",
                "real page appears, no committed id, both entries fail closed", FirstPage);
            Scenario("D01-default-create", "default C injected after identity reservation, before queue",
                "original behavior, pending reservation discarded by explicit Abort", OriginalReservation);
            foreach (string label in new[] { "import.staged", "import.queued", "unload.staged", "unload.queued",
                "create.reserved", "create.capacity", "create.queued", "create.transform", "remove.reserved",
                "remove.queued", "remove.transform", "observer.reserved", "observer.transferred", "observer.mapped",
                "observer.queued", "position.added", "position.queued", "position.marker", "motion.added", "motion.queued",
                "validation.marker", "orientation.mapped", "shape.mapped", "invalidate.mapped", "rectangle.added",
                "observer.removing", "observer.removed" })
            {
                string key = label.Split('.')[0];
                bool firstFive = key is "import" or "unload" or "create" or "remove" ||
                    key == "observer" && label is not ("observer.removing" or "observer.removed");
                Scenario((firstFive ? "D01-" : "D02-") + label, "fault immediately at " + label,
                    "same exception; no commit; both entries and cached diagnostics fail; release once",
                    () => Admission(label));
            }
        }

        private static void InvalidWrites()
        {
            using PublicAoiWorld w = Ready(out var h);
            var t = new Trace();
            Equal(w.ImportStatic(null), WriteStatus.InvalidInput, "null scene");
            Equal(w.UnloadStatic(977), WriteStatus.InvalidInput, "scene absent");
            Equal(w.Create(99, X(double.NaN), Unit), default, "position malformed");
            Equal(w.Remove(default), WriteStatus.InvalidHandle, "invalid entity");
            ViewSpec invalid = View with { Visible = new ViewRect(1, 0, -1, 1) };
            Equal(w.RegisterObserver(invalid), default, "invalid view");
            t.Times("import.staged", 0);
            t.Times("unload.queued", 0);
            t.Times("create.reserved", 0);
            t.Times("remove.reserved", 0);
            t.Times("observer.reserved", 0);
            Equal(w.PendingStagedCount, 0, "no side effects");
            Equal(Size(Store(w).Handles, "working"), 0, "no preallocation");
            Equal(w.SetPosition(h[1], X(12)), WriteStatus.Queued, "valid earlier write");
            Equal(w.SetPosition(h[0], X(double.NaN)), WriteStatus.InvalidInput, "invalid position");
            Equal(w.SetMotion(h[0], Plan with { Revision = -1 }), WriteStatus.InvalidInput, "invalid plan");
            Equal(w.UpdateObserver(default, View), WriteStatus.InvalidHandle, "invalid observer");
            Equal(w.RemoveObserver(default), WriteStatus.InvalidHandle, "invalid removal");
            Equal(w.SetOrientation(h[0], default), WriteStatus.InvalidInput, "invalid rotation");
            Equal(w.SetShape(h[0], default), WriteStatus.InvalidInput, "invalid shape");
            Equal(w.InvalidateMotion(default), WriteStatus.InvalidHandle, "invalid invalidate");
            Equal(w.PendingStagedCount, 1, "existing work preserved");
            Equal(w.Tick(20), TickStatus.Published, "commit existing work once");
            Equal(Read(w, h[1]).X, 12d, "preserved movement");
            Move(w, 40, [h[1]], [X(20)]);
            Equal(Read(w, h[1]).PoseVersion, 3L, "direct remains usable");
        }

        private static void FirstPage()
        {
            using PublicAoiWorld w = NewWorld();
            Equal(w.Tick(0), TickStatus.Unchanged, "healthy empty world");
            var life = new Lifetime(w);
            Equal(((Array)Field(w, "transformPages")).Length, 0, "no warm page");
            var t = new Trace("create.capacity");
            t.Snapshot = () =>
            {
                Array pages = (Array)Field(w, "transformPages");
                Verify(pages.Length == 1 && pages.GetValue(0) is Array page && page.Length > 0, "allocated first page");
                Equal(Size(life.Movement.Handles, "working"), 1, "identity already reserved");
                Equal(Size(w, "pending"), 0, "queue still empty");
            };
            t.CheckFirst(Failure(() => w.Create(99, X(4), Unit)));
            Verify(!life.Movement.Handles.TryFindById(99, out _), "no orphan committed identity");
            t.Times("id.commit", 0);
            life.Closed(t.First, false);
            life.Released(t);
        }

        private static void OriginalReservation()
        {
            using PublicAoiWorld w = NewWorld(true);
            EntityHandle h = w.Create(10, X(4), Unit);
            Equal(w.Tick(0), TickStatus.Published, "start");
            var t = new Trace("create.reserved");
            t.CheckFirst(Failure(() => w.Create(99, X(4), Unit)));
            Equal(w.PendingStagedCount, 0, "empty legacy queue");
            Equal(Size(Store(w).Handles, "working"), 1, "legacy booking exists");
            Verify(!w.TryFindById(99, out _), "not publicly committed");
            w.AbortPending();
            Equal(Size(Store(w).Handles, "working"), 0, "legacy explicit abort");
            Equal(w.Tick(20), TickStatus.Unchanged, "legacy stays available");
            Result(w.AdvancePositions(40, [h], [X(5)]), "WrongMode");
        }

        private static void Admission(string label)
        {
            using PublicAoiWorld w = Ready(out var h);
            ObserverHandle observer = w.RegisterObserver(View);
            Equal(w.ImportStatic(new Scene()), WriteStatus.Queued, "existing scene");
            Equal(w.Tick(1), TickStatus.Published, "observer and scene");
            var held = Read(w, h[0]);
            var life = new Lifetime(w);
            object ids = life.Movement.Handles;
            long Issued() => (long)Field(((Array)Field(ids, "slots")).GetValue(3), "LastIssued");
            long initialGeneration = Issued();
            long atFault = 0;
            int unfinished = -1;
            int queue = -1;
            var t = new Trace(label);
            t.Snapshot = () =>
            {
                atFault = Issued();
                unfinished = Size(ids, "working");
                queue = Size(w, "pending");
                Facts.Add(new { label, initialGeneration, atFault, unfinished, queue,
                    reservations = Size(w, "reservedObservers"), transient = (ObserverHandle)Field(w, "untrackedObserver"),
                    positions = Size(w, "positionOperations"), motion = Size(w, "motionOperations"),
                    stagedObservers = Size(w, "pendingObservers"), removedObservers = Size(w, "pendingRemovedObservers") });
            };
            Action submit = label switch
            {
                "import.staged" or "import.queued" => () => w.ImportStatic(new AdditionalScene()),
                "unload.staged" or "unload.queued" => () => w.UnloadStatic(7101),
                "create.reserved" or "create.capacity" or "create.queued" or "create.transform" => () => w.Create(99, X(4), Unit),
                "remove.reserved" or "remove.queued" or "remove.transform" => () => w.Remove(h[0]),
                "observer.removing" or "observer.removed" => () => w.RemoveObserver(observer),
                "observer.reserved" or "observer.transferred" or "observer.mapped" or "observer.queued" => () => w.RegisterObserver(View),
                "position.added" or "position.queued" or "position.marker" => () => w.SetPosition(h[0], X(12)),
                "motion.added" or "motion.queued" or "validation.marker" => () => w.SetMotion(h[0], Plan),
                "rectangle.added" => () => w.UpdateObserver(observer, new ViewSpec(View.Preload, View.Visible)),
                "orientation.mapped" => () => w.SetOrientation(h[0], new Rotation(0, 1, 0, 0)),
                "shape.mapped" => () => w.SetShape(h[0], Unit with { Size = new Position(2, 1, 2) }),
                "invalidate.mapped" => () => w.InvalidateMotion(h[0]),
                _ => throw new ArgumentException(label)
            };
            t.CheckFirst(Failure(submit));
            Verify(Flag(w, "disposed"), "automatic release at method exit");
            if (label.StartsWith("create.", StringComparison.Ordinal))
            {
                Equal(queue, label is "create.reserved" or "create.capacity" ? 0 : 1, "reservation precedes enqueue");
                Equal(unfinished, 1, "true reservation at fault");
                Equal(atFault, initialGeneration + 1, "generation issued");
                Equal(Issued(), atFault, "no generation rewind");
                Verify(!life.Movement.Handles.TryFindById(99, out _), "no orphan committed id");
                Verify(!life.Movement.TryGetLatest(new EntityHandle(h[0].Owner, 3, atFault), out _), "no invented body");
            }
            if (label.StartsWith("remove.", StringComparison.Ordinal))
            {
                Equal(unfinished, 1, "actual remove reservation");
                Verify(life.Movement.Handles.TryFindById(10, out var mapped) && mapped == h[0], "committed generation unchanged");
            }
            bool reserved = label is "observer.reserved" or "observer.transferred" or "observer.mapped" or "observer.queued";
            t.Times("discard.local", label == "observer.reserved" ? 1 : 0);
            t.Times("discard.registered", reserved && label != "observer.reserved" ? 1 : 0);
            t.Times("reservation.released", reserved ? 1 : 0);
            t.Times("id.commit", 0);
            t.Times("id.abort", 1);
            life.Closed(t.First, label == "create.reserved");
            life.Released(t);
            Equal(held.X, 2d, "retained value");
            Equal(held.PoseVersion, 1L, "retained pose");
        }

        /// <summary>与已导入场景使用不同的键，确保 StageImport 真正暂存。</summary>
        private sealed class AdditionalScene : IStaticSceneData
        {
            private readonly Scene inner = new();
            public long SceneId => 7102;
            public int Count => inner.Count;
            public StaticEntity At(int index) => inner.At(index);
            public ReadOnlySpan<BakedCell> OccupiedCells(int index) => inner.OccupiedCells(index);
            public ReadOnlySpan<Position> OriginalVertices(int index) => inner.OriginalVertices(index);
            public ReadOnlySpan<int> OriginalTriangles(int index) => inner.OriginalTriangles(index);
        }
    }
}
#endif
