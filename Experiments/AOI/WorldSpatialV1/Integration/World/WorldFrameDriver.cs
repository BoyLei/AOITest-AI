using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using WorldSpatial.V1.Contracts;
using WorldSpatial.V1.Deadline;
using WorldSpatial.V1.Geometry;
using WorldSpatial.V1.Integration.Deadline;
using WorldSpatial.V1.Integration.PublicFacade;
using WorldSpatial.V1.Membership.LayerRouter;
using WorldSpatial.V1.Ports;
using WorldSpatial.V1.Precision;
using WorldSpatial.V1.StaticIndex;

namespace WorldSpatial.V1.Integration.World;

/// <summary>
/// A21 真实整帧驱动器：以 A24 PublicAoiWorld 为唯一正式世界入口，按固定 campaign 先执行脚本操作暂存(stage)公开写入、再由显式 Tick 提交推进，
/// 逐帧捕获已发布实体/G/桶成员、观察者区带与独立批读、净回调副本、A16 精判、静态索引、诊断计数与可复算摘要。
/// 不复制世界、不替换真实 FishMMO provider、不绕过公开桶；额外公开只读探针用于三席独立真值对照。
/// </summary>
public sealed class WorldFrameDriver : IDisposable
{
    private readonly WorldCampaignSpec spec;
    private readonly PublicAoiWorld world;
    private readonly Dictionary<string, EntityHandle> entityHandles = new(StringComparer.Ordinal);
    private readonly Dictionary<EntityHandle, string> entityKeys = new();
    private readonly Dictionary<string, ObserverHandle> observerHandles = new(StringComparer.Ordinal);
    private readonly Dictionary<ObserverHandle, string> observerKeys = new();
    private readonly List<WorldFrameReadout> frames = new();
    private readonly List<WorldCallbackRecord> callbacks = new();
    private readonly List<PendingCallback> pendingFrameCallbacks = new();
    private List<WorldCallbackRecord> frameCallbacks = new();
    private int currentFrameIndex;
    private long currentFrameTick;
    private bool ran;
    private bool disposed;

    private WorldFrameDriver(WorldCampaignSpec spec, DeadlineProviderKind provider, WorldSession owner)
    {
        if (provider != DeadlineProviderKind.FishMMO)
        {
            throw new ArgumentOutOfRangeException(nameof(provider));
        }

        this.spec = spec;
        world = new PublicAoiWorld(owner, provider, spec.Options, spec.StaticMaxBucketCells);
        world.Changed += OnChanged;
    }

    /// <summary>创建指定固定 campaign 与真实 provider 的驱动；owner 为空时使用 campaign 固定世界会话。</summary>
    public static WorldFrameDriver Create(string campaignId, DeadlineProviderKind provider, WorldSession? owner = null)
    {
        WorldCampaignSpec spec = WorldCampaignCatalog.Resolve(campaignId);
        return new WorldFrameDriver(spec, provider, owner ?? spec.Owner);
    }

    /// <summary>唯一真实公开世界入口；只读探针可直接在其上查询公开 API。</summary>
    public PublicAoiWorld World => world;

    /// <summary>当前 campaign 标识。</summary>
    public string CampaignId => spec.Id;

    /// <summary>当前 campaign 规范文本哈希。</summary>
    public string CampaignHash => WorldCanon.Sha256(spec.CanonicalText());

    /// <summary>固定静态夹具集合哈希。</summary>
    public string FixtureHash => WorldFixtures.Hash();

    /// <summary>已执行帧的只读摘要列表；Run 之前为空。</summary>
    public IReadOnlyList<WorldFrameReadout> Frames => frames;

    /// <summary>全部已交付回调独立副本。</summary>
    public IReadOnlyList<WorldCallbackRecord> Callbacks => callbacks;

    /// <summary>全部帧摘要串联哈希；Run 后有效。</summary>
    public string FramesHash { get; private set; } = "";

    /// <summary>campaign/夹具/帧协议清单 JSON；供三席绑定同版同输入。</summary>
    public string ManifestJson()
    {
        StringBuilder builder = new();
        builder.Append("{\"schema\":");
        WorldCanon.AppendQuoted(builder, WorldCampaignCatalog.SchemaVersion);
        builder.Append(",\"campaign\":");
        WorldCanon.AppendQuoted(builder, spec.Id);
        builder.Append(",\"version\":");
        WorldCanon.AppendQuoted(builder, spec.Version);
        builder.Append(",\"description\":");
        WorldCanon.AppendQuoted(builder, spec.Description);
        builder.Append(",\"campaignHash\":");
        WorldCanon.AppendQuoted(builder, CampaignHash);
        builder.Append(",\"fixtureHash\":");
        WorldCanon.AppendQuoted(builder, FixtureHash);
        builder.Append(",\"frames\":").Append(spec.Frames.Count.ToString(CultureInfo.InvariantCulture));
        builder.Append(",\"ticksPerSecond\":").Append(spec.Options.TicksPerSecond.ToString(CultureInfo.InvariantCulture));
        builder.Append(",\"providers\":[\"FishMMO\"]}");
        return builder.ToString();
    }

    /// <summary>
    /// 一次性按固定 tick 顺序执行全部帧：先校验整个固定脚本的操作均合法，随后每帧按脚本顺序调用公开写/观察入口暂存(stage)写入，
    /// 再由真实 Tick(t) 统一提交推进并采集只读探针；重复调用返回同一结果，不重复推进世界，非法操作在任何写入前明确拒绝。
    /// </summary>
    public IReadOnlyList<WorldFrameReadout> Run()
    {
        ThrowIfDisposed();
        if (ran)
        {
            return frames;
        }

        ValidateScriptOperations();
        ran = true;
        long previousTick = long.MinValue;
        for (int f = 0; f < spec.Frames.Count; f++)
        {
            WorldFrame frame = spec.Frames[f];
            if (previousTick != long.MinValue && frame.Tick < previousTick)
            {
                throw new InvalidOperationException("campaign frames must be nondecreasing ticks");
            }

            previousTick = frame.Tick;
            currentFrameIndex = f;
            currentFrameTick = frame.Tick;
            frameCallbacks = new List<WorldCallbackRecord>();
            pendingFrameCallbacks.Clear();
            long versionBefore = world.PublishedVersion;
            List<WorldOpReadout> opReadouts = new();
            for (int i = 0; i < frame.Operations.Count; i++)
            {
                opReadouts.Add(Execute(frame.Operations[i], i));
            }
            TickStatus tickStatus = world.Tick(frame.Tick);

            WorldFrameReadout readout = CaptureFrame(frame, tickStatus, versionBefore, opReadouts);
            readout.Digest = WorldCanon.Sha256(SerializeFrame(readout, false));
            frames.Add(readout);
            callbacks.AddRange(frameCallbacks);
        }

        StringBuilder hashBuilder = new();
        for (int i = 0; i < frames.Count; i++)
        {
            hashBuilder.Append(i.ToString(CultureInfo.InvariantCulture)).Append(':')
                .Append(frames[i].Tick.ToString(CultureInfo.InvariantCulture)).Append(':')
                .Append(frames[i].Digest).Append('\n');
        }

        FramesHash = WorldCanon.Sha256(hashBuilder.ToString());
        return frames;
    }

    private void ValidateScriptOperations()
    {
        for (int f = 0; f < spec.Frames.Count; f++)
        {
            List<WorldOperation> operations = spec.Frames[f].Operations;
            for (int i = 0; i < operations.Count; i++)
            {
                if (!Enum.IsDefined(operations[i].Kind))
                {
                    throw new ArgumentOutOfRangeException(nameof(WorldOperation.Kind), operations[i].Kind, "unsupported world operation kind");
                }
            }
        }
    }

    private WorldOpReadout Execute(WorldOperation op, int index)
    {
        string kind = op.Kind.ToString();
        string target = op.EntityKey.Length > 0 ? op.EntityKey : (op.ObserverKey.Length > 0 ? op.ObserverKey : op.PackageId);
        string status = "";
        string route = "";
        int membershipChanges = 0;
        long versionAfter = world.PublishedVersion;

        switch (op.Kind)
        {
            case WorldOpKind.Create:
            {
                EntityHandle created = world.Create(op.BusinessId, op.Position, op.Shape);
                if (created != default)
                {
                    entityHandles[op.EntityKey] = created;
                    entityKeys[created] = op.EntityKey;
                    status = "Created";
                }
                else
                {
                    status = "Rejected";
                }

                break;
            }
            case WorldOpKind.Remove:
            {
                status = world.Remove(ResolveEntity(op.EntityKey)).ToString();
                break;
            }
            case WorldOpKind.SetPosition:
            {
                status = world.SetPosition(ResolveEntity(op.EntityKey), op.Position).ToString();
                break;
            }
            case WorldOpKind.SetMotion:
            {
                status = world.SetMotion(ResolveEntity(op.EntityKey), op.Plan).ToString();
                break;
            }
            case WorldOpKind.SetOrientation:
            {
                status = world.SetOrientation(ResolveEntity(op.EntityKey), op.Orientation).ToString();
                break;
            }
            case WorldOpKind.SetShape:
            {
                status = world.SetShape(ResolveEntity(op.EntityKey), op.Shape).ToString();
                break;
            }
            case WorldOpKind.InvalidateMotion:
            {
                status = world.InvalidateMotion(ResolveEntity(op.EntityKey)).ToString();
                break;
            }
            case WorldOpKind.RegisterObserver:
            {
                ObserverHandle observer = world.RegisterObserver(op.View);
                if (observer != default)
                {
                    observerHandles[op.ObserverKey] = observer;
                    observerKeys[observer] = op.ObserverKey;
                    status = "Registered";
                }
                else
                {
                    status = "Rejected";
                }

                break;
            }
            case WorldOpKind.UpdateObserver:
            {
                status = world.UpdateObserver(ResolveObserver(op.ObserverKey), op.View).ToString();
                break;
            }
            case WorldOpKind.RemoveObserver:
            {
                status = world.RemoveObserver(ResolveObserver(op.ObserverKey)).ToString();
                break;
            }
            case WorldOpKind.ImportStatic:
            {
                status = world.ImportStatic(WorldFixtures.Resolve(op.PackageId)).ToString();
                break;
            }
            case WorldOpKind.UnloadStatic:
            {
                status = world.UnloadStatic(op.SceneId).ToString();
                break;
            }
            case WorldOpKind.UpdateLayerCoverage:
            {
                LayerDecision decision = world.UpdateLayerCoverage(ResolveEntity(op.EntityKey), op.Cells);
                status = decision.Status.ToString();
                route = decision.Route.ToString();
                break;
            }
            case WorldOpKind.StageSetPosition:
            {
                status = world.StageSetPosition(ResolveEntity(op.EntityKey), op.Position).ToString();
                break;
            }
            case WorldOpKind.StageSetMotion:
            {
                status = world.StageSetMotion(ResolveEntity(op.EntityKey), op.Plan).ToString();
                break;
            }
            case WorldOpKind.StageRemove:
            {
                status = world.StageRemove(ResolveEntity(op.EntityKey)).ToString();
                break;
            }
            case WorldOpKind.StageLayerCoverage:
            {
                status = world.StageLayerCoverage(ResolveEntity(op.EntityKey), op.Cells).ToString();
                break;
            }
            case WorldOpKind.StageObserverUpdate:
            {
                status = world.StageObserverUpdate(ResolveObserver(op.ObserverKey), op.View).ToString();
                break;
            }
            case WorldOpKind.CommitPending:
            {
                HostBatchCommitResult result = world.CommitPending();
                status = result.Status.ToString();
                membershipChanges = result.MembershipChanges;
                break;
            }
            case WorldOpKind.AbortPending:
            {
                world.AbortPending();
                status = "Aborted";
                break;
            }
            default:
            {
                throw new ArgumentOutOfRangeException(nameof(op.Kind), op.Kind, "unsupported world operation kind");
            }
        }

        versionAfter = world.PublishedVersion;
        return new WorldOpReadout(index, kind, target, status, route, membershipChanges, versionAfter);
    }

    private EntityHandle ResolveEntity(string key)
    {
        return entityHandles.TryGetValue(key, out EntityHandle handle) ? handle : default;
    }

    private ObserverHandle ResolveObserver(string key)
    {
        return observerHandles.TryGetValue(key, out ObserverHandle handle) ? handle : default;
    }

    private void OnChanged(ObserverHandle observer, long version, ReadOnlySpan<ZoneChange> changes)
    {
        PendingCallback pending = new PendingCallback { Observer = observer, Version = version };
        for (int i = 0; i < changes.Length; i++)
        {
            pending.Changes.Add(changes[i]);
        }

        pendingFrameCallbacks.Add(pending);
    }

    private void ConvertPendingCallbacks()
    {
        for (int i = 0; i < pendingFrameCallbacks.Count; i++)
        {
            PendingCallback pending = pendingFrameCallbacks[i];
            string observerKey = observerKeys.TryGetValue(pending.Observer, out string? mappedObserver) ? mappedObserver! : "unknown-observer";
            List<WorldZoneChangeReadout> list = new();
            for (int c = 0; c < pending.Changes.Count; c++)
            {
                ZoneChange change = pending.Changes[c];
                string entityKey = entityKeys.TryGetValue(change.Entity, out string? mappedEntity)
                    ? mappedEntity!
                    : "unknown-entity:" + change.Entity.Slot.ToString(CultureInfo.InvariantCulture) + ":" + change.Entity.Generation.ToString(CultureInfo.InvariantCulture);
                list.Add(new WorldZoneChangeReadout(entityKey, change.Old.ToString(), change.New.ToString()));
            }

            list.Sort((left, right) =>
            {
                int byEntity = string.CompareOrdinal(left.Entity, right.Entity);
                if (byEntity != 0)
                {
                    return byEntity;
                }
                int byOld = string.CompareOrdinal(left.OldZone, right.OldZone);
                return byOld != 0 ? byOld : string.CompareOrdinal(left.NewZone, right.NewZone);
            });
            frameCallbacks.Add(new WorldCallbackRecord(currentFrameTick, currentFrameIndex, observerKey, pending.Version, list.ToArray()));
        }
    }

    /// <summary>回调触发时的原始净变化暂存，帧末统一映射逻辑键后转为独立副本记录。</summary>
    private sealed class PendingCallback
    {
        public ObserverHandle Observer { get; init; }

        public long Version { get; init; }

        public List<ZoneChange> Changes { get; } = new();
    }

    private WorldFrameReadout CaptureFrame(WorldFrame frame, TickStatus tickStatus, long versionBefore, List<WorldOpReadout> opReadouts)
    {
        ConvertPendingCallbacks();
        WorldEntityReadout[] entities = BuildEntities();
        WorldObserverReadout[] observers = BuildObservers();
        WorldBucketReadout[] buckets = BuildBuckets(frame);
        WorldStaticReadout staticState = BuildStatic();
        WorldPrecisionReadout[] precision = BuildPrecision(frame);
        WorldDiagnosticsReadout diagnostics = BuildDiagnostics();
        WorldFrameReadout readout = new(
            currentFrameIndex,
            frame.Tick,
            frame.Kind,
            frame.Note,
            tickStatus.ToString(),
            versionBefore,
            world.PublishedVersion,
            opReadouts.ToArray(),
            entities,
            observers,
            buckets,
            staticState,
            precision,
            frameCallbacks.ToArray(),
            diagnostics,
            "");
        return readout;
    }

    private WorldEntityReadout[] BuildEntities()
    {
        List<string> keys = new(entityHandles.Keys);
        keys.Sort(StringComparer.Ordinal);
        WorldEntityReadout[] result = new WorldEntityReadout[keys.Count];
        for (int i = 0; i < keys.Count; i++)
        {
            string key = keys[i];
            EntityHandle handle = entityHandles[key];
            if (!world.TryGetPublishedEntity(handle, out HostEntitySnapshot snapshot))
            {
                result[i] = new WorldEntityReadout(key, false);
                continue;
            }

            DynamicRoute route = world.TryGetDynamicRoute(handle, out DynamicRoute current) ? current : DynamicRoute.None;
            bool hasAppointment = world.TryGetAppointment(handle, out WorldSpatial.V1.Deadline.EntityDue.EntityAppointment appointment);
            result[i] = new WorldEntityReadout(
                key,
                true,
                snapshot,
                route,
                hasAppointment,
                appointment.MotionRevision,
                appointment.AppointmentRevision,
                appointment.DueTick);
        }

        return result;
    }

    private WorldObserverReadout[] BuildObservers()
    {
        List<string> observerKeyList = new(observerHandles.Keys);
        observerKeyList.Sort(StringComparer.Ordinal);
        List<string> entityKeyList = new(entityHandles.Keys);
        entityKeyList.Sort(StringComparer.Ordinal);
        WorldObserverReadout[] result = new WorldObserverReadout[observerKeyList.Count];
        for (int o = 0; o < observerKeyList.Count; o++)
        {
            string observerKey = observerKeyList[o];
            ObserverHandle observer = observerHandles[observerKey];
            ReadCount validity = world.GetVisible(observer, Span<EntityHandle>.Empty);
            bool valid = validity.Status != ReadStatus.InvalidObserver;
            List<string> zones = new();
            List<string> reduced = new();
            for (int e = 0; e < entityKeyList.Count; e++)
            {
                string entityKey = entityKeyList[e];
                EntityHandle entity = entityHandles[entityKey];
                zones.Add(entityKey + "=" + world.GetState(observer, entity));
                string reducedZone = world.TryGetObserverZone(observer, entity, out Zone zone) ? zone.ToString() : "Failed";
                reduced.Add(entityKey + "=" + reducedZone);
            }

            string[] visible = ReadObserverMembers(observer, false);
            string[] preload = ReadObserverMembers(observer, true);
            result[o] = new WorldObserverReadout(observerKey, valid, zones.ToArray(), reduced.ToArray(), visible, preload);
        }

        return result;
    }

    private string[] ReadObserverMembers(ObserverHandle observer, bool preloadOnly)
    {
        ReadCount first = preloadOnly
            ? world.GetPreload(observer, Span<EntityHandle>.Empty)
            : world.GetVisible(observer, Span<EntityHandle>.Empty);
        if (first.Status == ReadStatus.InvalidObserver || first.Required == 0)
        {
            return Array.Empty<string>();
        }

        EntityHandle[] buffer = new EntityHandle[first.Required];
        ReadCount read = preloadOnly ? world.GetPreload(observer, buffer) : world.GetVisible(observer, buffer);
        if (read.Status != ReadStatus.Complete)
        {
            return new[] { "read-error:" + read.Status };
        }

        List<string> keys = new();
        for (int i = 0; i < read.Written; i++)
        {
            keys.Add(entityKeys.TryGetValue(buffer[i], out string? mapped) ? mapped! : "unknown");
        }

        keys.Sort(StringComparer.Ordinal);
        return keys.ToArray();
    }
    private WorldBucketReadout[] BuildBuckets(WorldFrame frame)
    {
        HashSet<CellKey> set = new();
        for (int i = 0; i < spec.ProbeCells.Count; i++)
        {
            set.Add(spec.ProbeCells[i]);
        }

        for (int i = 0; i < frame.BucketProbes.Count; i++)
        {
            set.Add(frame.BucketProbes[i]);
        }

        foreach (EntityHandle handle in entityHandles.Values)
        {
            if (world.TryGetPublishedEntity(handle, out HostEntitySnapshot snapshot))
            {
                for (int i = 0; i < snapshot.RegisteredCells.Length; i++)
                {
                    set.Add(snapshot.RegisteredCells[i]);
                }
            }
        }

        List<CellKey> cells = new(set);
        cells.Sort((left, right) =>
        {
            int byLayer = left.Layer.CompareTo(right.Layer);
            if (byLayer != 0)
            {
                return byLayer;
            }
            int byX = left.X.CompareTo(right.X);
            return byX != 0 ? byX : left.Z.CompareTo(right.Z);
        });
        WorldBucketReadout[] result = new WorldBucketReadout[cells.Count];
        for (int i = 0; i < cells.Count; i++)
        {
            result[i] = new WorldBucketReadout(WorldCanon.CellKey(cells[i]), ReadBucketMembers(cells[i]));
        }

        return result;
    }

    private string[] ReadBucketMembers(CellKey cell)
    {
        int capacity = 32;
        while (true)
        {
            EntityHandle[] buffer = new EntityHandle[capacity];
            ReadCount read = world.ReadPublishedCell(cell, buffer);
            if (read.Status == ReadStatus.InsufficientCapacity && read.Required > capacity)
            {
                capacity = read.Required;
                continue;
            }

            if (read.Status != ReadStatus.Complete)
            {
                return new[] { "read-error:" + read.Status };
            }

            List<string> members = new();
            for (int i = 0; i < read.Written; i++)
            {
                members.Add(entityKeys.TryGetValue(buffer[i], out string? mapped) ? mapped! : "unknown");
            }

            members.Sort(StringComparer.Ordinal);
            return members.ToArray();
        }
    }

    private static string StaticKeyText(StaticKey key)
    {
        return "s" + key.SceneId.ToString(CultureInfo.InvariantCulture) + ":l" + key.LocalId.ToString(CultureInfo.InvariantCulture) +
            ":e" + key.SceneEpoch.ToString(CultureInfo.InvariantCulture);
    }
    private WorldStaticReadout BuildStatic()
    {
        List<string> queries = new();
        for (int i = 0; i < spec.StaticQueryProbes.Count; i++)
        {
            BakedCell cell = spec.StaticQueryProbes[i];
            HashSet<StaticKey> found = new();
            world.QueryStaticCells(new[] { cell }, found);
            List<string> keys = new();
            foreach (StaticKey key in found)
            {
                keys.Add(StaticKeyText(key));
            }

            keys.Sort(StringComparer.Ordinal);
            queries.Add(WorldCanon.Cell(cell) + "=>" + string.Join(",", keys));
        }

        List<string> identities = new();
        for (int i = 0; i < spec.StaticIdentityProbes.Count; i++)
        {
            (long sceneId, long localId) = spec.StaticIdentityProbes[i];
            string prefix = sceneId.ToString(CultureInfo.InvariantCulture) + ":" + localId.ToString(CultureInfo.InvariantCulture);
            if (!world.TryGetStatic(sceneId, localId, out StaticKey key))
            {
                identities.Add(prefix + "=>absent");
                continue;
            }

            if (!world.TryGetStatic(key, out StaticObjectView view))
            {
                identities.Add(prefix + "=>key-only:" + StaticKeyText(key));
                continue;
            }

            List<string> cells = new();
            ReadOnlySpan<BakedCell> baked = view.Cells;
            for (int c = 0; c < baked.Length; c++)
            {
                cells.Add(WorldCanon.Cell(baked[c]));
            }

            cells.Sort(StringComparer.Ordinal);
            identities.Add(prefix + "=>" + StaticKeyText(key) + "|cells=" + string.Join(";", cells) +
                "|large=" + WorldCanon.Bool(view.IsLarge) + "|verts=" + view.OriginalVertices.Length.ToString(CultureInfo.InvariantCulture) +
                "|tris=" + view.OriginalTriangles.Length.ToString(CultureInfo.InvariantCulture));
        }

        return new WorldStaticReadout(
            world.StaticSceneCount,
            world.StaticEntityCount,
            world.StaticVersion,
            queries.ToArray(),
            identities.ToArray());
    }
    private WorldPrecisionReadout[] BuildPrecision(WorldFrame frame)
    {
        WorldPrecisionReadout[] result = new WorldPrecisionReadout[frame.PrecisionProbes.Count];
        for (int i = 0; i < frame.PrecisionProbes.Count; i++)
        {
            WorldPrecisionProbe probe = frame.PrecisionProbes[i];
            if (!observerHandles.TryGetValue(probe.ObserverKey, out ObserverHandle observer) ||
                !entityHandles.TryGetValue(probe.EntityKey, out EntityHandle entity))
            {
                result[i] = new WorldPrecisionReadout(probe.ObserverKey, probe.EntityKey, false, "None", 0, false, Array.Empty<string>(), false, "None", "None", false, false);
                continue;
            }

            if (!world.TryBuildPrecisionCoverage(entity, probe.CoverageProved, out PrecisionCoverage coverage))
            {
                result[i] = new WorldPrecisionReadout(probe.ObserverKey, probe.EntityKey, false, "None", 0, false, Array.Empty<string>(), false, "None", "None", false, false);
                continue;
            }

            List<string> cells = new();
            ReadOnlySpan<CellKey> coverageCells = coverage.Cells;
            for (int c = 0; c < coverageCells.Length; c++)
            {
                cells.Add(WorldCanon.CellKey(coverageCells[c]));
            }

            cells.Sort(StringComparer.Ordinal);
            BoxPrecisionView view = new(probe.ViewVersion, probe.Bounds, probe.HeightUnbounded);
            bool evaluated = world.TryEvaluatePrecision(observer, entity, view, probe.CoverageProved, out PrecisionResult evaluation);
            result[i] = new WorldPrecisionReadout(
                probe.ObserverKey,
                probe.EntityKey,
                true,
                coverage.Layer.ToString(),
                coverage.RegistrationVersion,
                coverage.IsComplete,
                cells.ToArray(),
                evaluated,
                evaluated ? evaluation.Verdict.ToString() : "None",
                evaluated ? evaluation.Decision.ToString() : "None",
                evaluated && evaluation.FromCache,
                evaluated && evaluation.BodyBuilt);
        }

        return result;
    }
    private WorldDiagnosticsReadout BuildDiagnostics()
    {
        PublicFacadeDiagnostics diag = world.Diagnostics;
        return new WorldDiagnosticsReadout(
            world.PublishedVersion,
            world.LayerRouterVersion,
            world.LayerCoverageApplyCount,
            world.LargeObserverDiffCount,
            world.BoundaryPredictionCount,
            world.PoseOnlySampleCount,
            world.IssuedCertificateCount,
            world.RecheckCount,
            world.RebuildCount,
            world.ExpansionCount,
            world.TruncationCount,
            world.RejectedDue,
            world.ProcessedDueCount,
            world.RegistrationScalarCount,
            world.BodyBuildCount,
            world.PrecisionEvaluationCount,
            world.PrecisionBodyBuildCount,
            world.PrecisionBodyDirtyWriteCount,
            world.ObserverSyncFailures,
            world.PublishFailures,
            world.StaticVersion,
            world.StaticSceneCount,
            world.StaticEntityCount,
            world.ObserverCount,
            diag.SubscriptionCellReads,
            diag.CallbackBatchCount,
            diag.CallbackChangeCount,
            diag.ActiveCallbackLeaseCount,
            diag.QueuedWriteCount,
            world.PendingStagedCount,
            world.ProviderKind.ToString(),
            world.ProviderId,
            world.NowTick);
    }
    internal static string SerializeFrame(WorldFrameReadout frame, bool includeDigest)
    {
        StringBuilder b = new();
        b.Append("{\"index\":").Append(frame.Index.ToString(CultureInfo.InvariantCulture));
        b.Append(",\"tick\":").Append(frame.Tick.ToString(CultureInfo.InvariantCulture));
        b.Append(",\"kind\":"); WorldCanon.AppendQuoted(b, frame.Kind);
        b.Append(",\"note\":"); WorldCanon.AppendQuoted(b, frame.Note);
        b.Append(",\"tickStatus\":"); WorldCanon.AppendQuoted(b, frame.TickStatus);
        b.Append(",\"versionBefore\":").Append(frame.VersionBefore.ToString(CultureInfo.InvariantCulture));
        b.Append(",\"versionAfter\":").Append(frame.VersionAfter.ToString(CultureInfo.InvariantCulture));
        b.Append(",\"ops\":[");
        for (int i = 0; i < frame.Operations.Length; i++)
        {
            WorldOpReadout op = frame.Operations[i];
            if (i > 0)
            {
                b.Append(',');
            }
            b.Append("{\"index\":").Append(op.Index.ToString(CultureInfo.InvariantCulture));
            b.Append(",\"kind\":"); WorldCanon.AppendQuoted(b, op.Kind);
            b.Append(",\"target\":"); WorldCanon.AppendQuoted(b, op.Target);
            b.Append(",\"status\":"); WorldCanon.AppendQuoted(b, op.Status);
            b.Append(",\"route\":"); WorldCanon.AppendQuoted(b, op.Route);
            b.Append(",\"membershipChanges\":").Append(op.MembershipChanges.ToString(CultureInfo.InvariantCulture));
            b.Append(",\"versionAfter\":").Append(op.VersionAfter.ToString(CultureInfo.InvariantCulture)).Append('}');
        }

        b.Append("],\"entities\":[");
        for (int i = 0; i < frame.Entities.Length; i++)
        {
            WorldEntityReadout e = frame.Entities[i];
            if (i > 0)
            {
                b.Append(',');
            }
            b.Append("{\"key\":"); WorldCanon.AppendQuoted(b, e.Key);
            b.Append(",\"present\":").Append(WorldCanon.Bool(e.Present));
            b.Append(",\"pos\":"); WorldCanon.AppendQuoted(b, WorldCanon.Pos(new Position(e.X, e.Y, e.Z)));
            b.Append(",\"orientation\":"); WorldCanon.AppendQuoted(b, WorldCanon.Rot(e.Orientation));
            b.Append(",\"shape\":"); WorldCanon.AppendQuoted(b, WorldCanon.Shape(e.Shape));
            b.Append(",\"poseVersion\":").Append(e.PoseVersion.ToString(CultureInfo.InvariantCulture));
            b.Append(",\"shapeVersion\":").Append(e.ShapeVersion.ToString(CultureInfo.InvariantCulture));
            b.Append(",\"hasPlan\":").Append(WorldCanon.Bool(e.HasPlan));
            b.Append(",\"plan\":"); WorldCanon.AppendQuoted(b, WorldCanon.Plan(e.Plan));
            b.Append(",\"registeredCells\":"); AppendStringArray(b, e.RegisteredCells);
            b.Append(",\"route\":"); WorldCanon.AppendQuoted(b, e.Route);
            b.Append(",\"hasAppointment\":").Append(WorldCanon.Bool(e.HasAppointment));
            b.Append(",\"appointment\":");
            WorldCanon.AppendQuoted(b, e.AppointmentMotionRevision.ToString(CultureInfo.InvariantCulture) + "|" +
                e.AppointmentRevision.ToString(CultureInfo.InvariantCulture) + "|" + e.AppointmentDueTick.ToString(CultureInfo.InvariantCulture));
            b.Append(",\"hasCertificate\":").Append(WorldCanon.Bool(e.HasCertificate));
            b.Append(",\"certificate\":");
            WorldCanon.AppendQuoted(b, e.Certificate.IssuedTick.ToString(CultureInfo.InvariantCulture) + "|" +
                e.Certificate.ExpiresTick.ToString(CultureInfo.InvariantCulture) + "|" + e.Certificate.EffectiveHorizonTicks.ToString(CultureInfo.InvariantCulture) + "|" +
                e.Certificate.Plan.Revision.ToString(CultureInfo.InvariantCulture) + "|" + e.Certificate.ReservationRevision.ToString(CultureInfo.InvariantCulture));
            b.Append(",\"fatBounds\":"); WorldCanon.AppendQuoted(b, WorldCanon.Bounds(e.FatBounds));
            b.Append(",\"tightBounds\":"); WorldCanon.AppendQuoted(b, WorldCanon.Bounds(e.TightBounds));
            b.Append('}');
        }

        b.Append("]");

        b.Append(",\"observers\":[");
        for (int i = 0; i < frame.Observers.Length; i++)
        {
            WorldObserverReadout o = frame.Observers[i];
            if (i > 0)
            {
                b.Append(',');
            }
            b.Append("{\"key\":"); WorldCanon.AppendQuoted(b, o.Key);
            b.Append(",\"valid\":").Append(WorldCanon.Bool(o.Valid));
            b.Append(",\"zones\":"); AppendStringArray(b, o.Zones);
            b.Append(",\"reducedZones\":"); AppendStringArray(b, o.ReducedZones);
            b.Append(",\"visible\":"); AppendStringArray(b, o.Visible);
            b.Append(",\"preload\":"); AppendStringArray(b, o.Preload);
            b.Append('}');
        }

        b.Append("],\"buckets\":[");
        for (int i = 0; i < frame.Buckets.Length; i++)
        {
            WorldBucketReadout bucket = frame.Buckets[i];
            if (i > 0)
            {
                b.Append(',');
            }
            b.Append("{\"cell\":"); WorldCanon.AppendQuoted(b, bucket.Cell);
            b.Append(",\"members\":"); AppendStringArray(b, bucket.Members);
            b.Append('}');
        }

        b.Append("],\"static\":{\"scenes\":").Append(frame.StaticState.Scenes.ToString(CultureInfo.InvariantCulture));
        b.Append(",\"entities\":").Append(frame.StaticState.Entities.ToString(CultureInfo.InvariantCulture));
        b.Append(",\"version\":").Append(frame.StaticState.Version.ToString(CultureInfo.InvariantCulture));
        b.Append(",\"queries\":"); AppendStringArray(b, frame.StaticState.Queries);
        b.Append(",\"identities\":"); AppendStringArray(b, frame.StaticState.Identities);
        b.Append("},\"precision\":[");
        for (int i = 0; i < frame.Precision.Length; i++)
        {
            WorldPrecisionReadout pr = frame.Precision[i];
            if (i > 0)
            {
                b.Append(',');
            }
            b.Append("{\"observer\":"); WorldCanon.AppendQuoted(b, pr.ObserverKey);
            b.Append(",\"entity\":"); WorldCanon.AppendQuoted(b, pr.EntityKey);
            b.Append(",\"built\":").Append(WorldCanon.Bool(pr.Built));
            b.Append(",\"layer\":"); WorldCanon.AppendQuoted(b, pr.Layer);
            b.Append(",\"registrationVersion\":").Append(pr.RegistrationVersion.ToString(CultureInfo.InvariantCulture));
            b.Append(",\"isComplete\":").Append(WorldCanon.Bool(pr.IsComplete));
            b.Append(",\"coverageCells\":"); AppendStringArray(b, pr.CoverageCells);
            b.Append(",\"evaluated\":").Append(WorldCanon.Bool(pr.Evaluated));
            b.Append(",\"verdict\":"); WorldCanon.AppendQuoted(b, pr.Verdict);
            b.Append(",\"decision\":"); WorldCanon.AppendQuoted(b, pr.Decision);
            b.Append(",\"fromCache\":").Append(WorldCanon.Bool(pr.FromCache));
            b.Append(",\"bodyBuilt\":").Append(WorldCanon.Bool(pr.BodyBuilt));
            b.Append('}');
        }

        b.Append("],\"callbacks\":[");

        for (int i = 0; i < frame.Callbacks.Length; i++)
        {
            WorldCallbackRecord record = frame.Callbacks[i];
            if (i > 0)
            {
                b.Append(',');
            }
            b.Append("{\"observer\":"); WorldCanon.AppendQuoted(b, record.ObserverKey);
            b.Append(",\"version\":").Append(record.Version.ToString(CultureInfo.InvariantCulture));
            b.Append(",\"changes\":[");
            for (int c = 0; c < record.Changes.Length; c++)
            {
                if (c > 0)
                {
                    b.Append(',');
                }
                WorldZoneChangeReadout change = record.Changes[c];
                b.Append("{\"entity\":"); WorldCanon.AppendQuoted(b, change.Entity);
                b.Append(",\"old\":"); WorldCanon.AppendQuoted(b, change.OldZone);
                b.Append(",\"new\":"); WorldCanon.AppendQuoted(b, change.NewZone);
                b.Append('}');
            }

            b.Append("]}");
        }

        WorldDiagnosticsReadout d = frame.Diagnostics;
        b.Append("],\"diagnostics\":{");
        b.Append("\"publishedVersion\":").Append(d.PublishedVersion.ToString(CultureInfo.InvariantCulture));
        b.Append(",\"layerRouterVersion\":").Append(d.LayerRouterVersion.ToString(CultureInfo.InvariantCulture));
        b.Append(",\"layerCoverageApplyCount\":").Append(d.LayerCoverageApplyCount.ToString(CultureInfo.InvariantCulture));
        b.Append(",\"largeObserverDiffCount\":").Append(d.LargeObserverDiffCount.ToString(CultureInfo.InvariantCulture));
        b.Append(",\"boundaryPredictionCount\":").Append(d.BoundaryPredictionCount.ToString(CultureInfo.InvariantCulture));
        b.Append(",\"poseOnlySampleCount\":").Append(d.PoseOnlySampleCount.ToString(CultureInfo.InvariantCulture));
        b.Append(",\"issuedCertificateCount\":").Append(d.IssuedCertificateCount.ToString(CultureInfo.InvariantCulture));
        b.Append(",\"recheckCount\":").Append(d.RecheckCount.ToString(CultureInfo.InvariantCulture));
        b.Append(",\"rebuildCount\":").Append(d.RebuildCount.ToString(CultureInfo.InvariantCulture));
        b.Append(",\"expansionCount\":").Append(d.ExpansionCount.ToString(CultureInfo.InvariantCulture));
        b.Append(",\"truncationCount\":").Append(d.TruncationCount.ToString(CultureInfo.InvariantCulture));
        b.Append(",\"rejectedDue\":").Append(d.RejectedDue.ToString(CultureInfo.InvariantCulture));
        b.Append(",\"processedDueCount\":").Append(d.ProcessedDueCount.ToString(CultureInfo.InvariantCulture));
        b.Append(",\"registrationScalarCount\":").Append(d.RegistrationScalarCount.ToString(CultureInfo.InvariantCulture));
        b.Append(",\"bodyBuildCount\":").Append(d.BodyBuildCount.ToString(CultureInfo.InvariantCulture));
        b.Append(",\"precisionEvaluationCount\":").Append(d.PrecisionEvaluationCount.ToString(CultureInfo.InvariantCulture));
        b.Append(",\"precisionBodyBuildCount\":").Append(d.PrecisionBodyBuildCount.ToString(CultureInfo.InvariantCulture));
        b.Append(",\"precisionBodyDirtyWriteCount\":").Append(d.PrecisionBodyDirtyWriteCount.ToString(CultureInfo.InvariantCulture));
        b.Append(",\"observerSyncFailures\":").Append(d.ObserverSyncFailures.ToString(CultureInfo.InvariantCulture));
        b.Append(",\"publishFailures\":").Append(d.PublishFailures.ToString(CultureInfo.InvariantCulture));
        b.Append(",\"staticVersion\":").Append(d.StaticVersion.ToString(CultureInfo.InvariantCulture));
        b.Append(",\"staticScenes\":").Append(d.StaticScenes.ToString(CultureInfo.InvariantCulture));
        b.Append(",\"staticEntities\":").Append(d.StaticEntities.ToString(CultureInfo.InvariantCulture));
        b.Append(",\"observerCount\":").Append(d.ObserverCount.ToString(CultureInfo.InvariantCulture));
        b.Append(",\"subscriptionCellReads\":").Append(d.SubscriptionCellReads.ToString(CultureInfo.InvariantCulture));
        b.Append(",\"callbackBatchCount\":").Append(d.CallbackBatchCount.ToString(CultureInfo.InvariantCulture));
        b.Append(",\"callbackChangeCount\":").Append(d.CallbackChangeCount.ToString(CultureInfo.InvariantCulture));
        b.Append(",\"activeCallbackLeaseCount\":").Append(d.ActiveCallbackLeaseCount.ToString(CultureInfo.InvariantCulture));
        b.Append(",\"queuedWriteCount\":").Append(d.QueuedWriteCount.ToString(CultureInfo.InvariantCulture));
        b.Append(",\"pendingStagedCount\":").Append(d.PendingStagedCount.ToString(CultureInfo.InvariantCulture));
        b.Append(",\"providerKind\":"); WorldCanon.AppendQuoted(b, d.ProviderKind);
        b.Append(",\"providerId\":"); WorldCanon.AppendQuoted(b, d.ProviderId);
        b.Append(",\"nowTick\":").Append(d.NowTick.ToString(CultureInfo.InvariantCulture));
        b.Append('}');
        if (includeDigest)
        {
            b.Append(",\"digest\":"); WorldCanon.AppendQuoted(b, frame.Digest);
        }

        b.Append('}');
        return b.ToString();
    }

    private static void AppendStringArray(StringBuilder b, string[] values)
    {
        b.Append('[');
        for (int i = 0; i < values.Length; i++)
        {
            if (i > 0)
            {
                b.Append(',');
            }
            WorldCanon.AppendQuoted(b, values[i]);
        }

        b.Append(']');
    }

    /// <summary>运行并输出确定性 NDJSON：首行共享清单，其后每帧一行规范 JSON，末行帧数与帧哈希。</summary>
    public string ToNdjson()
    {
        Run();
        StringBuilder builder = new();
        builder.Append(ManifestJson()).Append('\n');
        for (int i = 0; i < frames.Count; i++)
        {
            builder.Append(SerializeFrame(frames[i], true)).Append('\n');
        }

        builder.Append("{\"kind\":\"footer\",\"frames\":").Append(frames.Count.ToString(CultureInfo.InvariantCulture))
            .Append(",\"framesHash\":");
        WorldCanon.AppendQuoted(builder, FramesHash);
        builder.Append("}\n");
        return builder.ToString();
    }

    /// <summary>释放底层真实公开宿主与调度器；重复释放安全。</summary>
    public void Dispose()
    {
        if (disposed)
        {
            return;
        }

        disposed = true;
        world.Changed -= OnChanged;
        world.Dispose();
    }

    private void ThrowIfDisposed()
    {
        if (disposed)
        {
            throw new ObjectDisposedException(nameof(WorldFrameDriver));
        }
    }
}
