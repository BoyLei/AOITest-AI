using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Text.Json;
using WorldSpatial.V1.Contracts;
using WorldSpatial.V1.Deadline;
using WorldSpatial.V1.Deadline.EntityDue;
using WorldSpatial.V1.Integration.Deadline;
using WorldSpatial.V1.Integration.PublicFacade;
using WorldSpatial.V1.Membership.LayerRouter;
using WorldSpatial.V1.Ports;
using WorldSpatial.V1.StaticIndex;

namespace WorldSpatial.T04.P01.Independent;

/// <summary>独立验证真实公共外观的准备期几何及版本早拒，不代替晚故障事务测试。</summary>
internal static class Program
{
    private static readonly ShapeConfig small = new(ShapeKind.Sphere, default, default, 0.35, 0);
    private static readonly ShapeConfig box = new(ShapeKind.Box, new Position(0.25, 0, 0), new Position(1.1, 1, 0.6), 0, 0);
    private static readonly Rotation turn = new(0, Math.Sqrt(0.5), 0, Math.Sqrt(0.5));
    private static readonly CellKey[] watchedCells = Enumerable.Range(-1, 6)
        .SelectMany(x => Enumerable.Range(-1, 3).Select(z => new CellKey(IndexLayer.Coarse, x, z))).ToArray();
    private static int count;
    private static int failures;

    private static int Main(string[] args)
    {
        string[] cases = { "legal", "finite-position", "shape", "rotation", "missing-position",
            "missing-shape", "missing-rotation", "missing-remove", "missing-motion", "missing-invalidate",
            "missing-coverage", "removed-target", "duplicate-create", "default-create", "published-create", "foreign-create", "version" };
        if (args.Length != 1 || (args[0] != "all" && !cases.Contains(args[0])))
        {
            Console.Error.WriteLine("Unknown case");
            return 2;
        }
        foreach (string name in cases.Where(name => args[0] == "all" || args[0] == name))
        {
            try
            {
                if (name == "legal")
                {
                    RunLegal();
                }
                else
                {
                    RunFailure(name);
                }
            }
            catch (Exception ex)
            {
                Check(name + ".unexpected", false, ex.ToString());
            }
        }
        Console.WriteLine(JsonSerializer.Serialize(new { summary = true, count, failures }));
        return failures == 0 && count > 0 ? 0 : 1;
    }

    private static void Check(string label, bool passed, string detail = "")
    {
        count++;
        if (!passed)
        {
            failures++;
        }
        Console.WriteLine(JsonSerializer.Serialize(new { label, passed, detail }));
    }

    private static void Need(string label, bool passed, string detail = "")
    {
        Check(label, passed, detail);
        if (!passed)
        {
            throw new InvalidOperationException("Fixture precondition: " + label);
        }
    }

    private static string Json(object value)
    {
        return JsonSerializer.Serialize(value);
    }

    private static FieldInfo Field(object owner, string name)
    {
        return owner.GetType().GetField(name, BindingFlags.NonPublic | BindingFlags.Public | BindingFlags.Instance)
            ?? throw new MissingFieldException(owner.GetType().FullName, name);
    }

    private static object ReadField(object owner, string name)
    {
        return Field(owner, name).GetValue(owner);
    }

    private static string EntityRead(PublicAoiWorld world, EntityHandle entity)
    {
        if (!world.TryGetPublishedEntity(entity, out HostEntitySnapshot state))
        {
            return "absent";
        }
        return Json(new { state.Entity, state.X, state.Y, state.Z, state.Shape, state.Orientation,
            state.PoseVersion, state.ShapeVersion, state.HasPlan, state.Plan, state.FatBounds, state.TightBounds,
            cells = state.RegisteredCells.OrderBy(cell => cell.Layer).ThenBy(cell => cell.X).ThenBy(cell => cell.Z),
            state.ReservationRevision, state.ReservationDueTick, state.HasCertificate, state.Certificate });
    }

    private static string HandleSet(IEnumerable<EntityHandle> handles)
    {
        return Json(handles.OrderBy(entity => entity.Owner.WorldId).ThenBy(entity => entity.Owner.SessionId)
            .ThenBy(entity => entity.Slot).ThenBy(entity => entity.Generation));
    }

    private static string Routes(PublicAoiWorld world, EntityHandle a, EntityHandle b)
    {
        bool foundA = world.TryGetDynamicRoute(a, out DynamicRoute routeA);
        bool foundB = world.TryGetDynamicRoute(b, out DynamicRoute routeB);
        return Json(new { foundA, routeA, foundB, routeB, world.LayerRouterVersion });
    }

    private static string BucketRead(PublicAoiWorld world)
    {
        EntityHandle[] buffer = new EntityHandle[16];
        return Json(watchedCells.Select(cell =>
        {
            ReadCount read = world.ReadPublishedCell(cell, buffer);
            return new { cell, read, members = HandleSet(buffer.Take(read.Written)) };
        }));
    }

    private static string ObserverRead(PublicAoiWorld world, ObserverHandle observer, EntityHandle a, EntityHandle b)
    {
        EntityHandle[] buffer = new EntityHandle[16];
        ReadCount visible = world.GetVisible(observer, buffer);
        string visibleSet = HandleSet(buffer.Take(visible.Written));
        ReadCount preload = world.GetPreload(observer, buffer);
        return Json(new { visible, visibleSet, preload, preloadSet = HandleSet(buffer.Take(preload.Written)),
            a = world.GetState(observer, a), b = world.GetState(observer, b) });
    }

    private static string StaticRead(PublicAoiWorld world, long scene)
    {
        HashSet<StaticKey> keys = new();
        world.QueryStaticCells(new[] { new BakedCell(-2, 4), new BakedCell(3, 5), new BakedCell(4, 4),
            new BakedCell(99, 99) }, keys);
        return Json(new { world.StaticVersion, world.StaticSceneCount, world.StaticEntityCount, world.StaticBucketCount,
            world.StaticLargeCount, keys = keys.OrderBy(key => key.SceneId).ThenBy(key => key.LocalId),
            resolved = world.TryGetStatic(scene, 77, out StaticKey _) });
    }

    private static object Scheduler(PublicAoiWorld world)
    {
        object host = ReadField(world, "host");
        return ReadField(ReadField(host, "dueBook"), "scheduler");
    }

    private static string PhysicalTicket(PublicAoiWorld world, EntityAppointment appointment)
    {
        object scheduler = Scheduler(world);
        object wheel = ReadField(scheduler, "wheel");
        int slot = (int)ReadField(appointment.Ticket, "Slot");
        object[] arguments = { slot, 0u };
        bool found = (bool)wheel.GetType().GetMethod("TryGetDue").Invoke(wheel, arguments);
        uint wheelTime = (uint)wheel.GetType().GetProperty("CurrentTick").GetValue(wheel);
        object entry = ((Array)ReadField(scheduler, "entries")).GetValue(slot);
        return Json(new { provider = scheduler.GetType().FullName, found, nativeDue = arguments[1],
            wheelTime, adapterTime = (long)ReadField(scheduler, "now"), slot,
            due = (long)ReadField(entry, "Due"), gen = (long)ReadField(entry, "SlotGeneration"),
            rev = (long)ReadField(entry, "Revision"), location = ReadField(entry, "Location").ToString(),
            owner = ReadField(entry, "Owner"), epoch = (long)ReadField(scheduler, "epoch") });
    }

    private static void MutateLast(PublicAoiWorld world, string field, object replacement, string label, string expectedKind)
    {
        IList queue = (IList)ReadField(world, "pending");
        object slot = queue[queue.Count - 1];
        string actualKind = slot.GetType().GetProperty("Kind").GetValue(slot).ToString();
        int index = (int)slot.GetType().GetProperty("PositionIndex").GetValue(slot);
        IList positions = (IList)ReadField(world, "positionOperations");
        object op = index >= 0 ? positions[index] : slot.GetType().GetProperty("Command").GetValue(slot);
        PropertyInfo property = op.GetType().GetProperty(field);
        object original = property.GetValue(op);
        property.SetValue(op, replacement);
        if (index >= 0)
        {
            // 位置段是值类型。反射修改装箱值后必须写回真实缓冲区，再从物理槽复取。
            positions[index] = op;
        }
        object reread = queue[queue.Count - 1];
        int actualIndex = (int)reread.GetType().GetProperty("PositionIndex").GetValue(reread);
        object stored = actualIndex >= 0 ? positions[actualIndex] : reread.GetType().GetProperty("Command").GetValue(reread);
        Need(label + ".injection", actualKind == expectedKind && !Equals(original, replacement) &&
            actualIndex == index && (actualIndex >= 0) == (expectedKind == "SetPosition") &&
            Equals(property.GetValue(stored), replacement) && queue.Count == world.PendingStagedCount,
            $"queue={queue.Count};kind={actualKind};field={field};old={original};new={replacement}");
    }

    private static MotionPlan MovePlan(long revision)
    {
        return new MotionPlan(new Position(0.5, 0, 0), 2000, revision, MotionTrust.GuaranteedLinear);
    }

    private static EntityHandle Foreign(EntityHandle entity)
    {
        return entity with { Generation = entity.Generation + 99 };
    }

    private static void RunLegal()
    {
        using Fixture scene = new("P-P01.legal", false);
        PublicAoiWorld world = scene.World;
        long version = world.PublishedVersion;
        int calls = scene.Callbacks;
        string priorA = EntityRead(world, scene.A);
        string priorB = EntityRead(world, scene.B);
        string priorBucket = BucketRead(world);
        string priorObserver = ObserverRead(world, scene.Observer, scene.A, scene.B);
        string priorStatic = StaticRead(world, 810);
        Position positionA = new(12, 1, 3);
        Position positionNew = new(3, 1, 4);
        Need("P-P01.legal.position", world.SetPosition(scene.A, positionA) == WriteStatus.Queued);
        Need("P-P01.legal.shape", world.SetShape(scene.A, box) == WriteStatus.Queued);
        Need("P-P01.legal.rotation", world.SetOrientation(scene.A, turn) == WriteStatus.Queued);
        int afterLegal = world.PendingStagedCount;
        Check("N-P01.legal.invalid-finite", world.SetPosition(scene.A, new Position(double.MaxValue, 1, 3)) == WriteStatus.InvalidInput);
        Check("N-P01.legal.invalid-shape", world.SetShape(scene.A, small with { Radius = 0 }) == WriteStatus.InvalidInput);
        Check("N-P01.legal.invalid-rotation", world.SetOrientation(scene.A, new Rotation(0, 0, 0, 2)) == WriteStatus.InvalidInput);
        Check("N-P01.legal.invalid-owner", world.SetPosition(Foreign(scene.A), positionA) == WriteStatus.InvalidHandle);
        Check("N-P01.legal.no-queue-from-invalid", world.PendingStagedCount == afterLegal);
        EntityHandle reserved = world.Create(303, new Position(1, 1, 4), small);
        Need("P-P01.legal.reserve", reserved != default);
        Check("P-P01.legal.reserve-unread", !world.TryFindById(303, out _) && !world.TryGetPublishedEntity(reserved, out _));
        Need("P-P01.legal.reserve-position", world.SetPosition(reserved, positionNew) == WriteStatus.Queued);
        Need("P-P01.legal.reserve-shape", world.SetShape(reserved, box) == WriteStatus.Queued);
        Need("P-P01.legal.reserve-rotation", world.SetOrientation(reserved, turn) == WriteStatus.Queued);
        EntityHandle canceled = world.Create(304, new Position(2, 1, 4), small);
        Need("P-P01.legal.net-cancel", canceled != default && world.Remove(canceled) == WriteStatus.Queued);
        MutablePackage package = new(810);
        StaticEntity original = package.Entity;
        Position[] vertices = package.Vertices.ToArray();
        int[] indices = package.Triangles.ToArray();
        BakedCell[] cells = package.Occupancy.ToArray();
        Need("P-P01.legal.static-import", world.ImportStatic(package) == WriteStatus.Queued);
        package.Poison();
        Check("P-P01.legal.old-a", EntityRead(world, scene.A) == priorA);
        Check("P-P01.legal.old-b", EntityRead(world, scene.B) == priorB);
        Check("P-P01.legal.old-buckets", BucketRead(world) == priorBucket);
        Check("P-P01.legal.old-observer", ObserverRead(world, scene.Observer, scene.A, scene.B) == priorObserver);
        Check("P-P01.legal.old-static", StaticRead(world, 810) == priorStatic);
        Check("P-P01.legal.old-time-notify", world.NowTick == 10 && world.PublishedVersion == version && scene.Callbacks == calls);
        Need("P-P01.legal.publish", world.Tick(11) == TickStatus.Published && world.PublishedVersion == version + 1);
        Check("P-P01.legal.final-a", world.TryGetPublishedEntity(scene.A, out HostEntitySnapshot resultA) &&
            resultA.X == positionA.X && resultA.Z == positionA.Z && resultA.Shape == box && resultA.Orientation == turn);
        Check("P-P01.legal.final-new", world.TryGetPublishedEntity(reserved, out HostEntitySnapshot resultNew) &&
            resultNew.X == positionNew.X && resultNew.Z == positionNew.Z && resultNew.Shape == box && resultNew.Orientation == turn
            && world.TryFindById(303, out EntityHandle mapped) && mapped == reserved);
        Check("P-P01.legal.canceled-not-published", !world.TryGetPublishedEntity(canceled, out _) &&
            !world.TryFindById(304, out _) && world.SetPosition(canceled, positionNew) == WriteStatus.InvalidHandle);
        EntityHandle[] buffer = new EntityHandle[20];
        ReadCount oldCell = world.ReadPublishedCell(new CellKey(IndexLayer.Coarse, 0, 0), buffer);
        bool oldContainsA = buffer.Take(oldCell.Written).Contains(scene.A);
        bool oldContainsNew = buffer.Take(oldCell.Written).Contains(reserved);
        ReadCount newCell = world.ReadPublishedCell(new CellKey(IndexLayer.Coarse, 1, 0), buffer);
        Check("P-P01.legal.actual-buckets", oldCell.Version == version + 1 && newCell.Version == version + 1 &&
            !oldContainsA && oldContainsNew && buffer.Take(newCell.Written).Contains(scene.A));
        ReadCount visible = world.GetVisible(scene.Observer, buffer);
        bool visibleNew = buffer.Take(visible.Written).Contains(reserved);
        ReadCount preload = world.GetPreload(scene.Observer, buffer);
        Check("P-P01.legal.final-observer", world.GetState(scene.Observer, scene.A) == Zone.Preload &&
            world.GetState(scene.Observer, reserved) == Zone.Visible && visible.Version == version + 1 &&
            preload.Version == version + 1 && visibleNew && buffer.Take(preload.Written).Contains(scene.A));
        Check("P-P01.legal.once-notify", scene.Callbacks == calls + 1 && scene.LastVersion == version + 1);
        Need("P-P01.legal.static-view", world.TryGetStatic(810, 77, out StaticKey key) &&
            world.TryGetStatic(key, out StaticObjectView item) && item.Entity == original);
        world.TryGetStatic(810, 77, out key);
        world.TryGetStatic(key, out StaticObjectView frozen);
        Check("P-P01.legal.static-frozen-occupancy", frozen.Cells.ToArray().ToHashSet().SetEquals(cells));
        Check("P-P01.legal.static-frozen-mesh", frozen.OriginalVertices.SequenceEqual(vertices) &&
            frozen.OriginalTriangles.SequenceEqual(indices));
        HashSet<StaticKey> keys = new();
        world.QueryStaticCells(new[] { cells[0], cells[1] }, keys);
        Check("P-P01.legal.static-original-bucket", keys.SetEquals(new[] { key }));
        world.QueryStaticCells(new[] { new BakedCell(99, 99) }, keys);
        Check("P-P01.legal.static-no-poison-bucket", keys.Count == 0 && world.StaticVersion == 1);
        Check("P-P01.legal.empty-success", world.Tick(12) == TickStatus.Unchanged && world.NowTick == 12 &&
            world.PublishedVersion == version + 1 && scene.Callbacks == calls + 1);
    }

    private static void RunFailure(string name)
    {
        string label = "N-P01." + name;
        bool exhausted = name == "version";
        using Fixture scene = new(label, exhausted);
        PublicAoiWorld world = scene.World;
        EntityHandle oldA = scene.A;
        EntityHandle oldB = scene.B;
        long oldVersion = world.PublishedVersion;
        long oldTime = world.NowTick;
        long oldProcessed = world.ProcessedDueCount;
        int callbacks = scene.Callbacks;
        string poseA = EntityRead(world, oldA);
        string poseB = EntityRead(world, oldB);
        string buckets = BucketRead(world);
        string routes = Routes(world, oldA, oldB);
        string observer = ObserverRead(world, scene.Observer, oldA, oldB);
        string statics = StaticRead(world, 811);
        Need(label + ".old-ticket", world.TryGetAppointment(oldA, out EntityAppointment appointment) &&
            appointment.HasProviderTicket && appointment.DueTick > oldTime);
        object sameScheduler = Scheduler(world);
        string physical = PhysicalTicket(world, appointment);
        Need(label + ".native-live", physical.Contains("\"found\":true") && physical.Contains("\"location\":\"Wheel\""), physical);
        Need(label + ".legal-before", world.SetPosition(oldB, new Position(27, 1, 3)) == WriteStatus.Queued);
        Need(label + ".static-before", world.ImportStatic(new MutablePackage(811)) == WriteStatus.Queued);
        ObserverHandle newObserver = world.RegisterObserver(scene.View);
        Need(label + ".observer-before", newObserver != default);
        EntityHandle newlyReserved = default;
        EntityHandle foreign = Foreign(oldA);
        switch (name)
        {
            case "finite-position":
                Need(label + ".accepted", world.SetPosition(oldA, new Position(5, 1, 3)) == WriteStatus.Queued);
                MutateLast(world, "Position", new Position(double.MaxValue, 1, 3), label, "SetPosition");
                break;
            case "shape":
                Need(label + ".accepted", world.SetShape(oldA, box) == WriteStatus.Queued);
                MutateLast(world, "Shape", small with { Radius = 0 }, label, "SetShape");
                break;
            case "rotation":
                Need(label + ".accepted", world.SetOrientation(oldA, turn) == WriteStatus.Queued);
                MutateLast(world, "Orientation", new Rotation(0, 0, 0, 2), label, "SetOrientation");
                break;
            case "missing-position":
                Need(label + ".accepted", world.SetPosition(oldA, new Position(5, 1, 3)) == WriteStatus.Queued);
                MutateLast(world, "Entity", foreign, label, "SetPosition");
                break;
            case "missing-shape":
                Need(label + ".accepted", world.SetShape(oldA, box) == WriteStatus.Queued);
                MutateLast(world, "Entity", foreign, label, "SetShape");
                break;
            case "missing-rotation":
                Need(label + ".accepted", world.SetOrientation(oldA, turn) == WriteStatus.Queued);
                MutateLast(world, "Entity", foreign, label, "SetOrientation");
                break;
            case "missing-remove":
                Need(label + ".accepted", world.Remove(oldA) == WriteStatus.Queued);
                MutateLast(world, "Entity", foreign, label, "Remove");
                break;
            case "missing-motion":
                Need(label + ".accepted", world.SetMotion(oldA, MovePlan(2)) == WriteStatus.Queued);
                MutateLast(world, "Entity", foreign, label, "SetMotion");
                break;
            case "missing-invalidate":
                Need(label + ".accepted", world.InvalidateMotion(oldA) == WriteStatus.Queued);
                MutateLast(world, "Entity", foreign, label, "InvalidateMotion");
                break;
            case "missing-coverage":
                Need(label + ".accepted", world.StageLayerCoverage(oldA, new[] { new BakedCell(0, 0) }) == WriteStatus.Queued);
                MutateLast(world, "Entity", foreign, label, "LayerCoverage");
                break;
            case "removed-target":
                Need(label + ".remove-accepted", world.Remove(oldA) == WriteStatus.Queued);
                Need(label + ".accepted", world.SetMotion(oldB, MovePlan(2)) == WriteStatus.Queued);
                MutateLast(world, "Entity", oldA, label, "SetMotion");
                break;
            case "duplicate-create":
            case "default-create":
            case "published-create":
            case "foreign-create":
                newlyReserved = world.Create(500, new Position(4, 1, 3), small);
                Need(label + ".reserve", newlyReserved != default);
                if (name == "duplicate-create")
                {
                    EntityHandle second = world.Create(501, new Position(4, 1, 4), small);
                    Need(label + ".second-reserve", second != default && second != newlyReserved);
                    MutateLast(world, "Entity", newlyReserved, label, "Create");
                }
                else
                {
                    EntityHandle invalidTarget = name == "published-create" ? oldA :
                        name == "foreign-create" ? newlyReserved with { Owner = new WorldSession(9871, 5) } : default;
                    MutateLast(world, "Entity", invalidTarget, label, "Create");
                }
                break;
            case "version":
                Need(label + ".injection", oldVersion == long.MaxValue, $"real committed version={oldVersion}");
                break;
            default:
                throw new ArgumentException(nameof(name));
        }

        Check(label + ".before-clock", world.NowTick == oldTime && world.PublishedVersion == oldVersion);
        Check(label + ".before-pose", EntityRead(world, oldA) == poseA && EntityRead(world, oldB) == poseB);
        Check(label + ".before-read", BucketRead(world) == buckets && ObserverRead(world, scene.Observer, oldA, oldB) == observer &&
            StaticRead(world, 811) == statics);
        TickStatus status = world.Tick(appointment.DueTick);
        Check(label + ".early-no-publish", status == TickStatus.Unchanged, status.ToString());
        bool timeUnchanged = world.NowTick == oldTime && world.PublishedVersion == oldVersion;
        Check(label + ".old-clock-version", timeUnchanged,
            $"now={world.NowTick};old={oldTime};published={world.PublishedVersion};oldVersion={oldVersion}");
        bool ticketUnchanged = world.TryGetAppointment(oldA, out EntityAppointment afterAppointment) &&
            afterAppointment == appointment;
        Check(label + ".old-logical-ticket", ticketUnchanged);
        bool nativeUnchanged = ReferenceEquals(Scheduler(world), sameScheduler) &&
            PhysicalTicket(world, appointment) == physical;
        Check(label + ".old-native-ticket-clock", nativeUnchanged, PhysicalTicket(world, appointment));
        Check(label + ".old-not-consumed", world.ProcessedDueCount == oldProcessed);
        Check(label + ".old-pose-a", EntityRead(world, oldA) == poseA);
        Check(label + ".old-pose-b", EntityRead(world, oldB) == poseB);
        Check(label + ".old-buckets", BucketRead(world) == buckets);
        Check(label + ".old-routes", Routes(world, oldA, oldB) == routes);
        Check(label + ".old-observer", ObserverRead(world, scene.Observer, oldA, oldB) == observer);
        Check(label + ".old-static", StaticRead(world, 811) == statics);
        Check(label + ".old-notification", scene.Callbacks == callbacks && world.CallbackFailures.Count == 0);
        Check(label + ".batch-aborted", world.PendingStagedCount == 0 && world.ObserverCount == 1 &&
            world.GetState(newObserver, oldA) == Zone.NotFound && !world.TryFindById(500, out _) &&
            !world.TryFindById(501, out _));
        Check(label + ".old-identity", world.TryFindById(101, out EntityHandle foundA) && foundA == oldA &&
            world.TryFindById(102, out EntityHandle foundB) && foundB == oldB);
        if (newlyReserved != default)
        {
            Check(label + ".reservation-dead", world.SetPosition(newlyReserved, new Position(3, 1, 4)) == WriteStatus.InvalidHandle);
        }
        if (!exhausted)
        {
            if (!timeUnchanged || !ticketUnchanged || !nativeUnchanged)
            {
                Check(label + ".retry-old-state-required", false, "Prior state already lost; cannot honestly exercise same due retry");
                return;
            }
            Need(label + ".resubmit", world.SetPosition(oldB, new Position(27, 1, 3)) == WriteStatus.Queued);
            TickStatus retry = world.Tick(appointment.DueTick);
            Check(label + ".retry-consumes-exact-old-due", retry == TickStatus.Published &&
                world.NowTick == appointment.DueTick && world.PublishedVersion == oldVersion + 1 &&
                world.ProcessedDueCount == oldProcessed + 1 && world.TryGetPublishedEntity(oldB, out HostEntitySnapshot b)
                && b.X == 27 && scene.Callbacks == callbacks + 1, $"status={retry};processed={world.ProcessedDueCount}");
            long consumed = world.ProcessedDueCount;
            Check(label + ".duplicate-time-no-repeat", world.Tick(appointment.DueTick) == TickStatus.Unchanged &&
                world.ProcessedDueCount == consumed);
        }
    }

    /// <summary>固定小规模真实 world，准备一张真实未到期原生鱼轮票和一个已有观察者。</summary>
    private sealed class Fixture : IDisposable
    {
        public PublicAoiWorld World { get; }
        public EntityHandle A { get; }
        public EntityHandle B { get; }
        public ObserverHandle Observer { get; }
        public ViewSpec View { get; }
        public int Callbacks { get; private set; }
        public long LastVersion { get; private set; }

        public Fixture(string label, bool exhausted)
        {
            World = new PublicAoiWorld(new WorldSession(1201, 5), DeadlineProviderKind.FishMMO,
                new DeadlineHostOptions { Layer = IndexLayer.Coarse, CellWidth = 8, Capacity = 16, FishSpokes = 256,
                    SafetyMargin = 0.25, PredictionLimitTicks = 180, VisibleTicks = 180,
                    PreloadTicks = 180, ExternalTicks = 180 });
            if (exhausted)
            {
                object publication = ReadField(ReadField(World, "host"), "publication");
                FieldInfo version = Field(publication, "<PublishedVersion>k__BackingField");
                version.SetValue(publication, long.MaxValue - 1);
                Need(label + ".initial-version-injection", World.PublishedVersion == long.MaxValue - 1);
            }
            World.Changed += OnChanged;
            View = new ViewSpec(new ViewRect(0, 0, 7.9, 7.9), new ViewRect(-8, -8, 15.9, 15.9));
            A = World.Create(101, new Position(3, 1, 3), small);
            B = World.Create(102, new Position(11, 1, 3), small);
            Observer = World.RegisterObserver(View);
            Need(label + ".fixture-accepted", A != default && B != default && Observer != default &&
                World.SetMotion(A, MovePlan(1)) == WriteStatus.Queued);
            Need(label + ".fixture-published", World.Tick(10) == TickStatus.Published &&
                World.GetState(Observer, A) == Zone.Visible && World.GetState(Observer, B) == Zone.Preload &&
                World.NowTick == 10 && World.ObserverCount == 1,
                $"provider={World.ProviderId};time={World.NowTick};v={World.PublishedVersion};callbacks={Callbacks};a={World.GetState(Observer,A)};b={World.GetState(Observer,B)}");
        }

        private void OnChanged(ObserverHandle observer, long version, ReadOnlySpan<ZoneChange> changes)
        {
            Callbacks++;
            LastVersion = version;
        }

        public void Dispose()
        {
            World.Dispose();
        }
    }

    /// <summary>有明确原形与离散非连续占格的外部场景包；Poison仅测试受理时的冻结隔离。</summary>
    private sealed class MutablePackage : IStaticSceneData
    {
        public long SceneId { get; }
        public int Count => 1;
        public StaticEntity Entity { get; private set; } = new(77, new Position(-9, 0, 34), box);
        public BakedCell[] Occupancy { get; } = new BakedCell[] { new(-2, 4), new(3, 5), new(4, 4) };
        public Position[] Vertices { get; } = new Position[] { new(-9, 0, 34), new(26, 0, 42), new(35, 0, 35) };
        public int[] Triangles { get; } = new int[] { 0, 1, 2 };

        public MutablePackage(long sceneId)
        {
            SceneId = sceneId;
        }

        public StaticEntity At(int index) => Entity;
        public ReadOnlySpan<BakedCell> OccupiedCells(int index) => Occupancy;
        public ReadOnlySpan<Position> OriginalVertices(int index) => Vertices;
        public ReadOnlySpan<int> OriginalTriangles(int index) => Triangles;

        public void Poison()
        {
            Entity = Entity with { WorldPosition = new Position(999, 0, 999) };
            Occupancy[0] = new BakedCell(99, 99);
            Vertices[0] = new Position(999, 0, 999);
            Triangles[0] = 2;
        }
    }
}
