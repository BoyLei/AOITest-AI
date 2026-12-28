using System;
using System.Collections.Generic;
using System.Runtime.ExceptionServices;
using WorldSpatial.V1.Contracts;
using WorldSpatial.V1.Presentation;
using WorldSpatial.V1.StaticIndex;

namespace WorldSpatial.V1.Integration.StaticPresentation;

/// <summary>外部表现端的四份同版快照与 typed 差量协议，不持有资源管理职责。</summary>
public interface IDualStreamObserverConsumer : IZoneTransitionConsumer, IStaticZoneTransitionConsumer
{
    /// <summary>原子安装同一观察者的四份只读资源关联清单；同步借用，不保留跨度。</summary>
    void InstallSnapshot(ObserverHandle observer, long version, ReadOnlySpan<EntityHandle> visible,
        ReadOnlySpan<EntityHandle> preload, ReadOnlySpan<StaticKey> staticVisible, ReadOnlySpan<StaticKey> staticPreload);

    /// <summary>按完整观察者身份释放该表现端关联状态，不影响别的观察者。</summary>
    void ReleaseObserver(ObserverHandle observer);
}

/// <summary>一次四项读取的真实结果，调用方按 Required 准备缓冲后重新读取四项。</summary>
public readonly record struct DualStreamReadCounts
{
    public DualStreamReadCounts(ReadCount visible, ReadCount preload, ReadCount staticVisible, ReadCount staticPreload)
    {
        Visible = visible;
        Preload = preload;
        StaticVisible = staticVisible;
        StaticPreload = staticPreload;
    }

    public ReadCount Visible { get; }
    public ReadCount Preload { get; }
    public ReadCount StaticVisible { get; }
    public ReadCount StaticPreload { get; }
}

/// <summary>
/// 可选业务适配器：只消费同一个正式世界的动静双流；不启动 Tick、不创世界、不回写 AOI。
/// 单线程，在首份提交后非回调时完成快照；由业务显式结束观察者或会话。
/// </summary>
public sealed class DualStreamObserverBinding : IDisposable
{
    /// <summary>初始化期间借用通知的独立拷贝，完整保留 typed 身份和版本。</summary>
    private sealed class BufferedBatch
    {
        public long Version { get; init; }
        public ZoneChange[]? Dynamic { get; init; }
        public StaticZoneChange[]? Static { get; init; }
    }

    /// <summary>完整观察者身份的独立基线、双流水位以及初始化暂存状态。</summary>
    private sealed class BindingState
    {
        public BindingState(IDualStreamObserverConsumer consumer)
        {
            DynamicBoundary = new ZonePresentationBoundary(consumer);
            StaticBoundary = new StaticZonePresentationBoundary(consumer);
        }

        public ZonePresentationBoundary DynamicBoundary { get; }
        public StaticZonePresentationBoundary StaticBoundary { get; }
        public List<BufferedBatch> Pending { get; } = new();
        public long Baseline { get; set; } = -1;
        public bool Initializing { get; set; } = true;
        public bool NeedsReconcile { get; set; }
    }

    private readonly IAoiWorld world;
    private readonly IAoiStaticQueries statics;
    private readonly IDualStreamObserverConsumer consumer;
    private readonly Dictionary<ObserverHandle, BindingState> bindings = new();
    private int consumerDepth;
    private bool disposed;

    /// <summary>仅接受真实实现两份合同的同一世界；未完成 Z01 的宿主不能装配该适配器。</summary>
    public DualStreamObserverBinding(IAoiWorld world, IDualStreamObserverConsumer consumer)
    {
        ArgumentNullException.ThrowIfNull(world);
        ArgumentNullException.ThrowIfNull(consumer);
        if (world is not IAoiStaticQueries queries)
        {
            throw new ArgumentException("The world must implement the static query contract.", nameof(world));
        }
        this.world = world;
        statics = queries;
        this.consumer = consumer;
        world.Changed += OnDynamicBatch;
        try
        {
            statics.StaticChanged += OnStaticBatch;
        }
        catch
        {
            world.Changed -= OnDynamicBatch;
            throw;
        }
    }

    /// <summary>登记已经由业务获得的观察者预留柄，在首 Tick 前开始暂存这份观察者的双流。</summary>
    public bool BeginInitialization(ObserverHandle observer)
    {
        RejectBusy();
        if (observer.Owner != world.Owner || observer.Slot < 0 || observer.Generation <= 0)
        {
            return false;
        }
        if (bindings.ContainsKey(observer))
        {
            return false;
        }
        bindings.Add(observer, new BindingState(consumer));
        return true;
    }

    /// <summary>仅由业务显式发起重新对账，旧表现清单保留至下一份完整快照安装。</summary>
    public bool BeginReconciliation(ObserverHandle observer)
    {
        RejectBusy();
        if (!bindings.TryGetValue(observer, out BindingState? state) || !state.NeedsReconcile)
        {
            return false;
        }
        state.Initializing = true;
        state.Pending.Clear();
        return true;
    }

    /// <summary>消费者有失败或未完成完整对账时不宣称表现镜像完整。</summary>
    public bool NeedsReconcile(ObserverHandle observer) =>
        bindings.TryGetValue(observer, out BindingState? state) && state.NeedsReconcile;

    /// <summary>
    /// 首次成功 Tick 之后由外部显式读取四份清单。只在四项均 Complete 且版本一致时安装基线；
    /// 任何不足或版本不一致均不安装，下一次重读四项；同类型的两个目的窗口不可重叠。
    /// </summary>
    public bool TryCompleteInitialization(ObserverHandle observer, Span<EntityHandle> visible,
        Span<EntityHandle> preload, Span<StaticKey> staticVisible, Span<StaticKey> staticPreload,
        out DualStreamReadCounts counts)
    {
        RejectBusy();
        counts = default;
        if (!bindings.TryGetValue(observer, out BindingState? state) || !state.Initializing)
        {
            return false;
        }
        if (visible.Overlaps(preload) || staticVisible.Overlaps(staticPreload))
        {
            throw new ArgumentException("Snapshot destinations must not overlap.");
        }

        long version = world.PublishedVersion;
        ReadCount v = world.GetVisible(observer, visible);
        ReadCount p = world.GetPreload(observer, preload);
        ReadCount sv = statics.GetStaticVisible(observer, staticVisible);
        ReadCount sp = statics.GetStaticPreload(observer, staticPreload);
        counts = new DualStreamReadCounts(v, p, sv, sp);
        if (world.PublishedVersion != version || !Complete(v, version, visible.Length) ||
            !Complete(p, version, preload.Length) || !Complete(sv, version, staticVisible.Length) ||
            !Complete(sp, version, staticPreload.Length))
        {
            return false;
        }

        consumerDepth++;
        try
        {
            consumer.InstallSnapshot(observer, version, visible[..v.Written], preload[..p.Written],
                staticVisible[..sv.Written], staticPreload[..sp.Written]);
        }
        catch
        {
            state.NeedsReconcile = true;
            throw;
        }
        finally
        {
            consumerDepth--;
        }

        state.Baseline = version;
        state.NeedsReconcile = false;
        state.Initializing = false;
        // 正常真实世界的每流版本单调；不承诺两流的相对先后，旧/等基线在各自入口忽略。
        BufferedBatch[] pending = state.Pending.ToArray();
        state.Pending.Clear();
        Exception? failure = null;
        foreach (BufferedBatch item in pending)
        {
            try
            {
                if (item.Dynamic is not null)
                {
                    DeliverDynamic(observer, state, item.Version, item.Dynamic);
                }
                else if (item.Static is not null)
                {
                    DeliverStatic(observer, state, item.Version, item.Static);
                }
            }
            catch (Exception exception)
            {
                // 与当前宿主的逐订阅者隔离一致：另一流仍消费，不自动重放失败流。
                failure ??= exception;
            }
        }
        if (failure is not null)
        {
            ExceptionDispatchInfo.Capture(failure).Throw();
        }
        return true;
    }

    private static bool Complete(ReadCount read, long version, int capacity) =>
        read.Status == ReadStatus.Complete && read.Version == version &&
        read.Required == read.Written && read.Written >= 0 && read.Written <= capacity;

    private void OnDynamicBatch(ObserverHandle observer, long version, ReadOnlySpan<ZoneChange> changes)
    {
        if (!bindings.TryGetValue(observer, out BindingState? state))
        {
            return;
        }
        if (state.Initializing)
        {
            state.Pending.Add(new BufferedBatch { Version = version, Dynamic = changes.ToArray() });
            return;
        }
        DeliverDynamic(observer, state, version, changes);
    }

    private void OnStaticBatch(ObserverHandle observer, long version, ReadOnlySpan<StaticZoneChange> changes)
    {
        if (!bindings.TryGetValue(observer, out BindingState? state))
        {
            return;
        }
        if (state.Initializing)
        {
            state.Pending.Add(new BufferedBatch { Version = version, Static = changes.ToArray() });
            return;
        }
        DeliverStatic(observer, state, version, changes);
    }

    private void DeliverDynamic(ObserverHandle observer, BindingState state, long version,
        ReadOnlySpan<ZoneChange> changes)
    {
        if (version <= state.Baseline)
        {
            return;
        }
        consumerDepth++;
        try
        {
            state.DynamicBoundary.OnZoneBatch(observer, version, changes);
        }
        catch
        {
            state.NeedsReconcile = true;
            throw;
        }
        finally
        {
            consumerDepth--;
        }
    }

    private void DeliverStatic(ObserverHandle observer, BindingState state, long version,
        ReadOnlySpan<StaticZoneChange> changes)
    {
        if (version <= state.Baseline)
        {
            return;
        }
        consumerDepth++;
        try
        {
            state.StaticBoundary.OnZoneBatch(observer, version, changes);
        }
        catch
        {
            state.NeedsReconcile = true;
            throw;
        }
        finally
        {
            consumerDepth--;
        }
    }

    /// <summary>业务在已提交注销或会话结束时显式解绑，丢弃该身份的水位和待交付消息。</summary>
    public bool Unbind(ObserverHandle observer)
    {
        RejectBusy();
        if (!bindings.Remove(observer))
        {
            return false;
        }
        ReleaseObserver(observer);
        return true;
    }

    private void ReleaseObserver(ObserverHandle observer)
    {
        consumerDepth++;
        try
        {
            consumer.ReleaseObserver(observer);
        }
        finally
        {
            consumerDepth--;
        }
    }

    private void RejectBusy()
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        if (consumerDepth != 0)
        {
            throw new InvalidOperationException("Cannot change binding during a consumer call.");
        }
    }

    /// <summary>只解除双流订阅并释放本适配器的本地状态，不释放世界。</summary>
    public void Dispose()
    {
        if (disposed)
        {
            return;
        }
        RejectBusy();
        world.Changed -= OnDynamicBatch;
        statics.StaticChanged -= OnStaticBatch;
        disposed = true;
        ObserverHandle[] observers = new ObserverHandle[bindings.Count];
        bindings.Keys.CopyTo(observers, 0);
        bindings.Clear();
        Exception? failure = null;
        foreach (ObserverHandle observer in observers)
        {
            try
            {
                ReleaseObserver(observer);
            }
            catch (Exception exception)
            {
                failure ??= exception;
            }
        }
        if (failure is not null)
        {
            ExceptionDispatchInfo.Capture(failure).Throw();
        }
    }
}
