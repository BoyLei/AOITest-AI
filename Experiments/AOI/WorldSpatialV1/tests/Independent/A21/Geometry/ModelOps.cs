using System;
using System.Collections.Generic;
using WorldSpatial.V1.Contracts;

namespace A21GeometryIndependent;

/// <summary>独立 oracle 的公开写入口建模：静态导入、实体生命周期、运动/姿态/体型、显式层覆盖与发布版本/净批推导。</summary>
internal sealed partial class CampaignEngine
{
    private void AppendOp(string kind, string target, string status, string route, int membershipChanges, long versionAfter)
    {
        ops.Add(new ExpectedOp
        {
            Index = ops.Count,
            Kind = kind,
            Target = target,
            Status = status,
            Route = route,
            MembershipChanges = membershipChanges,
            VersionAfter = versionAfter
        });
    }

    private static GridCell[] CopyCells(GridCell[] cells)
    {
        if (cells.Length == 0)
        {
            return Array.Empty<GridCell>();
        }
        GridCell[] copy = new GridCell[cells.Length];
        Array.Copy(cells, copy, cells.Length);
        return copy;
    }

    private static bool SameCells(GridCell[] left, GridCell[] right)
    {
        if (left.Length != right.Length)
        {
            return false;
        }
        for (int i = 0; i < left.Length; i++)
        {
            if (!left[i].Equals(right[i]))
            {
                return false;
            }
        }
        return true;
    }

    private void ComputeGeometry(ModelEntity entity)
    {
        entity.Tight = FigureRules.TightBounds(entity.Shape, entity.Position, entity.Orientation);
        entity.Fat = entity.Tight.Expand(FigureRules.SafetyMargin);
        entity.G = FigureRules.FatCells(entity.Shape, entity.Position, entity.Orientation, FigureRules.SafetyMargin, FigureRules.CellWidth);
        entity.Route = FigureRules.RouteForCoverage(entity.G, FigureRules.FineLimit, FigureRules.CoarseLimit, FigureRules.CoarseRatio);
        entity.A07Keys = FigureRules.RouteKeys(entity.G, entity.Route, FigureRules.CoarseRatio);
    }

    public void ImportStatic(string packageId)
    {
        pending.Add(() =>
        {
            staticModel.Import(packageId);
            inputChangesOtherState = true;
        });
        AppendOp("ImportStatic", packageId, "Queued", "", 0, version);
    }

    public void UnloadStatic(long sceneId)
    {
        pending.Add(() =>
        {
            staticModel.Unload(sceneId);
            inputChangesOtherState = true;
        });
        AppendOp("UnloadStatic", "", "Queued", "", 0, version);
    }

    public void RegisterObserver(string key, GridCell visible, GridCell preloadOnly)
    {
        pending.Add(() =>
        {
            var observer = new ModelObserver { Key = key, Visible = visible, PreloadOnly = preloadOnly };
            observers.Add(key, observer);
            observerOrder.Add(observer);
        });
        AppendOp("RegisterObserver", key, "Registered", "", 0, version);
    }

    public void Create(string key, Position position, ShapeConfig shape)
    {
        reserved[key] = true;
        pending.Add(() =>
        {
            var e = new ModelEntity { Key = key, Present = true, Position = position, Shape = shape };
            ComputeGeometry(e);
            e.Published = CopyCells(e.G);
            entities.Add(key, e);
        });
        AppendOp("Create", key, "Created", "", 0, version);
    }

    public void Remove(string key)
    {
        reserved[key] = false;
        pending.Add(() => RemoveFromModel(key));
        AppendOp("Remove", key, "Queued", "", 0, version);
    }

    private void RemoveFromModel(string key)
    {
        var e = entities[key];
        e.Present = false;
        e.Published = e.G = Array.Empty<GridCell>();
        e.Route = "None";
        e.A07Keys.Clear();
        e.Explicit = false;
    }

    public void SetPosition(string key, Position position)
    {
        pending.Add(() => ApplyPosition(entities[key], position));
        AppendOp("SetPosition", key, "Queued", "", 0, version);
    }

    public void SetOrientation(string key, Rotation orientation)
    {
        pending.Add(() =>
        {
            var e = entities[key];
            e.Orientation = orientation;
            e.PoseVersion++;
            e.Explicit = false;
            ComputeGeometry(e);
            e.Published = CopyCells(e.G);
        });
        AppendOp("SetOrientation", key, "Queued", "", 0, version);
    }

    public void SetShape(string key, ShapeConfig shape)
    {
        pending.Add(() =>
        {
            var e = entities[key];
            e.Shape = shape;
            e.ShapeVersion++;
            e.Explicit = false;
            ComputeGeometry(e);
            e.Published = CopyCells(e.G);
        });
        AppendOp("SetShape", key, "Queued", "", 0, version);
    }

    public void SetMotion(string key)
    {
        pending.Add(() => inputChangesOtherState = true);
        AppendOp("SetMotion", key, "Queued", "", 0, version);
    }

    private void ApplyCoverage(string key, GridCell[] rawCells)
    {
        var e = entities[key];
        var cells = FigureRules.DistinctSorted(rawCells);
        e.Route = FigureRules.RouteForCoverage(cells, FigureRules.FineLimit, FigureRules.CoarseLimit, FigureRules.CoarseRatio);
        e.A07Keys = FigureRules.RouteKeys(cells, e.Route, FigureRules.CoarseRatio);
        e.Explicit = true;
        e.Published = cells;
    }

    public void UpdateLayerCoverage(string key, GridCell[] rawCells)
    {
        bool live = entities.TryGetValue(key, out var e) && e.Present;
        bool accepted = reserved.TryGetValue(key, out bool reservedLive) ? reservedLive : live;
        if (accepted)
        {
            pending.Add(() => ApplyCoverage(key, rawCells));
        }
        AppendOp("UpdateLayerCoverage", key, accepted ? "Unchanged" : "InvalidHandle",
            accepted && live ? e.Route : "None", 0, version);
    }

    private void ApplyPosition(ModelEntity entity, Position position)
    {
        entity.Position = position;
        entity.PoseVersion++;
        entity.Explicit = false;
        ComputeGeometry(entity);
        entity.Published = CopyCells(entity.G);
    }
}
