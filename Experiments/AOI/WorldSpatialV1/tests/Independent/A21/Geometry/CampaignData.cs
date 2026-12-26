using System;
using System.Collections.Generic;
using WorldSpatial.V1.Contracts;

namespace A21GeometryIndependent;

/// <summary>期望的公开操作返回摘要。</summary>
internal sealed class ExpectedOp
{
    public int Index { get; set; }
    public string Kind { get; set; } = "";
    public string Target { get; set; } = "";
    public string Status { get; set; } = "";
    public string Route { get; set; } = "";
    public int MembershipChanges { get; set; }
    public long VersionAfter { get; set; }
}

/// <summary>期望的实体已提交几何快照。</summary>
internal sealed class ExpectedEntity
{
    public string Key { get; set; } = "";
    public bool Present { get; set; }
    public Position Position { get; set; }
    public Rotation Orientation { get; set; }
    public ShapeConfig Shape { get; set; }
    public long PoseVersion { get; set; }
    public long ShapeVersion { get; set; }
    public ExpectedBox FatBounds { get; set; }
    public ExpectedBox TightBounds { get; set; }
    public GridCell[] RegisteredCells { get; set; } = Array.Empty<GridCell>();
    public string Route { get; set; } = "None";
}

/// <summary>期望的观察者区带与批量读集合。</summary>
internal sealed class ExpectedObserver
{
    public string Key { get; set; } = "";
    public bool Valid { get; set; }
    public GridCell? VisibleCell { get; set; }
    public GridCell? PreloadOnlyCell { get; set; }
    public Dictionary<string, string> Zones { get; set; } = new Dictionary<string, string>();
    public List<string> Visible { get; set; } = new List<string>();
    public List<string> Preload { get; set; } = new List<string>();
}

/// <summary>期望的静态场景状态。</summary>
internal sealed class ExpectedStatic
{
    public int Scenes { get; set; }
    public int Entities { get; set; }
    public long Version { get; set; }
    public List<string> Queries { get; set; } = new List<string>();
    public List<string> Identities { get; set; } = new List<string>();
}

/// <summary>期望的单条精判探针读出台账。</summary>
internal sealed class ExpectedPrecision
{
    public string Observer { get; set; } = "";
    public string Entity { get; set; } = "";
    public bool Built { get; set; }
    public string Layer { get; set; } = "None";
    public long RegistrationVersion { get; set; }
    public bool IsComplete { get; set; }
    public List<string> CoverageCells { get; set; } = new List<string>();
    public bool Evaluated { get; set; }
    public string Verdict { get; set; } = "None";
    public string Decision { get; set; } = "None";
    public bool FromCache { get; set; }
    public bool BodyBuilt { get; set; }
}

/// <summary>期望的单条净区带变化。</summary>
internal sealed class ExpectedChange
{
    public string Entity { get; set; } = "";
    public string Old { get; set; } = "";
    public string New { get; set; } = "";
}

/// <summary>期望的观察者净批次回调记录。</summary>
internal sealed class ExpectedCallback
{
    public string Observer { get; set; } = "";
    public long Version { get; set; }
    public List<ExpectedChange> Changes { get; set; } = new List<ExpectedChange>();
}

/// <summary>期望的单帧黑盒读出。</summary>
internal sealed class ExpectedFrame
{
    public long Tick { get; set; }
    public string Kind { get; set; } = "";
    public string TickStatus { get; set; } = "Unchanged";
    public long VersionBefore { get; set; }
    public long VersionAfter { get; set; }
    public List<ExpectedOp> Ops { get; set; } = new List<ExpectedOp>();
    public Dictionary<string, ExpectedEntity> Entities { get; set; } = new Dictionary<string, ExpectedEntity>();
    public Dictionary<string, ExpectedObserver> Observers { get; set; } = new Dictionary<string, ExpectedObserver>();
    public SortedDictionary<string, SortedSet<string>> Buckets { get; set; } = new SortedDictionary<string, SortedSet<string>>(StringComparer.Ordinal);
    public ExpectedStatic Static { get; set; } = new ExpectedStatic();
    public List<ExpectedPrecision> Precision { get; set; } = new List<ExpectedPrecision>();
    public List<ExpectedCallback> Callbacks { get; set; } = new List<ExpectedCallback>();
}

/// <summary>固定 campaign 的精判探针输入定义。</summary>
internal sealed class ProbeDef
{
    public ProbeDef(string observer, string entity, long version, double minX, double minY, double minZ, double maxX, double maxY, double maxZ, bool unbounded, bool proved)
    {
        Observer = observer;
        Entity = entity;
        Version = version;
        MinX = minX; MinY = minY; MinZ = minZ; MaxX = maxX; MaxY = maxY; MaxZ = maxZ;
        Unbounded = unbounded;
        Proved = proved;
    }
    public string Observer { get; }
    public string Entity { get; }
    public long Version { get; }
    public double MinX { get; }
    public double MinY { get; }
    public double MinZ { get; }
    public double MaxX { get; }
    public double MaxY { get; }
    public double MaxZ { get; }
    public bool Unbounded { get; }
    public bool Proved { get; }
}
