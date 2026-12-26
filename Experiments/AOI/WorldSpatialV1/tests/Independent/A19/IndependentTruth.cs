using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Security.Cryptography;
using System.Text;
using WorldSpatial.V1.Contracts;
using WorldSpatial.V1.TestHarness.Replay;

namespace WorldSpatial.V1.Independent.A19;

/// <summary>独立真值粗格坐标，字段与待测夹具完全隔离。</summary>
internal readonly struct GridCell
{
    private readonly int cellX;
    private readonly int cellZ;

    /// <summary>用整数 XZ 坐标构造粗格。</summary>
    public GridCell(int cellX, int cellZ)
    {
        this.cellX = cellX;
        this.cellZ = cellZ;
    }

    /// <summary>X 格坐标。</summary>
    public int X => cellX;

    /// <summary>Z 格坐标。</summary>
    public int Z => cellZ;

    /// <summary>与另一粗格比较整数坐标。</summary>
    public bool Equals(GridCell other)
    {
        return cellX == other.cellX && cellZ == other.cellZ;
    }

    /// <summary>按整数坐标计算哈希。</summary>
    public override int GetHashCode()
    {
        return HashCode.Combine(cellX, cellZ);
    }
}

/// <summary>某实体在指定帧的独立数学真值。</summary>
internal sealed class EntityTruth
{
    /// <summary>以完整状态构造实体帧真值。</summary>
    public EntityTruth(EntityHandle handle, bool alive, Position position, HashSet<GridCell> cells)
    {
        Handle = handle;
        Alive = alive;
        Position = position;
        Cells = cells;
    }

    /// <summary>实体完整身份。</summary>
    public EntityHandle Handle { get; }

    /// <summary>该帧是否存活。</summary>
    public bool Alive { get; }

    /// <summary>该帧实际世界坐标。</summary>
    public Position Position { get; }

    /// <summary>该帧几何占用的粗格集合。</summary>
    public HashSet<GridCell> Cells { get; }
}

/// <summary>某帧按实体与观察者身份索引的独立真值快照。</summary>
internal sealed class FrameTruth
{
    /// <summary>以帧号、类别与真值表构造帧快照。</summary>
    public FrameTruth(
        long tick,
        ReplayFrameKind kind,
        Dictionary<EntityHandle, EntityTruth> entities,
        Dictionary<ObserverHandle, ViewSpec> views,
        Dictionary<ObserverHandle, List<ZoneChange>> changes)
    {
        Tick = tick;
        Kind = kind;
        Entities = entities;
        Views = views;
        Changes = changes;
    }

    /// <summary>逻辑帧号。</summary>
    public long Tick { get; }

    /// <summary>独立判定的帧类别。</summary>
    public ReplayFrameKind Kind { get; }

    /// <summary>本帧全部已知实体的状态与坐标。</summary>
    public Dictionary<EntityHandle, EntityTruth> Entities { get; }

    /// <summary>本帧全部观察者的当前视域。</summary>
    public Dictionary<ObserverHandle, ViewSpec> Views { get; }

    /// <summary>每个观察者相对上一帧的净区带变化。</summary>
    public Dictionary<ObserverHandle, List<ZoneChange>> Changes { get; }
}

/// <summary>
/// 仅读取公开不可变 ReplayScript 的独立真值重算器：闭式分段积分、自有负坐标格映射、
/// 逐观察者粗带与净变化；不调用 ReplayTruth、ReplayGeometry、ReplayDigest 或 ContinuityOracle。
/// </summary>
internal sealed class IndependentTruth
{
    private readonly ReplayScript script;
    private readonly FrameTruth[] frames;

    /// <summary>从不可变输入流重算全部帧的独立真值。</summary>
    public IndependentTruth(ReplayScript script)
    {
        this.script = script ?? throw new ArgumentNullException(nameof(script));
        frames = Compute(script);
    }

    /// <summary>取指定帧的独立真值。</summary>
    public FrameTruth FrameAt(long tick)
    {
        if (tick < 0 || tick >= frames.Length)
        {
            throw new ArgumentOutOfRangeException(nameof(tick));
        }
        return frames[(int)tick];
    }

    /// <summary>用独立规范字节序计算输入流指纹，不复用产品摘要。</summary>
    public static string Fingerprint(ReplayScript script)
    {
        using IndependentWriter writer = new IndependentWriter();
        writer.AddText("A19.INDEPENDENT.FINGERPRINT.V1");
        writer.AddInt64(script.Seed);
        writer.AddInt64(script.Owner.WorldId);
        writer.AddInt64(script.Owner.SessionId);
        writer.AddInt64(script.TicksPerSecond);
        writer.AddDouble(script.CellSize);
        writer.AddInt32(script.FrameCount);

        ReadOnlySpan<ReplayEntitySeed> seeds = script.InitialEntities.Span;
        writer.AddInt32(seeds.Length);
        for (int index = 0; index < seeds.Length; index++)
        {
            ReplayEntitySeed value = seeds[index];
            writer.AddInt64(value.Handle.Owner.WorldId);
            writer.AddInt64(value.Handle.Owner.SessionId);
            writer.AddInt32(value.Handle.Slot);
            writer.AddInt64(value.Handle.Generation);
            writer.AddInt64(value.BusinessId);
            writer.AddPosition(value.Position);
            writer.AddShape(value.Shape);
        }

        ReadOnlySpan<ReplayObserverSeed> observerSeeds = script.InitialObservers.Span;
        writer.AddInt32(observerSeeds.Length);
        for (int index = 0; index < observerSeeds.Length; index++)
        {
            ReplayObserverSeed value = observerSeeds[index];
            writer.AddInt64(value.Handle.Owner.WorldId);
            writer.AddInt64(value.Handle.Owner.SessionId);
            writer.AddInt32(value.Handle.Slot);
            writer.AddInt64(value.Handle.Generation);
            writer.AddView(value.View);
        }

        ReadOnlySpan<ReplayEvent> events = script.Events.Span;
        writer.AddInt32(events.Length);
        for (int index = 0; index < events.Length; index++)
        {
            ReplayEvent value = events[index];
            writer.AddInt64(value.Tick);
            writer.AddInt32(value.Sequence);
            writer.AddInt32((int)value.Kind);
            writer.AddInt64(value.Entity.Owner.WorldId);
            writer.AddInt64(value.Entity.Owner.SessionId);
            writer.AddInt32(value.Entity.Slot);
            writer.AddInt64(value.Entity.Generation);
            writer.AddInt64(value.BusinessId);
            writer.AddPosition(value.Target);
            writer.AddDouble(value.SpeedPerSecond);
            writer.AddInt64(value.ValidUntilTick);
            writer.AddShape(value.Shape);
            writer.AddInt64(value.Observer.Owner.WorldId);
            writer.AddInt64(value.Observer.Owner.SessionId);
            writer.AddInt32(value.Observer.Slot);
            writer.AddInt64(value.Observer.Generation);
            writer.AddView(value.View);
        }

        for (int tick = 0; tick < script.FrameCount; tick++)
        {
            writer.AddInt32((int)script.FrameKind(tick));
        }
        return writer.Finish();
    }

    /// <summary>按 A00 点格向下取整规则计算闭区间整数格索引，负坐标同样向下。</summary>
    public static int FloorCell(double coordinate, double cellSize)
    {
        double quotient = coordinate / cellSize;
        if (quotient == 0 && coordinate < 0)
        {
            return -1;
        }
        return (int)Math.Floor(quotient);
    }

    /// <summary>独立重算几何占用粗格：盒取闭矩形、球与胶囊取真实圆-格相交。</summary>
    public static HashSet<GridCell> OccupiedCells(Position position, ShapeConfig shape, double cellSize)
    {
        double centerX = position.X + shape.LocalCenter.X;
        double centerZ = position.Z + shape.LocalCenter.Z;
        HashSet<GridCell> result = new HashSet<GridCell>();
        if (shape.Kind == ShapeKind.Box)
        {
            int minX = FloorCell(centerX - shape.Size.X * 0.5, cellSize);
            int maxX = FloorCell(centerX + shape.Size.X * 0.5, cellSize);
            int minZ = FloorCell(centerZ - shape.Size.Z * 0.5, cellSize);
            int maxZ = FloorCell(centerZ + shape.Size.Z * 0.5, cellSize);
            for (int x = minX; x <= maxX; x++)
            {
                for (int z = minZ; z <= maxZ; z++)
                {
                    result.Add(new GridCell(x, z));
                }
            }
            return result;
        }

        double radiusSquared = shape.Radius * shape.Radius;
        int startX = FloorCell(centerX - shape.Radius, cellSize);
        int endX = FloorCell(centerX + shape.Radius, cellSize);
        int startZ = FloorCell(centerZ - shape.Radius, cellSize);
        int endZ = FloorCell(centerZ + shape.Radius, cellSize);
        for (int x = startX; x <= endX; x++)
        {
            for (int z = startZ; z <= endZ; z++)
            {
                double nearestX = Math.Clamp(centerX, x * cellSize, (x + 1) * cellSize);
                double nearestZ = Math.Clamp(centerZ, z * cellSize, (z + 1) * cellSize);
                double dx = centerX - nearestX;
                double dz = centerZ - nearestZ;
                if (dx * dx + dz * dz <= radiusSquared)
                {
                    result.Add(new GridCell(x, z));
                }
            }
        }
        return result;
    }

    /// <summary>独立计算单个粗格是否落入闭区间视域矩形。</summary>
    public static bool CellInRect(GridCell cell, ViewRect rect, double cellSize)
    {
        return cell.X >= FloorCell(rect.MinX, cellSize) && cell.X <= FloorCell(rect.MaxX, cellSize) &&
            cell.Z >= FloorCell(rect.MinZ, cellSize) && cell.Z <= FloorCell(rect.MaxZ, cellSize);
    }

    /// <summary>独立按几何占用格与观察者视域（含非空 footprint 分类）判定粗区带。</summary>
    public static Zone Classify(HashSet<GridCell> cells, ViewSpec view, double cellSize)
    {
        bool preload = false;
        foreach (GridCell cell in cells)
        {
            if (CellInRegion(cell, view.Visible, view.VisibleFootprint, cellSize))
            {
                return Zone.Visible;
            }
            if (!preload && CellInRegion(cell, view.Preload, view.PreloadFootprint, cellSize))
            {
                preload = true;
            }
        }
        return preload ? Zone.Preload : Zone.Hidden;
    }

    /// <summary>按闭区间矩形或非空 footprint 的格分类结果判断粗格是否落入区域。</summary>
    private static bool CellInRegion(GridCell cell, ViewRect rect, IViewFootprint? footprint, double cellSize)
    {
        if (footprint != null)
        {
            ViewRect cellRect = new ViewRect(
                cell.X * cellSize,
                cell.Z * cellSize,
                (cell.X + 1) * cellSize,
                (cell.Z + 1) * cellSize);
            return footprint.ClassifyCell(cellRect) != RegionCellRelation.Outside;
        }
        return CellInRect(cell, rect, cellSize);
    }

    /// <summary>独立闭式分段积分：新指令只从当前位置续行，不回出生点或旧目标。</summary>
    public static Position Evaluate(
        Position start,
        Position target,
        double speedPerSecond,
        long startTick,
        long validUntilTick,
        long tick,
        long ticksPerSecond)
    {
        long elapsedTicks = Math.Min(tick, validUntilTick) - startTick;
        if (elapsedTicks <= 0 || speedPerSecond <= 0)
        {
            return start;
        }

        double dx = target.X - start.X;
        double dy = target.Y - start.Y;
        double dz = target.Z - start.Z;
        double distance = Math.Sqrt(dx * dx + dy * dy + dz * dz);
        if (distance <= 0)
        {
            return target;
        }

        double allowed = speedPerSecond * elapsedTicks / ticksPerSecond;
        if (allowed >= distance)
        {
            return target;
        }

        double ratio = allowed / distance;
        return new Position(start.X + dx * ratio, start.Y + dy * ratio, start.Z + dz * ratio);
    }

    private static FrameTruth[] Compute(ReplayScript script)
    {
        List<IndependentState> states = new List<IndependentState>();
        ReadOnlySpan<ReplayEntitySeed> initialEntities = script.InitialEntities.Span;
        for (int index = 0; index < initialEntities.Length; index++)
        {
            ReplayEntitySeed seed = initialEntities[index];
            states.Add(new IndependentState(seed.Handle, seed.Shape, seed.Position));
        }

        List<IndependentObserver> observers = new List<IndependentObserver>();
        ReadOnlySpan<ReplayObserverSeed> initialObservers = script.InitialObservers.Span;
        for (int index = 0; index < initialObservers.Length; index++)
        {
            ReplayObserverSeed seed = initialObservers[index];
            observers.Add(new IndependentObserver(seed.Handle, seed.View));
        }

        Dictionary<ObserverHandle, Dictionary<EntityHandle, Zone>> previous =
            new Dictionary<ObserverHandle, Dictionary<EntityHandle, Zone>>();
        for (int index = 0; index < observers.Count; index++)
        {
            previous.Add(observers[index].Handle, new Dictionary<EntityHandle, Zone>());
        }

        FrameTruth[] result = new FrameTruth[script.FrameCount];
        for (int tick = 0; tick < script.FrameCount; tick++)
        {
            for (int index = 0; index < states.Count; index++)
            {
                IndependentState state = states[index];
                if (state.Alive && state.HasPlan)
                {
                    state.Position = Evaluate(
                        state.PlanStart, state.Target, state.Speed,
                        state.PlanStartTick, state.ValidUntilTick, tick, script.TicksPerSecond);
                }
            }

            ReadOnlySpan<ReplayEvent> events = script.EventsAt(tick);
            for (int index = 0; index < events.Length; index++)
            {
                Apply(events[index], tick, states, observers);
            }

            Dictionary<EntityHandle, EntityTruth> entityFrames = new Dictionary<EntityHandle, EntityTruth>();
            Dictionary<EntityHandle, HashSet<GridCell>> cellsByEntity = new Dictionary<EntityHandle, HashSet<GridCell>>();
            for (int index = 0; index < states.Count; index++)
            {
                IndependentState state = states[index];
                HashSet<GridCell> cells = state.Alive
                    ? OccupiedCells(state.Position, state.Shape, script.CellSize)
                    : new HashSet<GridCell>();
                cellsByEntity.Add(state.Handle, cells);
                entityFrames.Add(state.Handle, new EntityTruth(state.Handle, state.Alive, state.Position, cells));
            }

            Dictionary<ObserverHandle, ViewSpec> views = new Dictionary<ObserverHandle, ViewSpec>();
            Dictionary<ObserverHandle, List<ZoneChange>> changes = new Dictionary<ObserverHandle, List<ZoneChange>>();
            for (int index = 0; index < observers.Count; index++)
            {
                IndependentObserver observer = observers[index];
                views.Add(observer.Handle, observer.View);
                List<ZoneChange> frameChanges = new List<ZoneChange>();
                Dictionary<EntityHandle, Zone> before = previous[observer.Handle];
                foreach (KeyValuePair<EntityHandle, EntityTruth> pair in entityFrames)
                {
                    Zone zone = pair.Value.Alive
                        ? Classify(cellsByEntity[pair.Key], observer.View, script.CellSize)
                        : Zone.NotFound;
                    before.TryGetValue(pair.Key, out Zone oldZone);
                    if (oldZone != zone)
                    {
                        frameChanges.Add(new ZoneChange(pair.Key, oldZone, zone));
                    }
                    before[pair.Key] = zone;
                }
                changes.Add(observer.Handle, frameChanges);
            }

            result[tick] = new FrameTruth(tick, script.FrameKind(tick), entityFrames, views, changes);
        }
        return result;
    }

    private static void Apply(
        ReplayEvent value,
        long tick,
        List<IndependentState> states,
        List<IndependentObserver> observers)
    {
        switch (value.Kind)
        {
            case ReplayEventKind.Motion:
            {
                IndependentState state = Find(states, value.Entity);
                state.HasPlan = true;
                state.PlanStartTick = tick;
                state.PlanStart = state.Position;
                state.Target = value.Target;
                state.Speed = value.SpeedPerSecond;
                state.ValidUntilTick = value.ValidUntilTick;
                break;
            }
            case ReplayEventKind.Teleport:
            {
                IndependentState state = Find(states, value.Entity);
                state.Position = value.Target;
                state.HasPlan = false;
                break;
            }
            case ReplayEventKind.Death:
            {
                IndependentState state = Find(states, value.Entity);
                state.Alive = false;
                state.HasPlan = false;
                break;
            }
            case ReplayEventKind.Spawn:
            {
                states.Add(new IndependentState(value.Entity, value.Shape, value.Target));
                break;
            }
            case ReplayEventKind.ObserverUpdate:
            {
                for (int index = 0; index < observers.Count; index++)
                {
                    if (observers[index].Handle == value.Observer)
                    {
                        observers[index].View = value.View;
                        return;
                    }
                }
                throw new InvalidOperationException("independent truth: unknown observer update");
            }
            default:
                throw new InvalidOperationException("independent truth: unknown event kind");
        }
    }

    private static IndependentState Find(List<IndependentState> states, EntityHandle handle)
    {
        for (int index = 0; index < states.Count; index++)
        {
            if (states[index].Handle == handle)
            {
                return states[index];
            }
        }
        throw new InvalidOperationException("independent truth: unknown entity event");
    }

    /// <summary>独立真值计算中的单实体状态。</summary>
    private sealed class IndependentState
    {
        public IndependentState(EntityHandle handle, ShapeConfig shape, Position position)
        {
            Handle = handle;
            Shape = shape;
            Position = position;
            PlanStart = position;
            Target = position;
            Alive = true;
        }

        public EntityHandle Handle { get; }
        public ShapeConfig Shape { get; }
        public Position Position { get; set; }
        public bool Alive { get; set; }
        public bool HasPlan { get; set; }
        public long PlanStartTick { get; set; }
        public Position PlanStart { get; set; }
        public Position Target { get; set; }
        public double Speed { get; set; }
        public long ValidUntilTick { get; set; }
    }

    /// <summary>独立真值计算中的观察者视域状态。</summary>
    private sealed class IndependentObserver
    {
        public IndependentObserver(ObserverHandle handle, ViewSpec view)
        {
            Handle = handle;
            View = view;
        }

        public ObserverHandle Handle { get; }
        public ViewSpec View { get; set; }
    }

    /// <summary>与产品摘要隔离的独立规范字节序 SHA-256 写入器。</summary>
    private sealed class IndependentWriter : IDisposable
    {
        private readonly IncrementalHash hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);

        public void AddText(string value)
        {
            byte[] data = Encoding.UTF8.GetBytes(value);
            AddInt32(data.Length);
            hash.AppendData(data);
        }

        public void AddInt32(int value)
        {
            Span<byte> buffer = stackalloc byte[4];
            BinaryPrimitives.WriteInt32LittleEndian(buffer, value);
            hash.AppendData(buffer);
        }

        public void AddInt64(long value)
        {
            Span<byte> buffer = stackalloc byte[8];
            BinaryPrimitives.WriteInt64LittleEndian(buffer, value);
            hash.AppendData(buffer);
        }

        public void AddDouble(double value)
        {
            AddInt64(BitConverter.DoubleToInt64Bits(value));
        }

        public void AddPosition(Position value)
        {
            AddDouble(value.X);
            AddDouble(value.Y);
            AddDouble(value.Z);
        }

        public void AddShape(ShapeConfig value)
        {
            AddInt32((int)value.Kind);
            AddPosition(value.LocalCenter);
            AddPosition(value.Size);
            AddDouble(value.Radius);
            AddDouble(value.Height);
        }

        public void AddView(ViewSpec value)
        {
            AddDouble(value.Visible.MinX);
            AddDouble(value.Visible.MinZ);
            AddDouble(value.Visible.MaxX);
            AddDouble(value.Visible.MaxZ);
            AddDouble(value.Preload.MinX);
            AddDouble(value.Preload.MinZ);
            AddDouble(value.Preload.MaxX);
            AddDouble(value.Preload.MaxZ);
            AddInt32(value.VisibleFootprint == null ? 0 : 1);
            AddInt32(value.PreloadFootprint == null ? 0 : 1);
        }

        public string Finish()
        {
            return Convert.ToHexString(hash.GetHashAndReset()).ToLowerInvariant();
        }

        public void Dispose()
        {
            hash.Dispose();
        }
    }
}
