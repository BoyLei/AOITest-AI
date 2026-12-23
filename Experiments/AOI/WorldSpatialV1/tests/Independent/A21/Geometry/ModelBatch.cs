using System;
using System.Collections.Generic;
using WorldSpatial.V1.Contracts;

namespace A21GeometryIndependent;

/// <summary>独立 oracle 的暂存批与事务模型：Abort 丢弃、Commit 合并一次版本与净批、回退不改几何。</summary>
internal sealed partial class CampaignEngine
{
    public void StageLayerCoverage(string key, GridCell[] rawCells)
    {
        pending.Add(new ModelPending { Kind = "LayerCoverage", Key = key, Cells = rawCells });
        AppendOp("StageLayerCoverage", key, "Queued", "", 0, version);
    }

    public void StageSetPosition(string key, Position position)
    {
        pending.Add(new ModelPending { Kind = "SetPosition", Key = key, Position = position });
        AppendOp("StageSetPosition", key, "Queued", "", 0, version);
    }

    public void StageSetMotion(string key)
    {
        pending.Add(new ModelPending { Kind = "SetMotion", Key = key });
        AppendOp("StageSetMotion", key, "Queued", "", 0, version);
    }

    public void StageRemove(string key)
    {
        pending.Add(new ModelPending { Kind = "Remove", Key = key });
        AppendOp("StageRemove", key, "Queued", "", 0, version);
    }

    public void StageObserverUpdate(string observerKey, GridCell visible, GridCell preloadOnly)
    {
        pending.Add(new ModelPending { Kind = "ObserverUpdate", Key = observerKey, Visible = visible, PreloadOnly = preloadOnly });
        AppendOp("StageObserverUpdate", observerKey, "Queued", "", 0, version);
    }

    public void AbortPending()
    {
        pending.Clear();
        AppendOp("AbortPending", "", "Aborted", "", 0, version);
    }

    public void CommitPending()
    {
        if (pending.Count == 0)
        {
            AppendOp("CommitPending", "", "Unchanged", "", 0, version);
            return;
        }
        Dictionary<string, ModelEntity> beforeEntities = CloneEntities();
        Dictionary<string, ModelObserver> beforeObservers = CloneObservers();
        HashSet<string> affected = new HashSet<string>(StringComparer.Ordinal);
        for (int i = 0; i < pending.Count; i++)
        {
            ModelPending op = pending[i];
            if (op.Kind == "ObserverUpdate")
            {
                ModelObserver observer = observers[op.Key];
                observer.Visible = op.Visible;
                observer.PreloadOnly = op.PreloadOnly;
                continue;
            }
            affected.Add(op.Key);
            ModelEntity entity = entities[op.Key];
            if (op.Kind == "LayerCoverage")
            {
                GridCell[] coverage = FigureRules.DistinctSorted(op.Cells);
                string route = FigureRules.RouteForCoverage(coverage, FigureRules.FineLimit, FigureRules.CoarseLimit, FigureRules.CoarseRatio);
                entity.Route = route;
                entity.A07Keys = FigureRules.RouteKeys(coverage, route, FigureRules.CoarseRatio);
                entity.Explicit = true;
                entity.Published = coverage;
            }
            else if (op.Kind == "SetPosition")
            {
                ApplyPosition(entity, op.Position);
            }
            else if (op.Kind == "Remove")
            {
                entity.Present = false;
                entity.Published = Array.Empty<GridCell>();
                entity.G = Array.Empty<GridCell>();
                entity.A07Keys = new SortedSet<string>(StringComparer.Ordinal);
                entity.Route = "None";
                entity.Explicit = false;
            }
        }
        int membershipChanges = 0;
        foreach (string key in affected)
        {
            GridCell[] oldCells = beforeEntities.TryGetValue(key, out ModelEntity before) && before.Present ? before.Published : Array.Empty<GridCell>();
            GridCell[] newCells = entities[key].Present ? entities[key].Published : Array.Empty<GridCell>();
            membershipChanges += SymmetricDifferenceCount(oldCells, newCells);
        }
        long afterVersion = version;
        if (membershipChanges > 0)
        {
            afterVersion = ++version;
            SortedSet<string> allKeys = new SortedSet<string>(StringComparer.Ordinal);
            foreach (string key in beforeEntities.Keys)
            {
                allKeys.Add(key);
            }
            foreach (string key in entities.Keys)
            {
                allKeys.Add(key);
            }
            foreach (ModelObserver observer in observerOrder)
            {
                ModelObserver beforeObserver = beforeObservers[observer.Key];
                List<ExpectedChange> changes = new List<ExpectedChange>();
                foreach (string key in allKeys)
                {
                    string oldZone = "Hidden";
                    if (beforeEntities.TryGetValue(key, out ModelEntity beforeEntity) && beforeEntity.Present)
                    {
                        oldZone = FigureRules.ZoneFor(beforeEntity.Published, beforeObserver.Visible, beforeObserver.PreloadOnly);
                    }
                    string newZone = "Hidden";
                    if (entities.TryGetValue(key, out ModelEntity afterEntity) && afterEntity.Present)
                    {
                        newZone = FigureRules.ZoneFor(afterEntity.Published, observer.Visible, observer.PreloadOnly);
                    }
                    if (oldZone != newZone)
                    {
                        changes.Add(new ExpectedChange { Entity = key, Old = oldZone, New = newZone });
                    }
                }
                if (changes.Count > 0)
                {
                    callbacks.Add(new ExpectedCallback { Observer = observer.Key, Version = afterVersion, Changes = changes });
                }
            }
        }
        pending.Clear();
        AppendOp("CommitPending", "", "Committed", "", membershipChanges, afterVersion);
    }

    public void FallbackToReference()
    {
        AppendOp("FallbackToReference", "", "Rebuilt", "", 0, version);
    }

    private Dictionary<string, ModelEntity> CloneEntities()
    {
        Dictionary<string, ModelEntity> copy = new Dictionary<string, ModelEntity>();
        foreach (KeyValuePair<string, ModelEntity> pair in entities)
        {
            ModelEntity e = pair.Value;
            copy.Add(pair.Key, new ModelEntity
            {
                Key = e.Key,
                Present = e.Present,
                Position = e.Position,
                Orientation = e.Orientation,
                Shape = e.Shape,
                PoseVersion = e.PoseVersion,
                ShapeVersion = e.ShapeVersion,
                Tight = e.Tight,
                Fat = e.Fat,
                G = CopyCells(e.G),
                Published = CopyCells(e.Published),
                Route = e.Route,
                A07Keys = new SortedSet<string>(e.A07Keys, StringComparer.Ordinal),
                Explicit = e.Explicit
            });
        }
        return copy;
    }

    private Dictionary<string, ModelObserver> CloneObservers()
    {
        Dictionary<string, ModelObserver> copy = new Dictionary<string, ModelObserver>();
        foreach (KeyValuePair<string, ModelObserver> pair in observers)
        {
            copy.Add(pair.Key, new ModelObserver { Key = pair.Value.Key, Visible = pair.Value.Visible, PreloadOnly = pair.Value.PreloadOnly });
        }
        return copy;
    }
}
