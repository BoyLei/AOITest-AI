using System.Collections.Generic;

namespace WorldSpatial.V1.Independent.A21Motion;

/// <summary>跨帧比较时保留的实际预约版本与上一次实际预约信息，用于独立单调与重签断言。</summary>
internal sealed class CompareState
{
    public Dictionary<string, long> LastAppointmentRevision { get; } = new Dictionary<string, long>();

    public Dictionary<string, bool> PreviousHasAppointment { get; } = new Dictionary<string, bool>();

    public Dictionary<string, long> PreviousDueTick { get; } = new Dictionary<string, long>();

    public Dictionary<string, long> PreviousMotionRevision { get; } = new Dictionary<string, long>();

    public Dictionary<string, long> LastCertificateReservation { get; } = new Dictionary<string, long>();
}
