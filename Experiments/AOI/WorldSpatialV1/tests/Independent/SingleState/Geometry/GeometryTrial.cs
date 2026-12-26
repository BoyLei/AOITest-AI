using System;
using System.Collections.Generic;
using System.Linq;
using WorldSpatial.V1.Contracts;
using WorldSpatial.V1.Deadline;
using WorldSpatial.V1.Geometry;
using WorldSpatial.V1.Integration.Deadline;
using WorldSpatial.V1.Integration.PublicFacade;
using WorldSpatial.V1.Precision;

namespace WorldSpatial.V1.Tests.SingleState.Geometry
{
    /// <summary>仅通过 A24 公开入口重放一个独立世界，记录实际受理顺序、原始回调及逐拍读回。</summary>
    internal sealed class GeometryTrial
    {
        /// <summary>在租期内复制一整批通知，同时记录实际回调时钟和公开版本。</summary>
        internal sealed record Notice(int Sequence, long Tick, long PublishedVersion, ObserverHandle Observer,
            long Version, ZoneChange[] Changes);

        private readonly string arm;
        private readonly Ledger ledger;
        private readonly FrozenData.Track track;
        private readonly ViewSpec view;
        private readonly BoxPrecisionView precision;
        private readonly ShapeConfig shape;
        private readonly List<Notice> notices = new();
        private readonly List<ObserverHandle> observers = new();
        private EntityHandle entity;
        private MotionPlan plan;
        private int sequence;

        internal GeometryTrial(string arm, Ledger ledger, FrozenData.Track track)
        {
            this.arm = arm;
            this.ledger = ledger;
            this.track = track;
            shape = new ShapeConfig(ShapeKind.Box, new Position(track.LocalX, 0, 0),
                new Position(track.BoxWidth, 1, 1), 0, 0);
            var rect = new ViewRect(track.ViewLeft, track.ViewMinZ, track.ViewRight, track.ViewMaxZ);
            view = new ViewSpec(rect, rect);
            precision = new BoxPrecisionView(track.PrecisionVersion, new WorldBounds(track.ViewLeft,
                track.PrecisionMinY, track.ViewMinZ, track.ViewRight, track.PrecisionMaxY, track.ViewMaxZ));
        }

        /// <summary>每拍只走一个入口。业务差异继续记录至 T400，遇异常保留已产生的证据并停用本轨。</summary>
        internal void Run(IReadOnlyDictionary<(string Id, long Tick), FrozenData.Answer> answers)
        {
            var options = new DeadlineHostOptions
            {
                CellWidth = track.CellWidth,
                SafetyMargin = track.Margin,
                TicksPerSecond = track.TicksPerSecond,
                PredictionLimitTicks = track.PredictionLimitTicks,
                VisibleTicks = track.VisibleTicks,
                PreloadTicks = track.PreloadTicks,
                ExternalTicks = track.ExternalTicks,
                PredictionEnabled = track.PredictionEnabled
            };
            using PublicAoiWorld world = Open(options);
            ledger.Record(new { Arm = arm, world.Owner, world.ProviderId, Options = options, Shape = shape,
                View = view, Precision = precision.Bounds, LogicalEntity = track.EntityId }, false);
            ledger.Equal("world.owner", ledger.Owner, world.Owner);
            var reader = new FrameReader(world, precision);
            var oracle = new GeometryOracle(track, ledger, shape, arm == "A" && track.Mixed);
            FrameReader.State previous = null;
            void OnChanged(ObserverHandle observer, long version, ReadOnlySpan<ZoneChange> changes)
            {
                notices.Add(new Notice(++sequence, world.NowTick, world.PublishedVersion, observer,
                    version, changes.ToArray()));
            }
            world.Changed += OnChanged;
            try
            {
                foreach (FrozenData.Frame frame in track.Frames)
                {
                    FrozenData.Answer answer = answers[(track.Id, frame.Tick)];
                    ledger.Begin(frame.Tick, "Before", world.PublishedVersion);
                    if (previous != null)
                    {
                        FrameReader.State before = reader.Capture(entity, observers, previous.Receipt, false);
                        ledger.Record(before);
                        oracle.CheckContinuity(previous, before);
                    }
                    else
                    {
                        ledger.Record(new { world.NowTick, world.PublishedVersion, world.PendingStagedCount,
                            world.ObserverCount, world.ProcessedDueCount, world.Diagnostics.DenseRowCount });
                    }
                    ledger.Equal("pending.before", 0, world.PendingStagedCount);
                    notices.Clear();
                    ledger.Begin(frame.Tick, "Input", world.PublishedVersion);
                    ledger.Record(frame);
                    Send(world, frame, answer);
                    ledger.Begin(frame.Tick, "After", world.PublishedVersion);
                    ledger.Record(notices);
                    FrameReader.State after = reader.Capture(entity, observers, previous?.Receipt, frame.Tick >= 367);
                    ledger.Record(after);
                    oracle.Verify(answer, entity, plan, observers, notices, previous, after);
                    previous = after;
                    ledger.CompleteFrames++;
                }
            }
            finally
            {
                world.Changed -= OnChanged;
            }
        }

        private PublicAoiWorld Open(DeadlineHostOptions options)
        {
#if CANDIDATE
            if (arm is "C-direct" or "C-legacy")
            {
                return PublicAoiWorld.CreateDirectPositionsWorld(ledger.Owner, DeadlineProviderKind.FishMMO, options);
            }
#endif
            return new PublicAoiWorld(ledger.Owner, DeadlineProviderKind.FishMMO, options);
        }

        /// <summary>纯坐标专用拍在写前选路，不预排、不回退、不在失败后调用 Tick。</summary>
        private void Send(PublicAoiWorld world, FrozenData.Frame frame, FrozenData.Answer answer)
        {
#if CANDIDATE
            if (arm == "C-direct" && frame.Operations == "SetPosition,Tick")
            {
                EntityHandle[] handles =
                {
                    entity
                };
                Position[] positions =
                {
                    new Position(frame.PositionX.Value, 0, track.PositionZ)
                };
                ledger.DirectCalls++;
                var result = world.AdvancePositions(frame.Tick, handles, positions);
                ledger.Record(new { Entry = "AdvancePositions", Handles = handles, Positions = positions,
                    result.Status, result.Index, result.Reason }, false);
                ledger.Equal("direct.status", "Published", result.Status.ToString());
                ledger.Equal("direct.index", -1, result.Index);
                ledger.Equal("direct.reason", (WriteStatus?)null, result.Reason);
                return;
            }
#endif
            foreach (string operation in frame.Operations.Split(','))
            {
                switch (operation)
                {
                    case "Create":
                    {
                        var start = new Position(frame.PositionX.Value, 0, track.PositionZ);
                        entity = world.Create(track.EntityId, start, shape);
                        ledger.Record(new { Entry = operation, track.EntityId, Position = start, Entity = entity });
                        ledger.Equal("create.handle", true, entity.Owner == ledger.Owner && entity.Slot >= 0
                            && entity.Generation > 0);
                        break;
                    }
                    case "RegisterOld":
                    case "RegisterNew":
                    {
                        ObserverHandle observer = world.RegisterObserver(view);
                        ledger.Record(new { Entry = operation, Observer = observer });
                        ledger.Equal("register.handle", true, observer.Owner == ledger.Owner && observer.Slot >= 0
                            && observer.Generation > 0 && !observers.Contains(observer));
                        observers.Add(observer);
                        break;
                    }
                    case "SetMotion":
                    {
                        plan = new MotionPlan(new Position(frame.VelocityX.Value, 0, 0), frame.Until.Value,
                            frame.Revision.Value, MotionTrust.GuaranteedLinear);
                        WriteStatus status = world.SetMotion(entity, plan);
                        ledger.Record(new { Entry = operation, Entity = entity, Plan = plan, Status = status });
                        ledger.Equal("motion", WriteStatus.Queued, status);
                        break;
                    }
                    case "SetPosition":
                    {
                        var position = new Position(frame.PositionX.Value, 0, track.PositionZ);
                        WriteStatus status = world.SetPosition(entity, position);
                        ledger.Record(new { Entry = operation, Entity = entity, Position = position, Status = status }, false);
                        ledger.Equal("position", WriteStatus.Queued, status);
                        break;
                    }
                    case "Tick":
                    {
                        int queued = world.PendingStagedCount;
                        TickStatus status = world.Tick(frame.Tick);
                        ledger.Record(new { Entry = operation, Queued = queued, Status = status }, false);
                        ledger.Equal("pending.accepted", frame.Operations.Count(item => item == ','), queued);
                        ledger.Equal("tick", answer.VersionDelta == 1 ? TickStatus.Published : TickStatus.Unchanged, status);
                        break;
                    }
                    default:
                    {
                        throw new InvalidOperationException(operation);
                    }
                }
            }
        }
    }
}
