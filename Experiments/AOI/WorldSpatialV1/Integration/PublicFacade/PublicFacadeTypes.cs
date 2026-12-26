using System;
using WorldSpatial.V1.Contracts;
using WorldSpatial.V1.Storage.Rows;

namespace WorldSpatial.V1.Integration.PublicFacade;

#if NET10_0_OR_GREATER && !UNITY_5_3_OR_NEWER && !C2_ATOMIC_TEST && !C2_STATIC_TEST
/// <summary>仅实验专用世界可使用的同步坐标整拍结果。只有 Published 表示已完成派发。</summary>
public enum DirectPositionStatus
{
    Invalid,
    WrongMode,
    Reentrant,
    NotInitialized,
    Backwards,
    Unchanged,
    Pending,
    LengthMismatch,
    Empty,
    InvalidItem,
    VersionExhausted,
    Published
}

/// <summary>通过一次有序预检报告首个错误项。整批原因及默认结果均不指向任意输入项。</summary>
public readonly struct DirectPositionResult
{
    private readonly int index;

    internal DirectPositionResult(DirectPositionStatus status)
    {
        Status = status;
        index = -1;
        Reason = null;
    }

    internal DirectPositionResult(int index, WriteStatus reason)
    {
        Status = DirectPositionStatus.InvalidItem;
        this.index = index;
        Reason = reason;
    }

    public DirectPositionStatus Status { get; }
    public int Index => Status == DirectPositionStatus.InvalidItem ? index : -1;
    public WriteStatus? Reason { get; }
}
#endif

/// <summary>外部回调异常隔离后保留的单条诊断记录：观察者、发布版本与错误摘要。</summary>
public readonly record struct CallbackFailure
{
    /// <summary>记录一次失败的回调交付。</summary>
    public CallbackFailure(ObserverHandle observer, long version, string message)
    {
        Observer = observer;
        Version = version;
        Message = message;
    }

    public ObserverHandle Observer { get; }
    public long Version { get; }
    public string Message { get; }

    /// <summary>按观察者、版本、摘要顺序解构。</summary>
    public void Deconstruct(out ObserverHandle observer, out long version, out string message)
    {
        observer = Observer;
        version = Version;
        message = Message;
    }
}

/// <summary>
/// 公共外观的只读诊断见证：密集行尾换绑定、观察者格读取量与回调期间池借据。
/// 不暴露内部热行数组，也不作为业务寻址替代品；业务寻址只用 TryFindById。
/// </summary>
public sealed class PublicFacadeDiagnostics
{
    private PublicAoiWorld world;
    private bool failed;

    // 诊断对象可能由外部长期保存。专用世界释放完成时切断其对所有域的强引用。
    internal void Retire(bool failed)
    {
        this.failed = failed;
        world = null;
    }

    private PublicAoiWorld Readable
    {
        get
        {
            if (world != null)
            {
                return world.Readable;
            }
            if (failed)
            {
                throw new InvalidOperationException("Diagnostics for a failed world are unavailable.");
            }
            throw new ObjectDisposedException(nameof(PublicAoiWorld));
        }
    }

    internal PublicFacadeDiagnostics(PublicAoiWorld world)
    {
        this.world = world;
    }

    /// <summary>当前密集热行连续数量（有效下标为 [0, DenseRowCount)）。</summary>
    public int DenseRowCount => Readable.DenseRowCount;

    /// <summary>累计发生的密集行尾换次数。</summary>
    public long DenseTailSwapCount => Readable.DenseTailSwapCount;

    /// <summary>尾行改绑失败累计次数（公开可达路径应为 0）；大于 0 表示热行诊断不再完整，应按失败处理。</summary>
    public long DenseRemapFailureCount => Readable.DenseRemapFailureCount;

    /// <summary>读取指定活体稳定身份的当前密集热行下标；旧代、已注销或异世界返回 false。</summary>
    public bool TryGetDenseRow(EntityHandle handle, out HotRow row)
    {
        if (Readable.TryGetDenseRowIndex(handle, out int denseIndex))
        {
            row = new HotRow(handle, denseIndex);
            return true;
        }
        row = default;
        return false;
    }

    /// <summary>读取指定连续热行下标对应的稳定身份；越界或空槽返回 false。</summary>
    public bool TryGetDenseHandle(int denseIndex, out EntityHandle handle)
    {
        return Readable.TryGetDenseHandleAt(denseIndex, out handle);
    }

    /// <summary>A13 观察者登记累计读取格成员的次数，用于核验单查/批读不扫描全世界。</summary>
    public long SubscriptionCellReads => Readable.SubscriptionCellReads;

    /// <summary>等待在下一个前进 Tick 应用的排队写数量（含回调内写入与待发布创建）。</summary>
    public int QueuedWriteCount => Readable.QueuedWriteCount;

    /// <summary>当前仍被外部回调借用的 A20 缓冲租约数；回调返回后应为 0。</summary>
    public int ActiveCallbackLeaseCount => Readable.ActiveCallbackLeaseCount;

    /// <summary>已交付外部回调的观察者批次累计数。</summary>
    public long CallbackBatchCount => Readable.CallbackBatchCount;

    /// <summary>已交付外部回调的净变化条目累计数。</summary>
    public long CallbackChangeCount => Readable.CallbackChangeCount;
}
