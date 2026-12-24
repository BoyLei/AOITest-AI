using System;
using System.Collections.Generic;
using WorldSpatial.V1.Contracts;

namespace A21GeometryIndependent;

/// <summary>独立 oracle 的暂存批与事务模型：Abort 丢弃、Tick 合并一次版本与净批、回退不改几何。</summary>
internal sealed partial class CampaignEngine
{
    public void StageLayerCoverage(string key, GridCell[] rawCells)
    {
        pending.Add(() => ApplyCoverage(key, rawCells));
        AppendOp("StageLayerCoverage", key, "Queued", "", 0, version);
    }

    public void StageSetPosition(string key, Position position)
    {
        pending.Add(() => ApplyPosition(entities[key], position));
        AppendOp("StageSetPosition", key, "Queued", "", 0, version);
    }

    public void StageSetMotion(string key)
    {
        pending.Add(() => inputChangesOtherState = true);
        AppendOp("StageSetMotion", key, "Queued", "", 0, version);
    }

    public void StageRemove(string key)
    {
        reserved[key] = false;
        pending.Add(() => RemoveFromModel(key));
        AppendOp("StageRemove", key, "Queued", "", 0, version);
    }

    public void StageObserverUpdate(string key, GridCell visible, GridCell preloadOnly)
    {
        pending.Add(() =>
        {
            observers[key].Visible = visible;
            observers[key].PreloadOnly = preloadOnly;
        });
        AppendOp("StageObserverUpdate", key, "Queued", "", 0, version);
    }

    public void AbortPending()
    {
        pending.Clear();
        reserved.Clear();
        AppendOp("AbortPending", "", "Aborted", "", 0, version);
    }

    public void CommitPending() => AppendOp("CommitPending", "", "Unchanged", "", 0, version);
    public void ExpectDue() => duePublishes = true;

    private void PublishFrame()
    {
        var beforeEntities = CloneEntities();
        var beforeObservers = CloneObservers();
        foreach (var write in pending)
        {
            write();
        }
        staticModel.PublishFrame();
        bool changed = inputChangesOtherState || duePublishes || beforeObservers.Count != observers.Count;
        var keys = new SortedSet<string>(entities.Keys, StringComparer.Ordinal);
        foreach (var key in keys)
        {
            var e = entities[key];
            if (!beforeEntities.TryGetValue(key, out var b) || b.Present != e.Present ||
                b.PoseVersion != e.PoseVersion || b.ShapeVersion != e.ShapeVersion ||
                b.Route != e.Route || !SameCells(b.Published, e.Published))
            {
                changed = true;
            }
        }
        foreach (var ob in observerOrder)
        {
            if (!beforeObservers.TryGetValue(ob.Key, out var old))
            {
                // 新观察者只建立静默基线。
                continue;
            }
            changed |= !old.Visible.Equals(ob.Visible) || !old.PreloadOnly.Equals(ob.PreloadOnly);
            var diff = new List<ExpectedChange>();
            foreach (var key in keys)
            {
                var bZone = beforeEntities.TryGetValue(key, out var b) && b.Present ?
                    FigureRules.ZoneFor(b.Published, old.Visible, old.PreloadOnly) : "Hidden";
                var e = entities[key];
                var newZone = e.Present ? FigureRules.ZoneFor(e.Published, ob.Visible, ob.PreloadOnly) : "Hidden";
                if (bZone != newZone)
                {
                    diff.Add(new ExpectedChange { Entity = key, Old = bZone, New = newZone });
                }
            }
            if (diff.Count > 0)
            {
                callbacks.Add(new ExpectedCallback { Observer = ob.Key, Version = version + 1, Changes = diff });
            }
        }
        if (changed)
        {
            version++;
        }
        pending.Clear();
        reserved.Clear();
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
