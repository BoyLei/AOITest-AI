using System;
using System.Collections.Generic;
using System.Linq;
using WorldSpatial.V1.Contracts;
using WorldSpatial.V1.Geometry;
using WorldSpatial.V1.Integration.Deadline;
using WorldSpatial.V1.Membership.LayerRouter;
using WorldSpatial.V1.Ports;
using WorldSpatial.V1.Precision;
using WorldSpatial.V1.Prediction.Safety;
using WorldSpatial.V1.Storage.Rows;

namespace WorldSpatial.V1.Tests.SingleState.Geometry
{
    /// <summary>逐项用冻结输入、闭盒、时间和事件合同判定。原混批的旧异常仅用作独立复现标记。</summary>
    internal sealed class GeometryOracle
    {
        private static readonly CellKey target = new(IndexLayer.Coarse, 1, 0);
        private readonly FrozenData.Track track;
        private readonly Ledger ledger;
        private readonly ShapeConfig shape;
        private readonly bool replay;
        private long firstPose;
        private long firstShape;

        internal GeometryOracle(FrozenData.Track track, Ledger ledger, ShapeConfig shape, bool replay)
        {
            this.track = track;
            this.ledger = ledger;
            this.shape = shape;
            this.replay = replay;
        }

        /// <summary>下一拍输入前不再次精判。移除上次查询的返回值及两拍相对票标志后核实发布状态未漂移。</summary>
        internal void CheckContinuity(FrameReader.State previous, FrameReader.State before)
        {
            FrameReader.State expected = previous with
            {
                Observers = previous.Observers.Select(observer => observer with
                {
                    Proved = null,
                    Fallback = null
                }).ToArray(),
                Receipt = previous.Receipt with
                {
                    SameTicketAsBefore = previous.Receipt.Present,
                    PreviousLive = previous.Receipt.Live
                }
            };
            ledger.Equal("unchanged.betweenFrames", Ledger.Encode(expected), Ledger.Encode(before));
        }

        /// <summary>业务断言只累积差异，失败的 T367 仍必须继续检查 T400。</summary>
        internal void Verify(FrozenData.Answer answer, EntityHandle entity, MotionPlan plan,
            IReadOnlyList<ObserverHandle> observers, IReadOnlyList<GeometryTrial.Notice> notices,
            FrameReader.State before, FrameReader.State state)
        {
            ledger.Equal("clock", answer.Tick, state.Tick);
            ledger.Equal("version", (before?.Version ?? 0) + answer.VersionDelta, state.Version);
            ledger.Equal("pending.after", 0, state.Pending);
            ledger.Equal("world.observers", answer.ObserverCount, state.ObserverCount);
            ledger.Equal("world.rows", 1, state.DenseCount);
            ledger.Equal("world.id", true, state.Found && state.ById == entity);
            ledger.Equal("world.row", true, state.HasRow && state.Row == new HotRow(entity, 0));
            ledger.Equal("world.dense", true, state.HasHandle && state.ByRow == entity);
            ledger.Equal("world.route", true, state.Routed && state.Route == DynamicRoute.Fine);
            ledger.Equal("world.published", true, state.Published && state.Snapshot != null);
            ledger.Equal("world.publishFailures", 0L, state.PublishFailures);
            ledger.Equal("world.observerFailures", 0L, state.ObserverSyncFailures);
            ledger.Equal("world.appointmentFailures", 0L, state.AppointmentFailures);
            ledger.Equal("world.rejectedDue", 0L, state.RejectedDue);
            ledger.Equal("world.callbackFailures", 0, state.CallbackFailures.Length);
            ledger.Equal("world.callbackLeases", 0, state.CallbackLeases);
            if (state.Snapshot != null)
            {
                CheckEntity(answer, entity, plan, before, state);
                CheckCells(answer, entity, state);
                CheckAppointment(answer, entity, plan, before, state);
            }
            CheckObservers(answer, entity, observers, state);
            CheckNotices(answer, entity, observers, notices, before, state);
            if (replay && answer.Tick == 367 && state.Snapshot != null)
            {
                RecordOriginal(before, state, notices);
            }
        }

        private void CheckEntity(FrozenData.Answer answer, EntityHandle entity, MotionPlan plan,
            FrameReader.State before, FrameReader.State state)
        {
            HostEntitySnapshot snapshot = state.Snapshot;
            if (before == null)
            {
                firstPose = snapshot.PoseVersion;
                firstShape = snapshot.ShapeVersion;
                ledger.Equal("entity.initialVersions", true, firstPose > 0 && firstShape > 0);
            }
            ledger.Equal("entity.identity", entity, snapshot.Entity);
            ledger.Equal("entity.pose", firstPose + answer.PoseDelta, snapshot.PoseVersion);
            ledger.Equal("entity.shapeVersion", firstShape, snapshot.ShapeVersion);
            ledger.Equal("entity.position", new Position(answer.X, 0, track.PositionZ),
                new Position(snapshot.X, snapshot.Y, snapshot.Z));
            ledger.Equal("entity.orientation", Rotation.Identity, snapshot.Orientation);
            ledger.Equal("entity.shape", shape, snapshot.Shape);
            ledger.Equal("entity.hasPlan", answer.HasPlan, snapshot.HasPlan);
            if (answer.HasPlan)
            {
                ledger.Equal("entity.plan", plan, snapshot.Plan);
            }
            double[] b = answer.Bounds;
            WorldBounds fat = snapshot.FatBounds;
            ledger.Equal("entity.trueBoxInsideA", true, fat.MinX <= b[0] && fat.MinY <= b[1]
                && fat.MinZ <= b[2] && fat.MaxX >= b[3] && fat.MaxY >= b[4] && fat.MaxZ >= b[5]);
            if (answer.Tick <= 200)
            {
                ledger.Equal("anchor.fatBeforeGridLine", true, fat.MaxX < 8);
            }
            if (answer.Tick == 367)
            {
                ledger.Equal("sample.outsideOldA", true, before.Snapshot != null && before.Snapshot.FatBounds.MaxX < b[3]);
                ledger.Equal("sample.poseOnlyDelta", 0L, state.Poses - before.Poses);
                ledger.Equal("sample.rechecked", true, state.Rechecks > before.Rechecks);
                ledger.Equal("sample.rebuilt", true, state.Rebuilds > before.Rebuilds);
            }
        }

        private void CheckCells(FrozenData.Answer answer, EntityHandle entity, FrameReader.State state)
        {
            CellKey[] registered = state.Snapshot.RegisteredCells;
            ledger.Equal("G.unique", registered.Length, registered.Distinct().Count());
            ledger.Equal("G.layer", true, registered.All(cell => cell.Layer == IndexLayer.Coarse));
            ledger.Equal("G.target", answer.Visible == 1, registered.Contains(target));
            foreach (int x in answer.RequiredCells)
            {
                var cell = new CellKey(IndexLayer.Coarse, x, 0);
                ledger.Equal($"G.required.{x}", true, registered.Contains(cell));
                ledger.Equal($"coverage.required.{x}", true, state.Coverage.Cells.Contains(cell));
            }
            foreach (FrameReader.PublishedCell cell in state.Cells)
            {
                bool member = registered.Contains(cell.Cell);
                bool mandatory = cell.Cell.Z == 0 && answer.RequiredCells.Contains(cell.Cell.X);
                string label = $"A18.{cell.Cell.Layer}.{cell.Cell.X}.{cell.Cell.Z}";
                int count = cell.Cell == target ? answer.Visible : mandatory || member ? 1 : 0;
                CheckMembers(label, entity, count, state.Version, cell.Members);
                ledger.Equal(label + ".matchesG", member, cell.Members.Handles.Contains(entity));
            }
            CheckCoverage("proved", true, registered, state.Version, state.Coverage);
            CheckCoverage("unproved", false, registered, state.Version, state.FallbackCoverage);
        }

        private void CheckCoverage(string label, bool complete, CellKey[] registered, long version,
            FrameReader.Coverage coverage)
        {
            ledger.Equal(label + ".found", true, coverage.Found);
            ledger.Equal(label + ".layer", IndexLayer.Coarse, coverage.Layer);
            ledger.Equal(label + ".complete", complete, coverage.Complete);
            ledger.Equal(label + ".version", version, coverage.Version);
            ledger.Equal(label + ".cells", true, registered.Length == coverage.Cells.Length
                && registered.ToHashSet().SetEquals(coverage.Cells));
        }

        private void CheckMembers(string label, EntityHandle entity, int count, long version, FrameReader.Members actual)
        {
            ledger.Equal(label + ".read", new ReadCount(ReadStatus.Complete, count, count, version), actual.Count);
            ledger.Equal(label + ".count", count, actual.Handles.Length);
            if (actual.Handles.Length != 0)
            {
                ledger.Equal(label + ".handle", entity, actual.Handles[0]);
            }
        }

        private void CheckAppointment(FrozenData.Answer answer, EntityHandle entity, MotionPlan plan,
            FrameReader.State before, FrameReader.State state)
        {
            TicketProbe.Receipt receipt = state.Receipt;
            bool live = answer.TicketDue.HasValue;
            ledger.Equal("due.consumed", (long)answer.ProcessedDueDelta, state.ProcessedDue - (before?.ProcessedDue ?? 0));
            ledger.Equal("due.logical", live, receipt.Present);
            ledger.Equal("due.wheel", live, receipt.Scheduled);
            ledger.Equal("due.live", live, receipt.Live);
            ledger.Equal("certificate.active", live, state.Certified);
            if (answer.ProcessedDueDelta == 1)
            {
                ledger.Equal("due.previouslyScheduled", true, before?.Receipt.Live == true
                    && before.Receipt.Appointment.DueTick <= answer.Tick);
                ledger.Equal("due.consumedOnce", false, receipt.SameTicketAsBefore || receipt.PreviousLive);
            }
            if (!live)
            {
                if (!track.PredictionEnabled)
                {
                    ledger.Equal("off.certificate", false, state.Snapshot.HasCertificate);
                    ledger.Equal("off.issues", 0L, state.Issues);
                }
                return;
            }
            ledger.Equal("due.at", answer.TicketDue.Value, receipt.Appointment.DueTick);
            ledger.Equal("due.revision", answer.AppointmentRevision.Value, receipt.Appointment.AppointmentRevision);
            ledger.Equal("due.motion", plan.Revision, receipt.Appointment.MotionRevision);
            ledger.Equal("due.samePhysical", before?.Receipt.Live == true && answer.ProcessedDueDelta == 0,
                receipt.PreviousLive);
            SafetyCertificate cert = state.Certificate;
            ledger.Equal("certificate.snapshot", true, state.Snapshot.HasCertificate && state.Snapshot.Certificate == cert);
            ledger.Equal("certificate.identity", entity, cert.Entity);
            ledger.Equal("certificate.plan", plan, cert.Plan);
            ledger.Equal("certificate.shape", shape, cert.Shape);
            ledger.Equal("certificate.shapeVersion", firstShape, cert.ShapeVersion);
            ledger.Equal("certificate.orientation", Rotation.Identity, cert.Orientation);
            ledger.Equal("certificate.reservation", state.Snapshot.ReservationRevision, cert.ReservationRevision);
            ledger.Equal("certificate.window", true, cert.IssuedTick <= answer.Tick && answer.Tick < cert.ExpiresTick
                && cert.EffectiveHorizonTicks == cert.ExpiresTick - cert.IssuedTick
                && cert.EffectiveHorizonTicks <= track.PredictionLimitTicks && cert.ExpiresTick <= plan.ValidUntilTick
                && receipt.Appointment.DueTick <= cert.ExpiresTick);
            if (answer.IssuedTick.HasValue)
            {
                ledger.Equal("certificate.issued", answer.IssuedTick.Value, cert.IssuedTick);
                ledger.Equal("certificate.expires", answer.TicketDue.Value, cert.ExpiresTick);
                ledger.Equal("certificate.pose", state.Snapshot.PoseVersion, cert.PoseVersion);
                ledger.Equal("certificate.anchor", new Position(answer.X, 0, track.PositionZ), cert.StartPosition);
            }
            if (answer.Tick <= 200)
            {
                ledger.Equal("anchor.issues", track.Route == "renew" && answer.Tick == 200 ? 2L : 1L, state.Issues);
                ledger.Equal("anchor.sweep", true, cert.Sweep.MaxX < 8
                    && Math.Abs(plan.VelocityPerSecond.X * (cert.EffectiveHorizonTicks / (double)track.TicksPerSecond))
                        < track.Margin);
                ledger.Equal("anchor.reservationDue", answer.TicketDue.Value, state.Snapshot.ReservationDueTick);
            }
            if (answer.Tick == 200)
            {
                double predicted = cert.StartPosition.X + plan.VelocityPerSecond.X
                    * ((367 - cert.IssuedTick) / (double)track.TicksPerSecond);
                ledger.Equal("anchor.exactPath", track.Frames.Single(frame => frame.Tick == 367).PositionX.Value, predicted);
                if (track.Route == "turn")
                {
                    ledger.Equal("turn.retag", true, receipt.SameTicketAsBefore && receipt.PreviousLive);
                    ledger.Equal("turn.sameReservation", before.Snapshot.ReservationRevision, state.Snapshot.ReservationRevision);
                    ledger.Equal("turn.poseOnly", 1L, state.Poses - before.Poses);
                }
                if (track.Route == "renew")
                {
                    ledger.Equal("renew.newReservation", true,
                        state.Snapshot.ReservationRevision > before.Snapshot.ReservationRevision);
                }
            }
        }

        private void CheckObservers(FrozenData.Answer answer, EntityHandle entity,
            IReadOnlyList<ObserverHandle> observers, FrameReader.State state)
        {
            Zone expected = answer.Visible == 1 ? Zone.Visible : Zone.Hidden;
            bool published = state.Cells.Single(cell => cell.Cell == target).Members.Handles.Contains(entity);
            ledger.Equal("observer.count", answer.ObserverCount, state.Observers.Length);
            for (int i = 0; i < state.Observers.Length; i++)
            {
                FrameReader.Observer observer = state.Observers[i];
                string label = i == 0 ? "old" : "new";
                ledger.Equal(label + ".handle", observers[i], observer.Handle);
                ledger.Equal(label + ".zone", expected, observer.State);
                ledger.Equal(label + ".publishedZone", published ? Zone.Visible : Zone.Hidden, observer.State);
                ledger.Equal(label + ".reducerFound", true, observer.Found);
                ledger.Equal(label + ".reducer", expected, observer.Reduced);
                CheckMembers(label + ".visible", entity, answer.Visible, state.Version, observer.Visible);
                CheckMembers(label + ".preload", entity, answer.Preload, state.Version, observer.Preload);
                if (answer.Precision != null)
                {
                    CheckPrecision(label + ".true", answer.Precision, observer.Proved);
                    CheckPrecision(label + ".false", answer.Precision, observer.Fallback);
                }
            }
        }

        private void CheckPrecision(string label, string expected, FrameReader.Evaluation actual)
        {
            ledger.Equal(label + ".succeeded", true, actual.Succeeded);
            ledger.Equal(label + ".precision", expected, $"{actual.Result.Decision}/{actual.Result.Verdict}");
            ledger.Equal(label + ".cached", false, actual.Result.FromCache);
        }

        private void CheckNotices(FrozenData.Answer answer, EntityHandle entity, IReadOnlyList<ObserverHandle> observers,
            IReadOnlyList<GeometryTrial.Notice> notices, FrameReader.State before, FrameReader.State state)
        {
            int expected = answer.NetOldEnter + answer.NetNewEnter;
            ledger.Equal("notifications.count", expected, notices.Count);
            ledger.Equal("notifications.changes", (long)expected, state.CallbackChanges - (before?.CallbackChanges ?? 0));
            ledger.Equal("notifications.batches", (long)expected, state.CallbackBatches - (before?.CallbackBatches ?? 0));
            ledger.Equal("old.netEnter", answer.NetOldEnter, notices.Count(item => item.Observer == observers[0]));
            ledger.Equal("new.netEnter", answer.NetNewEnter, notices.Count(item => item.Observer != observers[0]));
            foreach (GeometryTrial.Notice notice in notices)
            {
                string label = "notification." + notice.Sequence;
                ledger.Equal(label + ".sequence", 1, notice.Sequence);
                ledger.Equal(label + ".tick", 367L, notice.Tick);
                ledger.Equal(label + ".observer", observers[0], notice.Observer);
                ledger.Equal(label + ".published", state.Version, notice.PublishedVersion);
                ledger.Equal(label + ".version", state.Version, notice.Version);
                ledger.Equal(label + ".length", 1, notice.Changes.Length);
                foreach (ZoneChange change in notice.Changes)
                {
                    ledger.Equal(label + ".change", new ZoneChange(entity, Zone.Hidden, Zone.Visible), change);
                }
            }
        }

        /// <summary>原始混批的红例指纹仅用于溯源。它不能覆盖上述业务失败或为纯坐标另设宽松预期。</summary>
        private void RecordOriginal(FrameReader.State before, FrameReader.State state,
            IReadOnlyList<GeometryTrial.Notice> notices)
        {
            bool missing = !state.Snapshot.RegisteredCells.Contains(target);
            bool oldMiss = track.Route is "renew" or "fresh";
            bool wrongProof = oldMiss && track.LocalX != 0;
            bool matches = missing == oldMiss && notices.Count == (oldMiss ? 0 : 1)
                && state.Observers.Length == 2 && state.Observers.All(observer =>
                    observer.State == (oldMiss ? Zone.Hidden : Zone.Visible)
                    && observer.Proved.Result.Decision == (wrongProof
                        ? PrecisionDecision.FullOutsideProof : PrecisionDecision.ExactGeometry)
                    && observer.Proved.Result.IsVisible == !wrongProof
                    && observer.Fallback.Result.Decision == PrecisionDecision.ExactGeometry
                    && observer.Fallback.Result.IsVisible);
            if (oldMiss)
            {
                matches &= state.Poses == before.Poses + 1 && state.Rechecks == before.Rechecks
                    && state.Rebuilds == before.Rebuilds && state.Certificate == before.Certificate
                    && state.Receipt.Appointment == before.Receipt.Appointment
                    && state.Snapshot.FatBounds == before.Snapshot.FatBounds
                    && state.Snapshot.TightBounds == before.Snapshot.TightBounds;
            }
            ledger.Replay = matches ? missing ? "MISS" : "OK" : "REFERENCE_MISMATCH";
            ledger.Record(new { OriginalMixed = ledger.Replay, Missing = missing }, false);
        }
    }
}
