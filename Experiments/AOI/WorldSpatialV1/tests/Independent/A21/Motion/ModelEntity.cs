using System.Collections.Generic;
using WorldSpatial.V1.Contracts;

namespace WorldSpatial.V1.Independent.A21Motion;

/// <summary>独立真值模型中的可变实体状态；由固定输入与合同规则驱动。</summary>
internal sealed class ModelEntity
{
    public ModelEntity(string key, Position position, ShapeConfig shape)
    {
        Key = key;
        Present = true;
        X = position.X;
        Y = position.Y;
        Z = position.Z;
        Shape = shape;
        PoseVersion = 1;
        ShapeVersion = 1;
        G = TruthGeometry.FatCells(position, shape, Orientation, TruthGeometry.CellWidth);
        Coverage = new HashSet<GridCell>(G);
        Route = "Fine";
    }

    public string Key { get; }

    public bool Present { get; set; }

    public double X { get; set; }

    public double Y { get; set; }

    public double Z { get; set; }

    public Rotation Orientation { get; set; } = Rotation.Identity;

    public ShapeConfig Shape { get; set; }

    public long PoseVersion { get; set; }

    public long ShapeVersion { get; set; }

    public bool HasPlan { get; set; }

    public MotionPlan Plan { get; set; }

    public HashSet<GridCell> G { get; set; } = new HashSet<GridCell>();

    public HashSet<GridCell> Coverage { get; set; } = new HashSet<GridCell>();

    public string Route { get; set; } = "None";

    public bool HasCert { get; set; }

    public long Issued { get; set; }

    public long Expires { get; set; }

    public long Horizon { get; set; }

    public long CertPlanRevision { get; set; }

    public Position CertStart { get; set; }

    public long CertIssued { get; set; }

    public long TicketSerial { get; set; }

    public bool HasAppt { get; set; }

    public long ApptDue { get; set; }

    public long ApptMotionRev { get; set; }

    public Position Position => new Position(X, Y, Z);
}
