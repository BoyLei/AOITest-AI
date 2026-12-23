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

    private void EmitCallback(string observerKey, long callbackVersion, string entityKey, string oldZone, string newZone)
    {
        callbacks.Add(new ExpectedCallback
        {
            Observer = observerKey,
            Version = callbackVersion,
            Changes = new List<ExpectedChange> { new ExpectedChange { Entity = entityKey, Old = oldZone, New = newZone } }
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

    private static int SymmetricDifferenceCount(GridCell[] left, GridCell[] right)
    {
        int count = 0;
        for (int i = 0; i < left.Length; i++)
        {
            bool found = false;
            for (int j = 0; j < right.Length; j++)
            {
                if (left[i].Equals(right[j]))
                {
                    found = true;
                    break;
                }
            }
            if (!found)
            {
                count++;
            }
        }
        for (int i = 0; i < right.Length; i++)
        {
            bool found = false;
            for (int j = 0; j < left.Length; j++)
            {
                if (right[i].Equals(left[j]))
                {
                    found = true;
                    break;
                }
            }
            if (!found)
            {
                count++;
            }
        }
        return count;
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
        staticModel.Import(packageId);
        AppendOp("ImportStatic", packageId, "Queued", "", 0, version);
    }

    public void UnloadStatic(long sceneId)
    {
        staticModel.Unload(sceneId);
        AppendOp("UnloadStatic", "", "Queued", "", 0, version);
    }

    public void RegisterObserver(string key, GridCell visible, GridCell preloadOnly)
    {
        ModelObserver observer = new ModelObserver { Key = key, Visible = visible, PreloadOnly = preloadOnly };
        observers.Add(key, observer);
        observerOrder.Add(observer);
        AppendOp("RegisterObserver", key, "Registered", "", 0, version);
    }

    public void Create(string key, Position position, ShapeConfig shape)
    {
        ModelEntity entity = new ModelEntity { Key = key, Present = true, Position = position, Shape = shape };
        ComputeGeometry(entity);
        entity.Published = CopyCells(entity.G);
        entities.Add(key, entity);
        long afterVersion = ++version;
        foreach (ModelObserver observer in observerOrder)
        {
            string zone = FigureRules.ZoneFor(entity.Published, observer.Visible, observer.PreloadOnly);
            if (zone != "Hidden")
            {
                EmitCallback(observer.Key, afterVersion, key, "Hidden", zone);
            }
        }
        AppendOp("Create", key, "Created", "", 0, afterVersion);
    }

    public void Remove(string key)
    {
        ModelEntity entity = entities[key];
        long afterVersion = ++version;
        foreach (ModelObserver observer in observerOrder)
        {
            string oldZone = FigureRules.ZoneFor(entity.Published, observer.Visible, observer.PreloadOnly);
            if (oldZone != "Hidden")
            {
                EmitCallback(observer.Key, afterVersion, key, oldZone, "Hidden");
            }
        }
        entity.Present = false;
        entity.Published = Array.Empty<GridCell>();
        entity.G = Array.Empty<GridCell>();
        entity.A07Keys = new SortedSet<string>(StringComparer.Ordinal);
        entity.Route = "None";
        entity.Explicit = false;
        AppendOp("Remove", key, "Queued", "", 0, afterVersion);
    }

    public void SetPosition(string key, Position position)
    {
        ModelEntity entity = entities[key];
        GridCell[] oldPublished = CopyCells(entity.Published);
        ApplyPosition(entity, position);
        AppendOp("SetPosition", key, "Queued", "", 0, PublishIfChanged(entity, oldPublished));
    }

    public void SetOrientation(string key, Rotation orientation)
    {
        ModelEntity entity = entities[key];
        GridCell[] oldPublished = CopyCells(entity.Published);
        entity.Orientation = orientation;
        entity.PoseVersion++;
        entity.Explicit = false;
        ComputeGeometry(entity);
        entity.Published = CopyCells(entity.G);
        AppendOp("SetOrientation", key, "Queued", "", 0, PublishIfChanged(entity, oldPublished));
    }

    public void SetShape(string key, ShapeConfig shape)
    {
        ModelEntity entity = entities[key];
        GridCell[] oldPublished = CopyCells(entity.Published);
        entity.Shape = shape;
        entity.ShapeVersion++;
        entity.Explicit = false;
        ComputeGeometry(entity);
        entity.Published = CopyCells(entity.G);
        AppendOp("SetShape", key, "Queued", "", 0, PublishIfChanged(entity, oldPublished));
    }

    public void SetMotion(string key)
    {
        AppendOp("SetMotion", key, "Queued", "", 0, version);
    }

    public void UpdateLayerCoverage(string key, GridCell[] rawCells)
    {
        if (!entities.TryGetValue(key, out ModelEntity entity) || !entity.Present)
        {
            AppendOp("UpdateLayerCoverage", key, "InvalidHandle", "None", 0, version);
            return;
        }
        GridCell[] coverage = FigureRules.DistinctSorted(rawCells);
        string newRoute = FigureRules.RouteForCoverage(coverage, FigureRules.FineLimit, FigureRules.CoarseLimit, FigureRules.CoarseRatio);
        SortedSet<string> newKeys = FigureRules.RouteKeys(coverage, newRoute, FigureRules.CoarseRatio);
        string status = newKeys.SetEquals(entity.A07Keys) ? "Unchanged" : "Applied";
        GridCell[] oldPublished = CopyCells(entity.Published);
        Dictionary<string, string> oldZones = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (ModelObserver observer in observerOrder)
        {
            oldZones[observer.Key] = FigureRules.ZoneFor(oldPublished, observer.Visible, observer.PreloadOnly);
        }
        entity.Route = newRoute;
        entity.A07Keys = newKeys;
        entity.Explicit = true;
        entity.Published = coverage;
        long afterVersion = version;
        if (!SameCells(oldPublished, entity.Published))
        {
            afterVersion = ++version;
            foreach (ModelObserver observer in observerOrder)
            {
                string newZone = FigureRules.ZoneFor(entity.Published, observer.Visible, observer.PreloadOnly);
                if (oldZones[observer.Key] != newZone)
                {
                    EmitCallback(observer.Key, afterVersion, key, oldZones[observer.Key], newZone);
                }
            }
        }
        AppendOp("UpdateLayerCoverage", key, status, newRoute, 0, afterVersion);
    }

    private long PublishIfChanged(ModelEntity entity, GridCell[] oldPublished)
    {
        if (SameCells(oldPublished, entity.Published))
        {
            return version;
        }
        long afterVersion = ++version;
        foreach (ModelObserver observer in observerOrder)
        {
            string oldZone = FigureRules.ZoneFor(oldPublished, observer.Visible, observer.PreloadOnly);
            string newZone = FigureRules.ZoneFor(entity.Published, observer.Visible, observer.PreloadOnly);
            if (oldZone != newZone)
            {
                EmitCallback(observer.Key, afterVersion, entity.Key, oldZone, newZone);
            }
        }
        return afterVersion;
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
