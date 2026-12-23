using System;
using System.Collections.Generic;
using WorldSpatial.V1.Contracts;
using WorldSpatial.V1.Geometry;
using WorldSpatial.V1.Integration.Deadline;
using WorldSpatial.V1.Membership.LayerRouter;
using WorldSpatial.V1.Prediction.Safety;

namespace WorldSpatial.V1.Integration.World;

/// <summary>单条脚本操作的真实公开入口返回摘要：类别、目标、状态与操作后发布版本。</summary>
public sealed class WorldOpReadout
{
    internal WorldOpReadout(int index, string kind, string target, string status, string route, int membershipChanges, long versionAfter)
    {
        Index = index;
        Kind = kind;
        Target = target;
        Status = status;
        Route = route;
        MembershipChanges = membershipChanges;
        VersionAfter = versionAfter;
    }

    public int Index { get; }

    public string Kind { get; }

    public string Target { get; }

    public string Status { get; }

    public string Route { get; }

    public int MembershipChanges { get; }

    public long VersionAfter { get; }
}

/// <summary>单实体已发布快照只读视图：真实坐标、姿态、形状、计划、G、路由、预约与证书。</summary>
public sealed class WorldEntityReadout
{
    internal WorldEntityReadout(string key, bool present, HostEntitySnapshot snapshot, DynamicRoute route, bool hasAppointment, long appointmentMotionRevision, long appointmentRevision, long appointmentDueTick)
    {
        Key = key;
        Present = present;
        X = snapshot.X;
        Y = snapshot.Y;
        Z = snapshot.Z;
        Orientation = snapshot.Orientation;
        Shape = snapshot.Shape;
        PoseVersion = snapshot.PoseVersion;
        ShapeVersion = snapshot.ShapeVersion;
        HasPlan = snapshot.HasPlan;
        Plan = snapshot.Plan;
        FatBounds = snapshot.FatBounds;
        TightBounds = snapshot.TightBounds;
        List<string> cells = new();
        for (int i = 0; i < snapshot.RegisteredCells.Length; i++)
        {
            cells.Add(WorldCanon.CellKey(snapshot.RegisteredCells[i]));
        }

        cells.Sort(StringComparer.Ordinal);
        RegisteredCells = cells.ToArray();
        HasCertificate = snapshot.HasCertificate;
        Certificate = snapshot.Certificate;
        Route = route.ToString();
        HasAppointment = hasAppointment;
        AppointmentMotionRevision = appointmentMotionRevision;
        AppointmentRevision = appointmentRevision;
        AppointmentDueTick = appointmentDueTick;
    }

    internal WorldEntityReadout(string key, bool present)
    {
        Key = key;
        Present = present;
        RegisteredCells = Array.Empty<string>();
        Route = "None";
    }

    public string Key { get; }

    public bool Present { get; }

    public double X { get; }

    public double Y { get; }

    public double Z { get; }

    public Rotation Orientation { get; }

    public ShapeConfig Shape { get; }

    public long PoseVersion { get; }

    public long ShapeVersion { get; }

    public bool HasPlan { get; }

    public MotionPlan Plan { get; }

    public WorldBounds FatBounds { get; }

    public WorldBounds TightBounds { get; }

    public string[] RegisteredCells { get; }

    public string Route { get; }

    public bool HasAppointment { get; }

    public long AppointmentMotionRevision { get; }

    public long AppointmentRevision { get; }

    public long AppointmentDueTick { get; }

    public bool HasCertificate { get; }

    public SafetyCertificate Certificate { get; }
}
/// <summary>单观察者在当前帧末的独立区带、批量读取与归约交叉核对结果。</summary>
public sealed class WorldObserverReadout
{
    internal WorldObserverReadout(string key, bool valid, string[] zones, string[] reducedZones, string[] visible, string[] preload)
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

    public string[] Zones { get; }

    public string[] ReducedZones { get; }

    public string[] Visible { get; }

    public string[] Preload { get; }
}

/// <summary>单成员格已发布桶快照：格键与稳定逻辑实体键集合。</summary>
public sealed class WorldBucketReadout
{
    internal WorldBucketReadout(string cell, string[] members)
    {
        Cell = cell;
        Members = members;
    }

    public string Cell { get; }

    public string[] Members { get; }
}

/// <summary>单条已交付净区带变化副本，逻辑实体键与新旧区带名称。</summary>
public readonly record struct WorldZoneChangeReadout
{
    /// <summary>用逻辑实体键与新旧区带名创建净变化读取项。</summary>
    public WorldZoneChangeReadout(string entity, string oldZone, string newZone)
    {
        Entity = entity;
        OldZone = oldZone;
        NewZone = newZone;
    }

    public string Entity { get; init; }
    public string OldZone { get; init; }
    public string NewZone { get; init; }
}

/// <summary>一次外部回调交付的独立副本记录：所在帧、观察者、发布版本与净变化。</summary>
public sealed class WorldCallbackRecord
{
    internal WorldCallbackRecord(long frameTick, int frameIndex, string observerKey, long version, WorldZoneChangeReadout[] changes)
    {
        FrameTick = frameTick;
        FrameIndex = frameIndex;
        ObserverKey = observerKey;
        Version = version;
        Changes = changes;
    }

    public long FrameTick { get; }

    public int FrameIndex { get; }

    public string ObserverKey { get; }

    public long Version { get; }

    public WorldZoneChangeReadout[] Changes { get; }
}

/// <summary>静态场景查询、身份解析与当前静态视图只读摘要。</summary>
public sealed class WorldStaticReadout
{
    internal WorldStaticReadout(int scenes, int entities, long version, string[] queries, string[] identities)
    {
        Scenes = scenes;
        Entities = entities;
        Version = version;
        Queries = queries;
        Identities = identities;
    }

    public int Scenes { get; }

    public int Entities { get; }

    public long Version { get; }

    public string[] Queries { get; }

    public string[] Identities { get; }
}
/// <summary>固定精判探针结果：覆盖层标签/完整性/版本与 A16 结论，不反写粗区带。</summary>
public sealed class WorldPrecisionReadout
{
    internal WorldPrecisionReadout(string observerKey, string entityKey, bool built, string layer, long registrationVersion, bool isComplete, string[] coverageCells, bool evaluated, string verdict, string decision, bool fromCache, bool bodyBuilt)
    {
        ObserverKey = observerKey;
        EntityKey = entityKey;
        Built = built;
        Layer = layer;
        RegistrationVersion = registrationVersion;
        IsComplete = isComplete;
        CoverageCells = coverageCells;
        Evaluated = evaluated;
        Verdict = verdict;
        Decision = decision;
        FromCache = fromCache;
        BodyBuilt = bodyBuilt;
    }

    public string ObserverKey { get; }

    public string EntityKey { get; }

    public bool Built { get; }

    public string Layer { get; }

    public long RegistrationVersion { get; }

    public bool IsComplete { get; }

    public string[] CoverageCells { get; }

    public bool Evaluated { get; }

    public string Verdict { get; }

    public string Decision { get; }

    public bool FromCache { get; }

    public bool BodyBuilt { get; }
}

/// <summary>帧末真实诊断计数快照：版本、桶、A08/A09/A10/A12/A16/A18/A20 与回调状态。</summary>
public sealed class WorldDiagnosticsReadout
{
    internal WorldDiagnosticsReadout(
        long publishedVersion, long layerRouterVersion, long layerCoverageApplyCount, long largeObserverDiffCount,
        long boundaryPredictionCount, long poseOnlySampleCount, long issuedCertificateCount, long recheckCount,
        long rebuildCount, long expansionCount, long truncationCount, long rejectedDue, long processedDueCount,
        long registrationScalarCount, long bodyBuildCount, long precisionEvaluationCount, long precisionBodyBuildCount,
        long precisionBodyDirtyWriteCount, long observerSyncFailures, long publishFailures, long staticVersion,
        int staticScenes, int staticEntities, int observerCount, long subscriptionCellReads,
        long callbackBatchCount, long callbackChangeCount, int activeCallbackLeaseCount, int queuedWriteCount,
        int pendingStagedCount, string providerKind, string providerId, long nowTick)
    {
        PublishedVersion = publishedVersion;
        LayerRouterVersion = layerRouterVersion;
        LayerCoverageApplyCount = layerCoverageApplyCount;
        LargeObserverDiffCount = largeObserverDiffCount;
        BoundaryPredictionCount = boundaryPredictionCount;
        PoseOnlySampleCount = poseOnlySampleCount;
        IssuedCertificateCount = issuedCertificateCount;
        RecheckCount = recheckCount;
        RebuildCount = rebuildCount;
        ExpansionCount = expansionCount;
        TruncationCount = truncationCount;
        RejectedDue = rejectedDue;
        ProcessedDueCount = processedDueCount;
        RegistrationScalarCount = registrationScalarCount;
        BodyBuildCount = bodyBuildCount;
        PrecisionEvaluationCount = precisionEvaluationCount;
        PrecisionBodyBuildCount = precisionBodyBuildCount;
        PrecisionBodyDirtyWriteCount = precisionBodyDirtyWriteCount;
        ObserverSyncFailures = observerSyncFailures;
        PublishFailures = publishFailures;
        StaticVersion = staticVersion;
        StaticScenes = staticScenes;
        StaticEntities = staticEntities;
        ObserverCount = observerCount;
        SubscriptionCellReads = subscriptionCellReads;
        CallbackBatchCount = callbackBatchCount;
        CallbackChangeCount = callbackChangeCount;
        ActiveCallbackLeaseCount = activeCallbackLeaseCount;
        QueuedWriteCount = queuedWriteCount;
        PendingStagedCount = pendingStagedCount;
        ProviderKind = providerKind;
        ProviderId = providerId;
        NowTick = nowTick;
    }

    public long PublishedVersion { get; }
    public long LayerRouterVersion { get; }
    public long LayerCoverageApplyCount { get; }
    public long LargeObserverDiffCount { get; }
    public long BoundaryPredictionCount { get; }
    public long PoseOnlySampleCount { get; }
    public long IssuedCertificateCount { get; }
    public long RecheckCount { get; }
    public long RebuildCount { get; }
    public long ExpansionCount { get; }
    public long TruncationCount { get; }
    public long RejectedDue { get; }
    public long ProcessedDueCount { get; }
    public long RegistrationScalarCount { get; }
    public long BodyBuildCount { get; }
    public long PrecisionEvaluationCount { get; }
    public long PrecisionBodyBuildCount { get; }
    public long PrecisionBodyDirtyWriteCount { get; }
    public long ObserverSyncFailures { get; }
    public long PublishFailures { get; }
    public long StaticVersion { get; }
    public int StaticScenes { get; }
    public int StaticEntities { get; }
    public int ObserverCount { get; }
    public long SubscriptionCellReads { get; }
    public long CallbackBatchCount { get; }
    public long CallbackChangeCount { get; }
    public int ActiveCallbackLeaseCount { get; }
    public int QueuedWriteCount { get; }
    public int PendingStagedCount { get; }
    public string ProviderKind { get; }
    public string ProviderId { get; }
    public long NowTick { get; }
}
/// <summary>一帧完整只读摘要：显式 Tick 结果、操作返回、实体/观察者/桶/静态/精判/回调/诊断与规范摘要。</summary>
public sealed class WorldFrameReadout
{
    internal WorldFrameReadout(
        int index, long tick, string kind, string note, string tickStatus, long versionBefore, long versionAfter,
        WorldOpReadout[] operations, WorldEntityReadout[] entities, WorldObserverReadout[] observers,
        WorldBucketReadout[] buckets, WorldStaticReadout staticState, WorldPrecisionReadout[] precision,
        WorldCallbackRecord[] callbacks, WorldDiagnosticsReadout diagnostics, string digest)
    {
        Index = index;
        Tick = tick;
        Kind = kind;
        Note = note;
        TickStatus = tickStatus;
        VersionBefore = versionBefore;
        VersionAfter = versionAfter;
        Operations = operations;
        Entities = entities;
        Observers = observers;
        Buckets = buckets;
        StaticState = staticState;
        Precision = precision;
        Callbacks = callbacks;
        Diagnostics = diagnostics;
        Digest = digest;
    }

    public int Index { get; }

    public long Tick { get; }

    public string Kind { get; }

    public string Note { get; }

    public string TickStatus { get; }

    public long VersionBefore { get; }

    public long VersionAfter { get; }

    public WorldOpReadout[] Operations { get; }

    public WorldEntityReadout[] Entities { get; }

    public WorldObserverReadout[] Observers { get; }

    public WorldBucketReadout[] Buckets { get; }

    public WorldStaticReadout StaticState { get; }

    public WorldPrecisionReadout[] Precision { get; }

    public WorldCallbackRecord[] Callbacks { get; }

    public WorldDiagnosticsReadout Diagnostics { get; }

    public string Digest { get; internal set; }

    /// <summary>按逻辑键查找实体读取项；不存在返回 false。</summary>
    public bool TryGetEntity(string key, out WorldEntityReadout entity)
    {
        for (int i = 0; i < Entities.Length; i++)
        {
            if (Entities[i].Key == key)
            {
                entity = Entities[i];
                return true;
            }
        }

        entity = null!;
        return false;
    }

    /// <summary>按逻辑键查找观察者读取项；不存在返回 false。</summary>
    public bool TryGetObserver(string key, out WorldObserverReadout observer)
    {
        for (int i = 0; i < Observers.Length; i++)
        {
            if (Observers[i].Key == key)
            {
                observer = Observers[i];
                return true;
            }
        }

        observer = null!;
        return false;
    }

    /// <summary>按格键文本查找桶读取项；不存在返回 false。</summary>
    public bool TryGetBucket(string cell, out WorldBucketReadout bucket)
    {
        for (int i = 0; i < Buckets.Length; i++)
        {
            if (Buckets[i].Cell == cell)
            {
                bucket = Buckets[i];
                return true;
            }
        }

        bucket = null!;
        return false;
    }
}
