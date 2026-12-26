using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using WorldSpatial.V1.Contracts;
using WorldSpatial.V1.Deadline;
using WorldSpatial.V1.Integration.Deadline;
using WorldSpatial.V1.Integration.PublicFacade;
using WorldSpatial.V1.Membership.LayerRouter;
using WorldSpatial.V1.Ports;
using WorldSpatial.V1.Prediction.Safety;

namespace WorldSpatial.V1.Tests.Independent.SingleState.Motion
{
    /// <summary>按整拍输入选择唯一公开入口，记录受理、派发和返回后的完整业务读回。</summary>
    internal sealed class ProductRun
    {
        private readonly PublicAoiWorld world;
        private readonly MotionProbe probe;
        private readonly Ledger ledger;
        private readonly Dictionary<int, EntityHandle> entities = new();
        private readonly Dictionary<int, ObserverHandle> observers = new();
        private readonly List<Batch> callbacks = new();
        private readonly BusinessReadback readback;
        private readonly string id;
        private readonly bool direct;
        private int directCount;
        private long eventNumber;

        /// <summary>回调借用期间复制原序事件，并立即用公开查询核对已发布状态。</summary>
        private sealed record Batch(long Sequence, ObserverHandle Observer, long Version, ZoneChange[] Changes,
            long ReadVersion, long ReadClock, Zone[] ReadState);

        private ProductRun(PublicAoiWorld world, string arm, string id, Ledger ledger)
        {
            this.world = world;
            this.ledger = ledger;
            this.id = id;
            direct = arm == "C-direct";
            probe = new MotionProbe(world);
            readback = new BusinessReadback(world, ledger, probe, entities, observers, id);
            world.Changed += Receive;
        }

        /// <summary>每臂每例使用新会话，不复用前例的世界、票或初始化结果。</summary>
        [MethodImpl(MethodImplOptions.NoInlining)]
        internal static int Execute(string arm, string directory, Scenario[] cases, Truth[][] truth)
        {
            using var ledger = new Ledger(directory);
            long session = (BitConverter.ToInt64(Guid.NewGuid().ToByteArray()) & (long.MaxValue >> 1)) + 1;
            for (int i = 0; i < cases.Length; i++)
            {
                Scenario scenario = cases[i];
                var owner = new WorldSession(session + i, session + cases.Length + i);
                ledger.Start(scenario.Id, scenario.Settings.StartTick, owner);
                try
                {
                    using PublicAoiWorld world = Create(arm, owner, scenario.Settings);
                    var run = new ProductRun(world, arm, scenario.Id, ledger);
                    ledger.Check("owner", owner, world.Owner);
                    ledger.Check("provider", scenario.Settings.Provider, world.ProviderKind.ToString());
                    ledger.Check("initialTick", scenario.Settings.StartTick, world.NowTick);
                    ledger.Check("initialRows", 0, world.Diagnostics.DenseRowCount);
                    for (int f = 0; f < scenario.Steps.Length; f++)
                    {
                        run.Advance(scenario.Steps[f].Input, truth[i][f], f == 0 ? null : truth[i][f - 1]);
                    }
                    ledger.At(scenario.Steps[^1].Input.Tick, "submit");
                    ledger.Check("directCount", run.direct ? scenario.Steps.Count(s => s.Input.DirectEligible) : 0,
                        run.directCount);
                }
                catch (Exception ex)
                {
                    ledger.Error(ex);
                }
            }
            return ledger.Complete(directory);
        }

        private static PublicAoiWorld Create(string arm, WorldSession owner, Settings settings)
        {
            var options = new DeadlineHostOptions
            {
                StartTick = settings.StartTick,
                Layer = Enum.Parse<IndexLayer>(settings.Layer),
                CellWidth = settings.CellWidth,
                SafetyMargin = settings.SafetyMargin,
                TicksPerSecond = settings.TicksPerSecond,
                PredictionLimitTicks = settings.PredictionLimitTicks,
                PredictionEnabled = settings.PredictionEnabled,
                VisibleTicks = settings.VisibleTicks,
                PreloadTicks = settings.PreloadTicks,
                ExternalTicks = settings.ExternalTicks,
                FineCellLimit = settings.FineCellLimit,
                CoarseCellLimit = settings.CoarseCellLimit,
                CoarseRatio = settings.CoarseRatio,
                Capacity = settings.Capacity,
                FishSpokes = settings.FishSpokes
            };
#if CANDIDATE
            if (arm is "C-direct" or "C-legacy")
            {
                return PublicAoiWorld.CreateDirectPositionsWorld(owner, DeadlineProviderKind.FishMMO, options);
            }
#endif
            return new PublicAoiWorld(owner, DeadlineProviderKind.FishMMO, options);
        }

        private void Receive(ObserverHandle observer, long version, ReadOnlySpan<ZoneChange> changes)
        {
            ZoneChange[] copy = changes.ToArray();
            callbacks.Add(new Batch(++eventNumber, observer, version, copy, world.PublishedVersion, world.NowTick,
                copy.Select(c => world.GetState(observer, c.Entity)).ToArray()));
        }

        private void Advance(Input input, Truth expected, Truth? previous)
        {
            ledger.At(input.Tick, "before");
            ledger.Observe("input", input);
            if (previous != null)
            {
                readback.Check(previous, false);
            }
            long version = world.PublishedVersion;
            long due = world.ProcessedDueCount;
            long poseOnly = world.PoseOnlySampleCount;
            long router = world.LayerRouterVersion;
            long sequence = eventNumber;
            long changes = world.Diagnostics.CallbackChangeCount;
            callbacks.Clear();
            ledger.Check("empty", 0, world.PendingStagedCount);
            if (input.InjectWrongReservation || expected.ExactPath.HasValue)
            {
                ProbePath(input, expected);
            }
            ledger.At(input.Tick, "submit");
            if (direct && input.DirectEligible)
            {
                if (previous == null || world.PendingStagedCount != 0)
                {
                    throw new InvalidOperationException("Not idle or not initialized");
                }
                SubmitDirect(input);
                directCount++;
            }
            else
            {
                foreach (Command c in input.Commands)
                {
                    Enqueue(c);
                }
                ledger.Check("pending", input.Commands.Length, world.PendingStagedCount);
                ledger.Check("prepublish.version", version, world.PublishedVersion);
                ledger.Check("prepublish.clock", previous?.Tick ?? input.Tick, world.NowTick);
                ledger.Check("prepublish.callbacks", 0, callbacks.Count);
                if (input.Commands.Any(c => c.Op == "UpdateLayerCoverage"))
                {
                    ledger.Check("prepublish.router", router, world.LayerRouterVersion);
                    readback.Check(previous!, false);
                }
                TickStatus status = world.Tick(input.Tick);
                ledger.Check("Tick", expected.Published ? TickStatus.Published : TickStatus.Unchanged, status);
            }
            ledger.At(input.Tick, "after");
            ledger.Check("clock", input.Tick, world.NowTick);
            ledger.Check("version", version + (expected.Published ? 1 : 0), world.PublishedVersion);
            ledger.Check("dueDelta", expected.DueDelta, world.ProcessedDueCount - due);
            ledger.Check("poseOnlyDelta", expected.PoseOnlyDelta, world.PoseOnlySampleCount - poseOnly);
            ledger.Check("routerDelta", expected.RouterDelta, world.LayerRouterVersion - router);
            ledger.Check("pending", 0, world.PendingStagedCount);
            ledger.Check("callbackFailures", Array.Empty<CallbackFailure>(), world.CallbackFailures);
            ledger.Check("callbackLeases", 0, world.Diagnostics.ActiveCallbackLeaseCount);
            ledger.Check("callbackChanges", expected.Changes.Length, world.Diagnostics.CallbackChangeCount - changes);
            ledger.Check("callbackBatches", eventNumber, world.Diagnostics.CallbackBatchCount);
            readback.Check(expected, true);
            CheckEvents(expected, sequence);
        }

        private void ProbePath(Input input, Truth expected)
        {
            EntityHandle entity = entities[1];
            if (!world.TryGetCertificate(entity, out SafetyCertificate cert))
            {
                throw new InvalidOperationException("Missing path probe certificate");
            }
            if (input.InjectWrongReservation)
            {
                probe.CorruptRevision(cert);
                ledger.Check("wrongRevision.read", true, world.TryGetCertificate(entity, out SafetyCertificate altered));
                ledger.Check("wrongRevision.value", cert with { ReservationRevision = cert.ReservationRevision + 1 }, altered);
                cert = altered;
            }
            Command move = input.Commands.Single(c => c.Op == "SetPosition");
            (bool onPath, bool exact) = probe.Path(cert, PositionOf(move.Position!.Value), input.Tick);
            ledger.Check("IsOnPath", expected.OnPath, onPath);
            ledger.Check("IsOnPath.exact", expected.ExactPath, exact);
            if (id == "G03-turn-literal-control" && input.Tick == 75)
            {
                ledger.Control("literal-not-exact", false, exact, true);
            }
        }

        private void SubmitDirect(Input input)
        {
#if CANDIDATE
            EntityHandle[] handles = input.Commands.Select(c => entities[c.Id]).ToArray();
            Position[] positions = input.Commands.Select(c => PositionOf(c.Position!.Value)).ToArray();
            ledger.Observe("AdvancePositions.args", new { input.Tick, handles, positions });
            var result = world.AdvancePositions(input.Tick, handles, positions);
            ledger.Check("AdvancePositions.status", "Published", result.Status.ToString());
            ledger.Check("AdvancePositions.index", -1, result.Index);
            ledger.Check("AdvancePositions.reason", null, result.Reason);
            Array.Clear(handles);
            Array.Clear(positions);
#else
            throw new InvalidOperationException("A cannot enter direct mode");
#endif
        }

        private void Enqueue(Command c)
        {
            ledger.Observe("command", c);
            switch (c.Op)
            {
                case "Create":
                    EntityHandle entity = world.Create(c.Id, PositionOf(c.Position!.Value), ShapeOf(c.Shape!.Value));
                    ledger.Observe($"entity.{c.Id}", entity);
                    ledger.Check("createOwner", world.Owner, entity.Owner);
                    ledger.Check("createValid", true, entity.Slot >= 0 && entity.Generation > 0 && !entities.ContainsValue(entity));
                    entities.Add(c.Id, entity);
                    return;
                case "RegisterObserver":
                    ObserverHandle observer = world.RegisterObserver(ViewOf(c.View!.Value));
                    ledger.Observe($"observer.{c.Id}", observer);
                    ledger.Check("observerOwner", world.Owner, observer.Owner);
                    ledger.Check("observerValid", true, observer.Slot >= 0 && observer.Generation > 0 &&
                        observers.Values.All(o => o.Slot != observer.Slot || o.Generation < observer.Generation));
                    observers.Add(c.Id, observer);
                    return;
                case "UpdateLayerCoverage":
                    EntityHandle handle = entities[c.Id];
                    ledger.Check("hasRoute", true, world.TryGetDynamicRoute(handle, out DynamicRoute route));
                    var old = new LayerDecision(world.LayerRouterVersion, LayerRouteStatus.Unchanged, route, false, 0, 0, 0, 0);
                    LayerDecision decision = world.UpdateLayerCoverage(handle,
                        c.Coverage!.Select(cell => new BakedCell(cell.X, cell.Z)).ToArray());
                    ledger.Check("coverageDecision", old, decision);
                    return;
            }
            WriteStatus status = c.Op switch
            {
                "SetPosition" => world.SetPosition(entities[c.Id], PositionOf(c.Position!.Value)),
                "SetMotion" => world.SetMotion(entities[c.Id], PlanOf(c.Plan!.Value)),
                "SetOrientation" => world.SetOrientation(entities[c.Id], RotationOf(c.Rotation!.Value)),
                "SetShape" => world.SetShape(entities[c.Id], ShapeOf(c.Shape!.Value)),
                "InvalidateMotion" => world.InvalidateMotion(entities[c.Id]),
                "UpdateObserver" => world.UpdateObserver(observers[c.Id], ViewOf(c.View!.Value)),
                "RemoveObserver" => world.RemoveObserver(observers[c.Id]),
                _ => throw new InvalidOperationException(c.Op)
            };
            ledger.Check($"{c.Op}.{c.Id}", WriteStatus.Queued, status);
        }

        private void CheckEvents(Truth expected, long prior)
        {
            Batch[] wanted = expected.Changes.GroupBy(c => observers[c.Observer])
                .OrderBy(g => g.Key.Slot).ThenBy(g => g.Key.Generation).Select((group, index) =>
                {
                    ZoneChange[] items = group.Select(c => new ZoneChange(entities[c.Entity], Enum.Parse<Zone>(c.Old),
                        Enum.Parse<Zone>(c.New))).OrderBy(c => c.Entity.Slot).ThenBy(c => c.Entity.Generation).ToArray();
                    return new Batch(prior + index + 1, group.Key, world.PublishedVersion, items,
                        world.PublishedVersion, expected.Tick, items.Select(c => c.New).ToArray());
                }).ToArray();
            ledger.Check("events", wanted, callbacks);
            if (id == "G02-reverse" && expected.Tick == 20)
            {
                ledger.Control("reverse-order", wanted, callbacks, callbacks.AsEnumerable().Reverse().ToArray());
                ledger.Control("missing-notice", wanted, callbacks, callbacks.Skip(1).ToArray());
                ledger.Control("duplicate-notice", wanted, callbacks, callbacks.Concat(callbacks).ToArray());
            }
        }

        internal static Position PositionOf(Point p) => new(p.X, p.Y, p.Z);
        internal static Rotation RotationOf(Facing r) => new(r.X, r.Y, r.Z, r.W);

        internal static ShapeConfig ShapeOf(Body s) =>
            new(Enum.Parse<ShapeKind>(s.Kind), PositionOf(s.Center), PositionOf(s.Size), s.Radius, s.Height);

        internal static MotionPlan PlanOf(Prediction p) =>
            new(PositionOf(p.Velocity), p.End, p.Revision, Enum.Parse<MotionTrust>(p.Trust));

        private static ViewSpec ViewOf(Watch v) => new(RectOf(v.Visible), RectOf(v.Preload));
        private static ViewRect RectOf(Rect r) => new(r.MinX, r.MinZ, r.MaxX, r.MaxZ);
    }
}
