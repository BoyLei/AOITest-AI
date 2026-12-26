using System;
using System.Collections;
using System.Reflection;
using WorldSpatial.V1.Contracts;
using WorldSpatial.V1.Deadline.EntityDue;
using WorldSpatial.V1.Integration.PublicFacade;
using WorldSpatial.V1.Membership.LayerRouter;
using WorldSpatial.V1.Prediction.Safety;

namespace WorldSpatial.V1.Tests.Independent.SingleState.Motion
{
    /// <summary>只在独立测试中查看真实物理轮票、精确路径标志与 A07 反查，不改变生产可见性。</summary>
    internal sealed class MotionProbe
    {
        private const BindingFlags Instance = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
        private readonly object book;
        private readonly object wheel;
        private readonly object safety;

        internal MotionProbe(PublicAoiWorld world)
        {
            object host = Field(world, "host");
            book = Field(host, "dueBook");
            wheel = Field(book, "wheel");
            safety = Field(Field(host, "safety"), "inner");
            Router = (DynamicLayerRouter)Field(host, "layerRouter");
        }

        internal DynamicLayerRouter Router { get; }

        private static object Field(object target, string name) =>
            target.GetType().GetField(name, Instance)?.GetValue(target)
                ?? throw new MissingFieldException(target.GetType().FullName, name);

        private static object Call(object target, string name, params object[] arguments)
        {
            MethodInfo method = target.GetType().GetMethod(name, Instance)
                ?? throw new MissingMethodException(target.GetType().FullName, name);
            return method.Invoke(target, arguments) ?? throw new InvalidOperationException(name);
        }

        /// <summary>提交前，以本拍真实证书、原始输入和绝对时刻直接执行 A10 私有谓词，读取两个独立标志。</summary>
        internal (bool OnPath, bool Exact) Path(SafetyCertificate certificate, Position position, long tick)
        {
            object[] args = [certificate, position, tick, false];
            bool onPath = (bool)Call(safety, "IsOnPath", args);
            return (onPath, (bool)args[3]);
        }

        /// <summary>错修订单独世界仅篡改已签证书的 ReservationRevision，保留覆盖、预约与物理票。</summary>
        internal void CorruptRevision(SafetyCertificate valid)
        {
            var entries = (IDictionary)Field(safety, "certificates");
            object original = entries[valid.Entity.Slot] ?? throw new InvalidOperationException("Missing live certificate");
            Type type = original.GetType();
            SafetyCertificate altered = valid with { ReservationRevision = checked(valid.ReservationRevision + 1) };
            object fat = type.GetProperty("CoveredFatBounds")!.GetValue(original)!;
            object check = type.GetProperty("CheckActual")!.GetValue(original)!;
            entries[valid.Entity.Slot] = Activator.CreateInstance(type, altered, fat, check)
                ?? throw new InvalidOperationException("Certificate injection failed");
        }

        internal bool Active(EntityAppointment value) => (bool)Call(book, "HasCurrentProviderTicket", value);

        /// <summary>实查 FishMMO 槽和 uint 截位时刻，绝对时刻另与 A12 预约比对。</summary>
        internal uint? Due(int slot)
        {
            object[] args = [slot, 0U];
            return (bool)Call(wheel, "TryGetDue", args) ? (uint)args[1] : null;
        }

        internal TicketData Describe(EntityAppointment appointment)
        {
            object ticket = appointment.Ticket;
            return new TicketData(ReferenceEquals(Field(ticket, "Identity"), wheel),
                (long)Field(ticket, "Epoch"), (int)Field(ticket, "Slot"), (long)Field(ticket, "Generation"),
                (long)Field(ticket, "Revision"), Active(appointment));
        }

        /// <summary>物理票只保存与本世界轮的身份关系及数值，不跨世界比较对象地址。</summary>
        internal sealed record TicketData(bool OwnWheel, long Epoch, int Slot, long Generation, long Revision, bool Live);
    }
}
