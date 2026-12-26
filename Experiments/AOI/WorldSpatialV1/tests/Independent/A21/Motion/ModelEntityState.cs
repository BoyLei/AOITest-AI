using System;
using System.Collections.Generic;
using WorldSpatial.V1.Contracts;

namespace WorldSpatial.V1.Independent.A21Motion;

/// <summary>独立真值中单实体一帧的可比较快照。</summary>
internal sealed class ModelEntityState
{
    public string Key { get; init; } = "";

    public bool Present { get; init; }

    public double X { get; init; }

    public double Y { get; init; }

    public double Z { get; init; }

    public Rotation Orientation { get; init; }

    public ShapeConfig Shape { get; init; }

    public long PoseVersion { get; init; }

    public long ShapeVersion { get; init; }

    public bool HasPlan { get; init; }

    public MotionPlan Plan { get; init; }

    public string[] Cells { get; init; } = Array.Empty<string>();

    public string Route { get; init; } = "None";

    public bool HasCertificate { get; init; }

    public long IssuedTick { get; init; }

    public long ExpiresTick { get; init; }

    public long EffectiveHorizonTicks { get; init; }

    public long CertificatePlanRevision { get; init; }

    public bool HasAppointment { get; init; }

    public long AppointmentDueTick { get; init; }

    public long AppointmentMotionRevision { get; init; }
}
