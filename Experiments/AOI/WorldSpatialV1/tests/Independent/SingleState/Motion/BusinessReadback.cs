using System;
using System.Collections.Generic;
using System.Linq;
using WorldSpatial.V1.Contracts;
using WorldSpatial.V1.Geometry;
using WorldSpatial.V1.Integration.Deadline;
using WorldSpatial.V1.Integration.PublicFacade;
using WorldSpatial.V1.Membership.Delta;
using WorldSpatial.V1.Membership.LayerRouter;
using WorldSpatial.V1.Ports;
using WorldSpatial.V1.Precision;
using WorldSpatial.V1.Storage.Rows;
using static WorldSpatial.V1.Tests.Independent.SingleState.Motion.ProductRun;

namespace WorldSpatial.V1.Tests.Independent.SingleState.Motion
{
    /// <summary>交叉核对实体、A08 保守登记、A07 路由、A18 发布反查与活观察者逐项读回。</summary>
    internal sealed class BusinessReadback
    {
        private readonly PublicAoiWorld world;
        private readonly Ledger ledger;
        private readonly MotionProbe probe;
        private readonly Dictionary<int, EntityHandle> entities;
        private readonly Dictionary<int, ObserverHandle> observers;
        private readonly AppointmentReadback appointments;
        private readonly HashSet<Cell> publishedKeys = new();
        private readonly HashSet<CellKey> routedKeys = new();
        private readonly string id;
        private long? initialVersion;

        internal BusinessReadback(PublicAoiWorld world, Ledger ledger, MotionProbe probe,
            Dictionary<int, EntityHandle> entities, Dictionary<int, ObserverHandle> observers, string id)
        {
            this.world = world;
            this.ledger = ledger;
            this.probe = probe;
            this.entities = entities;
            this.observers = observers;
            this.id = id;
            appointments = new AppointmentReadback(world, probe, ledger, id);
        }

        /// <summary>输入前保持前一版可读，提交后用新期望核查。读回不参与生成下一拍的真值。</summary>
        internal void Check(Truth expected, bool post)
        {
            initialVersion ??= world.PublishedVersion;
            ledger.Check("worldVersion", initialVersion + expected.WorldVersionDelta, world.PublishedVersion);
            ledger.Check("now", expected.Tick, world.NowTick);
            ledger.Check("entityCount", expected.Entities.Length, world.Diagnostics.DenseRowCount);
            ledger.Check("observerCount", expected.Observers.Count, world.ObserverCount);
            ledger.Check("syncErrors", 0, world.ObserverSyncFailures);
            ledger.Check("publishErrors", 0, world.PublishFailures);
            ledger.Check("appointmentErrors", 0, world.AppointmentFailures);
            ledger.Check("remapErrors", 0, world.Diagnostics.DenseRemapFailureCount);
            ledger.Observe("counters", new
            {
                world.ProcessedDueCount,
                world.PoseOnlySampleCount,
                world.RecheckCount,
                world.RebuildCount,
                world.BoundaryPredictionCount,
                world.IssuedCertificateCount,
                world.LayerRouterVersion,
                world.LayerCoverageApplyCount,
                world.RejectedDue
            });
            foreach (EntityTruth e in expected.Entities)
            {
                EntityHandle entity = entities[e.Id];
                ledger.Observe("entity", new { e.Id, entity });
                ledger.Check("find", true, world.TryFindById(e.Id, out EntityHandle found));
                ledger.Check("handle", entity, found);
                ledger.Check("dense", true, world.Diagnostics.TryGetDenseRow(entity, out HotRow row));
                ledger.Check("denseHandle", entity, row.Handle);
                ledger.Check("reverse", true, world.Diagnostics.TryGetDenseHandle(row.DenseIndex, out EntityHandle mapped));
                ledger.Check("reverseHandle", entity, mapped);
                if (!world.TryGetPublishedEntity(entity, out HostEntitySnapshot snapshot))
                {
                    ledger.Check("snapshot", true, false);
                    continue;
                }
                ledger.Observe("snapshot", snapshot);
                ledger.Check("snapshotHandle", entity, snapshot.Entity);
                ledger.Check("position", e.Position, new Point(snapshot.X, snapshot.Y, snapshot.Z));
                ledger.Check("rotation", RotationOf(e.Orientation), snapshot.Orientation);
                ledger.Check("shape", ShapeOf(e.Shape), snapshot.Shape);
                ledger.Check("planPresent", e.Plan.HasValue, snapshot.HasPlan);
                ledger.Check("plan", e.Plan is Prediction p ? PlanOf(p) : default(MotionPlan), snapshot.Plan);
                appointments.Check(entity, e, snapshot, expected.Tick, post);
                CheckRegistration(e, entity, snapshot, expected.Tick, post);
            }
            Dictionary<int, List<Cell>> actual = CheckCells(expected.Entities);
            foreach ((int key, ObserverHandle observer) in observers.OrderBy(p => p.Key))
            {
                bool alive = expected.Observers.TryGetValue(key, out Watch view);
                ledger.Observe("observer", new { key, observer, alive, view });
                CheckList(expected, key, observer, alive, Zone.Visible);
                CheckList(expected, key, observer, alive, Zone.Preload);
                foreach (EntityTruth e in expected.Entities)
                {
                    EntityHandle handle = entities[e.Id];
                    Zone state = world.GetState(observer, handle);
                    ledger.Observe("pair", new { key, observer, e.Id, handle });
                    ledger.Check("reducerRead", alive, world.TryGetObserverZone(observer, handle, out Zone reduced));
                    if (!alive)
                    {
                        ledger.Check("retired", Zone.NotFound, state);
                        ledger.Check("retiredReducer", Zone.NotFound, reduced);
                        continue;
                    }
                    Relation relation = expected.Relations.Single(r => r.Observer == key && r.Entity == e.Id);
                    ledger.Check("coarse", relation.Zone, state.ToString());
                    ledger.Check("reducer", relation.Zone, reduced.ToString());
                    ledger.Check("publishedIntersection", Truth.Coarse(actual[e.Id].ToArray(), view), state.ToString());
                    CheckPrecision(observer, handle, e, relation, view, expected.WorldVersionDelta);
                }
            }
        }

        private void CheckRegistration(EntityTruth e, EntityHandle handle, HostEntitySnapshot snapshot, long tick, bool post)
        {
            ledger.Observe("currentB", e.TrueB);
            ledger.Check("lastCheckedB", e.LastCheckedB, Values(snapshot.TightBounds));
            ledger.Check("fatA", e.FatA, Values(snapshot.FatBounds));
            ledger.Check("AcontainsB", true, Values(snapshot.FatBounds).Contains(e.TrueB));
            CellKey[] required = e.TrueB.Cells().Select(Key).ToArray();
            CellKey[] wantedG = e.RegisteredG.Select(Key).ToArray();
            ledger.Check("G", wantedG, snapshot.RegisteredCells);
            ledger.Check("BsubsetG", Array.Empty<CellKey>(), required.Except(snapshot.RegisteredCells).ToArray());
            ledger.Check("AsubsetG", Array.Empty<CellKey>(),
                Values(snapshot.FatBounds).Cells().Select(Key).Except(snapshot.RegisteredCells).ToArray());
            ledger.Check("routeRead", true, world.TryGetDynamicRoute(handle, out DynamicRoute route));
            ledger.Check("route", e.Route, route.ToString());
            publishedKeys.UnionWith(e.RegisteredG);
            publishedKeys.UnionWith(e.TrueB.Cells());
            publishedKeys.UnionWith(e.Published);
            publishedKeys.UnionWith(snapshot.RegisteredCells.Select(c => new Cell(c.X, c.Z)));
            routedKeys.UnionWith(e.Routed.Select(c => new CellKey(Enum.Parse<IndexLayer>(e.Route), c.X, c.Z)));
            foreach (bool proved in new[] { true, false })
            {
                if (!world.TryBuildPrecisionCoverage(handle, proved, out PrecisionCoverage coverage))
                {
                    ledger.Check("coverage", true, false);
                    continue;
                }
                CellKey[] cells = coverage.Cells.ToArray();
                ledger.Check("coverageLayer", IndexLayer.Coarse, coverage.Layer);
                ledger.Check("coverageVersion", world.PublishedVersion, coverage.RegistrationVersion);
                ledger.Check("coverageComplete", proved, coverage.IsComplete);
                ledger.Check("coverageCells", e.Published.Select(Key).ToArray(), cells);
                publishedKeys.UnionWith(cells.Select(c => new Cell(c.X, c.Z)));
                if (post && proved && id == "G01-explicit-pose" && tick == 40)
                {
                    ledger.Control("stale-explicit-layer", e.Published.Select(Key).ToArray(), cells,
                        new[] { Key(new Cell(1, 0)) });
                }
            }
            if (post && id == "G01-positive-touch" && tick == 20)
            {
                ledger.Control("missing-closed-cell", wantedG, snapshot.RegisteredCells,
                    snapshot.RegisteredCells.Where(c => c.X != 1).ToArray());
            }
        }

        /// <summary>保留曾经出现的格，既验新格成员，也验旧格反查不再泄漏。</summary>
        private Dictionary<int, List<Cell>> CheckCells(EntityTruth[] truth)
        {
            var actual = truth.ToDictionary(e => e.Id, _ => new List<Cell>());
            var buffer = new EntityHandle[entities.Count + 1];
            foreach (Cell c in publishedKeys.OrderBy(c => c.X).ThenBy(c => c.Z))
            {
                EntityHandle[] wanted = Ordered(truth.Where(e => e.Published.Contains(c)).Select(e => entities[e.Id]));
                ReadCount count = world.ReadPublishedCell(Key(c), buffer);
                EntityHandle[] members = buffer.Take(count.Written).ToArray();
                ledger.Observe("A18", new { c, count, members });
                ledger.Check("A18.read", new ReadCount(ReadStatus.Complete, wanted.Length, wanted.Length,
                    world.PublishedVersion), count);
                ledger.Check("A18.members", wanted, Ordered(members));
                foreach (EntityTruth e in truth)
                {
                    if (members.Contains(entities[e.Id]))
                    {
                        actual[e.Id].Add(c);
                    }
                }
            }
            foreach (CellKey key in routedKeys.OrderBy(c => c.Layer).ThenBy(c => c.X).ThenBy(c => c.Z))
            {
                EntityHandle[] wanted = Ordered(truth.Where(e => e.Route == key.Layer.ToString()
                    && e.Routed.Contains(new Cell(key.X, key.Z))).Select(e => entities[e.Id]));
                CellReadResult count = probe.Router.ReadCell(key, buffer);
                EntityHandle[] members = buffer.Take(count.Written).ToArray();
                ledger.Observe("A07", new { key, count, members });
                ledger.Check("A07.read", new CellReadResult(CellReadStatus.Complete, wanted.Length, wanted.Length,
                    world.LayerRouterVersion), count);
                ledger.Check("A07.members", wanted, Ordered(members));
            }
            return actual;
        }

        private void CheckList(Truth frame, int id, ObserverHandle observer, bool alive, Zone zone)
        {
            EntityHandle[] wanted = Ordered(frame.Relations.Where(r => r.Observer == id && r.Zone == zone.ToString())
                .Select(r => entities[r.Entity]));
            var buffer = new EntityHandle[entities.Count + 1];
            ReadCount count = zone == Zone.Visible ? world.GetVisible(observer, buffer) : world.GetPreload(observer, buffer);
            EntityHandle[] members = buffer.Take(count.Written).ToArray();
            ledger.Observe("list", new { observer, zone, count, members });
            ledger.Check("listRead", new ReadCount(alive ? ReadStatus.Complete : ReadStatus.InvalidObserver,
                wanted.Length, wanted.Length, world.PublishedVersion), count);
            ledger.Check("listMembers", wanted, Ordered(members));
        }

        /// <summary>显式覆盖不含真盒时不能声称覆盖已证明。始终执行几何精判，有完整证明时再核对证明路径。</summary>
        private void CheckPrecision(ObserverHandle observer, EntityHandle handle, EntityTruth e,
            Relation relation, Watch watch, long version)
        {
            bool complete = !e.TrueB.Cells().Except(e.Published).Any();
            bool visible = Evaluate(watch.Visible, relation.InVisible, version * 2 + 1);
            bool preload = Evaluate(watch.Preload, relation.InPreload, version * 2 + 2);
            ledger.Check("exactZone", relation.ExactZone, visible ? "Visible" : preload ? "Preload" : "Hidden");

            bool Evaluate(Rect rect, bool included, long viewVersion)
            {
                var bounds = new WorldBounds(rect.MinX, watch.MinY, rect.MinZ, rect.MaxX, watch.MaxY, rect.MaxZ);
                var view = new BoxPrecisionView(viewVersion, bounds);
                bool outside = e.Published.All(c => (c.X + 1) * 8 < rect.MinX || c.X * 8 > rect.MaxX
                    || (c.Z + 1) * 8 < rect.MinZ || c.Z * 8 > rect.MaxZ);
                bool hit = false;
                foreach (bool proved in complete ? new[] { true, false } : new[] { false })
                {
                    ledger.Check("preciseRead", true,
                        world.TryEvaluatePrecision(observer, handle, view, proved, out PrecisionResult result));
                    ledger.Observe("precise", new { viewVersion, bounds, proved, result });
                    ledger.Check("preciseVerdict", included, result.IsVisible);
                    ledger.Check("preciseDecision", proved && outside ? PrecisionDecision.FullOutsideProof
                        : PrecisionDecision.ExactGeometry, result.Decision);
                    ledger.Check("preciseFresh", false, result.FromCache);
                    hit = result.IsVisible;
                }
                return hit;
            }
        }

        private static CellKey Key(Cell cell) => new(IndexLayer.Coarse, cell.X, cell.Z);

        private static EntityHandle[] Ordered(IEnumerable<EntityHandle> handles) =>
            handles.OrderBy(h => h.Slot).ThenBy(h => h.Generation).ToArray();

        private static Bounds Values(WorldBounds b) => new(b.MinX, b.MinY, b.MinZ, b.MaxX, b.MaxY, b.MaxZ);
    }
}
