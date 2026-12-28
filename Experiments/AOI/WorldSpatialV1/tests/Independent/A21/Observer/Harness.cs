using System;
using System.Collections.Generic;
using System.Linq;
using WorldSpatial.V1.Integration.World;

namespace Independent.A21.Observer;

/// <summary>独立断言失败异常，携带首个失败标签。</summary>
internal sealed class CheckFailedException : Exception
{
    public CheckFailedException(string label) : base(label)
    {
    }
}

/// <summary>独立断言计数器。</summary>
internal static class Check
{
    public static int Count { get; private set; }

    public static void True(bool condition, string label)
    {
        if (!condition)
        {
            throw new CheckFailedException(label);
        }
        Count++;
    }

    public static void Equal<T>(T actual, T expected, string label)
    {
        if (!EqualityComparer<T>.Default.Equals(actual, expected))
        {
            throw new CheckFailedException(label + " expected=" + expected + " actual=" + actual);
        }
        Count++;
    }
}

/// <summary>观察者逐帧只读输出在测试侧的独立副本；负控只改此副本，不改产品。</summary>
internal sealed class FrameData
{
    public int Index { get; set; }
    public long Tick { get; set; }
    public string Kind { get; set; } = "";
    public string TickStatus { get; set; } = "";
    public long VersionBefore { get; set; }
    public long VersionAfter { get; set; }
    public Dictionary<string, ObserverData> Observers { get; } = new();
    public List<BatchData> Callbacks { get; } = new();
    public List<PrecisionData> Precision { get; } = new();
    public DiagData Diagnostics { get; set; } = new DiagData();
    public int StaticScenes { get; set; }
    public int StaticEntities { get; set; }
    public long StaticVersion { get; set; }
}

/// <summary>单观察者区带、Visible/Preload 批读与 A15 归约结果副本。</summary>
internal sealed class ObserverData
{
    public ObserverData(string key, bool valid, Dictionary<string, string> zones,
        Dictionary<string, string> reducedZones, List<string> visible, List<string> preload)
    {
        Key = key;
        Valid = valid;
        Zones = zones;
        ReducedZones = reducedZones;
        Visible = visible;
        Preload = preload;
    }

    public string Key { get; }
    public bool Valid { get; }
    public Dictionary<string, string> Zones { get; }
    public Dictionary<string, string> ReducedZones { get; }
    public List<string> Visible { get; }
    public List<string> Preload { get; }
}

/// <summary>单条净区带变化副本。</summary>
internal sealed class ChangeData
{
    public ChangeData(string entity, string oldZone, string newZone)
    {
        Entity = entity;
        OldZone = oldZone;
        NewZone = newZone;
    }

    public string Entity { get; }
    public string OldZone { get; }
    public string NewZone { get; }
}

/// <summary>单观察者一次净批次副本。</summary>
internal sealed class BatchData
{
    public BatchData(string observer, long version, List<ChangeData> changes)
    {
        Observer = observer;
        Version = version;
        Changes = changes;
    }

    public string Observer { get; }
    public long Version { get; }
    public List<ChangeData> Changes { get; }
}

/// <summary>A16 精判探针结果副本。</summary>
internal sealed class PrecisionData
{
    public string Observer { get; set; } = "";
    public string Entity { get; set; } = "";
    public bool Built { get; set; }
    public string Layer { get; set; } = "";
    public long RegistrationVersion { get; set; }
    public bool IsComplete { get; set; }
    public List<string> CoverageCells { get; set; } = new();
    public bool Evaluated { get; set; }
    public string Verdict { get; set; } = "";
    public string Decision { get; set; } = "";
    public bool FromCache { get; set; }
    public bool BodyBuilt { get; set; }
}

/// <summary>驱动诊断计数独立核对副本。</summary>
internal sealed class DiagData
{
    public long PublishedVersion { get; set; }
    public long PrecisionEvaluationCount { get; set; }
    public long PrecisionBodyBuildCount { get; set; }
    public long PrecisionBodyDirtyWriteCount { get; set; }
    public long ObserverSyncFailures { get; set; }
    public long PublishFailures { get; set; }
    public long StaticVersion { get; set; }
    public int StaticScenes { get; set; }
    public int StaticEntities { get; set; }
    public int ObserverCount { get; set; }
    public long SubscriptionCellReads { get; set; }
    public long CallbackBatchCount { get; set; }
    public long CallbackChangeCount { get; set; }
    public int ActiveCallbackLeaseCount { get; set; }
    public int QueuedWriteCount { get; set; }
    public int PendingStagedCount { get; set; }
    public string ProviderKind { get; set; } = "";
    public string ProviderId { get; set; } = "";
    public long NowTick { get; set; }
}

/// <summary>从 A21 公开只读输出复制独立 DTO，不调用产品算法推导期望。</summary>
internal static class Extract
{
    public static FrameData From(WorldFrameReadout readout)
    {
        FrameData frame = new FrameData
        {
            Index = readout.Index,
            Tick = readout.Tick,
            Kind = readout.Kind,
            TickStatus = readout.TickStatus,
            VersionBefore = readout.VersionBefore,
            VersionAfter = readout.VersionAfter,
            StaticScenes = readout.StaticState.Scenes,
            StaticEntities = readout.StaticState.Entities,
            StaticVersion = readout.StaticState.Version
        };
        foreach (WorldObserverReadout observer in readout.Observers)
        {
            frame.Observers.Add(observer.Key, new ObserverData(observer.Key, observer.Valid, ParseZones(observer.Zones),
                ParseZones(observer.ReducedZones), new List<string>(observer.Visible), new List<string>(observer.Preload)));
        }
        foreach (WorldCallbackRecord callback in readout.Callbacks)
        {
            List<ChangeData> changes = new();
            foreach (WorldZoneChangeReadout change in callback.Changes)
            {
                changes.Add(new ChangeData(change.Entity, change.OldZone, change.NewZone));
            }
            frame.Callbacks.Add(new BatchData(callback.ObserverKey, callback.Version, changes));
        }
        foreach (WorldPrecisionReadout precision in readout.Precision)
        {
            frame.Precision.Add(new PrecisionData
            {
                Observer = precision.ObserverKey,
                Entity = precision.EntityKey,
                Built = precision.Built,
                Layer = precision.Layer,
                RegistrationVersion = precision.RegistrationVersion,
                IsComplete = precision.IsComplete,
                CoverageCells = new List<string>(precision.CoverageCells),
                Evaluated = precision.Evaluated,
                Verdict = precision.Verdict,
                Decision = precision.Decision,
                FromCache = precision.FromCache,
                BodyBuilt = precision.BodyBuilt
            });
        }
        WorldDiagnosticsReadout d = readout.Diagnostics;
        frame.Diagnostics = new DiagData
        {
            PublishedVersion = d.PublishedVersion,
            PrecisionEvaluationCount = d.PrecisionEvaluationCount,
            PrecisionBodyBuildCount = d.PrecisionBodyBuildCount,
            PrecisionBodyDirtyWriteCount = d.PrecisionBodyDirtyWriteCount,
            ObserverSyncFailures = d.ObserverSyncFailures,
            PublishFailures = d.PublishFailures,
            StaticVersion = d.StaticVersion,
            StaticScenes = d.StaticScenes,
            StaticEntities = d.StaticEntities,
            ObserverCount = d.ObserverCount,
            SubscriptionCellReads = d.SubscriptionCellReads,
            CallbackBatchCount = d.CallbackBatchCount,
            CallbackChangeCount = d.CallbackChangeCount,
            ActiveCallbackLeaseCount = d.ActiveCallbackLeaseCount,
            QueuedWriteCount = d.QueuedWriteCount,
            PendingStagedCount = d.PendingStagedCount,
            ProviderKind = d.ProviderKind,
            ProviderId = d.ProviderId,
            NowTick = d.NowTick
        };
        return frame;
    }

    private static Dictionary<string, string> ParseZones(string[] entries)
    {
        Dictionary<string, string> map = new();
        foreach (string entry in entries)
        {
            int split = entry.IndexOf('=');
            if (split <= 0)
            {
                throw new InvalidOperationException("bad zone text");
            }
            map.Add(entry.Substring(0, split), entry.Substring(split + 1));
        }
        return map;
    }
}

/// <summary>测试侧可撤故障注入：只改独立 DTO 副本，证明指定断言敏感。</summary>
internal static class FaultInjector
{
    public static void Apply(string fault, FrameData frame)
    {
        if (fault == "miss-jump-callback" && frame.Index == 1 && frame.Observers.ContainsKey("obsA"))
        {
            frame.Callbacks.RemoveAll(x => x.Observer == "obsA" && x.Version == frame.VersionAfter);
            return;
        }
        if (fault == "wrong-zone-band" && frame.Index == 1 &&
            frame.Observers.TryGetValue("obsA", out ObserverData? obsA) && obsA.Zones.ContainsKey("e3"))
        {
            obsA.Zones["e3"] = "Preload";
            return;
        }
        if (fault == "wrong-precision-layer" && frame.Index == 0 && frame.Observers.ContainsKey("obsA") &&
            frame.Precision.Count > 0)
        {
            frame.Precision[0].Layer = "Fine";
        }
    }
}

/// <summary>独立真值与产品逐帧只读输出的全帧比较，失败标签稳定可定位。</summary>
internal static class Compare
{
    public static void Campaign(List<FrameData> expected, List<FrameData> actual)
    {
        Check.Equal(actual.Count, expected.Count, "campaign.frameCount");
        for (int i = 0; i < expected.Count; i++)
        {
            Frame(expected[i], actual[i]);
        }
    }

    private static void Frame(FrameData expected, FrameData actual)
    {
        int i = expected.Index;
        Check.Equal(actual.Index, expected.Index, "frame" + i + ".index");
        Check.Equal(actual.Tick, expected.Tick, "frame" + i + ".tick");
        Check.Equal(actual.Kind, expected.Kind, "frame" + i + ".kind");
        Check.Equal(actual.TickStatus, expected.TickStatus, "frame" + i + ".tickStatus");
        Check.Equal(actual.VersionBefore, expected.VersionBefore, "frame" + i + ".versionBefore");
        Check.Equal(actual.VersionAfter, expected.VersionAfter, "frame" + i + ".versionAfter");
        Observers(expected, actual);
        Callbacks(expected, actual);
        Precision(expected, actual);
        Diagnostics(expected, actual);
        Check.Equal(actual.StaticScenes, expected.StaticScenes, "frame" + i + ".staticScenes");
        Check.Equal(actual.StaticEntities, expected.StaticEntities, "frame" + i + ".staticEntities");
        Check.Equal(actual.StaticVersion, expected.StaticVersion, "frame" + i + ".staticVersion");
    }

    private static void Observers(FrameData expected, FrameData actual)
    {
        int i = expected.Index;
        Check.Equal(actual.Observers.Count, expected.Observers.Count, "obs.frame" + i + ".count");
        foreach (KeyValuePair<string, ObserverData> pair in expected.Observers)
        {
            string label = "obs.frame" + i + "." + pair.Key;
            Check.True(actual.Observers.TryGetValue(pair.Key, out ObserverData? got), label + ".present");
            Check.Equal(got!.Valid, pair.Value.Valid, label + ".valid");
            Check.True(SameMap(got.Zones, pair.Value.Zones), label + ".zones");
            Check.True(SameMap(got.ReducedZones, pair.Value.ReducedZones), label + ".reducedZones");
            Check.True(SameSet(got.Visible, pair.Value.Visible), label + ".visible");
            Check.True(SameSet(got.Preload, pair.Value.Preload), label + ".preload");
        }
    }

    private static void Callbacks(FrameData expected, FrameData actual)
    {
        int i = expected.Index;
        List<string> expectedBatches = expected.Callbacks.Select(Normalize).OrderBy(x => x, StringComparer.Ordinal).ToList();
        List<string> actualBatches = actual.Callbacks.Select(Normalize).OrderBy(x => x, StringComparer.Ordinal).ToList();
        Check.Equal(actualBatches.Count, expectedBatches.Count, "obs.frame" + i + ".callbacks");
        for (int j = 0; j < expectedBatches.Count; j++)
        {
            Check.Equal(actualBatches[j], expectedBatches[j], "obs.frame" + i + ".callback[" + j + "]");
        }
        foreach (BatchData batch in actual.Callbacks)
        {
            int unique = batch.Changes.Select(x => x.Entity).Distinct().Count();
            Check.Equal(unique, batch.Changes.Count, "obs.frame" + i + ".batchUnique." + batch.Observer);
        }
    }

    private static void Precision(FrameData expected, FrameData actual)
    {
        int i = expected.Index;
        Check.Equal(actual.Precision.Count, expected.Precision.Count, "obs.frame" + i + ".precision.count");
        for (int j = 0; j < expected.Precision.Count; j++)
        {
            PrecisionData e = expected.Precision[j];
            PrecisionData a = actual.Precision[j];
            string label = "obs.frame" + i + ".precision[" + j + "]";
            Check.Equal(a.Observer, e.Observer, label + ".observer");
            Check.Equal(a.Entity, e.Entity, label + ".entity");
            Check.Equal(a.Built, e.Built, label + ".built");
            Check.Equal(a.Layer, e.Layer, label + ".layer");
            Check.Equal(a.RegistrationVersion, e.RegistrationVersion, label + ".registrationVersion");
            Check.Equal(a.IsComplete, e.IsComplete, label + ".isComplete");
            Check.True(SameSet(a.CoverageCells, e.CoverageCells), label + ".coverageCells");
            Check.Equal(a.Evaluated, e.Evaluated, label + ".evaluated");
            Check.Equal(a.Verdict, e.Verdict, label + ".verdict");
            Check.Equal(a.Decision, e.Decision, label + ".decision");
            Check.Equal(a.FromCache, e.FromCache, label + ".fromCache");
            Check.Equal(a.BodyBuilt, e.BodyBuilt, label + ".bodyBuilt");
        }
    }

    private static void Diagnostics(FrameData expected, FrameData actual)
    {
        int i = expected.Index;
        DiagData e = expected.Diagnostics;
        DiagData a = actual.Diagnostics;
        Check.Equal(a.PublishedVersion, e.PublishedVersion, "obs.frame" + i + ".diag.publishedVersion");
        Check.Equal(a.ObserverCount, e.ObserverCount, "obs.frame" + i + ".diag.observerCount");
        Check.Equal(a.SubscriptionCellReads, e.SubscriptionCellReads, "obs.frame" + i + ".diag.subscriptionCellReads");
        Check.Equal(a.CallbackBatchCount, e.CallbackBatchCount, "obs.frame" + i + ".diag.callbackBatchCount");
        Check.Equal(a.CallbackChangeCount, e.CallbackChangeCount, "obs.frame" + i + ".diag.callbackChangeCount");
        Check.Equal(a.ActiveCallbackLeaseCount, e.ActiveCallbackLeaseCount, "obs.frame" + i + ".diag.activeCallbackLeaseCount");
        Check.Equal(a.QueuedWriteCount, e.QueuedWriteCount, "obs.frame" + i + ".diag.queuedWriteCount");
        Check.Equal(a.PendingStagedCount, e.PendingStagedCount, "obs.frame" + i + ".diag.pendingStagedCount");
        Check.Equal(a.PrecisionEvaluationCount, e.PrecisionEvaluationCount, "obs.frame" + i + ".diag.precisionEvaluationCount");
        Check.Equal(a.PrecisionBodyBuildCount, e.PrecisionBodyBuildCount, "obs.frame" + i + ".diag.precisionBodyBuildCount");
        Check.Equal(a.PrecisionBodyDirtyWriteCount, e.PrecisionBodyDirtyWriteCount, "obs.frame" + i + ".diag.precisionBodyDirtyWriteCount");
        Check.Equal(a.ObserverSyncFailures, e.ObserverSyncFailures, "obs.frame" + i + ".diag.observerSyncFailures");
        Check.Equal(a.PublishFailures, e.PublishFailures, "obs.frame" + i + ".diag.publishFailures");
        Check.Equal(a.ProviderKind, e.ProviderKind, "obs.frame" + i + ".diag.providerKind");
        Check.Equal(a.ProviderId, e.ProviderId, "obs.frame" + i + ".diag.providerId");
        Check.Equal(a.NowTick, e.NowTick, "obs.frame" + i + ".diag.nowTick");
    }

    private static string Normalize(BatchData batch)
    {
        string changes = string.Join(";", batch.Changes.Select(x => x.Entity + ":" + x.OldZone + ">" + x.NewZone)
            .OrderBy(x => x, StringComparer.Ordinal));
        return batch.Observer + "|" + batch.Version + "|" + changes;
    }

    private static bool SameMap(Dictionary<string, string> left, Dictionary<string, string> right)
    {
        if (left.Count != right.Count)
        {
            return false;
        }
        foreach (KeyValuePair<string, string> pair in left)
        {
            if (!right.TryGetValue(pair.Key, out string? value) || value != pair.Value)
            {
                return false;
            }
        }
        return true;
    }

    private static bool SameSet(IEnumerable<string> left, IEnumerable<string> right)
    {
        HashSet<string> a = new(left);
        HashSet<string> b = new(right);
        return a.SetEquals(b);
    }
}
