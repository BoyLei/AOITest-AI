using System;
using System.Collections.Generic;
using WorldSpatial.V1.Contracts;

namespace WorldSpatial.V1.TestHarness.Replay;

/// <summary>不可变回放输入流：固定种子、初始实体/观察者、按时刻排序的事件与每帧输入摘要。</summary>
public sealed class ReplayScript
{
    private readonly ReplayEntitySeed[] entities;
    private readonly ReplayObserverSeed[] observers;
    private readonly ReplayEvent[] events;
    private readonly int[] tickStart;
    private readonly ReplayFrameKind[] frameKinds;
    private readonly ReplayCell[][] frameFootprintProbeCells;
    private readonly string digest;

    internal ReplayScript(
        long seed,
        WorldSession owner,
        long ticksPerSecond,
        double cellSize,
        int frameCount,
        ReplayEntitySeed[] entities,
        ReplayObserverSeed[] observers,
        ReplayEvent[] events,
        long? concentratedRenewalTick,
        long? sameTickExpiryTick)
    {
        Seed = seed;
        Owner = owner;
        TicksPerSecond = ticksPerSecond;
        CellSize = cellSize;
        FrameCount = frameCount;
        this.entities = entities;
        this.observers = observers;
        this.events = events;
        tickStart = new int[frameCount + 1];
        int eventIndex = 0;
        for (int tick = 0; tick <= frameCount; tick++)
        {
            tickStart[tick] = eventIndex;
            while (eventIndex < events.Length && events[eventIndex].Tick == tick)
            {
                eventIndex++;
            }
        }

        frameKinds = new ReplayFrameKind[frameCount];
        for (int tick = 0; tick < frameCount; tick++)
        {
            frameKinds[tick] = ReplayFrameKind.Normal;
        }

        frameKinds[0] = ReplayFrameKind.First;
        if (concentratedRenewalTick.HasValue)
        {
            frameKinds[concentratedRenewalTick.Value] = ReplayFrameKind.ConcentratedRenewal;
        }

        if (sameTickExpiryTick.HasValue)
        {
            frameKinds[sameTickExpiryTick.Value] = ReplayFrameKind.SameTickExpiry;
        }

        frameFootprintProbeCells = CollectFrameFootprintProbeTimeline();
        digest = ComputeScriptDigest();
    }

    public long Seed { get; }

    public WorldSession Owner { get; }

    public long TicksPerSecond { get; }

    public double CellSize { get; }

    public int FrameCount { get; }

    public string Digest => digest;

    public ReadOnlyMemory<ReplayEntitySeed> InitialEntities => entities;

    public ReadOnlyMemory<ReplayObserverSeed> InitialObservers => observers;

    public ReadOnlyMemory<ReplayEvent> Events => events;

    /// <summary>返回指定帧的全部输入事件；只读且不复制。</summary>
    public ReadOnlySpan<ReplayEvent> EventsAt(long tick)
    {
        if (tick < 0 || tick >= FrameCount)
        {
            throw new ArgumentOutOfRangeException(nameof(tick));
        }

        int start = tickStart[tick];
        return events.AsSpan(start, tickStart[tick + 1] - start);
    }

    /// <summary>首帧、普通、集中续签或真实同刻到期的帧类别。</summary>
    public ReplayFrameKind FrameKind(long tick)
    {
        if (tick < 0 || tick >= FrameCount)
        {
            throw new ArgumentOutOfRangeException(nameof(tick));
        }

        return frameKinds[tick];
    }

    /// <summary>每帧输入指纹：仅绑定种子、初始身份/视域、帧类别、本帧事件及截至该帧的占用格 footprint 分类。</summary>
    public string FrameDigest(long tick)
    {
        if (tick < 0 || tick >= FrameCount)
        {
            throw new ArgumentOutOfRangeException(nameof(tick));
        }

        ReplayCell[] probeCells = frameFootprintProbeCells[(int)tick];
        using ReplayDigestWriter writer = new ReplayDigestWriter();
        writer.Add("WorldSpatial.A19.Replay.Frame.v1");
        WriteHeader(writer, probeCells);
        writer.Add(tick);
        writer.Add((int)FrameKind(tick));
        ReadOnlySpan<ReplayEvent> frameEvents = EventsAt(tick);
        writer.Add(frameEvents.Length);
        for (int index = 0; index < frameEvents.Length; index++)
        {
            ReplayDigestEncoding.AddEvent(writer, frameEvents[index], probeCells, CellSize);
        }

        return writer.Finish();
    }

    private void WriteHeader(ReplayDigestWriter writer, ReadOnlySpan<ReplayCell> footprintProbeCells)
    {
        writer.Add(Seed);
        writer.Add(Owner.WorldId);
        writer.Add(Owner.SessionId);
        writer.Add(TicksPerSecond);
        writer.Add(CellSize);
        writer.Add(FrameCount);
        writer.Add(entities.Length);
        for (int index = 0; index < entities.Length; index++)
        {
            ReplayEntitySeed entity = entities[index];
            writer.Add(entity.Handle);
            writer.Add(entity.BusinessId);
            writer.Add(entity.Position);
            writer.Add(entity.Shape);
        }

        writer.Add(observers.Length);
        for (int index = 0; index < observers.Length; index++)
        {
            ReplayObserverSeed observer = observers[index];
            writer.Add(observer.Handle);
            ReplayDigestEncoding.AddView(writer, observer.View, footprintProbeCells, CellSize);
        }
    }

    /// <summary>真值帧摘要按该帧以前的占用格探针绑定当前观察者 footprint，不读取未来帧信息。</summary>
    internal void AddViewDigestForTick(ReplayDigestWriter writer, ViewSpec view, long tick)
    {
        if (tick < 0 || tick >= FrameCount)
        {
            throw new ArgumentOutOfRangeException(nameof(tick));
        }

        ReplayDigestEncoding.AddView(writer, view, frameFootprintProbeCells[(int)tick], CellSize);
    }

    private ReplayCell[][] CollectFrameFootprintProbeTimeline()
    {
        ReplayCell[][] result = new ReplayCell[FrameCount][];
        if (!HasFootprintInputs())
        {
            for (int tick = 0; tick < FrameCount; tick++)
            {
                result[tick] = Array.Empty<ReplayCell>();
            }

            return result;
        }

        ReplayTruth truth = new ReplayTruth(this);
        HashSet<ReplayCell> cells = new HashSet<ReplayCell>();
        ReplayCell[] current = Array.Empty<ReplayCell>();
        IReadOnlyList<TruthFrame> frames = truth.Frames;
        for (int frameIndex = 0; frameIndex < frames.Count; frameIndex++)
        {
            bool changed = false;
            ReadOnlySpan<TruthEntityFrame> frameEntities = frames[frameIndex].Entities;
            for (int entityIndex = 0; entityIndex < frameEntities.Length; entityIndex++)
            {
                ReadOnlySpan<ReplayCell> occupied = frameEntities[entityIndex].Cells.Span;
                for (int cellIndex = 0; cellIndex < occupied.Length; cellIndex++)
                {
                    if (cells.Add(occupied[cellIndex]))
                    {
                        changed = true;
                    }
                }
            }

            if (changed)
            {
                current = new ReplayCell[cells.Count];
                cells.CopyTo(current);
                Array.Sort(current, CompareCells);
            }

            result[frameIndex] = current;
        }

        return result;
    }

    private bool HasFootprintInputs()
    {
        for (int index = 0; index < observers.Length; index++)
        {
            ViewSpec view = observers[index].View;
            if (view.VisibleFootprint != null || view.PreloadFootprint != null)
            {
                return true;
            }
        }

        for (int index = 0; index < events.Length; index++)
        {
            ReplayEvent value = events[index];
            if (value.Kind == ReplayEventKind.ObserverUpdate &&
                (value.View.VisibleFootprint != null || value.View.PreloadFootprint != null))
            {
                return true;
            }
        }

        return false;
    }

    private static int CompareCells(ReplayCell first, ReplayCell second)
    {
        int xOrder = first.X.CompareTo(second.X);
        return xOrder != 0 ? xOrder : first.Z.CompareTo(second.Z);
    }

    private string ComputeScriptDigest()
    {
        ReplayCell[] globalProbeCells = frameFootprintProbeCells[FrameCount - 1];
        using ReplayDigestWriter writer = new ReplayDigestWriter();
        writer.Add("WorldSpatial.A19.Replay.Script.v1");
        WriteHeader(writer, globalProbeCells);
        writer.Add(events.Length);
        for (int index = 0; index < events.Length; index++)
        {
            ReplayDigestEncoding.AddEvent(writer, events[index], globalProbeCells, CellSize);
        }

        for (int tick = 0; tick < frameKinds.Length; tick++)
        {
            writer.Add((int)frameKinds[tick]);
        }

        return writer.Finish();
    }
}

/// <summary>回放事件的规范摘要字段顺序，供脚本与真值共用。</summary>
internal static class ReplayDigestEncoding
{
    public static void AddEvent(ReplayDigestWriter writer, ReplayEvent value, ReadOnlySpan<ReplayCell> footprintProbeCells, double cellSize)
    {
        writer.Add(value.Tick);
        writer.Add(value.Sequence);
        writer.Add((int)value.Kind);
        writer.Add(value.Entity);
        writer.Add(value.BusinessId);
        writer.Add(value.Target);
        writer.Add(value.SpeedPerSecond);
        writer.Add(value.ValidUntilTick);
        writer.Add(value.Shape);
        writer.Add(value.Observer);
        AddView(writer, value.View, footprintProbeCells, cellSize);
    }

    public static void AddView(ReplayDigestWriter writer, ViewSpec view, ReadOnlySpan<ReplayCell> footprintProbeCells, double cellSize)
    {
        writer.Add(view.Visible);
        writer.Add(view.Preload);
        AddFootprint(writer, view.VisibleFootprint, footprintProbeCells, cellSize);
        AddFootprint(writer, view.PreloadFootprint, footprintProbeCells, cellSize);
    }

    private static void AddFootprint(
        ReplayDigestWriter writer,
        IViewFootprint? footprint,
        ReadOnlySpan<ReplayCell> footprintProbeCells,
        double cellSize)
    {
        writer.Add(footprint != null);
        if (footprint == null)
        {
            return;
        }

        writer.Add(footprint.Version);
        writer.Add(footprintProbeCells.Length);
        for (int index = 0; index < footprintProbeCells.Length; index++)
        {
            ReplayCell cell = footprintProbeCells[index];
            writer.Add(cell.X);
            writer.Add(cell.Z);
            ViewRect cellRect = new ViewRect(
                cell.X * cellSize,
                cell.Z * cellSize,
                (cell.X + 1) * cellSize,
                (cell.Z + 1) * cellSize);
            writer.Add((int)footprint.ClassifyCell(cellRect));
        }
    }
}

/// <summary>构造不可变回放输入流；非法数值、身份和语义在加入或构建时直接拒绝。</summary>
public sealed class ReplayScriptBuilder
{
    private readonly WorldSession owner;
    private readonly long ticksPerSecond;
    private readonly double cellSize;
    private readonly int frameCount;
    private readonly List<ReplayEntitySeed> entities = new List<ReplayEntitySeed>();
    private readonly List<ReplayObserverSeed> observers = new List<ReplayObserverSeed>();
    private readonly List<ReplayEvent> events = new List<ReplayEvent>();
    private readonly HashSet<EntityHandle> entityHandles = new HashSet<EntityHandle>();
    private readonly HashSet<long> entityBusinessIds = new HashSet<long>();
    private readonly HashSet<ObserverHandle> observerHandles = new HashSet<ObserverHandle>();
    private long? concentratedRenewalTick;
    private long? sameTickExpiryTick;

    public ReplayScriptBuilder(WorldSession owner, long ticksPerSecond, double cellSize, int frameCount)
    {
        ReplayValidation.RequireBuildParameters(owner, ticksPerSecond, cellSize, frameCount);
        this.owner = owner;
        this.ticksPerSecond = ticksPerSecond;
        this.cellSize = cellSize;
        this.frameCount = frameCount;
    }

    /// <summary>加入初始实体；句柄与业务标识在初始集合内必须唯一。</summary>
    public void AddEntity(EntityHandle handle, long businessId, Position position, ShapeConfig shape)
    {
        ReplayIdentity.RequireEntity(owner, handle, nameof(handle));
        if (businessId <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(businessId), "business id must be positive");
        }

        ReplayValidation.RequireFinitePosition(position, nameof(position));
        ReplayValidation.RequireShape(shape, nameof(shape));
        if (!entityHandles.Add(handle))
        {
            throw new ArgumentException("duplicate initial entity handle", nameof(handle));
        }

        if (!entityBusinessIds.Add(businessId))
        {
            throw new ArgumentException("duplicate initial business id", nameof(businessId));
        }

        entities.Add(new ReplayEntitySeed(handle, businessId, position, shape));
    }

    /// <summary>注册独立观察者；句柄在回放内唯一，视域必须是有限且预载包含可见。</summary>
    public void AddObserver(ObserverHandle handle, ViewSpec view)
    {
        ReplayIdentity.RequireObserver(owner, handle, nameof(handle));
        ReplayValidation.RequireView(view, nameof(view));
        if (!observerHandles.Add(handle))
        {
            throw new ArgumentException("duplicate observer handle", nameof(handle));
        }

        observers.Add(new ReplayObserverSeed(handle, view));
    }

    /// <summary>加入带有效期的连续速度计划；目标点不是瞬移，起点由回放时刻的真实位置决定。</summary>
    public void AddMotion(long tick, EntityHandle entity, Position target, double speedPerSecond, long validUntilTick)
    {
        ReplayValidation.RequireTick(tick, frameCount, nameof(tick));
        ReplayIdentity.RequireEntity(owner, entity, nameof(entity));
        ReplayValidation.RequireFinitePosition(target, nameof(target));
        if (!ReplayValidation.IsFinite(speedPerSecond) || speedPerSecond < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(speedPerSecond), "speed must be finite and nonnegative");
        }

        if (validUntilTick <= tick)
        {
            throw new ArgumentOutOfRangeException(nameof(validUntilTick), "validity must end after the accepting tick");
        }

        events.Add(new ReplayEvent
        {
            Tick = tick,
            Kind = ReplayEventKind.Motion,
            Entity = entity,
            Target = target,
            SpeedPerSecond = speedPerSecond,
            ValidUntilTick = validUntilTick
        });
    }

    /// <summary>加入显式强制位移；仅此操作允许跳过连续轨迹的瞬时位置跳变。</summary>
    public void AddTeleport(long tick, EntityHandle entity, Position position)
    {
        ReplayValidation.RequireTick(tick, frameCount, nameof(tick));
        ReplayIdentity.RequireEntity(owner, entity, nameof(entity));
        ReplayValidation.RequireFinitePosition(position, nameof(position));
        events.Add(new ReplayEvent
        {
            Tick = tick,
            Kind = ReplayEventKind.Teleport,
            Entity = entity,
            Target = position
        });
    }

    /// <summary>加入死亡事件；删除后旧句柄在该时刻提交为 NotFound。</summary>
    public void AddDeath(long tick, EntityHandle entity)
    {
        ReplayValidation.RequireTick(tick, frameCount, nameof(tick));
        ReplayIdentity.RequireEntity(owner, entity, nameof(entity));
        events.Add(new ReplayEvent
        {
            Tick = tick,
            Kind = ReplayEventKind.Death,
            Entity = entity
        });
    }

    /// <summary>加入出生或重生事件；必须给出从未使用的新句柄，且业务标识当前不存活。</summary>
    public void AddSpawn(long tick, EntityHandle entity, long businessId, Position position, ShapeConfig shape)
    {
        ReplayValidation.RequireTick(tick, frameCount, nameof(tick));
        ReplayIdentity.RequireEntity(owner, entity, nameof(entity));
        if (businessId <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(businessId), "business id must be positive");
        }

        ReplayValidation.RequireFinitePosition(position, nameof(position));
        ReplayValidation.RequireShape(shape, nameof(shape));
        events.Add(new ReplayEvent
        {
            Tick = tick,
            Kind = ReplayEventKind.Spawn,
            Entity = entity,
            BusinessId = businessId,
            Target = position,
            Shape = shape
        });
    }

    /// <summary>更新指定观察者自己的粗视域，不影响其他观察者或实体登记。</summary>
    public void AddObserverUpdate(long tick, ObserverHandle observer, ViewSpec view)
    {
        ReplayValidation.RequireTick(tick, frameCount, nameof(tick));
        ReplayIdentity.RequireObserver(owner, observer, nameof(observer));
        ReplayValidation.RequireView(view, nameof(view));
        events.Add(new ReplayEvent
        {
            Tick = tick,
            Kind = ReplayEventKind.ObserverUpdate,
            Observer = observer,
            View = view
        });
    }

    /// <summary>显式标注集中续签帧；该时刻必须至少有两个运动事件。</summary>
    public void MarkConcentratedRenewal(long tick)
    {
        ReplayValidation.RequireTick(tick, frameCount, nameof(tick));
        if (tick == 0)
        {
            throw new ArgumentOutOfRangeException(nameof(tick), "first frame is reserved for initialization");
        }

        if (sameTickExpiryTick == tick || concentratedRenewalTick.HasValue)
        {
            throw new ArgumentException("renewal mark conflicts with an existing frame mark", nameof(tick));
        }

        concentratedRenewalTick = tick;
    }

    /// <summary>显式标注真实同刻到期帧；该时刻必须至少有两个未续签计划到期。</summary>
    public void MarkSameTickExpiry(long tick)
    {
        ReplayValidation.RequireTick(tick, frameCount, nameof(tick));
        if (tick == 0)
        {
            throw new ArgumentOutOfRangeException(nameof(tick), "first frame is reserved for initialization");
        }

        if (concentratedRenewalTick == tick || sameTickExpiryTick.HasValue)
        {
            throw new ArgumentException("expiry mark conflicts with an existing frame mark", nameof(tick));
        }

        sameTickExpiryTick = tick;
    }

    /// <summary>冻结当前输入并校验完整生命期；非法种子、重复身份或悬空事件使构建失败。</summary>
    public ReplayScript Build(long seed)
    {
        if (seed < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(seed), "seed must cover the nonnegative 64-bit domain");
        }

        ReplayEntitySeed[] entityArray = entities.ToArray();
        ReplayObserverSeed[] observerArray = observers.ToArray();
        int[] order = new int[events.Count];
        for (int index = 0; index < order.Length; index++)
        {
            order[index] = index;
        }

        Array.Sort(order, (first, second) =>
        {
            int tickOrder = events[first].Tick.CompareTo(events[second].Tick);
            return tickOrder != 0 ? tickOrder : first.CompareTo(second);
        });
        ReplayEvent[] eventArray = new ReplayEvent[order.Length];
        long currentTick = -1;
        int sequence = 0;
        for (int index = 0; index < order.Length; index++)
        {
            ReplayEvent item = events[order[index]];
            if (item.Tick != currentTick)
            {
                currentTick = item.Tick;
                sequence = 0;
            }

            eventArray[index] = item with { Sequence = sequence++ };
        }

        ReplayScriptValidator.Validate(
            owner,
            ticksPerSecond,
            cellSize,
            frameCount,
            entityArray,
            observerArray,
            eventArray,
            concentratedRenewalTick,
            sameTickExpiryTick);
        return new ReplayScript(
            seed,
            owner,
            ticksPerSecond,
            cellSize,
            frameCount,
            entityArray,
            observerArray,
            eventArray,
            concentratedRenewalTick,
            sameTickExpiryTick);
    }
}

/// <summary>按输入顺序演练生命期、业务标识占用、到期和帧标注一致性。</summary>
internal static class ReplayScriptValidator
{
    public static void Validate(
        WorldSession owner,
        long ticksPerSecond,
        double cellSize,
        int frameCount,
        ReplayEntitySeed[] entities,
        ReplayObserverSeed[] observers,
        ReplayEvent[] events,
        long? concentratedRenewalTick,
        long? sameTickExpiryTick)
    {
        ReplayValidation.RequireBuildParameters(owner, ticksPerSecond, cellSize, frameCount);
        Dictionary<EntityHandle, long> businessIds = new Dictionary<EntityHandle, long>();
        Dictionary<EntityHandle, bool> alive = new Dictionary<EntityHandle, bool>();
        Dictionary<EntityHandle, long> planExpiry = new Dictionary<EntityHandle, long>();
        HashSet<long> liveBusinessIds = new HashSet<long>();
        HashSet<EntityHandle> knownHandles = new HashSet<EntityHandle>();
        for (int index = 0; index < entities.Length; index++)
        {
            ReplayEntitySeed entity = entities[index];
            ReplayIdentity.RequireEntity(owner, entity.Handle, nameof(entities));
            if (!knownHandles.Add(entity.Handle))
            {
                throw new ArgumentException("duplicate initial entity handle");
            }

            if (!liveBusinessIds.Add(entity.BusinessId))
            {
                throw new ArgumentException("duplicate initial business id");
            }

            businessIds.Add(entity.Handle, entity.BusinessId);
            alive.Add(entity.Handle, true);
        }

        HashSet<ObserverHandle> observerHandles = new HashSet<ObserverHandle>();
        for (int index = 0; index < observers.Length; index++)
        {
            ReplayObserverSeed observer = observers[index];
            ReplayIdentity.RequireObserver(owner, observer.Handle, nameof(observers));
            if (!observerHandles.Add(observer.Handle))
            {
                throw new ArgumentException("duplicate initial observer handle");
            }
        }

        int eventIndex = 0;
        bool sawRenewalMark = !concentratedRenewalTick.HasValue;
        bool sawExpiryMark = !sameTickExpiryTick.HasValue;
        for (int tick = 0; tick < frameCount; tick++)
        {
            int tickEventStart = eventIndex;
            while (eventIndex < events.Length && events[eventIndex].Tick == tick)
            {
                eventIndex++;
            }

            HashSet<EntityHandle> motionHandles = new HashSet<EntityHandle>();
            for (int index = tickEventStart; index < eventIndex; index++)
            {
                if (events[index].Kind == ReplayEventKind.Motion)
                {
                    motionHandles.Add(events[index].Entity);
                }
            }

            int expiryCount = 0;
            if (planExpiry.Count > 0)
            {
                List<EntityHandle> expired = new List<EntityHandle>();
                foreach (KeyValuePair<EntityHandle, long> pair in planExpiry)
                {
                    if (pair.Value > tick)
                    {
                        continue;
                    }

                    if (pair.Value == tick && !motionHandles.Contains(pair.Key))
                    {
                        expiryCount++;
                    }

                    expired.Add(pair.Key);
                }

                for (int index = 0; index < expired.Count; index++)
                {
                    planExpiry.Remove(expired[index]);
                }
            }

            for (int index = tickEventStart; index < eventIndex; index++)
            {
                ApplyEvent(events[index], knownHandles, alive, businessIds, liveBusinessIds, planExpiry, observerHandles);
            }

            if (concentratedRenewalTick.HasValue && concentratedRenewalTick.Value == tick)
            {
                if (motionHandles.Count < 2)
                {
                    throw new InvalidOperationException("concentrated renewal frame requires at least two motion renewals");
                }

                sawRenewalMark = true;
            }

            if (sameTickExpiryTick.HasValue && sameTickExpiryTick.Value == tick)
            {
                if (expiryCount < 2)
                {
                    throw new InvalidOperationException("same-tick expiry frame requires at least two real expiries");
                }

                sawExpiryMark = true;
            }
        }

        if (!sawRenewalMark || !sawExpiryMark || eventIndex != events.Length)
        {
            throw new ArgumentException("event or frame mark is outside the replay timeline");
        }
    }

    private static void ApplyEvent(
        ReplayEvent value,
        HashSet<EntityHandle> knownHandles,
        Dictionary<EntityHandle, bool> alive,
        Dictionary<EntityHandle, long> businessIds,
        HashSet<long> liveBusinessIds,
        Dictionary<EntityHandle, long> planExpiry,
        HashSet<ObserverHandle> observerHandles)
    {
        switch (value.Kind)
        {
            case ReplayEventKind.Motion:
                RequireAlive(value.Entity, alive);
                planExpiry[value.Entity] = value.ValidUntilTick;
                break;
            case ReplayEventKind.Teleport:
                RequireAlive(value.Entity, alive);
                planExpiry.Remove(value.Entity);
                break;
            case ReplayEventKind.Death:
                RequireAlive(value.Entity, alive);
                alive[value.Entity] = false;
                liveBusinessIds.Remove(businessIds[value.Entity]);
                planExpiry.Remove(value.Entity);
                break;
            case ReplayEventKind.Spawn:
                if (knownHandles.Contains(value.Entity))
                {
                    throw new ArgumentException("spawn must use a fresh handle");
                }

                if (liveBusinessIds.Contains(value.BusinessId))
                {
                    throw new ArgumentException("duplicate live business id");
                }

                knownHandles.Add(value.Entity);
                alive.Add(value.Entity, true);
                businessIds.Add(value.Entity, value.BusinessId);
                liveBusinessIds.Add(value.BusinessId);
                break;
            case ReplayEventKind.ObserverUpdate:
                if (!observerHandles.Contains(value.Observer))
                {
                    throw new ArgumentException("observer update requires a registered observer");
                }

                break;
            default:
                throw new ArgumentException("unknown replay event kind");
        }
    }

    private static void RequireAlive(EntityHandle handle, Dictionary<EntityHandle, bool> alive)
    {
        if (!alive.TryGetValue(handle, out bool isAlive) || !isAlive)
        {
            throw new ArgumentException("event requires a currently live entity");
        }
    }
}
