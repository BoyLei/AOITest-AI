using System;
using WorldSpatial.V1.Contracts;

namespace WorldSpatial.V1.ContractProbe;

/// <summary>仅供合同例的单实体单观察者世界，无网格、几何精判、真实调度或资源系统。</summary>
public sealed class ScriptWorld : IAoiWorld
{
    private struct State
    {
        public EntityHandle Entity;
        public long Id;
        public Position Point;
        public ObserverHandle Observer;
        public ViewSpec View;
    }

    private State staged;
    private State committed;
    private bool dirty;
    private bool publishing;
    private long entityGeneration;
    private long observerGeneration;
    private long lastTick = -1;
    private long? due;

    public ScriptWorld(WorldSession owner, long ticksPerSecond = 1000)
    {
        if (owner.WorldId <= 0 || owner.SessionId <= 0 || ticksPerSecond <= 0)
        {
            throw new ArgumentOutOfRangeException();
        }
        Owner = owner;
        TicksPerSecond = ticksPerSecond;
    }

    public WorldSession Owner { get; }
    public long PublishedVersion { get; private set; }
    public long TicksPerSecond { get; }
    public int ExampleDeliveries { get; private set; }
    public event NetZoneBatch? Changed;

    /// <summary>只安排一个人工事件，不是生产时间轮或到期凭据。</summary>
    public void ArmExampleDue(long tick)
    {
        if (tick < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(tick));
        }
        due = tick;
    }

    public EntityHandle Create(long entityId, Position initialPosition, ShapeConfig shape)
    {
        if (staged.Entity != default || !Finite(initialPosition))
        {
            return default;
        }
        staged.Entity = new EntityHandle(Owner, 0, checked(++entityGeneration));
        staged.Id = entityId;
        staged.Point = initialPosition;
        dirty = true;
        return staged.Entity;
    }

    public bool TryFindById(long entityId, out EntityHandle handle)
    {
        handle = committed.Id == entityId ? committed.Entity : default;
        return handle != default;
    }

    public WriteStatus SetPosition(EntityHandle handle, Position position)
    {
        if (!Valid(handle))
        {
            return WriteStatus.InvalidHandle;
        }
        if (!Finite(position))
        {
            return WriteStatus.InvalidInput;
        }
        staged.Point = position;
        dirty = true;
        return WriteStatus.Queued;
    }

    public WriteStatus Remove(EntityHandle handle)
    {
        if (!Valid(handle))
        {
            return WriteStatus.InvalidHandle;
        }
        staged.Entity = default;
        dirty = true;
        return WriteStatus.Queued;
    }

    public ObserverHandle RegisterObserver(ViewSpec view)
    {
        if (staged.Observer != default || !Supported(view))
        {
            return default;
        }
        staged.Observer = new ObserverHandle(Owner, 0, checked(++observerGeneration));
        staged.View = view;
        dirty = true;
        return staged.Observer;
    }

    public WriteStatus UpdateObserver(ObserverHandle observer, ViewSpec view)
    {
        if (observer == default || observer != staged.Observer)
        {
            return WriteStatus.InvalidHandle;
        }
        if (!Supported(view))
        {
            return WriteStatus.InvalidInput;
        }
        staged.View = view;
        dirty = true;
        return WriteStatus.Queued;
    }

    public WriteStatus RemoveObserver(ObserverHandle observer)
    {
        if (observer == default || observer != staged.Observer)
        {
            return WriteStatus.InvalidHandle;
        }
        staged.Observer = default;
        dirty = true;
        return WriteStatus.Queued;
    }

    public Zone GetState(ObserverHandle observer, EntityHandle entity)
    {
        if (entity == default || observer == default || entity != committed.Entity || observer != committed.Observer)
        {
            return Zone.NotFound;
        }
        return Classify(committed);
    }

    public ReadCount GetVisible(ObserverHandle observer, Span<EntityHandle> destination)
    {
        return Read(observer, Zone.Visible, destination);
    }

    public ReadCount GetPreload(ObserverHandle observer, Span<EntityHandle> destination)
    {
        return Read(observer, Zone.Preload, destination);
    }

    public void AbortPending()
    {
        staged = committed;
        dirty = false;
    }

    public TickStatus Tick(long nowTick)
    {
        if (publishing)
        {
            return TickStatus.Reentrant;
        }
        if (nowTick < 0 || nowTick < lastTick)
        {
            return TickStatus.Backwards;
        }
        if (nowTick == lastTick)
        {
            return TickStatus.Unchanged;
        }
        lastTick = nowTick;
        if (due.HasValue && due.Value <= nowTick)
        {
            due = null;
            ExampleDeliveries++;
        }
        if (!dirty)
        {
            return TickStatus.Unchanged;
        }

        State prior = committed;
        committed = staged;
        dirty = false;
        PublishedVersion++;
        publishing = true;
        try
        {
            if (committed.Observer != default)
            {
                Span<ZoneChange> changes = stackalloc ZoneChange[2];
                int count = 0;
                bool sameObserver = committed.Observer == prior.Observer;
                if (sameObserver && prior.Entity != default && prior.Entity != committed.Entity && Classify(prior) != Zone.Hidden)
                {
                    changes[count++] = new ZoneChange(prior.Entity, Classify(prior), Zone.NotFound);
                }
                if (committed.Entity != default)
                {
                    Zone old = sameObserver && prior.Entity == committed.Entity ? Classify(prior) : Zone.Hidden;
                    Zone current = Classify(committed);
                    if (old != current)
                    {
                        changes[count++] = new ZoneChange(committed.Entity, old, current);
                    }
                }
                if (count != 0)
                {
                    Changed?.Invoke(committed.Observer, PublishedVersion, changes[..count]);
                }
            }
        }
        finally
        {
            publishing = false;
        }
        return TickStatus.Published;
    }

    // These operations have real public signatures; the one-point sample has no implementations for these product capabilities.
    public WriteStatus ImportStatic(IStaticSceneData package) => throw Unsupported();
    public WriteStatus UnloadStatic(long sceneId) => throw Unsupported();
    public WriteStatus SetOrientation(EntityHandle handle, Rotation orientation) => throw Unsupported();
    public WriteStatus SetShape(EntityHandle handle, ShapeConfig shape) => throw Unsupported();
    public WriteStatus SetMotion(EntityHandle handle, MotionPlan plan) => throw Unsupported();
    public WriteStatus InvalidateMotion(EntityHandle handle) => throw Unsupported();

    private static NotSupportedException Unsupported() => new NotSupportedException("Not implemented by the A00 contract double.");
    private bool Valid(EntityHandle handle) => handle != default && handle == staged.Entity;
    private static bool Finite(Position point) => double.IsFinite(point.X) && double.IsFinite(point.Y) && double.IsFinite(point.Z);
    private static bool Inside(ViewRect view, Position p) => view.MinX <= p.X && p.X <= view.MaxX && view.MinZ <= p.Z && p.Z <= view.MaxZ;
    private static bool Supported(ViewSpec view) => view.VisibleFootprint == null && view.PreloadFootprint == null && ValidRect(view.Visible) && ValidRect(view.Preload) && view.Preload.MinX <= view.Visible.MinX && view.Preload.MinZ <= view.Visible.MinZ && view.Preload.MaxX >= view.Visible.MaxX && view.Preload.MaxZ >= view.Visible.MaxZ;
    private static bool ValidRect(ViewRect r) => double.IsFinite(r.MinX) && double.IsFinite(r.MinZ) && double.IsFinite(r.MaxX) && double.IsFinite(r.MaxZ) && r.MinX <= r.MaxX && r.MinZ <= r.MaxZ;
    private static Zone Classify(State state)
    {
        if (state.View.VisibleFootprint != null || state.View.PreloadFootprint != null)
        {
            throw Unsupported();
        }
        return Inside(state.View.Visible, state.Point) ? Zone.Visible
            : Inside(state.View.Preload, state.Point) ? Zone.Preload : Zone.Hidden;
    }

    private ReadCount Read(ObserverHandle observer, Zone state, Span<EntityHandle> destination)
    {
        if (observer == default || observer != committed.Observer)
        {
            return new ReadCount(ReadStatus.InvalidObserver, 0, 0, PublishedVersion);
        }
        int count = committed.Entity != default && Classify(committed) == state ? 1 : 0;
        if (destination.Length < count)
        {
            return new ReadCount(ReadStatus.InsufficientCapacity, count, 0, PublishedVersion);
        }
        if (count == 1)
        {
            destination[0] = committed.Entity;
        }
        return new ReadCount(ReadStatus.Complete, count, count, PublishedVersion);
    }
}
