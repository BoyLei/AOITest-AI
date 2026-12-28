using System;
using WorldSpatial.V1.Contracts;

namespace WorldSpatial.V1.Independent.A21Motion;

/// <summary>独立回放脚本中的一条固定输入操作；只描述输入，不包含产品状态。</summary>
internal sealed class ModelOp
{
    public string Kind { get; init; } = "";

    public string Key { get; init; } = "";

    public Position Position { get; init; }

    public ShapeConfig Shape { get; init; }

    public MotionPlan Plan { get; init; }

    public Rotation Orientation { get; init; } = Rotation.Identity;

    public ViewSpec View { get; init; }

    public BakedCell[] Cells { get; init; } = Array.Empty<BakedCell>();

    public string ObserverKey { get; init; } = "";
}
