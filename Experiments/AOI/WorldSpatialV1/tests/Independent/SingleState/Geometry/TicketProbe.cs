using System;
using System.Reflection;
using AOITest.Research.Deadlines;
using WorldSpatial.V1.Contracts;
using WorldSpatial.V1.Deadline.EntityDue;
using WorldSpatial.V1.Integration.PublicFacade;

namespace WorldSpatial.V1.Tests.SingleState.Geometry
{
    /// <summary>只读核实公开预约所指的真实轮槽和完整票，不修改宿主或调度器。</summary>
    internal sealed class TicketProbe
    {
        /// <summary>每拍保留同世界票据的逻辑字段、物理到期值和上一张票的存活证据，不输出对象地址。</summary>
        internal sealed record Receipt(bool Present, EntityAppointment Appointment, long Epoch, int Slot,
            long Generation, long Revision, bool SameWheel, bool Scheduled, uint At, bool Live,
            bool SameTicketAsBefore, bool PreviousLive);

        private readonly object wheel;
        private readonly MethodInfo tryGetDue;

        internal TicketProbe(PublicAoiWorld world)
        {
            object host = Field<object>(world, "host");
            object book = Field<object>(host, "dueBook");
            wheel = Field<object>(book, "wheel");
            tryGetDue = wheel.GetType().GetMethod("TryGetDue", BindingFlags.Instance | BindingFlags.Public)
                ?? throw new MissingMethodException(wheel.GetType().Name, "TryGetDue");
        }

        /// <summary>独立读取轮内记录。IsIssued 单独不构成活票，转向改签需检查物理身份连续性。</summary>
        internal Receipt Read(PublicAoiWorld world, EntityHandle entity, Receipt previous)
        {
            bool present = world.TryGetAppointment(entity, out EntityAppointment appointment);
            DeadlineTicket ticket = appointment.Ticket;
            long epoch = Field<long>(ticket, "Epoch");
            int slot = Field<int>(ticket, "Slot");
            long generation = Field<long>(ticket, "Generation");
            long revision = Field<long>(ticket, "Revision");
            bool sameWheel = present && ReferenceEquals(wheel, Field<object>(ticket, "Identity"));
            object[] args =
            {
                entity.Slot, 0U
            };
            bool scheduled = (bool)tryGetDue.Invoke(wheel, args);
            uint at = (uint)args[1];
            bool live = present && appointment.Entity == entity && ticket.IsIssued && sameWheel && epoch == 1
                && slot == entity.Slot && generation == entity.Generation && revision == appointment.AppointmentRevision
                && revision > 0 && scheduled && at == appointment.DueTick && appointment.DueTick > world.NowTick;
            bool sameTicket = previous != null && previous.Present && present && previous.Appointment.Ticket == ticket;
            bool previousLive = sameTicket && live && previous.Appointment.DueTick == at;
            return new Receipt(present, appointment, epoch, slot, generation, revision, sameWheel, scheduled, at,
                live, sameTicket, previousLive);
        }

        private static T Field<T>(object source, string name)
        {
            FieldInfo info = source.GetType().GetField(name, BindingFlags.Instance | BindingFlags.NonPublic)
                ?? throw new MissingFieldException(source.GetType().Name, name);
            return (T)info.GetValue(source);
        }
    }
}
