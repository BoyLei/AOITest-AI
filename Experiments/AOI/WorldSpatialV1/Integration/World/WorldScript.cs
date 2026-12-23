using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using WorldSpatial.V1.Contracts;
using WorldSpatial.V1.Geometry;
using WorldSpatial.V1.Integration.Deadline;
using WorldSpatial.V1.Ports;

namespace WorldSpatial.V1.Integration.World;

/// <summary>固定 campaign 脚本可执行的显式世界操作类别；所有操作均在当前帧 Tick 之后按脚本顺序调用真实公开入口。</summary>
internal enum WorldOpKind
{
    Create,
    Remove,
    SetPosition,
    SetMotion,
    SetOrientation,
    SetShape,
    InvalidateMotion,
    RegisterObserver,
    UpdateObserver,
    RemoveObserver,
    ImportStatic,
    UnloadStatic,
    UpdateLayerCoverage,
    StageSetPosition,
    StageSetMotion,
    StageRemove,
    StageLayerCoverage,
    StageObserverUpdate,
    CommitPending,
    AbortPending,
    FallbackToReference
}

/// <summary>单条固定脚本操作：引用逻辑实体/观察者键与固定几何输入，不携带运行时句柄。</summary>
internal sealed class WorldOperation
{
    public WorldOpKind Kind { get; init; }

    public string EntityKey { get; init; } = "";

    public string ObserverKey { get; init; } = "";

    public string PackageId { get; init; } = "";

    public long BusinessId { get; init; }

    public long SceneId { get; init; }

    public Position Position { get; init; }

    public Rotation Orientation { get; init; } = Rotation.Identity;

    public ShapeConfig Shape { get; init; }

    public MotionPlan Plan { get; init; }

    public ViewSpec View { get; init; }

    public BakedCell[] Cells { get; init; } = Array.Empty<BakedCell>();

    public static WorldOperation Create(string entityKey, long businessId, Position position, ShapeConfig shape)
    {
        return new WorldOperation { Kind = WorldOpKind.Create, EntityKey = entityKey, BusinessId = businessId, Position = position, Shape = shape };
    }

    public static WorldOperation Remove(string entityKey)
    {
        return new WorldOperation { Kind = WorldOpKind.Remove, EntityKey = entityKey };
    }

    public static WorldOperation SetPosition(string entityKey, Position position)
    {
        return new WorldOperation { Kind = WorldOpKind.SetPosition, EntityKey = entityKey, Position = position };
    }

    public static WorldOperation SetMotion(string entityKey, MotionPlan plan)
    {
        return new WorldOperation { Kind = WorldOpKind.SetMotion, EntityKey = entityKey, Plan = plan };
    }

    public static WorldOperation SetOrientation(string entityKey, Rotation orientation)
    {
        return new WorldOperation { Kind = WorldOpKind.SetOrientation, EntityKey = entityKey, Orientation = orientation };
    }

    public static WorldOperation SetShape(string entityKey, ShapeConfig shape)
    {
        return new WorldOperation { Kind = WorldOpKind.SetShape, EntityKey = entityKey, Shape = shape };
    }

    public static WorldOperation InvalidateMotion(string entityKey)
    {
        return new WorldOperation { Kind = WorldOpKind.InvalidateMotion, EntityKey = entityKey };
    }

    public static WorldOperation RegisterObserver(string observerKey, ViewSpec view)
    {
        return new WorldOperation { Kind = WorldOpKind.RegisterObserver, ObserverKey = observerKey, View = view };
    }

    public static WorldOperation UpdateObserver(string observerKey, ViewSpec view)
    {
        return new WorldOperation { Kind = WorldOpKind.UpdateObserver, ObserverKey = observerKey, View = view };
    }

    public static WorldOperation RemoveObserver(string observerKey)
    {
        return new WorldOperation { Kind = WorldOpKind.RemoveObserver, ObserverKey = observerKey };
    }

    public static WorldOperation ImportStatic(string packageId)
    {
        return new WorldOperation { Kind = WorldOpKind.ImportStatic, PackageId = packageId };
    }

    public static WorldOperation UnloadStatic(long sceneId)
    {
        return new WorldOperation { Kind = WorldOpKind.UnloadStatic, SceneId = sceneId };
    }

    public static WorldOperation UpdateLayerCoverage(string entityKey, params BakedCell[] cells)
    {
        return new WorldOperation { Kind = WorldOpKind.UpdateLayerCoverage, EntityKey = entityKey, Cells = cells };
    }

    public static WorldOperation StageSetPosition(string entityKey, Position position)
    {
        return new WorldOperation { Kind = WorldOpKind.StageSetPosition, EntityKey = entityKey, Position = position };
    }

    public static WorldOperation StageSetMotion(string entityKey, MotionPlan plan)
    {
        return new WorldOperation { Kind = WorldOpKind.StageSetMotion, EntityKey = entityKey, Plan = plan };
    }

    public static WorldOperation StageRemove(string entityKey)
    {
        return new WorldOperation { Kind = WorldOpKind.StageRemove, EntityKey = entityKey };
    }

    public static WorldOperation StageLayerCoverage(string entityKey, params BakedCell[] cells)
    {
        return new WorldOperation { Kind = WorldOpKind.StageLayerCoverage, EntityKey = entityKey, Cells = cells };
    }

    public static WorldOperation StageObserverUpdate(string observerKey, ViewSpec view)
    {
        return new WorldOperation { Kind = WorldOpKind.StageObserverUpdate, ObserverKey = observerKey, View = view };
    }

    public static WorldOperation CommitPending()
    {
        return new WorldOperation { Kind = WorldOpKind.CommitPending };
    }

    public static WorldOperation AbortPending()
    {
        return new WorldOperation { Kind = WorldOpKind.AbortPending };
    }

    public static WorldOperation FallbackToReference()
    {
        return new WorldOperation { Kind = WorldOpKind.FallbackToReference };
    }
}

/// <summary>固定精判探针：在同帧末尾读取覆盖并调用真实 A16 盒视域精判，不反写粗区带。</summary>
internal sealed class WorldPrecisionProbe
{
    public string ObserverKey { get; init; } = "";

    public string EntityKey { get; init; } = "";

    public long ViewVersion { get; init; }

    public WorldBounds Bounds { get; init; }

    public bool HeightUnbounded { get; init; }

    public bool CoverageProved { get; init; } = true;
}

/// <summary>固定一帧：显式 Tick、帧种类标签、顺序脚本操作与末尾只读探针。</summary>
internal sealed class WorldFrame
{
    public long Tick { get; init; }

    public string Kind { get; init; } = "normal";

    public string Note { get; init; } = "";

    public List<WorldOperation> Operations { get; set; } = new();

    public List<WorldPrecisionProbe> PrecisionProbes { get; set; } = new();

    public List<CellKey> BucketProbes { get; set; } = new();

    public List<BakedCell> StaticProbes { get; set; } = new();
}

/// <summary>固定 campaign 总定义：世界会话、配置、静态包清单、探针格与按 tick 排序的帧脚本。</summary>
internal sealed class WorldCampaignSpec
{
    public string Id { get; init; } = "";

    public string Version { get; init; } = "";

    public string Description { get; init; } = "";

    public WorldSession Owner { get; init; }

    public DeadlineHostOptions Options { get; init; } = new DeadlineHostOptions();

    public int StaticMaxBucketCells { get; init; } = 32;

    public List<string> PackageIds { get; init; } = new();

    public List<(long SceneId, long LocalId)> StaticIdentityProbes { get; init; } = new();

    public List<BakedCell> StaticQueryProbes { get; init; } = new();

    public List<CellKey> ProbeCells { get; init; } = new();

    public List<WorldFrame> Frames { get; init; } = new();

    public string CanonicalText()
    {
        StringBuilder builder = new();
        builder.Append("campaign=").Append(Id).Append('\n');
        builder.Append("version=").Append(Version).Append('\n');
        builder.Append("description=").Append(Description).Append('\n');
        builder.Append("owner=").Append(Owner.WorldId.ToString(CultureInfo.InvariantCulture)).Append(',').Append(Owner.SessionId.ToString(CultureInfo.InvariantCulture)).Append('\n');
        DeadlineHostOptions o = Options;
        builder.Append("options=").Append(WorldCanon.D(o.CellWidth)).Append(',').Append(WorldCanon.D(o.SafetyMargin)).Append(',')
            .Append(o.Layer).Append(',').Append(o.TicksPerSecond.ToString(CultureInfo.InvariantCulture)).Append(',')
            .Append(o.PredictionLimitTicks.ToString(CultureInfo.InvariantCulture)).Append(',').Append(o.Capacity.ToString(CultureInfo.InvariantCulture)).Append(',')
            .Append(o.FishSpokes.ToString(CultureInfo.InvariantCulture)).Append(',').Append(o.FineCellLimit.ToString(CultureInfo.InvariantCulture)).Append(',')
            .Append(o.CoarseCellLimit.ToString(CultureInfo.InvariantCulture)).Append(',').Append(o.CoarseRatio.ToString(CultureInfo.InvariantCulture)).Append(',')
            .Append(o.StartTick.ToString(CultureInfo.InvariantCulture)).Append(',').Append(o.VisibleTicks.ToString(CultureInfo.InvariantCulture)).Append(',')
            .Append(o.PreloadTicks.ToString(CultureInfo.InvariantCulture)).Append(',').Append(o.ExternalTicks.ToString(CultureInfo.InvariantCulture)).Append('\n');
        builder.Append("packages=").Append(string.Join(",", PackageIds)).Append('\n');
        builder.Append("staticIdentities=");
        for (int i = 0; i < StaticIdentityProbes.Count; i++)
        {
            if (i > 0)
            {
                builder.Append(';');
            }

            builder.Append(StaticIdentityProbes[i].SceneId.ToString(CultureInfo.InvariantCulture)).Append(',').Append(StaticIdentityProbes[i].LocalId.ToString(CultureInfo.InvariantCulture));
        }

        builder.Append('\n');
        builder.Append("staticQueries=");
        for (int i = 0; i < StaticQueryProbes.Count; i++)
        {
            if (i > 0)
            {
                builder.Append(';');
            }

            builder.Append(WorldCanon.Cell(StaticQueryProbes[i]));
        }

        builder.Append('\n');
        builder.Append("probeCells=");
        for (int i = 0; i < ProbeCells.Count; i++)
        {
            if (i > 0)
            {
                builder.Append(';');
            }

            builder.Append(WorldCanon.CellKey(ProbeCells[i]));
        }

        builder.Append('\n');
        for (int f = 0; f < Frames.Count; f++)
        {
            WorldFrame frame = Frames[f];
            builder.Append("frame=").Append(f.ToString(CultureInfo.InvariantCulture)).Append('|')
                .Append(frame.Tick.ToString(CultureInfo.InvariantCulture)).Append('|').Append(frame.Kind).Append('|').Append(frame.Note).Append('\n');
            for (int i = 0; i < frame.Operations.Count; i++)
            {
                builder.Append("  op=").Append(i.ToString(CultureInfo.InvariantCulture)).Append('|').Append(OperationText(frame.Operations[i])).Append('\n');
            }

            for (int i = 0; i < frame.PrecisionProbes.Count; i++)
            {
                WorldPrecisionProbe p = frame.PrecisionProbes[i];
                builder.Append("  precision=").Append(p.ObserverKey).Append('|').Append(p.EntityKey).Append('|')
                    .Append(p.ViewVersion.ToString(CultureInfo.InvariantCulture)).Append('|').Append(WorldCanon.Bounds(p.Bounds)).Append('|')
                    .Append(WorldCanon.Bool(p.HeightUnbounded)).Append('|').Append(WorldCanon.Bool(p.CoverageProved)).Append('\n');
            }

            for (int i = 0; i < frame.BucketProbes.Count; i++)
            {
                builder.Append("  bucket=").Append(WorldCanon.CellKey(frame.BucketProbes[i])).Append('\n');
            }

            for (int i = 0; i < frame.StaticProbes.Count; i++)
            {
                builder.Append("  staticCell=").Append(WorldCanon.Cell(frame.StaticProbes[i])).Append('\n');
            }
        }

        return builder.ToString();
    }

    private static string OperationText(WorldOperation op)
    {
        StringBuilder builder = new();
        builder.Append(op.Kind).Append('|').Append(op.EntityKey).Append('|').Append(op.ObserverKey).Append('|')
            .Append(op.PackageId).Append('|').Append(op.BusinessId.ToString(CultureInfo.InvariantCulture)).Append('|')
            .Append(op.SceneId.ToString(CultureInfo.InvariantCulture)).Append('|').Append(WorldCanon.Pos(op.Position)).Append('|')
            .Append(WorldCanon.Rot(op.Orientation)).Append('|').Append(WorldCanon.Shape(op.Shape)).Append('|')
            .Append(WorldCanon.Plan(op.Plan)).Append('|').Append(WorldCanon.View(op.View)).Append('|');
        for (int i = 0; i < op.Cells.Length; i++)
        {
            if (i > 0)
            {
                builder.Append(';');
            }

            builder.Append(WorldCanon.Cell(op.Cells[i]));
        }

        return builder.ToString();
    }
}
