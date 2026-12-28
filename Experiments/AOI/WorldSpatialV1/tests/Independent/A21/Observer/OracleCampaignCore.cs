using System;
using System.Collections.Generic;
using System.Linq;
using WorldSpatial.V1.Contracts;
using WorldSpatial.V1.Integration.World;
using WorldSpatial.V1.Ports;

namespace Independent.A21.Observer;

/// <summary>固定 campaign 观察者独立模拟核心：仅按输入脚本、闭合格与净区带差推导期望。</summary>
internal static partial class OracleCampaign
{
    /// <summary>单观察者本地订阅模型。</summary>
    private sealed class ObserverModel
    {
        public bool Alive = true;
        public HashSet<CellKey> Visible = new();
        public HashSet<CellKey> PreloadOnly = new();
    }

    /// <summary>独立模拟状态与累计计数。</summary>
    private sealed class Sim
    {
        public Dictionary<string, HashSet<CellKey>> Entities = new();
        public List<string> SeenEntities = new();
        public Dictionary<string, ObserverModel> Observers = new();
        public List<string> ObserverOrder = new();
        public Dictionary<string, Dictionary<string, string>> LastZones = new();
        public long Version;
        public long Reads;
        public long Batches;
        public long Changes;
        public long PrecEval;
        public long PrecBody;
    }

    private static void NoOp()
    {
    }

    private static Dictionary<string, string> LiveMap(Sim sim, ObserverModel observer)
    {
        Dictionary<string, string> map = new();
        foreach (KeyValuePair<string, HashSet<CellKey>> pair in sim.Entities)
        {
            map.Add(pair.Key, Oracle.ZoneOf(pair.Value, observer.Visible, observer.PreloadOnly));
        }
        return map;
    }

    private static void Register(Sim sim, string key, ViewSpec view)
    {
        (HashSet<CellKey> visible, HashSet<CellKey> preload) = Oracle.ResolveView(view);
        ObserverModel observer = new ObserverModel();
        observer.Visible = visible;
        observer.PreloadOnly = preload;
        sim.Observers.Add(key, observer);
        sim.ObserverOrder.Add(key);
        sim.Reads += visible.Count + preload.Count;
        sim.LastZones.Add(key, LiveMap(sim, observer));
    }

    private static void AddEntity(Sim sim, string key, HashSet<CellKey> cells)
    {
        if (!sim.SeenEntities.Contains(key))
        {
            sim.SeenEntities.Add(key);
        }
        sim.Entities[key] = cells;
    }

    private static List<ChangeData> Diff(Dictionary<string, string> before, Dictionary<string, string> after)
    {
        SortedSet<string> keys = new(before.Keys, StringComparer.Ordinal);
        foreach (string key in after.Keys)
        {
            keys.Add(key);
        }
        List<ChangeData> changes = new();
        foreach (string key in keys)
        {
            string oldZone = before.TryGetValue(key, out string? oldValue) ? oldValue : "Hidden";
            string newZone = after.TryGetValue(key, out string? newValue) ? newValue : "Hidden";
            if (oldZone != newZone)
            {
                changes.Add(new ChangeData(key, oldZone, newZone));
            }
        }
        return changes;
    }

    private static void Publish(Sim sim, FrameData frame, long version, Action mutate,
        Dictionary<string, ViewSpec>? viewUpdates = null)
    {
        Dictionary<string, Dictionary<string, string>> before = new();
        foreach (string key in sim.ObserverOrder)
        {
            if (sim.Observers[key].Alive)
            {
                before.Add(key, sim.LastZones[key]);
            }
        }
        if (viewUpdates is not null)
        {
            foreach (KeyValuePair<string, ViewSpec> update in viewUpdates)
            {
                ObserverModel observer = sim.Observers[update.Key];
                (HashSet<CellKey> visible, HashSet<CellKey> preload) = Oracle.ResolveView(update.Value);
                foreach (CellKey cell in visible)
                {
                    if (!observer.Visible.Contains(cell) && !observer.PreloadOnly.Contains(cell))
                    {
                        sim.Reads++;
                    }
                }
                foreach (CellKey cell in preload)
                {
                    if (!observer.Visible.Contains(cell) && !observer.PreloadOnly.Contains(cell))
                    {
                        sim.Reads++;
                    }
                }
                observer.Visible = visible;
                observer.PreloadOnly = preload;
            }
        }
        mutate();
        sim.Version = version;
        foreach (string key in sim.ObserverOrder)
        {
            ObserverModel observer = sim.Observers[key];
            if (!observer.Alive)
            {
                continue;
            }
            Dictionary<string, string> after = LiveMap(sim, observer);
            List<ChangeData> changes = Diff(before[key], after);
            if (changes.Count > 0)
            {
                frame.Callbacks.Add(new BatchData(key, version, changes));
                sim.Batches++;
                sim.Changes += changes.Count;
            }
            sim.LastZones[key] = after;
        }
    }

    private static FrameData Start(Sim sim, int index, long tick, string kind)
    {
        return new FrameData { Index = index, Tick = tick, Kind = kind, TickStatus = "Unchanged", VersionBefore = sim.Version };
    }

    private static ObserverData BuildObserver(Sim sim, string key)
    {
        ObserverModel observer = sim.Observers[key];
        SortedDictionary<string, string> zones = new(StringComparer.Ordinal);
        SortedDictionary<string, string> reduced = new(StringComparer.Ordinal);
        foreach (string entity in sim.SeenEntities)
        {
            string zone = !observer.Alive || !sim.Entities.ContainsKey(entity)
                ? "NotFound"
                : Oracle.ZoneOf(sim.Entities[entity], observer.Visible, observer.PreloadOnly);
            zones.Add(entity, zone);
            reduced.Add(entity, !observer.Alive || zone == "NotFound" ? "Failed" : zone);
        }
        List<string> visible = new();
        List<string> preload = new();
        if (observer.Alive)
        {
            foreach (KeyValuePair<string, HashSet<CellKey>> pair in sim.Entities)
            {
                string zone = Oracle.ZoneOf(pair.Value, observer.Visible, observer.PreloadOnly);
                if (zone == "Visible")
                {
                    visible.Add(pair.Key);
                }
                else if (zone == "Preload")
                {
                    preload.Add(pair.Key);
                }
            }
        }
        return new ObserverData(key, observer.Alive, new Dictionary<string, string>(zones),
            new Dictionary<string, string>(reduced), visible, preload);
    }

    private static void Probe(FrameData frame, Sim sim, string observer, string entity, bool built, string layer,
        long registrationVersion, bool complete, string[] cells, bool evaluated, string verdict, string decision,
        bool fromCache, bool bodyBuilt)
    {
        frame.Precision.Add(new PrecisionData
        {
            Observer = observer,
            Entity = entity,
            Built = built,
            Layer = layer,
            RegistrationVersion = registrationVersion,
            IsComplete = complete,
            CoverageCells = new List<string>(cells),
            Evaluated = evaluated,
            Verdict = verdict,
            Decision = decision,
            FromCache = fromCache,
            BodyBuilt = bodyBuilt
        });
        if (evaluated)
        {
            sim.PrecEval++;
        }
        if (bodyBuilt)
        {
            sim.PrecBody++;
        }
    }

    private static FrameData Finish(Sim sim, FrameData frame, string providerKind, string providerId, int staticScenes,
        int staticEntities, long staticVersion)
    {
        frame.VersionAfter = sim.Version;
        frame.TickStatus = frame.VersionBefore == sim.Version ? "Unchanged" : "Published";
        foreach (string key in sim.ObserverOrder)
        {
            frame.Observers.Add(key, BuildObserver(sim, key));
        }
        frame.StaticScenes = staticScenes;
        frame.StaticEntities = staticEntities;
        frame.StaticVersion = staticVersion;
        DiagData diag = new DiagData();
        diag.PublishedVersion = sim.Version;
        diag.PrecisionEvaluationCount = sim.PrecEval;
        diag.PrecisionBodyBuildCount = sim.PrecBody;
        diag.PrecisionBodyDirtyWriteCount = 0;
        diag.ObserverSyncFailures = 0;
        diag.PublishFailures = 0;
        diag.StaticVersion = staticVersion;
        diag.StaticScenes = staticScenes;
        diag.StaticEntities = staticEntities;
        diag.ObserverCount = sim.Observers.Values.Count(x => x.Alive);
        diag.SubscriptionCellReads = sim.Reads;
        diag.CallbackBatchCount = sim.Batches;
        diag.CallbackChangeCount = sim.Changes;
        diag.ActiveCallbackLeaseCount = 0;
        diag.QueuedWriteCount = 0;
        diag.PendingStagedCount = 0;
        diag.ProviderKind = providerKind;
        diag.ProviderId = providerId;
        diag.NowTick = frame.Tick;
        frame.Diagnostics = diag;
        return frame;
    }

    private static HashSet<CellKey> Cells(params (int X, int Z)[] coords)
    {
        HashSet<CellKey> cells = new();
        foreach ((int X, int Z) item in coords)
        {
            cells.Add(new CellKey(IndexLayer.Coarse, item.X, item.Z));
        }
        return cells;
    }

    private static int FixtureCount(string id)
    {
        return id == "scene-core" ? 4 : id == "scene-dup" ? 2 : 0;
    }

    private static long FixtureCountSum(string first, string second)
    {
        return FixtureCount(first) + FixtureCount(second);
    }
}
