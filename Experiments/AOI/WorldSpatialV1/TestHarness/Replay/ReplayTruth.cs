using System;
using System.Collections.Generic;
using WorldSpatial.V1.Contracts;

namespace WorldSpatial.V1.TestHarness.Replay;

/// <summary>单个实体某帧的独立真值：存活状态、实际坐标及几何占用的粗格。</summary>
public sealed class TruthEntityFrame
{
    private readonly ReplayCell[] cells;

    internal TruthEntityFrame(EntityHandle handle, bool alive, Position position, ReplayCell[] cells)
    {
        Handle = handle;
        Alive = alive;
        Position = position;
        this.cells = cells;
    }

    public EntityHandle Handle { get; }

    public bool Alive { get; }

    public Position Position { get; }

    public ReadOnlyMemory<ReplayCell> Cells => cells;
}

/// <summary>单个观察者某帧独立重算的视域快照与净区带变化。</summary>
public sealed class TruthObserverFrame
{
    private readonly ZoneChange[] changes;

    internal TruthObserverFrame(ObserverHandle observer, ViewSpec view, ZoneChange[] changes)
    {
        Observer = observer;
        View = view;
        this.changes = changes;
    }

    public ObserverHandle Observer { get; }

    public ViewSpec View { get; }

    public ReadOnlyMemory<ZoneChange> Changes => changes;
}

/// <summary>某逻辑帧的完整独立真值快照；按实体与观察者身份查询。</summary>
public sealed class TruthFrame
{
    private readonly TruthEntityFrame[] entities;
    private readonly TruthObserverFrame[] observers;
    private readonly Zone[][] zones;

    internal TruthFrame(long tick, ReplayFrameKind kind, TruthEntityFrame[] entities, TruthObserverFrame[] observers, Zone[][] zones)
    {
        Tick = tick;
        Kind = kind;
        this.entities = entities;
        this.observers = observers;
        this.zones = zones;
    }

    public long Tick { get; }

    public ReplayFrameKind Kind { get; }

    public ReadOnlySpan<TruthEntityFrame> Entities => entities;

    public ReadOnlySpan<TruthObserverFrame> Observers => observers;

    public bool TryGetEntity(EntityHandle handle, out TruthEntityFrame entity)
    {
        for (int index = 0; index < entities.Length; index++)
        {
            if (entities[index].Handle == handle)
            {
                entity = entities[index];
                return true;
            }
        }

        entity = null!;
        return false;
    }

    public Zone ZoneOf(ObserverHandle observer, EntityHandle entity)
    {
        int observerIndex = FindObserver(observer);
        if (observerIndex < 0)
        {
            return Zone.NotFound;
        }

        for (int index = 0; index < entities.Length; index++)
        {
            if (entities[index].Handle == entity)
            {
                return zones[observerIndex][index];
            }
        }

        return Zone.NotFound;
    }

    public ReadOnlyMemory<ZoneChange> ChangesOf(ObserverHandle observer)
    {
        int observerIndex = FindObserver(observer);
        return observerIndex < 0 ? ReadOnlyMemory<ZoneChange>.Empty : observers[observerIndex].Changes;
    }

    private int FindObserver(ObserverHandle observer)
    {
        for (int index = 0; index < observers.Length; index++)
        {
            if (observers[index].Observer == observer)
            {
                return index;
            }
        }

        return -1;
    }
}

/// <summary>由不可变输入流独立重算逐帧坐标、粗格成员、粗区带及净事件；不引用产品 AOI。</summary>
public sealed class ReplayTruth
{
    private readonly ReplayScript script;
    private readonly TruthFrame[] frameArray;
    private readonly IReadOnlyList<TruthFrame> frames;

    public ReplayTruth(ReplayScript script)
    {
        this.script = script ?? throw new ArgumentNullException(nameof(script));
        frameArray = ComputeFrames(script);
        frames = Array.AsReadOnly(frameArray);
    }

    public ReplayScript Script => script;

    public IReadOnlyList<TruthFrame> Frames => frames;

    public TruthFrame FrameAt(long tick)
    {
        if (tick < 0 || tick >= frameArray.Length)
        {
            throw new ArgumentOutOfRangeException(nameof(tick));
        }

        return frameArray[(int)tick];
    }

    /// <summary>取活体实体在指定帧的真实坐标；不存在或已注销时抛异常。</summary>
    public Position PositionAt(long tick, EntityHandle entity)
    {
        TruthFrame frame = FrameAt(tick);
        if (!frame.TryGetEntity(entity, out TruthEntityFrame sample) || !sample.Alive)
        {
            throw new ArgumentException("entity is not alive at this tick", nameof(entity));
        }

        return sample.Position;
    }

    public Zone ZoneAt(long tick, ObserverHandle observer, EntityHandle entity)
    {
        return FrameAt(tick).ZoneOf(observer, entity);
    }

    /// <summary>独立真值帧摘要，覆盖实际坐标、粗格、区带和净变化。</summary>
    public string FrameDigest(long tick)
    {
        TruthFrame frame = FrameAt(tick);
        using ReplayDigestWriter writer = new ReplayDigestWriter();
        writer.Add("WorldSpatial.A19.Replay.TruthFrame.v1");
        writer.Add(script.FrameDigest(tick));
        writer.Add(tick);
        writer.Add((int)frame.Kind);
        ReadOnlySpan<TruthEntityFrame> entities = frame.Entities;
        writer.Add(entities.Length);
        for (int index = 0; index < entities.Length; index++)
        {
            TruthEntityFrame entity = entities[index];
            writer.Add(entity.Handle);
            writer.Add(entity.Alive);
            writer.Add(entity.Position);
            ReadOnlySpan<ReplayCell> cells = entity.Cells.Span;
            writer.Add(cells.Length);
            for (int cellIndex = 0; cellIndex < cells.Length; cellIndex++)
            {
                writer.Add(cells[cellIndex].X);
                writer.Add(cells[cellIndex].Z);
            }
        }

        ReadOnlySpan<TruthObserverFrame> observers = frame.Observers;
        writer.Add(observers.Length);
        for (int index = 0; index < observers.Length; index++)
        {
            TruthObserverFrame observer = observers[index];
            writer.Add(observer.Observer);
            script.AddViewDigestForTick(writer, observer.View, tick);
            ReadOnlySpan<ZoneChange> changes = observer.Changes.Span;
            writer.Add(changes.Length);
            for (int changeIndex = 0; changeIndex < changes.Length; changeIndex++)
            {
                ZoneChange change = changes[changeIndex];
                writer.Add(change.Entity);
                writer.Add((int)change.Old);
                writer.Add((int)change.New);
            }
        }

        return writer.Finish();
    }

    private static TruthFrame[] ComputeFrames(ReplayScript script)
    {
        List<EntityState> states = new List<EntityState>();
        ReadOnlySpan<ReplayEntitySeed> initialEntities = script.InitialEntities.Span;
        for (int index = 0; index < initialEntities.Length; index++)
        {
            ReplayEntitySeed seed = initialEntities[index];
            states.Add(new EntityState(seed.Handle, seed.BusinessId, seed.Shape, seed.Position));
        }

        List<ObserverState> observerStates = new List<ObserverState>();
        ReadOnlySpan<ReplayObserverSeed> initialObservers = script.InitialObservers.Span;
        for (int index = 0; index < initialObservers.Length; index++)
        {
            ReplayObserverSeed seed = initialObservers[index];
            observerStates.Add(new ObserverState(seed.Handle, seed.View));
        }

        Dictionary<EntityHandle, Zone>[] previousZones = new Dictionary<EntityHandle, Zone>[observerStates.Count];
        for (int index = 0; index < previousZones.Length; index++)
        {
            previousZones[index] = new Dictionary<EntityHandle, Zone>();
        }

        TruthFrame[] result = new TruthFrame[script.FrameCount];
        for (int tick = 0; tick < script.FrameCount; tick++)
        {
            for (int index = 0; index < states.Count; index++)
            {
                EntityState state = states[index];
                if (state.Alive && state.HasPlan)
                {
                    state.Position = EvaluatePlan(state, tick, script.TicksPerSecond);
                }
            }

            ReadOnlySpan<ReplayEvent> events = script.EventsAt(tick);
            for (int index = 0; index < events.Length; index++)
            {
                ApplyEvent(events[index], tick, states, observerStates);
            }

            TruthEntityFrame[] entityFrames = new TruthEntityFrame[states.Count];
            ReplayCell[][] occupiedCells = new ReplayCell[states.Count][];
            for (int index = 0; index < states.Count; index++)
            {
                EntityState state = states[index];
                ReplayCell[] cells = state.Alive
                    ? ReplayGeometry.OccupiedCells(state.Position, state.Shape, script.CellSize)
                    : Array.Empty<ReplayCell>();
                occupiedCells[index] = cells;
                entityFrames[index] = new TruthEntityFrame(state.Handle, state.Alive, state.Position, cells);
            }

            TruthObserverFrame[] observerFrames = new TruthObserverFrame[observerStates.Count];
            Zone[][] zoneRows = new Zone[observerStates.Count][];
            for (int observerIndex = 0; observerIndex < observerStates.Count; observerIndex++)
            {
                ObserverState observer = observerStates[observerIndex];
                Zone[] row = new Zone[states.Count];
                List<ZoneChange> changes = new List<ZoneChange>();
                Dictionary<EntityHandle, Zone> previous = previousZones[observerIndex];
                for (int entityIndex = 0; entityIndex < states.Count; entityIndex++)
                {
                    EntityState state = states[entityIndex];
                    Zone zone = state.Alive
                        ? ReplayGeometry.ClassifyZone(occupiedCells[entityIndex], observer.View, script.CellSize)
                        : Zone.NotFound;
                    row[entityIndex] = zone;
                    if (!previous.TryGetValue(state.Handle, out Zone oldZone))
                    {
                        oldZone = Zone.NotFound;
                    }

                    if (oldZone != zone)
                    {
                        changes.Add(new ZoneChange(state.Handle, oldZone, zone));
                    }

                    previous[state.Handle] = zone;
                }

                zoneRows[observerIndex] = row;
                observerFrames[observerIndex] = new TruthObserverFrame(observer.Handle, observer.View, changes.ToArray());
            }

            result[tick] = new TruthFrame(tick, script.FrameKind(tick), entityFrames, observerFrames, zoneRows);
        }

        return result;
    }

    private static void ApplyEvent(
        ReplayEvent value,
        int tick,
        List<EntityState> states,
        List<ObserverState> observers)
    {
        switch (value.Kind)
        {
            case ReplayEventKind.Motion:
            {
                EntityState state = FindEntity(states, value.Entity);
                state.HasPlan = true;
                state.PlanStartTick = tick;
                state.PlanStartPosition = state.Position;
                state.Target = value.Target;
                state.SpeedPerSecond = value.SpeedPerSecond;
                state.ValidUntilTick = value.ValidUntilTick;
                break;
            }

            case ReplayEventKind.Teleport:
            {
                EntityState state = FindEntity(states, value.Entity);
                state.Position = value.Target;
                state.HasPlan = false;
                break;
            }

            case ReplayEventKind.Death:
            {
                EntityState state = FindEntity(states, value.Entity);
                state.Alive = false;
                state.HasPlan = false;
                break;
            }

            case ReplayEventKind.Spawn:
            {
                states.Add(new EntityState(value.Entity, value.BusinessId, value.Shape, value.Target));
                break;
            }

            case ReplayEventKind.ObserverUpdate:
            {
                bool found = false;
                for (int index = 0; index < observers.Count; index++)
                {
                    if (observers[index].Handle == value.Observer)
                    {
                        observers[index].View = value.View;
                        found = true;
                        break;
                    }
                }

                if (!found)
                {
                    throw new InvalidOperationException("observer update references an unknown observer");
                }

                break;
            }

            default:
                throw new InvalidOperationException("unknown replay event kind");
        }
    }

    private static EntityState FindEntity(List<EntityState> states, EntityHandle handle)
    {
        for (int index = 0; index < states.Count; index++)
        {
            if (states[index].Handle == handle)
            {
                return states[index];
            }
        }

        throw new InvalidOperationException("event references an unknown entity");
    }

    private static Position EvaluatePlan(EntityState state, int tick, long ticksPerSecond)
    {
        long elapsedTicks = Math.Min(tick, state.ValidUntilTick) - state.PlanStartTick;
        if (elapsedTicks <= 0 || state.SpeedPerSecond <= 0)
        {
            return state.PlanStartPosition;
        }

        Position start = state.PlanStartPosition;
        double dx = state.Target.X - start.X;
        double dy = state.Target.Y - start.Y;
        double dz = state.Target.Z - start.Z;
        double distance = Math.Sqrt(dx * dx + dy * dy + dz * dz);
        if (distance <= 0)
        {
            return state.Target;
        }

        double allowedDistance = state.SpeedPerSecond * elapsedTicks / ticksPerSecond;
        if (allowedDistance >= distance)
        {
            return state.Target;
        }

        double ratio = allowedDistance / distance;
        return new Position(start.X + dx * ratio, start.Y + dy * ratio, start.Z + dz * ratio);
    }

    /// <summary>真值计算中的单实体当前状态及运动计划段。</summary>
    private sealed class EntityState
    {
        public EntityState(EntityHandle handle, long businessId, ShapeConfig shape, Position position)
        {
            Handle = handle;
            BusinessId = businessId;
            Shape = shape;
            Position = position;
            Alive = true;
        }

        public EntityHandle Handle { get; }

        public long BusinessId { get; }

        public ShapeConfig Shape { get; }

        public Position Position { get; set; }

        public bool Alive { get; set; }

        public bool HasPlan { get; set; }

        public long PlanStartTick { get; set; }

        public Position PlanStartPosition { get; set; }

        public Position Target { get; set; }

        public double SpeedPerSecond { get; set; }

        public long ValidUntilTick { get; set; }
    }

    /// <summary>真值计算中的观察者身份与当前视域。</summary>
    private sealed class ObserverState
    {
        public ObserverState(ObserverHandle handle, ViewSpec view)
        {
            Handle = handle;
            View = view;
        }

        public ObserverHandle Handle { get; }

        public ViewSpec View { get; set; }
    }
}
