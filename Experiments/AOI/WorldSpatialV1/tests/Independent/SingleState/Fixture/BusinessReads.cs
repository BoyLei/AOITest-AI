using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using WorldSpatial.V1.Contracts;
using WorldSpatial.V1.Geometry;
using WorldSpatial.V1.Integration.Deadline;
using WorldSpatial.V1.Integration.PublicFacade;
using WorldSpatial.V1.Membership.LayerRouter;
using WorldSpatial.V1.Ports;
using WorldSpatial.V1.Prediction.Boundaries;
using WorldSpatial.V1.Prediction.Safety;
using WorldSpatial.V1.Storage.Rows;
using static WorldSpatial.V1.Tests.SingleState.Fixture.ExpectedWorld;
using static WorldSpatial.V1.Tests.SingleState.Fixture.FrozenInputs;
using static WorldSpatial.V1.Tests.SingleState.Fixture.Program;

namespace WorldSpatial.V1.Tests.SingleState.Fixture
{
    /// <summary>按 P02 逐活体、逐观察者和新旧发布格并集读取，逐项断言并保留原始顺序。诊断查询独立于业务读量。</summary>
    internal sealed class BusinessReads
    {
        private readonly PublicAoiWorld world;
        private readonly EntityHandle[] handles;
        private readonly ObserverHandle[] observers;
        private readonly StreamWriter snapshots;
        private readonly StreamWriter reads;
        private readonly EntityHandle[] buffer = new EntityHandle[EntityCount];
        private readonly long[] poses = new long[Total];
        private readonly HashSet<CellKey> previous = new();
        private readonly HashSet<CellKey> current = new();
        private readonly HashSet<EntityHandle> expectedList = new();
        private int live;
        private int states;
        private int visibleCalls;
        private int visible;
        private int preloadCalls;
        private int preload;
        private int cells;
        private int members;

        internal BusinessReads(PublicAoiWorld world, EntityHandle[] handles, ObserverHandle[] observers,
            StreamWriter snapshots, StreamWriter reads)
        {
            this.world = world;
            this.handles = handles;
            this.observers = observers;
            this.snapshots = snapshots;
            this.reads = reads;
            snapshots.WriteLine("tick\tindex\tslot\tgeneration\tdense\tpose\tshapeVersion\tposition\trotation\tshape\thasPlan\tplan\tfat\ttight\treservation\tdue\troute\thasCert\tcertificate\tregisteredCells");
            reads.WriteLine("tick\tkind\tkey\tstatus\tversion\trequired\twritten\titemsInReturnedOrder");
        }

        internal int PositionChanges { get; private set; }
        internal int RemovedProbes { get; private set; }
        internal string Counts => $"{live}\t{states}\t{visibleCalls}\t{visible}\t{preloadCalls}\t{preload}\t{cells}\t{members}";

        internal void Check(long tick, ExpectedWorld truth, TicketProbe probe, bool[] touched)
        {
            live = states = visibleCalls = visible = preloadCalls = preload = cells = members = 0;
            PositionChanges = 0;
            RemovedProbes = 0;
            current.Clear();
            foreach (int i in truth.Live)
            {
                ExpectedEntity entity = truth.Entities[i];
                EntityHandle handle = handles[i];
                if (!world.TryGetPublishedEntity(handle, out HostEntitySnapshot snapshot))
                {
                    throw new InvalidDataException($"Missing snapshot {i} {handle}");
                }
                live++;
                if (poses[i] > 0 && snapshot.PoseVersion != poses[i])
                {
                    PositionChanges++;
                }
                poses[i] = snapshot.PoseVersion;
                CheckSnapshot(tick, i, entity, handle, snapshot);
                bool consumed = probe.Observe(tick, i, entity, handle, snapshot, touched[i]);
                if (consumed != truth.Due.Contains(i))
                {
                    throw new InvalidDataException($"T{tick} i={i} due expected {truth.Due.Contains(i)}, witnessed {consumed}");
                }
            }
            if (tick == 60)
            {
                CheckRemoved(tick, truth, probe);
            }
            CheckObservers(tick, truth);
            CheckCells(tick, truth);
            Require(live == EntityCount && PositionChanges == truth.Positions && states == observers.Length * live
                && visibleCalls == observers.Length && preloadCalls == observers.Length
                && cells == truth.ReadCells.Count && members == truth.MembershipCount,
                $"Read counts {Counts}, position changes {PositionChanges}/{truth.Positions}");
        }

        private void CheckSnapshot(long tick, int i, ExpectedEntity entity, EntityHandle handle, HostEntitySnapshot snapshot)
        {
            if (!world.TryFindById(entity.BusinessId, out EntityHandle found) || found != handle
                || !world.Diagnostics.TryGetDenseRow(handle, out HotRow row) || row.Handle != handle
                || !world.Diagnostics.TryGetDenseHandle(row.DenseIndex, out EntityHandle reverse) || reverse != handle
                || !world.TryGetDynamicRoute(handle, out DynamicRoute route) || route != DynamicRoute.Fine)
            {
                throw new InvalidDataException($"Identity, route or dense binding mismatch {i} {handle} id={entity.BusinessId}");
            }
            var p = new Position(snapshot.X, snapshot.Y, snapshot.Z);
            snapshots.Write($"{tick}\t{i}\t{snapshot.Entity.Slot}\t{snapshot.Entity.Generation}\t{row.DenseIndex}\t{snapshot.PoseVersion}\t{snapshot.ShapeVersion}\t{Bits(p)}\t{Orientation(snapshot.Orientation)}\t{Shape(snapshot.Shape)}\t{snapshot.HasPlan}\t{Plan(snapshot.Plan)}\t{Box(snapshot.FatBounds)}\t{Box(snapshot.TightBounds)}\t{snapshot.ReservationRevision}\t{snapshot.ReservationDueTick}\t{route}\t{snapshot.HasCertificate}\t{Certificate(snapshot)}\t");
            ExpectedWorld.Range range = Grid(entity.Fat);
            CellKey[] registered = snapshot.RegisteredCells;
            for (int n = 0; n < registered.Length; n++)
            {
                CellKey key = registered[n];
                snapshots.Write($"{(int)key.Layer},{key.X},{key.Z}|");
                if (!range.Contains(key) || Array.IndexOf(registered, key, 0, n) >= 0)
                {
                    throw new InvalidDataException($"G[{n}] invalid for {i}: actual {key}, expected {range}");
                }
                current.Add(key);
            }
            snapshots.WriteLine();
            if (snapshot.Entity != handle || p != entity.Position || snapshot.Orientation != Rotation.Identity
                || snapshot.PoseVersion != entity.PoseVersion || snapshot.Shape != entity.Shape || snapshot.ShapeVersion != 1
                || snapshot.HasPlan != (entity.Plan.Revision != 0) || snapshot.Plan != entity.Plan
                || snapshot.TightBounds != entity.Tight || snapshot.FatBounds != entity.Fat
                || snapshot.ReservationRevision != entity.Reservation || snapshot.ReservationDueTick != entity.Due
                || registered.Length != range.Count || Grid(entity.Body) != range)
            {
                throw new InvalidDataException($"Entity {i} expected {handle} p={entity.Position} pose={entity.PoseVersion} {entity.Shape} {entity.Plan} A={entity.Fat} B={entity.Tight} R={entity.Reservation}/{entity.Due} G={range}, actual {snapshot.Entity} p={p} pose={snapshot.PoseVersion} {snapshot.Shape} {snapshot.Plan} A={snapshot.FatBounds} B={snapshot.TightBounds} R={snapshot.ReservationRevision}/{snapshot.ReservationDueTick} count={registered.Length}");
            }

            bool has = world.TryGetCertificate(handle, out SafetyCertificate c);
            if (has != entity.Active || has != snapshot.HasCertificate || c != snapshot.Certificate
                || (has && (c.Entity != handle || c.IssuedTick != entity.Issued || c.ExpiresTick != entity.Due
                    || c.EffectiveHorizonTicks != entity.Due - entity.Issued || c.Plan != entity.Plan
                    || c.PoseVersion != entity.IssuedPose || c.ShapeVersion != 1 || c.Shape != entity.Shape
                    || c.ReservationRevision != entity.Reservation || c.StartPosition != entity.Anchor
                    || c.Orientation != Rotation.Identity || c.Sweep != entity.Sweep)))
            {
                throw new InvalidDataException($"Certificate {i} expected active={entity.Active} issued={entity.Issued} due={entity.Due} pose={entity.IssuedPose} sweep={entity.Sweep}, actual {c} snapshot={snapshot.Certificate}");
            }
        }

        private void CheckRemoved(long tick, ExpectedWorld truth, TicketProbe probe)
        {
            for (int i = SurvivorCount; i < EntityCount; i++)
            {
                EntityHandle old = handles[i];
                ExpectedEntity entity = truth.Entities[i];
                bool gone = !world.TryFindById(entity.BusinessId, out _) && !world.Diagnostics.TryGetDenseRow(old, out _)
                    && !world.TryGetCertificate(old, out _) && !world.TryGetDynamicRoute(old, out _)
                    && !probe.Observe(tick, i, entity, old, null, true);
                reads.WriteLine($"{tick}\tRemoved\t{i}\t{gone}\t{world.PublishedVersion}\t-\t-\t{old.Slot}/{old.Generation}");
                Require(gone, $"Removed handle still active {i} {old}");
                RemovedProbes++;
            }
        }

        private void CheckObservers(long tick, ExpectedWorld truth)
        {
            for (int o = 0; o < observers.Length; o++)
            {
                ObserverHandle observer = observers[o];
                reads.Write($"{tick}\tGetState\t{o}\t-\t{world.PublishedVersion}\t-\t-\t");
                foreach (int i in truth.Live)
                {
                    Zone actual = world.GetState(observer, handles[i]);
                    states++;
                    reads.Write($"{i}:{(int)actual}|");
                    if (actual != truth.GetZone(o, i))
                    {
                        throw new InvalidDataException($"Observer {o} i={i} expected {truth.GetZone(o, i)} actual {actual}");
                    }
                }
                reads.WriteLine();
                ReadCount v = world.GetVisible(observer, buffer);
                visibleCalls++;
                visible += v.Written;
                CheckBand(tick, truth, o, Zone.Visible, v);
                ReadCount u = world.GetPreload(observer, buffer);
                preloadCalls++;
                preload += u.Written;
                CheckBand(tick, truth, o, Zone.Preload, u);
            }
        }

        private void CheckBand(long tick, ExpectedWorld truth, int o, Zone band, ReadCount count)
        {
            expectedList.Clear();
            foreach (int i in truth.Live)
            {
                if (truth.GetZone(o, i) == band)
                {
                    expectedList.Add(handles[i]);
                }
            }
            CheckList(tick, band.ToString(), o.ToString(), count);
        }

        private void CheckCells(long tick, ExpectedWorld truth)
        {
            previous.UnionWith(current);
            Require(previous.SetEquals(truth.ReadCells), $"Cell union {previous.Count}/{truth.ReadCells.Count}");
            foreach (CellKey key in previous.OrderBy(k => k.X).ThenBy(k => k.Z))
            {
                ReadCount count = world.ReadPublishedCell(key, buffer);
                cells++;
                members += count.Written;
                expectedList.Clear();
                if (truth.Members.TryGetValue(key, out List<int>? expected))
                {
                    foreach (int i in expected)
                    {
                        expectedList.Add(handles[i]);
                    }
                }
                CheckList(tick, "Cell", $"{(int)key.Layer},{key.X},{key.Z}", count);
            }
            previous.Clear();
            previous.UnionWith(current);
        }

        private void CheckList(long tick, string kind, string key, ReadCount count)
        {
            int required = expectedList.Count;
            reads.Write($"{tick}\t{kind}\t{key}\t{count.Status}\t{count.Version}\t{count.Required}\t{count.Written}\t");
            for (int j = 0; j < count.Written; j++)
            {
                EntityHandle actual = buffer[j];
                reads.Write($"{actual.Slot}/{actual.Generation}|");
                if (!expectedList.Remove(actual))
                {
                    throw new InvalidDataException($"{kind} {key} unexpected or repeated [{j}] {actual}");
                }
            }
            reads.WriteLine();
            if (count.Status != ReadStatus.Complete || count.Version != world.PublishedVersion ||
                count.Required != required || count.Written != required || expectedList.Count != 0)
            {
                throw new InvalidDataException($"{kind} {key} expected count={required} v={world.PublishedVersion} actual={count}");
            }
        }

        private static string Hex(double value) => BitConverter.DoubleToInt64Bits(value).ToString("x16");

        private static string Orientation(Rotation q) => $"{Hex(q.X)},{Hex(q.Y)},{Hex(q.Z)},{Hex(q.W)}";

        private static string Shape(ShapeConfig s) => $"{s.Kind},{Bits(s.LocalCenter)},{Bits(s.Size)},{Hex(s.Radius)},{Hex(s.Height)}";

        private static string Plan(MotionPlan p) => $"{Bits(p.VelocityPerSecond)},{p.ValidUntilTick},{p.Revision},{p.Trust}";

        private static string Box(WorldBounds b) => $"{Hex(b.MinX)},{Hex(b.MinY)},{Hex(b.MinZ)},{Hex(b.MaxX)},{Hex(b.MaxY)},{Hex(b.MaxZ)}";

        private static string Certificate(HostEntitySnapshot snapshot)
        {
            if (!snapshot.HasCertificate)
            {
                return "-";
            }
            SafetyCertificate c = snapshot.Certificate;
            SweepBounds b = c.Sweep;
            return $"{c.Entity.Slot}/{c.Entity.Generation},{c.IssuedTick},{c.ExpiresTick},{c.EffectiveHorizonTicks},{Plan(c.Plan)},{c.PoseVersion},{c.ShapeVersion},{c.ReservationRevision},{Bits(c.StartPosition)},{Orientation(c.Orientation)},{Shape(c.Shape)},{Hex(b.MinX)},{Hex(b.MinY)},{Hex(b.MinZ)},{Hex(b.MaxX)},{Hex(b.MaxY)},{Hex(b.MaxZ)}";
        }
    }
}
