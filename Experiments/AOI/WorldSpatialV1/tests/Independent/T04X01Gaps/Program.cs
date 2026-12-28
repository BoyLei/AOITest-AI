using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using AOITest.Research.Deadlines;
using WorldSpatial.V1.Contracts;
using WorldSpatial.V1.Deadline;
using WorldSpatial.V1.Deadline.EntityDue;
using WorldSpatial.V1.Integration.Deadline;
using WorldSpatial.V1.Integration.PublicFacade;
using WorldSpatial.V1.MovementInput;
using WorldSpatial.V1.ObserverChanges;
using WorldSpatial.V1.ObserverSubscriptions;
using WorldSpatial.V1.Observers.Reducer;
using WorldSpatial.V1.Ports;
using WorldSpatial.V1.Publication;
using WorldSpatial.V1.StaticIndex;

namespace WorldSpatial.T04.X01.Gaps;

/// <summary>真实联合提交验收补缺；仅反射访问实际静态写钩子、真发布桶及局部状态，不替换宿主或提供者。</summary>
internal static class Program
{
    private const BindingFlags AnyInstance = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
    private static readonly ShapeConfig box = new(ShapeKind.Box, default, new Position(1, 1, 1), 0, 0);
    private static readonly Position west = new(7.1, 0, 4);
    private static readonly Position east = new(36, 0, 4);
    private static readonly Position peerPosition = new(12, 0, 4);
    private static readonly MotionPlan originalPlan = new(new Position(5, 0, 0), 1000, 1, MotionTrust.GuaranteedLinear);
    private static readonly MotionPlan replacementPlan = new(new Position(-1, 0, 0), 1000, 2, MotionTrust.GuaranteedLinear);
    private static readonly CellKey westCell = new(IndexLayer.Coarse, 0, 0);
    private static readonly CellKey eastCell = new(IndexLayer.Coarse, 4, 0);
    private static readonly CellKey peerCell = new(IndexLayer.Coarse, 1, 0);
    private static readonly CellKey[] cells = { westCell, eastCell, peerCell };
    private static int worldId = 9200;
    private static readonly HashSet<string> labels = new();
    private static int failures;
    private static int checks;

    private static int Main()
    {
        Run("X01.static", StaticFault);
        Run("X01.publication", PublicationFault);
        Run("X01.late-observers", LateObserversFault);
        Console.WriteLine($"X01_GAPS checks={checks} unique={labels.Count} failures={failures}");
        return failures == 0 && labels.Count == checks ? 0 : 1;
    }

    private static void Run(string label, Action action)
    {
        try
        {
            action();
        }
        catch (Exception error)
        {
            Check(label + ".unexpected." + error.GetType().Name, false);
            Console.Error.WriteLine(error);
        }
    }

    private static void Check(string label, bool passed)
    {
        checks++;
        bool unique = labels.Add(label);
        if (!unique || !passed)
        {
            failures++;
        }
        Console.WriteLine($"{(passed && unique ? "PASS" : "FAIL")} {label}");
    }

    private static void Require(string label, bool passed)
    {
        Check(label, passed);
        if (!passed)
        {
            throw new InvalidOperationException("缺失必要真实夹具：" + label);
        }
    }

    private static T Field<T>(object instance, string name)
    {
        FieldInfo field = instance.GetType().GetField(name, AnyInstance) ??
            throw new MissingFieldException(instance.GetType().FullName, name);
        return (T)(field.GetValue(instance) ?? throw new InvalidOperationException("缺失实际字段：" + name));
    }

    private static PropertyInfo Property(object instance, string name)
    {
        return instance.GetType().GetProperty(name, AnyInstance) ??
            throw new MissingMemberException(instance.GetType().FullName, name);
    }

    private static T Prop<T>(object instance, string name) => (T)(Property(instance, name).GetValue(instance) ??
        throw new InvalidOperationException("缺失实际属性：" + name));

    private static void SetField(object instance, string name, object value)
    {
        FieldInfo field = instance.GetType().GetField(name, AnyInstance) ??
            throw new MissingFieldException(instance.GetType().FullName, name);
        field.SetValue(instance, value);
    }

    private static DeadlineAoiHost Host(PublicAoiWorld world) => Field<DeadlineAoiHost>(world, "host");
    private static EntityDueBook Book(PublicAoiWorld world) => Field<EntityDueBook>(Host(world), "dueBook");
    private static MovementInputStore Movement(PublicAoiWorld world) => Field<MovementInputStore>(Host(world), "movement");
    private static SpatialPublication Publication(PublicAoiWorld world) => Field<SpatialPublication>(Host(world), "publication");
    private static ObserverSubscriptionRegistry Registry(PublicAoiWorld world) => Field<ObserverSubscriptionRegistry>(Host(world), "subscriptions");
    private static ObserverChangeDispatcher Dispatcher(PublicAoiWorld world) => Field<ObserverChangeDispatcher>(Host(world), "dispatcher");
    private static ObserverZoneReducer Reducer(PublicAoiWorld world) => Field<ObserverZoneReducer>(Host(world), "reducer");

    private static PublicAoiWorld World()
    {
        return new PublicAoiWorld(new WorldSession(++worldId, 1), DeadlineProviderKind.FishMMO,
            new DeadlineHostOptions
            {
                Capacity = 16,
                CellWidth = 8,
                SafetyMargin = 0.25,
                Layer = IndexLayer.Coarse,
                TicksPerSecond = 1000,
                PredictionLimitTicks = 200,
                FishSpokes = 256
            });
    }

    private static ViewSpec ViewAt(int x)
    {
        ViewRect rect = new(x * 8, 0, (x + 1) * 8 - 0.001, 7.999);
        return new ViewSpec(rect, rect);
    }

    private static EntityHandle CreateMover(PublicAoiWorld world, string label)
    {
        EntityHandle mover = world.Create(1001, west, box);
        Require(label + ".create", mover != default && world.SetMotion(mover, originalPlan) == WriteStatus.Queued);
        return mover;
    }

    private static EntityAppointment OriginalTicket(PublicAoiWorld world, EntityHandle mover, string label)
    {
        bool found = world.TryGetAppointment(mover, out EntityAppointment ticket);
        Require(label + ".actual-fish-ticket", world.ProviderId == DeadlineProviders.FishMMOProviderId && found &&
            ticket.DueTick > world.NowTick && NativeTicket(world, ticket));
        return ticket;
    }

    private static bool NativeTicket(PublicAoiWorld world, EntityAppointment appointment)
    {
        object scheduler = Field<object>(Book(world), "scheduler");
        MethodInfo matches = scheduler.GetType().GetMethod("MatchesAppointment", AnyInstance) ??
            throw new MissingMethodException(scheduler.GetType().FullName, "MatchesAppointment");
        return (bool)matches.Invoke(scheduler, new object[] {
            appointment.Ticket, new DeadlineOwner(appointment.Entity.Slot, appointment.Entity.Generation), appointment.DueTick })!;
    }

    private static bool NewWorkReached(PublicAoiWorld world, EntityHandle mover, EntityAppointment original, long target)
    {
        return world.NowTick == target && Movement(world).TryGetLatest(mover, out EntitySnapshot latest)
            && latest.Position == east && latest.MotionPlan.Revision == replacementPlan.Revision
            && Book(world).TryGetAppointment(mover, out EntityAppointment candidate) && candidate.MotionRevision == replacementPlan.Revision
            && candidate.Ticket != original.Ticket && candidate.DueTick > target && NativeTicket(world, candidate)
            && !NativeTicket(world, original);
    }

    private static void QueueMove(PublicAoiWorld world, EntityHandle mover, string label)
    {
        Require(label, world.SetPosition(mover, east) == WriteStatus.Queued &&
            world.SetMotion(mover, replacementPlan) == WriteStatus.Queued);
    }

    private static bool RejectExact(PublicAoiWorld world, long target, FormatException expected)
    {
        try
        {
            world.Tick(target);
            return false;
        }
        catch (FormatException actual)
        {
            return ReferenceEquals(expected, actual);
        }
    }

    private static HostEntitySnapshot Published(PublicAoiWorld world, EntityHandle entity)
    {
        if (!world.TryGetPublishedEntity(entity, out HostEntitySnapshot value))
        {
            throw new InvalidOperationException("缺失实际已发布实体");
        }
        return value;
    }

    private static bool SameHost(HostEntitySnapshot old, HostEntitySnapshot value)
    {
        return old.Entity == value.Entity && old.X == value.X && old.Y == value.Y && old.Z == value.Z
            && old.PoseVersion == value.PoseVersion && old.ShapeVersion == value.ShapeVersion && old.Orientation.Equals(value.Orientation)
            && old.Shape.Equals(value.Shape) && old.HasPlan == value.HasPlan && old.Plan.Equals(value.Plan)
            && old.FatBounds.Equals(value.FatBounds) && old.TightBounds.Equals(value.TightBounds)
            && new HashSet<CellKey>(old.RegisteredCells).SetEquals(value.RegisteredCells)
            && old.ReservationRevision == value.ReservationRevision && old.ReservationDueTick == value.ReservationDueTick
            && old.HasCertificate == value.HasCertificate && old.Certificate.Equals(value.Certificate);
    }

    private static bool OldTicket(PublicAoiWorld world, EntityAppointment old)
    {
        return world.TryGetAppointment(old.Entity, out EntityAppointment restored) && restored == old && NativeTicket(world, restored);
    }

    private static (long Due, long Appointment, long Observer, long Publish, long Recheck, long Layers, long Route, int Rows, int Observers)
        Counters(PublicAoiWorld world)
    {
        return (world.ProcessedDueCount, world.AppointmentFailures, world.ObserverSyncFailures, world.PublishFailures,
            world.RecheckCount, world.LayerCoverageApplyCount, world.LayerRouterVersion, world.Diagnostics.DenseRowCount, world.ObserverCount);
    }

    private static HashSet<EntityHandle> Members(ICellMembershipStore store, CellKey cell)
    {
        int count = store.Count(cell);
        EntityHandle[] output = new EntityHandle[count];
        if (store.CopyMembers(cell, output) != count)
        {
            throw new InvalidOperationException("真实桶所需与写入数量不一致");
        }
        return new HashSet<EntityHandle>(output);
    }

    /// <summary>仅测试侧记录真实两份桶、历史数组和观察者游标；产品路径不复制这些数据。</summary>
    private sealed class PublicationSnapshot
    {
        private readonly SpatialPublication publication;
        private readonly ICellMembershipStore committed;
        private readonly ICellMembershipStore working;
        private readonly Dictionary<long, CellDelta[]> journal;
        private readonly Queue<long> order;
        private readonly Dictionary<long, CellDelta[]> history;
        private readonly long[] orderedVersions;
        private readonly Dictionary<ObserverHandle, long> cursors;
        private readonly Dictionary<CellKey, HashSet<EntityHandle>> committedMembers = new();
        private readonly Dictionary<CellKey, HashSet<EntityHandle>> workingMembers = new();
        private readonly CellDelta[] last;
        private readonly long version;

        internal PublicationSnapshot(SpatialPublication publication)
        {
            this.publication = publication;
            committed = Field<ICellMembershipStore>(publication, "committed");
            working = Field<ICellMembershipStore>(publication, "working");
            journal = Field<Dictionary<long, CellDelta[]>>(publication, "journal");
            order = Field<Queue<long>>(publication, "journalOrder");
            history = new(journal);
            orderedVersions = order.ToArray();
            cursors = ReadCursors(publication);
            last = publication.LastPublishedChanges;
            version = publication.PublishedVersion;
            foreach (CellKey cell in cells)
            {
                committedMembers.Add(cell, Members(committed, cell));
                workingMembers.Add(cell, Members(working, cell));
            }
        }

        internal bool BucketsRestored()
        {
            return ReferenceEquals(committed, Field<ICellMembershipStore>(publication, "committed"))
                && ReferenceEquals(working, Field<ICellMembershipStore>(publication, "working"))
                && cells.All(cell => committedMembers[cell].SetEquals(Members(committed, cell))
                    && workingMembers[cell].SetEquals(Members(working, cell)));
        }

        internal bool JournalRestored()
        {
            return publication.PublishedVersion == version && !publication.HasPending &&
                ReferenceEquals(last, publication.LastPublishedChanges) && ReferenceEquals(journal, Field<Dictionary<long, CellDelta[]>>(publication, "journal"))
                && ReferenceEquals(order, Field<Queue<long>>(publication, "journalOrder")) && order.SequenceEqual(orderedVersions)
                && journal.Count == history.Count && history.All(item => journal.TryGetValue(item.Key, out CellDelta[]? array) && ReferenceEquals(item.Value, array));
        }

        internal bool CursorsRestored()
        {
            Dictionary<ObserverHandle, long> now = ReadCursors(publication);
            return now.Count == cursors.Count && cursors.All(item => now.TryGetValue(item.Key, out long cursor) && cursor == item.Value);
        }
    }

    private static Dictionary<ObserverHandle, long> ReadCursors(SpatialPublication publication)
    {
        var result = new Dictionary<ObserverHandle, long>();
        IDictionary dictionary = Field<IDictionary>(publication, "observers");
        foreach (DictionaryEntry entry in dictionary)
        {
            result.Add((ObserverHandle)entry.Key, Field<long>(entry.Value!, "cursor"));
        }
        return result;
    }

    /// <summary>真实静态包夹具，仅返回明确原形和烘焙格，保持宿主真实索引。</summary>
    private sealed class Scene : IStaticSceneData
    {
        private readonly StaticEntity entity;
        private readonly BakedCell[] occupied;
        internal Scene(long id, Position position, params BakedCell[] occupied)
        {
            SceneId = id;
            entity = new StaticEntity(1, position, box);
            this.occupied = occupied;
        }
        public long SceneId { get; }
        public int Count => 1;
        public StaticEntity At(int index) => index == 0 ? entity : throw new ArgumentOutOfRangeException(nameof(index));
        public ReadOnlySpan<BakedCell> OccupiedCells(int index) => index == 0 ? occupied : throw new ArgumentOutOfRangeException(nameof(index));
        public ReadOnlySpan<Position> OriginalVertices(int index) => ReadOnlySpan<Position>.Empty;
        public ReadOnlySpan<int> OriginalTriangles(int index) => ReadOnlySpan<int>.Empty;
    }

    private static void StaticFault()
    {
        const string P = "X01.static";
        using PublicAoiWorld world = World();
        EntityHandle mover = CreateMover(world, P);
        ObserverHandle observer = world.RegisterObserver(ViewAt(0));
        BakedCell s0 = new(0, 0);
        BakedCell s1 = new(1, 0);
        BakedCell s3 = new(3, 0);
        BakedCell s4 = new(4, 0);
        Scene oldScene = new(101, new Position(8, 0, 4), s0, s1);
        Scene neighbor = new(102, new Position(12, 0, 4), s1);
        Scene newScene = new(103, new Position(32, 0, 4), s3, s4);
        Require(P + ".seed", observer != default && world.ImportStatic(oldScene) == WriteStatus.Queued &&
            world.ImportStatic(neighbor) == WriteStatus.Queued && world.Tick(0) == TickStatus.Published);
        bool oldFound = world.TryGetStatic(101, 1, out StaticKey oldStatic);
        bool neighborFound = world.TryGetStatic(102, 1, out StaticKey neighborStatic);
        Require(P + ".real-static-identities", oldFound && neighborFound && world.GetState(observer, mover) == Zone.Visible);
        StaticSpatialIndex index = Field<StaticSpatialIndex>(world, "staticIndex");
        var raw = Field<Dictionary<BakedCell, HashSet<StaticKey>>>(index, "buckets");
        HashSet<StaticKey> old0 = raw[s0];
        HashSet<StaticKey> old1 = raw[s1];
        var staticBefore = (index.Version, index.EntityCount, index.SceneCount, index.BucketCount, index.LargeCount,
            index.BucketAdds, index.BucketRemoves, index.LargeAdds, index.LargeRemoves, index.BucketReferenceCount);
        long oldEpoch = Prop<long>(index, "CommittedEpochForTest");
        EntityAppointment ticket = OriginalTicket(world, mover, P);
        HostEntitySnapshot pose = Published(world, mover);
        var counts = Counters(world);
        long version = world.PublishedVersion;
        long clock = world.NowTick;
        int notices = 0;
        world.Changed += (who, stamp, changes) => notices++;
        var before = new PublicationSnapshot(Publication(world));

        QueueMove(world, mover, P + ".move-queued");
        Require(P + ".static-ops-queued", world.UnloadStatic(101) == WriteStatus.Queued &&
            world.ImportStatic(newScene) == WriteStatus.Queued);
        long attemptedEpoch = Prop<long>(index, "IssuedEpochForTest");
        bool sawCandidate = false;
        bool sawPhysical = false;
        int hit = 0;
        FormatException fault = new("X01 true second static membership write");
        PropertyInfo hook = Property(index, "AfterStagedMembershipWrite");
        hook.SetValue(index, (Action)(() =>
        {
            hit++;
            if (hit == 2)
            {
                sawCandidate = NewWorkReached(world, mover, ticket, ticket.DueTick);
                sawPhysical = index.BucketRemoves == staticBefore.BucketRemoves + 2 &&
                    !raw.ContainsKey(s0) && raw.TryGetValue(s1, out HashSet<StaticKey>? shared) &&
                    ReferenceEquals(shared, old1) && shared.SetEquals(new[] { neighborStatic });
                throw fault;
            }
        }));
        try
        {
            Check(P + ".actual-fault", RejectExact(world, ticket.DueTick, fault) && hit == 2);
        }
        finally
        {
            hook.SetValue(index, null);
        }
        Check(P + ".real-candidate-before-fault", sawCandidate && sawPhysical);
        Check(P + ".whole-world-old", world.NowTick == clock && world.PublishedVersion == version && oldEpoch == Prop<long>(index, "CommittedEpochForTest")
            && world.PendingStagedCount == 0 && notices == 0 && SameHost(pose, Published(world, mover))
            && OldTicket(world, ticket) && Counters(world) == counts && world.GetState(observer, mover) == Zone.Visible);
        Check(P + ".exact-static-restored", staticBefore == (index.Version, index.EntityCount, index.SceneCount, index.BucketCount,
            index.LargeCount, index.BucketAdds, index.BucketRemoves, index.LargeAdds, index.LargeRemoves, index.BucketReferenceCount)
            && world.TryGetStatic(oldStatic, out StaticObjectView item) && new HashSet<BakedCell>(item.Cells.ToArray()).SetEquals(new[] { s0, s1 })
            && world.TryGetStatic(neighborStatic, out _) && !world.TryGetStatic(103, 1, out _)
            && ReferenceEquals(raw[s0], old0) && ReferenceEquals(raw[s1], old1) && old0.SetEquals(new[] { oldStatic })
            && old1.SetEquals(new[] { oldStatic, neighborStatic }) && !raw.ContainsKey(s3) && !raw.ContainsKey(s4));
        Check(P + ".published-structure-old", before.BucketsRestored() && before.JournalRestored() && before.CursorsRestored());
        QueueMove(world, mover, P + ".retry-dynamic");
        Require(P + ".retry-static-queued", world.UnloadStatic(101) == WriteStatus.Queued && world.ImportStatic(newScene) == WriteStatus.Queued);
        Check(P + ".retry-same-tick", world.Tick(ticket.DueTick) == TickStatus.Published && world.NowTick == ticket.DueTick
            && world.PublishedVersion == version + 1 && !world.TryGetStatic(oldStatic, out _) && world.TryGetStatic(neighborStatic, out _)
            && world.TryGetStatic(103, 1, out StaticKey newKey) && newKey.SceneEpoch > attemptedEpoch
            && world.GetState(observer, mover) == Zone.Hidden && notices == 1);
    }

    /// <summary>透明测试修饰器：转发真实存储操作，仅在实际写后记录触及的格和触发故障。</summary>
    private sealed class BucketProbe : ICellMembershipStore
    {
        internal readonly ICellMembershipStore Store;
        internal readonly List<CellDelta> Writes = new();
        internal Action? After;
        internal BucketProbe(ICellMembershipStore store) => Store = store;
        public void Add(CellKey cell, EntityHandle entity)
        {
            Store.Add(cell, entity);
            Writes.Add(new CellDelta(entity, cell, true));
            After?.Invoke();
        }
        public void Remove(CellKey cell, EntityHandle entity)
        {
            Store.Remove(cell, entity);
            Writes.Add(new CellDelta(entity, cell, false));
            After?.Invoke();
        }
        public bool Contains(CellKey cell, EntityHandle entity) => Store.Contains(cell, entity);
        public int Count(CellKey cell) => Store.Count(cell);
        public int CopyMembers(CellKey cell, Span<EntityHandle> destination) => Store.CopyMembers(cell, destination);
    }

    private static void PublicationFault()
    {
        const string P = "X01.publication";
        using PublicAoiWorld world = World();
        EntityHandle mover = CreateMover(world, P);
        EntityHandle peer = world.Create(1002, peerPosition, box);
        ObserverHandle observer = world.RegisterObserver(ViewAt(0));
        Require(P + ".seed", peer != default && observer != default && world.Tick(0) == TickStatus.Published);
        EntityAppointment ticket = OriginalTicket(world, mover, P);
        HostEntitySnapshot pose = Published(world, mover);
        var counts = Counters(world);
        long version = world.PublishedVersion;
        long clock = world.NowTick;
        SpatialPublication publication = Publication(world);
        var first = new BucketProbe(Field<ICellMembershipStore>(publication, "working"));
        var second = new BucketProbe(Field<ICellMembershipStore>(publication, "committed"));
        SetField(publication, "working", first);
        SetField(publication, "committed", second);
        var before = new PublicationSnapshot(publication);
        int notices = 0;
        world.Changed += (who, stamp, changes) => notices++;
        bool sawCandidate = false;
        bool sawOldView = false;
        bool hit = false;
        FormatException fault = new("X01 actual second publication store write");
        second.After = () =>
        {
            if (!hit && second.Writes.Count == 2)
            {
                hit = true;
                sawCandidate = NewWorkReached(world, mover, ticket, ticket.DueTick) &&
                    first.Store.Contains(eastCell, mover) && !first.Store.Contains(westCell, mover);
                EntityHandle[] observed = new EntityHandle[4];
                ReadCount read = publication.ReadCell(westCell, observed);
                sawOldView = publication.PublishedVersion == version && read.Version == version && read.Written == 1
                    && observed[0] == mover && publication.Contains(westCell, mover) && !publication.Contains(eastCell, mover);
                throw fault;
            }
        };
        QueueMove(world, mover, P + ".move-queued");
        try
        {
            Check(P + ".actual-second-store-fault", RejectExact(world, ticket.DueTick, fault) && hit);
        }
        finally
        {
            second.After = null;
        }
        Check(P + ".working-candidate-old-public", sawCandidate && sawOldView);
        var actual = new HashSet<CellDelta> {
            new(mover, westCell, false), new(mover, eastCell, true),
            new(mover, westCell, true), new(mover, eastCell, false) };
        Check(P + ".only-affected-pairs", first.Writes.Count == 4 && second.Writes.Count == 4 &&
            new HashSet<CellDelta>(first.Writes).SetEquals(actual) && new HashSet<CellDelta>(second.Writes).SetEquals(actual) &&
            first.Store.Contains(peerCell, peer) && second.Store.Contains(peerCell, peer));
        Check(P + ".both-real-buckets-history-restored", before.BucketsRestored() && before.JournalRestored() && before.CursorsRestored());
        Check(P + ".whole-world-old", world.NowTick == clock && world.PublishedVersion == version && notices == 0 && world.PendingStagedCount == 0
            && SameHost(pose, Published(world, mover)) && OldTicket(world, ticket) && Counters(world) == counts
            && world.GetState(observer, mover) == Zone.Visible);
        first.Writes.Clear();
        second.Writes.Clear();
        QueueMove(world, mover, P + ".retry-queued");
        Check(P + ".retry-same-tick", world.Tick(ticket.DueTick) == TickStatus.Published && world.NowTick == ticket.DueTick
            && world.PublishedVersion == version + 1 && world.GetState(observer, mover) == Zone.Hidden && notices == 1
            && first.Store.Contains(eastCell, mover) && second.Store.Contains(eastCell, mover) && first.Writes.Count == 2 && second.Writes.Count == 2
            && first.Store.Contains(peerCell, peer) && second.Store.Contains(peerCell, peer));
    }

    private static (long Version, long Reads, long Rebuilds, long Batches, int Count) RegistryCounters(ObserverSubscriptionRegistry registry)
        => (registry.Version, registry.CellMemberReads, registry.FullRebuilds, registry.BatchCount, registry.ObserverCount);

    private static (long Version, long Reads, long Rebuilds, long Batches, int Count) DispatcherCounters(ObserverChangeDispatcher dispatcher)
        => (dispatcher.LastPublishedVersion, dispatcher.SnapshotCellReads, dispatcher.LocalRebuilds, dispatcher.BatchCount, dispatcher.ObserverCount);

    private static bool SameSubscription(ObserverSubscriptionRegistry registry, ObserverHandle handle, SubscriptionSnapshot old)
    {
        return registry.TryGetSubscription(handle, out SubscriptionSnapshot? current) && current.Version == old.Version &&
            new HashSet<CellKey>(current.Cells.VisibleCells).SetEquals(old.Cells.VisibleCells) &&
            new HashSet<CellKey>(current.Cells.PreloadOnlyCells).SetEquals(old.Cells.PreloadOnlyCells);
    }

    private static bool SameLocal(ObserverChangeDispatcher dispatcher, ObserverHandle handle, ObserverLocalSnapshot old)
    {
        return dispatcher.TryGetLocalState(handle, out ObserverLocalSnapshot? current) && current.Version == old.Version &&
            new HashSet<CellKey>(current.VisibleCells).SetEquals(old.VisibleCells) &&
            new HashSet<CellKey>(current.PreloadOnlyCells).SetEquals(old.PreloadOnlyCells) &&
            new HashSet<LocalMemberRelation>(current.Members).SetEquals(old.Members);
    }

    private static void LateObserversFault()
    {
        const string P = "X01.late-observers";
        using PublicAoiWorld world = World();
        EntityHandle mover = CreateMover(world, P);
        EntityHandle peer = world.Create(1002, peerPosition, box);
        ObserverHandle removing = world.RegisterObserver(ViewAt(0));
        ObserverHandle updating = world.RegisterObserver(ViewAt(1));
        ObserverHandle keeper = world.RegisterObserver(ViewAt(1));
        Require(P + ".seed", peer != default && removing != default && updating != default && keeper != default &&
            world.Tick(0) == TickStatus.Published && world.GetState(removing, mover) == Zone.Visible
            && world.GetState(updating, peer) == Zone.Visible && world.GetState(updating, mover) == Zone.Hidden);
        EntityAppointment ticket = OriginalTicket(world, mover, P);
        Require(P + ".due-after-history-fill", ticket.DueTick > 63);
        bool populated = true;
        for (long tick = 1; tick <= 63; tick++)
        {
            Position sample = new Position((tick & 1) == 0 ? 12 : 12.2, 0, 4);
            populated &= world.SetPosition(peer, sample) == WriteStatus.Queued && world.Tick(tick) == TickStatus.Published;
        }
        SpatialPublication publication = Publication(world);
        Dictionary<long, CellDelta[]> journal = Field<Dictionary<long, CellDelta[]>>(publication, "journal");
        Queue<long> ring = Field<Queue<long>>(publication, "journalOrder");
        long version = world.PublishedVersion;
        Require(P + ".actual-full-real-ring", populated && journal.Count == 64 && ring.Count == 64 &&
            ring.SequenceEqual(Enumerable.Range(0, 64).Select(offset => version - 63 + offset)) && OldTicket(world, ticket));
        long firstVersion = ring.Peek();
        long clock = world.NowTick;
        var before = new PublicationSnapshot(publication);
        HostEntitySnapshot pose = Published(world, mover);
        var counts = Counters(world);
        ObserverSubscriptionRegistry registry = Registry(world);
        ObserverChangeDispatcher dispatcher = Dispatcher(world);
        ObserverZoneReducer reducer = Reducer(world);
        var regCounters = RegistryCounters(registry);
        var dispCounters = DispatcherCounters(dispatcher);
        ObserverHandle[] originalObservers = { removing, updating, keeper };
        var subscriptions = new Dictionary<ObserverHandle, SubscriptionSnapshot>();
        var dispatches = new Dictionary<ObserverHandle, ObserverLocalSnapshot>();
        var hits = new Dictionary<(ObserverHandle, EntityHandle), ObserverZoneState?>();
        foreach (ObserverHandle observer in originalObservers)
        {
            if (!registry.TryGetSubscription(observer, out SubscriptionSnapshot? sub)
                || !dispatcher.TryGetLocalState(observer, out ObserverLocalSnapshot? local))
            {
                throw new InvalidOperationException("原观察者真实订阅丢失");
            }
            subscriptions.Add(observer, sub);
            dispatches.Add(observer, local);
            foreach (EntityHandle entity in new[] { mover, peer })
            {
                hits.Add((observer, entity), reducer.TryGetState(observer, entity, out ObserverZoneState state) ? state : null);
            }
        }

        var notices = new List<(ObserverHandle Observer, long Version, ZoneChange[] Changes)>();
        world.Changed += (who, stamp, changes) => notices.Add((who, stamp, changes.ToArray()));
        QueueMove(world, mover, P + ".move-queued");
        Require(P + ".lifecycle-queued", world.RemoveObserver(removing) == WriteStatus.Queued &&
            world.UpdateObserver(updating, ViewAt(4)) == WriteStatus.Queued);
        ObserverHandle new1 = world.RegisterObserver(ViewAt(4));
        ObserverHandle new2 = world.RegisterObserver(ViewAt(4));
        Require(P + ".two-real-reservations", new1 != default && new2 != default && new1 != new2 &&
            world.GetState(new1, mover) == Zone.NotFound && world.GetState(new2, mover) == Zone.NotFound);
        long keeperOldCursor = ReadCursors(publication)[keeper];
        FormatException fault = new("X01 second new observer actual member flow");
        bool sawWorld = false;
        bool sawLifecycle = false;
        bool sawCursor = false;
        int hit = 0;
        ObserverMemberFlowHandler callback = (observer, eventVersion, kind, changes) =>
        {
            if (observer != new2 || kind != MemberFlowKind.Snapshot)
            {
                return;
            }
            hit++;
            sawWorld = NewWorkReached(world, mover, ticket, ticket.DueTick) && publication.PublishedVersion == version + 1
                && publication.Contains(eastCell, mover) && !publication.Contains(westCell, mover)
                && !journal.ContainsKey(firstVersion) && journal.ContainsKey(version + 1) && notices.Count == 0;
            sawLifecycle = !registry.TryGetSubscription(removing, out _) && !dispatcher.TryGetLocalState(removing, out _)
                && registry.TryGetSubscription(updating, out SubscriptionSnapshot? updated) && updated.Cells.ContainsVisible(eastCell)
                && registry.TryGetSubscription(new1, out _) && registry.TryGetSubscription(new2, out _)
                && dispatcher.TryGetLocalState(new1, out ObserverLocalSnapshot? firstState) && firstState.Contains(eastCell, mover, MemberBand.Visible)
                && dispatcher.TryGetLocalState(new2, out ObserverLocalSnapshot? secondState) && secondState.Contains(eastCell, mover, MemberBand.Visible)
                && reducer.TryGetState(new1, mover, out ObserverZoneState firstHit) && firstHit.VisibleHits > 0
                && reducer.TryGetState(new2, mover, out ObserverZoneState secondHit) && secondHit.VisibleHits > 0
                && !ReadCursors(publication).ContainsKey(removing) && ReadCursors(publication).ContainsKey(new2)
                && changes.Length > 0 && eventVersion == version + 1;
            ObserverConsumeResult consumption = publication.ConsumeObserver(keeper, new CellDelta[8]);
            sawCursor = consumption.Status == ObserverConsumeStatus.Delivered && consumption.CursorBefore == keeperOldCursor
                && consumption.CursorAfter == keeperOldCursor + 1;
            throw fault;
        };
        EventInfo memberFlow = dispatcher.GetType().GetEvent("PreparedMemberFlow", AnyInstance) ??
            throw new MissingMemberException("实际可信 PreparedMemberFlow 缺失");
        memberFlow.GetAddMethod(true)!.Invoke(dispatcher, new object[] { callback });
        try
        {
            Check(P + ".actual-second-new-observer-fault", RejectExact(world, ticket.DueTick, fault) && hit == 1);
        }
        finally
        {
            memberFlow.GetRemoveMethod(true)!.Invoke(dispatcher, new object[] { callback });
        }
        Check(P + ".true-late-work-lifecycle-eviction", sawWorld && sawLifecycle && sawCursor);
        Check(P + ".whole-world-old", world.NowTick == clock && world.PublishedVersion == version && world.PendingStagedCount == 0
            && notices.Count == 0 && SameHost(pose, Published(world, mover)) && OldTicket(world, ticket) && Counters(world) == counts);
        Check(P + ".exact-ring-and-old-cursors", before.BucketsRestored() && before.JournalRestored() && before.CursorsRestored());
        Check(P + ".registry-dispatch-exact", RegistryCounters(registry) == regCounters && DispatcherCounters(dispatcher) == dispCounters
            && originalObservers.All(observer => SameSubscription(registry, observer, subscriptions[observer]) &&
                SameLocal(dispatcher, observer, dispatches[observer])));
        Check(P + ".reducer-old-counts", hits.All(item =>
        {
            bool present = reducer.TryGetState(item.Key.Item1, item.Key.Item2, out ObserverZoneState state);
            return present == item.Value.HasValue && (!present || state.Equals(item.Value!.Value));
        }));
        Check(P + ".old-reads-and-provisional-invalid", world.GetState(removing, mover) == Zone.Visible &&
            world.GetState(updating, peer) == Zone.Visible && world.GetState(keeper, peer) == Zone.Visible &&
            world.GetState(new1, mover) == Zone.NotFound && world.GetState(new2, mover) == Zone.NotFound &&
            !registry.TryGetSubscription(new1, out _) && !dispatcher.TryGetLocalState(new2, out _)
            && world.UpdateObserver(new1, ViewAt(0)) == WriteStatus.InvalidHandle
            && world.UpdateObserver(new2, ViewAt(0)) == WriteStatus.InvalidHandle);

        QueueMove(world, mover, P + ".retry-move");
        Require(P + ".retry-lifecycle", world.RemoveObserver(removing) == WriteStatus.Queued &&
            world.UpdateObserver(updating, ViewAt(4)) == WriteStatus.Queued);
        ObserverHandle retry1 = world.RegisterObserver(ViewAt(4));
        ObserverHandle retry2 = world.RegisterObserver(ViewAt(4));
        var previous = new[] { new1, new2 }.ToDictionary(handle => handle.Slot);
        Require(P + ".old-reservation-generations-burned", retry1 != default && retry2 != default && retry1.Slot != retry2.Slot
            && new[] { retry1, retry2 }.All(handle => previous.TryGetValue(handle.Slot, out ObserverHandle old) &&
                handle.Generation > old.Generation));
        Check(P + ".same-tick-retry-complete", world.Tick(ticket.DueTick) == TickStatus.Published && world.NowTick == ticket.DueTick
            && world.PublishedVersion == version + 1 && !journal.ContainsKey(firstVersion) && journal.Count == 64 && ring.Count == 64
            && ring.Peek() == firstVersion + 1 && world.GetState(removing, mover) == Zone.NotFound
            && world.GetState(updating, mover) == Zone.Visible && world.GetState(updating, peer) == Zone.Hidden
            && world.GetState(retry1, mover) == Zone.Visible && world.GetState(retry2, mover) == Zone.Visible
            && world.GetState(new1, mover) == Zone.NotFound && world.GetState(new2, mover) == Zone.NotFound);
        Check(P + ".actual-net-notice-only", notices.Count == 1 && notices[0].Observer == updating
            && notices[0].Version == version + 1 && new HashSet<ZoneChange>(notices[0].Changes).SetEquals(new[] {
                new ZoneChange(mover, Zone.Hidden, Zone.Visible), new ZoneChange(peer, Zone.Visible, Zone.Hidden) }));
    }
}
