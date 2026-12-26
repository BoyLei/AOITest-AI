using System;
using System.Collections.Generic;
using WorldSpatial.V1.Contracts;
using WorldSpatial.V1.Deadline.EntityDue;
using WorldSpatial.V1.Integration.Deadline;
using WorldSpatial.V1.Integration.PublicFacade;
using WorldSpatial.V1.Prediction.Boundaries;
using WorldSpatial.V1.Prediction.Safety;
using static WorldSpatial.V1.Tests.Independent.SingleState.Motion.ProductRun;

namespace WorldSpatial.V1.Tests.Independent.SingleState.Motion
{
    /// <summary>按本世界初值和实际票据核对证书、预约换签、同物理票改签及到期消费。</summary>
    internal sealed class AppointmentReadback
    {
        private readonly Dictionary<int, Origin> origins = new();
        private readonly Dictionary<int, Previous> previous = new();
        private readonly PublicAoiWorld world;
        private readonly MotionProbe probe;
        private readonly Ledger ledger;
        private readonly string id;
        private long? firstAppointment;

        /// <summary>只锚定初版整数，不将实际几何当作真值。</summary>
        private sealed record Origin(long Pose, long Shape, long Reservation, int Delta);

        /// <summary>保留上一拍实际完整票和其预期的世界内序号。</summary>
        private sealed record Previous(EntityAppointment Appointment, int Ordinal);

        internal AppointmentReadback(PublicAoiWorld world, MotionProbe probe, Ledger ledger, string id)
        {
            this.world = world;
            this.probe = probe;
            this.ledger = ledger;
            this.id = id;
        }

        internal void Check(EntityHandle entity, EntityTruth e, HostEntitySnapshot snapshot, long tick, bool post)
        {
            if (!origins.TryGetValue(e.Id, out Origin? origin))
            {
                origin = new Origin(snapshot.PoseVersion, snapshot.ShapeVersion, snapshot.ReservationRevision,
                    e.ReservationDelta);
                origins.Add(e.Id, origin);
                ledger.Check("V0", true, origin.Pose == 1 && origin.Shape == 1 && origin.Reservation > 0);
            }
            ledger.Check("poseVersion", origin.Pose + e.PoseWrites, snapshot.PoseVersion);
            ledger.Check("shapeVersion", origin.Shape + e.ShapeWrites, snapshot.ShapeVersion);
            long reservation = origin.Reservation + e.ReservationDelta - origin.Delta;
            ledger.Check("reservationRevision", reservation, snapshot.ReservationRevision);
            ledger.Check("reservationDue", e.Due, snapshot.ReservationDueTick);

            bool valid = world.TryGetCertificate(entity, out SafetyCertificate certificate);
            ledger.Check("validCertificate", e.Certificate != null && tick < e.Certificate.End, valid);
            ledger.Observe("publicCertificate", certificate);
            if (e.Certificate is Window w)
            {
                Bounds b = w.Sweep;
                var sweep = new SweepBounds(b.MinX, b.MinY, b.MinZ, b.MaxX, b.MaxY, b.MaxZ);
                var wanted = new SafetyCertificate(entity, w.Issued, w.End, w.End - w.Issued, PlanOf(e.Plan!.Value),
                    origin.Pose + w.PoseWrites, origin.Shape + e.ShapeWrites, reservation, PositionOf(w.Anchor),
                    RotationOf(e.Orientation), ShapeOf(e.Shape), sweep);
                if (tick < w.End)
                {
                    ledger.Check("activeCertificate", wanted, certificate);
                    ledger.Check("stored", true, snapshot.HasCertificate);
                }
                if (snapshot.HasCertificate)
                {
                    ledger.Check("storedCertificate", wanted, snapshot.Certificate);
                }
            }
            else
            {
                ledger.Check("stored", false, snapshot.HasCertificate);
            }
            CheckAppointment(entity, e, tick, post);
        }

        private void CheckAppointment(EntityHandle entity, EntityTruth e, long tick, bool post)
        {
            bool present = world.TryGetAppointment(entity, out EntityAppointment value);
            int? ordinal = e.Certificate?.Ticket;
            uint? due32 = probe.Due(entity.Slot);
            ledger.Observe("appointment", value);
            ledger.Check("hasAppointment", ordinal.HasValue, present);
            uint? expectedDue = ordinal.HasValue ? unchecked((uint)e.Due) : null;
            ledger.Check("wheelDue", expectedDue, due32);
            if (present)
            {
                ledger.Check("appointmentOwner", entity, value.Entity);
                ledger.Check("appointmentDue", e.Due, value.DueTick);
                ledger.Check("appointmentMotion", e.Plan?.Revision, value.MotionRevision);
                ledger.Check("notExpired", true, value.DueTick > tick);
                ledger.Check("ticketIssued", true, value.HasProviderTicket);
                if (value.HasProviderTicket)
                {
                    var ticket = new MotionProbe.TicketData(true, 1, entity.Slot, entity.Generation,
                        value.AppointmentRevision, true);
                    ledger.Check("physical", ticket, probe.Describe(value));
                }
                firstAppointment ??= value.AppointmentRevision;
                ledger.Check("appointmentPositive", true, firstAppointment > 0);
                ledger.Check("appointmentRevision", firstAppointment + ordinal - 1, value.AppointmentRevision);
            }
            if (previous.TryGetValue(e.Id, out Previous? prior))
            {
                bool retained = ordinal == prior.Ordinal;
                bool sameTicket = present && prior.Appointment.Ticket == value.Ticket;
                bool retagged = retained && prior.Appointment.MotionRevision != e.Plan?.Revision;
                ledger.Check("samePhysicalTicket", retained, sameTicket);
                ledger.Check("priorLogicalActive", retained && !retagged, probe.Active(prior.Appointment));
                if (present && !retained)
                {
                    ledger.Check("revisionAdvanced", true, value.AppointmentRevision > prior.Appointment.AppointmentRevision);
                }
            }
            if (post)
            {
                if (present && ordinal is int sequence)
                {
                    previous[e.Id] = new Previous(value, sequence);
                }
                else
                {
                    previous.Remove(e.Id);
                }
                if (id == "G03-silent-200" && tick == 200)
                {
                    ledger.Control("missing-wheel-ticket", expectedDue, due32, null);
                    ledger.Control("late-wheel-ticket", expectedDue, due32, due32 + 1);
                }
            }
        }
    }
}
